using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationServiceUpdateRemoveTests
{
    private static readonly RelationTypeId DefaultType = new(RelationTestSupport.DefaultType);

    [Fact]
    public void Update_ValidAttributes_IncrementsVersionAndReplacesAttributes()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1, attributes: [1]);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [5, 6]),
            1);

        Assert.True(result.IsSuccess);
        RelationEdge stored = Assert.Single(service.QueryOutgoing(source, DefaultType));
        RelationTestSupport.AssertEdge(stored, id, source, target, 2, [5, 6]);
    }

    [Fact]
    public void Update_ExpectedVersionMismatch_ReturnsConcurrencyConflictAndPreservesState()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1, attributes: [1]);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [9]),
            2);

        RelationTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, RelationErrorReasons.ExpectedVersionMismatch);
        RelationEdge stored = Assert.Single(service.QueryOutgoing(source, DefaultType));
        RelationTestSupport.AssertEdge(stored, id, source, target, 1, [1]);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Update_EdgeNotFound_ReturnsNotFound()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 50),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.NotFound, RelationErrorReasons.EdgeNotFound);
    }

    [Fact]
    public void Update_NullEdge_ReturnsInvalidArgument()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<Unit> result = service.Update(null!, 1);

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.InvalidEdge);
    }

    [Fact]
    public void Update_EmptyEdgeId_ReturnsValidationFailed()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), RelationTestSupport.Ref(2)),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidEdge);
    }

    [Fact]
    public void Update_StaleEdgeVersionField_UsesExpectedVersionAndIncrementsStoredVersion()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1, attributes: [1]);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 7, attributes: [2]),
            1);

        Assert.True(result.IsSuccess);
        RelationEdge stored = Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.Equal(2, stored.Version);
        Assert.Equal([2], stored.Attributes.ToArray());
    }

    [Fact]
    public void Update_ChangedType_ReturnsValidationFailedAndPreservesEdge()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("type.alpha"),
            RelationTestSupport.Descriptor("type.beta"));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1, type: "type.alpha");

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, type: "type.beta"),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.EdgeIdentityImmutable);
        Assert.Single(service.QueryOutgoing(source, new RelationTypeId("type.alpha")));
        Assert.Empty(service.QueryOutgoing(source, new RelationTypeId("type.beta")));
    }

    [Fact]
    public void Update_ChangedSource_ReturnsValidationFailedAndPreservesEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(RelationTestSupport.Ref(3), target, edgeId: 1),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.EdgeIdentityImmutable);
        Assert.Single(service.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Update_ChangedTarget_ReturnsValidationFailedAndPreservesEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(3), edgeId: 1),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.EdgeIdentityImmutable);
        Assert.Single(service.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Update_AttributesSchemaIdMismatch_ReturnsSchemaMismatch()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, schema: "gsr.schema.other"),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.AttributesSchemaMismatch);
    }

    [Fact]
    public void Update_AttributesSchemaVersionMismatch_ReturnsSchemaMismatch()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor(schemaVersion: 2));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1, schemaVersion: 2);

        Result<Unit> result = service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, schemaVersion: 1),
            1);

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.AttributesSchemaMismatch);
    }

    [Fact]
    public void Update_FailedUpdate_DoesNotChangeAttributesVersionOrIndexes()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1, attributes: [1, 2]);

        Assert.False(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [7]),
            5).IsSuccess);
        Assert.False(service.Update(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(3), edgeId: 1, attributes: [7]),
            1).IsSuccess);

        RelationEdge outgoing = Assert.Single(service.QueryOutgoing(source, DefaultType));
        RelationEdge incoming = Assert.Single(service.QueryIncoming(target, DefaultType));
        RelationTestSupport.AssertEdge(outgoing, id, source, target, 1, [1, 2]);
        RelationTestSupport.AssertEdge(incoming, id, source, target, 1, [1, 2]);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Update_InputAttributesMutatedAfterUpdate_StoredAttributesAreIsolated()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1, attributes: [1]);
        byte[] nextAttributes = [5, 6];

        Assert.True(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: nextAttributes),
            1).IsSuccess);
        nextAttributes[0] = 99;

        RelationEdge stored = Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.Equal([5, 6], stored.Attributes.ToArray());
    }

    [Fact]
    public void Update_MultipleTimes_IncrementsVersionSequentially()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1);

        Assert.True(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [2]),
            1).IsSuccess);
        Assert.True(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 2, attributes: [3]),
            2).IsSuccess);

        RelationEdge stored = Assert.Single(service.QueryOutgoing(source, DefaultType));
        RelationTestSupport.AssertEdge(stored, id, source, target, 3, [3]);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Update_PreservesUniqueKeyOccupancy_AndRemoveReleasesIt()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(service, source, target, edgeId: 1);

        Assert.True(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [8]),
            1).IsSuccess);
        Result<RelationEdgeId> conflict = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2),
            RelationTestSupport.Key("conflict"));
        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, conflict.Error.Code);

        Assert.True(service.Remove(new RelationEdgeId(new StableId(9, 1)), 2).IsSuccess);
        Result<RelationEdgeId> replacement = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 3),
            RelationTestSupport.Key("replacement"));
        Assert.True(replacement.IsSuccess);
        Assert.Equal(new RelationEdgeId(new StableId(9, 3)), Assert.Single(service.QueryOutgoing(source, DefaultType)).Id);
    }

    [Fact]
    public void Remove_ValidExpectedVersion_RemovesEdgeFromStoreAndBothIndexes()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1);

        Result<Unit> result = service.Remove(id, 1);

        Assert.True(result.IsSuccess);
        Assert.False(service.GetEdge(id).IsSuccess);
        Assert.Empty(service.QueryOutgoing(source, DefaultType));
        Assert.Empty(service.QueryIncoming(target, DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Remove_ExpectedVersionMismatch_ReturnsConcurrencyConflictAndKeepsEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1);

        Result<Unit> result = service.Remove(id, 2);

        RelationTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, RelationErrorReasons.ExpectedVersionMismatch);
        Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.Single(service.QueryIncoming(target, DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Remove_UnknownEdge_ReturnsNotFound()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<Unit> result = service.Remove(new RelationEdgeId(new StableId(9, 99)), 1);

        RelationTestSupport.AssertFailure(result, ErrorCode.NotFound, RelationErrorReasons.EdgeNotFound);
    }

    [Fact]
    public void Remove_RepeatedRemove_ReturnsNotFoundAndKeepsIndexesClean()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdgeId id = AddEdge(service, RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1);
        Assert.True(service.Remove(id, 1).IsSuccess);

        Result<Unit> result = service.Remove(id, 1);

        RelationTestSupport.AssertFailure(result, ErrorCode.NotFound, RelationErrorReasons.EdgeNotFound);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Remove_EmptyEdgeId_ReturnsInvalidArgument()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<Unit> result = service.Remove(default, 1);

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.InvalidEdge);
    }

    [Fact]
    public void Remove_AfterUpdate_RequiresLatestExpectedVersion()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1);
        Assert.True(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [2]),
            1).IsSuccess);

        Result<Unit> stale = service.Remove(id, 1);
        Result<Unit> current = service.Remove(id, 2);

        RelationTestSupport.AssertFailure(stale, ErrorCode.ConcurrencyConflict, RelationErrorReasons.ExpectedVersionMismatch);
        Assert.True(current.IsSuccess);
        Assert.Empty(service.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Remove_ReleasesUniqueKey_AllowsNewEdgeWithNewIdentityButNotOldIdentity()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId first = AddEdge(service, source, target, edgeId: 1);
        Assert.True(service.Remove(first, 1).IsSuccess);

        Result<RelationEdgeId> sameIdentity = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1),
            RelationTestSupport.Key("reuse.identity"));
        Result<RelationEdgeId> newIdentity = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2),
            RelationTestSupport.Key("new.identity"));

        RelationTestSupport.AssertFailure(sameIdentity, ErrorCode.DuplicateIdentity, RelationErrorReasons.EdgeAlreadyExists);
        Assert.True(newIdentity.IsSuccess);
        Assert.Equal(new RelationEdgeId(new StableId(9, 2)), Assert.Single(service.QueryOutgoing(source, DefaultType)).Id);
    }

    [Fact]
    public void Remove_OneToOneRemoved_ReleasesSourceAndTargetOccupancy()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToOne,
                uniqueKey: RelationUniqueKeyKind.None));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef secondSource = RelationTestSupport.Ref(3);
        ObjectRef target = RelationTestSupport.Ref(2);
        ObjectRef secondTarget = RelationTestSupport.Ref(4);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1);
        Assert.True(service.Remove(id, 1).IsSuccess);

        Result<RelationEdgeId> first = service.Add(
            RelationTestSupport.Edge(source, secondTarget, edgeId: 2),
            RelationTestSupport.Key("after.remove.a"));
        Result<RelationEdgeId> second = service.Add(
            RelationTestSupport.Edge(secondSource, target, edgeId: 3),
            RelationTestSupport.Key("after.remove.b"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Remove_OldIdempotencyReplayStillReturnsOriginalId()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdge edge = RelationTestSupport.Edge(source, target, edgeId: 1);
        IdempotencyKey key = RelationTestSupport.Key("replay.remove");
        Assert.True(service.Add(edge, key).IsSuccess);
        Assert.True(service.Remove(new RelationEdgeId(new StableId(9, 1)), 1).IsSuccess);

        Result<RelationEdgeId> replay = service.Add(edge, key);

        Assert.True(replay.IsSuccess);
        Assert.Equal(new RelationEdgeId(new StableId(9, 1)), replay.Value);
        Assert.Empty(service.QueryOutgoing(source, DefaultType));
    }

    private static RelationEdgeId AddEdge(
        RelationService service,
        ObjectRef source,
        ObjectRef target,
        ulong edgeId,
        byte[]? attributes = null,
        string type = RelationTestSupport.DefaultType,
        int schemaVersion = 1)
    {
        RelationEdge edge = RelationTestSupport.Edge(
            source,
            target,
            edgeId: edgeId,
            type: type,
            attributes: attributes,
            schemaVersion: schemaVersion);
        Result<RelationEdgeId> result = service.Add(edge, RelationTestSupport.Key("add." + edgeId));
        Assert.True(result.IsSuccess);
        return result.Value;
    }
}
