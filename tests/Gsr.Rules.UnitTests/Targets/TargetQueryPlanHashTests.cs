using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetQueryPlanHashTests
{
    [Fact]
    public void Resolve_FixedInputs_ProducesStableLowercaseSha256Hash()
    {
        TargetResolverRegistry registry = CreateRegistry();
        Result<TargetResolution> first = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            new FakeRuleQueryContext());
        Result<TargetResolution> second = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            new FakeRuleQueryContext());

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Matches("^sha256:[0-9a-f]{64}$", first.Value.Snapshot.QueryPlanHash);
        Assert.Equal(first.Value.Snapshot.QueryPlanHash, second.Value.Snapshot.QueryPlanHash);
    }

    [Fact]
    public void Resolve_KnownFixture_MatchesGoldenPlanHash()
    {
        TargetResolverRegistry registry = CreateRegistry();

        string hash = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        Assert.Equal("sha256:0a08aa87d76c76ef5f605f3865aefa428d7dd563d1433d2634b58db06d36e8e2", hash);
    }

    [Fact]
    public void Resolve_DifferentResolverIdentifier_ChangesHash()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets("gsr.test.resolver.a")).IsSuccess);
        Assert.True(registry.Register(StubTargetResolver.ForTargets("gsr.test.resolver.b")).IsSuccess);

        string first = ResolveHash(
            registry,
            TargetTestData.Plan(resolver: "gsr.test.resolver.a"),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        string second = ResolveHash(
            registry,
            TargetTestData.Plan(resolver: "gsr.test.resolver.b"),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Resolve_DifferentSchemaOrVersion_ChangesHash()
    {
        TargetResolverRegistry registry = CreateRegistry();
        string baseline = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        string differentSchema = ResolveHash(
            registry,
            TargetTestData.Plan(schema: "gsr.test.other-targets"),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        string differentVersion = ResolveHash(
            registry,
            TargetTestData.Plan(schemaVersion: 2),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        Assert.NotEqual(baseline, differentSchema);
        Assert.NotEqual(baseline, differentVersion);
        Assert.NotEqual(differentSchema, differentVersion);
    }

    [Fact]
    public void Resolve_DifferentParameters_ChangesHash()
    {
        TargetResolverRegistry registry = CreateRegistry();
        string baseline = ResolveHash(
            registry,
            TargetTestData.Plan(parameters: new byte[] { 1, 2 }),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        string differentValue = ResolveHash(
            registry,
            TargetTestData.Plan(parameters: new byte[] { 1, 3 }),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        string differentLength = ResolveHash(
            registry,
            TargetTestData.Plan(parameters: new byte[] { 1, 2, 0 }),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        Assert.NotEqual(baseline, differentValue);
        Assert.NotEqual(baseline, differentLength);
        Assert.NotEqual(differentValue, differentLength);
    }

    [Fact]
    public void Resolve_DifferentMaxTargets_ChangesHash()
    {
        TargetResolverRegistry registry = CreateRegistry();

        string baseline = ResolveHash(
            registry,
            TargetTestData.Plan(maxTargets: 4),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        string different = ResolveHash(
            registry,
            TargetTestData.Plan(maxTargets: 5),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        Assert.NotEqual(baseline, different);
    }

    [Fact]
    public void Resolve_DifferentBindingMode_ChangesHash()
    {
        TargetResolverRegistry registry = CreateRegistry();

        string snapshot = ResolveHash(
            registry,
            TargetTestData.Plan(bindingMode: TargetBindingMode.SnapshotAtTrigger),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        string execution = ResolveHash(
            registry,
            TargetTestData.Plan(bindingMode: TargetBindingMode.ResolveAtExecution),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());

        Assert.NotEqual(snapshot, execution);
    }

    [Fact]
    public void Resolve_DifferentScopeInputs_ChangeHash()
    {
        TargetResolverRegistry registry = CreateRegistry();
        string baseline = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        ObjectRef anchor = TargetTestData.Ref(1);

        string differentKind = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(kind: RuleScopeKind.Team),
            TargetTestData.Wakeup());
        string differentKey = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(scopeKey: "gsr.test.other-scope"),
            TargetTestData.Wakeup());
        string withAnchor = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(anchor: anchor),
            TargetTestData.Wakeup());
        string withDifferentAnchor = ResolveHash(
            registry,
            TargetTestData.Plan(),
            TargetTestData.Scope(anchor: TargetTestData.Ref(2)),
            TargetTestData.Wakeup());

        Assert.NotEqual(baseline, differentKind);
        Assert.NotEqual(baseline, differentKey);
        Assert.NotEqual(baseline, withAnchor);
        Assert.NotEqual(withAnchor, withDifferentAnchor);
    }

    [Fact]
    public void Resolve_DifferentWakeupInputs_ChangeHash()
    {
        TargetResolverRegistry registry = CreateRegistry();
        RuleScope scope = TargetTestData.Scope();
        string baseline = ResolveHash(registry, TargetTestData.Plan(), scope, TargetTestData.Wakeup());
        ObjectRef subject = TargetTestData.Ref(2);

        string differentInstance = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(instanceSeed: 11));
        string withSubject = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(subject: subject));
        string differentTick = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(tick: 8));
        string differentKind = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(kind: "gsr.test.other-trigger"));
        string differentPayload = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(payload: new byte[] { 9 }));
        string differentCausality = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(causalitySeed: 41));
        string differentTime = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(time: new TimePoint(TargetTestData.GameDomain, 70)));
        string differentEvent = ResolveHash(
            registry,
            TargetTestData.Plan(),
            scope,
            TargetTestData.Wakeup(eventId: new EventId(TargetTestData.Stable(30))));

        Assert.NotEqual(baseline, differentInstance);
        Assert.NotEqual(baseline, withSubject);
        Assert.NotEqual(baseline, differentTick);
        Assert.NotEqual(baseline, differentKind);
        Assert.NotEqual(baseline, differentPayload);
        Assert.NotEqual(baseline, differentCausality);
        Assert.NotEqual(baseline, differentTime);
        Assert.NotEqual(baseline, differentEvent);
    }

    [Fact]
    public void Resolve_TargetCollectionOrderChanged_KeepsSameHashAndCanonicalTargets()
    {
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        FakeRuleQueryContext query = new();
        query.SetAlive(first);
        query.SetAlive(second);
        TargetResolverRegistry forwardRegistry = TargetTestData.Registry();
        TargetResolverRegistry reverseRegistry = TargetTestData.Registry();
        Assert.True(forwardRegistry.Register(
            StubTargetResolver.ForTargets(TargetTestData.ResolverId, first, second)).IsSuccess);
        Assert.True(reverseRegistry.Register(
            StubTargetResolver.ForTargets(TargetTestData.ResolverId, second, first)).IsSuccess);

        Result<TargetResolution> forward = forwardRegistry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);
        Result<TargetResolution> reverse = reverseRegistry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(forward.IsSuccess);
        Assert.True(reverse.IsSuccess);
        Assert.Equal(forward.Value.Snapshot.QueryPlanHash, reverse.Value.Snapshot.QueryPlanHash);
        Assert.Equal(forward.Value.Snapshot.Targets.ToArray(), reverse.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void Resolve_DifferentValidTargetSets_KeepSameQueryPlanHash()
    {
        ObjectRef target = TargetTestData.Ref(1);
        FakeRuleQueryContext query = new();
        query.SetAlive(target);
        TargetResolverRegistry emptyRegistry = CreateRegistry();
        TargetResolverRegistry populatedRegistry = TargetTestData.Registry();
        Assert.True(populatedRegistry.Register(
            StubTargetResolver.ForTargets(TargetTestData.ResolverId, target)).IsSuccess);

        string emptyHash = ResolveHash(
            emptyRegistry,
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup());
        string populatedHash = ResolveHash(
            populatedRegistry,
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.Equal(emptyHash, populatedHash);
    }

    private static TargetResolverRegistry CreateRegistry()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId)).IsSuccess);
        return registry;
    }

    private static string ResolveHash(
        TargetResolverRegistry registry,
        TargetQueryPlan plan,
        RuleScope scope,
        RuleWakeup wakeup,
        FakeRuleQueryContext? query = null)
    {
        Result<TargetResolution> result = registry.Resolve(
            plan,
            scope,
            wakeup,
            query ?? new FakeRuleQueryContext());
        Assert.True(result.IsSuccess);
        return result.Value.Snapshot.QueryPlanHash;
    }
}
