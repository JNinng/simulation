using Gsr.Abstractions.Messages;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventQueueOrderingTests
{
    [Fact]
    public void BoundedEventQueue_DequeueBatch_DefaultMetadata_OrdersByTickDepthSourceThenSequence()
    {
        BoundedEventQueue queue = new(8, EventTestData.SystemSource);
        EventEnvelope id1 = EventTestData.Envelope(1, simulationTick: 10);
        EventEnvelope id2 = EventTestData.Envelope(2, simulationTick: 9, causalDepth: 1);
        EventEnvelope id3 = EventTestData.Envelope(3, simulationTick: 9, source: EventTestData.Source(5));
        EventEnvelope id4 = EventTestData.Envelope(4, simulationTick: 9, source: EventTestData.Source(2));
        EventEnvelope id5 = EventTestData.Envelope(5, simulationTick: 9, source: null);
        EventTestData.Publish(queue, 0, id3, id5, id1, id4, id2);

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(
            new ulong[] { 4, 3, 5, 2, 1 },
            EventTestData.EventIdLows(dequeued));
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_NullSource_OrdersUsingInjectedSystemSource()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(1, source: null),
            EventTestData.Envelope(2, source: EventTestData.Source(9)),
            EventTestData.Envelope(3, source: EventTestData.Source(3)));

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 3, 2, 1 }, EventTestData.EventIdLows(dequeued));
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_EqualOrderFields_UsesSequenceBeforeEventId()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(2),
            EventTestData.Envelope(1));

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 2, 1 }, EventTestData.EventIdLows(dequeued));
        Assert.Equal(new uint[] { 0, 1 }, dequeued.Select(envelope => envelope.Sequence).ToArray());
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_RegisteredMetadata_OrdersByClassOrderThenPriorityDescending()
    {
        EventTypeId typeA = new("gsr.test.class0.priority0");
        EventTypeId typeB = new("gsr.test.class0.priority10");
        EventTypeId typeC = new("gsr.test.class1.priority100");
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(typeA, eventClassOrder: 0, priority: 0));
        EventTestData.Register(registry, EventTestData.Descriptor(typeB, eventClassOrder: 0, priority: 10));
        EventTestData.Register(registry, EventTestData.Descriptor(typeC, eventClassOrder: 1, priority: 100));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(1, typeC),
            EventTestData.Envelope(2, typeA),
            EventTestData.Envelope(3, typeB));

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 3, 2, 1 }, EventTestData.EventIdLows(dequeued));
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_DueTickDiffers_OrdersByTickBeforeClassAndPriority()
    {
        EventTypeId earlyType = new("gsr.test.early");
        EventTypeId lateType = new("gsr.test.late");
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(earlyType, eventClassOrder: 5, priority: -100));
        EventTestData.Register(registry, EventTestData.Descriptor(lateType, eventClassOrder: 0, priority: 100));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(2, type: lateType, simulationTick: 10),
            EventTestData.Envelope(1, type: earlyType, simulationTick: 9));

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 1, 2 }, EventTestData.EventIdLows(dequeued));
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_CausalRoundDiffers_OrdersByRoundBeforeClassAndPriority()
    {
        EventTypeId highPriorityType = new("gsr.test.high-priority");
        EventTypeId lowPriorityType = new("gsr.test.low-priority");
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(highPriorityType, eventClassOrder: 0, priority: 100));
        EventTestData.Register(registry, EventTestData.Descriptor(lowPriorityType, eventClassOrder: 5, priority: 0));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(2, type: lowPriorityType));
        EventTestData.Publish(queue, 1, EventTestData.Envelope(1, type: highPriorityType));

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 1);

        Assert.Equal(new ulong[] { 2, 1 }, EventTestData.EventIdLows(dequeued));
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_FutureCausalRound_RemainsQueuedUntilItsRound()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));
        EventTestData.Publish(queue, 2, EventTestData.Envelope(2));
        EventTestData.Publish(queue, 1, EventTestData.Envelope(3));

        IReadOnlyList<EventEnvelope> roundOne = queue.DequeueBatch(10, 1);
        IReadOnlyList<EventEnvelope> roundZeroAfter = queue.DequeueBatch(10, 0);
        int remainingAfterRoundOne = queue.Count;
        IReadOnlyList<EventEnvelope> roundTwo = queue.DequeueBatch(10, 2);

        Assert.Equal(new ulong[] { 1, 3 }, EventTestData.EventIdLows(roundOne));
        Assert.Empty(roundZeroAfter);
        Assert.Equal(1, remainingAfterRoundOne);
        Assert.Equal(new ulong[] { 2 }, EventTestData.EventIdLows(roundTwo));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_MaxCountSmallerThanQueue_ReturnsPrefixAndKeepsRest()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(1),
            EventTestData.Envelope(2),
            EventTestData.Envelope(3),
            EventTestData.Envelope(4));

        IReadOnlyList<EventEnvelope> first = queue.DequeueBatch(2, 0);
        int countAfterFirst = queue.Count;
        IReadOnlyList<EventEnvelope> second = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 1, 2 }, EventTestData.EventIdLows(first));
        Assert.Equal(2, countAfterFirst);
        Assert.Equal(new ulong[] { 3, 4 }, EventTestData.EventIdLows(second));
        Assert.Equal(0, queue.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void BoundedEventQueue_DequeueBatch_NonPositiveMaxCount_ReturnsEmptyAndKeepsEvents(int maxCount)
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));

        IReadOnlyList<EventEnvelope> result = queue.DequeueBatch(maxCount, 0);

        Assert.Empty(result);
        Assert.Equal(1, queue.Count);
        Assert.Equal(new ulong[] { 1 }, EventTestData.EventIdLows(queue.DequeueBatch(1, 0)));
    }

    [Fact]
    public void BoundedEventQueue_DequeueBatch_EmptyQueue_ReturnsEmpty()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);

        IReadOnlyList<EventEnvelope> result = queue.DequeueBatch(10, 0);

        Assert.Empty(result);
        Assert.Equal(0, queue.Count);
    }
}
