using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetTestSupportTests
{
    [Fact]
    public void DefaultFixture_ValidPlanScopeWakeupAndContext_ResolvesThroughRegistry()
    {
        TargetResolverRegistry registry = new(TargetTestData.Options());
        ObjectRef target = TargetTestData.Ref(1);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId, target)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(target);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { target }, result.Value.Snapshot.Targets.ToArray());
    }
}

internal static class TargetTestData
{
    public const string ResolverId = "gsr.test.resolver";
    public const string ScopeKey = "gsr.test.scope";
    public const string SchemaIdValue = "gsr.test.targets";
    public const string PayloadSchemaIdValue = "gsr.test.payload";
    public const string ExplicitTriggerKind = "gsr.rule.explicit";

    public static readonly WorldId World = new(0x11, 0x22);
    public static readonly WorldId OtherWorld = new(0x33, 0x44);
    public static readonly TimeDomainId GameDomain = new("gsr.time.game");
    public static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.test.entity").Value;
    public static readonly ObjectKindId PlotKind = ObjectKindId.Create("gsr.test.plot").Value;

    public static StableId Stable(ulong seed) => new(seed, seed + 1);

    public static ObjectRef Ref(
        ulong seed,
        ObjectKindId? kind = null,
        WorldId? world = null)
    {
        return ObjectRef.Create(world ?? World, kind ?? EntityKind, Stable(seed)).Value;
    }

    public static TargetQueryPlan Plan(
        string resolver = ResolverId,
        string schema = SchemaIdValue,
        int schemaVersion = 1,
        byte[]? parameters = null,
        int maxTargets = 4,
        TargetBindingMode bindingMode = TargetBindingMode.SnapshotAtTrigger)
    {
        return new TargetQueryPlan(
            new TargetResolverId(resolver),
            new SchemaId(schema),
            schemaVersion,
            parameters ?? Array.Empty<byte>(),
            maxTargets,
            bindingMode);
    }

    public static RuleScope Scope(
        RuleScopeKind kind = RuleScopeKind.Entity,
        ObjectRef? anchor = null,
        string scopeKey = ScopeKey)
    {
        return new RuleScope(kind, anchor, scopeKey);
    }

    public static TriggerSignal Signal(
        long tick = 7,
        ObjectRef? subject = null,
        string kind = ExplicitTriggerKind,
        string payloadSchema = PayloadSchemaIdValue,
        int payloadSchemaVersion = 1,
        byte[]? payload = null,
        TimePoint? time = null,
        EventId? eventId = null,
        ulong causalitySeed = 40)
    {
        return new TriggerSignal(
            new TriggerKindId(kind),
            tick,
            time,
            eventId,
            new SchemaId(payloadSchema),
            payloadSchemaVersion,
            payload ?? Array.Empty<byte>(),
            subject,
            new CausalityId(Stable(causalitySeed)));
    }

    public static RuleWakeup Wakeup(
        ObjectRef? subject = null,
        long tick = 7,
        ulong instanceSeed = 10,
        string kind = ExplicitTriggerKind,
        string payloadSchema = PayloadSchemaIdValue,
        int payloadSchemaVersion = 1,
        byte[]? payload = null,
        TimePoint? time = null,
        EventId? eventId = null,
        ulong causalitySeed = 40)
    {
        return new RuleWakeup(
            Stable(instanceSeed),
            Signal(
                tick,
                subject,
                kind,
                payloadSchema,
                payloadSchemaVersion,
                payload,
                time,
                eventId,
                causalitySeed));
    }

    public static TargetResolverOptions Options(
        TargetMissingPolicy missingPolicy = TargetMissingPolicy.Reject,
        int maximumTargetBudget = 64,
        int maximumParameterBytes = 1024,
        params ObjectKindId[] kinds)
    {
        HashSet<ObjectKindId> registeredKinds = kinds.Length == 0
            ? new HashSet<ObjectKindId> { EntityKind, PlotKind }
            : new HashSet<ObjectKindId>(kinds);
        return new TargetResolverOptions
        {
            MaximumTargetBudget = maximumTargetBudget,
            MaximumParameterBytes = maximumParameterBytes,
            MissingPolicy = missingPolicy,
            RegisteredKinds = registeredKinds,
        };
    }

    public static TargetResolverRegistry Registry(
        TargetMissingPolicy missingPolicy = TargetMissingPolicy.Reject,
        int maximumTargetBudget = 64,
        int maximumParameterBytes = 1024,
        params ObjectKindId[] kinds)
    {
        return new TargetResolverRegistry(Options(
            missingPolicy,
            maximumTargetBudget,
            maximumParameterBytes,
            kinds));
    }
}

internal sealed class FakeRuleQueryContext : IRuleQueryContext
{
    private readonly object _sync = new();
    private readonly HashSet<ObjectRef> _alive = new();
    private readonly Dictionary<ObjectRef, Result<bool>> _overrides = new();
    private readonly List<ObjectRef> _calls = new();

    public IReadOnlyList<ObjectRef> IsAliveCalls
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_calls.ToArray());
            }
        }
    }

    public void SetAlive(ObjectRef target)
    {
        lock (_sync)
        {
            _overrides.Remove(target);
            _alive.Add(target);
        }
    }

    public void SetDead(ObjectRef target)
    {
        lock (_sync)
        {
            _overrides.Remove(target);
            _alive.Remove(target);
        }
    }

    public void SetIsAliveResult(ObjectRef target, Result<bool> result)
    {
        lock (_sync)
        {
            _overrides[target] = result;
        }
    }

    public Result<bool> IsAlive(ObjectRef target)
    {
        lock (_sync)
        {
            _calls.Add(target);
            if (_overrides.TryGetValue(target, out Result<bool> overridden))
            {
                return overridden;
            }

            return Result<bool>.Success(_alive.Contains(target));
        }
    }

    public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
        => Unconfigured<Fixed64>();

    public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
        => Unconfigured<Fixed64>();

    public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
        => Unconfigured<long>();

    public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
        => Unconfigured<bool>();

    public Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
        => Unconfigured<RuleValue>();

    private static Result<T> Unconfigured<T>()
        => Result<T>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Fake rule query context is unconfigured for this query."));
}

internal sealed class StubTargetResolver : ITargetResolver
{
    private readonly Func<TargetQueryPlan, RuleScope, RuleWakeup, IRuleQueryContext, Result<TargetSnapshot>>
        _handler;
    private int _resolveCount;

    public StubTargetResolver(
        string resolverId,
        Func<TargetQueryPlan, RuleScope, RuleWakeup, IRuleQueryContext, Result<TargetSnapshot>> handler)
    {
        ResolverKindId = new TargetResolverId(resolverId);
        _handler = handler;
    }

    public TargetResolverId ResolverKindId { get; }

    public int ResolveCount => Volatile.Read(ref _resolveCount);

    public static StubTargetResolver ForTargets(string resolverId, params ObjectRef[] targets)
    {
        ObjectRef[] copy = targets.ToArray();
        return new StubTargetResolver(
            resolverId,
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(new TargetSnapshot(
                wakeup.Signal.SimulationTick,
                copy,
                string.Empty)));
    }

    public Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Interlocked.Increment(ref _resolveCount);
        return _handler(plan, scope, wakeup, query);
    }
}
