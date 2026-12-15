using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationEndpointRemovalTests
{
    [Fact]
    public void RemoveEndpoint_Cascade_RemovesAllIncidentEdgesAndUpdatesBothIndexes()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Cascade));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        ObjectRef secondOther = RelationTestSupport.Ref(11);
        RelationEdgeId outgoingId = AddEdge(service, endpoint, other, edgeId: 1);
        RelationEdgeId incomingId = AddEdge(service, secondOther, endpoint, edgeId: 2);
        RelationEdgeId unrelatedId = AddEdge(service, other, secondOther, edgeId: 3);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        Assert.True(result.IsSuccess);
        Assert.Equal([outgoingId, incomingId], result.Value);
        Assert.Empty(service.QueryOutgoing(endpoint, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Empty(service.QueryIncoming(endpoint, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Empty(service.QueryIncoming(other, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Empty(service.QueryOutgoing(secondOther, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Equal(unrelatedId, Assert.Single(service.QueryOutgoing(other, new RelationTypeId(RelationTestSupport.DefaultType))).Id);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_Detach_RemovesAllIncidentEdgesAndUpdatesBothIndexes()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Detach));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        ObjectRef secondOther = RelationTestSupport.Ref(11);
        RelationEdgeId outgoingId = AddEdge(service, endpoint, other, edgeId: 1);
        RelationEdgeId incomingId = AddEdge(service, secondOther, endpoint, edgeId: 2);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        Assert.True(result.IsSuccess);
        Assert.Equal([outgoingId, incomingId], result.Value);
        Assert.Empty(service.QueryOutgoing(endpoint, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Empty(service.QueryIncoming(endpoint, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Empty(service.QueryIncoming(other, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_Block_ReturnsDomainRejectedAndChangesNothing()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Block));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        RelationEdgeId id = AddEdge(service, endpoint, other, edgeId: 1);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.EndpointDeletionBlocked);
        Assert.Equal(id, Assert.Single(service.QueryOutgoing(endpoint, new RelationTypeId(RelationTestSupport.DefaultType))).Id);
        Assert.Equal(id, Assert.Single(service.QueryIncoming(other, new RelationTypeId(RelationTestSupport.DefaultType))).Id);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_BlockWithNoIncidentEdges_ReturnsEmptySuccess()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Block));
        AddEdge(service, RelationTestSupport.Ref(10), RelationTestSupport.Ref(11), edgeId: 1);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(RelationTestSupport.Ref(1));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
        Assert.Single(service.QueryOutgoing(RelationTestSupport.Ref(10), new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void RemoveEndpoint_Retain_KeepsEdgesActiveAndQueryable()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Retain));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        RelationEdgeId id = AddEdge(service, endpoint, other, edgeId: 1);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
        Assert.Equal(id, Assert.Single(service.QueryOutgoing(endpoint, new RelationTypeId(RelationTestSupport.DefaultType))).Id);
        Assert.Equal(id, Assert.Single(service.QueryIncoming(other, new RelationTypeId(RelationTestSupport.DefaultType))).Id);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_MultipleTypes_AppliesEachPolicyIndependently()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("type.cascade", deletePolicy: RelationEndpointDeletePolicy.Cascade),
            RelationTestSupport.Descriptor("type.detach", deletePolicy: RelationEndpointDeletePolicy.Detach),
            RelationTestSupport.Descriptor("type.retain", deletePolicy: RelationEndpointDeletePolicy.Retain));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        ObjectRef secondOther = RelationTestSupport.Ref(11);
        ObjectRef thirdOther = RelationTestSupport.Ref(12);
        RelationEdgeId cascadeId = AddEdge(service, endpoint, other, edgeId: 1, type: "type.cascade");
        RelationEdgeId detachId = AddEdge(service, endpoint, secondOther, edgeId: 2, type: "type.detach");
        RelationEdgeId retainId = AddEdge(service, endpoint, thirdOther, edgeId: 3, type: "type.retain");

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        Assert.True(result.IsSuccess);
        Assert.Equal([cascadeId, detachId], result.Value);
        Assert.Empty(service.QueryOutgoing(endpoint, new RelationTypeId("type.cascade")));
        Assert.Empty(service.QueryOutgoing(endpoint, new RelationTypeId("type.detach")));
        Assert.Equal(retainId, Assert.Single(service.QueryOutgoing(endpoint, new RelationTypeId("type.retain"))).Id);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_MixedBlockAndCascade_BlockWinsWithoutPartialChanges()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("type.cascade", deletePolicy: RelationEndpointDeletePolicy.Cascade),
            RelationTestSupport.Descriptor("type.block", deletePolicy: RelationEndpointDeletePolicy.Block));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        ObjectRef secondOther = RelationTestSupport.Ref(11);
        RelationEdgeId cascadeId = AddEdge(service, endpoint, other, edgeId: 1, type: "type.cascade");
        RelationEdgeId blockId = AddEdge(service, endpoint, secondOther, edgeId: 2, type: "type.block");

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.EndpointDeletionBlocked);
        Assert.Equal(cascadeId, Assert.Single(service.QueryOutgoing(endpoint, new RelationTypeId("type.cascade"))).Id);
        Assert.Equal(blockId, Assert.Single(service.QueryOutgoing(endpoint, new RelationTypeId("type.block"))).Id);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_SelfEdge_RemovedOnceFromBothIndexes()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(allowSelfEdge: true, deletePolicy: RelationEndpointDeletePolicy.Cascade));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        RelationEdgeId id = AddEdge(service, endpoint, endpoint, edgeId: 1);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        Assert.True(result.IsSuccess);
        Assert.Equal([id], result.Value);
        Assert.Empty(service.QueryOutgoing(endpoint, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Empty(service.QueryIncoming(endpoint, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveEndpoint_Cascade_ReturnsRemovedIdsInContractOrder()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Cascade));
        ObjectRef endpoint = RelationTestSupport.Ref(5);
        AddEdge(service, endpoint, RelationTestSupport.Ref(9), edgeId: 30);
        AddEdge(service, endpoint, RelationTestSupport.Ref(2), edgeId: 20);
        AddEdge(service, RelationTestSupport.Ref(3), endpoint, edgeId: 10);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(endpoint);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [
                new RelationEdgeId(new StableId(9, 10)),
                new RelationEdgeId(new StableId(9, 20)),
                new RelationEdgeId(new StableId(9, 30)),
            ],
            result.Value);
    }

    [Fact]
    public void RemoveEndpoint_Cascade_ReleasesUniqueKeysForNewEdge()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Cascade));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        ObjectRef other = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(endpoint, other, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.RemoveEndpoint(endpoint).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(endpoint, other, edgeId: 2),
            RelationTestSupport.Key("k2"));

        Assert.True(result.IsSuccess);
        Assert.Equal(new RelationEdgeId(new StableId(9, 2)), Assert.Single(service.QueryOutgoing(endpoint, new RelationTypeId(RelationTestSupport.DefaultType))).Id);
    }

    [Fact]
    public void RemoveEndpoint_NoIncidentEdges_ReturnsEmptySuccess()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Cascade));
        AddEdge(service, RelationTestSupport.Ref(10), RelationTestSupport.Ref(11), edgeId: 1);

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(RelationTestSupport.Ref(1));

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
        Assert.Single(service.QueryOutgoing(RelationTestSupport.Ref(10), new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void RemoveEndpoint_InvalidEndpoint_ReturnsInvalidArgument()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(deletePolicy: RelationEndpointDeletePolicy.Cascade));

        Result<IReadOnlyList<RelationEdgeId>> result = service.RemoveEndpoint(default);

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.InvalidEdge);
    }

    private static RelationEdgeId AddEdge(
        RelationService service,
        ObjectRef source,
        ObjectRef target,
        ulong edgeId,
        string type = RelationTestSupport.DefaultType)
    {
        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: edgeId, type: type),
            RelationTestSupport.Key("add." + type + "." + edgeId));
        Assert.True(result.IsSuccess);
        return result.Value;
    }
}
