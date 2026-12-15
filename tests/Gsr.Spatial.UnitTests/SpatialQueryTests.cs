using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Xunit;

namespace Gsr.Spatial.UnitTests;

public sealed class SpatialQueryTests
{
    [Fact]
    public void QueryRadius_2DFrame_UsesXYDistanceAndIgnoresZeroZ()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(3, 4)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 5));

        Assert.True(result.IsSuccess);
        SpatialCandidate candidate = Assert.Single(result.Value);
        Assert.Equal(target, candidate.Target);
        Assert.Equal((UInt128)25, candidate.DistanceSquaredQuantized);
    }

    [Fact]
    public void QueryRadius_2DFrameCenterWithNonZeroZ_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0, 1), 5));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidCoordinate);
    }

    [Fact]
    public void QueryRadius_3DFrame_UsesAllThreeAxes()
    {
        GridSpatialIndex index = SpatialTestSupport.Index3D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(
            target,
            SpatialTestSupport.Anchor(1, 2, 2, SpatialTestSupport.Frame3DId)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 3, frame: SpatialTestSupport.Frame3DId));

        Assert.True(result.IsSuccess);
        SpatialCandidate candidate = Assert.Single(result.Value);
        Assert.Equal(target, candidate.Target);
        Assert.Equal((UInt128)9, candidate.DistanceSquaredQuantized);
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(5, 1)]
    [InlineData(6, 1)]
    public void QueryRadius_DistanceSquaredBoundary_MatchesRadiusSquared(long radius, int expectedCount)
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(1),
            SpatialTestSupport.Anchor(3, 4)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), radius));

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedCount, result.Value.Count);
    }

    [Fact]
    public void QueryRadius_RadiusZero_ReturnsOnlyTargetsAtExactCenter()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef centerTarget = SpatialTestSupport.Ref(1);
        ObjectRef neighbor = SpatialTestSupport.Ref(2);
        Assert.True(index.UpsertAnchor(centerTarget, SpatialTestSupport.Anchor(0, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(neighbor, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 0));

        Assert.True(result.IsSuccess);
        SpatialCandidate candidate = Assert.Single(result.Value);
        Assert.Equal(centerTarget, candidate.Target);
        Assert.Equal((UInt128)0, candidate.DistanceSquaredQuantized);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(-100L)]
    [InlineData(long.MinValue)]
    public void QueryRadius_NegativeRadius_ReturnsInvalidArgument(long radius)
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), radius));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidRadius);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void QueryRadius_NonPositiveMaxResults_ReturnsInvalidArgument(int maxResults)
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, maxResults: maxResults));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidMaxResults);
    }

    [Theory]
    [InlineData(GridSpatialIndex.MaxAllowedResults + 1)]
    [InlineData(int.MaxValue)]
    public void QueryRadius_MaxResultsAboveProviderLimit_ReturnsBudgetExceeded(int maxResults)
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, maxResults: maxResults));

        SpatialTestSupport.AssertFailure(result, ErrorCode.BudgetExceeded, SpatialErrorReasons.MaxResultsExceeded);
    }

    [Fact]
    public void QueryRadius_MaxResultsAtProviderLimit_ReturnsSuccess()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(0, 0),
                10,
                maxResults: GridSpatialIndex.MaxAllowedResults));

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value);
    }

    [Fact]
    public void QueryRadius_MaxResultsTruncation_ReturnsNearestSortedPrefix()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        for (ulong indexValue = 1; indexValue <= 5; indexValue++)
        {
            Assert.True(index.UpsertAnchor(
                SpatialTestSupport.Ref(indexValue),
                SpatialTestSupport.Anchor((long)indexValue, 0)).IsSuccess);
        }

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 100, maxResults: 3));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [SpatialTestSupport.Ref(1), SpatialTestSupport.Ref(2), SpatialTestSupport.Ref(3)],
            result.Value.Select(candidate => candidate.Target).ToArray());
        Assert.Equal(
            [(UInt128)1, (UInt128)4, (UInt128)9],
            result.Value.Select(candidate => candidate.DistanceSquaredQuantized).ToArray());
    }

    [Fact]
    public void QueryRadius_UnsortedAnchors_OrdersByDistanceThenStableId()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef farther = SpatialTestSupport.Ref(30);
        ObjectRef tiedHigher = SpatialTestSupport.Ref(20);
        ObjectRef tiedLower = SpatialTestSupport.Ref(10);
        Assert.True(index.UpsertAnchor(farther, SpatialTestSupport.Anchor(5, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(tiedHigher, SpatialTestSupport.Anchor(2, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(tiedLower, SpatialTestSupport.Anchor(-2, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 100));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [tiedLower, tiedHigher, farther],
            result.Value.Select(candidate => candidate.Target).ToArray());
    }

    [Fact]
    public void QueryRadius_EqualDistance_OrdersByStableIdHighBeforeLow()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef highId = SpatialTestSupport.RefStable(2, 1);
        ObjectRef lowHighStableId = SpatialTestSupport.RefStable(1, 9);
        Assert.True(index.UpsertAnchor(highId, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(lowHighStableId, SpatialTestSupport.Anchor(0, 1)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [lowHighStableId, highId],
            result.Value.Select(candidate => candidate.Target).ToArray());
    }

    [Fact]
    public void QueryRadius_InsertionOrder_DoesNotChangeResult()
    {
        ObjectRef first = SpatialTestSupport.RefStable(1, 10);
        ObjectRef second = SpatialTestSupport.RefStable(1, 20);
        ObjectRef third = SpatialTestSupport.RefStable(2, 5);
        GridSpatialIndex forward = SpatialTestSupport.Index2D();
        GridSpatialIndex reverse = SpatialTestSupport.Index2D();
        Assert.True(forward.UpsertAnchor(first, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(forward.UpsertAnchor(second, SpatialTestSupport.Anchor(-1, 0)).IsSuccess);
        Assert.True(forward.UpsertAnchor(third, SpatialTestSupport.Anchor(0, 2)).IsSuccess);
        Assert.True(reverse.UpsertAnchor(third, SpatialTestSupport.Anchor(0, 2)).IsSuccess);
        Assert.True(reverse.UpsertAnchor(second, SpatialTestSupport.Anchor(-1, 0)).IsSuccess);
        Assert.True(reverse.UpsertAnchor(first, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        SpatialQuery query = SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10);

        Result<IReadOnlyList<SpatialCandidate>> forwardResult = forward.QueryRadius(query);
        Result<IReadOnlyList<SpatialCandidate>> reverseResult = reverse.QueryRadius(query);

        Assert.True(forwardResult.IsSuccess);
        Assert.True(reverseResult.IsSuccess);
        Assert.Equal(forwardResult.Value, reverseResult.Value);
    }

    [Fact]
    public void QueryRadius_TargetKindMismatch_SkipsOtherKinds()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef plot = SpatialTestSupport.Ref(1, SpatialTestSupport.PlotKind);
        ObjectRef unit = SpatialTestSupport.Ref(2, SpatialTestSupport.UnitKind);
        Assert.True(index.UpsertAnchor(plot, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(unit, SpatialTestSupport.Anchor(0, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> plots = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, kind: SpatialTestSupport.PlotKind));
        Result<IReadOnlyList<SpatialCandidate>> units = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, kind: SpatialTestSupport.UnitKind));

        Assert.True(plots.IsSuccess);
        Assert.Equal(plot, Assert.Single(plots.Value).Target);
        Assert.True(units.IsSuccess);
        Assert.Equal(unit, Assert.Single(units.Value).Target);
    }

    [Fact]
    public void QueryRadius_InvalidTargetKind_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, kind: default(ObjectKindId)));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidTargetKind);
    }

    [Fact]
    public void QueryRadius_InvalidFrameId_ReturnsInvalidArgument()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, frame: new SpatialFrameId("bad frame")));

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void QueryRadius_UnregisteredFrame_ReturnsNotFound()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(0, 0),
                10,
                frame: new SpatialFrameId("test.missing")));

        SpatialTestSupport.AssertFailure(result, ErrorCode.NotFound, SpatialErrorReasons.FrameNotRegistered);
    }

    [Fact]
    public void QueryRadius_AnchorsInOtherFrame_AreNotComparedOrReturned()
    {
        GridSpatialIndex index = SpatialTestSupport.IndexWithFrames(
            SpatialTestSupport.Frame2D(),
            SpatialTestSupport.Frame2D(SpatialTestSupport.OtherFrameId, unitId: "foot"));
        ObjectRef otherFrameTarget = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(
            otherFrameTarget,
            SpatialTestSupport.Anchor(
                long.MaxValue,
                long.MaxValue,
                frame: SpatialTestSupport.OtherFrameId)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(long.MinValue, long.MinValue),
                long.MaxValue,
                frame: SpatialTestSupport.Frame2DId));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public void QueryRadius_MultipleRegisteredFrames_ReturnsOnlyQueryFrameAnchors()
    {
        GridSpatialIndex index = SpatialTestSupport.IndexWithFrames(
            SpatialTestSupport.Frame2D(),
            SpatialTestSupport.Frame3D());
        ObjectRef flatTarget = SpatialTestSupport.Ref(1);
        ObjectRef spaceTarget = SpatialTestSupport.Ref(2);
        Assert.True(index.UpsertAnchor(flatTarget, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(
            spaceTarget,
            SpatialTestSupport.Anchor(1, 0, 0, SpatialTestSupport.Frame3DId)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> flatResult = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));
        Result<IReadOnlyList<SpatialCandidate>> spaceResult = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10, frame: SpatialTestSupport.Frame3DId));

        Assert.True(flatResult.IsSuccess);
        Assert.Equal(flatTarget, Assert.Single(flatResult.Value).Target);
        Assert.True(spaceResult.IsSuccess);
        Assert.Equal(spaceTarget, Assert.Single(spaceResult.Value).Target);
    }

    [Fact]
    public void QueryRadius_EmptyFrame_ReturnsEmptyList()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public void QueryRadius_NoMatchingKind_ReturnsEmptyReadOnlyList()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(0, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(0, 0),
                0,
                kind: SpatialTestSupport.UnitKind));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<SpatialCandidate>)result.Value).Add(new SpatialCandidate(SpatialTestSupport.Ref(2), 0)));
    }

    [Fact]
    public void QueryRadius_ReturnedList_IsSnapshotUnaffectedByLaterMutations()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef existing = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(existing, SpatialTestSupport.Anchor(5, 0)).IsSuccess);
        Result<IReadOnlyList<SpatialCandidate>> first = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));
        Assert.True(first.IsSuccess);

        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(2), SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        SpatialCandidate candidate = Assert.Single(first.Value);
        Assert.Equal(existing, candidate.Target);
        Assert.Equal(2, index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10)).Value.Count);
    }

    [Fact]
    public void QueryRadius_LargeSingleAxisDistance_ComputesUInt128WithoutLongOverflow()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(long.MaxValue, 0)).IsSuccess);
        UInt128 expected = (UInt128)long.MaxValue * (UInt128)long.MaxValue;

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), long.MaxValue));

        Assert.True(result.IsSuccess);
        SpatialCandidate candidate = Assert.Single(result.Value);
        Assert.Equal(expected, candidate.DistanceSquaredQuantized);
    }

    [Fact]
    public void QueryRadius_LargeThreeAxisDistance_ComputesExactUInt128()
    {
        GridSpatialIndex index = SpatialTestSupport.Index3D();
        ObjectRef target = SpatialTestSupport.Ref(1);
        long x = long.MaxValue - 1;
        Assert.True(index.UpsertAnchor(
            target,
            SpatialTestSupport.Anchor(x, 1, 1, SpatialTestSupport.Frame3DId)).IsSuccess);
        UInt128 expected = ((UInt128)x * (UInt128)x) + 1 + 1;

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(0, 0),
                long.MaxValue,
                frame: SpatialTestSupport.Frame3DId));

        Assert.True(result.IsSuccess);
        SpatialCandidate candidate = Assert.Single(result.Value);
        Assert.Equal(expected, candidate.DistanceSquaredQuantized);
    }

    [Fact]
    public void QueryRadius_CoordinateDifferenceBeyondSignedLongRange_ReturnsDistanceOverflow()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(1),
            SpatialTestSupport.Anchor(long.MaxValue, long.MaxValue)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(long.MinValue, long.MinValue),
                long.MaxValue));

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            SpatialErrorReasons.DistanceOverflow);
    }

    [Fact]
    public void QueryRadius_ThirdAxisOverflow_ReturnsDistanceOverflow()
    {
        GridSpatialIndex index = SpatialTestSupport.Index3D();
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(1),
            SpatialTestSupport.Anchor(long.MaxValue, 1, long.MaxValue, SpatialTestSupport.Frame3DId)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(
                SpatialTestSupport.Coord(long.MinValue, 0, long.MinValue),
                long.MaxValue,
                frame: SpatialTestSupport.Frame3DId));

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            SpatialErrorReasons.DistanceOverflow);
    }

    [Fact]
    public void QueryRadius_CoordinateDifferenceAtUInt64Max_DoesNotWrap()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(1),
            SpatialTestSupport.Anchor(long.MaxValue, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(long.MinValue, 0), long.MaxValue));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public void QueryRadius_NoTargetPolicy_ReturnsAllIndexedAnchors()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef first = SpatialTestSupport.Ref(1);
        ObjectRef second = SpatialTestSupport.Ref(2);
        Assert.True(index.UpsertAnchor(first, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(second, SpatialTestSupport.Anchor(2, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Count);
    }

    [Fact]
    public void QueryRadius_TargetPolicyMissingTarget_FiltersCandidate()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef alive = SpatialTestSupport.Ref(1);
        ObjectRef missing = SpatialTestSupport.Ref(2);
        Assert.True(index.UpsertAnchor(alive, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(missing, SpatialTestSupport.Anchor(2, 0)).IsSuccess);
        policy.SetState(missing, SpatialTargetState.Missing);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Equal(alive, Assert.Single(result.Value).Target);
    }

    [Fact]
    public void QueryRadius_TargetPolicyStaleTarget_FiltersCandidate()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef stale = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(stale, SpatialTestSupport.Anchor(0, 0)).IsSuccess);
        policy.SetState(stale, SpatialTargetState.Stale);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public void QueryRadius_TargetPolicyAliveTarget_IncludesCandidate()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(0, 0)).IsSuccess);
        policy.SetState(target, SpatialTargetState.Alive);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Equal(target, Assert.Single(result.Value).Target);
    }

    [Fact]
    public void QueryRadius_TargetPolicyFailure_PropagatesError()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(0, 0)).IsSuccess);
        policy.SetFailure(target, ErrorCode.ValidationFailed, "PolicyRejected");

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "PolicyRejected");
    }

    [Fact]
    public void QueryRadius_TargetPolicyMismatchedReference_ReturnsValidationFailed()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(0, 0)).IsSuccess);
        policy.SetStatus(target, new SpatialTargetStatus(SpatialTestSupport.Ref(99), SpatialTargetState.Alive));

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            SpatialErrorReasons.TargetPolicyMismatch);
    }

    [Fact]
    public void QueryRadius_TargetPolicyUndefinedState_ReturnsValidationFailed()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef target = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(0, 0)).IsSuccess);
        policy.SetStatus(target, new SpatialTargetStatus(target, (SpatialTargetState)99));

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            SpatialErrorReasons.TargetPolicyInvalidState);
    }

    [Fact]
    public void QueryRadius_TargetPolicyEvaluatesCandidatesInStableOrder()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex index = SpatialTestSupport.Index2D(targetPolicy: policy);
        ObjectRef high = SpatialTestSupport.Ref(30);
        ObjectRef low = SpatialTestSupport.Ref(10);
        ObjectRef middle = SpatialTestSupport.Ref(20);
        Assert.True(index.UpsertAnchor(high, SpatialTestSupport.Anchor(3, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(low, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(middle, SpatialTestSupport.Anchor(2, 0)).IsSuccess);

        Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));

        Assert.True(result.IsSuccess);
        Assert.Equal([low, middle, high], policy.Calls.ToArray());
        Assert.Equal(3, policy.CallCount);
    }
}
