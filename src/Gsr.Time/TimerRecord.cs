using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Time.Contracts;

/// <summary>
/// Persistent identifier of a scheduled timer. Ordering is the 128-bit <see cref="StableId"/> order (high word,
/// then low word), matching other stable identities in the runtime.
/// </summary>
public readonly record struct TimerId(StableId Value) : IComparable<TimerId>
{
    public int CompareTo(TimerId other) => Value.CompareTo(other.Value);
}

/// <summary>
/// Stable identifier of a timer kind. Kinds are resolved through the timer kind registry so expiry can be mapped
/// to a typed event or processor wakeup without storing delegates. Comparison is culture-independent ordinal.
/// </summary>
public readonly record struct TimerKindId(string Value) : IComparable<TimerKindId>
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Value);

    public int CompareTo(TimerKindId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>Persistence-stable repeat policy for a timer.</summary>
public enum TimerRepeatPolicy : byte
{
    OneShot = 1,
    FixedRate = 2,
    FixedDelay = 3,
}

/// <summary>Persistence-stable policy applied when one or more FixedRate occurrences are overdue.</summary>
public enum TimerCatchUpPolicy : byte
{
    CatchUp = 1,
    Skip = 2,
    Coalesce = 3,
}

/// <summary>Persistence-stable action applied to timers whose owner is reported missing or destroyed.</summary>
public enum OwnerMissingPolicy : byte
{
    Remove = 1,
    TransferToWorld = 2,
    Keep = 3,
}

/// <summary>
/// Strongly typed logical timer description. <see cref="DueUnits"/> is bound to <see cref="Domain"/> and is never
/// compared with units from another time domain. <see cref="PeriodUnits"/> must be null for <see cref="OneShot"/>
/// and strictly positive for <see cref="FixedRate"/> and <see cref="FixedDelay"/>. <see cref="Sequence"/> is a
/// caller-supplied non-negative stable tie-break; equal due and sequence values are ordered by <see cref="Id"/>.
/// <see cref="Payload"/> is schema-versioned opaque bytes; services copy the bytes on ingestion and output.
/// </summary>
public sealed record TimerRecord(
    TimerId Id,
    ObjectRef? Owner,
    TimerKindId TimerKind,
    TimeDomainId Domain,
    long DueUnits,
    long? PeriodUnits,
    TimerRepeatPolicy RepeatPolicy,
    TimerCatchUpPolicy CatchUpPolicy,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload,
    bool PauseWithOwner,
    int Sequence)
{
    /// <summary>
    /// Projects the record into the typed expiry signal consumed by event/wakeup translation. Each record returned
    /// by <see cref="ITimerService.PopDue"/> already carries its fired occurrence in <see cref="DueUnits"/>.
    /// </summary>
    public TimerExpiry ToExpiry() => new(
        Id,
        Owner,
        TimerKind,
        Domain,
        DueUnits,
        PeriodUnits,
        RepeatPolicy,
        CatchUpPolicy,
        Schema,
        SchemaVersion,
        Payload,
        PauseWithOwner,
        Sequence);
}

/// <summary>
/// Typed expiry signal for one timer occurrence. It references no event or scheduler types; the delivery adapter
/// maps <see cref="TimerKind"/> to a registered event type or processor wakeup using <see cref="Domain"/>,
/// <see cref="DueUnits"/>, <see cref="Schema"/>, <see cref="SchemaVersion"/>, and <see cref="Payload"/>.
/// </summary>
public sealed record TimerExpiry(
    TimerId TimerId,
    ObjectRef? Owner,
    TimerKindId TimerKind,
    TimeDomainId Domain,
    long DueUnits,
    long? PeriodUnits,
    TimerRepeatPolicy RepeatPolicy,
    TimerCatchUpPolicy CatchUpPolicy,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload,
    bool PauseWithOwner,
    int Sequence);

/// <summary>
/// Registry descriptor for a timer kind and its owner lifecycle policy. Per-timer pause behaviour remains on
/// <see cref="TimerRecord.PauseWithOwner"/>.
/// </summary>
public sealed record TimerKindDescriptor(TimerKindId Kind, OwnerMissingPolicy OwnerMissingPolicy);

/// <summary>Diagnostic counts produced by handling a missing owner, grouped by applied policy.</summary>
public sealed record OwnerMissingReport(int RemovedCount, int TransferredCount, int KeptCount)
{
    public int TotalCount => RemovedCount + TransferredCount + KeptCount;
}

/// <summary>
/// Exported timer service state used for snapshot capture and continuation. Lists are sorted deterministically and
/// payload bytes are isolated copies. <see cref="SeenTimerIds"/> contains active, expired, and cancelled timer
/// identifiers so identifier tombstones survive restoration.
/// </summary>
public sealed record TimerSnapshot(
    IReadOnlyList<TimerRecord> Timers,
    IReadOnlyList<TimerId> SeenTimerIds,
    IReadOnlyList<TimerKindDescriptor> TimerKinds,
    IReadOnlyList<ObjectRef> PausedOwners,
    IReadOnlyList<TimeDomainId> PausedDomains);

/// <summary>
/// Authoritative logical timer service. Implementations are single-logical-committer components: schedule, cancel,
/// restore, and delivery are serialized and return read-only snapshots. No delegate, task, wall-clock time, or
/// event-library type is stored by a timer.
/// </summary>
public interface ITimerService
{
    Result<TimerId> Schedule(TimerRecord timer);

    Result<Unit> Cancel(TimerId timerId);

    IReadOnlyList<TimerRecord> PopDue(TimeDomainId domain, long nowUnits, int maxCount);

    Result<Unit> Restore(TimerRecord timer);
}
