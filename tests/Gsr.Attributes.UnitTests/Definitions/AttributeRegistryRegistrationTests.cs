using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Xunit;

namespace Gsr.Attributes.UnitTests.Definitions;

public sealed class AttributeRegistryRegistrationTests
{
    private const long Q = 1L << 32;

    private static AttributeDefinition Definition(
        string id = "attr.health",
        string? schema = null,
        int schemaVersion = 1,
        string unitId = "gsr.unit.point",
        Fixed64? minimum = null,
        Fixed64? maximum = null,
        AttributeValue? defaultBase = null,
        IReadOnlyList<AttributeId>? derivedDependencies = null,
        IReadOnlyList<StackingGroupDefinition>? stackingGroups = null,
        bool enableExplain = true)
    {
        Fixed64 minimumValue = minimum ?? Fixed64.FromRaw(0);
        Fixed64 maximumValue = maximum ?? Fixed64.FromRaw(100 * Q);
        AttributeValue defaultBaseValue = defaultBase ?? new AttributeValue(Fixed64.FromRaw(50 * Q), unitId);
        return new AttributeDefinition(
            new AttributeId(id),
            new SchemaId(schema ?? "gsr.attribute.schema." + id),
            schemaVersion,
            unitId,
            minimumValue,
            maximumValue,
            defaultBaseValue,
            derivedDependencies ?? Array.Empty<AttributeId>(),
            stackingGroups ?? Array.Empty<StackingGroupDefinition>(),
            enableExplain);
    }

    [Fact]
    public void Register_ValidDefinition_ReturnsSuccess()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_DefinitionWithDependenciesAndGroups_GetPreservesAllFields()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition("attr.base")).IsSuccess);
        StackingGroupDefinition[] groups =
        [
            new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 5),
            new StackingGroupDefinition("multiplier", StackingPolicy.DiminishingReturns, 10, 1),
        ];
        AttributeDefinition definition = Definition(
            "attr.derived",
            minimum: Fixed64.FromRaw(-10 * Q),
            maximum: Fixed64.FromRaw(20 * Q),
            defaultBase: new AttributeValue(Fixed64.FromRaw(5 * Q), "gsr.unit.point"),
            derivedDependencies: [new AttributeId("attr.base")],
            stackingGroups: groups,
            enableExplain: false);
        Assert.True(registry.Register(definition).IsSuccess);

        Result<AttributeDefinition> result = registry.Get(new AttributeId("attr.derived"));

        Assert.True(result.IsSuccess);
        AttributeDefinition actual = result.Value;
        Assert.Equal(new AttributeId("attr.derived"), actual.Id);
        Assert.Equal(new SchemaId("gsr.attribute.schema.attr.derived"), actual.Schema);
        Assert.Equal(1, actual.SchemaVersion);
        Assert.Equal("gsr.unit.point", actual.UnitId);
        Assert.Equal(-10 * Q, actual.Minimum.Raw);
        Assert.Equal(20 * Q, actual.Maximum.Raw);
        Assert.Equal(new AttributeValue(Fixed64.FromRaw(5 * Q), "gsr.unit.point"), actual.DefaultBase);
        Assert.Equal([new AttributeId("attr.base")], actual.DerivedDependencies);
        Assert.Equal(groups, actual.StackingGroups);
        Assert.False(actual.EnableExplain);
    }

    [Fact]
    public void Get_UnknownAttribute_ReturnsNotFound()
    {
        AttributeRegistry registry = new();

        Result<AttributeDefinition> result = registry.Get(new AttributeId("attr.missing"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad id")]
    public void Get_InvalidAttributeId_ReturnsInvalidArgument(string value)
    {
        AttributeRegistry registry = new();

        Result<AttributeDefinition> result = registry.Get(new AttributeId(value));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_NullDefinition_ReturnsInvalidArgument()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad id")]
    public void Register_InvalidId_ReturnsValidationFailed(string? id)
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(id: id!));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad id")]
    public void Register_InvalidSchemaId_ReturnsValidationFailed(string? schema)
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition() with { Schema = new SchemaId(schema!) };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Register_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(schemaVersion: schemaVersion));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" m/s")]
    [InlineData("m s")]
    public void Register_InvalidUnitId_ReturnsValidationFailed(string? unitId)
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(unitId: unitId!));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData("m/s")]
    [InlineData("gsr.unit.percent")]
    [InlineData("%")]
    public void Register_ExplicitSymbolUnit_ReturnsSuccess(string unitId)
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(unitId: unitId));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_MinimumExceedsMaximum_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition(
            minimum: Fixed64.FromRaw(10),
            maximum: Fixed64.FromRaw(9),
            defaultBase: new AttributeValue(Fixed64.FromRaw(9), "gsr.unit.point"));

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_MinimumEqualsMaximumAtDefault_ReturnsSuccess()
    {
        AttributeRegistry registry = new();
        Fixed64 value = Fixed64.FromRaw(5 * Q);
        AttributeDefinition definition = Definition(
            minimum: value,
            maximum: value,
            defaultBase: new AttributeValue(value, "gsr.unit.point"));

        Result<Unit> result = registry.Register(definition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_DefaultBaseUnitMismatch_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition(
            defaultBase: new AttributeValue(Fixed64.FromRaw(50 * Q), "gsr.unit.percent"));

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DefaultBaseBelowMinimum_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition(
            minimum: Fixed64.FromRaw(10),
            maximum: Fixed64.FromRaw(20),
            defaultBase: new AttributeValue(Fixed64.FromRaw(9), "gsr.unit.point"));

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DefaultBaseAboveMaximum_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition(
            minimum: Fixed64.FromRaw(10),
            maximum: Fixed64.FromRaw(20),
            defaultBase: new AttributeValue(Fixed64.FromRaw(21), "gsr.unit.point"));

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(10L, 10L, 20L)]
    [InlineData(20L, 10L, 20L)]
    public void Register_DefaultBaseAtRangeBoundary_ReturnsSuccess(long defaultRaw, long minimumRaw, long maximumRaw)
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition(
            minimum: Fixed64.FromRaw(minimumRaw),
            maximum: Fixed64.FromRaw(maximumRaw),
            defaultBase: new AttributeValue(Fixed64.FromRaw(defaultRaw), "gsr.unit.point"));

        Result<Unit> result = registry.Register(definition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_NullDerivedDependencies_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition() with { DerivedDependencies = null! };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullStackingGroups_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        AttributeDefinition definition = Definition() with { StackingGroups = null! };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_InvalidDerivedDependencyId_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(
            derivedDependencies: [new AttributeId("")]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateDerivedDependency_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(
            derivedDependencies: [new AttributeId("attr.base"), new AttributeId("attr.base")]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.base", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Register_NullStackingGroupEntry_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(Definition(stackingGroups: [null!]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad id")]
    public void Register_InvalidStackingGroupId_ReturnsValidationFailed(string? groupId)
    {
        AttributeRegistry registry = new();
        StackingGroupDefinition group = new(groupId!, StackingPolicy.Sum, 0, 1);

        Result<Unit> result = registry.Register(Definition(stackingGroups: [group]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(255)]
    public void Register_UndefinedStackingPolicy_ReturnsValidationFailed(int rawPolicy)
    {
        AttributeRegistry registry = new();
        StackingGroupDefinition group = new("flat", (StackingPolicy)rawPolicy, 0, 1);

        Result<Unit> result = registry.Register(Definition(stackingGroups: [group]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Register_NegativeStackingGroupOrder_ReturnsValidationFailed(int groupOrder)
    {
        AttributeRegistry registry = new();
        StackingGroupDefinition group = new("flat", StackingPolicy.Sum, groupOrder, 1);

        Result<Unit> result = registry.Register(Definition(stackingGroups: [group]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Register_NonPositiveMaximumStacks_ReturnsValidationFailed(int maximumStacks)
    {
        AttributeRegistry registry = new();
        StackingGroupDefinition group = new("flat", StackingPolicy.StackCapped, 0, maximumStacks);

        Result<Unit> result = registry.Register(Definition(stackingGroups: [group]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateStackingGroupId_ReturnsValidationFailed()
    {
        AttributeRegistry registry = new();
        StackingGroupDefinition[] groups =
        [
            new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 1),
            new StackingGroupDefinition("flat", StackingPolicy.StackCapped, 1, 2),
        ];

        Result<Unit> result = registry.Register(Definition(stackingGroups: groups));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("flat", result.Error.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(StackingPolicy.Sum)]
    [InlineData(StackingPolicy.HighestMagnitude)]
    [InlineData(StackingPolicy.HighestValue)]
    [InlineData(StackingPolicy.ReplaceByPriority)]
    [InlineData(StackingPolicy.StackCapped)]
    [InlineData(StackingPolicy.DiminishingReturns)]
    [InlineData(StackingPolicy.Exclusive)]
    public void Register_DefinedStackingPolicyWithBoundaryValues_ReturnsSuccess(StackingPolicy policy)
    {
        AttributeRegistry registry = new();
        StackingGroupDefinition group = new("group.flat", policy, 0, 1);

        Result<Unit> result = registry.Register(Definition(stackingGroups: [group]));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_IdenticalDefinitionReconstructed_IsIdempotent()
    {
        AttributeRegistry registry = new();
        AttributeDefinition first = Definition(
            "attr.idempotent",
            stackingGroups: [new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 1)]);
        AttributeDefinition second = Definition(
            "attr.idempotent",
            stackingGroups: [new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 1)]);

        Result<Unit> firstResult = registry.Register(first);
        Result<Unit> secondResult = registry.Register(second);

        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsSuccess);
        Assert.Single(registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_SameIdDifferentDefinition_ReturnsDuplicateIdentityAndPreservesOriginal()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition(
            "attr.health",
            maximum: Fixed64.FromRaw(100 * Q),
            defaultBase: new AttributeValue(Fixed64.FromRaw(50 * Q), "gsr.unit.point"))).IsSuccess);
        AttributeDefinition conflicting = Definition(
            "attr.health",
            maximum: Fixed64.FromRaw(200 * Q),
            defaultBase: new AttributeValue(Fixed64.FromRaw(150 * Q), "gsr.unit.point"));

        Result<Unit> result = registry.Register(conflicting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(100 * Q, registry.Get(new AttributeId("attr.health")).Value.Maximum.Raw);
    }

    [Fact]
    public void Register_DuplicateSchemaVersionForDifferentAttribute_ReturnsDuplicateIdentity()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition(
            "attr.first",
            schema: "gsr.attribute.schema.shared",
            schemaVersion: 1)).IsSuccess);

        Result<Unit> result = registry.Register(Definition(
            "attr.second",
            schema: "gsr.attribute.schema.shared",
            schemaVersion: 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(
            ErrorCode.NotFound,
            registry.Get(new AttributeId("attr.second")).Error.Code);
        Assert.Equal([new AttributeId("attr.first")], registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_SameSchemaDifferentVersionForDifferentAttribute_ReturnsSuccess()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition(
            "attr.first",
            schema: "gsr.attribute.schema.shared",
            schemaVersion: 1)).IsSuccess);

        Result<Unit> result = registry.Register(Definition(
            "attr.second",
            schema: "gsr.attribute.schema.shared",
            schemaVersion: 2));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_FailedDuplicateSchemaAttempt_AllowsSubsequentValidRegistration()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition(
            "attr.first",
            schema: "gsr.attribute.schema.shared")).IsSuccess);
        AttributeDefinition conflictingSchema = Definition(
            "attr.second",
            schema: "gsr.attribute.schema.shared");
        Assert.False(registry.Register(conflictingSchema).IsSuccess);

        Result<Unit> result = registry.Register(Definition("attr.second"));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [new AttributeId("attr.first"), new AttributeId("attr.second")],
            registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_MutatingInputLists_DoesNotAffectRegisteredDefinition()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition("attr.base")).IsSuccess);
        List<AttributeId> dependencies = [new AttributeId("attr.base")];
        List<StackingGroupDefinition> groups = [new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 1)];
        AttributeDefinition definition = Definition(
            "attr.derived",
            derivedDependencies: dependencies,
            stackingGroups: groups);
        Assert.True(registry.Register(definition).IsSuccess);

        dependencies.Clear();
        groups.Add(new StackingGroupDefinition("extra", StackingPolicy.DiminishingReturns, 10, 1));

        AttributeDefinition stored = registry.Get(new AttributeId("attr.derived")).Value;
        Assert.Equal([new AttributeId("attr.base")], stored.DerivedDependencies);
        Assert.Equal(
            [new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 1)],
            stored.StackingGroups);
    }

    [Fact]
    public void Get_ReturnedLists_AreReadOnlySnapshots()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition("attr.base")).IsSuccess);
        List<AttributeId> dependencies = [new AttributeId("attr.base")];
        List<StackingGroupDefinition> groups = [new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 1)];
        Assert.True(registry.Register(Definition(
            "attr.derived",
            derivedDependencies: dependencies,
            stackingGroups: groups)).IsSuccess);

        AttributeDefinition stored = registry.Get(new AttributeId("attr.derived")).Value;

        Assert.NotSame(dependencies, stored.DerivedDependencies);
        Assert.NotSame(groups, stored.StackingGroups);
        Assert.False(stored.DerivedDependencies is AttributeId[]);
        Assert.False(stored.StackingGroups is StackingGroupDefinition[]);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<AttributeId>)stored.DerivedDependencies).Add(new AttributeId("attr.other")));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<StackingGroupDefinition>)stored.StackingGroups).Add(
                new StackingGroupDefinition("extra", StackingPolicy.Sum, 1, 1)));
    }

    [Fact]
    public void Register_InvalidDefinition_DoesNotModifyRegistry()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition("attr.valid")).IsSuccess);
        AttributeDefinition invalid = Definition(
            "attr.invalid",
            defaultBase: new AttributeValue(Fixed64.FromRaw(1), "gsr.unit.percent"));

        Result<Unit> result = registry.Register(invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, registry.Get(new AttributeId("attr.invalid")).Error.Code);
        Assert.Equal([new AttributeId("attr.valid")], registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_ConcurrentUniqueDefinitions_AllRegisteredWithDeterministicOrder()
    {
        AttributeRegistry registry = new();
        const int Count = 32;
        Result<Unit>[] results = new Result<Unit>[Count];

        Parallel.For(0, Count, index =>
        {
            results[index] = registry.Register(Definition("attr." + index));
        });

        Assert.All(results, result => Assert.True(result.IsSuccess));
        AttributeId[] expected = Enumerable.Range(0, Count)
            .Select(index => new AttributeId("attr." + index))
            .ToArray();
        Array.Sort(expected);
        Assert.Equal(expected, registry.GetEvaluationOrder().Value);
    }
}
