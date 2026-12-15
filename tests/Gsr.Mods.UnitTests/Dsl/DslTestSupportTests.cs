using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Mods.Dsl;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Xunit;

namespace Gsr.Mods.UnitTests.Dsl;

internal static class DslTestSupport
{
    public const string ModId = "example.mod";
    public const string TriggerKind = "gsr.events.event-type";
    public const string TriggerSchema = "gsr.combat.damage-resolved";
    public const string ActionKind = "gsr.agriculture.add-soil-amendment";
    public const string ActionSchema = "gsr.agriculture.add-soil-amendment";
    public const string ResolverId = "gsr.spatial.plots-within-radius-of-event-subject";
    public const string TargetSchema = "gsr.spatial.query.plots";
    public const string DamageTypeField = "gsr.combat.damage.type";
    public const string DamageAmountField = "gsr.combat.damage.amount-applied";
    public const string DamageSourceField = "gsr.combat.damage.source";
    public const string ParameterDamageAmount = "gsr.agriculture.input.damage-amount";
    public const string ParameterDamageSource = "gsr.agriculture.input.damage-source";
    public const string ParameterPlot = "gsr.agriculture.input.plot";
    public const string Capability = "action.gsr.agriculture.add-soil-amendment";
    public const string HostAuthority = "host";
    public const string ContentHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    public static readonly WorldId World = new(0x1111, 0x2222);
    public static readonly StableId RuleInstance = new(0x3333, 0x4444);
    public static readonly CausalityId Causality = new(new StableId(0x5555, 0x6666));

    public const string DefaultConditionJson =
        """{"op":"compare","left":{"op":"read_trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.amount-applied","resultType":"Fixed64"},"comparison":"greater_than","right":{"op":"fixed64_constant","raw":0}}""";

    public const string DefaultInputsJson =
        """{"gsr.agriculture.input.damage-amount":{"from":"trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.amount-applied","resultType":"Fixed64"},"gsr.agriculture.input.damage-source":{"from":"trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.source","resultType":"ObjectRef"},"gsr.agriculture.input.plot":{"from":"target_object"}}""";

    private const string DocumentTemplate = """
{
  "id": "rule-one",
  "namespace": "example.mod",
  "version": "1.0.0",
  "trustLevel": "L1",
  "scopePolicy": "World",
  "triggers": [
    {
      "kind": "gsr.events.event-type",
      "schema": "gsr.combat.damage-resolved",
      "schemaVersion": 1
    }
  ],
  "condition": __CONDITION__,
  "targets": {
    "resolver": "gsr.spatial.plots-within-radius-of-event-subject",
    "schema": "gsr.spatial.query.plots",
    "schemaVersion": 1,
    "maxTargets": 4,
    "binding": "SnapshotAtTrigger"
  },
  "actions": [
    {
      "kind": "gsr.agriculture.add-soil-amendment",
      "schema": "gsr.agriculture.add-soil-amendment",
      "schemaVersion": 1,
      "inputs": __INPUTS__
    }
  ],
  "targetBinding": "SnapshotAtTrigger",
  "removalPolicy": "RemoveOwnedState",
  "lifecycle": {
    "mode": "Repeating"
  },
  "budget": {
    "maxInstructions": 64,
    "maxTargets": 8,
    "maxCommands": 8,
    "maxEvents": 8,
    "maxCausalDepth": 4,
    "maxActivationsPerWindow": 16
  }__EXTRA__
}
""";

    public const string RichDocumentJson = """
{
  "id": "fire-fertilizes-soil",
  "namespace": "example.mod",
  "version": "1.0.0",
  "trustLevel": "L1",
  "scopePolicy": "World",
  "triggers": [
    {
      "kind": "gsr.events.event-type",
      "schema": "gsr.combat.damage-resolved",
      "schemaVersion": 1,
      "parameters": {
        "eventType": "gsr.combat.damage-resolved"
      }
    }
  ],
  "condition": {
    "op": "and",
    "children": [
      {
        "op": "compare",
        "left": {
          "op": "read_trigger_field",
          "schema": "gsr.combat.damage-resolved",
          "schemaVersion": 1,
          "field": "gsr.combat.damage.type",
          "resultType": "EnumId"
        },
        "comparison": "equal",
        "right": {
          "op": "enum_constant",
          "enumNamespace": "gsr.damage-type",
          "value": "fire"
        }
      },
      {
        "op": "compare",
        "left": {
          "op": "read_trigger_field",
          "schema": "gsr.combat.damage-resolved",
          "schemaVersion": 1,
          "field": "gsr.combat.damage.amount-applied",
          "resultType": "Fixed64"
        },
        "comparison": "greater_than",
        "right": {
          "op": "fixed64_constant",
          "raw": 0
        }
      }
    ]
  },
  "targets": {
    "resolver": "gsr.spatial.plots-within-radius-of-event-subject",
    "schema": "gsr.spatial.query.plots",
    "schemaVersion": 1,
    "parameters": {
      "radiusQuantized": 3000
    },
    "maxTargets": 12,
    "binding": "SnapshotAtTrigger"
  },
  "actions": [
    {
      "kind": "gsr.agriculture.add-soil-amendment",
      "schema": "gsr.agriculture.add-soil-amendment",
      "schemaVersion": 1,
      "parameters": {
        "amountPerAppliedDamage": 0.025,
        "maximumPerPlot": 2.0
      },
      "capability": "action.gsr.agriculture.add-soil-amendment",
      "inputs": {
        "gsr.agriculture.input.damage-amount": {
          "from": "trigger_field",
          "schema": "gsr.combat.damage-resolved",
          "schemaVersion": 1,
          "field": "gsr.combat.damage.amount-applied",
          "resultType": "Fixed64"
        },
        "gsr.agriculture.input.damage-source": {
          "from": "trigger_field",
          "schema": "gsr.combat.damage-resolved",
          "schemaVersion": 1,
          "field": "gsr.combat.damage.source",
          "resultType": "ObjectRef"
        },
        "gsr.agriculture.input.plot": {
          "from": "target_object"
        }
      }
    }
  ],
  "targetBinding": "SnapshotAtTrigger",
  "removalPolicy": "RemoveOwnedState",
  "lifecycle": {
    "mode": "Repeating",
    "refreshPolicy": "KeepExisting",
    "maximumActivations": 0
  },
  "conflictPolicy": "StablePriorityWinner",
  "priority": 10,
  "conflictGroup": "gsr.test.group",
  "budget": {
    "maxInstructions": 96,
    "maxTargets": 12,
    "maxCommands": 12,
    "maxEvents": 24,
    "maxCausalDepth": 4,
    "maxActivationsPerWindow": 32
  },
  "requiredCapabilities": [
    "action.gsr.agriculture.add-soil-amendment"
  ]
}
""";

    public static string CreateDocumentJson(
        string conditionJson = DefaultConditionJson,
        string inputsJson = DefaultInputsJson,
        string extraRoot = "")
    {
        return DocumentTemplate
            .Replace("__CONDITION__", conditionJson, StringComparison.Ordinal)
            .Replace("__INPUTS__", inputsJson, StringComparison.Ordinal)
            .Replace("__EXTRA__", extraRoot, StringComparison.Ordinal);
    }

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    public static RuleDslParser CreateParser(RuleDslParserLimits? limits = null)
        => new(limits ?? RuleDslParserLimits.Default);

    public static RuleDslParseResult Parse(string json, RuleDslParserLimits? limits = null)
        => CreateParser(limits).Parse(Utf8(json));

    public static TriggerPayloadSchemaRegistry CreateTriggerSchemas(int schemaVersion = 1)
    {
        TriggerPayloadSchemaRegistry registry = new();
        Result<Unit> result = registry.Register(new TriggerPayloadSchemaDefinition(
            new SchemaId(TriggerSchema),
            schemaVersion,
            new[]
            {
                new TriggerPayloadFieldDefinition(DamageTypeField, RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition(DamageAmountField, RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(DamageSourceField, RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.internal", RuleValueType.Int64, false),
            }));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("Trigger schema fixture registration failed.");
        }

        return registry;
    }

    public static ActionParameterSchemaRegistry CreateActionSchemas(
        IReadOnlyList<ActionParameterDefinition>? parameters = null,
        int schemaVersion = 1)
    {
        ActionParameterSchemaRegistry registry = new();
        Result<Unit> result = registry.Register(new ActionParameterSchemaDefinition(
            new ActionKindId(ActionKind),
            new SchemaId(ActionSchema),
            schemaVersion,
            parameters ?? new[]
            {
                new ActionParameterDefinition(ParameterDamageAmount, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(ParameterDamageSource, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition(ParameterPlot, RuleValueType.ObjectRef, true),
            }));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("Action schema fixture registration failed.");
        }

        return registry;
    }

    public static ModManifest CreateManifest(
        ModTrustLevel trustLevel = ModTrustLevel.L1Rules,
        IReadOnlyList<string>? requestedCapabilities = null,
        string modId = ModId)
    {
        return new ModManifest(
            modId,
            "1.0.0",
            ">=1.0.0 <2.0.0",
            trustLevel,
            Array.Empty<ModDependency>(),
            requestedCapabilities ?? new[] { Capability },
            ContentHash,
            new[] { new SchemaId("example.mod.schema") });
    }

    public static ModHostCapabilityPolicy CreatePolicy(
        IEnumerable<string>? known = null,
        IEnumerable<CapabilityGrant>? grants = null,
        string hostAuthorityId = HostAuthority)
        => new(known, grants, hostAuthorityId);

    public static ModHostCapabilityPolicy GrantedPolicy()
    {
        return CreatePolicy(
            new[] { Capability },
            new[] { new CapabilityGrant(Capability, true, HostAuthority) });
    }

    public static ModHostCapabilityPolicy DeniedPolicy()
    {
        return CreatePolicy(
            new[] { Capability },
            new[] { new CapabilityGrant(Capability, false, HostAuthority) });
    }

    public static ModHostCapabilityPolicy UnknownCapabilityPolicy()
        => CreatePolicy(Array.Empty<string>(), Array.Empty<CapabilityGrant>());

    public static RuleDslCompiler CreateCompiler(
        IEnumerable<TriggerKindId>? registeredTriggers = null,
        IEnumerable<ActionKindId>? registeredActions = null,
        IEnumerable<TargetResolverId>? registeredResolvers = null,
        ModHostCapabilityPolicy? policy = null,
        IRuleCompiler? ruleCompiler = null,
        ITriggerPayloadSchemaRegistry? triggerSchemas = null,
        IActionParameterSchemaRegistry? actionSchemas = null,
        int maximumInstructionBudget = 256,
        int maximumTargetBudget = 32)
    {
        return new RuleDslCompiler(
            ruleCompiler ?? new RuleCompiler(),
            triggerSchemas ?? CreateTriggerSchemas(),
            actionSchemas ?? CreateActionSchemas(),
            registeredTriggers ?? new[] { new TriggerKindId(TriggerKind) },
            registeredActions ?? new[] { new ActionKindId(ActionKind) },
            registeredResolvers ?? new[] { new TargetResolverId(ResolverId) },
            policy ?? GrantedPolicy(),
            maximumInstructionBudget,
            maximumTargetBudget);
    }

    public static RuleDslCompileResult CompileValid(
        string? json = null,
        ModManifest? manifest = null,
        RuleDslCompiler? compiler = null)
    {
        return (compiler ?? CreateCompiler()).Compile(
            Utf8(json ?? CreateDocumentJson()),
            manifest ?? CreateManifest());
    }

    public static ObjectRef CreateObjectRef(ulong seed = 1)
    {
        return ObjectRef.Create(
            World,
            ObjectKindId.Create("gsr.test.entity").Value,
            new StableId(seed, seed + 1)).Value;
    }

    public static ActionNode CreateActionNode(
        int schemaVersion = 1,
        byte[]? parameters = null,
        IReadOnlyList<ActionParameterBinding>? inputs = null)
    {
        return new ActionNode(
            new ActionKindId(ActionKind),
            new SchemaId(ActionSchema),
            schemaVersion,
            parameters ?? Encoding.UTF8.GetBytes("{}"),
            inputs ?? Array.Empty<ActionParameterBinding>());
    }

    public static IReadOnlyList<ResolvedActionParameter> CreateResolvedInputs(ObjectRef? target = null)
    {
        ObjectRef reference = target ?? CreateObjectRef();
        return new[]
        {
            new ResolvedActionParameter(ParameterDamageAmount, new Fixed64RuleValue(new Fixed64(1L << 32))),
            new ResolvedActionParameter(ParameterDamageSource, new ObjectRefRuleValue(reference)),
            new ResolvedActionParameter(ParameterPlot, new ObjectRefRuleValue(reference)),
        };
    }

    public static RuleActionExecutionContext CreateActionContext(
        ObjectRef? target = null,
        StableId? ruleInstanceId = null,
        CausalityId? causality = null,
        int actionOrdinal = 0,
        long simulationTick = 10)
    {
        ObjectRef targetRef = target ?? CreateObjectRef();
        RuleScope scope = new(RuleScopeKind.World, null, "world");
        TriggerSignal signal = new(
            new TriggerKindId(TriggerKind),
            simulationTick,
            null,
            null,
            new SchemaId(TriggerSchema),
            1,
            Array.Empty<byte>(),
            targetRef,
            causality ?? Causality);
        return new RuleActionExecutionContext(
            World,
            simulationTick,
            ruleInstanceId ?? RuleInstance,
            actionOrdinal,
            scope,
            targetRef,
            signal,
            new FakeRuleQueryContext(),
            causality ?? Causality);
    }

    public static RuleBudgetContext CreateBudget(
        int instructions = 8,
        int targets = 8,
        int commands = 8,
        int events = 8)
    {
        return new RuleBudgetContext(new RuleExecutionBudget(
            instructions,
            targets,
            commands,
            events,
            4,
            16));
    }

    public static CapabilityContext CreateCapabilityContext(
        RuleBudgetContext? budget = null,
        IEnumerable<CapabilityGrant>? grants = null,
        IEnumerable<string>? known = null,
        string modId = ModId)
    {
        Result<CapabilityContext> result = CapabilityContext.Create(
            modId,
            RuleInstance,
            Causality,
            budget ?? CreateBudget(),
            grants ?? new[] { new CapabilityGrant(Capability, true, HostAuthority) },
            known ?? new[] { Capability },
            HostAuthority);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(
                "Capability context fixture creation failed: " + result.Error.Message);
        }

        return result.Value;
    }

    public static TestCommand CreateCommand(ulong idSeed = 1, string schema = ActionSchema, int version = 1)
    {
        return new TestCommand(new CommandId(new StableId(idSeed, idSeed + 100)), new SchemaId(schema), version);
    }
}

internal sealed class FakeRuleQueryContext : IRuleQueryContext
{
    public Result<bool> IsAlive(ObjectRef target)
        => Result<bool>.Failure(new GsrError(ErrorCode.NotFound, "Query fixture is not implemented."));

    public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
        => Result<Fixed64>.Failure(new GsrError(ErrorCode.NotFound, "Query fixture is not implemented."));

    public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
        => Result<Fixed64>.Failure(new GsrError(ErrorCode.NotFound, "Query fixture is not implemented."));

    public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
        => Result<long>.Failure(new GsrError(ErrorCode.NotFound, "Query fixture is not implemented."));

    public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
        => Result<bool>.Failure(new GsrError(ErrorCode.NotFound, "Query fixture is not implemented."));

    public Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
        => Result<RuleValue>.Failure(new GsrError(ErrorCode.NotFound, "Query fixture is not implemented."));
}

internal sealed class DelegateRuleCompiler : IRuleCompiler
{
    private readonly Func<RuleDefinition, RuleCompileContext, RuleCompileResult>? _onCompile;

    public DelegateRuleCompiler(Func<RuleDefinition, RuleCompileContext, RuleCompileResult>? onCompile = null)
    {
        _onCompile = onCompile;
    }

    public int CompileCount { get; private set; }

    public RuleDefinition? LastDefinition { get; private set; }

    public RuleCompileContext? LastContext { get; private set; }

    public RuleCompileResult Compile(RuleDefinition definition, RuleCompileContext context)
    {
        CompileCount++;
        LastDefinition = definition;
        LastContext = context;
        return _onCompile is null
            ? new RuleCompileResult(
                null,
                new[] { new RuleDiagnostic("FAKE_NO_PLAN", "No plan configured.", "/", true) })
            : _onCompile(definition, context);
    }
}

internal sealed class TestCommand : ICommand
{
    public TestCommand(CommandId id, SchemaId schema, int schemaVersion)
    {
        Id = id;
        Schema = schema;
        SchemaVersion = schemaVersion;
    }

    public CommandId Id { get; }

    public SchemaId Schema { get; }

    public int SchemaVersion { get; }
}

internal sealed class FakeActionProvider : IRuleActionProvider
{
    private readonly Func<
        ReadOnlyMemory<byte>,
        IReadOnlyList<ResolvedActionParameter>,
        RuleActionExecutionContext,
        Result<IReadOnlyList<ICommand>>>? _build;

    public FakeActionProvider(
        ActionKindId? kind = null,
        SchemaId? schema = null,
        int schemaVersion = 1,
        Func<
            ReadOnlyMemory<byte>,
            IReadOnlyList<ResolvedActionParameter>,
            RuleActionExecutionContext,
            Result<IReadOnlyList<ICommand>>>? build = null)
    {
        KindId = kind ?? new ActionKindId(DslTestSupport.ActionKind);
        Schema = schema ?? new SchemaId(DslTestSupport.ActionSchema);
        SchemaVersion = schemaVersion;
        _build = build;
    }

    public ActionKindId KindId { get; }

    public SchemaId Schema { get; }

    public int SchemaVersion { get; }

    public int CallCount { get; private set; }

    public byte[]? LastParameters { get; private set; }

    public IReadOnlyList<ResolvedActionParameter>? LastInputs { get; private set; }

    public RuleActionExecutionContext? LastContext { get; private set; }

    public Result<IReadOnlyList<ICommand>> BuildCommands(
        ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        in RuleActionExecutionContext context)
    {
        CallCount++;
        LastParameters = parameters.ToArray();
        LastInputs = inputs;
        LastContext = context;
        return _build is null
            ? Result<IReadOnlyList<ICommand>>.Success(Array.Empty<ICommand>())
            : _build(parameters, inputs, context);
    }
}

internal sealed class RecordingProposalSink : ICommandProposalSink
{
    public List<ICommand> Added { get; } = new();

    public int AddCalls { get; private set; }

    public GsrError? Failure { get; set; }

    public int? FailOnAddCall { get; set; }

    public Result<Unit> Add(ICommand command)
    {
        AddCalls++;
        if (Failure is { } failure && (FailOnAddCall is null || FailOnAddCall == AddCalls))
        {
            return Result<Unit>.Failure(failure);
        }

        Added.Add(command);
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class RecordingCapabilitySink : ICapabilityCommandSink
{
    public List<ICommand> Added { get; } = new();

    public int BatchCalls { get; private set; }

    public GsrError? Failure { get; set; }

    public Result<Unit> AddBatch(IReadOnlyList<ICommand> commands)
    {
        BatchCalls++;
        if (Failure is { } failure)
        {
            return Result<Unit>.Failure(failure);
        }

        if (commands is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Command batch is null."));
        }

        Added.AddRange(commands);
        return Result<Unit>.Success(Unit.Value);
    }
}

public sealed class DslFixtureTests
{
    [Fact]
    public void CreateCompiler_DefaultFixture_CompilesValidDocument()
    {
        RuleDslCompileResult result = DslTestSupport.CompileValid();

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Plan);
        Assert.Empty(result.Diagnostics);
    }
}
