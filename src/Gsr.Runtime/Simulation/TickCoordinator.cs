using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Objects;
using Gsr.Time.Contracts;

namespace Gsr.Runtime.Worlds;

/// <summary>
/// World lifecycle coordinator and owner of the single <see cref="SimulationRunner"/>. It implements the
/// API-CORE-003 lifecycle state machine:
/// <c>Created → Configured → Initializing → Active ↔ Paused → Stopping → Disposed</c>, with failures entering
/// <c>Faulted</c>. Modules are initialized in <c>(InitializationOrder, ModuleId ordinal)</c> order and stopped in
/// reverse order. The epoch is supplied by the composition root and remains stable for the coordinator lifetime.
/// </summary>
public sealed class TickCoordinator : ISimulationWorld
{
    private readonly object _sync = new();
    private readonly WorldOptions _options;
    private readonly ulong _epoch;
    private readonly IReadOnlyList<IWorldModule> _modules;
    private readonly IServiceProvider _services;
    private readonly IObjectRegistry _objectRegistry;
    private readonly bool _ownsObjectRegistry;
    private readonly SimulationRunner _runner;
    private WorldState _state = WorldState.Created;
    private long _completedTick;
    private IReadOnlyList<IWorldModule> _orderedModules = Array.Empty<IWorldModule>();
    private IReadOnlyList<IWorldModule> _initializedModules = Array.Empty<IWorldModule>();
    private bool _stopAttempted;
    private GsrError? _stopError;
    private bool _disposed;
    private bool _registryDisposed;

    public TickCoordinator(
        WorldOptions options,
        ulong epoch,
        IInputIngress ingress,
        ITimeService time,
        ITimerDelivery timers,
        ITickSnapshotFactory snapshots,
        IProcessorScheduler scheduler,
        ICommitCoordinator commits,
        ICausalEventLoop causal,
        ILifecycleMaintenance lifecycle,
        IWorldInvariantValidator invariants,
        ISnapshotBarrier snapshotBarrier,
        IReadOnlyList<IWorldModule>? modules = null,
        IServiceProvider? services = null,
        IObjectRegistry? objectRegistry = null,
        ITickPhaseObserver? phaseObserver = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(ingress);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(timers);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(commits);
        ArgumentNullException.ThrowIfNull(causal);
        ArgumentNullException.ThrowIfNull(lifecycle);
        ArgumentNullException.ThrowIfNull(invariants);
        ArgumentNullException.ThrowIfNull(snapshotBarrier);

        if (options.WorldId.IsEmpty)
        {
            throw new ArgumentException("WorldOptions.WorldId must not be empty.", nameof(options));
        }

        if (epoch == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(epoch), "World epoch must be non-zero.");
        }

        if (options.MaxCausalRounds is < 1 or > 8)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "WorldOptions.MaxCausalRounds must be between 1 and 8.");
        }

        if (options.MaxEventsPerTick <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "WorldOptions.MaxEventsPerTick must be positive.");
        }

        if (options.MaxCommandsPerTick <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "WorldOptions.MaxCommandsPerTick must be positive.");
        }

        _options = options;
        _epoch = epoch;
        _modules = modules is null ? Array.Empty<IWorldModule>() : Array.AsReadOnly(modules.ToArray());
        _services = services ?? EmptyServiceProvider.Instance;
        _ownsObjectRegistry = objectRegistry is null;
        _objectRegistry = objectRegistry ?? new ObjectRegistry(options.WorldId, epoch);
        _runner = new SimulationRunner(
            options.WorldId,
            ingress,
            time,
            timers,
            snapshots,
            scheduler,
            commits,
            causal,
            lifecycle,
            new CoordinatorTickCompletion(this),
            invariants,
            snapshotBarrier,
            options.MaxEventsPerTick,
            options.MaxCommandsPerTick,
            checked((ushort)options.MaxCausalRounds),
            phaseObserver);
    }

    public WorldId Id => _options.WorldId;

    public ulong Epoch => _epoch;

    public WorldState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public long CompletedTick
    {
        get
        {
            lock (_sync)
            {
                return _completedTick;
            }
        }
    }

    public Result<Unit> Configure()
    {
        lock (_sync)
        {
            if (_state != WorldState.Created)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "World can only be configured from the Created state.",
                    $"State={_state}."));
            }

            List<IWorldModule> ordered = new(_modules.Count);
            HashSet<string> moduleIds = new(StringComparer.Ordinal);
            for (int index = 0; index < _modules.Count; index++)
            {
                IWorldModule? module = _modules[index];
                if (module is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "World module list contains a null module.",
                        $"ModuleIndex={index}."));
                }

                if (string.IsNullOrWhiteSpace(module.ModuleId))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "World module identifier is empty.",
                        $"ModuleIndex={index}."));
                }

                if (!moduleIds.Add(module.ModuleId))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "World module identifier is duplicated.",
                        $"ModuleId={module.ModuleId}."));
                }

                ordered.Add(module);
            }

            ordered.Sort(static (left, right) =>
            {
                int comparison = left.InitializationOrder.CompareTo(right.InitializationOrder);
                return comparison != 0
                    ? comparison
                    : string.CompareOrdinal(left.ModuleId, right.ModuleId);
            });

            _orderedModules = Array.AsReadOnly(ordered.ToArray());
            _state = WorldState.Configured;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Initialize()
    {
        IReadOnlyList<IWorldModule> modules;
        lock (_sync)
        {
            if (_state != WorldState.Configured)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "World can only be initialized from the Configured state.",
                    $"State={_state}."));
            }

            _state = WorldState.Initializing;
            modules = _orderedModules;
        }

        WorldInitializationContext context = new(_options, _services, _objectRegistry);
        List<IWorldModule> initialized = new(modules.Count);
        GsrError? failure = null;

        for (int index = 0; index < modules.Count; index++)
        {
            IWorldModule module = modules[index];
            Result<Unit> result;
            try
            {
                result = module.Initialize(context);
            }
            catch (Exception exception)
            {
                failure = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "World module initialization threw an unexpected exception.",
                    $"ModuleId={module.ModuleId}; {exception}");
                break;
            }

            if (!result.IsSuccess)
            {
                failure = NormalizeModuleError(
                    result.Error,
                    "World module initialization failed.",
                    module.ModuleId);
                break;
            }

            initialized.Add(module);
        }

        if (failure is GsrError initializationError)
        {
            List<string> rollbackFailures = new();
            for (int index = initialized.Count - 1; index >= 0; index--)
            {
                IWorldModule module = initialized[index];
                try
                {
                    Result<Unit> stopResult = module.Stop(new WorldShutdownContext(_options.WorldId, IsFaulted: true));
                    if (!stopResult.IsSuccess)
                    {
                        rollbackFailures.Add(
                            $"ModuleId={module.ModuleId}: {FormatError(stopResult.Error, "Module rollback stop failed.")}");
                    }
                }
                catch (Exception exception)
                {
                    rollbackFailures.Add(
                        $"ModuleId={module.ModuleId}: {exception.GetType().Name}: {exception.Message}");
                }
            }

            GsrError finalError = initializationError;
            if (rollbackFailures.Count > 0)
            {
                finalError = new GsrError(
                    initializationError.Code,
                    initializationError.Message,
                    AppendDetail(
                        initializationError.Detail,
                        "Rollback failures: " + string.Join("; ", rollbackFailures)));
            }

            lock (_sync)
            {
                _initializedModules = Array.Empty<IWorldModule>();
                _state = WorldState.Faulted;
            }

            return Result<Unit>.Failure(finalError);
        }

        lock (_sync)
        {
            _initializedModules = Array.AsReadOnly(initialized.ToArray());
            _state = WorldState.Active;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Pause()
    {
        lock (_sync)
        {
            if (_state != WorldState.Active)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "World can only be paused from the Active state.",
                    $"State={_state}."));
            }

            _state = WorldState.Paused;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Resume()
    {
        lock (_sync)
        {
            if (_state != WorldState.Paused)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "World can only be resumed from the Paused state.",
                    $"State={_state}."));
            }

            _state = WorldState.Active;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public TickResult AdvanceOneTick()
    {
        WorldState observedState;
        long completedTick;
        lock (_sync)
        {
            observedState = _state;
            completedTick = _completedTick;
        }

        long attemptedTick = completedTick == long.MaxValue
            ? long.MaxValue
            : completedTick + 1;

        if (observedState == WorldState.Faulted)
        {
            return new TickResult(
                _options.WorldId,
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

        if (observedState != WorldState.Active)
        {
            return new TickResult(
                _options.WorldId,
                attemptedTick,
                completedTick,
                TickStatus.Rejected,
                TickPhase.Idle,
                Array.Empty<CommandResult>(),
                new[]
                {
                    new GsrError(
                        ErrorCode.InvalidState,
                        "World is not Active and cannot advance a Tick.",
                        $"State={observedState}."),
                });
        }

        TickResult result;
        try
        {
            result = _runner.AdvanceOneTick(completedTick);
        }
        catch (Exception exception)
        {
            GsrError unexpected = new(
                ErrorCode.CoreInvariantViolation,
                "Simulation runner threw an unexpected exception.",
                exception.ToString());
            lock (_sync)
            {
                if (_state != WorldState.Disposed)
                {
                    _state = WorldState.Faulted;
                }
            }

            return new TickResult(
                _options.WorldId,
                attemptedTick,
                completedTick,
                TickStatus.Faulted,
                TickPhase.Faulted,
                Array.Empty<CommandResult>(),
                new[] { unexpected });
        }

        if (result.Status == TickStatus.Faulted)
        {
            lock (_sync)
            {
                if (_state is WorldState.Active or WorldState.Paused or WorldState.Initializing)
                {
                    _state = WorldState.Faulted;
                }
            }
        }

        return result;
    }

    public Result<Unit> BeginStop()
    {
        IReadOnlyList<IWorldModule> modulesToStop;
        bool wasFaulted;
        lock (_sync)
        {
            if (_state is WorldState.Disposed or WorldState.Stopping)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (_state == WorldState.Initializing)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "World cannot stop while initialization is in progress.",
                    $"State={_state}."));
            }

            if (_stopAttempted)
            {
                if (_stopError is GsrError previousError)
                {
                    _state = WorldState.Faulted;
                    return Result<Unit>.Failure(previousError);
                }

                _state = WorldState.Stopping;
                return Result<Unit>.Success(Unit.Value);
            }

            wasFaulted = _state == WorldState.Faulted;
            _state = WorldState.Stopping;
            _stopAttempted = true;
            modulesToStop = _initializedModules;
        }

        GsrError? stopFailure = null;
        List<string> additionalStopFailures = new();
        for (int index = modulesToStop.Count - 1; index >= 0; index--)
        {
            IWorldModule module = modulesToStop[index];
            GsrError? moduleFailure = null;
            try
            {
                Result<Unit> stopResult = module.Stop(new WorldShutdownContext(_options.WorldId, wasFaulted));
                if (!stopResult.IsSuccess)
                {
                    moduleFailure = NormalizeModuleError(
                        stopResult.Error,
                        "World module stop failed.",
                        module.ModuleId);
                }
            }
            catch (Exception exception)
            {
                moduleFailure = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "World module stop threw an unexpected exception.",
                    $"ModuleId={module.ModuleId}; {exception}");
            }

            if (moduleFailure is GsrError failure)
            {
                if (stopFailure is null)
                {
                    stopFailure = failure;
                }
                else
                {
                    additionalStopFailures.Add(FormatError(failure, "World module stop failed."));
                }
            }
        }

        if (stopFailure is GsrError primaryFailure && additionalStopFailures.Count > 0)
        {
            stopFailure = new GsrError(
                primaryFailure.Code,
                primaryFailure.Message,
                AppendDetail(
                    primaryFailure.Detail,
                    "Additional stop failures: " + string.Join("; ", additionalStopFailures)));
        }

        lock (_sync)
        {
            if (stopFailure is GsrError error)
            {
                _stopError = error;
                if (_state != WorldState.Disposed)
                {
                    _state = WorldState.Faulted;
                }

                return Result<Unit>.Failure(error);
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
        }

        Result<Unit> stopResult = BeginStop();
        bool shouldDisposeRegistry = false;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _state = WorldState.Disposed;
            if (_ownsObjectRegistry && !_registryDisposed)
            {
                _registryDisposed = true;
                shouldDisposeRegistry = true;
            }
        }

        if (shouldDisposeRegistry && _objectRegistry is IDisposable disposableRegistry)
        {
            disposableRegistry.Dispose();
        }

        if (!stopResult.IsSuccess)
        {
            throw new InvalidOperationException(
                "World stop failed during Dispose: " +
                FormatError(stopResult.Error, "Module stop failed."));
        }
    }

    private Result<Unit> MarkTickCompleted(long tick)
    {
        lock (_sync)
        {
            if (_state is not (WorldState.Active or WorldState.Paused))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "CompletedTick can only advance while the world is Active or Paused.",
                    $"State={_state}; Tick={tick}."));
            }

            if (_completedTick == long.MaxValue || tick != _completedTick + 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Tick completion is out of sequence.",
                    $"CompletedTick={_completedTick}; RequestedTick={tick}."));
            }

            _completedTick = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private static GsrError NormalizeModuleError(GsrError error, string fallbackMessage, string moduleId)
    {
        ErrorCode code = error.Code == ErrorCode.None ? ErrorCode.InternalError : error.Code;
        string message = string.IsNullOrWhiteSpace(error.Message) ? fallbackMessage : error.Message;
        string detail = AppendDetail(error.Detail, $"ModuleId={moduleId}.");
        return new GsrError(code, message, detail);
    }

    private static string FormatError(GsrError error, string fallbackMessage)
    {
        string message = string.IsNullOrWhiteSpace(error.Message) ? fallbackMessage : error.Message;
        return string.IsNullOrWhiteSpace(error.Detail)
            ? $"{error.Code}: {message}"
            : $"{error.Code}: {message} {error.Detail}";
    }

    private static string AppendDetail(string? detail, string addition)
    {
        return string.IsNullOrWhiteSpace(detail) ? addition : detail + " " + addition;
    }

    private sealed class CoordinatorTickCompletion : ITickCompletion
    {
        private readonly TickCoordinator _owner;

        public CoordinatorTickCompletion(TickCoordinator owner)
        {
            _owner = owner;
        }

        public Result<Unit> MarkCompleted(long tick) => _owner.MarkTickCompleted(tick);
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public static EmptyServiceProvider Instance { get; } = new();

        private EmptyServiceProvider()
        {
        }

        public object? GetService(Type serviceType) => null;
    }
}
