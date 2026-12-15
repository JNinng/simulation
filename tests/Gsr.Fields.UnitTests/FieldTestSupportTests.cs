using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

internal static class FieldTestSupport
{
    internal const string DefaultWriter = "writer.a";
    internal const string OtherWriter = "writer.b";

    internal static readonly FieldId DenseFieldId = new("field.dense");
    internal static readonly FieldId SparseFieldId = new("field.sparse");
    internal static readonly FieldId Int32FieldId = new("field.int32");

    internal static Fixed64 Fixed(long value) => Fixed64.FromInt64(value);

    internal static Fixed64 Raw(long raw) => Fixed64.FromRaw(raw);

    internal static FieldDefinition Definition(
        string id,
        FieldNumericKind kind = FieldNumericKind.Fixed64,
        int edgeLength = 4,
        bool sparse = false,
        long minimum = -100,
        long maximum = 100,
        int cellSize = 1000,
        string unitId = "ppm")
    {
        return new FieldDefinition(
            new FieldId(id),
            unitId,
            kind,
            cellSize,
            edgeLength,
            sparse,
            Fixed(minimum),
            Fixed(maximum));
    }

    internal static FieldDefinition RawDefinition(
        string id,
        long minimumRaw,
        long maximumRaw,
        int edgeLength = 4,
        bool sparse = false)
    {
        return new FieldDefinition(
            new FieldId(id),
            "raw",
            FieldNumericKind.Fixed64,
            1000,
            edgeLength,
            sparse,
            Raw(minimumRaw),
            Raw(maximumRaw));
    }

    internal static FieldDefinition DenseDefinition(int edgeLength = 4, long minimum = -100, long maximum = 100)
        => Definition("field.dense", edgeLength: edgeLength, sparse: false, minimum: minimum, maximum: maximum);

    internal static FieldDefinition SparseDefinition(int edgeLength = 4, long minimum = -100, long maximum = 100)
        => Definition("field.sparse", edgeLength: edgeLength, sparse: true, minimum: minimum, maximum: maximum);

    internal static FieldDefinition Int32Definition(int edgeLength = 4, long minimum = 0, long maximum = 1000)
        => Definition(
            "field.int32",
            FieldNumericKind.Int32,
            edgeLength,
            sparse: false,
            minimum: minimum,
            maximum: maximum);

    internal static FieldChunkKey Key(string fieldId, int x, int y, int z)
        => new(new FieldId(fieldId), x, y, z);

    internal static FieldStore Store(params FieldDefinition[] definitions)
    {
        FieldStore store = new();
        foreach (FieldDefinition definition in definitions)
        {
            Result<Unit> registered = store.RegisterField(definition);
            Assert.True(registered.IsSuccess, registered.Error.Message);
        }

        return store;
    }

    internal static FieldStore DenseStore(int edgeLength = 4, long minimum = -100, long maximum = 100)
        => Store(DenseDefinition(edgeLength, minimum, maximum));

    internal static FieldStore SparseStore(int edgeLength = 4, long minimum = -100, long maximum = 100)
        => Store(SparseDefinition(edgeLength, minimum, maximum));

    internal static FieldWriteBatch Begin(
        FieldStore store,
        FieldChunkKey key,
        long expectedVersion = 0,
        string writerId = DefaultWriter)
    {
        Result<FieldWriteBatch> result = store.BeginWrite(key, expectedVersion, writerId);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    internal static void Set(
        FieldWriteBatch batch,
        int localX,
        int localY,
        int localZ,
        Fixed64 value)
    {
        Result<Unit> result = batch.SetValue(localX, localY, localZ, value);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    internal static void Add(
        FieldWriteBatch batch,
        int localX,
        int localY,
        int localZ,
        Fixed64 delta)
    {
        Result<Unit> result = batch.AddDelta(localX, localY, localZ, delta);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    internal static void Commit(FieldStore store, FieldWriteBatch batch)
    {
        Result<Unit> result = store.Commit(batch);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    internal static void CommitAll(FieldStore store, params FieldWriteBatch[] batches)
    {
        Result<Unit> result = store.CommitAtomically(batches);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    internal static Fixed64 ReadValue(FieldStore store, FieldId field, int x, int y, int z)
    {
        Result<Fixed64> result = store.Read(field, x, y, z);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    internal static void AssertFailure<T>(Result<T> result, ErrorCode expectedCode, string expectedReason)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedCode, result.Error.Code);
        Assert.Equal(expectedReason, result.Error.Message);
    }

    internal static void AssertUnitFailure(Result<Unit> result, ErrorCode expectedCode, string expectedReason)
        => AssertFailure(result, expectedCode, expectedReason);

    internal static FieldStoreSnapshot SnapshotWith(
        IReadOnlyList<FieldDefinition>? fields = null,
        IReadOnlyList<FieldChunkSnapshot>? chunks = null,
        IReadOnlyList<FieldChunkKey>? dirty = null,
        SchemaId? schema = null,
        int schemaVersion = FieldStoreSnapshotContract.SchemaVersion)
    {
        return new FieldStoreSnapshot(
            schema ?? FieldStoreSnapshotContract.Schema,
            schemaVersion,
            fields ?? [DenseDefinition()],
            chunks ?? [],
            dirty ?? []);
    }

    internal static FieldChunkSnapshot ChunkSnapshot(
        FieldChunkKey key,
        long version = 1,
        bool sparse = false,
        IReadOnlyList<FieldCellSnapshot>? cells = null)
    {
        return new FieldChunkSnapshot(key, version, sparse, cells ?? []);
    }

    internal static void AssertSnapshotsEquivalent(FieldStoreSnapshot expected, FieldStoreSnapshot actual)
    {
        Assert.Equal(expected.Schema, actual.Schema);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.Fields.ToArray(), actual.Fields.ToArray());
        Assert.Equal(expected.DirtyChunks.ToArray(), actual.DirtyChunks.ToArray());
        Assert.Equal(expected.Chunks.Count, actual.Chunks.Count);
        for (int index = 0; index < expected.Chunks.Count; index++)
        {
            FieldChunkSnapshot expectedChunk = expected.Chunks[index];
            FieldChunkSnapshot actualChunk = actual.Chunks[index];
            Assert.Equal(expectedChunk.Chunk, actualChunk.Chunk);
            Assert.Equal(expectedChunk.Version, actualChunk.Version);
            Assert.Equal(expectedChunk.IsSparse, actualChunk.IsSparse);
            Assert.Equal(expectedChunk.Cells.ToArray(), actualChunk.Cells.ToArray());
        }
    }

    internal static void AssertReadOnly<T>(IReadOnlyList<T> list, T sample)
    {
        IList<T> mutable = Assert.IsAssignableFrom<IList<T>>(list);
        Assert.True(mutable.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => mutable.Add(sample));
    }
}
