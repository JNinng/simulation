using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Runtime.Execution;

/// <summary>
/// Frozen external input batch for one tick. <see cref="Commands"/> is already validated and deterministically
/// ordered by the ingress; rejected ingress commands are retained as typed <see cref="CommandResult"/> values.
/// </summary>
public sealed record TickInput(
    long TargetTick,
    IReadOnlyList<ICommand> Commands,
    IReadOnlyList<CommandResult> RejectedCommands,
    long InputWatermark);

/// <summary>
/// Host ingress boundary. <see cref="Freeze"/> must return immutable, typed commands in deterministic source order
/// for <paramref name="targetTick"/> and must surface rejected commands rather than dropping them.
/// </summary>
public interface IInputIngress
{
    TickInput Freeze(long targetTick);
}

/// <summary>Creates the immutable read snapshot identity for one tick.</summary>
public interface ITickSnapshotFactory
{
    TickReadSnapshot Create(long tick);
}

/// <summary>Delivers timers due at <paramref name="tick"/>, bounded by <paramref name="maxTimers"/>.</summary>
public interface ITimerDelivery
{
    Result<int> DeliverDue(long tick, int maxTimers);
}

/// <summary>Runs lifecycle maintenance (expiry cleanup, index invalidation, owned-resource revocation) for a tick.</summary>
public interface ILifecycleMaintenance
{
    Result<Unit> Run(long tick);
}

/// <summary>
/// Advances the authoritative completed tick exactly once after invariant validation. The runner invokes this only
/// in the TickComplete phase.
/// </summary>
public interface ITickCompletion
{
    Result<Unit> MarkCompleted(long tick);
}

/// <summary>Validates core invariants before the tick is marked complete.</summary>
public interface IWorldInvariantValidator
{
    Result<Unit> Validate(long tick);
}

/// <summary>Publishes the completed tick's consistent snapshot and returns its generation. Failures are non-fatal.</summary>
public interface ISnapshotBarrier
{
    Result<long> Publish(long completedTick);
}

/// <summary>
/// Executes the processors registered for one phase in deterministic schedule-plan order. The scheduler owns the
/// per-processor <see cref="IntentBuffer"/> instances and appends them to <paramref name="outputs"/> for unified
/// commit. Failures are returned as typed results; thrown processor exceptions are reported as core invariants.
/// </summary>
public interface IProcessorScheduler
{
    SchedulePlan ActivePlan { get; }

    Result<Unit> ExecutePhase(
        ProcessorPhase phase,
        in ProcessorContext context,
        IList<IntentBuffer> outputs);
}

/// <summary>Optional deterministic observer used for phase tracing and diagnostics.</summary>
public interface ITickPhaseObserver
{
    void OnPhaseEntered(TickPhase phase, long tick);
}

/// <summary>Outcome of the causal event round loop for one tick.</summary>
public sealed record CausalLoopResult(
    bool WorldFatalFailure,
    GsrError? FatalError,
    IReadOnlyList<CommandResult> CommandResults,
    IReadOnlyList<GsrError> NonFatalDiagnostics,
    int EventsDispatched,
    int CommandsCommitted,
    int RoundsExecuted);

/// <summary>
/// Causal event loop port. Runs at most <paramref name="maxRounds"/> rounds (0..7), dispatching events through the
/// event dispatcher, committing resulting proposals, and publishing newly accepted events for the next round.
/// <paramref name="initialEvents"/> are the committed events from the primary Commit phase that become visible in
/// causal round 0.
/// </summary>
public interface ICausalEventLoop
{
    CausalLoopResult Run(
        long tick,
        ushort maxRounds,
        int maxEvents,
        int maxCommands,
        IReadOnlyList<EventEnvelope> initialEvents);
}

/// <summary>
/// Deterministic single-tick coordinator implementing the fixed CON-TIME phase order. It never performs domain
/// logic itself; all state transitions, time, timer, processor, commit, event, maintenance, and snapshot work is
/// delegated to injected ports. Ticks are non-reentrant and any unexpected exception faults the runner.
/// </summary>
public sealed class SimulationRunner
{
    private readonly WorldId _worldId;
    private readonly IInputIngress _ingress;
    private readonly ITimeService _time;
    private readonly ITimerDelivery _timers;
    private readonly ITickSnapshotFactory _snapshots;
    private readonly IProcessorScheduler _scheduler;
    private readonly ICommitCoordinator _commits;
    private readonly ICausalEventLoop _causal;
    private readonly ILifecycleMaintenance _lifecycle;
    private readonly ITickCompletion _completion;
    private readonly IWorldInvariantValidator _invariants;
    private readonly ISnapshotBarrier _snapshotBarrier;
    private readonly ITickPhaseObserver? _phaseObserver;
    private readonly int _maxEventsPerTick;
    private readonly int _maxCommandsPerTick;
    private readonly ushort _maxCausalRounds;
    private int _phaseOrdinal;
    private int _isRunning;
    private int _isFaulted;

    public SimulationRunner(
        WorldId worldId,
        IInputIngress ingress,
        ITimeService time,
        ITimerDelivery timers,
        ITickSnapshotFactory snapshots,
        IProcessorScheduler scheduler,
        ICommitCoordinator commits,
        ICausalEventLoop causal,
        ILifecycleMaintenance lifecycle,
        ITickCompletion completion,
        IWorldInvariantValidator invariants,
        ISnapshotBarrier snapshotBarrier,
        int maxEventsPerTick,
        int maxCommandsPerTick,
        ushort maxCausalRounds,
        ITickPhaseObserver? phaseObserver = null)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
        }

        if (maxCausalRounds is < 1 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCausalRounds), "MaxCausalRounds must be between 1 and 8.");
        }

        if (maxEventsPerTick <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEventsPerTick), "MaxEventsPerTick must be positive.");
        }

        if (maxCommandsPerTick <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCommandsPerTick), "MaxCommandsPerTick must be positive.");
        }

        _worldId = worldId;
        _ingress = ingress ?? throw new ArgumentNullException(nameof(ingress));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _timers = timers ?? throw new ArgumentNullException(nameof(timers));
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _commits = commits ?? throw new ArgumentNullException(nameof(commits));
        _causal = causal ?? throw new ArgumentNullException(nameof(causal));
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _completion = completion ?? throw new ArgumentNullException(nameof(completion));
        _invariants = invariants ?? throw new ArgumentNullException(nameof(invariants));
        _snapshotBarrier = snapshotBarrier ?? throw new ArgumentNullException(nameof(snapshotBarrier));
        _phaseObserver = phaseObserver;
        _maxEventsPerTick = maxEventsPerTick;
        _maxCommandsPerTick = maxCommandsPerTick;
        _maxCausalRounds = maxCausalRounds;
        _phaseOrdinal = (byte)TickPhase.Idle;
    }

    /// <summary>
    /// Runs one complete tick for <paramref name="completedTick"/> + 1. Reentrant calls return
    /// <see cref="TickStatus.Rejected"/> with <see cref="ErrorCode.InvalidState"/> (WorldBusy) without starting a
    /// second tick. Once a tick faults, the runner rejects all further progress.
    /// </summary>
    public TickResult AdvanceOneTick(long completedTick)
    {
        long attemptedTick = completedTick == long.MaxValue
            ? long.MaxValue
            : completedTick + 1;
        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            return new TickResult(
                _worldId,
                attemptedTick,
                completedTick,
                TickStatus.Rejected,
                CurrentPhase,
                Array.Empty<CommandResult>(),
                new[]
                {
                    new GsrError(
                        ErrorCode.InvalidState,
                        "WorldBusy: World is already executing a Tick.",
                        "Concurrent or nested Tick execution is forbidden."),
                });
        }

        List<CommandResult> commandResults = new();
        List<GsrError> errors = new();
        long reportedCompletedTick = completedTick;
        try
        {
            if (Volatile.Read(ref _isFaulted) != 0)
            {
                return new TickResult(
                    _worldId,
                    attemptedTick,
                    completedTick,
                    TickStatus.Faulted,
                    TickPhase.Faulted,
                    Array.Empty<CommandResult>(),
                    new[]
                    {
                        new GsrError(
                            ErrorCode.InvalidState,
                            "World is faulted and cannot advance further ticks."),
                    });
            }

            long targetTick = checked(completedTick + 1);

            EnterPhase(TickPhase.InputFreeze, targetTick);
            TickInput? input = _ingress.Freeze(targetTick);
            if (input is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(ErrorCode.CoreInvariantViolation, "Input ingress returned a null TickInput."),
                    commandResults,
                    errors);
            }

            if (input.TargetTick != targetTick)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Input ingress target tick mismatch.",
                        $"ExpectedTick={targetTick}; ReturnedTick={input.TargetTick}."),
                    commandResults,
                    errors);
            }

            if (input.Commands is null || input.RejectedCommands is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Input ingress returned a null command collection."),
                    commandResults,
                    errors);
            }

            foreach (CommandResult? rejected in input.RejectedCommands)
            {
                if (rejected is null)
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Input ingress rejected-command collection contains a null result."),
                        commandResults,
                        errors);
                }

                commandResults.Add(rejected);
            }

            List<ICommand> frozenCommands = new(input.Commands.Count);
            IntentBuffer inputBuffer = new("host.input", 0);
            for (int index = 0; index < input.Commands.Count; index++)
            {
                ICommand? command = input.Commands[index];
                if (command is null)
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Input ingress command batch contains a null command.",
                            $"CommandIndex={index}."),
                        commandResults,
                        errors);
                }

                Result<Unit> addResult = inputBuffer.Add(command);
                if (!addResult.IsSuccess)
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        NormalizeError(addResult.Error, "Input command admission failed."),
                        commandResults,
                        errors);
                }

                frozenCommands.Add(command);
            }

            IReadOnlyList<ICommand> frozenCommandBatch = Array.AsReadOnly(frozenCommands.ToArray());
            List<IntentBuffer> buffers = new();
            if (inputBuffer.Count > 0)
            {
                buffers.Add(inputBuffer);
            }

            EnterPhase(TickPhase.TimeAdvance, targetTick);
            Result<Unit> timeResult = _time.AdvanceTo(new SimulationTick(targetTick));
            if (!timeResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(timeResult.Error, "Time advancement failed."),
                    commandResults,
                    errors);
            }

            EnterPhase(TickPhase.TimerDelivery, targetTick);
            Result<int> timerResult = _timers.DeliverDue(targetTick, _maxEventsPerTick);
            if (!timerResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(timerResult.Error, "Timer delivery failed."),
                    commandResults,
                    errors);
            }

            if (timerResult.Value < 0)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Timer delivery returned a negative delivered count.",
                        $"Delivered={timerResult.Value}."),
                    commandResults,
                    errors);
            }

            if (timerResult.Value > _maxEventsPerTick)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Timer delivery exceeded the per-tick event budget.",
                        $"Delivered={timerResult.Value}; MaxEventsPerTick={_maxEventsPerTick}."),
                    commandResults,
                    errors);
            }

            TickReadSnapshot? readSnapshot = _snapshots.Create(targetTick);
            if (readSnapshot is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Tick snapshot factory returned a null snapshot."),
                    commandResults,
                    errors);
            }

            if (readSnapshot.WorldId != _worldId ||
                readSnapshot.WorldEpoch == 0 ||
                readSnapshot.Tick != targetTick)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Tick snapshot identity is inconsistent with the current world or tick.",
                        $"SnapshotWorld={readSnapshot.WorldId.High}:{readSnapshot.WorldId.Low}; " +
                        $"SnapshotEpoch={readSnapshot.WorldEpoch}; SnapshotTick={readSnapshot.Tick}; " +
                        $"ExpectedWorld={_worldId.High}:{_worldId.Low}; ExpectedTick={targetTick}."),
                    commandResults,
                    errors);
            }

            ProcessorContext processorContext = new(
                readSnapshot,
                new SimulationTick(targetTick),
                frozenCommandBatch);

            EnterPhase(TickPhase.DomainPreUpdate, targetTick);
            Result<Unit> preUpdateResult = _scheduler.ExecutePhase(
                ProcessorPhase.DomainPreUpdate,
                in processorContext,
                buffers);
            if (!preUpdateResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(preUpdateResult.Error, "DomainPreUpdate processor execution failed."),
                    commandResults,
                    errors);
            }

            EnterPhase(TickPhase.DomainResolve, targetTick);
            Result<Unit> resolveResult = _scheduler.ExecutePhase(
                ProcessorPhase.DomainResolve,
                in processorContext,
                buffers);
            if (!resolveResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(resolveResult.Error, "DomainResolve processor execution failed."),
                    commandResults,
                    errors);
            }

            EnterPhase(TickPhase.Commit, targetTick);
            long pendingCommandCount = 0;
            for (int index = 0; index < buffers.Count; index++)
            {
                IntentBuffer? buffer = buffers[index];
                if (buffer is null)
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Intent buffer list contains a null buffer.",
                            $"BufferIndex={index}."),
                        commandResults,
                        errors);
                }

                pendingCommandCount += buffer.Count;
            }

            if (pendingCommandCount > _maxCommandsPerTick)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Command budget exceeded before commit.",
                        $"PendingCommands={pendingCommandCount}; MaxCommandsPerTick={_maxCommandsPerTick}."),
                    commandResults,
                    errors);
            }

            CommitBatchResult? firstCommit = _commits.Commit(targetTick, buffers);
            if (firstCommit is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Commit coordinator returned a null batch result."),
                    commandResults,
                    errors);
            }

            if (firstCommit.Results is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Commit batch result contains a null result list."),
                    commandResults,
                    errors);
            }

            if (firstCommit.Tick != targetTick ||
                firstCommit.AcceptedCount < 0 ||
                firstCommit.RejectedCount < 0 ||
                firstCommit.AcceptedCount > pendingCommandCount ||
                firstCommit.AcceptedCount + firstCommit.RejectedCount != firstCommit.Results.Count)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Commit batch metadata is inconsistent with the tick and pending commands.",
                        $"CommitTick={firstCommit.Tick}; Accepted={firstCommit.AcceptedCount}; " +
                        $"Rejected={firstCommit.RejectedCount}; Results={firstCommit.Results.Count}; " +
                        $"Pending={pendingCommandCount}."),
                    commandResults,
                    errors);
            }

            List<EventEnvelope> initialEvents = new();
            foreach (CommandResult? result in firstCommit.Results)
            {
                if (result is null)
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Commit batch results contain a null CommandResult."),
                        commandResults,
                        errors);
                }

                if (!TryCollectAcceptedEvents(result, initialEvents, out GsrError eventError))
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        eventError,
                        commandResults,
                        errors);
                }

                commandResults.Add(result);
            }

            int remainingCommandBudget = _maxCommandsPerTick - firstCommit.AcceptedCount;
            EnterPhase(TickPhase.CausalRounds, targetTick);
            CausalLoopResult? causalResult = _causal.Run(
                targetTick,
                _maxCausalRounds,
                _maxEventsPerTick,
                remainingCommandBudget,
                Array.AsReadOnly(initialEvents.ToArray()));
            if (causalResult is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Causal event loop returned a null result."),
                    commandResults,
                    errors);
            }

            if (causalResult.CommandResults is null || causalResult.NonFatalDiagnostics is null)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Causal event loop returned a null result collection."),
                    commandResults,
                    errors);
            }

            foreach (CommandResult? result in causalResult.CommandResults)
            {
                if (result is null)
                {
                    return Fault(
                        attemptedTick,
                        reportedCompletedTick,
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Causal event loop command results contain a null entry."),
                        commandResults,
                        errors);
                }

                commandResults.Add(result);
            }

            foreach (GsrError diagnostic in causalResult.NonFatalDiagnostics)
            {
                errors.Add(diagnostic);
            }

            if (causalResult.WorldFatalFailure)
            {
                GsrError fatalError = causalResult.FatalError ?? new GsrError(
                    ErrorCode.InternalError,
                    "Causal event loop failed without a fatal error.");
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(fatalError, "Causal event loop failed."),
                    commandResults,
                    errors);
            }

            EnterPhase(TickPhase.LifecycleMaintenance, targetTick);
            Result<Unit> maintenanceResult = _lifecycle.Run(targetTick);
            if (!maintenanceResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(maintenanceResult.Error, "Lifecycle maintenance failed."),
                    commandResults,
                    errors);
            }

            EnterPhase(TickPhase.InvariantCheck, targetTick);
            Result<Unit> invariantResult = _invariants.Validate(targetTick);
            if (!invariantResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(invariantResult.Error, "World invariant validation failed."),
                    commandResults,
                    errors);
            }

            EnterPhase(TickPhase.TickComplete, targetTick);
            Result<Unit> completionResult = _completion.MarkCompleted(targetTick);
            if (!completionResult.IsSuccess)
            {
                return Fault(
                    attemptedTick,
                    reportedCompletedTick,
                    NormalizeError(completionResult.Error, "Tick completion failed."),
                    commandResults,
                    errors);
            }

            reportedCompletedTick = targetTick;

            EnterPhase(TickPhase.SnapshotBarrier, targetTick);
            Result<long> publishResult = _snapshotBarrier.Publish(targetTick);
            if (!publishResult.IsSuccess)
            {
                errors.Add(NormalizeError(publishResult.Error, "Snapshot barrier publish failed."));
            }
            else if (publishResult.Value < 0)
            {
                errors.Add(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Snapshot barrier returned a negative generation.",
                    $"Generation={publishResult.Value}."));
            }

            SetPhase(TickPhase.Idle);
            return new TickResult(
                _worldId,
                targetTick,
                targetTick,
                TickStatus.Completed,
                TickPhase.SnapshotBarrier,
                Freeze(commandResults),
                Freeze(errors));
        }
        catch (OverflowException exception)
        {
            return Fault(
                attemptedTick,
                reportedCompletedTick,
                new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Simulation Tick counter overflow.",
                    exception.Message),
                commandResults,
                errors);
        }
        catch (Exception exception)
        {
            return Fault(
                attemptedTick,
                reportedCompletedTick,
                new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Unexpected exception in Tick runner.",
                    exception.ToString()),
                commandResults,
                errors);
        }
        finally
        {
            Volatile.Write(ref _isRunning, 0);
        }
    }

    private TickPhase CurrentPhase => (TickPhase)Volatile.Read(ref _phaseOrdinal);

    private void SetPhase(TickPhase phase) => Volatile.Write(ref _phaseOrdinal, (byte)phase);

    private void EnterPhase(TickPhase phase, long tick)
    {
        SetPhase(phase);
        _phaseObserver?.OnPhaseEntered(phase, tick);
    }

    private TickResult Fault(
        long attemptedTick,
        long completedTick,
        GsrError error,
        List<CommandResult> commandResults,
        List<GsrError> errors)
    {
        SetPhase(TickPhase.Faulted);
        Volatile.Write(ref _isFaulted, 1);
        errors.Add(error);
        if (_phaseObserver is not null)
        {
            try
            {
                _phaseObserver.OnPhaseEntered(TickPhase.Faulted, attemptedTick);
            }
            catch (Exception exception)
            {
                errors.Add(new GsrError(
                    ErrorCode.InternalError,
                    "Tick phase observer threw while reporting a faulted tick.",
                    exception.ToString()));
            }
        }

        return new TickResult(
            _worldId,
            attemptedTick,
            completedTick,
            TickStatus.Faulted,
            TickPhase.Faulted,
            Freeze(commandResults),
            Freeze(errors));
    }

    private static bool TryCollectAcceptedEvents(
        CommandResult result,
        List<EventEnvelope> events,
        out GsrError error)
    {
        if (result.Events is null)
        {
            error = new GsrError(
                ErrorCode.CoreInvariantViolation,
                result.Accepted
                    ? "Accepted command result has a null event list."
                    : "Rejected command result has a null event list.");
            return false;
        }

        if (!result.Accepted)
        {
            if (result.Events.Count > 0)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Rejected command result must not carry events.");
                return false;
            }

            error = default;
            return true;
        }

        for (int index = 0; index < result.Events.Count; index++)
        {
            EventEnvelope? envelope = result.Events[index];
            if (envelope is null)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Accepted command result event list contains a null envelope.",
                    $"EventIndex={index}.");
                return false;
            }

            events.Add(envelope);
        }

        error = default;
        return true;
    }

    private static GsrError NormalizeError(GsrError error, string fallbackMessage)
    {
        if (error.Code == ErrorCode.None)
        {
            return new GsrError(
                ErrorCode.InternalError,
                string.IsNullOrWhiteSpace(error.Message) ? fallbackMessage : error.Message,
                error.Detail);
        }

        if (string.IsNullOrWhiteSpace(error.Message))
        {
            return new GsrError(error.Code, fallbackMessage, error.Detail);
        }

        return error;
    }

    private static IReadOnlyList<T> Freeze<T>(List<T> values)
    {
        return values.Count == 0
            ? Array.Empty<T>()
            : Array.AsReadOnly(values.ToArray());
    }
}

/// <summary>
/// Deterministic causal event loop adapter. It relies on <see cref="IEventDispatcher"/> for ordering, routing,
/// failure classification, and proposal extraction, and on <see cref="ICommitCoordinator"/> for validation and
/// commit. Only accepted command results contribute newly published events; rejected commands never publish.
/// </summary>
public sealed class CausalEventLoop : ICausalEventLoop
{
    /// <summary>Processor identity assigned to committed causal-round proposals.</summary>
    public const string CausalProcessorId = "gsr.causal";

    private readonly WorldId _worldId;
    private readonly IEventDispatcher _dispatcher;
    private readonly ICommitCoordinator _commits;
    private readonly IEventPublicationPort _publication;
    private readonly IEventQueue? _queue;

    public CausalEventLoop(
        WorldId worldId,
        IEventDispatcher dispatcher,
        ICommitCoordinator commits,
        IEventPublicationPort publication,
        IEventQueue? queue = null)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
        }

        _worldId = worldId;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _commits = commits ?? throw new ArgumentNullException(nameof(commits));
        _publication = publication ?? throw new ArgumentNullException(nameof(publication));
        _queue = queue;
    }

    public CausalLoopResult Run(
        long tick,
        ushort maxRounds,
        int maxEvents,
        int maxCommands,
        IReadOnlyList<EventEnvelope> initialEvents)
    {
        List<CommandResult> commandResults = new();
        List<GsrError> diagnostics = new();
        if (maxRounds is < 1 or > 8)
        {
            return Fatal(
                new GsrError(
                    ErrorCode.InvalidArgument,
                    "Causal rounds must be between 1 and 8.",
                    $"MaxRounds={maxRounds}."),
                commandResults,
                diagnostics,
                0,
                0,
                0);
        }

        if (maxEvents <= 0)
        {
            return Fatal(
                new GsrError(
                    ErrorCode.InvalidArgument,
                    "Causal event budget must be positive.",
                    $"MaxEvents={maxEvents}."),
                commandResults,
                diagnostics,
                0,
                0,
                0);
        }

        if (maxCommands < 0)
        {
            return Fatal(
                new GsrError(
                    ErrorCode.InvalidArgument,
                    "Causal command budget must be non-negative.",
                    $"MaxCommands={maxCommands}."),
                commandResults,
                diagnostics,
                0,
                0,
                0);
        }

        if (initialEvents is null)
        {
            return Fatal(
                new GsrError(
                    ErrorCode.InvalidArgument,
                    "Initial causal event list is null."),
                commandResults,
                diagnostics,
                0,
                0,
                0);
        }

        int dispatchedEvents = 0;
        int committedCommands = 0;
        int roundsExecuted = 0;
        int publishedEvents = 0;

        if (initialEvents.Count > 0)
        {
            if (!TryPublish(initialEvents, causalRound: 0, diagnostics, out GsrError initialError))
            {
                return Fatal(initialError, commandResults, diagnostics, dispatchedEvents, committedCommands, roundsExecuted);
            }

            publishedEvents += initialEvents.Count;
        }

        for (int round = 0; round < maxRounds; round++)
        {
            int remainingEventBudget = maxEvents - dispatchedEvents;
            if (remainingEventBudget <= 0)
            {
                if (HasPendingEvents(publishedEvents, dispatchedEvents))
                {
                    return Fatal(
                        new GsrError(
                            ErrorCode.BudgetExceeded,
                            "Causal event budget exhausted with pending events retained in the queue.",
                            $"Round={round}; Dispatched={dispatchedEvents}; MaxEvents={maxEvents}."),
                        commandResults,
                        diagnostics,
                        dispatchedEvents,
                        committedCommands,
                        roundsExecuted);
                }

                break;
            }

            roundsExecuted++;
            DispatchResult? dispatch = _dispatcher.DispatchRound(tick, (ushort)round, remainingEventBudget);
            if (dispatch is null)
            {
                return Fatal(
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Event dispatcher returned a null DispatchResult.",
                        $"Round={round}."),
                    commandResults,
                    diagnostics,
                    dispatchedEvents,
                    committedCommands,
                    roundsExecuted);
            }

            if (dispatch.Tick != tick ||
                dispatch.CausalRound != round ||
                dispatch.DispatchedEventCount < 0 ||
                dispatch.Failures is null ||
                dispatch.CommandProposals is null)
            {
                return Fatal(
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Event dispatcher result is inconsistent with the requested tick or causal round.",
                        $"Round={round}; ResultTick={dispatch.Tick}; ResultRound={dispatch.CausalRound}; " +
                        $"Dispatched={dispatch.DispatchedEventCount}."),
                    commandResults,
                    diagnostics,
                    dispatchedEvents,
                    committedCommands,
                    roundsExecuted);
            }

            dispatchedEvents += dispatch.DispatchedEventCount;
            if (dispatchedEvents > maxEvents)
            {
                return Fatal(
                    new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Event dispatcher exceeded the granted event budget.",
                        $"Dispatched={dispatchedEvents}; MaxEvents={maxEvents}."),
                    commandResults,
                    diagnostics,
                    dispatchedEvents,
                    committedCommands,
                    roundsExecuted);
            }

            foreach (EventDispatchFailure? failure in dispatch.Failures)
            {
                if (failure is null)
                {
                    return Fatal(
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Event dispatcher returned a null failure diagnostic.",
                            $"Round={round}."),
                        commandResults,
                        diagnostics,
                        dispatchedEvents,
                        committedCommands,
                        roundsExecuted);
                }

                if (!IsFatalRequirement(failure.Requirement))
                {
                    diagnostics.Add(NormalizeError(failure.Error, "Causal event handler failed."));
                }
            }

            if (!dispatch.IsSuccess)
            {
                GsrError fatalError = new(
                    dispatch.ErrorCode == ErrorCode.None ? ErrorCode.InternalError : dispatch.ErrorCode,
                    string.IsNullOrWhiteSpace(dispatch.ErrorMessage)
                        ? "Causal event dispatch failed."
                        : dispatch.ErrorMessage);
                return Fatal(
                    fatalError,
                    commandResults,
                    diagnostics,
                    dispatchedEvents,
                    committedCommands,
                    roundsExecuted);
            }

            int remainingCommandBudget = maxCommands - committedCommands;
            if (dispatch.CommandProposals.Count > remainingCommandBudget)
            {
                return Fatal(
                    new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Causal command proposal budget exceeded.",
                        $"Round={round}; Proposed={dispatch.CommandProposals.Count}; " +
                        $"Remaining={remainingCommandBudget}."),
                    commandResults,
                    diagnostics,
                    dispatchedEvents,
                    committedCommands,
                    roundsExecuted);
            }

            if (dispatch.CommandProposals.Count > 0)
            {
                IntentBuffer buffer = new(CausalProcessorId, 0);
                for (int index = 0; index < dispatch.CommandProposals.Count; index++)
                {
                    ICommand? proposal = dispatch.CommandProposals[index];
                    if (proposal is null)
                    {
                        return Fatal(
                            new GsrError(
                                ErrorCode.CoreInvariantViolation,
                                "Event dispatcher returned a null command proposal.",
                                $"Round={round}; ProposalIndex={index}."),
                            commandResults,
                            diagnostics,
                            dispatchedEvents,
                            committedCommands,
                            roundsExecuted);
                    }

                    Result<Unit> addResult = buffer.Add(proposal);
                    if (!addResult.IsSuccess)
                    {
                        return Fatal(
                            NormalizeError(addResult.Error, "Causal command admission failed."),
                            commandResults,
                            diagnostics,
                            dispatchedEvents,
                            committedCommands,
                            roundsExecuted);
                    }
                }

                CommitBatchResult? commit = _commits.Commit(tick, new[] { buffer });
                if (commit is null ||
                    commit.Results is null ||
                    commit.Tick != tick ||
                    commit.AcceptedCount < 0 ||
                    commit.RejectedCount < 0 ||
                    commit.AcceptedCount + commit.RejectedCount != commit.Results.Count)
                {
                    return Fatal(
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Causal commit batch is inconsistent with the tick or result list.",
                            $"Round={round}; CommitTick={commit?.Tick}; Accepted={commit?.AcceptedCount}; " +
                            $"Rejected={commit?.RejectedCount}."),
                        commandResults,
                        diagnostics,
                        dispatchedEvents,
                        committedCommands,
                        roundsExecuted);
                }

                List<EventEnvelope> nextRoundEvents = new();
                foreach (CommandResult? result in commit.Results)
                {
                    if (result is null)
                    {
                        return Fatal(
                            new GsrError(
                                ErrorCode.CoreInvariantViolation,
                                "Causal commit results contain a null CommandResult.",
                                $"Round={round}."),
                            commandResults,
                            diagnostics,
                            dispatchedEvents,
                            committedCommands,
                            roundsExecuted);
                    }

                    commandResults.Add(result);
                    if (!TryCollectAcceptedEvents(result, nextRoundEvents, out GsrError eventError))
                    {
                        return Fatal(
                            eventError,
                            commandResults,
                            diagnostics,
                            dispatchedEvents,
                            committedCommands,
                            roundsExecuted);
                    }
                }

                committedCommands += commit.AcceptedCount;
                if (committedCommands > maxCommands)
                {
                    return Fatal(
                        new GsrError(
                            ErrorCode.BudgetExceeded,
                            "Causal command budget exceeded after commit.",
                            $"Committed={committedCommands}; MaxCommands={maxCommands}."),
                        commandResults,
                        diagnostics,
                        dispatchedEvents,
                        committedCommands,
                        roundsExecuted);
                }

                if (nextRoundEvents.Count > 0)
                {
                    ushort nextRound = checked((ushort)(round + 1));
                    if (!TryPublish(
                            nextRoundEvents,
                            nextRound,
                            diagnostics,
                            out GsrError publishError))
                    {
                        return Fatal(
                            publishError,
                            commandResults,
                            diagnostics,
                            dispatchedEvents,
                            committedCommands,
                            roundsExecuted);
                    }

                    publishedEvents += nextRoundEvents.Count;
                }
            }

            if (dispatchedEvents >= maxEvents && HasPendingEvents(publishedEvents, dispatchedEvents))
            {
                return Fatal(
                    new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Causal event budget exhausted with pending events retained in the queue.",
                        $"Round={round}; Dispatched={dispatchedEvents}; MaxEvents={maxEvents}."),
                    commandResults,
                    diagnostics,
                    dispatchedEvents,
                    committedCommands,
                    roundsExecuted);
            }

            if (_queue is not null && _queue.Count == 0)
            {
                break;
            }
        }

        return new CausalLoopResult(
            false,
            null,
            Freeze(commandResults),
            Freeze(diagnostics),
            dispatchedEvents,
            committedCommands,
            roundsExecuted);
    }

    private bool HasPendingEvents(int publishedEvents, int dispatchedEvents)
    {
        if (_queue is not null)
        {
            return _queue.Count > 0;
        }

        return publishedEvents > dispatchedEvents;
    }

    private bool TryPublish(
        IReadOnlyList<EventEnvelope> events,
        ushort causalRound,
        List<GsrError> diagnostics,
        out GsrError error)
    {
        for (int index = 0; index < events.Count; index++)
        {
            EventEnvelope? envelope = events[index];
            if (envelope is null)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Event publication batch contains a null envelope.",
                    $"EventIndex={index}.");
                return false;
            }

            if (envelope.World != _worldId)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Event publication batch contains an envelope for another world.",
                    $"EventIndex={index}; EventWorld={envelope.World.High}:{envelope.World.Low}; " +
                    $"ExpectedWorld={_worldId.High}:{_worldId.Low}.");
                return false;
            }
        }

        Result<IEventCapacityReservation> reservationResult =
            _publication.ReserveCapacity(events.Count, causalRound);
        if (!reservationResult.IsSuccess)
        {
            error = NormalizeError(reservationResult.Error, "Event capacity reservation failed.");
            return false;
        }

        IEventCapacityReservation? reservation = reservationResult.Value;
        if (reservation is null)
        {
            error = new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Event publication port returned a null capacity reservation.");
            return false;
        }

        Result<Unit> publishResult = reservation.Publish(events);
        if (!publishResult.IsSuccess)
        {
            GsrError publishError = NormalizeError(publishResult.Error, "Event publication failed.");
            Result<Unit> releaseResult = reservation.Release();
            if (!releaseResult.IsSuccess)
            {
                GsrError releaseError = NormalizeError(
                    releaseResult.Error,
                    "Event capacity reservation release failed.");
                diagnostics.Add(releaseError);
                publishError = new GsrError(
                    publishError.Code,
                    publishError.Message,
                    AppendDetail(publishError.Detail, $"Release failed: {releaseError.Message}"));
            }

            error = publishError;
            return false;
        }

        error = default;
        return true;
    }

    private bool TryCollectAcceptedEvents(
        CommandResult result,
        List<EventEnvelope> events,
        out GsrError error)
    {
        if (result.Events is null)
        {
            error = new GsrError(
                ErrorCode.CoreInvariantViolation,
                result.Accepted
                    ? "Accepted causal command result has a null event list."
                    : "Rejected causal command result has a null event list.");
            return false;
        }

        if (!result.Accepted)
        {
            if (result.Events.Count > 0)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Rejected causal command result must not carry events.");
                return false;
            }

            error = default;
            return true;
        }

        for (int index = 0; index < result.Events.Count; index++)
        {
            EventEnvelope? envelope = result.Events[index];
            if (envelope is null)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Accepted causal command event list contains a null envelope.",
                    $"EventIndex={index}.");
                return false;
            }

            events.Add(envelope);
        }

        error = default;
        return true;
    }

    private static bool IsFatalRequirement(EventRequirement? requirement)
    {
        return requirement is null or EventRequirement.Required or EventRequirement.Critical;
    }

    private static CausalLoopResult Fatal(
        GsrError error,
        List<CommandResult> commandResults,
        List<GsrError> diagnostics,
        int eventsDispatched,
        int commandsCommitted,
        int roundsExecuted)
    {
        return new CausalLoopResult(
            true,
            error,
            Freeze(commandResults),
            Freeze(diagnostics),
            eventsDispatched,
            commandsCommitted,
            roundsExecuted);
    }

    private static GsrError NormalizeError(GsrError error, string fallbackMessage)
    {
        if (error.Code == ErrorCode.None)
        {
            return new GsrError(
                ErrorCode.InternalError,
                string.IsNullOrWhiteSpace(error.Message) ? fallbackMessage : error.Message,
                error.Detail);
        }

        if (string.IsNullOrWhiteSpace(error.Message))
        {
            return new GsrError(error.Code, fallbackMessage, error.Detail);
        }

        return error;
    }

    private static string AppendDetail(string? detail, string addition)
    {
        return string.IsNullOrWhiteSpace(detail) ? addition : detail + " " + addition;
    }

    private static IReadOnlyList<T> Freeze<T>(List<T> values)
    {
        return values.Count == 0
            ? Array.Empty<T>()
            : Array.AsReadOnly(values.ToArray());
    }
}

/// <summary>
/// Default synchronous processor scheduler executing a validated <see cref="SchedulePlan"/> deterministically
/// level by level in processor order. Each processor receives its own <see cref="IntentBuffer"/> which is appended
/// to the caller's output list for the unified Commit phase. The per-processor command budget is enforced after
/// execution; exceeding it fails the phase with <see cref="ErrorCode.BudgetExceeded"/>.
/// </summary>
public sealed class SchedulePlanProcessorScheduler : IProcessorScheduler
{
    private readonly SchedulePlan _plan;

    public SchedulePlanProcessorScheduler(SchedulePlan plan)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        if (plan.Levels is null)
        {
            throw new ArgumentException("SchedulePlan levels must not be null.", nameof(plan));
        }

        for (int levelIndex = 0; levelIndex < plan.Levels.Count; levelIndex++)
        {
            if (plan.Levels[levelIndex] is null)
            {
                throw new ArgumentException(
                    $"SchedulePlan level at index {levelIndex} is null.",
                    nameof(plan));
            }
        }
    }

    public SchedulePlan ActivePlan => _plan;

    public Result<Unit> ExecutePhase(
        ProcessorPhase phase,
        in ProcessorContext context,
        IList<IntentBuffer> outputs)
    {
        if (outputs is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Output intent buffer list is null."));
        }

        for (int levelIndex = 0; levelIndex < _plan.Levels.Count; levelIndex++)
        {
            IReadOnlyList<ISimulationProcessor> level = _plan.Levels[levelIndex];
            for (int processorIndex = 0; processorIndex < level.Count; processorIndex++)
            {
                ISimulationProcessor? processor = level[processorIndex];
                if (processor is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Schedule plan contains a null processor.",
                        $"LevelIndex={levelIndex}; ProcessorIndex={processorIndex}."));
                }

                ProcessorDescriptor? descriptor = processor.Descriptor;
                if (descriptor is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Schedule processor returned a null descriptor.",
                        $"LevelIndex={levelIndex}; ProcessorIndex={processorIndex}."));
                }

                if (descriptor.Phase != phase)
                {
                    continue;
                }

                IntentBuffer buffer = new(descriptor.ProcessorId, 0);
                outputs.Add(buffer);
                try
                {
                    processor.Execute(in context, buffer);
                }
                catch (Exception exception)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Simulation processor threw an unexpected exception.",
                        $"ProcessorId={descriptor.ProcessorId}; {exception}"));
                }

                if (buffer.Count > descriptor.MaxCommands)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Processor exceeded its command budget.",
                        $"ProcessorId={descriptor.ProcessorId}; Commands={buffer.Count}; " +
                        $"MaxCommands={descriptor.MaxCommands}."));
                }
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }
}
