using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldCoordinateTests
{
    [Fact]
    public void Read_NegativeAndPositiveCells_MapWithFloorDivisionAcrossChunkBoundary()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);
        using FieldWriteBatch negativeChunk = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", -1, 0, 0));
        FieldTestSupport.Set(negativeChunk, 3, 0, 0, FieldTestSupport.Fixed(7));
        FieldTestSupport.Set(negativeChunk, 0, 0, 0, FieldTestSupport.Fixed(11));
        using FieldWriteBatch zeroChunk = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", 0, 0, 0));
        FieldTestSupport.Set(zeroChunk, 0, 0, 0, FieldTestSupport.Fixed(8));
        FieldTestSupport.Set(zeroChunk, 3, 0, 0, FieldTestSupport.Fixed(14));
        FieldTestSupport.CommitAll(store, negativeChunk, zeroChunk);

        Assert.Equal(FieldTestSupport.Fixed(7), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(11), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -4, 0, 0));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -5, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(8), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(14), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 3, 0, 0));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 4, 0, 0));
    }

    [Fact]
    public void Read_NegativeYAndZChunks_MapLocalCoordinatesToGlobalCoordinates()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);
        using FieldWriteBatch batch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", 1, -1, -2));
        FieldTestSupport.Set(batch, 1, 3, 2, FieldTestSupport.Fixed(21));
        FieldTestSupport.Commit(store, batch);

        Fixed64 value = FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 5, -1, -6);

        Assert.Equal(FieldTestSupport.Fixed(21), value);
        Assert.Equal(
            Fixed64.Zero,
            FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 5, -1, -5));
    }

    [Fact]
    public void Read_Int32ExtremeCoordinates_MapWithoutOverflow()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 10);
        using FieldWriteBatch minBatch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", -214748365, -214748365, -214748365));
        FieldTestSupport.Set(minBatch, 2, 2, 2, FieldTestSupport.Fixed(3));
        using FieldWriteBatch maxBatch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", 214748364, 214748364, 214748364));
        FieldTestSupport.Set(maxBatch, 7, 7, 7, FieldTestSupport.Fixed(4));
        FieldTestSupport.CommitAll(store, minBatch, maxBatch);

        Assert.Equal(
            FieldTestSupport.Fixed(3),
            FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, int.MinValue, int.MinValue, int.MinValue));
        Assert.Equal(
            FieldTestSupport.Fixed(4),
            FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, int.MaxValue, int.MaxValue, int.MaxValue));
        Assert.Equal(
            Fixed64.Zero,
            FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, int.MinValue + 1, int.MinValue, int.MinValue));
    }

    [Fact]
    public void Read_ExtremeCoordinateNeighborInSameChunk_ReturnsZeroWhenUnwritten()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 10);
        using FieldWriteBatch batch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", -214748365, 0, 0));
        FieldTestSupport.Set(batch, 2, 0, 0, FieldTestSupport.Fixed(3));
        FieldTestSupport.Commit(store, batch);

        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, int.MinValue + 1, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(3), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, int.MinValue, 0, 0));
    }

    [Fact]
    public void Read_UnwrittenCellsAtInt32Extremes_ReturnZero()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);
        int[] coordinates = [int.MinValue, int.MaxValue];

        foreach (int x in coordinates)
        {
            foreach (int y in coordinates)
            {
                foreach (int z in coordinates)
                {
                    Result<Fixed64> result = store.Read(FieldTestSupport.DenseFieldId, x, y, z);
                    Assert.True(result.IsSuccess);
                    Assert.Equal(Fixed64.Zero, result.Value);
                }
            }
        }
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(4, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 4, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, 4)]
    public void SetValue_LocalCoordinateOutOfRange_ReturnsInvalidArgument(int localX, int localY, int localZ)
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);
        using FieldWriteBatch batch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", 0, 0, 0));

        Result<Unit> result = batch.SetValue(localX, localY, localZ, FieldTestSupport.Fixed(1));

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidLocalCoordinate);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(4, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 4, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, 4)]
    public void AddDelta_LocalCoordinateOutOfRange_ReturnsInvalidArgument(int localX, int localY, int localZ)
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);
        using FieldWriteBatch batch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", 0, 0, 0));

        Result<Unit> result = batch.AddDelta(localX, localY, localZ, FieldTestSupport.Fixed(1));

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidLocalCoordinate);
    }

    [Fact]
    public void SetValue_LocalCoordinateOutOfRange_DoesNotRecordOperationChange()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);
        using FieldWriteBatch batch = FieldTestSupport.Begin(
            store,
            FieldTestSupport.Key("field.dense", 0, 0, 0));
        Assert.False(batch.SetValue(99, 0, 0, FieldTestSupport.Fixed(9)).IsSuccess);

        FieldTestSupport.Commit(store, batch);

        Assert.Equal(1, store.GetChunkVersion(FieldTestSupport.Key("field.dense", 0, 0, 0)));
        Assert.Empty(Assert.Single(store.ExportSnapshot().Chunks).Cells);
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }
}
