using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Xunit;

namespace Gsr.Spatial.UnitTests;

public sealed class SpatialAnchorIndexTests
{
    [Fact]
    public void UpsertAnchor_Valid_StoresAnchorRetrievableByGetAnchor()
    {
        GridSpatialIndex index = SpatialTestSupport.Index3D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        SpatialAnchor anchor = SpatialTestSupport.Anchor(2, 3, 4, SpatialTestSupport.Frame3DId);

        Result<Unit> result = index.UpsertAnchor(target, anchor);

        Assert.True(result.IsSuccess);
        Result<SpatialAnchor> fetched = index.GetAnchor(target);
        Assert.True(fetched.IsSuccess);
        Assert.Equal(anchor, fetched.Value);
    }

    [Fact]
    public void UpsertAnchor_SameTargetNewCoordinate_OverwritesAnchorAndUpdatesQuery()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<Unit> update = index.UpsertAnchor(target, SpatialTestSupport.Anchor(10, 0));

        Assert.True(update.IsSuccess);
        Assert.Equal(SpatialTestSupport.Anchor(10, 0), index.GetAnchor(target).Value);
        Assert.Empty(index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 2)).Value);
        SpatialCandidate candidate = Assert.Single(
            index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(10, 0), 0)).Value);
        Assert.Equal(target, candidate.Target);
    }

    [Fact]
    public void UpsertAnchor_SameTargetDifferentFrame_MovesAnchorBetweenFrameIndexes()
    {
        GridSpatialIndex index = SpatialTestSupport.IndexWithFrames(
            SpatialTestSupport.Frame2D(),
            SpatialTestSupport.Frame3D());
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<Unit> moved = index.UpsertAnchor(
            target,
            SpatialTestSupport.Anchor(1, 0, 0, SpatialTestSupport.Frame3DId));

        Assert.True(moved.IsSuccess);
        Assert.Equal(SpatialTestSupport.Frame3DId, index.GetAnchor(target).Value.Frame);
        Assert.Empty(index.QueryRadius(SpatialTestSupport.Query(
            SpatialTestSupport.Coord(0, 0),
            10,
            frame: SpatialTestSupport.Frame2DId)).Value);
        Assert.Single(index.QueryRadius(SpatialTestSupport.Query(
            SpatialTestSupport.Coord(0, 0),
            10,
            frame: SpatialTestSupport.Frame3DId)).Value);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void UpsertAnchor_NullAnchor_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<Unit> result = index.UpsertAnchor(SpatialTestSupport.Ref(1), null);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidAnchor);
    }

    [Fact]
    public void UpsertAnchor_DefaultObjectRef_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<Unit> result = index.UpsertAnchor(default, SpatialTestSupport.Anchor(1, 0));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidTarget);
    }

    [Fact]
    public void UpsertAnchor_TargetInOtherWorld_ReturnsWrongWorld()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1, world: SpatialTestSupport.OtherWorld);

        Result<Unit> result = index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0));

        SpatialTestSupport.AssertFailure(result, ErrorCode.WrongWorld, SpatialErrorReasons.WorldMismatch);
    }

    [Fact]
    public void UpsertAnchor_UnregisteredFrame_ReturnsNotFound()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        SpatialAnchor anchor = SpatialTestSupport.Anchor(1, 0, frame: new SpatialFrameId("test.missing"));

        Result<Unit> result = index.UpsertAnchor(SpatialTestSupport.Ref(1), anchor);

        SpatialTestSupport.AssertFailure(result, ErrorCode.NotFound, SpatialErrorReasons.FrameNotRegistered);
    }

    [Fact]
    public void UpsertAnchor_InvalidAnchorFrameId_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        SpatialAnchor anchor = SpatialTestSupport.Anchor(1, 0, frame: new SpatialFrameId("bad frame"));

        Result<Unit> result = index.UpsertAnchor(SpatialTestSupport.Ref(1), anchor);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void UpsertAnchor_2DAnchorWithNonZeroZ_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<Unit> result = index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0, 1));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidCoordinate);
        SpatialTestSupport.AssertFailure(
            index.GetAnchor(SpatialTestSupport.Ref(1)),
            ErrorCode.NotFound,
            SpatialErrorReasons.AnchorNotFound);
    }

    [Fact]
    public void UpsertAnchor_3DAnchorWithZCoordinate_Succeeds()
    {
        GridSpatialIndex index = SpatialTestSupport.Index3D();

        Result<Unit> result = index.UpsertAnchor(
            SpatialTestSupport.Ref(1),
            SpatialTestSupport.Anchor(1, 0, 5, SpatialTestSupport.Frame3DId));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void UpsertAnchor_WhitelistDisallowedKind_ReturnsDomainRejected()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D([SpatialTestSupport.PlotKind]);
        ObjectRef target = SpatialTestSupport.Ref(1, SpatialTestSupport.UnitKind);

        Result<Unit> result = index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0));

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.DomainRejected,
            SpatialErrorReasons.TargetKindNotAllowed);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void UpsertAnchor_WhitelistAllowedKind_Succeeds()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D([SpatialTestSupport.PlotKind]);

        Result<Unit> result = index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void UpsertAnchor_EmptyWhitelist_RejectsEveryKind()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D([]);

        Result<Unit> result = index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0));

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.DomainRejected,
            SpatialErrorReasons.TargetKindNotAllowed);
    }

    [Fact]
    public void UpsertAnchor_FailedUpdate_LeavesPreviousAnchorUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<Unit> failed = index.UpsertAnchor(target, SpatialTestSupport.Anchor(2, 0, 5));

        Assert.False(failed.IsSuccess);
        Assert.Equal(SpatialTestSupport.Anchor(1, 0), index.GetAnchor(target).Value);
        Assert.Single(index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(1, 0), 0)).Value);
    }

    [Fact]
    public void UpdateAnchor_ExistingTarget_ReplacesAnchor()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<Unit> result = index.UpdateAnchor(target, SpatialTestSupport.Anchor(5, 0));

        Assert.True(result.IsSuccess);
        Assert.Equal(SpatialTestSupport.Anchor(5, 0), index.GetAnchor(target).Value);
    }

    [Fact]
    public void UpdateAnchor_MissingTarget_InsertsAnchor()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);

        Result<Unit> result = index.UpdateAnchor(target, SpatialTestSupport.Anchor(5, 0));

        Assert.True(result.IsSuccess);
        Assert.True(index.GetAnchor(target).IsSuccess);
    }

    [Fact]
    public void RemoveAnchor_Existing_RemovesAnchorFromLookupAndQuery()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<Unit> result = index.RemoveAnchor(target);

        Assert.True(result.IsSuccess);
        SpatialTestSupport.AssertFailure(
            index.GetAnchor(target),
            ErrorCode.NotFound,
            SpatialErrorReasons.AnchorNotFound);
        Assert.Empty(index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10)).Value);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveAnchor_MissingValidTarget_ReturnsSuccess()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<Unit> result = index.RemoveAnchor(SpatialTestSupport.Ref(99));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void RemoveAnchor_RemovedTwice_BothCallsSucceed()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.RemoveAnchor(target).IsSuccess);

        Result<Unit> second = index.RemoveAnchor(target);

        Assert.True(second.IsSuccess);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveAnchor_InvalidTarget_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<Unit> result = index.RemoveAnchor(default);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidTarget);
    }

    [Fact]
    public void RemoveAnchor_TargetInOtherWorld_ReturnsWrongWorld()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1, world: SpatialTestSupport.OtherWorld);

        Result<Unit> result = index.RemoveAnchor(target);

        SpatialTestSupport.AssertFailure(result, ErrorCode.WrongWorld, SpatialErrorReasons.WorldMismatch);
    }

    [Fact]
    public void RemoveAnchor_OneOfMany_LeavesOtherAnchorsQueryable()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef first = SpatialTestSupport.Ref(1);
        ObjectRef second = SpatialTestSupport.Ref(2);
        Assert.True(index.UpsertAnchor(first, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(second, SpatialTestSupport.Anchor(2, 0)).IsSuccess);

        Assert.True(index.RemoveAnchor(first).IsSuccess);

        SpatialCandidate candidate = Assert.Single(
            index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10)).Value);
        Assert.Equal(second, candidate.Target);
    }

    [Fact]
    public void GetAnchor_UnknownValidTarget_ReturnsNotFound()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<SpatialAnchor> result = index.GetAnchor(SpatialTestSupport.Ref(42));

        SpatialTestSupport.AssertFailure(result, ErrorCode.NotFound, SpatialErrorReasons.AnchorNotFound);
    }

    [Fact]
    public void GetAnchor_InvalidTarget_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<SpatialAnchor> result = index.GetAnchor(default);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidTarget);
    }

    [Fact]
    public void GetAnchor_TargetInOtherWorld_ReturnsWrongWorld()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1, world: SpatialTestSupport.OtherWorld);

        Result<SpatialAnchor> result = index.GetAnchor(target);

        SpatialTestSupport.AssertFailure(result, ErrorCode.WrongWorld, SpatialErrorReasons.WorldMismatch);
    }

    [Fact]
    public void ValidateIndexConsistency_AfterMixedUpdates_ReturnsSuccess()
    {
        GridSpatialIndex index = SpatialTestSupport.IndexWithFrames(
            SpatialTestSupport.Frame2D(),
            SpatialTestSupport.Frame3D());
        ObjectRef first = SpatialTestSupport.Ref(1);
        ObjectRef second = SpatialTestSupport.Ref(2);
        Assert.True(index.UpsertAnchor(first, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(second, SpatialTestSupport.Anchor(2, 3, 4, SpatialTestSupport.Frame3DId)).IsSuccess);
        Assert.True(index.UpsertAnchor(first, SpatialTestSupport.Anchor(5, 6, 7, SpatialTestSupport.Frame3DId)).IsSuccess);
        Assert.True(index.RemoveAnchor(second).IsSuccess);

        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }
}
