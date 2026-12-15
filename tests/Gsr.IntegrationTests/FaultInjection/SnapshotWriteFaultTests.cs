using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;

namespace Gsr.IntegrationTests.FaultInjection;

public sealed class SnapshotWriteFaultTests
{
    private static readonly WorldId World = new(0x1234, 0x5678);
    private static readonly SchemaId TestSchema = new("gsr.test.snapshot-fault");

    [Theory]
    [InlineData(SnapshotIoStage.WriteTemporaryFile)]
    [InlineData(SnapshotIoStage.FlushTemporaryFile)]
    [InlineData(SnapshotIoStage.VerifyTemporaryFile)]
    [InlineData(SnapshotIoStage.ReplaceLatestPointer)]
    public void AtomicSnapshotStore_WriteFailureAtStage_RetainsPreviousSnapshotAndLeavesNoTemporaryFiles(
        SnapshotIoStage failingStage)
    {
        string root = CreateTempRoot();
        try
        {
            AtomicSnapshotStore cleanStore = new(root);
            SnapshotManifest first = CreateManifest(tick: 1, payload: new byte[] { 1, 2, 3 });
            SnapshotManifest second = CreateManifest(tick: 2, payload: new byte[] { 4, 5, 6 });
            Result<Unit> firstWrite = cleanStore.WriteAtomically(first);
            Assert.True(firstWrite.IsSuccess, firstWrite.Error.Message);
            byte[] pointerBefore = File.ReadAllBytes(FindPointer(root));

            StageFaultInjector injector = new(failingStage);
            AtomicSnapshotStore faultyStore = new(root, injector);
            Result<Unit> failedWrite = faultyStore.WriteAtomically(second);

            Assert.False(failedWrite.IsSuccess);
            Assert.Equal(ErrorCode.IoFailure, failedWrite.Error.Code);
            Assert.Equal(1, injector.MatchedCount);
            Result<SnapshotManifest> latest = cleanStore.ReadLatest(World);
            Assert.True(latest.IsSuccess, latest.Error.Message);
            Assert.Equal(1, latest.Value.Header.CompletedTick);
            Assert.Equal(first.AggregateChecksum, latest.Value.AggregateChecksum);
            Assert.Equal(first.Chunks[0].Payload.ToArray(), latest.Value.Chunks[0].Payload.ToArray());
            string[] snapshotFiles = Directory.GetFiles(root, "snapshot.*.json", SearchOption.AllDirectories);
            Assert.Single(snapshotFiles);
            Assert.Empty(Directory.GetFiles(root, "*.tmp-*", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
            Assert.Equal(pointerBefore, File.ReadAllBytes(FindPointer(root)));
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [Fact]
    public void SnapshotCaptureCoordinator_CaptureAndWriteWithFault_ReturnsFailureAndKeepsPreviousSnapshot()
    {
        string root = CreateTempRoot();
        try
        {
            AtomicSnapshotStore cleanStore = new(root);
            SnapshotManifest first = CreateManifest(tick: 1, payload: new byte[] { 9 });
            Assert.True(cleanStore.WriteAtomically(first).IsSuccess);
            StageFaultInjector injector = new(SnapshotIoStage.WriteTemporaryFile);
            AtomicSnapshotStore faultyStore = new(root, injector);
            SnapshotCaptureCoordinator coordinator = new(faultyStore);
            CaptureOnlyParticipant participant = new(CreateChunk("chunk.new", TestSchema, new byte[] { 7, 7 }, "gsr.owner"));
            SnapshotContext context = new(World, 2, 2, "1.0.0", "sha256:content");

            Result<SnapshotManifest> result = coordinator.CaptureAndWrite(
                new ISnapshotParticipant[] { participant },
                context,
                "gsr.local-deterministic.v1",
                new[] { TestSchema });

            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
            Assert.Equal(1, injector.MatchedCount);
            Result<SnapshotManifest> latest = cleanStore.ReadLatest(World);
            Assert.True(latest.IsSuccess, latest.Error.Message);
            Assert.Equal(1, latest.Value.Header.CompletedTick);
            Assert.Equal(first.AggregateChecksum, latest.Value.AggregateChecksum);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    private static SnapshotManifest CreateManifest(long tick, byte[] payload)
    {
        SnapshotHeader header = new(
            SnapshotFormat.CurrentFormatVersion,
            World,
            tick,
            tick,
            "1.0.0",
            "sha256:content",
            "gsr.local-deterministic.v1");
        SnapshotChunk chunk = CreateChunk("chunk.first", TestSchema, payload, "gsr.owner");
        SnapshotChunk[] chunks = new[] { chunk };
        string aggregate = SnapshotChecksum.ComputeAggregateChecksum(header, chunks);
        return new SnapshotManifest(header, Array.AsReadOnly(chunks), aggregate);
    }

    private static SnapshotChunk CreateChunk(
        string chunkId,
        SchemaId schema,
        byte[] payload,
        string ownerModuleId)
    {
        return new SnapshotChunk(
            new SnapshotChunkId(chunkId),
            schema,
            1,
            ownerModuleId,
            true,
            new ReadOnlyMemory<byte>(payload),
            SnapshotChecksum.ComputeChunkChecksum(payload));
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-snapshot-fault-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string FindPointer(string root)
    {
        return Assert.Single(Directory.GetFiles(root, "latest.pointer", SearchOption.AllDirectories));
    }

    private sealed class StageFaultInjector : ISnapshotIoFaultInjector
    {
        private readonly SnapshotIoStage _stage;

        public StageFaultInjector(SnapshotIoStage stage)
        {
            _stage = stage;
        }

        public int MatchedCount { get; private set; }

        public GsrError? GetFault(SnapshotIoFaultRequest request)
        {
            if (request.Stage != _stage)
            {
                return null;
            }

            MatchedCount++;
            return new GsrError(
                ErrorCode.IoFailure,
                "Injected snapshot write failure.",
                $"Stage={request.Stage}; Generation={request.SnapshotGeneration}.");
        }
    }

    private sealed class CaptureOnlyParticipant : ISnapshotParticipant
    {
        private readonly SnapshotChunk _chunk;

        public CaptureOnlyParticipant(SnapshotChunk chunk)
        {
            _chunk = chunk;
        }

        public string ParticipantId => "gsr.owner";

        public int CaptureOrder => 0;

        public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
        {
            _ = context;
            return Array.AsReadOnly(new[] { _chunk });
        }

        public Result<Unit> RestorePrimary(
            in SnapshotContext context,
            IReadOnlyList<SnapshotChunk> chunks,
            IRestoreIdentityDirectory identities)
        {
            _ = context;
            _ = chunks;
            _ = identities;
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Capture-only participant cannot restore."));
        }

        public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
        {
            _ = context;
            _ = identities;
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Capture-only participant cannot restore."));
        }

        public Result<Unit> ValidateRestored(in SnapshotContext context)
        {
            _ = context;
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Capture-only participant cannot restore."));
        }
    }
}
