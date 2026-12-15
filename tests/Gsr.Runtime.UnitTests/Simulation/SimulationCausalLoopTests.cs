using System.Globalization;
using System.Text;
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

namespace Gsr.Runtime.UnitTests.Simulation;

public sealed class SimulationCausalLoopTests
{
    [Fact]
    public void Run_ChainAcrossRounds_DispatchesRoundsZeroThroughSevenAndRetainsNinthRoundEvent()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            configure: f =>
            {
                f.EventHandler.HandleHandler = (gameEvent, context, output) =>
                {
                    string roundLabel = context.CausalRound.ToString(CultureInfo.InvariantCulture);
                    return output.Add(f.CreateCommand(context.Tick, "cmd-" + roundLabel));
                };
                f.CommandHandler.HandleHandler = (command, context) =>
                    SimulationTestData.Accepted(
                        command.Id,
                        f.NextEvent(context.Tick, "follow-" + command.Label));
            });
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.False(result.WorldFatalFailure);
        Assert.Null(result.FatalError);
        Assert.Equal(8, result.EventsDispatched);
        Assert.Equal(8, result.CommandsCommitted);
        Assert.Equal(8, result.RoundsExecuted);
        Assert.Equal(8, result.CommandResults.Count);
        Assert.All(result.CommandResults, commandResult => Assert.True(commandResult.Accepted));
        Assert.Empty(result.NonFatalDiagnostics);
        Assert.Equal(
            new ushort[] { 0, 1, 2, 3, 4, 5, 6, 7 },
            fixture.EventHandler.Calls.Select(call => call.Context.CausalRound).ToArray());
        Assert.Equal(
            new[]
            {
                "seed",
                "follow-cmd-0",
                "follow-cmd-1",
                "follow-cmd-2",
                "follow-cmd-3",
                "follow-cmd-4",
                "follow-cmd-5",
                "follow-cmd-6",
            },
            fixture.EventHandler.Calls.Select(call => call.Name).ToArray());
        Assert.Equal(
            Enumerable.Range(0, 8).Select(index => "cmd-" + index).ToArray(),
            fixture.CommandHandler.Executed.Select(command => command.Label).ToArray());
        Assert.Equal(1, fixture.Queue.Count);
        Result<EventQueueSnapshot> snapshotResult = fixture.Queue.ExportSnapshot(8);
        Assert.True(snapshotResult.IsSuccess);
        QueuedEventSnapshot retained = Assert.Single(snapshotResult.Value.PendingEvents);
        Assert.Equal((ushort)8, retained.CausalRound);
        Assert.Equal("follow-cmd-7", Encoding.UTF8.GetString(retained.Payload.Span));
    }

    [Fact]
    public void Run_MultipleProposals_CommitsAndPublishesAcceptedEventsInDeterministicOrder()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            configure: f =>
            {
                f.EventHandler.HandleHandler = (gameEvent, context, output) =>
                {
                    if (gameEvent.Name != "seed")
                    {
                        return Result<Unit>.Success(Unit.Value);
                    }

                    Result<Unit> first = output.Add(f.CreateCommand(context.Tick, "first"));
                    if (!first.IsSuccess)
                    {
                        return first;
                    }

                    return output.Add(f.CreateCommand(context.Tick, "second"));
                };
                f.CommandHandler.HandleHandler = (command, context) =>
                    SimulationTestData.Accepted(
                        command.Id,
                        f.NextEvent(context.Tick, "event-" + command.Label));
            });
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.False(result.WorldFatalFailure);
        Assert.Equal(
            new[] { "first", "second" },
            fixture.CommandHandler.Executed.Select(command => command.Label).ToArray());
        Assert.Equal(2, result.CommandsCommitted);
        Assert.Equal(3, result.EventsDispatched);
        Assert.Equal(
            new[] { "seed", "event-first", "event-second" },
            fixture.EventHandler.Calls.Select(call => call.Name).ToArray());
        Assert.Equal(
            new ushort[] { 0, 1, 1 },
            fixture.EventHandler.Calls.Select(call => call.Context.CausalRound).ToArray());
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_RejectedCommand_DoesNotPublishEventsOrProceedToNextRound()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            configure: f =>
            {
                f.EventHandler.HandleHandler = (_, context, output) =>
                    output.Add(f.CreateCommand(context.Tick, "rejected"));
                f.CommandHandler.HandleHandler = (command, _) => SimulationTestData.Rejected(
                    command.Id,
                    ErrorCode.DomainRejected,
                    "business rejected.");
            });
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.False(result.WorldFatalFailure);
        Assert.Null(result.FatalError);
        Assert.Equal(1, result.EventsDispatched);
        Assert.Equal(0, result.CommandsCommitted);
        Assert.Equal(1, result.RoundsExecuted);
        CommandResult commandResult = Assert.Single(result.CommandResults);
        Assert.False(commandResult.Accepted);
        Assert.Equal(ErrorCode.DomainRejected, commandResult.ErrorCode);
        Assert.Empty(commandResult.Events);
        Assert.Single(fixture.EventHandler.Calls);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_OptionalHandlerFailure_IsIsolatedAsNonFatalDiagnostic()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Optional,
            configure: f => f.EventHandler.HandleHandler = (_, _, _) => Result<Unit>.Failure(
                new GsrError(ErrorCode.DomainRejected, "optional rule rejected.")));
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.False(result.WorldFatalFailure);
        Assert.Null(result.FatalError);
        Assert.Equal(1, result.EventsDispatched);
        Assert.Equal(0, result.CommandsCommitted);
        GsrError diagnostic = Assert.Single(result.NonFatalDiagnostics);
        Assert.Equal(ErrorCode.DomainRejected, diagnostic.Code);
        Assert.Equal("optional rule rejected.", diagnostic.Message);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_OptionalHandlerThrows_IsIsolatedAsNonFatalDiagnostic()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Telemetry,
            configure: f => f.EventHandler.HandleHandler = (_, _, _) =>
                throw new InvalidOperationException("telemetry handler boom"));
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.False(result.WorldFatalFailure);
        Assert.Null(result.FatalError);
        Assert.Equal(1, result.EventsDispatched);
        GsrError diagnostic = Assert.Single(result.NonFatalDiagnostics);
        Assert.Equal(ErrorCode.InternalError, diagnostic.Code);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_RequiredHandlerFailure_ReturnsWorldFatalFailure()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            configure: f => f.EventHandler.HandleHandler = (_, _, _) => Result<Unit>.Failure(
                new GsrError(ErrorCode.DomainRejected, "required handler failed.")));
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.True(result.WorldFatalFailure);
        Assert.NotNull(result.FatalError);
        Assert.Equal(ErrorCode.DomainRejected, result.FatalError.Value.Code);
        Assert.Equal("required handler failed.", result.FatalError.Value.Message);
        Assert.Equal(1, result.EventsDispatched);
        Assert.Equal(0, result.CommandsCommitted);
        Assert.Empty(result.NonFatalDiagnostics);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_InitialEventsExceedQueueCapacity_ReturnsWorldFatalFailureWithoutDispatching()
    {
        CausalFixture fixture = CreateFixture(EventRequirement.Required, queueCapacity: 1);
        EventEnvelope first = fixture.NextEvent(10, "first");
        EventEnvelope second = fixture.NextEvent(10, "second");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { first, second });

        Assert.True(result.WorldFatalFailure);
        Assert.NotNull(result.FatalError);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, result.FatalError.Value.Code);
        Assert.Equal(0, result.EventsDispatched);
        Assert.Equal(0, result.CommandsCommitted);
        Assert.Equal(0, result.RoundsExecuted);
        Assert.Empty(fixture.EventHandler.Calls);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_FollowUpEventsExceedQueueCapacity_ReturnsWorldFatalFailureAndKeepsCommandResult()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            queueCapacity: 1,
            configure: f =>
            {
                f.EventHandler.HandleHandler = (_, context, output) =>
                    output.Add(f.CreateCommand(context.Tick, "capacity"));
                f.CommandHandler.HandleHandler = (command, context) => SimulationTestData.Accepted(
                    command.Id,
                    f.NextEvent(context.Tick, "follow-one"),
                    f.NextEvent(context.Tick, "follow-two"));
            });
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1000,
            new[] { seed });

        Assert.True(result.WorldFatalFailure);
        Assert.NotNull(result.FatalError);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, result.FatalError.Value.Code);
        Assert.Equal(1, result.EventsDispatched);
        Assert.Equal(1, result.CommandsCommitted);
        CommandResult committed = Assert.Single(result.CommandResults);
        Assert.True(committed.Accepted);
        Assert.Equal(0, fixture.Queue.Count);
    }

    [Fact]
    public void Run_EventBudgetExceeded_ReturnsWorldFatalFailureAndRetainsPendingEvent()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            configure: f =>
            {
                f.EventHandler.HandleHandler = (_, context, output) =>
                    output.Add(f.CreateCommand(context.Tick, "budget"));
                f.CommandHandler.HandleHandler = (command, context) => SimulationTestData.Accepted(
                    command.Id,
                    f.NextEvent(context.Tick, "next-round"));
            });
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1,
            maxCommands: 1000,
            new[] { seed });

        Assert.True(result.WorldFatalFailure);
        Assert.NotNull(result.FatalError);
        Assert.Equal(ErrorCode.BudgetExceeded, result.FatalError.Value.Code);
        Assert.Equal(1, result.EventsDispatched);
        Assert.Equal(1, result.CommandsCommitted);
        Assert.Equal(1, fixture.Queue.Count);
        Assert.Single(fixture.EventHandler.Calls);
    }

    [Fact]
    public void Run_CommandBudgetExceeded_DoesNotCommitAnyProposals()
    {
        CausalFixture fixture = CreateFixture(
            EventRequirement.Required,
            configure: f => f.EventHandler.HandleHandler = (_, context, output) =>
            {
                Result<Unit> first = output.Add(f.CreateCommand(context.Tick, "first"));
                if (!first.IsSuccess)
                {
                    return first;
                }

                return output.Add(f.CreateCommand(context.Tick, "second"));
            });
        EventEnvelope seed = fixture.NextEvent(10, "seed");

        CausalLoopResult result = fixture.Loop.Run(
            10,
            maxRounds: 8,
            maxEvents: 1000,
            maxCommands: 1,
            new[] { seed });

        Assert.True(result.WorldFatalFailure);
        Assert.NotNull(result.FatalError);
        Assert.Equal(ErrorCode.BudgetExceeded, result.FatalError.Value.Code);
        Assert.Equal(0, result.CommandsCommitted);
        Assert.Empty(result.CommandResults);
        Assert.Empty(fixture.CommandHandler.Executed);
        Assert.Equal(1, result.EventsDispatched);
    }

    private static CausalFixture CreateFixture(
        EventRequirement requirement,
        int queueCapacity = 64,
        int maxProposalPerRound = 1024,
        Action<CausalFixture>? configure = null)
    {
        return new CausalFixture(
            requirement,
            queueCapacity,
            maxProposalPerRound,
            configure);
    }

    private sealed class CausalFixture
    {
        private readonly IncrementalIdSource _ids = new();

        public CausalFixture(
            EventRequirement requirement,
            int queueCapacity,
            int maxProposalPerRound,
            Action<CausalFixture>? configure)
        {
            WorldId = SimulationTestData.WorldId;
            EventType = new EventTypeId("gsr.test.causal");
            PayloadSchema = new SchemaId("gsr.test.causal-payload");
            Registry = new EventSchemaRegistry();
            Result<Unit> descriptorRegistration = Registry.Register(new EventTypeDescriptor(
                EventType,
                1,
                PayloadSchema,
                0,
                0,
                requirement));
            Assert.True(descriptorRegistration.IsSuccess, descriptorRegistration.Error.Message);
            Subscriptions = new EventSubscriptionIndex();
            EventHandler = new TestEventHandler((_, _, _) => Result<Unit>.Success(Unit.Value));
            Result<Unit> subscriptionRegistration = Subscriptions.Register<TestGameEvent>(
                EventType,
                1,
                SimulationTestData.SubscriberId(1),
                new TestEventPayloadReader(EventType),
                EventHandler);
            Assert.True(subscriptionRegistration.IsSuccess, subscriptionRegistration.Error.Message);
            Queue = new BoundedEventQueue(queueCapacity, new StableId(90, 1), Registry);
            Dispatcher = new EventDispatcher(
                Registry,
                Subscriptions,
                Queue,
                new EventDispatcherOptions { MaxCommandProposalsPerRound = maxProposalPerRound });
            CommandHandler = new TestCommandHandler(
                (command, _) => SimulationTestData.Accepted(command.Id));
            CommandHandlerRegistry handlers = new();
            Result<Unit> handlerRegistration = handlers.Register<TestCommand>(
                SimulationTestData.CommandSchema,
                1,
                CommandHandler);
            Assert.True(handlerRegistration.IsSuccess, handlerRegistration.Error.Message);
            CommitCoordinator = new CommitCoordinator(
                WorldId,
                handlers,
                new TestEnvelopeProvider(WorldId));
            Loop = new CausalEventLoop(WorldId, Dispatcher, CommitCoordinator, Queue, Queue);
            configure?.Invoke(this);
        }

        public WorldId WorldId { get; }

        public EventTypeId EventType { get; }

        public SchemaId PayloadSchema { get; }

        public EventSchemaRegistry Registry { get; }

        public EventSubscriptionIndex Subscriptions { get; }

        public BoundedEventQueue Queue { get; }

        public EventDispatcher Dispatcher { get; }

        public TestEventHandler EventHandler { get; }

        public TestCommandHandler CommandHandler { get; }

        public CommitCoordinator CommitCoordinator { get; }

        public CausalEventLoop Loop { get; }

        public TestCommand CreateCommand(long tick, string label)
            => new(_ids.NextCommandId(), SimulationTestData.CommandSchema, 1, tick, label);

        public EventEnvelope NextEvent(long tick, string payload)
            => SimulationTestData.Event(
                _ids.NextEventId(),
                WorldId,
                tick,
                payload,
                EventType,
                PayloadSchema);
    }
}
