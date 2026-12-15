using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

internal static class RelationTestSupport
{
    internal const string DefaultType = "test.relation.link";
    internal const string DefaultSchema = "gsr.relation.schema.test";
    internal const string DefaultKey = "key.default";

    internal static WorldId World { get; } = new(10, 20);

    internal static WorldId OtherWorld { get; } = new(10, 21);

    internal static ObjectKindId Kind(string value = "test.object")
    {
        Result<ObjectKindId> result = ObjectKindId.Create(value);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    internal static ObjectRef Ref(ulong low, string kind = "test.object", WorldId? world = null)
    {
        return Ref(3, low, kind, world);
    }

    internal static ObjectRef Ref(ulong high, ulong low, string kind = "test.object", WorldId? world = null)
    {
        Result<ObjectRef> result = ObjectRef.Create(world ?? World, Kind(kind), new StableId(high, low));
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    internal static RelationTypeDescriptor Descriptor(
        string type = DefaultType,
        RelationMultiplicity multiplicity = RelationMultiplicity.ManyToMany,
        RelationUniqueKeyKind uniqueKey = RelationUniqueKeyKind.SourceTarget,
        bool allowAnySourceKind = true,
        IReadOnlyList<ObjectKindId>? sourceKinds = null,
        bool allowAnyTargetKind = true,
        IReadOnlyList<ObjectKindId>? targetKinds = null,
        string schema = DefaultSchema,
        int schemaVersion = 1,
        RelationEndpointDeletePolicy deletePolicy = RelationEndpointDeletePolicy.Cascade,
        bool allowSelfEdge = false)
    {
        return new RelationTypeDescriptor(
            new RelationTypeId(type),
            multiplicity,
            uniqueKey,
            CreateRule(allowAnySourceKind, sourceKinds),
            CreateRule(allowAnyTargetKind, targetKinds),
            new SchemaId(schema),
            schemaVersion,
            deletePolicy,
            allowSelfEdge);
    }

    private static RelationEndpointKindRule CreateRule(bool allowAny, IReadOnlyList<ObjectKindId>? kinds)
    {
        if (allowAny)
        {
            return RelationEndpointKindRule.Any;
        }

        Result<RelationEndpointKindRule> rule = RelationEndpointKindRule.Create(false, kinds);
        if (!rule.IsSuccess)
        {
            throw new InvalidOperationException(rule.Error.Message);
        }

        return rule.Value;
    }

    internal static RelationTypeRegistry RegistryOf(params RelationTypeDescriptor[] descriptors)
    {
        RelationTypeRegistry registry = new();
        foreach (RelationTypeDescriptor descriptor in descriptors)
        {
            Result<Unit> registered = registry.Register(descriptor);
            if (!registered.IsSuccess)
            {
                throw new InvalidOperationException(registered.Error.Message);
            }
        }

        return registry;
    }

    internal static RelationService Service(params RelationTypeDescriptor[] descriptors)
    {
        return new RelationService(RegistryOf(descriptors));
    }

    internal static RelationService ServiceWithValidator(
        IRelationEndpointValidator validator,
        params RelationTypeDescriptor[] descriptors)
    {
        return new RelationService(RegistryOf(descriptors), validator);
    }

    internal static RelationEdge Edge(
        ObjectRef source,
        ObjectRef target,
        ulong? edgeId = null,
        string type = DefaultType,
        long version = 1,
        string schema = DefaultSchema,
        int schemaVersion = 1,
        byte[]? attributes = null)
    {
        RelationEdgeId id = edgeId.HasValue
            ? new RelationEdgeId(new StableId(9, edgeId.Value))
            : default;
        return new RelationEdge(
            id,
            new RelationTypeId(type),
            source,
            target,
            version,
            new SchemaId(schema),
            schemaVersion,
            attributes is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(attributes));
    }

    internal static IdempotencyKey Key(string value = DefaultKey) => new(value);

    internal static byte[] Bytes(params byte[] values) => values;

    internal static void AssertEdge(
        RelationEdge actual,
        RelationEdgeId expectedId,
        ObjectRef expectedSource,
        ObjectRef expectedTarget,
        long expectedVersion,
        byte[]? expectedAttributes = null,
        string expectedType = DefaultType,
        string expectedSchema = DefaultSchema,
        int expectedSchemaVersion = 1)
    {
        Assert.Equal(expectedId, actual.Id);
        Assert.Equal(new RelationTypeId(expectedType), actual.Type);
        Assert.Equal(expectedSource, actual.Source);
        Assert.Equal(expectedTarget, actual.Target);
        Assert.Equal(expectedVersion, actual.Version);
        Assert.Equal(new SchemaId(expectedSchema), actual.AttributesSchema);
        Assert.Equal(expectedSchemaVersion, actual.AttributesSchemaVersion);
        Assert.Equal(expectedAttributes ?? [], actual.Attributes.ToArray());
    }

    internal static GsrError AssertFailure<T>(Result<T> result, ErrorCode expectedCode, string expectedReason)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedCode, result.Error.Code);
        Assert.Equal(expectedReason, result.Error.Message);
        return result.Error;
    }
}

internal sealed class StubEndpointValidator : IRelationEndpointValidator
{
    private readonly Dictionary<ObjectRef, Result<RelationEndpointValidation>> _results = new();

    public int CallCount { get; private set; }

    public void SetAlive(ObjectRef endpoint)
    {
        _results[endpoint] = Result<RelationEndpointValidation>.Success(
            new RelationEndpointValidation(endpoint, RelationEndpointState.Alive));
    }

    public void SetRetiring(ObjectRef endpoint)
    {
        _results[endpoint] = Result<RelationEndpointValidation>.Success(
            new RelationEndpointValidation(endpoint, RelationEndpointState.Retiring));
    }

    public void SetMissing(ObjectRef endpoint)
    {
        _results[endpoint] = Result<RelationEndpointValidation>.Success(
            new RelationEndpointValidation(endpoint, RelationEndpointState.Missing));
    }

    public void SetFailure(ObjectRef endpoint, ErrorCode code, string message)
    {
        _results[endpoint] = Result<RelationEndpointValidation>.Failure(new GsrError(code, message));
    }

    public void SetValidation(ObjectRef endpoint, RelationEndpointValidation validation)
    {
        _results[endpoint] = Result<RelationEndpointValidation>.Success(validation);
    }

    public Result<RelationEndpointValidation> ValidateEndpoint(ObjectRef endpoint)
    {
        CallCount++;
        if (_results.TryGetValue(endpoint, out Result<RelationEndpointValidation> result))
        {
            return result;
        }

        return Result<RelationEndpointValidation>.Failure(new GsrError(
            ErrorCode.NotFound,
            RelationErrorReasons.EndpointMissing,
            "No validation configured for endpoint."));
    }
}
