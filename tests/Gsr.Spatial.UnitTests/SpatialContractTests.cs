using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Spatial.UnitTests;

public sealed class SpatialContractTests
{
    [Theory]
    [InlineData(SpatialDimension.Two, 2)]
    [InlineData(SpatialDimension.Three, 3)]
    public void SpatialDimension_DefinedValue_MatchesContractNumber(SpatialDimension dimension, int expected)
    {
        Assert.Equal(expected, (int)dimension);
    }

    [Fact]
    public void SpatialFrameId_CreateValidIdentifier_ReturnsSameValue()
    {
        Result<SpatialFrameId> result = SpatialFrameId.Create("test.frame-1_a");

        Assert.True(result.IsSuccess);
        Assert.Equal(new SpatialFrameId("test.frame-1_a"), result.Value);
        Assert.True(result.Value.IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" frame")]
    [InlineData("frame ")]
    [InlineData("frame/1")]
    [InlineData("框架")]
    public void SpatialFrameId_CreateInvalidIdentifier_ReturnsInvalidArgument(string? value)
    {
        Result<SpatialFrameId> result = SpatialFrameId.Create(value);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void SpatialFrameId_CreateOverlongIdentifier_ReturnsInvalidArgument()
    {
        string value = new('a', 129);

        Result<SpatialFrameId> result = SpatialFrameId.Create(value);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void SpatialFrameId_CompareTo_DiffersByOrdinalCase()
    {
        SpatialFrameId upper = new("B");
        SpatialFrameId lower = new("a");

        Assert.True(upper.CompareTo(lower) < 0);
        Assert.True(lower.CompareTo(upper) > 0);
        Assert.Equal(0, lower.CompareTo(new SpatialFrameId("a")));
    }

    [Fact]
    public void SpatialFrameId_DefaultValue_IsInvalid()
    {
        Assert.False(default(SpatialFrameId).IsValid);
    }

    [Fact]
    public void SpatialFrame_ValidateValidFrame_ReturnsSuccess()
    {
        SpatialFrame frame = SpatialTestSupport.Frame2D();

        Result<Unit> result = frame.Validate();

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(SpatialDimension.Two)]
    [InlineData(SpatialDimension.Three)]
    public void SpatialFrame_ValidateSupportedDimensions_ReturnsSuccess(SpatialDimension dimension)
    {
        SpatialFrame frame = SpatialTestSupport.Frame(
            SpatialTestSupport.Frame2DId,
            dimension,
            axisConvention: "custom-axis");

        Assert.True(frame.Validate().IsSuccess);
    }

    [Fact]
    public void SpatialFrame_ValidateInvalidFrameId_ReturnsInvalidArgument()
    {
        SpatialFrame frame = new(new SpatialFrameId("bad frame"), SpatialDimension.Two, "meter", "xy", 1);

        SpatialTestSupport.AssertFailure(frame.Validate(), ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Theory]
    [InlineData((SpatialDimension)0)]
    [InlineData((SpatialDimension)1)]
    [InlineData((SpatialDimension)4)]
    public void SpatialFrame_ValidateUndefinedDimension_ReturnsInvalidArgument(SpatialDimension dimension)
    {
        SpatialFrame frame = SpatialTestSupport.Frame(SpatialTestSupport.Frame2DId, dimension);

        SpatialTestSupport.AssertFailure(frame.Validate(), ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrame);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" meter")]
    public void SpatialFrame_ValidateInvalidUnitId_ReturnsInvalidArgument(string? unitId)
    {
        SpatialFrame frame = SpatialTestSupport.Frame2D(unitId: unitId!);

        SpatialTestSupport.AssertFailure(frame.Validate(), ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrame);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("xy ")]
    public void SpatialFrame_ValidateInvalidAxisConvention_ReturnsInvalidArgument(string? axisConvention)
    {
        SpatialFrame frame = new(
            SpatialTestSupport.Frame2DId,
            SpatialDimension.Two,
            "meter",
            axisConvention!,
            100);

        SpatialTestSupport.AssertFailure(frame.Validate(), ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrame);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void SpatialFrame_ValidateNonPositiveQuantizationScale_ReturnsInvalidArgument(long scale)
    {
        SpatialFrame frame = SpatialTestSupport.Frame2D(quantizationScale: scale);

        SpatialTestSupport.AssertFailure(frame.Validate(), ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrame);
    }

    [Fact]
    public void SpatialIndexSnapshotContract_SchemaConstants_MatchContract()
    {
        Assert.Equal("gsr.spatial.index.snapshot", SpatialIndexSnapshotContract.SchemaIdValue);
        Assert.Equal(1, SpatialIndexSnapshotContract.SchemaVersion);
        Assert.Equal("gsr.spatial.index.snapshot", SpatialIndexSnapshotContract.Schema.Value);
    }
}
