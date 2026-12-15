using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldContractTests
{
    [Theory]
    [InlineData("soil.fertility")]
    [InlineData("a")]
    [InlineData("field_1-2.3")]
    [InlineData("A.Z")]
    public void FieldId_IsValid_CanonicalIdentifier_True(string value)
    {
        Assert.True(new FieldId(value).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData("bad space")]
    [InlineData("bad/slash")]
    [InlineData("bad:colon")]
    public void FieldId_IsValid_InvalidIdentifier_False(string value)
    {
        Assert.False(new FieldId(value).IsValid);
    }

    [Fact]
    public void FieldId_Create_InvalidIdentifier_ReturnsInvalidArgument()
    {
        Result<FieldId> result = FieldId.Create("bad id");

        FieldTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidFieldId);
    }

    [Fact]
    public void FieldId_Create_ValidIdentifier_ReturnsFieldId()
    {
        Result<FieldId> result = FieldId.Create("soil.fertility");

        Assert.True(result.IsSuccess);
        Assert.Equal(new FieldId("soil.fertility"), result.Value);
    }

    [Fact]
    public void FieldId_CompareTo_MixedCase_IsOrdinal()
    {
        FieldId upper = new("B");
        FieldId lower = new("a");

        Assert.True(upper.CompareTo(lower) < 0);
        Assert.True(lower.CompareTo(upper) > 0);
        Assert.Equal(0, lower.CompareTo(new FieldId("a")));
    }

    [Fact]
    public void FieldChunkKey_CompareTo_SameField_OrdersCoordinatesLexicographically()
    {
        FieldId field = new("field.a");
        FieldChunkKey[] keys =
        [
            new(field, 1, 0, 0),
            new(field, -1, 5, 0),
            new(field, -1, 2, 9),
            new(field, -1, 2, -3),
            new(field, 0, -1, 0),
        ];

        Array.Sort(keys, static (left, right) => left.CompareTo(right));

        Assert.Equal(
            [
                new FieldChunkKey(field, -1, 2, -3),
                new FieldChunkKey(field, -1, 2, 9),
                new FieldChunkKey(field, -1, 5, 0),
                new FieldChunkKey(field, 0, -1, 0),
                new FieldChunkKey(field, 1, 0, 0),
            ],
            keys);
    }

    [Fact]
    public void FieldChunkKey_CompareTo_DifferentFields_OrdersByOrdinalFieldId()
    {
        FieldChunkKey upperField = new(new FieldId("B"), -100, -100, -100);
        FieldChunkKey lowerField = new(new FieldId("a"), 100, 100, 100);

        Assert.True(upperField.CompareTo(lowerField) < 0);
    }

    [Fact]
    public void FieldNumericKind_Values_AreStableBytes()
    {
        Assert.Equal((byte)1, (byte)FieldNumericKind.Int32);
        Assert.Equal((byte)2, (byte)FieldNumericKind.Fixed64);
    }

    [Fact]
    public void FieldWriteBatch_BeginWrite_ExposesBoundCoordinatesVersionAndWriter()
    {
        FieldStore store = FieldTestSupport.DenseStore();
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 2, -3, 4);

        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: 7, writerId: "writer.x");

        Assert.Equal(key, batch.Chunk);
        Assert.Equal(7, batch.ExpectedVersion);
        Assert.Equal("writer.x", batch.WriterId);
    }

    [Fact]
    public void FieldStore_EnumerateFields_MultipleRegistrations_ReturnsOrdinalOrderedReadOnlyCopy()
    {
        FieldStore store = FieldTestSupport.Store(
            FieldTestSupport.Definition("field.z"),
            FieldTestSupport.Definition("field.a"),
            FieldTestSupport.Definition("field.M"));

        IReadOnlyList<FieldDefinition> fields = store.EnumerateFields();

        Assert.Equal(
            [new FieldId("field.M"), new FieldId("field.a"), new FieldId("field.z")],
            fields.Select(field => field.Id).ToArray());
        FieldTestSupport.AssertReadOnly(fields, FieldTestSupport.Definition("field.new"));
    }
}
