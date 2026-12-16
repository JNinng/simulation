using System.Buffers;
using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Runtime.Commands;
using Gsr.Scheduling.Contracts;

namespace Gsr.Rules.Runtime.Execution;

/// <summary>Stable diagnostic codes emitted by rule evaluation, action planning, and action batch validation.</summary>
public static class RuleExecutionDiagnosticCodes
{
    public const string InstanceIdInvalid = "RULE_INSTANCE_ID_INVALID";
    public const string WakeupNull = "RULE_WAKEUP_NULL";
    public const string ContextNull = "RULE_CONTEXT_NULL";
    public const string SignalNull = "RULE_SIGNAL_NULL";
    public const string QueryContextNull = "RULE_QUERY_CONTEXT_NULL";
    public const string WorldInvalid = "RULE_WORLD_INVALID";
    public const string RemainingInstructionsInvalid = "RULE_REMAINING_INSTRUCTIONS_INVALID";
    public const string WakeupInstanceMismatch = "RULE_WAKEUP_INSTANCE_MISMATCH";
    public const string InstanceNotFound = "RULE_INSTANCE_NOT_FOUND";
    public const string InstanceNotActive = "RULE_INSTANCE_NOT_ACTIVE";
    public const string InstanceSuspended = "RULE_INSTANCE_SUSPENDED";
    public const string InstanceCompleted = "RULE_INSTANCE_COMPLETED";
    public const string InstanceExpired = "RULE_INSTANCE_EXPIRED";
    public const string InstanceFaulted = "RULE_INSTANCE_FAULTED";
    public const string InstanceRetiring = "RULE_INSTANCE_RETIRING";
    public const string InstanceRemoved = "RULE_INSTANCE_REMOVED";
    public const string PlanNotFound = "RULE_PLAN_NOT_FOUND";
    public const string PlanLookupFailed = "RULE_PLAN_LOOKUP_FAILED";
    public const string DefinitionStale = "RULE_DEFINITION_STALE";
    public const string PlanHashInvalid = "RULE_PLAN_HASH_INVALID";
    public const string ScopePolicyMismatch = "RULE_SCOPE_POLICY_MISMATCH";
    public const string ScopeWorldMismatch = "RULE_SCOPE_WORLD_MISMATCH";
    public const string ScopeInvalid = "RULE_SCOPE_INVALID";
    public const string TriggerSignalMismatch = "RULE_TRIGGER_SIGNAL_MISMATCH";
    public const string TriggerPlanMissing = "RULE_TRIGGER_PLAN_MISSING";
    public const string CausalityMismatch = "RULE_CAUSALITY_MISMATCH";
    public const string CausalityDepthUnavailable = "RULE_CAUSALITY_DEPTH_UNAVAILABLE";
    public const string CausalDepthExceeded = "RULE_CAUSAL_DEPTH_EXCEEDED";
    public const string TimeDomainUnavailable = "RULE_TIME_DOMAIN_UNAVAILABLE";
    public const string TimeProviderFailed = "RULE_TIME_PROVIDER_FAILED";
    public const string DurationOverflow = "RULE_DURATION_OVERFLOW";
    public const string CooldownActive = "RULE_COOLDOWN_ACTIVE";
    public const string NotDue = "RULE_NOT_DUE";
    public const string MaxActivationsReached = "RULE_MAX_ACTIVATIONS_REACHED";
    public const string ActivationWindowBudgetExceeded = "RULE_ACTIVATION_WINDOW_BUDGET_EXCEEDED";
    public const string ConditionFalse = "RULE_CONDITION_FALSE";
    public const string ConditionNodeNull = "RULE_CONDITION_NODE_NULL";
    public const string ConditionUnknownNode = "RULE_CONDITION_UNKNOWN_NODE";
    public const string ConditionInvalidLogical = "RULE_CONDITION_INVALID_LOGICAL";
    public const string ConditionLogicalTypeMismatch = "RULE_CONDITION_LOGICAL_TYPE_MISMATCH";
    public const string ConditionCompareTypeMismatch = "RULE_CONDITION_COMPARE_TYPE_MISMATCH";
    public const string ConditionCompareOperatorUnsupported = "RULE_CONDITION_COMPARE_OPERATOR_UNSUPPORTED";
    public const string ConditionCompareInvalidOperator = "RULE_CONDITION_COMPARE_INVALID_OPERATOR";
    public const string ConditionInvalidConstant = "RULE_CONDITION_INVALID_CONSTANT";
    public const string ConditionBindingMissing = "RULE_CONDITION_BINDING_MISSING";
    public const string ConditionBindingInvalid = "RULE_CONDITION_BINDING_INVALID";
    public const string ConditionBindingWorldMismatch = "RULE_CONDITION_BINDING_WORLD_MISMATCH";
    public const string ConditionAttributeQueryFailed = "RULE_CONDITION_ATTRIBUTE_QUERY_FAILED";
    public const string ConditionFieldQueryFailed = "RULE_CONDITION_FIELD_QUERY_FAILED";
    public const string ConditionRelationQueryFailed = "RULE_CONDITION_RELATION_QUERY_FAILED";
    public const string ConditionTagQueryFailed = "RULE_CONDITION_TAG_QUERY_FAILED";
    public const string ConditionTriggerFieldNotFound = "RULE_CONDITION_TRIGGER_FIELD_NOT_FOUND";
    public const string ConditionTriggerFieldSchemaMismatch = "RULE_CONDITION_TRIGGER_FIELD_SCHEMA_MISMATCH";
    public const string ConditionTriggerFieldInvalid = "RULE_CONDITION_TRIGGER_FIELD_INVALID";
    public const string ConditionTriggerFieldReadFailed = "RULE_CONDITION_TRIGGER_FIELD_READ_FAILED";
    public const string ConditionTriggerFieldTypeMismatch = "RULE_CONDITION_TRIGGER_FIELD_TYPE_MISMATCH";
    public const string InstructionBudgetExceeded = "RULE_INSTRUCTION_BUDGET_EXCEEDED";
    public const string TargetBindingModeMismatch = "RULE_TARGET_BINDING_MODE_MISMATCH";
    public const string TargetResolutionFailed = "RULE_TARGET_RESOLUTION_FAILED";
    public const string TargetBudgetExceeded = "RULE_TARGET_BUDGET_EXCEEDED";
    public const string NoTargets = "RULE_NO_TARGETS";
    public const string ActionNull = "RULE_ACTION_NULL";
    public const string ActionsEmpty = "RULE_ACTIONS_EMPTY";
    public const string ActionSchemaNotRegistered = "RULE_ACTION_SCHEMA_NOT_REGISTERED";
    public const string ActionProviderNotRegistered = "RULE_ACTION_PROVIDER_NOT_REGISTERED";
    public const string ActionProviderFailed = "RULE_ACTION_PROVIDER_FAILED";
    public const string ActionProviderException = "RULE_ACTION_PROVIDER_EXCEPTION";
    public const string ActionProviderInvalidOutput = "RULE_ACTION_PROVIDER_INVALID_OUTPUT";
    public const string ActionCommandBudgetExceeded = "RULE_ACTION_COMMAND_BUDGET_EXCEEDED";
    public const string ActionBindingValidationFailed = "RULE_ACTION_BINDING_VALIDATION_FAILED";
    public const string ActionBindingParameterIdInvalid = "RULE_ACTION_BINDING_PARAMETER_ID_INVALID";
    public const string ActionBindingDuplicate = "RULE_ACTION_BINDING_DUPLICATE";
    public const string ActionBindingParameterUnknown = "RULE_ACTION_BINDING_PARAMETER_UNKNOWN";
    public const string ActionBindingTypeMismatch = "RULE_ACTION_BINDING_TYPE_MISMATCH";
    public const string ActionBindingRequiredMissing = "RULE_ACTION_BINDING_REQUIRED_MISSING";
    public const string ActionBindingLiteralInvalid = "RULE_ACTION_BINDING_LITERAL_INVALID";
    public const string ActionBindingTriggerFieldNotFound = "RULE_ACTION_BINDING_TRIGGER_FIELD_NOT_FOUND";
    public const string ActionBindingTriggerFieldSchemaMismatch = "RULE_ACTION_BINDING_TRIGGER_FIELD_SCHEMA_MISMATCH";
    public const string ActionBindingTriggerFieldInvalid = "RULE_ACTION_BINDING_TRIGGER_FIELD_INVALID";
    public const string ActionBindingTriggerFieldReadFailed = "RULE_ACTION_BINDING_TRIGGER_FIELD_READ_FAILED";
    public const string ActionBindingTriggerFieldTypeMismatch = "RULE_ACTION_BINDING_TRIGGER_FIELD_TYPE_MISMATCH";
    public const string ActionBindingTargetMissing = "RULE_ACTION_BINDING_TARGET_MISSING";
    public const string ActionBindingTargetInvalid = "RULE_ACTION_BINDING_TARGET_INVALID";
    public const string ActionBindingWorldMismatch = "RULE_ACTION_BINDING_WORLD_MISMATCH";
    public const string ActionBindingAliveQueryFailed = "RULE_ACTION_BINDING_ALIVE_QUERY_FAILED";
    public const string ActionBindingObjectNotAlive = "RULE_ACTION_BINDING_OBJECT_NOT_ALIVE";
    public const string ActionBindingUnknown = "RULE_ACTION_BINDING_UNKNOWN";
    public const string ActionInvalidArgument = "RULE_ACTION_INVALID_ARGUMENT";
    public const string BatchNull = "RULE_BATCH_NULL";
    public const string BatchInstanceNull = "RULE_BATCH_INSTANCE_NULL";
    public const string BatchPlanNull = "RULE_BATCH_PLAN_NULL";
    public const string BatchInstanceMismatch = "RULE_BATCH_INSTANCE_MISMATCH";
    public const string BatchDefinitionHashMismatch = "RULE_BATCH_DEFINITION_HASH_MISMATCH";
    public const string BatchInstanceVersionMismatch = "RULE_BATCH_INSTANCE_VERSION_MISMATCH";
    public const string BatchCausalityMismatch = "RULE_BATCH_CAUSALITY_MISMATCH";
    public const string BatchCausalDepthExceeded = "RULE_BATCH_CAUSAL_DEPTH_EXCEEDED";
    public const string BatchCommandBudgetExceeded = "RULE_BATCH_COMMAND_BUDGET_EXCEEDED";
    public const string BatchEventBudgetExceeded = "RULE_BATCH_EVENT_BUDGET_EXCEEDED";
    public const string BatchCommandsInvalid = "RULE_BATCH_COMMANDS_INVALID";
    public const string BatchCommandSourcesInvalid = "RULE_BATCH_COMMAND_SOURCES_INVALID";
    public const string BatchResourceIntentsInvalid = "RULE_BATCH_RESOURCE_INTENTS_INVALID";
    public const string BatchTickInvalid = "RULE_BATCH_TICK_INVALID";
    public const string CommitFailed = "RULE_COMMIT_FAILED";
    public const string CommitRejected = "RULE_COMMIT_REJECTED";
    public const string CommandRejected = "RULE_COMMAND_REJECTED";
    public const string CommitCoreInvariantViolation = "RULE_COMMIT_CORE_INVARIANT_VIOLATION";
    public const string EventBudgetExceeded = "RULE_EVENT_BUDGET_EXCEEDED";
    public const string ConcurrencyConflict = "RULE_INSTANCE_CONCURRENCY_CONFLICT";
    public const string FaultStatePersistFailed = "RULE_FAULT_STATE_PERSIST_FAILED";
    public const string OwnedResourceCleanupFailed = "RULE_OWNED_RESOURCE_CLEANUP_FAILED";
    public const string OwnedResourceIntentInvalid = "RULE_OWNED_RESOURCE_INTENT_INVALID";
    public const string BatchCommittedButConflict = "RULE_BATCH_COMMITTED_INSTANCE_CONFLICT";
    public const string ActivationCountOverflow = "RULE_ACTIVATION_COUNT_OVERFLOW";
    public const string InstanceRecordInvalid = "RULE_INSTANCE_RECORD_INVALID";
}

/// <summary>Source action and target metadata for one command inside an action batch.</summary>
public sealed record RuleActionCommandSource(
    int CommandOrdinal,
    int ActionOrdinal,
    ActionKindId ActionKind,
    ObjectRef Target);

/// <summary>One planned action of an evaluation: its ordinal, kind, target, and the commands its provider built.</summary>
internal readonly struct RulePlannedAction
{
    public RulePlannedAction(
        int actionOrdinal,
        ActionKindId kind,
        ObjectRef target,
        ICommand[] commands)
    {
        ActionOrdinal = actionOrdinal;
        Kind = kind;
        Target = target;
        Commands = commands;
    }

    public int ActionOrdinal { get; }

    public ActionKindId Kind { get; }

    public ObjectRef Target { get; }

    public ICommand[] Commands { get; }
}

/// <summary>
/// Command sources of an evaluator-built batch. Command at index <c>i</c> of the batch belongs to the planned
/// action that produced it, so sources are materialized from the planned actions only when something reads them.
/// </summary>
internal sealed class LazyCommandSourceList : IReadOnlyList<RuleActionCommandSource>
{
    private readonly RulePlannedAction[] _actions;
    private readonly int _actionCount;
    private RuleActionCommandSource?[]? _sources;

    public LazyCommandSourceList(RulePlannedAction[] actions, int actionCount, int commandCount)
    {
        _actions = actions;
        _actionCount = actionCount;
        Count = commandCount;
    }

    public int Count { get; }

    public RuleActionCommandSource this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            RuleActionCommandSource?[] sources = _sources ??= new RuleActionCommandSource?[Count];
            return sources[index] ??= Materialize(index);
        }
    }

    private RuleActionCommandSource Materialize(int index)
    {
        int remaining = index;
        for (int actionIndex = 0; actionIndex < _actionCount; actionIndex++)
        {
            RulePlannedAction action = _actions[actionIndex];
            int commandCount = action.Commands.Length;
            if (remaining < commandCount)
            {
                return new RuleActionCommandSource(index, action.ActionOrdinal, action.Kind, action.Target);
            }

            remaining -= commandCount;
        }

        throw new InvalidOperationException("Planned actions do not cover every command of the action batch.");
    }

    public IEnumerator<RuleActionCommandSource> GetEnumerator()
    {
        for (int index = 0; index < Count; index++)
        {
            yield return this[index];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Static budget limits and consumed counts recorded on one action batch for diagnostics and tests.</summary>
public sealed record RuleActionBatchBudget(
    int InstructionCap,
    int TargetCap,
    int CommandCap,
    int EventCap,
    ushort CausalDepthCap,
    int ActivationWindowCap,
    int InstructionUsed,
    int TargetCount,
    int ActionCount,
    int CommandCount,
    int ResourceIntentCount,
    int CausalDepth)
{
    public static RuleActionBatchBudget Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Strongly typed immutable action batch produced by rule evaluation. It carries batch identity, rule and
/// definition identity, the instance CAS version token, causality/depth metadata, typed commands, owned-resource
/// intents, command sources, budget statistics, batch ordinal, and a deterministic content hash.
/// </summary>
public sealed record RuleActionBatch(
    StableId BatchId,
    StableId RuleInstanceId,
    string DefinitionHash,
    long ExpectedInstanceVersion,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth,
    string IdempotencyKey,
    int ReservedCommandBudget,
    IReadOnlyList<ICommand> Commands,
    IReadOnlyList<OwnedResourceIntent> ResourceIntents)
{
    private static readonly IReadOnlyList<ICommand> EmptyCommands = Array.AsReadOnly(Array.Empty<ICommand>());
    private static readonly IReadOnlyList<OwnedResourceIntent> EmptyResourceIntents =
        Array.AsReadOnly(Array.Empty<OwnedResourceIntent>());
    private static readonly IReadOnlyList<RuleActionCommandSource> EmptyCommandSources =
        Array.AsReadOnly(Array.Empty<RuleActionCommandSource>());

    private readonly IReadOnlyList<ICommand>? _commands = CopyList(Commands, EmptyCommands);
    private readonly IReadOnlyList<OwnedResourceIntent>? _resourceIntents =
        CopyList(ResourceIntents, EmptyResourceIntents);
    private readonly StableId _batchId = BatchId;
    private readonly string _idempotencyKey = IdempotencyKey;
    private IReadOnlyList<RuleActionCommandSource>? _commandSources = EmptyCommandSources;
    private string _batchHash = string.Empty;
    private bool _batchHashPending;
    private bool _batchIdPending;
    private StableId _batchIdParent;
    private ulong _batchIdOrdinal;
    private bool _idempotencyKeyPending;
    private long _idempotencyActivationCount;
    private readonly long _expectedInstanceVersion = ExpectedInstanceVersion;
    private RuleInstanceRecord? _expectedInstanceVersionSource;

    public StableId BatchId
    {
        get => _batchIdPending
            ? DeriveActionBatchId(_batchIdParent, _batchIdOrdinal)
            : _batchId;
        init
        {
            _batchId = value;
            _batchIdPending = false;
        }
    }

    public string IdempotencyKey
    {
        get => _idempotencyKeyPending
            ? BuildIdempotencyKey(RuleInstanceId, _idempotencyActivationCount)
            : _idempotencyKey;
        init
        {
            _idempotencyKey = value;
            _idempotencyKeyPending = false;
        }
    }

    /// <summary>
    /// Instance CAS version token carried by the batch. A batch built by the rule evaluator derives it lazily from
    /// the source instance record, so evaluation only pays for the token when a consumer reads it.
    /// </summary>
    public long ExpectedInstanceVersion
    {
        get => _expectedInstanceVersionSource is null
            ? _expectedInstanceVersion
            : ComputeInstanceVersion(_expectedInstanceVersionSource);
        init
        {
            _expectedInstanceVersion = value;
            _expectedInstanceVersionSource = null;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void MarkExpectedInstanceVersionPending(RuleInstanceRecord source)
    {
        _expectedInstanceVersionSource = source;
    }

    /// <summary>
    /// True while the token is still derived lazily from <paramref name="instance"/> itself, in which case it equals
    /// <see cref="ComputeInstanceVersion"/> of that record by construction.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal bool DerivesExpectedInstanceVersionFrom(RuleInstanceRecord instance)
    {
        return ReferenceEquals(_expectedInstanceVersionSource, instance);
    }

    /// <summary>Makes the command sources derive lazily from the actions planned by the evaluator.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void MarkCommandSourcesPending(RulePlannedAction[] actions, int actionCount, int commandCount)
    {
        _commandSources = new LazyCommandSourceList(actions, actionCount, commandCount);
    }

    public IReadOnlyList<ICommand> Commands
    {
        get => _commands!;
        init => _commands = CopyList(value, EmptyCommands);
    }

    public IReadOnlyList<OwnedResourceIntent> ResourceIntents
    {
        get => _resourceIntents!;
        init => _resourceIntents = CopyList(value, EmptyResourceIntents);
    }

    public IReadOnlyList<RuleActionCommandSource> CommandSources
    {
        get => _commandSources!;
        init => _commandSources = CopyList(value, EmptyCommandSources);
    }

    public RuleActionBatchBudget Budget { get; init; } = RuleActionBatchBudget.Empty;

    public string BatchHash
    {
        get => _batchHashPending ? ComputeBatchHash(this) : _batchHash;
        init
        {
            _batchHash = value;
            _batchHashPending = false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void MarkBatchHashPending() => _batchHashPending = true;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void MarkBatchIdPending(StableId parentId, ulong ordinal)
    {
        _batchIdParent = parentId;
        _batchIdOrdinal = ordinal;
        _batchIdPending = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void MarkIdempotencyKeyPending(long activationCount)
    {
        _idempotencyActivationCount = activationCount;
        _idempotencyKeyPending = true;
    }

    private static string BuildIdempotencyKey(StableId instanceId, long activationCount)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"rule-batch:{instanceId.High:x16}:{instanceId.Low:x16}:{activationCount}");
    }

    private static StableId DeriveActionBatchId(StableId parentId, ulong ordinal)
    {
        ReadOnlySpan<byte> domain = "GSR-STABLE-ID"u8;
        ReadOnlySpan<byte> ns = "gsr.rule.action-batch"u8;
        Span<byte> input = stackalloc byte[13 + sizeof(int) + 16 + sizeof(int) + 21 + sizeof(ulong)];
        int offset = 0;
        domain.CopyTo(input.Slice(offset, 13));
        offset += 13;
        BinaryPrimitives.WriteInt32LittleEndian(input.Slice(offset, sizeof(int)), StableIdDerivation.AlgorithmVersion);
        offset += sizeof(int);
        BinaryPrimitives.WriteUInt64LittleEndian(input.Slice(offset, sizeof(ulong)), parentId.High);
        offset += sizeof(ulong);
        BinaryPrimitives.WriteUInt64LittleEndian(input.Slice(offset, sizeof(ulong)), parentId.Low);
        offset += sizeof(ulong);
        BinaryPrimitives.WriteInt32LittleEndian(input.Slice(offset, sizeof(int)), ns.Length);
        offset += sizeof(int);
        ns.CopyTo(input.Slice(offset, ns.Length));
        offset += ns.Length;
        BinaryPrimitives.WriteUInt64LittleEndian(input.Slice(offset, sizeof(ulong)), ordinal);

        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(input, digest);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(0, sizeof(ulong)));
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(sizeof(ulong), sizeof(ulong)));
        return new StableId(high, low);
    }

    public int BatchOrdinal { get; init; }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static IReadOnlyList<T> CopyList<T>(IReadOnlyList<T>? source, IReadOnlyList<T> empty)
    {
        if (source is null || source.Count == 0)
        {
            return empty;
        }

        if (source is ITrustedReadOnlyList)
        {
            return source;
        }

        return Array.AsReadOnly(source.ToArray());
    }

    /// <summary>Computes the deterministic version token used as the instance CAS token in batch validation.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static long ComputeInstanceVersion(RuleInstanceRecord? instance)
    {
        if (instance is null)
        {
            return 0;
        }

        Fnv1a64 hash = new();
        hash.AddString("GSR-RULE-INSTANCE-VERSION");
        hash.AddStableId(instance.InstanceId);
        hash.AddString(instance.Definition.Id.Namespace);
        hash.AddString(instance.Definition.Id.Name);
        hash.AddInt32(instance.Definition.Version.Major);
        hash.AddInt32(instance.Definition.Version.Minor);
        hash.AddInt32(instance.Definition.Version.Patch);
        hash.AddString(instance.Definition.ContentHash);
        hash.AddByte((byte)instance.Scope.Kind);
        hash.AddOptionalObjectRef(instance.Scope.Anchor);
        hash.AddString(instance.Scope.ScopeKey);
        hash.AddByte((byte)instance.State);
        hash.AddInt64(instance.InstalledTick);
        hash.AddOptionalTimePoint(instance.ExpiresAt);
        hash.AddInt64(instance.LastEvaluatedTick);
        hash.AddOptionalTimePoint(instance.NextDueTime);
        hash.AddInt32(instance.StackCount);
        hash.AddInt64(instance.ActivationCount);
        hash.AddOptionalTimePoint(instance.CooldownUntil);
        hash.AddString(instance.StateSchema.Value);
        hash.AddInt32(instance.StateSchemaVersion);
        hash.AddBytes(instance.StatePayload.Span);
        hash.AddInt32(instance.OwnedResources.Count);
        for (int index = 0; index < instance.OwnedResources.Count; index++)
        {
            hash.AddOwnedResourceKey(instance.OwnedResources[index]);
        }

        return unchecked((long)hash.Value);
    }

    /// <summary>Computes the deterministic SHA-256 hash of an action batch's canonical content.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static string ComputeBatchHash(RuleActionBatch? batch)
    {
        if (batch is null)
        {
            return string.Empty;
        }

        Span<byte> initial = stackalloc byte[512];
        CanonicalWriter writer = new(initial);
        try
        {
            writer.WriteString("GSR-RULE-ACTION-BATCH");
            writer.WriteInt32(1);
            writer.WriteStableId(batch.BatchId);
            writer.WriteStableId(batch.RuleInstanceId);
            writer.WriteString(batch.DefinitionHash);
            writer.WriteInt64(batch.ExpectedInstanceVersion);
            writer.WriteStableId(batch.Causality.Value);
            writer.WriteBoolean(batch.ParentEvent.HasValue);
            if (batch.ParentEvent is { } parentEvent)
            {
                writer.WriteStableId(parentEvent.Value);
            }

            writer.WriteUInt16(batch.CausalDepth);
            writer.WriteString(batch.IdempotencyKey);
            writer.WriteInt32(batch.ReservedCommandBudget);
            writer.WriteInt32(batch.BatchOrdinal);

            writer.WriteInt32(batch.Commands.Count);
            for (int index = 0; index < batch.Commands.Count; index++)
            {
                ICommand? command = batch.Commands[index];
                if (command is null)
                {
                    writer.WriteByte(0);
                    continue;
                }

                writer.WriteByte(1);
                writer.WriteStableId(command.Id.Value);
                writer.WriteString(command.Schema.Value);
                writer.WriteInt32(command.SchemaVersion);
                writer.WriteString(command.GetType().FullName ?? string.Empty);
            }

            writer.WriteInt32(batch.CommandSources.Count);
            for (int index = 0; index < batch.CommandSources.Count; index++)
            {
                RuleActionCommandSource? source = batch.CommandSources[index];
                if (source is null)
                {
                    writer.WriteByte(0);
                    continue;
                }

                writer.WriteByte(1);
                writer.WriteInt32(source.CommandOrdinal);
                writer.WriteInt32(source.ActionOrdinal);
                writer.WriteString(source.ActionKind.Value);
                writer.WriteObjectRef(source.Target);
            }

            writer.WriteInt32(batch.ResourceIntents.Count);
            for (int index = 0; index < batch.ResourceIntents.Count; index++)
            {
                OwnedResourceIntent? intent = batch.ResourceIntents[index];
                if (intent is null)
                {
                    writer.WriteByte(0);
                    continue;
                }

                writer.WriteByte(1);
                writer.WriteByte((byte)intent.Operation);
                writer.WriteOwnedResourceKey(intent.Key);
            }

            writer.WriteInt32(batch.Budget.InstructionCap);
            writer.WriteInt32(batch.Budget.TargetCap);
            writer.WriteInt32(batch.Budget.CommandCap);
            writer.WriteInt32(batch.Budget.EventCap);
            writer.WriteUInt16(batch.Budget.CausalDepthCap);
            writer.WriteInt32(batch.Budget.ActivationWindowCap);
            writer.WriteInt32(batch.Budget.InstructionUsed);
            writer.WriteInt32(batch.Budget.TargetCount);
            writer.WriteInt32(batch.Budget.ActionCount);
            writer.WriteInt32(batch.Budget.CommandCount);
            writer.WriteInt32(batch.Budget.ResourceIntentCount);
            writer.WriteInt32(batch.Budget.CausalDepth);

            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(writer.Written, digest);
            Span<char> output = stackalloc char[71];
            "sha256:".AsSpan().CopyTo(output);
            const string Hex = "0123456789abcdef";
            for (int index = 0; index < digest.Length; index++)
            {
                byte value = digest[index];
                output[7 + (index * 2)] = Hex[value >> 4];
                output[7 + (index * 2) + 1] = Hex[value & 0x0f];
            }

            return new string(output);
        }
        finally
        {
            writer.Dispose();
        }
    }

    private struct Fnv1a64
    {
        private const ulong OffsetBasis = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        public ulong Value { get; private set; }

        public Fnv1a64()
        {
            Value = OffsetBasis;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddByte(byte value)
        {
            Value ^= value;
            Value *= Prime;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddInt32(int value)
        {
            uint bits = unchecked((uint)value);
            Value ^= (byte)bits;
            Value *= Prime;
            Value ^= (byte)(bits >> 8);
            Value *= Prime;
            Value ^= (byte)(bits >> 16);
            Value *= Prime;
            Value ^= (byte)(bits >> 24);
            Value *= Prime;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddInt64(long value)
        {
            AddUInt64(unchecked((ulong)value));
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddUInt64(ulong value)
        {
            Value ^= (byte)value;
            Value *= Prime;
            Value ^= (byte)(value >> 8);
            Value *= Prime;
            Value ^= (byte)(value >> 16);
            Value *= Prime;
            Value ^= (byte)(value >> 24);
            Value *= Prime;
            Value ^= (byte)(value >> 32);
            Value *= Prime;
            Value ^= (byte)(value >> 40);
            Value *= Prime;
            Value ^= (byte)(value >> 48);
            Value *= Prime;
            Value ^= (byte)(value >> 56);
            Value *= Prime;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddString(string? value)
        {
            if (value is null)
            {
                AddByte(0);
                return;
            }

            AddByte(1);
            bool ascii = true;
            for (int index = 0; index < value.Length; index++)
            {
                if (value[index] > 0x7f)
                {
                    ascii = false;
                    break;
                }
            }

            if (ascii)
            {
                AddInt32(value.Length);
                for (int index = 0; index < value.Length; index++)
                {
                    AddByte((byte)value[index]);
                }

                return;
            }

            int byteCount = Encoding.UTF8.GetByteCount(value);
            AddInt32(byteCount);
            if (byteCount == 0)
            {
                return;
            }

            if (byteCount <= 256)
            {
                Span<byte> buffer = stackalloc byte[256];
                Encoding.UTF8.GetBytes(value, buffer);
                for (int index = 0; index < byteCount; index++)
                {
                    AddByte(buffer[index]);
                }

                return;
            }

            byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                Encoding.UTF8.GetBytes(value, rented);
                for (int index = 0; index < byteCount; index++)
                {
                    AddByte(rented[index]);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddBytes(ReadOnlySpan<byte> bytes)
        {
            AddInt32(bytes.Length);
            for (int index = 0; index < bytes.Length; index++)
            {
                AddByte(bytes[index]);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddStableId(StableId id)
        {
            AddUInt64(id.High);
            AddUInt64(id.Low);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddOptionalTimePoint(TimePoint? point)
        {
            AddByte(point.HasValue ? (byte)1 : (byte)0);
            if (point is { } value)
            {
                AddString(value.Domain.Value);
                AddInt64(value.Units);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddOptionalObjectRef(ObjectRef? reference)
        {
            AddByte(reference.HasValue ? (byte)1 : (byte)0);
            if (reference is { } value)
            {
                AddUInt64(value.World.High);
                AddUInt64(value.World.Low);
                AddString(value.Kind.Value);
                AddStableId(value.Id);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void AddOwnedResourceKey(OwnedResourceKey key)
        {
            AddStableId(key.OwnerInstanceId);
            AddString(key.ResourceKindId);
            AddStableId(key.ResourceId);
        }
    }

    private ref struct CanonicalWriter
    {
        private readonly Span<byte> _fixed;
        private byte[]? _rented;
        private int _position;

        public CanonicalWriter(Span<byte> fixedBuffer)
        {
            _fixed = fixedBuffer;
            _rented = null;
            _position = 0;
        }

        public readonly ReadOnlySpan<byte> Written =>
            _rented is null ? _fixed.Slice(0, _position) : _rented.AsSpan(0, _position);

        private Span<byte> Buffer => _rented is null ? _fixed : _rented;

        public void WriteByte(byte value)
        {
            Ensure(1);
            Buffer[_position++] = value;
        }

        public void WriteBoolean(bool value) => WriteByte(value ? (byte)1 : (byte)0);

        public void WriteInt32(int value)
        {
            Ensure(sizeof(int));
            BinaryPrimitives.WriteInt32LittleEndian(Buffer.Slice(_position), value);
            _position += sizeof(int);
        }

        public void WriteUInt16(ushort value)
        {
            Ensure(sizeof(ushort));
            BinaryPrimitives.WriteUInt16LittleEndian(Buffer.Slice(_position), value);
            _position += sizeof(ushort);
        }

        public void WriteInt64(long value)
        {
            Ensure(sizeof(long));
            BinaryPrimitives.WriteInt64LittleEndian(Buffer.Slice(_position), value);
            _position += sizeof(long);
        }

        public void WriteString(string? value)
        {
            if (value is null)
            {
                WriteByte(0);
                return;
            }

            WriteByte(1);
            bool ascii = true;
            for (int index = 0; index < value.Length; index++)
            {
                if (value[index] > 0x7f)
                {
                    ascii = false;
                    break;
                }
            }

            if (ascii)
            {
                WriteInt32(value.Length);
                if (value.Length == 0)
                {
                    return;
                }

                Ensure(value.Length);
                Span<byte> destination = Buffer.Slice(_position, value.Length);
                for (int index = 0; index < value.Length; index++)
                {
                    destination[index] = (byte)value[index];
                }

                _position += value.Length;
                return;
            }

            int byteCount = Encoding.UTF8.GetByteCount(value);
            WriteInt32(byteCount);
            if (byteCount == 0)
            {
                return;
            }

            Ensure(byteCount);
            int written = Encoding.UTF8.GetBytes(value, Buffer.Slice(_position, byteCount));
            _position += written;
        }

        public void WriteStableId(StableId id)
        {
            WriteInt64(unchecked((long)id.High));
            WriteInt64(unchecked((long)id.Low));
        }

        public void WriteObjectRef(ObjectRef reference)
        {
            WriteStableId(new StableId(reference.World.High, reference.World.Low));
            WriteString(reference.Kind.Value);
            WriteStableId(reference.Id);
        }

        public void WriteOwnedResourceKey(OwnedResourceKey key)
        {
            WriteStableId(key.OwnerInstanceId);
            WriteString(key.ResourceKindId);
            WriteStableId(key.ResourceId);
        }

        public void Dispose()
        {
            if (_rented is not null)
            {
                ArrayPool<byte>.Shared.Return(_rented);
                _rented = null;
            }
        }

        private void Ensure(int additional)
        {
            if (_position + additional <= Buffer.Length)
            {
                return;
            }

            int required = _position + additional;
            byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(required, 1024));
            Written.CopyTo(rented);
            if (_rented is not null)
            {
                ArrayPool<byte>.Shared.Return(_rented);
            }

            _rented = rented;
        }
    }
}

internal interface ITrustedReadOnlyList
{
}

internal sealed class TrustedReadOnlyList<T> : IReadOnlyList<T>, ITrustedReadOnlyList
{
    private readonly T[] _items;

    public TrustedReadOnlyList(T[] items)
    {
        _items = items;
    }

    public int Count => _items.Length;

    public T this[int index] => _items[index];

    public IEnumerator<T> GetEnumerator()
    {
        for (int index = 0; index < _items.Length; index++)
        {
            yield return _items[index];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Outcome of one action batch commit attempt, including per-command results and committed resources.</summary>
public sealed record RuleActionBatchResult(
    bool Committed,
    ErrorCode ErrorCode,
    string? Reason,
    IReadOnlyList<CommandResult> CommandResults,
    IReadOnlyList<OwnedResourceKey> CommittedOwnedResources)
{
    internal static readonly IReadOnlyList<RuleDiagnostic> EmptyDiagnostics =
        Array.Empty<RuleDiagnostic>();

    public int EventCount { get; init; }

    public IReadOnlyList<RuleDiagnostic> Diagnostics { get; init; } =
        EmptyDiagnostics;
}

/// <summary>Strongly typed commit port for one action batch.</summary>
public interface IRuleActionBatchCommitter
{
    RuleActionBatchResult Commit(RuleActionBatch batch, long tick);
}

/// <summary>
/// Default action batch committer that feeds typed commands through a single <see cref="IntentBuffer"/> into the
/// world's <see cref="ICommitCoordinator"/>. Admission validation and budget checks complete before the
/// coordinator is called; all per-command results are returned to the caller for diagnostics.
/// </summary>
public sealed class RuleActionBatchCommitter : IRuleActionBatchCommitter
{
    public const string DefaultProcessorId = "gsr.rules";

    private static readonly IReadOnlyList<CommandResult> EmptyResults =
        Array.AsReadOnly(Array.Empty<CommandResult>());

    private static readonly IReadOnlyList<OwnedResourceKey> EmptyResources =
        Array.AsReadOnly(Array.Empty<OwnedResourceKey>());

    private readonly ICommitCoordinator _coordinator;
    private readonly string _processorId;
    private readonly int _partitionId;

    public RuleActionBatchCommitter(
        ICommitCoordinator coordinator,
        string processorId = DefaultProcessorId,
        int partitionId = 0)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        if (string.IsNullOrWhiteSpace(processorId))
        {
            throw new ArgumentException("Processor identifier must not be empty.", nameof(processorId));
        }

        if (partitionId < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(partitionId), "Partition identifier must be non-negative.");
        }

        _processorId = processorId;
        _partitionId = partitionId;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public RuleActionBatchResult Commit(RuleActionBatch batch, long tick)
    {
        if (batch is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Action batch is null.", RuleExecutionDiagnosticCodes.BatchNull);
        }

        if (tick < 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Commit tick must be non-negative.",
                RuleExecutionDiagnosticCodes.BatchTickInvalid);
        }

        if (batch.ReservedCommandBudget < 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Action batch reserved command budget is negative.",
                RuleExecutionDiagnosticCodes.BatchCommandBudgetExceeded);
        }

        if (batch.Commands.Count > batch.ReservedCommandBudget)
        {
            return Failure(
                ErrorCode.BudgetExceeded,
                "Action batch commands exceed its reserved command budget.",
                RuleExecutionDiagnosticCodes.BatchCommandBudgetExceeded);
        }

        IntentBuffer buffer = new(_processorId, _partitionId);
        for (int index = 0; index < batch.Commands.Count; index++)
        {
            Result<Unit> add = buffer.Add(batch.Commands[index]);
            if (!add.IsSuccess)
            {
                return Failure(
                    add.Error.Code == ErrorCode.None ? ErrorCode.InternalError : add.Error.Code,
                    add.Error.Message,
                    RuleExecutionDiagnosticCodes.BatchCommandsInvalid);
            }
        }

        CommitBatchResult commit = _coordinator.Commit(tick, new[] { buffer });
        int eventCount = 0;
        bool allAccepted = true;
        CommandResult? firstRejected = null;
        for (int index = 0; index < commit.Results.Count; index++)
        {
            CommandResult result = commit.Results[index];
            if (result.Accepted)
            {
                eventCount += result.Events is null ? 0 : result.Events.Count;
            }
            else
            {
                allAccepted = false;
                if (firstRejected is null)
                {
                    firstRejected = result;
                }
            }
        }

        if (commit.Results.Count != batch.Commands.Count)
        {
            CommandResult[] countMismatchResults = commit.Results.ToArray();
            return new RuleActionBatchResult(
                false,
                ErrorCode.CoreInvariantViolation,
                "Commit coordinator returned a result count different from the action batch command count.",
                Array.AsReadOnly(countMismatchResults),
                Array.AsReadOnly(Array.Empty<OwnedResourceKey>()))
            {
                EventCount = eventCount,
                Diagnostics = Array.AsReadOnly(new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.BatchCommandsInvalid,
                        "Commit coordinator returned a result count different from the action batch command count.",
                        "/commands",
                        true),
                }),
            };
        }

        if (!allAccepted)
        {
            ErrorCode code = firstRejected is null ? ErrorCode.CoreInvariantViolation : firstRejected.ErrorCode;
            if (code == ErrorCode.None)
            {
                code = ErrorCode.InternalError;
            }

            string reason = firstRejected?.Reason ?? "Action batch was rejected by the commit coordinator.";
            CommandResult[] resultArray = commit.Results.ToArray();
            return new RuleActionBatchResult(
                false,
                code,
                reason,
                Array.AsReadOnly(resultArray),
                Array.AsReadOnly(Array.Empty<OwnedResourceKey>()))
            {
                EventCount = eventCount,
                Diagnostics = Array.AsReadOnly(new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.CommitRejected,
                        reason,
                        "/commands",
                        true),
                }),
            };
        }

        IReadOnlyList<OwnedResourceKey> committedResources;
        int addCount = 0;
        for (int index = 0; index < batch.ResourceIntents.Count; index++)
        {
            if (batch.ResourceIntents[index].Operation == OwnedResourceOperation.Add)
            {
                addCount++;
            }
        }

        if (addCount == 0)
        {
            committedResources = EmptyResources;
        }
        else
        {
            OwnedResourceKey[] resources = new OwnedResourceKey[addCount];
            int destination = 0;
            for (int index = 0; index < batch.ResourceIntents.Count; index++)
            {
                OwnedResourceIntent intent = batch.ResourceIntents[index];
                if (intent.Operation == OwnedResourceOperation.Add)
                {
                    resources[destination++] = intent.Key;
                }
            }

            committedResources = Array.AsReadOnly(resources);
        }

        return new RuleActionBatchResult(
            true,
            ErrorCode.None,
            null,
            commit.Results,
            committedResources)
        {
            EventCount = eventCount,
            Diagnostics = RuleActionBatchResult.EmptyDiagnostics,
        };
    }

    private static RuleActionBatchResult Failure(ErrorCode errorCode, string reason, string diagnosticCode)
    {
        return new RuleActionBatchResult(
            false,
            errorCode,
            reason,
            EmptyResults,
            EmptyResources)
        {
            Diagnostics = Array.AsReadOnly(new[]
            {
                new RuleDiagnostic(diagnosticCode, reason, "/commands", true),
            }),
        };
    }
}

/// <summary>Validation outcome for one action batch before commit.</summary>
public sealed record RuleActionBatchValidationResult(
    bool IsValid,
    ErrorCode ErrorCode,
    IReadOnlyList<RuleDiagnostic> Diagnostics);

/// <summary>
/// Deterministic pre-commit validation of definition hash, instance CAS version token, causality/depth, command
/// metadata, command/source alignment, budgets, and owned-resource intents.
/// </summary>
public static class RuleActionBatchValidator
{
    private static readonly IReadOnlyList<RuleDiagnostic> EmptyDiagnostics =
        Array.Empty<RuleDiagnostic>();

    private static readonly RuleActionBatchValidationResult ValidResult = new(
        true,
        ErrorCode.None,
        EmptyDiagnostics);

    public static RuleActionBatchValidationResult Validate(
        RuleActionBatch? batch,
        RuleInstanceRecord? instance,
        CompiledRulePlan? plan,
        in RuleEvaluationContext context,
        long tick)
    {
        return ValidateCore(batch, instance, plan, context, tick);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static RuleActionBatchValidationResult ValidateCore(
        RuleActionBatch? batch,
        RuleInstanceRecord? instance,
        CompiledRulePlan? plan,
        in RuleEvaluationContext context,
        long tick)
    {
        if (tick < 0)
        {
            return Failure(ErrorCode.ValidationFailed, RuleExecutionDiagnosticCodes.BatchTickInvalid,
                "Commit tick must be non-negative.", "/batch/tick");
        }

        if (context is null)
        {
            return Failure(ErrorCode.InvalidArgument, RuleExecutionDiagnosticCodes.ContextNull,
                "Rule evaluation context is null.", "/context");
        }

        if (batch is null)
        {
            return Failure(ErrorCode.InvalidArgument, RuleExecutionDiagnosticCodes.BatchNull,
                "Action batch is null.", "/batch");
        }

        if (instance is null)
        {
            return Failure(ErrorCode.InvalidArgument, RuleExecutionDiagnosticCodes.BatchInstanceNull,
                "Rule instance record is null.", "/batch/instance");
        }

        if (plan?.Definition is null)
        {
            return Failure(ErrorCode.InvalidArgument, RuleExecutionDiagnosticCodes.BatchPlanNull,
                "Compiled rule plan is null.", "/batch/plan");
        }

        if (batch.RuleInstanceId.IsEmpty || batch.RuleInstanceId != instance.InstanceId)
        {
            return Failure(ErrorCode.ValidationFailed, RuleExecutionDiagnosticCodes.BatchInstanceMismatch,
                "Action batch rule instance identifier does not match the instance record.",
                "/batch/ruleInstanceId");
        }

        if (string.IsNullOrWhiteSpace(batch.DefinitionHash) ||
            !string.Equals(batch.DefinitionHash, plan.PlanHash, StringComparison.Ordinal))
        {
            return Failure(ErrorCode.ValidationFailed, RuleExecutionDiagnosticCodes.BatchDefinitionHashMismatch,
                "Action batch definition hash does not match the compiled plan hash.", "/batch/definitionHash");
        }

        if (string.IsNullOrWhiteSpace(plan.PlanHash))
        {
            return Failure(ErrorCode.ValidationFailed, RuleExecutionDiagnosticCodes.PlanHashInvalid,
                "Compiled rule plan hash is empty.", "/plan/planHash");
        }

        // A token derived from this very record equals its recomputation, so the comparison cannot fail.
        if (!batch.DerivesExpectedInstanceVersionFrom(instance) &&
            batch.ExpectedInstanceVersion != RuleActionBatch.ComputeInstanceVersion(instance))
        {
            return Failure(ErrorCode.ConcurrencyConflict,
                RuleExecutionDiagnosticCodes.BatchInstanceVersionMismatch,
                "Action batch expected instance version does not match the current instance CAS token.",
                "/batch/expectedInstanceVersion");
        }

        if (batch.Causality != context.Causality)
        {
            return Failure(ErrorCode.ValidationFailed, RuleExecutionDiagnosticCodes.BatchCausalityMismatch,
                "Action batch causality does not match the evaluation context causality.", "/batch/causality");
        }

        RuleExecutionBudget budget = plan.Definition.Budget;
        if (batch.CausalDepth > budget.MaxCausalDepth)
        {
            return Failure(ErrorCode.BudgetExceeded, RuleExecutionDiagnosticCodes.BatchCausalDepthExceeded,
                "Action batch causal depth exceeds the rule execution budget.", "/batch/causalDepth");
        }

        if (batch.ReservedCommandBudget < 0 || batch.Commands.Count > batch.ReservedCommandBudget)
        {
            return Failure(ErrorCode.BudgetExceeded, RuleExecutionDiagnosticCodes.BatchCommandBudgetExceeded,
                "Action batch commands exceed the reserved command budget.", "/batch/reservedCommandBudget");
        }

        if (batch.Commands.Count > budget.MaxCommands)
        {
            return Failure(ErrorCode.BudgetExceeded, RuleExecutionDiagnosticCodes.BatchCommandBudgetExceeded,
                "Action batch commands exceed the rule command budget.", "/batch/commands");
        }

        if (batch.Commands.Count > budget.MaxEvents)
        {
            return Failure(ErrorCode.BudgetExceeded, RuleExecutionDiagnosticCodes.BatchEventBudgetExceeded,
                "Action batch command count exceeds the rule event budget.", "/batch/commands");
        }

        Result<Unit> commandsValidation = ValidateCommands(batch.Commands);
        if (!commandsValidation.IsSuccess)
        {
            return Failure(ErrorCode.ValidationFailed, RuleExecutionDiagnosticCodes.BatchCommandsInvalid,
                commandsValidation.Error.Message, "/batch/commands");
        }

        // Evaluator-built batches map every command to a validated planned action, so these checks hold by construction.
        IReadOnlyList<RuleActionCommandSource> commandSources = batch.CommandSources;
        if (commandSources is not LazyCommandSourceList && commandSources.Count > 0)
        {
            if (commandSources.Count != batch.Commands.Count)
            {
                return Failure(ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.BatchCommandSourcesInvalid,
                    "Action batch command source count does not match the command count.", "/batch/commandSources");
            }

            for (int index = 0; index < commandSources.Count; index++)
            {
                RuleActionCommandSource? source = commandSources[index];
                if (source is null ||
                    source.CommandOrdinal != index ||
                    source.ActionOrdinal < 0 ||
                    string.IsNullOrWhiteSpace(source.ActionKind.Value) ||
                    !IsValidObjectRef(source.Target))
                {
                    return Failure(ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.BatchCommandSourcesInvalid,
                        "Action batch command source metadata is invalid.",
                        "/batch/commandSources/" + index.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        for (int index = 0; index < batch.ResourceIntents.Count; index++)
        {
            OwnedResourceIntent? intent = batch.ResourceIntents[index];
            if (intent is null ||
                !IsDefinedOperation(intent.Operation) ||
                intent.Key.OwnerInstanceId != batch.RuleInstanceId ||
                !IsValidOwnedResourceKey(intent.Key))
            {
                return Failure(ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.BatchResourceIntentsInvalid,
                    "Action batch owned resource intent is invalid or has a mismatched owner.",
                    "/batch/resourceIntents/" + index.ToString(CultureInfo.InvariantCulture));
            }
        }

        return ValidResult;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Result<Unit> ValidateCommands(IReadOnlyList<ICommand> commands)
    {
        if (commands.Count <= 8)
        {
            for (int index = 0; index < commands.Count; index++)
            {
                ICommand? command = commands[index];
                if (command is null ||
                    command.Id.IsEmpty ||
                    string.IsNullOrWhiteSpace(command.Schema.Value) ||
                    command.SchemaVersion <= 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Action batch contains an invalid command at index " +
                        index.ToString(CultureInfo.InvariantCulture) + ".",
                        $"Index={index}."));
                }

                for (int previousIndex = 0; previousIndex < index; previousIndex++)
                {
                    if (commands[previousIndex].Id.Equals(command.Id))
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Action batch contains a duplicated command identifier.",
                            $"Index={index}."));
                    }
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        HashSet<CommandId> seen = new();
        for (int index = 0; index < commands.Count; index++)
        {
            ICommand? command = commands[index];
            if (command is null ||
                command.Id.IsEmpty ||
                string.IsNullOrWhiteSpace(command.Schema.Value) ||
                command.SchemaVersion <= 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action batch contains an invalid command at index " +
                    index.ToString(CultureInfo.InvariantCulture) + ".",
                    $"Index={index}."));
            }

            if (!seen.Add(command.Id))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action batch contains a duplicated command identifier.",
                    $"Index={index}."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IsDefinedOperation(OwnedResourceOperation operation)
        => operation is OwnedResourceOperation.Add
            or OwnedResourceOperation.Remove
            or OwnedResourceOperation.Transfer;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IsValidOwnedResourceKey(OwnedResourceKey key)
        => !key.OwnerInstanceId.IsEmpty &&
            !string.IsNullOrWhiteSpace(key.ResourceKindId) &&
            !key.ResourceId.IsEmpty;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IsValidObjectRef(ObjectRef reference)
        => !reference.World.IsEmpty &&
            !string.IsNullOrWhiteSpace(reference.Kind.Value) &&
            !reference.Id.IsEmpty;

    private static RuleActionBatchValidationResult Failure(
        ErrorCode errorCode,
        string diagnosticCode,
        string message,
        string pointer)
    {
        return new RuleActionBatchValidationResult(
            false,
            errorCode,
            Array.AsReadOnly(new[] { new RuleDiagnostic(diagnosticCode, message, pointer, true) }));
    }
}
