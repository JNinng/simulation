using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventDispatcherCausalRoundTests
{
    [Theory]
    [InlineData((ushort)0)]
    [InlineData((ushort)1)]
    [InlineData((ushort)2)]
    [InlineData((ushort)3)]
    [InlineData((ushort)4)]
    [InlineData((ushort)5)]
    [InlineData((ushort)6)]
    [InlineData((ushort)7)]
    public void EventDispatcher_DispatchRound_CausalRoundsZeroThroughSeven_DispatchEventWithRoundContext(
        ushort causalRound)
    {
        Fixture fixture = CreateFixture();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(
            fixture.Subscriptions,
            fixture.Type,
            new StableId(40, 1),
            EventTestData.Reader(fixture.Type),
            handler);
        EventEnvelope envelope = EventTestData.Envelope(1, payload: Encoding.UTF8.GetBytes("round"));
        EventTestData.Publish(fixture.Queue, causalRound, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, causalRound, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(1, result.HandlerInvocationCount);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(causalRound, Assert.Single(handler.ObservedContexts).CausalRound);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Theory]
    [InlineData((ushort)8)]
    [InlineData((ushort)9)]
    [InlineData(ushort.MaxValue)]
    public void EventDispatcher_DispatchRound_CausalRoundAtOrAboveMaximum_RejectedWithBudgetExceeded(
        ushort causalRound)
    {
        Fixture fixture = CreateFixture();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(
            fixture.Subscriptions,
            fixture.Type,
            new StableId(40, 1),
            EventTestData.Reader(fixture.Type),
            handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 8, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, causalRound, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.ErrorCode);
        Assert.Equal(0, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Empty(result.CommandProposals);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.CausalRoundExceeded, failure.Kind);
        Assert.Null(failure.Requirement);
        Assert.Equal(ErrorCode.BudgetExceeded, failure.Error.Code);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(1, fixture.Queue.Count);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_FutureRoundEventPending_OnlyDispatchedAtItsRound()
    {
        Fixture fixture = CreateFixture();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(
            fixture.Subscriptions,
            fixture.Type,
            new StableId(40, 1),
            EventTestData.Reader(fixture.Type),
            handler);
        EventTestData.Publish(
            fixture.Queue,
            0,
            EventTestData.Envelope(1, payload: Encoding.UTF8.GetBytes("round-zero")));
        EventTestData.Publish(
            fixture.Queue,
            1,
            EventTestData.Envelope(2, payload: Encoding.UTF8.GetBytes("round-one")));

        DispatchResult roundZero = fixture.Dispatcher.DispatchRound(10, 0, 10);
        int countAfterRoundZero = fixture.Queue.Count;
        DispatchResult roundOne = fixture.Dispatcher.DispatchRound(10, 1, 10);

        Assert.Equal(1, roundZero.DispatchedEventCount);
        Assert.Equal(1, countAfterRoundZero);
        Assert.Equal(1, roundOne.DispatchedEventCount);
        Assert.Equal(
            new[] { "round-zero", "round-one" },
            handler.ObservedEvents.Select(gameEvent => gameEvent.Name).ToArray());
        Assert.Equal(new ushort[] { 0, 1 }, handler.ObservedContexts.Select(context => context.CausalRound).ToArray());
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_EventPublishedAfterCommit_IsVisibleOnlyInNextRound()
    {
        Fixture fixture = CreateFixture();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(
            fixture.Subscriptions,
            fixture.Type,
            new StableId(40, 1),
            EventTestData.Reader(fixture.Type),
            handler);
        EventTestData.Publish(
            fixture.Queue,
            0,
            EventTestData.Envelope(1, payload: Encoding.UTF8.GetBytes("initial")));
        DispatchResult roundZero = fixture.Dispatcher.DispatchRound(10, 0, 10);

        EventTestData.Publish(
            fixture.Queue,
            1,
            EventTestData.Envelope(2, payload: Encoding.UTF8.GetBytes("follow-up")));
        DispatchResult repeatedRoundZero = fixture.Dispatcher.DispatchRound(10, 0, 10);
        int countBeforeRoundOne = fixture.Queue.Count;
        DispatchResult roundOne = fixture.Dispatcher.DispatchRound(10, 1, 10);

        Assert.Equal(1, roundZero.DispatchedEventCount);
        Assert.Equal(0, repeatedRoundZero.DispatchedEventCount);
        Assert.Equal(1, countBeforeRoundOne);
        Assert.Equal(1, roundOne.DispatchedEventCount);
        Assert.Equal(2, handler.CallCount);
        Assert.Equal(
            new[] { "initial", "follow-up" },
            handler.ObservedEvents.Select(gameEvent => gameEvent.Name).ToArray());
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_RoundSevenEventProducesProposals_RoundEightFollowUpRejectedAndRetained()
    {
        Fixture fixture = CreateFixture();
        TestEventHandler<TestEvent> handler = EventTestData.Handler(
            (_, _, output) => output.Add(EventTestData.Command(1, "from-round-seven")));
        EventTestData.Subscribe(
            fixture.Subscriptions,
            fixture.Type,
            new StableId(40, 1),
            EventTestData.Reader(fixture.Type),
            handler);
        EventTestData.Publish(fixture.Queue, 7, EventTestData.Envelope(1));

        DispatchResult roundSeven = fixture.Dispatcher.DispatchRound(10, 7, 10);
        EventTestData.Publish(fixture.Queue, 8, EventTestData.Envelope(2));
        DispatchResult roundEight = fixture.Dispatcher.DispatchRound(10, 8, 10);

        Assert.True(roundSeven.IsSuccess);
        Assert.Single(roundSeven.CommandProposals);
        Assert.False(roundEight.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, roundEight.ErrorCode);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(1, fixture.Queue.Count);
    }

    private static Fixture CreateFixture()
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(8, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        return new Fixture(type, registry, queue, subscriptions, dispatcher);
    }

    private sealed record Fixture(
        EventTypeId Type,
        EventSchemaRegistry Registry,
        BoundedEventQueue Queue,
        EventSubscriptionIndex Subscriptions,
        EventDispatcher Dispatcher);
}
