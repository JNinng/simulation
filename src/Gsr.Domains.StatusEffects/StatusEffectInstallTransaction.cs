using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.StatusEffects.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.StatusEffects.Contracts
{

    /// <summary>Namespace-qualified resource kind identifiers owned by status effect instances.</summary>
    public static class StatusEffectResourceKinds
    {
        public const string Modifier = "gsr.attribute.modifier";
        public const string Subscription = "gsr.status-effect.trigger-subscription";
        public const string Timer = "gsr.time.timer";
    }

    /// <summary>Typed modifier resource owner port. Prepare validates/reserves without visible authoritative change;
    /// Commit registers; Rollback releases prepared and compensates committed state idempotently.</summary>
    public interface IEffectModifierResourcePort
    {
        Result<Unit> Prepare(OwnedResourceKey key, ModifierRecord modifier);

        Result<Unit> Commit(OwnedResourceKey key, ModifierRecord modifier);

        Result<Unit> Rollback(OwnedResourceKey key);
    }

    /// <summary>Typed timer resource owner port. Prepare validates/reserves without visible authoritative change;
    /// Commit schedules; Rollback releases prepared and compensates committed state idempotently.</summary>
    public interface IEffectTimerResourcePort
    {
        Result<Unit> Prepare(OwnedResourceKey key, TimerRecord timer);

        Result<Unit> Commit(OwnedResourceKey key, TimerRecord timer);

        Result<Unit> Rollback(OwnedResourceKey key);
    }

    /// <summary>Typed subscription resource owner port. Prepare validates/reserves without visible authoritative change;
    /// Commit registers; Rollback releases prepared and compensates committed state idempotently.</summary>
    public interface IEffectSubscriptionResourcePort
    {
        Result<Unit> Prepare(OwnedResourceKey key, EffectTriggerSubscription subscription);

        Result<Unit> Commit(OwnedResourceKey key, EffectTriggerSubscription subscription);

        Result<Unit> Rollback(OwnedResourceKey key);
    }

    /// <summary>Strongly typed bundle of resource owner ports used by a resource installer or transaction.</summary>
    public sealed record EffectResourcePorts(
        IEffectModifierResourcePort Modifiers,
        IEffectTimerResourcePort Timers,
        IEffectSubscriptionResourcePort Subscriptions);

    /// <summary>Participant in a single multi-participant commit barrier. Commit applies; Undo compensates an already
    /// committed participant; Rollback releases an uncommitted prepared participant. All operations must be explicit.</summary>
    public interface IEffectCommitParticipant
    {
        string ParticipantId { get; }

        Result<Unit> Commit();

        Result<Unit> Undo();

        Result<Unit> Rollback();
    }

    /// <summary>Detailed outcome of a multi-participant effect transaction commit attempt.</summary>
    public sealed record EffectCommitOutcome(
        bool Succeeded,
        bool WorldFaulted,
        GsrError Error,
        IReadOnlyList<string> CommittedParticipants,
        IReadOnlyList<string> UndoneParticipants,
        IReadOnlyList<string> RolledBackParticipants,
        IReadOnlyList<string> FailedCompensationParticipants);

    /// <summary>Strongly typed multi-participant commit barrier port. Implementations commit participants in stable
    /// ordinal participant identifier order and compensate deterministically on failure.</summary>
    public interface IEffectTransactionCommitPort
    {
        Result<EffectCommitOutcome> Commit(IReadOnlyList<IEffectCommitParticipant> participants);
    }

    /// <summary>Lifecycle state of one staged status effect resource installation transaction.</summary>
    public enum EffectInstallTransactionState : byte
    {
        Collecting = 1,
        Prepared = 2,
        Committed = 3,
        Aborted = 4,
        Faulted = 5,
    }

    /// <summary>Diagnostic record preserved when an effect transaction encounters an unrecoverable commit or
    /// compensation failure.</summary>
    public sealed record EffectFaultDiagnostic(
        bool WorldFaulted,
        string Operation,
        ErrorCode Code,
        string Message,
        string? Detail,
        IReadOnlyList<OwnedResourceKey> UnresolvedResources);

    /// <summary>Optional diagnostics surface on install transactions without changing the API-DOMAIN-008 interface.</summary>
    public interface IEffectResourceInstallTransactionDiagnostics
    {
        EffectInstallTransactionState State { get; }

        EffectFaultDiagnostic? Fault { get; }
    }
}

namespace Gsr.Domains.StatusEffects.Runtime
{
    /// <summary>
    /// Thread-safe staged resource installation transaction implementing
    /// <see cref="IEffectResourceInstallTransaction"/>. Stage* calls validate and deep-copy inputs without invoking
    /// any owner port or changing authoritative state. Prepare pre-validates ports in deterministic canonical
    /// resource-key order and automatically compensates earlier prepared participants if any participant fails.
    /// Commit commits all staged participants through the injectable multi-participant commit port and compensates
    /// on failure; unrecoverable/compensation failures preserve an <see cref="EffectFaultDiagnostic"/> with
    /// WorldFaulted semantics. Rollback is idempotent and releases staged/prepared resources; Stage and Rollback are
    /// rejected after Commit; Dispose automatically rolls back uncommitted transactions.
    /// </summary>
    public sealed class StatusEffectInstallTransaction :
        IEffectResourceInstallTransaction,
        IEffectResourceInstallTransactionDiagnostics
    {
        private const string SubscriptionDerivationNamespace = "gsr.status-effect.trigger-subscription";

        private readonly object _sync = new();
        private readonly EffectResourcePorts _ports;
        private readonly IEffectTransactionCommitPort _commitPort;
        private readonly List<StagedIntent> _staged = new();
        private readonly List<StagedIntent> _prepared = new();
        private readonly HashSet<OwnedResourceKey> _stagedKeys = new();
        private List<StagedIntent> _unresolved = new();
        private EffectInstallTransactionState _state = EffectInstallTransactionState.Collecting;
        private EffectFaultDiagnostic? _fault;
        private bool _disposed;

        public StatusEffectInstallTransaction(
            StableId ownerInstanceId,
            IdempotencyKey idempotencyKey,
            EffectResourcePorts ports,
            IEffectTransactionCommitPort? commitPort = null)
        {
            if (ownerInstanceId.IsEmpty)
            {
                throw new ArgumentException("Owned resource owner instance identifier is empty.", nameof(ownerInstanceId));
            }

            if (string.IsNullOrWhiteSpace(idempotencyKey.Value))
            {
                throw new ArgumentException("Idempotency key is empty.", nameof(idempotencyKey));
            }

            ArgumentNullException.ThrowIfNull(ports);
            if (ports.Modifiers is null || ports.Timers is null || ports.Subscriptions is null)
            {
                throw new ArgumentException(
                    "Effect resource ports must contain non-null modifier, timer, and subscription ports.",
                    nameof(ports));
            }

            OwnerInstanceId = ownerInstanceId;
            IdempotencyKey = idempotencyKey;
            _ports = ports;
            _commitPort = commitPort ?? new EffectTransactionCommitPort();
        }

        public StableId OwnerInstanceId { get; }

        public IdempotencyKey IdempotencyKey { get; }

        public EffectInstallTransactionState State
        {
            get
            {
                lock (_sync)
                {
                    return _state;
                }
            }
        }

        public EffectFaultDiagnostic? Fault
        {
            get
            {
                lock (_sync)
                {
                    return _fault;
                }
            }
        }

        public Result<OwnedResourceKey> StageModifier(ModifierRecord modifier)
        {
            Result<Unit> validation = ValidateModifier(modifier);
            if (!validation.IsSuccess)
            {
                return Result<OwnedResourceKey>.Failure(validation.Error);
            }

            OwnedResourceKey key = new(
                OwnerInstanceId,
                StatusEffectResourceKinds.Modifier,
                modifier!.Id.Value);
            lock (_sync)
            {
                Result<Unit> stateCheck = EnsureCollectingLocked("Stage");
                if (!stateCheck.IsSuccess)
                {
                    return Result<OwnedResourceKey>.Failure(stateCheck.Error);
                }

                Result<Unit> keyCheck = AddStagedKeyLocked(key);
                if (!keyCheck.IsSuccess)
                {
                    return Result<OwnedResourceKey>.Failure(keyCheck.Error);
                }

                _staged.Add(new StagedIntent(
                    StagedKind.Modifier,
                    key,
                    _staged.Count,
                    modifier,
                    null,
                    null));
            }

            return Result<OwnedResourceKey>.Success(key);
        }

        public Result<OwnedResourceKey> StageTimer(TimerRecord timer)
        {
            Result<Unit> validation = ValidateTimer(timer);
            if (!validation.IsSuccess)
            {
                return Result<OwnedResourceKey>.Failure(validation.Error);
            }

            TimerRecord copied = timer with { Payload = StatusEffectValidation.CopyPayload(timer.Payload) };
            OwnedResourceKey key = new(
                OwnerInstanceId,
                StatusEffectResourceKinds.Timer,
                timer.Id.Value);
            lock (_sync)
            {
                Result<Unit> stateCheck = EnsureCollectingLocked("Stage");
                if (!stateCheck.IsSuccess)
                {
                    return Result<OwnedResourceKey>.Failure(stateCheck.Error);
                }

                Result<Unit> keyCheck = AddStagedKeyLocked(key);
                if (!keyCheck.IsSuccess)
                {
                    return Result<OwnedResourceKey>.Failure(keyCheck.Error);
                }

                _staged.Add(new StagedIntent(
                    StagedKind.Timer,
                    key,
                    _staged.Count,
                    null,
                    copied,
                    null));
            }

            return Result<OwnedResourceKey>.Success(key);
        }

        public Result<OwnedResourceKey> StageSubscription(EffectTriggerSubscription subscription)
        {
            Result<Unit> validation = ValidateSubscription(subscription);
            if (!validation.IsSuccess)
            {
                return Result<OwnedResourceKey>.Failure(validation.Error);
            }

            EffectTriggerSubscription copied = subscription with
            {
                Payload = StatusEffectValidation.CopyPayload(subscription.Payload),
            };
            Result<OwnedResourceKey> keyResult = DeriveSubscriptionKey(
                OwnerInstanceId,
                copied.TriggerKindId,
                copied.Schema,
                copied.SchemaVersion,
                copied.Payload);
            if (!keyResult.IsSuccess)
            {
                return keyResult;
            }

            OwnedResourceKey key = keyResult.Value;
            lock (_sync)
            {
                Result<Unit> stateCheck = EnsureCollectingLocked("Stage");
                if (!stateCheck.IsSuccess)
                {
                    return Result<OwnedResourceKey>.Failure(stateCheck.Error);
                }

                Result<Unit> keyCheck = AddStagedKeyLocked(key);
                if (!keyCheck.IsSuccess)
                {
                    return Result<OwnedResourceKey>.Failure(keyCheck.Error);
                }

                _staged.Add(new StagedIntent(
                    StagedKind.Subscription,
                    key,
                    _staged.Count,
                    null,
                    null,
                    copied));
            }

            return Result<OwnedResourceKey>.Success(key);
        }

        public Result<IReadOnlyList<OwnedResourceKey>> Prepare()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return FailureKeys(InvalidState("Disposed transaction cannot be prepared.").Error);
                }

                if (_state == EffectInstallTransactionState.Prepared)
                {
                    return Result<IReadOnlyList<OwnedResourceKey>>.Success(CopyKeys(_prepared));
                }

                if (_state != EffectInstallTransactionState.Collecting)
                {
                    return FailureKeys(InvalidState(
                        $"Transaction must be Collecting before Prepare; current state is {_state}.").Error);
                }

                StagedIntent[] ordered = _staged.ToArray();
                Array.Sort(ordered, CompareStagedIntents);
                if (ordered.Length == 0)
                {
                    _staged.Clear();
                    _stagedKeys.Clear();
                    _state = EffectInstallTransactionState.Prepared;
                    return Result<IReadOnlyList<OwnedResourceKey>>.Success(
                        Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
                }

                List<StagedIntent> prepared = new(ordered.Length);
                for (int index = 0; index < ordered.Length; index++)
                {
                    StagedIntent entry = ordered[index];
                    Result<Unit> prepareResult = PrepareEntry(entry);
                    if (!prepareResult.IsSuccess)
                    {
                        return FailureAfterPrepareFailureLocked(prepared, entry, prepareResult.Error);
                    }

                    prepared.Add(entry);
                }

                _prepared.Clear();
                _prepared.AddRange(prepared);
                _staged.Clear();
                _stagedKeys.Clear();
                _state = EffectInstallTransactionState.Prepared;
                return Result<IReadOnlyList<OwnedResourceKey>>.Success(CopyKeys(_prepared));
            }
        }

        public Result<Unit> Commit()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return InvalidState("Disposed transaction cannot be committed.");
                }

                if (_state != EffectInstallTransactionState.Prepared)
                {
                    return InvalidState(
                        $"Transaction must be Prepared before Commit; current state is {_state}.");
                }

                if (_prepared.Count == 0)
                {
                    _state = EffectInstallTransactionState.Committed;
                    _fault = null;
                    return Result<Unit>.Success(Unit.Value);
                }

                List<IEffectCommitParticipant> participants = new(_prepared.Count);
                Dictionary<string, StagedIntent> byParticipantId = new(StringComparer.Ordinal);
                for (int index = 0; index < _prepared.Count; index++)
                {
                    StagedIntent entry = _prepared[index];
                    string participantId = CreateParticipantId(entry.Key);
                    participants.Add(new ResourceCommitParticipant(this, entry, participantId));
                    byParticipantId.Add(participantId, entry);
                }

                Result<EffectCommitOutcome> portResult;
                try
                {
                    portResult = _commitPort.Commit(participants);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    portResult = Result<EffectCommitOutcome>.Failure(new GsrError(
                        ErrorCode.InternalError,
                        "Effect resource commit port threw an exception.",
                        $"{exception.GetType().Name}: {exception.Message}"));
                }

                if (!portResult.IsSuccess)
                {
                    return CompletePortFailureLocked(portResult.Error);
                }

                EffectCommitOutcome? outcome = portResult.Value;
                if (outcome is null)
                {
                    return CompletePortFailureLocked(new GsrError(
                        ErrorCode.InternalError,
                        "Effect resource commit port returned a null outcome."));
                }

                if (outcome.Succeeded)
                {
                    _prepared.Clear();
                    _staged.Clear();
                    _stagedKeys.Clear();
                    _unresolved = new List<StagedIntent>();
                    _state = EffectInstallTransactionState.Committed;
                    _fault = null;
                    return Result<Unit>.Success(Unit.Value);
                }

                GsrError outcomeError = NormalizeError(outcome.Error, "Effect resource commit failed.");
                List<StagedIntent> unresolved = new();
                IReadOnlyList<string> failedIds =
                    outcome.FailedCompensationParticipants ?? Array.Empty<string>();
                for (int index = 0; index < failedIds.Count; index++)
                {
                    string? failedId = failedIds[index];
                    if (failedId is not null && byParticipantId.TryGetValue(failedId, out StagedIntent? failedEntry))
                    {
                        unresolved.Add(failedEntry);
                    }
                }

                bool worldFaulted = outcome.WorldFaulted
                    || outcomeError.Code == ErrorCode.CoreInvariantViolation
                    || unresolved.Count > 0;
                if (worldFaulted)
                {
                    EffectFaultDiagnostic diagnostic = CreateFaultDiagnostic(
                        "Commit",
                        $"Effect resource transaction commit failed and compensation did not complete; failed participants: " +
                        $"[{string.Join(",", failedIds)}].",
                        outcomeError,
                        unresolved);
                    _unresolved = unresolved;
                    _prepared.Clear();
                    _staged.Clear();
                    _stagedKeys.Clear();
                    _state = EffectInstallTransactionState.Faulted;
                    _fault = diagnostic;
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Effect resource transaction commit failed and requires world fault.",
                        diagnostic.Detail));
                }

                _prepared.Clear();
                _staged.Clear();
                _stagedKeys.Clear();
                _unresolved = new List<StagedIntent>();
                _state = EffectInstallTransactionState.Aborted;
                _fault = new EffectFaultDiagnostic(
                    false,
                    "Commit",
                    outcomeError.Code,
                    outcomeError.Message,
                    outcomeError.Detail,
                    Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
                return Result<Unit>.Failure(outcomeError);
            }
        }

        public Result<Unit> Rollback()
        {
            lock (_sync)
            {
                switch (_state)
                {
                    case EffectInstallTransactionState.Committed:
                        return InvalidState(
                            "Committed status effect resource transaction cannot be rolled back.");
                    case EffectInstallTransactionState.Collecting:
                        _staged.Clear();
                        _stagedKeys.Clear();
                        _prepared.Clear();
                        _unresolved = new List<StagedIntent>();
                        _state = EffectInstallTransactionState.Aborted;
                        return Result<Unit>.Success(Unit.Value);
                    case EffectInstallTransactionState.Aborted:
                        return Result<Unit>.Success(Unit.Value);
                    case EffectInstallTransactionState.Prepared:
                        return RollbackEntriesLocked("Rollback", _prepared, isRetry: false);
                    case EffectInstallTransactionState.Faulted:
                        return RollbackEntriesLocked("RollbackRetry", _unresolved, isRetry: true);
                    default:
                        return InvalidState($"Unsupported transaction state {_state}.");
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (_state is EffectInstallTransactionState.Collecting or EffectInstallTransactionState.Prepared)
                {
                    Result<Unit> rollbackResult = RollbackCoreLocked();
                    if (!rollbackResult.IsSuccess && _fault is null)
                    {
                        _fault = new EffectFaultDiagnostic(
                            true,
                            "Dispose",
                            ErrorCode.CoreInvariantViolation,
                            "Status effect resource transaction Dispose rollback failed.",
                            rollbackResult.Error.Detail,
                            Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
                    }
                }
            }
        }

        private Result<Unit> CommitEntry(StagedIntent entry)
        {
            return entry.Kind switch
            {
                StagedKind.Modifier => InvokePort(
                    () => _ports.Modifiers.Commit(entry.Key, entry.Modifier!),
                    "Modifier port Commit",
                    entry.Key),
                StagedKind.Timer => InvokePort(
                    () => _ports.Timers.Commit(entry.Key, entry.Timer!),
                    "Timer port Commit",
                    entry.Key),
                StagedKind.Subscription => InvokePort(
                    () => _ports.Subscriptions.Commit(entry.Key, entry.Subscription!),
                    "Subscription port Commit",
                    entry.Key),
                _ => Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Staged resource kind invariant is violated.")),
            };
        }

        private Result<Unit> RollbackEntry(StagedIntent entry)
        {
            return entry.Kind switch
            {
                StagedKind.Modifier => InvokePort(
                    () => _ports.Modifiers.Rollback(entry.Key),
                    "Modifier port Rollback",
                    entry.Key),
                StagedKind.Timer => InvokePort(
                    () => _ports.Timers.Rollback(entry.Key),
                    "Timer port Rollback",
                    entry.Key),
                StagedKind.Subscription => InvokePort(
                    () => _ports.Subscriptions.Rollback(entry.Key),
                    "Subscription port Rollback",
                    entry.Key),
                _ => Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Staged resource kind invariant is violated.")),
            };
        }

        private Result<Unit> RollbackCoreLocked()
        {
            switch (_state)
            {
                case EffectInstallTransactionState.Collecting:
                    _staged.Clear();
                    _stagedKeys.Clear();
                    _prepared.Clear();
                    _state = EffectInstallTransactionState.Aborted;
                    return Result<Unit>.Success(Unit.Value);
                case EffectInstallTransactionState.Prepared:
                    return RollbackEntriesLocked("Rollback", _prepared, isRetry: false);
                case EffectInstallTransactionState.Faulted:
                    return RollbackEntriesLocked("RollbackRetry", _unresolved, isRetry: true);
                case EffectInstallTransactionState.Aborted:
                    return Result<Unit>.Success(Unit.Value);
                default:
                    return InvalidState("Transaction state does not allow rollback.");
            }
        }

        private Result<Unit> RollbackEntriesLocked(
            string operation,
            List<StagedIntent> entries,
            bool isRetry)
        {
            List<StagedIntent> unresolved = new();
            for (int index = entries.Count - 1; index >= 0; index--)
            {
                StagedIntent entry = entries[index];
                Result<Unit> rollbackResult = RollbackEntry(entry);
                if (!rollbackResult.IsSuccess)
                {
                    unresolved.Add(entry);
                }
            }

            if (unresolved.Count > 0)
            {
                unresolved.Reverse();
                _unresolved = unresolved;
                _prepared.Clear();
                _staged.Clear();
                _stagedKeys.Clear();
                EffectFaultDiagnostic diagnostic = CreateFaultDiagnostic(
                    operation,
                    "Status effect resource rollback failed for one or more owned resources.",
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Status effect resource rollback did not complete."),
                    unresolved);
                _state = EffectInstallTransactionState.Faulted;
                _fault = diagnostic;
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Status effect resource rollback failed and requires world fault.",
                    diagnostic.Detail));
            }

            _prepared.Clear();
            _staged.Clear();
            _stagedKeys.Clear();
            _unresolved = new List<StagedIntent>();
            _state = EffectInstallTransactionState.Aborted;
            _fault = null;
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<IReadOnlyList<OwnedResourceKey>> FailureAfterPrepareFailureLocked(
            List<StagedIntent> prepared,
            StagedIntent failedEntry,
            GsrError originalError)
        {
            List<StagedIntent> attempted = new(prepared.Count + 1);
            attempted.AddRange(prepared);
            attempted.Add(failedEntry);
            List<StagedIntent> unresolved = new();
            for (int index = attempted.Count - 1; index >= 0; index--)
            {
                StagedIntent entry = attempted[index];
                Result<Unit> rollbackResult = RollbackEntry(entry);
                if (!rollbackResult.IsSuccess)
                {
                    unresolved.Add(entry);
                }
            }

            if (unresolved.Count > 0)
            {
                unresolved.Reverse();
                _unresolved = unresolved;
                _prepared.Clear();
                _staged.Clear();
                _stagedKeys.Clear();
                EffectFaultDiagnostic diagnostic = CreateFaultDiagnostic(
                    "Prepare",
                    "Status effect resource prepare failed and compensating rollback did not complete.",
                    originalError,
                    unresolved);
                _state = EffectInstallTransactionState.Faulted;
                _fault = diagnostic;
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Status effect resource prepare failed and rollback requires world fault.",
                    diagnostic.Detail));
            }

            _prepared.Clear();
            _staged.Clear();
            _stagedKeys.Clear();
            _unresolved = new List<StagedIntent>();
            _state = EffectInstallTransactionState.Aborted;
            _fault = null;
            return Result<IReadOnlyList<OwnedResourceKey>>.Failure(originalError);
        }

        private Result<Unit> CompletePortFailureLocked(GsrError portError)
        {
            GsrError error = NormalizeError(portError, "Effect resource commit port failed.");
            List<StagedIntent> unresolved = new();
            for (int index = _prepared.Count - 1; index >= 0; index--)
            {
                StagedIntent entry = _prepared[index];
                Result<Unit> rollbackResult = RollbackEntry(entry);
                if (!rollbackResult.IsSuccess)
                {
                    unresolved.Add(entry);
                }
            }

            if (unresolved.Count > 0)
            {
                unresolved.Reverse();
                _unresolved = unresolved;
                _prepared.Clear();
                _staged.Clear();
                _stagedKeys.Clear();
                EffectFaultDiagnostic diagnostic = CreateFaultDiagnostic(
                    "Commit",
                    "Effect resource commit port failed and compensating rollback did not complete.",
                    error,
                    unresolved);
                _state = EffectInstallTransactionState.Faulted;
                _fault = diagnostic;
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Effect resource commit failed and requires world fault.",
                    diagnostic.Detail));
            }

            bool worldFaulted = error.Code == ErrorCode.CoreInvariantViolation;
            _prepared.Clear();
            _staged.Clear();
            _stagedKeys.Clear();
            _unresolved = new List<StagedIntent>();
            if (worldFaulted)
            {
                EffectFaultDiagnostic diagnostic = new(
                    true,
                    "Commit",
                    error.Code,
                    error.Message,
                    error.Detail,
                    Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
                _state = EffectInstallTransactionState.Faulted;
                _fault = diagnostic;
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Effect resource commit failed; world faulted diagnostic recorded.",
                    error.Detail));
            }

            _state = EffectInstallTransactionState.Aborted;
            _fault = new EffectFaultDiagnostic(
                false,
                "Commit",
                error.Code,
                error.Message,
                error.Detail,
                Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
            return Result<Unit>.Failure(error);
        }

        private Result<Unit> PrepareEntry(StagedIntent entry)
        {
            return entry.Kind switch
            {
                StagedKind.Modifier => InvokePort(
                    () => _ports.Modifiers.Prepare(entry.Key, entry.Modifier!),
                    "Modifier port Prepare",
                    entry.Key),
                StagedKind.Timer => InvokePort(
                    () => _ports.Timers.Prepare(entry.Key, entry.Timer!),
                    "Timer port Prepare",
                    entry.Key),
                StagedKind.Subscription => InvokePort(
                    () => _ports.Subscriptions.Prepare(entry.Key, entry.Subscription!),
                    "Subscription port Prepare",
                    entry.Key),
                _ => Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Staged resource kind invariant is violated.")),
            };
        }

        private static Result<Unit> InvokePort(
            Func<Result<Unit>> action,
            string operation,
            OwnedResourceKey key)
        {
            try
            {
                Result<Unit> result = action();
                if (result.IsSuccess)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    result.Error.Code,
                    $"{operation} failed: {result.Error.Message}",
                    result.Error.Detail));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    $"{operation} threw an exception.",
                    $"ResourceKind='{key.ResourceKindId}'; {exception.GetType().Name}: {exception.Message}"));
            }
        }

        private Result<Unit> EnsureCollectingLocked(string operation)
        {
            if (_disposed)
            {
                return InvalidState($"Disposed transaction cannot perform {operation}.");
            }

            if (_state != EffectInstallTransactionState.Collecting)
            {
                return InvalidState(
                    $"{operation} is only allowed before Prepare/Commit/Rollback; current state is {_state}.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> AddStagedKeyLocked(OwnedResourceKey key)
        {
            if (_stagedKeys.Add(key))
            {
                return Result<Unit>.Success(Unit.Value);
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Resource identifier is already staged in this transaction.",
                $"ResourceKind='{key.ResourceKindId}'; ResourceId={FormatStableId(key.ResourceId)}."));
        }

        private EffectFaultDiagnostic CreateFaultDiagnostic(
            string operation,
            string message,
            GsrError underlying,
            IReadOnlyList<StagedIntent> unresolved)
        {
            OwnedResourceKey[] keys = new OwnedResourceKey[unresolved.Count];
            for (int index = 0; index < unresolved.Count; index++)
            {
                keys[index] = unresolved[index].Key;
            }

            string detail = string.Create(
                CultureInfo.InvariantCulture,
                $"UnderlyingCode={underlying.Code}; UnderlyingMessage='{underlying.Message}'; " +
                $"UnderlyingDetail='{underlying.Detail}'; UnresolvedResources=[{string.Join(",", FormatKeys(keys))}].");
            return new EffectFaultDiagnostic(
                true,
                operation,
                ErrorCode.CoreInvariantViolation,
                message,
                detail,
                Array.AsReadOnly(keys));
        }

        private static string FormatKeys(IReadOnlyList<OwnedResourceKey> keys)
        {
            if (keys.Count == 0)
            {
                return string.Empty;
            }

            StringBuilder builder = new();
            for (int index = 0; index < keys.Count; index++)
            {
                if (index > 0)
                {
                    builder.Append(';');
                }

                OwnedResourceKey key = keys[index];
                builder.Append(key.ResourceKindId);
                builder.Append('/');
                builder.Append(FormatStableId(key.ResourceId));
            }

            return builder.ToString();
        }

        private static string FormatStableId(StableId id)
            => string.Create(CultureInfo.InvariantCulture, $"{id.High:x16}:{id.Low:x16}");

        private static IReadOnlyList<OwnedResourceKey> CopyKeys(IReadOnlyList<StagedIntent> entries)
        {
            OwnedResourceKey[] keys = new OwnedResourceKey[entries.Count];
            for (int index = 0; index < entries.Count; index++)
            {
                keys[index] = entries[index].Key;
            }

            return Array.AsReadOnly(keys);
        }

        private static int CompareStagedIntents(StagedIntent left, StagedIntent right)
        {
            int comparison = string.CompareOrdinal(left.Key.ResourceKindId, right.Key.ResourceKindId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Key.ResourceId.CompareTo(right.Key.ResourceId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Key.OwnerInstanceId.CompareTo(right.Key.OwnerInstanceId);
            return comparison != 0 ? comparison : left.Ordinal.CompareTo(right.Ordinal);
        }

        private static string CreateParticipantId(OwnedResourceKey key)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"gsr.status-effect.resource/{key.ResourceKindId}/{FormatStableId(key.ResourceId)}");
        }

        private static GsrError NormalizeError(GsrError error, string fallbackMessage)
        {
            return error.Code == ErrorCode.None
                ? new GsrError(ErrorCode.InternalError, fallbackMessage)
                : error;
        }

        private static Result<Unit> InvalidState(string message)
            => Result<Unit>.Failure(new GsrError(ErrorCode.InvalidState, message));

        private static Result<IReadOnlyList<OwnedResourceKey>> FailureKeys(GsrError error)
            => Result<IReadOnlyList<OwnedResourceKey>>.Failure(error);

        private static Result<Unit> ValidateModifier(ModifierRecord? modifier)
        {
            if (modifier is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Modifier record is null."));
            }

            if (modifier.Id.Value.IsEmpty)
            {
                return InvalidArgument("Modifier identifier is empty.");
            }

            if (!StatusEffectValidation.IsValidObjectRef(modifier.Target.Target) ||
                !modifier.Target.Attribute.IsValid)
            {
                return InvalidArgument(
                    "Modifier target attribute key is invalid.",
                    FormatModifier(modifier));
            }

            if (!IsDefinedModifierOperation(modifier.Operation))
            {
                return ValidationFailed(
                    "Modifier operation is not defined.",
                    $"{FormatModifier(modifier)}; Operation={(byte)modifier.Operation}.");
            }

            if (!IsValidModifierToken(modifier.StackingGroupId))
            {
                return ValidationFailed(
                    "Modifier stacking group identifier is invalid.",
                    $"{FormatModifier(modifier)}; StackingGroupId='{modifier.StackingGroupId}'.");
            }

            if (modifier.Priority < 0)
            {
                return ValidationFailed(
                    "Modifier priority must be non-negative.",
                    $"{FormatModifier(modifier)}; Priority={modifier.Priority}.");
            }

            if (modifier.Version <= 0)
            {
                return ValidationFailed(
                    "Modifier version must be positive.",
                    $"{FormatModifier(modifier)}; Version={modifier.Version}.");
            }

            if (modifier.Operation == ModifierOperation.Multiplicative && modifier.Amount.Raw < 0)
            {
                return ValidationFailed(
                    "Multiplicative modifier amount must be non-negative.",
                    $"{FormatModifier(modifier)}; AmountRaw={modifier.Amount.Raw}.");
            }

            if (modifier.Source is { } source && !StatusEffectValidation.IsValidObjectRef(source))
            {
                return ValidationFailed(
                    "Modifier source reference is invalid.",
                    FormatModifier(modifier));
            }

            if (modifier.SourceDefinition is { } sourceDefinition)
            {
                Result<Unit> sourceRefResult =
                    StatusEffectValidation.ValidateDefinitionRef(sourceDefinition, "modifier source");
                if (!sourceRefResult.IsSuccess)
                {
                    return sourceRefResult;
                }
            }

            if (!StatusEffectValidation.IsValidDomainId(modifier.CreatedAt.Domain))
            {
                return ValidationFailed(
                    "Modifier creation time point must carry a valid time domain.",
                    FormatModifier(modifier));
            }

            if (modifier.ExpiresAt is { } expiresAt)
            {
                if (!StatusEffectValidation.IsValidDomainId(expiresAt.Domain) ||
                    expiresAt.Domain != modifier.CreatedAt.Domain)
                {
                    return ValidationFailed(
                        "Modifier expiration time point must use the creation time domain.",
                        FormatModifier(modifier));
                }

                if (expiresAt.Units <= modifier.CreatedAt.Units)
                {
                    return ValidationFailed(
                        "Modifier expiration time must be later than creation time.",
                        FormatModifier(modifier));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateTimer(TimerRecord? timer)
        {
            if (timer is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Timer record is null."));
            }

            if (timer.Id.Value.IsEmpty)
            {
                return InvalidArgument("Timer identifier is empty.");
            }

            if (!timer.TimerKind.IsValid)
            {
                return ValidationFailed("Timer kind identifier is empty.");
            }

            if (!StatusEffectValidation.IsValidDomainId(timer.Domain))
            {
                return ValidationFailed(
                    "Timer time domain identifier is invalid.",
                    $"Domain='{timer.Domain.Value}'.");
            }

            if (string.IsNullOrWhiteSpace(timer.Schema.Value) ||
                !string.Equals(timer.Schema.Value, timer.Schema.Value.Trim(), StringComparison.Ordinal))
            {
                return ValidationFailed(
                    "Timer payload schema identifier is invalid.",
                    $"Schema='{timer.Schema.Value}'.");
            }

            if (timer.SchemaVersion <= 0)
            {
                return ValidationFailed(
                    "Timer payload schema version must be positive.",
                    string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={timer.SchemaVersion}."));
            }

            if (timer.Owner is { } owner && !StatusEffectValidation.IsValidObjectRef(owner))
            {
                return ValidationFailed("Timer owner reference is invalid.");
            }

            if (timer.PauseWithOwner && timer.Owner is null)
            {
                return ValidationFailed("Timer cannot pause with missing owner.");
            }

            if (timer.DueUnits < 0)
            {
                return ValidationFailed(
                    "Timer due units must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"DueUnits={timer.DueUnits}."));
            }

            if (timer.Sequence < 0)
            {
                return ValidationFailed(
                    "Timer sequence must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"Sequence={timer.Sequence}."));
            }

            if (!IsDefinedRepeatPolicy(timer.RepeatPolicy))
            {
                return ValidationFailed(
                    "Timer repeat policy is not defined.",
                    string.Create(CultureInfo.InvariantCulture, $"RepeatPolicy={(byte)timer.RepeatPolicy}."));
            }

            if (!IsDefinedCatchUpPolicy(timer.CatchUpPolicy))
            {
                return ValidationFailed(
                    "Timer catch-up policy is not defined.",
                    string.Create(CultureInfo.InvariantCulture, $"CatchUpPolicy={(byte)timer.CatchUpPolicy}."));
            }

            if (timer.RepeatPolicy == TimerRepeatPolicy.OneShot)
            {
                if (timer.PeriodUnits.HasValue)
                {
                    return ValidationFailed("One-shot timer must not define a period.");
                }
            }
            else if (!timer.PeriodUnits.HasValue || timer.PeriodUnits.Value <= 0)
            {
                return ValidationFailed("Repeating timer must define a positive period.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSubscription(EffectTriggerSubscription? subscription)
        {
            if (subscription is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Effect trigger subscription is null."));
            }

            if (!StatusEffectValidation.IsValidIdentifier(subscription.TriggerKindId))
            {
                return ValidationFailed(
                    "Effect trigger subscription kind identifier is invalid.",
                    $"TriggerKindId='{subscription.TriggerKindId}'.");
            }

            if (string.IsNullOrWhiteSpace(subscription.Schema.Value) ||
                !string.Equals(subscription.Schema.Value, subscription.Schema.Value.Trim(), StringComparison.Ordinal) ||
                subscription.Schema.Value.Length > 256)
            {
                return ValidationFailed(
                    "Effect trigger subscription payload schema identifier is invalid.",
                    $"Schema='{subscription.Schema.Value}'.");
            }

            if (subscription.SchemaVersion <= 0)
            {
                return ValidationFailed(
                    "Effect trigger subscription schema version must be positive.",
                    string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={subscription.SchemaVersion}."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<OwnedResourceKey> DeriveSubscriptionKey(
            StableId ownerInstanceId,
            string triggerKindId,
            SchemaId schema,
            int schemaVersion,
            ReadOnlyMemory<byte> payload)
        {
            byte[] triggerBytes = Encoding.UTF8.GetBytes(triggerKindId);
            byte[] schemaBytes = Encoding.UTF8.GetBytes(schema.Value);
            byte[] payloadBytes = payload.ToArray();
            byte[] input = new byte[
                sizeof(int) + triggerBytes.Length +
                sizeof(int) + schemaBytes.Length +
                sizeof(int) + sizeof(int) + payloadBytes.Length];
            int offset = 0;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, sizeof(int)), triggerBytes.Length);
            offset += sizeof(int);
            triggerBytes.CopyTo(input.AsSpan(offset, triggerBytes.Length));
            offset += triggerBytes.Length;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, sizeof(int)), schemaBytes.Length);
            offset += sizeof(int);
            schemaBytes.CopyTo(input.AsSpan(offset, schemaBytes.Length));
            offset += schemaBytes.Length;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, sizeof(int)), schemaVersion);
            offset += sizeof(int);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, sizeof(int)), payloadBytes.Length);
            offset += sizeof(int);
            payloadBytes.CopyTo(input.AsSpan(offset, payloadBytes.Length));
            byte[] digest = SHA256.HashData(input);
            ulong ordinal = BinaryPrimitives.ReadUInt64LittleEndian(digest);
            Result<StableId> derived = StableIdDerivation.Derive(
                ownerInstanceId,
                SubscriptionDerivationNamespace,
                ordinal);
            if (!derived.IsSuccess)
            {
                return Result<OwnedResourceKey>.Failure(derived.Error);
            }

            return Result<OwnedResourceKey>.Success(new OwnedResourceKey(
                ownerInstanceId,
                StatusEffectResourceKinds.Subscription,
                derived.Value));
        }

        private static bool IsDefinedModifierOperation(ModifierOperation operation)
            => operation is ModifierOperation.FlatAdd
                or ModifierOperation.AdditivePercent
                or ModifierOperation.Multiplicative
                or ModifierOperation.Override
                or ModifierOperation.MinClamp
                or ModifierOperation.MaxClamp;

        private static bool IsDefinedRepeatPolicy(TimerRepeatPolicy policy)
            => policy is TimerRepeatPolicy.OneShot
                or TimerRepeatPolicy.FixedRate
                or TimerRepeatPolicy.FixedDelay;

        private static bool IsDefinedCatchUpPolicy(TimerCatchUpPolicy policy)
            => policy is TimerCatchUpPolicy.CatchUp
                or TimerCatchUpPolicy.Skip
                or TimerCatchUpPolicy.Coalesce;

        private static bool IsValidModifierToken(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (char.IsWhiteSpace(character) || char.IsControl(character))
                {
                    return false;
                }
            }

            return true;
        }

        private static string FormatModifier(ModifierRecord modifier)
            => string.Create(
                CultureInfo.InvariantCulture,
                $"ModifierId={modifier.Id.Value.High:x16}:{modifier.Id.Value.Low:x16}.");

        private static Result<Unit> InvalidArgument(string message, string? detail = null)
            => Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, message, detail));

        private static Result<Unit> ValidationFailed(string message, string? detail = null)
            => Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));

        private enum StagedKind : byte
        {
            Modifier = 1,
            Timer = 2,
            Subscription = 3,
        }

        private sealed record StagedIntent(
            StagedKind Kind,
            OwnedResourceKey Key,
            int Ordinal,
            ModifierRecord? Modifier,
            TimerRecord? Timer,
            EffectTriggerSubscription? Subscription);

        private sealed class ResourceCommitParticipant : IEffectCommitParticipant
        {
            private readonly StatusEffectInstallTransaction _owner;
            private readonly StagedIntent _entry;

            public ResourceCommitParticipant(
                StatusEffectInstallTransaction owner,
                StagedIntent entry,
                string participantId)
            {
                _owner = owner;
                _entry = entry;
                ParticipantId = participantId;
            }

            public string ParticipantId { get; }

            public Result<Unit> Commit() => _owner.CommitEntry(_entry);

            public Result<Unit> Undo() => _owner.RollbackEntry(_entry);

            public Result<Unit> Rollback() => _owner.RollbackEntry(_entry);
        }
    }

    /// <summary>Default multi-participant commit barrier. Participants commit in ordinal participant identifier
    /// order; on failure current and uncommitted participants roll back, committed participants undo in reverse, and
    /// any compensation failure or unrecoverable participant error marks the outcome WorldFaulted with a preserved
    /// diagnostic error.</summary>
    public sealed class EffectTransactionCommitPort : IEffectTransactionCommitPort
    {
        public Result<EffectCommitOutcome> Commit(IReadOnlyList<IEffectCommitParticipant> participants)
        {
            if (participants is null)
            {
                return Result<EffectCommitOutcome>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Commit participant list is null."));
            }

            List<IEffectCommitParticipant> ordered = new(participants.Count);
            HashSet<string> ids = new(StringComparer.Ordinal);
            for (int index = 0; index < participants.Count; index++)
            {
                IEffectCommitParticipant? participant = participants[index];
                if (participant is null)
                {
                    return Result<EffectCommitOutcome>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Commit participant list contains a null participant.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                string? participantId = participant.ParticipantId;
                if (string.IsNullOrWhiteSpace(participantId) ||
                    !string.Equals(participantId, participantId.Trim(), StringComparison.Ordinal))
                {
                    return Result<EffectCommitOutcome>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Commit participant identifier is invalid.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                if (!ids.Add(participantId!))
                {
                    return Result<EffectCommitOutcome>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Commit participant identifier is duplicated.",
                        $"ParticipantId='{participantId}'."));
                }

                ordered.Add(participant);
            }

            ordered.Sort(static (left, right) =>
                string.CompareOrdinal(left.ParticipantId, right.ParticipantId));
            List<string> committed = new();
            List<string> undone = new();
            List<string> rolledBack = new();
            List<string> failedCompensation = new();
            for (int index = 0; index < ordered.Count; index++)
            {
                IEffectCommitParticipant participant = ordered[index];
                Result<Unit> commitResult = SafeCommit(participant);
                if (commitResult.IsSuccess)
                {
                    committed.Add(participant.ParticipantId);
                    continue;
                }

                GsrError commitError = commitResult.Error;
                bool worldFaulted = commitError.Code == ErrorCode.CoreInvariantViolation;
                Result<Unit> failedRollback = SafeRollback(participant);
                if (failedRollback.IsSuccess)
                {
                    rolledBack.Add(participant.ParticipantId);
                }
                else
                {
                    worldFaulted = true;
                    failedCompensation.Add(participant.ParticipantId);
                }

                for (int rollbackIndex = ordered.Count - 1; rollbackIndex > index; rollbackIndex--)
                {
                    IEffectCommitParticipant uncommitted = ordered[rollbackIndex];
                    Result<Unit> rollbackResult = SafeRollback(uncommitted);
                    if (rollbackResult.IsSuccess)
                    {
                        rolledBack.Add(uncommitted.ParticipantId);
                    }
                    else
                    {
                        worldFaulted = true;
                        failedCompensation.Add(uncommitted.ParticipantId);
                    }
                }

                for (int undoIndex = index - 1; undoIndex >= 0; undoIndex--)
                {
                    IEffectCommitParticipant committedParticipant = ordered[undoIndex];
                    Result<Unit> undoResult = SafeUndo(committedParticipant);
                    if (undoResult.IsSuccess)
                    {
                        undone.Add(committedParticipant.ParticipantId);
                    }
                    else
                    {
                        worldFaulted = true;
                        failedCompensation.Add(committedParticipant.ParticipantId);
                    }
                }

                GsrError finalError = worldFaulted
                    ? new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Effect transaction commit failed and compensation did not complete.",
                        $"OriginalCode={commitError.Code}; OriginalMessage='{commitError.Message}'; " +
                        $"OriginalDetail='{commitError.Detail}'; FailedCompensation=[" +
                        $"{string.Join(",", failedCompensation)}].")
                    : commitError;
                return Result<EffectCommitOutcome>.Success(new EffectCommitOutcome(
                    false,
                    worldFaulted,
                    finalError,
                    Array.AsReadOnly(committed.ToArray()),
                    Array.AsReadOnly(undone.ToArray()),
                    Array.AsReadOnly(rolledBack.ToArray()),
                    Array.AsReadOnly(failedCompensation.ToArray())));
            }

            return Result<EffectCommitOutcome>.Success(new EffectCommitOutcome(
                true,
                false,
                default,
                Array.AsReadOnly(committed.ToArray()),
                Array.AsReadOnly(Array.Empty<string>()),
                Array.AsReadOnly(Array.Empty<string>()),
                Array.AsReadOnly(Array.Empty<string>())));
        }

        private static Result<Unit> SafeCommit(IEffectCommitParticipant participant)
        {
            try
            {
                return Normalize(participant.Commit(), "Commit");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Effect commit participant threw an exception during Commit.",
                    $"ParticipantId='{participant.ParticipantId}'; {exception.GetType().Name}: {exception.Message}"));
            }
        }

        private static Result<Unit> SafeUndo(IEffectCommitParticipant participant)
        {
            try
            {
                return Normalize(participant.Undo(), "Undo");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Effect commit participant threw an exception during Undo.",
                    $"ParticipantId='{participant.ParticipantId}'; {exception.GetType().Name}: {exception.Message}"));
            }
        }

        private static Result<Unit> SafeRollback(IEffectCommitParticipant participant)
        {
            try
            {
                return Normalize(participant.Rollback(), "Rollback");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Effect commit participant threw an exception during Rollback.",
                    $"ParticipantId='{participant.ParticipantId}'; {exception.GetType().Name}: {exception.Message}"));
            }
        }

        private static Result<Unit> Normalize(Result<Unit> result, string operation)
        {
            if (result.IsSuccess)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            GsrError error = result.Error.Code == ErrorCode.None
                ? new GsrError(ErrorCode.InternalError, $"Effect commit participant {operation} failed.")
                : result.Error;
            return Result<Unit>.Failure(error);
        }
    }

    /// <summary>Default installer producing staged <see cref="StatusEffectInstallTransaction"/> instances for a
    /// configured bundle of strongly typed resource owner ports and commit barrier.</summary>
    public sealed class StatusEffectResourceInstaller : IEffectResourceInstaller
    {
        private readonly EffectResourcePorts _ports;
        private readonly IEffectTransactionCommitPort _commitPort;

        public StatusEffectResourceInstaller(
            EffectResourcePorts ports,
            IEffectTransactionCommitPort? commitPort = null)
        {
            ArgumentNullException.ThrowIfNull(ports);
            if (ports.Modifiers is null || ports.Timers is null || ports.Subscriptions is null)
            {
                throw new ArgumentException(
                    "Effect resource ports must contain non-null modifier, timer, and subscription ports.",
                    nameof(ports));
            }

            _ports = ports;
            _commitPort = commitPort ?? new EffectTransactionCommitPort();
        }

        public Result<IEffectResourceInstallTransaction> Begin(
            StableId ownerInstanceId,
            IdempotencyKey idempotencyKey)
        {
            if (ownerInstanceId.IsEmpty)
            {
                return Result<IEffectResourceInstallTransaction>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Owned resource owner instance identifier is empty."));
            }

            if (string.IsNullOrWhiteSpace(idempotencyKey.Value))
            {
                return Result<IEffectResourceInstallTransaction>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Idempotency key is empty."));
            }

            return Result<IEffectResourceInstallTransaction>.Success(
                new StatusEffectInstallTransaction(ownerInstanceId, idempotencyKey, _ports, _commitPort));
        }
    }
}
