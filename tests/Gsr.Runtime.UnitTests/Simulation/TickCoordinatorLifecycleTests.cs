using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Objects;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.Runtime.UnitTests.Simulation;

public sealed class TickCoordinatorLifecycleTests
{
    [Fact]
    public void Lifecycle_ConfigureInitializeTickPauseResumeStopDispose_TransitionsInOrderAndIsIdempotent()
    {
        List<string> events = new();
        RecordingModule first = new("mod.first", 10, events);
        RecordingModule second = new("mod.second", 20, events);
        SimulationRunnerHarness harness = new();
        TickCoordinator coordinator = CreateCoordinator(harness, new IWorldModule[] { second, first });

        Assert.Equal(SimulationTestData.WorldId, coordinator.Id);
        Assert.Equal(SimulationTestData.Epoch, coordinator.Epoch);
        Assert.Equal(WorldState.Created, coordinator.State);
        Assert.Equal(0, coordinator.CompletedTick);

        Result<Unit> configure = coordinator.Configure();
        Assert.True(configure.IsSuccess);
        Assert.Equal(WorldState.Configured, coordinator.State);
        Result<Unit> duplicateConfigure = coordinator.Configure();
        Assert.False(duplicateConfigure.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, duplicateConfigure.Error.Code);

        Result<Unit> initialize = coordinator.Initialize();
        Assert.True(initialize.IsSuccess);
        Assert.Equal(WorldState.Active, coordinator.State);
        Assert.Equal(new[] { "init:mod.first", "init:mod.second" }, events.ToArray());

        TickResult firstTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Completed, firstTick.Status);
        Assert.Equal(1, firstTick.CompletedTick);
        Assert.Equal(1, coordinator.CompletedTick);

        Result<Unit> pause = coordinator.Pause();
        Assert.True(pause.IsSuccess);
        Assert.Equal(WorldState.Paused, coordinator.State);
        Result<Unit> pauseAgain = coordinator.Pause();
        Assert.False(pauseAgain.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, pauseAgain.Error.Code);

        TickResult pausedTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Rejected, pausedTick.Status);
        Assert.Equal(TickPhase.Idle, pausedTick.LastPhase);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(pausedTick.Errors).Code);
        Assert.Equal(1, coordinator.CompletedTick);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);

        Result<Unit> resume = coordinator.Resume();
        Assert.True(resume.IsSuccess);
        Assert.Equal(WorldState.Active, coordinator.State);
        Result<Unit> resumeAgain = coordinator.Resume();
        Assert.False(resumeAgain.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, resumeAgain.Error.Code);

        TickResult secondTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Completed, secondTick.Status);
        Assert.Equal(2, secondTick.CompletedTick);
        Assert.Equal(2, coordinator.CompletedTick);
        Assert.Equal(new[] { 1L, 2L }, harness.Ingress.TargetTicks);

        Result<Unit> stop = coordinator.BeginStop();
        Assert.True(stop.IsSuccess);
        Assert.Equal(WorldState.Stopping, coordinator.State);
        Assert.Equal(
            new[] { "init:mod.first", "init:mod.second", "stop:mod.second", "stop:mod.first" },
            events.ToArray());
        Assert.Equal(new[] { false }, first.StopContexts.Select(context => context.IsFaulted).ToArray());
        Assert.Equal(new[] { false }, second.StopContexts.Select(context => context.IsFaulted).ToArray());
        Assert.Equal(SimulationTestData.WorldId, first.StopContexts[0].WorldId);
        Assert.Equal(SimulationTestData.WorldId, second.StopContexts[0].WorldId);

        Result<Unit> stopAgain = coordinator.BeginStop();
        Assert.True(stopAgain.IsSuccess);
        Assert.Equal(WorldState.Stopping, coordinator.State);
        Assert.Equal(4, events.Count);

        coordinator.Dispose();
        Assert.Equal(WorldState.Disposed, coordinator.State);
        coordinator.Dispose();
        Assert.Equal(WorldState.Disposed, coordinator.State);
        Assert.Equal(4, events.Count);
        Assert.Single(first.StopContexts);
        Assert.Single(second.StopContexts);

        TickResult disposedTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Rejected, disposedTick.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(disposedTick.Errors).Code);
        Assert.Equal(2, coordinator.CompletedTick);
        Assert.Equal(SimulationTestData.Epoch, coordinator.Epoch);
    }

    [Fact]
    public void Lifecycle_InactiveStates_RejectTickAndInvalidTransitions()
    {
        SimulationRunnerHarness harness = new();
        TickCoordinator coordinator = CreateCoordinator(harness);

        Result<Unit> initializeBeforeConfigure = coordinator.Initialize();
        Assert.False(initializeBeforeConfigure.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, initializeBeforeConfigure.Error.Code);
        Result<Unit> pauseBeforeActive = coordinator.Pause();
        Assert.False(pauseBeforeActive.IsSuccess);
        Result<Unit> resumeBeforePaused = coordinator.Resume();
        Assert.False(resumeBeforePaused.IsSuccess);
        TickResult createdTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Rejected, createdTick.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(createdTick.Errors).Code);
        Assert.Equal(0, createdTick.CompletedTick);

        Assert.True(coordinator.Configure().IsSuccess);
        TickResult configuredTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Rejected, configuredTick.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(configuredTick.Errors).Code);
        Assert.True(coordinator.Initialize().IsSuccess);
        Assert.True(coordinator.BeginStop().IsSuccess);
        TickResult stoppingTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Rejected, stoppingTick.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(stoppingTick.Errors).Code);
        Assert.Empty(harness.Ingress.TargetTicks);
        coordinator.Dispose();
    }

    [Fact]
    public void Initialize_ModulesWithTiedOrder_SortsByModuleIdOrdinalAndStopsReverse()
    {
        List<string> events = new();
        RecordingModule moduleC = new("mod.c", 20, events);
        RecordingModule moduleB = new("mod.b", 10, events);
        RecordingModule moduleA = new("mod.a", 10, events);
        RecordingModule moduleEarly = new("mod.early", -5, events);
        SimulationRunnerHarness harness = new();
        WorldOptions options = new(SimulationTestData.WorldId, 42UL, 8, 1_000, 1_000);
        TestServiceProvider services = new();
        TickCoordinator coordinator = CreateCoordinator(
            harness,
            new IWorldModule[] { moduleC, moduleB, moduleA, moduleEarly },
            services,
            options);

        Assert.True(coordinator.Configure().IsSuccess);
        Assert.True(coordinator.Initialize().IsSuccess);

        Assert.Equal(
            new[] { "init:mod.early", "init:mod.a", "init:mod.b", "init:mod.c" },
            events.ToArray());
        Assert.Same(options, moduleA.InitializationContexts[0].Options);
        Assert.Same(services, moduleA.InitializationContexts[0].Services);
        Assert.NotNull(moduleA.InitializationContexts[0].ObjectRegistry);
        Assert.Same(
            moduleA.InitializationContexts[0].ObjectRegistry,
            moduleB.InitializationContexts[0].ObjectRegistry);

        Assert.True(coordinator.BeginStop().IsSuccess);
        Assert.Equal(
            new[]
            {
                "init:mod.early",
                "init:mod.a",
                "init:mod.b",
                "init:mod.c",
                "stop:mod.c",
                "stop:mod.b",
                "stop:mod.a",
                "stop:mod.early",
            },
            events.ToArray());
        Assert.All(moduleA.StopContexts, context => Assert.False(context.IsFaulted));
        Assert.All(moduleB.StopContexts, context => Assert.False(context.IsFaulted));
        Assert.All(moduleC.StopContexts, context => Assert.False(context.IsFaulted));
        Assert.All(moduleEarly.StopContexts, context => Assert.False(context.IsFaulted));
        coordinator.Dispose();
    }

    [Fact]
    public void Initialize_ModuleReturnsFailure_RollsBackInitializedModulesAndFaultsWorld()
    {
        List<string> events = new();
        RecordingModule first = new("mod.first", 10, events);
        RecordingModule failing = new(
            "mod.failing",
            20,
            events,
            initializeResult: _ => Result<Unit>.Failure(
                new GsrError(ErrorCode.ValidationFailed, "module init failed.")));
        RecordingModule third = new("mod.third", 30, events);
        SimulationRunnerHarness harness = new();
        TickCoordinator coordinator = CreateCoordinator(
            harness,
            new IWorldModule[] { first, failing, third });

        Assert.True(coordinator.Configure().IsSuccess);
        Result<Unit> initialize = coordinator.Initialize();

        Assert.False(initialize.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, initialize.Error.Code);
        Assert.Equal("module init failed.", initialize.Error.Message);
        Assert.Contains("ModuleId=mod.failing", initialize.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(WorldState.Faulted, coordinator.State);
        Assert.Equal(
            new[]
            {
                "init:mod.first",
                "init:mod.failing",
                "stop:mod.first",
            },
            events.ToArray());
        Assert.True(first.StopContexts[0].IsFaulted);
        Assert.Empty(third.InitializationContexts);
        Assert.Empty(failing.StopContexts);
        Assert.Empty(third.StopContexts);

        TickResult faultedTick = coordinator.AdvanceOneTick();
        Assert.Equal(TickStatus.Faulted, faultedTick.Status);
        Assert.Equal(TickPhase.Faulted, faultedTick.LastPhase);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(faultedTick.Errors).Code);
        Assert.Empty(harness.Ingress.TargetTicks);

        coordinator.Dispose();
        Assert.Equal(WorldState.Disposed, coordinator.State);
        Assert.Single(first.StopContexts);
    }

    [Fact]
    public void Initialize_ModuleThrows_RollsBackAndFaultsWithDiagnostic()
    {
        List<string> events = new();
        RecordingModule first = new("mod.first", 10, events);
        RecordingModule throwing = new(
            "mod.throwing",
            20,
            events,
            initializeException: new InvalidOperationException("module boom"));
        SimulationRunnerHarness harness = new();
        TickCoordinator coordinator = CreateCoordinator(harness, new IWorldModule[] { first, throwing });

        Assert.True(coordinator.Configure().IsSuccess);
        Result<Unit> initialize = coordinator.Initialize();

        Assert.False(initialize.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, initialize.Error.Code);
        Assert.Contains("ModuleId=mod.throwing", initialize.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("module boom", initialize.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(WorldState.Faulted, coordinator.State);
        Assert.Equal(new[] { "init:mod.first", "init:mod.throwing", "stop:mod.first" }, events.ToArray());
        Assert.True(first.StopContexts[0].IsFaulted);
        coordinator.Dispose();
    }

    [Fact]
    public void Configure_DuplicateModuleIds_RejectsConfigurationAndStaysCreated()
    {
        List<string> events = new();
        RecordingModule first = new("mod.dup", 10, events);
        RecordingModule second = new("mod.dup", 20, events);
        SimulationRunnerHarness harness = new();
        TickCoordinator coordinator = CreateCoordinator(harness, new IWorldModule[] { first, second });

        Result<Unit> configure = coordinator.Configure();

        Assert.False(configure.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, configure.Error.Code);
        Assert.Equal(WorldState.Created, coordinator.State);
        Assert.False(coordinator.Initialize().IsSuccess);
        Assert.Empty(events);
        coordinator.Dispose();
    }

    [Fact]
    public void AdvanceOneTick_TickFaults_TransitionsWorldToFaultedAndBlocksFurtherTicks()
    {
        SimulationRunnerHarness harness = new();
        harness.Invariants.Handler = _ => Result<Unit>.Failure(
            new GsrError(ErrorCode.CoreInvariantViolation, "invariant broken."));
        TickCoordinator coordinator = CreateCoordinator(harness);
        Assert.True(coordinator.Configure().IsSuccess);
        Assert.True(coordinator.Initialize().IsSuccess);

        TickResult result = coordinator.AdvanceOneTick();

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(WorldState.Faulted, coordinator.State);
        Assert.Equal(0, coordinator.CompletedTick);
        Assert.Equal(1, harness.Time.CurrentTick.Value);

        TickResult second = coordinator.AdvanceOneTick();

        Assert.Equal(TickStatus.Faulted, second.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(second.Errors).Code);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        coordinator.Dispose();
    }

    [Fact]
    public void AdvanceOneTick_ConcurrentCall_CompletesOnceAndRejectsReentrantCall()
    {
        SimulationRunnerHarness harness = new();
        using ManualResetEventSlim ingressEntered = new(false);
        using ManualResetEventSlim releaseIngress = new(false);
        using ManualResetEventSlim concurrentFinished = new(false);
        harness.Ingress.FreezeHandler = targetTick =>
        {
            ingressEntered.Set();
            releaseIngress.Wait();
            return SimulationTestData.EmptyInput(targetTick);
        };
        TickCoordinator coordinator = CreateCoordinator(harness);
        Assert.True(coordinator.Configure().IsSuccess);
        Assert.True(coordinator.Initialize().IsSuccess);
        TickResult? outerResult = null;
        TickResult? concurrentResult = null;
        Thread first = new(() => outerResult = coordinator.AdvanceOneTick());
        first.Start();
        Assert.True(ingressEntered.Wait(TimeSpan.FromSeconds(10)));
        Thread second = new(() =>
        {
            concurrentResult = coordinator.AdvanceOneTick();
            concurrentFinished.Set();
        });
        second.Start();
        Assert.True(concurrentFinished.Wait(TimeSpan.FromSeconds(10)));
        releaseIngress.Set();
        Assert.True(first.Join(TimeSpan.FromSeconds(10)));
        Assert.True(second.Join(TimeSpan.FromSeconds(10)));

        Assert.NotNull(outerResult);
        Assert.Equal(TickStatus.Completed, outerResult.Status);
        Assert.Equal(1, outerResult.CompletedTick);
        Assert.NotNull(concurrentResult);
        Assert.Equal(TickStatus.Rejected, concurrentResult.Status);
        GsrError error = Assert.Single(concurrentResult.Errors);
        Assert.Equal(ErrorCode.InvalidState, error.Code);
        Assert.Contains("WorldBusy", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, coordinator.CompletedTick);
        Assert.Equal(WorldState.Active, coordinator.State);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        coordinator.Dispose();
    }

    [Fact]
    public void BeginStop_ModuleStopFails_ReturnsDiagnosticAndDisposeThrowsOnce()
    {
        List<string> events = new();
        RecordingModule failing = new(
            "mod.stop-fail",
            10,
            events,
            stopResult: _ => Result<Unit>.Failure(
                new GsrError(ErrorCode.IoFailure, "module stop failed.")));
        SimulationRunnerHarness harness = new();
        TickCoordinator coordinator = CreateCoordinator(harness, new IWorldModule[] { failing });
        Assert.True(coordinator.Configure().IsSuccess);
        Assert.True(coordinator.Initialize().IsSuccess);

        Result<Unit> stop = coordinator.BeginStop();

        Assert.False(stop.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, stop.Error.Code);
        Assert.Contains("ModuleId=mod.stop-fail", stop.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(WorldState.Faulted, coordinator.State);
        Assert.Single(failing.StopContexts);
        Assert.False(failing.StopContexts[0].IsFaulted);

        Result<Unit> secondStop = coordinator.BeginStop();
        Assert.False(secondStop.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, secondStop.Error.Code);
        Assert.Single(failing.StopContexts);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(coordinator.Dispose);
        Assert.Contains("module stop failed", exception.Message, StringComparison.Ordinal);
        Assert.Equal(WorldState.Disposed, coordinator.State);
        coordinator.Dispose();
        Assert.Single(failing.StopContexts);
    }

    [Fact]
    public void Constructor_ZeroEpoch_ThrowsArgumentOutOfRange()
    {
        SimulationRunnerHarness harness = new();
        WorldOptions options = new(SimulationTestData.WorldId, 42UL);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TickCoordinator(
            options,
            0,
            harness.Ingress,
            harness.Time,
            harness.Timers,
            harness.Snapshots,
            harness.Scheduler,
            harness.Commits,
            harness.Causal,
            harness.Lifecycle,
            harness.Invariants,
            harness.Barrier));
    }

    private static TickCoordinator CreateCoordinator(
        SimulationRunnerHarness harness,
        IReadOnlyList<IWorldModule>? modules = null,
        IServiceProvider? services = null,
        WorldOptions? options = null)
    {
        WorldOptions resolvedOptions = options ?? new WorldOptions(
            harness.WorldId,
            12345UL,
            8,
            1_000,
            1_000);
        return new TickCoordinator(
            resolvedOptions,
            harness.Epoch,
            harness.Ingress,
            harness.Time,
            harness.Timers,
            harness.Snapshots,
            harness.Scheduler,
            harness.Commits,
            harness.Causal,
            harness.Lifecycle,
            harness.Invariants,
            harness.Barrier,
            modules,
            services,
            objectRegistry: null,
            phaseObserver: harness.Observer);
    }

    private sealed class TestServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class RecordingModule : IWorldModule
    {
        private readonly List<string> _events;
        private readonly Func<WorldInitializationContext, Result<Unit>>? _initializeResult;
        private readonly Exception? _initializeException;
        private readonly Func<WorldShutdownContext, Result<Unit>>? _stopResult;

        public RecordingModule(
            string moduleId,
            int initializationOrder,
            List<string> events,
            Func<WorldInitializationContext, Result<Unit>>? initializeResult = null,
            Exception? initializeException = null,
            Func<WorldShutdownContext, Result<Unit>>? stopResult = null)
        {
            ModuleId = moduleId;
            InitializationOrder = initializationOrder;
            _events = events;
            _initializeResult = initializeResult;
            _initializeException = initializeException;
            _stopResult = stopResult;
        }

        public string ModuleId { get; }

        public int InitializationOrder { get; }

        public List<WorldInitializationContext> InitializationContexts { get; } = new();

        public List<WorldShutdownContext> StopContexts { get; } = new();

        public Result<Unit> Initialize(WorldInitializationContext context)
        {
            InitializationContexts.Add(context);
            _events.Add("init:" + ModuleId);
            if (_initializeException is not null)
            {
                throw _initializeException;
            }

            return _initializeResult is null
                ? Result<Unit>.Success(Unit.Value)
                : _initializeResult(context);
        }

        public Result<Unit> Stop(WorldShutdownContext context)
        {
            StopContexts.Add(context);
            _events.Add("stop:" + ModuleId);
            return _stopResult is null
                ? Result<Unit>.Success(Unit.Value)
                : _stopResult(context);
        }
    }
}
