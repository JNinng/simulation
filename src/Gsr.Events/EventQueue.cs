using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;

namespace Gsr.Events.Runtime;

/// <summary>
/// Hard-bounded single-writer pending event queue implementing both dequeue and prepare-time publication
/// reservation ports. Capacity includes pending events plus active lease reservations. Sequence values are
/// allocated deterministically from a monotonic high-water mark and never reused within the queue epoch.
/// <para>
/// Ordering is the deterministic tuple
/// <c>(SimulationTick, CausalRound, EventClassOrder, PriorityDescending, CausalDepth, SourceStableId,
/// Sequence, EventId)</c>; a null source uses the non-empty system source identifier supplied at construction.
/// Events for a future causal round are retained until a dispatch for that round is requested.
/// </para>
/// </summary>
public sealed class BoundedEventQueue : IEventQueue, IEventPublicationPort
{
    private const ulong MaxSequenceCount = (ulong)uint.MaxValue + 1UL;

    private readonly object _gate = new();
    private readonly int _capacity;
    private readonly StableId _systemSourceId;
    private readonly EventSchemaRegistry? _schemaRegistry;
    private readonly SortedSet<QueuedEvent> _events;
    private readonly HashSet<EventId> _pendingIds = new();
    private ulong _nextSequence;
    private int _reservedSlots;

    /// <param name="capacity">Maximum pending plus reserved event count; must be positive.</param>
    /// <param name="systemSourceId">Non-empty source identity used to order envelopes whose source is null.</param>
    /// <param name="schemaRegistry">
    /// Optional metadata source used to resolve event class order and priority during publication. Unregistered
    /// event types keep deterministic zero metadata so optional unknown payloads can pass through.
    /// </param>
    public BoundedEventQueue(int capacity, StableId systemSourceId, EventSchemaRegistry? schemaRegistry = null)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Event queue capacity must be positive.");
        }

        if (systemSourceId.IsEmpty)
        {
            throw new ArgumentException("System source identifier must not be empty.", nameof(systemSourceId));
        }

        _capacity = capacity;
        _systemSourceId = systemSourceId;
        _schemaRegistry = schemaRegistry;
        _events = new SortedSet<QueuedEvent>(new QueuedEventComparer(systemSourceId));
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _events.Count;
            }
        }
    }

    /// <summary>
    /// Causal round captured with this queue at the most recent snapshot restore, or zero for a freshly
    /// constructed queue. Dispatch eligibility is still controlled explicitly by <see cref="DequeueBatch"/>.
    /// </summary>
    public ushort CurrentCausalRound { get; private set; }

    /// <summary>
    /// Reserves hard capacity and deterministic sequence values for a publication batch. The reservation stays
    /// active until its exact event batch is published or the lease is released.
    /// </summary>
    public Result<IEventCapacityReservation> ReserveCapacity(int eventCount, ushort causalRound)
    {
        if (eventCount < 0)
        {
            return Result<IEventCapacityReservation>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event count cannot be negative."));
        }

        lock (_gate)
        {
            if ((long)_events.Count + _reservedSlots + eventCount > _capacity)
            {
                return Result<IEventCapacityReservation>.Failure(new GsrError(
                    ErrorCode.QueueCapacityExceeded,
                    "Gameplay event queue hard capacity reached."));
            }

            if (_nextSequence > MaxSequenceCount ||
                (ulong)eventCount > MaxSequenceCount - _nextSequence)
            {
                return Result<IEventCapacityReservation>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Event sequence exhausted for the current queue epoch."));
            }

            uint[] sequences = new uint[eventCount];
            for (int index = 0; index < eventCount; index++)
            {
                sequences[index] = checked((uint)_nextSequence);
                _nextSequence++;
            }

            _reservedSlots += eventCount;
            return Result<IEventCapacityReservation>.Success(
                new QueueReservation(this, Array.AsReadOnly(sequences), causalRound));
        }
    }

    /// <summary>
    /// Atomically removes at most <paramref name="maxCount"/> events eligible for <paramref name="causalRound"/>
    /// in deterministic order. Events assigned to later causal rounds remain queued.
    /// </summary>
    public IReadOnlyList<EventEnvelope> DequeueBatch(int maxCount, ushort causalRound)
    {
        if (maxCount <= 0)
        {
            return Array.Empty<EventEnvelope>();
        }

        lock (_gate)
        {
            List<EventEnvelope> result = new(Math.Min(maxCount, _events.Count));
            while (result.Count < maxCount && _events.Count > 0)
            {
                QueuedEvent first = _events.Min!;
                if (first.CausalRound > causalRound)
                {
                    break;
                }

                _events.Remove(first);
                _pendingIds.Remove(first.Envelope.Id);
                result.Add(first.Envelope);
            }

            return result.Count == 0
                ? Array.Empty<EventEnvelope>()
                : Array.AsReadOnly(result.ToArray());
        }
    }

    /// <summary>
    /// Exports all pending events, the sequence high-water mark (next sequence to allocate), and the supplied
    /// current causal round for persistence/restore. Active reservations must be released or published first.
    /// </summary>
    public Result<EventQueueSnapshot> ExportSnapshot(ushort causalRound)
    {
        lock (_gate)
        {
            if (_reservedSlots > 0)
            {
                return Result<EventQueueSnapshot>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Event queue has active capacity reservations and cannot be snapshotted."));
            }

            List<QueuedEventSnapshot> pending = new(_events.Count);
            foreach (QueuedEvent queued in _events)
            {
                EventEnvelope envelope = queued.Envelope;
                pending.Add(new QueuedEventSnapshot(
                    envelope.Id,
                    envelope.Type,
                    envelope.World,
                    envelope.SimulationTick,
                    envelope.TimeDomain,
                    envelope.DomainTimestamp,
                    envelope.Source,
                    envelope.Causality,
                    envelope.ParentEvent,
                    envelope.CausalDepth,
                    envelope.Sequence,
                    envelope.Schema,
                    envelope.SchemaVersion,
                    envelope.Payload,
                    queued.CausalRound,
                    queued.EventClassOrder,
                    queued.Priority));
            }

            return Result<EventQueueSnapshot>.Success(new EventQueueSnapshot(
                _capacity,
                _systemSourceId,
                _nextSequence,
                causalRound,
                Array.AsReadOnly(pending.ToArray())));
        }
    }

    /// <summary>
    /// Reconstructs a queue from a previously exported snapshot, preserving pending events, their ordering
    /// metadata, pending identity set, and sequence high-water mark.
    /// </summary>
    public static Result<BoundedEventQueue> Restore(
        EventQueueSnapshot snapshot,
        EventSchemaRegistry? schemaRegistry = null)
    {
        if (snapshot is null)
        {
            return Result<BoundedEventQueue>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event queue snapshot is null."));
        }

        if (snapshot.Capacity <= 0)
        {
            return Result<BoundedEventQueue>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Event queue snapshot has an invalid capacity."));
        }

        if (snapshot.SystemSourceId.IsEmpty)
        {
            return Result<BoundedEventQueue>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Event queue snapshot has an empty system source identifier."));
        }

        if (snapshot.NextSequence > MaxSequenceCount)
        {
            return Result<BoundedEventQueue>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Event queue snapshot sequence high-water mark exceeds the queue epoch limit."));
        }

        if (snapshot.PendingEvents is null)
        {
            return Result<BoundedEventQueue>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Event queue snapshot pending event list is null."));
        }

        if (snapshot.PendingEvents.Count > snapshot.Capacity)
        {
            return Result<BoundedEventQueue>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Event queue snapshot pending event count exceeds capacity."));
        }

        BoundedEventQueue queue = new(snapshot.Capacity, snapshot.SystemSourceId, schemaRegistry);
        queue._nextSequence = snapshot.NextSequence;
        queue.CurrentCausalRound = snapshot.CurrentCausalRound;
        HashSet<EventId> seenIds = new();
        HashSet<uint> seenSequences = new();
        foreach (QueuedEventSnapshot? item in snapshot.PendingEvents)
        {
            if (item is null)
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot contains a null pending event."));
            }

            if (item.Id.Value.IsEmpty || string.IsNullOrWhiteSpace(item.Type.Value))
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot pending event has an empty identity or type."));
            }

            if (item.EventClassOrder < 0)
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot pending event has a negative class order."));
            }

            if ((ulong)item.Sequence >= snapshot.NextSequence)
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot pending event sequence is not below the high-water mark."));
            }

            if (!seenIds.Add(item.Id))
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot contains duplicate EventId values."));
            }

            if (!seenSequences.Add(item.Sequence))
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot contains duplicate sequence values."));
            }

            QueuedEvent queued = new(
                item.ToEnvelope(),
                item.CausalRound,
                item.EventClassOrder,
                item.Priority);
            if (!queue._events.Add(queued))
            {
                return Result<BoundedEventQueue>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Event queue snapshot contains a duplicate event order key."));
            }

            queue._pendingIds.Add(item.Id);
        }

        return Result<BoundedEventQueue>.Success(queue);
    }

    private Result<Unit> Publish(QueueReservation lease, IReadOnlyList<EventEnvelope> envelopes)
    {
        lock (_gate)
        {
            if (!lease.IsActive || !ReferenceEquals(lease.Owner, this))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Event capacity lease is not active."));
            }

            if (envelopes is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Published event list is null."));
            }

            if (envelopes.Count != lease.ReservedSequences.Count)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Published event count differs from reserved count."));
            }

            HashSet<EventId> batchIds = new();
            List<QueuedEvent> batch = new(envelopes.Count);
            for (int index = 0; index < envelopes.Count; index++)
            {
                EventEnvelope? envelope = envelopes[index];
                if (envelope is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Published event batch contains a null envelope."));
                }

                if (envelope.Id.Value.IsEmpty)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Event identifier is empty."));
                }

                if (string.IsNullOrWhiteSpace(envelope.Type.Value))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Event type identifier is empty."));
                }

                if (_pendingIds.Contains(envelope.Id) || !batchIds.Add(envelope.Id))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Duplicate EventId in pending queue or batch.",
                        $"EventId '{envelope.Id.Value.High}:{envelope.Id.Value.Low}' is already pending."));
                }

                (int eventClassOrder, int priority) = ResolveOrderMetadata(envelope);
                uint sequence = lease.ReservedSequences[index];
                EventEnvelope withSequence = envelope with { Sequence = sequence };
                batch.Add(new QueuedEvent(withSequence, lease.CausalRound, eventClassOrder, priority));
            }

            SortedSet<QueuedEvent> batchSet = new(_events.Comparer);
            foreach (QueuedEvent item in batch)
            {
                if (_events.Contains(item) || !batchSet.Add(item))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Event order key collision."));
                }
            }

            foreach (QueuedEvent item in batch)
            {
                _events.Add(item);
                _pendingIds.Add(item.Envelope.Id);
            }

            _reservedSlots -= lease.ReservedSequences.Count;
            lease.MarkCompleted();
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private Result<Unit> Release(QueueReservation lease)
    {
        lock (_gate)
        {
            if (!lease.IsActive)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (!ReferenceEquals(lease.Owner, this))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Event capacity lease belongs to another queue."));
            }

            _reservedSlots -= lease.ReservedSequences.Count;
            lease.MarkCompleted();
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private (int EventClassOrder, int Priority) ResolveOrderMetadata(EventEnvelope envelope)
    {
        if (_schemaRegistry is null)
        {
            return (0, 0);
        }

        Result<EventTypeDescriptor> resolved = _schemaRegistry.Resolve(envelope.Type, envelope.SchemaVersion);
        if (!resolved.IsSuccess)
        {
            return (0, 0);
        }

        return (resolved.Value.EventClassOrder, resolved.Value.Priority);
    }

    private sealed record QueuedEvent(
        EventEnvelope Envelope,
        ushort CausalRound,
        int EventClassOrder,
        int Priority);

    private sealed class QueuedEventComparer : IComparer<QueuedEvent>
    {
        private readonly StableId _systemSourceId;

        public QueuedEventComparer(StableId systemSourceId)
        {
            _systemSourceId = systemSourceId;
        }

        public int Compare(QueuedEvent? x, QueuedEvent? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int comparison = x.Envelope.SimulationTick.CompareTo(y.Envelope.SimulationTick);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.CausalRound.CompareTo(y.CausalRound);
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

            comparison = x.Envelope.CausalDepth.CompareTo(y.Envelope.CausalDepth);
            if (comparison != 0)
            {
                return comparison;
            }

            StableId xSource = x.Envelope.Source?.Id ?? _systemSourceId;
            StableId ySource = y.Envelope.Source?.Id ?? _systemSourceId;
            comparison = xSource.CompareTo(ySource);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.Envelope.Sequence.CompareTo(y.Envelope.Sequence);
            if (comparison != 0)
            {
                return comparison;
            }

            return x.Envelope.Id.CompareTo(y.Envelope.Id);
        }
    }

    private sealed class QueueReservation : IEventCapacityReservation
    {
        private bool _active = true;

        public QueueReservation(
            BoundedEventQueue owner,
            IReadOnlyList<uint> reservedSequences,
            ushort causalRound)
        {
            Owner = owner;
            ReservedSequences = reservedSequences;
            CausalRound = causalRound;
        }

        public BoundedEventQueue Owner { get; }

        public ushort CausalRound { get; }

        public IReadOnlyList<uint> ReservedSequences { get; }

        public bool IsActive => _active;

        public Result<Unit> Publish(IReadOnlyList<EventEnvelope> events) => Owner.Publish(this, events);

        public Result<Unit> Release() => Owner.Release(this);

        public void Dispose()
        {
            _ = Release();
        }

        public void MarkCompleted()
        {
            _active = false;
        }
    }
}

/// <summary>
/// Persistent snapshot of one pending event, including its queue-level causal round and ordering metadata.
/// </summary>
public sealed record QueuedEventSnapshot(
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
    ReadOnlyMemory<byte> Payload,
    ushort CausalRound,
    int EventClassOrder,
    int Priority)
{
    /// <summary>Reconstructs the immutable envelope represented by this snapshot entry.</summary>
    public EventEnvelope ToEnvelope()
    {
        return new EventEnvelope(
            Id,
            Type,
            World,
            SimulationTick,
            TimeDomain,
            DomainTimestamp,
            Source,
            Causality,
            ParentEvent,
            CausalDepth,
            Sequence,
            Schema,
            SchemaVersion,
            Payload);
    }
}

/// <summary>
/// Persistent snapshot of a bounded queue: pending events in queue order, capacity, system source identity,
/// sequence high-water mark (next sequence to allocate), and the current causal round at snapshot time.
/// </summary>
public sealed record EventQueueSnapshot(
    int Capacity,
    StableId SystemSourceId,
    ulong NextSequence,
    ushort CurrentCausalRound,
    IReadOnlyList<QueuedEventSnapshot> PendingEvents);
