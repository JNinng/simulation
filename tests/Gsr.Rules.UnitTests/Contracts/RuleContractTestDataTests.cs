using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class RuleContractTestDataTests
{
    [Fact]
    public void CreateDefinition_DefaultFixture_ProducesStructurallyValidDefinition()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition();

        Assert.True(RuleDefinitionContractValidator.Validate(definition).IsSuccess);
    }

    [Fact]
    public void CreateInstance_DefaultFixture_ProducesStructurallyValidInstance()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance();

        Assert.True(RuleInstanceContractValidator.Validate(instance).IsSuccess);
    }
}

internal static class RuleContractTestData
{
    public const string DamageSchemaId = "gsr.combat.damage-resolved";
    public const string ActionKindIdValue = "gsr.agriculture.add-soil-amendment";
    public const string ActionSchemaId = "gsr.agriculture.add-soil-amendment";
    public const string ActionParameterSchemaId = "gsr.agriculture.add-soil-amendment";
    public const string StateSchemaId = "gsr.rule.fire-fertilizes-soil.state";
    public const string DefinitionHash = "sha256:rule-fixture";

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

    public static DefinitionRef DefinitionRef()
    {
        return new DefinitionRef(
            DefinitionId.Create("gsr.test", "fire-fertilizes-soil").Value,
            new DefinitionVersion(1, 0, 0),
            DefinitionHash);
    }

    public static RuleScope Scope(string scopeKey = "gsr.world")
        => new(RuleScopeKind.World, null, scopeKey);

    public static RuleExecutionBudget Budget(
        int maxInstructions = 96,
        int maxTargets = 12,
        int maxCommands = 12,
        int maxEvents = 24,
        ushort maxCausalDepth = 4,
        int maxActivationsPerWindow = 32)
    {
        return new RuleExecutionBudget(
            maxInstructions,
            maxTargets,
            maxCommands,
            maxEvents,
            maxCausalDepth,
            maxActivationsPerWindow);
    }

    public static RuleLifecyclePolicy Lifecycle()
    {
        return new RuleLifecyclePolicy(
            RuleLifecycleMode.Repeating,
            RuleRefreshPolicy.RefreshDuration,
            0,
            new TimeDuration(GameDomain, 100));
    }

    public static TriggerPlan TriggerPlan(byte payload = 7)
    {
        return new TriggerPlan(
            new TriggerKindId("gsr.events.event-type"),
            new SchemaId(DamageSchemaId),
            1,
            new byte[] { payload });
    }

    public static TargetQueryPlan TargetPlan()
    {
        return new TargetQueryPlan(
            new TargetResolverId("gsr.spatial.plots-within-radius-of-event-subject"),
            new SchemaId("gsr.spatial.query.plots"),
            1,
            new byte[] { 1, 2 },
            12,
            TargetBindingMode.SnapshotAtTrigger);
    }

    public static ActionNode ActionNode(byte payload = 9)
    {
        return new ActionNode(
            new ActionKindId(ActionKindIdValue),
            new SchemaId(ActionSchemaId),
            1,
            new byte[] { payload },
            new[]
            {
                new ActionParameterBinding(
                    "gsr.agriculture.input.damage-amount",
                    new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))),
            });
    }

    public static ConditionNode Condition()
    {
        return new CompareNode(
            new TriggerPayloadFieldNode(
                new SchemaId(DamageSchemaId),
                1,
                "gsr.combat.damage.type",
                RuleValueType.EnumId),
            ComparisonOperator.Equal,
            new EnumIdConstantNode("gsr.damage-type", "fire"));
    }

    public static RuleDefinition CreateDefinition()
    {
        return new RuleDefinition(
            DefinitionRef(),
            RuleScopeKind.World,
            new[] { TriggerPlan() },
            Condition(),
            TargetPlan(),
            new[] { ActionNode() },
            TargetBindingMode.SnapshotAtTrigger,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            Lifecycle(),
            RuleConflictPolicy.StablePriorityWinner,
            10,
            "gsr.test.group",
            Budget());
    }

    public static RuleInstanceRecord CreateInstance()
    {
        return new RuleInstanceRecord(
            Stable(10),
            DefinitionRef(),
            Scope(),
            RuleInstanceState.Active,
            5,
            new TimePoint(GameDomain, 500),
            6,
            new TimePoint(GameDomain, 600),
            2,
            3,
            new TimePoint(GameDomain, 700),
            new SchemaId(StateSchemaId),
            2,
            new byte[] { 1, 2, 3 },
            new[]
            {
                new OwnedResourceKey(Stable(10), "gsr.time.timer", Stable(20)),
            });
    }

    public static TriggerSignal Signal(
        string payloadSchema = DamageSchemaId,
        int payloadSchemaVersion = 1,
        long simulationTick = 7,
        byte[]? payload = null)
    {
        return new TriggerSignal(
            new TriggerKindId("gsr.events.event-type"),
            simulationTick,
            new TimePoint(GameDomain, simulationTick * 10),
            new EventId(Stable(30)),
            new SchemaId(payloadSchema),
            payloadSchemaVersion,
            payload ?? new byte[] { 4, 5, 6 },
            CreateObjectRef(3),
            new CausalityId(Stable(40)));
    }

    public static TriggerPayloadSchemaDefinition TriggerSchema()
    {
        return new TriggerPayloadSchemaDefinition(
            new SchemaId(DamageSchemaId),
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition("gsr.combat.damage.type", RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.amount-applied", RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.target", RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.internal", RuleValueType.Boolean, false),
            });
    }

    public static TriggerPayloadSchemaRegistry CreateTriggerRegistry()
    {
        TriggerPayloadSchemaRegistry registry = new();
        Assert.True(registry.Register(TriggerSchema()).IsSuccess);
        return registry;
    }

    public static ActionParameterSchemaDefinition ActionSchema()
    {
        return new ActionParameterSchemaDefinition(
            new ActionKindId(ActionKindIdValue),
            new SchemaId(ActionParameterSchemaId),
            1,
            new[]
            {
                new ActionParameterDefinition("gsr.agriculture.input.damage-amount", RuleValueType.Fixed64, true),
                new ActionParameterDefinition("gsr.agriculture.input.plot", RuleValueType.ObjectRef, true),
                new ActionParameterDefinition("gsr.agriculture.input.note", RuleValueType.StringId, false),
            });
    }

    public static ActionParameterSchemaRegistry CreateActionRegistry()
    {
        ActionParameterSchemaRegistry registry = new();
        Assert.True(registry.Register(ActionSchema()).IsSuccess);
        return registry;
    }
}
