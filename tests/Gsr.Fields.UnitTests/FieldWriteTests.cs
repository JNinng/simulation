using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldWriteTests
{
    [Fact]
    public void SetValue_AndAddDelta_SameCell_ApplyInRecordedOrder()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(2));
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(3));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(-1));
        FieldTestSupport.Add(batch, 1, 0, 0, FieldTestSupport.Fixed(9));

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(FieldTestSupport.Fixed(2), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(9), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 1, 0, 0));
    }

    [Fact]
    public void AddDelta_FractionalFixed64_AddsWithoutScaling()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        Fixed64 oneAndHalf = Fixed64.FromRaw(3L << 31);
        Fixed64 quarter = Fixed64.FromRaw(1L << 30);
        FieldTestSupport.Set(batch, 0, 0, 0, oneAndHalf);
        FieldTestSupport.Add(batch, 0, 0, 0, quarter);

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(
            Fixed64.FromRaw(7L << 30),
            FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Commit_SecondBatch_ReadsPreviousCommittedValueForDelta()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch first = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(first, 0, 0, 0, FieldTestSupport.Fixed(10));
        FieldTestSupport.Commit(store, first);
        using FieldWriteBatch second = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(second, 0, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(2));
        FieldTestSupport.Commit(store, second);

        Assert.Equal(FieldTestSupport.Fixed(2), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(2, store.GetChunkVersion(key));
    }

    [Fact]
    public void SetValue_RangeBoundaries_AcceptsMinimumAndMaximum()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: -100, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(-100));
        FieldTestSupport.Set(batch, 1, 0, 0, FieldTestSupport.Fixed(100));

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(FieldTestSupport.Fixed(-100), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(100), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 1, 0, 0));
    }

    [Fact]
    public void AddDelta_ToInclusiveBoundary_AcceptsResult()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: -100, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Fixed(99));
        FieldTestSupport.Set(setup, 1, 0, 0, FieldTestSupport.Fixed(-99));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(1));
        FieldTestSupport.Add(batch, 1, 0, 0, FieldTestSupport.Fixed(-1));

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(FieldTestSupport.Fixed(100), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(-100), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 1, 0, 0));
    }

    [Fact]
    public void Commit_AddDeltaBeyondMaximum_ReturnsDomainRejectedAndChangesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: -100, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Fixed(100));
        FieldTestSupport.Commit(store, setup);
        store.ClearDirtyTracking();
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(FieldTestSupport.Fixed(100), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(key));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void Commit_AddDeltaBelowMinimum_ReturnsDomainRejectedAndChangesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: -100, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Fixed(-100));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(-1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(FieldTestSupport.Fixed(-100), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(key));
    }

    [Fact]
    public void SetValue_OutOfRange_AcceptedIntoBatchButRejectedAtCommit()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);

        Result<Unit> append = batch.SetValue(0, 0, 0, FieldTestSupport.Fixed(11));
        Result<Unit> commit = store.Commit(batch);

        Assert.True(append.IsSuccess);
        FieldTestSupport.AssertUnitFailure(commit, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void Commit_IntermediateValueOutOfRange_RejectsAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(8));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(5));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Commit_FinalInRangeButIntermediateOutOfRange_RejectsAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(8));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(-8));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Commit_BatchWithValidCellThenInvalidCell_RejectsAndWritesNeither()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(3));
        FieldTestSupport.Add(batch, 1, 0, 0, FieldTestSupport.Fixed(20));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 1, 0, 0));
        Assert.Equal(0, store.GetChunkVersion(key));
    }

    [Fact]
    public void Commit_Fixed64AddOverflow_ReturnsDomainRejectedValueOverflow()
    {
        FieldStore store = FieldTestSupport.Store(
            FieldTestSupport.RawDefinition("field.raw", long.MinValue, long.MaxValue));
        var fieldId = new FieldId("field.raw");
        FieldChunkKey key = FieldTestSupport.Key("field.raw", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Raw(long.MaxValue));
        FieldTestSupport.Set(setup, 1, 0, 0, FieldTestSupport.Raw(long.MinValue));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Raw(1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOverflow);
        Assert.Equal(FieldTestSupport.Raw(long.MaxValue), FieldTestSupport.ReadValue(store, fieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Raw(long.MinValue), FieldTestSupport.ReadValue(store, fieldId, 1, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(key));
    }

    [Fact]
    public void Commit_Fixed64NegativeAddOverflow_ReturnsDomainRejectedValueOverflow()
    {
        FieldStore store = FieldTestSupport.Store(
            FieldTestSupport.RawDefinition("field.raw", long.MinValue, long.MaxValue));
        FieldChunkKey key = FieldTestSupport.Key("field.raw", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Raw(long.MinValue));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Raw(-1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOverflow);
        Assert.Equal(FieldTestSupport.Raw(long.MinValue), FieldTestSupport.ReadValue(store, new FieldId("field.raw"), 0, 0, 0));
    }

    [Fact]
    public void SetValue_Int32Field_IntegerValue_RoundTripsAsFixed64()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Int32Definition());
        FieldChunkKey key = FieldTestSupport.Key("field.int32", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(7));

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(
            FieldTestSupport.Fixed(12),
            FieldTestSupport.ReadValue(store, FieldTestSupport.Int32FieldId, 0, 0, 0));
    }

    [Fact]
    public void SetValue_Int32Field_NonInteger_ReturnsValidationFailedImmediately()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Int32Definition());
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, FieldTestSupport.Key("field.int32", 0, 0, 0));

        Result<Unit> result = batch.SetValue(0, 0, 0, FieldTestSupport.Raw(1));

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.NonIntegerValue);
    }

    [Fact]
    public void AddDelta_Int32Field_NonInteger_ReturnsValidationFailedImmediately()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Int32Definition());
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, FieldTestSupport.Key("field.int32", 0, 0, 0));

        Result<Unit> result = batch.AddDelta(0, 0, 0, FieldTestSupport.Raw(1));

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.NonIntegerValue);
    }

    [Fact]
    public void Commit_Int32Field_ResultOutOfRange_ReturnsDomainRejectedValueOutOfRange()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Int32Definition(minimum: 0, maximum: 1000));
        FieldChunkKey key = FieldTestSupport.Key("field.int32", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Fixed(1000));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(FieldTestSupport.Fixed(1000), FieldTestSupport.ReadValue(store, FieldTestSupport.Int32FieldId, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(key));
    }

    [Fact]
    public void Commit_Int32Field_PositiveOverflow_ReturnsDomainRejectedValueOverflow()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Definition(
            "field.int32",
            FieldNumericKind.Int32,
            edgeLength: 4,
            sparse: false,
            minimum: 0,
            maximum: int.MaxValue));
        FieldChunkKey key = FieldTestSupport.Key("field.int32", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, Fixed64.FromInt64(int.MaxValue));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, Fixed64.FromInt64(1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOverflow);
        Assert.Equal(
            Fixed64.FromInt64(int.MaxValue),
            FieldTestSupport.ReadValue(store, FieldTestSupport.Int32FieldId, 0, 0, 0));
    }

    [Fact]
    public void Commit_Int32Field_NegativeOverflow_ReturnsDomainRejectedValueOverflow()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Definition(
            "field.int32",
            FieldNumericKind.Int32,
            edgeLength: 4,
            sparse: false,
            minimum: int.MinValue,
            maximum: 0));
        FieldChunkKey key = FieldTestSupport.Key("field.int32", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, Fixed64.FromInt64(int.MinValue));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(-1));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOverflow);
        Assert.Equal(
            Fixed64.FromInt64(int.MinValue),
            FieldTestSupport.ReadValue(store, FieldTestSupport.Int32FieldId, 0, 0, 0));
    }

    [Fact]
    public void SetValue_Int32Field_OutOfRangeInteger_AcceptedIntoBatchButRejectedAtCommit()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Int32Definition(minimum: 0, maximum: 10));
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, FieldTestSupport.Key("field.int32", 0, 0, 0));

        Result<Unit> append = batch.SetValue(0, 0, 0, FieldTestSupport.Fixed(11));
        Result<Unit> commit = store.Commit(batch);

        Assert.True(append.IsSuccess);
        FieldTestSupport.AssertUnitFailure(commit, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
    }

    [Fact]
    public void Read_UnwrittenCellInFieldWithPositiveMinimum_ReturnsZero()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 10, maximum: 20);

        Result<Fixed64> result = store.Read(FieldTestSupport.DenseFieldId, 0, 0, 0);

        Assert.True(result.IsSuccess);
        Assert.Equal(Fixed64.Zero, result.Value);
        Assert.Equal(0, store.GetChunkVersion(FieldTestSupport.Key("field.dense", 0, 0, 0)));
    }

    [Fact]
    public void SparseChunk_SetNonZero_StoresCellAndSnapshotRepresentsIt()
    {
        FieldStore store = FieldTestSupport.SparseStore(minimum: -10, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.sparse", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 1, 2, 3, FieldTestSupport.Fixed(5));

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(FieldTestSupport.Fixed(5), FieldTestSupport.ReadValue(store, FieldTestSupport.SparseFieldId, 1, 2, 3));
        FieldChunkSnapshot chunk = Assert.Single(store.ExportSnapshot().Chunks);
        Assert.True(chunk.IsSparse);
        Assert.Equal(1, chunk.Version);
        Assert.Equal([new FieldCellSnapshot(1, 2, 3, FieldTestSupport.Fixed(5))], chunk.Cells.ToArray());
    }

    [Fact]
    public void SparseChunk_AddDeltaToZero_ClearsStoredCell()
    {
        FieldStore store = FieldTestSupport.SparseStore(minimum: -10, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.sparse", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 2, 1, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Add(batch, 2, 1, 0, FieldTestSupport.Fixed(-5));

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.SparseFieldId, 2, 1, 0));
        FieldChunkSnapshot chunk = Assert.Single(store.ExportSnapshot().Chunks);
        Assert.Equal(2, chunk.Version);
        Assert.True(chunk.IsSparse);
        Assert.Empty(chunk.Cells);
    }

    [Fact]
    public void SparseChunk_SetZeroAfterNonZero_ClearsStoredCell()
    {
        FieldStore store = FieldTestSupport.SparseStore(minimum: -10, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.sparse", 0, 0, 0);
        using FieldWriteBatch setup = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(setup, 0, 0, 0, FieldTestSupport.Fixed(4));
        FieldTestSupport.Commit(store, setup);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 1);
        FieldTestSupport.Set(batch, 0, 0, 0, Fixed64.Zero);

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.SparseFieldId, 0, 0, 0));
        Assert.Empty(Assert.Single(store.ExportSnapshot().Chunks).Cells);
        Assert.Equal(2, store.GetChunkVersion(key));
    }

    [Fact]
    public void SparseChunk_ZeroFinalFromUnwrittenCell_StoresNoCell()
    {
        FieldStore store = FieldTestSupport.SparseStore(minimum: -10, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.sparse", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(-5));
        FieldTestSupport.Set(batch, 1, 0, 0, Fixed64.Zero);

        FieldTestSupport.Commit(store, batch);

        FieldChunkSnapshot chunk = Assert.Single(store.ExportSnapshot().Chunks);
        Assert.Equal(1, chunk.Version);
        Assert.Empty(chunk.Cells);
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.SparseFieldId, 0, 0, 0));
    }

    [Fact]
    public void DenseChunk_WriteZeroCells_ExportsNoCellAndReadsZero()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, Fixed64.Zero);
        FieldTestSupport.Set(batch, 1, 0, 0, FieldTestSupport.Fixed(5));
        FieldTestSupport.Set(batch, 1, 0, 0, Fixed64.Zero);

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 1, 0, 0));
        FieldChunkSnapshot chunk = Assert.Single(store.ExportSnapshot().Chunks);
        Assert.False(chunk.IsSparse);
        Assert.Empty(chunk.Cells);
    }

    [Fact]
    public void Commit_EmptyBatch_IncrementsVersionAndMarksChunkDirty()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(1, store.GetChunkVersion(key));
        Assert.Equal([key], store.GetDirtyChunks().ToArray());
        FieldChunkSnapshot chunk = Assert.Single(store.ExportSnapshot().Chunks);
        Assert.Equal(1, chunk.Version);
        Assert.Empty(chunk.Cells);
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Dispose_UncommittedBatch_AbortsAndRejectsFurtherOperations()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(9));

        batch.Dispose();

        FieldTestSupport.AssertUnitFailure(
            batch.AddDelta(0, 0, 0, FieldTestSupport.Fixed(1)),
            ErrorCode.InvalidState,
            FieldErrorReasons.BatchAlreadyClosed);
        FieldTestSupport.AssertUnitFailure(
            batch.SetValue(0, 0, 0, FieldTestSupport.Fixed(1)),
            ErrorCode.InvalidState,
            FieldErrorReasons.BatchAlreadyClosed);
        FieldTestSupport.AssertUnitFailure(
            store.Commit(batch),
            ErrorCode.InvalidState,
            FieldErrorReasons.BatchAlreadyClosed);
        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Empty(store.GetDirtyChunks());
        batch.Dispose();
    }

    [Fact]
    public void Commit_CommittedBatchAgain_ReturnsInvalidStateAndKeepsVersion()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(1));
        FieldTestSupport.Commit(store, batch);

        Result<Unit> secondCommit = store.Commit(batch);
        Result<Unit> append = batch.AddDelta(0, 0, 0, FieldTestSupport.Fixed(1));
        batch.Dispose();

        FieldTestSupport.AssertUnitFailure(secondCommit, ErrorCode.InvalidState, FieldErrorReasons.BatchAlreadyClosed);
        FieldTestSupport.AssertUnitFailure(append, ErrorCode.InvalidState, FieldErrorReasons.BatchAlreadyClosed);
        Assert.Equal(1, store.GetChunkVersion(key));
        Assert.Equal(FieldTestSupport.Fixed(1), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void Commit_NullBatch_ReturnsInvalidArgument()
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<Unit> result = store.Commit(null!);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidBatch);
    }

    [Fact]
    public void Commit_FailedBatch_CanStillBeDisposedWithoutThrowing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(11));
        Assert.False(store.Commit(batch).IsSuccess);

        batch.Dispose();

        Assert.Equal(0, store.GetChunkVersion(key));
    }
}
