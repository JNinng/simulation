using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Diagnostics.Contracts;
using Gsr.Diagnostics.Runtime;
using Gsr.Host.Headless;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.IntegrationTests.Host;

public sealed class HeadlessHostLifecycleTests
{
    [Fact]
    public void PauseThenResume_ActiveWorld_TransitionsAndAllowsTicksOnlyWhenActive()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-pause",
                Seed = 53,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);

            HeadlessOperationResult pauseResult = host.Pause();
            Assert.True(pauseResult.Succeeded, pauseResult.Error?.Message);
            Assert.Equal(WorldState.Paused, pauseResult.Summary.State);
            Assert.Equal(0, pauseResult.Summary.CompletedTick);

            HeadlessOperationResult rejectedRun = host.RunTicks(1);
            Assert.False(rejectedRun.Succeeded);
            Assert.Equal(HeadlessExitCode.RuntimeError, rejectedRun.ExitCode);
            Assert.Equal(ErrorCode.InvalidState, rejectedRun.Error!.Value.Code);
            Assert.Equal(WorldState.Paused, rejectedRun.Summary.State);
            Assert.Equal(0, rejectedRun.Summary.CompletedTick);

            HeadlessOperationResult resumeResult = host.Resume();
            Assert.True(resumeResult.Succeeded, resumeResult.Error?.Message);
            Assert.Equal(WorldState.Active, resumeResult.Summary.State);

            HeadlessOperationResult runResult = host.RunTicks(1);
            Assert.True(runResult.Succeeded, runResult.Error?.Message);
            Assert.Equal(1, runResult.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, runResult.Summary.State);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Shutdown_WhenCalledTwice_IsIdempotentAndDisposesWorld()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-shutdown",
                Seed = 59,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(2).Succeeded);

            HeadlessOperationResult firstShutdown = host.Shutdown();
            HeadlessOperationResult secondShutdown = host.Shutdown();

            Assert.True(firstShutdown.Succeeded, firstShutdown.Error?.Message);
            Assert.True(secondShutdown.Succeeded, secondShutdown.Error?.Message);
            Assert.Equal(HeadlessExitCode.Success, firstShutdown.ExitCode);
            Assert.Equal(HeadlessExitCode.Success, secondShutdown.ExitCode);
            Assert.Equal(WorldState.Disposed, firstShutdown.Summary.State);
            Assert.Equal(WorldState.Disposed, secondShutdown.Summary.State);
            Assert.True(host.IsDisposed);

            HeadlessOperationResult afterShutdown = host.RunTicks(1);
            Assert.False(afterShutdown.Succeeded);
            Assert.Equal(HeadlessExitCode.RuntimeError, afterShutdown.ExitCode);
            Assert.Equal(WorldState.Disposed, afterShutdown.Summary.State);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Dispose_WithoutExplicitShutdown_ReleasesResourcesAndIsIdempotent()
    {
        string root = CreateTempRoot();
        try
        {
            HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-dispose",
                Seed = 61,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(2).Succeeded);

            host.Dispose();
            host.Dispose();

            HeadlessHostSummary summary = host.GetSummary();
            Assert.Equal(WorldState.Disposed, summary.State);
            Assert.True(host.IsDisposed);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RunTicks_WithAlreadyCancelledToken_ReturnsCancelledWithoutAdvancing()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-cancel-pre",
                Seed = 67,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);
            using CancellationTokenSource cancellation = new();
            cancellation.Cancel();

            HeadlessOperationResult result = host.RunTicks(5, cancellation.Token);

            Assert.False(result.Succeeded);
            Assert.Equal(HeadlessExitCode.Cancelled, result.ExitCode);
            Assert.Equal(0, result.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, result.Summary.State);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public async Task RunTicksAsync_CancelledByProcessor_StopsAtTickBoundaryAndShutsDown()
    {
        string root = CreateTempRoot();
        try
        {
            using CancellationTokenSource cancellation = new();
            CancellingProcessor processor = new(cancellation, cancelOnInvocation: 5);
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-cancel-run",
                Seed = 71,
                SnapshotDirectory = root,
                ExtraProcessors = new ISimulationProcessor[] { processor },
            });
            Assert.True(host.StartNewWorld().Succeeded);

            Task<HeadlessOperationResult> runTask = host.RunTicksAsync(100, cancellation.Token);
            HeadlessOperationResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(runTask.IsCompletedSuccessfully);
            Assert.False(result.Succeeded);
            Assert.Equal(HeadlessExitCode.Cancelled, result.ExitCode);
            Assert.Equal(5, result.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, result.Summary.State);
            Assert.Equal(5, processor.Invocations);

            HeadlessOperationResult shutdownResult = host.Shutdown();
            Assert.True(shutdownResult.Succeeded, shutdownResult.Error?.Message);
            Assert.Equal(WorldState.Disposed, shutdownResult.Summary.State);
            Assert.True(host.IsDisposed);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void BeginStop_WhenCalledTwice_IsIdempotentAndShutdownDisposesWorld()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-begin-stop",
                Seed = 79,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(2).Succeeded);

            HeadlessOperationResult firstStop = host.BeginStop();
            HeadlessOperationResult secondStop = host.BeginStop();

            Assert.True(firstStop.Succeeded, firstStop.Error?.Message);
            Assert.True(secondStop.Succeeded, secondStop.Error?.Message);
            Assert.Equal(WorldState.Stopping, firstStop.Summary.State);
            Assert.Equal(WorldState.Stopping, secondStop.Summary.State);
            HeadlessOperationResult rejectedRun = host.RunTicks(1);
            Assert.False(rejectedRun.Succeeded);
            Assert.Equal(HeadlessExitCode.RuntimeError, rejectedRun.ExitCode);
            Assert.Equal(2, rejectedRun.Summary.CompletedTick);

            HeadlessOperationResult shutdown = host.Shutdown();
            Assert.True(shutdown.Succeeded, shutdown.Error?.Message);
            Assert.Equal(WorldState.Disposed, shutdown.Summary.State);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Shutdown_WithOrderedModules_InitializesAscendingAndStopsReverseOrder()
    {
        string root = CreateTempRoot();
        try
        {
            List<string> events = new();
            RecordingModule first = new("mod.a", 1, events);
            RecordingModule second = new("mod.b", 2, events);
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-modules",
                Seed = 83,
                SnapshotDirectory = root,
                Modules = new IWorldModule[] { second, first },
            });

            HeadlessOperationResult start = host.StartNewWorld();
            Assert.True(start.Succeeded, start.Error?.Message);
            Assert.Equal(new[] { "init:mod.a", "init:mod.b" }, events.ToArray());

            HeadlessOperationResult shutdown = host.Shutdown();

            Assert.True(shutdown.Succeeded, shutdown.Error?.Message);
            Assert.Equal(
                new[] { "init:mod.a", "init:mod.b", "stop:mod.b", "stop:mod.a" },
                events.ToArray());
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Shutdown_WithSaveOnShutdown_SavesFinalSnapshotBeforeDispose()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-save-shutdown",
                Seed = 73,
                SnapshotDirectory = root,
                SaveOnShutdown = true,
            });
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(7).Succeeded);

            HeadlessOperationResult shutdownResult = host.Shutdown();

            Assert.True(shutdownResult.Succeeded, shutdownResult.Error?.Message);
            Assert.Equal(WorldState.Disposed, shutdownResult.Summary.State);
            Assert.Equal(7, shutdownResult.Summary.LastSavedTick);
            Assert.Equal(1, shutdownResult.Summary.SnapshotSaveCount);
            Result<SnapshotManifest> latest = new AtomicSnapshotStore(root).ReadLatest(host.WorldId);
            Assert.True(latest.IsSuccess, latest.Error.Message);
            Assert.Equal(7, latest.Value.Header.CompletedTick);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void Shutdown_WithMetricsExporter_FlushesCompletedTickCounter()
    {
        string root = CreateTempRoot();
        try
        {
            List<MetricSample> samples = new();
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "lifecycle-metrics",
                Seed = 89,
                SnapshotDirectory = root,
                MetricsExporter = new CapturingMetricsExporter(samples),
            });
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(3).Succeeded);

            HeadlessOperationResult shutdownResult = host.Shutdown();

            Assert.True(shutdownResult.Succeeded, shutdownResult.Error?.Message);
            Assert.Contains(
                samples,
                sample => string.Equals(sample.Name, "gsr.host.completed_ticks", StringComparison.Ordinal) &&
                    sample.Tick == 3 &&
                    sample.Value == 3);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    private static HeadlessHost CreateHost(HeadlessHostOptions options)
    {
        Result<HeadlessHost> created = HeadlessHost.Create(options);
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException(
                "Failed to create headless host: " + created.Error.Code + ": " + created.Error.Message);
        }

        return created.Value;
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-host-lifecycle-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CapturingMetricsExporter : IMetricsExporter
    {
        private readonly List<MetricSample> _samples;

        public CapturingMetricsExporter(List<MetricSample> samples)
        {
            _samples = samples;
        }

        public void Export(IReadOnlyList<MetricSample> samples)
        {
            _samples.AddRange(samples);
        }
    }

    private sealed class RecordingModule : IWorldModule
    {
        private readonly List<string> _events;

        public RecordingModule(string moduleId, int initializationOrder, List<string> events)
        {
            ModuleId = moduleId;
            InitializationOrder = initializationOrder;
            _events = events;
        }

        public string ModuleId { get; }

        public int InitializationOrder { get; }

        public Result<Unit> Initialize(WorldInitializationContext context)
        {
            _ = context;
            _events.Add("init:" + ModuleId);
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> Stop(WorldShutdownContext context)
        {
            _ = context;
            _events.Add("stop:" + ModuleId);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class CancellingProcessor : ISimulationProcessor
    {
        private readonly CancellationTokenSource _cancellation;
        private readonly int _cancelOnInvocation;

        public CancellingProcessor(CancellationTokenSource cancellation, int cancelOnInvocation)
        {
            _cancellation = cancellation;
            _cancelOnInvocation = cancelOnInvocation;
            Descriptor = new ProcessorDescriptor(
                "gsr.test.host.cancel",
                "proc.test.host.cancel",
                ProcessorPhase.DomainResolve,
                Array.Empty<ResourceAccess>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                new TimeDomainId("gsr.time.game"),
                1,
                false,
                DeterminismClass.Deterministic,
                ProcessorFailurePolicy.FaultWorld,
                10,
                10);
        }

        public ProcessorDescriptor Descriptor { get; }

        public int Invocations { get; private set; }

        public void Execute(in ProcessorContext context, IntentBuffer output)
        {
            _ = context;
            _ = output;
            Invocations++;
            if (Invocations == _cancelOnInvocation)
            {
                _cancellation.Cancel();
            }
        }
    }
}
