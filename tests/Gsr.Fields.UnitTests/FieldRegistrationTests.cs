using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldRegistrationTests
{
    [Fact]
    public void RegisterField_ValidDefinition_SucceedsAndGetFieldReturnsSameDefinition()
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition();

        Result<Unit> registered = store.RegisterField(definition);
        Result<FieldDefinition> stored = store.GetField(definition.Id);

        Assert.True(registered.IsSuccess);
        Assert.True(stored.IsSuccess);
        Assert.Equal(definition, stored.Value);
    }

    [Fact]
    public void RegisterField_NullDefinition_ReturnsInvalidArgument()
    {
        FieldStore store = new();

        Result<Unit> result = store.RegisterField(null);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidFieldDefinition);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad/id")]
    public void RegisterField_InvalidFieldId_ReturnsValidationFailed(string fieldId)
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.Definition("placeholder") with
        {
            Id = new FieldId(fieldId),
        };

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidFieldId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" unit")]
    [InlineData("unit\n")]
    public void RegisterField_InvalidUnitId_ReturnsValidationFailed(string unitId)
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition() with
        {
            UnitId = unitId,
        };

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidFieldDefinition);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)3)]
    [InlineData((byte)255)]
    public void RegisterField_UndefinedNumericKind_ReturnsValidationFailed(byte rawKind)
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition() with
        {
            NumericKind = (FieldNumericKind)rawKind,
        };

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.UndefinedNumericKind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void RegisterField_NonPositiveCellSize_ReturnsValidationFailed(int cellSize)
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition() with
        {
            CellSizeQuantized = cellSize,
        };

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidCellSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(129)]
    [InlineData(int.MaxValue)]
    public void RegisterField_ChunkEdgeLengthOutOfRange_ReturnsValidationFailed(int edgeLength)
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition() with
        {
            ChunkEdgeLength = edgeLength,
        };

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidChunkEdgeLength);
    }

    [Fact]
    public void RegisterField_MaximumChunkEdgeLength_Registers()
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition(edgeLength: 128);

        Result<Unit> result = store.RegisterField(definition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void RegisterField_MinimumGreaterThanMaximum_ReturnsValidationFailed()
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition(minimum: 10, maximum: 5);

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidRange);
    }

    [Fact]
    public void RegisterField_MinimumEqualsMaximum_Registers()
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition(minimum: 5, maximum: 5);

        Result<Unit> result = store.RegisterField(definition);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(1L, 100L)]
    [InlineData(-1L, 100L)]
    public void RegisterField_Int32BoundsWithFraction_ReturnsValidationFailed(long minimumRaw, long maximumRaw)
    {
        FieldStore store = new();
        FieldDefinition definition = new(
            FieldTestSupport.Int32FieldId,
            "ppm",
            FieldNumericKind.Int32,
            1000,
            4,
            false,
            Fixed64.FromRaw(minimumRaw),
            Fixed64.FromRaw(maximumRaw * (1L << Fixed64.FractionalBits)));

        Result<Unit> result = store.RegisterField(definition);

        FieldTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.InvalidRange);
    }

    [Fact]
    public void RegisterField_Int32IntegerBounds_Registers()
    {
        FieldStore store = new();
        FieldDefinition definition = new(
            FieldTestSupport.Int32FieldId,
            "ppm",
            FieldNumericKind.Int32,
            1000,
            4,
            false,
            Fixed64.FromInt64(int.MinValue),
            Fixed64.FromInt64(int.MaxValue));

        Result<Unit> result = store.RegisterField(definition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void RegisterField_DuplicateFieldId_ReturnsDuplicateIdentityAndKeepsOriginal()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.DenseDefinition());
        FieldDefinition duplicate = FieldTestSupport.DenseDefinition(minimum: 1, maximum: 2);

        Result<Unit> result = store.RegisterField(duplicate);

        FieldTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.FieldAlreadyRegistered);
        Assert.Equal(FieldTestSupport.DenseDefinition(), store.GetField(FieldTestSupport.DenseFieldId).Value);
        Assert.Single(store.EnumerateFields());
    }

    [Fact]
    public void GetField_UnregisteredValidField_ReturnsNotFound()
    {
        FieldStore store = new();

        Result<FieldDefinition> result = store.GetField(FieldTestSupport.DenseFieldId);

        FieldTestSupport.AssertFailure(result, ErrorCode.NotFound, FieldErrorReasons.FieldNotRegistered);
    }

    [Fact]
    public void GetField_InvalidFieldId_ReturnsInvalidArgument()
    {
        FieldStore store = new();

        Result<FieldDefinition> result = store.GetField(new FieldId("bad id"));

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidFieldId);
    }

    [Fact]
    public void Read_UnregisteredField_ReturnsNotFound()
    {
        FieldStore store = new();

        Result<Fixed64> result = store.Read(FieldTestSupport.DenseFieldId, 0, 0, 0);

        FieldTestSupport.AssertFailure(result, ErrorCode.NotFound, FieldErrorReasons.FieldNotRegistered);
    }

    [Fact]
    public void Read_InvalidFieldId_ReturnsInvalidArgument()
    {
        FieldStore store = new();

        Result<Fixed64> result = store.Read(new FieldId("bad id"), 0, 0, 0);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidFieldId);
    }

    [Fact]
    public void BeginWrite_UnregisteredField_ReturnsNotFound()
    {
        FieldStore store = new();

        Result<FieldWriteBatch> result = store.BeginWrite(
            FieldTestSupport.Key("field.missing", 0, 0, 0),
            0,
            FieldTestSupport.DefaultWriter);

        FieldTestSupport.AssertFailure(result, ErrorCode.NotFound, FieldErrorReasons.FieldNotRegistered);
    }

    [Fact]
    public void BeginWrite_InvalidFieldId_ReturnsInvalidArgument()
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<FieldWriteBatch> result = store.BeginWrite(
            new FieldChunkKey(new FieldId("bad id"), 0, 0, 0),
            0,
            FieldTestSupport.DefaultWriter);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidFieldId);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void BeginWrite_NegativeExpectedVersion_ReturnsInvalidArgument(long expectedVersion)
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<FieldWriteBatch> result = store.BeginWrite(
            FieldTestSupport.Key("field.dense", 0, 0, 0),
            expectedVersion,
            FieldTestSupport.DefaultWriter);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" writer")]
    [InlineData("writer\ntail")]
    public void BeginWrite_InvalidWriterId_ReturnsInvalidArgument(string writerId)
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<FieldWriteBatch> result = store.BeginWrite(
            FieldTestSupport.Key("field.dense", 0, 0, 0),
            0,
            writerId);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidWriterId);
    }

    [Theory]
    [InlineData(536870912)]
    [InlineData(-536870913)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void BeginWrite_ChunkCoordinateOutsideInt32Reach_ReturnsInvalidArgument(int chunkCoordinate)
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4);

        Result<FieldWriteBatch> result = store.BeginWrite(
            new FieldChunkKey(FieldTestSupport.DenseFieldId, chunkCoordinate, 0, 0),
            0,
            FieldTestSupport.DefaultWriter);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidChunkCoordinate);
    }

    [Theory]
    [InlineData(214748365)]
    [InlineData(-214748366)]
    public void BeginWrite_ChunkCoordinateOutsideNonPowerOfTwoEdgeReach_ReturnsInvalidArgument(int chunkCoordinate)
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 10);

        Result<FieldWriteBatch> result = store.BeginWrite(
            new FieldChunkKey(FieldTestSupport.DenseFieldId, chunkCoordinate, 0, 0),
            2,
            FieldTestSupport.DefaultWriter);

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidChunkCoordinate);
    }

    [Fact]
    public void BeginWrite_DoesNotMaterializeChunkOrChangeVersionOrDirty()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);

        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 5);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(9));

        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Empty(store.GetDirtyChunks());
        Assert.Empty(store.ExportSnapshot().Chunks);
    }

    [Fact]
    public void GetChunkVersion_InvalidOrUnregisteredKey_ReturnsZero()
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Assert.Equal(0, store.GetChunkVersion(FieldTestSupport.Key("field.missing", 0, 0, 0)));
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(new FieldId("bad id"), 0, 0, 0)));
        Assert.Equal(0, store.GetChunkVersion(FieldTestSupport.Key("field.dense", 0, 0, 0)));
    }
}
