using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldSnapshotTests
{
    [Fact]
    public void ExportSnapshot_EmptyStore_ContainsSchemaOrderedFieldsAndEmptyCollections()
    {
        FieldDefinition zField = FieldTestSupport.Definition("field.z");
        FieldDefinition aField = FieldTestSupport.Definition("field.a");
        FieldStore store = FieldTestSupport.Store(zField, aField);

        FieldStoreSnapshot snapshot = store.ExportSnapshot();

        Assert.Equal(FieldStoreSnapshotContract.Schema, snapshot.Schema);
        Assert.Equal(FieldStoreSnapshotContract.SchemaVersion, snapshot.SchemaVersion);
        Assert.Equal("gsr.fields.store.snapshot", snapshot.Schema.Value);
        Assert.Equal(1, snapshot.SchemaVersion);
        Assert.Equal([aField, zField], snapshot.Fields.ToArray());
        Assert.Empty(snapshot.Chunks);
        Assert.Empty(snapshot.DirtyChunks);
    }

    [Fact]
    public void ExportSnapshot_PopulatedStore_OrdersFieldsChunksCellsAndDirtyDeterministically()
    {
        FieldDefinition denseZ = FieldTestSupport.Definition("field.z", sparse: false);
        FieldDefinition sparseA = FieldTestSupport.Definition("field.a", sparse: true);
        FieldStore store = FieldTestSupport.Store(denseZ, sparseA);
        FieldChunkKey aNegativeY = FieldTestSupport.Key("field.a", 0, -1, 0);
        FieldChunkKey aZero = FieldTestSupport.Key("field.a", 0, 0, 0);
        FieldChunkKey zNegativeX = FieldTestSupport.Key("field.z", -1, 0, 0);
        FieldChunkKey zPositiveX = FieldTestSupport.Key("field.z", 1, 0, 0);
        using (FieldWriteBatch batch = FieldTestSupport.Begin(store, aZero))
        {
            FieldTestSupport.Set(batch, 2, 2, 2, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(store, batch);
        }

        using (FieldWriteBatch batch = FieldTestSupport.Begin(store, zPositiveX))
        {
            FieldTestSupport.Set(batch, 3, 0, 0, FieldTestSupport.Fixed(1));
            FieldTestSupport.Set(batch, 0, 1, 0, FieldTestSupport.Fixed(2));
            FieldTestSupport.Set(batch, 0, 0, 2, FieldTestSupport.Fixed(3));
            FieldTestSupport.Commit(store, batch);
        }

        using (FieldWriteBatch batch = FieldTestSupport.Begin(store, aNegativeY))
        {
            FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(6));
            FieldTestSupport.Commit(store, batch);
        }

        using (FieldWriteBatch batch = FieldTestSupport.Begin(store, zNegativeX))
        {
            FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(4));
            FieldTestSupport.Commit(store, batch);
        }

        FieldStoreSnapshot snapshot = store.ExportSnapshot();

        Assert.Equal([aNegativeY, aZero, zNegativeX, zPositiveX], snapshot.DirtyChunks.ToArray());
        Assert.Equal(
            [aNegativeY, aZero, zNegativeX, zPositiveX],
            snapshot.Chunks.Select(chunk => chunk.Chunk).ToArray());
        FieldChunkSnapshot denseChunk = snapshot.Chunks[3];
        Assert.False(denseChunk.IsSparse);
        Assert.Equal(
            [
                new FieldCellSnapshot(0, 0, 2, FieldTestSupport.Fixed(3)),
                new FieldCellSnapshot(0, 1, 0, FieldTestSupport.Fixed(2)),
                new FieldCellSnapshot(3, 0, 0, FieldTestSupport.Fixed(1)),
            ],
            denseChunk.Cells.ToArray());
        Assert.True(snapshot.Chunks[0].IsSparse);
        Assert.Equal(
            [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(6))],
            snapshot.Chunks[0].Cells.ToArray());
    }

    [Fact]
    public void ExportSnapshot_StoreMutatedAfterExport_PreviousSnapshotUnchanged()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using (FieldWriteBatch first = FieldTestSupport.Begin(store, key))
        {
            FieldTestSupport.Set(first, 0, 0, 0, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(store, first);
        }

        FieldStoreSnapshot snapshot = store.ExportSnapshot();
        using (FieldWriteBatch second = FieldTestSupport.Begin(store, key, expectedVersion: 1))
        {
            FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(9));
            FieldTestSupport.Commit(store, second);
        }

        Assert.Equal(1, snapshot.Chunks[0].Version);
        Assert.Equal(
            [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(5))],
            snapshot.Chunks[0].Cells.ToArray());
        FieldStoreSnapshot current = store.ExportSnapshot();
        Assert.Equal(2, current.Chunks[0].Version);
        Assert.Equal(
            [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(9))],
            current.Chunks[0].Cells.ToArray());
    }

    [Fact]
    public void ExportSnapshot_ReturnedCollections_CannotBeMutated()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using (FieldWriteBatch batch = FieldTestSupport.Begin(store, key))
        {
            FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(store, batch);
        }

        FieldStoreSnapshot snapshot = store.ExportSnapshot();

        FieldTestSupport.AssertReadOnly(snapshot.Fields, FieldTestSupport.DenseDefinition());
        FieldTestSupport.AssertReadOnly(snapshot.Chunks, snapshot.Chunks[0]);
        FieldTestSupport.AssertReadOnly(snapshot.Chunks[0].Cells, snapshot.Chunks[0].Cells[0]);
        FieldTestSupport.AssertReadOnly(snapshot.DirtyChunks, key);
        FieldTestSupport.AssertReadOnly(store.GetDirtyChunks(), key);
    }

    [Fact]
    public void Restore_ValidSnapshot_RoundTripsDenseSparseVersionsValuesAndDirty()
    {
        FieldStore original = FieldTestSupport.Store(
            FieldTestSupport.DenseDefinition(),
            FieldTestSupport.SparseDefinition());
        FieldChunkKey denseNegative = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey denseZero = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldChunkKey sparseZero = FieldTestSupport.Key("field.sparse", 0, 0, 0);
        using (FieldWriteBatch denseBatch = FieldTestSupport.Begin(original, denseNegative))
        {
            FieldTestSupport.Set(denseBatch, 3, 0, 0, FieldTestSupport.Fixed(7));
            FieldTestSupport.Commit(original, denseBatch);
        }

        using (FieldWriteBatch denseBatch = FieldTestSupport.Begin(original, denseZero))
        {
            FieldTestSupport.Set(denseBatch, 0, 0, 0, FieldTestSupport.Fixed(4));
            FieldTestSupport.Commit(original, denseBatch);
        }

        using (FieldWriteBatch sparseBatch = FieldTestSupport.Begin(original, sparseZero))
        {
            FieldTestSupport.Set(sparseBatch, 1, 2, 3, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(original, sparseBatch);
        }

        original.ClearDirtyTracking();
        using (FieldWriteBatch denseBatch = FieldTestSupport.Begin(original, denseNegative, expectedVersion: 1))
        {
            FieldTestSupport.Add(denseBatch, 3, 0, 0, FieldTestSupport.Fixed(3));
            FieldTestSupport.Commit(original, denseBatch);
        }

        using (FieldWriteBatch sparseBatch = FieldTestSupport.Begin(original, sparseZero, expectedVersion: 1))
        {
            FieldTestSupport.Add(sparseBatch, 1, 2, 3, FieldTestSupport.Fixed(-2));
            FieldTestSupport.Commit(original, sparseBatch);
        }

        FieldStoreSnapshot snapshot = original.ExportSnapshot();
        Result<FieldStore> restoreResult = FieldStore.Restore(snapshot);

        Assert.True(restoreResult.IsSuccess);
        FieldStore restored = restoreResult.Value;
        Assert.True(restored.ValidateConsistency().IsSuccess);
        FieldTestSupport.AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());
        Assert.Equal(FieldTestSupport.Fixed(10), FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, -1, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(4), FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(3), FieldTestSupport.ReadValue(restored, FieldTestSupport.SparseFieldId, 1, 2, 3));
        Assert.Equal(2, restored.GetChunkVersion(denseNegative));
        Assert.Equal(1, restored.GetChunkVersion(denseZero));
        Assert.Equal(2, restored.GetChunkVersion(sparseZero));
        Assert.Equal([denseNegative, sparseZero], restored.GetDirtyChunks().ToArray());
    }

    [Fact]
    public void Restore_ValidSnapshot_IsIndependentFromOriginalStore()
    {
        FieldStore original = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using (FieldWriteBatch batch = FieldTestSupport.Begin(original, key))
        {
            FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(original, batch);
        }

        FieldStore restored = FieldStore.Restore(original.ExportSnapshot()).Value;
        using (FieldWriteBatch originalBatch = FieldTestSupport.Begin(original, key, expectedVersion: 1))
        {
            FieldTestSupport.Add(originalBatch, 0, 0, 0, FieldTestSupport.Fixed(1));
            FieldTestSupport.Commit(original, originalBatch);
        }

        Assert.Equal(FieldTestSupport.Fixed(5), FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, restored.GetChunkVersion(key));
        using (FieldWriteBatch restoredBatch = FieldTestSupport.Begin(restored, key, expectedVersion: 1))
        {
            FieldTestSupport.Add(restoredBatch, 0, 0, 0, FieldTestSupport.Fixed(2));
            FieldTestSupport.Commit(restored, restoredBatch);
        }

        Assert.Equal(FieldTestSupport.Fixed(6), FieldTestSupport.ReadValue(original, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(7), FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Restore_ValidSnapshot_ContinuesWithSameOperationsAsOriginal()
    {
        FieldStore original = FieldTestSupport.Store(
            FieldTestSupport.DenseDefinition(),
            FieldTestSupport.SparseDefinition());
        FieldChunkKey denseKey = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldChunkKey denseNew = FieldTestSupport.Key("field.dense", 1, 0, 0);
        FieldChunkKey sparseKey = FieldTestSupport.Key("field.sparse", 0, 0, 0);
        using (FieldWriteBatch batch = FieldTestSupport.Begin(original, denseKey))
        {
            FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(original, batch);
        }

        original.ClearDirtyTracking();
        FieldStore restored = FieldStore.Restore(original.ExportSnapshot()).Value;

        foreach (FieldStore store in new[] { original, restored })
        {
            using FieldWriteBatch addBatch = FieldTestSupport.Begin(store, denseKey, expectedVersion: 1);
            FieldTestSupport.Add(addBatch, 0, 0, 0, FieldTestSupport.Fixed(2));
            FieldTestSupport.Commit(store, addBatch);
            using FieldWriteBatch newChunkBatch = FieldTestSupport.Begin(store, denseNew);
            FieldTestSupport.Set(newChunkBatch, 1, 1, 1, FieldTestSupport.Fixed(9));
            FieldTestSupport.Commit(store, newChunkBatch);
            using FieldWriteBatch emptyBatch = FieldTestSupport.Begin(store, denseKey, expectedVersion: 2);
            FieldTestSupport.Commit(store, emptyBatch);
            using FieldWriteBatch sparseBatch = FieldTestSupport.Begin(store, sparseKey);
            FieldTestSupport.Set(sparseBatch, 0, 0, 0, FieldTestSupport.Fixed(3));
            FieldTestSupport.Commit(store, sparseBatch);
        }

        FieldTestSupport.AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());
        Assert.Equal(FieldTestSupport.Fixed(7), FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(9), FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, 5, 1, 1));
        Assert.Equal(FieldTestSupport.Fixed(3), FieldTestSupport.ReadValue(restored, FieldTestSupport.SparseFieldId, 0, 0, 0));
        Assert.Equal(3, restored.GetChunkVersion(denseKey));
    }

    [Fact]
    public void Restore_UnsortedSnapshot_NormalizesOrderDeterministically()
    {
        FieldDefinition zField = FieldTestSupport.Definition("field.z", sparse: false);
        FieldDefinition aField = FieldTestSupport.Definition("field.a", sparse: true);
        FieldChunkKey zKey = FieldTestSupport.Key("field.z", 1, 0, 0);
        FieldChunkKey aKey = FieldTestSupport.Key("field.a", -1, 0, 0);
        FieldStoreSnapshot snapshot = new(
            FieldStoreSnapshotContract.Schema,
            FieldStoreSnapshotContract.SchemaVersion,
            [zField, aField],
            [
                new FieldChunkSnapshot(
                    zKey,
                    1,
                    false,
                    [
                        new FieldCellSnapshot(2, 0, 0, FieldTestSupport.Fixed(2)),
                        new FieldCellSnapshot(0, 0, 1, FieldTestSupport.Fixed(1)),
                    ]),
                new FieldChunkSnapshot(
                    aKey,
                    1,
                    true,
                    [new FieldCellSnapshot(1, 1, 1, FieldTestSupport.Fixed(3))]),
            ],
            [zKey, aKey]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        Assert.True(result.IsSuccess);
        FieldStore restored = result.Value;
        FieldStoreSnapshot exported = restored.ExportSnapshot();
        Assert.Equal([aField, zField], exported.Fields.ToArray());
        Assert.Equal([aKey, zKey], exported.Chunks.Select(chunk => chunk.Chunk).ToArray());
        Assert.Equal([aKey, zKey], exported.DirtyChunks.ToArray());
        Assert.Equal(
            [
                new FieldCellSnapshot(0, 0, 1, FieldTestSupport.Fixed(1)),
                new FieldCellSnapshot(2, 0, 0, FieldTestSupport.Fixed(2)),
            ],
            exported.Chunks[1].Cells.ToArray());
        Assert.True(restored.ValidateConsistency().IsSuccess);
    }

    [Fact]
    public void Restore_EmptyChunkSnapshot_PreservesVersionDirtyAndZeroRead()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(key, version: 3)],
            dirty: [key]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        Assert.True(result.IsSuccess);
        FieldStore restored = result.Value;
        Assert.True(restored.ValidateConsistency().IsSuccess);
        FieldTestSupport.AssertSnapshotsEquivalent(snapshot, restored.ExportSnapshot());
        Assert.Equal(3, restored.GetChunkVersion(key));
        Assert.Equal([key], restored.GetDirtyChunks().ToArray());
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(restored, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Restore_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<FieldStore> result = FieldStore.Restore(null);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.SnapshotInvalid);
    }

    [Theory]
    [InlineData("gsr.fields.other", 1)]
    [InlineData("gsr.fields.store.snapshot", 2)]
    public void Restore_UnsupportedSchema_ReturnsSchemaMismatch(string schemaId, int schemaVersion)
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            schema: new SchemaId(schemaId),
            schemaVersion: schemaVersion);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, FieldErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_NullFieldsCollection_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = new(
            FieldStoreSnapshotContract.Schema,
            FieldStoreSnapshotContract.SchemaVersion,
            null!,
            [],
            []);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullChunksCollection_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = new(
            FieldStoreSnapshotContract.Schema,
            FieldStoreSnapshotContract.SchemaVersion,
            [FieldTestSupport.DenseDefinition()],
            null!,
            []);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullDirtyCollection_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = new(
            FieldStoreSnapshotContract.Schema,
            FieldStoreSnapshotContract.SchemaVersion,
            [FieldTestSupport.DenseDefinition()],
            [],
            null!);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullFieldEntry_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(fields: [null!]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_InvalidFieldDefinition_ReturnsValidationFailed()
    {
        FieldDefinition invalid = FieldTestSupport.DenseDefinition() with
        {
            CellSizeQuantized = 0,
        };
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(fields: [invalid]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidCellSize);
    }

    [Fact]
    public void Restore_DuplicateField_ReturnsDuplicateIdentity()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            fields: [FieldTestSupport.DenseDefinition(), FieldTestSupport.DenseDefinition()]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullChunkEntry_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(chunks: [null!]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_ChunkForUnregisteredField_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(FieldTestSupport.Key("field.other", 0, 0, 0))]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.FieldNotRegistered);
    }

    [Fact]
    public void Restore_ChunkWithUnreachableCoordinate_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(FieldTestSupport.Key("field.dense", 536870912, 0, 0))]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidChunkCoordinate);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Restore_ChunkWithInvalidVersion_ReturnsValidationFailed(long version)
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(FieldTestSupport.Key("field.dense", 0, 0, 0), version: version)]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidVersion);
    }

    [Fact]
    public void Restore_ChunkSparseFlagMismatch_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.dense", 0, 0, 0),
                    sparse: true),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DuplicateChunk_ReturnsDuplicateIdentity()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(key), FieldTestSupport.ChunkSnapshot(key)]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_ChunkWithNullCells_ReturnsValidationFailed()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [new FieldChunkSnapshot(key, 1, false, null!)]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_CellLocalCoordinateOutOfRange_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.dense", 0, 0, 0),
                    cells: [new FieldCellSnapshot(4, 0, 0, FieldTestSupport.Fixed(1))]),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidLocalCoordinate);
    }

    [Fact]
    public void Restore_DuplicateCell_ReturnsDuplicateIdentity()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.dense", 0, 0, 0),
                    cells:
                    [
                        new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(1)),
                        new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(2)),
                    ]),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_SparseChunkWithZeroCell_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            fields: [FieldTestSupport.SparseDefinition()],
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.sparse", 0, 0, 0),
                    sparse: true,
                    cells: [new FieldCellSnapshot(0, 0, 0, Fixed64.Zero)]),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_CellOutsideDefinitionRange_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.dense", 0, 0, 0),
                    cells: [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(101))]),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_Int32FieldWithNonIntegerCell_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            fields: [FieldTestSupport.Int32Definition()],
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.int32", 0, 0, 0),
                    cells: [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Raw(1))]),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.NonIntegerValue);
    }

    [Fact]
    public void Restore_Int32FieldWithOutOfRangeCell_ReturnsValidationFailed()
    {
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            fields: [FieldTestSupport.Int32Definition(minimum: 0, maximum: 10)],
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    FieldTestSupport.Key("field.int32", 0, 0, 0),
                    cells: [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(11))]),
            ]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DirtyChunkWithoutChunk_ReturnsValidationFailed()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(dirty: [key]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DirtyChunkForUnregisteredField_ReturnsValidationFailed()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.other", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(dirty: [key]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DuplicateDirtyChunk_ReturnsDuplicateIdentity()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(key)],
            dirty: [key, key]);

        Result<FieldStore> result = FieldStore.Restore(snapshot);

        FieldTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Rebuild_ValidSnapshot_ReplacesExistingStateAndMatchesSource()
    {
        FieldStore source = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey sourceKey = FieldTestSupport.Key("field.dense", -1, 0, 0);
        using (FieldWriteBatch batch = FieldTestSupport.Begin(source, sourceKey))
        {
            FieldTestSupport.Set(batch, 3, 0, 0, FieldTestSupport.Fixed(5));
            FieldTestSupport.Commit(source, batch);
        }

        FieldStore target = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey targetKey = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using (FieldWriteBatch batch = FieldTestSupport.Begin(target, targetKey))
        {
            FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(99));
            FieldTestSupport.Commit(target, batch);
        }

        Result<Unit> result = target.Rebuild(source.ExportSnapshot());

        Assert.True(result.IsSuccess);
        Assert.True(target.ValidateConsistency().IsSuccess);
        FieldTestSupport.AssertSnapshotsEquivalent(source.ExportSnapshot(), target.ExportSnapshot());
        Assert.Equal(FieldTestSupport.Fixed(5), FieldTestSupport.ReadValue(target, FieldTestSupport.DenseFieldId, -1, 0, 0));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(target, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, target.GetChunkVersion(sourceKey));
        Assert.Equal(0, target.GetChunkVersion(targetKey));
    }

    [Fact]
    public void Rebuild_NullSnapshot_ReturnsInvalidArgumentAndKeepsStoreUnchanged()
    {
        (FieldStore store, FieldChunkKey key, FieldStoreSnapshot before) = PopulatedStore();

        Result<Unit> result = store.Rebuild(null);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.SnapshotInvalid);
        AssertStoreUnchanged(store, key, before);
    }

    [Fact]
    public void Rebuild_DuplicateChunkSnapshot_ReturnsDuplicateIdentityAndKeepsStoreUnchanged()
    {
        (FieldStore store, FieldChunkKey key, FieldStoreSnapshot before) = PopulatedStore();
        FieldStoreSnapshot corrupt = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(key),
                FieldTestSupport.ChunkSnapshot(key),
            ]);

        Result<Unit> result = store.Rebuild(corrupt);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.SnapshotInvalid);
        AssertStoreUnchanged(store, key, before);
    }

    [Fact]
    public void Rebuild_OutOfRangeCellSnapshot_ReturnsValidationFailedAndKeepsStoreUnchanged()
    {
        (FieldStore store, FieldChunkKey key, FieldStoreSnapshot before) = PopulatedStore();
        FieldStoreSnapshot corrupt = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    key,
                    cells: [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(300))]),
            ]);

        Result<Unit> result = store.Rebuild(corrupt);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.SnapshotInvalid);
        AssertStoreUnchanged(store, key, before);
    }

    [Fact]
    public void Rebuild_InvalidVersionSnapshot_ReturnsValidationFailedAndKeepsStoreUnchanged()
    {
        (FieldStore store, FieldChunkKey key, FieldStoreSnapshot before) = PopulatedStore();
        FieldStoreSnapshot corrupt = FieldTestSupport.SnapshotWith(
            chunks: [FieldTestSupport.ChunkSnapshot(key, version: 0)]);

        Result<Unit> result = store.Rebuild(corrupt);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidVersion);
        AssertStoreUnchanged(store, key, before);
    }

    private static (FieldStore Store, FieldChunkKey Key, FieldStoreSnapshot Snapshot) PopulatedStore()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Commit(store, batch);
        return (store, key, store.ExportSnapshot());
    }

    private static void AssertStoreUnchanged(FieldStore store, FieldChunkKey key, FieldStoreSnapshot before)
    {
        FieldStoreSnapshot after = store.ExportSnapshot();
        FieldTestSupport.AssertSnapshotsEquivalent(before, after);
        Assert.Equal(FieldTestSupport.Fixed(5), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(key));
        Assert.True(store.ValidateConsistency().IsSuccess);
    }
}
