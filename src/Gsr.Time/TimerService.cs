using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Time.Contracts;

namespace Gsr.Time.Runtime;

/// <summary>
/// Deterministic logical timer service implementing <see cref="ITimerService"/>. It stores only persistent
/// <see cref="TimerRecord"/> values, never delegates, tasks, or wall-clock times.
/// <para>
/// Ordering is <c>(DueUnits, Sequence, TimerId)</c> inside each time domain and delivery never crosses domains.
/// Due units are compared only against the caller-supplied units for the same domain; callers drive
/// <c>nowUnits</c> from the authoritative <see cref="ITimeService"/> domain elapsed units during TimerDelivery.
/// </para>
/// <para>
/// Repeat semantics for a FixedRate timer with stored due <c>d</c>, period <c>P</c>, and due delivery at
/// <c>now &gt;= d</c>:
/// CatchUp emits each occurrence <c>d + kP &lt;= now</c> (bounded by maxCount) and reschedules the next one;
/// Coalesce emits one record with due <c>d</c> and reschedules to the first cadence strictly after <c>now</c>;
/// Skip emits nothing when <c>now &gt; d</c> and reschedules to the first cadence strictly after <c>now</c>, while
/// <c>now == d</c> fires normally. FixedDelay always emits once at <c>d</c> and schedules the next due at
/// <c>now + P</c> (catch-up policy is not applied because delay restarts at delivery time). OneShot fires once and
/// is removed. A next due beyond <see cref="long.MaxValue"/> terminates repetition because no representable
/// occurrence remains.
/// </para>
/// <para>
/// Pause handling is explicit: <see cref="SetDomainPaused"/> suppresses delivery for a domain and
/// <see cref="SetOwnerPaused"/> suppresses timers whose <see cref="TimerRecord.PauseWithOwner"/> is true. Callers
/// coordinate these entry points with <see cref="ITimeService.SetPaused"/> and object lifecycle transitions.
/// </para>
/// </summary>
public sealed class TimerService : ITimerService
{
    private readonly object _sync = new();
    private readonly TimerQueue _queue = new();
    private readonly Dictionary<TimerKindId, TimerKindDescriptor> _kinds = new();
    private readonly HashSet<TimerId> _seenIds = new();
    private readonly HashSet<ObjectRef> _pausedOwners = new();
    private readonly HashSet<TimeDomainId> _pausedDomains = new();

    /// <summary>Registers a timer kind and its owner-missing policy. Duplicate kinds are rejected.</summary>
    public Result<Unit> RegisterTimerKind(TimerKindDescriptor descriptor)
    {
        if (descriptor is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer kind descriptor is null."));
        }

        if (!descriptor.Kind.IsValid)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer kind identifier is empty."));
        }

        if (!IsDefinedOwnerMissingPolicy(descriptor.OwnerMissingPolicy))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Timer kind owner missing policy is not defined.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TimerKindId={descriptor.Kind.Value}; OwnerMissingPolicy={(byte)descriptor.OwnerMissingPolicy}.")));
        }

        lock (_sync)
        {
            if (_kinds.ContainsKey(descriptor.Kind))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Timer kind is already registered.",
                    string.Create(CultureInfo.InvariantCulture, $"TimerKindId={descriptor.Kind.Value}.")));
            }

            _kinds.Add(descriptor.Kind, descriptor);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Schedules a new timer. The accepted payload bytes are copied so later caller mutation cannot alter stored
    /// state. Timer identifiers are never reused, including after cancellation or expiry.
    /// </summary>
    public Result<TimerId> Schedule(TimerRecord timer)
    {
        if (!TryValidateTimer(timer, restoring: false, out GsrError error))
        {
            return Result<TimerId>.Failure(error);
        }

        TimerRecord stored = CopyRecord(timer);
        lock (_sync)
        {
            if (!_kinds.ContainsKey(stored.TimerKind))
            {
                return Result<TimerId>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Timer kind is not registered.",
                    string.Create(CultureInfo.InvariantCulture, $"TimerKindId={stored.TimerKind.Value}.")));
            }

            if (_seenIds.Contains(stored.Id))
            {
                return Result<TimerId>.Failure(DuplicateTimerId(stored.Id));
            }

            if (!_queue.TryAdd(stored))
            {
                return Result<TimerId>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Timer queue rejected an identity that was not previously registered as seen."));
            }

            _seenIds.Add(stored.Id);
            return Result<TimerId>.Success(stored.Id);
        }
    }

    /// <summary>Idempotently cancels a timer. Empty identifiers fail validation; unknown or already cancelled
    /// identifiers succeed without side effects, and cancelled identifiers remain tombstones.</summary>
    public Result<Unit> Cancel(TimerId timerId)
    {
        if (timerId.Value.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer identifier is empty."));
        }

        lock (_sync)
        {
            _queue.TryRemove(timerId, out _);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Pops at most <paramref name="maxCount"/> due timers for <paramref name="domain"/> whose due units are at or
    /// before <paramref name="nowUnits"/>, ordered by <c>(DueUnits, Sequence, TimerId)</c>. Records are returned as
    /// isolated copies with <see cref="TimerRecord.DueUnits"/> set to the fired occurrence. Non-positive counts and
    /// invalid domains return an empty list without mutating state.
    /// </summary>
    public IReadOnlyList<TimerRecord> PopDue(TimeDomainId domain, long nowUnits, int maxCount)
    {
        if (maxCount <= 0 || string.IsNullOrWhiteSpace(domain.Value))
        {
            return Array.Empty<TimerRecord>();
        }

        lock (_sync)
        {
            if (_pausedDomains.Contains(domain))
            {
                return Array.Empty<TimerRecord>();
            }

            List<TimerRecord> result = new();
            while (result.Count < maxCount)
            {
                if (!_queue.TryTakeNextDue(domain, nowUnits, _pausedOwners, out TimerRecord? timer) ||
                    timer is null)
                {
                    break;
                }

                ProcessPopped(timer, nowUnits, result);
            }

            return result.Count == 0
                ? Array.Empty<TimerRecord>()
                : Array.AsReadOnly(result.ToArray());
        }
    }

    /// <summary>
    /// Restores a previously persisted timer record exactly as captured, preserving its stored due units and
    /// sequence instead of recomputing them. Malformed persistence data fails with <see cref="ErrorCode.CorruptData"/>,
    /// unknown kinds fail with <see cref="ErrorCode.NotFound"/>, and duplicate or tombstoned identities fail with
    /// <see cref="ErrorCode.DuplicateIdentity"/>.
    /// </summary>
    public Result<Unit> Restore(TimerRecord timer)
    {
        if (!TryValidateTimer(timer, restoring: true, out GsrError error))
        {
            return Result<Unit>.Failure(error);
        }

        TimerRecord stored = CopyRecord(timer);
        lock (_sync)
        {
            if (!_kinds.ContainsKey(stored.TimerKind))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Timer kind is not registered.",
                    string.Create(CultureInfo.InvariantCulture, $"TimerKindId={stored.TimerKind.Value}.")));
            }

            if (_seenIds.Contains(stored.Id))
            {
                return Result<Unit>.Failure(DuplicateTimerId(stored.Id));
            }

            if (!_queue.TryAdd(stored))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Timer queue rejected an identity that was not previously registered as seen."));
            }

            _seenIds.Add(stored.Id);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Marks a time domain paused for timer delivery. PopDue for that domain returns an empty list until resumed,
    /// and verifies no timers are consumed while paused. Pausing is idempotent.
    /// </summary>
    public Result<Unit> SetDomainPaused(TimeDomainId domain, bool paused)
    {
        if (string.IsNullOrWhiteSpace(domain.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Time domain identifier is empty."));
        }

        lock (_sync)
        {
            if (paused)
            {
                _pausedDomains.Add(domain);
            }
            else
            {
                _pausedDomains.Remove(domain);
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Marks an owner paused or resumed. Timers owned by that owner with
    /// <see cref="TimerRecord.PauseWithOwner"/> set are withheld from PopDue while paused; their due state is
    /// preserved. Pausing is idempotent.
    /// </summary>
    public Result<Unit> SetOwnerPaused(ObjectRef owner, bool paused)
    {
        if (IsEmptyOwner(owner))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owner reference is empty."));
        }

        lock (_sync)
        {
            if (paused)
            {
                _pausedOwners.Add(owner);
            }
            else
            {
                _pausedOwners.Remove(owner);
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Applies every matching timer kind's <see cref="OwnerMissingPolicy"/> to timers owned by
    /// <paramref name="owner"/>. Remove retires timers, TransferToWorld clears the owner and PauseWithOwner so the
    /// timer continues as a World timer, and Keep retains the timer unchanged. Owner pause state is cleared and a
    /// diagnostic count is returned. World timers are never affected.
    /// </summary>
    public Result<OwnerMissingReport> HandleOwnerMissing(ObjectRef owner)
    {
        if (IsEmptyOwner(owner))
        {
            return Result<OwnerMissingReport>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owner reference is empty."));
        }

        lock (_sync)
        {
            List<TimerRecord> matching = new();
            foreach (TimerRecord timer in _queue.GetOrdered())
            {
                if (timer.Owner is ObjectRef timerOwner && timerOwner == owner)
                {
                    matching.Add(timer);
                }
            }

            foreach (TimerRecord timer in matching)
            {
                if (!_kinds.ContainsKey(timer.TimerKind))
                {
                    return Result<OwnerMissingReport>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Active timer references an unregistered timer kind.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"TimerId={timer.Id.Value.High}:{timer.Id.Value.Low}; TimerKindId={timer.TimerKind.Value}.")));
                }
            }

            _pausedOwners.Remove(owner);
            int removedCount = 0;
            int transferredCount = 0;
            int keptCount = 0;
            foreach (TimerRecord timer in matching)
            {
                TimerKindDescriptor descriptor = _kinds[timer.TimerKind];
                switch (descriptor.OwnerMissingPolicy)
                {
                    case OwnerMissingPolicy.Remove:
                        if (!_queue.TryRemove(timer.Id, out _))
                        {
                            throw new InvalidOperationException("Timer queue active index invariant is violated.");
                        }

                        removedCount++;
                        break;
                    case OwnerMissingPolicy.TransferToWorld:
                        if (!_queue.TryRemove(timer.Id, out _))
                        {
                            throw new InvalidOperationException("Timer queue active index invariant is violated.");
                        }

                        TimerRecord transferred = timer with { Owner = null, PauseWithOwner = false };
                        if (!_queue.TryAdd(transferred))
                        {
                            throw new InvalidOperationException("Timer queue rejected a transferred timer.");
                        }

                        transferredCount++;
                        break;
                    case OwnerMissingPolicy.Keep:
                        keptCount++;
                        break;
                    default:
                        throw new InvalidOperationException(
                            "Timer kind owner missing policy invariant is violated.");
                }
            }

            return Result<OwnerMissingReport>.Success(
                new OwnerMissingReport(removedCount, transferredCount, keptCount));
        }
    }

    /// <summary>
    /// Exports a deterministic immutable snapshot of all timer service state. Exported payload bytes are copies.
    /// </summary>
    public Result<TimerSnapshot> ExportSnapshot()
    {
        lock (_sync)
        {
            List<TimerRecord> timers = new();
            foreach (TimerRecord timer in _queue.GetOrdered())
            {
                timers.Add(CopyRecord(timer));
            }

            List<TimerId> seenIds = new(_seenIds);
            seenIds.Sort(static (left, right) => left.CompareTo(right));

            List<TimerKindDescriptor> kinds = new(_kinds.Values);
            kinds.Sort(static (left, right) => left.Kind.CompareTo(right.Kind));

            List<ObjectRef> pausedOwners = new(_pausedOwners);
            pausedOwners.Sort(CompareOwners);

            List<TimeDomainId> pausedDomains = new(_pausedDomains);
            pausedDomains.Sort(static (left, right) => left.CompareTo(right));

            TimerSnapshot snapshot = new(
                Array.AsReadOnly(timers.ToArray()),
                Array.AsReadOnly(seenIds.ToArray()),
                Array.AsReadOnly(kinds.ToArray()),
                Array.AsReadOnly(pausedOwners.ToArray()),
                Array.AsReadOnly(pausedDomains.ToArray()));
            return Result<TimerSnapshot>.Success(snapshot);
        }
    }

    /// <summary>
    /// Reconstructs a timer service from a snapshot produced by <see cref="ExportSnapshot"/>. Input data is fully
    /// validated and payloads are copied before a new service is returned; the source snapshot remains untouched.
    /// </summary>
    public static Result<TimerService> RestoreSnapshot(TimerSnapshot snapshot)
    {
        if (snapshot is null)
        {
            return Result<TimerService>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer snapshot is null."));
        }

        if (snapshot.Timers is null ||
            snapshot.SeenTimerIds is null ||
            snapshot.TimerKinds is null ||
            snapshot.PausedOwners is null ||
            snapshot.PausedDomains is null)
        {
            return Result<TimerService>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Timer snapshot contains a null collection."));
        }

        TimerService service = new();

        HashSet<TimerKindId> seenKinds = new();
        foreach (TimerKindDescriptor? descriptor in snapshot.TimerKinds)
        {
            if (descriptor is null)
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains a null timer kind descriptor."));
            }

            if (!descriptor.Kind.IsValid)
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains an empty timer kind identifier."));
            }

            if (!IsDefinedOwnerMissingPolicy(descriptor.OwnerMissingPolicy))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains an undefined owner missing policy.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"TimerKindId={descriptor.Kind.Value}; OwnerMissingPolicy={(byte)descriptor.OwnerMissingPolicy}.")));
            }

            if (!seenKinds.Add(descriptor.Kind))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains a duplicate timer kind descriptor.",
                    string.Create(CultureInfo.InvariantCulture, $"TimerKindId={descriptor.Kind.Value}.")));
            }

            service._kinds.Add(descriptor.Kind, descriptor);
        }

        foreach (TimerId timerId in snapshot.SeenTimerIds)
        {
            if (timerId.Value.IsEmpty)
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains an empty seen timer identifier."));
            }

            if (!service._seenIds.Add(timerId))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains a duplicate seen timer identifier."));
            }
        }

        foreach (TimerRecord timer in snapshot.Timers)
        {
            if (!TryValidateTimer(timer, restoring: true, out GsrError error))
            {
                return Result<TimerService>.Failure(error);
            }

            if (!service._kinds.ContainsKey(timer.TimerKind))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Timer snapshot contains a timer of an unregistered kind.",
                    string.Create(CultureInfo.InvariantCulture, $"TimerKindId={timer.TimerKind.Value}.")));
            }

            if (!service._seenIds.Contains(timer.Id))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot active timer identifier is missing from seen identifiers."));
            }

            TimerRecord stored = CopyRecord(timer);
            if (!service._queue.TryAdd(stored))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains a duplicate active timer identifier."));
            }
        }

        foreach (ObjectRef owner in snapshot.PausedOwners)
        {
            if (IsEmptyOwner(owner))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains an empty paused owner reference."));
            }

            if (!service._pausedOwners.Add(owner))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains a duplicate paused owner reference."));
            }
        }

        foreach (TimeDomainId domain in snapshot.PausedDomains)
        {
            if (string.IsNullOrWhiteSpace(domain.Value))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains an empty paused time domain identifier."));
            }

            if (!service._pausedDomains.Add(domain))
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer snapshot contains a duplicate paused time domain identifier."));
            }
        }

        return Result<TimerService>.Success(service);
    }

    private void ProcessPopped(TimerRecord timer, long nowUnits, List<TimerRecord> output)
    {
        switch (timer.RepeatPolicy)
        {
            case TimerRepeatPolicy.OneShot:
                output.Add(CopyRecord(timer));
                return;
            case TimerRepeatPolicy.FixedRate:
                ProcessFixedRate(timer, nowUnits, output);
                return;
            case TimerRepeatPolicy.FixedDelay:
                ProcessFixedDelay(timer, nowUnits, output);
                return;
            default:
                throw new InvalidOperationException("Timer repeat policy invariant is violated.");
        }
    }

    private void ProcessFixedRate(TimerRecord timer, long nowUnits, List<TimerRecord> output)
    {
        long period = timer.PeriodUnits!.Value;
        switch (timer.CatchUpPolicy)
        {
            case TimerCatchUpPolicy.CatchUp:
                output.Add(CopyRecord(timer));
                if (TryAddWithinInt64(timer.DueUnits, period, out long catchUpNext))
                {
                    Reinsert(timer with { DueUnits = catchUpNext });
                }

                return;
            case TimerCatchUpPolicy.Skip:
                if (nowUnits == timer.DueUnits)
                {
                    output.Add(CopyRecord(timer));
                    if (TryAddWithinInt64(timer.DueUnits, period, out long skipOnTimeNext))
                    {
                        Reinsert(timer with { DueUnits = skipOnTimeNext });
                    }
                }
                else if (TryComputeFirstCadenceAfterNow(
                             nowUnits,
                             timer.DueUnits,
                             period,
                             out long skippedNext))
                {
                    Reinsert(timer with { DueUnits = skippedNext });
                }

                return;
            case TimerCatchUpPolicy.Coalesce:
                output.Add(CopyRecord(timer));
                if (TryComputeFirstCadenceAfterNow(
                        nowUnits,
                        timer.DueUnits,
                        period,
                        out long coalescedNext))
                {
                    Reinsert(timer with { DueUnits = coalescedNext });
                }

                return;
            default:
                throw new InvalidOperationException("Timer catch-up policy invariant is violated.");
        }
    }

    private void ProcessFixedDelay(TimerRecord timer, long nowUnits, List<TimerRecord> output)
    {
        output.Add(CopyRecord(timer));
        if (TryAddWithinInt64(nowUnits, timer.PeriodUnits!.Value, out long nextDue))
        {
            Reinsert(timer with { DueUnits = nextDue });
        }
    }

    private void Reinsert(TimerRecord timer)
    {
        if (!_queue.TryAdd(timer))
        {
            throw new InvalidOperationException("Timer queue rejected a rescheduled timer.");
        }
    }

    private static bool TryAddWithinInt64(long left, long right, out long result)
    {
        Int128 sum = (Int128)left + right;
        if (sum > long.MaxValue)
        {
            result = 0;
            return false;
        }

        result = (long)sum;
        return true;
    }

    private static bool TryComputeFirstCadenceAfterNow(
        long nowUnits,
        long dueUnits,
        long period,
        out long nextDue)
    {
        long offset = (nowUnits - dueUnits) % period;
        Int128 next = (Int128)nowUnits - offset + period;
        if (next > long.MaxValue)
        {
            nextDue = 0;
            return false;
        }

        nextDue = (long)next;
        return true;
    }

    private static TimerRecord CopyRecord(TimerRecord timer) => timer with { Payload = CopyPayload(timer.Payload) };

    private static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
    {
        return payload.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(payload.ToArray());
    }

    private static bool TryValidateTimer(TimerRecord? timer, bool restoring, out GsrError error)
    {
        ErrorCode structureCode = restoring ? ErrorCode.CorruptData : ErrorCode.InvalidArgument;
        ErrorCode valueCode = restoring ? ErrorCode.CorruptData : ErrorCode.ValidationFailed;

        if (timer is null)
        {
            error = new GsrError(structureCode, "Timer record is null.");
            return false;
        }

        if (timer.Id.Value.IsEmpty)
        {
            error = new GsrError(structureCode, "Timer identifier is empty.");
            return false;
        }

        if (!timer.TimerKind.IsValid)
        {
            error = new GsrError(structureCode, "Timer kind identifier is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(timer.Domain.Value))
        {
            error = new GsrError(structureCode, "Timer time domain identifier is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(timer.Schema.Value))
        {
            error = new GsrError(structureCode, "Timer payload schema identifier is empty.");
            return false;
        }

        if (timer.Owner is ObjectRef owner && IsEmptyOwner(owner))
        {
            error = new GsrError(structureCode, "Timer owner reference is empty.");
            return false;
        }

        if (timer.PauseWithOwner && timer.Owner is null)
        {
            error = new GsrError(
                valueCode,
                "World timer cannot set PauseWithOwner without an owner.",
                string.Create(CultureInfo.InvariantCulture, $"TimerId={timer.Id.Value.High}:{timer.Id.Value.Low}."));
            return false;
        }

        if (timer.DueUnits < 0)
        {
            error = new GsrError(
                valueCode,
                "Timer due units must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"DueUnits={timer.DueUnits}."));
            return false;
        }

        if (timer.Sequence < 0)
        {
            error = new GsrError(
                valueCode,
                "Timer sequence must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"Sequence={timer.Sequence}."));
            return false;
        }

        if (timer.SchemaVersion <= 0)
        {
            error = new GsrError(
                valueCode,
                "Timer payload schema version must be positive.",
                string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={timer.SchemaVersion}."));
            return false;
        }

        if (!IsDefinedRepeatPolicy(timer.RepeatPolicy))
        {
            error = new GsrError(
                valueCode,
                "Timer repeat policy is not defined.",
                string.Create(CultureInfo.InvariantCulture, $"RepeatPolicy={(byte)timer.RepeatPolicy}."));
            return false;
        }

        if (!IsDefinedCatchUpPolicy(timer.CatchUpPolicy))
        {
            error = new GsrError(
                valueCode,
                "Timer catch-up policy is not defined.",
                string.Create(CultureInfo.InvariantCulture, $"CatchUpPolicy={(byte)timer.CatchUpPolicy}."));
            return false;
        }

        switch (timer.RepeatPolicy)
        {
            case TimerRepeatPolicy.OneShot:
                if (timer.PeriodUnits.HasValue)
                {
                    error = new GsrError(
                        valueCode,
                        "One-shot timer must not define a period.",
                        string.Create(CultureInfo.InvariantCulture, $"PeriodUnits={timer.PeriodUnits.Value}."));
                    return false;
                }

                break;
            case TimerRepeatPolicy.FixedRate:
            case TimerRepeatPolicy.FixedDelay:
                if (!timer.PeriodUnits.HasValue || timer.PeriodUnits.Value <= 0)
                {
                    error = new GsrError(
                        valueCode,
                        "Repeating timer must define a positive period.",
                        timer.PeriodUnits.HasValue
                            ? string.Create(
                                CultureInfo.InvariantCulture,
                                $"PeriodUnits={timer.PeriodUnits.Value}.")
                            : "PeriodUnits=null.");
                    return false;
                }

                break;
        }

        error = default;
        return true;
    }

    private static GsrError DuplicateTimerId(TimerId timerId) => new(
        ErrorCode.DuplicateIdentity,
        "Timer identifier is already known.",
        string.Create(
            CultureInfo.InvariantCulture,
            $"TimerId={timerId.Value.High}:{timerId.Value.Low}."));

    private static bool IsEmptyOwner(ObjectRef owner) =>
        owner.World.IsEmpty ||
        owner.Id.IsEmpty ||
        string.IsNullOrWhiteSpace(owner.Kind.Value);

    private static bool IsDefinedRepeatPolicy(TimerRepeatPolicy policy) =>
        policy is TimerRepeatPolicy.OneShot or TimerRepeatPolicy.FixedRate or TimerRepeatPolicy.FixedDelay;

    private static bool IsDefinedCatchUpPolicy(TimerCatchUpPolicy policy) =>
        policy is TimerCatchUpPolicy.CatchUp or TimerCatchUpPolicy.Skip or TimerCatchUpPolicy.Coalesce;

    private static bool IsDefinedOwnerMissingPolicy(OwnerMissingPolicy policy) =>
        policy is OwnerMissingPolicy.Remove or OwnerMissingPolicy.TransferToWorld or OwnerMissingPolicy.Keep;

    private static int CompareOwners(ObjectRef left, ObjectRef right)
    {
        int comparison = left.World.CompareTo(right.World);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
        return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
    }
}
