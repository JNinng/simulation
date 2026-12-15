using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Xunit;

namespace Gsr.Spatial.UnitTests;

internal static class SpatialTestSupport
{
    internal static readonly WorldId World = new(10, 20);
    internal static readonly WorldId OtherWorld = new(10, 21);
    internal static readonly ObjectKindId PlotKind = Kind("test.plot");
    internal static readonly ObjectKindId UnitKind = Kind("test.unit");
    internal static readonly SpatialFrameId Frame2DId = new("test.frame2d");
    internal static readonly SpatialFrameId Frame3DId = new("test.frame3d");
    internal static readonly SpatialFrameId OtherFrameId = new("test.frameother");

    internal static ObjectKindId Kind(string value)
    {
        Result<ObjectKindId> result = ObjectKindId.Create(value);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    internal static ObjectRef Ref(ulong low, ObjectKindId? kind = null, WorldId? world = null, ulong high = 3)
    {
        return RefStable(high, low, kind, world);
    }

    internal static ObjectRef RefStable(ulong high, ulong low, ObjectKindId? kind = null, WorldId? world = null)
    {
        Result<ObjectRef> result = ObjectRef.Create(
            world ?? World,
            kind ?? PlotKind,
            new StableId(high, low));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    internal static SpatialFrame Frame(
        SpatialFrameId id,
        SpatialDimension dimension = SpatialDimension.Two,
        string unitId = "meter",
        string axisConvention = "x-right-y-up",
        long quantizationScale = 100)
    {
        return new SpatialFrame(id, dimension, unitId, axisConvention, quantizationScale);
    }

    internal static SpatialFrame Frame2D(
        SpatialFrameId? id = null,
        string unitId = "meter",
        long quantizationScale = 100)
    {
        return Frame(id ?? Frame2DId, SpatialDimension.Two, unitId, "x-right-y-up", quantizationScale);
    }

    internal static SpatialFrame Frame3D(
        SpatialFrameId? id = null,
        string unitId = "meter",
        long quantizationScale = 100)
    {
        return Frame(id ?? Frame3DId, SpatialDimension.Three, unitId, "x-right-y-up-z-forward", quantizationScale);
    }

    internal static SpatialCoordinate Coord(long x, long y, long z = 0)
    {
        return new SpatialCoordinate(x, y, z);
    }

    internal static SpatialAnchor Anchor(long x, long y, long z = 0, SpatialFrameId? frame = null)
    {
        return new SpatialAnchor(frame ?? Frame2DId, new SpatialCoordinate(x, y, z));
    }

    internal static SpatialQuery Query(
        SpatialCoordinate center,
        long radius,
        int maxResults = 10,
        ObjectKindId? kind = null,
        SpatialFrameId? frame = null)
    {
        return new SpatialQuery(frame ?? Frame2DId, center, radius, kind ?? PlotKind, maxResults);
    }

    internal static GridSpatialIndex Index2D(
        IReadOnlyList<ObjectKindId>? allowedKinds = null,
        ISpatialTargetPolicy? targetPolicy = null)
    {
        GridSpatialIndex index = new(World, allowedKinds, targetPolicy);
        Result<Unit> registered = index.RegisterFrame(Frame2D());
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        return index;
    }

    internal static GridSpatialIndex Index3D(
        IReadOnlyList<ObjectKindId>? allowedKinds = null,
        ISpatialTargetPolicy? targetPolicy = null)
    {
        GridSpatialIndex index = new(World, allowedKinds, targetPolicy);
        Result<Unit> registered = index.RegisterFrame(Frame3D());
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        return index;
    }

    internal static GridSpatialIndex IndexWithFrames(params SpatialFrame[] frames)
    {
        GridSpatialIndex index = new(World);
        foreach (SpatialFrame frame in frames)
        {
            Result<Unit> registered = index.RegisterFrame(frame);
            if (!registered.IsSuccess)
            {
                throw new InvalidOperationException(registered.Error.Message);
            }
        }

        return index;
    }

    internal static GsrError AssertFailure<T>(Result<T> result, ErrorCode expectedCode, string expectedReason)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedCode, result.Error.Code);
        Assert.Equal(expectedReason, result.Error.Message);
        return result.Error;
    }

    internal static void AssertSnapshotsEquivalent(SpatialIndexSnapshot expected, SpatialIndexSnapshot actual)
    {
        Assert.Equal(expected.Schema, actual.Schema);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.World, actual.World);
        Assert.Equal(expected.Frames, actual.Frames);
        Assert.Equal(
            expected.Anchors.Select(entry => (entry.Target, entry.Anchor)),
            actual.Anchors.Select(entry => (entry.Target, entry.Anchor)));
    }
}

internal sealed class StubSpatialTargetPolicy : ISpatialTargetPolicy
{
    private readonly Dictionary<ObjectRef, Result<SpatialTargetStatus>> _results = new();

    public int CallCount { get; private set; }

    public List<ObjectRef> Calls { get; } = new();

    public void SetState(ObjectRef target, SpatialTargetState state)
    {
        _results[target] = Result<SpatialTargetStatus>.Success(new SpatialTargetStatus(target, state));
    }

    public void SetFailure(ObjectRef target, ErrorCode code, string message)
    {
        _results[target] = Result<SpatialTargetStatus>.Failure(new GsrError(code, message));
    }

    public void SetStatus(ObjectRef target, SpatialTargetStatus status)
    {
        _results[target] = Result<SpatialTargetStatus>.Success(status);
    }

    public Result<SpatialTargetStatus> ValidateTarget(ObjectRef target)
    {
        CallCount++;
        Calls.Add(target);
        if (_results.TryGetValue(target, out Result<SpatialTargetStatus> result))
        {
            return result;
        }

        return Result<SpatialTargetStatus>.Success(new SpatialTargetStatus(target, SpatialTargetState.Alive));
    }
}
