using System.Runtime.InteropServices;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationServiceAddTests
{
    private static readonly ObjectRef Source = RelationTestSupport.Ref(1);
    private static readonly ObjectRef Target = RelationTestSupport.Ref(2);

    [Fact]
    public void Add_ValidEdge_ReturnsEdgeIdAndStoresInitialVersionOne()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(
            Source,
            Target,
            edgeId: 7,
            attributes: RelationTestSupport.Bytes(1, 2, 3));
        RelationEdgeId expectedId = new(new StableId(9, 7));

        Result<RelationEdgeId> result = service.Add(edge, RelationTestSupport.Key());

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedId, result.Value);
        IReadOnlyList<RelationEdge> outgoing = service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType));
        Assert.Single(outgoing);
        RelationTestSupport.AssertEdge(
            outgoing[0],
            expectedId,
            Source,
            Target,
            1,
            RelationTestSupport.Bytes(1, 2, 3));
    }

    [Fact]
    public void Add_EmptyEdgeId_DeterministicallyDerivesSameIdAcrossServices()
    {
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor();
        RelationEdge edge = RelationTestSupport.Edge(Source, Target, attributes: RelationTestSupport.Bytes(4, 5));
        IdempotencyKey key = RelationTestSupport.Key("derive.key");
        RelationService first = RelationTestSupport.Service(descriptor);
        RelationService second = RelationTestSupport.Service(descriptor);

        Result<RelationEdgeId> firstResult = first.Add(edge, key);
        Result<RelationEdgeId> secondResult = second.Add(edge, key);

        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsSuccess);
        Assert.False(firstResult.Value.IsEmpty);
        Assert.Equal(firstResult.Value, secondResult.Value);
        RelationEdge queried = Assert.Single(
            first.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Equal(firstResult.Value, queried.Id);
    }

    [Fact]
    public void Add_EmptyEdgeIdDifferentKeys_WithNoUniqueKey_ProducesDistinctIds()
    {
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor(
            uniqueKey: RelationUniqueKeyKind.None);
        RelationService service = RelationTestSupport.Service(descriptor);
        RelationEdge edge = RelationTestSupport.Edge(Source, Target);

        Result<RelationEdgeId> first = service.Add(edge, RelationTestSupport.Key("key.a"));
        Result<RelationEdgeId> second = service.Add(edge, RelationTestSupport.Key("key.b"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Value, second.Value);
        Assert.Equal(2, service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)).Count);
    }

    [Fact]
    public void Add_ExplicitEdgeIdAlreadyActiveWithDifferentKey_ReturnsDuplicateIdentity()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(Source, Target, edgeId: 11);
        Assert.True(service.Add(edge, RelationTestSupport.Key("key.1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, RelationTestSupport.Ref(3), edgeId: 11),
            RelationTestSupport.Key("key.2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, RelationErrorReasons.EdgeAlreadyExists);
        Assert.Single(service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void Add_ExplicitEdgeIdAfterRemoved_ReturnsDuplicateIdentity()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(Source, Target, edgeId: 12);
        Assert.True(service.Add(edge, RelationTestSupport.Key("key.1")).IsSuccess);
        Assert.True(service.Remove(new RelationEdgeId(new StableId(9, 12)), 1).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 12),
            RelationTestSupport.Key("key.2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, RelationErrorReasons.EdgeAlreadyExists);
        Assert.Empty(service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void Add_InputAttributesMutatedAfterAdd_StoredAttributesAreIsolated()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        byte[] input = RelationTestSupport.Bytes(1, 2, 3);
        Result<RelationEdgeId> added = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 20, attributes: input),
            RelationTestSupport.Key());

        input[0] = 99;

        RelationEdge stored = Assert.Single(
            service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.True(added.IsSuccess);
        Assert.Equal([1, 2, 3], stored.Attributes.ToArray());
    }

    [Fact]
    public void Add_ValidEdge_PreservesSchemaVersionFields()
    {
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor(
            schema: "gsr.schema.custom",
            schemaVersion: 4);
        RelationService service = RelationTestSupport.Service(descriptor);
        RelationEdge edge = RelationTestSupport.Edge(
            Source,
            Target,
            edgeId: 21,
            schema: "gsr.schema.custom",
            schemaVersion: 4,
            attributes: RelationTestSupport.Bytes(8));

        Assert.True(service.Add(edge, RelationTestSupport.Key()).IsSuccess);

        RelationEdge stored = Assert.Single(
            service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        RelationTestSupport.AssertEdge(
            stored,
            new RelationEdgeId(new StableId(9, 21)),
            Source,
            Target,
            1,
            RelationTestSupport.Bytes(8),
            expectedSchema: "gsr.schema.custom",
            expectedSchemaVersion: 4);
    }

    [Fact]
    public void Add_NullEdge_ReturnsInvalidArgument()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(null!, RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.InvalidEdge);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData("bad\nkey")]
    public void Add_InvalidIdempotencyKey_ReturnsInvalidArgument(string? keyValue)
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 22),
            new IdempotencyKey(keyValue!));

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.InvalidIdempotencyKey);
    }

    [Fact]
    public void Add_OverlongIdempotencyKey_ReturnsInvalidArgument()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 23),
            new IdempotencyKey(new string('k', 257)));

        RelationTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, RelationErrorReasons.InvalidIdempotencyKey);
    }

    [Fact]
    public void Add_UnregisteredRelationType_ReturnsValidationFailed()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 24, type: "test.relation.unknown"),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.RelationTypeNotRegistered);
    }

    [Fact]
    public void Add_InvalidRelationTypeId_ReturnsValidationFailed()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 25, type: "bad type"),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidRelationTypeId);
    }

    [Fact]
    public void Add_EmptySourceReference_ReturnsValidationFailed()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(default, Target, edgeId: 26),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidEdge);
    }

    [Fact]
    public void Add_EmptyTargetReference_ReturnsValidationFailed()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, default, edgeId: 27),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidEdge);
    }

    [Fact]
    public void Add_EndpointsInDifferentWorlds_ReturnsWrongWorld()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef foreignTarget = RelationTestSupport.Ref(2, world: RelationTestSupport.OtherWorld);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, foreignTarget, edgeId: 28),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.WrongWorld, RelationErrorReasons.EndpointWorldMismatch);
        Assert.Empty(service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void Add_SourceKindNotAllowed_ReturnsDomainRejected()
    {
        ObjectKindId actor = RelationTestSupport.Kind("actor");
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor(
            allowAnySourceKind: false,
            sourceKinds: [actor]);
        RelationService service = RelationTestSupport.Service(descriptor);
        ObjectRef invalidSource = RelationTestSupport.Ref(1, kind: "item");

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(invalidSource, Target, edgeId: 29),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.EndpointKindNotAllowed);
    }

    [Fact]
    public void Add_TargetKindNotAllowed_ReturnsDomainRejected()
    {
        ObjectKindId actor = RelationTestSupport.Kind("actor");
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor(
            allowAnyTargetKind: false,
            targetKinds: [actor]);
        RelationService service = RelationTestSupport.Service(descriptor);
        ObjectRef invalidTarget = RelationTestSupport.Ref(2, kind: "item");

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, invalidTarget, edgeId: 30),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.EndpointKindNotAllowed);
    }

    [Fact]
    public void Add_SelfEdgeWhenNotAllowed_ReturnsDomainRejected()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Source, edgeId: 31),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.SelfEdgeNotAllowed);
    }

    [Fact]
    public void Add_SelfEdgeWhenAllowed_ReturnsSuccess()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(allowSelfEdge: true));

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Source, edgeId: 32),
            RelationTestSupport.Key());

        Assert.True(result.IsSuccess);
        Assert.Single(service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Single(service.QueryIncoming(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void Add_AttributesSchemaIdMismatch_ReturnsSchemaMismatch()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 33, schema: "gsr.schema.other"),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.AttributesSchemaMismatch);
    }

    [Fact]
    public void Add_AttributesSchemaVersionMismatch_ReturnsSchemaMismatch()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor(schemaVersion: 2));

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 34, schemaVersion: 1),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, RelationErrorReasons.AttributesSchemaMismatch);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public void Add_NonInitialVersion_ReturnsValidationFailed(long version)
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 35, version: version),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.InvalidVersion);
    }

    [Fact]
    public void Add_EndpointValidatorReportsMissing_ReturnsNotFound()
    {
        StubEndpointValidator validator = new();
        validator.SetMissing(Source);
        RelationService service = RelationTestSupport.ServiceWithValidator(
            validator,
            RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 36),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.NotFound, RelationErrorReasons.EndpointMissing);
    }

    [Fact]
    public void Add_EndpointValidatorReportsRetiring_ReturnsObjectRetiring()
    {
        StubEndpointValidator validator = new();
        validator.SetAlive(Source);
        validator.SetRetiring(Target);
        RelationService service = RelationTestSupport.ServiceWithValidator(
            validator,
            RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 37),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ObjectRetiring, RelationErrorReasons.EndpointRetiring);
    }

    [Fact]
    public void Add_EndpointValidatorReturnsFailure_PropagatesError()
    {
        StubEndpointValidator validator = new();
        validator.SetFailure(Source, ErrorCode.StaleHandle, "STALE_HANDLE");
        RelationService service = RelationTestSupport.ServiceWithValidator(
            validator,
            RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 38),
            RelationTestSupport.Key());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
        Assert.Equal("STALE_HANDLE", result.Error.Message);
    }

    [Fact]
    public void Add_EndpointValidatorReturnsDifferentReference_ReturnsValidationFailed()
    {
        StubEndpointValidator validator = new();
        validator.SetValidation(Source, new RelationEndpointValidation(Target, RelationEndpointState.Alive));
        RelationService service = RelationTestSupport.ServiceWithValidator(
            validator,
            RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 39),
            RelationTestSupport.Key());

        RelationTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, RelationErrorReasons.EndpointValidatorMismatch);
    }

    [Fact]
    public void Add_AllEndpointsAlive_SucceedsAndInvokesValidatorTwice()
    {
        StubEndpointValidator validator = new();
        validator.SetAlive(Source);
        validator.SetAlive(Target);
        RelationService service = RelationTestSupport.ServiceWithValidator(
            validator,
            RelationTestSupport.Descriptor());

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 40),
            RelationTestSupport.Key());

        Assert.True(result.IsSuccess);
        Assert.Equal(2, validator.CallCount);
    }

    [Fact]
    public void Add_SameKeySameRequest_ReplaysOriginalEdgeIdWithoutDuplicate()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(
            Source,
            Target,
            edgeId: 41,
            attributes: RelationTestSupport.Bytes(6, 7));
        IdempotencyKey key = RelationTestSupport.Key("replay.key");

        Result<RelationEdgeId> first = service.Add(edge, key);
        Result<RelationEdgeId> second = service.Add(edge, key);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        RelationEdge stored = Assert.Single(
            service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Equal(first.Value, stored.Id);
    }

    [Fact]
    public void Add_SameKeySameRequestAfterRemove_ReturnsOriginalIdWithoutReadding()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(Source, Target, edgeId: 42);
        IdempotencyKey key = RelationTestSupport.Key("replay.removed");
        Assert.True(service.Add(edge, key).IsSuccess);
        Assert.True(service.Remove(new RelationEdgeId(new StableId(9, 42)), 1).IsSuccess);

        Result<RelationEdgeId> replay = service.Add(edge, key);

        Assert.True(replay.IsSuccess);
        Assert.Equal(new RelationEdgeId(new StableId(9, 42)), replay.Value);
        Assert.Empty(service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void Add_SameKeyDifferentAttributes_ReturnsConcurrencyConflict()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        IdempotencyKey key = RelationTestSupport.Key("conflict.key");
        Assert.True(service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 43, attributes: RelationTestSupport.Bytes(1)),
            key).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 43, attributes: RelationTestSupport.Bytes(2)),
            key);

        RelationTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, RelationErrorReasons.IdempotencyConflict);
        RelationEdge stored = Assert.Single(
            service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Equal([1], stored.Attributes.ToArray());
    }

    [Fact]
    public void Add_SameKeyDifferentEdgeIdentity_ReturnsConcurrencyConflict()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        IdempotencyKey key = RelationTestSupport.Key("conflict.identity");
        Assert.True(service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 44),
            key).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 45),
            key);

        RelationTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, RelationErrorReasons.IdempotencyConflict);
    }

    [Fact]
    public void Add_SameEndpointsDifferentKey_ReturnsDomainRejectedUniqueKeyConflict()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        Assert.True(service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 46),
            RelationTestSupport.Key("unique.a")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 47),
            RelationTestSupport.Key("unique.b"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.UniqueKeyConflict);
        Assert.Single(service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
    }

    [Fact]
    public void Add_SameEndpointsDifferentKeyWithNoUniqueKey_AllowsParallelEdges()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.None));
        Assert.True(service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 48),
            RelationTestSupport.Key("parallel.a")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 49),
            RelationTestSupport.Key("parallel.b"));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)).Count);
    }

    [Fact]
    public void Add_SameEndpointsUnderDifferentTypes_BothSucceed()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor("type.alpha"),
            RelationTestSupport.Descriptor("type.beta"));

        Result<RelationEdgeId> first = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 50, type: "type.alpha"),
            RelationTestSupport.Key("type.a"));
        Result<RelationEdgeId> second = service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 51, type: "type.beta"),
            RelationTestSupport.Key("type.b"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Single(service.QueryOutgoing(Source, new RelationTypeId("type.alpha")));
        Assert.Single(service.QueryOutgoing(Source, new RelationTypeId("type.beta")));
    }

    [Fact]
    public void Add_ReplayAfterEndpointBecomesMissing_ReturnsOriginalIdWithoutValidatorCall()
    {
        StubEndpointValidator validator = new();
        validator.SetAlive(Source);
        validator.SetAlive(Target);
        RelationService service = RelationTestSupport.ServiceWithValidator(
            validator,
            RelationTestSupport.Descriptor());
        RelationEdge edge = RelationTestSupport.Edge(Source, Target, edgeId: 52);
        IdempotencyKey key = RelationTestSupport.Key("replay.validator");
        Assert.True(service.Add(edge, key).IsSuccess);
        validator.SetMissing(Source);
        int callsBeforeReplay = validator.CallCount;

        Result<RelationEdgeId> replay = service.Add(edge, key);

        Assert.True(replay.IsSuccess);
        Assert.Equal(callsBeforeReplay, validator.CallCount);
    }

    [Fact]
    public void QueryOutgoing_ReturnedAttributesMutation_DoesNotAffectStoredEdge()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        Assert.True(service.Add(
            RelationTestSupport.Edge(Source, Target, edgeId: 53, attributes: RelationTestSupport.Bytes(10, 20)),
            RelationTestSupport.Key()).IsSuccess);

        RelationEdge first = Assert.Single(
            service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.True(MemoryMarshal.TryGetArray(first.Attributes, out ArraySegment<byte> segment));
        segment.Array![0] = 99;

        RelationEdge second = Assert.Single(
            service.QueryOutgoing(Source, new RelationTypeId(RelationTestSupport.DefaultType)));
        Assert.Equal([10, 20], second.Attributes.ToArray());
    }
}
