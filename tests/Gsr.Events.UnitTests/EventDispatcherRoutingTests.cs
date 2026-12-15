using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventDispatcherRoutingTests
{
    [Fact]
    public void EventDispatcher_DispatchRound_RoutesByEventTypeIdAndPassesTypedEventAndContext()
    {
        EventTypeId typeA = new("gsr.test.a");
        EventTypeId typeB = new("gsr.test.b");
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(typeA, requirement: EventRequirement.Required));
        EventTestData.Register(registry, EventTestData.Descriptor(typeB, requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(8, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        TestEventHandler<TestEvent> handlerA = EventTestData.Handler();
        TestEventHandler<TestEvent> handlerB = EventTestData.Handler();
        EventTestData.Subscribe(subscriptions, typeA, new StableId(40, 1), EventTestData.Reader(typeA), handlerA);
        EventTestData.Subscribe(subscriptions, typeB, new StableId(40, 2), EventTestData.Reader(typeB), handlerB);
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        EventEnvelope envelope = EventTestData.Envelope(
            5,
            type: typeA,
            simulationTick: 10,
            causalDepth: 2,
            source: EventTestData.Source(3),
            parentEvent: EventTestData.EventId(4),
            domainTimestamp: 99,
            payload: Encoding.UTF8.GetBytes("damage"));
        EventTestData.Publish(queue, 0, envelope);

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(10, result.Tick);
        Assert.Equal((ushort)0, result.CausalRound);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(1, result.HandlerInvocationCount);
        Assert.Empty(result.PassThroughEvents);
        Assert.Empty(result.CommandProposals);
        Assert.Empty(result.Failures);
        Assert.Equal(1, handlerA.CallCount);
        Assert.Equal(0, handlerB.CallCount);
        TestEvent observedEvent = Assert.Single(handlerA.ObservedEvents);
        Assert.Equal(new TestEvent(typeA, "damage"), observedEvent);
        EventHandlingContext expectedContext = new(
            EventTestData.World,
            10,
            envelope.Id,
            EventTestData.TimeDomain,
            EventTestData.Causality,
            EventTestData.EventId(4),
            2,
            0,
            1024);
        Assert.Equal(expectedContext, Assert.Single(handlerA.ObservedContexts));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_SubscriberOrder_IsStableBySubscriberIdNotRegistrationOrder()
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        List<string> callOrder = new();
        StableId subscriberC = new(40, 3);
        StableId subscriberA = new(40, 1);
        StableId subscriberB = new(40, 2);
        EventTestData.Subscribe(
            subscriptions,
            type,
            subscriberC,
            EventTestData.Reader(type),
            EventTestData.Handler((_, _, output) =>
            {
                callOrder.Add("C");
                return output.Add(EventTestData.Command(3, "cmd-c"));
            }));
        EventTestData.Subscribe(
            subscriptions,
            type,
            subscriberA,
            EventTestData.Reader(type),
            EventTestData.Handler((_, _, output) =>
            {
                callOrder.Add("A");
                Result<Unit> first = output.Add(EventTestData.Command(1, "cmd-a1"));
                if (!first.IsSuccess)
                {
                    return first;
                }

                return output.Add(EventTestData.Command(2, "cmd-a2"));
            }));
        EventTestData.Subscribe(
            subscriptions,
            type,
            subscriberB,
            EventTestData.Reader(type),
            EventTestData.Handler((_, _, output) =>
            {
                callOrder.Add("B");
                return output.Add(EventTestData.Command(4, "cmd-b"));
            }));
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1, payload: Encoding.UTF8.GetBytes("event")));

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "A", "B", "C" }, callOrder.ToArray());
        Assert.Equal(
            new[] { "cmd-a1", "cmd-a2", "cmd-b", "cmd-c" },
            result.CommandProposals.Cast<TestCommand>().Select(command => command.Tag).ToArray());
    }

    [Fact]
    public void EventDispatcher_DispatchRound_RemainingCommandBudget_DecrementsAcrossHandlers()
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        TestEventHandler<TestEvent> handlerA = EventTestData.Handler((_, _, output) =>
        {
            Result<Unit> first = output.Add(EventTestData.Command(1, "cmd-1"));
            if (!first.IsSuccess)
            {
                return first;
            }

            return output.Add(EventTestData.Command(2, "cmd-2"));
        });
        TestEventHandler<TestEvent> handlerB = EventTestData.Handler(
            (_, _, output) => output.Add(EventTestData.Command(3, "cmd-3")));
        EventTestData.Subscribe(subscriptions, type, new StableId(40, 1), EventTestData.Reader(type), handlerA);
        EventTestData.Subscribe(subscriptions, type, new StableId(40, 2), EventTestData.Reader(type), handlerB);
        EventDispatcher dispatcher = new(
            registry,
            subscriptions,
            queue,
            new EventDispatcherOptions { MaxCommandProposalsPerRound = 3 });
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.CommandProposals.Count);
        Assert.Equal(3, handlerA.ObservedContexts[0].RemainingCommandBudget);
        Assert.Equal(1, handlerB.ObservedContexts[0].RemainingCommandBudget);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_MultipleEventsAndSubscribers_ProposalsFollowEventThenSubscriberOrder()
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        EventTestData.Subscribe(
            subscriptions,
            type,
            new StableId(40, 1),
            EventTestData.Reader(type),
            EventTestData.Handler((gameEvent, _, output) =>
                output.Add(EventTestData.Command(1, gameEvent.Name + ":A"))));
        EventTestData.Subscribe(
            subscriptions,
            type,
            new StableId(40, 2),
            EventTestData.Reader(type),
            EventTestData.Handler((gameEvent, _, output) =>
                output.Add(EventTestData.Command(2, gameEvent.Name + ":B"))));
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(1, payload: Encoding.UTF8.GetBytes("first")),
            EventTestData.Envelope(2, payload: Encoding.UTF8.GetBytes("second")));

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { "first:A", "first:B", "second:A", "second:B" },
            result.CommandProposals.Cast<TestCommand>().Select(command => command.Tag).ToArray());
    }

    [Fact]
    public void EventDispatcher_DispatchRound_MaxEventsSmallerThanQueue_LeavesRemainingEventsQueued()
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(subscriptions, type, new StableId(40, 1), EventTestData.Reader(type), handler);
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        EventTestData.Publish(
            queue,
            0,
            EventTestData.Envelope(1),
            EventTestData.Envelope(2),
            EventTestData.Envelope(3));

        DispatchResult first = dispatcher.DispatchRound(10, 0, 2);
        int countAfterFirst = queue.Count;
        DispatchResult second = dispatcher.DispatchRound(10, 0, 2);

        Assert.Equal(2, first.DispatchedEventCount);
        Assert.Equal(1, countAfterFirst);
        Assert.Equal(1, second.DispatchedEventCount);
        Assert.Equal(3, handler.CallCount);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_EmptyQueue_ReturnsSuccessWithZeroCounts()
    {
        EventSchemaRegistry registry = new();
        BoundedEventQueue queue = new(4, EventTestData.SystemSource);
        EventDispatcher dispatcher = new(registry, new EventSubscriptionIndex(), queue);

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Equal(10, result.Tick);
        Assert.Equal((ushort)0, result.CausalRound);
        Assert.Equal(0, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Empty(result.PassThroughEvents);
        Assert.Empty(result.CommandProposals);
        Assert.Empty(result.Failures);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void EventDispatcher_DispatchRound_NonPositiveMaxEvents_ReturnsInvalidArgumentWithoutDequeue(int maxEvents)
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: EventRequirement.Required));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(subscriptions, type, new StableId(40, 1), EventTestData.Reader(type), handler);
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        EventTestData.Publish(queue, 0, EventTestData.Envelope(1));

        DispatchResult result = dispatcher.DispatchRound(10, 0, maxEvents);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Equal(0, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.InvalidMaxEvents, failure.Kind);
        Assert.Null(failure.Requirement);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void EventDispatcher_Constructor_InvalidArguments_Throw()
    {
        EventSchemaRegistry registry = new();
        EventSubscriptionIndex subscriptions = new();
        BoundedEventQueue queue = new(1, EventTestData.SystemSource);

        Assert.Throws<ArgumentNullException>(() => new EventDispatcher(null!, subscriptions, queue));
        Assert.Throws<ArgumentNullException>(() => new EventDispatcher(registry, null!, queue));
        Assert.Throws<ArgumentNullException>(() => new EventDispatcher(registry, subscriptions, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EventDispatcher(
            registry,
            subscriptions,
            queue,
            new EventDispatcherOptions { MaxCommandProposalsPerRound = -1 }));
    }
}
