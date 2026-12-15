using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

public sealed class PersistenceCompatibilityIntegrationTests
{
    [Fact]
    public void MigrationRegistry_AsRestoreMigrationCatalog_ResolvesTargetsAndSteps()
    {
        AppendMarkerStep first = new(WeatherSchema, 1, 2, 0xA1);
        AppendMarkerStep second = new(WeatherSchema, 2, 3, 0xB2);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(first).IsSuccess);
        Assert.True(registry.Register(second).IsSuccess);
        IRestoreMigrationCatalog catalog = registry;

        Result<int> target = catalog.ResolveTargetVersion(WeatherSchema);
        Result<IMigrationStep> resolvedFirst = catalog.ResolveStep(WeatherSchema, 1);
        Result<IMigrationStep> resolvedSecond = catalog.ResolveStep(WeatherSchema, 2);
        Result<IMigrationStep> missing = catalog.ResolveStep(WeatherSchema, 3);
        Result<int> unknown = catalog.ResolveTargetVersion(EconomySchema);

        Assert.True(target.IsSuccess);
        Assert.Equal(3, target.Value);
        Assert.True(resolvedFirst.IsSuccess);
        Assert.Same(first, resolvedFirst.Value);
        Assert.True(resolvedSecond.IsSuccess);
        Assert.Same(second, resolvedSecond.Value);
        Assert.False(missing.IsSuccess);
        Assert.Equal(ErrorCode.MigrationMissing, missing.Error.Code);
        Assert.False(unknown.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, unknown.Error.Code);
    }

    [Fact]
    public void StagingWorldRestoreCoordinator_WithMigrationRegistry_MigratesChunkAndActivatesStagingWorld()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0xB2)).IsSuccess);
        CompatibilityParticipant participant = new("gsr.owner", 0);
        CompatibilityStagingFactory factory = new();
        CompatibilityHostSlot host = new(ActiveWorld(epoch: 5, completedTick: 10));
        StagingWorldRestoreCoordinator coordinator = new(
            new ISnapshotParticipant[] { participant },
            factory,
            registry,
            host,
            new StagingRestoreConfiguration());
        SnapshotChunk originalChunk = Chunk(
            WeatherSchema,
            1,
            "gsr.owner",
            Bytes(WeatherV1Hex),
            required: true,
            chunkId: "chunk.weather");
        SnapshotManifest manifest = Manifest(originalChunk);

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, Options());

        Assert.True(report.Succeeded);
        Assert.Equal(RestorePhase.Activated, report.Phase);
        Assert.Equal(1, factory.CreateCalls);
        Assert.Equal(1, host.SwapCalls);
        SnapshotChunk restoredChunk = Assert.Single(Assert.Single(participant.PrimaryChunks));
        Assert.Equal(WeatherSchema, restoredChunk.Schema);
        Assert.Equal(3, restoredChunk.SchemaVersion);
        Assert.Equal(WeatherV3Hex, HexOf(restoredChunk.Payload.Span));
        Assert.Equal(WeatherV3Checksum, restoredChunk.Checksum);
        Assert.Equal("chunk.weather", restoredChunk.ChunkId.Value);
        SnapshotChunk expectedChunk = new(
            originalChunk.ChunkId,
            WeatherSchema,
            3,
            "gsr.owner",
            true,
            new ReadOnlyMemory<byte>(Bytes(WeatherV3Hex)),
            WeatherV3Checksum);
        string expectedAggregate = SnapshotChecksum.ComputeAggregateChecksum(
            manifest.Header,
            new[] { expectedChunk });
        Assert.Equal(expectedAggregate, report.PostMigrationAggregateChecksum);
        Assert.Equal(WeatherV1Hex, HexOf(originalChunk.Payload.Span));
    }

    [Fact]
    public void StagingWorldRestoreCoordinator_WithMigrationRegistryMissingStep_FailsWithoutActivating()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 3).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        CompatibilityWorld oldWorld = ActiveWorld(epoch: 5, completedTick: 10);
        CompatibilityStagingFactory factory = new();
        CompatibilityHostSlot host = new(oldWorld);
        StagingWorldRestoreCoordinator coordinator = new(
            new ISnapshotParticipant[] { new CompatibilityParticipant("gsr.owner", 0) },
            factory,
            registry,
            host,
            new StagingRestoreConfiguration());
        SnapshotChunk chunk = Chunk(
            WeatherSchema,
            1,
            "gsr.owner",
            Bytes(WeatherV1Hex),
            required: true,
            chunkId: "chunk.weather");
        SnapshotManifest manifest = Manifest(chunk);

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, Options());

        Assert.False(report.Succeeded);
        Assert.Equal(RestorePhase.Failed, report.Phase);
        Assert.Null(report.World);
        Assert.NotNull(report.Failure);
        Assert.Equal(RestorePhase.Migrate, report.Failure!.Phase);
        Assert.Equal(ErrorCode.MigrationMissing, report.Failure.Error.Code);
        Assert.Equal("chunk.weather", report.Failure.ChunkId!.Value.Value);
        Assert.Equal(WeatherSchema, report.Failure.Schema);
        Assert.Equal(0, factory.CreateCalls);
        Assert.Equal(0, host.SwapCalls);
        Assert.False(oldWorld.Disposed);
        Assert.Equal(WorldState.Active, oldWorld.State);
        Assert.Same(oldWorld, host.CurrentWorld);
    }

    [Fact]
    public void StagingWorldRestoreCoordinator_UnknownOptionalChunk_OpaqueRecordImportsStoreAndRoundTrips()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        CompatibilityParticipant participant = new("gsr.owner", 0);
        StagingWorldRestoreCoordinator coordinator = new(
            new ISnapshotParticipant[] { participant },
            new CompatibilityStagingFactory(),
            registry,
            new CompatibilityHostSlot(ActiveWorld()),
            new StagingRestoreConfiguration());
        SnapshotChunk knownChunk = Chunk(
            WeatherSchema,
            1,
            "gsr.owner",
            Bytes(WeatherV1Hex),
            required: true,
            chunkId: "chunk.weather");
        SnapshotChunk unknownChunk = Chunk(
            UnknownSchema,
            9,
            "gsr.unknown",
            [9, 8, 7],
            required: false,
            chunkId: "chunk.opaque");
        SnapshotManifest manifest = Manifest(knownChunk, unknownChunk);

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, Options());

        Assert.True(report.Succeeded);
        OpaqueRecord reportedOpaque = Assert.Single(report.OpaqueRecords);
        Assert.Equal(UnknownSchema, reportedOpaque.Schema);
        Assert.Equal(9, reportedOpaque.SchemaVersion);
        Assert.Equal("gsr.unknown", reportedOpaque.OwnerModuleId);
        Assert.Null(reportedOpaque.Owner);
        Assert.False(reportedOpaque.Required);
        Assert.Equal(new byte[] { 9, 8, 7 }, reportedOpaque.RawPayload.ToArray());
        Assert.Equal(unknownChunk.Checksum, reportedOpaque.Checksum);
        OpaqueRecordStore store = new();
        Result<Unit> addResult = store.AddRange(report.OpaqueRecords);
        Assert.True(addResult.IsSuccess);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(reportedOpaque.Checksum, stored.Checksum);
        Assert.Equal(reportedOpaque.RawPayload.ToArray(), stored.RawPayload.ToArray());
        HashSet<SchemaId> knownSchemas = new(registry.GetSchemas());
        Assert.True(store.ValidateForActivation(knownSchemas).IsSuccess);
        Result<SnapshotChunk> converted = OpaqueRecordStore.ToChunk(stored, unknownChunk.ChunkId);
        Assert.True(converted.IsSuccess);
        Assert.Equal(unknownChunk.ChunkId, converted.Value.ChunkId);
        Assert.Equal(unknownChunk.Schema, converted.Value.Schema);
        Assert.Equal(unknownChunk.SchemaVersion, converted.Value.SchemaVersion);
        Assert.Equal(unknownChunk.OwnerModuleId, converted.Value.OwnerModuleId);
        Assert.Equal(unknownChunk.Required, converted.Value.Required);
        Assert.Equal(unknownChunk.Payload.ToArray(), converted.Value.Payload.ToArray());
        Assert.Equal(unknownChunk.Checksum, converted.Value.Checksum);
    }

    [Fact]
    public void StagingWorldRestoreCoordinator_UnknownRequiredChunk_FailsWithoutActivationOrStoreChanges()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        CompatibilityWorld oldWorld = ActiveWorld(epoch: 5, completedTick: 10);
        CompatibilityHostSlot host = new(oldWorld);
        CompatibilityStagingFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = new(
            new ISnapshotParticipant[] { new CompatibilityParticipant("gsr.owner", 0) },
            factory,
            registry,
            host,
            new StagingRestoreConfiguration());
        SnapshotChunk requiredUnknown = Chunk(
            UnknownSchema,
            1,
            "gsr.owner",
            [1],
            required: true,
            chunkId: "chunk.required");
        SnapshotManifest manifest = Manifest(requiredUnknown);
        OpaqueRecordStore store = new();

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, Options());

        Assert.False(report.Succeeded);
        Assert.Equal(RestorePhase.Failed, report.Phase);
        Assert.Null(report.World);
        Assert.Equal(RestorePhase.Migrate, report.Failure!.Phase);
        Assert.Equal(ErrorCode.SchemaMismatch, report.Failure.Error.Code);
        Assert.Empty(report.OpaqueRecords);
        Assert.Equal(0, factory.CreateCalls);
        Assert.Equal(0, host.SwapCalls);
        Assert.False(oldWorld.Disposed);
        Assert.Equal(WorldState.Active, oldWorld.State);
        Assert.Equal(0, store.Count);
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void DtoAndDefinitionMigrationRegistries_UnionKnownSchemas_ValidatesRequiredOpaqueRecords()
    {
        MigrationRegistry dtoRegistry = MigrationRegistry.CreateDtoRegistry();
        Assert.True(dtoRegistry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        MigrationRegistry definitionRegistry = MigrationRegistry.CreateDefinitionRegistry();
        Assert.True(definitionRegistry.Register(new AppendMarkerStep(DefinitionSchema, 1, 2, 0xD1)).IsSuccess);
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 2, "gsr.owner", null, true, [1])).IsSuccess);
        Assert.True(store.Add(Record(DefinitionSchema, 2, "gsr.definition", null, true, [2])).IsSuccess);
        HashSet<SchemaId> dtoOnly = new(dtoRegistry.GetSchemas());

        Result<Unit> dtoOnlyResult = store.ValidateForActivation(dtoOnly);
        HashSet<SchemaId> combined = new(dtoRegistry.GetSchemas());
        combined.UnionWith(definitionRegistry.GetSchemas());
        Result<Unit> combinedResult = store.ValidateForActivation(combined);

        Assert.False(dtoOnlyResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, dtoOnlyResult.Error.Code);
        Assert.Contains(DefinitionSchema.Value, dtoOnlyResult.Error.Detail, StringComparison.Ordinal);
        Assert.True(combinedResult.IsSuccess);
        Assert.Equal(2, store.Count);
    }
}
