using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Xunit;

namespace Gsr.Attributes.UnitTests.Calculation;

public sealed class ModifierContractTests
{
    [Theory]
    [InlineData(ModifierOperation.FlatAdd, 1)]
    [InlineData(ModifierOperation.AdditivePercent, 2)]
    [InlineData(ModifierOperation.Multiplicative, 3)]
    [InlineData(ModifierOperation.Override, 4)]
    [InlineData(ModifierOperation.MinClamp, 5)]
    [InlineData(ModifierOperation.MaxClamp, 6)]
    public void ModifierOperation_DefinedValue_MatchesContractNumber(
        ModifierOperation operation,
        int expectedValue)
    {
        Assert.Equal((byte)expectedValue, (byte)operation);
    }

    [Fact]
    public void ModifierId_Construct_PreservesStableId()
    {
        StableId stableId = new(7, 9);

        ModifierId modifierId = new(stableId);

        Assert.Equal(stableId, modifierId.Value);
    }
}

internal static class CalculationTestSupport
{
    public const long Q = 1L << 32;
    public const string UnitId = "gsr.unit.point";
    public const string DomainId = "gsr.time.tick";

    public static Fixed64 Quarter => Fixed64.FromRaw(Q / 4);

    public static Fixed64 Eighth => Fixed64.FromRaw(Q / 8);

    public static Fixed64 HalfRatio => Fixed64.FromRaw(Q / 2);

    public static TimePoint Created => new(new TimeDomainId(DomainId), 0);

    public static Fixed64 Whole(long value) => Fixed64.FromRaw(checked(value * Q));

    public static Fixed64 Raw(long value) => Fixed64.FromRaw(value);

    public static ModifierId Id(ulong low) => new(new StableId(1, low));

    public static ModifierId Id(ulong high, ulong low) => new(new StableId(high, low));

    public static ObjectRef Target(ulong worldLow = 1, ulong objectLow = 100)
        => ObjectRef.Create(
            new WorldId(1, worldLow),
            ObjectKindId.Create("gsr.entity").Value,
            new StableId(1, objectLow)).Value;

    public static AttributeKey Key(string attributeId, ObjectRef? target = null)
        => new(target ?? Target(), new AttributeId(attributeId));

    public static DefinitionRef SourceDefinition(
        string definitionName = "source",
        string contentHash = "hash-1")
        => new(
            DefinitionId.Create("test", definitionName).Value,
            new DefinitionVersion(1, 0, 0),
            contentHash);

    public static StackingGroupDefinition Group(
        string groupId,
        StackingPolicy policy = StackingPolicy.Sum,
        int order = 0,
        int maximumStacks = 10)
        => new(groupId, policy, order, maximumStacks);

    public static AttributeDefinition Definition(
        string id = "attr.power",
        IReadOnlyList<StackingGroupDefinition>? groups = null,
        Fixed64? minimum = null,
        Fixed64? maximum = null,
        Fixed64? defaultBase = null,
        IReadOnlyList<AttributeId>? dependencies = null,
        string unitId = UnitId)
    {
        Fixed64 minimumValue = minimum ?? Fixed64.Zero;
        Fixed64 maximumValue = maximum ?? Whole(100);
        Fixed64 baseValue = defaultBase ?? minimumValue;
        return new AttributeDefinition(
            new AttributeId(id),
            new SchemaId("gsr.attribute.schema." + id),
            1,
            unitId,
            minimumValue,
            maximumValue,
            new AttributeValue(baseValue, unitId),
            dependencies ?? Array.Empty<AttributeId>(),
            groups ?? Array.Empty<StackingGroupDefinition>(),
            true);
    }

    public static AttributeRegistry Registry(params AttributeDefinition[] definitions)
    {
        AttributeRegistry registry = new();
        foreach (AttributeDefinition definition in definitions)
        {
            Result<Unit> result = registry.Register(definition);
            Assert.True(result.IsSuccess, result.Error.Message);
        }

        return registry;
    }

    public static ModifierRecord Modifier(
        ModifierId? id = null,
        AttributeKey? target = null,
        ModifierOperation operation = ModifierOperation.FlatAdd,
        Fixed64? amount = null,
        string groupId = "flat",
        int priority = 0,
        ObjectRef? source = null,
        DefinitionRef? sourceDefinition = null,
        TimePoint? createdAt = null,
        TimePoint? expiresAt = null,
        bool isActive = true,
        long version = 1,
        string attributeId = "attr.power")
        => new(
            id ?? Id(1),
            target ?? Key(attributeId),
            operation,
            amount ?? Fixed64.Zero,
            groupId,
            priority,
            source,
            sourceDefinition,
            createdAt ?? Created,
            expiresAt,
            isActive,
            version);

    public static (AttributeRegistry Registry, ModifierStore Store) CreateStore(
        AttributeDefinition definition,
        params ModifierRecord[] modifiers)
    {
        AttributeRegistry registry = Registry(definition);
        ModifierStore store = new(registry);
        foreach (ModifierRecord modifier in modifiers)
        {
            Result<Unit> result = store.Add(modifier);
            Assert.True(result.IsSuccess, result.Error.Message);
        }

        return (registry, store);
    }

    public static (AttributeRegistry Registry, ModifierStore Store, AttributeCalculator Calculator)
        CreateCalculator(
            AttributeDefinition definition,
            params ModifierRecord[] modifiers)
    {
        (AttributeRegistry registry, ModifierStore store) = CreateStore(definition, modifiers);
        return (registry, store, new AttributeCalculator(registry, store));
    }

    public static AttributeDefinition PowerDefinition(
        IReadOnlyList<StackingGroupDefinition>? groups = null,
        Fixed64? minimum = null,
        Fixed64? maximum = null,
        Fixed64? defaultBase = null,
        IReadOnlyList<AttributeId>? dependencies = null)
        => Definition(
            "attr.power",
            groups ?? DefaultGroups(),
            minimum ?? Fixed64.Zero,
            maximum ?? Whole(100),
            defaultBase ?? Fixed64.Zero,
            dependencies);

    public static StackingGroupDefinition[] DefaultGroups()
        =>
        [
            Group("flat", StackingPolicy.Sum, 0),
            Group("percent", StackingPolicy.Sum, 10),
            Group("mult", StackingPolicy.Sum, 20),
            Group("override", StackingPolicy.ReplaceByPriority, 30),
            Group("clamp", StackingPolicy.Sum, 40),
        ];
}

internal sealed class FakeRegistry : IAttributeSchemaRegistry
{
    private readonly Dictionary<AttributeId, AttributeDefinition> _definitions = new();

    public FakeRegistry(params AttributeDefinition[] definitions)
    {
        foreach (AttributeDefinition definition in definitions)
        {
            _definitions[definition.Id] = definition;
        }
    }

    public Result<Unit> Register(AttributeDefinition definition)
    {
        _definitions[definition.Id] = definition;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<AttributeDefinition> Get(AttributeId id)
        => _definitions.TryGetValue(id, out AttributeDefinition? definition)
            ? Result<AttributeDefinition>.Success(definition)
            : Result<AttributeDefinition>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Attribute is not registered.",
                $"AttributeId: '{id.Value}'."));

    public Result<IReadOnlyList<AttributeId>> GetEvaluationOrder()
        => Result<IReadOnlyList<AttributeId>>.Success(
            Array.AsReadOnly(_definitions.Keys.OrderBy(id => id).ToArray()));
}

internal sealed class FakeVersionedStore : IVersionedModifierStore
{
    private readonly AttributeKey _key;
    private readonly IReadOnlyList<ModifierRecord> _modifiers;
    private readonly long _sourceVersion;
    private readonly bool _isDirty;

    public FakeVersionedStore(
        AttributeKey key,
        IReadOnlyList<ModifierRecord> modifiers,
        long sourceVersion = 1,
        bool isDirty = true)
    {
        _key = key;
        _modifiers = modifiers;
        _sourceVersion = sourceVersion;
        _isDirty = isDirty;
    }

    public Result<Unit> Add(ModifierRecord modifier) => Result<Unit>.Success(Unit.Value);

    public Result<Unit> Remove(ModifierId modifierId) => Result<Unit>.Success(Unit.Value);

    public IReadOnlyList<ModifierRecord> GetFor(AttributeKey key)
        => key == _key ? _modifiers : Array.Empty<ModifierRecord>();

    public Result<ModifierSnapshot> GetSnapshot(AttributeKey key)
        => key == _key
            ? Result<ModifierSnapshot>.Success(
                new ModifierSnapshot(key, _sourceVersion, _isDirty, _modifiers))
            : Result<ModifierSnapshot>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Modifier snapshot key is not registered.",
                $"AttributeId: '{key.Attribute.Value}'."));

    public Result<Unit> MarkComputed(AttributeKey key, long sourceVersion)
        => key == _key && sourceVersion == _sourceVersion
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Failure(new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Computed source version is stale.",
                $"SourceVersion: {sourceVersion}."));

    public IReadOnlyList<AttributeKey> GetDirtyKeys()
        => _isDirty ? new[] { _key } : Array.Empty<AttributeKey>();
}
