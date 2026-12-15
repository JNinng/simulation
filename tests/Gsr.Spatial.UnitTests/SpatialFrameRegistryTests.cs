using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Xunit;

namespace Gsr.Spatial.UnitTests;

public sealed class SpatialFrameRegistryTests
{
    [Fact]
    public void RegisterFrame_ValidFrame_StoresFrameRetrievableById()
    {
        GridSpatialIndex index = new(SpatialTestSupport.World);
        SpatialFrame frame = SpatialTestSupport.Frame3D();

        Result<Unit> registered = index.RegisterFrame(frame);

        Assert.True(registered.IsSuccess);
        Result<SpatialFrame> fetched = index.GetFrame(SpatialTestSupport.Frame3DId);
        Assert.True(fetched.IsSuccess);
        Assert.Equal(frame, fetched.Value);
    }

    [Fact]
    public void RegisterFrame_Null_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = new(SpatialTestSupport.World);

        Result<Unit> result = index.RegisterFrame(null);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrame);
    }

    [Fact]
    public void RegisterFrame_InvalidFrameMetadata_ReturnsInvalidArgumentAndDoesNotRegister()
    {
        GridSpatialIndex index = new(SpatialTestSupport.World);
        SpatialFrame invalid = SpatialTestSupport.Frame2D(quantizationScale: 0);

        Result<Unit> result = index.RegisterFrame(invalid);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrame);
        Assert.Empty(index.EnumerateFrames());
    }

    [Fact]
    public void RegisterFrame_SameIdDifferentDescriptor_ReturnsDuplicateIdentityAndKeepsOriginal()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        SpatialFrame conflicting = SpatialTestSupport.Frame3D(SpatialTestSupport.Frame2DId);

        Result<Unit> result = index.RegisterFrame(conflicting);

        SpatialTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, SpatialErrorReasons.FrameAlreadyRegistered);
        Assert.True(index.GetFrame(SpatialTestSupport.Frame2DId).IsSuccess);
        Assert.Equal(SpatialDimension.Two, index.GetFrame(SpatialTestSupport.Frame2DId).Value.Dimension);
    }

    [Fact]
    public void RegisterFrame_SameIdSameDescriptor_ReturnsDuplicateIdentity()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<Unit> result = index.RegisterFrame(SpatialTestSupport.Frame2D());

        SpatialTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, SpatialErrorReasons.FrameAlreadyRegistered);
        Assert.Single(index.EnumerateFrames());
    }

    [Fact]
    public void GetFrame_InvalidFrameId_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<SpatialFrame> result = index.GetFrame(new SpatialFrameId("bad frame"));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void GetFrame_DefaultFrameId_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<SpatialFrame> result = index.GetFrame(default);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void GetFrame_UnregisteredValidFrameId_ReturnsNotFound()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<SpatialFrame> result = index.GetFrame(new SpatialFrameId("test.missing"));

        SpatialTestSupport.AssertFailure(result, ErrorCode.NotFound, SpatialErrorReasons.FrameNotRegistered);
    }

    [Fact]
    public void EnumerateFrames_UnsortedRegistration_ReturnsOrdinalSortedReadOnlyList()
    {
        GridSpatialIndex index = new(SpatialTestSupport.World);
        Assert.True(index.RegisterFrame(SpatialTestSupport.Frame2D(id: new SpatialFrameId("z.frame"))).IsSuccess);
        Assert.True(index.RegisterFrame(SpatialTestSupport.Frame2D(id: new SpatialFrameId("B.frame"))).IsSuccess);
        Assert.True(index.RegisterFrame(SpatialTestSupport.Frame2D(id: new SpatialFrameId("a.frame"))).IsSuccess);

        IReadOnlyList<SpatialFrame> frames = index.EnumerateFrames();

        Assert.Equal(
            [new SpatialFrameId("B.frame"), new SpatialFrameId("a.frame"), new SpatialFrameId("z.frame")],
            frames.Select(frame => frame.Id).ToArray());
    }

    [Fact]
    public void EnumerateFrames_EmptyIndex_ReturnsEmptyList()
    {
        GridSpatialIndex index = new(SpatialTestSupport.World);

        IReadOnlyList<SpatialFrame> frames = index.EnumerateFrames();

        Assert.Empty(frames);
    }

    [Fact]
    public void EnumerateFrames_ReturnedCollection_CannotBeMutated()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        IReadOnlyList<SpatialFrame> frames = index.EnumerateFrames();

        Assert.Throws<NotSupportedException>(() => ((IList<SpatialFrame>)frames).Add(SpatialTestSupport.Frame3D()));
    }

    [Fact]
    public void GridSpatialIndex_EmptyWorld_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new GridSpatialIndex(default, null, null));
    }

    [Fact]
    public void GridSpatialIndex_InvalidAllowedKindConfiguration_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new GridSpatialIndex(
            SpatialTestSupport.World,
            [default(Gsr.Abstractions.Identity.ObjectKindId)],
            null));
    }

    [Fact]
    public void RegisterFrame_ConcurrentDuplicate_OnlyOneRegistrationSucceeds()
    {
        GridSpatialIndex index = new(SpatialTestSupport.World);
        const int Count = 16;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, i => results[i] = index.RegisterFrame(SpatialTestSupport.Frame2D()));

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.All(
            results.Where(result => !result.IsSuccess),
            result =>
            {
                Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
                Assert.Equal(SpatialErrorReasons.FrameAlreadyRegistered, result.Error.Message);
            });
        Assert.Single(index.EnumerateFrames());
    }
}
