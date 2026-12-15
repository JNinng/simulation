using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.IntegrationTests.FaultInjection;

public sealed class ProcessorAndRunnerFaultTests
{
    private static readonly WorldId FixtureWorld = new(0x77, 0x88);
    private static readonly SchemaId FaultCommandSchema = new("gsr.test.fault-command");
    private static readonly TimeDomainId FaultDomain = new("fault.game");

    [Fact]
    public void ProcessorThrowsException_FaultsWorldWithCoreInvariantAndRejectsFurtherTicks()
    {
        RunnerFixture fixture = CreateFixture(processor: new ThrowingProcessor());

        TickResult result = fixture.Coordinator.AdvanceOneTick();

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(0, result.CompletedTick);
        Assert.Contains(
            result.Errors,
            error => error.Code == ErrorCode.CoreInvariantViolation &&
                error.Message.Contains("Simulation processor threw", StringComparison.Ordinal));
        Assert.Equal(WorldState.Faulted, fixture.Coordinator.State);
        Assert.Equal(0, fixture.Coordinator.CompletedTick);
        TickResult secondTick = fixture.Coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Faulted, secondTick.Status);
        Assert.Equal(0, secondTick.CompletedTick);
        Assert.Contains(secondTick.Errors, error => error.Code == ErrorCode.InvalidState);
    }

    [Fact]
    public void CausalLoopCoreInvariantFailure_FaultsWorldWithoutAdvancingCompletedTick()
    {
        GsrError fatalError = new(
            ErrorCode.CoreInvariantViolation,
            "Injected undo failure propagated as a core invariant.");
        RunnerFixture fixture = CreateFixture(
            causalOverride: new FixedCausalLoop(new CausalLoopResult(
                WorldFatalFailure: true,
                FatalError: fatalError,
                CommandResults: Array.Empty<CommandResult>(),
                NonFatalDiagnostics: Array.Empty<GsrError>(),
                EventsDispatched: 0,
                CommandsCommitted: 0,
                RoundsExecuted: 1)));

        TickResult result = fixture.Coordinator.AdvanceOneTick();

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Contains(
            result.Errors,
            error => error.Code == ErrorCode.CoreInvariantViolation &&
                error.Message.Contains("undo failure", StringComparison.Ordinal));
        Assert.Equal(WorldState.Faulted, fixture.Coordinator.State);
        Assert.Equal(0, fixture.Coordinator.CompletedTick);
        TickResult secondTick = fixture.Coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Faulted, secondTick.Status);
        Assert.Equal(0, secondTick.CompletedTick);
    }

    [Fact]
    public void CommitCoordinatorReturnsInvalidBatch_FaultsWorldWithoutCompletingTick()
    {
        RunnerFixture fixture = CreateFixture(commitOverride: new InvalidBatchCommitCoordinator());

        TickResult result = fixture.Coordinator.AdvanceOneTick();

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Contains(
            result.Errors,
            error => error.Code == ErrorCode.CoreInvariantViolation &&
                error.Message.Contains("null result list", StringComparison.Ordinal));
        Assert.Equal(WorldState.Faulted, fixture.Coordinator.State);
    }

    [Fact]
    public void SnapshotBarrierFailure_ReportsDiagnosticWithoutRollingBackCommittedTickOrState()
    {
        int handlerInvocations = 0;
        GsrError barrierError = new(
            ErrorCode.IoFailure,
            "Injected snapshot write failure.");
        RunnerFixture fixture = CreateFixture(
            commands: new[] { CreateCommand(1, 1, "commit-once") },
            handler: (command, context) =>
            {
                _ = context;
                handlerInvocations++;
                return Accepted(command.Id);
            },
            barrierOverride: new FailingSnapshotBarrier(barrierError));

        TickResult result = fixture.Coordinator.AdvanceOneTick();

        Assert.Equal(TickStatus.Completed, result.Status);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(1, result.CompletedTick);
        Assert.Equal(1, handlerInvocations);
        Assert.Equal(1, fixture.Coordinator.CompletedTick);
        Assert.Equal(WorldState.Active, fixture.Coordinator.State);
        GsrError diagnostic = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.IoFailure, diagnostic.Code);
        Assert.Equal(barrierError.Message, diagnostic.Message);
    }

    [Fact]
    public void CommandHandlerThrows_CommitCoordinatorRejectsOnlyFailingCommandWithoutPartialEvents()
    {
        CommandHandlerRegistry handlers = new();
        FaultCommandHandler handler = new((command, context) =>
        {
            _ = context;
            if (string.Equals(command.Label, "throw", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("handler boom");
            }

            return Accepted(command.Id);
        });
        Result<Unit> registered = handlers.Register<FaultCommand>(
            FaultCommandSchema,
            1,
            handler);
        Assert.True(registered.IsSuccess, registered.Error.Message);
        CommitCoordinator coordinator = new(
            FixtureWorld,
            handlers,
            new FaultEnvelopeProvider(FixtureWorld),
            idempotencyCache: null,
            versionSource: null,
            options: new CommitCoordinatorOptions
            {
                HandlerExceptionPolicy = HandlerExceptionPolicy.CoreInvariantViolation,
            });
        IntentBuffer buffer = new("proc.fault", 0);
        FaultCommand failing = CreateCommand(11, 1, "throw");
        FaultCommand healthy = CreateCommand(12, 1, "healthy");
        Assert.True(buffer.Add(failing).IsSuccess);
        Assert.True(buffer.Add(healthy).IsSuccess);

        CommitBatchResult batch = coordinator.Commit(1, new[] { buffer });

        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(2, batch.Results.Count);
        Assert.Equal(failing.Id, batch.Results[0].CommandId);
        Assert.False(batch.Results[0].Accepted);
        Assert.Equal(ErrorCode.CoreInvariantViolation, batch.Results[0].ErrorCode);
        Assert.Contains("InvalidOperationException: handler boom", batch.Results[0].Reason!, StringComparison.Ordinal);
        Assert.Empty(batch.Results[0].Events);
        Assert.Equal(healthy.Id, batch.Results[1].CommandId);
        Assert.True(batch.Results[1].Accepted);
        Assert.Equal(ErrorCode.None, batch.Results[1].ErrorCode);
        Assert.Equal(2, handler.Executed.Count);
        Assert.Equal(new[] { failing.Id, healthy.Id }, handler.Executed.Select(command => command.Id).ToArray());
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void CommandHandlerRejectsDomainCommand_NoPartialEventsAndLaterCommandStillCommits()
    {
        CommandHandlerRegistry handlers = new();
        FaultCommandHandler handler = new((command, context) =>
        {
            _ = context;
            if (string.Equals(command.Label, "reject", StringComparison.Ordinal))
            {
                return new CommandResult(
                    command.Id,
                    false,
                    ErrorCode.DomainRejected,
                    "insufficient resource",
                    null,
                    Array.Empty<EventEnvelope>());
            }

            return Accepted(command.Id);
        });
        Assert.True(handlers.Register<FaultCommand>(FaultCommandSchema, 1, handler).IsSuccess);
        CommitCoordinator coordinator = new(
            FixtureWorld,
            handlers,
            new FaultEnvelopeProvider(FixtureWorld));
        IntentBuffer buffer = new("proc.fault", 0);
        FaultCommand rejected = CreateCommand(21, 1, "reject");
        FaultCommand accepted = CreateCommand(22, 1, "ok");
        Assert.True(buffer.Add(rejected).IsSuccess);
        Assert.True(buffer.Add(accepted).IsSuccess);

        CommitBatchResult batch = coordinator.Commit(1, new[] { buffer });

        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.False(batch.Results[0].Accepted);
        Assert.Equal(ErrorCode.DomainRejected, batch.Results[0].ErrorCode);
        Assert.Empty(batch.Results[0].Events);
        Assert.True(batch.Results[1].Accepted);
        Assert.Equal(2, handler.Executed.Count);
    }

    private static RunnerFixture CreateFixture(
        IReadOnlyList<ICommand>? commands = null,
        Func<FaultCommand, CommandContext, CommandResult>? handler = null,
        ISimulationProcessor? processor = null,
        ICausalEventLoop? causalOverride = null,
        ICommitCoordinator? commitOverride = null,
        ISnapshotBarrier? barrierOverride = null)
    {
        const ulong Epoch = 5;
        CommandHandlerRegistry handlers = new();
        FaultCommandHandler commandHandler = new(handler ?? ((command, context) =>
        {
            _ = context;
            return Accepted(command.Id);
        }));
        Result<Unit> handlerRegistered = handlers.Register<FaultCommand>(FaultCommandSchema, 1, commandHandler);
        if (!handlerRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Failed to register fixture command handler: " + handlerRegistered.Error.Message);
        }

        CommitCoordinator realCoordinator = new(
            FixtureWorld,
            handlers,
            new FaultEnvelopeProvider(FixtureWorld));
        ICommitCoordinator commits = commitOverride ?? realCoordinator;
        EventSchemaRegistry schemas = new(EventRequirement.Optional);
        EventSubscriptionIndex subscriptions = new();
        BoundedEventQueue queue = new(64, new StableId(0x99, 1), schemas);
        EventDispatcher dispatcher = new(schemas, subscriptions, queue);
        ICausalEventLoop causalLoop = causalOverride ?? new CausalEventLoop(
            FixtureWorld,
            dispatcher,
            commits,
            queue,
            queue);
        TimeDomainService time = new(
            new SimulationTick(0),
            new[]
            {
                new TimeDomainState(
                    FaultDomain,
                    0,
                    0,
                    new RationalRate(1, 1),
                    false,
                    TimeDomainPausePolicy.Freeze,
                    0),
            });
        ISimulationProcessor[] processors = processor is null
            ? Array.Empty<ISimulationProcessor>()
            : new[] { processor };
        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(0, processors);
        if (!planResult.IsSuccess)
        {
            throw new InvalidOperationException("Failed to build fixture schedule plan: " + planResult.Error.Message);
        }

        SchedulePlanProcessorScheduler scheduler = new(planResult.Value);
        ISnapshotBarrier barrier = barrierOverride ?? new SuccessSnapshotBarrier();
        TickCoordinator coordinator = new(
            new WorldOptions(FixtureWorld, 7, 8, 1_000, 1_000),
            Epoch,
            new FaultInputIngress(commands ?? Array.Empty<ICommand>()),
            time,
            new FaultTimerDelivery(),
            new FaultTickSnapshotFactory(FixtureWorld, Epoch),
            scheduler,
            commits,
            causalLoop,
            new FaultLifecycleMaintenance(),
            new FaultInvariantValidator(),
            barrier);
        Result<Unit> configured = coordinator.Configure();
        if (!configured.IsSuccess)
        {
            throw new InvalidOperationException("Failed to configure fixture world: " + configured.Error.Message);
        }

        Result<Unit> initialized = coordinator.Initialize();
        if (!initialized.IsSuccess)
        {
            throw new InvalidOperationException("Failed to initialize fixture world: " + initialized.Error.Message);
        }

        return new RunnerFixture(coordinator, commandHandler);
    }

    private static CommandResult Accepted(CommandId commandId)
    {
        return new CommandResult(
            commandId,
            true,
            ErrorCode.None,
            null,
            1,
            Array.Empty<EventEnvelope>());
    }

    private static FaultCommand CreateCommand(ulong idLow, long targetTick, string label)
    {
        return new FaultCommand(
            new CommandId(new StableId(0xB0, idLow)),
            FaultCommandSchema,
            1,
            targetTick,
            label);
    }

    private sealed class RunnerFixture
    {
        public RunnerFixture(TickCoordinator coordinator, FaultCommandHandler handler)
        {
            Coordinator = coordinator;
            Handler = handler;
        }

        public TickCoordinator Coordinator { get; }

        public FaultCommandHandler Handler { get; }
    }

    private sealed record FaultCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        long TargetTick,
        string Label) : ICommand;

    private sealed class FaultEnvelopeProvider : ICommandEnvelopeProvider
    {
        private readonly WorldId _worldId;

        public FaultEnvelopeProvider(WorldId worldId)
        {
            _worldId = worldId;
        }

        public Result<CommandEnvelope> Resolve(ICommand command)
        {
            if (command is not FaultCommand faultCommand)
            {
                return Result<CommandEnvelope>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Unexpected command type in fault test envelope provider."));
            }

            return Result<CommandEnvelope>.Success(new CommandEnvelope(
                faultCommand.Id,
                _worldId,
                faultCommand.TargetTick,
                "gsr.fault.issuer",
                new IdempotencyKey("idem.fault." + faultCommand.Id.Value.Low.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                null,
                new CausalityId(new StableId(0xCC, faultCommand.Id.Value.Low)),
                faultCommand.Schema,
                faultCommand.SchemaVersion,
                ReadOnlyMemory<byte>.Empty));
        }
    }

    private sealed class FaultCommandHandler : ICommandHandler<FaultCommand>
    {
        private readonly Func<FaultCommand, CommandContext, CommandResult> _handle;

        public FaultCommandHandler(Func<FaultCommand, CommandContext, CommandResult> handle)
        {
            _handle = handle;
        }

        public List<FaultCommand> Executed { get; } = new();

        public CommandResult Handle(in FaultCommand command, in CommandContext context)
        {
            Executed.Add(command);
            return _handle(command, context);
        }
    }

    private sealed class FaultInputIngress : IInputIngress
    {
        private readonly IReadOnlyList<ICommand> _commands;

        public FaultInputIngress(IReadOnlyList<ICommand> commands)
        {
            _commands = commands;
        }

        public TickInput Freeze(long targetTick)
        {
            List<ICommand> frozen = new();
            for (int index = 0; index < _commands.Count; index++)
            {
                ICommand command = _commands[index];
                if (command is FaultCommand faultCommand && faultCommand.TargetTick == targetTick)
                {
                    frozen.Add(faultCommand);
                }
            }

            return new TickInput(
                targetTick,
                Array.AsReadOnly(frozen.ToArray()),
                Array.Empty<CommandResult>(),
                targetTick);
        }
    }

    private sealed class FaultTickSnapshotFactory : ITickSnapshotFactory
    {
        private readonly WorldId _worldId;
        private readonly ulong _epoch;

        public FaultTickSnapshotFactory(WorldId worldId, ulong epoch)
        {
            _worldId = worldId;
            _epoch = epoch;
        }

        public TickReadSnapshot Create(long tick)
        {
            return new TickReadSnapshot(_worldId, _epoch, tick, tick);
        }
    }

    private sealed class FaultTimerDelivery : ITimerDelivery
    {
        public Result<int> DeliverDue(long tick, int maxTimers)
        {
            _ = tick;
            _ = maxTimers;
            return Result<int>.Success(0);
        }
    }

    private sealed class FaultLifecycleMaintenance : ILifecycleMaintenance
    {
        public Result<Unit> Run(long tick)
        {
            _ = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class FaultInvariantValidator : IWorldInvariantValidator
    {
        public Result<Unit> Validate(long tick)
        {
            _ = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class SuccessSnapshotBarrier : ISnapshotBarrier
    {
        public Result<long> Publish(long completedTick)
        {
            return Result<long>.Success(completedTick);
        }
    }

    private sealed class FailingSnapshotBarrier : ISnapshotBarrier
    {
        private readonly GsrError _error;

        public FailingSnapshotBarrier(GsrError error)
        {
            _error = error;
        }

        public Result<long> Publish(long completedTick)
        {
            _ = completedTick;
            return Result<long>.Failure(_error);
        }
    }

    private sealed class ThrowingProcessor : ISimulationProcessor
    {
        public ThrowingProcessor()
        {
            Descriptor = new ProcessorDescriptor(
                "sys.fault",
                "proc.fault.throw",
                ProcessorPhase.DomainResolve,
                Array.Empty<ResourceAccess>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                FaultDomain,
                1,
                false,
                DeterminismClass.Deterministic,
                ProcessorFailurePolicy.FaultWorld,
                10,
                10);
        }

        public ProcessorDescriptor Descriptor { get; }

        public void Execute(in ProcessorContext context, IntentBuffer output)
        {
            _ = context;
            _ = output;
            throw new InvalidOperationException("injected processor failure");
        }
    }

    private sealed class FixedCausalLoop : ICausalEventLoop
    {
        private readonly CausalLoopResult _result;

        public FixedCausalLoop(CausalLoopResult result)
        {
            _result = result;
        }

        public CausalLoopResult Run(
            long tick,
            ushort maxRounds,
            int maxEvents,
            int maxCommands,
            IReadOnlyList<EventEnvelope> initialEvents)
        {
            _ = tick;
            _ = maxRounds;
            _ = maxEvents;
            _ = maxCommands;
            _ = initialEvents;
            return _result;
        }
    }

    private sealed class InvalidBatchCommitCoordinator : ICommitCoordinator
    {
        public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
        {
            _ = tick;
            _ = buffers;
            return new CommitBatchResult(
                tick,
                0,
                0,
                null!,
                Array.Empty<EventId>());
        }
    }
}
