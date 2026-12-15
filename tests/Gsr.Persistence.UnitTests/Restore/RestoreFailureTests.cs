using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.Persistence.UnitTests.Restore;

public sealed class RestoreFailureTests
{
    private static readonly ContinuationModel OldModel = new(77, 3);

    [Fact]
    public void Restore_NullManifest_ReturnsInvalidArgumentWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(null!, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.InvalidArgument,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_NullOptions_ReturnsInvalidArgumentWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), null!);

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.InvalidArgument,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_NullManifestHeader_ReturnsInvalidArgumentWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        SnapshotManifest manifest = new(null!, Array.AsReadOnly(Array.Empty<SnapshotChunk>()), string.Empty);

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.InvalidArgument,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_NullChunkList_ReturnsValidationFailedWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        SnapshotManifest manifest = new(RestoreTestSupport.Header(), null!, new string('0', 64));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_EmptyWorldIdHeader_ReturnsValidationFailedWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Header() with { WorldId = default },
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1]));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_CorruptChunkChecksum_ReturnsCorruptDataWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk(
                "gsr.owner",
                "chunk.state",
                "gsr.test.state",
                1,
                [1, 2],
                checksum: "sha256:deadbeef"));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.CorruptData,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_CorruptAggregateChecksum_ReturnsCorruptDataWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        SnapshotManifest manifest = ValidManifest() with { AggregateChecksum = new string('0', 64) };

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.CorruptData,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_EmptyChunkPayload_ReturnsValidationFailedWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, []));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_PayloadMutatedAfterManifestCreation_ReturnsCorruptDataWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);
        byte[] payload = [1, 2, 3];
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, payload));
        payload[0] = 99;

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.CorruptData,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void DeserializeManifest_TruncatedEnvelope_ReturnsCorruptData()
    {
        SnapshotManifest manifest = ValidManifest();
        byte[] serialized = SnapshotEnvelopeSerializer.SerializeManifest(manifest);
        byte[] truncated = serialized[..(serialized.Length / 2)];

        Result<SnapshotManifest> result = SnapshotEnvelopeSerializer.DeserializeManifest(truncated);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Restore_RuntimeVersionMismatch_ReturnsSchemaMismatchWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(expectedRuntimeVersion: "9.9.9"));

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_ContentSetHashMismatch_ReturnsSchemaMismatchWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(expectedContentSetHash: "sha256:other"));

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_DeterminismProfileMismatch_ReturnsSchemaMismatchWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(determinismProfile: "profile.other"));

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(requireDeterminismProfileMatch: true));

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.SchemaMismatch,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_DeterminismProfileRequiredButUnconfigured_ReturnsValidationFailed()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            new StagingRestoreConfiguration());

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(requireDeterminismProfileMatch: true));

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_BlankExpectedRuntimeVersion_ReturnsValidationFailed()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(expectedRuntimeVersion: "   "));

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_BlankExpectedContentSetHash_ReturnsValidationFailed()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(expectedContentSetHash: " "));

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_DeterminismMatchNotRequired_AllowsDifferentProfile()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(determinismProfile: "profile.other"));

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest(),
            RestoreTestSupport.Options(requireDeterminismProfileMatch: false));

        Assert.True(report.Succeeded);
        Assert.Equal(1, factory.CreateCalls);
        Assert.True(oldWorld.Disposed);
    }

    [Fact]
    public void Restore_MissingRequiredSchema_ReturnsValidationFailedWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(requiredSchemas: [new SchemaId("gsr.test.required")]));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_RequiredSchemaChunkMarkedOptional_ReturnsValidationFailedWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(requiredSchemas: [RestoreTestSupport.StateSchema]));
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk(
                "gsr.owner",
                "chunk.state",
                "gsr.test.state",
                1,
                [1],
                required: false));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_DuplicateParticipantId_ReturnsDuplicateIdentityWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [
                new RecordingRestoreParticipant("p.dup", 0),
                new RecordingRestoreParticipant("p.dup", 1),
            ]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.DuplicateIdentity,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_NullParticipant_ReturnsInvalidArgumentWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [null!]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.InvalidArgument,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_DuplicateHookId_ReturnsDuplicateIdentityWithoutStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateRestoreHook first = new("hooks.dup", RestoreHookStage.RebuildIndexes);
        DelegateRestoreHook second = new("hooks.dup", RestoreHookStage.RebuildRuntimeState);
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(hooks: [first, second]));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPreStagingFailure(
            report,
            RestorePhase.Validate,
            ErrorCode.DuplicateIdentity,
            oldWorld,
            host,
            factory);
    }

    [Fact]
    public void Restore_VoidRestoreFailure_ReturnsFailedResultWithErrorCode()
    {
        FakeRestoreHostSlot host = new();
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        Result<ISimulationWorld> result = coordinator.Restore(null!, RestoreTestSupport.Options());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, factory.CreateCalls);
    }

    [Fact]
    public void Restore_ParticipantRestorePrimaryFailure_FailsPhaseADisposesStagingAndKeepsActiveWorld()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        RecordingRestoreParticipant failing = new("p.first", 0)
        {
            RestorePrimaryHandler = (_, _, _) => Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "primary rejected")),
        };
        RecordingRestoreParticipant later = new("p.second", 1);
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [failing, later]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest("p.first"), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseA,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
        Assert.Equal("p.first", report.Failure!.ParticipantId);
        Assert.Contains("ParticipantId='p.first'", report.Failure.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, later.RestorePrimaryCalls);
        FakeRestoreWorld staging = Assert.Single(factory.CreatedWorlds);
        Assert.True(staging.Disposed);
        Assert.Equal(1, staging.ConfigureCalls);
        Assert.Equal(0, staging.InitializeCalls);
    }

    [Fact]
    public void Restore_ParticipantRestorePrimaryThrows_FailsPhaseAWithInternalError()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        RecordingRestoreParticipant failing = new("p.first", 0)
        {
            RestorePrimaryHandler = (_, _, _) => throw new InvalidOperationException("primary boom"),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(host, factory, [failing]);

        WorldRestoreReport report = coordinator.RestoreWithReport(
            ValidManifest("p.first"),
            RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseA,
            ErrorCode.InternalError,
            oldWorld,
            host,
            factory);
        Assert.Contains("primary boom", report.Failure!.Error.Detail, StringComparison.Ordinal);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    [Fact]
    public void Restore_IdentityConflict_FailsPhaseAWithOwnershipConflict()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        RestoreLocator locator = RestoreTestSupport.Locator(1);
        RecordingRestoreParticipant conflicting = new("gsr.owner", 0)
        {
            RestorePrimaryHandler = (_, _, identities) =>
            {
                Result<Unit> first = identities.Add(RestoreTestSupport.Reference(1), locator);
                if (!first.IsSuccess)
                {
                    return first;
                }

                return identities.Add(RestoreTestSupport.Reference(2), locator);
            },
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(host, factory, [conflicting]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseA,
            ErrorCode.OwnershipConflict,
            oldWorld,
            host,
            factory);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    [Fact]
    public void Restore_ParticipantRestoreReferencesFailure_FailsPhaseBDisposesStagingAndSkipsValidation()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        RecordingRestoreParticipant failing = new("gsr.owner", 0)
        {
            RestoreReferencesHandler = (_, _) => Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "missing required reference")),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(host, factory, [failing]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseB,
            ErrorCode.NotFound,
            oldWorld,
            host,
            factory);
        Assert.Equal("gsr.owner", report.Failure!.ParticipantId);
        Assert.Equal(0, failing.ValidateRestoredCalls);
        FakeRestoreWorld staging = Assert.Single(factory.CreatedWorlds);
        Assert.True(staging.Disposed);
        Assert.Equal(0, staging.InitializeCalls);
    }

    [Fact]
    public void Restore_ParticipantValidateRestoredFailure_FailsValidateActivatedWithoutActivating()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        RecordingRestoreParticipant failing = new("gsr.owner", 0)
        {
            ValidateRestoredHandler = _ => Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "restored invariant violated")),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(host, factory, [failing]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.ValidateActivated,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
        Assert.Equal("gsr.owner", report.Failure!.ParticipantId);
        FakeRestoreWorld staging = Assert.Single(factory.CreatedWorlds);
        Assert.True(staging.Disposed);
        Assert.Equal(0, staging.InitializeCalls);
    }

    [Fact]
    public void Restore_RebuildHookFailure_FailsPhaseBDisposesStagingAndSkipsLaterHooks()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateRestoreHook failingHook = new(
            "hooks.runtime",
            RestoreHookStage.RebuildRuntimeState,
            handler: _ => Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "timer owner missing")));
        DelegateRestoreHook laterHook = new("hooks.schedule", RestoreHookStage.RebuildSchedulePlan);
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [participant],
            RestoreTestSupport.Configuration(hooks: [failingHook, laterHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseB,
            ErrorCode.NotFound,
            oldWorld,
            host,
            factory);
        Assert.Contains("HookId='hooks.runtime'", report.Failure!.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, laterHook.Calls);
        Assert.Equal(0, participant.ValidateRestoredCalls);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    [Fact]
    public void Restore_InvariantHookFailure_FailsValidateActivatedWithoutActivating()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateRestoreHook invariantHook = new(
            "hooks.invariant",
            RestoreHookStage.ValidateWorldInvariants,
            handler: _ => Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "world invariant failed")));
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(hooks: [invariantHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.ValidateActivated,
            ErrorCode.CoreInvariantViolation,
            oldWorld,
            host,
            factory);
        FakeRestoreWorld staging = Assert.Single(factory.CreatedWorlds);
        Assert.True(staging.Disposed);
        Assert.Equal(0, staging.InitializeCalls);
    }

    [Fact]
    public void Restore_HookActivatesStaging_FailsWithCoreInvariantViolationAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateRestoreHook activatingHook = new(
            "hooks.index",
            RestoreHookStage.RebuildIndexes,
            handler: context =>
            {
                Result<Unit> activated = context.StagingWorld.Initialize();
                return activated.IsSuccess
                    ? Result<Unit>.Success(Unit.Value)
                    : Result<Unit>.Failure(activated.Error);
            });
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(hooks: [activatingHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseB,
            ErrorCode.CoreInvariantViolation,
            oldWorld,
            host,
            factory);
        FakeRestoreWorld staging = Assert.Single(factory.CreatedWorlds);
        Assert.True(staging.Disposed);
        Assert.Equal(1, staging.InitializeCalls);
    }

    [Fact]
    public void Restore_FactoryFailure_FailsStagingCreateWithoutTouchingActiveWorld()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new()
        {
            Failure = new GsrError(ErrorCode.IoFailure, "staging storage unavailable"),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.StagingCreate, ErrorCode.IoFailure, oldWorld, host);
        Assert.Equal(1, factory.CreateCalls);
        Assert.Empty(factory.CreatedWorlds);
    }

    [Fact]
    public void Restore_FactoryThrows_FailsStagingCreateWithInternalError()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new()
        {
            ExceptionToThrow = new InvalidOperationException("factory boom"),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.StagingCreate, ErrorCode.InternalError, oldWorld, host);
        Assert.Contains("factory boom", report.Failure!.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_StagingWorldWrongIdentity_FailsAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeRestoreWorld? created = null;
        FakeStagingWorldFactory factory = new()
        {
            Handler = request =>
            {
                created = new FakeRestoreWorld(
                    RestoreTestSupport.OtherWorld,
                    request.WorldEpoch,
                    request.Header.CompletedTick);
                return Result<ISimulationWorld>.Success(created);
            },
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.StagingCreate, ErrorCode.ValidationFailed, oldWorld, host);
        Assert.NotNull(created);
        Assert.True(created!.Disposed);
        Assert.Equal(0, host.SwapCalls);
    }

    [Fact]
    public void Restore_StagingWorldWrongEpoch_FailsAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeRestoreWorld? created = null;
        FakeStagingWorldFactory factory = new()
        {
            Handler = request =>
            {
                created = new FakeRestoreWorld(
                    request.WorldId,
                    request.WorldEpoch + 1,
                    request.Header.CompletedTick);
                return Result<ISimulationWorld>.Success(created);
            },
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.StagingCreate, ErrorCode.ValidationFailed, oldWorld, host);
        Assert.NotNull(created);
        Assert.True(created!.Disposed);
    }

    [Fact]
    public void Restore_StagingConfigureFailure_FailsAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeRestoreWorld? created = null;
        FakeStagingWorldFactory factory = new()
        {
            Handler = request =>
            {
                created = new FakeRestoreWorld(
                    request.WorldId,
                    request.WorldEpoch,
                    request.Header.CompletedTick)
                {
                    ConfigureFailure = new GsrError(ErrorCode.ValidationFailed, "configure rejected"),
                };
                return Result<ISimulationWorld>.Success(created);
            },
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.StagingCreate, ErrorCode.ValidationFailed, oldWorld, host);
        Assert.NotNull(created);
        Assert.True(created!.Disposed);
        Assert.Equal(1, created.ConfigureCalls);
        Assert.Equal(0, created.InitializeCalls);
    }

    [Fact]
    public void Restore_StagingFactoryReturnsActiveWorld_FailsAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeRestoreWorld? created = null;
        FakeStagingWorldFactory factory = new()
        {
            Handler = request =>
            {
                created = new FakeRestoreWorld(
                    request.WorldId,
                    request.WorldEpoch,
                    request.Header.CompletedTick);
                _ = created.Configure();
                _ = created.Initialize();
                return Result<ISimulationWorld>.Success(created);
            },
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.StagingCreate, ErrorCode.InvalidState, oldWorld, host);
        Assert.NotNull(created);
        Assert.True(created!.Disposed);
        Assert.Equal(0, host.SwapCalls);
    }

    [Fact]
    public void Restore_StagingInitializeFailure_FailsActivatedDisposesStagingAndDoesNotSwap()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeRestoreWorld? created = null;
        FakeStagingWorldFactory factory = new()
        {
            Handler = request =>
            {
                created = new FakeRestoreWorld(
                    request.WorldId,
                    request.WorldEpoch,
                    request.Header.CompletedTick)
                {
                    InitializeFailure = new GsrError(ErrorCode.ValidationFailed, "initialize rejected"),
                };
                return Result<ISimulationWorld>.Success(created);
            },
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.Activated, ErrorCode.ValidationFailed, oldWorld, host);
        Assert.NotNull(created);
        Assert.True(created!.Disposed);
        Assert.Equal(1, created.ConfigureCalls);
        Assert.Equal(1, created.InitializeCalls);
        Assert.Equal(0, host.SwapCalls);
    }

    [Fact]
    public void Restore_HostSwapFailure_PreservesPreviousWorldAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld)
        {
            SwapFailure = new GsrError(ErrorCode.ConcurrencyConflict, "active world changed"),
        };
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.Activated, ErrorCode.ConcurrencyConflict, oldWorld, host);
        FakeRestoreWorld staging = Assert.Single(factory.CreatedWorlds);
        Assert.True(staging.Disposed);
        Assert.Equal(1, staging.ConfigureCalls);
        Assert.Equal(1, staging.InitializeCalls);
        Assert.Equal(1, host.SwapCalls);
        Assert.Equal(0, oldWorld.DisposeCalls);
    }

    [Fact]
    public void Restore_HostSwapThrows_FailsActivatedWithInternalErrorAndDisposesStaging()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld)
        {
            ExceptionToThrow = new InvalidOperationException("swap boom"),
        };
        FakeStagingWorldFactory factory = new();
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)]);

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertFalseReport(report, RestorePhase.Activated, ErrorCode.InternalError, oldWorld, host);
        Assert.Contains("swap boom", report.Failure!.Error.Detail, StringComparison.Ordinal);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    [Fact]
    public void Restore_IntegrityValidatorFailure_FailsPhaseBDisposesStagingAndKeepsActiveWorld()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateIntegrityValidator validator = new()
        {
            Handler = _ => Result<RestoreIntegrityReport>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "integrity validation failed")),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(integrityValidator: validator));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseB,
            ErrorCode.ValidationFailed,
            oldWorld,
            host,
            factory);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    [Fact]
    public void Restore_MissingReferenceRejected_FailsPhaseBWithNotFoundAndKeepsActiveWorld()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateIntegrityValidator validator = new()
        {
            Handler = _ => Result<RestoreIntegrityReport>.Success(new RestoreIntegrityReport(
                [
                    new RestoreMissingReference(
                        RestoreTestSupport.Reference(5),
                        null,
                        MissingReferencePolicy.Reject,
                        "required link"),
                ],
                Array.Empty<RestoreOrphanFinding>())),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(integrityValidator: validator));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseB,
            ErrorCode.NotFound,
            oldWorld,
            host,
            factory);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    [Fact]
    public void Restore_OrphanTimerRejected_FailsPhaseBWithNotFoundAndKeepsActiveWorld()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10, model: OldModel);
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        DelegateIntegrityValidator validator = new()
        {
            Handler = _ => Result<RestoreIntegrityReport>.Success(new RestoreIntegrityReport(
                Array.Empty<RestoreMissingReference>(),
                [
                    new RestoreOrphanFinding(
                        RestoreOrphanKind.Timer,
                        RestoreOrphanPolicy.Reject,
                        RestoreTestSupport.Reference(7),
                        new StableId(8, 8),
                        "timer owner missing"),
                ])),
        };
        StagingWorldRestoreCoordinator coordinator = CreateCoordinator(
            host,
            factory,
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            RestoreTestSupport.Configuration(integrityValidator: validator));

        WorldRestoreReport report = coordinator.RestoreWithReport(ValidManifest(), RestoreTestSupport.Options());

        AssertPostStagingFailure(
            report,
            RestorePhase.PhaseB,
            ErrorCode.NotFound,
            oldWorld,
            host,
            factory);
        Assert.Contains("Kind=Timer", report.Failure!.Error.Detail, StringComparison.Ordinal);
        Assert.True(Assert.Single(factory.CreatedWorlds).Disposed);
    }

    private static SnapshotManifest ValidManifest(string owner = "gsr.owner")
    {
        return RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk(owner, "chunk.state", "gsr.test.state", 1, [1]));
    }

    private static StagingWorldRestoreCoordinator CreateCoordinator(
        FakeRestoreHostSlot host,
        FakeStagingWorldFactory factory,
        IReadOnlyList<ISnapshotParticipant> participants,
        StagingRestoreConfiguration? configuration = null,
        IRestoreMigrationCatalog? catalog = null)
    {
        return new StagingWorldRestoreCoordinator(
            participants,
            factory,
            catalog ?? RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            configuration ?? RestoreTestSupport.Configuration());
    }

    private static void AssertPreStagingFailure(
        WorldRestoreReport report,
        RestorePhase failedPhase,
        ErrorCode code,
        FakeRestoreWorld oldWorld,
        FakeRestoreHostSlot host,
        FakeStagingWorldFactory factory)
    {
        AssertFalseReport(report, failedPhase, code, oldWorld, host);
        Assert.Equal(0, factory.CreateCalls);
    }

    private static void AssertPostStagingFailure(
        WorldRestoreReport report,
        RestorePhase failedPhase,
        ErrorCode code,
        FakeRestoreWorld oldWorld,
        FakeRestoreHostSlot host,
        FakeStagingWorldFactory factory)
    {
        AssertFalseReport(report, failedPhase, code, oldWorld, host);
        Assert.Equal(1, factory.CreateCalls);
    }

    private static void AssertFalseReport(
        WorldRestoreReport report,
        RestorePhase failedPhase,
        ErrorCode code,
        FakeRestoreWorld oldWorld,
        FakeRestoreHostSlot host)
    {
        Assert.False(report.Succeeded);
        Assert.Equal(RestorePhase.Failed, report.Phase);
        Assert.Null(report.World);
        Assert.NotNull(report.Failure);
        Assert.Equal(failedPhase, report.Failure!.Phase);
        Assert.Equal(code, report.Failure.Error.Code);
        Assert.Contains("Phase=" + failedPhase.ToString(), report.Failure.Error.Detail, StringComparison.Ordinal);
        RestoreTestSupport.AssertActiveWorldUnchanged(oldWorld, host, WorldState.Active, 10, OldModel);
    }
}
