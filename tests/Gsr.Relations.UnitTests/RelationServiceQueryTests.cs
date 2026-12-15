using System.Runtime.InteropServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationServiceQueryTests
{
    private static readonly RelationTypeId DefaultType = new(RelationTestSupport.DefaultType);

    [Fact]
    public void QueryOutgoing_UnsortedInsertion_ReturnsSortedByTargetStableIdThenEdgeId()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target3 = RelationTestSupport.Ref(3);
        ObjectRef target1 = RelationTestSupport.Ref(1, kind: "test.target");
        ObjectRef target2 = RelationTestSupport.Ref(2);
        Assert.True(service.Add(RelationTestSupport.Edge(source, target3, edgeId: 1), RelationTestSupport.Key("k3")).IsSuccess);
        Assert.True(service.Add(RelationTestSupport.Edge(source, target1, edgeId: 2), RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(RelationTestSupport.Edge(source, target2, edgeId: 3), RelationTestSupport.Key("k2")).IsSuccess);

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(source, DefaultType);

        Assert.Equal([target1.Id, target2.Id, target3.Id], result.Select(edge => edge.Target.Id).ToArray());
    }

    [Fact]
    public void QueryOutgoing_SameTargetStableIdTie_ReturnsSortedByEdgeId()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.None));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(10);
        ObjectRef anotherKindTarget = RelationTestSupport.Ref(10, kind: "test.other");
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 20),
            RelationTestSupport.Key("k20")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 10),
            RelationTestSupport.Key("k10")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, anotherKindTarget, edgeId: 5),
            RelationTestSupport.Key("k5")).IsSuccess);

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(source, DefaultType);

        RelationEdgeId first = new(new StableId(9, 5));
        RelationEdgeId second = new(new StableId(9, 10));
        RelationEdgeId third = new(new StableId(9, 20));
        Assert.Equal([first, second, third], result.Select(edge => edge.Id).ToArray());
    }

    [Fact]
    public void QueryIncoming_UnsortedInsertion_ReturnsSortedBySourceStableIdThenEdgeId()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef target = RelationTestSupport.Ref(10);
        ObjectRef source3 = RelationTestSupport.Ref(3);
        ObjectRef source1 = RelationTestSupport.Ref(1, kind: "test.target");
        ObjectRef source2 = RelationTestSupport.Ref(2);
        Assert.True(service.Add(RelationTestSupport.Edge(source3, target, edgeId: 1), RelationTestSupport.Key("k3")).IsSuccess);
        Assert.True(service.Add(RelationTestSupport.Edge(source1, target, edgeId: 2), RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(RelationTestSupport.Edge(source2, target, edgeId: 3), RelationTestSupport.Key("k2")).IsSuccess);

        IReadOnlyList<RelationEdge> result = service.QueryIncoming(target, DefaultType);

        Assert.Equal([source1.Id, source2.Id, source3.Id], result.Select(edge => edge.Source.Id).ToArray());
    }

    [Fact]
    public void QueryIncoming_SameSourceStableIdTie_ReturnsSortedByEdgeId()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.None));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef sourceOtherKind = RelationTestSupport.Ref(1, kind: "test.other");
        ObjectRef target = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 20),
            RelationTestSupport.Key("k20")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 10),
            RelationTestSupport.Key("k10")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(sourceOtherKind, target, edgeId: 5),
            RelationTestSupport.Key("k5")).IsSuccess);

        IReadOnlyList<RelationEdge> result = service.QueryIncoming(target, DefaultType);

        RelationEdgeId first = new(new StableId(9, 5));
        RelationEdgeId second = new(new StableId(9, 10));
        RelationEdgeId third = new(new StableId(9, 20));
        Assert.Equal([first, second, third], result.Select(edge => edge.Id).ToArray());
    }

    [Fact]
    public void QueryOutgoing_StableIdOrdering_UsesHighThenLow()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(100);
        ObjectRef highTarget = RelationTestSupport.Ref(1, 0);
        ObjectRef lowTarget = RelationTestSupport.Ref(0, 5);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, highTarget, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, lowTarget, edgeId: 2),
            RelationTestSupport.Key("k2")).IsSuccess);

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(source, DefaultType);

        Assert.Equal(lowTarget.Id, result[0].Target.Id);
        Assert.Equal(highTarget.Id, result[1].Target.Id);
    }

    [Fact]
    public void QueryOutgoing_NoEdges_ReturnsEmptyReadOnlyList()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType);

        Assert.Empty(result);
    }

    [Fact]
    public void QueryIncoming_NoEdges_ReturnsEmptyList()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        IReadOnlyList<RelationEdge> result = service.QueryIncoming(RelationTestSupport.Ref(1), DefaultType);

        Assert.Empty(result);
    }

    [Fact]
    public void QueryOutgoing_UnknownRegisteredType_ReturnsEmpty()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        Assert.True(service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(
            RelationTestSupport.Ref(1),
            new RelationTypeId("type.unknown"));

        Assert.Empty(result);
    }

    [Fact]
    public void QueryOutgoing_InvalidTypeId_ReturnsEmptyWithoutThrowing()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(
            RelationTestSupport.Ref(1),
            new RelationTypeId("bad type"));

        Assert.Empty(result);
    }

    [Fact]
    public void QueryOutgoing_DefaultSourceReference_ReturnsEmptyWithoutThrowing()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(default, DefaultType);

        Assert.Empty(result);
    }

    [Fact]
    public void QueryIncoming_InvalidTargetReference_ReturnsEmptyWithoutThrowing()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        IReadOnlyList<RelationEdge> result = service.QueryIncoming(default, DefaultType);

        Assert.Empty(result);
    }

    [Fact]
    public void QueryOutgoing_MultipleRelationTypes_DoesNotMixTypes()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("type.alpha"),
            RelationTestSupport.Descriptor("type.beta"));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1, type: "type.alpha"),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2, type: "type.beta"),
            RelationTestSupport.Key("k2")).IsSuccess);

        IReadOnlyList<RelationEdge> alpha = service.QueryOutgoing(source, new RelationTypeId("type.alpha"));
        IReadOnlyList<RelationEdge> beta = service.QueryOutgoing(source, new RelationTypeId("type.beta"));

        Assert.Equal(new RelationTypeId("type.alpha"), Assert.Single(alpha).Type);
        Assert.Equal(new RelationTypeId("type.beta"), Assert.Single(beta).Type);
    }

    [Fact]
    public void QueryIncoming_MultipleRelationTypes_DoesNotMixTypes()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("type.alpha"),
            RelationTestSupport.Descriptor("type.beta"));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1, type: "type.alpha"),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2, type: "type.beta"),
            RelationTestSupport.Key("k2")).IsSuccess);

        IReadOnlyList<RelationEdge> alpha = service.QueryIncoming(target, new RelationTypeId("type.alpha"));
        IReadOnlyList<RelationEdge> beta = service.QueryIncoming(target, new RelationTypeId("type.beta"));

        Assert.Equal(new RelationTypeId("type.alpha"), Assert.Single(alpha).Type);
        Assert.Equal(new RelationTypeId("type.beta"), Assert.Single(beta).Type);
    }

    [Fact]
    public void QueryOutgoing_ReturnedList_IsReadOnlySnapshot()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        Assert.True(service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);
        IReadOnlyList<RelationEdge> result = service.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType);

        Assert.Throws<NotSupportedException>(() =>
            ((IList<RelationEdge>)result).Add(RelationTestSupport.Edge(
                RelationTestSupport.Ref(3),
                RelationTestSupport.Ref(4),
                edgeId: 2)));
        Assert.Single(result);
    }

    [Fact]
    public void QueryIncoming_ReturnedAttributesMutation_DoesNotAffectStoredEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        Assert.True(service.Add(
            RelationTestSupport.Edge(
                RelationTestSupport.Ref(1),
                RelationTestSupport.Ref(2),
                edgeId: 1,
                attributes: RelationTestSupport.Bytes(7, 8)),
            RelationTestSupport.Key("k1")).IsSuccess);

        RelationEdge first = Assert.Single(service.QueryIncoming(RelationTestSupport.Ref(2), DefaultType));
        Assert.True(MemoryMarshal.TryGetArray(first.Attributes, out ArraySegment<byte> segment));
        segment.Array![1] = 99;

        RelationEdge second = Assert.Single(service.QueryIncoming(RelationTestSupport.Ref(2), DefaultType));
        Assert.Equal([7, 8], second.Attributes.ToArray());
    }

    [Fact]
    public void QueryBothDirections_AfterUpdate_ReturnsUpdatedVersionAndAttributes()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AssertSuccessfulAdd(service, RelationTestSupport.Edge(
            source,
            target,
            edgeId: 1,
            attributes: RelationTestSupport.Bytes(1)));
        RelationEdge updated = RelationTestSupport.Edge(
            source,
            target,
            edgeId: 1,
            version: 1,
            attributes: RelationTestSupport.Bytes(9, 9));
        Assert.True(service.Update(updated, 1).IsSuccess);

        RelationEdge outgoing = Assert.Single(service.QueryOutgoing(source, DefaultType));
        RelationEdge incoming = Assert.Single(service.QueryIncoming(target, DefaultType));

        RelationTestSupport.AssertEdge(outgoing, id, source, target, 2, RelationTestSupport.Bytes(9, 9));
        RelationTestSupport.AssertEdge(incoming, id, source, target, 2, RelationTestSupport.Bytes(9, 9));
    }

    [Fact]
    public void QueryBothDirections_AfterRemove_ExcludesRemovedEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AssertSuccessfulAdd(service, RelationTestSupport.Edge(source, target, edgeId: 1));

        Assert.True(service.Remove(id, 1).IsSuccess);

        Assert.Empty(service.QueryOutgoing(source, DefaultType));
        Assert.Empty(service.QueryIncoming(target, DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void QueryBothDirections_OneOfManyRemoved_ExcludesOnlyRemovedEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target1 = RelationTestSupport.Ref(10);
        ObjectRef target2 = RelationTestSupport.Ref(11);
        RelationEdgeId first = AssertSuccessfulAdd(service, RelationTestSupport.Edge(source, target1, edgeId: 1));
        RelationEdgeId second = AssertSuccessfulAdd(service, RelationTestSupport.Edge(source, target2, edgeId: 2));

        Assert.True(service.Remove(first, 1).IsSuccess);

        RelationEdge outgoing = Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.Equal(second, outgoing.Id);
        Assert.Empty(service.QueryIncoming(target1, DefaultType));
        Assert.Equal(second, Assert.Single(service.QueryIncoming(target2, DefaultType)).Id);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void QueryOutgoing_SameStableIdDifferentKinds_AreIsolated()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef actorSource = RelationTestSupport.Ref(1, kind: "actor");
        ObjectRef itemSource = RelationTestSupport.Ref(1, kind: "item");
        ObjectRef target = RelationTestSupport.Ref(2);
        Assert.True(service.Add(
            RelationTestSupport.Edge(actorSource, target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(itemSource, target, edgeId: 2),
            RelationTestSupport.Key("k2")).IsSuccess);

        RelationEdge actorEdge = Assert.Single(service.QueryOutgoing(actorSource, DefaultType));
        RelationEdge itemEdge = Assert.Single(service.QueryOutgoing(itemSource, DefaultType));

        Assert.Equal(actorSource, actorEdge.Source);
        Assert.Equal(itemSource, itemEdge.Source);
        Assert.Equal(2, service.QueryIncoming(target, DefaultType).Count);
    }

    [Fact]
    public void QueryOutgoing_SameStableIdDifferentWorlds_AreIsolated()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef localSource = RelationTestSupport.Ref(1, world: RelationTestSupport.World);
        ObjectRef localTarget = RelationTestSupport.Ref(2, world: RelationTestSupport.World);
        ObjectRef foreignSource = RelationTestSupport.Ref(1, world: RelationTestSupport.OtherWorld);
        ObjectRef foreignTarget = RelationTestSupport.Ref(2, world: RelationTestSupport.OtherWorld);
        Assert.True(service.Add(
            RelationTestSupport.Edge(localSource, localTarget, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(foreignSource, foreignTarget, edgeId: 2),
            RelationTestSupport.Key("k2")).IsSuccess);

        RelationEdge localEdge = Assert.Single(service.QueryOutgoing(localSource, DefaultType));
        RelationEdge foreignEdge = Assert.Single(service.QueryOutgoing(foreignSource, DefaultType));

        Assert.Equal(localTarget, localEdge.Target);
        Assert.Equal(foreignTarget, foreignEdge.Target);
    }

    private static RelationEdgeId AssertSuccessfulAdd(RelationService service, RelationEdge edge)
    {
        Result<RelationEdgeId> result = service.Add(edge, RelationTestSupport.Key("add." + edge.Id.Value.Low));
        Assert.True(result.IsSuccess);
        return result.Value;
    }
}
