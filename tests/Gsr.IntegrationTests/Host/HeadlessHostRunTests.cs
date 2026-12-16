using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Host.Headless;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.IntegrationTests.Host;

public sealed class HeadlessHostRunTests
{
    [Fact]
    public void StartNewWorld_DefaultOptions_ReportsDeterministicIdentityAndActiveWorld()
    {
        string root = CreateTempRoot();
        try
        {
            HeadlessHostOptions options = new()
            {
                WorldName = "run-start",
                Seed = 99,
                SnapshotDirectory = root,
            };
            using HeadlessHost host = CreateHost(options);

            HeadlessOperationResult result = host.StartNewWorld();

            Assert.True(result.Succeeded, result.Error?.Message);
            Assert.Equal(HeadlessExitCode.Success, result.ExitCode);
            HeadlessHostSummary summary = result.Summary;
            WorldId expectedWorldId = HeadlessHost.DeriveWorldId("run-start", 99).Value;
            Assert.Equal(expectedWorldId, host.WorldId);
            Assert.Equal(expectedWorldId, summary.WorldId);
            Assert.Equal(99UL, summary.WorldSeed);
            Assert.Equal(1UL, summary.WorldEpoch);
            Assert.Equal(WorldState.Active, summary.State);
            Assert.Equal(0, summary.CompletedTick);
            Assert.Equal(64, summary.StateHash.Length);
            Assert.Equal(0, summary.DiagnosticErrorCount);
            Assert.False(summary.Faulted);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RunTicks_TenThousandTicks_CompletesWithSummaryAndActiveState()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-10k",
                Seed = 123,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);

            HeadlessOperationResult result = host.RunTicks(10_000);

            Assert.True(result.Succeeded, result.Error?.Message);
            Assert.Equal(HeadlessExitCode.Success, result.ExitCode);
            HeadlessHostSummary summary = result.Summary;
            Assert.Equal(10_000, summary.CompletedTick);
            Assert.Equal(WorldState.Active, summary.State);
            Assert.False(summary.Faulted);
            Assert.Equal(0, summary.DiagnosticErrorCount);
            Assert.Equal(0, summary.CommandAcceptedCount);
            Assert.Equal(0, summary.CommandRejectedCount);
            Assert.Equal(64, summary.StateHash.Length);
            Assert.True(summary.DiagnosticElapsedMilliseconds >= 0);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RunTicks_SameWorldNameSeedAndOptions_ProducesIdenticalStateHash()
    {
        string firstRoot = CreateTempRoot();
        string secondRoot = CreateTempRoot();
        try
        {
            using HeadlessHost first = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-deterministic",
                Seed = 777,
                SnapshotDirectory = firstRoot,
            });
            Assert.True(first.StartNewWorld().Succeeded);
            HeadlessOperationResult firstResult = first.RunTicks(250);
            Assert.True(firstResult.Succeeded, firstResult.Error?.Message);

            using HeadlessHost second = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-deterministic",
                Seed = 777,
                SnapshotDirectory = secondRoot,
            });
            Assert.True(second.StartNewWorld().Succeeded);
            HeadlessOperationResult secondResult = second.RunTicks(250);
            Assert.True(secondResult.Succeeded, secondResult.Error?.Message);

            Assert.Equal(first.WorldId, second.WorldId);
            Assert.Equal(250, firstResult.Summary.CompletedTick);
            Assert.Equal(firstResult.Summary.CompletedTick, secondResult.Summary.CompletedTick);
            Assert.Equal(firstResult.Summary.StateHash, secondResult.Summary.StateHash);
        }
        finally
        {
            DeleteTempRoot(firstRoot);
            DeleteTempRoot(secondRoot);
        }
    }

    [Fact]
    public void RunTicks_DifferentSeed_ProducesDifferentWorldIdentityAndStateHash()
    {
        string firstRoot = CreateTempRoot();
        string secondRoot = CreateTempRoot();
        try
        {
            using HeadlessHost first = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-seed",
                Seed = 1,
                SnapshotDirectory = firstRoot,
            });
            Assert.True(first.StartNewWorld().Succeeded);
            HeadlessOperationResult firstResult = first.RunTicks(25);
            Assert.True(firstResult.Succeeded, firstResult.Error?.Message);

            using HeadlessHost second = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-seed",
                Seed = 2,
                SnapshotDirectory = secondRoot,
            });
            Assert.True(second.StartNewWorld().Succeeded);
            HeadlessOperationResult secondResult = second.RunTicks(25);
            Assert.True(secondResult.Succeeded, secondResult.Error?.Message);

            Assert.NotEqual(first.WorldId, second.WorldId);
            Assert.NotEqual(firstResult.Summary.StateHash, secondResult.Summary.StateHash);
        }
        finally
        {
            DeleteTempRoot(firstRoot);
            DeleteTempRoot(secondRoot);
        }
    }

    [Fact]
    public void Create_InvalidOptions_ReturnsValidationFailure()
    {
        HeadlessHostOptions options = new()
        {
            WorldName = "invalid",
            Seed = 1,
            Epoch = 0,
        };

        Result<HeadlessHost> result = HeadlessHost.Create(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("Epoch", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RunTicks_ExceedingMaxTicks_ReturnsConfigurationErrorWithoutAdvancing()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-budget",
                Seed = 5,
                MaxTicks = 4,
                SnapshotDirectory = root,
            });
            Assert.True(host.StartNewWorld().Succeeded);

            HeadlessOperationResult result = host.RunTicks(5);

            Assert.False(result.Succeeded);
            Assert.Equal(HeadlessExitCode.ConfigurationError, result.ExitCode);
            Assert.Equal(ErrorCode.BudgetExceeded, result.Error!.Value.Code);
            Assert.Equal(0, result.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, result.Summary.State);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RunTicks_ProcessorThrows_StopsLoopAndWritesFaultDiagnostics()
    {
        string root = CreateTempRoot();
        try
        {
            FailingProcessor processor = new(failOnInvocation: 3);
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "run-fault",
                Seed = 11,
                SnapshotDirectory = root,
                ExtraProcessors = new ISimulationProcessor[] { processor },
            });
            Assert.True(host.StartNewWorld().Succeeded);

            HeadlessOperationResult result = host.RunTicks(10);

            Assert.False(result.Succeeded);
            Assert.Equal(HeadlessExitCode.WorldFaulted, result.ExitCode);
            Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error!.Value.Code);
            Assert.Contains("Simulation processor threw", result.Error.Value.Message, StringComparison.Ordinal);
            HeadlessHostSummary summary = result.Summary;
            Assert.Equal(WorldState.Faulted, summary.State);
            Assert.True(summary.Faulted);
            Assert.Equal(2, summary.CompletedTick);
            Assert.Equal(3, processor.Invocations);
            Assert.True(summary.DiagnosticErrorCount >= 1);
            Assert.False(string.IsNullOrWhiteSpace(summary.LastFaultReportPath));
            Assert.True(File.Exists(summary.LastFaultReportPath!));
            string report = File.ReadAllText(summary.LastFaultReportPath!);
            Assert.Contains("Simulation processor threw", report, StringComparison.Ordinal);
            Assert.Contains("CompletedTick=2", report, StringComparison.Ordinal);

            HeadlessOperationResult secondRun = host.RunTicks(1);
            Assert.False(secondRun.Succeeded);
            Assert.Equal(HeadlessExitCode.WorldFaulted, secondRun.ExitCode);
            Assert.Equal(3, processor.Invocations);
            Assert.True(host.Shutdown().Succeeded);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void SaveSnapshot_WhenWriteFaults_RetainsPreviousSnapshotAndHostWorld()
    {
        string root = CreateTempRoot();
        try
        {
            FailFromGenerationInjector injector = new(failFromGeneration: 2);
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "save-fault",
                Seed = 17,
                SnapshotDirectory = root,
                SnapshotFaultInjector = injector,
            });
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(10).Succeeded);
            HeadlessOperationResult firstSave = host.SaveSnapshot();
            Assert.True(firstSave.Succeeded, firstSave.Error?.Message);

            AtomicSnapshotStore store = new(root);
            Result<SnapshotManifest> firstLatest = store.ReadLatest(host.WorldId);
            Assert.True(firstLatest.IsSuccess, firstLatest.Error.Message);
            Assert.Equal(10, firstLatest.Value.Header.CompletedTick);
            string firstChecksum = firstLatest.Value.AggregateChecksum;

            Assert.True(host.RunTicks(10).Succeeded);
            HeadlessOperationResult failedSave = host.SaveSnapshot();

            Assert.False(failedSave.Succeeded);
            Assert.Equal(HeadlessExitCode.SnapshotError, failedSave.ExitCode);
            Assert.Equal(ErrorCode.IoFailure, failedSave.Error!.Value.Code);
            Assert.Equal(1, injector.FaultCount);
            Assert.Equal(10, failedSave.Summary.LastSavedTick);
            Assert.Equal(20, failedSave.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, failedSave.Summary.State);
            Assert.True(failedSave.Summary.DiagnosticErrorCount >= 1);
            Result<SnapshotManifest> secondLatest = store.ReadLatest(host.WorldId);
            Assert.True(secondLatest.IsSuccess, secondLatest.Error.Message);
            Assert.Equal(10, secondLatest.Value.Header.CompletedTick);
            Assert.Equal(firstChecksum, secondLatest.Value.AggregateChecksum);
            Assert.Single(Directory.GetFiles(root, "snapshot.*.json", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(root, "*.tmp-*", SearchOption.AllDirectories));

            HeadlessOperationResult continued = host.RunTicks(1);
            Assert.True(continued.Succeeded, continued.Error?.Message);
            Assert.Equal(21, continued.Summary.CompletedTick);

            HeadlessOperationResult restoredOld = host.RestoreLatest();
            Assert.True(restoredOld.Succeeded, restoredOld.Error?.Message);
            Assert.Equal(10, restoredOld.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, restoredOld.Summary.State);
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
        return Path.Combine(Path.GetTempPath(), "gsr-host-run-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FailingProcessor : ISimulationProcessor
    {
        private readonly int _failOnInvocation;

        public FailingProcessor(int failOnInvocation)
        {
            _failOnInvocation = failOnInvocation;
            Descriptor = new ProcessorDescriptor(
                "gsr.test.host.fault",
                "proc.test.host.fault",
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
            if (Invocations >= _failOnInvocation)
            {
                throw new InvalidOperationException("Injected processor failure.");
            }
        }
    }

    private sealed class FailFromGenerationInjector : ISnapshotIoFaultInjector
    {
        private readonly long _failFromGeneration;

        public FailFromGenerationInjector(long failFromGeneration)
        {
            _failFromGeneration = failFromGeneration;
        }

        public int FaultCount { get; private set; }

        public GsrError? GetFault(SnapshotIoFaultRequest request)
        {
            if (request.Stage != SnapshotIoStage.WriteTemporaryFile ||
                request.SnapshotGeneration < _failFromGeneration)
            {
                return null;
            }

            FaultCount++;
            return new GsrError(
                ErrorCode.IoFailure,
                "Injected snapshot temporary write failure.",
                $"Generation={request.SnapshotGeneration}.");
        }
    }
}
