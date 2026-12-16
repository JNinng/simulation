using Gsr.Abstractions.Results;
using Gsr.Host.Headless;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.IntegrationTests.Host;

public sealed class HeadlessHostSnapshotTests
{
    [Fact]
    public void SaveAndRestore_ContinueTicks_MatchesUninterruptedRun()
    {
        string root = CreateTempRoot();
        try
        {
            HeadlessHostOptions options = new()
            {
                WorldName = "snapshot-continue",
                Seed = 31,
                SnapshotDirectory = root,
            };
            using HeadlessHost uninterrupted = CreateHost(options);
            Assert.True(uninterrupted.StartNewWorld().Succeeded);
            HeadlessOperationResult beforeSave = uninterrupted.RunTicks(25);
            Assert.True(beforeSave.Succeeded, beforeSave.Error?.Message);
            HeadlessOperationResult saved = uninterrupted.SaveSnapshot();
            Assert.True(saved.Succeeded, saved.Error?.Message);
            string savedHash = saved.Summary.StateHash;
            HeadlessOperationResult continued = uninterrupted.RunTicks(15);
            Assert.True(continued.Succeeded, continued.Error?.Message);
            Assert.Equal(40, continued.Summary.CompletedTick);
            string uninterruptedHash = continued.Summary.StateHash;

            using HeadlessHost restored = CreateHost(options);
            HeadlessOperationResult restoreResult = restored.RestoreLatest();

            Assert.True(restoreResult.Succeeded, restoreResult.Error?.Message);
            Assert.Equal(HeadlessExitCode.Success, restoreResult.ExitCode);
            Assert.Equal(WorldState.Active, restoreResult.Summary.State);
            Assert.Equal(25, restoreResult.Summary.CompletedTick);
            Assert.Equal(savedHash, restoreResult.Summary.StateHash);
            Assert.Equal(1, restoreResult.Summary.SnapshotRestoreCount);
            Assert.Equal(25, restoreResult.Summary.LastRestoredTick);

            HeadlessOperationResult restoredContinuation = restored.RunTicks(15);

            Assert.True(restoredContinuation.Succeeded, restoredContinuation.Error?.Message);
            Assert.Equal(40, restoredContinuation.Summary.CompletedTick);
            Assert.Equal(uninterruptedHash, restoredContinuation.Summary.StateHash);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RestoreLatest_WithActiveWorld_SwapsWorldIncrementsEpochAndContinuesEquivalently()
    {
        string root = CreateTempRoot();
        string expectedRoot = CreateTempRoot();
        try
        {
            HeadlessHostOptions options = new()
            {
                WorldName = "snapshot-swap",
                Seed = 37,
                SnapshotDirectory = root,
            };
            using HeadlessHost host = CreateHost(options);
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(10).Succeeded);
            HeadlessOperationResult saved = host.SaveSnapshot();
            Assert.True(saved.Succeeded, saved.Error?.Message);
            string savedHash = saved.Summary.StateHash;
            Assert.True(host.RunTicks(10).Succeeded);

            HeadlessOperationResult restoreResult = host.RestoreLatest();

            Assert.True(restoreResult.Succeeded, restoreResult.Error?.Message);
            HeadlessHostSummary restoredSummary = restoreResult.Summary;
            Assert.Equal(WorldState.Active, restoredSummary.State);
            Assert.Equal(10, restoredSummary.CompletedTick);
            Assert.Equal(2UL, restoredSummary.WorldEpoch);
            Assert.Equal(savedHash, restoredSummary.StateHash);
            Assert.Equal(1, restoredSummary.SnapshotRestoreCount);
            Assert.Equal(10, restoredSummary.LastRestoredTick);

            HeadlessOperationResult restoredContinuation = host.RunTicks(5);
            Assert.True(restoredContinuation.Succeeded, restoredContinuation.Error?.Message);

            using HeadlessHost expected = CreateHost(new HeadlessHostOptions
            {
                WorldName = "snapshot-swap",
                Seed = 37,
                SnapshotDirectory = expectedRoot,
            });
            Assert.True(expected.StartNewWorld().Succeeded);
            HeadlessOperationResult expectedRun = expected.RunTicks(15);
            Assert.True(expectedRun.Succeeded, expectedRun.Error?.Message);

            Assert.Equal(15, restoredContinuation.Summary.CompletedTick);
            Assert.Equal(expectedRun.Summary.StateHash, restoredContinuation.Summary.StateHash);
        }
        finally
        {
            DeleteTempRoot(root);
            DeleteTempRoot(expectedRoot);
        }
    }

    [Fact]
    public void RestoreLatest_CorruptSnapshot_KeepsActiveWorldUsable()
    {
        string root = CreateTempRoot();
        try
        {
            HeadlessHostOptions options = new()
            {
                WorldName = "snapshot-corrupt",
                Seed = 41,
                SnapshotDirectory = root,
            };
            using HeadlessHost host = CreateHost(options);
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(10).Succeeded);
            HeadlessOperationResult saved = host.SaveSnapshot();
            Assert.True(saved.Succeeded, saved.Error?.Message);
            string snapshotFile = Assert.Single(
                Directory.GetFiles(root, "snapshot.*.json", SearchOption.AllDirectories));
            File.WriteAllText(snapshotFile, "not-a-valid-snapshot");

            HeadlessOperationResult restoreResult = host.RestoreLatest();

            Assert.False(restoreResult.Succeeded);
            Assert.Equal(HeadlessExitCode.RestoreError, restoreResult.ExitCode);
            Assert.Equal(ErrorCode.CorruptData, restoreResult.Error!.Value.Code);
            Assert.Equal(10, restoreResult.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, restoreResult.Summary.State);
            Assert.True(restoreResult.Summary.DiagnosticErrorCount >= 1);

            HeadlessOperationResult continued = host.RunTicks(5);
            Assert.True(continued.Succeeded, continued.Error?.Message);
            Assert.Equal(15, continued.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, continued.Summary.State);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RestoreLatest_ContentSetMismatch_KeepsActiveWorldUsable()
    {
        string root = CreateTempRoot();
        try
        {
            HeadlessHostOptions saveOptions = new()
            {
                WorldName = "snapshot-mismatch",
                Seed = 43,
                ContentSetHash = "sha256:content-set-a",
                SnapshotDirectory = root,
            };
            using HeadlessHost writer = CreateHost(saveOptions);
            Assert.True(writer.StartNewWorld().Succeeded);
            Assert.True(writer.RunTicks(10).Succeeded);
            Assert.True(writer.SaveSnapshot().Succeeded);

            HeadlessHostOptions loadOptions = saveOptions with { ContentSetHash = "sha256:content-set-b" };
            using HeadlessHost host = CreateHost(loadOptions);
            Assert.True(host.StartNewWorld().Succeeded);
            Assert.True(host.RunTicks(3).Succeeded);

            HeadlessOperationResult restoreResult = host.RestoreLatest();

            Assert.False(restoreResult.Succeeded);
            Assert.Equal(HeadlessExitCode.RestoreError, restoreResult.ExitCode);
            Assert.Equal(ErrorCode.SchemaMismatch, restoreResult.Error!.Value.Code);
            Assert.Equal(3, restoreResult.Summary.CompletedTick);
            Assert.Equal(WorldState.Active, restoreResult.Summary.State);

            HeadlessOperationResult continued = host.RunTicks(2);
            Assert.True(continued.Succeeded, continued.Error?.Message);
            Assert.Equal(5, continued.Summary.CompletedTick);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void RestoreLatest_WhenNoSnapshotExists_ReturnsRestoreErrorAndAllowsStart()
    {
        string root = CreateTempRoot();
        try
        {
            using HeadlessHost host = CreateHost(new HeadlessHostOptions
            {
                WorldName = "snapshot-missing",
                Seed = 47,
                SnapshotDirectory = root,
            });

            HeadlessOperationResult restoreResult = host.RestoreLatest();

            Assert.False(restoreResult.Succeeded);
            Assert.Equal(HeadlessExitCode.RestoreError, restoreResult.ExitCode);
            Assert.Equal(ErrorCode.NotFound, restoreResult.Error!.Value.Code);
            Assert.Equal(WorldState.Created, restoreResult.Summary.State);
            Assert.Equal(0, restoreResult.Summary.CompletedTick);

            HeadlessOperationResult startResult = host.StartNewWorld();
            Assert.True(startResult.Succeeded, startResult.Error?.Message);
            Assert.Equal(WorldState.Active, startResult.Summary.State);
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
        return Path.Combine(Path.GetTempPath(), "gsr-host-snapshot-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
