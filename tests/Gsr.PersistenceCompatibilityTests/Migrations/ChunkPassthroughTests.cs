using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

public sealed class ChunkPassthroughTests
{
    [Fact]
    public void FromChunk_ValidOptionalChunk_ReturnsOpaqueRecordWithExactFields()
    {
        byte[] payload = [9, 8, 7];
        SnapshotChunk chunk = Chunk(
            UnknownSchema,
            9,
            "gsr.unknown",
            payload,
            required: false,
            chunkId: "chunk.opaque");

        Result<OpaqueRecord> result = OpaqueRecordStore.FromChunk(chunk);

        Assert.True(result.IsSuccess);
        OpaqueRecord record = result.Value;
        Assert.Equal(UnknownSchema, record.Schema);
        Assert.Equal(9, record.SchemaVersion);
        Assert.Equal("gsr.unknown", record.OwnerModuleId);
        Assert.Null(record.Owner);
        Assert.False(record.Required);
        Assert.Equal(new byte[] { 9, 8, 7 }, record.RawPayload.ToArray());
        Assert.Equal(chunk.Checksum, record.Checksum);
    }

    [Fact]
    public void FromChunk_NullChunk_ReturnsInvalidArgument()
    {
        Result<OpaqueRecord> result = OpaqueRecordStore.FromChunk(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void FromChunk_EmptySchemaChunk_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = new(
            new SnapshotChunkId("chunk.bad"),
            new SchemaId(string.Empty),
            1,
            "gsr.unknown",
            false,
            new ReadOnlyMemory<byte>([1]),
            Checksum(new byte[] { 1 }));

        Result<OpaqueRecord> result = OpaqueRecordStore.FromChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void FromChunk_NonPositiveVersionChunk_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = Chunk(UnknownSchema, 0, "gsr.unknown", [1], required: false);

        Result<OpaqueRecord> result = OpaqueRecordStore.FromChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void FromChunk_ChecksumMismatch_ReturnsCorruptData()
    {
        SnapshotChunk chunk = Chunk(
            UnknownSchema,
            1,
            "gsr.unknown",
            [1, 2],
            required: false,
            checksum: Checksum(new byte[] { 9, 9 }));

        Result<OpaqueRecord> result = OpaqueRecordStore.FromChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void FromChunk_ChunkPayloadMutatedAfterConversion_RecordRemainsUnchanged()
    {
        byte[] payload = [1, 2, 3];
        SnapshotChunk chunk = Chunk(UnknownSchema, 1, "gsr.unknown", payload, required: false);

        Result<OpaqueRecord> converted = OpaqueRecordStore.FromChunk(chunk);
        Array.Fill(payload, (byte)0xFF);

        Assert.True(converted.IsSuccess);
        Assert.Equal(new byte[] { 1, 2, 3 }, converted.Value.RawPayload.ToArray());
        Assert.Equal(Checksum(new byte[] { 1, 2, 3 }), converted.Value.Checksum);
    }

    [Fact]
    public void AddFromChunk_ValidChunk_StoresRecordAndIsIdempotent()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk chunk = Chunk(
            UnknownSchema,
            9,
            "gsr.unknown",
            [9, 8, 7],
            required: false,
            chunkId: "chunk.opaque");

        Result<OpaqueRecord> first = store.AddFromChunk(chunk);
        Result<OpaqueRecord> second = store.AddFromChunk(chunk);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, store.Count);
        Assert.Equal(UnknownSchema, first.Value.Schema);
        Assert.Equal(9, first.Value.SchemaVersion);
        Assert.Equal("gsr.unknown", first.Value.OwnerModuleId);
        Assert.Equal(new byte[] { 9, 8, 7 }, first.Value.RawPayload.ToArray());
        Assert.Equal(chunk.Checksum, first.Value.Checksum);
        Assert.Equal(chunk.Checksum, second.Value.Checksum);
        Assert.True(store.Contains(UnknownSchema, 9, "gsr.unknown", null));
    }

    [Fact]
    public void AddFromChunk_ChecksumMismatch_ReturnsCorruptDataWithoutStoring()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk chunk = Chunk(
            UnknownSchema,
            1,
            "gsr.unknown",
            [1],
            required: false,
            checksum: Checksum(new byte[] { 2 }));

        Result<OpaqueRecord> result = store.AddFromChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ImportUnknownChunks_MixedChunks_StoresOnlyUnknownInDeterministicOrder()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk known = Chunk(
            WeatherSchema,
            1,
            "gsr.owner",
            [5],
            required: true,
            chunkId: "chunk.known");
        SnapshotChunk unknownOne = Chunk(
            UnknownSchema,
            1,
            "gsr.unknown",
            [1],
            required: false,
            chunkId: "chunk.a");
        SnapshotChunk unknownTwo = Chunk(
            SecondaryUnknownSchema,
            2,
            "gsr.unknown",
            [2],
            required: false,
            chunkId: "chunk.b");

        Result<IReadOnlyList<OpaqueRecord>> result = store.ImportUnknownChunks(
            new[] { unknownTwo, known, unknownOne },
            new[] { WeatherSchema });

        Assert.True(result.IsSuccess);
        Assert.Equal(2, store.Count);
        Assert.False(store.Contains(WeatherSchema, 1, "gsr.owner", null));
        Assert.Equal(2, result.Value.Count);
        Assert.Equal(UnknownSchema, result.Value[0].Schema);
        Assert.Equal(new byte[] { 1 }, result.Value[0].RawPayload.ToArray());
        Assert.Equal(unknownOne.Checksum, result.Value[0].Checksum);
        Assert.Equal(SecondaryUnknownSchema, result.Value[1].Schema);
        Assert.Equal(new byte[] { 2 }, result.Value[1].RawPayload.ToArray());
        Assert.Equal(unknownTwo.Checksum, result.Value[1].Checksum);
    }

    [Fact]
    public void ImportUnknownChunks_UnknownRequiredChunk_IsPreservedAndBlockedByActivation()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk requiredUnknown = Chunk(
            UnknownSchema,
            3,
            "gsr.unknown",
            [7, 8],
            required: true,
            chunkId: "chunk.required");

        Result<IReadOnlyList<OpaqueRecord>> imported = store.ImportUnknownChunks(
            new[] { requiredUnknown },
            new[] { WeatherSchema });

        Assert.True(imported.IsSuccess);
        OpaqueRecord stored = Assert.Single(imported.Value);
        Assert.True(stored.Required);
        Assert.Equal(requiredUnknown.Checksum, stored.Checksum);
        Result<Unit> blocked = store.ValidateForActivation(new[] { WeatherSchema });
        Assert.False(blocked.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, blocked.Error.Code);
        Result<Unit> accepted = store.ValidateForActivation(new[] { WeatherSchema, UnknownSchema });
        Assert.True(accepted.IsSuccess);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void ImportUnknownChunks_InvalidChunkInBatch_StoresNothing()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk valid = Chunk(UnknownSchema, 1, "gsr.unknown", [1], required: false);
        SnapshotChunk corrupt = Chunk(
            SecondaryUnknownSchema,
            1,
            "gsr.unknown",
            [2],
            required: false,
            checksum: Checksum(new byte[] { 9 }));

        Result<IReadOnlyList<OpaqueRecord>> result = store.ImportUnknownChunks(
            new[] { valid, corrupt },
            new[] { WeatherSchema });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ImportUnknownChunks_DuplicateSchemaInChunkList_ReturnsFailureWithoutStoring()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk first = Chunk(UnknownSchema, 1, "gsr.unknown", [1], required: false, chunkId: "chunk.a");
        SnapshotChunk second = Chunk(UnknownSchema, 1, "gsr.unknown", [1], required: false, chunkId: "chunk.b");

        Result<IReadOnlyList<OpaqueRecord>> result = store.ImportUnknownChunks(
            new[] { first, second },
            new[] { WeatherSchema });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void ImportUnknownChunks_NullChunks_ReturnsInvalidArgument()
    {
        OpaqueRecordStore store = new();

        Result<IReadOnlyList<OpaqueRecord>> result = store.ImportUnknownChunks(
            null!,
            new[] { WeatherSchema });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ImportUnknownChunks_NullKnownSchemas_ReturnsInvalidArgument()
    {
        OpaqueRecordStore store = new();

        Result<IReadOnlyList<OpaqueRecord>> result = store.ImportUnknownChunks(
            Array.Empty<SnapshotChunk>(),
            null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ImportUnknownChunks_RepeatedLoad_IsIdempotent()
    {
        OpaqueRecordStore store = new();
        SnapshotChunk unknown = Chunk(UnknownSchema, 2, "gsr.unknown", [4, 5], required: false);

        Result<IReadOnlyList<OpaqueRecord>> first = store.ImportUnknownChunks(
            new[] { unknown },
            new[] { WeatherSchema });
        Result<IReadOnlyList<OpaqueRecord>> second = store.ImportUnknownChunks(
            new[] { unknown },
            new[] { WeatherSchema });

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, store.Count);
        Assert.Equal(first.Value[0].Checksum, second.Value[0].Checksum);
        Assert.Equal(first.Value[0].RawPayload.ToArray(), second.Value[0].RawPayload.ToArray());
    }

    [Fact]
    public void ToChunk_WithExplicitChunkId_RoundTripsAllChunkFields()
    {
        SnapshotChunk original = Chunk(
            UnknownSchema,
            9,
            "gsr.unknown",
            [9, 8, 7],
            required: false,
            chunkId: "chunk.opaque");
        OpaqueRecord opaque = OpaqueRecordStore.FromChunk(original).Value;

        Result<SnapshotChunk> result = OpaqueRecordStore.ToChunk(opaque, original.ChunkId);

        Assert.True(result.IsSuccess);
        SnapshotChunk converted = result.Value;
        Assert.Equal(original.ChunkId, converted.ChunkId);
        Assert.Equal(original.Schema, converted.Schema);
        Assert.Equal(original.SchemaVersion, converted.SchemaVersion);
        Assert.Equal(original.OwnerModuleId, converted.OwnerModuleId);
        Assert.Equal(original.Required, converted.Required);
        Assert.Equal(original.Payload.ToArray(), converted.Payload.ToArray());
        Assert.Equal(original.Checksum, converted.Checksum);
    }

    [Fact]
    public void ToChunk_WithoutChunkId_DerivesDeterministicChunkIdentifier()
    {
        OpaqueRecord record = Record(UnknownSchema, 9, "gsr.unknown", null, false, [9, 8, 7]);

        Result<SnapshotChunk> first = OpaqueRecordStore.ToChunk(record);
        Result<SnapshotChunk> second = OpaqueRecordStore.ToChunk(record);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("gsr.opaque.gsr.test.unknown@v9:gsr.unknown", first.Value.ChunkId.Value);
        Assert.Equal(first.Value.ChunkId, second.Value.ChunkId);
        Assert.Equal(record.Schema, first.Value.Schema);
        Assert.Equal(record.SchemaVersion, first.Value.SchemaVersion);
        Assert.Equal(record.OwnerModuleId, first.Value.OwnerModuleId);
        Assert.Equal(record.Required, first.Value.Required);
        Assert.Equal(record.RawPayload.ToArray(), first.Value.Payload.ToArray());
        Assert.Equal(record.Checksum, first.Value.Checksum);
    }

    [Fact]
    public void ToChunk_OwnedRecord_ReturnsValidationFailedWithoutLosingOwner()
    {
        OpaqueRecord record = Record(UnknownSchema, 1, "gsr.unknown", Reference(5), false, [1]);

        Result<SnapshotChunk> derived = OpaqueRecordStore.ToChunk(record);
        Result<SnapshotChunk> explicitId = OpaqueRecordStore.ToChunk(record, new SnapshotChunkId("chunk.x"));

        Assert.False(derived.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, derived.Error.Code);
        Assert.False(explicitId.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, explicitId.Error.Code);
        Assert.Equal(Reference(5), record.Owner);
    }

    [Fact]
    public void ToChunk_RecordWithInvalidChecksum_ReturnsCorruptData()
    {
        OpaqueRecord invalid = Record(
            UnknownSchema,
            1,
            "gsr.unknown",
            null,
            false,
            [1],
            Checksum(new byte[] { 2 }));

        Result<SnapshotChunk> result = OpaqueRecordStore.ToChunk(invalid, new SnapshotChunkId("chunk.x"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void ToChunks_StoredUnknownRecords_ReturnsCanonicalSortedChunksWithExactData()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 2, "mod.b", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", null, false, [3])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, false, [1])).IsSuccess);

        Result<IReadOnlyList<SnapshotChunk>> first = store.ToChunks();
        Result<IReadOnlyList<SnapshotChunk>> second = store.ToChunks();

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(3, first.Value.Count);
        Assert.Equal(
            new[]
            {
                "gsr.opaque.gsr.test.economy@v1:mod.a",
                "gsr.opaque.gsr.test.weather@v1:mod.a",
                "gsr.opaque.gsr.test.weather@v2:mod.b",
            },
            first.Value.Select(chunk => chunk.ChunkId.Value).ToArray());
        Assert.Equal(
            first.Value.Select(chunk => chunk.Checksum).ToArray(),
            second.Value.Select(chunk => chunk.Checksum).ToArray());
        Assert.Equal(first.Value[0].Payload.ToArray(), second.Value[0].Payload.ToArray());
    }

    [Fact]
    public void ToChunks_ContainsOwnedRecord_ReturnsValidationFailedAndKeepsStoreIntact()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(UnknownSchema, 1, "gsr.unknown", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(SecondaryUnknownSchema, 1, "gsr.unknown", Reference(1), false, [2])).IsSuccess);

        Result<IReadOnlyList<SnapshotChunk>> result = store.ToChunks();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(SecondaryUnknownSchema.Value, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public void ExportSaveLoadSave_UnknownOptional_PreservesPayloadChecksumAndMetadataByteForByte()
    {
        OpaqueRecordStore originalStore = new();
        SnapshotChunk firstChunk = Chunk(
            UnknownSchema,
            5,
            "gsr.unknown",
            [1, 2, 3],
            required: false,
            chunkId: "chunk.first");
        SnapshotChunk secondChunk = Chunk(
            SecondaryUnknownSchema,
            7,
            "gsr.unknown2",
            [4, 5, 6, 7],
            required: false,
            chunkId: "chunk.second");
        Result<IReadOnlyList<OpaqueRecord>> imported = originalStore.ImportUnknownChunks(
            new[] { secondChunk, firstChunk },
            new[] { WeatherSchema });
        Assert.True(imported.IsSuccess);
        OpaqueRecord[] originalRecords = originalStore.GetAll().ToArray();
        byte[][] serializedBefore = originalRecords
            .Select(record => SnapshotEnvelopeSerializer.SerializeOpaqueRecord(record))
            .ToArray();

        OpaqueRecordStore restoredStore = new();
        foreach (byte[] bytes in serializedBefore)
        {
            Result<OpaqueRecord> decoded = SnapshotEnvelopeSerializer.DeserializeOpaqueRecord(
                new ReadOnlyMemory<byte>(bytes));
            Assert.True(decoded.IsSuccess);
            Assert.True(restoredStore.Add(decoded.Value).IsSuccess);
        }

        OpaqueRecord[] restoredRecords = restoredStore.GetAll().ToArray();
        Assert.Equal(originalRecords.Length, restoredRecords.Length);
        for (int index = 0; index < originalRecords.Length; index++)
        {
            Assert.Equal(originalRecords[index].Schema, restoredRecords[index].Schema);
            Assert.Equal(originalRecords[index].SchemaVersion, restoredRecords[index].SchemaVersion);
            Assert.Equal(originalRecords[index].OwnerModuleId, restoredRecords[index].OwnerModuleId);
            Assert.Equal(originalRecords[index].Owner, restoredRecords[index].Owner);
            Assert.Equal(originalRecords[index].Required, restoredRecords[index].Required);
            Assert.Equal(originalRecords[index].RawPayload.ToArray(), restoredRecords[index].RawPayload.ToArray());
            Assert.Equal(originalRecords[index].Checksum, restoredRecords[index].Checksum);
            Assert.Equal(
                serializedBefore[index],
                SnapshotEnvelopeSerializer.SerializeOpaqueRecord(restoredRecords[index]));
        }

        Result<IReadOnlyList<SnapshotChunk>> originalChunks = originalStore.ToChunks();
        Result<IReadOnlyList<SnapshotChunk>> restoredChunks = restoredStore.ToChunks();
        Assert.True(originalChunks.IsSuccess);
        Assert.True(restoredChunks.IsSuccess);
        Assert.Equal(originalChunks.Value.Count, restoredChunks.Value.Count);
        for (int index = 0; index < originalChunks.Value.Count; index++)
        {
            Assert.Equal(originalChunks.Value[index].ChunkId, restoredChunks.Value[index].ChunkId);
            Assert.Equal(originalChunks.Value[index].Schema, restoredChunks.Value[index].Schema);
            Assert.Equal(originalChunks.Value[index].SchemaVersion, restoredChunks.Value[index].SchemaVersion);
            Assert.Equal(originalChunks.Value[index].OwnerModuleId, restoredChunks.Value[index].OwnerModuleId);
            Assert.Equal(originalChunks.Value[index].Required, restoredChunks.Value[index].Required);
            Assert.Equal(
                originalChunks.Value[index].Payload.ToArray(),
                restoredChunks.Value[index].Payload.ToArray());
            Assert.Equal(originalChunks.Value[index].Checksum, restoredChunks.Value[index].Checksum);
        }
    }

    [Fact]
    public void ImportUnknownChunks_BareHexChunkChecksum_IsPreservedThroughChunkRoundTrip()
    {
        byte[] payload = [1, 2, 3];
        string bareChecksum = Checksum(payload).Substring("sha256:".Length);
        SnapshotChunk chunk = Chunk(
            UnknownSchema,
            2,
            "gsr.unknown",
            payload,
            required: false,
            chunkId: "chunk.bare",
            checksum: bareChecksum);
        OpaqueRecordStore store = new();

        Result<IReadOnlyList<OpaqueRecord>> imported = store.ImportUnknownChunks(
            new[] { chunk },
            new[] { WeatherSchema });
        Result<SnapshotChunk> converted = OpaqueRecordStore.ToChunk(
            store.Find(UnknownSchema, 2, "gsr.unknown", null).Value,
            chunk.ChunkId);

        Assert.True(imported.IsSuccess);
        Assert.True(converted.IsSuccess);
        Assert.Equal(bareChecksum, imported.Value[0].Checksum);
        Assert.Equal(bareChecksum, converted.Value.Checksum);
        Assert.Equal(payload, converted.Value.Payload.ToArray());
    }
}
