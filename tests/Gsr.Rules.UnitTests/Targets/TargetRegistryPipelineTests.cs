using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetRegistryPipelineTests
{
    [Fact]
    public void Resolve_ResolverReturnsUnsortedDuplicates_ReturnsCanonicalSortedDeduplicatedTargets()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        ObjectRef third = TargetTestData.Ref(3);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            third,
            first,
            second,
            first,
            third)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(first);
        query.SetAlive(second);
        query.SetAlive(third);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { first, second, third }, result.Value.Snapshot.Targets.ToArray());
        Assert.Empty(result.Value.Diagnostics);
        Assert.Equal(new[] { first, second, third }, query.IsAliveCalls.ToArray());
    }

    [Fact]
    public void Resolve_TargetsShareStableIdWithDifferentKinds_UsesOrdinalKindTieBreak()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef plot = TargetTestData.Ref(5, TargetTestData.PlotKind);
        ObjectRef entity = TargetTestData.Ref(5, TargetTestData.EntityKind);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            plot,
            entity)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(plot);
        query.SetAlive(entity);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { entity, plot }, result.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void Resolve_ResolverReturnsDeadTargetWithRejectPolicy_ReturnsNotFound()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Reject);
        ObjectRef alive = TargetTestData.Ref(1);
        ObjectRef dead = TargetTestData.Ref(2);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            dead,
            alive)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(alive);
        query.SetDead(dead);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_MultipleDeadTargetsWithRejectPolicy_ReportsCanonicalFirstMissing()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Reject);
        ObjectRef missingHigh = TargetTestData.Ref(3);
        ObjectRef missingLow = TargetTestData.Ref(1);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            missingHigh,
            missingLow)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetDead(missingHigh);
        query.SetDead(missingLow);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Contains("StableId=(1,2)", result.Error.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_ResolverReturnsDeadTargetWithIgnorePolicy_DropsDeadTargetWithDiagnostic()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Ignore);
        ObjectRef aliveFirst = TargetTestData.Ref(1);
        ObjectRef dead = TargetTestData.Ref(2);
        ObjectRef aliveThird = TargetTestData.Ref(3);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            dead,
            aliveThird,
            aliveFirst)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(aliveFirst);
        query.SetDead(dead);
        query.SetAlive(aliveThird);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { aliveFirst, aliveThird }, result.Value.Snapshot.Targets.ToArray());
        RuleDiagnostic diagnostic = Assert.Single(result.Value.Diagnostics);
        Assert.Equal(TargetResolution.MissingTargetDiagnosticCode, diagnostic.Code);
        Assert.False(diagnostic.IsError);
        Assert.Equal("/targets", diagnostic.JsonPointer);
        Assert.Contains("StableId=(2,3)", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_ResolverReturnsCrossWorldTargetWithContextWorld_ReturnsWrongWorld()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef anchor = TargetTestData.Ref(1);
        ObjectRef foreignTarget = TargetTestData.Ref(2, world: TargetTestData.OtherWorld);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            foreignTarget)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);
        query.SetAlive(foreignTarget);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Resolve_ResolverReturnsTargetsFromMultipleWorldsWithoutContextWorld_ReturnsWrongWorld()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef local = TargetTestData.Ref(1);
        ObjectRef foreign = TargetTestData.Ref(2, world: TargetTestData.OtherWorld);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            foreign,
            local)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(local);
        query.SetAlive(foreign);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Resolve_MultipleCrossWorldTargets_ErrorIsDeterministicAcrossResolverOrder()
    {
        ObjectRef local = TargetTestData.Ref(1);
        ObjectRef foreignLow = TargetTestData.Ref(2, world: TargetTestData.OtherWorld);
        ObjectRef foreignHigh = TargetTestData.Ref(3, world: TargetTestData.OtherWorld);
        TargetResolverRegistry firstRegistry = TargetTestData.Registry();
        TargetResolverRegistry secondRegistry = TargetTestData.Registry();
        Assert.True(firstRegistry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            foreignHigh,
            foreignLow)).IsSuccess);
        Assert.True(secondRegistry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            foreignLow,
            foreignHigh)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(local);
        query.SetAlive(foreignLow);
        query.SetAlive(foreignHigh);

        Result<TargetResolution> first = firstRegistry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(anchor: local),
            TargetTestData.Wakeup(),
            query);
        Result<TargetResolution> second = secondRegistry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(anchor: local),
            TargetTestData.Wakeup(),
            query);

        Assert.False(first.IsSuccess);
        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, first.Error.Code);
        Assert.Equal(first.Error, second.Error);
    }

    [Fact]
    public void Resolve_ResolverReturnsUnregisteredKind_ReturnsValidationFailedEvenWithIgnorePolicy()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(
            TargetMissingPolicy.Ignore,
            kinds: TargetTestData.EntityKind);
        ObjectRef plot = TargetTestData.Ref(1, TargetTestData.PlotKind);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            plot)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(plot);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_ResolverReturnsDefaultObjectRef_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Ignore);
        ObjectRef invalid = default;
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            invalid)).IsSuccess);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_ResolverReturnsNullSnapshot_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(null!))).IsSuccess);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_ResolverReturnsNullTargetList_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(
                new TargetSnapshot(wakeup.Signal.SimulationTick, null!, string.Empty)))).IsSuccess);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_ResolverReturnsFailure_PropagatesError()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        GsrError expected = new(ErrorCode.DomainRejected, "Target query denied.", "Policy=domain.");
        Assert.True(registry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Failure(expected))).IsSuccess);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public void Resolve_ResolverReturnsFailureWithoutErrorCode_ReturnsInternalError()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Failure(
                new GsrError(ErrorCode.None, "No error code.")))).IsSuccess);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Contains(TargetTestData.ResolverId, result.Error.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_ResolverReturnsMismatchedQueryPlanHash_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(
                new TargetSnapshot(wakeup.Signal.SimulationTick, Array.Empty<ObjectRef>(), "sha256:foreign"))))
            .IsSuccess);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_ResolverReturnsMatchingCanonicalQueryPlanHash_IsAccepted()
    {
        string expectedHash;
        {
            TargetResolverRegistry firstRegistry = TargetTestData.Registry();
            Assert.True(firstRegistry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);
            Result<TargetResolution> baseline = firstRegistry.Resolve(
                TargetTestData.Plan(),
                TargetTestData.Scope(),
                TargetTestData.Wakeup(),
                new FakeRuleQueryContext());
            Assert.True(baseline.IsSuccess);
            expectedHash = baseline.Value.Snapshot.QueryPlanHash;
        }

        TargetResolverRegistry secondRegistry = TargetTestData.Registry();
        Assert.True(secondRegistry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(
                new TargetSnapshot(wakeup.Signal.SimulationTick, Array.Empty<ObjectRef>(), expectedHash))))
            .IsSuccess);

        Result<TargetResolution> result = secondRegistry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            new FakeRuleQueryContext());

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedHash, result.Value.Snapshot.QueryPlanHash);
    }

    [Fact]
    public void Resolve_ResolverReturnsDifferentCapturedTick_RegistryStampsSignalTick()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(new StubTargetResolver(
            TargetTestData.ResolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(
                new TargetSnapshot(999, Array.Empty<ObjectRef>(), string.Empty)))).IsSuccess);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(tick: 7),
            new FakeRuleQueryContext());

        Assert.True(result.IsSuccess);
        Assert.Equal(7, result.Value.Snapshot.CapturedTick);
    }

    [Fact]
    public void Resolve_MaxTargetsEqualTargetCount_DoesNotTruncateOrDiagnose()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            second,
            first)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(first);
        query.SetAlive(second);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(maxTargets: 2),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { first, second }, result.Value.Snapshot.Targets.ToArray());
        Assert.Empty(result.Value.Diagnostics);
        Assert.False(result.Value.WasTruncated);
    }

    [Fact]
    public void Resolve_MaxTargetsGreaterThanTargetCount_ReturnsAllTargetsWithoutDiagnostic()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            first,
            second)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(first);
        query.SetAlive(second);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(maxTargets: 10),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { first, second }, result.Value.Snapshot.Targets.ToArray());
        Assert.Empty(result.Value.Diagnostics);
    }

    [Fact]
    public void Resolve_MaxTargetsLessThanTargetCount_TruncatesWithDeterministicDiagnostic()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef[] targets = Enumerable.Range(1, 5)
            .Select(static seed => TargetTestData.Ref((ulong)seed))
            .ToArray();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            targets[4],
            targets[3],
            targets[2],
            targets[1],
            targets[0])).IsSuccess);
        FakeRuleQueryContext query = new();
        foreach (ObjectRef target in targets)
        {
            query.SetAlive(target);
        }

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(maxTargets: 3),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { targets[0], targets[1], targets[2] }, result.Value.Snapshot.Targets.ToArray());
        Assert.True(result.Value.WasTruncated);
        RuleDiagnostic diagnostic = Assert.Single(result.Value.Diagnostics);
        Assert.Equal(TargetResolution.TruncatedDiagnosticCode, diagnostic.Code);
        Assert.False(diagnostic.IsError);
        Assert.Equal("/targets", diagnostic.JsonPointer);
        Assert.Contains("truncated to 3 of 5", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_TruncationResult_IsDeterministicAcrossResolverOrder()
    {
        ObjectRef[] targets = Enumerable.Range(1, 5)
            .Select(static seed => TargetTestData.Ref((ulong)seed))
            .ToArray();
        TargetResolverRegistry firstRegistry = TargetTestData.Registry();
        TargetResolverRegistry secondRegistry = TargetTestData.Registry();
        Assert.True(firstRegistry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            targets[0],
            targets[1],
            targets[2],
            targets[3],
            targets[4])).IsSuccess);
        Assert.True(secondRegistry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            targets[4],
            targets[3],
            targets[2],
            targets[1],
            targets[0])).IsSuccess);
        FakeRuleQueryContext query = new();
        foreach (ObjectRef target in targets)
        {
            query.SetAlive(target);
        }

        Result<TargetResolution> first = firstRegistry.Resolve(
            TargetTestData.Plan(maxTargets: 2),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);
        Result<TargetResolution> second = secondRegistry.Resolve(
            TargetTestData.Plan(maxTargets: 2),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.Equal(new[] { targets[0], targets[1] }, first.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void Resolve_ValidRequest_PreservesPlanScopeWakeupInputs()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef anchor = TargetTestData.Ref(1);
        ObjectRef subject = TargetTestData.Ref(2);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(
            TargetTestData.ResolverId,
            anchor,
            subject)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);
        query.SetAlive(subject);
        TargetQueryPlan plan = TargetTestData.Plan(parameters: new byte[] { 1, 2 });
        RuleScope scope = TargetTestData.Scope(anchor: anchor);
        RuleWakeup wakeup = TargetTestData.Wakeup(subject: subject);
        TargetQueryPlan expectedPlan = plan;
        RuleScope expectedScope = scope;
        RuleWakeup expectedWakeup = wakeup;

        Result<TargetResolution> result = registry.Resolve(plan, scope, wakeup, query);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedPlan, plan);
        Assert.Equal(expectedScope, scope);
        Assert.Equal(expectedWakeup, wakeup);
        Assert.Equal(new byte[] { 1, 2 }, plan.Parameters.ToArray());
    }

    [Fact]
    public void Resolve_ResolverImplementsSemanticOrdering_UsesSemanticOrderWithCanonicalTieBreak()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        ObjectRef low = TargetTestData.Ref(1);
        ObjectRef plotTie = TargetTestData.Ref(2, TargetTestData.PlotKind);
        ObjectRef entityTie = TargetTestData.Ref(2, TargetTestData.EntityKind);
        ObjectRef high = TargetTestData.Ref(3);
        SemanticOrderResolver resolver = new(
            TargetTestData.ResolverId,
            low,
            plotTie,
            entityTie,
            high);
        Assert.True(registry.Register(resolver).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(low);
        query.SetAlive(plotTie);
        query.SetAlive(entityTie);
        query.SetAlive(high);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { high, entityTie, plotTie, low },
            result.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void Resolve_QueryIsAliveReturnsStaleHandleWithRejectPolicy_ReturnsStaleHandle()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Reject);
        ObjectRef target = TargetTestData.Ref(1);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId, target)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetIsAliveResult(
            target,
            Result<bool>.Failure(new GsrError(ErrorCode.StaleHandle, "Stale handle.")));

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Resolve_QueryIsAliveReturnsInternalError_PropagatesInternalError()
    {
        TargetResolverRegistry registry = TargetTestData.Registry(TargetMissingPolicy.Ignore);
        ObjectRef target = TargetTestData.Ref(1);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId, target)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetIsAliveResult(
            target,
            Result<bool>.Failure(new GsrError(ErrorCode.InternalError, "Query failed.")));

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
    }

    private sealed class SemanticOrderResolver : ITargetResolver, ITargetResolverOrderComparer
    {
        private readonly ObjectRef[] _targets;

        public SemanticOrderResolver(string resolverId, params ObjectRef[] targets)
        {
            ResolverKindId = new TargetResolverId(resolverId);
            _targets = targets.ToArray();
        }

        public TargetResolverId ResolverKindId { get; }

        public Result<TargetSnapshot> Resolve(
            in TargetQueryPlan plan,
            in RuleScope scope,
            in RuleWakeup wakeup,
            IRuleQueryContext query)
        {
            return Result<TargetSnapshot>.Success(new TargetSnapshot(
                wakeup.Signal.SimulationTick,
                _targets,
                string.Empty));
        }

        public int CompareTargets(
            ObjectRef left,
            ObjectRef right,
            in TargetQueryPlan plan,
            in RuleScope scope,
            in RuleWakeup wakeup,
            IRuleQueryContext query)
        {
            return right.Id.CompareTo(left.Id);
        }
    }
}
