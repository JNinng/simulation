using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventQueueSnapshotTests
{
    [Fact]
    public void BoundedEventQueue_ExportSnapshot_CapturesPendingEventsHighWaterRoundAndMetadata()
    {
        EventTypeId typeA = new("gsr.test.a");
        EventTypeId typeB = new("gsr.test.b");
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(typeA, eventClassOrder: 2, priority: 5));
        EventTestData.Register(registry, EventTestData.Descriptor(typeB, eventClassOrder: 1, priority: -1));
        BoundedEventQueue queue = new(8, EventTestData.SystemSource, registry);
        EventEnvelope eventA = EventTestData.Envelope(
            10,
            type: typeA,
            simulationTick: 10,
            causalDepth: 2,
            source: EventTestData.Source(5),
            parentEvent: EventTestData.EventId(9),
            domainTimestamp: 77,
            payload: new byte[] { 4, 5 });
        EventEnvelope eventB = EventTestData.Envelope(
            20,
            type: typeB,
            simulationTick: 10,
            source: EventTestData.Source(3),
            payload: new byte[] { 6 });
        EventEnvelope eventC = EventTestData.Envelope(30, type: typeA, simulationTick: 10);
        EventTestData.Publish(queue, 0, eventA, eventB);
        EventTestData.Publish(queue, 1, eventC);

        Result<EventQueueSnapshot> exported = queue.ExportSnapshot(1);

        Assert.True(exported.IsSuccess);
        EventQueueSnapshot snapshot = exported.Value;
        Assert.Equal(8, snapshot.Capacity);
        Assert.Equal(EventTestData.SystemSource, snapshot.SystemSourceId);
        Assert.Equal(3UL, snapshot.NextSequence);
        Assert.Equal((ushort)1, snapshot.CurrentCausalRound);
        Assert.Equal(3, snapshot.PendingEvents.Count);
        Assert.Equal(new ulong[] { 20, 10, 30 }, PendingIdLows(snapshot));

        QueuedEventSnapshot first = snapshot.PendingEvents[0];
        Assert.Equal(eventB.Id, first.Id);
        Assert.Equal(typeB, first.Type);
        Assert.Equal(EventTestData.World, first.World);
        Assert.Equal(10, first.SimulationTick);
        Assert.Equal(EventTestData.TimeDomain, first.TimeDomain);
        Assert.Equal(0, first.DomainTimestamp);
        Assert.Equal(EventTestData.Source(3), first.Source);
        Assert.Equal(EventTestData.Causality, first.Causality);
        Assert.Null(first.ParentEvent);
        Assert.Equal((ushort)0, first.CausalDepth);
        Assert.Equal((uint)1, first.Sequence);
        Assert.Equal(EventTestData.DefaultSchema, first.Schema);
        Assert.Equal(1, first.SchemaVersion);
        Assert.Equal(new byte[] { 6 }, first.Payload.ToArray());
        Assert.Equal((ushort)0, first.CausalRound);
        Assert.Equal(1, first.EventClassOrder);
        Assert.Equal(-1, first.Priority);

        QueuedEventSnapshot second = snapshot.PendingEvents[1];
        Assert.Equal(eventA.Id, second.Id);
        Assert.Equal(EventTestData.Source(5), second.Source);
        Assert.Equal(EventTestData.EventId(9), second.ParentEvent);
        Assert.Equal((ushort)2, second.CausalDepth);
        Assert.Equal(77, second.DomainTimestamp);
        Assert.Equal(new byte[] { 4, 5 }, second.Payload.ToArray());
        Assert.Equal((uint)0, second.Sequence);

        QueuedEventSnapshot third = snapshot.PendingEvents[2];
        Assert.Equal(eventC.Id, third.Id);
        Assert.Equal((ushort)1, third.CausalRound);
        Assert.Equal((uint)2, third.Sequence);
    }

    [Fact]
    public void BoundedEventQueue_Restore_PreservesOrderAndDequeueBehaviorAcrossRounds()
    {
        EventTypeId typeA = new("gsr.test.a");
        EventTypeId typeB = new("gsr.test.b");
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(typeA, eventClassOrder: 2, priority: 5));
        EventTestData.Register(registry, EventTestData.Descriptor(typeB, eventClassOrder: 1, priority: -1));
        BoundedEventQueue original = new(8, EventTestData.SystemSource, registry);
        EventTestData.Publish(
            original,
            0,
            EventTestData.Envelope(1, type: typeA, payload: new byte[] { 1 }),
            EventTestData.Envelope(2, type: typeB, payload: new byte[] { 2 }));
        EventTestData.Publish(original, 1, EventTestData.Envelope(3, type: typeA, payload: new byte[] { 3 }));
        EventQueueSnapshot snapshot = original.ExportSnapshot(1).Value;

        Result<BoundedEventQueue> restoredResult = BoundedEventQueue.Restore(snapshot);
        BoundedEventQueue restored = restoredResult.Value;

        Assert.True(restoredResult.IsSuccess);
        Assert.Equal(snapshot.PendingEvents.Count, restored.Count);
        Assert.Equal(snapshot.CurrentCausalRound, restored.CurrentCausalRound);
        IReadOnlyList<EventEnvelope> originalRoundZero = original.DequeueBatch(10, 0);
        IReadOnlyList<EventEnvelope> restoredRoundZero = restored.DequeueBatch(10, 0);
        IReadOnlyList<EventEnvelope> originalRoundOne = original.DequeueBatch(10, 1);
        IReadOnlyList<EventEnvelope> restoredRoundOne = restored.DequeueBatch(10, 1);

        Assert.Equal(EventTestData.EventIdLows(originalRoundZero), EventTestData.EventIdLows(restoredRoundZero));
        Assert.Equal(EventTestData.EventIdLows(originalRoundOne), EventTestData.EventIdLows(restoredRoundOne));
        Assert.Equal(new ulong[] { 2, 1 }, EventTestData.EventIdLows(restoredRoundZero));
        Assert.Equal(new ulong[] { 3 }, EventTestData.EventIdLows(restoredRoundOne));
        Assert.Equal(
            restoredRoundZero.Select(envelope => envelope.Sequence).ToArray(),
            originalRoundZero.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(new byte[] { 2 }, restoredRoundZero[0].Payload.ToArray());
        Assert.Equal(new byte[] { 1 }, restoredRoundZero[1].Payload.ToArray());
        Assert.Equal(new byte[] { 3 }, restoredRoundOne[0].Payload.ToArray());
        Assert.Equal(0, restored.Count);
    }

    [Fact]
    public void BoundedEventQueue_Restore_ContinuesSequenceHighWaterMark()
    {
        BoundedEventQueue original = new(4, EventTestData.SystemSource);
        EventTestData.Publish(original, 0, EventTestData.Envelope(1), EventTestData.Envelope(2));
        EventQueueSnapshot snapshot = original.ExportSnapshot(0).Value;
        BoundedEventQueue restored = BoundedEventQueue.Restore(snapshot).Value;

        using IEventCapacityReservation lease = EventTestData.Reserve(restored, 1);
        Result<Unit> publish = lease.Publish(new[] { EventTestData.Envelope(3) });

        Assert.True(publish.IsSuccess);
        Assert.Equal(new uint[] { 2 }, lease.ReservedSequences.ToArray());
        IReadOnlyList<EventEnvelope> dequeued = restored.DequeueBatch(10, 0);
        Assert.Equal(new ulong[] { 1, 2, 3 }, EventTestData.EventIdLows(dequeued));
        Assert.Equal(new uint[] { 0, 1, 2 }, dequeued.Select(envelope => envelope.Sequence).ToArray());
    }

    [Fact]
    public void BoundedEventQueue_Restore_PreservesPendingEventIdDeduplication()
    {
        BoundedEventQueue original = new(4, EventTestData.SystemSource);
        EventTestData.Publish(original, 0, EventTestData.Envelope(1));
        BoundedEventQueue restored = BoundedEventQueue.Restore(original.ExportSnapshot(0).Value).Value;
        using IEventCapacityReservation lease = EventTestData.Reserve(restored, 1);

        Result<Unit> duplicate = lease.Publish(new[] { EventTestData.Envelope(1) });

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
        Assert.Equal(1, restored.Count);
    }

    [Fact]
    public void BoundedEventQueue_ExportSnapshot_ActiveReservation_ReturnsInvalidState()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);

        Result<EventQueueSnapshot> activeReservation = queue.ExportSnapshot(0);
        Assert.False(activeReservation.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, activeReservation.Error.Code);

        Assert.True(lease.Release().IsSuccess);
        Assert.True(queue.ExportSnapshot(0).IsSuccess);
    }

    [Fact]
    public void BoundedEventQueue_Restore_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<BoundedEventQueue> result = BoundedEventQueue.Restore(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData("capacity")]
    [InlineData("empty-source")]
    [InlineData("next-sequence-too-large")]
    [InlineData("null-pending-list")]
    [InlineData("more-events-than-capacity")]
    [InlineData("null-event")]
    [InlineData("empty-id")]
    [InlineData("empty-type")]
    [InlineData("negative-class-order")]
    [InlineData("sequence-not-below-high-water")]
    [InlineData("duplicate-id")]
    [InlineData("duplicate-sequence")]
    public void BoundedEventQueue_Restore_InvalidSnapshot_ReturnsCorruptData(string scenario)
    {
        EventQueueSnapshot snapshot = InvalidSnapshot(scenario);

        Result<BoundedEventQueue> result = BoundedEventQueue.Restore(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    private static EventQueueSnapshot InvalidSnapshot(string scenario)
    {
        QueuedEventSnapshot first = Pending(1, 0);
        QueuedEventSnapshot second = Pending(2, 1);
        return scenario switch
        {
            "capacity" => new EventQueueSnapshot(0, EventTestData.SystemSource, 2, 0, Array.Empty<QueuedEventSnapshot>()),
            "empty-source" => new EventQueueSnapshot(4, default, 2, 0, Array.Empty<QueuedEventSnapshot>()),
            "next-sequence-too-large" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                (ulong)uint.MaxValue + 2UL,
                0,
                Array.Empty<QueuedEventSnapshot>()),
            "null-pending-list" => new EventQueueSnapshot(4, EventTestData.SystemSource, 2, 0, null!),
            "more-events-than-capacity" => new EventQueueSnapshot(
                1,
                EventTestData.SystemSource,
                2,
                0,
                new[] { first, second }),
            "null-event" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                2,
                0,
                new QueuedEventSnapshot[] { null! }),
            "empty-id" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                1,
                0,
                new[] { Pending(1, 0) with { Id = new EventId(default) } }),
            "empty-type" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                1,
                0,
                new[] { Pending(1, 0) with { Type = new EventTypeId(" ") } }),
            "negative-class-order" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                1,
                0,
                new[] { Pending(1, 0, eventClassOrder: -1) }),
            "sequence-not-below-high-water" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                1,
                0,
                new[] { Pending(1, 1) }),
            "duplicate-id" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                2,
                0,
                new[] { Pending(1, 0), Pending(1, 1) }),
            "duplicate-sequence" => new EventQueueSnapshot(
                4,
                EventTestData.SystemSource,
                2,
                0,
                new[] { Pending(1, 0), Pending(2, 0) }),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
    }

    private static QueuedEventSnapshot Pending(ulong idLow, uint sequence, int eventClassOrder = 0)
    {
        EventEnvelope envelope = EventTestData.Envelope(idLow);
        return new QueuedEventSnapshot(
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
            sequence,
            envelope.Schema,
            envelope.SchemaVersion,
            envelope.Payload,
            0,
            eventClassOrder,
            0);
    }

    private static ulong[] PendingIdLows(EventQueueSnapshot snapshot)
    {
        ulong[] lows = new ulong[snapshot.PendingEvents.Count];
        for (int index = 0; index < lows.Length; index++)
        {
            lows[index] = snapshot.PendingEvents[index].Id.Value.Low;
        }

        return lows;
    }
}
