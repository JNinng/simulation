using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Triggers;

public sealed class TriggerTestSupportTests
{
    [Fact]
    public void TestFixture_DefaultInstance_PassesContractValidation()
    {
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(TriggerTestData.Stable(1));

        Assert.True(RuleInstanceContractValidator.Validate(instance).IsSuccess);
    }
}

internal static class TriggerTestData
{
    public const string EventSchemaId = "gsr.combat.damage-resolved";
    public const string DefaultDefinitionHash = "sha256:rule-fixture";

    public static readonly WorldId World = new(0x11, 0x22);
    public static readonly TimeDomainId GameDomain = new("gsr.time.game");

    public static StableId Stable(ulong seed) => new(seed, seed + 1);

    public static ObjectRef CreateObjectRef(ulong seed = 1)
    {
        return ObjectRef.Create(
            World,
            ObjectKindId.Create("gsr.test.entity").Value,
            Stable(seed)).Value;
    }

    public static DefinitionRef DefinitionRef(
        string name = "fire-fertilizes-soil",
        string hash = DefaultDefinitionHash)
    {
        return new DefinitionRef(
            DefinitionId.Create("gsr.test", name).Value,
            new DefinitionVersion(1, 0, 0),
            hash);
    }

    public static RuleScope Scope(string scopeKey = "gsr.world")
    {
        return new RuleScope(RuleScopeKind.World, null, scopeKey);
    }

    public static RuleInstanceRecord CreateInstance(
        StableId instanceId,
        RuleInstanceState state = RuleInstanceState.Active,
        DefinitionRef? definition = null,
        IReadOnlyList<OwnedResourceKey>? ownedResources = null)
    {
        return new RuleInstanceRecord(
            instanceId,
            definition ?? DefinitionRef(),
            Scope(),
            state,
            5,
            new TimePoint(GameDomain, 500),
            6,
            new TimePoint(GameDomain, 600),
            1,
            2,
            new TimePoint(GameDomain, 700),
            new SchemaId("gsr.rule.state"),
            1,
            new byte[] { 1, 2, 3 },
            ownedResources ?? Array.Empty<OwnedResourceKey>());
    }

    public static RuleDefinition CreateDefinition(
        DefinitionRef definition,
        params TriggerPlan[] triggers)
    {
        return new RuleDefinition(
            definition,
            RuleScopeKind.World,
            triggers,
            new BooleanConstantNode(true),
            new TargetQueryPlan(
                new TargetResolverId("gsr.test.resolver"),
                new SchemaId("gsr.test.targets"),
                1,
                ReadOnlyMemory<byte>.Empty,
                4,
                TargetBindingMode.SnapshotAtTrigger),
            Array.Empty<ActionNode>(),
            TargetBindingMode.SnapshotAtTrigger,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            new RuleLifecyclePolicy(
                RuleLifecycleMode.Repeating,
                RuleRefreshPolicy.KeepExisting,
                0,
                null),
            RuleConflictPolicy.StablePriorityWinner,
            10,
            "gsr.test.group",
            new RuleExecutionBudget(16, 4, 4, 4, 4, 8));
    }

    public static TriggerPlan EventPlan(
        string schemaId = EventSchemaId,
        int schemaVersion = 1,
        string kindValue = RuleTriggerKinds.EventType,
        byte[]? parameters = null)
    {
        return RuleTriggerPlans.Event(
            new TriggerKindId(kindValue),
            new SchemaId(schemaId),
            schemaVersion,
            parameters ?? Array.Empty<byte>());
    }

    public static TriggerSubscription Subscription(TriggerPlan plan, string stableKey)
    {
        return new TriggerSubscription(plan, stableKey);
    }

    public static TriggerSignal EventSignal(
        string schemaId = EventSchemaId,
        int schemaVersion = 1,
        string kindValue = RuleTriggerKinds.EventType,
        long simulationTick = 7,
        byte[]? payload = null,
        EventId? eventId = null)
    {
        return RuleTriggerSignals.Event(
            new TriggerKindId(kindValue),
            simulationTick,
            new TimePoint(GameDomain, simulationTick * 10),
            eventId ?? new EventId(Stable(30)),
            new SchemaId(schemaId),
            schemaVersion,
            payload ?? new byte[] { 4, 5, 6 },
            CreateObjectRef(3),
            new CausalityId(Stable(40)));
    }

    public static string TriggerSubscriptionKey(int ordinal, TriggerPlan plan)
    {
        Result<string> result = RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(ordinal, plan);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    public static OwnedResourceKey SubscriptionResourceKey(
        StableId ownerInstanceId,
        string stableSubscriptionKey)
    {
        Result<OwnedResourceKey> result =
            RuleOwnedResourceKeys.CreateSubscriptionKey(ownerInstanceId, stableSubscriptionKey);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    public static RuleInstanceRecord CreateInstanceWithDefinitionTriggers(
        StableId instanceId,
        DefinitionRef definition,
        RuleInstanceState state,
        params TriggerPlan[] triggers)
    {
        List<OwnedResourceKey> resources = new();
        for (int ordinal = 0; ordinal < triggers.Length; ordinal++)
        {
            string stableKey = TriggerSubscriptionKey(ordinal, triggers[ordinal]);
            resources.Add(SubscriptionResourceKey(instanceId, stableKey));
        }

        return CreateInstance(instanceId, state, definition, resources);
    }
}

internal sealed class FakeDefinitionProvider : IDefinitionProvider
{
    private readonly Dictionary<DefinitionId, DefinitionRef> _active = new();
    private readonly Dictionary<DefinitionRef, DefinitionRecord> _records = new();

    public void SetActive(DefinitionRef reference)
    {
        _active[reference.Id] = reference;
        _records[reference] = new DefinitionRecord(
            reference,
            new SchemaId("gsr.test.definition"),
            1,
            "gsr.test",
            true,
            ReadOnlyMemory<byte>.Empty);
    }

    public Result<DefinitionRecord> Get(DefinitionRef reference)
    {
        return _records.TryGetValue(reference, out DefinitionRecord? record)
            ? Result<DefinitionRecord>.Success(record)
            : Result<DefinitionRecord>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Definition record is not registered."));
    }

    public Result<DefinitionRef> Resolve(DefinitionId id)
    {
        return _active.TryGetValue(id, out DefinitionRef reference)
            ? Result<DefinitionRef>.Success(reference)
            : Result<DefinitionRef>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Active definition is not registered."));
    }

    public IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix)
    {
        List<DefinitionRef> result = new();
        foreach (DefinitionRef reference in _active.Values)
        {
            string identity = reference.Id.Namespace + "." + reference.Id.Name;
            if (identity.StartsWith(namespacedPrefix, StringComparison.Ordinal))
            {
                result.Add(reference);
            }
        }

        result.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        return Array.AsReadOnly(result.ToArray());
    }
}

internal sealed class FakeRuleDefinitionLookup : IRuleDefinitionLookup
{
    private readonly Dictionary<DefinitionRef, RuleDefinition> _definitions = new();

    public void Add(RuleDefinition definition)
    {
        _definitions[definition.Definition] = definition;
    }

    public Result<RuleDefinition> Get(DefinitionRef definition)
    {
        return _definitions.TryGetValue(definition, out RuleDefinition? value)
            ? Result<RuleDefinition>.Success(value)
            : Result<RuleDefinition>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Rule definition is not registered."));
    }
}

internal sealed class RecordingOwnedResourceCleaner : IRuleOwnedResourceCleaner
{
    private readonly HashSet<OwnedResourceKey> _failingKeys = new();

    public List<OwnedResourceKey> RemovedKeys { get; } = new();

    public void FailOn(OwnedResourceKey key)
    {
        _failingKeys.Add(key);
    }

    public void ClearFailures()
    {
        _failingKeys.Clear();
    }

    public Result<Unit> Remove(OwnedResourceKey key)
    {
        if (_failingKeys.Contains(key))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Injected owned resource cleanup failure."));
        }

        RemovedKeys.Add(key);
        return Result<Unit>.Success(Unit.Value);
    }
}
