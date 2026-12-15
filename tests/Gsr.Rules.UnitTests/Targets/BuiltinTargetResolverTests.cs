using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class BuiltinTargetResolverTests
{
    [Fact]
    public void BuiltinResolvers_RegisterExplicitly_ExposeStableKindIdentifiers()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();

        Assert.True(registry.Register(new ScopeAnchorTargetResolver()).IsSuccess);
        Assert.True(registry.Register(new TriggerSubjectTargetResolver()).IsSuccess);
        Assert.True(registry.Register(new SelfTargetResolver()).IsSuccess);

        Assert.Equal(
            new[] { TargetResolverKinds.ScopeAnchor, TargetResolverKinds.Self, TargetResolverKinds.TriggerSubject },
            registry.ResolverIds.Select(static id => id.Value).ToArray());
        Assert.Equal(
            new TargetResolverId(TargetResolverKinds.ScopeAnchor),
            new ScopeAnchorTargetResolver().ResolverKindId);
        Assert.Equal(
            new TargetResolverId(TargetResolverKinds.TriggerSubject),
            new TriggerSubjectTargetResolver().ResolverKindId);
        Assert.Equal(
            new TargetResolverId(TargetResolverKinds.Self),
            new SelfTargetResolver().ResolverKindId);
    }

    [Fact]
    public void ScopeAnchorResolver_ValidAnchor_ResolvesAnchorAsSingleTarget()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef anchor = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(tick: 12),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { anchor }, result.Value.Snapshot.Targets.ToArray());
        Assert.Equal(12, result.Value.Snapshot.CapturedTick);
        Assert.StartsWith("sha256:", result.Value.Snapshot.QueryPlanHash, StringComparison.Ordinal);
        Assert.Equal(new[] { anchor }, query.IsAliveCalls.ToArray());
        Assert.Empty(result.Value.Diagnostics);
    }

    [Fact]
    public void ScopeAnchorResolver_DirectValidInputs_ReturnsCanonicalSnapshot()
    {
        ObjectRef anchor = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);
        TargetQueryPlan plan = TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor);
        RuleScope scope = TargetTestData.Scope(anchor: anchor);
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: 12);

        Result<TargetSnapshot> result = new ScopeAnchorTargetResolver().Resolve(plan, scope, wakeup, query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { anchor }, result.Value.Targets.ToArray());
        Assert.Equal(12, result.Value.CapturedTick);
        Assert.StartsWith("sha256:", result.Value.QueryPlanHash, StringComparison.Ordinal);
    }

    [Fact]
    public void ScopeAnchorResolver_DirectPlanResolverMismatch_ReturnsValidationFailed()
    {
        ObjectRef anchor = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);

        Result<TargetSnapshot> result = new ScopeAnchorTargetResolver().Resolve(
            TargetTestData.Plan(resolver: TargetTestData.ResolverId),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ScopeAnchorResolver_MissingAnchor_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry();
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ScopeAnchorResolver_DefaultAnchorReference_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef invalid = default;
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor),
            TargetTestData.Scope(anchor: invalid),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ScopeAnchorResolver_UnregisteredAnchorKind_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry(kinds: TargetTestData.EntityKind);
        ObjectRef anchor = TargetTestData.Ref(1, TargetTestData.PlotKind);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ScopeAnchorResolver_DeadAnchorWithRejectPolicy_ReturnsNotFound()
    {
        TargetResolverRegistry registry = CreateRegistry(TargetMissingPolicy.Reject);
        ObjectRef anchor = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetDead(anchor);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ScopeAnchorResolver_DeadAnchorWithIgnorePolicy_DropsTargetWithDiagnostic()
    {
        TargetResolverRegistry registry = CreateRegistry(TargetMissingPolicy.Ignore);
        ObjectRef anchor = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetDead(anchor);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.ScopeAnchor),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Snapshot.Targets);
        RuleDiagnostic diagnostic = Assert.Single(result.Value.Diagnostics);
        Assert.Equal(TargetResolution.MissingTargetDiagnosticCode, diagnostic.Code);
        Assert.False(diagnostic.IsError);
    }

    [Fact]
    public void TriggerSubjectResolver_ValidSubject_ResolvesSubjectAsSingleTarget()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef subject = TargetTestData.Ref(2);
        FakeRuleQueryContext query = new();
        query.SetAlive(subject);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.TriggerSubject),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(subject: subject, tick: 15),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { subject }, result.Value.Snapshot.Targets.ToArray());
        Assert.Equal(15, result.Value.Snapshot.CapturedTick);
        Assert.Equal(new[] { subject }, query.IsAliveCalls.ToArray());
    }

    [Fact]
    public void TriggerSubjectResolver_MissingSubject_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry();
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.TriggerSubject),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void TriggerSubjectResolver_DefaultSubjectReference_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef invalid = default;
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.TriggerSubject),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(subject: invalid),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void TriggerSubjectResolver_UnregisteredSubjectKind_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry(kinds: TargetTestData.EntityKind);
        ObjectRef subject = TargetTestData.Ref(2, TargetTestData.PlotKind);
        FakeRuleQueryContext query = new();
        query.SetAlive(subject);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.TriggerSubject),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(subject: subject),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void TriggerSubjectResolver_SubjectDifferentWorldFromAnchor_ReturnsWrongWorld()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef anchor = TargetTestData.Ref(1);
        ObjectRef subject = TargetTestData.Ref(2, world: TargetTestData.OtherWorld);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.TriggerSubject),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(subject: subject),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void TriggerSubjectResolver_DeadSubjectWithIgnorePolicy_DropsTargetWithDiagnostic()
    {
        TargetResolverRegistry registry = CreateRegistry(TargetMissingPolicy.Ignore);
        ObjectRef subject = TargetTestData.Ref(2);
        FakeRuleQueryContext query = new();
        query.SetDead(subject);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.TriggerSubject),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(subject: subject),
            query);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Snapshot.Targets);
        RuleDiagnostic diagnostic = Assert.Single(result.Value.Diagnostics);
        Assert.Equal(TargetResolution.MissingTargetDiagnosticCode, diagnostic.Code);
    }

    [Fact]
    public void SelfResolver_BothAnchorAndSubject_ResolvesAnchorOnly()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef anchor = TargetTestData.Ref(1);
        ObjectRef subject = TargetTestData.Ref(2);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);
        query.SetAlive(subject);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.Self),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(subject: subject),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { anchor }, result.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void SelfResolver_NoAnchorWithSubject_ResolvesSubject()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef subject = TargetTestData.Ref(2);
        FakeRuleQueryContext query = new();
        query.SetAlive(subject);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.Self),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(subject: subject),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { subject }, result.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void SelfResolver_AnchorOnly_ResolvesAnchor()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef anchor = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetAlive(anchor);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.Self),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { anchor }, result.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void SelfResolver_NeitherAnchorNorSubject_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = CreateRegistry();
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.Self),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void SelfResolver_AnchorAndSubjectDifferentWorlds_ReturnsWrongWorld()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef anchor = TargetTestData.Ref(1);
        ObjectRef subject = TargetTestData.Ref(2, world: TargetTestData.OtherWorld);
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.Self),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup(subject: subject),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void SelfResolver_AnchorEqualsSubject_ReturnsSingleDeduplicatedTarget()
    {
        TargetResolverRegistry registry = CreateRegistry();
        ObjectRef target = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetAlive(target);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(resolver: TargetResolverKinds.Self),
            TargetTestData.Scope(anchor: target),
            TargetTestData.Wakeup(subject: target),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { target }, result.Value.Snapshot.Targets.ToArray());
    }

    private static TargetResolverRegistry CreateRegistry(
        TargetMissingPolicy missingPolicy = TargetMissingPolicy.Reject,
        params ObjectKindId[] kinds)
    {
        TargetResolverRegistry registry = TargetTestData.Registry(
            missingPolicy: missingPolicy,
            kinds: kinds);
        Assert.True(registry.Register(new ScopeAnchorTargetResolver()).IsSuccess);
        Assert.True(registry.Register(new TriggerSubjectTargetResolver()).IsSuccess);
        Assert.True(registry.Register(new SelfTargetResolver()).IsSuccess);
        return registry;
    }
}
