using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Events.Contracts;

/// <summary>
/// Immutable committed fact. <see cref="Payload"/> carries only schema-versioned opaque bytes and must not be
/// mutated by callers.
/// </summary>
public sealed record EventEnvelope(
    EventId Id,
    EventTypeId Type,
    WorldId World,
    long SimulationTick,
    TimeDomainId TimeDomain,
    long DomainTimestamp,
    ObjectRef? Source,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth,
    uint Sequence,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload);

/// <summary>
/// Deterministic event ordering key. Fields are compared in the fixed order
/// <c>(DueTick, EventClassOrder, PriorityDescending, CausalDepth, SourceStableId, Sequence, EventId)</c>
/// using numeric and ordinal comparisons only.
/// </summary>
public readonly record struct EventOrderKey(
    long DueTick,
    int EventClassOrder,
    int Priority,
    ushort CausalDepth,
    StableId SourceStableId,
    uint Sequence,
    EventId EventId) : IComparable<EventOrderKey>
{
    public int CompareTo(EventOrderKey other) => EventOrderKeyComparer.Instance.Compare(this, other);
}

/// <summary>
/// Deterministic comparer for <see cref="EventOrderKey"/>. <c>DueTick</c>, <c>EventClassOrder</c>,
/// <c>CausalDepth</c> and <c>Sequence</c> ascend; <c>Priority</c> descends; <c>StableId</c> and
/// <see cref="EventId"/> use their high-then-low numeric identity order.
/// </summary>
public sealed class EventOrderKeyComparer : IComparer<EventOrderKey>
{
    public static EventOrderKeyComparer Instance { get; } = new();

    private EventOrderKeyComparer()
    {
    }

    public int Compare(EventOrderKey x, EventOrderKey y)
    {
        int comparison = x.DueTick.CompareTo(y.DueTick);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.EventClassOrder.CompareTo(y.EventClassOrder);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = y.Priority.CompareTo(x.Priority);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.CausalDepth.CompareTo(y.CausalDepth);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.SourceStableId.CompareTo(y.SourceStableId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.Sequence.CompareTo(y.Sequence);
        if (comparison != 0)
        {
            return comparison;
        }

        return x.EventId.CompareTo(y.EventId);
    }
}

/// <summary>
/// Immutable context supplied to one event handler invocation. <see cref="CausalRound"/> is the current
/// tick-local causal round (0..7); <see cref="RemainingCommandBudget"/> is the budget available before this
/// handler adds proposals to its output sink.
/// </summary>
public sealed record EventHandlingContext(
    WorldId WorldId,
    long Tick,
    EventId EventId,
    TimeDomainId TimeDomain,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth,
    ushort CausalRound,
    int RemainingCommandBudget);

/// <summary>
/// Marker and stable type identity implemented by typed event payloads decoded from an
/// <see cref="EventEnvelope"/>.
/// </summary>
public interface IGameEvent
{
    EventTypeId TypeId { get; }
}

/// <summary>
/// Typed event handler port. Handlers read the decoded immutable event and context and may only propose typed
/// commands through <see cref="ICommandProposalSink"/>; they never receive commit authority or mutable world
/// state. The type parameter is invariant because <c>in TEvent</c> parameters cannot be combined with
/// contravariant type parameters (CS1961); the parameter itself remains by-ref readonly as required by API-EVT-001.
/// </summary>
public interface IEventHandler<TEvent> where TEvent : IGameEvent
{
    Result<Unit> Handle(in TEvent gameEvent, in EventHandlingContext context, ICommandProposalSink output);
}

/// <summary>
/// Strongly typed payload decoder for one event type/schema version. Implementations must return a typed failure
/// rather than throwing for malformed or unsupported payload bytes.
/// </summary>
public interface IEventPayloadReader<TEvent> where TEvent : IGameEvent
{
    Result<TEvent> Read(ReadOnlyMemory<byte> payload);
}

/// <summary>
/// Delivery/handling requirement of a registered event type. Critical and Required failures make a dispatch
/// round fail; Optional and Telemetry failures are isolated and reported in diagnostics.
/// </summary>
public enum EventRequirement : byte
{
    Optional = 1,
    Required = 2,
    Critical = 3,
    Telemetry = 4,
}

/// <summary>
/// Registered metadata for one event type and payload schema version. <see cref="EventClassOrder"/> and
/// <see cref="Priority"/> participate in ordering; <see cref="PayloadSchema"/> must match the envelope schema.
/// </summary>
public sealed record EventTypeDescriptor(
    EventTypeId TypeId,
    int SchemaVersion,
    SchemaId PayloadSchema,
    int EventClassOrder,
    int Priority,
    EventRequirement Requirement);

/// <summary>
/// Public subscription descriptor. Subscribers are ordered ascending by <see cref="SubscriberId"/> (and then
/// schema version) within an event type.
/// </summary>
public sealed record EventSubscriptionDescriptor(
    EventTypeId TypeId,
    int SchemaVersion,
    StableId SubscriberId);

/// <summary>
/// Capacity lease for one event publication batch. Reserved sequences are assigned deterministically when the
/// lease is created; <see cref="Publish"/> must receive exactly <see cref="ReservedSequences"/> count events and
/// succeeds atomically, while <see cref="Release"/> is idempotent and frees the reserved slots.
/// </summary>
public interface IEventCapacityReservation : IDisposable
{
    ushort CausalRound { get; }

    IReadOnlyList<uint> ReservedSequences { get; }

    Result<Unit> Publish(IReadOnlyList<EventEnvelope> events);

    Result<Unit> Release();
}

/// <summary>
/// Reservation port injected only into the single logical commit coordinator. It reserves hard capacity and
/// deterministic sequence values during transaction prepare; publishing happens only after commit.
/// </summary>
public interface IEventPublicationPort
{
    Result<IEventCapacityReservation> ReserveCapacity(int eventCount, ushort causalRound);
}

/// <summary>
/// Single-writer pending event queue. Dequeue removes at most <c>maxCount</c> eligible events ordered by the
/// queue's deterministic order key without dropping gameplay events silently.
/// </summary>
public interface IEventQueue
{
    IReadOnlyList<EventEnvelope> DequeueBatch(int maxCount, ushort causalRound);

    int Count { get; }
}

/// <summary>
/// Tick-local causal event dispatcher. Each call processes at most one bounded batch of events for the supplied
/// causal round and returns typed diagnostics and command proposals.
/// </summary>
public interface IEventDispatcher
{
    DispatchResult DispatchRound(long tick, ushort causalRound, int maxEvents);
}

/// <summary>
/// Typed classification of one dispatch diagnostic.
/// </summary>
public enum EventDispatchFailureKind : byte
{
    CausalRoundExceeded = 1,
    InvalidMaxEvents = 2,
    ReentrantDispatch = 3,
    QueueInvariantViolation = 4,
    UnknownRequiredEvent = 5,
    MissingRequiredHandler = 6,
    SchemaMismatch = 7,
    PayloadDecodeFailed = 8,
    HandlerReturnedFailure = 9,
    HandlerException = 10,
    ProposalRejected = 11,
}

/// <summary>
/// Typed diagnostic for one isolated dispatch failure. Dispatch-level failures (for example invalid causal
/// round or reentrancy) leave the event identifier fields null and the requirement null.
/// </summary>
public sealed record EventDispatchFailure(
    EventDispatchFailureKind Kind,
    EventRequirement? Requirement,
    EventId? EventId,
    EventTypeId? TypeId,
    StableId? SubscriberId,
    GsrError Error);

/// <summary>
/// Result of one <see cref="IEventDispatcher.DispatchRound"/> call. <see cref="IsSuccess"/> is false when the
/// call itself is invalid, or when any Required/Critical event fails; Optional/Telemetry faults are isolated
/// but still recorded in <see cref="Failures"/>. <see cref="CommandProposals"/> contains only proposals from
/// handlers that completed successfully, ordered by event order and then subscriber order.
/// </summary>
public sealed record DispatchResult(
    long Tick,
    ushort CausalRound,
    bool IsSuccess,
    ErrorCode ErrorCode,
    string? ErrorMessage,
    int DispatchedEventCount,
    int HandlerInvocationCount,
    IReadOnlyList<EventEnvelope> PassThroughEvents,
    IReadOnlyList<ICommand> CommandProposals,
    IReadOnlyList<EventDispatchFailure> Failures);
