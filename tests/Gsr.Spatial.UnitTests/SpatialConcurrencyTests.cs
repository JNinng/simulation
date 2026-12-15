using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Xunit;

namespace Gsr.Spatial.UnitTests;

public sealed class SpatialConcurrencyTests
{
    [Fact]
    public void UpsertAnchor_ConcurrentDistinctTargets_AllSucceedAndFinalQueryIsDeterministic()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        const int Count = 64;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, offset =>
        {
            results[offset] = index.UpsertAnchor(
                SpatialTestSupport.Ref((ulong)(offset + 1)),
                SpatialTestSupport.Anchor(Count - offset, 0));
        });

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Result<IReadOnlyList<SpatialCandidate>> query = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 1000, maxResults: Count));
        Assert.True(query.IsSuccess);
        Assert.Equal(Count, query.Value.Count);
        Assert.Equal(
            Enumerable.Range(1, Count).Select(value => (UInt128)(value * value)).ToArray(),
            query.Value.Select(candidate => candidate.DistanceSquaredQuantized).ToArray());
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void UpsertAnchor_ConcurrentSameTarget_AllSucceedAndIndexStaysConsistent()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        var target = SpatialTestSupport.Ref(1);
        const int Count = 32;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, offset =>
        {
            results[offset] = index.UpsertAnchor(target, SpatialTestSupport.Anchor(offset, offset));
        });

        Assert.All(results, result => Assert.True(result.IsSuccess));
        SpatialAnchor stored = index.GetAnchor(target).Value;
        Assert.Contains(stored.Coordinate.X, Enumerable.Range(0, Count).Select(value => (long)value));
        Result<IReadOnlyList<SpatialCandidate>> query = index.QueryRadius(
            SpatialTestSupport.Query(stored.Coordinate, 0));
        Assert.True(query.IsSuccess);
        Assert.Equal(target, Assert.Single(query.Value).Target);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void QueryRadius_ConcurrentWithUpdatesAndRemovals_ReturnsOrderedSnapshotEachTime()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        const int Count = 40;
        for (int offset = 0; offset < Count; offset++)
        {
            Assert.True(index.UpsertAnchor(
                SpatialTestSupport.Ref((ulong)(offset + 1)),
                SpatialTestSupport.Anchor(offset, 0)).IsSuccess);
        }

        Parallel.For(0, Count, offset =>
        {
            ulong low = (ulong)(offset + 1);
            var target = SpatialTestSupport.Ref(low);
            if (offset % 2 == 0)
            {
                Assert.True(index.RemoveAnchor(target).IsSuccess);
            }
            else
            {
                Assert.True(index.UpsertAnchor(target, SpatialTestSupport.Anchor(100 + offset, 0)).IsSuccess);
            }

            Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(
                SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 1000, maxResults: Count));
            Assert.True(result.IsSuccess);
            for (int position = 1; position < result.Value.Count; position++)
            {
                SpatialCandidate previous = result.Value[position - 1];
                SpatialCandidate current = result.Value[position];
                Assert.True(
                    previous.DistanceSquaredQuantized < current.DistanceSquaredQuantized ||
                    (previous.DistanceSquaredQuantized == current.DistanceSquaredQuantized &&
                     previous.Target.Id.CompareTo(current.Target.Id) < 0));
            }
        });

        Assert.True(index.ValidateIndexConsistency().IsSuccess);
        Result<IReadOnlyList<SpatialCandidate>> finalQuery = index.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 1000, maxResults: Count));
        Assert.True(finalQuery.IsSuccess);
        Assert.Equal(Count / 2, finalQuery.Value.Count);
        Assert.All(finalQuery.Value, candidate => Assert.Equal(0UL, candidate.Target.Id.Low % 2));
    }

    [Fact]
    public void QueryRadius_ConcurrentReaders_ReturnIdenticalDeterministicResults()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        for (int offset = 0; offset < 32; offset++)
        {
            Assert.True(index.UpsertAnchor(
                SpatialTestSupport.Ref((ulong)(offset + 1)),
                SpatialTestSupport.Anchor(offset % 7, offset % 5)).IsSuccess);
        }

        SpatialQuery query = SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 20, maxResults: 16);
        IReadOnlyList<SpatialCandidate> expected = index.QueryRadius(query).Value;
        const int Count = 32;
        IReadOnlyList<SpatialCandidate>[] results = new IReadOnlyList<SpatialCandidate>[Count];

        Parallel.For(0, Count, offset =>
        {
            Result<IReadOnlyList<SpatialCandidate>> result = index.QueryRadius(query);
            Assert.True(result.IsSuccess);
            results[offset] = result.Value;
        });

        Assert.All(results, result => Assert.Equal(expected, result));
    }
}
