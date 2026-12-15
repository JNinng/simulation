using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.DeterminismTests.Harness;

public sealed class TickReplayHarnessTests
{
    private static readonly WorldId World = new(0xD00D, 0x1234);
    private static readonly StableId EntityOne = new(0x10, 1);
    private static readonly StableId EntityTwo = new(0x10, 2);
    private static readonly StableId EntityThree = new(0x10, 3);
    private static readonly StableId EntityFour = new(0x10, 4);

    [Fact]
    public void Run_RepeatedSameInput_ProducesIdenticalPerTickHashesOrdersRngAndOverallHash()
    {
        ReplayInput input = CreateInput(workerCount: 1);
        using TickReplayHarness firstHarness = CreateHarness(input);
        using TickReplayHarness secondHarness = CreateHarness(input);

        ReplayRunResult first = firstHarness.Run(12);
        ReplayRunResult second = secondHarness.Run(12);

        Assert.True(first.Succeeded, DescribeFailure(first));
        Assert.True(second.Succeeded, DescribeFailure(second));
        Assert.Empty(first.Diagnostics);
        Assert.Empty(second.Diagnostics);
        Assert.Equal(12, first.CompletedTick);
        Assert.Equal(12, first.Ticks.Count);
        Assert.Equal(first.OverallStateHash, second.OverallStateHash);
        Assert.Equal(first.Trajectory.Ticks.Count, second.Trajectory.Ticks.Count);
        for (int index = 0; index < first.Ticks.Count; index++)
        {
            ReplayTickTrace expected = first.Ticks[index];
            ReplayTickTrace actual = second.Ticks[index];
            Assert.Equal(expected.Tick, actual.Tick);
            Assert.Equal(expected.StateHash, actual.StateHash);
            Assert.Equal(expected.Checkpoint, actual.Checkpoint);
            Assert.Equal(expected.CommandOrder, actual.CommandOrder);
            Assert.Equal(expected.EventOrder, actual.EventOrder);
            Assert.Equal(expected.RngStates, actual.RngStates);
            Assert.StartsWith("sha256:", expected.StateHash.CanonicalText, StringComparison.Ordinal);
        }

        Assert.Contains(
            first.Ticks,
            tick => tick.EventOrder.Any(entry =>
                entry.Type == ReplayHarnessConstants.TimerEventType));
        Assert.Contains(
            first.Ticks,
            tick => tick.CommandOrder.Any(entry => entry.CausalRound.HasValue));
        Assert.Contains(
            first.Ticks,
            tick => tick.Checkpoint.CommandCount > 0 && tick.Checkpoint.EventCount > 0);
        ReplayTickTrace last = first.Ticks[^1];
        Assert.Equal(8, last.RngStates.Count);
        Assert.All(last.RngStates, trace => Assert.Equal(24UL, trace.State.DrawCount));
        Assert.Equal(last.StateHash, last.Checkpoint.CheckpointHash);
        Assert.Equal(12, last.Checkpoint.SnapshotGeneration);
        TrajectoryDiff selfDiff = StateHasher.Compare(first.Trajectory, second.Trajectory);
        Assert.True(selfDiff.IsEquivalent, selfDiff.Summary);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void Run_Workers1_2_4_8_ProduceEquivalentTrajectoriesOrdersAndRngStates(int workerCount)
    {
        ReplayInput baselineInput = CreateInput(workerCount: 1);
        using TickReplayHarness baselineHarness = CreateHarness(baselineInput);
        ReplayRunResult baseline = baselineHarness.Run(12);
        ReplayInput workerInput = baselineInput with { WorkerCount = workerCount };
        using TickReplayHarness workerHarness = CreateHarness(workerInput);

        ReplayRunResult worker = workerHarness.Run(12);

        Assert.True(baseline.Succeeded, DescribeFailure(baseline));
        Assert.True(worker.Succeeded, DescribeFailure(worker));
        Assert.Empty(worker.Diagnostics);
        ReplayRunDiff diff = TickReplayHarness.CompareRuns(baseline, worker);
        Assert.True(diff.IsEquivalent, diff.Summary);
        Assert.Null(diff.EarliestDivergenceTick);
        Assert.Empty(diff.FieldDifferences);
        Assert.Empty(diff.OrderDifferences);
        Assert.Equal(baseline.OverallStateHash, worker.OverallStateHash);
        Assert.Equal(baseline.Ticks.Count, worker.Ticks.Count);
        for (int index = 0; index < baseline.Ticks.Count; index++)
        {
            Assert.Equal(baseline.Ticks[index].StateHash, worker.Ticks[index].StateHash);
            Assert.Equal(baseline.Ticks[index].CommandOrder, worker.Ticks[index].CommandOrder);
            Assert.Equal(baseline.Ticks[index].EventOrder, worker.Ticks[index].EventOrder);
            Assert.Equal(baseline.Ticks[index].RngStates, worker.Ticks[index].RngStates);
        }
    }

    [Fact]
    public void SaveAndRestore_ContinuationAtTickEight_MatchesUninterruptedRemainingTicks()
    {
        ReplayInput input = CreateInput(workerCount: 4);
        using TickReplayHarness uninterruptedHarness = CreateHarness(input);
        ReplayRunResult uninterrupted = uninterruptedHarness.Run(16);
        Assert.True(uninterrupted.Succeeded, DescribeFailure(uninterrupted));

        string root = CreateTempRoot();
        try
        {
            using TickReplayHarness splitHarness = CreateHarness(input);
            ReplayRunResult prefix = splitHarness.Run(8);
            Assert.True(prefix.Succeeded, DescribeFailure(prefix));
            Result<SnapshotCaptureCheckpoint> saved = splitHarness.SaveSnapshot(root);
            Assert.True(saved.IsSuccess, saved.Error.Message);
            SnapshotCaptureCheckpoint checkpoint = saved.Value;
            Assert.Equal(8, checkpoint.Tick);
            Assert.Equal(8, checkpoint.Manifest.Header.CompletedTick);
            Assert.Equal(8, checkpoint.Manifest.Header.SnapshotGeneration);
            SnapshotChunk chunk = Assert.Single(checkpoint.Manifest.Chunks);
            Assert.Equal(ReplayHarnessConstants.SnapshotSchema, chunk.Schema);
            Assert.Equal(ReplayHarnessConstants.SnapshotSchemaVersion, chunk.SchemaVersion);
            Assert.Equal(ReplayHarnessConstants.ParticipantId, chunk.OwnerModuleId);
            Assert.True(chunk.Required);
            Assert.Equal(checkpoint.StateHash, prefix.Ticks[^1].StateHash);

            ReplayRestoreResult restored = TickReplayHarness.RestoreFromSnapshot(input, root);

            Assert.True(restored.Succeeded, restored.Error.Message + " " + restored.Error.Detail);
            Assert.NotNull(restored.Harness);
            Assert.NotNull(restored.RestoreReport);
            Assert.True(restored.RestoreReport!.Succeeded);
            Assert.Equal(RestorePhase.Activated, restored.RestoreReport.Phase);
            Assert.NotNull(restored.Manifest);
            Assert.Equal(
                checkpoint.Manifest.AggregateChecksum,
                restored.Manifest!.AggregateChecksum);
            using TickReplayHarness continuationHarness = restored.Harness!;
            Assert.Equal(8, continuationHarness.CompletedTick);
            Assert.Equal(World, continuationHarness.WorldId);
            Assert.Equal(WorldState.Active, restored.RestoreReport.World!.State);

            ReplayRunResult continuation = continuationHarness.Run(16);
            Assert.True(continuation.Succeeded, DescribeFailure(continuation));
            Assert.Equal(8, continuation.StartTick);
            Assert.Equal(16, continuation.CompletedTick);
            Assert.Equal(8, continuation.Ticks.Count);
            ReplayRunResult expectedSuffix = uninterrupted.Slice(9, 16);
            ReplayRunDiff diff = TickReplayHarness.CompareRuns(expectedSuffix, continuation);

            Assert.True(diff.IsEquivalent, diff.Summary);
            Assert.Null(diff.EarliestDivergenceTick);
            Assert.Equal(expectedSuffix.OverallStateHash, continuation.OverallStateHash);
            Assert.Equal(9, continuation.Ticks[0].Tick);
            Assert.Equal(16, continuation.Ticks[^1].Tick);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void SaveSnapshot_IdenticalRuns_ProduceIdenticalManifestBytesAndChecksums()
    {
        ReplayInput input = CreateInput(workerCount: 2);
        string firstRoot = CreateTempRoot();
        string secondRoot = CreateTempRoot();
        try
        {
            using TickReplayHarness firstHarness = CreateHarness(input);
            using TickReplayHarness secondHarness = CreateHarness(input);
            Assert.True(firstHarness.Run(5).Succeeded);
            Assert.True(secondHarness.Run(5).Succeeded);

            Result<SnapshotCaptureCheckpoint> firstSave = firstHarness.SaveSnapshot(firstRoot);
            Result<SnapshotCaptureCheckpoint> secondSave = secondHarness.SaveSnapshot(secondRoot);

            Assert.True(firstSave.IsSuccess, firstSave.Error.Message);
            Assert.True(secondSave.IsSuccess, secondSave.Error.Message);
            Assert.Equal(firstSave.Value.Manifest.Header, secondSave.Value.Manifest.Header);
            Assert.Equal(firstSave.Value.AggregateChecksum, secondSave.Value.AggregateChecksum);
            SnapshotChunk firstChunk = Assert.Single(firstSave.Value.Manifest.Chunks);
            SnapshotChunk secondChunk = Assert.Single(secondSave.Value.Manifest.Chunks);
            Assert.Equal(firstChunk.ChunkId, secondChunk.ChunkId);
            Assert.Equal(firstChunk.Schema, secondChunk.Schema);
            Assert.Equal(firstChunk.Checksum, secondChunk.Checksum);
            Assert.Equal(firstChunk.Payload.ToArray(), secondChunk.Payload.ToArray());
        }
        finally
        {
            DeleteTempRoot(firstRoot);
            DeleteTempRoot(secondRoot);
        }
    }

    [Fact]
    public void SaveSnapshot_WithStoreFault_ReturnsFailureAndKeepsStateAndPreviousSnapshot()
    {
        ReplayInput input = CreateInput(workerCount: 2);
        using TickReplayHarness uninterruptedHarness = CreateHarness(input);
        ReplayRunResult uninterrupted = uninterruptedHarness.Run(8);
        Assert.True(uninterrupted.Succeeded, DescribeFailure(uninterrupted));
        string root = CreateTempRoot();
        try
        {
            using TickReplayHarness splitHarness = CreateHarness(input);
            ReplayRunResult initialPrefix = splitHarness.Run(4);
            Assert.True(initialPrefix.Succeeded, DescribeFailure(initialPrefix));
            Result<SnapshotCaptureCheckpoint> firstSave = splitHarness.SaveSnapshot(root);
            Assert.True(firstSave.IsSuccess, firstSave.Error.Message);
            string originalAggregate = firstSave.Value.AggregateChecksum;

            ReplayRunResult splitToSix = splitHarness.Run(6);
            Assert.True(splitToSix.Succeeded, DescribeFailure(splitToSix));
            FailingSnapshotIoFaultInjector injector = new(SnapshotIoStage.ReplaceLatestPointer);
            Result<SnapshotCaptureCheckpoint> failedSave = splitHarness.SaveSnapshot(root, injector);

            Assert.False(failedSave.IsSuccess);
            Assert.Equal(ErrorCode.IoFailure, failedSave.Error.Code);
            Assert.Equal(1, injector.MatchedCount);
            Assert.Contains(SnapshotIoStage.ReplaceLatestPointer, injector.ObservedStages);
            Assert.Equal(6, splitHarness.CompletedTick);
            Result<SnapshotManifest> latest = new AtomicSnapshotStore(root).ReadLatest(World);
            Assert.True(latest.IsSuccess, latest.Error.Message);
            Assert.Equal(originalAggregate, latest.Value.AggregateChecksum);
            Assert.Equal(4, latest.Value.Header.CompletedTick);

            ReplayRunResult afterFailedSave = splitHarness.Run(8);
            Assert.True(afterFailedSave.Succeeded, DescribeFailure(afterFailedSave));
            ReplayRunDiff firstDiff = TickReplayHarness.CompareRuns(
                uninterrupted.Slice(5, 6),
                splitToSix);
            ReplayRunDiff secondDiff = TickReplayHarness.CompareRuns(
                uninterrupted.Slice(7, 8),
                afterFailedSave);
            Assert.True(firstDiff.IsEquivalent, firstDiff.Summary);
            Assert.True(secondDiff.IsEquivalent, secondDiff.Summary);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RestoreFromSnapshot_IncompatibleContentSet_ReturnsDiagnosticWithoutActivating()
    {
        ReplayInput input = CreateInput(workerCount: 1);
        string root = CreateTempRoot();
        try
        {
            using TickReplayHarness harness = CreateHarness(input);
            Assert.True(harness.Run(5).Succeeded);
            Assert.True(harness.SaveSnapshot(root).IsSuccess);
            ReplayInput incompatible = input with { ContentSetHash = "sha256:different-content" };

            ReplayRestoreResult failed = TickReplayHarness.RestoreFromSnapshot(incompatible, root);

            Assert.False(failed.Succeeded);
            Assert.Null(failed.Harness);
            Assert.NotNull(failed.RestoreReport);
            Assert.False(failed.RestoreReport!.Succeeded);
            Assert.Equal(RestorePhase.Failed, failed.RestoreReport.Phase);
            Assert.Equal(ErrorCode.SchemaMismatch, failed.Error.Code);
            Assert.Equal(RestorePhase.Validate, failed.RestoreReport.Failure!.Phase);
            Assert.Null(failed.RestoreReport.World);
            Assert.Contains("content set hash", failed.RestoreReport.Failure.Error.Message, StringComparison.Ordinal);

            ReplayRestoreResult succeeded = TickReplayHarness.RestoreFromSnapshot(input, root);
            Assert.True(succeeded.Succeeded, succeeded.Error.Message + " " + succeeded.Error.Detail);
            succeeded.Harness!.Dispose();
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RestoreFromSnapshot_MismatchedProcessorConfig_BlocksActivationBeforeSwap()
    {
        ReplayInput input = CreateInput(workerCount: 1);
        string root = CreateTempRoot();
        try
        {
            using TickReplayHarness harness = CreateHarness(input);
            Assert.True(harness.Run(5).Succeeded);
            Assert.True(harness.SaveSnapshot(root).IsSuccess);
            ReplayInput incompatible = input with
            {
                ProcessorConfig = input.ProcessorConfig with { RngDrawsPerTick = 3 },
            };

            ReplayRestoreResult failed = TickReplayHarness.RestoreFromSnapshot(incompatible, root);

            Assert.False(failed.Succeeded);
            Assert.Null(failed.Harness);
            Assert.NotNull(failed.RestoreReport);
            Assert.Equal(RestorePhase.Failed, failed.RestoreReport!.Phase);
            Assert.Equal(RestorePhase.ValidateActivated, failed.RestoreReport.Failure!.Phase);
            Assert.Equal(ErrorCode.SchemaMismatch, failed.Error.Code);
            Assert.Null(failed.RestoreReport.World);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void CompareRuns_DifferentExternalCommand_ReportsEarliestDivergenceSchemaObjectRefAndOrder()
    {
        ReplayInput baselineInput = CreateInput(workerCount: 1);
        List<ReplayCommand> commands = baselineInput.ExternalCommands.ToList();
        ReplayCommand extra = CreateCommand(
            commandLow: 900,
            targetTick: 2,
            targetEntity: EntityThree,
            delta: 777,
            tag: 2);
        commands.Add(extra);
        ReplayInput variantInput = baselineInput with
        {
            ExternalCommands = Array.AsReadOnly(commands.ToArray()),
        };
        using TickReplayHarness baselineHarness = CreateHarness(baselineInput);
        using TickReplayHarness variantHarness = CreateHarness(variantInput);
        ReplayRunResult baseline = baselineHarness.Run(6);
        ReplayRunResult variant = variantHarness.Run(6);

        Assert.True(baseline.Succeeded, DescribeFailure(baseline));
        Assert.True(variant.Succeeded, DescribeFailure(variant));
        ReplayRunDiff diff = TickReplayHarness.CompareRuns(baseline, variant);

        Assert.False(diff.IsEquivalent);
        Assert.Equal(2, diff.EarliestDivergenceTick);
        Assert.NotNull(diff.ExpectedHash);
        Assert.NotNull(diff.ActualHash);
        Assert.Contains(
            diff.FieldDifferences,
            difference => difference.Schema == ReplayHarnessConstants.EntityStateSchema &&
                difference.ObjectRef.HasValue &&
                difference.ObjectRef.Value.Id == EntityThree);
        Assert.Contains(
            diff.OrderDifferences,
            difference => string.Equals(difference.SequenceKind, "command", StringComparison.Ordinal));
        Assert.Contains(ReplayHarnessConstants.EntityStateSchema.Value, diff.Summary, StringComparison.Ordinal);
        Assert.Contains("gsr.replay.entity", diff.Summary, StringComparison.Ordinal);
        Assert.Contains("OrderDifferences=", diff.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_InvalidWorkerCount_ReturnsValidationFailure()
    {
        ReplayInput input = CreateInput(workerCount: 3);

        Result<TickReplayHarness> result = TickReplayHarness.Create(input);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("WorkerCount", result.Error.Message, StringComparison.Ordinal);
    }

    private static ReplayInput CreateInput(int workerCount)
    {
        ModVersion[] mods =
        {
            new("mod.beta", "2.0.0", "sha256:beta"),
            new("mod.alpha", "1.2.0", "sha256:alpha"),
        };
        ReplayEntitySeed[] entities =
        {
            new(EntityOne, 10, 20, 30, 1),
            new(EntityTwo, 11, 21, 31, 1),
            new(EntityThree, 12, 22, 32, 1),
            new(EntityFour, 13, 23, 33, 1),
        };
        List<ReplayCommand> commands = new()
        {
            CreateCommand(101, 2, EntityOne, 3, 0),
            CreateCommand(102, 2, EntityTwo, 5, 1),
            CreateCommand(103, 3, EntityThree, 7, 2),
            CreateCommand(104, 5, EntityFour, 9, 0),
            CreateCommand(105, 7, EntityOne, 11, 1),
            CreateCommand(106, 9, EntityTwo, 13, 0),
            CreateCommand(107, 11, EntityThree, 15, 1),
        };
        ReplayProcessorConfig config = new(
            ParallelReadProcessors: 8,
            RngDrawsPerTick: 2,
            ResolveProcessors: 2,
            EnableCausalFollowUp: true,
            EventQueueCapacity: 1_024,
            MaxEventsPerTick: 1_024,
            MaxCommandsPerTick: 1_024,
            MaxCausalRounds: 8,
            TimerCount: 2,
            TimerDueTick: 3,
            TimerPeriodTicks: 5);
        return new ReplayInput(
            "1.0.0-test",
            "sha256:content-set",
            Array.AsReadOnly(mods),
            World,
            WorldEpoch: 3,
            WorldSeed: 0x0123_4567_89AB_CDEFUL,
            new ReplayInitialState(Array.AsReadOnly(entities), GlobalCounter: 100),
            Array.AsReadOnly(commands.ToArray()),
            "gsr.local-deterministic.v1",
            config,
            workerCount);
    }

    private static ReplayCommand CreateCommand(
        ulong commandLow,
        long targetTick,
        StableId targetEntity,
        long delta,
        long tag)
    {
        return new ReplayCommand(
            new CommandId(new StableId(0x300, commandLow)),
            ReplayHarnessConstants.CommandSchema,
            ReplayHarnessConstants.CommandSchemaVersion,
            targetTick,
            targetEntity,
            delta,
            tag,
            new IdempotencyKey("idem.external." + commandLow.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new CausalityId(new StableId(0x400, commandLow)),
            null,
            0);
    }

    private static TickReplayHarness CreateHarness(ReplayInput input)
    {
        Result<TickReplayHarness> created = TickReplayHarness.Create(input);
        Assert.True(created.IsSuccess, created.Error.Message + " " + created.Error.Detail);
        return created.Value;
    }

    private static string DescribeFailure(ReplayRunResult result)
    {
        string errors = string.Join(
            "; ",
            result.Diagnostics.Select(error => error.Code + ":" + error.Message));
        return $"Run failed status={result.FinalStatus} failure={result.Failure} diagnostics={errors}";
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-determinism-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FailingSnapshotIoFaultInjector : ISnapshotIoFaultInjector
    {
        private readonly SnapshotIoStage _failStage;

        public FailingSnapshotIoFaultInjector(SnapshotIoStage failStage)
        {
            _failStage = failStage;
        }

        public int RequestCount { get; private set; }

        public int MatchedCount { get; private set; }

        public List<SnapshotIoStage> ObservedStages { get; } = new();

        public GsrError? GetFault(SnapshotIoFaultRequest request)
        {
            RequestCount++;
            ObservedStages.Add(request.Stage);
            if (request.Stage != _failStage)
            {
                return null;
            }

            MatchedCount++;
            return new GsrError(
                ErrorCode.IoFailure,
                "Injected deterministic snapshot IO failure.",
                $"Stage={request.Stage}; Generation={request.SnapshotGeneration}.");
        }
    }
}
