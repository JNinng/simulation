using System.Globalization;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Random;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Runtime.UnitTests.Simulation;

public sealed class SimulationHeadlessKernelTests
{
    private const int TickCount = 100_000;
    private const ulong WorldSeed = 0x1234_5678_9ABC_DEF0UL;
    private const long TimerDueTick = 50_000;

    [Fact]
    public void AdvanceOneTick_HeadlessFakeDomains100kTicks_CompletesDeterministicallyWithStableHashes()
    {
        HeadlessRunResult first = RunHeadless(TickCount);
        HeadlessRunResult second = RunHeadless(TickCount);

        Assert.True(first.AllTicksCompleted, first.FailureMessage);
        Assert.Equal(WorldState.Active, first.FinalState);
        Assert.Equal(TickCount, first.CompletedTick);
        Assert.True(first.PhaseOrderValid, "Phase order diverged during headless run.");
        Assert.Equal(TickCount * 11L, first.PhaseCallbackCount);
        foreach (TickPhase phase in ExpectedPhases)
        {
            Assert.Equal(TickCount, first.PhaseCounts[(int)phase]);
        }

        Assert.Equal(0, first.PhaseCounts[(int)TickPhase.Idle]);
        Assert.Equal(0, first.PhaseCounts[(int)TickPhase.Faulted]);
        Assert.Equal(TickCount * 2, first.CommandCount);
        Assert.Equal(TickCount, first.EventHandlerCount);
        Assert.Equal(TickCount * 2L, first.ProcessorExecutions);
        Assert.Equal(TickCount, first.TimeElapsedUnits);
        Assert.Equal(TickCount, first.TimeLastAdvancedTick);
        Assert.Equal((ulong)TickCount, first.RngDrawCount);
        Assert.Equal(TickCount, first.TimerDeliveryCalls);
        Assert.Equal(1, first.TimerDeliveredCount);
        Assert.Equal(TimerDueTick, first.TimerDeliveredTick);
        Assert.Equal(TickCount, first.LastBarrierGeneration);

        Assert.True(second.AllTicksCompleted, second.FailureMessage);
        Assert.Equal(first.FinalState, second.FinalState);
        Assert.Equal(first.CompletedTick, second.CompletedTick);
        Assert.Equal(first.PhaseOrderValid, second.PhaseOrderValid);
        Assert.Equal(first.PhaseCallbackCount, second.PhaseCallbackCount);
        Assert.Equal(first.PhaseCounts.ToArray(), second.PhaseCounts.ToArray());
        Assert.Equal(first.PhaseHash, second.PhaseHash);
        Assert.Equal(first.CommandHash, second.CommandHash);
        Assert.Equal(first.EventHandlerHash, second.EventHandlerHash);
        Assert.Equal(first.RngFold, second.RngFold);
        Assert.Equal(first.CommandCount, second.CommandCount);
        Assert.Equal(first.EventHandlerCount, second.EventHandlerCount);
        Assert.Equal(first.ProcessorExecutions, second.ProcessorExecutions);
        Assert.Equal(first.TimeElapsedUnits, second.TimeElapsedUnits);
        Assert.Equal(first.TimeLastAdvancedTick, second.TimeLastAdvancedTick);
        Assert.Equal(first.RngDrawCount, second.RngDrawCount);
        Assert.Equal(first.TimerDeliveryCalls, second.TimerDeliveryCalls);
        Assert.Equal(first.TimerDeliveredCount, second.TimerDeliveredCount);
        Assert.Equal(first.TimerDeliveredTick, second.TimerDeliveredTick);
        Assert.Equal(first.LastBarrierGeneration, second.LastBarrierGeneration);
    }

    private static HeadlessRunResult RunHeadless(int tickCount)
    {
        WorldId worldId = SimulationTestData.WorldId;
        ulong epoch = SimulationTestData.Epoch;
        TimeDomainId domain = SimulationTestData.GameDomain;
        TimeDomainService timeService = new(
            new SimulationTick(0),
            new[]
            {
                new TimeDomainState(
                    domain,
                    0,
                    0,
                    new RationalRate(1, 1),
                    false,
                    TimeDomainPausePolicy.Freeze,
                    0),
            });
        RngService rngService = new(worldId, WorldSeed);
        Result<IRandomStream> streamResult = rngService.Open(new RngStreamKey(
            worldId,
            new StableId(5, 5),
            "headless",
            1));
        Assert.True(streamResult.IsSuccess, streamResult.Error.Message);
        IRandomStream stream = streamResult.Value;

        TimerService timerService = new();
        Result<Unit> timerKindRegistration = timerService.RegisterTimerKind(
            new TimerKindDescriptor(new TimerKindId("gsr.test.headless-timer"), OwnerMissingPolicy.Remove));
        Assert.True(timerKindRegistration.IsSuccess, timerKindRegistration.Error.Message);
        Result<TimerId> timerSchedule = timerService.Schedule(new TimerRecord(
            new TimerId(new StableId(7, 7)),
            null,
            new TimerKindId("gsr.test.headless-timer"),
            domain,
            TimerDueTick,
            null,
            TimerRepeatPolicy.OneShot,
            TimerCatchUpPolicy.CatchUp,
            new SchemaId("gsr.test.headless-timer-payload"),
            1,
            ReadOnlyMemory<byte>.Empty,
            false,
            1));
        Assert.True(timerSchedule.IsSuccess, timerSchedule.Error.Message);
        HeadlessTimerDelivery timerDelivery = new(timeService, timerService, domain);

        EventTypeId eventType = new("gsr.test.headless-rng-event");
        SchemaId eventPayloadSchema = new("gsr.test.headless-rng-event-payload");
        EventSchemaRegistry eventRegistry = new();
        Result<Unit> eventDescriptorRegistration = eventRegistry.Register(new EventTypeDescriptor(
            eventType,
            1,
            eventPayloadSchema,
            0,
            0,
            EventRequirement.Required));
        Assert.True(eventDescriptorRegistration.IsSuccess, eventDescriptorRegistration.Error.Message);
        EventSubscriptionIndex subscriptions = new();
        HeadlessEventHandler eventHandler = new();
        Result<Unit> subscriptionRegistration = subscriptions.Register<TestGameEvent>(
            eventType,
            1,
            new StableId(31, 1),
            new TestEventPayloadReader(eventType),
            eventHandler);
        Assert.True(subscriptionRegistration.IsSuccess, subscriptionRegistration.Error.Message);
        BoundedEventQueue eventQueue = new(1024, new StableId(90, 1), eventRegistry);
        EventDispatcher eventDispatcher = new(eventRegistry, subscriptions, eventQueue);

        HeadlessCommandHandler commandHandler = new(
            worldId,
            eventType,
            eventPayloadSchema);
        CommandHandlerRegistry commandHandlers = new();
        Result<Unit> handlerRegistration = commandHandlers.Register<TestCommand>(
            SimulationTestData.CommandSchema,
            1,
            commandHandler);
        Assert.True(handlerRegistration.IsSuccess, handlerRegistration.Error.Message);
        CommitCoordinator commitCoordinator = new(
            worldId,
            commandHandlers,
            new TestEnvelopeProvider(worldId));
        CausalEventLoop causalLoop = new(
            worldId,
            eventDispatcher,
            commitCoordinator,
            eventQueue,
            eventQueue);

        ulong rngFold = HeadlessHash.Offset;
        HeadlessProcessor rngProcessor = new(
            new ProcessorDescriptor(
                "sys.headless.rng",
                "proc.headless.rng",
                ProcessorPhase.DomainPreUpdate,
                Array.Empty<ResourceAccess>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                domain,
                1,
                false,
                DeterminismClass.Deterministic,
                ProcessorFailurePolicy.FaultWorld,
                10,
                10),
            (context, output) =>
            {
                ulong draw = stream.NextUInt64();
                rngFold = HeadlessHash.Fold(rngFold, draw);
                long tick = context.Tick.Value;
                TestCommand command = new(
                    new CommandId(new StableId(11, (ulong)tick)),
                    SimulationTestData.CommandSchema,
                    1,
                    tick,
                    string.Create(CultureInfo.InvariantCulture, $"rng:{draw:X16}"));
                _ = output.Add(command);
            });
        HeadlessProcessor resolveProcessor = new(
            new ProcessorDescriptor(
                "sys.headless.resolve",
                "proc.headless.resolve",
                ProcessorPhase.DomainResolve,
                Array.Empty<ResourceAccess>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                domain,
                1,
                false,
                DeterminismClass.Deterministic,
                ProcessorFailurePolicy.FaultWorld,
                10,
                10),
            (context, output) =>
            {
                long tick = context.Tick.Value;
                TestCommand command = new(
                    new CommandId(new StableId(12, (ulong)tick)),
                    SimulationTestData.CommandSchema,
                    1,
                    tick,
                    "tick:" + tick.ToString(CultureInfo.InvariantCulture));
                _ = output.Add(command);
            });
        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(
            0,
            new ISimulationProcessor[] { resolveProcessor, rngProcessor });
        Assert.True(planResult.IsSuccess, planResult.Error.Message);
        SchedulePlanProcessorScheduler scheduler = new(planResult.Value);

        HeadlessPhaseObserver phaseObserver = new();
        HeadlessSnapshotBarrier barrier = new();
        TickCoordinator coordinator = new(
            new WorldOptions(worldId, WorldSeed, 8, 100_000, 100_000),
            epoch,
            new HeadlessInputIngress(),
            timeService,
            timerDelivery,
            new HeadlessSnapshotFactory(worldId, epoch),
            scheduler,
            commitCoordinator,
            causalLoop,
            new HeadlessLifecycleMaintenance(),
            new HeadlessInvariantValidator(),
            barrier,
            modules: null,
            services: null,
            objectRegistry: null,
            phaseObserver: phaseObserver);
        Result<Unit> configure = coordinator.Configure();
        Assert.True(configure.IsSuccess, configure.Error.Message);
        Result<Unit> initialize = coordinator.Initialize();
        Assert.True(initialize.IsSuccess, initialize.Error.Message);

        string? failureMessage = null;
        for (int tick = 1; tick <= tickCount; tick++)
        {
            TickResult result = coordinator.AdvanceOneTick();
            if (result.Status != TickStatus.Completed ||
                result.AttemptedTick != tick ||
                result.CompletedTick != tick)
            {
                string errors = string.Join(
                    "; ",
                    result.Errors.Select(error => error.Code + ":" + error.Message));
                failureMessage =
                    $"Tick {tick}: status={result.Status}; attempted={result.AttemptedTick}; " +
                    $"completed={result.CompletedTick}; errors={errors}.";
                break;
            }
        }

        WorldState finalState = coordinator.State;
        long completedTick = coordinator.CompletedTick;
        Result<TimeDomainState> domainState = timeService.GetDomain(domain);
        Assert.True(domainState.IsSuccess, domainState.Error.Message);
        long elapsedUnits = domainState.Value.ElapsedUnits;
        long lastAdvancedTick = domainState.Value.LastAdvancedTick;
        ulong drawCount = stream.DrawCount;
        ulong commandHash = commandHandler.Hash;
        int commandCount = commandHandler.Count;
        ulong eventHash = eventHandler.Hash;
        int eventHandlerCount = eventHandler.Count;
        long processorExecutions = rngProcessor.Executions + resolveProcessor.Executions;
        long timerDeliveryCalls = timerDelivery.CallCount;
        long timerDeliveredCount = timerDelivery.DeliveredCount;
        long timerDeliveredTick = timerDelivery.DeliveredTick;
        long barrierGeneration = barrier.LastGeneration;
        bool phaseOrderValid = phaseObserver.OrderValid;
        long phaseCallbackCount = phaseObserver.CallbackCount;
        long[] phaseCounts = phaseObserver.PhaseCounts.ToArray();
        ulong phaseHash = phaseObserver.Hash;
        coordinator.Dispose();

        return new HeadlessRunResult(
            completedTick,
            failureMessage is null,
            failureMessage,
            finalState,
            phaseOrderValid,
            phaseCallbackCount,
            phaseCounts,
            phaseHash,
            commandHash,
            eventHash,
            rngFold,
            commandCount,
            eventHandlerCount,
            processorExecutions,
            elapsedUnits,
            lastAdvancedTick,
            drawCount,
            timerDeliveryCalls,
            timerDeliveredCount,
            timerDeliveredTick,
            barrierGeneration);
    }

    private static readonly TickPhase[] ExpectedPhases =
    {
        TickPhase.InputFreeze,
        TickPhase.TimeAdvance,
        TickPhase.TimerDelivery,
        TickPhase.DomainPreUpdate,
        TickPhase.DomainResolve,
        TickPhase.Commit,
        TickPhase.CausalRounds,
        TickPhase.LifecycleMaintenance,
        TickPhase.InvariantCheck,
        TickPhase.TickComplete,
        TickPhase.SnapshotBarrier,
    };

    private sealed record HeadlessRunResult(
        long CompletedTick,
        bool AllTicksCompleted,
        string? FailureMessage,
        WorldState FinalState,
        bool PhaseOrderValid,
        long PhaseCallbackCount,
        long[] PhaseCounts,
        ulong PhaseHash,
        ulong CommandHash,
        ulong EventHandlerHash,
        ulong RngFold,
        int CommandCount,
        int EventHandlerCount,
        long ProcessorExecutions,
        long TimeElapsedUnits,
        long TimeLastAdvancedTick,
        ulong RngDrawCount,
        long TimerDeliveryCalls,
        long TimerDeliveredCount,
        long TimerDeliveredTick,
        long LastBarrierGeneration);

    private static class HeadlessHash
    {
        public const ulong Offset = 14695981039346656037UL;

        public static ulong Fold(ulong hash, ulong value)
        {
            hash ^= value;
            return unchecked(hash * 1099511628211UL);
        }

        public static ulong Fold(ulong hash, string value)
        {
            for (int index = 0; index < value.Length; index++)
            {
                hash = Fold(hash, value[index]);
            }

            return Fold(hash, (ulong)value.Length);
        }
    }

    private sealed class HeadlessInputIngress : IInputIngress
    {
        public TickInput Freeze(long targetTick)
        {
            return new TickInput(
                targetTick,
                Array.Empty<ICommand>(),
                Array.Empty<CommandResult>(),
                0);
        }
    }

    private sealed class HeadlessSnapshotFactory : ITickSnapshotFactory
    {
        private readonly WorldId _worldId;
        private readonly ulong _epoch;

        public HeadlessSnapshotFactory(WorldId worldId, ulong epoch)
        {
            _worldId = worldId;
            _epoch = epoch;
        }

        public TickReadSnapshot Create(long tick)
        {
            return new TickReadSnapshot(_worldId, _epoch, tick, tick);
        }
    }

    private sealed class HeadlessTimerDelivery : ITimerDelivery
    {
        private readonly ITimeService _timeService;
        private readonly ITimerService _timerService;
        private readonly TimeDomainId _domain;

        public HeadlessTimerDelivery(
            ITimeService timeService,
            ITimerService timerService,
            TimeDomainId domain)
        {
            _timeService = timeService;
            _timerService = timerService;
            _domain = domain;
        }

        public long CallCount { get; private set; }

        public long DeliveredCount { get; private set; }

        public long DeliveredTick { get; private set; }

        public Result<int> DeliverDue(long tick, int maxTimers)
        {
            CallCount++;
            Result<TimeDomainState> domainState = _timeService.GetDomain(_domain);
            if (!domainState.IsSuccess)
            {
                return Result<int>.Failure(domainState.Error);
            }

            IReadOnlyList<TimerRecord> due = _timerService.PopDue(
                _domain,
                domainState.Value.ElapsedUnits,
                maxTimers);
            if (due.Count > 0)
            {
                DeliveredCount += due.Count;
                DeliveredTick = tick;
            }

            return Result<int>.Success(due.Count);
        }
    }

    private sealed class HeadlessCommandHandler : ICommandHandler<TestCommand>
    {
        private readonly WorldId _worldId;
        private readonly EventTypeId _eventType;
        private readonly SchemaId _eventPayloadSchema;

        public HeadlessCommandHandler(
            WorldId worldId,
            EventTypeId eventType,
            SchemaId eventPayloadSchema)
        {
            _worldId = worldId;
            _eventType = eventType;
            _eventPayloadSchema = eventPayloadSchema;
        }

        public int Count { get; private set; }

        public ulong Hash { get; private set; } = HeadlessHash.Offset;

        public CommandResult Handle(in TestCommand command, in CommandContext context)
        {
            Count++;
            Hash = HeadlessHash.Fold(Hash, command.Label);
            Hash = HeadlessHash.Fold(Hash, (ulong)context.Tick);
            if (!command.Label.StartsWith("rng:", StringComparison.Ordinal))
            {
                return new CommandResult(
                    command.Id,
                    true,
                    ErrorCode.None,
                    null,
                    1,
                    Array.Empty<EventEnvelope>());
            }

            EventEnvelope envelope = new(
                new EventId(new StableId(40, command.Id.Value.Low)),
                _eventType,
                _worldId,
                context.Tick,
                SimulationTestData.GameDomain,
                context.Tick,
                null,
                new CausalityId(new StableId(41, command.Id.Value.Low)),
                null,
                0,
                0,
                _eventPayloadSchema,
                1,
                Encoding.UTF8.GetBytes(command.Label));
            return new CommandResult(
                command.Id,
                true,
                ErrorCode.None,
                null,
                1,
                Array.AsReadOnly(new[] { envelope }));
        }
    }

    private sealed class HeadlessEventHandler : IEventHandler<TestGameEvent>
    {
        public int Count { get; private set; }

        public ulong Hash { get; private set; } = HeadlessHash.Offset;

        public Result<Unit> Handle(
            in TestGameEvent gameEvent,
            in EventHandlingContext context,
            ICommandProposalSink output)
        {
            Count++;
            Hash = HeadlessHash.Fold(Hash, gameEvent.Name);
            Hash = HeadlessHash.Fold(Hash, (ulong)context.Tick);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class HeadlessProcessor : ISimulationProcessor
    {
        private readonly Action<ProcessorContext, IntentBuffer> _execute;

        public HeadlessProcessor(
            ProcessorDescriptor descriptor,
            Action<ProcessorContext, IntentBuffer> execute)
        {
            Descriptor = descriptor;
            _execute = execute;
        }

        public ProcessorDescriptor Descriptor { get; }

        public long Executions { get; private set; }

        public void Execute(in ProcessorContext context, IntentBuffer output)
        {
            Executions++;
            _execute(context, output);
        }
    }

    private sealed class HeadlessPhaseObserver : ITickPhaseObserver
    {
        public long CallbackCount { get; private set; }

        public bool OrderValid { get; private set; } = true;

        public long[] PhaseCounts { get; } = new long[13];

        public ulong Hash { get; private set; } = HeadlessHash.Offset;

        public void OnPhaseEntered(TickPhase phase, long tick)
        {
            int expectedIndex = (int)(CallbackCount % ExpectedPhases.Length);
            long expectedTick = (CallbackCount / ExpectedPhases.Length) + 1;
            if (ExpectedPhases[expectedIndex] != phase || tick != expectedTick)
            {
                OrderValid = false;
            }

            PhaseCounts[(int)phase]++;
            Hash = HeadlessHash.Fold(Hash, ((ulong)(byte)phase) | ((ulong)tick << 8));
            CallbackCount++;
        }
    }

    private sealed class HeadlessLifecycleMaintenance : ILifecycleMaintenance
    {
        public Result<Unit> Run(long tick) => Result<Unit>.Success(Unit.Value);
    }

    private sealed class HeadlessInvariantValidator : IWorldInvariantValidator
    {
        public Result<Unit> Validate(long tick) => Result<Unit>.Success(Unit.Value);
    }

    private sealed class HeadlessSnapshotBarrier : ISnapshotBarrier
    {
        public long LastGeneration { get; private set; }

        public Result<long> Publish(long completedTick)
        {
            LastGeneration = completedTick;
            return Result<long>.Success(completedTick);
        }
    }
}
