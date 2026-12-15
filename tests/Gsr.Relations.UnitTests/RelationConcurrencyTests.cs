using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationConcurrencyTests
{
    private static readonly RelationTypeId DefaultType = new(RelationTestSupport.DefaultType);

    [Fact]
    public void Add_ConcurrentSameUniquePair_OnlyOneSucceeds()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        const int Count = 16;
        Result<RelationEdgeId>[] results = new Result<RelationEdgeId>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Add(
                RelationTestSupport.Edge(source, target, edgeId: (ulong)(index + 1)),
                RelationTestSupport.Key("key." + index));
        });

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.All(
            results.Where(result => !result.IsSuccess),
            result =>
            {
                Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
                Assert.Equal(RelationErrorReasons.UniqueKeyConflict, result.Error.Message);
            });
        Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Add_ConcurrentSameExplicitEdgeId_OnlyOneSucceeds()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.None));
        const int Count = 16;
        Result<RelationEdgeId>[] results = new Result<RelationEdgeId>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Add(
                RelationTestSupport.Edge(
                    RelationTestSupport.Ref((ulong)(index + 10)),
                    RelationTestSupport.Ref((ulong)(index + 100)),
                    edgeId: 7),
                RelationTestSupport.Key("key." + index));
        });

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.All(
            results.Where(result => !result.IsSuccess),
            result => Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code));
        Assert.True(service.GetEdge(new RelationEdgeId(new StableId(9, 7))).IsSuccess);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Add_ConcurrentDistinctEdges_AllSucceedAndQueriesStayConsistent()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        const int Count = 64;
        Result<RelationEdgeId>[] results = new Result<RelationEdgeId>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Add(
                RelationTestSupport.Edge(
                    RelationTestSupport.Ref((ulong)(index + 1)),
                    RelationTestSupport.Ref((ulong)(index + 1000)),
                    edgeId: (ulong)(index + 1)),
                RelationTestSupport.Key("key." + index));
        });

        Assert.All(results, result => Assert.True(result.IsSuccess));
        for (int index = 0; index < Count; index++)
        {
            Assert.Single(service.QueryOutgoing(
                RelationTestSupport.Ref((ulong)(index + 1)),
                DefaultType));
            Assert.Single(service.QueryIncoming(
                RelationTestSupport.Ref((ulong)(index + 1000)),
                DefaultType));
        }

        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Add_ConcurrentSameKeySameRequest_AllReturnSameEdgeId()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(
            RelationTestSupport.Ref(1),
            RelationTestSupport.Ref(2),
            edgeId: 7,
            attributes: [1, 2]);
        IdempotencyKey key = RelationTestSupport.Key("same.key");
        const int Count = 16;
        Result<RelationEdgeId>[] results = new Result<RelationEdgeId>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Add(edge, key);
        });

        RelationEdgeId expected = new(new StableId(9, 7));
        Assert.All(results, result =>
        {
            Assert.True(result.IsSuccess);
            Assert.Equal(expected, result.Value);
        });
        Assert.Single(service.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Add_ConcurrentSameKeyDifferentRequests_ExactlyOneSucceeds()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.None));
        IdempotencyKey key = RelationTestSupport.Key("same.key");
        const int Count = 16;
        Result<RelationEdgeId>[] results = new Result<RelationEdgeId>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Add(
                RelationTestSupport.Edge(
                    RelationTestSupport.Ref(1),
                    RelationTestSupport.Ref((ulong)(index + 2)),
                    edgeId: (ulong)(index + 1)),
                key);
        });

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.All(
            results.Where(result => !result.IsSuccess),
            result =>
            {
                Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
                Assert.Equal(RelationErrorReasons.IdempotencyConflict, result.Error.Message);
            });
        Assert.Single(service.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Update_ConcurrentSameExpectedVersion_OnlyOneSucceeds()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1, attributes: [0]),
            RelationTestSupport.Key("add")).IsSuccess);
        const int Count = 16;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Update(
                RelationTestSupport.Edge(
                    source,
                    target,
                    edgeId: 1,
                    version: 1,
                    attributes: [(byte)(index + 1)]),
                1);
        });

        int winner = -1;
        for (int index = 0; index < Count; index++)
        {
            if (results[index].IsSuccess)
            {
                winner = index;
            }
            else
            {
                Assert.Equal(ErrorCode.ConcurrencyConflict, results[index].Error.Code);
                Assert.Equal(RelationErrorReasons.ExpectedVersionMismatch, results[index].Error.Message);
            }
        }

        Assert.InRange(winner, 0, Count - 1);
        RelationEdge stored = Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.Equal(2, stored.Version);
        Assert.Equal([(byte)(winner + 1)], stored.Attributes.ToArray());
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Remove_ConcurrentSameExpectedVersion_OnlyOneSucceeds()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1),
            RelationTestSupport.Key("add")).IsSuccess);
        RelationEdgeId id = new(new StableId(9, 1));
        const int Count = 16;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = service.Remove(id, 1);
        });

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.All(
            results.Where(result => !result.IsSuccess),
            result =>
            {
                Assert.Equal(ErrorCode.NotFound, result.Error.Code);
                Assert.Equal(RelationErrorReasons.EdgeNotFound, result.Error.Message);
            });
        Assert.Empty(service.QueryOutgoing(source, DefaultType));
        Assert.Empty(service.QueryIncoming(target, DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Concurrent_MixedUpdatesRemovesAndQueries_KeepIndexesConsistent()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        const int Count = 32;
        for (int index = 0; index < Count; index++)
        {
            Assert.True(service.Add(
                RelationTestSupport.Edge(
                    RelationTestSupport.Ref((ulong)(index + 1)),
                    RelationTestSupport.Ref((ulong)(index + 1000)),
                    edgeId: (ulong)(index + 1)),
                RelationTestSupport.Key("seed." + index)).IsSuccess);
        }

        Parallel.Invoke(
            () =>
            {
                for (int index = 0; index < 16; index++)
                {
                    Result<Unit> removed = service.Remove(
                        new RelationEdgeId(new StableId(9, (ulong)(index + 1))),
                        1);
                    Assert.True(removed.IsSuccess);
                }
            },
            () =>
            {
                for (int index = 16; index < Count; index++)
                {
                    Result<Unit> updated = service.Update(
                        RelationTestSupport.Edge(
                            RelationTestSupport.Ref((ulong)(index + 1)),
                            RelationTestSupport.Ref((ulong)(index + 1000)),
                            edgeId: (ulong)(index + 1),
                            version: 1,
                            attributes: [(byte)index]),
                        1);
                    Assert.True(updated.IsSuccess);
                }
            },
            () =>
            {
                for (int iteration = 0; iteration < 200; iteration++)
                {
                    for (int index = 0; index < Count; index++)
                    {
                        IReadOnlyList<RelationEdge> outgoing = service.QueryOutgoing(
                            RelationTestSupport.Ref((ulong)(index + 1)),
                            DefaultType);
                        Assert.True(outgoing.Count <= 1);
                        if (outgoing.Count == 1)
                        {
                            Assert.Equal((ulong)(index + 1), outgoing[0].Source.Id.Low);
                        }

                        Assert.True(service.ValidateIndexConsistency().IsSuccess);
                    }
                }
            });

        Assert.Equal(16, service.ExportSnapshot().Edges.Count);
        Assert.All(
            service.ExportSnapshot().Edges.Where(edge => edge.Version == 2),
            edge => Assert.InRange(edge.Id.Value.Low, 17UL, 32UL));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }
}
