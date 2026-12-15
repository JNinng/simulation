using System.Runtime.InteropServices;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationSnapshotTests
{
    private static readonly RelationTypeId DefaultType = new(RelationTestSupport.DefaultType);

    [Fact]
    public void ExportSnapshot_EmptyService_ContainsSchemaAndRegisteredTypes()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("z.type"),
            RelationTestSupport.Descriptor("a.type"));

        RelationGraphSnapshot snapshot = service.ExportSnapshot();

        Assert.Equal("gsr.relations.graph.snapshot", snapshot.Schema.Value);
        Assert.Equal(1, snapshot.SchemaVersion);
        Assert.Equal(new SchemaId("gsr.relations.graph.snapshot"), snapshot.Schema);
        Assert.Equal(
            [new RelationTypeId("a.type"), new RelationTypeId("z.type")],
            snapshot.Types.Select(type => type.Type).ToArray());
        Assert.Empty(snapshot.Edges);
        Assert.Empty(snapshot.IdempotencyRecords);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<RelationTypeSnapshot>)snapshot.Types).Add(snapshot.Types[0]));
    }

    [Fact]
    public void ExportSnapshot_PopulatedService_ReturnsDeterministicContractOrder()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("z.type"),
            RelationTestSupport.Descriptor("a.type"));
        ObjectRef source1 = RelationTestSupport.Ref(1);
        ObjectRef source2 = RelationTestSupport.Ref(2);
        ObjectRef target1 = RelationTestSupport.Ref(10);
        ObjectRef target2 = RelationTestSupport.Ref(11);
        AddEdge(service, source2, target1, edgeId: 10, type: "a.type", key: "key.z");
        AddEdge(service, source1, target2, edgeId: 20, type: "a.type", key: "key.a");
        AddEdge(service, source1, target1, edgeId: 5, type: "z.type", key: "key.m");

        RelationGraphSnapshot snapshot = service.ExportSnapshot();

        Assert.Equal(
            [
                new RelationTypeId("a.type"),
                new RelationTypeId("z.type"),
            ],
            snapshot.Types.Select(type => type.Type).ToArray());
        Assert.Equal(
            [
                new RelationEdgeId(new StableId(9, 20)),
                new RelationEdgeId(new StableId(9, 10)),
                new RelationEdgeId(new StableId(9, 5)),
            ],
            snapshot.Edges.Select(edge => edge.Id).ToArray());
        Assert.Equal(
            [
                new IdempotencyKey("key.a"),
                new IdempotencyKey("key.m"),
                new IdempotencyKey("key.z"),
            ],
            snapshot.IdempotencyRecords.Select(record => record.Key).ToArray());
    }

    [Fact]
    public void ExportSnapshot_AttributesCopied_ExternalMutationDoesNotAffectServiceOrSnapshot()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        byte[] input = [1, 2];
        AddEdge(service, RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1, attributes: input);
        RelationGraphSnapshot first = service.ExportSnapshot();

        input[0] = 99;
        RelationGraphSnapshot second = service.ExportSnapshot();
        Assert.Equal([1, 2], first.Edges[0].Attributes.ToArray());
        Assert.Equal([1, 2], second.Edges[0].Attributes.ToArray());
        Assert.True(MemoryMarshal.TryGetArray(first.Edges[0].Attributes, out ArraySegment<byte> segment));
        segment.Array![1] = 88;
        RelationGraphSnapshot third = service.ExportSnapshot();

        Assert.Equal([1, 2], second.Edges[0].Attributes.ToArray());
        Assert.Equal([1, 2], third.Edges[0].Attributes.ToArray());
        Assert.Equal([1, 2], Assert.Single(service.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType)).Attributes.ToArray());
    }

    [Fact]
    public void ExportSnapshot_ServiceMutatedAfterExport_PreviousSnapshotUnchanged()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdgeId id = AddEdge(service, source, target, edgeId: 1, attributes: [1]);
        RelationGraphSnapshot before = service.ExportSnapshot();

        Assert.True(service.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: 1, attributes: [9]),
            1).IsSuccess);
        Assert.True(service.Remove(id, 2).IsSuccess);

        Assert.Equal(1, before.Edges[0].Version);
        Assert.Equal([1], before.Edges[0].Attributes.ToArray());
        Assert.Empty(service.ExportSnapshot().Edges);
    }

    [Fact]
    public void Restore_ValidSnapshot_MatchesContinuousServiceThroughUpdatesRemovesAndAdds()
    {
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor();
        RelationService original = RelationTestSupport.Service(descriptor);
        ObjectRef source1 = RelationTestSupport.Ref(1);
        ObjectRef source2 = RelationTestSupport.Ref(2);
        ObjectRef target1 = RelationTestSupport.Ref(10);
        ObjectRef target2 = RelationTestSupport.Ref(11);
        RelationEdgeId firstId = AddEdge(original, source1, target1, edgeId: 1, attributes: [1, 2], key: "k1");
        RelationEdgeId secondId = AddEdge(original, source2, target2, edgeId: 2, attributes: [3], key: "k2");
        RelationEdgeId derivedId = AssertSuccessfulAdd(
            original,
            RelationTestSupport.Edge(source1, target2, attributes: [4]),
            RelationTestSupport.Key("k.derived"));

        RelationGraphSnapshot snapshot = original.ExportSnapshot();
        Result<RelationService> restoreResult = RelationService.Restore(snapshot);

        Assert.True(restoreResult.IsSuccess);
        RelationService restored = restoreResult.Value;
        Assert.True(restored.ValidateIndexConsistency().IsSuccess);
        AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());
        Assert.Equal(
            [firstId, derivedId],
            restored.QueryOutgoing(source1, DefaultType).Select(edge => edge.Id).ToArray());

        RelationEdge updateEdge = RelationTestSupport.Edge(source1, target1, edgeId: 1, version: 1, attributes: [7, 8]);
        Assert.True(original.Update(updateEdge, 1).IsSuccess);
        Assert.True(restored.Update(updateEdge, 1).IsSuccess);
        AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());

        Assert.True(original.Remove(secondId, 1).IsSuccess);
        Assert.True(restored.Remove(secondId, 1).IsSuccess);
        AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());

        RelationEdge addEdge = RelationTestSupport.Edge(source2, target1, edgeId: 3, attributes: [9]);
        Result<RelationEdgeId> originalAdd = original.Add(addEdge, RelationTestSupport.Key("k3"));
        Result<RelationEdgeId> restoredAdd = restored.Add(addEdge, RelationTestSupport.Key("k3"));
        Assert.True(originalAdd.IsSuccess);
        Assert.True(restoredAdd.IsSuccess);
        Assert.Equal(originalAdd.Value, restoredAdd.Value);
        AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());
        Assert.True(restored.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Restore_PermutedSnapshotLists_RebuildsEquivalentSortedQueries()
    {
        RelationService original = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("z.type"),
            RelationTestSupport.Descriptor("a.type"));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(original, source, target, edgeId: 3, type: "a.type", key: "key.c");
        AddEdge(original, source, RelationTestSupport.Ref(4), edgeId: 2, type: "a.type", key: "key.b");
        AddEdge(original, source, RelationTestSupport.Ref(5), edgeId: 1, type: "z.type", key: "key.a");
        RelationGraphSnapshot snapshot = original.ExportSnapshot();
        RelationGraphSnapshot permuted = snapshot with
        {
            Types = snapshot.Types.Reverse().ToArray(),
            Edges = snapshot.Edges.Reverse().ToArray(),
            IdempotencyRecords = snapshot.IdempotencyRecords.Reverse().ToArray(),
        };

        Result<RelationService> restoreResult = RelationService.Restore(permuted);

        Assert.True(restoreResult.IsSuccess);
        RelationService restored = restoreResult.Value;
        AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());
        Assert.Equal(
            original.QueryOutgoing(source, new RelationTypeId("a.type")).Select(edge => edge.Id).ToArray(),
            restored.QueryOutgoing(source, new RelationTypeId("a.type")).Select(edge => edge.Id).ToArray());
        Assert.Equal(
            original.QueryOutgoing(source, new RelationTypeId("z.type")).Select(edge => edge.Id).ToArray(),
            restored.QueryOutgoing(source, new RelationTypeId("z.type")).Select(edge => edge.Id).ToArray());
        Assert.True(restored.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Restore_ValidSnapshot_PreservesIdempotencyReplayAndConflictDetection()
    {
        RelationService original = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        RelationEdge edge = RelationTestSupport.Edge(source, target, edgeId: 1, attributes: [1]);
        IdempotencyKey key = RelationTestSupport.Key("replay.snapshot");
        Assert.True(original.Add(edge, key).IsSuccess);
        Result<RelationService> restoreResult = RelationService.Restore(original.ExportSnapshot());
        Assert.True(restoreResult.IsSuccess);
        RelationService restored = restoreResult.Value;

        Result<RelationEdgeId> replay = restored.Add(edge, key);
        Result<RelationEdgeId> conflict = restored.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2, attributes: [2]),
            key);

        Assert.True(replay.IsSuccess);
        Assert.Equal(new RelationEdgeId(new StableId(9, 1)), replay.Value);
        RelationTestSupport.AssertFailure(conflict, ErrorCode.ConcurrencyConflict, RelationErrorReasons.IdempotencyConflict);
        Assert.Single(restored.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Restore_ValidSnapshot_RebuildsUniqueKeyConstraintsAndReleasesOnRemove()
    {
        RelationService original = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(original, source, target, edgeId: 1);
        Result<RelationService> restoreResult = RelationService.Restore(original.ExportSnapshot());
        Assert.True(restoreResult.IsSuccess);
        RelationService restored = restoreResult.Value;

        Result<RelationEdgeId> duplicate = restored.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2),
            RelationTestSupport.Key("conflict"));
        RelationTestSupport.AssertFailure(duplicate, ErrorCode.DomainRejected, RelationErrorReasons.UniqueKeyConflict);

        Assert.True(restored.Remove(new RelationEdgeId(new StableId(9, 1)), 1).IsSuccess);
        Result<RelationEdgeId> replacement = restored.Add(
            RelationTestSupport.Edge(source, target, edgeId: 3),
            RelationTestSupport.Key("replacement"));
        Assert.True(replacement.IsSuccess);
    }

    [Fact]
    public void Restore_ValidSnapshot_DoesNotInvokeEndpointValidator()
    {
        StubEndpointValidator validator = new();
        validator.SetMissing(RelationTestSupport.Ref(1));
        validator.SetMissing(RelationTestSupport.Ref(2));
        RelationService original = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        AddEdge(original, RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1);

        Result<RelationService> restoreResult = RelationService.Restore(original.ExportSnapshot(), validator);

        Assert.True(restoreResult.IsSuccess);
        Assert.Equal(0, validator.CallCount);
        Assert.Single(restoreResult.Value.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType));
    }

    [Fact]
    public void Restore_AttributesMutatedOnSnapshotAfterRestore_DoesNotAffectRestoredService()
    {
        RelationService original = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        AddEdge(original, RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1, attributes: [4, 5]);
        RelationGraphSnapshot snapshot = original.ExportSnapshot();
        Result<RelationService> restoreResult = RelationService.Restore(snapshot);
        Assert.True(restoreResult.IsSuccess);

        Assert.True(MemoryMarshal.TryGetArray(snapshot.Edges[0].Attributes, out ArraySegment<byte> segment));
        segment.Array![0] = 99;

        RelationEdge stored = Assert.Single(
            restoreResult.Value.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType));
        Assert.Equal([4, 5], stored.Attributes.ToArray());
    }

    [Fact]
    public void Restore_EmptyGraphSnapshotWithTypes_Succeeds()
    {
        RelationService original = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationService> result = RelationService.Restore(original.ExportSnapshot());

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value.Registry.Enumerate());
        Assert.True(result.Value.ValidateIndexConsistency().IsSuccess);
        Assert.Empty(result.Value.QueryOutgoing(RelationTestSupport.Ref(1), DefaultType));
    }

    [Fact]
    public void Restore_VersionOverflowEdge_UpdateReturnsVersionOverflow()
    {
        RelationService original = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(original, source, target, edgeId: 1, attributes: [1]);
        RelationGraphSnapshot snapshot = original.ExportSnapshot();
        RelationEdgeSnapshot maxVersion = snapshot.Edges[0] with { Version = long.MaxValue };
        RelationGraphSnapshot overflowSnapshot = snapshot with { Edges = [maxVersion] };
        Result<RelationService> restoreResult = RelationService.Restore(overflowSnapshot);
        Assert.True(restoreResult.IsSuccess);

        Result<Unit> update = restoreResult.Value.Update(
            RelationTestSupport.Edge(source, target, edgeId: 1, version: long.MaxValue, attributes: [2]),
            long.MaxValue);

        RelationTestSupport.AssertFailure(update, ErrorCode.ValidationFailed, RelationErrorReasons.VersionOverflow);
    }

    [Fact]
    public void Restore_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<RelationService> result = RelationService.Restore(null);

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_SchemaIdMismatch_ReturnsSchemaMismatch()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot() with { Schema = new SchemaId("gsr.other.snapshot") };

        Result<RelationService> result = RelationService.Restore(snapshot);

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_SchemaVersionMismatch_ReturnsSchemaMismatch()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot() with { SchemaVersion = 2 };

        Result<RelationService> result = RelationService.Restore(snapshot);

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_NullTypesCollection_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot() with { Types = null! };

        Result<RelationService> result = RelationService.Restore(snapshot);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullEdgesCollection_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot() with { Edges = null! };

        Result<RelationService> result = RelationService.Restore(snapshot);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullIdempotencyCollection_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot() with { IdempotencyRecords = null! };

        Result<RelationService> result = RelationService.Restore(snapshot);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DuplicateTypeEntry_ReturnsDuplicateIdentity()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot();
        RelationGraphSnapshot duplicate = snapshot with { Types = [snapshot.Types[0], snapshot.Types[0]] };

        Result<RelationService> result = RelationService.Restore(duplicate);

        RelationTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, RelationErrorReasons.RelationTypeAlreadyRegistered);
    }

    [Fact]
    public void Restore_InvalidTypeDescriptor_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot();
        RelationTypeSnapshot invalidType = snapshot.Types[0] with
        {
            Multiplicity = (RelationMultiplicity)0,
        };
        RelationGraphSnapshot corrupted = snapshot with { Types = [invalidType] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidRelationTypeDescriptor);
    }

    [Fact]
    public void Restore_InvalidKindRuleDescriptor_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot();
        RelationTypeSnapshot invalidType = snapshot.Types[0] with
        {
            AllowAnySourceKind = true,
            SourceKinds = [RelationTestSupport.Kind("actor")],
        };
        RelationGraphSnapshot corrupted = snapshot with { Types = [invalidType] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidRelationTypeDescriptor);
    }

    [Fact]
    public void Restore_NullTypeKindList_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot();
        RelationTypeSnapshot invalidType = snapshot.Types[0] with
        {
            SourceKinds = null!,
        };
        RelationGraphSnapshot corrupted = snapshot with { Types = [invalidType] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullTargetKindList_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = EmptySnapshot();
        RelationTypeSnapshot invalidType = snapshot.Types[0] with
        {
            TargetKinds = null!,
        };
        RelationGraphSnapshot corrupted = snapshot with { Types = [invalidType] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DuplicateEdgeSnapshot_ReturnsDuplicateIdentity()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot duplicate = snapshot with { Edges = [snapshot.Edges[0], snapshot.Edges[0]] };

        Result<RelationService> result = RelationService.Restore(duplicate);

        RelationTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_EdgesViolatingUniqueKey_ReturnsDomainRejected()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationEdgeSnapshot first = snapshot.Edges[0];
        RelationEdgeSnapshot second = first with
        {
            Id = new RelationEdgeId(new StableId(9, 2)),
        };
        RelationIdempotencySnapshot secondRecord = snapshot.IdempotencyRecords[0] with
        {
            Key = new IdempotencyKey("key.second"),
            EdgeId = second.Id,
            RequestFingerprint = new string('b', 64),
        };
        RelationGraphSnapshot corrupted = snapshot with
        {
            Edges = [first, second],
            IdempotencyRecords = [snapshot.IdempotencyRecords[0], secondRecord],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.UniqueKeyConflict);
    }

    [Fact]
    public void Restore_EdgeWithoutIdempotencyRecord_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot corrupted = snapshot with { IdempotencyRecords = [] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DuplicateIdempotencyKey_ReturnsDuplicateIdentity()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot corrupted = snapshot with
        {
            IdempotencyRecords = [snapshot.IdempotencyRecords[0], snapshot.IdempotencyRecords[0]],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_DuplicateIdempotencyEdgeIdentity_ReturnsDuplicateIdentity()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationIdempotencySnapshot second = snapshot.IdempotencyRecords[0] with
        {
            Key = new IdempotencyKey("key.second"),
            RequestFingerprint = new string('b', 64),
        };
        RelationGraphSnapshot corrupted = snapshot with
        {
            IdempotencyRecords = [snapshot.IdempotencyRecords[0], second],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_InvalidIdempotencyFingerprint_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationIdempotencySnapshot badRecord = snapshot.IdempotencyRecords[0] with
        {
            RequestFingerprint = "not-a-fingerprint",
        };
        RelationGraphSnapshot corrupted = snapshot with { IdempotencyRecords = [badRecord] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_InvalidIdempotencyKeyInSnapshot_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationIdempotencySnapshot badRecord = snapshot.IdempotencyRecords[0] with
        {
            Key = new IdempotencyKey("bad\nkey"),
        };
        RelationGraphSnapshot corrupted = snapshot with { IdempotencyRecords = [badRecord] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidIdempotencyKey);
    }

    [Fact]
    public void Restore_EdgeWithNonPositiveVersion_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot corrupted = snapshot with
        {
            Edges = [snapshot.Edges[0] with { Version = 0 }],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidVersion);
    }

    [Fact]
    public void Restore_EdgeWithEmptyIdentity_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot corrupted = snapshot with
        {
            Edges = [snapshot.Edges[0] with { Id = default }],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_EdgeWithUnregisteredType_ReturnsValidationFailed()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot corrupted = snapshot with { Types = [] };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.RelationTypeNotRegistered);
    }

    [Fact]
    public void Restore_EdgeWithCrossWorldEndpoints_ReturnsWrongWorld()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        ObjectRef foreign = RelationTestSupport.Ref(2, world: RelationTestSupport.OtherWorld);
        RelationGraphSnapshot corrupted = snapshot with
        {
            Edges = [snapshot.Edges[0] with { Target = foreign }],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.WrongWorld, RelationErrorReasons.EndpointWorldMismatch);
    }

    [Fact]
    public void Restore_EdgeWithMismatchedAttributesSchema_ReturnsSchemaMismatch()
    {
        RelationGraphSnapshot snapshot = SnapshotWithSingleEdge();
        RelationGraphSnapshot corrupted = snapshot with
        {
            Edges = [snapshot.Edges[0] with { AttributesSchema = new SchemaId("gsr.other.schema") }],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.AttributesSchemaMismatch);
    }

    [Fact]
    public void Restore_EdgeWithDisallowedKind_ReturnsDomainRejected()
    {
        RelationService original = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                allowAnySourceKind: false,
                sourceKinds: [RelationTestSupport.Kind("actor")]));
        AddEdge(original, RelationTestSupport.Ref(1, kind: "actor"), RelationTestSupport.Ref(2), edgeId: 1);
        RelationGraphSnapshot snapshot = original.ExportSnapshot();
        ObjectRef invalidSource = RelationTestSupport.Ref(1, kind: "item");
        RelationGraphSnapshot corrupted = snapshot with
        {
            Edges = [snapshot.Edges[0] with { Source = invalidSource }],
        };

        Result<RelationService> result = RelationService.Restore(corrupted);

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.EndpointKindNotAllowed);
    }

    [Fact]
    public void Restore_InvalidSnapshot_LeavesExistingServiceUnchanged()
    {
        RelationService existing = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(2);
        AddEdge(existing, source, target, edgeId: 1, attributes: [1]);
        RelationGraphSnapshot before = existing.ExportSnapshot();

        Result<RelationService> failed = RelationService.Restore(before with
        {
            Edges = [before.Edges[0] with { Id = default }],
        });

        Assert.False(failed.IsSuccess);
        AssertSnapshotsEquivalent(before, existing.ExportSnapshot());
        Assert.Single(existing.QueryOutgoing(source, DefaultType));
        Assert.True(existing.ValidateIndexConsistency().IsSuccess);
    }

    private static RelationGraphSnapshot EmptySnapshot()
    {
        return RelationTestSupport.Service(RelationTestSupport.Descriptor()).ExportSnapshot();
    }

    private static RelationGraphSnapshot SnapshotWithSingleEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        AddEdge(service, RelationTestSupport.Ref(1), RelationTestSupport.Ref(2), edgeId: 1, attributes: [1]);
        return service.ExportSnapshot();
    }

    private static RelationEdgeId AddEdge(
        RelationService service,
        ObjectRef source,
        ObjectRef target,
        ulong edgeId,
        byte[]? attributes = null,
        string type = RelationTestSupport.DefaultType,
        string key = "key.single")
    {
        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: edgeId, type: type, attributes: attributes),
            RelationTestSupport.Key(key));
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static RelationEdgeId AssertSuccessfulAdd(
        RelationService service,
        RelationEdge edge,
        IdempotencyKey key)
    {
        Result<RelationEdgeId> result = service.Add(edge, key);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static void AssertSnapshotsEquivalent(RelationGraphSnapshot expected, RelationGraphSnapshot actual)
    {
        Assert.Equal(expected.Schema, actual.Schema);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.Types.Count, actual.Types.Count);
        for (int index = 0; index < expected.Types.Count; index++)
        {
            RelationTypeSnapshot expectedType = expected.Types[index];
            RelationTypeSnapshot actualType = actual.Types[index];
            Assert.Equal(expectedType.Type, actualType.Type);
            Assert.Equal(expectedType.Multiplicity, actualType.Multiplicity);
            Assert.Equal(expectedType.UniqueKey, actualType.UniqueKey);
            Assert.Equal(expectedType.AllowAnySourceKind, actualType.AllowAnySourceKind);
            Assert.Equal(expectedType.SourceKinds.ToArray(), actualType.SourceKinds.ToArray());
            Assert.Equal(expectedType.AllowAnyTargetKind, actualType.AllowAnyTargetKind);
            Assert.Equal(expectedType.TargetKinds.ToArray(), actualType.TargetKinds.ToArray());
            Assert.Equal(expectedType.AttributesSchema, actualType.AttributesSchema);
            Assert.Equal(expectedType.AttributesSchemaVersion, actualType.AttributesSchemaVersion);
            Assert.Equal(expectedType.DeletePolicy, actualType.DeletePolicy);
            Assert.Equal(expectedType.AllowSelfEdge, actualType.AllowSelfEdge);
        }

        Assert.Equal(expected.Edges.Count, actual.Edges.Count);
        for (int index = 0; index < expected.Edges.Count; index++)
        {
            RelationEdgeSnapshot expectedEdge = expected.Edges[index];
            RelationEdgeSnapshot actualEdge = actual.Edges[index];
            Assert.Equal(expectedEdge.Id, actualEdge.Id);
            Assert.Equal(expectedEdge.Type, actualEdge.Type);
            Assert.Equal(expectedEdge.Source, actualEdge.Source);
            Assert.Equal(expectedEdge.Target, actualEdge.Target);
            Assert.Equal(expectedEdge.Version, actualEdge.Version);
            Assert.Equal(expectedEdge.AttributesSchema, actualEdge.AttributesSchema);
            Assert.Equal(expectedEdge.AttributesSchemaVersion, actualEdge.AttributesSchemaVersion);
            Assert.Equal(expectedEdge.Attributes.ToArray(), actualEdge.Attributes.ToArray());
        }

        Assert.Equal(expected.IdempotencyRecords.Count, actual.IdempotencyRecords.Count);
        for (int index = 0; index < expected.IdempotencyRecords.Count; index++)
        {
            Assert.Equal(expected.IdempotencyRecords[index], actual.IdempotencyRecords[index]);
        }
    }
}
