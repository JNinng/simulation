using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Xunit;

namespace Gsr.IntegrationTests.FaultInjection;

public sealed class EventQueueFaultTests
{
    private static readonly WorldId World = new(0x55, 0x66);
    private static readonly StableId SystemSource = new(0x90, 1);

    [Fact]
    public void ReserveAtHardCapacity_FailsWithoutLosingQueuedEventsAndReleaseIsIdempotent()
    {
        BoundedEventQueue queue = new(3, SystemSource);
        EventEnvelope first = Envelope(1);
        ReserveAndPublish(queue, 0, first);
        IEventCapacityReservation lease = Reserve(queue, 2, 0);

        Result<IEventCapacityReservation> exceeded = queue.ReserveCapacity(1, 0);

        Assert.False(exceeded.IsSuccess);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, exceeded.Error.Code);
        Assert.Equal(1, queue.Count);
        Assert.True(lease.Release().IsSuccess);
        Assert.Equal(1, queue.Count);
        Assert.True(lease.Release().IsSuccess);
        IEventCapacityReservation reused = Reserve(queue, 2, 0);
        EventEnvelope second = Envelope(2);
        EventEnvelope third = Envelope(3);
        Result<Unit> published = reused.Publish(new[] { second, third });
        Assert.True(published.IsSuccess, published.Error.Message);
        Assert.Equal(3, queue.Count);

        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);

        Assert.Equal(new ulong[] { 1, 2, 3 }, dequeued.Select(envelope => envelope.Id.Value.Low).ToArray());
        Assert.Equal(new uint[] { 0, 3, 4 }, dequeued.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void PublishFailure_LeavesQueueUnchangedAndReleasesLeaseCapacityWithoutReusingSequences()
    {
        BoundedEventQueue queue = new(3, SystemSource);
        ReserveAndPublish(queue, 0, Envelope(1));
        IEventCapacityReservation failedLease = Reserve(queue, 2, 0);
        EventEnvelope duplicate = Envelope(1);
        EventEnvelope fresh = Envelope(2);

        Result<Unit> failedPublish = failedLease.Publish(new[] { fresh, duplicate });

        Assert.False(failedPublish.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, failedPublish.Error.Code);
        Assert.Equal(1, queue.Count);
        Assert.True(failedLease.Release().IsSuccess);
        Assert.True(failedLease.Release().IsSuccess);
        IEventCapacityReservation nextLease = Reserve(queue, 2, 0);
        EventEnvelope third = Envelope(3);
        Result<Unit> nextPublish = nextLease.Publish(new[] { fresh, third });

        Assert.True(nextPublish.IsSuccess, nextPublish.Error.Message);
        IReadOnlyList<EventEnvelope> dequeued = queue.DequeueBatch(10, 0);
        Assert.Equal(new ulong[] { 1, 2, 3 }, dequeued.Select(envelope => envelope.Id.Value.Low).ToArray());
        Assert.Equal(new uint[] { 0, 3, 4 }, dequeued.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void CausalLoop_EventQueueHardCapacityFailure_FailsFatallyWithoutPublishingPartialEvents()
    {
        EventSchemaRegistry schemas = new(EventRequirement.Optional);
        EventSubscriptionIndex subscriptions = new();
        BoundedEventQueue queue = new(1, SystemSource);
        EventDispatcher dispatcher = new(schemas, subscriptions, queue);
        CommandHandlerRegistry handlers = new();
        CommitCoordinator commits = new(World, handlers, new UnusedEnvelopeProvider());
        CausalEventLoop loop = new(World, dispatcher, commits, queue, queue);
        EventEnvelope first = Envelope(10);
        EventEnvelope second = Envelope(11);

        CausalLoopResult result = loop.Run(
            tick: 1,
            maxRounds: 8,
            maxEvents: 10,
            maxCommands: 10,
            initialEvents: new[] { first, second });

        Assert.True(result.WorldFatalFailure);
        Assert.NotNull(result.FatalError);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, result.FatalError!.Value.Code);
        Assert.Equal(0, result.EventsDispatched);
        Assert.Equal(0, result.CommandsCommitted);
        Assert.Empty(result.CommandResults);
        Assert.Equal(0, queue.Count);
        Result<IEventCapacityReservation> recoveredResult = queue.ReserveCapacity(1, 0);
        Assert.True(recoveredResult.IsSuccess, recoveredResult.Error.Message);
        Assert.True(recoveredResult.Value.Release().IsSuccess);
        Assert.Equal(0, queue.Count);
    }

    private static void ReserveAndPublish(
        BoundedEventQueue queue,
        ushort causalRound,
        params EventEnvelope[] events)
    {
        IEventCapacityReservation lease = Reserve(queue, events.Length, causalRound);
        Result<Unit> published = lease.Publish(events);
        Assert.True(published.IsSuccess, published.Error.Message);
    }

    private static IEventCapacityReservation Reserve(
        BoundedEventQueue queue,
        int count,
        ushort causalRound)
    {
        Result<IEventCapacityReservation> reserved = queue.ReserveCapacity(count, causalRound);
        Assert.True(reserved.IsSuccess, reserved.Error.Message);
        return reserved.Value;
    }

    private static EventEnvelope Envelope(ulong idLow)
    {
        return new EventEnvelope(
            new EventId(new StableId(1, idLow)),
            new EventTypeId("gsr.test.fault-event"),
            World,
            1,
            new TimeDomainId("game"),
            1,
            null,
            new CausalityId(new StableId(2, idLow)),
            null,
            0,
            0,
            new SchemaId("gsr.test.fault-event-payload"),
            1,
            new ReadOnlyMemory<byte>(new byte[] { (byte)(idLow & 0xFF) }));
    }

    private sealed class UnusedEnvelopeProvider : ICommandEnvelopeProvider
    {
        public Result<CommandEnvelope> Resolve(ICommand command)
        {
            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Command envelope resolution is not expected in this fault scenario."));
        }
    }
}
