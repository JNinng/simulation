using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

public sealed class MigrationCategoryTests
{
    [Fact]
    public void MigrationCategory_Values_AreExplicitAndStable()
    {
        Assert.Equal(1, (byte)MigrationCategory.Dto);
        Assert.Equal(2, (byte)MigrationCategory.Definition);
    }

    [Theory]
    [InlineData("gsr.definition.rule", MigrationCategory.Definition)]
    [InlineData("gsr.test.weather", MigrationCategory.Dto)]
    public void ClassifySchema_ByNamespacePrefix_ReturnsExpectedCategory(
        string schemaValue,
        MigrationCategory expected)
    {
        MigrationCategory actual = MigrationRegistry.ClassifySchema(new SchemaId(schemaValue));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DtoRegistry_RegisterDefinitionSchema_ReturnsSchemaMismatchWithoutRegistration()
    {
        MigrationRegistry registry = MigrationRegistry.CreateDtoRegistry();

        Result<Unit> result = registry.Register(new AppendMarkerStep(DefinitionSchema, 1, 2, 0xD1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void DefinitionRegistry_RegisterDtoSchema_ReturnsSchemaMismatchWithoutRegistration()
    {
        MigrationRegistry registry = MigrationRegistry.CreateDefinitionRegistry();

        Result<Unit> result = registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void DefinitionRegistry_RegisterDefinitionSchema_ReturnsSuccessAndMigrates()
    {
        MigrationRegistry registry = MigrationRegistry.CreateDefinitionRegistry();
        Assert.True(registry.Register(new AppendMarkerStep(DefinitionSchema, 1, 2, 0xD1)).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            DefinitionSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes("0A0B")));

        Assert.True(result.IsSuccess);
        Assert.Equal("0A0BD1", HexOf(result.Value.Payload.Span));
        Assert.Equal(2, result.Value.TargetVersion);
    }

    [Fact]
    public void DefinitionRegistry_DefinitionSchemaWithoutName_ReturnsValidationFailed()
    {
        MigrationRegistry registry = MigrationRegistry.CreateDefinitionRegistry();

        Result<Unit> result = registry.RegisterTargetVersion(new SchemaId("gsr.definition."), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void DtoRegistry_ResolveTargetVersionDefinitionSchema_ReturnsSchemaMismatch()
    {
        MigrationRegistry registry = MigrationRegistry.CreateDtoRegistry();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);

        Result<int> result = registry.ResolveTargetVersion(DefinitionSchema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_ResolveStepDtoSchema_ReturnsSchemaMismatch()
    {
        MigrationRegistry registry = MigrationRegistry.CreateDefinitionRegistry();
        Assert.True(registry.Register(new AppendMarkerStep(DefinitionSchema, 1, 2, 0xD1)).IsSuccess);

        Result<IMigrationStep> result = registry.ResolveStep(WeatherSchema, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void DtoRegistry_MigrateDefinitionSchema_ReturnsSchemaMismatchWithoutInvokingSteps()
    {
        AppendMarkerStep weatherStep = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = MigrationRegistry.CreateDtoRegistry();
        Assert.True(registry.Register(weatherStep).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            DefinitionSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes("0A0B")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Contains(Checksum(Bytes("0A0B")), result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, weatherStep.Calls);
    }

    [Fact]
    public void DefinitionRegistry_MigrateDtoSchema_ReturnsSchemaMismatchWithoutInvokingSteps()
    {
        AppendMarkerStep definitionStep = new(DefinitionSchema, 1, 2, 0xD1);
        MigrationRegistry registry = MigrationRegistry.CreateDefinitionRegistry();
        Assert.True(registry.Register(definitionStep).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(0, definitionStep.Calls);
    }

    [Fact]
    public void DtoAndDefinitionRegistries_IndependentInstances_DoNotShareChainsOrTargets()
    {
        AppendMarkerStep dtoStep = new(WeatherSchema, 1, 2, 0xA1);
        AppendMarkerStep definitionStep = new(DefinitionSchema, 1, 2, 0xD1);
        MigrationRegistry dtoRegistry = MigrationRegistry.CreateDtoRegistry();
        MigrationRegistry definitionRegistry = MigrationRegistry.CreateDefinitionRegistry();
        Assert.True(dtoRegistry.Register(dtoStep).IsSuccess);
        Assert.True(definitionRegistry.Register(definitionStep).IsSuccess);
        Assert.True(definitionRegistry.Register(new AppendMarkerStep(DefinitionSchema, 2, 3, 0xD2)).IsSuccess);

        Assert.Equal(2, dtoRegistry.ResolveTargetVersion(WeatherSchema).Value);
        Assert.Equal(3, definitionRegistry.ResolveTargetVersion(DefinitionSchema).Value);
        Assert.Equal(ErrorCode.MigrationMissing, dtoRegistry.ResolveStep(WeatherSchema, 2).Error.Code);
        Result<MigratedPayload> dtoMigrated = dtoRegistry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        Result<MigratedPayload> definitionMigrated = definitionRegistry.Migrate(
            DefinitionSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes("0A0B")));
        Assert.True(dtoMigrated.IsSuccess);
        Assert.Equal("01020304A1", HexOf(dtoMigrated.Value.Payload.Span));
        Assert.True(definitionMigrated.IsSuccess);
        Assert.Equal("0A0BD1D2", HexOf(definitionMigrated.Value.Payload.Span));
        Assert.Equal(1, dtoStep.Calls);
        Assert.Equal(1, definitionStep.Calls);
    }

    [Fact]
    public void MigrationRegistry_UndefinedCategory_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MigrationRegistry((MigrationCategory)99));
    }

    [Fact]
    public void RegistryConstructors_ExposeMatchingCategory()
    {
        Assert.Equal(MigrationCategory.Dto, new MigrationRegistry().Category);
        Assert.Equal(MigrationCategory.Dto, MigrationRegistry.CreateDtoRegistry().Category);
        Assert.Equal(MigrationCategory.Definition, MigrationRegistry.CreateDefinitionRegistry().Category);
    }
}
