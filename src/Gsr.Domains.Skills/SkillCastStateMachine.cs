using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.Skills.Runtime;

/// <summary>
/// Deterministic, thread-safe skill cast state machine implementing API-DOMAIN-002. All mutations are serialized by
/// one logical committer lock. The machine drives Requested → Validating → Windup/Channeling → Released →
/// Recovery → Completed with Interrupted/Cancelled/Failed branches, reserves all resource costs all-or-nothing,
/// commits reservations only at the Released commit point, releases uncommitted reservations idempotently, drives
/// timed phase completion through injected <see cref="ITimerService"/> records, and buffers committed events until
/// <see cref="DrainCommittedEvents"/> is called.
/// <para>
/// Idempotency: a cast identifier is deterministically derived from the normalized caster, pinned skill definition
/// reference, target snapshot, and causality identifier. Causality binds permanently to exactly one normalized
/// request; replaying the same normalized request returns the original cast identifier without reserving resources,
/// creating state, or emitting events. Reusing a causality identifier with a different caster/skill/target snapshot
/// fails with <see cref="ErrorCode.DuplicateIdentity"/>.
/// </para>
/// <para>
/// Phase policy: durations equal to zero explicitly skip their phase. Windup and Channeling may both be present and
/// run sequentially; Cancel is allowed only before release, Interrupt is allowed before release and during
/// Recovery, and Failed may be entered from any non-terminal state except the transient Released commit point.
/// Terminal states have no outgoing transitions. Repeated Cancel after Cancelled and repeated Interrupt after
/// Interrupted are idempotent no-ops.
/// </para>
/// <para>
/// Transaction policy: reservation cleanup failure, partial reservation commit, partial reservation release, or a
/// CoreInvariant error from a reservation port records a world-fault diagnostic and rejects further mutations with
/// <see cref="ErrorCode.CoreInvariantViolation"/> until <see cref="RestoreSnapshot"/> succeeds. A first-token commit
/// failure with fully successful release rollback fails the existing cast into Failed (or yields no cast during
/// RequestCast) with no consumed resources and no partial event output.
/// </para>
/// <para>
/// Snapshot boundary: skill state needs no runtime handles, delegates, tasks, locks, threads, or wall-clock time.
/// <see cref="SkillCastSnapshotParticipant"/> is a thin typed capture/restore bridge for a Persistence composition
/// adapter; this assembly does not reference Persistence.Abstractions.
/// </para>
/// </summary>
public sealed class SkillCastStateMachine : ISkillCastService, ISkillCastEventSource
{
    private const int MaxTimerScheduleAttempts = 8;

    private readonly object _sync = new();
    private readonly ISkillDefinitionProvider _definitions;
    private readonly IReservationService _reservations;
    private readonly ITimerService _timers;
    private readonly ISkillCastClock _clock;
    private readonly ISkillCastOwnerValidator _ownerValidator;
    private readonly ISkillCastReservationContext _reservationContext;
    private ServiceState _state = ServiceState.CreateEmpty();
    private SkillCastFaultDiagnostic? _fault;

    public SkillCastStateMachine(
        ISkillDefinitionProvider definitions,
        IReservationService reservations,
        ITimerService timers,
        ISkillCastClock clock,
        ISkillCastOwnerValidator ownerValidator,
        ISkillCastReservationContext reservationContext)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(reservations);
        ArgumentNullException.ThrowIfNull(timers);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(ownerValidator);
        ArgumentNullException.ThrowIfNull(reservationContext);
        _definitions = definitions;
        _reservations = reservations;
        _timers = timers;
        _clock = clock;
        _ownerValidator = ownerValidator;
        _reservationContext = reservationContext;
    }

    /// <summary>Most recent commit/release/rollback diagnostic, if any.</summary>
    public SkillCastFaultDiagnostic? FaultDiagnostic
    {
        get
        {
            lock (_sync)
            {
                return _fault;
            }
        }
    }

    /// <summary>True when a CoreInvariant world fault was recorded; mutations reject until restore.</summary>
    public bool IsWorldFaulted
    {
        get
        {
            lock (_sync)
            {
                return IsWorldFaultedLocked();
            }
        }
    }

    public Result<StableId> RequestCast(CastRequest request)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<StableId>.Failure(WorldFaultedError());
            }

            return RequestCastLocked(request);
        }
    }

    public Result<Unit> Interrupt(StableId castId, string reason)
    {
        return ExecuteTerminalCommand(castId, reason, CastState.Interrupted, "Interrupt");
    }

    public Result<Unit> Cancel(StableId castId, string reason)
    {
        return ExecuteTerminalCommand(castId, reason, CastState.Cancelled, "Cancel");
    }

    public Result<CastInstance> GetCast(StableId castId)
    {
        lock (_sync)
        {
            if (castId.IsEmpty)
            {
                return Result<CastInstance>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Cast identifier is empty."));
            }

            if (!_state.Casts.TryGetValue(castId, out CastRecord? record))
            {
                return Result<CastInstance>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Skill cast was not found.",
                    FormatCastId(castId)));
            }

            return Result<CastInstance>.Success(CopyInstance(record.Instance));
        }
    }

    public SkillCastCommittedEvents DrainCommittedEvents()
    {
        lock (_sync)
        {
            ISkillCastEvent[] events = _state.PendingEvents.ToArray();
            _state.PendingEvents.Clear();
            return new SkillCastCommittedEvents(Array.AsReadOnly(events));
        }
    }

    /// <summary>
    /// Processes one fired phase timer. Validates timer kind/schema/version/payload/domain/binding/due-time; stale or
    /// duplicate timers are ignored idempotently, early timers are rejected, and corrupt or mismatched timers fail
    /// without changing cast state. Owner loss applies the definition owner-lost policy.
    /// </summary>
    public Result<SkillCastTimerOutcome> OnTimerFired(TimerRecord timer)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<SkillCastTimerOutcome>.Failure(WorldFaultedError());
            }

            return ProcessTimerLocked(timer);
        }
    }

    /// <summary>
    /// Processes a batch of fired timers typically obtained from <see cref="ITimerService.PopDue"/>. Foreign timer
    /// kinds are counted and skipped; skill timer failures abort the batch and are returned diagnostically.
    /// </summary>
    public Result<SkillCastTimerBatchResult> ProcessDueTimers(IReadOnlyList<TimerRecord> timers)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<SkillCastTimerBatchResult>.Failure(WorldFaultedError());
            }

            if (timers is null)
            {
                return Result<SkillCastTimerBatchResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Timer batch is null."));
            }

            int foreignCount = 0;
            int processedCount = 0;
            int transitionedCount = 0;
            int ownerLostCount = 0;
            int ignoredStaleCount = 0;
            for (int index = 0; index < timers.Count; index++)
            {
                TimerRecord? timer = timers[index];
                if (timer is null)
                {
                    return Result<SkillCastTimerBatchResult>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Timer batch contains a null entry.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                if (timer.TimerKind != SkillCastSchemas.TimerKind)
                {
                    foreignCount++;
                    continue;
                }

                Result<SkillCastTimerOutcome> result = ProcessTimerLocked(timer);
                if (!result.IsSuccess)
                {
                    return Result<SkillCastTimerBatchResult>.Failure(result.Error);
                }

                processedCount++;
                switch (result.Value)
                {
                    case SkillCastTimerOutcome.Transitioned:
                        transitionedCount++;
                        break;
                    case SkillCastTimerOutcome.OwnerLostHandled:
                        ownerLostCount++;
                        break;
                    case SkillCastTimerOutcome.IgnoredStale:
                        ignoredStaleCount++;
                        break;
                    default:
                        return Result<SkillCastTimerBatchResult>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Skill cast timer processing returned an undefined outcome.",
                            string.Create(CultureInfo.InvariantCulture, $"Outcome={(byte)result.Value}.")));
                }
            }

            return Result<SkillCastTimerBatchResult>.Success(new SkillCastTimerBatchResult(
                processedCount,
                transitionedCount,
                ownerLostCount,
                ignoredStaleCount,
                foreignCount));
        }
    }

    /// <summary>
    /// Scans non-terminal casts in deterministic cast identifier order and validates each caster through the injected
    /// owner validator. Lost casters transition according to the definition owner-lost policy and release uncommitted
    /// reservations atomically with the terminal transition.
    /// </summary>
    public Result<SkillCastOwnerLifecycleResult> ProcessOwnerLifecycle()
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<SkillCastOwnerLifecycleResult>.Failure(WorldFaultedError());
            }

            Result<SkillCastClockReading> clockResult = ReadClockLocked();
            if (!clockResult.IsSuccess)
            {
                return Result<SkillCastOwnerLifecycleResult>.Failure(clockResult.Error);
            }

            SkillCastClockReading now = clockResult.Value;
            List<StableId> ids = new(_state.Casts.Keys);
            ids.Sort(static (left, right) => left.CompareTo(right));
            List<StableId> transitioned = new();
            int checkedCount = 0;
            for (int index = 0; index < ids.Count; index++)
            {
                StableId castId = ids[index];
                CastRecord record = _state.Casts[castId];
                if (SkillCastTransitionRules.IsTerminal(record.Instance.State))
                {
                    continue;
                }

                checkedCount++;
                Result<Unit> aliveResult = ValidateAliveLocked(record.Caster);
                if (aliveResult.IsSuccess)
                {
                    continue;
                }

                if (!IsOwnerLostError(aliveResult.Error.Code))
                {
                    return Result<SkillCastOwnerLifecycleResult>.Failure(aliveResult.Error);
                }

                Result<Unit> transitionResult = ApplyOwnerLostLocked(record, now, "OwnerLifecycle");
                if (!transitionResult.IsSuccess)
                {
                    return Result<SkillCastOwnerLifecycleResult>.Failure(transitionResult.Error);
                }

                transitioned.Add(castId);
            }

            return Result<SkillCastOwnerLifecycleResult>.Success(new SkillCastOwnerLifecycleResult(
                checkedCount,
                transitioned.Count,
                Array.AsReadOnly(transitioned.ToArray())));
        }
    }

    /// <summary>
    /// Exports a deeply copied, deterministically ordered snapshot DTO containing definitions pinned by the snapshot,
    /// cast entries with full API-DOMAIN-002 fields plus phase/timer/idempotency metadata, active timer bindings with
    /// remaining domain units, time watermarks, pending committed events, and derivation algorithm identities.
    /// </summary>
    public SkillCastSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            IReadOnlyList<SkillDefinition> rawDefinitions = _definitions.Enumerate();
            if (rawDefinitions is null)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: skill definition provider returned a null enumeration.");
            }

            List<SkillDefinition> definitions = new(rawDefinitions.Count);
            for (int index = 0; index < rawDefinitions.Count; index++)
            {
                SkillDefinition? raw = rawDefinitions[index];
                Result<SkillDefinition> canonical = SkillDefinitionValidation.Canonicalize(raw);
                if (!canonical.IsSuccess)
                {
                    throw new InvalidOperationException(
                        $"CoreInvariantViolation: skill definition provider returned an invalid definition: {canonical.Error.Message}");
                }

                definitions.Add(SkillDefinitionValidation.CopyDefinition(canonical.Value));
            }

            definitions.Sort(static (left, right) =>
                SkillCastValidation.CompareDefinitionRefs(left.Definition, right.Definition));

            Result<SkillCastClockReading> clockResult = ReadClockLocked();
            if (!clockResult.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"CoreInvariantViolation: skill cast clock failed during snapshot export: {clockResult.Error.Message}");
            }

            SkillCastClockReading clock = clockResult.Value;
            List<StableId> ids = new(_state.Casts.Keys);
            ids.Sort(static (left, right) => left.CompareTo(right));
            List<SkillCastSnapshotEntry> entries = new(ids.Count);
            List<SkillCastIdempotencyRecord> idempotencyRecords = new(ids.Count);
            List<SkillCastTimerSnapshot> timers = new();
            for (int index = 0; index < ids.Count; index++)
            {
                CastRecord record = _state.Casts[ids[index]];
                List<SkillCastReservationSnapshot> reservations = new(record.Reservations.Count);
                for (int reservationIndex = 0; reservationIndex < record.Reservations.Count; reservationIndex++)
                {
                    ReservationEntry reservation = record.Reservations[reservationIndex];
                    reservations.Add(new SkillCastReservationSnapshot(
                        reservation.ResourceKind,
                        reservation.Amount,
                        reservation.Token,
                        reservation.ReserveKey,
                        reservation.CommitKey,
                        reservation.ReleaseKey,
                        reservation.State));
                }

                entries.Add(new SkillCastSnapshotEntry(
                    CopyInstance(record.Instance),
                    record.Causality,
                    record.PhaseOrdinal,
                    record.NextEventSequence,
                    record.TimerSequence,
                    record.ActiveTimer?.TimerId,
                    record.TerminalReason,
                    record.ResourcesCommitted,
                    record.ResourcesReleased,
                    Array.AsReadOnly(reservations.ToArray())));
                idempotencyRecords.Add(new SkillCastIdempotencyRecord(
                    record.CastId,
                    record.Caster,
                    record.Skill,
                    SkillCastValidation.CopyTargets(record.TargetSnapshot),
                    record.Causality));
                if (record.ActiveTimer is { } timerBinding)
                {
                    TimerRecord recordCopy = CopyTimerRecord(timerBinding.Record);
                    long? remaining = clock.Time.Domain == recordCopy.Domain
                        ? recordCopy.DueUnits - clock.Time.Units
                        : null;
                    timers.Add(new SkillCastTimerSnapshot(
                        timerBinding.TimerId,
                        record.CastId,
                        timerBinding.ExpectedState,
                        timerBinding.TimerSequence,
                        new TimePoint(recordCopy.Domain, recordCopy.DueUnits),
                        remaining,
                        recordCopy));
                }
            }

            idempotencyRecords.Sort(static (left, right) => left.CastId.CompareTo(right.CastId));
            timers.Sort(static (left, right) => left.TimerId.CompareTo(right.TimerId));

            List<SkillCastTimeWatermark> watermarks = new(_state.Watermarks.Count);
            foreach (KeyValuePair<TimeDomainId, long> pair in _state.Watermarks)
            {
                watermarks.Add(new SkillCastTimeWatermark(pair.Key, pair.Value));
            }

            watermarks.Sort(static (left, right) => left.Domain.CompareTo(right.Domain));

            return new SkillCastSnapshot(
                SkillCastSnapshotSchema.ServiceSchema,
                SkillCastSnapshotSchema.ServiceSchemaVersion,
                StableIdDerivation.AlgorithmId,
                StableIdDerivation.AlgorithmVersion,
                SkillCastDerivation.CastRequestDerivationId,
                SkillCastDerivation.CastRequestDerivationVersion,
                Array.AsReadOnly(definitions.ToArray()),
                Array.AsReadOnly(entries.ToArray()),
                Array.AsReadOnly(idempotencyRecords.ToArray()),
                Array.AsReadOnly(timers.ToArray()),
                Array.AsReadOnly(watermarks.ToArray()),
                Array.AsReadOnly(_state.PendingEvents.ToArray()));
        }
    }

    /// <summary>
    /// Validates an entire snapshot before replacing in-memory state. Unknown schema/version, wrong derivation
    /// algorithms, malformed/duplicate/missing data, mismatched definitions, inconsistent reservations/timers/events,
    /// or a non-empty live service are rejected without altering current cast state. Active timers are restored into
    /// the injected timer service only after all validation succeeds; on timer restore failure previously restored
    /// timers are cancelled and current cast state remains unchanged.
    /// </summary>
    public Result<Unit> RestoreSnapshot(SkillCastSnapshot? snapshot)
    {
        lock (_sync)
        {
            if (snapshot is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Skill cast snapshot is null."));
            }

            if (snapshot.Schema != SkillCastSnapshotSchema.ServiceSchema)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Skill cast snapshot schema identifier is not supported.",
                    string.Create(CultureInfo.InvariantCulture, $"Schema='{snapshot.Schema.Value}'.")));
            }

            if (snapshot.SchemaVersion != SkillCastSnapshotSchema.ServiceSchemaVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Skill cast snapshot schema version is not supported.",
                    string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={snapshot.SchemaVersion}.")));
            }

            if (!string.Equals(
                    snapshot.StableIdAlgorithmId,
                    StableIdDerivation.AlgorithmId,
                    StringComparison.Ordinal) ||
                snapshot.StableIdAlgorithmVersion != StableIdDerivation.AlgorithmVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Skill cast snapshot StableId derivation algorithm is not supported.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"AlgorithmId='{snapshot.StableIdAlgorithmId}'; Version={snapshot.StableIdAlgorithmVersion}.")));
            }

            if (!string.Equals(
                    snapshot.CastRequestDerivationId,
                    SkillCastDerivation.CastRequestDerivationId,
                    StringComparison.Ordinal) ||
                snapshot.CastRequestDerivationVersion != SkillCastDerivation.CastRequestDerivationVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Skill cast snapshot cast request derivation algorithm is not supported.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"AlgorithmId='{snapshot.CastRequestDerivationId}'; Version={snapshot.CastRequestDerivationVersion}.")));
            }

            if (snapshot.Definitions is null ||
                snapshot.Casts is null ||
                snapshot.IdempotencyRecords is null ||
                snapshot.Timers is null ||
                snapshot.TimeWatermarks is null ||
                snapshot.PendingEvents is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a null collection."));
            }

            if (!IsEmptyStateLocked())
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Skill cast snapshot restore requires an empty live service."));
            }

            Result<Dictionary<DefinitionRef, SkillDefinition>> definitionsResult =
                RestoreDefinitionsLocked(snapshot.Definitions);
            if (!definitionsResult.IsSuccess)
            {
                return Result<Unit>.Failure(definitionsResult.Error);
            }

            Dictionary<DefinitionRef, SkillDefinition> definitions = definitionsResult.Value;
            Result<Dictionary<TimerId, SkillCastTimerSnapshot>> timersResult =
                ValidateSnapshotTimersLocked(snapshot.Timers);
            if (!timersResult.IsSuccess)
            {
                return Result<Unit>.Failure(timersResult.Error);
            }

            Dictionary<TimerId, SkillCastTimerSnapshot> timersById = timersResult.Value;
            Result<RestoredCasts> castsResult = ValidateSnapshotCastsLocked(
                snapshot.Casts,
                definitions,
                timersById);
            if (!castsResult.IsSuccess)
            {
                return Result<Unit>.Failure(castsResult.Error);
            }

            RestoredCasts restoredCasts = castsResult.Value;
            Result<Unit> idempotencyResult = ValidateSnapshotIdempotencyLocked(
                snapshot.IdempotencyRecords,
                restoredCasts.Casts);
            if (!idempotencyResult.IsSuccess)
            {
                return Result<Unit>.Failure(idempotencyResult.Error);
            }

            Result<Unit> watermarksResult = ValidateSnapshotWatermarksLocked(snapshot.TimeWatermarks, out Dictionary<TimeDomainId, long>? watermarks);
            if (!watermarksResult.IsSuccess)
            {
                return Result<Unit>.Failure(watermarksResult.Error);
            }

            Result<Unit> eventsResult = ValidateSnapshotPendingEventsLocked(
                snapshot.PendingEvents,
                restoredCasts.Casts);
            if (!eventsResult.IsSuccess)
            {
                return Result<Unit>.Failure(eventsResult.Error);
            }

            List<SkillCastTimerSnapshot> orderedTimers = new(timersById.Values);
            orderedTimers.Sort(static (left, right) => left.TimerId.CompareTo(right.TimerId));
            List<TimerId> restoredTimerIds = new();
            for (int index = 0; index < orderedTimers.Count; index++)
            {
                TimerRecord timerRecord = CopyTimerRecord(orderedTimers[index].Record);
                Result<Unit> restoreTimerResult = SafeTimerRestore(timerRecord);
                if (!restoreTimerResult.IsSuccess)
                {
                    List<string> cleanupFailures = new();
                    for (int restoredIndex = 0; restoredIndex < restoredTimerIds.Count; restoredIndex++)
                    {
                        Result<Unit> cancelResult = SafeTimerCancel(restoredTimerIds[restoredIndex]);
                        if (!cancelResult.IsSuccess)
                        {
                            cleanupFailures.Add(
                                $"{FormatTimerId(restoredTimerIds[restoredIndex])}: {cancelResult.Error.Message}");
                        }
                    }

                    string? detail = cleanupFailures.Count == 0
                        ? restoreTimerResult.Error.Detail
                        : $"{restoreTimerResult.Error.Detail}; TimerCleanupFailures=[{string.Join(" | ", cleanupFailures)}]";
                    return Result<Unit>.Failure(new GsrError(
                        restoreTimerResult.Error.Code,
                        restoreTimerResult.Error.Message,
                        detail));
                }

                restoredTimerIds.Add(timerRecord.Id);
            }

            List<ISkillCastEvent> pendingEvents = new(snapshot.PendingEvents.Count);
            for (int index = 0; index < snapshot.PendingEvents.Count; index++)
            {
                pendingEvents.Add(snapshot.PendingEvents[index]);
            }

            Dictionary<CausalityId, StableId> byCausality = new();
            foreach (CastRecord record in restoredCasts.Casts.Values)
            {
                byCausality.Add(record.Causality, record.CastId);
            }

            ServiceState nextState = new()
            {
                Casts = restoredCasts.Casts,
                ByCausality = byCausality,
                PendingEvents = pendingEvents,
                Watermarks = watermarks!,
            };
            _state = nextState;
            _fault = null;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private Result<StableId> RequestCastLocked(CastRequest? request)
    {
        Result<PreparedRequest> preparedResult = PrepareRequestLocked(request);
        if (!preparedResult.IsSuccess)
        {
            return Result<StableId>.Failure(preparedResult.Error);
        }

        PreparedRequest prepared = preparedResult.Value;
        if (_state.ByCausality.TryGetValue(prepared.Causality, out StableId existingCastId))
        {
            if (!_state.Casts.TryGetValue(existingCastId, out CastRecord? existingRecord))
            {
                RecordFaultLocked(
                    true,
                    "RequestCast",
                    ErrorCode.CoreInvariantViolation,
                    "Causality idempotency index references a missing cast.",
                    $"Causality={FormatStableId(prepared.Causality.Value)}; CastId={FormatStableId(existingCastId)}.",
                    Array.AsReadOnly(Array.Empty<ReservationToken>()));
                return Result<StableId>.Failure(WorldFaultedError());
            }

            if (existingCastId == prepared.CastId &&
                existingRecord.Caster == prepared.Caster &&
                existingRecord.Skill == prepared.Skill &&
                SkillCastValidation.TargetsEqual(existingRecord.TargetSnapshot, prepared.TargetSnapshot))
            {
                return Result<StableId>.Success(existingCastId);
            }

            return Result<StableId>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Causality identifier was already used for a different cast request.",
                $"Causality={FormatStableId(prepared.Causality.Value)}; ExistingCastId={FormatStableId(existingCastId)}; " +
                $"RequestedCastId={FormatStableId(prepared.CastId)}."));
        }

        if (_state.Casts.ContainsKey(prepared.CastId))
        {
            RecordFaultLocked(
                true,
                "RequestCast",
                ErrorCode.CoreInvariantViolation,
                "Derived cast identifier collided with an existing cast without an idempotency binding.",
                FormatCastId(prepared.CastId),
                Array.AsReadOnly(Array.Empty<ReservationToken>()));
            return Result<StableId>.Failure(WorldFaultedError());
        }

        Result<SkillCastClockReading> clockResult = ReadClockLocked();
        if (!clockResult.IsSuccess)
        {
            return Result<StableId>.Failure(clockResult.Error);
        }

        SkillCastClockReading now = clockResult.Value;
        Result<Unit> nowValidation = ValidateClockForDefinitionLocked(now, prepared.Definition, record: null);
        if (!nowValidation.IsSuccess)
        {
            return Result<StableId>.Failure(nowValidation.Error);
        }

        Result<Unit> casterAliveResult = ValidateAliveLocked(prepared.Caster);
        if (!casterAliveResult.IsSuccess)
        {
            return Result<StableId>.Failure(casterAliveResult.Error);
        }

        for (int index = 0; index < prepared.TargetSnapshot.Count; index++)
        {
            Result<Unit> targetAliveResult = ValidateAliveLocked(prepared.TargetSnapshot[index]);
            if (!targetAliveResult.IsSuccess)
            {
                return Result<StableId>.Failure(new GsrError(
                    targetAliveResult.Error.Code,
                    targetAliveResult.Error.Message,
                    targetAliveResult.Error.Detail ?? string.Create(
                        CultureInfo.InvariantCulture,
                        $"TargetIndex={index}.")));
            }
        }

        Result<List<ReservationEntry>> reservationResult = ReserveAllLocked(prepared, now.Tick);
        if (!reservationResult.IsSuccess)
        {
            return Result<StableId>.Failure(reservationResult.Error);
        }

        List<ReservationEntry> reservations = reservationResult.Value;
        CastRecord draftRecord = CreateRecord(prepared, reservations);
        CastDraft draft = new(draftRecord);
        draftRecord.PhaseOrdinal = 1;
        draftRecord.Instance = BuildInstance(
            draftRecord,
            CastState.Requested,
            now.Tick,
            now.Tick,
            null);
        AppendCastRequested(draft, now.Tick);
        Result<Unit> validatingResult = TransitionLocked(
            draftRecord,
            CastState.Validating,
            now.Tick,
            null,
            timer: null);
        if (!validatingResult.IsSuccess)
        {
            RecordFaultLocked(
                true,
                "RequestCast",
                ErrorCode.CoreInvariantViolation,
                "Requested-to-Validating transition failed.",
                validatingResult.Error.Detail,
                ReservationTokens(draftRecord.Reservations));
            return Result<StableId>.Failure(WorldFaultedError());
        }

        AppendCastValidating(draft, now.Tick);

        SkillCastTiming timing = prepared.Definition.Timing;
        if (timing.Windup.Units > 0)
        {
            Result<TimePoint> windupDueResult = SkillCastValidation.AddDuration(
                now.Time,
                timing.Windup,
                "windup");
            if (!windupDueResult.IsSuccess)
            {
                return FailRequestAfterReservationsLocked(reservations, "RequestCast", windupDueResult.Error);
            }

            Result<TimerBinding> scheduleResult = SchedulePhaseTimerLocked(
                draftRecord.CastId,
                draftRecord.Caster,
                CastState.Windup,
                windupDueResult.Value,
                draftRecord.TimerSequence);
            if (!scheduleResult.IsSuccess)
            {
                return FailRequestAfterReservationsLocked(reservations, "RequestCast", scheduleResult.Error);
            }

            draftRecord.TimerSequence = scheduleResult.Value.TimerSequence;
            Result<Unit> windupResult = TransitionLocked(
                draftRecord,
                CastState.Windup,
                now.Tick,
                windupDueResult.Value,
                scheduleResult.Value);
            if (!windupResult.IsSuccess)
            {
                GsrError failure = CancelTimerAfterFailedTransitionLocked(
                    scheduleResult.Value,
                    "RequestCast",
                    windupResult.Error);
                return FailRequestAfterReservationsLocked(reservations, "RequestCast", failure);
            }

            AppendCastWindupStarted(draft, now.Tick);
        }
        else if (timing.Channeling.Units > 0)
        {
            Result<TimePoint> channelingDueResult = SkillCastValidation.AddDuration(
                now.Time,
                timing.Channeling,
                "channeling");
            if (!channelingDueResult.IsSuccess)
            {
                return FailRequestAfterReservationsLocked(reservations, "RequestCast", channelingDueResult.Error);
            }

            Result<TimerBinding> scheduleResult = SchedulePhaseTimerLocked(
                draftRecord.CastId,
                draftRecord.Caster,
                CastState.Channeling,
                channelingDueResult.Value,
                draftRecord.TimerSequence);
            if (!scheduleResult.IsSuccess)
            {
                return FailRequestAfterReservationsLocked(reservations, "RequestCast", scheduleResult.Error);
            }

            draftRecord.TimerSequence = scheduleResult.Value.TimerSequence;
            Result<Unit> channelingResult = TransitionLocked(
                draftRecord,
                CastState.Channeling,
                now.Tick,
                channelingDueResult.Value,
                scheduleResult.Value);
            if (!channelingResult.IsSuccess)
            {
                GsrError failure = CancelTimerAfterFailedTransitionLocked(
                    scheduleResult.Value,
                    "RequestCast",
                    channelingResult.Error);
                return FailRequestAfterReservationsLocked(reservations, "RequestCast", failure);
            }

            AppendCastChannelingStarted(draft, now.Tick);
        }
        else
        {
            ReleaseAttemptOutcome releaseOutcome = ApplyReleaseTransitionLocked(draft, now, isExistingCast: false);
            if (!releaseOutcome.Succeeded)
            {
                if (!releaseOutcome.ReservationsHandled)
                {
                    return FailRequestAfterReservationsLocked(reservations, "RequestCast", releaseOutcome.Error);
                }

                return Result<StableId>.Failure(releaseOutcome.Error);
            }
        }

        CommitNewCastLocked(draft, now);
        return Result<StableId>.Success(draftRecord.CastId);
    }

    private Result<Unit> ExecuteTerminalCommand(
        StableId castId,
        string reason,
        CastState terminalState,
        string operation)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<Unit>.Failure(WorldFaultedError());
            }

            if (castId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Cast identifier is empty."));
            }

            Result<Unit> reasonResult = SkillCastValidation.ValidateReason(reason);
            if (!reasonResult.IsSuccess)
            {
                return reasonResult;
            }

            if (!_state.Casts.TryGetValue(castId, out CastRecord? record))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Skill cast was not found.",
                    FormatCastId(castId)));
            }

            CastState currentState = record.Instance.State;
            if (terminalState == CastState.Cancelled && currentState == CastState.Cancelled)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (terminalState == CastState.Interrupted && currentState == CastState.Interrupted)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            bool allowed = terminalState == CastState.Cancelled
                ? SkillCastTransitionRules.CanCancel(currentState)
                : SkillCastTransitionRules.CanInterrupt(currentState);
            if (!allowed)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    terminalState == CastState.Cancelled
                        ? "Skill cast cannot be cancelled in its current state."
                        : "Skill cast cannot be interrupted in its current state.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CastId={FormatStableId(castId)}; State={currentState}.")));
            }

            Result<SkillCastClockReading> clockResult = ReadClockLocked();
            if (!clockResult.IsSuccess)
            {
                return Result<Unit>.Failure(clockResult.Error);
            }

            return ApplyTerminalTransitionLocked(record, terminalState, reason, clockResult.Value, operation);
        }
    }

    private Result<Unit> ApplyTerminalTransitionLocked(
        CastRecord record,
        CastState terminalState,
        string reason,
        SkillCastClockReading now,
        string operation)
    {
        if (now.Tick < record.Instance.StateSinceTick)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Simulation tick moved backwards for skill cast.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; StateSinceTick={record.Instance.StateSinceTick}; NowTick={now.Tick}.")));
        }

        Result<Unit> transitionValidation =
            SkillCastTransitionRules.ValidateTransition(record.Instance.State, terminalState);
        if (!transitionValidation.IsSuccess)
        {
            return transitionValidation;
        }

        CastDraft draft = new(record.Clone());
        if (draft.Record.ActiveTimer is { } activeTimer)
        {
            Result<Unit> cancelResult = CancelTimerSafeLocked(activeTimer);
            if (!cancelResult.IsSuccess)
            {
                if (cancelResult.Error.Code == ErrorCode.CoreInvariantViolation)
                {
                    RecordFaultLocked(
                        true,
                        operation,
                        ErrorCode.CoreInvariantViolation,
                        "Active skill cast timer cancellation failed; world fault diagnostic recorded.",
                        cancelResult.Error.Detail,
                        ReservationTokens(draft.Record.Reservations));
                    return Result<Unit>.Failure(WorldFaultedError());
                }

                RecordFaultLocked(
                    false,
                    operation,
                    cancelResult.Error.Code,
                    cancelResult.Error.Message,
                    cancelResult.Error.Detail,
                    Array.AsReadOnly(Array.Empty<ReservationToken>()));
                return Result<Unit>.Failure(cancelResult.Error);
            }
        }

        bool committedResources = draft.Record.ResourcesCommitted;
        if (!committedResources)
        {
            for (int index = 0; index < draft.Record.Reservations.Count; index++)
            {
                if (draft.Record.Reservations[index].State != SkillReservationState.Reserved)
                {
                    RecordFaultLocked(
                        true,
                        operation,
                        ErrorCode.CoreInvariantViolation,
                        "Uncommitted cast reservation has an unexpected state before release.",
                        $"CastId={FormatStableId(draft.Record.CastId)}; Index={index}; State={draft.Record.Reservations[index].State}.",
                        ReservationTokens(draft.Record.Reservations));
                    return Result<Unit>.Failure(WorldFaultedError());
                }
            }

            for (int index = 0; index < draft.Record.Reservations.Count; index++)
            {
                ReservationEntry entry = draft.Record.Reservations[index];
                Result<Unit> releaseResult = SafeReservationRelease(entry.Token, entry.ReleaseKey);
                if (!releaseResult.IsSuccess)
                {
                    if (index > 0 || releaseResult.Error.Code == ErrorCode.CoreInvariantViolation)
                    {
                        RecordFaultLocked(
                            true,
                            operation,
                            ErrorCode.CoreInvariantViolation,
                            "Skill cast reservation release failed and partial release could not be rolled back.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"CastId={FormatStableId(draft.Record.CastId)}; FailedIndex={index}; " +
                                $"OriginalError={releaseResult.Error.Code}:{releaseResult.Error.Message}; " +
                                $"OriginalDetail={releaseResult.Error.Detail}."),
                            ReservationTokensFrom(draft.Record.Reservations, index));
                        return Result<Unit>.Failure(WorldFaultedError());
                    }

                    RecordFaultLocked(
                        false,
                        operation,
                        releaseResult.Error.Code,
                        releaseResult.Error.Message,
                        releaseResult.Error.Detail,
                        Array.AsReadOnly(Array.Empty<ReservationToken>()));
                    return Result<Unit>.Failure(releaseResult.Error);
                }
            }

            for (int index = 0; index < draft.Record.Reservations.Count; index++)
            {
                draft.Record.Reservations[index].State = SkillReservationState.Released;
            }

            draft.Record.ResourcesCommitted = false;
            draft.Record.ResourcesReleased = true;
        }

        draft.Record.TerminalReason = reason;
        Result<Unit> transitionResult = TransitionLocked(
            draft.Record,
            terminalState,
            now.Tick,
            completionDue: null,
            timer: null);
        if (!transitionResult.IsSuccess)
        {
            RecordFaultLocked(
                true,
                operation,
                ErrorCode.CoreInvariantViolation,
                "Terminal skill cast transition failed after resource handling.",
                transitionResult.Error.Detail,
                ReservationTokens(draft.Record.Reservations));
            return Result<Unit>.Failure(WorldFaultedError());
        }

        if (!committedResources)
        {
            for (int index = 0; index < draft.Record.Reservations.Count; index++)
            {
                AppendCastResourceReleased(draft, now.Tick, draft.Record.Reservations[index], reason);
            }
        }

        AppendTerminalEvent(draft, terminalState, now.Tick, reason);
        CommitExistingCastLocked(draft);
        _fault = null;
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ApplyOwnerLostLocked(CastRecord record, SkillCastClockReading now, string operation)
    {
        CastState terminalState = record.Definition.OwnerLostPolicy == SkillOwnerLostPolicy.Interrupt
            ? CastState.Interrupted
            : CastState.Failed;
        return ApplyTerminalTransitionLocked(record, terminalState, "owner-lost", now, operation);
    }

    private Result<SkillCastTimerOutcome> ProcessTimerLocked(TimerRecord? timer)
    {
        if (timer is null)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer record is null."));
        }

        if (timer.TimerKind != SkillCastSchemas.TimerKind)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Timer kind does not belong to skill cast phase timers.",
                string.Create(CultureInfo.InvariantCulture, $"TimerKind='{timer.TimerKind.Value}'.")));
        }

        if (timer.Schema != SkillCastSchemas.TimerPayloadSchema ||
            timer.SchemaVersion != SkillCastSchemas.TimerPayloadSchemaVersion)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Skill cast timer payload schema or version is not supported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{timer.Schema.Value}'; Version={timer.SchemaVersion}.")));
        }

        if (!SkillCastValidation.IsValidDomainId(timer.Domain))
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast timer time domain is invalid.",
                $"Domain='{timer.Domain.Value}'."));
        }

        if (timer.DueUnits < 0)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast timer due units must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"DueUnits={timer.DueUnits}.")));
        }

        if (timer.RepeatPolicy != TimerRepeatPolicy.OneShot || timer.PeriodUnits.HasValue)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast phase timers must be one-shot without a period.",
                $"RepeatPolicy={timer.RepeatPolicy}; PeriodUnits={(timer.PeriodUnits.HasValue ? timer.PeriodUnits.Value.ToString(CultureInfo.InvariantCulture) : "null")}."));
        }

        Result<SkillCastTimerPayload> payloadResult =
            SkillCastTimerPayloadCodec.Decode(timer.Payload, timer.SchemaVersion);
        if (!payloadResult.IsSuccess)
        {
            return Result<SkillCastTimerOutcome>.Failure(payloadResult.Error);
        }

        SkillCastTimerPayload payload = payloadResult.Value;
        Result<SkillCastClockReading> clockResult = ReadClockLocked();
        if (!clockResult.IsSuccess)
        {
            return Result<SkillCastTimerOutcome>.Failure(clockResult.Error);
        }

        SkillCastClockReading now = clockResult.Value;
        if (now.Time.Domain != timer.Domain)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast timer domain does not match the current clock domain.",
                $"TimerDomain='{timer.Domain.Value}'; ClockDomain='{now.Time.Domain.Value}'."));
        }

        if (!_state.Casts.TryGetValue(payload.CastId, out CastRecord? record))
        {
            return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.IgnoredStale);
        }

        DefinitionRef timingReference = record.Definition.Definition;
        TimeDomainId definitionDomain = record.Definition.Timing.Windup.Domain;
        if (timer.Domain != definitionDomain)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast timer domain does not match the cast definition time domain.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; TimerDomain='{timer.Domain.Value}'; " +
                    $"DefinitionDomain='{definitionDomain.Value}'; Definition={SkillCastValidation.FormatDefinitionRef(timingReference)}.")));
        }

        if (timer.Owner is not { } timerOwner || timerOwner != record.Caster)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast timer owner does not match the cast caster.",
                string.Create(CultureInfo.InvariantCulture, $"CastId={FormatStableId(record.CastId)}.")));
        }

        if (record.Instance.State is not (CastState.Windup or CastState.Channeling or CastState.Recovery))
        {
            return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.IgnoredStale);
        }

        TimerBinding? activeTimer = record.ActiveTimer;
        if (activeTimer is null)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Timed skill cast is missing its active timer binding.",
                $"CastId={FormatStableId(record.CastId)}; State={record.Instance.State}."));
        }

        if (timer.Id != activeTimer.TimerId)
        {
            return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.IgnoredStale);
        }

        if (payload.TimerSequence != activeTimer.TimerSequence ||
            payload.ExpectedState != activeTimer.ExpectedState ||
            payload.ExpectedState != record.Instance.State ||
            activeTimer.ExpectedState != record.Instance.State)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Active skill cast timer payload does not match the active timer binding.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; State={record.Instance.State}; " +
                    $"PayloadSequence={payload.TimerSequence}; ActiveSequence={activeTimer.TimerSequence}.")));
        }

        if (timer.DueUnits != activeTimer.Record.DueUnits ||
            record.Instance.CompletionDue is not { } completionDue ||
            completionDue.Domain != timer.Domain ||
            completionDue.Units != timer.DueUnits)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Active skill cast timer due time does not match the cast completion due time.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; TimerDue={timer.DueUnits}; " +
                    $"CompletionDue={(record.Instance.CompletionDue.HasValue ? record.Instance.CompletionDue.Value.Units.ToString(CultureInfo.InvariantCulture) : "null")}.")));
        }

        if (now.Time.Units < timer.DueUnits)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Skill cast timer has not reached its due time.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; DueUnits={timer.DueUnits}; NowUnits={now.Time.Units}.")));
        }

        if (now.Tick < record.Instance.StateSinceTick)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Simulation tick moved backwards for skill cast.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; StateSinceTick={record.Instance.StateSinceTick}; NowTick={now.Tick}.")));
        }

        if (_state.Watermarks.TryGetValue(timer.Domain, out long watermark) && now.Time.Units < watermark)
        {
            return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Skill cast time moved backwards for the time domain.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Domain='{timer.Domain.Value}'; LastUnits={watermark}; NowUnits={now.Time.Units}.")));
        }

        Result<Unit> aliveResult = ValidateAliveLocked(record.Caster);
        if (!aliveResult.IsSuccess)
        {
            if (IsOwnerLostError(aliveResult.Error.Code))
            {
                Result<Unit> ownerLostResult = ApplyOwnerLostLocked(record, now, "Timer");
                if (!ownerLostResult.IsSuccess)
                {
                    return Result<SkillCastTimerOutcome>.Failure(ownerLostResult.Error);
                }

                UpdateWatermarkLocked(now.Time);
                _fault = null;
                return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.OwnerLostHandled);
            }

            return Result<SkillCastTimerOutcome>.Failure(aliveResult.Error);
        }

        CastDraft draft = new(record.Clone());
        switch (record.Instance.State)
        {
            case CastState.Windup:
                if (record.Definition.Timing.Channeling.Units > 0)
                {
                    Result<TimePoint> channelingDueResult = SkillCastValidation.AddDuration(
                        now.Time,
                        record.Definition.Timing.Channeling,
                        "channeling");
                    if (!channelingDueResult.IsSuccess)
                    {
                        return Result<SkillCastTimerOutcome>.Failure(channelingDueResult.Error);
                    }

                    Result<TimerBinding> scheduleResult = SchedulePhaseTimerLocked(
                        draft.Record.CastId,
                        draft.Record.Caster,
                        CastState.Channeling,
                        channelingDueResult.Value,
                        draft.Record.TimerSequence);
                    if (!scheduleResult.IsSuccess)
                    {
                        return Result<SkillCastTimerOutcome>.Failure(scheduleResult.Error);
                    }

                    draft.Record.TimerSequence = scheduleResult.Value.TimerSequence;
                    Result<Unit> channelingResult = TransitionLocked(
                        draft.Record,
                        CastState.Channeling,
                        now.Tick,
                        channelingDueResult.Value,
                        scheduleResult.Value);
                    if (!channelingResult.IsSuccess)
                    {
                        return Result<SkillCastTimerOutcome>.Failure(
                            CancelTimerAfterFailedTransitionLocked(
                                scheduleResult.Value,
                                "Timer",
                                channelingResult.Error));
                    }

                    AppendCastChannelingStarted(draft, now.Tick);
                    CommitExistingCastLocked(draft);
                    UpdateWatermarkLocked(now.Time);
                    _fault = null;
                    return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.Transitioned);
                }

                return CompleteReleaseFromTimerLocked(draft, now);
            case CastState.Channeling:
                return CompleteReleaseFromTimerLocked(draft, now);
            case CastState.Recovery:
                Result<Unit> completedResult = TransitionLocked(
                    draft.Record,
                    CastState.Completed,
                    now.Tick,
                    completionDue: null,
                    timer: null);
                if (!completedResult.IsSuccess)
                {
                    return Result<SkillCastTimerOutcome>.Failure(completedResult.Error);
                }

                AppendCastCompleted(draft, now.Tick);
                CommitExistingCastLocked(draft);
                UpdateWatermarkLocked(now.Time);
                _fault = null;
                return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.Transitioned);
            default:
                return Result<SkillCastTimerOutcome>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Timed cast timer processing reached a non-timed state.",
                    $"CastId={FormatStableId(record.CastId)}; State={record.Instance.State}."));
        }
    }

    private Result<SkillCastTimerOutcome> CompleteReleaseFromTimerLocked(CastDraft draft, SkillCastClockReading now)
    {
        ReleaseAttemptOutcome releaseOutcome = ApplyReleaseTransitionLocked(draft, now, isExistingCast: true);
        if (releaseOutcome.Succeeded)
        {
            CommitExistingCastLocked(draft);
            UpdateWatermarkLocked(now.Time);
            _fault = null;
            return Result<SkillCastTimerOutcome>.Success(SkillCastTimerOutcome.Transitioned);
        }

        if (releaseOutcome.DraftMutated)
        {
            CommitExistingCastLocked(draft);
            UpdateWatermarkLocked(now.Time);
        }

        return Result<SkillCastTimerOutcome>.Failure(releaseOutcome.Error);
    }

    private ReleaseAttemptOutcome ApplyReleaseTransitionLocked(
        CastDraft draft,
        SkillCastClockReading now,
        bool isExistingCast)
    {
        CastRecord record = draft.Record;
        SkillDefinition definition = record.Definition;
        TimerBinding? recoveryBinding = null;
        TimePoint? recoveryDue = null;
        if (definition.Timing.Recovery.Units > 0)
        {
            Result<TimePoint> dueResult = SkillCastValidation.AddDuration(
                now.Time,
                definition.Timing.Recovery,
                "recovery");
            if (!dueResult.IsSuccess)
            {
                return ReleaseFailure(dueResult.Error, mutated: false, reservationsHandled: false);
            }

            Result<TimerBinding> scheduleResult = SchedulePhaseTimerLocked(
                record.CastId,
                record.Caster,
                CastState.Recovery,
                dueResult.Value,
                record.TimerSequence);
            if (!scheduleResult.IsSuccess)
            {
                return ReleaseFailure(scheduleResult.Error, mutated: false, reservationsHandled: false);
            }

            recoveryBinding = scheduleResult.Value;
            recoveryDue = dueResult.Value;
        }

        int failedIndex = -1;
        GsrError commitError = default;
        for (int index = 0; index < record.Reservations.Count; index++)
        {
            ReservationEntry entry = record.Reservations[index];
            if (entry.State != SkillReservationState.Reserved)
            {
                RecordFaultLocked(
                    true,
                    "Commit",
                    ErrorCode.CoreInvariantViolation,
                    "Skill cast reservation has an unexpected state before commit.",
                    $"CastId={FormatStableId(record.CastId)}; Index={index}; State={entry.State}.",
                    ReservationTokens(record.Reservations));
                return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
            }

            Result<Unit> commitResult = SafeReservationCommit(entry.Token, entry.CommitKey);
            if (!commitResult.IsSuccess)
            {
                failedIndex = index;
                commitError = commitResult.Error;
                break;
            }
        }

        if (failedIndex >= 0)
        {
            bool timerCancelFailed = false;
            if (recoveryBinding is not null)
            {
                Result<Unit> cancelResult = CancelTimerSafeLocked(recoveryBinding);
                if (!cancelResult.IsSuccess)
                {
                    timerCancelFailed = true;
                    commitError = new GsrError(
                        commitError.Code,
                        commitError.Message,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{commitError.Detail ?? string.Empty}; RecoveryTimerCancelError={cancelResult.Error.Code}:{cancelResult.Error.Message}."));
                }
            }

            if (failedIndex > 0 || commitError.Code == ErrorCode.CoreInvariantViolation)
            {
                RecordFaultLocked(
                    true,
                    "Commit",
                    ErrorCode.CoreInvariantViolation,
                    "Skill cast reservation commit failed and partial commit cannot be rolled back.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CastId={FormatStableId(record.CastId)}; FailedIndex={failedIndex}; " +
                        $"OriginalError={commitError.Code}:{commitError.Message}; OriginalDetail={commitError.Detail}."),
                    ReservationTokens(record.Reservations));
                return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
            }

            ReleaseLoopResult rollbackResult = ReleaseAllReservationsExternalLocked(record.Reservations);
            if (!rollbackResult.Succeeded || timerCancelFailed)
            {
                GsrError rollbackError = rollbackResult.Succeeded
                    ? new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Recovery timer cancellation failed after commit rollback.")
                    : rollbackResult.Error;
                RecordFaultLocked(
                    true,
                    "CommitRollback",
                    ErrorCode.CoreInvariantViolation,
                    "Skill cast commit rollback failed; world fault diagnostic recorded.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CastId={FormatStableId(record.CastId)}; " +
                        $"RollbackError={rollbackError.Code}:{rollbackError.Message}; " +
                        $"RollbackDetail={rollbackError.Detail}."),
                    rollbackResult.Succeeded
                        ? ReservationTokens(record.Reservations)
                        : ReservationTokensFrom(record.Reservations, rollbackResult.FailedIndex));
                return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
            }

            if (!isExistingCast)
            {
                RecordFaultLocked(
                    false,
                    "Commit",
                    commitError.Code,
                    commitError.Message,
                    commitError.Detail,
                    Array.AsReadOnly(Array.Empty<ReservationToken>()));
                return ReleaseFailure(commitError, mutated: false, reservationsHandled: true);
            }

            string failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"commit-failed:{commitError.Code}");
            for (int index = 0; index < record.Reservations.Count; index++)
            {
                record.Reservations[index].State = SkillReservationState.Released;
            }

            record.ResourcesCommitted = false;
            record.ResourcesReleased = true;
            record.TerminalReason = failureReason;
            Result<Unit> failedTransition = TransitionLocked(
                record,
                CastState.Failed,
                now.Tick,
                completionDue: null,
                timer: null);
            if (!failedTransition.IsSuccess)
            {
                RecordFaultLocked(
                    true,
                    "Commit",
                    ErrorCode.CoreInvariantViolation,
                    "Failed transition after commit rollback failed.",
                    failedTransition.Error.Detail,
                    ReservationTokens(record.Reservations));
                return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
            }

            for (int index = 0; index < record.Reservations.Count; index++)
            {
                AppendCastResourceReleased(draft, now.Tick, record.Reservations[index], failureReason);
            }

            AppendCastFailed(draft, now.Tick, failureReason);
            RecordFaultLocked(
                false,
                "Commit",
                commitError.Code,
                commitError.Message,
                commitError.Detail,
                Array.AsReadOnly(Array.Empty<ReservationToken>()));
            return ReleaseFailure(commitError, mutated: true, reservationsHandled: true);
        }

        for (int index = 0; index < record.Reservations.Count; index++)
        {
            record.Reservations[index].State = SkillReservationState.Committed;
        }

        record.ResourcesCommitted = true;
        record.ResourcesReleased = false;
        Result<Unit> releasedTransition = TransitionLocked(
            record,
            CastState.Released,
            now.Tick,
            completionDue: null,
            timer: null);
        if (!releasedTransition.IsSuccess)
        {
            RecordFaultLocked(
                true,
                "Commit",
                ErrorCode.CoreInvariantViolation,
                "Released transition failed after resource commit.",
                releasedTransition.Error.Detail,
                ReservationTokens(record.Reservations));
            return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
        }

        for (int index = 0; index < record.Reservations.Count; index++)
        {
            AppendCastResourceCommitted(draft, now.Tick, record.Reservations[index]);
        }

        AppendCastReleased(draft, now.Tick);

        if (definition.Timing.Recovery.Units > 0)
        {
            record.TimerSequence = recoveryBinding!.TimerSequence;
            Result<Unit> recoveryResult = TransitionLocked(
                record,
                CastState.Recovery,
                now.Tick,
                recoveryDue,
                recoveryBinding);
            if (!recoveryResult.IsSuccess)
            {
                RecordFaultLocked(
                    true,
                    "Commit",
                    ErrorCode.CoreInvariantViolation,
                    "Recovery transition failed after resource commit.",
                    recoveryResult.Error.Detail,
                    ReservationTokens(record.Reservations));
                return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
            }

            AppendCastRecoveryStarted(draft, now.Tick);
        }
        else
        {
            Result<Unit> completedTransition = TransitionLocked(
                record,
                CastState.Completed,
                now.Tick,
                completionDue: null,
                timer: null);
            if (!completedTransition.IsSuccess)
            {
                RecordFaultLocked(
                    true,
                    "Commit",
                    ErrorCode.CoreInvariantViolation,
                    "Completed transition failed after resource commit.",
                    completedTransition.Error.Detail,
                    ReservationTokens(record.Reservations));
                return ReleaseFailure(WorldFaultedError(), mutated: false, reservationsHandled: true);
            }

            AppendCastCompleted(draft, now.Tick);
        }

        return new ReleaseAttemptOutcome(true, true, true, default);
    }

    private Result<PreparedRequest> PrepareRequestLocked(CastRequest? request)
    {
        if (request is null)
        {
            return Result<PreparedRequest>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Cast request is null."));
        }

        if (!SkillCastValidation.IsValidObjectRef(request.Caster))
        {
            return Result<PreparedRequest>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Cast request caster reference is invalid.",
                SkillCastValidation.FormatObjectRef(request.Caster)));
        }

        if (request.Causality.Value.IsEmpty)
        {
            return Result<PreparedRequest>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Cast request causality identifier is empty."));
        }

        Result<Unit> skillReferenceResult =
            SkillCastValidation.ValidateDefinitionRef(request.Skill, "cast request skill");
        if (!skillReferenceResult.IsSuccess)
        {
            return Result<PreparedRequest>.Failure(skillReferenceResult.Error);
        }

        Result<SkillDefinition> definitionResult = SafeDefinitionGet(request.Skill);
        if (!definitionResult.IsSuccess)
        {
            return Result<PreparedRequest>.Failure(definitionResult.Error);
        }

        Result<SkillDefinition> canonicalResult = SkillDefinitionValidation.Canonicalize(definitionResult.Value);
        if (!canonicalResult.IsSuccess)
        {
            return Result<PreparedRequest>.Failure(canonicalResult.Error);
        }

        SkillDefinition definition = canonicalResult.Value;
        if (definition.Definition != request.Skill)
        {
            return Result<PreparedRequest>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill definition provider returned a definition with a different reference.",
                $"Requested={SkillCastValidation.FormatDefinitionRef(request.Skill)}; " +
                $"Returned={SkillCastValidation.FormatDefinitionRef(definition.Definition)}."));
        }

        Result<IReadOnlyList<ObjectRef>> targetResult = NormalizeTargets(request.Caster, definition, request.Targets);
        if (!targetResult.IsSuccess)
        {
            return Result<PreparedRequest>.Failure(targetResult.Error);
        }

        Result<StableId> castIdResult = SkillCastDerivation.DeriveCastId(
            request.Caster,
            request.Skill,
            targetResult.Value,
            request.Causality);
        if (!castIdResult.IsSuccess)
        {
            return Result<PreparedRequest>.Failure(castIdResult.Error);
        }

        return Result<PreparedRequest>.Success(new PreparedRequest(
            castIdResult.Value,
            request.Caster,
            request.Skill,
            targetResult.Value,
            request.Causality,
            definition));
    }

    private static Result<IReadOnlyList<ObjectRef>> NormalizeTargets(
        ObjectRef caster,
        SkillDefinition definition,
        IReadOnlyList<ObjectRef> targets)
    {
        if (targets.Count == 0 && !definition.AllowEmptyTargets)
        {
            return Result<IReadOnlyList<ObjectRef>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast request target list is empty and the definition does not allow empty targets.",
                SkillCastValidation.FormatDefinitionRef(definition.Definition)));
        }

        ObjectRef[] copy = new ObjectRef[targets.Count];
        HashSet<ObjectRef> seen = new();
        for (int index = 0; index < targets.Count; index++)
        {
            ObjectRef target = targets[index];
            if (!SkillCastValidation.IsValidObjectRef(target))
            {
                return Result<IReadOnlyList<ObjectRef>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill cast target reference is invalid.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Index={index}; Target={SkillCastValidation.FormatObjectRef(target)}.")));
            }

            if (target.World != caster.World)
            {
                return Result<IReadOnlyList<ObjectRef>>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    "Skill cast target belongs to a different world than the caster.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Index={index}; CasterWorld={caster.World.High:x16}:{caster.World.Low:x16}; " +
                        $"TargetWorld={target.World.High:x16}:{target.World.Low:x16}.")));
            }

            if (!seen.Add(target))
            {
                return Result<IReadOnlyList<ObjectRef>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill cast request contains a duplicate target reference.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Index={index}; Target={SkillCastValidation.FormatObjectRef(target)}.")));
            }

            copy[index] = target;
        }

        if (definition.TargetSnapshotPolicy == SkillTargetSnapshotPolicy.StableIdSorted)
        {
            Array.Sort(copy, static (left, right) => SkillCastValidation.CompareObjectRefs(left, right));
        }

        return Result<IReadOnlyList<ObjectRef>>.Success(Array.AsReadOnly(copy));
    }

    private Result<List<ReservationEntry>> ReserveAllLocked(PreparedRequest prepared, long requestTick)
    {
        List<ReservationEntry> entries = new(prepared.Definition.ResourceCosts.Count);
        for (int index = 0; index < prepared.Definition.ResourceCosts.Count; index++)
        {
            SkillResourceCost cost = prepared.Definition.ResourceCosts[index];
            Result<SkillReservationTicket> ticketResult =
                SafeGetTicket(prepared.Caster, cost.ResourceKind, requestTick);
            if (!ticketResult.IsSuccess)
            {
                return FailureAfterReserveCleanupLocked(entries, ticketResult.Error);
            }

            SkillReservationTicket ticket = ticketResult.Value;
            if (ticket.ExpectedVersion < 0 || ticket.ExpiryTick < 0 || ticket.ExpiryTick < requestTick)
            {
                return FailureAfterReserveCleanupLocked(
                    entries,
                    new GsrError(
                        ErrorCode.ValidationFailed,
                        "Skill cast reservation ticket is invalid.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Index={index}; ResourceKind='{cost.ResourceKind.Value}'; " +
                            $"ExpectedVersion={ticket.ExpectedVersion}; ExpiryTick={ticket.ExpiryTick}; RequestTick={requestTick}.")));
            }

            Result<IdempotencyKey> reserveKeyResult = SkillCastDerivation.DeriveReservationKey(
                prepared.CastId,
                cost.ResourceKind,
                cost.Amount,
                SkillCastDerivation.ReserveOperation);
            if (!reserveKeyResult.IsSuccess)
            {
                return FailureAfterReserveCleanupLocked(entries, reserveKeyResult.Error);
            }

            Result<IdempotencyKey> commitKeyResult = SkillCastDerivation.DeriveReservationKey(
                prepared.CastId,
                cost.ResourceKind,
                cost.Amount,
                SkillCastDerivation.CommitOperation);
            if (!commitKeyResult.IsSuccess)
            {
                return FailureAfterReserveCleanupLocked(entries, commitKeyResult.Error);
            }

            Result<IdempotencyKey> releaseKeyResult = SkillCastDerivation.DeriveReservationKey(
                prepared.CastId,
                cost.ResourceKind,
                cost.Amount,
                SkillCastDerivation.ReleaseOperation);
            if (!releaseKeyResult.IsSuccess)
            {
                return FailureAfterReserveCleanupLocked(entries, releaseKeyResult.Error);
            }

            Result<ReservationToken> reserveResult = SafeReserve(
                prepared.Caster,
                cost.ResourceKind,
                cost.Amount,
                ticket,
                reserveKeyResult.Value);
            if (!reserveResult.IsSuccess)
            {
                if (reserveResult.Error.Code == ErrorCode.CoreInvariantViolation)
                {
                    ReleaseLoopResult cleanup = ReleaseAllReservationsExternalLocked(entries);
                    RecordFaultLocked(
                        true,
                        "Reserve",
                        ErrorCode.CoreInvariantViolation,
                        "Skill cast reservation returned a core invariant violation.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"CastId={FormatStableId(prepared.CastId)}; ResourceKind='{cost.ResourceKind.Value}'; " +
                            $"Error={reserveResult.Error.Code}:{reserveResult.Error.Message}; " +
                            $"CleanupSucceeded={cleanup.Succeeded}."),
                        cleanup.Succeeded
                            ? Array.AsReadOnly(Array.Empty<ReservationToken>())
                            : ReservationTokensFrom(entries, cleanup.FailedIndex));
                    return Result<List<ReservationEntry>>.Failure(WorldFaultedError());
                }

                return FailureAfterReserveCleanupLocked(entries, reserveResult.Error);
            }

            ReservationToken token = reserveResult.Value;
            if (token.Value.IsEmpty)
            {
                return FailureAfterReserveCleanupLocked(
                    entries,
                    new GsrError(
                        ErrorCode.InternalError,
                        "Reservation service returned an empty reservation token.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"CastId={FormatStableId(prepared.CastId)}; ResourceKind='{cost.ResourceKind.Value}'.")));
            }

            for (int existingIndex = 0; existingIndex < entries.Count; existingIndex++)
            {
                if (entries[existingIndex].Token == token)
                {
                    return FailureAfterReserveCleanupLocked(
                        entries,
                        new GsrError(
                            ErrorCode.DuplicateIdentity,
                            "Reservation service returned a duplicate reservation token.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"CastId={FormatStableId(prepared.CastId)}; ResourceKind='{cost.ResourceKind.Value}'.")));
                }
            }

            entries.Add(new ReservationEntry(
                cost.ResourceKind,
                cost.Amount,
                token,
                reserveKeyResult.Value,
                commitKeyResult.Value,
                releaseKeyResult.Value,
                SkillReservationState.Reserved));
        }

        return Result<List<ReservationEntry>>.Success(entries);
    }

    private Result<List<ReservationEntry>> FailureAfterReserveCleanupLocked(
        List<ReservationEntry> entries,
        GsrError error)
    {
        if (entries.Count == 0)
        {
            return Result<List<ReservationEntry>>.Failure(error);
        }

        ReleaseLoopResult cleanup = ReleaseAllReservationsExternalLocked(entries);
        if (!cleanup.Succeeded)
        {
            RecordFaultLocked(
                true,
                "ReserveCleanup",
                ErrorCode.CoreInvariantViolation,
                "Skill cast reservation cleanup failed; world fault diagnostic recorded.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"OriginalError={error.Code}:{error.Message}; " +
                    $"CleanupError={cleanup.Error.Code}:{cleanup.Error.Message}; CleanupDetail={cleanup.Error.Detail}."),
                ReservationTokensFrom(entries, cleanup.FailedIndex));
            return Result<List<ReservationEntry>>.Failure(WorldFaultedError());
        }

        return Result<List<ReservationEntry>>.Failure(error);
    }

    private Result<StableId> FailRequestAfterReservationsLocked(
        List<ReservationEntry> entries,
        string operation,
        GsrError error)
    {
        if (entries.Count == 0)
        {
            return Result<StableId>.Failure(error);
        }

        ReleaseLoopResult cleanup = ReleaseAllReservationsExternalLocked(entries);
        if (!cleanup.Succeeded)
        {
            RecordFaultLocked(
                true,
                operation,
                ErrorCode.CoreInvariantViolation,
                "Skill cast reservation cleanup failed; world fault diagnostic recorded.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"OriginalError={error.Code}:{error.Message}; " +
                    $"CleanupError={cleanup.Error.Code}:{cleanup.Error.Message}; CleanupDetail={cleanup.Error.Detail}."),
                ReservationTokensFrom(entries, cleanup.FailedIndex));
            return Result<StableId>.Failure(WorldFaultedError());
        }

        return Result<StableId>.Failure(error);
    }

    private ReleaseLoopResult ReleaseAllReservationsExternalLocked(List<ReservationEntry> entries)
    {
        for (int index = 0; index < entries.Count; index++)
        {
            Result<Unit> releaseResult = SafeReservationRelease(entries[index].Token, entries[index].ReleaseKey);
            if (!releaseResult.IsSuccess)
            {
                return new ReleaseLoopResult(false, index, releaseResult.Error);
            }
        }

        return new ReleaseLoopResult(true, entries.Count, default);
    }

    private Result<TimerBinding> SchedulePhaseTimerLocked(
        StableId castId,
        ObjectRef caster,
        CastState expectedState,
        TimePoint due,
        long currentTimerSequence)
    {
        if (currentTimerSequence >= long.MaxValue)
        {
            return Result<TimerBinding>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast timer sequence space is exhausted.",
                FormatCastId(castId)));
        }

        long candidate = currentTimerSequence;
        for (int attempt = 0; attempt < MaxTimerScheduleAttempts; attempt++)
        {
            if (candidate >= long.MaxValue)
            {
                return Result<TimerBinding>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill cast timer sequence space is exhausted.",
                    FormatCastId(castId)));
            }

            candidate++;
            if (candidate <= 0)
            {
                return Result<TimerBinding>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill cast timer sequence space is exhausted.",
                    FormatCastId(castId)));
            }

            Result<TimerId> timerIdResult = SkillCastDerivation.DeriveTimerId(castId, (ulong)candidate);
            if (!timerIdResult.IsSuccess)
            {
                return Result<TimerBinding>.Failure(timerIdResult.Error);
            }

            SkillCastTimerPayload payload = new(castId, candidate, expectedState);
            ReadOnlyMemory<byte> payloadBytes = SkillCastTimerPayloadCodec.Encode(payload);
            TimerRecord timerRecord = new(
                timerIdResult.Value,
                caster,
                SkillCastSchemas.TimerKind,
                due.Domain,
                due.Units,
                PeriodUnits: null,
                TimerRepeatPolicy.OneShot,
                TimerCatchUpPolicy.CatchUp,
                SkillCastSchemas.TimerPayloadSchema,
                SkillCastSchemas.TimerPayloadSchemaVersion,
                payloadBytes,
                PauseWithOwner: false,
                Sequence: 0);
            Result<Unit> scheduleResult = SafeTimerSchedule(timerRecord);
            if (scheduleResult.IsSuccess)
            {
                return Result<TimerBinding>.Success(new TimerBinding(
                    timerIdResult.Value,
                    candidate,
                    expectedState,
                    timerRecord,
                    payload));
            }

            if (scheduleResult.Error.Code == ErrorCode.DuplicateIdentity && attempt + 1 < MaxTimerScheduleAttempts)
            {
                continue;
            }

            return Result<TimerBinding>.Failure(scheduleResult.Error);
        }

        return Result<TimerBinding>.Failure(new GsrError(
            ErrorCode.DuplicateIdentity,
            "Skill cast timer schedule exhausted distinct deterministic timer identifiers.",
            FormatCastId(castId)));
    }

    private Result<Unit> TransitionLocked(
        CastRecord record,
        CastState toState,
        long tick,
        TimePoint? completionDue,
        TimerBinding? timer)
    {
        Result<Unit> validation = SkillCastTransitionRules.ValidateTransition(record.Instance.State, toState);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        bool timedState = SkillCastTransitionRules.IsTimedState(toState);
        if (timedState)
        {
            if (!completionDue.HasValue || timer is null || timer.ExpectedState != toState)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Timed skill cast transition requires matching completion due and timer binding.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CastId={FormatStableId(record.CastId)}; ToState={toState}.")));
            }
        }
        else if (completionDue.HasValue || timer is not null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Non-timed skill cast transition must not carry completion due or timer binding.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; ToState={toState}.")));
        }

        if (record.PhaseOrdinal == long.MaxValue)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast phase ordinal is exhausted.",
                FormatCastId(record.CastId)));
        }

        record.PhaseOrdinal++;
        record.ActiveTimer = timer;
        record.Instance = BuildInstance(
            record,
            toState,
            record.Instance.StartedTick,
            tick,
            completionDue);
        return Result<Unit>.Success(Unit.Value);
    }

    private void CommitNewCastLocked(CastDraft draft, SkillCastClockReading now)
    {
        CastRecord record = draft.Record;
        _state.Casts.Add(record.CastId, record);
        _state.ByCausality.Add(record.Causality, record.CastId);
        AppendPendingEvents(draft.Events);
        UpdateWatermarkLocked(now.Time);
        _fault = null;
    }

    private void CommitExistingCastLocked(CastDraft draft)
    {
        _state.Casts[draft.Record.CastId] = draft.Record;
        AppendPendingEvents(draft.Events);
    }

    private void AppendPendingEvents(List<ISkillCastEvent> events)
    {
        for (int index = 0; index < events.Count; index++)
        {
            _state.PendingEvents.Add(events[index]);
        }

        events.Clear();
    }

    private void AppendCastRequested(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastRequested(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            record.TargetSnapshot));
    }

    private void AppendCastValidating(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastValidating(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality));
    }

    private void AppendCastWindupStarted(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastWindupStarted(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality));
    }

    private void AppendCastChannelingStarted(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastChannelingStarted(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality));
    }

    private void AppendCastReleased(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastReleased(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            record.TargetSnapshot,
            record.Definition.ReleaseConsequence,
            record.Tokens));
    }

    private void AppendCastRecoveryStarted(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastRecoveryStarted(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality));
    }

    private void AppendCastCompleted(CastDraft draft, long tick)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastCompleted(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality));
    }

    private void AppendCastInterrupted(CastDraft draft, long tick, string reason)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastInterrupted(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            reason));
    }

    private void AppendCastCancelled(CastDraft draft, long tick, string reason)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastCancelled(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            reason));
    }

    private void AppendCastFailed(CastDraft draft, long tick, string reason)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastFailed(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            reason));
    }

    private void AppendTerminalEvent(CastDraft draft, CastState terminalState, long tick, string reason)
    {
        switch (terminalState)
        {
            case CastState.Interrupted:
                AppendCastInterrupted(draft, tick, reason);
                break;
            case CastState.Cancelled:
                AppendCastCancelled(draft, tick, reason);
                break;
            case CastState.Failed:
                AppendCastFailed(draft, tick, reason);
                break;
            default:
                throw new InvalidOperationException(
                    "CoreInvariantViolation: terminal event requested for a non-terminal state.");
        }
    }

    private void AppendCastResourceCommitted(CastDraft draft, long tick, ReservationEntry entry)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastResourceCommitted(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            entry.ResourceKind,
            entry.Amount,
            entry.Token));
    }

    private void AppendCastResourceReleased(
        CastDraft draft,
        long tick,
        ReservationEntry entry,
        string reason)
    {
        CastRecord record = draft.Record;
        draft.Events.Add(new CastResourceReleased(
            record.CastId,
            record.Caster,
            record.Skill,
            record.Instance.State,
            tick,
            record.Instance.CompletionDue,
            TakeEventSequence(record),
            record.PhaseOrdinal,
            record.Causality,
            entry.ResourceKind,
            entry.Amount,
            entry.Token,
            reason));
    }

    private static long TakeEventSequence(CastRecord record)
    {
        if (record.NextEventSequence <= 0 || record.NextEventSequence == long.MaxValue)
        {
            throw new InvalidOperationException(
                "CoreInvariantViolation: skill cast event sequence space is exhausted.");
        }

        long sequence = record.NextEventSequence;
        record.NextEventSequence = sequence + 1;
        return sequence;
    }

    private Result<Unit> ValidateClockForDefinitionLocked(
        SkillCastClockReading now,
        SkillDefinition definition,
        CastRecord? record)
    {
        TimeDomainId domain = definition.Timing.Windup.Domain;
        if (now.Time.Domain != domain)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast clock domain does not match the definition time domain.",
                $"ClockDomain='{now.Time.Domain.Value}'; DefinitionDomain='{domain.Value}'."));
        }

        if (_state.Watermarks.TryGetValue(domain, out long watermark) && now.Time.Units < watermark)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Skill cast time moved backwards for the time domain.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Domain='{domain.Value}'; LastUnits={watermark}; NowUnits={now.Time.Units}.")));
        }

        if (record is not null && now.Tick < record.Instance.StateSinceTick)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Simulation tick moved backwards for skill cast.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(record.CastId)}; StateSinceTick={record.Instance.StateSinceTick}; NowTick={now.Tick}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<SkillCastClockReading> ReadClockLocked()
    {
        Result<SkillCastClockReading> clockResult;
        try
        {
            clockResult = _clock.GetNow();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<SkillCastClockReading>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Skill cast clock threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }

        if (!clockResult.IsSuccess)
        {
            return clockResult;
        }

        SkillCastClockReading reading = clockResult.Value;
        if (reading.Tick < 0)
        {
            return Result<SkillCastClockReading>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast clock tick must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"Tick={reading.Tick}.")));
        }

        Result<Unit> timeValidation = SkillCastValidation.ValidateTimePoint(reading.Time, "clock");
        if (!timeValidation.IsSuccess)
        {
            return Result<SkillCastClockReading>.Failure(timeValidation.Error);
        }

        return Result<SkillCastClockReading>.Success(reading);
    }

    private Result<Unit> ValidateAliveLocked(ObjectRef reference)
    {
        try
        {
            return _ownerValidator.ValidateAlive(reference);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Skill cast owner validator threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<SkillDefinition> SafeDefinitionGet(DefinitionRef reference)
    {
        try
        {
            return _definitions.Get(reference);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Skill definition provider threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<SkillReservationTicket> SafeGetTicket(
        ObjectRef owner,
        SkillResourceKindId resourceKind,
        long requestTick)
    {
        try
        {
            return _reservationContext.GetTicket(owner, resourceKind, requestTick);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<SkillReservationTicket>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Skill cast reservation context threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<ReservationToken> SafeReserve(
        ObjectRef owner,
        SkillResourceKindId resourceKind,
        Fixed64 amount,
        SkillReservationTicket ticket,
        IdempotencyKey key)
    {
        try
        {
            return _reservations.Reserve(
                owner,
                resourceKind.Value,
                amount,
                ticket.ExpectedVersion,
                ticket.ExpiryTick,
                key);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<ReservationToken>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Reservation service Reserve threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> SafeReservationCommit(ReservationToken token, IdempotencyKey key)
    {
        try
        {
            return _reservations.Commit(token, key);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Reservation service Commit threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> SafeReservationRelease(ReservationToken token, IdempotencyKey key)
    {
        try
        {
            return _reservations.Release(token, key);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Reservation service Release threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> SafeTimerSchedule(TimerRecord timer)
    {
        try
        {
            Result<TimerId> result = _timers.Schedule(timer);
            return result.IsSuccess
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(result.Error);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Timer service Schedule threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> SafeTimerCancel(TimerId timerId)
    {
        try
        {
            return _timers.Cancel(timerId);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Timer service Cancel threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> SafeTimerRestore(TimerRecord timer)
    {
        try
        {
            return _timers.Restore(timer);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Timer service Restore threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> CancelTimerSafeLocked(TimerBinding timerBinding)
    {
        return SafeTimerCancel(timerBinding.TimerId);
    }

    private GsrError CancelTimerAfterFailedTransitionLocked(
        TimerBinding timerBinding,
        string operation,
        GsrError transitionError)
    {
        Result<Unit> cancelResult = CancelTimerSafeLocked(timerBinding);
        if (cancelResult.IsSuccess)
        {
            return transitionError;
        }

        RecordFaultLocked(
            true,
            operation,
            ErrorCode.CoreInvariantViolation,
            "Skill cast timer cancellation failed after a failed state transition.",
            string.Create(
                CultureInfo.InvariantCulture,
                $"TransitionError={transitionError.Code}:{transitionError.Message}; " +
                $"CancelError={cancelResult.Error.Code}:{cancelResult.Error.Message}; " +
                $"CancelDetail={cancelResult.Error.Detail}."),
            Array.AsReadOnly(Array.Empty<ReservationToken>()));
        return WorldFaultedError();
    }

    private void UpdateWatermarkLocked(TimePoint time)
    {
        if (!_state.Watermarks.TryGetValue(time.Domain, out long existing) || time.Units > existing)
        {
            _state.Watermarks[time.Domain] = time.Units;
        }
    }

    private void RecordFaultLocked(
        bool worldFaulted,
        string operation,
        ErrorCode code,
        string message,
        string? detail,
        IReadOnlyList<ReservationToken> unresolvedReservations)
    {
        _fault = new SkillCastFaultDiagnostic(
            worldFaulted,
            operation,
            worldFaulted ? ErrorCode.CoreInvariantViolation : code,
            message,
            detail,
            unresolvedReservations);
    }

    private bool IsWorldFaultedLocked()
    {
        return _fault is { WorldFaulted: true };
    }

    private static GsrError WorldFaultedError()
    {
        return new GsrError(
            ErrorCode.CoreInvariantViolation,
            "Skill cast state machine is world-faulted.",
            "Restore a valid snapshot before further skill cast mutations.");
    }

    private bool IsEmptyStateLocked()
    {
        return _state.Casts.Count == 0 &&
            _state.ByCausality.Count == 0 &&
            _state.PendingEvents.Count == 0 &&
            _state.Watermarks.Count == 0;
    }

    private static bool IsOwnerLostError(ErrorCode code)
    {
        return code is ErrorCode.NotFound or ErrorCode.StaleHandle or ErrorCode.ObjectRetiring;
    }

    private CastRecord CreateRecord(PreparedRequest prepared, List<ReservationEntry> reservations)
    {
        ReservationToken[] tokens = new ReservationToken[reservations.Count];
        for (int index = 0; index < reservations.Count; index++)
        {
            tokens[index] = reservations[index].Token;
        }

        return new CastRecord
        {
            CastId = prepared.CastId,
            Caster = prepared.Caster,
            Skill = prepared.Skill,
            TargetSnapshot = prepared.TargetSnapshot,
            Definition = prepared.Definition,
            Causality = prepared.Causality,
            Tokens = Array.AsReadOnly(tokens),
            Reservations = reservations,
        };
    }

    private static CastInstance BuildInstance(
        CastRecord record,
        CastState state,
        long startedTick,
        long stateSinceTick,
        TimePoint? completionDue)
    {
        SkillCastStatePayload payload = new(
            record.CastId,
            state,
            record.PhaseOrdinal,
            record.ResourcesCommitted,
            record.ResourcesReleased,
            record.Reservations.Count);
        return new CastInstance(
            record.CastId,
            record.Caster,
            record.Skill,
            record.TargetSnapshot,
            state,
            startedTick,
            stateSinceTick,
            completionDue,
            record.Tokens,
            record.Definition.StateSchemaVersion,
            SkillCastStatePayloadCodec.Encode(payload));
    }

    private static CastInstance CopyInstance(CastInstance instance)
    {
        return new CastInstance(
            instance.CastId,
            instance.Caster,
            instance.Skill,
            instance.TargetSnapshot,
            instance.State,
            instance.StartedTick,
            instance.StateSinceTick,
            instance.CompletionDue,
            instance.ResourceReservations,
            instance.StateSchemaVersion,
            instance.StatePayload);
    }

    private static TimerRecord CopyTimerRecord(TimerRecord timer)
    {
        return timer with { Payload = SkillCastValidation.CopyPayload(timer.Payload) };
    }

    private static IReadOnlyList<ReservationToken> ReservationTokens(List<ReservationEntry> entries)
    {
        if (entries.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<ReservationToken>());
        }

        ReservationToken[] tokens = new ReservationToken[entries.Count];
        for (int index = 0; index < entries.Count; index++)
        {
            tokens[index] = entries[index].Token;
        }

        return Array.AsReadOnly(tokens);
    }

    private static IReadOnlyList<ReservationToken> ReservationTokensFrom(
        List<ReservationEntry> entries,
        int startIndex)
    {
        if (startIndex >= entries.Count)
        {
            return Array.AsReadOnly(Array.Empty<ReservationToken>());
        }

        ReservationToken[] tokens = new ReservationToken[entries.Count - startIndex];
        for (int index = startIndex; index < entries.Count; index++)
        {
            tokens[index - startIndex] = entries[index].Token;
        }

        return Array.AsReadOnly(tokens);
    }

    private static string FormatCastId(StableId castId)
    {
        return string.Create(CultureInfo.InvariantCulture, $"CastId={castId.High:x16}:{castId.Low:x16}.");
    }

    private static string FormatTimerId(TimerId timerId)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"TimerId={timerId.Value.High:x16}:{timerId.Value.Low:x16}");
    }

    private static string FormatStableId(StableId id)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{id.High:x16}:{id.Low:x16}");
    }

    private static ReleaseAttemptOutcome ReleaseFailure(
        GsrError error,
        bool mutated,
        bool reservationsHandled)
    {
        return new ReleaseAttemptOutcome(false, mutated, reservationsHandled, error);
    }

    private Result<Dictionary<DefinitionRef, SkillDefinition>> RestoreDefinitionsLocked(
        IReadOnlyList<SkillDefinition> snapshotDefinitions)
    {
        Dictionary<DefinitionRef, SkillDefinition> definitions = new();
        for (int index = 0; index < snapshotDefinitions.Count; index++)
        {
            SkillDefinition? raw = snapshotDefinitions[index];
            if (raw is null)
            {
                return Result<Dictionary<DefinitionRef, SkillDefinition>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a null definition.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            Result<SkillDefinition> canonicalResult = SkillDefinitionValidation.Canonicalize(raw);
            if (!canonicalResult.IsSuccess)
            {
                return Result<Dictionary<DefinitionRef, SkillDefinition>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains an invalid definition.",
                    $"{canonicalResult.Error.Message}; {canonicalResult.Error.Detail}"));
            }

            SkillDefinition canonical = canonicalResult.Value;
            if (!definitions.TryAdd(canonical.Definition, canonical))
            {
                return Result<Dictionary<DefinitionRef, SkillDefinition>>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill cast snapshot contains a duplicate definition reference.",
                    SkillCastValidation.FormatDefinitionRef(canonical.Definition)));
            }

            Result<SkillDefinition> providerResult = SafeDefinitionGet(canonical.Definition);
            if (!providerResult.IsSuccess)
            {
                return Result<Dictionary<DefinitionRef, SkillDefinition>>.Failure(providerResult.Error);
            }

            Result<SkillDefinition> providerCanonicalResult =
                SkillDefinitionValidation.Canonicalize(providerResult.Value);
            if (!providerCanonicalResult.IsSuccess ||
                !providerCanonicalResult.Value.Equals(canonical))
            {
                return Result<Dictionary<DefinitionRef, SkillDefinition>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill cast snapshot definition does not match the registered definition.",
                    SkillCastValidation.FormatDefinitionRef(canonical.Definition)));
            }
        }

        return Result<Dictionary<DefinitionRef, SkillDefinition>>.Success(definitions);
    }

    private Result<Dictionary<TimerId, SkillCastTimerSnapshot>> ValidateSnapshotTimersLocked(
        IReadOnlyList<SkillCastTimerSnapshot> snapshotTimers)
    {
        Dictionary<TimerId, SkillCastTimerSnapshot> timers = new();
        for (int index = 0; index < snapshotTimers.Count; index++)
        {
            SkillCastTimerSnapshot? timerSnapshot = snapshotTimers[index];
            if (timerSnapshot is null)
            {
                return Result<Dictionary<TimerId, SkillCastTimerSnapshot>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a null timer.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (timerSnapshot.TimerId.Value.IsEmpty)
            {
                return Result<Dictionary<TimerId, SkillCastTimerSnapshot>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains an empty timer identifier.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!timers.TryAdd(timerSnapshot.TimerId, timerSnapshot))
            {
                return Result<Dictionary<TimerId, SkillCastTimerSnapshot>>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill cast snapshot contains a duplicate timer identifier.",
                    FormatTimerId(timerSnapshot.TimerId)));
            }

            if (timerSnapshot.CastId.IsEmpty ||
                !SkillCastTransitionRules.IsTimedState(timerSnapshot.ExpectedState) ||
                timerSnapshot.TimerSequence <= 0 ||
                !SkillCastValidation.ValidateTimePoint(timerSnapshot.Due, "timer due").IsSuccess ||
                timerSnapshot.Record is null)
            {
                return Result<Dictionary<TimerId, SkillCastTimerSnapshot>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot timer binding is malformed.",
                    FormatTimerId(timerSnapshot.TimerId)));
            }

            Result<Unit> recordValidation = ValidateSnapshotTimerRecord(timerSnapshot);
            if (!recordValidation.IsSuccess)
            {
                return Result<Dictionary<TimerId, SkillCastTimerSnapshot>>.Failure(recordValidation.Error);
            }
        }

        return Result<Dictionary<TimerId, SkillCastTimerSnapshot>>.Success(timers);
    }

    private static Result<Unit> ValidateSnapshotTimerRecord(SkillCastTimerSnapshot timerSnapshot)
    {
        TimerRecord record = timerSnapshot.Record;
        if (record.Id != timerSnapshot.TimerId ||
            record.TimerKind != SkillCastSchemas.TimerKind ||
            record.Domain != timerSnapshot.Due.Domain ||
            record.DueUnits != timerSnapshot.Due.Units ||
            record.Owner is not { } owner ||
            !SkillCastValidation.IsValidObjectRef(owner) ||
            record.PeriodUnits.HasValue ||
            record.RepeatPolicy != TimerRepeatPolicy.OneShot ||
            record.Schema != SkillCastSchemas.TimerPayloadSchema ||
            record.SchemaVersion != SkillCastSchemas.TimerPayloadSchemaVersion ||
            record.PauseWithOwner ||
            record.Sequence != 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot timer record is inconsistent with its binding.",
                FormatTimerId(timerSnapshot.TimerId)));
        }

        Result<SkillCastTimerPayload> payloadResult =
            SkillCastTimerPayloadCodec.Decode(record.Payload, record.SchemaVersion);
        if (!payloadResult.IsSuccess)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot timer payload is corrupt.",
                $"{payloadResult.Error.Message}; {payloadResult.Error.Detail}"));
        }

        SkillCastTimerPayload payload = payloadResult.Value;
        if (payload.CastId != timerSnapshot.CastId ||
            payload.TimerSequence != timerSnapshot.TimerSequence ||
            payload.ExpectedState != timerSnapshot.ExpectedState)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot timer payload does not match its binding.",
                FormatTimerId(timerSnapshot.TimerId)));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<RestoredCasts> ValidateSnapshotCastsLocked(
        IReadOnlyList<SkillCastSnapshotEntry> entries,
        Dictionary<DefinitionRef, SkillDefinition> definitions,
        Dictionary<TimerId, SkillCastTimerSnapshot> timersById)
    {
        Dictionary<StableId, CastRecord> casts = new();
        HashSet<TimerId> referencedTimers = new();
        for (int index = 0; index < entries.Count; index++)
        {
            SkillCastSnapshotEntry? entry = entries[index];
            if (entry is null)
            {
                return Result<RestoredCasts>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a null cast entry.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (entry.Instance is { } candidateInstance &&
                !candidateInstance.CastId.IsEmpty &&
                casts.ContainsKey(candidateInstance.CastId))
            {
                return Result<RestoredCasts>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill cast snapshot contains a duplicate cast identifier.",
                    FormatCastId(candidateInstance.CastId)));
            }

            Result<CastRecord> recordResult = ValidateSnapshotCastEntry(entry, definitions, timersById, referencedTimers);
            if (!recordResult.IsSuccess)
            {
                return Result<RestoredCasts>.Failure(recordResult.Error);
            }

            CastRecord record = recordResult.Value;
            if (!casts.TryAdd(record.CastId, record))
            {
                return Result<RestoredCasts>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill cast snapshot contains a duplicate cast identifier.",
                    FormatCastId(record.CastId)));
            }
        }

        if (referencedTimers.Count != timersById.Count)
        {
            return Result<RestoredCasts>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot contains an unreferenced timer binding."));
        }

        return Result<RestoredCasts>.Success(new RestoredCasts(casts));
    }

    private static Result<CastRecord> ValidateSnapshotCastEntry(
        SkillCastSnapshotEntry entry,
        Dictionary<DefinitionRef, SkillDefinition> definitions,
        Dictionary<TimerId, SkillCastTimerSnapshot> timersById,
        HashSet<TimerId> referencedTimers)
    {
        CastInstance? instance = entry.Instance;
        if (instance is null)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot entry has a null cast instance."));
        }

        if (instance.CastId.IsEmpty ||
            !SkillCastValidation.IsValidObjectRef(instance.Caster) ||
            !SkillCastValidation.ValidateDefinitionRef(instance.Skill, "cast snapshot skill").IsSuccess ||
            !SkillCastTransitionRules.IsDefined(instance.State) ||
            instance.StartedTick < 0 ||
            instance.StateSinceTick < instance.StartedTick ||
            entry.Causality.Value.IsEmpty ||
            entry.PhaseOrdinal <= 0 ||
            entry.NextEventSequence <= 0 ||
            entry.TimerSequence < 0 ||
            entry.Reservations is null)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot entry contains invalid basic fields.",
                FormatCastId(instance.CastId)));
        }

        if (instance.State is CastState.Requested or CastState.Validating or CastState.Released)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot entry contains a transient state that cannot be persisted.",
                $"CastId={FormatStableId(instance.CastId)}; State={instance.State}."));
        }

        if (!definitions.TryGetValue(instance.Skill, out SkillDefinition? definition))
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot entry references a definition missing from the snapshot.",
                $"{FormatCastId(instance.CastId)}; Definition={SkillCastValidation.FormatDefinitionRef(instance.Skill)}."));
        }

        if (instance.StateSchemaVersion != definition.StateSchemaVersion ||
            instance.StateSchemaVersion != SkillCastSchemas.StateSchemaVersion)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot entry state schema version does not match its definition.",
                FormatCastId(instance.CastId)));
        }

        Result<Unit> targetValidation = ValidateRestoredTargets(instance.Caster, definition, instance.TargetSnapshot);
        if (!targetValidation.IsSuccess)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot target snapshot is invalid.",
                $"{targetValidation.Error.Message}; {targetValidation.Error.Detail}"));
        }

        Result<StableId> derivedCastId = SkillCastDerivation.DeriveCastId(
            instance.Caster,
            instance.Skill,
            instance.TargetSnapshot,
            entry.Causality);
        if (!derivedCastId.IsSuccess || derivedCastId.Value != instance.CastId)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot cast identifier does not match its request fingerprint.",
                FormatCastId(instance.CastId)));
        }

        Result<SkillCastStatePayload> payloadResult =
            SkillCastStatePayloadCodec.Decode(instance.StatePayload, instance.StateSchemaVersion);
        if (!payloadResult.IsSuccess)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot cast state payload is corrupt.",
                $"{payloadResult.Error.Message}; {payloadResult.Error.Detail}"));
        }

        SkillCastStatePayload payload = payloadResult.Value;
        if (payload.CastId != instance.CastId ||
            payload.State != instance.State ||
            payload.PhaseOrdinal != entry.PhaseOrdinal ||
            payload.ResourcesCommitted != entry.ResourcesCommitted ||
            payload.ResourcesReleased != entry.ResourcesReleased ||
            payload.ReservationCount != entry.Reservations.Count ||
            payload.ReservationCount != instance.ResourceReservations.Count)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot state payload is inconsistent with the cast entry.",
                FormatCastId(instance.CastId)));
        }

        if (entry.Reservations.Count != definition.ResourceCosts.Count)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot reservation count does not match the definition cost count.",
                FormatCastId(instance.CastId)));
        }

        List<ReservationEntry> reservationEntries = new(entry.Reservations.Count);
        HashSet<ReservationToken> seenTokens = new();
        for (int index = 0; index < entry.Reservations.Count; index++)
        {
            SkillCastReservationSnapshot? reservation = entry.Reservations[index];
            if (reservation is null)
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot reservation entry is null.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            SkillResourceCost cost = definition.ResourceCosts[index];
            if (reservation.ResourceKind != cost.ResourceKind ||
                reservation.Amount != cost.Amount ||
                reservation.Token.Value.IsEmpty ||
                reservation.Token != instance.ResourceReservations[index] ||
                reservation.State is not (SkillReservationState.Reserved
                    or SkillReservationState.Committed
                    or SkillReservationState.Released) ||
                !seenTokens.Add(reservation.Token))
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot reservation entry is inconsistent with its definition or tokens.",
                    string.Create(CultureInfo.InvariantCulture, $"CastId={FormatStableId(instance.CastId)}; Index={index}.")));
            }

            Result<IdempotencyKey> reserveKey = SkillCastDerivation.DeriveReservationKey(
                instance.CastId,
                reservation.ResourceKind,
                reservation.Amount,
                SkillCastDerivation.ReserveOperation);
            Result<IdempotencyKey> commitKey = SkillCastDerivation.DeriveReservationKey(
                instance.CastId,
                reservation.ResourceKind,
                reservation.Amount,
                SkillCastDerivation.CommitOperation);
            Result<IdempotencyKey> releaseKey = SkillCastDerivation.DeriveReservationKey(
                instance.CastId,
                reservation.ResourceKind,
                reservation.Amount,
                SkillCastDerivation.ReleaseOperation);
            if (!reserveKey.IsSuccess ||
                !commitKey.IsSuccess ||
                !releaseKey.IsSuccess ||
                !reserveKey.Value.Equals(reservation.ReserveKey) ||
                !commitKey.Value.Equals(reservation.CommitKey) ||
                !releaseKey.Value.Equals(reservation.ReleaseKey))
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot reservation idempotency keys do not match their deterministic derivation.",
                    string.Create(CultureInfo.InvariantCulture, $"CastId={FormatStableId(instance.CastId)}; Index={index}.")));
            }

            reservationEntries.Add(new ReservationEntry(
                reservation.ResourceKind,
                reservation.Amount,
                reservation.Token,
                reservation.ReserveKey,
                reservation.CommitKey,
                reservation.ReleaseKey,
                reservation.State));
        }

        Result<Unit> reservationConsistency = ValidateRestoredReservationStates(
            instance,
            entry,
            reservationEntries);
        if (!reservationConsistency.IsSuccess)
        {
            return Result<CastRecord>.Failure(reservationConsistency.Error);
        }

        Result<Unit> reasonValidation = ValidateRestoredTerminalReason(instance.State, entry.TerminalReason);
        if (!reasonValidation.IsSuccess)
        {
            return Result<CastRecord>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot terminal reason is invalid.",
                $"{reasonValidation.Error.Message}; {FormatCastId(instance.CastId)}."));
        }

        TimerBinding? activeTimer = null;
        if (SkillCastTransitionRules.IsTimedState(instance.State))
        {
            if (entry.ActiveTimerId is not { } activeTimerId ||
                instance.CompletionDue is not { } completionDue ||
                !timersById.TryGetValue(activeTimerId, out SkillCastTimerSnapshot? timerSnapshot))
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timed skill cast snapshot entry is missing its active timer binding or completion due.",
                    FormatCastId(instance.CastId)));
            }

            if (timerSnapshot.CastId != instance.CastId ||
                timerSnapshot.ExpectedState != instance.State ||
                timerSnapshot.TimerSequence != entry.TimerSequence ||
                timerSnapshot.Due != completionDue ||
                timerSnapshot.Due.Domain != definition.Timing.Windup.Domain ||
                timerSnapshot.Record.Owner is not { } timerOwner ||
                timerOwner != instance.Caster)
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot active timer does not match the cast entry.",
                    FormatCastId(instance.CastId)));
            }

            Result<TimerId> derivedTimerId = SkillCastDerivation.DeriveTimerId(
                instance.CastId,
                (ulong)timerSnapshot.TimerSequence);
            if (!derivedTimerId.IsSuccess || derivedTimerId.Value != timerSnapshot.TimerId)
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot timer identifier does not match its deterministic derivation.",
                    FormatCastId(instance.CastId)));
            }

            if (!referencedTimers.Add(timerSnapshot.TimerId))
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot timer binding is referenced by multiple casts.",
                    FormatTimerId(timerSnapshot.TimerId)));
            }

            activeTimer = new TimerBinding(
                timerSnapshot.TimerId,
                timerSnapshot.TimerSequence,
                timerSnapshot.ExpectedState,
                CopyTimerRecord(timerSnapshot.Record),
                new SkillCastTimerPayload(
                    timerSnapshot.CastId,
                    timerSnapshot.TimerSequence,
                    timerSnapshot.ExpectedState));
        }
        else
        {
            if (entry.ActiveTimerId is not null || instance.CompletionDue is not null)
            {
                return Result<CastRecord>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Non-timed skill cast snapshot entry must not carry an active timer or completion due.",
                    FormatCastId(instance.CastId)));
            }
        }

        ReservationToken[] tokens = new ReservationToken[reservationEntries.Count];
        for (int index = 0; index < reservationEntries.Count; index++)
        {
            tokens[index] = reservationEntries[index].Token;
        }

        CastRecord record = new()
        {
            CastId = instance.CastId,
            Caster = instance.Caster,
            Skill = instance.Skill,
            TargetSnapshot = SkillCastValidation.CopyTargets(instance.TargetSnapshot),
            Definition = definition,
            Causality = entry.Causality,
            Tokens = Array.AsReadOnly(tokens),
            Instance = CopyInstance(instance),
            PhaseOrdinal = entry.PhaseOrdinal,
            NextEventSequence = entry.NextEventSequence,
            TimerSequence = entry.TimerSequence,
            ActiveTimer = activeTimer,
            Reservations = reservationEntries,
            TerminalReason = entry.TerminalReason,
            ResourcesCommitted = entry.ResourcesCommitted,
            ResourcesReleased = entry.ResourcesReleased,
        };
        return Result<CastRecord>.Success(record);
    }

    private static Result<Unit> ValidateRestoredTargets(
        ObjectRef caster,
        SkillDefinition definition,
        IReadOnlyList<ObjectRef> targets)
    {
        if (targets.Count == 0 && !definition.AllowEmptyTargets)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Restored target snapshot is empty but the definition does not allow empty targets."));
        }

        HashSet<ObjectRef> seen = new();
        for (int index = 0; index < targets.Count; index++)
        {
            ObjectRef target = targets[index];
            if (!SkillCastValidation.IsValidObjectRef(target))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Restored target reference is invalid.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (target.World != caster.World)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    "Restored target belongs to a different world than the caster.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!seen.Add(target))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Restored target snapshot contains a duplicate target.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }
        }

        if (definition.TargetSnapshotPolicy == SkillTargetSnapshotPolicy.StableIdSorted)
        {
            for (int index = 1; index < targets.Count; index++)
            {
                if (SkillCastValidation.CompareObjectRefs(targets[index - 1], targets[index]) > 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Restored target snapshot is not sorted according to its definition policy.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateRestoredReservationStates(
        CastInstance instance,
        SkillCastSnapshotEntry entry,
        List<ReservationEntry> reservations)
    {
        switch (instance.State)
        {
            case CastState.Windup:
            case CastState.Channeling:
                return ValidateReservationStateCombination(
                    reservations,
                    requiredState: SkillReservationState.Reserved,
                    expectedCommitted: false,
                    expectedReleased: false,
                    entry,
                    instance);
            case CastState.Recovery:
            case CastState.Completed:
                return ValidateReservationStateCombination(
                    reservations,
                    requiredState: SkillReservationState.Committed,
                    expectedCommitted: true,
                    expectedReleased: false,
                    entry,
                    instance);
            case CastState.Cancelled:
                return ValidateReservationStateCombination(
                    reservations,
                    requiredState: SkillReservationState.Released,
                    expectedCommitted: false,
                    expectedReleased: true,
                    entry,
                    instance);
            case CastState.Interrupted:
            case CastState.Failed:
                bool allReleased = reservations.All(static reservation =>
                    reservation.State == SkillReservationState.Released);
                bool allCommitted = reservations.All(static reservation =>
                    reservation.State == SkillReservationState.Committed);
                if (allReleased && !entry.ResourcesCommitted && entry.ResourcesReleased)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                if (allCommitted && entry.ResourcesCommitted && !entry.ResourcesReleased)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Terminal skill cast snapshot reservation state is inconsistent with its flags.",
                    FormatCastId(instance.CastId)));
            default:
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot has an unexpected restorable state.",
                    FormatCastId(instance.CastId)));
        }
    }

    private static Result<Unit> ValidateReservationStateCombination(
        List<ReservationEntry> reservations,
        SkillReservationState requiredState,
        bool expectedCommitted,
        bool expectedReleased,
        SkillCastSnapshotEntry entry,
        CastInstance instance)
    {
        for (int index = 0; index < reservations.Count; index++)
        {
            if (reservations[index].State != requiredState)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot reservation state does not match the cast state.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CastId={FormatStableId(instance.CastId)}; State={instance.State}; Index={index}.")));
            }
        }

        if (entry.ResourcesCommitted != expectedCommitted ||
            entry.ResourcesReleased != expectedReleased)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot resource flags do not match the cast state.",
                FormatCastId(instance.CastId)));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateRestoredTerminalReason(CastState state, string? reason)
    {
        if (state is CastState.Interrupted or CastState.Cancelled or CastState.Failed)
        {
            return SkillCastValidation.ValidateReason(reason);
        }

        if (reason is not null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Non-failure cast snapshot state must not carry a terminal reason."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateSnapshotIdempotencyLocked(
        IReadOnlyList<SkillCastIdempotencyRecord> idempotencyRecords,
        Dictionary<StableId, CastRecord> casts)
    {
        HashSet<StableId> seenCastIds = new();
        HashSet<CausalityId> seenCausalities = new();
        for (int index = 0; index < idempotencyRecords.Count; index++)
        {
            SkillCastIdempotencyRecord? record = idempotencyRecords[index];
            if (record is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a null idempotency record.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (record.CastId.IsEmpty ||
                record.Causality.Value.IsEmpty ||
                ReferenceEquals(record.TargetSnapshot, null) ||
                !SkillCastValidation.IsValidObjectRef(record.Caster) ||
                !SkillCastValidation.ValidateDefinitionRef(record.Skill, "idempotency skill").IsSuccess ||
                !seenCastIds.Add(record.CastId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot idempotency record is malformed or duplicated.",
                    FormatCastId(record.CastId)));
            }

            if (!seenCausalities.Add(record.Causality))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill cast snapshot contains a duplicate causality idempotency binding.",
                    FormatStableId(record.Causality.Value)));
            }

            if (!casts.TryGetValue(record.CastId, out CastRecord? cast))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot idempotency record references a missing cast.",
                    FormatCastId(record.CastId)));
            }

            if (record.Caster != cast.Caster ||
                record.Skill != cast.Skill ||
                record.Causality != cast.Causality ||
                !SkillCastValidation.TargetsEqual(record.TargetSnapshot, cast.TargetSnapshot))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot idempotency fingerprint does not match its cast.",
                    FormatCastId(record.CastId)));
            }

            Result<StableId> derivedCastId = SkillCastDerivation.DeriveCastId(
                record.Caster,
                record.Skill,
                record.TargetSnapshot,
                record.Causality);
            if (!derivedCastId.IsSuccess || derivedCastId.Value != record.CastId)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot idempotency fingerprint does not derive its cast identifier.",
                    FormatCastId(record.CastId)));
            }
        }

        if (seenCastIds.Count != casts.Count)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot does not contain exactly one idempotency record per cast."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateSnapshotWatermarksLocked(
        IReadOnlyList<SkillCastTimeWatermark> snapshotWatermarks,
        out Dictionary<TimeDomainId, long>? watermarks)
    {
        Dictionary<TimeDomainId, long> parsed = new();
        for (int index = 0; index < snapshotWatermarks.Count; index++)
        {
            SkillCastTimeWatermark? watermark = snapshotWatermarks[index];
            if (watermark is null ||
                !SkillCastValidation.IsValidDomainId(watermark.Domain) ||
                watermark.Units < 0)
            {
                watermarks = null;
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a malformed time watermark.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!parsed.TryAdd(watermark.Domain, watermark.Units))
            {
                watermarks = null;
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill cast snapshot contains a duplicate time watermark domain.",
                    string.Create(CultureInfo.InvariantCulture, $"Domain='{watermark.Domain.Value}'.")));
            }
        }

        watermarks = parsed;
        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateSnapshotPendingEventsLocked(
        IReadOnlyList<ISkillCastEvent> pendingEvents,
        Dictionary<StableId, CastRecord> casts)
    {
        Dictionary<StableId, long> lastSequenceByCast = new();
        for (int index = 0; index < pendingEvents.Count; index++)
        {
            ISkillCastEvent? pendingEvent = pendingEvents[index];
            if (pendingEvent is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot contains a null pending event.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!casts.TryGetValue(pendingEvent.CastId, out CastRecord? cast))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot pending event references a missing cast.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Index={index}; CastId={FormatStableId(pendingEvent.CastId)}.")));
            }

            long previousSequence = lastSequenceByCast.TryGetValue(cast.CastId, out long last)
                ? last
                : 0;
            Result<Unit> eventValidation = ValidatePendingEvent(
                pendingEvent,
                cast,
                previousSequence,
                out long newSequence);
            if (!eventValidation.IsSuccess)
            {
                return eventValidation;
            }

            lastSequenceByCast[cast.CastId] = newSequence;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidatePendingEvent(
        ISkillCastEvent pendingEvent,
        CastRecord cast,
        long previousSequence,
        out long newSequence)
    {
        newSequence = previousSequence;
        if (!SkillCastTransitionRules.IsDefined(pendingEvent.State) ||
            pendingEvent.Tick < 0 ||
            pendingEvent.EventSequence <= previousSequence ||
            pendingEvent.EventSequence >= cast.NextEventSequence ||
            pendingEvent.PhaseOrdinal <= 0 ||
            pendingEvent.Causality != cast.Causality ||
            pendingEvent.Caster != cast.Caster ||
            pendingEvent.Skill != cast.Skill)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot pending event has inconsistent base fields.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CastId={FormatStableId(cast.CastId)}; Sequence={pendingEvent.EventSequence}.")));
        }

        CastState expectedState;
        bool expectedCompletionDue = false;
        switch (pendingEvent)
        {
            case CastRequested requested:
                expectedState = CastState.Requested;
                if (!SkillCastValidation.TargetsEqual(requested.TargetSnapshot, cast.TargetSnapshot))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastRequested event target snapshot does not match its cast."));
                }

                break;
            case CastValidating:
                expectedState = CastState.Validating;
                break;
            case CastWindupStarted:
                expectedState = CastState.Windup;
                expectedCompletionDue = true;
                break;
            case CastChannelingStarted:
                expectedState = CastState.Channeling;
                expectedCompletionDue = true;
                break;
            case CastReleased released:
                expectedState = CastState.Released;
                if (!SkillCastValidation.TargetsEqual(released.TargetSnapshot, cast.TargetSnapshot) ||
                    released.ReleaseConsequence is null ||
                    !released.ReleaseConsequence.Equals(cast.Definition.ReleaseConsequence) ||
                    !SkillCastValidation.TokensEqual(released.CommittedReservations, cast.Tokens))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastReleased event payload does not match its cast."));
                }

                break;
            case CastRecoveryStarted:
                expectedState = CastState.Recovery;
                expectedCompletionDue = true;
                break;
            case CastCompleted:
                expectedState = CastState.Completed;
                break;
            case CastInterrupted interrupted:
                expectedState = CastState.Interrupted;
                if (!SkillCastValidation.ValidateReason(interrupted.Reason).IsSuccess)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastInterrupted event has an invalid reason."));
                }

                break;
            case CastCancelled cancelled:
                expectedState = CastState.Cancelled;
                if (!SkillCastValidation.ValidateReason(cancelled.Reason).IsSuccess)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastCancelled event has an invalid reason."));
                }

                break;
            case CastFailed failed:
                expectedState = CastState.Failed;
                if (!SkillCastValidation.ValidateReason(failed.Reason).IsSuccess)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastFailed event has an invalid reason."));
                }

                break;
            case CastResourceCommitted committedResource:
                expectedState = CastState.Released;
                if (!ValidateResourceEvent(committedResource, cast))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastResourceCommitted event does not match a cast reservation."));
                }

                break;
            case CastResourceReleased releasedResource:
                expectedState = CastState.Interrupted;
                if (releasedResource.State is not (CastState.Interrupted or CastState.Cancelled or CastState.Failed) ||
                    !SkillCastValidation.ValidateReason(releasedResource.Reason).IsSuccess ||
                    !ValidateResourceEvent(releasedResource, cast))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Skill cast snapshot pending CastResourceReleased event is invalid."));
                }

                break;
            default:
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot pending event type is not recognized.",
                    $"Type='{pendingEvent.GetType().Name}'."));
        }

        if (pendingEvent.State != expectedState &&
            !(pendingEvent is CastResourceReleased resourceReleased &&
              resourceReleased.State is CastState.Interrupted or CastState.Cancelled or CastState.Failed))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot pending event state does not match its event type.",
                $"Type='{pendingEvent.GetType().Name}'; State={pendingEvent.State}; Expected={expectedState}."));
        }

        if (pendingEvent.CompletionDue.HasValue != expectedCompletionDue)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast snapshot pending event completion due does not match its event type."));
        }

        if (pendingEvent.CompletionDue is { } completionDue)
        {
            Result<Unit> dueValidation = SkillCastValidation.ValidateTimePoint(completionDue, "event completion due");
            if (!dueValidation.IsSuccess ||
                completionDue.Domain != cast.Definition.Timing.Windup.Domain)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast snapshot pending event completion due is invalid."));
            }
        }

        newSequence = pendingEvent.EventSequence;
        return Result<Unit>.Success(Unit.Value);
    }

    private static bool ValidateResourceEvent(SkillCastEvent pendingEvent, CastRecord cast)
    {
        SkillResourceKindId resourceKind;
        Fixed64 amount;
        ReservationToken token;
        switch (pendingEvent)
        {
            case CastResourceCommitted committed:
                resourceKind = committed.ResourceKind;
                amount = committed.Amount;
                token = committed.Token;
                break;
            case CastResourceReleased released:
                resourceKind = released.ResourceKind;
                amount = released.Amount;
                token = released.Token;
                break;
            default:
                return false;
        }

        for (int index = 0; index < cast.Reservations.Count; index++)
        {
            ReservationEntry entry = cast.Reservations[index];
            if (entry.Token == token)
            {
                return entry.ResourceKind == resourceKind && entry.Amount == amount;
            }
        }

        return false;
    }

    private sealed record PreparedRequest(
        StableId CastId,
        ObjectRef Caster,
        DefinitionRef Skill,
        IReadOnlyList<ObjectRef> TargetSnapshot,
        CausalityId Causality,
        SkillDefinition Definition);

    private sealed record RestoredCasts(Dictionary<StableId, CastRecord> Casts);

    private sealed record ReleaseAttemptOutcome(
        bool Succeeded,
        bool DraftMutated,
        bool ReservationsHandled,
        GsrError Error);

    private readonly record struct ReleaseLoopResult(
        bool Succeeded,
        int FailedIndex,
        GsrError Error);

    private sealed record TimerBinding(
        TimerId TimerId,
        long TimerSequence,
        CastState ExpectedState,
        TimerRecord Record,
        SkillCastTimerPayload Payload);

    private sealed class ReservationEntry
    {
        public ReservationEntry(
            SkillResourceKindId resourceKind,
            Fixed64 amount,
            ReservationToken token,
            IdempotencyKey reserveKey,
            IdempotencyKey commitKey,
            IdempotencyKey releaseKey,
            SkillReservationState state)
        {
            ResourceKind = resourceKind;
            Amount = amount;
            Token = token;
            ReserveKey = reserveKey;
            CommitKey = commitKey;
            ReleaseKey = releaseKey;
            State = state;
        }

        public SkillResourceKindId ResourceKind { get; }

        public Fixed64 Amount { get; }

        public ReservationToken Token { get; }

        public IdempotencyKey ReserveKey { get; }

        public IdempotencyKey CommitKey { get; }

        public IdempotencyKey ReleaseKey { get; }

        public SkillReservationState State { get; set; }

        public ReservationEntry Clone()
        {
            return new ReservationEntry(
                ResourceKind,
                Amount,
                Token,
                ReserveKey,
                CommitKey,
                ReleaseKey,
                State);
        }
    }

    private sealed class CastRecord
    {
        public StableId CastId { get; init; }

        public ObjectRef Caster { get; init; }

        public DefinitionRef Skill { get; init; }

        public IReadOnlyList<ObjectRef> TargetSnapshot { get; init; } = Array.Empty<ObjectRef>();

        public SkillDefinition Definition { get; init; } = null!;

        public CausalityId Causality { get; init; }

        public IReadOnlyList<ReservationToken> Tokens { get; init; } =
            Array.AsReadOnly(Array.Empty<ReservationToken>());

        public CastInstance Instance { get; set; } = null!;

        public long PhaseOrdinal { get; set; }

        public long NextEventSequence { get; set; } = 1;

        public long TimerSequence { get; set; }

        public TimerBinding? ActiveTimer { get; set; }

        public List<ReservationEntry> Reservations { get; init; } = new();

        public string? TerminalReason { get; set; }

        public bool ResourcesCommitted { get; set; }

        public bool ResourcesReleased { get; set; }

        public CastRecord Clone()
        {
            List<ReservationEntry> reservations = new(Reservations.Count);
            for (int index = 0; index < Reservations.Count; index++)
            {
                reservations.Add(Reservations[index].Clone());
            }

            return new CastRecord
            {
                CastId = CastId,
                Caster = Caster,
                Skill = Skill,
                TargetSnapshot = TargetSnapshot,
                Definition = Definition,
                Causality = Causality,
                Tokens = Tokens,
                Instance = Instance,
                PhaseOrdinal = PhaseOrdinal,
                NextEventSequence = NextEventSequence,
                TimerSequence = TimerSequence,
                ActiveTimer = ActiveTimer,
                Reservations = reservations,
                TerminalReason = TerminalReason,
                ResourcesCommitted = ResourcesCommitted,
                ResourcesReleased = ResourcesReleased,
            };
        }
    }

    private sealed class CastDraft
    {
        public CastDraft(CastRecord record)
        {
            Record = record;
        }

        public CastRecord Record { get; }

        public List<ISkillCastEvent> Events { get; } = new();
    }

    private sealed class ServiceState
    {
        public Dictionary<StableId, CastRecord> Casts { get; init; } = new();

        public Dictionary<CausalityId, StableId> ByCausality { get; init; } = new();

        public List<ISkillCastEvent> PendingEvents { get; init; } = new();

        public Dictionary<TimeDomainId, long> Watermarks { get; init; } = new();

        public static ServiceState CreateEmpty() => new();
    }
}

/// <summary>
/// Thin typed snapshot capture/restore bridge exposing skill cast machine state without referencing
/// Persistence.Abstractions. A Persistence composition adapter can encode the returned
/// <see cref="SkillCastSnapshot"/> into a schema-versioned chunk and delegate restore here.
/// </summary>
public sealed class SkillCastSnapshotParticipant
{
    public const string ParticipantIdValue = "gsr.skills.cast";
    public const int CaptureOrderValue = 410;

    private readonly SkillCastStateMachine _stateMachine;

    public SkillCastSnapshotParticipant(SkillCastStateMachine stateMachine)
    {
        ArgumentNullException.ThrowIfNull(stateMachine);
        _stateMachine = stateMachine;
    }

    public string ParticipantId => ParticipantIdValue;

    public int CaptureOrder => CaptureOrderValue;

    public SkillCastSnapshot Capture() => _stateMachine.ExportSnapshot();

    public Result<Unit> Restore(SkillCastSnapshot? snapshot) => _stateMachine.RestoreSnapshot(snapshot);
}
