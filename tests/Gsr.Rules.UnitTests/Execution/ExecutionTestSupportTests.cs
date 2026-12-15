using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Targets;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class ExecutionTestSupportTests
{
    [Fact]
    public void DefaultHarness_DefaultDefinitionAndInstance_EvaluatesSuccessfully()
    {
        EvaluationHarness harness = new();
        RuleEvaluator evaluator = harness.CreateEvaluator();
        TriggerSignal signal = ExecutionTestData.Signal();
        RuleWakeup wakeup = new(harness.Instance.InstanceId, signal);
        RuleEvaluationContext context = ExecutionTestData.Context(harness.Query);

        RuleEvaluationResult result = evaluator.Evaluate(harness.Instance.InstanceId, wakeup, context);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Single(result.Commands);
    }
}

internal static class ExecutionTestData
{
    public const string PayloadSchemaId = "gsr.test.trigger";
    public const string ActionKindIdValue = "gsr.test.action";
    public const string ActionSchemaIdValue = "gsr.test.action";
    public const string CommandSchemaIdValue = "gsr.test.command";
    public const string TargetSchemaIdValue = "gsr.test.targets";
    public const string ScopeKey = "gsr.test.scope";
    public const string DefinitionHash = "sha256:test-definition";
    public const string DefaultPlanHash = "sha256:test-plan";
    public const string StateSchemaIdValue = "gsr.test.state";

    public const string FieldType = "gsr.test.field.type";
    public const string FieldAmount = "gsr.test.field.amount";
    public const string FieldSource = "gsr.test.field.source";
    public const string FieldFlag = "gsr.test.field.flag";
    public const string FieldText = "gsr.test.field.text";
    public const string FieldInternal = "gsr.test.field.internal";

    public const string ParamAmount = "gsr.test.param.amount";
    public const string ParamRef = "gsr.test.param.ref";
    public const string ParamNote = "gsr.test.param.note";
    public const string ParamTrait = "gsr.test.param.trait";
    public const string ParamAnchorRef = "gsr.test.param.anchor-ref";
    public const string ParamSubjectRef = "gsr.test.param.subject-ref";

    public static readonly WorldId World = new(0x11, 0x22);
    public static readonly WorldId OtherWorld = new(0x33, 0x44);
    public static readonly TimeDomainId GameDomain = new("gsr.time.game");
    public static readonly TimeDomainId OtherDomain = new("gsr.time.other");
    public static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.test.entity").Value;
    public static readonly ObjectKindId PlotKind = ObjectKindId.Create("gsr.test.plot").Value;
    public static readonly CausalityId DefaultCausality = new(Stable(40));
    public static readonly ObjectRef DefaultSubject = Ref(3);

    public static StableId Stable(ulong seed) => new(seed, seed + 1);

    public static ObjectRef Ref(
        ulong seed,
        ObjectKindId? kind = null,
        WorldId? world = null)
    {
        return ObjectRef.Create(
            world ?? World,
            kind ?? EntityKind,
            Stable(seed)).Value;
    }

    public static DefinitionRef DefaultDefinitionRef()
    {
        return new DefinitionRef(
            DefinitionId.Create("gsr.test", "rule-fixture").Value,
            new DefinitionVersion(1, 0, 0),
            DefinitionHash);
    }

    public static RuleScope Scope(
        RuleScopeKind kind = RuleScopeKind.World,
        ObjectRef? anchor = null,
        string scopeKey = ScopeKey)
    {
        return new RuleScope(kind, anchor, scopeKey);
    }

    public static RuleExecutionBudget Budget(
        int maxInstructions = 96,
        int maxTargets = 4,
        int maxCommands = 8,
        int maxEvents = 16,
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

    public static RuleLifecyclePolicy Lifecycle(
        RuleLifecycleMode mode = RuleLifecycleMode.Repeating,
        RuleRefreshPolicy refreshPolicy = RuleRefreshPolicy.KeepExisting,
        int maximumActivations = 0,
        TimeDuration? duration = null)
    {
        return new RuleLifecyclePolicy(mode, refreshPolicy, maximumActivations, duration);
    }

    public static TriggerPlan TriggerPlan(
        string kind = RuleTriggerKinds.EventType,
        string payloadSchema = PayloadSchemaId,
        int payloadSchemaVersion = 1)
    {
        return new TriggerPlan(
            new TriggerKindId(kind),
            new SchemaId(payloadSchema),
            payloadSchemaVersion,
            ReadOnlyMemory<byte>.Empty);
    }

    public static TargetQueryPlan TargetPlan(
        string resolver = TargetResolverKinds.TriggerSubject,
        int maxTargets = 4,
        TargetBindingMode bindingMode = TargetBindingMode.SnapshotAtTrigger,
        string schema = TargetSchemaIdValue,
        int schemaVersion = 1)
    {
        return new TargetQueryPlan(
            new TargetResolverId(resolver),
            new SchemaId(schema),
            schemaVersion,
            ReadOnlyMemory<byte>.Empty,
            maxTargets,
            bindingMode);
    }

    public static ActionParameterSchemaDefinition ActionSchema()
    {
        return new ActionParameterSchemaDefinition(
            new ActionKindId(ActionKindIdValue),
            new SchemaId(ActionSchemaIdValue),
            1,
            new[]
            {
                new ActionParameterDefinition(ParamAmount, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(ParamRef, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition(ParamNote, RuleValueType.StringId, false),
                new ActionParameterDefinition(ParamTrait, RuleValueType.EnumId, false),
                new ActionParameterDefinition(ParamAnchorRef, RuleValueType.ObjectRef, false),
                new ActionParameterDefinition(ParamSubjectRef, RuleValueType.ObjectRef, false),
            });
    }

    public static TriggerPayloadSchemaDefinition TriggerSchema()
    {
        return new TriggerPayloadSchemaDefinition(
            new SchemaId(PayloadSchemaId),
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition(FieldType, RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition(FieldAmount, RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(FieldSource, RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition(FieldFlag, RuleValueType.Boolean, true),
                new TriggerPayloadFieldDefinition(FieldText, RuleValueType.StringId, true),
                new TriggerPayloadFieldDefinition(FieldInternal, RuleValueType.Fixed64, false),
            });
    }

    public static ActionParameterBinding LiteralBinding(string parameterId, RuleValue value)
        => new(parameterId, new LiteralActionValueBinding(value));

    public static ActionNode ActionNode(
        IReadOnlyList<ActionParameterBinding>? inputs = null,
        ActionKindId? kind = null,
        SchemaId? schema = null,
        int schemaVersion = 1,
        byte[]? parameters = null)
    {
        return new ActionNode(
            kind ?? new ActionKindId(ActionKindIdValue),
            schema ?? new SchemaId(ActionSchemaIdValue),
            schemaVersion,
            parameters ?? new byte[] { 9 },
            inputs ?? new[]
            {
                LiteralBinding(ParamAmount, new Fixed64RuleValue(Fixed64.FromInt64(5))),
                new ActionParameterBinding(ParamRef, new TargetObjectActionValueBinding()),
            });
    }

    public static RuleDefinition Definition(
        DefinitionRef? definitionRef = null,
        RuleScopeKind scopePolicy = RuleScopeKind.World,
        IReadOnlyList<TriggerPlan>? triggers = null,
        ConditionNode? condition = null,
        TargetQueryPlan? targets = null,
        IReadOnlyList<ActionNode>? actions = null,
        TargetBindingMode targetBinding = TargetBindingMode.SnapshotAtTrigger,
        OwnedStateRemovalPolicy removalPolicy = OwnedStateRemovalPolicy.RemoveOwnedState,
        RuleLifecyclePolicy? lifecycle = null,
        RuleConflictPolicy conflictPolicy = RuleConflictPolicy.StablePriorityWinner,
        int priority = 10,
        string? conflictGroup = "gsr.test.group",
        RuleExecutionBudget? budget = null)
    {
        return new RuleDefinition(
            definitionRef ?? DefaultDefinitionRef(),
            scopePolicy,
            triggers ?? new[] { TriggerPlan() },
            condition ?? new BooleanConstantNode(true),
            targets ?? TargetPlan(bindingMode: targetBinding),
            actions ?? new[] { ActionNode() },
            targetBinding,
            removalPolicy,
            lifecycle ?? Lifecycle(),
            conflictPolicy,
            priority,
            conflictGroup,
            budget ?? Budget());
    }

    public static RuleInstanceRecord Instance(
        StableId? instanceId = null,
        DefinitionRef? definition = null,
        RuleInstanceState state = RuleInstanceState.Active,
        RuleScope? scope = null,
        long installedTick = 1,
        TimePoint? expiresAt = null,
        long lastEvaluatedTick = 0,
        TimePoint? nextDueTime = null,
        int stackCount = 0,
        long activationCount = 0,
        TimePoint? cooldownUntil = null,
        IReadOnlyList<OwnedResourceKey>? ownedResources = null)
    {
        return new RuleInstanceRecord(
            instanceId ?? Stable(10),
            definition ?? DefaultDefinitionRef(),
            scope ?? Scope(),
            state,
            installedTick,
            expiresAt,
            lastEvaluatedTick,
            nextDueTime,
            stackCount,
            activationCount,
            cooldownUntil,
            new SchemaId(StateSchemaIdValue),
            1,
            new byte[] { 1, 2 },
            ownedResources ?? Array.Empty<OwnedResourceKey>());
    }

    public static TriggerSignal Signal(
        long tick = 10,
        string kind = RuleTriggerKinds.EventType,
        string payloadSchema = PayloadSchemaId,
        int payloadSchemaVersion = 1,
        ObjectRef? subject = null,
        CausalityId? causality = null,
        TimePoint? time = null,
        EventId? eventId = null)
    {
        return new TriggerSignal(
            new TriggerKindId(kind),
            tick,
            time ?? new TimePoint(GameDomain, tick * 10),
            eventId ?? new EventId(Stable(30)),
            new SchemaId(payloadSchema),
            payloadSchemaVersion,
            ReadOnlyMemory<byte>.Empty,
            subject ?? DefaultSubject,
            causality ?? DefaultCausality);
    }

    public static RuleEvaluationContext Context(
        IRuleQueryContext query,
        long simulationTick = 10,
        WorldId? worldId = null,
        CausalityId? causality = null,
        int remainingInstructions = 96)
    {
        return new RuleEvaluationContext(
            worldId ?? World,
            simulationTick,
            query,
            causality ?? DefaultCausality,
            remainingInstructions);
    }

    public static RuleWakeup Wakeup(RuleInstanceRecord instance, TriggerSignal signal)
        => new(instance.InstanceId, signal);

    public static CompiledRulePlan Plan(RuleDefinition definition, string planHash = DefaultPlanHash)
    {
        return new CompiledRulePlan(
            definition,
            new HashSet<RuleDependencyKey>(),
            0,
            planHash);
    }

    public static RecordingActionProvider DefaultProvider(
        Func<
            ReadOnlyMemory<byte>,
            IReadOnlyList<ResolvedActionParameter>,
            RuleActionExecutionContext,
            Result<IReadOnlyList<ICommand>>>? handler = null)
    {
        return new RecordingActionProvider(
            new ActionKindId(ActionKindIdValue),
            new SchemaId(ActionSchemaIdValue),
            1,
            handler ?? DefaultActionHandler);
    }

    public static Result<IReadOnlyList<ICommand>> DefaultActionHandler(
        ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        RuleActionExecutionContext context)
    {
        if (!TryGetFixed(inputs, ParamAmount, out Fixed64 amount) ||
            !TryGetObjectRef(inputs, ParamRef, out ObjectRef reference))
        {
            return Result<IReadOnlyList<ICommand>>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Default action provider requires amount and reference inputs."));
        }

        string? note = null;
        EnumIdRuleValue? trait = null;
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter input = inputs[index];
            if (string.Equals(input.NamespacedParameterId, ParamNote, StringComparison.Ordinal) &&
                input.Value is StringIdRuleValue noteValue)
            {
                note = noteValue.Value;
            }

            if (string.Equals(input.NamespacedParameterId, ParamTrait, StringComparison.Ordinal) &&
                input.Value is EnumIdRuleValue traitValue)
            {
                trait = traitValue;
            }
        }

        ulong targetFold = context.Target.Id.Low ^ (context.Target.Id.High * 1099511628211UL);
        ulong ordinal = unchecked(((ulong)(uint)context.ActionOrdinal << 32) ^ targetFold);
        Result<StableId> commandId = StableIdDerivation.Derive(
            context.RuleInstanceId,
            "gsr.test.command",
            ordinal);
        if (!commandId.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(commandId.Error);
        }

        ICommand command = new TestCommand(
            new CommandId(commandId.Value),
            new SchemaId(CommandSchemaIdValue),
            1,
            context.RuleInstanceId,
            context.ActionOrdinal,
            context.Target,
            reference,
            amount,
            note,
            trait,
            context.Causality,
            context.Signal.EventId);
        return Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { command });
    }

    private static bool TryGetFixed(
        IReadOnlyList<ResolvedActionParameter> inputs,
        string parameterId,
        out Fixed64 value)
    {
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter input = inputs[index];
            if (string.Equals(input.NamespacedParameterId, parameterId, StringComparison.Ordinal) &&
                input.Value is Fixed64RuleValue fixedValue)
            {
                value = fixedValue.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetObjectRef(
        IReadOnlyList<ResolvedActionParameter> inputs,
        string parameterId,
        out ObjectRef value)
    {
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter input = inputs[index];
            if (string.Equals(input.NamespacedParameterId, parameterId, StringComparison.Ordinal) &&
                input.Value is ObjectRefRuleValue objectValue)
            {
                value = objectValue.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

internal sealed class EvaluationHarness
{
    public EvaluationHarness(
        RuleDefinition? definition = null,
        RuleInstanceRecord? instance = null,
        string planHash = ExecutionTestData.DefaultPlanHash,
        bool registerDefaultProvider = true,
        TargetMissingPolicy missingPolicy = TargetMissingPolicy.Reject,
        int maximumTargetBudget = 64,
        bool addInstance = true)
    {
        Definition = definition ?? ExecutionTestData.Definition();
        Instance = instance ?? ExecutionTestData.Instance(definition: Definition.Definition);
        PlanHash = planHash;
        Plan = ExecutionTestData.Plan(Definition, planHash);
        Assert.True(TriggerSchemas.Register(ExecutionTestData.TriggerSchema()).IsSuccess);
        Assert.True(ActionSchemas.Register(ExecutionTestData.ActionSchema()).IsSuccess);
        HashSet<ObjectKindId> kinds = new()
        {
            ExecutionTestData.EntityKind,
            ExecutionTestData.PlotKind,
        };
        Targets = new TargetResolverRegistry(new TargetResolverOptions
        {
            MaximumTargetBudget = maximumTargetBudget,
            MissingPolicy = missingPolicy,
            RegisteredKinds = kinds,
        });
        Assert.True(Targets.Register(new TriggerSubjectTargetResolver()).IsSuccess);
        DefaultProvider = ExecutionTestData.DefaultProvider();
        if (registerDefaultProvider)
        {
            Providers.Register(DefaultProvider);
        }

        Assert.True(Plans.Register(Plan).IsSuccess);
        if (addInstance)
        {
            Assert.True(Store.Add(Instance).IsSuccess);
        }

        Query.SetAlive(ExecutionTestData.DefaultSubject);
        if (Instance.Scope.Anchor is { } anchor)
        {
            Query.SetAlive(anchor);
        }

        Ledger = new OwnedResourceLedger(Cleaner);
    }

    public RuleInstanceStore Store { get; } = new();

    public RulePlanRegistry Plans { get; } = new();

    public TriggerPayloadSchemaRegistry TriggerSchemas { get; } = new();

    public ActionParameterSchemaRegistry ActionSchemas { get; } = new();

    public RuleActionProviderRegistry Providers { get; } = new();

    public TargetResolverRegistry Targets { get; }

    public RecordingOwnedResourceCleaner Cleaner { get; } = new();

    public OwnedResourceLedger Ledger { get; }

    public FakeActionBatchCommitter Committer { get; } = new();

    public ExecutionQueryContext Query { get; } = new();

    public RuleDefinition Definition { get; }

    public RuleInstanceRecord Instance { get; private set; }

    public CompiledRulePlan Plan { get; }

    public string PlanHash { get; }

    public RecordingActionProvider DefaultProvider { get; }

    public RuleEvaluator CreateEvaluator(
        IRulePlanProvider? planProvider = null,
        IRuleInstanceStore? store = null,
        IRuleTimeProvider? timeProvider = null,
        IRuleCausalityDepthProvider? depthProvider = null,
        IOwnedResourceCleaner? cleaner = null,
        IRuleActionBatchCommitter? committer = null,
        RuleActionProviderRegistry? providers = null)
    {
        OwnedResourceLedger ledger = cleaner is null
            ? Ledger
            : new OwnedResourceLedger(cleaner);
        return new RuleEvaluator(
            store ?? Store,
            planProvider ?? Plans,
            TriggerSchemas,
            ActionSchemas,
            providers ?? Providers,
            Targets,
            ledger,
            committer ?? Committer,
            timeProvider,
            depthProvider);
    }

    public ActionPlanner CreateActionPlanner(RuleActionProviderRegistry? providers = null)
    {
        return new ActionPlanner(ActionSchemas, TriggerSchemas, providers ?? Providers);
    }

    public void ReplaceInstance(RuleInstanceRecord updated, bool updateStore = true)
    {
        if (updateStore)
        {
            Result<Unit> update = Store.Update(Instance, updated);
            Assert.True(update.IsSuccess);
        }

        Instance = updated;
    }
}

internal sealed class ExecutionQueryContext : IRuleQueryContext
{
    private readonly object _sync = new();
    private readonly HashSet<ObjectRef> _alive = new();
    private readonly Dictionary<ObjectRef, Result<bool>> _aliveResults = new();
    private readonly Dictionary<AttributeQueryKey, Result<Fixed64>> _attributes = new();
    private readonly Dictionary<FieldQueryKey, Result<Fixed64>> _fields = new();
    private readonly Dictionary<RelationQueryKey, Result<long>> _relations = new();
    private readonly Dictionary<TagQueryKey, Result<bool>> _tags = new();
    private readonly Dictionary<TriggerFieldKey, Result<RuleValue>> _triggerFields = new();
    private readonly List<ObjectRef> _aliveCalls = new();
    private readonly List<TriggerFieldCall> _triggerFieldCalls = new();

    public IReadOnlyList<ObjectRef> AliveCalls
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_aliveCalls.ToArray());
            }
        }
    }

    public IReadOnlyList<TriggerFieldCall> TriggerFieldCalls
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_triggerFieldCalls.ToArray());
            }
        }
    }

    public void SetAlive(ObjectRef target)
    {
        lock (_sync)
        {
            _aliveResults.Remove(target);
            _alive.Add(target);
        }
    }

    public void SetDead(ObjectRef target)
    {
        lock (_sync)
        {
            _aliveResults.Remove(target);
            _alive.Remove(target);
        }
    }

    public void SetIsAliveResult(ObjectRef target, Result<bool> result)
    {
        lock (_sync)
        {
            _aliveResults[target] = result;
        }
    }

    public void SetAttribute(ObjectRef target, string attributeId, Fixed64 value)
    {
        lock (_sync)
        {
            _attributes[new AttributeQueryKey(target, attributeId)] = Result<Fixed64>.Success(value);
        }
    }

    public void SetAttributeResult(ObjectRef target, string attributeId, Result<Fixed64> result)
    {
        lock (_sync)
        {
            _attributes[new AttributeQueryKey(target, attributeId)] = result;
        }
    }

    public void SetField(ObjectRef target, string fieldId, Fixed64 value)
    {
        lock (_sync)
        {
            _fields[new FieldQueryKey(target, fieldId)] = Result<Fixed64>.Success(value);
        }
    }

    public void SetFieldResult(ObjectRef target, string fieldId, Result<Fixed64> result)
    {
        lock (_sync)
        {
            _fields[new FieldQueryKey(target, fieldId)] = result;
        }
    }

    public void SetRelationCount(ObjectRef source, string relationTypeId, long count)
    {
        lock (_sync)
        {
            _relations[new RelationQueryKey(source, relationTypeId)] = Result<long>.Success(count);
        }
    }

    public void SetRelationCountResult(ObjectRef source, string relationTypeId, Result<long> result)
    {
        lock (_sync)
        {
            _relations[new RelationQueryKey(source, relationTypeId)] = result;
        }
    }

    public void SetTag(ObjectRef target, string tagId, bool value)
    {
        lock (_sync)
        {
            _tags[new TagQueryKey(target, tagId)] = Result<bool>.Success(value);
        }
    }

    public void SetTagResult(ObjectRef target, string tagId, Result<bool> result)
    {
        lock (_sync)
        {
            _tags[new TagQueryKey(target, tagId)] = result;
        }
    }

    public void SetTriggerField(
        string fieldId,
        RuleValue value,
        string schemaId = ExecutionTestData.PayloadSchemaId,
        int schemaVersion = 1,
        RuleValueType? expectedType = null)
    {
        SetTriggerFieldResult(
            fieldId,
            Result<RuleValue>.Success(value),
            schemaId,
            schemaVersion,
            expectedType ?? value.Type);
    }

    public void SetTriggerFieldResult(
        string fieldId,
        Result<RuleValue> result,
        string schemaId = ExecutionTestData.PayloadSchemaId,
        int schemaVersion = 1,
        RuleValueType expectedType = RuleValueType.Fixed64)
    {
        lock (_sync)
        {
            _triggerFields[new TriggerFieldKey(schemaId, schemaVersion, fieldId, expectedType)] = result;
        }
    }

    public void SetTriggerFieldFailure(
        string fieldId,
        ErrorCode errorCode,
        string message,
        string schemaId = ExecutionTestData.PayloadSchemaId,
        int schemaVersion = 1,
        RuleValueType expectedType = RuleValueType.Fixed64)
    {
        SetTriggerFieldResult(
            fieldId,
            Result<RuleValue>.Failure(new GsrError(errorCode, message)),
            schemaId,
            schemaVersion,
            expectedType);
    }

    public Result<bool> IsAlive(ObjectRef target)
    {
        lock (_sync)
        {
            _aliveCalls.Add(target);
            if (_aliveResults.TryGetValue(target, out Result<bool> overridden))
            {
                return overridden;
            }

            return Result<bool>.Success(_alive.Contains(target));
        }
    }

    public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
    {
        lock (_sync)
        {
            if (_attributes.TryGetValue(new AttributeQueryKey(target, namespacedAttributeId), out Result<Fixed64> value))
            {
                return value;
            }
        }

        return NotFound<Fixed64>("attribute");
    }

    public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
    {
        lock (_sync)
        {
            if (_fields.TryGetValue(new FieldQueryKey(target, namespacedFieldId), out Result<Fixed64> value))
            {
                return value;
            }
        }

        return NotFound<Fixed64>("field");
    }

    public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
    {
        lock (_sync)
        {
            if (_relations.TryGetValue(
                    new RelationQueryKey(source, namespacedRelationTypeId),
                    out Result<long> value))
            {
                return value;
            }
        }

        return NotFound<long>("relation");
    }

    public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
    {
        lock (_sync)
        {
            if (_tags.TryGetValue(new TagQueryKey(target, namespacedTagId), out Result<bool> value))
            {
                return value;
            }
        }

        return NotFound<bool>("tag");
    }

    public Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
    {
        lock (_sync)
        {
            _triggerFieldCalls.Add(new TriggerFieldCall(
                signal,
                expectedSchema,
                expectedSchemaVersion,
                namespacedFieldId,
                expectedType));
            TriggerFieldKey key = new(
                expectedSchema.Value,
                expectedSchemaVersion,
                namespacedFieldId,
                expectedType);
            if (_triggerFields.TryGetValue(key, out Result<RuleValue> value))
            {
                return value;
            }
        }

        return NotFound<RuleValue>("trigger field");
    }

    private static Result<T> NotFound<T>(string queryKind)
        => Result<T>.Failure(new GsrError(
            ErrorCode.NotFound,
            $"Fake rule query context has no configured {queryKind} query."));

    private readonly record struct AttributeQueryKey(ObjectRef Target, string AttributeId);

    private readonly record struct FieldQueryKey(ObjectRef Target, string FieldId);

    private readonly record struct RelationQueryKey(ObjectRef Source, string RelationTypeId);

    private readonly record struct TagQueryKey(ObjectRef Target, string TagId);

    private readonly record struct TriggerFieldKey(
        string Schema,
        int Version,
        string FieldId,
        RuleValueType ExpectedType);
}

internal sealed record TriggerFieldCall(
    TriggerSignal Signal,
    SchemaId ExpectedSchema,
    int ExpectedSchemaVersion,
    string FieldId,
    RuleValueType ExpectedType);

internal sealed record RecordedActionCall(
    byte[] Parameters,
    IReadOnlyList<ResolvedActionParameter> Inputs,
    RuleActionExecutionContext Context);

internal sealed class RecordingActionProvider : IRuleActionProvider
{
    private readonly object _sync = new();
    private readonly List<RecordedActionCall> _calls = new();
    private readonly Func<
        ReadOnlyMemory<byte>,
        IReadOnlyList<ResolvedActionParameter>,
        RuleActionExecutionContext,
        Result<IReadOnlyList<ICommand>>> _handler;

    public RecordingActionProvider(
        ActionKindId kindId,
        SchemaId schema,
        int schemaVersion,
        Func<
            ReadOnlyMemory<byte>,
            IReadOnlyList<ResolvedActionParameter>,
            RuleActionExecutionContext,
            Result<IReadOnlyList<ICommand>>> handler)
    {
        KindId = kindId;
        Schema = schema;
        SchemaVersion = schemaVersion;
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public ActionKindId KindId { get; }

    public SchemaId Schema { get; }

    public int SchemaVersion { get; }

    public IReadOnlyList<RecordedActionCall> Calls
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_calls.ToArray());
            }
        }
    }

    public Result<IReadOnlyList<ICommand>> BuildCommands(
        ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        in RuleActionExecutionContext context)
    {
        RecordedActionCall call = new(
            parameters.ToArray(),
            Array.AsReadOnly(inputs.ToArray()),
            context);
        lock (_sync)
        {
            _calls.Add(call);
        }

        return _handler(parameters, inputs, context);
    }
}

internal sealed record TestCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    StableId RuleInstanceId,
    int ActionOrdinal,
    ObjectRef Target,
    ObjectRef Reference,
    Fixed64 Amount,
    string? Note,
    EnumIdRuleValue? Trait,
    CausalityId Causality,
    EventId? ParentEvent) : ICommand;

internal sealed class FakeActionBatchCommitter : IRuleActionBatchCommitter
{
    private readonly object _sync = new();
    private readonly List<RuleActionBatch> _batches = new();
    private readonly List<long> _ticks = new();
    private Func<RuleActionBatch, long, RuleActionBatchResult> _handler = DefaultSuccess;

    public IReadOnlyList<RuleActionBatch> Batches
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_batches.ToArray());
            }
        }
    }

    public IReadOnlyList<long> Ticks
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_ticks.ToArray());
            }
        }
    }

    public int CallCount
    {
        get
        {
            lock (_sync)
            {
                return _batches.Count;
            }
        }
    }

    public void SetHandler(Func<RuleActionBatch, long, RuleActionBatchResult> handler)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public void SetSuccess(int eventCount = 0)
    {
        _handler = (batch, _) => Success(batch, eventCount);
    }

    public void SetFailure(ErrorCode errorCode, string reason)
    {
        _handler = (batch, _) => Failure(batch, errorCode, reason);
    }

    public RuleActionBatchResult Commit(RuleActionBatch batch, long tick)
    {
        Func<RuleActionBatch, long, RuleActionBatchResult> handler;
        lock (_sync)
        {
            _batches.Add(batch);
            _ticks.Add(tick);
            handler = _handler;
        }

        return handler(batch, tick);
    }

    private static RuleActionBatchResult DefaultSuccess(RuleActionBatch batch, long tick)
    {
        _ = tick;
        return Success(batch, 0);
    }

    public static RuleActionBatchResult Success(RuleActionBatch batch, int eventCount = 0)
    {
        List<OwnedResourceKey> resources = new();
        for (int index = 0; index < batch.ResourceIntents.Count; index++)
        {
            OwnedResourceIntent intent = batch.ResourceIntents[index];
            if (intent.Operation == OwnedResourceOperation.Add)
            {
                resources.Add(intent.Key);
            }
        }

        return new RuleActionBatchResult(
            true,
            ErrorCode.None,
            null,
            Array.AsReadOnly(Array.Empty<CommandResult>()),
            Array.AsReadOnly(resources.ToArray()))
        {
            EventCount = eventCount,
        };
    }

    public static RuleActionBatchResult Failure(
        RuleActionBatch batch,
        ErrorCode errorCode,
        string reason,
        IReadOnlyList<CommandResult>? results = null)
    {
        return new RuleActionBatchResult(
            false,
            errorCode,
            reason,
            results is null
                ? Array.AsReadOnly(Array.Empty<CommandResult>())
                : Array.AsReadOnly(results.ToArray()),
            Array.AsReadOnly(Array.Empty<OwnedResourceKey>()))
        {
            Diagnostics = Array.AsReadOnly(new[]
            {
                new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.CommitFailed,
                    reason,
                    "/commands",
                    true),
            }),
        };
    }
}

internal sealed class RecordingOwnedResourceCleaner : IOwnedResourceCleaner
{
    private readonly object _sync = new();
    private readonly List<OwnedResourceKey> _cleaned = new();
    private readonly Dictionary<OwnedResourceKey, ErrorCode> _failOnce = new();
    private readonly Dictionary<OwnedResourceKey, ErrorCode> _failAlways = new();
    private readonly HashSet<OwnedResourceKey> _throwOnce = new();
    private readonly HashSet<OwnedResourceKey> _throwAlways = new();

    public IReadOnlyList<OwnedResourceKey> Cleaned
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_cleaned.ToArray());
            }
        }
    }

    public void FailOnce(OwnedResourceKey key, ErrorCode errorCode = ErrorCode.DomainRejected)
    {
        lock (_sync)
        {
            _failOnce[key] = errorCode;
        }
    }

    public void FailAlways(OwnedResourceKey key, ErrorCode errorCode = ErrorCode.DomainRejected)
    {
        lock (_sync)
        {
            _failAlways[key] = errorCode;
        }
    }

    public void ThrowOnce(OwnedResourceKey key)
    {
        lock (_sync)
        {
            _throwOnce.Add(key);
        }
    }

    public void ThrowAlways(OwnedResourceKey key)
    {
        lock (_sync)
        {
            _throwAlways.Add(key);
        }
    }

    public Result<Unit> Cleanup(OwnedResourceKey key)
    {
        lock (_sync)
        {
            if (_throwAlways.Contains(key))
            {
                throw new InvalidOperationException("Simulated owned resource cleaner exception.");
            }

            if (_throwOnce.Remove(key))
            {
                throw new InvalidOperationException("Simulated one-shot owned resource cleaner exception.");
            }

            if (_failAlways.TryGetValue(key, out ErrorCode alwaysCode))
            {
                return Result<Unit>.Failure(new GsrError(
                    alwaysCode,
                    "Simulated persistent owned resource cleanup failure.",
                    $"ResourceKind={key.ResourceKindId}."));
            }

            if (_failOnce.Remove(key, out ErrorCode onceCode))
            {
                return Result<Unit>.Failure(new GsrError(
                    onceCode,
                    "Simulated one-shot owned resource cleanup failure.",
                    $"ResourceKind={key.ResourceKindId}."));
            }

            _cleaned.Add(key);
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class FixedRuleTimeProvider : IRuleTimeProvider
{
    private readonly Dictionary<TimeDomainId, Result<TimePoint>> _results = new();

    public int CallCount { get; private set; }

    public IReadOnlyList<TimeDomainId> Requests { get; } = new List<TimeDomainId>();

    public void SetTime(TimeDomainId domain, TimePoint point)
    {
        _results[domain] = Result<TimePoint>.Success(point);
    }

    public void SetFailure(TimeDomainId domain, ErrorCode errorCode, string message)
    {
        _results[domain] = Result<TimePoint>.Failure(new GsrError(errorCode, message));
    }

    public Result<TimePoint> GetTime(TimeDomainId domain, long simulationTick)
    {
        CallCount++;
        ((List<TimeDomainId>)Requests).Add(domain);
        if (_results.TryGetValue(domain, out Result<TimePoint> result))
        {
            return result;
        }

        return Result<TimePoint>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Fixed time provider has no configured time for the domain.",
            $"Domain={domain.Value}; Tick={simulationTick}."));
    }
}

internal sealed class FixedCausalityDepthProvider : IRuleCausalityDepthProvider
{
    public ushort Depth { get; set; }

    public Result<ushort>? FailureResult { get; set; }

    public int CallCount { get; private set; }

    public Result<ushort> GetCausalDepth(CausalityId causality, TriggerSignal signal)
    {
        CallCount++;
        if (FailureResult is { } failure)
        {
            return failure;
        }

        return Result<ushort>.Success(Depth);
    }
}

internal sealed record RecordedTargetCall(
    TargetQueryPlan Plan,
    RuleScope Scope,
    RuleWakeup Wakeup);

internal sealed class RecordingTargetResolver : ITargetResolver
{
    private readonly object _sync = new();
    private readonly List<RecordedTargetCall> _calls = new();
    private readonly Func<TargetQueryPlan, RuleScope, RuleWakeup, IRuleQueryContext, Result<TargetSnapshot>>
        _handler;

    public RecordingTargetResolver(
        string resolverId,
        Func<TargetQueryPlan, RuleScope, RuleWakeup, IRuleQueryContext, Result<TargetSnapshot>> handler)
    {
        ResolverKindId = new TargetResolverId(resolverId);
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public TargetResolverId ResolverKindId { get; }

    public IReadOnlyList<RecordedTargetCall> Calls
    {
        get
        {
            lock (_sync)
            {
                return Array.AsReadOnly(_calls.ToArray());
            }
        }
    }

    public static RecordingTargetResolver ForTargets(string resolverId, params ObjectRef[] targets)
    {
        ObjectRef[] copy = targets.ToArray();
        return new RecordingTargetResolver(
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
        lock (_sync)
        {
            _calls.Add(new RecordedTargetCall(plan, scope, wakeup));
        }

        return _handler(plan, scope, wakeup, query);
    }
}

internal sealed class ConflictOnUpdateStore : IRuleInstanceStore
{
    private readonly IRuleInstanceStore _inner;

    public ConflictOnUpdateStore(IRuleInstanceStore inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public int UpdateCalls { get; private set; }

    public Result<RuleInstanceRecord> Get(StableId instanceId) => _inner.Get(instanceId);

    public Result<Unit> Add(RuleInstanceRecord instance) => _inner.Add(instance);

    public Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated)
    {
        UpdateCalls++;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.ConcurrencyConflict,
            "Injected compare-and-update conflict."));
    }

    public Result<Unit> Remove(StableId instanceId) => _inner.Remove(instanceId);
}

internal sealed class StaleSnapshotStore : IRuleInstanceStore
{
    private readonly IRuleInstanceStore _inner;
    private readonly RuleInstanceRecord _stale;
    private int _getCount;

    public StaleSnapshotStore(IRuleInstanceStore inner, RuleInstanceRecord stale)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _stale = stale ?? throw new ArgumentNullException(nameof(stale));
    }

    public Result<RuleInstanceRecord> Get(StableId instanceId)
    {
        _getCount++;
        if (_getCount == 1)
        {
            return Result<RuleInstanceRecord>.Success(_stale);
        }

        return _inner.Get(instanceId);
    }

    public Result<Unit> Add(RuleInstanceRecord instance) => _inner.Add(instance);

    public Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated)
        => _inner.Update(expected, updated);

    public Result<Unit> Remove(StableId instanceId) => _inner.Remove(instanceId);
}

internal sealed class MismatchedPlanProvider : IRulePlanProvider
{
    private readonly CompiledRulePlan _plan;

    public MismatchedPlanProvider(CompiledRulePlan plan)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    public Result<CompiledRulePlan> Get(DefinitionRef definition)
    {
        _ = definition;
        return Result<CompiledRulePlan>.Success(_plan);
    }
}

internal sealed class FixedPlanProvider : IRulePlanProvider
{
    private readonly Result<CompiledRulePlan> _result;

    public FixedPlanProvider(Result<CompiledRulePlan> result)
    {
        _result = result;
    }

    public Result<CompiledRulePlan> Get(DefinitionRef definition)
    {
        _ = definition;
        return _result;
    }
}

internal static class RuleEvaluatorTestHelper
{
    public static RuleEvaluationResult Evaluate(
        EvaluationHarness harness,
        RuleEvaluator? evaluator = null,
        TriggerSignal? signal = null,
        RuleEvaluationContext? context = null,
        StableId? instanceId = null,
        StableId? wakeupInstanceId = null,
        ushort? causalDepth = null)
    {
        TriggerSignal effectiveSignal = signal ?? ExecutionTestData.Signal();
        StableId effectiveInstanceId = instanceId ?? harness.Instance.InstanceId;
        RuleWakeup wakeup = new(wakeupInstanceId ?? effectiveInstanceId, effectiveSignal);
        RuleEvaluationContext effectiveContext = context ?? ExecutionTestData.Context(harness.Query);
        RuleEvaluator effectiveEvaluator = evaluator ?? harness.CreateEvaluator();
        return causalDepth is { } depth
            ? effectiveEvaluator.Evaluate(effectiveInstanceId, wakeup, effectiveContext, depth)
            : effectiveEvaluator.Evaluate(effectiveInstanceId, wakeup, effectiveContext);
    }

    public static RuleEvaluationResult EvaluateWithCondition(
        EvaluationHarness harness,
        ConditionNode condition,
        Action<ExecutionQueryContext>? configureQuery = null,
        TriggerSignal? signal = null,
        int remainingInstructions = 96)
    {
        RuleDefinition definition = harness.Definition with
        {
            Condition = condition,
        };
        RuleInstanceRecord instance = harness.Instance with
        {
            Definition = definition.Definition,
        };
        EvaluationHarness scenario = new(definition, instance, harness.PlanHash);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        configureQuery?.Invoke(scenario.Query);
        return Evaluate(
            scenario,
            signal: signal,
            context: ExecutionTestData.Context(
                scenario.Query,
                remainingInstructions: remainingInstructions));
    }
}

internal static class ExecutionTestAssertions
{
    public static void AssertError(
        RuleEvaluationResult result,
        ErrorCode expectedErrorCode,
        string expectedDiagnosticCode)
    {
        Assert.False(result.Executable);
        Assert.Empty(result.Commands);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.IsError && diagnostic.Code == expectedDiagnosticCode);
    }

    public static void AssertSkipped(
        RuleEvaluationResult result,
        string expectedDiagnosticCode)
    {
        Assert.False(result.Executable);
        Assert.Empty(result.Commands);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => !diagnostic.IsError && diagnostic.Code == expectedDiagnosticCode);
    }
}
