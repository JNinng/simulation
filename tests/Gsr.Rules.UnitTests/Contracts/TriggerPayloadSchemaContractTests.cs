using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class TriggerPayloadSchemaContractTests
{
    private static SchemaId DamageSchema => new(RuleContractTestData.DamageSchemaId);

    [Fact]
    public void Register_ValidSchema_ReturnsSuccess()
    {
        TriggerPayloadSchemaRegistry registry = new();

        Result<Unit> result = registry.Register(RuleContractTestData.TriggerSchema());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_NullDefinition_ReturnsInvalidArgument()
    {
        TriggerPayloadSchemaRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_EmptySchemaId_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(new SchemaId(" "), 1, Array.Empty<TriggerPayloadFieldDefinition>());

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Register_NonPositiveSchemaVersion_ReturnsValidationFailed(int version)
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(DamageSchema, version, Array.Empty<TriggerPayloadFieldDefinition>());

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullFieldList_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(DamageSchema, 1, null!);

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullFieldDefinition_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(
            DamageSchema,
            1,
            new TriggerPayloadFieldDefinition[] { null! });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_EmptyFieldId_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(
            DamageSchema,
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition(" ", RuleValueType.Fixed64, true),
            });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateFieldId_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(
            DamageSchema,
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition("gsr.combat.damage.type", RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.type", RuleValueType.StringId, true),
            });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_UndefinedFieldValueType_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = new();
        TriggerPayloadSchemaDefinition schema = new(
            DamageSchema,
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition("gsr.combat.damage.type", (RuleValueType)99, true),
            });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateSchemaVersion_ReturnsDuplicateIdentityAndPreservesOriginal()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerPayloadSchemaDefinition conflicting = new(
            DamageSchema,
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition("gsr.combat.damage.other", RuleValueType.Int64, true),
            });

        Result<Unit> result = registry.Register(conflicting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Result<TriggerPayloadSchemaDefinition> existing = registry.Get(DamageSchema, 1);
        Assert.True(existing.IsSuccess);
        Assert.Equal(RuleContractTestData.TriggerSchema(), existing.Value);
    }

    [Fact]
    public void Register_SameSchemaDifferentVersions_BothAreRetrievable()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerPayloadSchemaDefinition secondVersion = new(
            DamageSchema,
            2,
            new[]
            {
                new TriggerPayloadFieldDefinition("gsr.combat.damage.type", RuleValueType.EnumId, true),
            });

        Result<Unit> registerResult = registry.Register(secondVersion);

        Assert.True(registerResult.IsSuccess);
        Assert.Equal(2, registry.Get(DamageSchema, 2).Value.SchemaVersion);
        Assert.Equal(4, registry.Get(DamageSchema, 1).Value.Fields.Count);
    }

    [Fact]
    public void Get_RegisteredSchema_ReturnsImmutableDefinitionCopy()
    {
        TriggerPayloadSchemaRegistry registry = new();
        List<TriggerPayloadFieldDefinition> fields = new()
        {
            new TriggerPayloadFieldDefinition("gsr.combat.damage.type", RuleValueType.EnumId, true),
        };
        TriggerPayloadSchemaDefinition input = new(DamageSchema, 1, fields);
        Assert.True(registry.Register(input).IsSuccess);

        fields.Clear();
        TriggerPayloadSchemaDefinition stored = registry.Get(DamageSchema, 1).Value;

        Assert.Single(stored.Fields);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<TriggerPayloadFieldDefinition>)stored.Fields).Add(
                new TriggerPayloadFieldDefinition("gsr.combat.damage.other", RuleValueType.Boolean, true)));
    }

    [Fact]
    public void Get_UnknownSchema_ReturnsNotFound()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadSchemaDefinition> result = registry.Get(new SchemaId("gsr.unknown.schema"), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_KnownSchemaUnregisteredVersion_ReturnsSchemaMismatch()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadSchemaDefinition> result = registry.Get(DamageSchema, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Get_EmptySchemaId_ReturnsInvalidArgument(string? schema)
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadSchemaDefinition> result = registry.Get(new SchemaId(schema!), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Get_NonPositiveSchemaVersion_ReturnsInvalidArgument(int version)
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadSchemaDefinition> result = registry.Get(DamageSchema, version);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_QueryableMatchingField_ReturnsFieldDefinition()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            1,
            "gsr.combat.damage.amount-applied",
            RuleValueType.Fixed64);

        Assert.True(result.IsSuccess);
        Assert.Equal("gsr.combat.damage.amount-applied", result.Value.NamespacedFieldId);
        Assert.Equal(RuleValueType.Fixed64, result.Value.ValueType);
        Assert.True(result.Value.IsRuleQueryable);
    }

    [Fact]
    public void ValidateDeclaration_MissingField_ReturnsNotFound()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            1,
            "gsr.combat.damage.missing",
            RuleValueType.Fixed64);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_NonQueryableField_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            1,
            "gsr.combat.damage.internal",
            RuleValueType.Boolean);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_FieldTypeMismatch_ReturnsSchemaMismatch()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            1,
            "gsr.combat.damage.amount-applied",
            RuleValueType.Int64);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_UnknownSchema_ReturnsNotFound()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            new SchemaId("gsr.unknown.schema"),
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_UnregisteredSchemaVersion_ReturnsSchemaMismatch()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            2,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_NullRegistry_ReturnsInvalidArgument()
    {
        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            null!,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_EmptyFieldId_ReturnsInvalidArgument()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            1,
            " ",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateDeclaration_UndefinedExpectedType_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateDeclaration(
            registry,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            (RuleValueType)99);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_MatchingSignalAndField_ReturnsFieldDefinition()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerSignal signal = RuleContractTestData.Signal();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.True(result.IsSuccess);
        Assert.Equal("gsr.combat.damage.type", result.Value.NamespacedFieldId);
    }

    [Fact]
    public void ValidateRead_SignalSchemaMismatch_ReturnsSchemaMismatch()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerSignal signal = RuleContractTestData.Signal(payloadSchema: "gsr.other.payload");

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_SignalVersionMismatch_ReturnsSchemaMismatch()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerSignal signal = RuleContractTestData.Signal(payloadSchemaVersion: 2);

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_MatchingSignalMissingField_ReturnsNotFound()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerSignal signal = RuleContractTestData.Signal();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.missing",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_MatchingSignalNonQueryableField_ReturnsValidationFailed()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerSignal signal = RuleContractTestData.Signal();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.internal",
            RuleValueType.Boolean);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_MatchingSignalFieldTypeMismatch_ReturnsSchemaMismatch()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();
        TriggerSignal signal = RuleContractTestData.Signal();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.StringId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_NullSignal_ReturnsInvalidArgument()
    {
        TriggerPayloadSchemaRegistry registry = RuleContractTestData.CreateTriggerRegistry();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            registry,
            null!,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateRead_NullRegistry_ReturnsInvalidArgument()
    {
        TriggerSignal signal = RuleContractTestData.Signal();

        Result<TriggerPayloadFieldDefinition> result = TriggerPayloadFieldValidator.ValidateRead(
            null!,
            signal,
            DamageSchema,
            1,
            "gsr.combat.damage.type",
            RuleValueType.EnumId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }
}
