using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationTypeRegistryTests
{
    [Fact]
    public void RelationTypeId_CreateWithValidValue_ReturnsCanonicalId()
    {
        Result<RelationTypeId> result = RelationTypeId.Create("org.member");

        Assert.True(result.IsSuccess);
        Assert.Equal("org.member", result.Value.Value);
        Assert.True(result.Value.IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad ")]
    [InlineData("bad id")]
    [InlineData("bad/id")]
    public void RelationTypeId_CreateWithInvalidValue_ReturnsInvalidArgument(string? value)
    {
        Result<RelationTypeId> result = RelationTypeId.Create(value);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RelationTypeId_CreateWithOverlongValue_ReturnsInvalidArgument()
    {
        Result<RelationTypeId> result = RelationTypeId.Create(new string('a', 129));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RelationTypeId_DefaultValue_IsInvalid()
    {
        RelationTypeId id = default;

        Assert.False(id.IsValid);
    }

    [Fact]
    public void RelationTypeId_CompareToDifferingCase_UsesOrdinalComparison()
    {
        RelationTypeId upper = new("B.type");
        RelationTypeId lower = new("a.type");

        Assert.True(upper.CompareTo(lower) < 0);
    }

    [Fact]
    public void RelationEdgeId_CreateWithEmptyStableId_ReturnsInvalidArgument()
    {
        Result<RelationEdgeId> result = RelationEdgeId.Create(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RelationEdgeId_CreateWithNonEmptyStableId_ReturnsSuccess()
    {
        RelationEdgeId id = new(new StableId(1, 2));

        Assert.False(id.IsEmpty);
        Assert.Equal(0, id.CompareTo(new RelationEdgeId(new StableId(1, 2))));
    }

    [Fact]
    public void EndpointKindRule_CreateExplicitKinds_SortsAndAllowsOnlyListedKinds()
    {
        ObjectKindId item = RelationTestSupport.Kind("item");
        ObjectKindId actor = RelationTestSupport.Kind("actor");

        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(false, [item, actor]);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.AllowAny);
        Assert.Equal([actor, item], result.Value.Kinds);
        Assert.True(result.Value.Allows(actor));
        Assert.True(result.Value.Allows(item));
        Assert.False(result.Value.Allows(RelationTestSupport.Kind("other")));
    }

    [Fact]
    public void EndpointKindRule_CreateWildcard_HasNoExplicitKindsAndAllowsAnyKind()
    {
        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(true, null);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.AllowAny);
        Assert.Empty(result.Value.Kinds);
        Assert.True(result.Value.Allows(RelationTestSupport.Kind("anything")));
    }

    [Fact]
    public void EndpointKindRule_CreateWildcardWithExplicitKinds_ReturnsValidationFailed()
    {
        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(
            true,
            [RelationTestSupport.Kind("actor")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EndpointKindRule_CreateExplicitWithNullKinds_ReturnsValidationFailed()
    {
        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(false, null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EndpointKindRule_CreateExplicitWithEmptyKinds_ReturnsValidationFailed()
    {
        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(false, []);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EndpointKindRule_CreateDuplicateKinds_ReturnsValidationFailed()
    {
        ObjectKindId actor = RelationTestSupport.Kind("actor");

        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(false, [actor, actor]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EndpointKindRule_CreateInvalidKind_ReturnsValidationFailed()
    {
        Result<RelationEndpointKindRule> result = RelationEndpointKindRule.Create(false, [default]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_ValidDescriptor_GetPreservesAllFields()
    {
        ObjectKindId actor = RelationTestSupport.Kind("actor");
        ObjectKindId item = RelationTestSupport.Kind("item");
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor(
            "org.member",
            RelationMultiplicity.OneToMany,
            RelationUniqueKeyKind.Target,
            allowAnySourceKind: false,
            sourceKinds: [actor],
            allowAnyTargetKind: false,
            targetKinds: [item],
            schema: "gsr.schema.member",
            schemaVersion: 3,
            deletePolicy: RelationEndpointDeletePolicy.Block,
            allowSelfEdge: true);

        Result<Unit> registered = registry.Register(descriptor);
        Result<RelationTypeDescriptor> fetched = registry.Get(new RelationTypeId("org.member"));

        Assert.True(registered.IsSuccess);
        Assert.True(fetched.IsSuccess);
        Assert.Equal(descriptor, fetched.Value);
        Assert.Equal(descriptor.Type, fetched.Value.Type);
        Assert.Equal(RelationMultiplicity.OneToMany, fetched.Value.Multiplicity);
        Assert.Equal(RelationUniqueKeyKind.Target, fetched.Value.UniqueKey);
        Assert.Equal([actor], fetched.Value.SourceKinds.Kinds);
        Assert.Equal([item], fetched.Value.TargetKinds.Kinds);
        Assert.Equal(new SchemaId("gsr.schema.member"), fetched.Value.AttributesSchema);
        Assert.Equal(3, fetched.Value.AttributesSchemaVersion);
        Assert.Equal(RelationEndpointDeletePolicy.Block, fetched.Value.DeletePolicy);
        Assert.True(fetched.Value.AllowSelfEdge);
    }

    [Fact]
    public void Register_NullDescriptor_ReturnsInvalidArgument()
    {
        RelationTypeRegistry registry = new();

        Result<Unit> result = registry.Register(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_InvalidTypeId_ReturnsValidationFailed()
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            Type = new RelationTypeId("bad type"),
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(255)]
    public void Register_UndefinedMultiplicity_ReturnsValidationFailed(int rawValue)
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            Multiplicity = (RelationMultiplicity)rawValue,
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(255)]
    public void Register_UndefinedUniqueKey_ReturnsValidationFailed(int rawValue)
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            UniqueKey = (RelationUniqueKeyKind)rawValue,
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullSourceKinds_ReturnsValidationFailed()
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            SourceKinds = null!,
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullTargetKinds_ReturnsValidationFailed()
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            TargetKinds = null!,
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad schema")]
    public void Register_InvalidAttributesSchemaId_ReturnsValidationFailed(string? schema)
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            AttributesSchema = new SchemaId(schema!),
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Register_NonPositiveAttributesSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            AttributesSchemaVersion = schemaVersion,
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(255)]
    public void Register_UndefinedDeletePolicy_ReturnsValidationFailed(int rawValue)
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor() with
        {
            DeletePolicy = (RelationEndpointDeletePolicy)rawValue,
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_OneToManyWithUniqueSource_ReturnsValidationFailed()
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor(
            multiplicity: RelationMultiplicity.OneToMany,
            uniqueKey: RelationUniqueKeyKind.Source);

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_SameDescriptorTwice_ReturnsDuplicateIdentity()
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor descriptor = RelationTestSupport.Descriptor("org.duplicate");
        Assert.True(registry.Register(descriptor).IsSuccess);

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_SameTypeDifferentDescriptor_ReturnsDuplicateIdentityAndPreservesOriginal()
    {
        RelationTypeRegistry registry = new();
        RelationTypeDescriptor original = RelationTestSupport.Descriptor("org.duplicate");
        RelationTypeDescriptor conflicting = RelationTestSupport.Descriptor(
            "org.duplicate",
            multiplicity: RelationMultiplicity.OneToOne);
        Assert.True(registry.Register(original).IsSuccess);

        Result<Unit> result = registry.Register(conflicting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(RelationMultiplicity.ManyToMany, registry.Get(original.Type).Value.Multiplicity);
    }

    [Fact]
    public void Get_UnknownType_ReturnsNotFound()
    {
        RelationTypeRegistry registry = new();

        Result<RelationTypeDescriptor> result = registry.Get(new RelationTypeId("org.missing"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(RelationErrorReasons.RelationTypeNotRegistered, result.Error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bad type")]
    public void Get_InvalidTypeId_ReturnsInvalidArgument(string? value)
    {
        RelationTypeRegistry registry = new();

        Result<RelationTypeDescriptor> result = registry.Get(new RelationTypeId(value!));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Enumerate_RegisteredOutOfOrder_ReturnsOrdinalSortedSnapshot()
    {
        RelationTypeRegistry registry = new();
        Assert.True(registry.Register(RelationTestSupport.Descriptor("z.type")).IsSuccess);
        Assert.True(registry.Register(RelationTestSupport.Descriptor("a.type")).IsSuccess);
        Assert.True(registry.Register(RelationTestSupport.Descriptor("B.type")).IsSuccess);

        IReadOnlyList<RelationTypeDescriptor> first = registry.Enumerate();
        Assert.True(registry.Register(RelationTestSupport.Descriptor("c.type")).IsSuccess);
        IReadOnlyList<RelationTypeDescriptor> second = registry.Enumerate();

        Assert.Equal(
            [new RelationTypeId("B.type"), new RelationTypeId("a.type"), new RelationTypeId("z.type")],
            first.Select(descriptor => descriptor.Type).ToArray());
        Assert.Equal(4, second.Count);
        Assert.Equal(3, first.Count);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<RelationTypeDescriptor>)first).Add(RelationTestSupport.Descriptor("d.type")));
    }

    [Fact]
    public void Register_ConcurrentTypes_AllRegisteredInDeterministicOrder()
    {
        RelationTypeRegistry registry = new();
        const int Count = 32;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = registry.Register(RelationTestSupport.Descriptor($"type.{index:D2}"));
        });

        Assert.All(results, result => Assert.True(result.IsSuccess));
        RelationTypeId[] expected = Enumerable.Range(0, Count)
            .Select(index => new RelationTypeId($"type.{index:D2}"))
            .ToArray();
        Array.Sort(expected);
        Assert.Equal(expected, registry.Enumerate().Select(descriptor => descriptor.Type).ToArray());
    }

    [Fact]
    public void Register_ConcurrentSameType_OnlyOneSucceeds()
    {
        RelationTypeRegistry registry = new();
        const int Count = 16;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = registry.Register(RelationTestSupport.Descriptor("same.type"));
        });

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(Count - 1, results.Count(result => !result.IsSuccess));
        Assert.All(
            results.Where(result => !result.IsSuccess),
            result => Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code));
        Assert.Single(registry.Enumerate());
    }
}
