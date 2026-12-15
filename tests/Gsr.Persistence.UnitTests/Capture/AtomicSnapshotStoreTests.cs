using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;

namespace Gsr.Persistence.UnitTests.Capture;

public sealed class AtomicSnapshotStoreTests
{
    [Fact]
    public void WriteAtomically_ValidManifest_ReadLatestReturnsEquivalentManifest()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotChunk first = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.a",
            "gsr.schema.a",
            2,
            [1, 2, 3]);
        SnapshotChunk second = CaptureTestSupport.Chunk(
            "gsr.beta",
            "chunk.b",
            "gsr.schema.b",
            3,
            [4, 5, 6, 7],
            required: false);
        SnapshotManifest manifest = CaptureTestSupport.Manifest(chunks: [first, second]);

        Result<Unit> write = store.WriteAtomically(manifest);
        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.True(write.IsSuccess);
        Assert.True(read.IsSuccess);
        Assert.Equal(manifest.AggregateChecksum, read.Value.AggregateChecksum);
        Assert.Equal(manifest.Header, read.Value.Header);
        Assert.Equal(2, read.Value.Chunks.Count);
        Assert.Equal(new SnapshotChunkId("chunk.a"), read.Value.Chunks[0].ChunkId);
        Assert.Equal(new SchemaId("gsr.schema.a"), read.Value.Chunks[0].Schema);
        Assert.Equal(2, read.Value.Chunks[0].SchemaVersion);
        Assert.Equal("gsr.alpha", read.Value.Chunks[0].OwnerModuleId);
        Assert.True(read.Value.Chunks[0].Required);
        Assert.Equal(new byte[] { 1, 2, 3 }, read.Value.Chunks[0].Payload.ToArray());
        Assert.Equal(first.Checksum, read.Value.Chunks[0].Checksum);
        Assert.Equal(new SnapshotChunkId("chunk.b"), read.Value.Chunks[1].ChunkId);
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, read.Value.Chunks[1].Payload.ToArray());
        Assert.False(read.Value.Chunks[1].Required);
        Assert.Empty(CaptureTestSupport.TemporaryFiles(temp.Path));
    }

    [Fact]
    public void WriteAtomically_LargePayloadOverOneMegabyte_ReadLatestReturnsExactPayload()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        byte[] payload = CaptureTestSupport.LargePayload(1_100_000);
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.large",
            "gsr.schema.large",
            1,
            payload);
        SnapshotManifest manifest = CaptureTestSupport.Manifest(chunks: [chunk]);

        Result<Unit> write = store.WriteAtomically(manifest);
        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.True(write.IsSuccess);
        Assert.True(read.IsSuccess);
        Assert.Equal(payload.Length, read.Value.Chunks[0].Payload.Length);
        Assert.Equal(payload, read.Value.Chunks[0].Payload.ToArray());
        Assert.Equal(chunk.Checksum, read.Value.Chunks[0].Checksum);
        Assert.Equal(manifest.AggregateChecksum, read.Value.AggregateChecksum);
    }

    [Fact]
    public void WriteAtomically_InvalidFormatVersion_ReturnsValidationFailedAndWritesNothing()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotHeader header = CaptureTestSupport.Header(formatVersion: 2);
        SnapshotChunk chunk = CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1]);
        SnapshotManifest manifest = new(
            header,
            Array.AsReadOnly(new[] { chunk }),
            SnapshotChecksum.ComputeAggregateChecksum(header, new[] { chunk }));

        Result<Unit> write = store.WriteAtomically(manifest);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, write.Error.Code);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void WriteAtomically_EmptyWorldId_ReturnsValidationFailedAndWritesNothing()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest(world: new WorldId(0, 0));

        Result<Unit> write = store.WriteAtomically(manifest);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, write.Error.Code);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void WriteAtomically_NullManifest_ReturnsInvalidArgument()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);

        Result<Unit> write = store.WriteAtomically(null!);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, write.Error.Code);
    }

    [Fact]
    public void WriteAtomically_NullChunkList_ReturnsValidationFailed()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotHeader header = CaptureTestSupport.Header();
        SnapshotManifest manifest = new(header, null!, "sha256:" + new string('0', 64));

        Result<Unit> write = store.WriteAtomically(manifest);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, write.Error.Code);
    }

    [Fact]
    public void WriteAtomically_ChunkChecksumMismatch_ReturnsCorruptDataAndWritesNothing()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotChunk valid = CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1, 2]);
        SnapshotManifest manifest = CaptureTestSupport.Manifest(chunks: [valid]);
        SnapshotManifest corrupted = CaptureTestSupport.MutateChunk(
            manifest,
            0,
            valid with { Checksum = "sha256:" + new string('0', 64) });

        Result<Unit> write = store.WriteAtomically(corrupted);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, write.Error.Code);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void WriteAtomically_AggregateChecksumMismatch_ReturnsCorruptDataAndWritesNothing()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest();
        SnapshotManifest corrupted = CaptureTestSupport.MutateAggregate(manifest, new string('a', 64));

        Result<Unit> write = store.WriteAtomically(corrupted);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, write.Error.Code);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void WriteAtomically_DuplicateChunkIdentity_ReturnsDuplicateIdentityAndWritesNothing()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotChunk first = CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1]);
        SnapshotChunk second = CaptureTestSupport.Chunk("gsr.alpha", "chunk.b", "gsr.schema.a", 1, [2]);
        SnapshotManifest manifest = CaptureTestSupport.Manifest(chunks: [first, second]);

        Result<Unit> write = store.WriteAtomically(manifest);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, write.Error.Code);
        Assert.False(Directory.Exists(temp.Path));
    }

    [Fact]
    public void WriteAtomically_TwoSnapshots_ReplacesLatestAndRetainsPreviousValidSnapshot()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest first = CaptureTestSupport.SingleChunkManifest(
            tick: 10,
            generation: 1,
            payload: [1, 2, 3]);
        SnapshotManifest second = CaptureTestSupport.SingleChunkManifest(
            tick: 20,
            generation: 2,
            payload: [4, 5, 6]);

        Result<Unit> firstWrite = store.WriteAtomically(first);
        Result<Unit> secondWrite = store.WriteAtomically(second);
        Result<SnapshotManifest> latest = store.ReadLatest(CaptureTestSupport.World);

        Assert.True(firstWrite.IsSuccess);
        Assert.True(secondWrite.IsSuccess);
        Assert.True(latest.IsSuccess);
        Assert.Equal(20, latest.Value.Header.CompletedTick);
        Assert.Equal(2, latest.Value.Header.SnapshotGeneration);

        string[] snapshotFiles = CaptureTestSupport.SnapshotFiles(temp.Path);
        Assert.Equal(2, snapshotFiles.Length);
        string[] serialized = snapshotFiles
            .Select(path => CaptureTestSupport.AsUtf8(File.ReadAllBytes(path)))
            .ToArray();
        Assert.Contains(serialized, json => json.Contains("\"completedTick\":10", StringComparison.Ordinal));
        Assert.Contains(serialized, json => json.Contains("\"completedTick\":20", StringComparison.Ordinal));
        Assert.All(snapshotFiles, path =>
        {
            Result<SnapshotManifest> parsed = SnapshotEnvelopeSerializer.DeserializeManifest(
                new ReadOnlyMemory<byte>(File.ReadAllBytes(path)));
            Assert.True(parsed.IsSuccess);
        });
        string pointerPath = CaptureTestSupport.FindPointerFile(temp.Path);
        string pointerFileName = CaptureTestSupport.DecodePointerFileName(pointerPath);
        Assert.EndsWith(".json", pointerFileName, StringComparison.Ordinal);
        Assert.Equal(
            20,
            SnapshotEnvelopeSerializer.DeserializeManifest(
                new ReadOnlyMemory<byte>(File.ReadAllBytes(
                    Path.Combine(Path.GetDirectoryName(pointerPath)!, pointerFileName)))).Value.Header.CompletedTick);
        Assert.Empty(CaptureTestSupport.TemporaryFiles(temp.Path));
    }

    [Fact]
    public void WriteAtomically_InvalidManifestAfterValidWrite_PreviousSnapshotRemainsReadable()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest valid = CaptureTestSupport.SingleChunkManifest(tick: 5, generation: 1);
        store.WriteAtomically(valid);

        Result<Unit> invalidWrite = store.WriteAtomically(
            CaptureTestSupport.MutateAggregate(valid, new string('0', 64)));
        Result<SnapshotManifest> latest = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(invalidWrite.IsSuccess);
        Assert.True(latest.IsSuccess);
        Assert.Equal(valid.AggregateChecksum, latest.Value.AggregateChecksum);
        Assert.Single(CaptureTestSupport.SnapshotFiles(temp.Path));
    }

    [Theory]
    [InlineData(SnapshotIoStage.WriteTemporaryFile)]
    [InlineData(SnapshotIoStage.FlushTemporaryFile)]
    [InlineData(SnapshotIoStage.VerifyTemporaryFile)]
    [InlineData(SnapshotIoStage.ReplaceLatestPointer)]
    public void WriteAtomically_FaultInjectedAtStage_ReturnsFailureCleansTempsAndPreservesPrevious(
        SnapshotIoStage stage)
    {
        using TempStoreDirectory temp = new();
        SnapshotManifest first = CaptureTestSupport.SingleChunkManifest(tick: 10, generation: 1, payload: [1, 2, 3]);
        AtomicSnapshotStore baselineStore = new(temp.Path);
        Assert.True(baselineStore.WriteAtomically(first).IsSuccess);
        byte[] firstFileBefore = File.ReadAllBytes(CaptureTestSupport.SnapshotFiles(temp.Path)[0]);
        StageFaultInjector injector = new(stage, new GsrError(ErrorCode.IoFailure, "injected " + stage));
        AtomicSnapshotStore store = new(temp.Path, injector);
        SnapshotManifest second = CaptureTestSupport.SingleChunkManifest(tick: 20, generation: 2, payload: [4, 5, 6]);

        Result<Unit> write = store.WriteAtomically(second);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, write.Error.Code);
        Assert.Contains("injected", write.Error.Message, StringComparison.Ordinal);
        Assert.Contains(injector.Requests, request => request.Stage == stage);
        Result<SnapshotManifest> latest = baselineStore.ReadLatest(CaptureTestSupport.World);
        Assert.True(latest.IsSuccess);
        Assert.Equal(10, latest.Value.Header.CompletedTick);
        Assert.Equal(first.AggregateChecksum, latest.Value.AggregateChecksum);
        string[] snapshotFiles = CaptureTestSupport.SnapshotFiles(temp.Path);
        Assert.Single(snapshotFiles);
        Assert.Equal(firstFileBefore, File.ReadAllBytes(snapshotFiles[0]));
        Assert.Empty(CaptureTestSupport.TemporaryFiles(temp.Path));
    }

    [Fact]
    public void WriteAtomically_FaultWithoutErrorCode_NormalizesToIoFailure()
    {
        using TempStoreDirectory temp = new();
        StageFaultInjector injector = new(
            SnapshotIoStage.WriteTemporaryFile,
            new GsrError(ErrorCode.None, string.Empty));
        AtomicSnapshotStore store = new(temp.Path, injector);
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest();

        Result<Unit> write = store.WriteAtomically(manifest);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, write.Error.Code);
    }

    [Fact]
    public void WriteAtomically_FaultOnFirstSnapshot_StoreStillReportsNotFound()
    {
        using TempStoreDirectory temp = new();
        StageFaultInjector injector = new(
            SnapshotIoStage.FlushTemporaryFile,
            new GsrError(ErrorCode.IoFailure, "flush failed"));
        AtomicSnapshotStore store = new(temp.Path, injector);
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest();

        Result<Unit> write = store.WriteAtomically(manifest);
        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(write.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, write.Error.Code);
        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, read.Error.Code);
        Assert.Empty(CaptureTestSupport.SnapshotFiles(temp.Path));
        Assert.Empty(CaptureTestSupport.TemporaryFiles(temp.Path));
    }

    [Fact]
    public void ReadLatest_EmptyWorldId_ReturnsInvalidArgument()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);

        Result<SnapshotManifest> read = store.ReadLatest(default);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, read.Error.Code);
    }

    [Fact]
    public void ReadLatest_NoSnapshots_ReturnsNotFound()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, read.Error.Code);
    }

    [Fact]
    public void ReadLatest_MissingPointerAfterWrite_ReturnsNotFoundAndKeepsSnapshotFile()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        Result<Unit> write = store.WriteAtomically(CaptureTestSupport.SingleChunkManifest());
        Assert.True(write.IsSuccess);
        string snapshotFile = CaptureTestSupport.SnapshotFiles(temp.Path)[0];
        string pointerPath = CaptureTestSupport.FindPointerFile(temp.Path);
        File.Delete(pointerPath);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, read.Error.Code);
        Assert.True(File.Exists(snapshotFile));
    }

    [Fact]
    public void ReadLatest_CorruptPointerContent_ReturnsCorruptDataAndKeepsFiles()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        Result<Unit> write = store.WriteAtomically(CaptureTestSupport.SingleChunkManifest());
        Assert.True(write.IsSuccess);
        string pointerPath = CaptureTestSupport.FindPointerFile(temp.Path);
        File.WriteAllText(pointerPath, "../escape.json");
        string snapshotFile = CaptureTestSupport.SnapshotFiles(temp.Path)[0];
        byte[] snapshotBytes = File.ReadAllBytes(snapshotFile);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, read.Error.Code);
        Assert.Equal(snapshotBytes, File.ReadAllBytes(snapshotFile));
    }

    [Fact]
    public void ReadLatest_CorruptSnapshotJson_ReturnsCorruptDataAndDoesNotModifyFile()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        Assert.True(store.WriteAtomically(CaptureTestSupport.SingleChunkManifest()).IsSuccess);
        string snapshotFile = CaptureTestSupport.SnapshotFiles(temp.Path)[0];
        byte[] corrupt = CaptureTestSupport.Utf8("{ not valid json");
        File.WriteAllBytes(snapshotFile, corrupt);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, read.Error.Code);
        Assert.Equal(corrupt, File.ReadAllBytes(snapshotFile));
    }

    [Fact]
    public void ReadLatest_TruncatedSnapshotJson_ReturnsCorruptData()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        Assert.True(store.WriteAtomically(CaptureTestSupport.SingleChunkManifest()).IsSuccess);
        string snapshotFile = CaptureTestSupport.SnapshotFiles(temp.Path)[0];
        byte[] full = File.ReadAllBytes(snapshotFile);
        byte[] truncated = full.AsSpan(0, full.Length / 2).ToArray();
        File.WriteAllBytes(snapshotFile, truncated);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, read.Error.Code);
        Assert.Equal(truncated, File.ReadAllBytes(snapshotFile));
    }

    [Fact]
    public void ReadLatest_ChunkChecksumMismatch_ReturnsCorruptData()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest(payload: [1, 2, 3, 4]);
        Assert.True(store.WriteAtomically(manifest).IsSuccess);
        string snapshotFile = CaptureTestSupport.SnapshotFiles(temp.Path)[0];
        string json = CaptureTestSupport.AsUtf8(File.ReadAllBytes(snapshotFile));
        const string originalBase64 = "AQIDBA==";
        const string modifiedBase64 = "AgIDBA==";
        Assert.Contains(originalBase64, json, StringComparison.Ordinal);
        byte[] corrupt = CaptureTestSupport.Utf8(json.Replace(originalBase64, modifiedBase64, StringComparison.Ordinal));
        File.WriteAllBytes(snapshotFile, corrupt);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, read.Error.Code);
        Assert.Equal(corrupt, File.ReadAllBytes(snapshotFile));
    }

    [Fact]
    public void ReadLatest_PayloadLengthMismatch_ReturnsCorruptData()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest(payload: [1, 2, 3, 4]);
        Assert.True(store.WriteAtomically(manifest).IsSuccess);
        string snapshotFile = CaptureTestSupport.SnapshotFiles(temp.Path)[0];
        string json = CaptureTestSupport.AsUtf8(File.ReadAllBytes(snapshotFile));
        Assert.Contains("\"payloadLength\":4", json, StringComparison.Ordinal);
        byte[] corrupt = CaptureTestSupport.Utf8(
            json.Replace("\"payloadLength\":4", "\"payloadLength\":5", StringComparison.Ordinal));
        File.WriteAllBytes(snapshotFile, corrupt);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, read.Error.Code);
    }

    [Fact]
    public void ReadLatest_CorruptLatestSnapshot_ReturnsCorruptDataAndRetainsPreviousSnapshotFile()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest first = CaptureTestSupport.SingleChunkManifest(tick: 10, generation: 1, payload: [1, 2, 3]);
        SnapshotManifest second = CaptureTestSupport.SingleChunkManifest(tick: 20, generation: 2, payload: [4, 5, 6]);
        Assert.True(store.WriteAtomically(first).IsSuccess);
        Assert.True(store.WriteAtomically(second).IsSuccess);
        string pointerPath = CaptureTestSupport.FindPointerFile(temp.Path);
        string latestFile = Path.Combine(
            Path.GetDirectoryName(pointerPath)!,
            CaptureTestSupport.DecodePointerFileName(pointerPath));
        string[] files = CaptureTestSupport.SnapshotFiles(temp.Path);
        string previousFile = Assert.Single(files, path => !string.Equals(path, latestFile, StringComparison.Ordinal));
        byte[] previousBytes = File.ReadAllBytes(previousFile);
        byte[] corrupt = CaptureTestSupport.Utf8("corrupt");
        File.WriteAllBytes(latestFile, corrupt);

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);
        Result<SnapshotManifest> previousParsed = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(previousBytes));

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, read.Error.Code);
        Assert.Equal(corrupt, File.ReadAllBytes(latestFile));
        Assert.Equal(previousBytes, File.ReadAllBytes(previousFile));
        Assert.True(previousParsed.IsSuccess);
        Assert.Equal(10, previousParsed.Value.Header.CompletedTick);
    }

    [Fact]
    public void ReadLatest_HeaderWorldIdMismatch_ReturnsWrongWorld()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest worldManifest = CaptureTestSupport.SingleChunkManifest(
            world: CaptureTestSupport.World,
            tick: 1,
            generation: 1);
        SnapshotManifest otherManifest = CaptureTestSupport.SingleChunkManifest(
            world: CaptureTestSupport.OtherWorld,
            tick: 2,
            generation: 1);
        Assert.True(store.WriteAtomically(worldManifest).IsSuccess);
        Assert.True(store.WriteAtomically(otherManifest).IsSuccess);
        string worldFile = FindLatestSnapshotFile(temp.Path, CaptureTestSupport.World);
        string otherFile = FindLatestSnapshotFile(temp.Path, CaptureTestSupport.OtherWorld);
        File.WriteAllBytes(worldFile, File.ReadAllBytes(otherFile));

        Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, read.Error.Code);
    }

    [Fact]
    public void WriteAtomically_TwoWorldsSameRoot_ReadLatestIsolatedAndDirectoryNameIsSafe()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest worldManifest = CaptureTestSupport.SingleChunkManifest(
            world: CaptureTestSupport.World,
            tick: 11,
            generation: 1);
        SnapshotManifest otherManifest = CaptureTestSupport.SingleChunkManifest(
            world: CaptureTestSupport.OtherWorld,
            tick: 22,
            generation: 1);

        Result<Unit> worldWrite = store.WriteAtomically(worldManifest);
        Result<Unit> otherWrite = store.WriteAtomically(otherManifest);
        Result<SnapshotManifest> worldRead = store.ReadLatest(CaptureTestSupport.World);
        Result<SnapshotManifest> otherRead = store.ReadLatest(CaptureTestSupport.OtherWorld);

        Assert.True(worldWrite.IsSuccess);
        Assert.True(otherWrite.IsSuccess);
        Assert.True(worldRead.IsSuccess);
        Assert.True(otherRead.IsSuccess);
        Assert.Equal(11, worldRead.Value.Header.CompletedTick);
        Assert.Equal(22, otherRead.Value.Header.CompletedTick);
        string[] directories = Directory.GetDirectories(temp.Path);
        Assert.Equal(2, directories.Length);
        Assert.Equal(
            new[] { "world-0000000000001111-0000000000002222", "world-0000000000003333-0000000000004444" },
            directories.Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        string fullRoot = Path.GetFullPath(temp.Path);
        Assert.All(
            CaptureTestSupport.SnapshotFiles(temp.Path),
            file => Assert.StartsWith(fullRoot, Path.GetFullPath(file), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WriteAtomically_ConcurrentWritesAndReads_AllObserveCompleteValidSnapshots()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore store = new(temp.Path);
        SnapshotManifest initial = CaptureTestSupport.SingleChunkManifest(tick: 0, generation: 0, payload: [0]);
        Assert.True(store.WriteAtomically(initial).IsSuccess);
        const int writerCount = 4;
        const int readerCount = 4;
        SnapshotManifest[] manifests = Enumerable.Range(1, writerCount)
            .Select(index => CaptureTestSupport.SingleChunkManifest(
                tick: index,
                generation: index,
                payload: [(byte)index]))
            .ToArray();

        Task<Result<Unit>>[] writers = manifests
            .Select(manifest => Task.Run(() => store.WriteAtomically(manifest)))
            .ToArray();
        Task<Result<SnapshotManifest>>[] readers = Enumerable.Range(0, readerCount * 10)
            .Select(_ => Task.Run(() => store.ReadLatest(CaptureTestSupport.World)))
            .ToArray();
        Result<Unit>[] writerResults = await Task.WhenAll(writers);
        Result<SnapshotManifest>[] readerResults = await Task.WhenAll(readers);

        Assert.All(writerResults, result => Assert.True(result.IsSuccess));
        Assert.All(readerResults, result =>
        {
            Assert.True(result.IsSuccess);
            SnapshotManifest manifest = result.Value;
            Assert.Equal(
                SnapshotChecksum.ComputeAggregateChecksum(manifest.Header, manifest.Chunks),
                manifest.AggregateChecksum);
        });
        Result<SnapshotManifest> finalRead = store.ReadLatest(CaptureTestSupport.World);
        Assert.True(finalRead.IsSuccess);
        Assert.InRange(finalRead.Value.Header.CompletedTick, 0, writerCount);
        Assert.Equal(writerCount + 1, CaptureTestSupport.SnapshotFiles(temp.Path).Length);
        Assert.Empty(CaptureTestSupport.TemporaryFiles(temp.Path));
    }

    [Fact]
    public async Task WriteAtomically_ConcurrentStoreInstancesSameRoot_SerializeSafely()
    {
        using TempStoreDirectory temp = new();
        AtomicSnapshotStore firstStore = new(temp.Path);
        AtomicSnapshotStore secondStore = new(temp.Path);
        Assert.True(firstStore.WriteAtomically(
            CaptureTestSupport.SingleChunkManifest(tick: 0, generation: 0)).IsSuccess);
        SnapshotManifest firstManifest = CaptureTestSupport.SingleChunkManifest(tick: 1, generation: 1);
        SnapshotManifest secondManifest = CaptureTestSupport.SingleChunkManifest(tick: 2, generation: 2);

        Task<Result<Unit>> firstWrite = Task.Run(() => firstStore.WriteAtomically(firstManifest));
        Task<Result<Unit>> secondWrite = Task.Run(() => secondStore.WriteAtomically(secondManifest));
        Result<Unit>[] results = await Task.WhenAll(firstWrite, secondWrite);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(3, CaptureTestSupport.SnapshotFiles(temp.Path).Length);
        Assert.True(firstStore.ReadLatest(CaptureTestSupport.World).IsSuccess);
        Assert.True(secondStore.ReadLatest(CaptureTestSupport.World).IsSuccess);
        Assert.Empty(CaptureTestSupport.TemporaryFiles(temp.Path));
    }

    [Fact]
    public void AtomicSnapshotStore_ConstructorEmptyRoot_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new AtomicSnapshotStore("   "));
    }

    [Fact]
    public void AtomicSnapshotStore_RootPathIsFile_WriteReturnsIoFailure()
    {
        string root = Path.Combine(Path.GetTempPath(), "gsr-persist-root-file-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(root, "not a directory");
            AtomicSnapshotStore store = new(root);
            SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest();

            Result<Unit> write = store.WriteAtomically(manifest);

            Assert.False(write.IsSuccess);
            Assert.Equal(ErrorCode.IoFailure, write.Error.Code);
            Assert.True(File.Exists(root));
        }
        finally
        {
            if (File.Exists(root))
            {
                File.Delete(root);
            }
        }
    }

    private static string FindLatestSnapshotFile(string root, WorldId world)
    {
        foreach (string directory in Directory.GetDirectories(root))
        {
            string pointerPath = Path.Combine(directory, "latest.pointer");
            if (!File.Exists(pointerPath))
            {
                continue;
            }

            string fileName = CaptureTestSupport.DecodePointerFileName(pointerPath);
            string snapshotPath = Path.Combine(directory, fileName);
            Result<SnapshotManifest> parsed = SnapshotEnvelopeSerializer.DeserializeManifest(
                new ReadOnlyMemory<byte>(File.ReadAllBytes(snapshotPath)));
            if (parsed.IsSuccess && parsed.Value.Header.WorldId == world)
            {
                return snapshotPath;
            }
        }

        throw new Xunit.Sdk.XunitException("No latest snapshot file found for world " + world);
    }

    private sealed class StageFaultInjector : ISnapshotIoFaultInjector
    {
        private readonly SnapshotIoStage _stage;
        private readonly GsrError _error;

        public StageFaultInjector(SnapshotIoStage stage, GsrError error)
        {
            _stage = stage;
            _error = error;
        }

        public List<SnapshotIoFaultRequest> Requests { get; } = new();

        public GsrError? GetFault(SnapshotIoFaultRequest request)
        {
            Requests.Add(request);
            return request.Stage == _stage ? _error : null;
        }
    }

    private sealed class TempStoreDirectory : IDisposable
    {
        public TempStoreDirectory()
        {
            Path = CaptureTestSupport.TempRoot();
        }

        public string Path { get; }

        public void Dispose()
        {
            CaptureTestSupport.DeleteDirectory(Path);
        }
    }
}
