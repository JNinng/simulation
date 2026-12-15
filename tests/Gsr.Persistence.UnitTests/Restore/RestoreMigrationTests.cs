using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.Persistence.UnitTests.Restore;

public sealed class RestoreMigrationTests
{
    private static readonly ContinuationModel OldModel = new(55, 2);

    [Fact]
    public void Restore_MigrationChain_InvokesStepsInOrderAndRebuildsChecksum()
    {
        SnapshotHeader header = RestoreTestSupport.Header();
        SnapshotChunk originalChunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1, 2]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(header, originalChunk);
        DelegateMigrationStep stepOne = new(
            RestoreTestSupport.StateSchema,
            1,
            2,
            input => Result<ReadOnlyMemory<byte>>.Success(
                new ReadOnlyMemory<byte>(RestoreTestSupport.AppendByte(input, 0x10))));
        DelegateMigrationStep stepTwo = new(
            RestoreTestSupport.StateSchema,
            2,
            3,
            input => Result<ReadOnlyMemory<byte>>.Success(
                new ReadOnlyMemory<byte>(RestoreTestSupport.AppendByte(input, 0x20))));
        RestoreSchemaMigrationCatalog catalog = new(
            [new RestoreSchemaTarget(RestoreTestSupport.StateSchema, 3)],
            [stepTwo, stepOne]);
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            catalog,
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(1, stepOne.Calls);
        Assert.Equal(new byte[] { 1, 2 }, Assert.Single(stepOne.Inputs));
        Assert.Equal(1, stepTwo.Calls);
        Assert.Equal(new byte[] { 1, 2, 0x10 }, Assert.Single(stepTwo.Inputs));
        SnapshotChunk restoredChunk = Assert.Single(Assert.Single(participant.PrimaryChunks));
        byte[] expectedPayload = [1, 2, 0x10, 0x20];
        string expectedChecksum = SnapshotChecksum.ComputeChunkChecksum(expectedPayload);
        Assert.Equal(3, restoredChunk.SchemaVersion);
        Assert.Equal(expectedPayload, restoredChunk.Payload.ToArray());
        Assert.Equal(expectedChecksum, restoredChunk.Checksum);
        Assert.Equal(1, originalChunk.SchemaVersion);
        Assert.Equal(new byte[] { 1, 2 }, originalChunk.Payload.ToArray());
        Assert.NotEmpty(participant.Contexts);
        Assert.All(participant.Contexts, context => Assert.Equal(RestoreTestSupport.Context(), context));
        SnapshotChunk expectedChunk = new(
            originalChunk.ChunkId,
            originalChunk.Schema,
            3,
            originalChunk.OwnerModuleId,
            originalChunk.Required,
            new ReadOnlyMemory<byte>(expectedPayload),
            expectedChecksum);
        string expectedAggregate = SnapshotChecksum.ComputeAggregateChecksum(header, new[] { expectedChunk });
        Assert.Equal(expectedAggregate, report.PostMigrationAggregateChecksum);
    }

    [Fact]
    public void Restore_MigrationMissingMiddleStep_ReturnsMigrationMissingWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        DelegateMigrationStep stepOne = new(
            RestoreTestSupport.StateSchema,
            1,
            2,
            input => Result<ReadOnlyMemory<byte>>.Success(
                new ReadOnlyMemory<byte>(RestoreTestSupport.AppendByte(input, 0x10))));
        RestoreSchemaMigrationCatalog catalog = new(
            [new RestoreSchemaTarget(RestoreTestSupport.StateSchema, 3)],
            [stepOne]);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            catalog,
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.MigrationMissing,
            oldWorld,
            host,
            factory);
        Assert.Equal("chunk.state", report.Failure!.ChunkId!.Value.Value);
        Assert.Equal(RestoreTestSupport.StateSchema, report.Failure.Schema);
    }

    [Fact]
    public void Restore_MigrationStepFailure_PropagatesFailureCodeWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        DelegateMigrationStep failingStep = new(
            RestoreTestSupport.StateSchema,
            1,
            2,
            _ => Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "migration rejected payload")));
        RestoreSchemaMigrationCatalog catalog = new(
            [new RestoreSchemaTarget(RestoreTestSupport.StateSchema, 2)],
            [failingStep]);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            catalog,
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
        Assert.Contains("migration rejected payload", report.Failure!.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_MigrationStepThrows_ReturnsInternalErrorWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        DelegateMigrationStep throwingStep = new(
            RestoreTestSupport.StateSchema,
            1,
            2,
            _ => throw new InvalidOperationException("migration boom"));
        RestoreSchemaMigrationCatalog catalog = new(
            [new RestoreSchemaTarget(RestoreTestSupport.StateSchema, 2)],
            [throwingStep]);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            catalog,
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.InternalError,
            oldWorld,
            host,
            factory);
        Assert.Contains("migration boom", report.Failure!.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_MigrationStepMetadataMismatch_ReturnsSchemaMismatchWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        DelegateMigrationCatalog catalog = new()
        {
            TargetResolver = schema => schema == RestoreTestSupport.StateSchema
                ? Result<int>.Success(3)
                : Result<int>.Failure(new GsrError(ErrorCode.NotFound, "unknown schema")),
            StepResolver = (_, _) => Result<IMigrationStep>.Success(new DelegateMigrationStep(
                RestoreTestSupport.StateSchema,
                1,
                5,
                input => Result<ReadOnlyMemory<byte>>.Success(input))),
        };
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            catalog,
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_SnapshotSchemaNewerThanTarget_ReturnsSchemaMismatchWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            2,
            [1]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_MigrationDeterministic_TwoRunsProduceSamePayloadChecksumAndReport()
    {
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [5, 6]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        DelegateMigrationStep step = new(
            RestoreTestSupport.StateSchema,
            1,
            2,
            input => Result<ReadOnlyMemory<byte>>.Success(
                new ReadOnlyMemory<byte>(RestoreTestSupport.AppendByte(input, 0x7F))));
        RestoreSchemaMigrationCatalog catalog = new(
            [new RestoreSchemaTarget(RestoreTestSupport.StateSchema, 2)],
            [step]);
        (WorldRestoreReport firstReport, SnapshotChunk firstChunk) = RunRestore(manifest, catalog);
        (WorldRestoreReport secondReport, SnapshotChunk secondChunk) = RunRestore(manifest, catalog);

        Assert.True(firstReport.Succeeded);
        Assert.True(secondReport.Succeeded);
        Assert.Equal(2, step.Calls);
        Assert.Equal(new byte[] { 5, 6 }, step.Inputs[0]);
        Assert.Equal(new byte[] { 5, 6 }, step.Inputs[1]);
        byte[] expectedPayload = [5, 6, 0x7F];
        Assert.Equal(expectedPayload, firstChunk.Payload.ToArray());
        Assert.Equal(expectedPayload, secondChunk.Payload.ToArray());
        Assert.Equal(firstChunk.Payload.ToArray(), secondChunk.Payload.ToArray());
        Assert.Equal(firstChunk.Checksum, secondChunk.Checksum);
        Assert.Equal(firstReport.PostMigrationAggregateChecksum, secondReport.PostMigrationAggregateChecksum);
        Assert.Equal(new byte[] { 5, 6 }, chunk.Payload.ToArray());
    }

    [Fact]
    public void Restore_UnknownOptionalChunk_PreservesExactBytesChecksumAndExcludesFromParticipant()
    {
        SnapshotChunk knownChunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1]);
        SnapshotChunk unknownChunk = RestoreTestSupport.Chunk(
            "gsr.unknown",
            "chunk.opaque",
            RestoreTestSupport.UnknownSchema.Value,
            9,
            [9, 8, 7],
            required: false);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(knownChunk, unknownChunk);
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        DelegateRestoreHook runtimeHook = new(
            "hooks.runtime",
            RestoreHookStage.RebuildRuntimeState);
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(hooks: [runtimeHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        SnapshotChunk delivered = Assert.Single(Assert.Single(participant.PrimaryChunks));
        Assert.Equal(RestoreTestSupport.StateSchema, delivered.Schema);
        OpaqueRecord opaque = Assert.Single(report.OpaqueRecords);
        Assert.Equal(RestoreTestSupport.UnknownSchema, opaque.Schema);
        Assert.Equal(9, opaque.SchemaVersion);
        Assert.Equal("gsr.unknown", opaque.OwnerModuleId);
        Assert.Null(opaque.Owner);
        Assert.False(opaque.Required);
        Assert.Equal(new byte[] { 9, 8, 7 }, opaque.RawPayload.ToArray());
        Assert.Equal(unknownChunk.Checksum, opaque.Checksum);
        RestoreHookContext hookContext = Assert.Single(runtimeHook.Contexts);
        Assert.Single(hookContext.Chunks);
        OpaqueRecord hookOpaque = Assert.Single(hookContext.OpaqueRecords);
        Assert.Equal(opaque.RawPayload.ToArray(), hookOpaque.RawPayload.ToArray());
        Assert.Equal(opaque.Checksum, hookOpaque.Checksum);
    }

    [Fact]
    public void Restore_UnknownRequiredChunk_ReturnsSchemaMismatchWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk unknownChunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.unknown",
            RestoreTestSupport.UnknownSchema.Value,
            1,
            [1],
            required: true);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(unknownChunk);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
        Assert.Equal("chunk.unknown", report.Failure!.ChunkId!.Value.Value);
        Assert.Equal(RestoreTestSupport.UnknownSchema, report.Failure.Schema);
    }

    [Fact]
    public void Restore_UnknownOptionalChunkWhenPreserveDisabled_ReturnsSchemaMismatchWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk unknownChunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.unknown",
            RestoreTestSupport.UnknownSchema.Value,
            1,
            [1],
            required: false);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(unknownChunk);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(
            manifest,
            RestoreTestSupport.Options(preserveUnknownOptionalChunks: false));

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_OptionalChunkWithUnregisteredOwner_PreservedAsOpaque()
    {
        SnapshotChunk orphanOptional = RestoreTestSupport.Chunk(
            "gsr.unregistered",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [4, 5],
            required: false);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(orphanOptional);
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Empty(Assert.Single(participant.PrimaryChunks));
        OpaqueRecord opaque = Assert.Single(report.OpaqueRecords);
        Assert.Equal(RestoreTestSupport.StateSchema, opaque.Schema);
        Assert.Equal("gsr.unregistered", opaque.OwnerModuleId);
        Assert.Equal(new byte[] { 4, 5 }, opaque.RawPayload.ToArray());
        Assert.Equal(orphanOptional.Checksum, opaque.Checksum);
    }

    [Fact]
    public void Restore_RequiredChunkWithUnregisteredOwner_ReturnsNotFoundWithoutStaging()
    {
        (FakeRestoreWorld oldWorld, FakeRestoreHostSlot host, FakeStagingWorldFactory factory) = CreateActiveHost();
        SnapshotChunk orphanRequired = RestoreTestSupport.Chunk(
            "gsr.unregistered",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [4, 5],
            required: true);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(orphanRequired);
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertMigrateFailure(
            report,
            RestorePhase.Migrate,
            ErrorCode.NotFound,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_NoMigrationNeeded_KeepsOriginalChecksumAndAggregate()
    {
        SnapshotChunk chunk = RestoreTestSupport.Chunk(
            "gsr.owner",
            "chunk.state",
            RestoreTestSupport.StateSchema.Value,
            1,
            [1, 2, 3]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(chunk);
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        SnapshotChunk restored = Assert.Single(Assert.Single(participant.PrimaryChunks));
        Assert.Equal(chunk.Checksum, restored.Checksum);
        Assert.Equal(chunk.SchemaVersion, restored.SchemaVersion);
        Assert.Equal(new byte[] { 1, 2, 3 }, restored.Payload.ToArray());
        Assert.Equal(manifest.AggregateChecksum, report.PostMigrationAggregateChecksum);
    }

    private static (WorldRestoreReport Report, SnapshotChunk RestoredChunk) RunRestore(
        SnapshotManifest manifest,
        IRestoreMigrationCatalog catalog)
    {
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            catalog,
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());
        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());
        SnapshotChunk restoredChunk = Assert.Single(Assert.Single(participant.PrimaryChunks));
        return (report, restoredChunk);
    }

    private static (FakeRestoreWorld OldWorld, FakeRestoreHostSlot Host, FakeStagingWorldFactory Factory) CreateActiveHost()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(
            epoch: 5,
            completedTick: 10,
            model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        return (oldWorld, host, factory);
    }

    private static void AssertMigrateFailure(
        WorldRestoreReport report,
        RestorePhase failedPhase,
        ErrorCode code,
        FakeRestoreWorld oldWorld,
        FakeRestoreHostSlot host,
        FakeStagingWorldFactory factory)
    {
        Assert.False(report.Succeeded);
        Assert.Equal(RestorePhase.Failed, report.Phase);
        Assert.Null(report.World);
        Assert.NotNull(report.Failure);
        Assert.Equal(failedPhase, report.Failure!.Phase);
        Assert.Equal(code, report.Failure.Error.Code);
        Assert.Contains("Phase=" + failedPhase.ToString(), report.Failure.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, factory.CreateCalls);
        Assert.Equal(0, host.SwapCalls);
        RestoreTestSupport.AssertActiveWorldUnchanged(
            oldWorld,
            host,
            WorldState.Active,
            10,
            OldModel);
    }
}
