using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetQueryPlanValidationTests
{
    [Fact]
    public void Resolve_NullPlan_ReturnsInvalidArgument()
    {
        Fixture fixture = Fixture.Create();

        Result<TargetResolution> result = fixture.Registry.Resolve(
            null!,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, fixture.Resolver.ResolveCount);
    }

    [Fact]
    public void Resolve_NullScope_ReturnsInvalidArgument()
    {
        Fixture fixture = Fixture.Create();

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            null!,
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Resolve_NullWakeup_ReturnsInvalidArgument()
    {
        Fixture fixture = Fixture.Create();

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            null!,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Resolve_NullQuery_ReturnsInvalidArgument()
    {
        Fixture fixture = Fixture.Create();

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("gsr test")]
    public void Resolve_InvalidResolverIdentifier_ReturnsValidationFailed(string resolverId)
    {
        Fixture fixture = Fixture.Create();
        TargetQueryPlan plan = TargetTestData.Plan(resolver: resolverId);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, fixture.Resolver.ResolveCount);
    }

    [Fact]
    public void Resolve_EmptySchemaIdentifier_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        TargetQueryPlan plan = TargetTestData.Plan(schema: " ");

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Resolve_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        Fixture fixture = Fixture.Create();
        TargetQueryPlan plan = TargetTestData.Plan(schemaVersion: schemaVersion);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Resolve_NonPositiveMaxTargets_ReturnsValidationFailed(int maxTargets)
    {
        Fixture fixture = Fixture.Create();
        TargetQueryPlan plan = TargetTestData.Plan(maxTargets: maxTargets);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_MaxTargetsAboveConfiguredBudget_ReturnsBudgetExceeded()
    {
        Fixture fixture = Fixture.Create(maximumTargetBudget: 4);
        TargetQueryPlan plan = TargetTestData.Plan(maxTargets: 5);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(0, fixture.Resolver.ResolveCount);
    }

    [Fact]
    public void Resolve_MaxTargetsAtConfiguredBudget_Succeeds()
    {
        Fixture fixture = Fixture.Create(maximumTargetBudget: 4);
        TargetQueryPlan plan = TargetTestData.Plan(maxTargets: 4);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Snapshot.Targets);
    }

    [Fact]
    public void Resolve_ParametersExceedBound_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create(maximumParameterBytes: 4);
        TargetQueryPlan plan = TargetTestData.Plan(parameters: new byte[] { 1, 2, 3, 4, 5 });

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, fixture.Resolver.ResolveCount);
    }

    [Fact]
    public void Resolve_ParametersAtBound_ReturnsSuccess()
    {
        Fixture fixture = Fixture.Create(maximumParameterBytes: 4);
        TargetQueryPlan plan = TargetTestData.Plan(parameters: new byte[] { 1, 2, 3, 4 });

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Resolve_UndefinedBindingMode_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        TargetQueryPlan plan = TargetTestData.Plan(bindingMode: (TargetBindingMode)99);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            plan,
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_UndefinedScopeKind_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        RuleScope scope = TargetTestData.Scope(kind: (RuleScopeKind)99);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_EmptyScopeKey_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        RuleScope scope = TargetTestData.Scope(scopeKey: " ");

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_DefaultScopeAnchor_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        ObjectRef invalidAnchor = default;
        RuleScope scope = TargetTestData.Scope(anchor: invalidAnchor);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(),
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_EmptyWakeupInstanceId_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        RuleWakeup wakeup = new(default, TargetTestData.Signal());

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            wakeup,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_NullTriggerSignal_ReturnsInvalidArgument()
    {
        Fixture fixture = Fixture.Create();
        RuleWakeup wakeup = new(TargetTestData.Stable(10), null!);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            wakeup,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Resolve_EmptyTriggerSignalKind_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        RuleWakeup wakeup = TargetTestData.Wakeup(kind: " ");

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            wakeup,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_NegativeSignalTick_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        RuleWakeup wakeup = TargetTestData.Wakeup(tick: -1);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            wakeup,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_DefaultTriggerSubject_ReturnsValidationFailed()
    {
        Fixture fixture = Fixture.Create();
        ObjectRef invalidSubject = default;
        RuleWakeup wakeup = TargetTestData.Wakeup(subject: invalidSubject);

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            wakeup,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Resolve_ScopeAnchorAndSubjectDifferentWorlds_ReturnsWrongWorld()
    {
        Fixture fixture = Fixture.Create();
        RuleScope scope = TargetTestData.Scope(anchor: TargetTestData.Ref(1));
        RuleWakeup wakeup = TargetTestData.Wakeup(
            subject: TargetTestData.Ref(2, world: TargetTestData.OtherWorld));

        Result<TargetResolution> result = fixture.Registry.Resolve(
            TargetTestData.Plan(),
            scope,
            wakeup,
            fixture.Query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
        Assert.Equal(0, fixture.Resolver.ResolveCount);
    }

    private sealed record Fixture(
        TargetResolverRegistry Registry,
        StubTargetResolver Resolver,
        FakeRuleQueryContext Query)
    {
        public static Fixture Create(int maximumTargetBudget = 64, int maximumParameterBytes = 1024)
        {
            TargetResolverRegistry registry = TargetTestData.Registry(
                maximumTargetBudget: maximumTargetBudget,
                maximumParameterBytes: maximumParameterBytes);
            StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
            Assert.True(registry.Register(resolver).IsSuccess);
            return new Fixture(registry, resolver, new FakeRuleQueryContext());
        }
    }
}
