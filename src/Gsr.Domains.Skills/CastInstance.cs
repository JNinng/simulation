using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Events.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.Skills.Contracts;

/// <summary>
/// Persistence-stable lifecycle state of one skill cast (API-DOMAIN-002). Values are never renumbered.
/// </summary>
public enum CastState : byte
{
    Requested = 0,
    Validating = 1,
    Windup = 2,
    Channeling = 3,
    Released = 4,
    Recovery = 5,
    Completed = 6,
    Interrupted = 7,
    Cancelled = 8,
    Failed = 9,
}

/// <summary>
/// Immutable cast request. <see cref="Targets"/> is defensively copied and immutable snapshot semantics apply.
/// <see cref="Causality"/> is the idempotency basis: one causality binds to exactly one normalized request.
/// </summary>
public sealed record CastRequest(
    ObjectRef Caster,
    DefinitionRef Skill,
    IReadOnlyList<ObjectRef> Targets,
    CausalityId Causality)
{
    private readonly IReadOnlyList<ObjectRef> _targets = SkillCastValidation.CopyTargets(Targets);

    /// <summary>Defensive copy of requested targets in caller-supplied order.</summary>
    public IReadOnlyList<ObjectRef> Targets
    {
        get => _targets;
        init => _targets = SkillCastValidation.CopyTargets(value);
    }

    public bool Equals(CastRequest? other)
    {
        return other is not null &&
            Caster == other.Caster &&
            Skill == other.Skill &&
            Causality == other.Causality &&
            SkillCastValidation.TargetsEqual(_targets, other._targets);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Caster);
        hash.Add(Skill);
        hash.Add(Causality);
        hash.Add(_targets.Count);
        foreach (ObjectRef target in _targets)
        {
            hash.Add(target);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable persisted view of one cast instance (API-DOMAIN-002). Collections and <see cref="StatePayload"/> are
/// defensively copied on construction and <c>with</c> mutation; target snapshot is never re-resolved after request.
/// <see cref="StatePayload"/> is schema-versioned strong typed state encoded by
/// <see cref="SkillCastStatePayloadCodec"/>; <see cref="StateSchemaVersion"/> identifies its layout version.
/// </summary>
public sealed record CastInstance(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    IReadOnlyList<ObjectRef> TargetSnapshot,
    CastState State,
    long StartedTick,
    long StateSinceTick,
    TimePoint? CompletionDue,
    IReadOnlyList<ReservationToken> ResourceReservations,
    int StateSchemaVersion,
    ReadOnlyMemory<byte> StatePayload)
{
    private readonly IReadOnlyList<ObjectRef> _targetSnapshot =
        SkillCastValidation.CopyTargets(TargetSnapshot);
    private readonly IReadOnlyList<ReservationToken> _resourceReservations =
        SkillCastValidation.CopyReservations(ResourceReservations);
    private readonly ReadOnlyMemory<byte> _statePayload =
        SkillCastValidation.CopyPayload(StatePayload);

    /// <summary>Defensive copy of the request-time target snapshot in definition policy order.</summary>
    public IReadOnlyList<ObjectRef> TargetSnapshot
    {
        get => _targetSnapshot;
        init => _targetSnapshot = SkillCastValidation.CopyTargets(value);
    }

    /// <summary>Defensive copy of reservation tokens in canonical resource cost order.</summary>
    public IReadOnlyList<ReservationToken> ResourceReservations
    {
        get => _resourceReservations;
        init => _resourceReservations = SkillCastValidation.CopyReservations(value);
    }

    /// <summary>Defensive copy of the schema-versioned cast state payload.</summary>
    public ReadOnlyMemory<byte> StatePayload
    {
        get => _statePayload;
        init => _statePayload = SkillCastValidation.CopyPayload(value);
    }

    public bool Equals(CastInstance? other)
    {
        return other is not null &&
            CastId == other.CastId &&
            Caster == other.Caster &&
            Skill == other.Skill &&
            State == other.State &&
            StartedTick == other.StartedTick &&
            StateSinceTick == other.StateSinceTick &&
            CompletionDue == other.CompletionDue &&
            StateSchemaVersion == other.StateSchemaVersion &&
            SkillCastValidation.TargetsEqual(_targetSnapshot, other._targetSnapshot) &&
            SkillCastValidation.TokensEqual(_resourceReservations, other._resourceReservations) &&
            _statePayload.Span.SequenceEqual(other._statePayload.Span);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(CastId);
        hash.Add(Caster);
        hash.Add(Skill);
        hash.Add(State);
        hash.Add(StartedTick);
        hash.Add(StateSinceTick);
        hash.Add(CompletionDue);
        hash.Add(StateSchemaVersion);
        hash.Add(_targetSnapshot.Count);
        foreach (ObjectRef target in _targetSnapshot)
        {
            hash.Add(target);
        }

        hash.Add(_resourceReservations.Count);
        foreach (ReservationToken token in _resourceReservations)
        {
            hash.Add(token);
        }

        hash.Add(_statePayload.Length);
        foreach (byte value in _statePayload.Span)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Authoritative skill cast service contract (API-DOMAIN-002).</summary>
public interface ISkillCastService
{
    Result<StableId> RequestCast(CastRequest request);

    Result<Unit> Interrupt(StableId castId, string reason);

    Result<Unit> Cancel(StableId castId, string reason);

    Result<CastInstance> GetCast(StableId castId);
}

/// <summary>Logical time and simulation tick reading required by skill cast operations.</summary>
public readonly record struct SkillCastClockReading(long Tick, TimePoint Time);

/// <summary>Injected explicit logical clock; implementations must never read wall-clock time.</summary>
public interface ISkillCastClock
{
    Result<SkillCastClockReading> GetNow();
}

/// <summary>
/// Injected caster/target liveness validator. Validation runs at cast request, before timer-driven transitions, and
/// during owner lifecycle maintenance. Owner-lost failures use <see cref="ErrorCode.NotFound"/>,
/// <see cref="ErrorCode.StaleHandle"/>, or <see cref="ErrorCode.ObjectRetiring"/>.
/// </summary>
public interface ISkillCastOwnerValidator
{
    Result<Unit> ValidateAlive(ObjectRef reference);
}

/// <summary>Reservation concurrency/lease inputs required by <see cref="IReservationService.Reserve"/>.</summary>
public readonly record struct SkillReservationTicket(long ExpectedVersion, long ExpiryTick);

/// <summary>
/// Supplies the owning resource aggregate's expected version and reservation lease expiry tick for one resource
/// cost. The API-DOMAIN-002 cast request carries no version, so composition supplies this port.
/// </summary>
public interface ISkillCastReservationContext
{
    Result<SkillReservationTicket> GetTicket(
        ObjectRef owner,
        SkillResourceKindId resourceKind,
        long requestTick);
}

/// <summary>Outcome of processing one fired skill cast phase timer.</summary>
public enum SkillCastTimerOutcome : byte
{
    /// <summary>The cast advanced to its next phase.</summary>
    Transitioned = 1,

    /// <summary>The caster was reported lost; the definition owner-lost policy was applied.</summary>
    OwnerLostHandled = 2,

    /// <summary>The timer was stale/duplicate and produced no state change or events.</summary>
    IgnoredStale = 3,
}

/// <summary>Deterministic summary of one <c>ProcessDueTimers</c> invocation.</summary>
public sealed record SkillCastTimerBatchResult(
    int ProcessedCount,
    int TransitionedCount,
    int OwnerLostCount,
    int IgnoredStaleCount,
    int IgnoredForeignCount);

/// <summary>Deterministic summary of one owner lifecycle maintenance pass.</summary>
public sealed record SkillCastOwnerLifecycleResult(
    int CheckedCount,
    int TransitionedCount,
    IReadOnlyList<StableId> TransitionedCastIds);

/// <summary>
/// Structured diagnostic for commit/release/rollback failures. <see cref="WorldFaulted"/> mirrors
/// CON-ERR CoreInvariant propagation; while true all mutating operations reject with
/// <see cref="ErrorCode.CoreInvariantViolation"/> until a successful snapshot restore.
/// </summary>
public sealed record SkillCastFaultDiagnostic(
    bool WorldFaulted,
    string Operation,
    ErrorCode Code,
    string Message,
    string? Detail,
    IReadOnlyList<ReservationToken> UnresolvedReservations)
{
    private readonly IReadOnlyList<ReservationToken> _unresolvedReservations =
        SkillCastValidation.CopyReservations(UnresolvedReservations);

    /// <summary>Defensive copy of tokens whose resource state could not be rolled back or released.</summary>
    public IReadOnlyList<ReservationToken> UnresolvedReservations
    {
        get => _unresolvedReservations;
        init => _unresolvedReservations = SkillCastValidation.CopyReservations(value);
    }
}

/// <summary>Stable schema, payload, timer kind, and snapshot identities for skill casting.</summary>
public static class SkillCastSchemas
{
    public const string StateSchemaIdValue = "gsr.skills.cast-state";
    public const int StateSchemaVersion = 1;
    public const string TimerPayloadSchemaIdValue = "gsr.skills.cast-phase-timer";
    public const int TimerPayloadSchemaVersion = 1;
    public const string TimerKindIdValue = "gsr.skills.cast-phase";

    public static SchemaId StateSchema { get; } = new(StateSchemaIdValue);

    public static SchemaId TimerPayloadSchema { get; } = new(TimerPayloadSchemaIdValue);

    public static TimerKindId TimerKind { get; } = new(TimerKindIdValue);
}

/// <summary>Schema identity/version for persisted skill cast service snapshots.</summary>
public static class SkillCastSnapshotSchema
{
    public const string ServiceSchemaIdValue = "gsr.skills.service.snapshot";
    public const int ServiceSchemaVersion = 1;

    public static SchemaId ServiceSchema { get; } = new(ServiceSchemaIdValue);
}

/// <summary>Strong typed version-1 cast state payload embedded in <see cref="CastInstance.StatePayload"/>.</summary>
public sealed record SkillCastStatePayload(
    StableId CastId,
    CastState State,
    long PhaseOrdinal,
    bool ResourcesCommitted,
    bool ResourcesReleased,
    int ReservationCount);

/// <summary>
/// Deterministic fixed-layout codec for <see cref="SkillCastStatePayload"/> version 1. Layout (32 bytes,
/// little-endian): CastId High/Low (16), State (1), flags bit0 ResourcesCommitted / bit1 ResourcesReleased (1),
/// reserved zero (2), ReservationCount int32 (4), PhaseOrdinal int64 (8).
/// </summary>
public static class SkillCastStatePayloadCodec
{
    public const int EncodedLength = 32;

    public static ReadOnlyMemory<byte> Encode(SkillCastStatePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.CastId.IsEmpty)
        {
            throw new ArgumentException("CastId is empty.", nameof(payload));
        }

        if (!SkillCastTransitionRules.IsDefined(payload.State))
        {
            throw new ArgumentException("Cast state is not defined.", nameof(payload));
        }

        if (payload.PhaseOrdinal < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Phase ordinal cannot be negative.");
        }

        if (payload.ReservationCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Reservation count cannot be negative.");
        }

        byte[] bytes = new byte[EncodedLength];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0, sizeof(ulong)), payload.CastId.High);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8, sizeof(ulong)), payload.CastId.Low);
        bytes[16] = (byte)payload.State;
        byte flags = 0;
        if (payload.ResourcesCommitted)
        {
            flags |= 0x01;
        }

        if (payload.ResourcesReleased)
        {
            flags |= 0x02;
        }

        bytes[17] = flags;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20, sizeof(int)), payload.ReservationCount);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24, sizeof(long)), payload.PhaseOrdinal);
        return new ReadOnlyMemory<byte>(bytes);
    }

    public static Result<SkillCastStatePayload> Decode(ReadOnlyMemory<byte> payload, int schemaVersion)
    {
        if (schemaVersion != SkillCastSchemas.StateSchemaVersion)
        {
            return Result<SkillCastStatePayload>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Skill cast state payload schema version is not supported.",
                string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={schemaVersion}.")));
        }

        if (payload.Length != EncodedLength)
        {
            return Result<SkillCastStatePayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast state payload has an invalid length.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Length={payload.Length}; Expected={EncodedLength}.")));
        }

        ReadOnlySpan<byte> span = payload.Span;
        if (span[18] != 0 || span[19] != 0)
        {
            return Result<SkillCastStatePayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast state payload reserved bytes must be zero."));
        }

        byte flags = span[17];
        if ((flags & ~0x03) != 0)
        {
            return Result<SkillCastStatePayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast state payload contains unknown flags.",
                string.Create(CultureInfo.InvariantCulture, $"Flags=0x{flags:x2}.")));
        }

        StableId castId = new(
            BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(0, sizeof(ulong))),
            BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(8, sizeof(ulong))));
        CastState state = (CastState)span[16];
        int reservationCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, sizeof(int)));
        long phaseOrdinal = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(24, sizeof(long)));
        if (castId.IsEmpty ||
            !SkillCastTransitionRules.IsDefined(state) ||
            reservationCount < 0 ||
            phaseOrdinal < 0)
        {
            return Result<SkillCastStatePayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast state payload contains invalid field values."));
        }

        return Result<SkillCastStatePayload>.Success(new SkillCastStatePayload(
            castId,
            state,
            phaseOrdinal,
            (flags & 0x01) != 0,
            (flags & 0x02) != 0,
            reservationCount));
    }
}

/// <summary>Strong typed timer payload identifying the cast, timer sequence, and expected phase state.</summary>
public sealed record SkillCastTimerPayload(
    StableId CastId,
    long TimerSequence,
    CastState ExpectedState);

/// <summary>
/// Deterministic fixed-layout codec for <see cref="SkillCastTimerPayload"/> version 1. Layout (32 bytes,
/// little-endian): CastId High/Low (16), TimerSequence int64 (8), ExpectedState (1), reserved zero (7).
/// </summary>
public static class SkillCastTimerPayloadCodec
{
    public const int EncodedLength = 32;

    public static ReadOnlyMemory<byte> Encode(SkillCastTimerPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.CastId.IsEmpty)
        {
            throw new ArgumentException("CastId is empty.", nameof(payload));
        }

        if (payload.TimerSequence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Timer sequence must be positive.");
        }

        if (!SkillCastTransitionRules.IsDefined(payload.ExpectedState))
        {
            throw new ArgumentException("Expected state is not defined.", nameof(payload));
        }

        byte[] bytes = new byte[EncodedLength];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0, sizeof(ulong)), payload.CastId.High);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8, sizeof(ulong)), payload.CastId.Low);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16, sizeof(long)), payload.TimerSequence);
        bytes[24] = (byte)payload.ExpectedState;
        return new ReadOnlyMemory<byte>(bytes);
    }

    public static Result<SkillCastTimerPayload> Decode(ReadOnlyMemory<byte> payload, int schemaVersion)
    {
        if (schemaVersion != SkillCastSchemas.TimerPayloadSchemaVersion)
        {
            return Result<SkillCastTimerPayload>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Skill cast timer payload schema version is not supported.",
                string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={schemaVersion}.")));
        }

        if (payload.Length != EncodedLength)
        {
            return Result<SkillCastTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast timer payload has an invalid length.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Length={payload.Length}; Expected={EncodedLength}.")));
        }

        ReadOnlySpan<byte> span = payload.Span;
        for (int index = 25; index < EncodedLength; index++)
        {
            if (span[index] != 0)
            {
                return Result<SkillCastTimerPayload>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Skill cast timer payload reserved bytes must be zero."));
            }
        }

        StableId castId = new(
            BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(0, sizeof(ulong))),
            BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(8, sizeof(ulong))));
        long timerSequence = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(16, sizeof(long)));
        CastState expectedState = (CastState)span[24];
        if (castId.IsEmpty ||
            timerSequence <= 0 ||
            !SkillCastTransitionRules.IsDefined(expectedState))
        {
            return Result<SkillCastTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Skill cast timer payload contains invalid field values."));
        }

        return Result<SkillCastTimerPayload>.Success(new SkillCastTimerPayload(
            castId,
            timerSequence,
            expectedState));
    }
}

/// <summary>Marker interface for committed typed skill cast domain events.</summary>
public interface ISkillCastEvent : IGameEvent
{
    StableId CastId { get; }

    ObjectRef Caster { get; }

    DefinitionRef Skill { get; }

    CastState State { get; }

    long Tick { get; }

    TimePoint? CompletionDue { get; }

    long EventSequence { get; }

    long PhaseOrdinal { get; }

    CausalityId Causality { get; }
}

/// <summary>
/// Common immutable state-transition event shape. Every committed cast state transition emits one concrete event;
/// resource committed/released events carry the resulting state and phase ordinal of the transition that caused
/// them and are ordered before that transition's state event.
/// </summary>
public abstract record SkillCastEvent(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality) : ISkillCastEvent
{
    public abstract EventTypeId TypeId { get; }
}

/// <summary>Committed event for entering the initial Requested state.</summary>
public sealed record CastRequested(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    IReadOnlyList<ObjectRef> TargetSnapshot)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    private readonly IReadOnlyList<ObjectRef> _targetSnapshot =
        SkillCastValidation.CopyTargets(TargetSnapshot);

    public IReadOnlyList<ObjectRef> TargetSnapshot
    {
        get => _targetSnapshot;
        init => _targetSnapshot = SkillCastValidation.CopyTargets(value);
    }

    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastRequestedTypeId);
}

/// <summary>Committed event for entering Validating.</summary>
public sealed record CastValidating(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastValidatingTypeId);
}

/// <summary>Committed event for entering Windup.</summary>
public sealed record CastWindupStarted(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastWindupStartedTypeId);
}

/// <summary>Committed event for entering Channeling.</summary>
public sealed record CastChannelingStarted(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastChannelingStartedTypeId);
}

/// <summary>
/// Committed event for the Released commit point: resources are committed and the typed release consequence is
/// published only after every reservation commit succeeded.
/// </summary>
public sealed record CastReleased(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    IReadOnlyList<ObjectRef> TargetSnapshot,
    SkillReleaseConsequence ReleaseConsequence,
    IReadOnlyList<ReservationToken> CommittedReservations)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    private readonly IReadOnlyList<ObjectRef> _targetSnapshot =
        SkillCastValidation.CopyTargets(TargetSnapshot);
    private readonly IReadOnlyList<ReservationToken> _committedReservations =
        SkillCastValidation.CopyReservations(CommittedReservations);

    public IReadOnlyList<ObjectRef> TargetSnapshot
    {
        get => _targetSnapshot;
        init => _targetSnapshot = SkillCastValidation.CopyTargets(value);
    }

    public IReadOnlyList<ReservationToken> CommittedReservations
    {
        get => _committedReservations;
        init => _committedReservations = SkillCastValidation.CopyReservations(value);
    }

    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastReleasedTypeId);
}

/// <summary>Committed event for entering Recovery.</summary>
public sealed record CastRecoveryStarted(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastRecoveryStartedTypeId);
}

/// <summary>Committed event for entering terminal Completed.</summary>
public sealed record CastCompleted(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastCompletedTypeId);
}

/// <summary>Committed event for entering terminal Interrupted.</summary>
public sealed record CastInterrupted(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    string Reason)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastInterruptedTypeId);
}

/// <summary>Committed event for entering terminal Cancelled.</summary>
public sealed record CastCancelled(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    string Reason)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastCancelledTypeId);
}

/// <summary>Committed event for entering terminal Failed.</summary>
public sealed record CastFailed(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    string Reason)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastFailedTypeId);
}

/// <summary>Committed event emitted after one reservation commit succeeded at the Released commit point.</summary>
public sealed record CastResourceCommitted(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    SkillResourceKindId ResourceKind,
    Fixed64 Amount,
    ReservationToken Token)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastResourceCommittedTypeId);
}

/// <summary>Committed event emitted after one uncommitted reservation was released on interruption/cancel/failure.</summary>
public sealed record CastResourceReleased(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    CastState State,
    long Tick,
    TimePoint? CompletionDue,
    long EventSequence,
    long PhaseOrdinal,
    CausalityId Causality,
    SkillResourceKindId ResourceKind,
    Fixed64 Amount,
    ReservationToken Token,
    string Reason)
    : SkillCastEvent(CastId, Caster, Skill, State, Tick, CompletionDue, EventSequence, PhaseOrdinal, Causality)
{
    public override EventTypeId TypeId => new(SkillCastEventSchemas.CastResourceReleasedTypeId);
}

/// <summary>Stable event type, payload schema, and schema version identities for committed skill cast events.</summary>
public static class SkillCastEventSchemas
{
    public const string CastRequestedTypeId = "gsr.skills.cast-requested";
    public const string CastValidatingTypeId = "gsr.skills.cast-validating";
    public const string CastWindupStartedTypeId = "gsr.skills.cast-windup-started";
    public const string CastChannelingStartedTypeId = "gsr.skills.cast-channeling-started";
    public const string CastReleasedTypeId = "gsr.skills.cast-released";
    public const string CastRecoveryStartedTypeId = "gsr.skills.cast-recovery-started";
    public const string CastCompletedTypeId = "gsr.skills.cast-completed";
    public const string CastInterruptedTypeId = "gsr.skills.cast-interrupted";
    public const string CastCancelledTypeId = "gsr.skills.cast-cancelled";
    public const string CastFailedTypeId = "gsr.skills.cast-failed";
    public const string CastResourceCommittedTypeId = "gsr.skills.resource-committed";
    public const string CastResourceReleasedTypeId = "gsr.skills.resource-released";

    public const int CastRequestedVersion = 1;
    public const int CastValidatingVersion = 1;
    public const int CastWindupStartedVersion = 1;
    public const int CastChannelingStartedVersion = 1;
    public const int CastReleasedVersion = 1;
    public const int CastRecoveryStartedVersion = 1;
    public const int CastCompletedVersion = 1;
    public const int CastInterruptedVersion = 1;
    public const int CastCancelledVersion = 1;
    public const int CastFailedVersion = 1;
    public const int CastResourceCommittedVersion = 1;
    public const int CastResourceReleasedVersion = 1;

    public static SchemaId CastRequestedSchema { get; } = new(CastRequestedTypeId);

    public static SchemaId CastValidatingSchema { get; } = new(CastValidatingTypeId);

    public static SchemaId CastWindupStartedSchema { get; } = new(CastWindupStartedTypeId);

    public static SchemaId CastChannelingStartedSchema { get; } = new(CastChannelingStartedTypeId);

    public static SchemaId CastReleasedSchema { get; } = new(CastReleasedTypeId);

    public static SchemaId CastRecoveryStartedSchema { get; } = new(CastRecoveryStartedTypeId);

    public static SchemaId CastCompletedSchema { get; } = new(CastCompletedTypeId);

    public static SchemaId CastInterruptedSchema { get; } = new(CastInterruptedTypeId);

    public static SchemaId CastCancelledSchema { get; } = new(CastCancelledTypeId);

    public static SchemaId CastFailedSchema { get; } = new(CastFailedTypeId);

    public static SchemaId CastResourceCommittedSchema { get; } = new(CastResourceCommittedTypeId);

    public static SchemaId CastResourceReleasedSchema { get; } = new(CastResourceReleasedTypeId);
}

/// <summary>Strongly typed batch of committed events buffered since the previous drain.</summary>
public sealed record SkillCastCommittedEvents(IReadOnlyList<ISkillCastEvent> Events);

/// <summary>Reads committed skill cast events without publishing directly to the event queue.</summary>
public interface ISkillCastEventSource
{
    /// <summary>Returns and clears committed events buffered since the previous drain.</summary>
    SkillCastCommittedEvents DrainCommittedEvents();
}

/// <summary>
/// Explicit cast state transition rules and phase policies. Automatic transitions follow
/// Requested → Validating → Windup/Channeling → Released → Recovery → Completed. Cancel is allowed only before
/// release (Requested/Validating/Windup/Channeling). Interrupt is allowed before release and during Recovery.
/// Failure is allowed from any non-terminal state except the transient Released commit point. Terminal states have
/// no outgoing transitions.
/// </summary>
public static class SkillCastTransitionRules
{
    public static bool IsDefined(CastState state)
    {
        return state is CastState.Requested
            or CastState.Validating
            or CastState.Windup
            or CastState.Channeling
            or CastState.Released
            or CastState.Recovery
            or CastState.Completed
            or CastState.Interrupted
            or CastState.Cancelled
            or CastState.Failed;
    }

    public static bool IsTerminal(CastState state)
    {
        return state is CastState.Completed
            or CastState.Interrupted
            or CastState.Cancelled
            or CastState.Failed;
    }

    public static bool IsTimedState(CastState state)
    {
        return state is CastState.Windup or CastState.Channeling or CastState.Recovery;
    }

    public static bool CanCancel(CastState state)
    {
        return state is CastState.Requested
            or CastState.Validating
            or CastState.Windup
            or CastState.Channeling;
    }

    public static bool CanInterrupt(CastState state)
    {
        return state is CastState.Requested
            or CastState.Validating
            or CastState.Windup
            or CastState.Channeling
            or CastState.Recovery;
    }

    public static bool CanFail(CastState state)
    {
        return state is CastState.Requested
            or CastState.Validating
            or CastState.Windup
            or CastState.Channeling
            or CastState.Recovery;
    }

    public static bool IsAllowedTransition(CastState from, CastState to)
    {
        if (!IsDefined(from) || !IsDefined(to) || IsTerminal(from))
        {
            return false;
        }

        return from switch
        {
            CastState.Requested => to == CastState.Validating ||
                to is CastState.Interrupted or CastState.Cancelled or CastState.Failed,
            CastState.Validating => to is CastState.Windup or CastState.Channeling or CastState.Released
                or CastState.Interrupted or CastState.Cancelled or CastState.Failed,
            CastState.Windup => to is CastState.Channeling or CastState.Released
                or CastState.Interrupted or CastState.Cancelled or CastState.Failed,
            CastState.Channeling => to is CastState.Released
                or CastState.Interrupted or CastState.Cancelled or CastState.Failed,
            CastState.Released => to is CastState.Recovery or CastState.Completed,
            CastState.Recovery => to is CastState.Completed or CastState.Interrupted or CastState.Failed,
            _ => false,
        };
    }

    public static Result<Unit> ValidateTransition(CastState from, CastState to)
    {
        if (!IsDefined(from) || !IsDefined(to))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Skill cast transition references an undefined state.",
                string.Create(CultureInfo.InvariantCulture, $"From={(byte)from}; To={(byte)to}.")));
        }

        if (IsTerminal(from))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Terminal skill cast state cannot transition.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"From={from}; To={to}.")));
        }

        if (!IsAllowedTransition(from, to))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Illegal skill cast state transition.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"From={from}; To={to}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>Persistence-stable state of one reservation owned by a cast.</summary>
public enum SkillReservationState : byte
{
    Reserved = 1,
    Committed = 2,
    Released = 3,
}

/// <summary>Persisted reservation record including deterministic idempotency keys and lifecycle state.</summary>
public sealed record SkillCastReservationSnapshot(
    SkillResourceKindId ResourceKind,
    Fixed64 Amount,
    ReservationToken Token,
    IdempotencyKey ReserveKey,
    IdempotencyKey CommitKey,
    IdempotencyKey ReleaseKey,
    SkillReservationState State);

/// <summary>Persisted cast entry including internal phase/timer/idempotency metadata not exposed by CastInstance.</summary>
public sealed record SkillCastSnapshotEntry(
    CastInstance Instance,
    CausalityId Causality,
    long PhaseOrdinal,
    long NextEventSequence,
    long TimerSequence,
    TimerId? ActiveTimerId,
    string? TerminalReason,
    bool ResourcesCommitted,
    bool ResourcesReleased,
    IReadOnlyList<SkillCastReservationSnapshot> Reservations);

/// <summary>Persisted idempotency fingerprint binding one causality to one cast and normalized request.</summary>
public sealed record SkillCastIdempotencyRecord(
    StableId CastId,
    ObjectRef Caster,
    DefinitionRef Skill,
    IReadOnlyList<ObjectRef> TargetSnapshot,
    CausalityId Causality);

/// <summary>Persisted active timer binding and remaining-time snapshot for one cast phase.</summary>
public sealed record SkillCastTimerSnapshot(
    TimerId TimerId,
    StableId CastId,
    CastState ExpectedState,
    long TimerSequence,
    TimePoint Due,
    long? RemainingUnits,
    TimerRecord Record);

/// <summary>Persisted monotonic time-domain watermark used to reject rolled-back logical time.</summary>
public sealed record SkillCastTimeWatermark(TimeDomainId Domain, long Units);

/// <summary>
/// Strongly typed persisted snapshot DTO for the skill cast state machine. Contains definitions pinned by the
/// snapshot, cast entries with full API-DOMAIN-002 fields plus metadata, idempotency records, active timer bindings
/// with remaining units, time watermarks, pending committed events, and derivation algorithm identities. Contains no
/// runtime handles, delegates, tasks, locks, threads, or wall-clock values.
/// </summary>
public sealed record SkillCastSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    string StableIdAlgorithmId,
    int StableIdAlgorithmVersion,
    string CastRequestDerivationId,
    int CastRequestDerivationVersion,
    IReadOnlyList<SkillDefinition> Definitions,
    IReadOnlyList<SkillCastSnapshotEntry> Casts,
    IReadOnlyList<SkillCastIdempotencyRecord> IdempotencyRecords,
    IReadOnlyList<SkillCastTimerSnapshot> Timers,
    IReadOnlyList<SkillCastTimeWatermark> TimeWatermarks,
    IReadOnlyList<ISkillCastEvent> PendingEvents);

internal static class SkillCastDerivation
{
    public const string CastRequestDerivationId = "gsr.skills.cast-request.sha256";
    public const int CastRequestDerivationVersion = 1;
    public const string CastIdNamespace = "gsr.skills.cast";
    public const string TimerIdNamespace = "gsr.skills.cast-timer";
    public const string ReserveOperation = "reserve";
    public const string CommitOperation = "commit";
    public const string ReleaseOperation = "release";

    private static readonly byte[] RequestDomainLabel = Encoding.ASCII.GetBytes("GSR-SKILL-CAST-REQUEST");
    private static readonly byte[] ReservationKeyDomainLabel = Encoding.ASCII.GetBytes("GSR-SKILL-RESERVATION-KEY");
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static Result<StableId> DeriveCastId(
        ObjectRef caster,
        DefinitionRef skill,
        IReadOnlyList<ObjectRef> targets,
        CausalityId causality)
    {
        if (caster.World.IsEmpty || caster.Id.IsEmpty || string.IsNullOrWhiteSpace(caster.Kind.Value))
        {
            return Result<StableId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Cast derivation caster reference is incomplete."));
        }

        if (causality.Value.IsEmpty)
        {
            return Result<StableId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Cast derivation causality identifier is empty."));
        }

        if (targets is null)
        {
            return Result<StableId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Cast derivation target list is null."));
        }

        ArrayBufferWriter<byte> writer = new();
        if (!TryAppend(writer, RequestDomainLabel, out GsrError encodeError) ||
            !TryAppendInt32(writer, CastRequestDerivationVersion, out encodeError) ||
            !TryAppendObjectRef(writer, caster, out encodeError) ||
            !TryAppendDefinitionRef(writer, skill, out encodeError) ||
            !TryAppendInt32(writer, targets.Count, out encodeError))
        {
            return Result<StableId>.Failure(encodeError);
        }

        for (int index = 0; index < targets.Count; index++)
        {
            if (!TryAppendObjectRef(writer, targets[index], out encodeError))
            {
                return Result<StableId>.Failure(encodeError);
            }
        }

        if (!TryAppendStableId(writer, causality.Value, out encodeError))
        {
            return Result<StableId>.Failure(encodeError);
        }

        byte[] digest = SHA256.HashData(writer.WrittenSpan);
        StableId parent = new(
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong))),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong))));
        if (parent.IsEmpty)
        {
            return Result<StableId>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Cast identifier digest produced an empty parent identifier."));
        }

        return StableIdDerivation.Derive(parent, CastIdNamespace, 0);
    }

    public static Result<TimerId> DeriveTimerId(StableId castId, ulong timerSequence)
    {
        if (castId.IsEmpty)
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer derivation cast identifier is empty."));
        }

        if (timerSequence == 0)
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer derivation sequence must be positive."));
        }

        Result<StableId> derived = StableIdDerivation.Derive(castId, TimerIdNamespace, timerSequence);
        return derived.IsSuccess
            ? Result<TimerId>.Success(new TimerId(derived.Value))
            : Result<TimerId>.Failure(derived.Error);
    }

    public static Result<IdempotencyKey> DeriveReservationKey(
        StableId castId,
        SkillResourceKindId resourceKind,
        Fixed64 amount,
        string operation)
    {
        if (castId.IsEmpty)
        {
            return Result<IdempotencyKey>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Reservation key derivation cast identifier is empty."));
        }

        if (!resourceKind.IsValid || amount.Raw <= 0 || !SkillCastValidation.IsValidIdentifier(operation))
        {
            return Result<IdempotencyKey>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Reservation key derivation inputs are invalid."));
        }

        ArrayBufferWriter<byte> writer = new();
        if (!TryAppend(writer, ReservationKeyDomainLabel, out GsrError encodeError) ||
            !TryAppendInt32(writer, 1, out encodeError) ||
            !TryAppendStableId(writer, castId, out encodeError) ||
            !TryAppendString(writer, resourceKind.Value, out encodeError) ||
            !TryAppendInt64(writer, amount.Raw, out encodeError) ||
            !TryAppendString(writer, operation, out encodeError))
        {
            return Result<IdempotencyKey>.Failure(encodeError);
        }

        byte[] digest = SHA256.HashData(writer.WrittenSpan);
        string key = string.Create(
            CultureInfo.InvariantCulture,
            $"gsr.skills.cast.{operation}:{Convert.ToHexStringLower(digest)}");
        return Result<IdempotencyKey>.Success(new IdempotencyKey(key));
    }

    private static bool TryAppendObjectRef(ArrayBufferWriter<byte> writer, ObjectRef reference, out GsrError error)
    {
        return TryAppendUInt64(writer, reference.World.High, out error) &&
            TryAppendUInt64(writer, reference.World.Low, out error) &&
            TryAppendString(writer, reference.Kind.Value, out error) &&
            TryAppendStableId(writer, reference.Id, out error);
    }

    private static bool TryAppendDefinitionRef(
        ArrayBufferWriter<byte> writer,
        DefinitionRef reference,
        out GsrError error)
    {
        return TryAppendString(writer, reference.Id.Namespace, out error) &&
            TryAppendString(writer, reference.Id.Name, out error) &&
            TryAppendInt32(writer, reference.Version.Major, out error) &&
            TryAppendInt32(writer, reference.Version.Minor, out error) &&
            TryAppendInt32(writer, reference.Version.Patch, out error) &&
            TryAppendString(writer, reference.ContentHash, out error);
    }

    private static bool TryAppendStableId(ArrayBufferWriter<byte> writer, StableId id, out GsrError error)
    {
        return TryAppendUInt64(writer, id.High, out error) && TryAppendUInt64(writer, id.Low, out error);
    }

    private static bool TryAppendString(ArrayBufferWriter<byte> writer, string? value, out GsrError error)
    {
        if (value is null)
        {
            error = new GsrError(ErrorCode.InvalidArgument, "Canonical encoding received a null string.");
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(value);
        }
        catch (EncoderFallbackException)
        {
            error = new GsrError(
                ErrorCode.InvalidArgument,
                "Canonical encoding string is not valid UTF-16.");
            return false;
        }

        if (!TryAppendInt32(writer, bytes.Length, out error))
        {
            return false;
        }

        return TryAppend(writer, bytes, out error);
    }

    private static bool TryAppendInt32(ArrayBufferWriter<byte> writer, int value, out GsrError error)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        return TryAppend(writer, buffer, out error);
    }

    private static bool TryAppendInt64(ArrayBufferWriter<byte> writer, long value, out GsrError error)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        return TryAppend(writer, buffer, out error);
    }

    private static bool TryAppendUInt64(ArrayBufferWriter<byte> writer, ulong value, out GsrError error)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        return TryAppend(writer, buffer, out error);
    }

    private static bool TryAppend(ArrayBufferWriter<byte> writer, ReadOnlySpan<byte> bytes, out GsrError error)
    {
        try
        {
            bytes.CopyTo(writer.GetSpan(bytes.Length));
            writer.Advance(bytes.Length);
            error = default;
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            error = new GsrError(
                ErrorCode.InternalError,
                "Canonical encoding failed.",
                $"{exception.GetType().Name}: {exception.Message}");
            return false;
        }
    }
}
