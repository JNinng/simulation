using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;
using Gsr.PersistenceCompatibilityTests.Migrations;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests;

public sealed class UnknownDataRoundTripTests
{
    [Fact]
    public void UnknownOptionalChunk_SaveLoadSave_RoundTripsByteForByteAndPreservesAggregateChecksum()
    {
        SnapshotChunk knownChunk = Chunk(
            WeatherSchema,
            1,
            "gsr.owner",
            new byte[] { 1, 2, 3, 4 },
            required: true,
            chunkId: "chunk.known");
        OpaqueRecord originalOpaque = Record(
            UnknownSchema,
            9,
            "gsr.unknown",
            null,
            required: false,
            new byte[] { 9, 8, 7 });
        Result<SnapshotChunk> derivedUnknown = OpaqueRecordStore.ToChunk(originalOpaque);
        Assert.True(derivedUnknown.IsSuccess, derivedUnknown.Error.Message);
        SnapshotChunk unknownChunk = derivedUnknown.Value;
        SnapshotManifest original = Manifest(knownChunk, unknownChunk);
        string firstRoot = CreateTempRoot();
        string secondRoot = CreateTempRoot();
        try
        {
            AtomicSnapshotStore firstStore = new(firstRoot);
            Result<Unit> firstWrite = firstStore.WriteAtomically(original);
            Assert.True(firstWrite.IsSuccess, firstWrite.Error.Message);
            Result<SnapshotManifest> loaded = firstStore.ReadLatest(World);
            Assert.True(loaded.IsSuccess, loaded.Error.Message);
            Assert.Equal(original.AggregateChecksum, loaded.Value.AggregateChecksum);

            CompatibilityParticipant participant = new("gsr.owner", 0);
            CompatibilityStagingFactory factory = new();
            CompatibilityHostSlot host = new(ActiveWorld());
            RestoreSchemaMigrationCatalog catalog = new(
                new[] { new RestoreSchemaTarget(WeatherSchema, 1) });
            StagingWorldRestoreCoordinator coordinator = new(
                new ISnapshotParticipant[] { participant },
                factory,
                catalog,
                host,
                new StagingRestoreConfiguration(
                    DeterminismProfile: DeterminismProfile,
                    RequiredSchemas: new[] { WeatherSchema }));
            WorldRestoreReport report = coordinator.RestoreWithReport(loaded.Value, Options());

            Assert.True(report.Succeeded, report.Failure?.Error.Message);
            Assert.Equal(RestorePhase.Activated, report.Phase);
            OpaqueRecord reportedOpaque = Assert.Single(report.OpaqueRecords);
            Assert.Equal(originalOpaque.Schema, reportedOpaque.Schema);
            Assert.Equal(originalOpaque.SchemaVersion, reportedOpaque.SchemaVersion);
            Assert.Equal(originalOpaque.OwnerModuleId, reportedOpaque.OwnerModuleId);
            Assert.Equal(originalOpaque.Owner, reportedOpaque.Owner);
            Assert.Equal(originalOpaque.Required, reportedOpaque.Required);
            Assert.Equal(originalOpaque.RawPayload.ToArray(), reportedOpaque.RawPayload.ToArray());
            Assert.Equal(originalOpaque.Checksum, reportedOpaque.Checksum);
            SnapshotChunk restoredKnown = Assert.Single(Assert.Single(participant.PrimaryChunks));
            Assert.Equal(knownChunk.ChunkId, restoredKnown.ChunkId);
            Assert.Equal(knownChunk.Payload.ToArray(), restoredKnown.Payload.ToArray());
            Assert.Equal(knownChunk.Checksum, restoredKnown.Checksum);

            OpaqueRecordStore opaqueStore = new();
            Result<Unit> added = opaqueStore.AddRange(report.OpaqueRecords);
            Assert.True(added.IsSuccess, added.Error.Message);
            Assert.Equal(1, opaqueStore.Count);
            Result<Unit> activation = opaqueStore.ValidateForActivation(new[] { WeatherSchema });
            Assert.True(activation.IsSuccess, activation.Error.Message);
            Result<IReadOnlyList<SnapshotChunk>> resavedOpaqueChunks = opaqueStore.ToChunks();
            Assert.True(resavedOpaqueChunks.IsSuccess, resavedOpaqueChunks.Error.Message);
            SnapshotChunk resavedOpaque = Assert.Single(resavedOpaqueChunks.Value);
            Assert.Equal(unknownChunk.ChunkId, resavedOpaque.ChunkId);
            Assert.Equal(unknownChunk.Schema, resavedOpaque.Schema);
            Assert.Equal(unknownChunk.SchemaVersion, resavedOpaque.SchemaVersion);
            Assert.Equal(unknownChunk.OwnerModuleId, resavedOpaque.OwnerModuleId);
            Assert.Equal(unknownChunk.Required, resavedOpaque.Required);
            Assert.Equal(unknownChunk.Payload.ToArray(), resavedOpaque.Payload.ToArray());
            Assert.Equal(unknownChunk.Checksum, resavedOpaque.Checksum);

            SnapshotChunk[] resavedChunks = new[] { restoredKnown, resavedOpaque };
            Array.Sort(resavedChunks, CompareChunks);
            SnapshotManifest resaved = new(
                loaded.Value.Header,
                Array.AsReadOnly(resavedChunks),
                SnapshotChecksum.ComputeAggregateChecksum(loaded.Value.Header, resavedChunks));
            Assert.Equal(original.AggregateChecksum, resaved.AggregateChecksum);
            AtomicSnapshotStore secondStore = new(secondRoot);
            Result<Unit> secondWrite = secondStore.WriteAtomically(resaved);
            Assert.True(secondWrite.IsSuccess, secondWrite.Error.Message);
            Result<SnapshotManifest> reloaded = secondStore.ReadLatest(World);
            Assert.True(reloaded.IsSuccess, reloaded.Error.Message);
            Assert.Equal(original.AggregateChecksum, reloaded.Value.AggregateChecksum);
            SnapshotChunk reloadedOpaque = Assert.Single(
                reloaded.Value.Chunks,
                chunk => chunk.Schema == UnknownSchema);
            Assert.Equal(unknownChunk.ChunkId, reloadedOpaque.ChunkId);
            Assert.Equal(unknownChunk.Checksum, reloadedOpaque.Checksum);
            Assert.Equal(unknownChunk.Payload.ToArray(), reloadedOpaque.Payload.ToArray());
        }
        finally
        {
            DeleteTempRoot(firstRoot);
            DeleteTempRoot(secondRoot);
        }
    }

    [Fact]
    public void UnknownRequiredChunk_LoadBlocksActivationAndLeavesActiveWorldUnchanged()
    {
        SnapshotChunk knownChunk = Chunk(
            WeatherSchema,
            1,
            "gsr.owner",
            new byte[] { 1, 2, 3, 4 },
            required: true,
            chunkId: "chunk.known");
        SnapshotChunk requiredUnknown = Chunk(
            UnknownSchema,
            1,
            "gsr.owner",
            new byte[] { 7, 8 },
            required: true,
            chunkId: "chunk.required-unknown");
        SnapshotManifest manifest = Manifest(knownChunk, requiredUnknown);
        CompatibilityWorld oldWorld = ActiveWorld(epoch: 5, completedTick: 10);
        CompatibilityStagingFactory factory = new();
        CompatibilityHostSlot host = new(oldWorld);
        StagingWorldRestoreCoordinator coordinator = new(
            new ISnapshotParticipant[] { new CompatibilityParticipant("gsr.owner", 0) },
            factory,
            new RestoreSchemaMigrationCatalog(new[] { new RestoreSchemaTarget(WeatherSchema, 1) }),
            host,
            new StagingRestoreConfiguration(
                DeterminismProfile: DeterminismProfile,
                RequiredSchemas: new[] { WeatherSchema }));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, Options());

        Assert.False(report.Succeeded);
        Assert.Equal(RestorePhase.Failed, report.Phase);
        Assert.Null(report.World);
        Assert.NotNull(report.Failure);
        Assert.Equal(RestorePhase.Migrate, report.Failure!.Phase);
        Assert.Equal(ErrorCode.SchemaMismatch, report.Failure.Error.Code);
        Assert.Equal(UnknownSchema, report.Failure.Schema);
        Assert.Empty(report.OpaqueRecords);
        Assert.Equal(0, factory.CreateCalls);
        Assert.Equal(0, host.SwapCalls);
        Assert.Equal(0, oldWorld.DisposeCalls);
        Assert.Equal(WorldState.Active, oldWorld.State);
        Assert.Same(oldWorld, host.CurrentWorld);

        OpaqueRecordStore store = new();
        Result<Unit> added = store.Add(Record(
            UnknownSchema,
            1,
            "gsr.owner",
            null,
            required: true,
            new byte[] { 7, 8 }));
        Assert.True(added.IsSuccess, added.Error.Message);
        Result<Unit> activationBlocked = store.ValidateForActivation(new[] { WeatherSchema });
        Assert.False(activationBlocked.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, activationBlocked.Error.Code);
        Assert.Contains(UnknownSchema.Value, activationBlocked.Error.Detail!, StringComparison.Ordinal);
        Result<Unit> activationAllowed = store.ValidateForActivation(new[] { WeatherSchema, UnknownSchema });
        Assert.True(activationAllowed.IsSuccess, activationAllowed.Error.Message);
    }

    private static int CompareChunks(SnapshotChunk left, SnapshotChunk right)
    {
        int comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.ChunkId.Value, right.ChunkId.Value);
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-compat-unknown-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
