using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetBindingModeTests
{
    [Fact]
    public void ResolveForTrigger_SnapshotAtTriggerPlan_ResolvesAtSignalTick()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef target = TargetTestData.Ref(1);
        StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId, target);
        Assert.True(registry.Register(resolver).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(target);

        Result<TargetResolution> result = registry.ResolveForTrigger(
            TargetTestData.Plan(maxTargets: 3, bindingMode: TargetBindingMode.SnapshotAtTrigger),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(tick: 7),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { target }, result.Value.Snapshot.Targets.ToArray());
        Assert.Equal(7, result.Value.Snapshot.CapturedTick);
        Assert.Equal(1, resolver.ResolveCount);
    }

    [Fact]
    public void ResolveForTrigger_ResolveAtExecutionPlan_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
        Assert.True(registry.Register(resolver).IsSuccess);

        Result<TargetResolution> result = registry.ResolveForTrigger(
            TargetTestData.Plan(bindingMode: TargetBindingMode.ResolveAtExecution),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, resolver.ResolveCount);
    }

    [Fact]
    public void ResolveForExecution_ResolveAtExecutionPlan_ReResolvesTargetSetChanges()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Ignore);
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        ObjectRef third = TargetTestData.Ref(3);
        List<ObjectRef> source = new() { first, second };
        StubTargetResolver resolver = new(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(new TargetSnapshot(
                wakeup.Signal.SimulationTick,
                source.ToArray(),
                string.Empty)));
        Assert.True(registry.Register(resolver).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(first);
        query.SetAlive(second);
        TargetQueryPlan plan = TargetTestData.Plan(
            maxTargets: 5,
            bindingMode: TargetBindingMode.ResolveAtExecution);
        RuleScope scope = TargetTestData.Scope();
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: 7);

        Result<TargetResolution> before = registry.ResolveForExecution(plan, scope, wakeup, 7, query);

        Assert.True(before.IsSuccess);
        Assert.Equal(new[] { first, second }, before.Value.Snapshot.Targets.ToArray());
        Assert.Equal(7, before.Value.Snapshot.CapturedTick);

        query.SetDead(first);
        query.SetAlive(third);
        source.Add(third);

        Result<TargetResolution> after = registry.ResolveForExecution(plan, scope, wakeup, 12, query);

        Assert.True(after.IsSuccess);
        Assert.Equal(new[] { second, third }, after.Value.Snapshot.Targets.ToArray());
        Assert.Equal(12, after.Value.Snapshot.CapturedTick);
        Assert.Equal(2, resolver.ResolveCount);
        RuleDiagnostic diagnostic = Assert.Single(after.Value.Diagnostics);
        Assert.Equal(TargetResolution.MissingTargetDiagnosticCode, diagnostic.Code);
    }

    [Fact]
    public void ResolveForExecution_SnapshotAtTriggerPlan_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
        Assert.True(registry.Register(resolver).IsSuccess);

        Result<TargetResolution> result = registry.ResolveForExecution(
            TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            8,
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, resolver.ResolveCount);
    }

    [Fact]
    public void ResolveForExecution_NegativeExecutionTick_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
        Assert.True(registry.Register(resolver).IsSuccess);

        Result<TargetResolution> result = registry.ResolveForExecution(
            TargetTestData.Plan(bindingMode: TargetBindingMode.ResolveAtExecution),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(tick: 0),
            -1,
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, resolver.ResolveCount);
    }

    [Fact]
    public void ResolveForExecution_ExecutionTickBeforeTriggerTick_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
        Assert.True(registry.Register(resolver).IsSuccess);

        Result<TargetResolution> result = registry.ResolveForExecution(
            TargetTestData.Plan(bindingMode: TargetBindingMode.ResolveAtExecution),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(tick: 7),
            6,
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, resolver.ResolveCount);
    }

    [Fact]
    public void ValidateSnapshotForExecution_AfterDestroy_KeepsTriggerSetWithoutAddingNewTargets()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Ignore);
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        ObjectRef third = TargetTestData.Ref(3);
        List<ObjectRef> source = new() { first, second };
        StubTargetResolver resolver = new(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(new TargetSnapshot(
                wakeup.Signal.SimulationTick,
                source.ToArray(),
                string.Empty)));
        Assert.True(registry.Register(resolver).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(first);
        query.SetAlive(second);
        TargetQueryPlan plan = TargetTestData.Plan(
            maxTargets: 5,
            bindingMode: TargetBindingMode.SnapshotAtTrigger);
        RuleScope scope = TargetTestData.Scope();
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: 7);
        Result<TargetResolution> trigger = registry.ResolveForTrigger(plan, scope, wakeup, query);
        Assert.True(trigger.IsSuccess);
        TargetSnapshot snapshot = trigger.Value.Snapshot;

        query.SetDead(first);
        query.SetAlive(third);
        source.Add(third);

        Result<TargetResolution> execution = registry.ValidateSnapshotForExecution(
            snapshot,
            plan,
            scope,
            wakeup,
            query);

        Assert.True(execution.IsSuccess);
        Assert.Equal(new[] { second }, execution.Value.Snapshot.Targets.ToArray());
        Assert.DoesNotContain(third, execution.Value.Snapshot.Targets);
        Assert.Equal(7, execution.Value.Snapshot.CapturedTick);
        Assert.Equal(snapshot.QueryPlanHash, execution.Value.Snapshot.QueryPlanHash);
        Assert.Equal(1, resolver.ResolveCount);
        Assert.Equal(new[] { first, second }, snapshot.Targets.ToArray());
        RuleDiagnostic diagnostic = Assert.Single(execution.Value.Diagnostics);
        Assert.Equal(TargetResolution.MissingTargetDiagnosticCode, diagnostic.Code);
    }

    [Fact]
    public void ValidateSnapshotForExecution_DestroyedTargetWithRejectPolicy_ReturnsNotFound()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Reject);
        ObjectRef target = TargetTestData.Ref(1);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            target)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(target);
        TargetQueryPlan plan = TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger);
        RuleScope scope = TargetTestData.Scope();
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: 7);
        Result<TargetResolution> trigger = registry.ResolveForTrigger(plan, scope, wakeup, query);
        Assert.True(trigger.IsSuccess);

        query.SetDead(target);

        Result<TargetResolution> execution = registry.ValidateSnapshotForExecution(
            trigger.Value.Snapshot,
            plan,
            scope,
            wakeup,
            query);

        Assert.False(execution.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, execution.Error.Code);
    }

    [Fact]
    public void ValidateSnapshotForExecution_ResolveAtExecutionPlan_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);
        TargetSnapshot snapshot = new(7, Array.Empty<ObjectRef>(), "sha256:any");

        Result<TargetResolution> result = registry.ValidateSnapshotForExecution(
            snapshot,
            TargetTestData.Plan(bindingMode: TargetBindingMode.ResolveAtExecution),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(tick: 7),
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateSnapshotForExecution_NullSnapshot_ReturnsInvalidArgument()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);

        Result<TargetResolution> result = registry.ValidateSnapshotForExecution(
            null,
            TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(tick: 7),
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateSnapshotForExecution_CapturedTickMismatch_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);
        TargetQueryPlan plan = TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger);
        RuleScope scope = TargetTestData.Scope();
        Result<TargetResolution> trigger = registry.ResolveForTrigger(
            plan,
            scope,
            TargetTestData.Wakeup(tick: 7),
            new FakeRuleQueryContext());
        Assert.True(trigger.IsSuccess);

        Result<TargetResolution> result = registry.ValidateSnapshotForExecution(
            trigger.Value.Snapshot,
            plan,
            scope,
            TargetTestData.Wakeup(tick: 8),
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateSnapshotForExecution_QueryPlanHashMismatch_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);
        TargetQueryPlan plan = TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger);
        RuleScope scope = TargetTestData.Scope();
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: 7);
        TargetSnapshot snapshot = new(7, Array.Empty<ObjectRef>(), "sha256:foreign");

        Result<TargetResolution> result = registry.ValidateSnapshotForExecution(
            snapshot,
            plan,
            scope,
            wakeup,
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateSnapshotForExecution_NullTargetList_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);
        TargetQueryPlan plan = TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger);
        RuleScope scope = TargetTestData.Scope();
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: 7);
        Result<TargetResolution> trigger = registry.ResolveForTrigger(plan, scope, wakeup, new FakeRuleQueryContext());
        Assert.True(trigger.IsSuccess);
        TargetSnapshot snapshot = trigger.Value.Snapshot with { Targets = null! };

        Result<TargetResolution> result = registry.ValidateSnapshotForExecution(
            snapshot,
            plan,
            scope,
            wakeup,
            new FakeRuleQueryContext());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }
}
