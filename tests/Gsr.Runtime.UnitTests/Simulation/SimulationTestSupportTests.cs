using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Runtime.UnitTests.Simulation;

internal static class SimulationTestData
{
    public static readonly WorldId WorldId = new(10, 20);
    public const ulong Epoch = 7;
    public static readonly SchemaId CommandSchema = new("gsr.test.command");
    public static readonly TimeDomainId GameDomain = new("game");
    public static readonly EventTypeId DefaultEventType = new("gsr.test.event");
    public static readonly SchemaId EventPayloadSchema = new("gsr.test.event-payload");

    public static CommandId CommandId(ulong value) => new(new StableId(1, value));

    public static EventId EventId(ulong value) => new(new StableId(2, value));

    public static StableId SubscriberId(ulong value) => new(3, value);

    public static TestCommand Command(ulong id, long targetTick, string label = "command")
        => new(CommandId(id), CommandSchema, 1, targetTick, label);

    public static EventEnvelope Event(
        EventId id,
        WorldId worldId,
        long tick,
        string payload,
        EventTypeId? type = null,
        SchemaId? payloadSchema = null)
    {
        return new EventEnvelope(
            id,
            type ?? DefaultEventType,
            worldId,
            tick,
            GameDomain,
            tick,
            null,
            new CausalityId(new StableId(9, 1)),
            null,
            0,
            0,
            payloadSchema ?? EventPayloadSchema,
            1,
            Encoding.UTF8.GetBytes(payload));
    }

    public static CommandResult Accepted(CommandId commandId, params EventEnvelope[] events)
        => new(commandId, true, ErrorCode.None, null, 1, Array.AsReadOnly(events));

    public static CommandResult Rejected(
        CommandId commandId,
        ErrorCode errorCode = ErrorCode.DomainRejected,
        string reason = "rejected")
        => new(commandId, false, errorCode, reason, null, Array.Empty<EventEnvelope>());

    public static TickInput EmptyInput(long targetTick)
        => new(targetTick, Array.Empty<ICommand>(), Array.Empty<CommandResult>(), 0);
}

internal sealed record TestCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    long TargetTick,
    string Label) : ICommand;

internal sealed class TestEnvelopeProvider : ICommandEnvelopeProvider
{
    private readonly WorldId _worldId;

    public TestEnvelopeProvider(WorldId worldId)
    {
        _worldId = worldId;
    }

    public Result<CommandEnvelope> Resolve(ICommand command)
    {
        if (command is not TestCommand testCommand)
        {
            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Unexpected command type in test envelope provider."));
        }

        ulong high = testCommand.Id.Value.High;
        ulong low = testCommand.Id.Value.Low;
        return Result<CommandEnvelope>.Success(new CommandEnvelope(
            testCommand.Id,
            _worldId,
            testCommand.TargetTick,
            "test.issuer",
            new IdempotencyKey(
                "idem." +
                high.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                "." +
                low.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            null,
            new CausalityId(new StableId(77, low == 0 ? 1 : low)),
            testCommand.Schema,
            testCommand.SchemaVersion,
            ReadOnlyMemory<byte>.Empty));
    }
}

internal sealed class TestCommandHandler : ICommandHandler<TestCommand>
{
    public TestCommandHandler(Func<TestCommand, CommandContext, CommandResult> handle)
    {
        HandleHandler = handle;
    }

    public Func<TestCommand, CommandContext, CommandResult> HandleHandler { get; set; }

    public List<TestCommand> Executed { get; } = new();

    public CommandResult Handle(in TestCommand command, in CommandContext context)
    {
        Executed.Add(command);
        return HandleHandler(command, context);
    }
}

internal sealed class TestPhaseObserver : ITickPhaseObserver
{
    public List<(TickPhase Phase, long Tick)> Phases { get; } = new();

    public void OnPhaseEntered(TickPhase phase, long tick)
    {
        Phases.Add((phase, tick));
    }

    public TickPhase[] PhaseSequence() => Phases.Select(entry => entry.Phase).ToArray();

    public long[] PhaseTicks() => Phases.Select(entry => entry.Tick).ToArray();
}

internal sealed class TestInputIngress : IInputIngress
{
    public Func<long, TickInput> FreezeHandler { get; set; } = SimulationTestData.EmptyInput;

    public List<long> TargetTicks { get; } = new();

    public TickInput Freeze(long targetTick)
    {
        TargetTicks.Add(targetTick);
        return FreezeHandler(targetTick);
    }
}

internal sealed class TestTickSnapshotFactory : ITickSnapshotFactory
{
    private readonly WorldId _worldId;
    private readonly ulong _epoch;

    public TestTickSnapshotFactory(WorldId worldId, ulong epoch)
    {
        _worldId = worldId;
        _epoch = epoch;
    }

    public Func<long, TickReadSnapshot?> CreateHandler { get; set; } = null!;

    public List<long> Ticks { get; } = new();

    public TickReadSnapshot Create(long tick)
    {
        Ticks.Add(tick);
        if (CreateHandler is null)
        {
            return new TickReadSnapshot(_worldId, _epoch, tick, tick);
        }

        return CreateHandler(tick)!;
    }
}

internal sealed class TestTimeService : ITimeService
{
    private SimulationTick _currentTick;

    public Func<SimulationTick, Result<Unit>>? AdvanceHandler { get; set; }

    public List<long> AdvanceRequests { get; } = new();

    public SimulationTick CurrentTick => _currentTick;

    public Result<TimeDomainState> GetDomain(TimeDomainId id)
        => Result<TimeDomainState>.Failure(new GsrError(ErrorCode.NotFound, "No time domains in test service."));

    public Result<Unit> AdvanceTo(SimulationTick tick)
    {
        AdvanceRequests.Add(tick.Value);
        if (AdvanceHandler is not null)
        {
            Result<Unit> customResult = AdvanceHandler(tick);
            if (!customResult.IsSuccess)
            {
                return customResult;
            }
        }

        if (tick.Value <= _currentTick.Value)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "AdvanceTo requires a strictly greater tick."));
        }

        _currentTick = tick;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> SetRate(TimeDomainId id, RationalRate rate)
        => Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "No time domains in test service."));

    public Result<Unit> SetPaused(TimeDomainId id, bool paused)
        => Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "No time domains in test service."));

    public long ConvertDurationToDomainUnits(TimeDomainId id, long durationUnits)
        => throw new InvalidOperationException("Time conversion is not used in simulation runner tests.");
}

internal sealed class TestTimerDelivery : ITimerDelivery
{
    public Func<long, int, Result<int>> Handler { get; set; } = (_, _) => Result<int>.Success(0);

    public List<(long Tick, int MaxTimers)> Calls { get; } = new();

    public Result<int> DeliverDue(long tick, int maxTimers)
    {
        Calls.Add((tick, maxTimers));
        return Handler(tick, maxTimers);
    }
}

internal sealed class TestLifecycleMaintenance : ILifecycleMaintenance
{
    public Func<long, Result<Unit>> Handler { get; set; } = _ => Result<Unit>.Success(Unit.Value);

    public List<long> Ticks { get; } = new();

    public Result<Unit> Run(long tick)
    {
        Ticks.Add(tick);
        return Handler(tick);
    }
}

internal sealed class TestTickCompletion : ITickCompletion
{
    public Func<long, Result<Unit>> Handler { get; set; } = _ => Result<Unit>.Success(Unit.Value);

    public List<long> Ticks { get; } = new();

    public Result<Unit> MarkCompleted(long tick)
    {
        Ticks.Add(tick);
        return Handler(tick);
    }
}

internal sealed class TestWorldInvariantValidator : IWorldInvariantValidator
{
    public Func<long, Result<Unit>> Handler { get; set; } = _ => Result<Unit>.Success(Unit.Value);

    public List<long> Ticks { get; } = new();

    public Result<Unit> Validate(long tick)
    {
        Ticks.Add(tick);
        return Handler(tick);
    }
}

internal sealed class TestSnapshotBarrier : ISnapshotBarrier
{
    public Func<long, Result<long>> Handler { get; set; } = tick => Result<long>.Success(tick);

    public List<long> Ticks { get; } = new();

    public Result<long> Publish(long completedTick)
    {
        Ticks.Add(completedTick);
        return Handler(completedTick);
    }
}

internal sealed class TestCommitCoordinator : ICommitCoordinator
{
    public Func<long, IReadOnlyList<IntentBuffer>, CommitBatchResult> Handler { get; set; } =
        (tick, _) => new CommitBatchResult(
            tick,
            0,
            0,
            Array.Empty<CommandResult>(),
            Array.Empty<EventId>());

    public List<long> Ticks { get; } = new();

    public List<IReadOnlyList<IntentBuffer>> ReceivedBuffers { get; } = new();

    public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
    {
        Ticks.Add(tick);
        ReceivedBuffers.Add(buffers.ToArray());
        return Handler(tick, buffers);
    }
}

internal sealed class TestProcessorScheduler : IProcessorScheduler
{
    public SchedulePlan ActivePlan { get; } = new(
        0,
        Array.AsReadOnly(Array.Empty<IReadOnlyList<ISimulationProcessor>>()));

    public Func<ProcessorPhase, ProcessorContext, IList<IntentBuffer>, Result<Unit>> Handler { get; set; } =
        (_, _, _) => Result<Unit>.Success(Unit.Value);

    public List<(ProcessorPhase Phase, long Tick, TickReadSnapshot Snapshot)> Calls { get; } = new();

    public Result<Unit> ExecutePhase(
        ProcessorPhase phase,
        in ProcessorContext context,
        IList<IntentBuffer> outputs)
    {
        Calls.Add((phase, context.Tick.Value, context.Snapshot));
        return Handler(phase, context, outputs);
    }
}

internal sealed record CausalCall(
    long Tick,
    ushort MaxRounds,
    int MaxEvents,
    int MaxCommands,
    IReadOnlyList<EventEnvelope> InitialEvents);

internal sealed class TestCausalEventLoop : ICausalEventLoop
{
    public Func<CausalCall, CausalLoopResult> Handler { get; set; } = call => new CausalLoopResult(
        false,
        null,
        Array.Empty<CommandResult>(),
        Array.Empty<GsrError>(),
        0,
        0,
        0);

    public List<CausalCall> Calls { get; } = new();

    public CausalLoopResult Run(
        long tick,
        ushort maxRounds,
        int maxEvents,
        int maxCommands,
        IReadOnlyList<EventEnvelope> initialEvents)
    {
        CausalCall call = new(
            tick,
            maxRounds,
            maxEvents,
            maxCommands,
            initialEvents.ToArray());
        Calls.Add(call);
        return Handler(call);
    }
}

internal sealed class SimulationRunnerHarness
{
    public SimulationRunnerHarness(WorldId? worldId = null, ulong epoch = SimulationTestData.Epoch)
    {
        WorldId = worldId ?? SimulationTestData.WorldId;
        Epoch = epoch;
        Snapshots = new TestTickSnapshotFactory(WorldId, Epoch);
        Observer = new TestPhaseObserver();
    }

    public WorldId WorldId { get; }

    public ulong Epoch { get; }

    public TestPhaseObserver Observer { get; }

    public TestInputIngress Ingress { get; } = new();

    public TestTimeService Time { get; } = new();

    public TestTimerDelivery Timers { get; } = new();

    public TestTickSnapshotFactory Snapshots { get; }

    public TestProcessorScheduler Scheduler { get; } = new();

    public TestCommitCoordinator Commits { get; } = new();

    public TestCausalEventLoop Causal { get; } = new();

    public TestLifecycleMaintenance Lifecycle { get; } = new();

    public TestTickCompletion Completion { get; } = new();

    public TestWorldInvariantValidator Invariants { get; } = new();

    public TestSnapshotBarrier Barrier { get; } = new();

    public SimulationRunner CreateRunner(
        int maxEventsPerTick = 100_000,
        int maxCommandsPerTick = 100_000,
        ushort maxCausalRounds = 8,
        IProcessorScheduler? schedulerOverride = null,
        ICommitCoordinator? commitsOverride = null,
        ICausalEventLoop? causalOverride = null)
    {
        return new SimulationRunner(
            WorldId,
            Ingress,
            Time,
            Timers,
            Snapshots,
            schedulerOverride ?? Scheduler,
            commitsOverride ?? Commits,
            causalOverride ?? Causal,
            Lifecycle,
            Completion,
            Invariants,
            Barrier,
            maxEventsPerTick,
            maxCommandsPerTick,
            maxCausalRounds,
            Observer);
    }
}

internal sealed class TestGameEvent : IGameEvent
{
    public TestGameEvent(EventTypeId typeId, string name)
    {
        TypeId = typeId;
        Name = name;
    }

    public EventTypeId TypeId { get; }

    public string Name { get; }
}

internal sealed class TestEventPayloadReader : IEventPayloadReader<TestGameEvent>
{
    private readonly EventTypeId _typeId;

    public TestEventPayloadReader(EventTypeId typeId)
    {
        _typeId = typeId;
    }

    public Result<TestGameEvent> Read(ReadOnlyMemory<byte> payload)
    {
        return Result<TestGameEvent>.Success(new TestGameEvent(
            _typeId,
            Encoding.UTF8.GetString(payload.Span)));
    }
}

internal sealed class TestEventHandler : IEventHandler<TestGameEvent>
{
    public TestEventHandler(
        Func<TestGameEvent, EventHandlingContext, ICommandProposalSink, Result<Unit>> handle)
    {
        HandleHandler = handle;
    }

    public Func<TestGameEvent, EventHandlingContext, ICommandProposalSink, Result<Unit>> HandleHandler { get; set; }

    public List<(string Name, EventHandlingContext Context)> Calls { get; } = new();

    public Result<Unit> Handle(
        in TestGameEvent gameEvent,
        in EventHandlingContext context,
        ICommandProposalSink output)
    {
        Calls.Add((gameEvent.Name, context));
        return HandleHandler(gameEvent, context, output);
    }
}

internal sealed class RecordingProcessor : ISimulationProcessor
{
    private readonly Action<ProcessorContext, IntentBuffer>? _execute;

    public RecordingProcessor(
        string systemId,
        string processorId,
        ProcessorPhase phase,
        List<string> executionLog,
        Action<ProcessorContext, IntentBuffer>? execute = null,
        IReadOnlyList<ResourceAccess>? accesses = null,
        int maxCommands = 10,
        int maxEvents = 10)
    {
        Descriptor = new ProcessorDescriptor(
            systemId,
            processorId,
            phase,
            accesses ?? Array.Empty<ResourceAccess>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            SimulationTestData.GameDomain,
            1,
            false,
            DeterminismClass.Deterministic,
            ProcessorFailurePolicy.FaultWorld,
            maxCommands,
            maxEvents);
        _execute = execute;
        ExecutionLog = executionLog;
    }

    public ProcessorDescriptor Descriptor { get; }

    public List<string> ExecutionLog { get; }

    public List<ProcessorContext> ObservedContexts { get; } = new();

    public void Execute(in ProcessorContext context, IntentBuffer output)
    {
        ExecutionLog.Add(Descriptor.ProcessorId);
        ObservedContexts.Add(context);
        _execute?.Invoke(context, output);
    }
}

internal sealed class IncrementalIdSource
{
    private ulong _nextEventId;
    private ulong _nextCommandId;

    public EventId NextEventId() => SimulationTestData.EventId(++_nextEventId);

    public CommandId NextCommandId() => SimulationTestData.CommandId(++_nextCommandId);
}
