using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventQueueCapacityTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BoundedEventQueue_Constructor_NonPositiveCapacity_ThrowsArgumentOutOfRangeException(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new BoundedEventQueue(capacity, EventTestData.SystemSource));
    }

    [Fact]
    public void BoundedEventQueue_Constructor_EmptySystemSource_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(
            () => new BoundedEventQueue(4, default));
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_NegativeCount_ReturnsInvalidArgument()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);

        Result<IEventCapacityReservation> result = queue.ReserveCapacity(-1, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_ZeroCount_ReturnsEmptyLeaseAndDoesNotAdvanceSequence()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        using IEventCapacityReservation zeroLease = EventTestData.Reserve(queue, 0);

        Assert.Empty(zeroLease.ReservedSequences);
        Assert.True(zeroLease.Publish(Array.Empty<EventEnvelope>()).IsSuccess);
        Assert.True(zeroLease.Release().IsSuccess);

        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);
        Assert.Equal(new uint[] { 0 }, lease.ReservedSequences.ToArray());
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_ExactCapacity_SucceedsAndNextReservationFails()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        using IEventCapacityReservation first = EventTestData.Reserve(queue, 2);

        Result<IEventCapacityReservation> exceeded = queue.ReserveCapacity(1, 0);

        Assert.False(exceeded.IsSuccess);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, exceeded.Error.Code);
        Assert.Equal(new uint[] { 0, 1 }, first.ReservedSequences.ToArray());
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_PendingPlusReservedExceedsCapacity_ReturnsQueueCapacityExceeded()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));
        IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);

        Result<IEventCapacityReservation> exceeded = queue.ReserveCapacity(1, 0);

        Assert.False(exceeded.IsSuccess);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, exceeded.Error.Code);

        Assert.True(lease.Release().IsSuccess);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(2));
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_SequenceAtBoundary_AllocatesMaxUint()
    {
        EventQueueSnapshot snapshot = new(
            4,
            EventTestData.SystemSource,
            uint.MaxValue,
            0,
            Array.Empty<QueuedEventSnapshot>());
        BoundedEventQueue queue = BoundedEventQueue.Restore(snapshot).Value;
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);

        Assert.Equal(new uint[] { uint.MaxValue }, lease.ReservedSequences.ToArray());
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_SequenceOverflow_ReturnsBudgetExceeded()
    {
        EventQueueSnapshot snapshot = new(
            4,
            EventTestData.SystemSource,
            (ulong)uint.MaxValue + 1UL,
            0,
            Array.Empty<QueuedEventSnapshot>());
        BoundedEventQueue queue = BoundedEventQueue.Restore(snapshot).Value;

        Result<IEventCapacityReservation> result = queue.ReserveCapacity(1, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_AfterMaxUintAllocated_ReturnsBudgetExceededForNextEvent()
    {
        EventQueueSnapshot snapshot = new(
            4,
            EventTestData.SystemSource,
            uint.MaxValue,
            0,
            Array.Empty<QueuedEventSnapshot>());
        BoundedEventQueue queue = BoundedEventQueue.Restore(snapshot).Value;
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);

        Result<IEventCapacityReservation> next = queue.ReserveCapacity(1, 0);

        Assert.False(next.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, next.Error.Code);
    }

    [Fact]
    public void BoundedEventQueue_Publish_DifferentCountThanReserved_ReturnsInvalidArgumentAndKeepsLeaseActive()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 2);

        Result<Unit> publish = lease.Publish(new[] { EventTestData.Envelope(1) });

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, publish.Error.Code);
        Assert.Equal(0, queue.Count);
        Assert.True(lease.Release().IsSuccess);
    }

    [Fact]
    public void BoundedEventQueue_Publish_NullBatch_ReturnsInvalidArgument()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);

        Result<Unit> publish = lease.Publish(null!);

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, publish.Error.Code);
    }

    [Fact]
    public void BoundedEventQueue_Publish_NullEnvelopeInBatch_InsertsNothing()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 2);

        Result<Unit> publish = lease.Publish(new[] { EventTestData.Envelope(1), null! });

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, publish.Error.Code);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void BoundedEventQueue_Publish_EmptyEventId_ReturnsValidationFailed()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);
        EventEnvelope envelope = EventTestData.Envelope(1) with
        {
            Id = new EventId(new StableId(0, 0)),
        };

        Result<Unit> publish = lease.Publish(new[] { envelope });

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, publish.Error.Code);
    }

    [Fact]
    public void BoundedEventQueue_Publish_EmptyEventType_ReturnsValidationFailed()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);
        EventEnvelope envelope = EventTestData.Envelope(1, type: new EventTypeId(" "));

        Result<Unit> publish = lease.Publish(new[] { envelope });

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, publish.Error.Code);
    }

    [Fact]
    public void BoundedEventQueue_Publish_ValidBatch_AssignsLeaseSequencesAndIsVisibleForDequeue()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        IEventCapacityReservation lease = EventTestData.Reserve(queue, 2);
        EventEnvelope first = EventTestData.Envelope(10, sequence: 99);
        EventEnvelope second = EventTestData.Envelope(20, sequence: 98);

        Result<Unit> publish = lease.Publish(new[] { first, second });
        Assert.True(publish.IsSuccess);
        Assert.Equal(2, queue.Count);

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 10, 20 }, EventTestData.EventIdLows(dequeued));
        Assert.Equal(new uint[] { 0, 1 }, dequeued.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(2, lease.ReservedSequences.Count);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void BoundedEventQueue_Publish_DuplicateEventIdAgainstPending_ReturnsDuplicateIdentityAndInsertsNothing()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 2);

        Result<Unit> publish = lease.Publish(
            new[] { EventTestData.Envelope(2), EventTestData.Envelope(1) });

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, publish.Error.Code);
        Assert.Equal(1, queue.Count);
        Assert.Equal(new ulong[] { 1 }, EventTestData.EventIdLows(queue.DequeueBatch(10, 0)));
    }

    [Fact]
    public void BoundedEventQueue_Publish_DuplicateEventIdWithinBatch_ReturnsDuplicateIdentityAndInsertsNothing()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        using IEventCapacityReservation lease = EventTestData.Reserve(queue, 2);

        Result<Unit> publish = lease.Publish(
            new[] { EventTestData.Envelope(1), EventTestData.Envelope(1) });

        Assert.False(publish.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, publish.Error.Code);
        Assert.Equal(0, queue.Count);
        Assert.True(lease.Release().IsSuccess);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(2), EventTestData.Envelope(3));
        Assert.Equal(2, queue.Count);
    }

    [Fact]
    public void BoundedEventQueue_Publish_InactiveLease_ReturnsInvalidState()
    {
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        IEventCapacityReservation lease = EventTestData.Reserve(queue, 1);
        Assert.True(lease.Publish(new[] { EventTestData.Envelope(1) }).IsSuccess);

        Result<Unit> secondPublish = lease.Publish(new[] { EventTestData.Envelope(2) });

        Assert.False(secondPublish.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, secondPublish.Error.Code);
        Assert.True(lease.Release().IsSuccess);
    }

    [Fact]
    public void BoundedEventQueue_Release_Idempotent_FreesReservationOnlyOnce()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        IEventCapacityReservation first = EventTestData.Reserve(queue, 1);
        IEventCapacityReservation second = EventTestData.Reserve(queue, 1);

        Assert.True(first.Release().IsSuccess);
        Assert.True(first.Release().IsSuccess);
        IEventCapacityReservation third = EventTestData.Reserve(queue, 1);

        Result<IEventCapacityReservation> exceeded = queue.ReserveCapacity(1, 0);

        Assert.False(exceeded.IsSuccess);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, exceeded.Error.Code);

        Assert.True(second.Release().IsSuccess);
        Assert.True(third.Release().IsSuccess);
    }

    [Fact]
    public void BoundedEventQueue_Dispose_ReleasesReservationAndIsIdempotent()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        IEventCapacityReservation first = EventTestData.Reserve(queue, 1);
        IEventCapacityReservation second = EventTestData.Reserve(queue, 1);

        first.Dispose();
        first.Dispose();
        IEventCapacityReservation third = EventTestData.Reserve(queue, 1);
        Result<IEventCapacityReservation> exceeded = queue.ReserveCapacity(1, 0);

        Assert.False(exceeded.IsSuccess);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, exceeded.Error.Code);

        second.Dispose();
        third.Dispose();
    }

    [Fact]
    public void BoundedEventQueue_Dispose_AfterPublish_DoesNotReleaseOtherReservations()
    {
        BoundedEventQueue queue = new(2, EventTestData.SystemSource);
        IEventCapacityReservation published = EventTestData.Reserve(queue, 1);
        IEventCapacityReservation other = EventTestData.Reserve(queue, 1);
        Assert.True(published.Publish(new[] { EventTestData.Envelope(1) }).IsSuccess);

        published.Dispose();
        published.Dispose();

        Result<IEventCapacityReservation> exceeded = queue.ReserveCapacity(1, 0);
        Assert.False(exceeded.IsSuccess);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, exceeded.Error.Code);
        Assert.True(other.Release().IsSuccess);
    }

    [Fact]
    public void BoundedEventQueue_ReserveCapacity_AfterDequeue_FreesPendingCapacity()
    {
        BoundedEventQueue queue = new(1, EventTestData.SystemSource);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));
        Result<IEventCapacityReservation> whilePending = queue.ReserveCapacity(1, 0);
        Assert.False(whilePending.IsSuccess);

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(1, 0);
        using IEventCapacityReservation afterDequeue = EventTestData.Reserve(queue, 1);

        Assert.Single(dequeued);
        Assert.Equal(0, queue.Count);
    }
}
