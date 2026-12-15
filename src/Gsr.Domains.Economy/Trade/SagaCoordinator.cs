using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Outbox;

namespace Gsr.Domains.Economy.Contracts
{
    /// <summary>
    /// Logical simulation tick source injected into workflow, outbox, and trade components. Implementations must
    /// never read wall-clock time.
    /// </summary>
    public interface ILogicalTickSource
    {
        long CurrentTick { get; }
    }

    /// <summary>Stable identifier of one long-running saga workflow instance.</summary>
    public readonly record struct WorkflowId(StableId Value) : IComparable<WorkflowId>
    {
        public bool IsEmpty => Value.IsEmpty;

        public int CompareTo(WorkflowId other) => Value.CompareTo(other.Value);

        /// <summary>Deterministically derives a workflow id using the versioned stable-id derivation algorithm.</summary>
        public static Result<WorkflowId> Derive(StableId parent, string? creationNamespace, ulong ordinal)
        {
            Result<StableId> derived = StableIdDerivation.Derive(parent, creationNamespace, ordinal);
            if (!derived.IsSuccess)
            {
                return Result<WorkflowId>.Failure(derived.Error);
            }

            return derived.Value.IsEmpty
                ? Result<WorkflowId>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Workflow id derivation produced an empty identifier."))
                : Result<WorkflowId>.Success(new WorkflowId(derived.Value));
        }
    }

    /// <summary>Stable identifier of one step inside a persisted workflow.</summary>
    public readonly record struct WorkflowStepId(string Value) : IComparable<WorkflowStepId>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(WorkflowStepId other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Stable kind of a workflow step, used to resolve the non-persisted runtime executor port.</summary>
    public readonly record struct StepKindId(string Value) : IComparable<StepKindId>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(StepKindId other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Stable identifier of the explicit compensation action associated with a step.</summary>
    public readonly record struct CompensationActionId(string Value) : IComparable<CompensationActionId>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(CompensationActionId other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Persisted lifecycle state of one saga workflow.</summary>
    public enum WorkflowState : byte
    {
        Created = 1,
        InProgress = 2,
        AwaitingReceipt = 3,
        AwaitingRetry = 4,
        Compensating = 5,
        Completed = 6,
        Compensated = 7,
        Failed = 8,
        ManualIntervention = 9,
    }

    /// <summary>Persisted lifecycle state of one workflow step.</summary>
    public enum WorkflowStepState : byte
    {
        Pending = 1,
        Prepared = 2,
        Reserved = 3,
        AwaitingReceipt = 4,
        Committed = 5,
        Failed = 6,
        Released = 7,
        CompensationPending = 8,
        Compensated = 9,
        CompensationFailed = 10,
        Skipped = 11,
        Superseded = 12,
    }

    /// <summary>Phase of the saga step state machine where a failure occurred.</summary>
    public enum SagaStepPhase : byte
    {
        Prepare = 1,
        Reserve = 2,
        Commit = 3,
        Receipt = 4,
        Release = 5,
        Compensate = 6,
    }

    /// <summary>Failure handling action configured per step or inherited from the workflow policy.</summary>
    public enum SagaFailureAction : byte
    {
        Release = 1,
        Compensate = 2,
        AwaitRetry = 3,
    }

    /// <summary>
    /// Step/workflow failure policy. <see cref="MaxAttempts"/> is the total number of attempts allowed when
    /// <see cref="SagaFailureAction.AwaitRetry"/> is selected.
    /// </summary>
    public sealed record SagaFailurePolicy(SagaFailureAction Action, int MaxAttempts)
    {
        public static SagaFailurePolicy Release { get; } = new(SagaFailureAction.Release, 1);

        public static SagaFailurePolicy Compensate { get; } = new(SagaFailureAction.Compensate, 1);
    }

    /// <summary>Workflow-level failure defaults and exhausted-retry behavior.</summary>
    public sealed record SagaWorkflowPolicy(
        SagaFailurePolicy DefaultStepPolicy,
        SagaFailureAction ExhaustedRetryAction = SagaFailureAction.Compensate)
    {
        public static SagaWorkflowPolicy Default { get; } = new(SagaFailurePolicy.Compensate, SagaFailureAction.Compensate);
    }

    /// <summary>Stable definition of one step in a workflow plan.</summary>
    public sealed record WorkflowStepDefinition(
        WorkflowStepId StepId,
        StepKindId Kind,
        string Name,
        IdempotencyKey IdempotencyKey,
        SchemaId InputSchema,
        int InputSchemaVersion,
        ReadOnlyMemory<byte> InputPayload,
        SchemaId OutputSchema,
        int OutputSchemaVersion,
        CompensationActionId CompensationActionId,
        SagaFailurePolicy? FailurePolicy = null);

    /// <summary>Declarative workflow plan supplied to the coordinator at start time.</summary>
    public sealed record WorkflowPlan(
        WorkflowId Id,
        WorldId WorldId,
        SchemaId DefinitionSchema,
        int DefinitionSchemaVersion,
        SagaWorkflowPolicy Policy,
        IReadOnlyList<WorkflowStepDefinition> Steps);

    /// <summary>Stable identifier of an external delivery receipt.</summary>
    public readonly record struct ExternalReceiptId(string Value) : IComparable<ExternalReceiptId>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(ExternalReceiptId other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Typed external receipt applied to a step that awaits asynchronous delivery confirmation.</summary>
    public sealed record ExternalReceipt(
        ExternalReceiptId ReceiptId,
        bool Accepted,
        SchemaId Schema,
        int SchemaVersion,
        ReadOnlyMemory<byte> Payload,
        GsrError? Error = null);

    /// <summary>Typed outbox intent returned by a step executor after a logical commit or compensation.</summary>
    public sealed record SagaOutboxIntent(
        EventTypeId EventType,
        SchemaId Schema,
        int SchemaVersion,
        OutboxOwner Owner,
        OutboxTarget Target,
        ReadOnlyMemory<byte> Payload);

    /// <summary>Read-only execution context passed to step executor phases.</summary>
    public sealed record SagaStepContext(
        WorkflowId WorkflowId,
        WorldId WorldId,
        WorkflowStepId StepId,
        StepKindId Kind,
        CompensationActionId CompensationActionId,
        IdempotencyKey IdempotencyKey,
        SchemaId InputSchema,
        int InputSchemaVersion,
        ReadOnlyMemory<byte> InputPayload,
        ReservationToken? Reservation,
        ExternalReceipt? ExternalReceipt,
        OutboxId? RequestOutboxId,
        int Attempt,
        long Tick,
        IReadOnlyList<WorkflowStepRecord> Steps);

    /// <summary>Read-only execution context passed to compensation executors.</summary>
    public sealed record SagaCompensationContext(
        WorkflowId WorkflowId,
        WorldId WorldId,
        WorkflowStepId StepId,
        StepKindId Kind,
        CompensationActionId CompensationActionId,
        IdempotencyKey IdempotencyKey,
        IdempotencyKey CompensationIdempotencyKey,
        SchemaId InputSchema,
        int InputSchemaVersion,
        ReadOnlyMemory<byte> InputPayload,
        ReservationToken? Reservation,
        ExternalReceipt? ExternalReceipt,
        OutboxId? RequestOutboxId,
        ReadOnlyMemory<byte> OutputPayload,
        int CompensationAttempt,
        long Tick,
        IReadOnlyList<WorkflowStepRecord> Steps);

    /// <summary>Result of the Reserve phase of a step, optionally carrying a reservation token.</summary>
    public sealed record SagaStepReserveResult(ReservationToken? Reservation);

    /// <summary>Result of the Commit phase of a step, including output payload and post-commit outbox intents.</summary>
    public sealed record SagaStepCommitResult(
        ReadOnlyMemory<byte> OutputPayload,
        bool AwaitingExternalReceipt,
        IReadOnlyList<SagaOutboxIntent> OutboxIntents);

    /// <summary>Result of a Release phase action.</summary>
    public sealed record SagaStepReleaseResult(
        long? LedgerSequence,
        IReadOnlyList<SagaOutboxIntent> OutboxIntents);

    /// <summary>Result of a Compensate phase action.</summary>
    public sealed record SagaStepCompensationResult(
        ReadOnlyMemory<byte> OutputPayload,
        long? LedgerSequence,
        IReadOnlyList<SagaOutboxIntent> OutboxIntents);

    /// <summary>
    /// Runtime strategy port for a step kind. Implementations are injected and never persisted. Prepare validates
    /// without mutating authoritative state; Reserve acquires reservations; Commit applies the step's effect;
    /// Release releases uncommitted reservations under the Release failure policy.
    /// </summary>
    public interface ISagaStepExecutor
    {
        Result<Unit> Prepare(in SagaStepContext context);

        Result<SagaStepReserveResult> Reserve(in SagaStepContext context);

        Result<SagaStepCommitResult> Commit(in SagaStepContext context);

        Result<SagaStepReleaseResult> Release(in SagaStepContext context);
    }

    /// <summary>
    /// Runtime compensation strategy port for a step kind. Compensation writes reverse ledger entries or invokes
    /// domain compensation actions and never restores historical object snapshots.
    /// </summary>
    public interface ISagaCompensationExecutor
    {
        Result<SagaStepCompensationResult> Compensate(in SagaCompensationContext context);
    }

    /// <summary>Persisted state of one workflow step. All collections and payloads are immutable copies.</summary>
    public sealed record WorkflowStepRecord(
        WorkflowStepDefinition Definition,
        SagaFailurePolicy FailurePolicy,
        WorkflowStepState State,
        int Attempts,
        int CompensationAttempts,
        ReservationToken? Reservation,
        OutboxId? RequestOutboxId,
        ExternalReceipt? ExternalReceipt,
        ReadOnlyMemory<byte> OutputPayload,
        ReadOnlyMemory<byte> CompensationPayload,
        IReadOnlyList<OutboxId> OutboxIds,
        IReadOnlyList<InboxDedupeKey> InboxKeys,
        long? LedgerSequence,
        SagaStepPhase? FailurePhase,
        GsrError? LastError,
        GsrError? CompensationError,
        SagaFailureAction? PendingRollbackAction,
        long UpdatedTick)
    {
        public WorkflowStepId StepId => Definition.StepId;

        public StepKindId Kind => Definition.Kind;

        public string Name => Definition.Name;

        public IdempotencyKey IdempotencyKey => Definition.IdempotencyKey;

        public SchemaId InputSchema => Definition.InputSchema;

        public int InputSchemaVersion => Definition.InputSchemaVersion;

        public SchemaId OutputSchema => Definition.OutputSchema;

        public int OutputSchemaVersion => Definition.OutputSchemaVersion;

        public CompensationActionId CompensationActionId => Definition.CompensationActionId;
    }

    /// <summary>Explicit export/restore DTO for one workflow instance.</summary>
    public sealed record WorkflowSnapshot(
        WorkflowId Id,
        WorldId WorldId,
        SchemaId DefinitionSchema,
        int DefinitionSchemaVersion,
        SagaWorkflowPolicy Policy,
        WorkflowState State,
        long Version,
        long CreatedTick,
        long UpdatedTick,
        IReadOnlyList<WorkflowStepRecord> Steps,
        long CompensationLedgerSequence,
        SagaFailureAction? RollbackMode,
        GsrError? FailureError,
        GsrError? LastError);

    /// <summary>Stable schema identifiers and versions for persisted saga snapshot DTOs.</summary>
    public static class SagaPersistenceSchemas
    {
        public static SchemaId WorkflowSnapshot { get; } = new("gsr.economy.saga-workflow-snapshot");
        public const int WorkflowSnapshotVersion = 1;

        public static SchemaId WorkflowStepRecord { get; } = new("gsr.economy.saga-workflow-step");
        public const int WorkflowStepRecordVersion = 1;
    }

    /// <summary>
    /// Deterministic idempotency key derivation for saga phases and outbox records. Keys are stable across restore
    /// and never depend on wall-clock time, random values, or hash-code ordering.
    /// </summary>
    public static class SagaIdempotency
    {
        private const int MaxKeyLength = 256;

        public static Result<IdempotencyKey> Derive(IdempotencyKey baseKey, string suffix)
        {
            Result<Unit> baseValidation = SagaContractValidation.ValidateIdempotencyKey(baseKey, nameof(baseKey));
            if (!baseValidation.IsSuccess)
            {
                return Result<IdempotencyKey>.Failure(baseValidation.Error);
            }

            Result<Unit> suffixValidation = ValidateSuffix(suffix);
            if (!suffixValidation.IsSuccess)
            {
                return Result<IdempotencyKey>.Failure(suffixValidation.Error);
            }

            string combined = baseKey.Value + "." + suffix;
            if (combined.Length <= MaxKeyLength)
            {
                IdempotencyKey candidate = new(combined);
                Result<Unit> candidateValidation = SagaContractValidation.ValidateIdempotencyKey(
                    candidate,
                    nameof(baseKey));
                return candidateValidation.IsSuccess
                    ? Result<IdempotencyKey>.Success(candidate)
                    : Result<IdempotencyKey>.Failure(candidateValidation.Error);
            }

            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(combined));
            IdempotencyKey hashed = new("gsr.derived." + Convert.ToHexString(digest).ToLowerInvariant());
            return Result<IdempotencyKey>.Success(hashed);
        }

        private static Result<Unit> ValidateSuffix(string? suffix)
        {
            if (string.IsNullOrEmpty(suffix) || suffix.Length > 64)
            {
                return SagaContractValidation.InvalidArgument("Saga idempotency suffix is empty or too long.");
            }

            foreach (char character in suffix)
            {
                if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
                {
                    return SagaContractValidation.InvalidArgument("Saga idempotency suffix has invalid characters.");
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }
}

namespace Gsr.Domains.Economy.Trade
{
    /// <summary>
    /// Thread-safe saga coordinator implementing Prepare/Reserve/Commit step execution, optimistic workflow version
    /// checking, persistent retry/compensation state machines, and post-commit outbox enqueue. All state is held
    /// under one logical-committer lock; runtime executors are resolved by step kind and never serialized.
    /// </summary>
    public sealed class SagaCoordinator
    {
        private const int CommitPhaseCode = 1;
        private const int CompensatePhaseCode = 2;
        private const int ReleasePhaseCode = 3;
        private const ulong MaxIntentsPerPhase = 1000;

        private readonly object _gate = new();
        private readonly ILogicalTickSource _tickSource;
        private readonly OutboxStore _outbox;
        private readonly Dictionary<WorkflowId, WorkflowSnapshot> _workflows = new();
        private readonly Dictionary<StepKindId, ISagaStepExecutor> _stepExecutors = new();
        private readonly Dictionary<StepKindId, ISagaCompensationExecutor> _compensationExecutors = new();

        public SagaCoordinator(OutboxStore outbox, ILogicalTickSource tickSource)
        {
            ArgumentNullException.ThrowIfNull(outbox);
            ArgumentNullException.ThrowIfNull(tickSource);
            _outbox = outbox;
            _tickSource = tickSource;
        }

        public OutboxStore Outbox => _outbox;

        /// <summary>Registers the runtime executor for a step kind. Duplicate registration is rejected.</summary>
        public Result<Unit> RegisterStepExecutor(StepKindId kind, ISagaStepExecutor executor)
        {
            if (executor is null)
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Step executor is required."));
            }

            Result<Unit> kindValidation = SagaContractValidation.ValidateText(kind.Value, 128, nameof(kind));
            if (!kindValidation.IsSuccess)
            {
                return kindValidation;
            }

            lock (_gate)
            {
                if (_stepExecutors.ContainsKey(kind))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Step executor kind is already registered."));
                }

                _stepExecutors.Add(kind, executor);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>Registers the runtime compensation executor for a step kind. Duplicate registration is rejected.</summary>
        public Result<Unit> RegisterCompensationExecutor(StepKindId kind, ISagaCompensationExecutor executor)
        {
            if (executor is null)
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Compensation executor is required."));
            }

            Result<Unit> kindValidation = SagaContractValidation.ValidateText(kind.Value, 128, nameof(kind));
            if (!kindValidation.IsSuccess)
            {
                return kindValidation;
            }

            lock (_gate)
            {
                if (_compensationExecutors.ContainsKey(kind))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Compensation executor kind is already registered."));
                }

                _compensationExecutors.Add(kind, executor);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>Creates a new workflow in the Created state at version 1.</summary>
        public Result<WorkflowSnapshot> Start(WorkflowPlan? plan, long expectedVersion)
        {
            if (plan is null)
            {
                return Failure<WorkflowSnapshot>(new GsrError(ErrorCode.InvalidArgument, "Workflow plan is null."));
            }

            if (expectedVersion != 0)
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    "New workflow expected version must be zero."));
            }

            Result<Unit> validation = ValidatePlan(plan);
            if (!validation.IsSuccess)
            {
                return Failure<WorkflowSnapshot>(validation.Error);
            }

            if (_tickSource.CurrentTick < 0)
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Workflow logical tick cannot be negative."));
            }

            lock (_gate)
            {
                if (_workflows.ContainsKey(plan.Id))
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Workflow id is already registered."));
                }

                WorkflowSnapshot snapshot = BuildInitialSnapshot(plan, _tickSource.CurrentTick);
                _workflows.Add(snapshot.Id, snapshot);
                return Result<WorkflowSnapshot>.Success(CopySnapshot(snapshot));
            }
        }

        /// <summary>
        /// Advances the workflow by one step attempt (or resumes one pending rollback unit). A repeated call against
        /// an idempotently terminal or awaiting-receipt workflow returns the unchanged snapshot when the expected version
        /// matches. Step failures return an explicit failure while persisting the resulting workflow state.
        /// </summary>
        public Result<WorkflowSnapshot> Advance(WorkflowId id, long expectedVersion)
        {
            lock (_gate)
            {
                if (!_workflows.TryGetValue(id, out WorkflowSnapshot? snapshot))
                {
                    return Failure<WorkflowSnapshot>(WorkflowNotFound(id));
                }

                if (snapshot.Version != expectedVersion)
                {
                    return Failure<WorkflowSnapshot>(ConcurrencyConflict(id, expectedVersion, snapshot.Version));
                }

                return AdvanceLocked(snapshot);
            }
        }

        /// <summary>
        /// Drives the workflow through consecutive step attempts until it completes, awaits an external receipt,
        /// reaches a terminal state, or fails. The initial expected version is checked once under the coordinator lock.
        /// </summary>
        public Result<WorkflowSnapshot> RunToCompletion(WorkflowId id, long expectedVersion)
        {
            lock (_gate)
            {
                if (!_workflows.TryGetValue(id, out WorkflowSnapshot? snapshot))
                {
                    return Failure<WorkflowSnapshot>(WorkflowNotFound(id));
                }

                if (snapshot.Version != expectedVersion)
                {
                    return Failure<WorkflowSnapshot>(ConcurrencyConflict(id, expectedVersion, snapshot.Version));
                }

                WorkflowSnapshot current = snapshot;
                WorkflowState startingState = current.State;
                if (startingState == WorkflowState.ManualIntervention)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidState,
                        "Workflow requires RetryCompensation."));
                }

                if (IsIdempotentlyQuiescent(current))
                {
                    return Result<WorkflowSnapshot>.Success(CopySnapshot(current));
                }

                for (int guard = 0; guard <= current.Steps.Count * 4 + 8; guard++)
                {
                    Result<WorkflowSnapshot> advanced = AdvanceLocked(current);
                    current = _workflows[id];
                    if (!advanced.IsSuccess)
                    {
                        return advanced;
                    }

                    if (IsQuiescent(current))
                    {
                        return Result<WorkflowSnapshot>.Success(CopySnapshot(current));
                    }
                }

                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Workflow drive exceeded its deterministic step bound."));
            }
        }

        /// <summary>
        /// Records an external receipt for a step in the AwaitingReceipt state. Duplicate receipts with the same
        /// receipt id return the original outcome without repeating state changes, acks, or outbox entries.
        /// </summary>
        public Result<WorkflowSnapshot> RecordReceipt(
            WorkflowId id,
            WorkflowStepId stepId,
            long expectedVersion,
            ExternalReceipt? receipt)
        {
            lock (_gate)
            {
                if (!_workflows.TryGetValue(id, out WorkflowSnapshot? snapshot))
                {
                    return Failure<WorkflowSnapshot>(WorkflowNotFound(id));
                }

                if (snapshot.Version != expectedVersion)
                {
                    return Failure<WorkflowSnapshot>(ConcurrencyConflict(id, expectedVersion, snapshot.Version));
                }

                if (receipt is null)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(ErrorCode.InvalidArgument, "External receipt is null."));
                }

                Result<Unit> receiptValidation = ValidateReceipt(receipt);
                if (!receiptValidation.IsSuccess)
                {
                    return Failure<WorkflowSnapshot>(receiptValidation.Error);
                }

                int stepIndex = FindStepIndex(snapshot, stepId);
                if (stepIndex < 0)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(ErrorCode.NotFound, "Workflow step was not found."));
                }

                WorkflowStepRecord step = snapshot.Steps[stepIndex];
                if (step.ExternalReceipt is ExternalReceipt existingReceipt)
                {
                    if (existingReceipt.ReceiptId == receipt.ReceiptId)
                    {
                        if (existingReceipt.Accepted)
                        {
                            return Result<WorkflowSnapshot>.Success(CopySnapshot(snapshot));
                        }

                        return Failure<WorkflowSnapshot>(existingReceipt.Error ?? new GsrError(
                            ErrorCode.DomainRejected,
                            "ExternalReceiptRejected"));
                    }

                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        "Step already has an external receipt with a different identifier."));
                }

                if (step.State != WorkflowStepState.AwaitingReceipt)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidState,
                        "Step is not awaiting an external receipt."));
                }

                if (_tickSource.CurrentTick < 0)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Workflow logical tick cannot be negative."));
                }

                long tick = _tickSource.CurrentTick;
                ExternalReceipt receiptCopy = CopyReceipt(receipt)!;
                if (receipt.Accepted)
                {
                    return AcceptReceiptLocked(snapshot, stepIndex, receiptCopy, tick);
                }

                return RejectReceiptLocked(snapshot, stepIndex, receiptCopy, tick);
            }
        }

        /// <summary>
        /// Retries pending/failed compensation actions in deterministic reverse step order after a compensation failure
        /// placed the workflow in ManualIntervention.
        /// </summary>
        public Result<WorkflowSnapshot> RetryCompensation(WorkflowId id, long expectedVersion)
        {
            lock (_gate)
            {
                if (!_workflows.TryGetValue(id, out WorkflowSnapshot? snapshot))
                {
                    return Failure<WorkflowSnapshot>(WorkflowNotFound(id));
                }

                if (snapshot.Version != expectedVersion)
                {
                    return Failure<WorkflowSnapshot>(ConcurrencyConflict(id, expectedVersion, snapshot.Version));
                }

                if (snapshot.State is not (WorkflowState.ManualIntervention or WorkflowState.Compensating))
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidState,
                        "Workflow is not awaiting compensation retry."));
                }

                if (_tickSource.CurrentTick < 0)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Workflow logical tick cannot be negative."));
                }

                long tick = _tickSource.CurrentTick;
                List<WorkflowStepRecord> steps = [.. snapshot.Steps];
                bool anyReset = false;
                for (int index = 0; index < steps.Count; index++)
                {
                    WorkflowStepRecord step = steps[index];
                    if (step.State == WorkflowStepState.CompensationFailed)
                    {
                        if (step.PendingRollbackAction is null)
                        {
                            return Failure<WorkflowSnapshot>(new GsrError(
                                ErrorCode.CoreInvariantViolation,
                                "Compensation-failed step is missing its pending rollback action."));
                        }

                        steps[index] = step with
                        {
                            State = WorkflowStepState.CompensationPending,
                            CompensationError = null,
                            UpdatedTick = tick,
                        };
                        anyReset = true;
                    }
                }

                if (!anyReset && snapshot.State == WorkflowState.ManualIntervention)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidState,
                        "Manual-intervention workflow has no retryable compensation step."));
                }

                WorkflowSnapshot configured = snapshot with
                {
                    State = snapshot.State == WorkflowState.ManualIntervention ? WorkflowState.Compensating : snapshot.State,
                    Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                    UpdatedTick = tick,
                };
                GsrError rollbackError = snapshot.FailureError ?? snapshot.LastError ?? new GsrError(
                    ErrorCode.InvalidState,
                    "Workflow rollback has no recorded original failure.");
                return ExecuteRollbackLocked(configured, rollbackError, tick);
            }
        }

        /// <summary>Associates an already-recorded inbox dedupe key with one workflow step for recovery audits.</summary>
        public Result<WorkflowSnapshot> LinkInboxConsumption(
            WorkflowId id,
            WorkflowStepId stepId,
            long expectedVersion,
            InboxDedupeKey key)
        {
            Result<Unit> keyValidation = SagaContractValidation.ValidateInboxDedupeKey(key, nameof(key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<WorkflowSnapshot>(keyValidation.Error);
            }

            lock (_gate)
            {
                if (!_workflows.TryGetValue(id, out WorkflowSnapshot? snapshot))
                {
                    return Failure<WorkflowSnapshot>(WorkflowNotFound(id));
                }

                if (snapshot.Version != expectedVersion)
                {
                    return Failure<WorkflowSnapshot>(ConcurrencyConflict(id, expectedVersion, snapshot.Version));
                }

                int stepIndex = FindStepIndex(snapshot, stepId);
                if (stepIndex < 0)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(ErrorCode.NotFound, "Workflow step was not found."));
                }

                for (int index = 0; index < snapshot.Steps.Count; index++)
                {
                    WorkflowStepRecord candidate = snapshot.Steps[index];
                    if (candidate.InboxKeys.Contains(key))
                    {
                        if (index == stepIndex)
                        {
                            return Result<WorkflowSnapshot>.Success(CopySnapshot(snapshot));
                        }

                        return Failure<WorkflowSnapshot>(new GsrError(
                            ErrorCode.DuplicateIdentity,
                            "Inbox dedupe key is already associated with another workflow step."));
                    }
                }

                if (_tickSource.CurrentTick < 0)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Workflow logical tick cannot be negative."));
                }

                List<InboxDedupeKey> keys = [.. snapshot.Steps[stepIndex].InboxKeys, key];
                keys.Sort(CompareInboxDedupeKey);
                List<WorkflowStepRecord> steps = [.. snapshot.Steps];
                steps[stepIndex] = steps[stepIndex] with
                {
                    InboxKeys = new ReadOnlyCollection<InboxDedupeKey>(keys),
                    UpdatedTick = _tickSource.CurrentTick,
                };
                WorkflowSnapshot updated = snapshot with
                {
                    Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                    Version = snapshot.Version + 1,
                    UpdatedTick = _tickSource.CurrentTick,
                };
                _workflows[snapshot.Id] = updated;
                return Result<WorkflowSnapshot>.Success(CopySnapshot(updated));
            }
        }

        /// <summary>Reads an immutable copy of one workflow snapshot.</summary>
        public Result<WorkflowSnapshot> ReadSnapshot(WorkflowId id)
        {
            lock (_gate)
            {
                return _workflows.TryGetValue(id, out WorkflowSnapshot? snapshot)
                    ? Result<WorkflowSnapshot>.Success(CopySnapshot(snapshot))
                    : Failure<WorkflowSnapshot>(WorkflowNotFound(id));
            }
        }

        /// <summary>Exports an immutable workflow snapshot suitable for persistence.</summary>
        public Result<WorkflowSnapshot> ExportSnapshot(WorkflowId id)
        {
            return ReadSnapshot(id);
        }

        /// <summary>
        /// Restores a workflow snapshot after validating field invariants, unique step identities, and state shape.
        /// The snapshot is copied defensively; an existing workflow id is never overwritten.
        /// </summary>
        public Result<Unit> RestoreSnapshot(WorkflowSnapshot? snapshot)
        {
            Result<Unit> validation = ValidateSnapshotForRestore(snapshot);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            WorkflowSnapshot copy = CopySnapshot(snapshot!);
            lock (_gate)
            {
                if (_workflows.ContainsKey(copy.Id))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Workflow id is already registered."));
                }

                _workflows.Add(copy.Id, copy);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        private Result<WorkflowSnapshot> AdvanceLocked(WorkflowSnapshot snapshot)
        {
            switch (snapshot.State)
            {
                case WorkflowState.Completed:
                case WorkflowState.Failed:
                case WorkflowState.Compensated:
                case WorkflowState.AwaitingReceipt:
                    return Result<WorkflowSnapshot>.Success(CopySnapshot(snapshot));
                case WorkflowState.ManualIntervention:
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidState,
                        "Workflow requires RetryCompensation."));
                case WorkflowState.Compensating:
                    {
                        if (_tickSource.CurrentTick < 0)
                        {
                            return Failure<WorkflowSnapshot>(new GsrError(
                                ErrorCode.InvalidArgument,
                                "Workflow logical tick cannot be negative."));
                        }

                        GsrError rollbackError = snapshot.FailureError ?? snapshot.LastError ?? new GsrError(
                            ErrorCode.InvalidState,
                            "Workflow rollback has no recorded original failure.");
                        return ExecuteRollbackLocked(snapshot, rollbackError, _tickSource.CurrentTick);
                    }

                case WorkflowState.Created:
                case WorkflowState.InProgress:
                case WorkflowState.AwaitingRetry:
                    return AdvanceStepLocked(snapshot);
                default:
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Workflow state is undefined."));
            }
        }

        private Result<WorkflowSnapshot> AdvanceStepLocked(WorkflowSnapshot snapshot)
        {
            int currentIndex = -1;
            for (int index = 0; index < snapshot.Steps.Count; index++)
            {
                WorkflowStepState state = snapshot.Steps[index].State;
                if (state == WorkflowStepState.Committed)
                {
                    continue;
                }

                currentIndex = index;
                break;
            }

            if (currentIndex < 0)
            {
                for (int index = 0; index < snapshot.Steps.Count; index++)
                {
                    if (snapshot.Steps[index].State != WorkflowStepState.Committed)
                    {
                        return Failure<WorkflowSnapshot>(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Workflow contains a non-committed step while reporting completion."));
                    }
                }

                if (_tickSource.CurrentTick < 0)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Workflow logical tick cannot be negative."));
                }

                long tick = _tickSource.CurrentTick;
                WorkflowSnapshot completed = snapshot with
                {
                    State = WorkflowState.Completed,
                    Version = snapshot.Version + 1,
                    UpdatedTick = tick,
                    LastError = null,
                };
                _workflows[snapshot.Id] = completed;
                return Result<WorkflowSnapshot>.Success(CopySnapshot(completed));
            }

            WorkflowStepRecord step = snapshot.Steps[currentIndex];
            for (int index = currentIndex + 1; index < snapshot.Steps.Count; index++)
            {
                WorkflowStepState laterState = snapshot.Steps[index].State;
                if (laterState != WorkflowStepState.Pending)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Workflow has a step executed out of order."));
                }
            }

            if (step.State == WorkflowStepState.AwaitingReceipt)
            {
                if (snapshot.State == WorkflowState.AwaitingReceipt)
                {
                    return Result<WorkflowSnapshot>.Success(CopySnapshot(snapshot));
                }

                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Workflow state does not reflect an awaiting-receipt step."));
            }

            if (step.State is not (WorkflowStepState.Pending
                or WorkflowStepState.Prepared
                or WorkflowStepState.Reserved
                or WorkflowStepState.Failed))
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Workflow step is not in an executable state."));
            }

            if (step.State == WorkflowStepState.Failed && step.FailurePolicy.Action != SagaFailureAction.AwaitRetry)
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Failed step with rollback policy was not rolled back."));
            }

            if (step.State == WorkflowStepState.Failed &&
                step.FailurePhase is null &&
                step.FailurePolicy.Action == SagaFailureAction.AwaitRetry)
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Failed retryable step is missing its failure phase."));
            }

            if (_tickSource.CurrentTick < 0)
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Workflow logical tick cannot be negative."));
            }

            long tickNow = _tickSource.CurrentTick;
            if (step.State == WorkflowStepState.Failed && step.FailurePhase == SagaStepPhase.Receipt)
            {
                if (step.Attempts == int.MaxValue)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Workflow step attempt counter overflow."));
                }

                List<WorkflowStepRecord> retrySteps = [.. snapshot.Steps];
                retrySteps[currentIndex] = step with
                {
                    State = WorkflowStepState.AwaitingReceipt,
                    Attempts = step.Attempts + 1,
                    ExternalReceipt = null,
                    FailurePhase = null,
                    LastError = null,
                    UpdatedTick = tickNow,
                };
                WorkflowSnapshot retryingReceipt = snapshot with
                {
                    State = WorkflowState.AwaitingReceipt,
                    Version = snapshot.Version + 1,
                    UpdatedTick = tickNow,
                    LastError = null,
                    Steps = new ReadOnlyCollection<WorkflowStepRecord>(retrySteps),
                };
                _workflows[snapshot.Id] = retryingReceipt;
                return Result<WorkflowSnapshot>.Success(CopySnapshot(retryingReceipt));
            }

            if (!_stepExecutors.TryGetValue(step.Definition.Kind, out ISagaStepExecutor? executor))
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.NotFound,
                    "Step executor is not registered for this step kind."));
            }

            int attemptNumber;
            if (step.State == WorkflowStepState.Failed || step.State == WorkflowStepState.Pending)
            {
                if (step.Attempts == int.MaxValue)
                {
                    return Failure<WorkflowSnapshot>(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Workflow step attempt counter overflow."));
                }

                attemptNumber = step.Attempts + 1;
            }
            else
            {
                attemptNumber = Math.Max(1, step.Attempts);
            }

            SagaStepPhase startPhase;
            if (step.State == WorkflowStepState.Failed)
            {
                startPhase = step.FailurePhase!.Value;
            }
            else
            {
                startPhase = step.State switch
                {
                    WorkflowStepState.Pending => SagaStepPhase.Prepare,
                    WorkflowStepState.Prepared => SagaStepPhase.Reserve,
                    WorkflowStepState.Reserved => SagaStepPhase.Commit,
                    _ => SagaStepPhase.Commit,
                };
            }

            WorkflowStepRecord working = step with
            {
                Attempts = attemptNumber,
                UpdatedTick = tickNow,
                State = startPhase == SagaStepPhase.Prepare
                    ? WorkflowStepState.Pending
                    : startPhase == SagaStepPhase.Reserve
                        ? WorkflowStepState.Prepared
                        : WorkflowStepState.Reserved,
            };
            List<WorkflowStepRecord> workingSteps = [.. snapshot.Steps];
            workingSteps[currentIndex] = working;

            if (startPhase is SagaStepPhase.Prepare)
            {
                SagaStepContext prepareContext = BuildStepContext(snapshot, working, workingSteps, tickNow);
                Result<Unit> prepared = executor.Prepare(prepareContext);
                if (!prepared.IsSuccess)
                {
                    return HandleStepFailureLocked(
                        snapshot,
                        workingSteps,
                        currentIndex,
                        working,
                        SagaStepPhase.Prepare,
                        prepared.Error,
                        tickNow);
                }

                working = working with
                {
                    State = WorkflowStepState.Prepared,
                    LastError = null,
                    FailurePhase = null,
                    CompensationError = null,
                    UpdatedTick = tickNow,
                };
                workingSteps[currentIndex] = working;
            }

            if (startPhase is SagaStepPhase.Prepare or SagaStepPhase.Reserve)
            {
                SagaStepContext reserveContext = BuildStepContext(snapshot, working, workingSteps, tickNow);
                Result<SagaStepReserveResult> reserved = executor.Reserve(reserveContext);
                if (!reserved.IsSuccess)
                {
                    return HandleStepFailureLocked(
                        snapshot,
                        workingSteps,
                        currentIndex,
                        working,
                        SagaStepPhase.Reserve,
                        reserved.Error,
                        tickNow);
                }

                if (reserved.Value is null)
                {
                    return HandleStepFailureLocked(
                        snapshot,
                        workingSteps,
                        currentIndex,
                        working,
                        SagaStepPhase.Reserve,
                        new GsrError(ErrorCode.InternalError, "Step executor returned a null reserve result."),
                        tickNow);
                }

                if (reserved.Value.Reservation is ReservationToken token && token.Value.IsEmpty)
                {
                    return HandleStepFailureLocked(
                        snapshot,
                        workingSteps,
                        currentIndex,
                        working,
                        SagaStepPhase.Reserve,
                        new GsrError(ErrorCode.ValidationFailed, "Step executor returned an empty reservation token."),
                        tickNow);
                }

                working = working with
                {
                    State = WorkflowStepState.Reserved,
                    Reservation = reserved.Value.Reservation,
                    LastError = null,
                    FailurePhase = null,
                    CompensationError = null,
                    UpdatedTick = tickNow,
                };
                workingSteps[currentIndex] = working;
            }

            SagaStepContext commitContext = BuildStepContext(snapshot, working, workingSteps, tickNow);
            Result<SagaStepCommitResult> committed = executor.Commit(commitContext);
            if (!committed.IsSuccess)
            {
                return HandleStepFailureLocked(
                    snapshot,
                    workingSteps,
                    currentIndex,
                    working,
                    SagaStepPhase.Commit,
                    committed.Error,
                    tickNow);
            }

            if (committed.Value is null)
            {
                return HandleStepFailureLocked(
                    snapshot,
                    workingSteps,
                    currentIndex,
                    working,
                    SagaStepPhase.Commit,
                    new GsrError(ErrorCode.InternalError, "Step executor returned a null commit result."),
                    tickNow);
            }

            Result<IdempotencyKey> commitBaseKey = SagaIdempotency.Derive(working.IdempotencyKey, "commit");
            if (!commitBaseKey.IsSuccess)
            {
                return HandleStepFailureLocked(
                    snapshot,
                    workingSteps,
                    currentIndex,
                    working,
                    SagaStepPhase.Commit,
                    commitBaseKey.Error,
                    tickNow);
            }

            Result<OutboxRequestBatch> outboxBatch = BuildOutboxRequests(
                snapshot.Id,
                currentIndex,
                working.StepId,
                committed.Value.OutboxIntents,
                CommitPhaseCode,
                commitBaseKey.Value);
            if (!outboxBatch.IsSuccess)
            {
                return HandleStepFailureLocked(
                    snapshot,
                    workingSteps,
                    currentIndex,
                    working,
                    SagaStepPhase.Commit,
                    outboxBatch.Error,
                    tickNow);
            }

            if (committed.Value.AwaitingExternalReceipt && outboxBatch.Value.Requests.Count == 0)
            {
                return HandleStepFailureLocked(
                    snapshot,
                    workingSteps,
                    currentIndex,
                    working,
                    SagaStepPhase.Commit,
                    new GsrError(
                        ErrorCode.ValidationFailed,
                        "Awaiting an external receipt requires at least one outbox request."),
                    tickNow);
            }

            WorkflowStepState nextStepState = committed.Value.AwaitingExternalReceipt
                ? WorkflowStepState.AwaitingReceipt
                : WorkflowStepState.Committed;
            IReadOnlyList<OutboxId> combinedOutboxIds = AppendOutboxIds(working.OutboxIds, outboxBatch.Value.OutboxIds);
            WorkflowStepRecord committedStep = working with
            {
                State = nextStepState,
                OutputPayload = CopyMemory(committed.Value.OutputPayload),
                RequestOutboxId = committed.Value.AwaitingExternalReceipt
                    ? outboxBatch.Value.OutboxIds[0]
                    : working.RequestOutboxId,
                OutboxIds = combinedOutboxIds,
                FailurePhase = null,
                LastError = null,
                CompensationError = null,
                UpdatedTick = tickNow,
            };
            workingSteps[currentIndex] = committedStep;

            bool allCommitted = true;
            for (int index = 0; index < workingSteps.Count; index++)
            {
                if (workingSteps[index].State != WorkflowStepState.Committed)
                {
                    allCommitted = false;
                    break;
                }
            }

            WorkflowState nextWorkflowState = committed.Value.AwaitingExternalReceipt
                ? WorkflowState.AwaitingReceipt
                : allCommitted
                    ? WorkflowState.Completed
                    : WorkflowState.InProgress;
            WorkflowSnapshot updated = snapshot with
            {
                State = nextWorkflowState,
                Version = snapshot.Version + 1,
                UpdatedTick = tickNow,
                Steps = new ReadOnlyCollection<WorkflowStepRecord>(workingSteps),
                LastError = null,
                FailureError = null,
            };
            _workflows[snapshot.Id] = updated;

            Result<Unit> enqueued = EnqueueOutboxRequests(outboxBatch.Value.Requests);
            if (!enqueued.IsSuccess)
            {
                WorkflowSnapshot manual = updated with
                {
                    State = WorkflowState.ManualIntervention,
                    Version = updated.Version + 1,
                    UpdatedTick = tickNow,
                    LastError = enqueued.Error,
                };
                _workflows[snapshot.Id] = manual;
                return Failure<WorkflowSnapshot>(enqueued.Error);
            }

            return Result<WorkflowSnapshot>.Success(CopySnapshot(updated));
        }

        private Result<WorkflowSnapshot> AcceptReceiptLocked(
            WorkflowSnapshot snapshot,
            int stepIndex,
            ExternalReceipt receipt,
            long tick)
        {
            List<WorkflowStepRecord> steps = [.. snapshot.Steps];
            WorkflowStepRecord step = steps[stepIndex];
            steps[stepIndex] = step with
            {
                State = WorkflowStepState.Committed,
                ExternalReceipt = receipt,
                FailurePhase = null,
                LastError = null,
                CompensationError = null,
                UpdatedTick = tick,
            };

            bool allCommitted = true;
            foreach (WorkflowStepRecord candidate in steps)
            {
                if (candidate.State != WorkflowStepState.Committed)
                {
                    allCommitted = false;
                    break;
                }
            }

            WorkflowSnapshot updated = snapshot with
            {
                State = allCommitted ? WorkflowState.Completed : WorkflowState.InProgress,
                Version = snapshot.Version + 1,
                UpdatedTick = tick,
                Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                LastError = null,
            };
            _workflows[snapshot.Id] = updated;

            if (step.RequestOutboxId is OutboxId requestOutboxId)
            {
                Result<OutboxEntry> entry = _outbox.Get(requestOutboxId);
                if (!entry.IsSuccess)
                {
                    return RegisterInfrastructureFailureLocked(updated, entry.Error, tick);
                }

                Result<OutboxEntry> acknowledged = _outbox.Acknowledge(
                    requestOutboxId,
                    entry.Value.IdempotencyKey,
                    receipt.ReceiptId);
                if (!acknowledged.IsSuccess)
                {
                    return RegisterInfrastructureFailureLocked(updated, acknowledged.Error, tick);
                }
            }

            return Result<WorkflowSnapshot>.Success(CopySnapshot(updated));
        }

        private Result<WorkflowSnapshot> RejectReceiptLocked(
            WorkflowSnapshot snapshot,
            int stepIndex,
            ExternalReceipt receipt,
            long tick)
        {
            GsrError error = receipt.Error ?? new GsrError(ErrorCode.DomainRejected, "ExternalReceiptRejected");
            List<WorkflowStepRecord> steps = [.. snapshot.Steps];
            WorkflowStepRecord step = steps[stepIndex];
            WorkflowStepRecord failed = step with
            {
                State = WorkflowStepState.Failed,
                ExternalReceipt = receipt,
                FailurePhase = SagaStepPhase.Receipt,
                LastError = error,
                CompensationError = null,
                UpdatedTick = tick,
            };
            steps[stepIndex] = failed;

            SagaFailurePolicy policy = failed.FailurePolicy;
            if (policy.Action == SagaFailureAction.AwaitRetry && failed.Attempts < policy.MaxAttempts)
            {
                WorkflowSnapshot retry = snapshot with
                {
                    State = WorkflowState.AwaitingRetry,
                    Version = snapshot.Version + 1,
                    UpdatedTick = tick,
                    Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                    LastError = error,
                };
                _workflows[snapshot.Id] = retry;
                return Failure<WorkflowSnapshot>(error);
            }

            SagaFailureAction rollbackAction = policy.Action == SagaFailureAction.AwaitRetry
                ? snapshot.Policy.ExhaustedRetryAction
                : policy.Action;
            if (rollbackAction is not (SagaFailureAction.Release or SagaFailureAction.Compensate))
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Exhausted retry action cannot be AwaitRetry."));
            }

            Result<WorkflowSnapshot> rollback = BeginRollbackLocked(
                snapshot,
                steps,
                stepIndex,
                rollbackAction,
                error,
                tick);
            return rollback.IsSuccess
                ? Failure<WorkflowSnapshot>(error)
                : Failure<WorkflowSnapshot>(rollback.Error);
        }

        private Result<WorkflowSnapshot> HandleStepFailureLocked(
            WorkflowSnapshot snapshot,
            List<WorkflowStepRecord> workingSteps,
            int stepIndex,
            WorkflowStepRecord working,
            SagaStepPhase phase,
            GsrError error,
            long tick)
        {
            WorkflowStepRecord failed = working with
            {
                State = WorkflowStepState.Failed,
                FailurePhase = phase,
                LastError = error,
                CompensationError = null,
                PendingRollbackAction = null,
                UpdatedTick = tick,
            };
            workingSteps[stepIndex] = failed;

            SagaFailurePolicy policy = failed.FailurePolicy;
            if (policy.Action == SagaFailureAction.AwaitRetry && failed.Attempts < policy.MaxAttempts)
            {
                WorkflowSnapshot retry = snapshot with
                {
                    State = WorkflowState.AwaitingRetry,
                    Version = snapshot.Version + 1,
                    UpdatedTick = tick,
                    Steps = new ReadOnlyCollection<WorkflowStepRecord>(workingSteps),
                    LastError = error,
                };
                _workflows[snapshot.Id] = retry;
                return Failure<WorkflowSnapshot>(error);
            }

            SagaFailureAction rollbackAction = policy.Action == SagaFailureAction.AwaitRetry
                ? snapshot.Policy.ExhaustedRetryAction
                : policy.Action;
            if (rollbackAction is not (SagaFailureAction.Release or SagaFailureAction.Compensate))
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Exhausted retry action cannot be AwaitRetry."));
            }

            Result<WorkflowSnapshot> rollback = BeginRollbackLocked(
                snapshot,
                workingSteps,
                stepIndex,
                rollbackAction,
                error,
                tick);
            return rollback.IsSuccess
                ? Failure<WorkflowSnapshot>(error)
                : Failure<WorkflowSnapshot>(rollback.Error);
        }

        private Result<WorkflowSnapshot> BeginRollbackLocked(
            WorkflowSnapshot snapshot,
            List<WorkflowStepRecord> steps,
            int failedIndex,
            SagaFailureAction rollbackAction,
            GsrError originalError,
            long tick)
        {
            for (int index = steps.Count - 1; index >= 0; index--)
            {
                WorkflowStepRecord step = steps[index];
                if (index > failedIndex)
                {
                    if (step.State == WorkflowStepState.Pending)
                    {
                        steps[index] = step with
                        {
                            State = WorkflowStepState.Skipped,
                            PendingRollbackAction = null,
                            UpdatedTick = tick,
                        };
                    }

                    continue;
                }

                if (index == failedIndex)
                {
                    bool hasSideEffect = step.Reservation is not null ||
                        step.FailurePhase is SagaStepPhase.Commit or SagaStepPhase.Receipt ||
                        step.RequestOutboxId is not null;
                    if (hasSideEffect)
                    {
                        SagaFailureAction action = ChooseRollbackAction(rollbackAction, step);
                        steps[index] = step with
                        {
                            State = WorkflowStepState.CompensationPending,
                            PendingRollbackAction = action,
                            UpdatedTick = tick,
                        };
                    }

                    continue;
                }

                if (step.State is WorkflowStepState.Committed
                    or WorkflowStepState.AwaitingReceipt
                    or WorkflowStepState.Reserved)
                {
                    SagaFailureAction action = ChooseRollbackAction(rollbackAction, step);
                    steps[index] = step with
                    {
                        State = WorkflowStepState.CompensationPending,
                        PendingRollbackAction = action,
                        UpdatedTick = tick,
                    };
                }
                else if (step.State is WorkflowStepState.Pending or WorkflowStepState.Prepared)
                {
                    steps[index] = step with
                    {
                        State = WorkflowStepState.Skipped,
                        PendingRollbackAction = null,
                        UpdatedTick = tick,
                    };
                }
            }

            WorkflowSnapshot configured = snapshot with
            {
                State = WorkflowState.Compensating,
                Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                RollbackMode = rollbackAction,
                FailureError = originalError,
                LastError = originalError,
                UpdatedTick = tick,
            };
            return ExecuteRollbackLocked(configured, originalError, tick);
        }

        private static SagaFailureAction ChooseRollbackAction(
            SagaFailureAction rollbackAction,
            WorkflowStepRecord step)
        {
            if (rollbackAction == SagaFailureAction.Compensate)
            {
                return SagaFailureAction.Compensate;
            }

            if (step.Reservation is not null && step.FailurePhase != SagaStepPhase.Receipt)
            {
                return SagaFailureAction.Release;
            }

            return step.State == WorkflowStepState.Reserved
                ? SagaFailureAction.Release
                : SagaFailureAction.Compensate;
        }

        private Result<WorkflowSnapshot> ExecuteRollbackLocked(
            WorkflowSnapshot configured,
            GsrError originalError,
            long tick)
        {
            if (_tickSource.CurrentTick < 0)
            {
                return Failure<WorkflowSnapshot>(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Workflow logical tick cannot be negative."));
            }

            long currentTick = _tickSource.CurrentTick;
            List<WorkflowStepRecord> steps = [.. configured.Steps];
            long ledgerSequence = configured.CompensationLedgerSequence;
            for (int index = steps.Count - 1; index >= 0; index--)
            {
                WorkflowStepRecord step = steps[index];
                if (step.State != WorkflowStepState.CompensationPending)
                {
                    continue;
                }

                if (step.PendingRollbackAction is not SagaFailureAction action)
                {
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        step,
                        new GsrError(ErrorCode.CoreInvariantViolation, "Pending compensation step has no rollback action."),
                        originalError,
                        ledgerSequence,
                        currentTick);
                }

                if (step.CompensationAttempts == int.MaxValue)
                {
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        step,
                        new GsrError(ErrorCode.ValidationFailed, "Compensation attempt counter overflow."),
                        originalError,
                        ledgerSequence,
                        currentTick);
                }

                WorkflowStepRecord attempting = step with
                {
                    CompensationAttempts = step.CompensationAttempts + 1,
                    UpdatedTick = currentTick,
                };
                steps[index] = attempting;
                IReadOnlyList<WorkflowStepRecord> contextSteps = new ReadOnlyCollection<WorkflowStepRecord>([.. steps]);

                if (action == SagaFailureAction.Release)
                {
                    if (!_stepExecutors.TryGetValue(attempting.Definition.Kind, out ISagaStepExecutor? executor))
                    {
                        return FailRollbackLocked(
                            configured,
                            steps,
                            index,
                            attempting,
                            new GsrError(ErrorCode.NotFound, "Step executor is not registered for release."),
                            originalError,
                            ledgerSequence,
                            currentTick);
                    }

                    SagaStepContext releaseContext = BuildStepContext(configured, attempting, [.. contextSteps], currentTick);
                    Result<SagaStepReleaseResult> released = executor.Release(releaseContext);
                    if (!released.IsSuccess || released.Value is null)
                    {
                        GsrError error = !released.IsSuccess
                            ? released.Error
                            : new GsrError(ErrorCode.InternalError, "Step executor returned a null release result.");
                        return FailRollbackLocked(
                            configured,
                            steps,
                            index,
                            attempting,
                            error,
                            originalError,
                            ledgerSequence,
                            currentTick);
                    }

                    Result<IdempotencyKey> releaseBaseKey = SagaIdempotency.Derive(attempting.IdempotencyKey, "release");
                    if (!releaseBaseKey.IsSuccess)
                    {
                        return FailRollbackLocked(
                            configured,
                            steps,
                            index,
                            attempting,
                            releaseBaseKey.Error,
                            originalError,
                            ledgerSequence,
                            currentTick);
                    }

                    Result<OutboxRequestBatch> releaseOutbox = BuildOutboxRequests(
                        configured.Id,
                        index,
                        attempting.StepId,
                        released.Value.OutboxIntents,
                        ReleasePhaseCode,
                        releaseBaseKey.Value);
                    if (!releaseOutbox.IsSuccess)
                    {
                        return FailRollbackLocked(
                            configured,
                            steps,
                            index,
                            attempting,
                            releaseOutbox.Error,
                            originalError,
                            ledgerSequence,
                            currentTick);
                    }

                    long? stepLedger = released.Value.LedgerSequence ?? attempting.LedgerSequence;
                    if (released.Value.LedgerSequence is long releasedLedger)
                    {
                        ledgerSequence = Math.Max(ledgerSequence, releasedLedger);
                    }

                    IReadOnlyList<OutboxId> outboxIds = AppendOutboxIds(
                        attempting.OutboxIds,
                        releaseOutbox.Value.OutboxIds);
                    WorkflowStepRecord completed = attempting with
                    {
                        State = WorkflowStepState.Released,
                        PendingRollbackAction = null,
                        CompensationError = null,
                        LedgerSequence = stepLedger,
                        OutboxIds = outboxIds,
                        UpdatedTick = currentTick,
                    };
                    steps[index] = completed;
                    Result<Unit> enqueued = EnqueueOutboxRequests(releaseOutbox.Value.Requests);
                    if (!enqueued.IsSuccess)
                    {
                        return FailRollbackLocked(
                            configured,
                            steps,
                            index,
                            completed with { PendingRollbackAction = action },
                            enqueued.Error,
                            originalError,
                            ledgerSequence,
                            currentTick);
                    }

                    continue;
                }

                if (!_compensationExecutors.TryGetValue(attempting.Definition.Kind, out ISagaCompensationExecutor? compensationExecutor))
                {
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        attempting,
                        new GsrError(ErrorCode.NotFound, "Compensation executor is not registered."),
                        originalError,
                        ledgerSequence,
                        currentTick);
                }

                Result<IdempotencyKey> compensationKey = SagaIdempotency.Derive(
                    attempting.IdempotencyKey,
                    "compensate");
                if (!compensationKey.IsSuccess)
                {
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        attempting,
                        compensationKey.Error,
                        originalError,
                        ledgerSequence,
                        currentTick);
                }

                SagaCompensationContext compensationContext = BuildCompensationContext(
                    configured,
                    attempting,
                    compensationKey.Value,
                    [.. contextSteps],
                    currentTick);
                Result<SagaStepCompensationResult> compensated = compensationExecutor.Compensate(compensationContext);
                if (!compensated.IsSuccess || compensated.Value is null)
                {
                    GsrError error = !compensated.IsSuccess
                        ? compensated.Error
                        : new GsrError(ErrorCode.InternalError, "Compensation executor returned a null result.");
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        attempting,
                        error,
                        originalError,
                        ledgerSequence,
                        currentTick);
                }

                Result<OutboxRequestBatch> compensationOutbox = BuildOutboxRequests(
                    configured.Id,
                    index,
                    attempting.StepId,
                    compensated.Value.OutboxIntents,
                    CompensatePhaseCode,
                    compensationKey.Value);
                if (!compensationOutbox.IsSuccess)
                {
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        attempting,
                        compensationOutbox.Error,
                        originalError,
                        ledgerSequence,
                        currentTick);
                }

                long? compensationStepLedger = compensated.Value.LedgerSequence ?? attempting.LedgerSequence;
                if (compensated.Value.LedgerSequence is long compensatedLedger)
                {
                    ledgerSequence = Math.Max(ledgerSequence, compensatedLedger);
                }

                IReadOnlyList<OutboxId> compensationOutboxIds = AppendOutboxIds(
                    attempting.OutboxIds,
                    compensationOutbox.Value.OutboxIds);
                WorkflowStepRecord finalStep = attempting with
                {
                    State = WorkflowStepState.Compensated,
                    PendingRollbackAction = null,
                    CompensationError = null,
                    CompensationPayload = CopyMemory(compensated.Value.OutputPayload),
                    LedgerSequence = compensationStepLedger,
                    OutboxIds = compensationOutboxIds,
                    UpdatedTick = currentTick,
                };
                steps[index] = finalStep;
                Result<Unit> compensationEnqueued = EnqueueOutboxRequests(compensationOutbox.Value.Requests);
                if (!compensationEnqueued.IsSuccess)
                {
                    return FailRollbackLocked(
                        configured,
                        steps,
                        index,
                        finalStep with { PendingRollbackAction = action },
                        compensationEnqueued.Error,
                        originalError,
                        ledgerSequence,
                        currentTick);
                }
            }

            bool anyCompensated = false;
            foreach (WorkflowStepRecord step in steps)
            {
                if (step.State == WorkflowStepState.Compensated)
                {
                    anyCompensated = true;
                    break;
                }
            }

            WorkflowSnapshot finished = configured with
            {
                State = anyCompensated ? WorkflowState.Compensated : WorkflowState.Failed,
                Version = configured.Version + 1,
                UpdatedTick = currentTick,
                Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                CompensationLedgerSequence = ledgerSequence,
                FailureError = originalError,
                LastError = originalError,
            };
            _workflows[finished.Id] = finished;
            return Result<WorkflowSnapshot>.Success(CopySnapshot(finished));
        }

        private Result<WorkflowSnapshot> FailRollbackLocked(
            WorkflowSnapshot configured,
            List<WorkflowStepRecord> steps,
            int stepIndex,
            WorkflowStepRecord failedStep,
            GsrError error,
            GsrError originalError,
            long ledgerSequence,
            long tick)
        {
            WorkflowStepRecord failedCompensation = failedStep with
            {
                State = WorkflowStepState.CompensationFailed,
                CompensationError = error,
                UpdatedTick = tick,
            };
            steps[stepIndex] = failedCompensation;
            WorkflowSnapshot manual = configured with
            {
                State = WorkflowState.ManualIntervention,
                Version = configured.Version + 1,
                UpdatedTick = tick,
                Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
                CompensationLedgerSequence = ledgerSequence,
                FailureError = originalError,
                LastError = error,
            };
            _workflows[manual.Id] = manual;
            return Failure<WorkflowSnapshot>(error);
        }

        private Result<WorkflowSnapshot> RegisterInfrastructureFailureLocked(
            WorkflowSnapshot snapshot,
            GsrError error,
            long tick)
        {
            WorkflowSnapshot manual = snapshot with
            {
                State = WorkflowState.ManualIntervention,
                Version = snapshot.Version + 1,
                UpdatedTick = tick,
                LastError = error,
            };
            _workflows[manual.Id] = manual;
            return Failure<WorkflowSnapshot>(error);
        }

        private SagaStepContext BuildStepContext(
            WorkflowSnapshot snapshot,
            WorkflowStepRecord step,
            List<WorkflowStepRecord> steps,
            long tick)
        {
            return new SagaStepContext(
                snapshot.Id,
                snapshot.WorldId,
                step.StepId,
                step.Kind,
                step.CompensationActionId,
                step.IdempotencyKey,
                step.InputSchema,
                step.InputSchemaVersion,
                CopyMemory(step.Definition.InputPayload),
                step.Reservation,
                CopyReceipt(step.ExternalReceipt),
                step.RequestOutboxId,
                step.Attempts,
                tick,
                new ReadOnlyCollection<WorkflowStepRecord>(steps.ToArray()));
        }

        private SagaCompensationContext BuildCompensationContext(
            WorkflowSnapshot snapshot,
            WorkflowStepRecord step,
            IdempotencyKey compensationKey,
            List<WorkflowStepRecord> steps,
            long tick)
        {
            return new SagaCompensationContext(
                snapshot.Id,
                snapshot.WorldId,
                step.StepId,
                step.Kind,
                step.CompensationActionId,
                step.IdempotencyKey,
                compensationKey,
                step.InputSchema,
                step.InputSchemaVersion,
                CopyMemory(step.Definition.InputPayload),
                step.Reservation,
                CopyReceipt(step.ExternalReceipt),
                step.RequestOutboxId,
                CopyMemory(step.OutputPayload),
                step.CompensationAttempts,
                tick,
                new ReadOnlyCollection<WorkflowStepRecord>(steps.ToArray()));
        }

        private Result<OutboxRequestBatch> BuildOutboxRequests(
            WorkflowId workflowId,
            int stepIndex,
            WorkflowStepId stepId,
            IReadOnlyList<SagaOutboxIntent>? intents,
            int phaseCode,
            IdempotencyKey baseKey)
        {
            if (intents is null)
            {
                return Result<OutboxRequestBatch>.Success(new OutboxRequestBatch([], []));
            }

            if ((ulong)intents.Count > MaxIntentsPerPhase)
            {
                return Result<OutboxRequestBatch>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Outbox intent count per phase exceeds the deterministic limit."));
            }

            Result<StableId> stepSeed = StableIdDerivation.Derive(
                workflowId.Value,
                "gsr.economy.saga.step",
                (ulong)(stepIndex + 1));
            if (!stepSeed.IsSuccess)
            {
                return Result<OutboxRequestBatch>.Failure(stepSeed.Error);
            }

            List<OutboxEnqueueRequest> requests = new(intents.Count);
            List<OutboxId> ids = new(intents.Count);
            for (int index = 0; index < intents.Count; index++)
            {
                SagaOutboxIntent? intent = intents[index];
                if (intent is null)
                {
                    return Result<OutboxRequestBatch>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Outbox intent is null."));
                }

                Result<Unit> intentValidation = ValidateOutboxIntent(intent);
                if (!intentValidation.IsSuccess)
                {
                    return Result<OutboxRequestBatch>.Failure(intentValidation.Error);
                }

                ulong outboxOrdinal = (ulong)phaseCode * MaxIntentsPerPhase + (ulong)index;
                Result<StableId> outboxStable = StableIdDerivation.Derive(
                    stepSeed.Value,
                    "gsr.economy.saga.outbox",
                    outboxOrdinal);
                if (!outboxStable.IsSuccess)
                {
                    return Result<OutboxRequestBatch>.Failure(outboxStable.Error);
                }

                OutboxId outboxId = new(outboxStable.Value);
                string suffix = string.Create(
                    CultureInfo.InvariantCulture,
                    $"outbox-{phaseCode}-{index}");
                Result<IdempotencyKey> outboxKey = SagaIdempotency.Derive(baseKey, suffix);
                if (!outboxKey.IsSuccess)
                {
                    return Result<OutboxRequestBatch>.Failure(outboxKey.Error);
                }

                requests.Add(new OutboxEnqueueRequest(
                    outboxId,
                    workflowId,
                    stepId,
                    outboxKey.Value,
                    intent.EventType,
                    intent.Schema,
                    intent.SchemaVersion,
                    intent.Owner,
                    intent.Target,
                    CopyMemory(intent.Payload)));
                ids.Add(outboxId);
            }

            return Result<OutboxRequestBatch>.Success(new OutboxRequestBatch(requests, ids));
        }

        private Result<Unit> EnqueueOutboxRequests(IReadOnlyList<OutboxEnqueueRequest> requests)
        {
            foreach (OutboxEnqueueRequest request in requests)
            {
                Result<OutboxEntry> enqueued = _outbox.Enqueue(request);
                if (!enqueued.IsSuccess)
                {
                    return Result<Unit>.Failure(enqueued.Error);
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateOutboxIntent(SagaOutboxIntent intent)
        {
            Result<Unit> validation = SagaContractValidation.ValidateText(
                intent.EventType.Value,
                256,
                nameof(intent.EventType));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(intent.Schema, intent.SchemaVersion, nameof(intent.Schema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(intent.Owner.Value, 128, nameof(intent.Owner));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(intent.Target.Value, 256, nameof(intent.Target));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return intent.Payload.IsEmpty
                ? SagaContractValidation.ValidationFailed("Outbox intent payload is empty.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static WorkflowSnapshot BuildInitialSnapshot(WorkflowPlan plan, long tick)
        {
            List<WorkflowStepRecord> steps = new(plan.Steps.Count);
            foreach (WorkflowStepDefinition definition in plan.Steps)
            {
                SagaFailurePolicy policy = definition.FailurePolicy ?? plan.Policy.DefaultStepPolicy;
                WorkflowStepDefinition storedDefinition = definition with
                {
                    InputPayload = CopyMemory(definition.InputPayload),
                };
                steps.Add(new WorkflowStepRecord(
                    storedDefinition,
                    policy,
                    WorkflowStepState.Pending,
                    0,
                    0,
                    null,
                    null,
                    null,
                    ReadOnlyMemory<byte>.Empty,
                    ReadOnlyMemory<byte>.Empty,
                    Array.Empty<OutboxId>(),
                    Array.Empty<InboxDedupeKey>(),
                    null,
                    null,
                    null,
                    null,
                    null,
                    tick));
            }

            return new WorkflowSnapshot(
                plan.Id,
                plan.WorldId,
                plan.DefinitionSchema,
                plan.DefinitionSchemaVersion,
                plan.Policy,
                WorkflowState.Created,
                1,
                tick,
                tick,
                new ReadOnlyCollection<WorkflowStepRecord>(steps),
                0,
                null,
                null,
                null);
        }

        private static Result<Unit> ValidatePlan(WorkflowPlan plan)
        {
            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(plan.Id, nameof(plan.Id));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (plan.WorldId.IsEmpty)
            {
                return SagaContractValidation.InvalidArgument("Workflow world identifier is empty.");
            }

            validation = SagaContractValidation.ValidateSchema(
                plan.DefinitionSchema,
                plan.DefinitionSchemaVersion,
                nameof(plan.DefinitionSchema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = ValidateWorkflowPolicy(plan.Policy, nameof(plan.Policy));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (plan.Steps is null || plan.Steps.Count == 0)
            {
                return SagaContractValidation.InvalidArgument("Workflow plan must contain at least one step.");
            }

            HashSet<WorkflowStepId> stepIds = [];
            HashSet<IdempotencyKey> keys = [];
            for (int index = 0; index < plan.Steps.Count; index++)
            {
                WorkflowStepDefinition? definition = plan.Steps[index];
                if (definition is null)
                {
                    return SagaContractValidation.InvalidArgument("Workflow step definition is null.");
                }

                validation = ValidateStepDefinition(definition, index);
                if (!validation.IsSuccess)
                {
                    return validation;
                }

                if (!stepIds.Add(definition.StepId))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Workflow plan contains a duplicate step id."));
                }

                if (!keys.Add(definition.IdempotencyKey))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Workflow plan contains a duplicate step idempotency key."));
                }

                if (definition.FailurePolicy is SagaFailurePolicy policy)
                {
                    validation = ValidateFailurePolicy(policy, $"Steps[{index}].FailurePolicy");
                    if (!validation.IsSuccess)
                    {
                        return validation;
                    }
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateStepDefinition(WorkflowStepDefinition definition, int index)
        {
            string prefix = $"Steps[{index}]";
            Result<Unit> validation = SagaContractValidation.ValidateStepId(definition.StepId, prefix + ".StepId");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(definition.Kind.Value, 128, prefix + ".Kind");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(definition.Name, 128, prefix + ".Name");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateIdempotencyKey(
                definition.IdempotencyKey,
                prefix + ".IdempotencyKey");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(
                definition.InputSchema,
                definition.InputSchemaVersion,
                prefix + ".InputSchema");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(
                definition.OutputSchema,
                definition.OutputSchemaVersion,
                prefix + ".OutputSchema");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return SagaContractValidation.ValidateText(
                definition.CompensationActionId.Value,
                128,
                prefix + ".CompensationActionId");
        }

        private static Result<Unit> ValidateWorkflowPolicy(SagaWorkflowPolicy? policy, string name)
        {
            if (policy is null || policy.DefaultStepPolicy is null)
            {
                return SagaContractValidation.InvalidArgument($"{name} is null.");
            }

            Result<Unit> validation = ValidateFailurePolicy(policy.DefaultStepPolicy, name + ".DefaultStepPolicy");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return policy.ExhaustedRetryAction is SagaFailureAction.Release or SagaFailureAction.Compensate
                ? Result<Unit>.Success(Unit.Value)
                : SagaContractValidation.InvalidArgument($"{name}.ExhaustedRetryAction must be Release or Compensate.");
        }

        private static Result<Unit> ValidateFailurePolicy(SagaFailurePolicy? policy, string name)
        {
            if (policy is null)
            {
                return SagaContractValidation.InvalidArgument($"{name} is null.");
            }

            if (!Enum.IsDefined(policy.Action))
            {
                return SagaContractValidation.InvalidArgument($"{name}.Action is undefined.");
            }

            return policy.MaxAttempts <= 0
                ? SagaContractValidation.InvalidArgument($"{name}.MaxAttempts must be positive.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateReceipt(ExternalReceipt receipt)
        {
            Result<Unit> validation = SagaContractValidation.ValidateReceiptId(
                receipt.ReceiptId,
                nameof(receipt.ReceiptId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(receipt.Schema, receipt.SchemaVersion, nameof(receipt.Schema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateError(receipt.Error, nameof(receipt.Error));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return receipt.Accepted && receipt.Error is not null
                ? SagaContractValidation.InvalidArgument("Accepted receipt cannot carry an error.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSnapshotForRestore(WorkflowSnapshot? snapshot)
        {
            if (snapshot is null)
            {
                return SagaContractValidation.InvalidArgument("Workflow snapshot is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(snapshot.Id, nameof(snapshot.Id));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (snapshot.WorldId.IsEmpty)
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot world identifier is empty.");
            }

            validation = SagaContractValidation.ValidateSchema(
                snapshot.DefinitionSchema,
                snapshot.DefinitionSchemaVersion,
                nameof(snapshot.DefinitionSchema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = ValidateWorkflowPolicy(snapshot.Policy, nameof(snapshot.Policy));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (!Enum.IsDefined(snapshot.State))
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot state is undefined.");
            }

            if (snapshot.Version < 1 || snapshot.CreatedTick < 0 || snapshot.UpdatedTick < snapshot.CreatedTick)
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot version or ticks are invalid.");
            }

            if (snapshot.CompensationLedgerSequence < 0)
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot ledger sequence cannot be negative.");
            }

            validation = SagaContractValidation.ValidateError(snapshot.FailureError, nameof(snapshot.FailureError));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateError(snapshot.LastError, nameof(snapshot.LastError));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (snapshot.RollbackMode is SagaFailureAction rollbackMode &&
                rollbackMode is not (SagaFailureAction.Release or SagaFailureAction.Compensate))
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot rollback mode is invalid.");
            }

            if (snapshot.Steps is null || snapshot.Steps.Count == 0)
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot has no steps.");
            }

            HashSet<WorkflowStepId> stepIds = [];
            HashSet<IdempotencyKey> keys = [];
            for (int index = 0; index < snapshot.Steps.Count; index++)
            {
                WorkflowStepRecord? step = snapshot.Steps[index];
                validation = ValidateSnapshotStep(step, index);
                if (!validation.IsSuccess)
                {
                    return validation;
                }

                WorkflowStepRecord value = step!;
                if (!stepIds.Add(value.StepId))
                {
                    return SagaContractValidation.ValidationFailed("Workflow snapshot contains a duplicate step id.");
                }

                if (!keys.Add(value.IdempotencyKey))
                {
                    return SagaContractValidation.ValidationFailed(
                        "Workflow snapshot contains a duplicate step idempotency key.");
                }
            }

            if (snapshot.State is WorkflowState.Compensating or WorkflowState.ManualIntervention &&
                snapshot.RollbackMode is null)
            {
                return SagaContractValidation.ValidationFailed(
                    "Compensating workflow snapshot is missing its rollback mode.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSnapshotStep(WorkflowStepRecord? step, int index)
        {
            if (step is null)
            {
                return SagaContractValidation.ValidationFailed("Workflow snapshot step is null.");
            }

            string prefix = string.Create(CultureInfo.InvariantCulture, $"Steps[{index}]");
            Result<Unit> validation = ValidateStepDefinition(step.Definition, index);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = ValidateFailurePolicy(step.FailurePolicy, prefix + ".FailurePolicy");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (!Enum.IsDefined(step.State))
            {
                return SagaContractValidation.ValidationFailed(prefix + ".State is undefined.");
            }

            if (step.Attempts < 0 || step.CompensationAttempts < 0 || step.UpdatedTick < 0)
            {
                return SagaContractValidation.ValidationFailed(prefix + " attempt or tick values are invalid.");
            }

            if (step.Reservation is ReservationToken token && token.Value.IsEmpty)
            {
                return SagaContractValidation.ValidationFailed(prefix + ".Reservation token is empty.");
            }

            if (step.RequestOutboxId is OutboxId requestId && requestId.IsEmpty)
            {
                return SagaContractValidation.ValidationFailed(prefix + ".RequestOutboxId is empty.");
            }

            if (step.FailurePhase is SagaStepPhase phase && !Enum.IsDefined(phase))
            {
                return SagaContractValidation.ValidationFailed(prefix + ".FailurePhase is undefined.");
            }

            if (step.PendingRollbackAction is SagaFailureAction action &&
                !Enum.IsDefined(action))
            {
                return SagaContractValidation.ValidationFailed(prefix + ".PendingRollbackAction is undefined.");
            }

            validation = SagaContractValidation.ValidateError(step.LastError, prefix + ".LastError");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateError(step.CompensationError, prefix + ".CompensationError");
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (step.OutboxIds is null || step.InboxKeys is null)
            {
                return SagaContractValidation.ValidationFailed(prefix + " collections are missing.");
            }

            HashSet<OutboxId> outboxIds = [];
            for (int outboxIndex = 0; outboxIndex < step.OutboxIds.Count; outboxIndex++)
            {
                OutboxId outboxId = step.OutboxIds[outboxIndex];
                if (outboxId.IsEmpty || !outboxIds.Add(outboxId))
                {
                    return SagaContractValidation.ValidationFailed(prefix + ".OutboxIds is empty or duplicated.");
                }
            }

            HashSet<InboxDedupeKey> inboxKeys = [];
            for (int inboxIndex = 0; inboxIndex < step.InboxKeys.Count; inboxIndex++)
            {
                InboxDedupeKey key = step.InboxKeys[inboxIndex];
                validation = SagaContractValidation.ValidateInboxDedupeKey(key, prefix + ".InboxKeys");
                if (!validation.IsSuccess)
                {
                    return validation;
                }

                if (!inboxKeys.Add(key))
                {
                    return SagaContractValidation.ValidationFailed(prefix + ".InboxKeys is duplicated.");
                }
            }

            if (step.ExternalReceipt is ExternalReceipt receipt)
            {
                validation = ValidateReceipt(receipt);
                if (!validation.IsSuccess)
                {
                    return validation;
                }
            }

            if (step.State is WorkflowStepState.CompensationPending or WorkflowStepState.CompensationFailed &&
                step.PendingRollbackAction is null)
            {
                return SagaContractValidation.ValidationFailed(
                    prefix + " compensation state is missing its rollback action.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static WorkflowSnapshot CopySnapshot(WorkflowSnapshot snapshot)
        {
            List<WorkflowStepRecord> steps = new(snapshot.Steps.Count);
            foreach (WorkflowStepRecord step in snapshot.Steps)
            {
                steps.Add(CopyStep(step));
            }

            return snapshot with
            {
                Steps = new ReadOnlyCollection<WorkflowStepRecord>(steps),
            };
        }

        private static WorkflowStepRecord CopyStep(WorkflowStepRecord step)
        {
            return step with
            {
                Definition = step.Definition with
                {
                    InputPayload = CopyMemory(step.Definition.InputPayload),
                },
                ExternalReceipt = CopyReceipt(step.ExternalReceipt),
                OutputPayload = CopyMemory(step.OutputPayload),
                CompensationPayload = CopyMemory(step.CompensationPayload),
                OutboxIds = new ReadOnlyCollection<OutboxId>([.. step.OutboxIds]),
                InboxKeys = new ReadOnlyCollection<InboxDedupeKey>([.. step.InboxKeys]),
            };
        }

        private static ExternalReceipt? CopyReceipt(ExternalReceipt? receipt)
        {
            return receipt is null
                ? null
                : receipt with { Payload = CopyMemory(receipt.Payload) };
        }

        private static ReadOnlyMemory<byte> CopyMemory(ReadOnlyMemory<byte> value)
        {
            return value.IsEmpty ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(value.ToArray());
        }

        private static IReadOnlyList<OutboxId> AppendOutboxIds(
            IReadOnlyList<OutboxId> existing,
            IReadOnlyList<OutboxId> added)
        {
            if (added.Count == 0)
            {
                return existing;
            }

            List<OutboxId> combined = new(existing.Count + added.Count);
            HashSet<OutboxId> seen = [];
            foreach (OutboxId outboxId in existing)
            {
                if (seen.Add(outboxId))
                {
                    combined.Add(outboxId);
                }
            }

            foreach (OutboxId outboxId in added)
            {
                if (seen.Add(outboxId))
                {
                    combined.Add(outboxId);
                }
            }

            return new ReadOnlyCollection<OutboxId>(combined);
        }

        private static int FindStepIndex(WorkflowSnapshot snapshot, WorkflowStepId stepId)
        {
            for (int index = 0; index < snapshot.Steps.Count; index++)
            {
                if (snapshot.Steps[index].StepId == stepId)
                {
                    return index;
                }
            }

            return -1;
        }

        private static int CompareInboxDedupeKey(InboxDedupeKey left, InboxDedupeKey right)
        {
            int comparison = string.CompareOrdinal(left.Consumer.Value, right.Consumer.Value);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Message.Kind.CompareTo(right.Message.Kind);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Message.Id.CompareTo(right.Message.Id);
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.IdempotencyKey.Value, right.IdempotencyKey.Value);
        }

        private static bool IsIdempotentlyQuiescent(WorkflowSnapshot snapshot)
        {
            return snapshot.State == WorkflowState.AwaitingReceipt ||
                snapshot.State is WorkflowState.Completed or WorkflowState.Failed or WorkflowState.Compensated;
        }

        private static bool IsQuiescent(WorkflowSnapshot snapshot)
        {
            return IsIdempotentlyQuiescent(snapshot) || snapshot.State == WorkflowState.ManualIntervention;
        }

        private static GsrError WorkflowNotFound(WorkflowId id)
        {
            return new GsrError(
                ErrorCode.NotFound,
                "Workflow was not found.",
                string.Create(CultureInfo.InvariantCulture, $"WorkflowId={id.Value.High:X16}{id.Value.Low:X16}."));
        }

        private static GsrError ConcurrencyConflict(WorkflowId id, long expectedVersion, long actualVersion)
        {
            return new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Workflow expected version does not match current version.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"WorkflowId={id.Value.High:X16}{id.Value.Low:X16}, ExpectedVersion={expectedVersion}, ActualVersion={actualVersion}."));
        }

        private static Result<T> Failure<T>(GsrError error)
        {
            return Result<T>.Failure(error);
        }

        private sealed record OutboxRequestBatch(
            IReadOnlyList<OutboxEnqueueRequest> Requests,
            IReadOnlyList<OutboxId> OutboxIds);
    }
}
