using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventDispatcherFailureTests
{
    [Fact]
    public void EventDispatcher_DispatchRound_RequiredHandlerReturnsFailure_IsolatesDiagnosticAndContinues()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        TestEventHandler<TestEvent> failing = EventTestData.Handler((_, _, output) =>
        {
            Result<Unit> add = output.Add(EventTestData.Command(1, "failed-batch"));
            Assert.True(add.IsSuccess);
            return Result<Unit>.Failure(new GsrError(ErrorCode.DomainRejected, "handler rejected"));
        });
        TestEventHandler<TestEvent> succeeding = EventTestData.Handler(
            (_, _, output) => output.Add(EventTestData.Command(2, "from-b")));
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), failing);
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 2), EventTestData.Reader(fixture.Type), succeeding);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.ErrorCode);
        Assert.Equal("handler rejected", result.ErrorMessage);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(2, result.HandlerInvocationCount);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.HandlerReturnedFailure, failure.Kind);
        Assert.Equal(EventRequirement.Required, failure.Requirement);
        Assert.Equal(envelope.Id, failure.EventId);
        Assert.Equal(fixture.Type, failure.TypeId);
        Assert.Equal(new StableId(40, 1), failure.SubscriberId);
        Assert.Equal(ErrorCode.DomainRejected, failure.Error.Code);
        Assert.Equal("handler rejected", failure.Error.Message);
        Assert.Equal(
            new[] { "from-b" },
            result.CommandProposals.Cast<TestCommand>().Select(command => command.Tag).ToArray());
        Assert.Equal(1024, succeeding.ObservedContexts[0].RemainingCommandBudget);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_OptionalHandlerReturnsFailure_IsIsolatedAndRoundSucceeds()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Optional);
        TestEventHandler<TestEvent> failing = EventTestData.Handler(
            (_, _, _) => Result<Unit>.Failure(new GsrError(ErrorCode.DomainRejected, "optional rejected")));
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), failing);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(1, result.HandlerInvocationCount);
        Assert.Empty(result.CommandProposals);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.HandlerReturnedFailure, failure.Kind);
        Assert.Equal(EventRequirement.Optional, failure.Requirement);
        Assert.Equal(ErrorCode.DomainRejected, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_HandlerThrows_IsIsolatedAndContinuesToNextSubscriber()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Optional);
        TestEventHandler<TestEvent> throwing = EventTestData.Handler(
            (_, _, _) => throw new InvalidOperationException("boom"));
        TestEventHandler<TestEvent> succeeding = EventTestData.Handler(
            (_, _, output) => output.Add(EventTestData.Command(2, "after-throw")));
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), throwing);
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 2), EventTestData.Reader(fixture.Type), succeeding);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.HandlerInvocationCount);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.HandlerException, failure.Kind);
        Assert.Equal(EventRequirement.Optional, failure.Requirement);
        Assert.Equal(new StableId(40, 1), failure.SubscriberId);
        Assert.Equal(ErrorCode.InternalError, failure.Error.Code);
        Assert.Contains("InvalidOperationException: boom", failure.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(
            new[] { "after-throw" },
            result.CommandProposals.Cast<TestCommand>().Select(command => command.Tag).ToArray());
    }

    [Fact]
    public void EventDispatcher_DispatchRound_HandlerIgnoresRejectedProposal_StillReportsProposalFailureAndDiscardsBatch()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        bool validAddSucceeded = false;
        TestEventHandler<TestEvent> handler = EventTestData.Handler((_, _, output) =>
        {
            Result<Unit> rejected = output.Add(null!);
            Assert.False(rejected.IsSuccess);
            Assert.Equal(ErrorCode.InvalidArgument, rejected.Error.Code);
            validAddSucceeded = output.Add(EventTestData.Command(1, "valid-after-reject")).IsSuccess;
            return Result<Unit>.Success(Unit.Value);
        });
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.True(validAddSucceeded);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Empty(result.CommandProposals);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.ProposalRejected, failure.Kind);
        Assert.Equal(EventRequirement.Required, failure.Requirement);
        Assert.Equal(ErrorCode.InvalidArgument, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_ProposalBudgetExhausted_ReportsBudgetExceededAndDiscardsBatch()
    {
        DispatcherFixture fixture = CreateFixture(
            EventRequirement.Required,
            new EventDispatcherOptions { MaxCommandProposalsPerRound = 1 });
        Result<Unit> secondAdd = default;
        TestEventHandler<TestEvent> handler = EventTestData.Handler((_, _, output) =>
        {
            Result<Unit> first = output.Add(EventTestData.Command(1, "first"));
            Assert.True(first.IsSuccess);
            secondAdd = output.Add(EventTestData.Command(2, "second"));
            return Result<Unit>.Success(Unit.Value);
        });
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(secondAdd.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, secondAdd.Error.Code);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.ErrorCode);
        Assert.Empty(result.CommandProposals);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.ProposalRejected, failure.Kind);
        Assert.Equal(ErrorCode.BudgetExceeded, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_ReentrantDispatch_ReturnsInvalidStateAndPreservesOuterDispatch()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        DispatchResult? nested = null;
        TestEventHandler<TestEvent> handler = EventTestData.Handler((_, _, output) =>
        {
            nested = fixture.Dispatcher.DispatchRound(10, 0, 10);
            return output.Add(EventTestData.Command(1, "outer"));
        });
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult outer = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.NotNull(nested);
        Assert.False(nested.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, nested.ErrorCode);
        Assert.Equal(0, nested.DispatchedEventCount);
        Assert.Equal(0, nested.HandlerInvocationCount);
        EventDispatchFailure nestedFailure = Assert.Single(nested.Failures);
        Assert.Equal(EventDispatchFailureKind.ReentrantDispatch, nestedFailure.Kind);
        Assert.Null(nestedFailure.Requirement);
        Assert.Equal(ErrorCode.InvalidState, nestedFailure.Error.Code);
        Assert.True(outer.IsSuccess);
        Assert.Equal(1, outer.HandlerInvocationCount);
        Assert.Equal(
            new[] { "outer" },
            outer.CommandProposals.Cast<TestCommand>().Select(command => command.Tag).ToArray());
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_OptionalSchemaMismatch_PassesThroughWithDiagnostic()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Optional);
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), handler);
        EventEnvelope envelope = EventTestData.Envelope(1, schema: "gsr.test.other.schema");
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(envelope, Assert.Single(result.PassThroughEvents));
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.SchemaMismatch, failure.Kind);
        Assert.Equal(EventRequirement.Optional, failure.Requirement);
        Assert.Equal(ErrorCode.SchemaMismatch, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_RequiredSchemaMismatch_FailsRound()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), EventTestData.Reader(fixture.Type), handler);
        EventEnvelope envelope = EventTestData.Envelope(1, schema: "gsr.test.other.schema");
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.ErrorCode);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(result.PassThroughEvents);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.SchemaMismatch, failure.Kind);
        Assert.Equal(EventRequirement.Required, failure.Requirement);
        Assert.Equal(ErrorCode.SchemaMismatch, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_OptionalPayloadDecodeFailure_PassesThroughWithoutExecutingHandler()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Optional);
        TestPayloadReader<TestEvent> reader = new(
            _ => Result<TestEvent>.Failure(new GsrError(ErrorCode.CorruptData, "bad payload")));
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), reader, handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(0, handler.CallCount);
        Assert.Equal(1, reader.ReadCount);
        Assert.Equal(envelope, Assert.Single(result.PassThroughEvents));
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.PayloadDecodeFailed, failure.Kind);
        Assert.Equal(EventRequirement.Optional, failure.Requirement);
        Assert.Equal(ErrorCode.CorruptData, failure.Error.Code);
        Assert.Equal("bad payload", failure.Error.Message);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_RequiredPayloadDecodeFailure_FailsRound()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        TestPayloadReader<TestEvent> reader = new(
            _ => Result<TestEvent>.Failure(new GsrError(ErrorCode.CorruptData, "bad payload")));
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), reader, handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.ErrorCode);
        Assert.Equal("bad payload", result.ErrorMessage);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(result.PassThroughEvents);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.PayloadDecodeFailed, failure.Kind);
        Assert.Equal(EventRequirement.Required, failure.Requirement);
        Assert.Equal(ErrorCode.CorruptData, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_PayloadReaderThrows_FailsWithInternalErrorDiagnostic()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        TestPayloadReader<TestEvent> reader = new(
            _ => throw new InvalidOperationException("reader boom"));
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(fixture.Subscriptions, fixture.Type, new StableId(40, 1), reader, handler);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.ErrorCode);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(0, handler.CallCount);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.PayloadDecodeFailed, failure.Kind);
        Assert.Equal(ErrorCode.InternalError, failure.Error.Code);
        Assert.Contains("InvalidOperationException: reader boom", failure.Error.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EventRequirement.Optional)]
    [InlineData(EventRequirement.Telemetry)]
    public void EventDispatcher_DispatchRound_UnknownOptionalOrTelemetryEventType_PassesThroughWithoutExecution(
        EventRequirement unknownRequirement)
    {
        EventSchemaRegistry registry = new(unknownRequirement);
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventDispatcher dispatcher = new(registry, new EventSubscriptionIndex(), queue);
        EventEnvelope envelope = EventTestData.Envelope(1, type: new EventTypeId("gsr.test.unknown"));
        EventTestData.Publish(queue, 0, envelope);

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(envelope, Assert.Single(result.PassThroughEvents));
        Assert.Empty(result.Failures);
    }

    [Theory]
    [InlineData(EventRequirement.Required)]
    [InlineData(EventRequirement.Critical)]
    public void EventDispatcher_DispatchRound_UnknownRequiredEventType_FailsWithNotFound(
        EventRequirement unknownRequirement)
    {
        EventSchemaRegistry registry = new(unknownRequirement);
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventDispatcher dispatcher = new(registry, new EventSubscriptionIndex(), queue);
        EventEnvelope envelope = EventTestData.Envelope(1, type: new EventTypeId("gsr.test.unknown"));
        EventTestData.Publish(queue, 0, envelope);

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.ErrorCode);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Empty(result.PassThroughEvents);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.UnknownRequiredEvent, failure.Kind);
        Assert.Equal(unknownRequirement, failure.Requirement);
        Assert.Equal(ErrorCode.NotFound, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_KnownRequiredTypeWithoutSubscriber_FailsWithNotFound()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.ErrorCode);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Empty(result.PassThroughEvents);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.MissingRequiredHandler, failure.Kind);
        Assert.Equal(EventRequirement.Required, failure.Requirement);
        Assert.Equal(ErrorCode.NotFound, failure.Error.Code);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_KnownOptionalTypeWithoutSubscriber_PassesThroughSuccessfully()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Optional);
        EventEnvelope envelope = EventTestData.Envelope(1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.DispatchedEventCount);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(envelope, Assert.Single(result.PassThroughEvents));
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void EventDispatcher_DispatchRound_SubscriberForDifferentSchemaVersion_IsNotInvoked()
    {
        DispatcherFixture fixture = CreateFixture(EventRequirement.Required);
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(
            fixture.Subscriptions,
            fixture.Type,
            new StableId(40, 1),
            EventTestData.Reader(fixture.Type),
            handler,
            schemaVersion: 2);
        EventEnvelope envelope = EventTestData.Envelope(1, schemaVersion: 1);
        EventTestData.Publish(fixture.Queue, 0, envelope);

        DispatchResult result = fixture.Dispatcher.DispatchRound(10, 0, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(0, result.HandlerInvocationCount);
        Assert.Equal(0, handler.CallCount);
        EventDispatchFailure failure = Assert.Single(result.Failures);
        Assert.Equal(EventDispatchFailureKind.MissingRequiredHandler, failure.Kind);
    }

    [Theory]
    [InlineData(EventRequirement.Required)]
    [InlineData(EventRequirement.Optional)]
    public void EventDispatcher_DispatchRound_KnownTypeUnknownSchemaVersion_UsesRegisteredRequirement(
        EventRequirement requirement)
    {
        EventSchemaRegistry registry = new(EventRequirement.Optional);
        EventTestData.Register(
            registry,
            EventTestData.Descriptor(schemaVersion: 1, requirement: requirement));
        BoundedEventQueue queue = new(4, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        TestEventHandler<TestEvent> handler = EventTestData.Handler();
        EventTestData.Subscribe(
            subscriptions,
            EventTestData.DefaultType,
            new StableId(40, 1),
            EventTestData.Reader(EventTestData.DefaultType),
            handler,
            schemaVersion: 1);
        EventDispatcher dispatcher = new(registry, subscriptions, queue);
        EventEnvelope envelope = EventTestData.Envelope(1, schemaVersion: 2);
        EventTestData.Publish(queue, 0, envelope);

        DispatchResult result = dispatcher.DispatchRound(10, 0, 10);

        Assert.Equal(0, handler.CallCount);
        if (requirement == EventRequirement.Required)
        {
            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.SchemaMismatch, result.ErrorCode);
            Assert.Empty(result.PassThroughEvents);
            EventDispatchFailure failure = Assert.Single(result.Failures);
            Assert.Equal(EventDispatchFailureKind.SchemaMismatch, failure.Kind);
            Assert.Equal(requirement, failure.Requirement);
            Assert.Equal(ErrorCode.SchemaMismatch, failure.Error.Code);
        }
        else
        {
            Assert.True(result.IsSuccess);
            Assert.Equal(ErrorCode.None, result.ErrorCode);
            Assert.Equal(envelope, Assert.Single(result.PassThroughEvents));
            Assert.Empty(result.Failures);
        }
    }

    private static DispatcherFixture CreateFixture(
        EventRequirement requirement,
        EventDispatcherOptions? options = null)
    {
        EventTypeId type = EventTestData.DefaultType;
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(requirement: requirement));
        BoundedEventQueue queue = new(8, EventTestData.SystemSource, registry);
        EventSubscriptionIndex subscriptions = new();
        EventDispatcher dispatcher = new(registry, subscriptions, queue, options);
        return new DispatcherFixture(type, registry, queue, subscriptions, dispatcher);
    }

    private sealed record DispatcherFixture(
        EventTypeId Type,
        EventSchemaRegistry Registry,
        BoundedEventQueue Queue,
        EventSubscriptionIndex Subscriptions,
        EventDispatcher Dispatcher);
}
