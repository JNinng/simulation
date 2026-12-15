using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.Persistence.UnitTests.Restore;

public sealed class StagingWorldRestoreCoordinatorTests
{
    [Fact]
    public void WorldRestorerContract_RestoreMethod_MatchesApiPersist002()
    {
        Type contract = typeof(IWorldRestorer);

        Assert.Equal("Gsr.Persistence.Runtime", contract.Namespace);
        MethodInfo? method = contract.GetMethod("Restore");
        Assert.NotNull(method);
        Assert.Equal(typeof(Result<ISimulationWorld>), method!.ReturnType);
        ParameterInfo[] parameters = method.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.Equal(typeof(SnapshotManifest), parameters[0].ParameterType);
        Assert.Equal(typeof(RestoreOptions), parameters[1].ParameterType);
        Assert.True(typeof(IWorldRestorer).IsAssignableFrom(typeof(StagingWorldRestoreCoordinator)));
    }

    [Fact]
    public void Restore_ValidManifest_CreatesConfiguresInitializesAndSwapsStagingWorld()
    {
        FakeRestoreHostSlot host = new(RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10));
        FakeRestoreWorld oldWorld = Assert.IsType<FakeRestoreWorld>(host.Current);
        FakeStagingWorldFactory factory = new();
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1, 2, 3]));
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(RestorePhase.Activated, report.Phase);
        Assert.Null(report.Failure);
        Assert.Equal(RestoreTestSupport.World, report.WorldId);
        Assert.NotNull(report.World);
        FakeRestoreWorld staging = Assert.IsType<FakeRestoreWorld>(report.World);
        Assert.Same(factory.LastCreatedWorld, staging);
        Assert.Equal(WorldState.Active, staging.State);
        Assert.Equal(6ul, staging.Epoch);
        Assert.Equal(42, staging.CompletedTick);
        Assert.Equal(1, staging.ConfigureCalls);
        Assert.Equal(1, staging.InitializeCalls);
        Assert.False(staging.Disposed);
        Assert.Equal(1, factory.CreateCalls);
        StagingWorldRequest request = Assert.Single(factory.Requests);
        Assert.Equal(RestoreTestSupport.World, request.WorldId);
        Assert.Equal(6ul, request.WorldEpoch);
        Assert.Equal(manifest.Header, request.Header);
        Assert.Equal(RestoreTestSupport.Context(), request.SnapshotContext);
        Assert.Equal(1, host.SwapCalls);
        WorldSwapRequest swapRequest = Assert.Single(host.SwapRequests);
        Assert.Same(oldWorld, swapRequest.ExpectedCurrentWorld);
        Assert.Same(staging, swapRequest.StagingWorld);
        Assert.False(host.ExpectedWorldWasDisposedAtSwap);
        Assert.Same(staging, host.Current);
        Assert.True(oldWorld.Disposed);
        Assert.Equal(1, oldWorld.DisposeCalls);
        Assert.Equal(manifest.AggregateChecksum, report.PostMigrationAggregateChecksum);
        Assert.Empty(report.Diagnostics);
        Assert.Empty(report.OpaqueRecords);
        Assert.Empty(report.MissingReferences);
        Assert.Empty(report.OrphanFindings);
    }

    [Fact]
    public void Restore_NoActiveWorld_CreatesStagingWithEpochOne()
    {
        FakeRestoreHostSlot host = new();
        FakeStagingWorldFactory factory = new();
        RecordingRestoreParticipant participant = new("gsr.owner", 0);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(1ul, report.World!.Epoch);
        Assert.Equal(1ul, Assert.Single(factory.Requests).WorldEpoch);
        Assert.Equal(1, host.SwapCalls);
        Assert.Null(Assert.Single(host.SwapRequests).ExpectedCurrentWorld);
        Assert.Same(report.World, host.Current);
    }

    [Fact]
    public void Restore_ParticipantsOutOfOrder_ExecutesPhasesInCaptureOrderThenParticipantId()
    {
        List<string> operations = new();
        RecordingRestoreParticipant orderOne = new("p.m", 1, operations);
        RecordingRestoreParticipant sameOrderZ = new("p.z", 0, operations);
        RecordingRestoreParticipant sameOrderA = new("p.a", 0, operations);
        SchemaId schemaM = new("gsr.test.m");
        SchemaId schemaZ = new("gsr.test.z");
        SchemaId schemaA = new("gsr.test.a");
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("p.m", "chunk.m", schemaM.Value, 1, [1]),
            RestoreTestSupport.Chunk("p.z", "chunk.z", schemaZ.Value, 1, [2]),
            RestoreTestSupport.Chunk("p.a", "chunk.a", schemaA.Value, 1, [3]));
        StagingWorldRestoreCoordinator coordinator = new(
            [orderOne, sameOrderZ, sameOrderA],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(schemaA, schemaM, schemaZ),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(
            new[]
            {
                "p.a.primary",
                "p.z.primary",
                "p.m.primary",
                "p.a.references",
                "p.z.references",
                "p.m.references",
                "p.a.validate",
                "p.z.validate",
                "p.m.validate",
            },
            operations.ToArray());
    }

    [Fact]
    public void Restore_ParticipantChunks_GroupedByOwnerAndOrderedBySchemaThenChunkId()
    {
        RecordingRestoreParticipant owner = new("p.owner", 0);
        RecordingRestoreParticipant other = new("p.other", 1);
        SchemaId schemaA = new("gsr.test.a");
        SchemaId schemaM = new("gsr.test.m");
        SchemaId schemaZ = new("gsr.test.z");
        SchemaId schemaO = new("gsr.test.o");
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("p.owner", "chunk.z", schemaZ.Value, 1, [3]),
            RestoreTestSupport.Chunk("p.owner", "chunk.a", schemaA.Value, 1, [1]),
            RestoreTestSupport.Chunk("p.owner", "chunk.m", schemaM.Value, 1, [2]),
            RestoreTestSupport.Chunk("p.other", "chunk.o", schemaO.Value, 1, [4]));
        StagingWorldRestoreCoordinator coordinator = new(
            [owner, other],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(schemaA, schemaM, schemaZ, schemaO),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        IReadOnlyList<SnapshotChunk> ownerChunks = Assert.Single(owner.PrimaryChunks);
        Assert.Equal(
            new[] { "chunk.a", "chunk.m", "chunk.z" },
            ownerChunks.Select(chunk => chunk.ChunkId.Value).ToArray());
        Assert.Equal(
            new[] { "gsr.test.a", "gsr.test.m", "gsr.test.z" },
            ownerChunks.Select(chunk => chunk.Schema.Value).ToArray());
        IReadOnlyList<SnapshotChunk> otherChunks = Assert.Single(other.PrimaryChunks);
        Assert.Equal("chunk.o", Assert.Single(otherChunks).ChunkId.Value);
        Assert.NotEmpty(owner.Contexts);
        Assert.All(owner.Contexts, context => Assert.Equal(RestoreTestSupport.Context(), context));
    }

    [Fact]
    public void Restore_RestoreDoesNotInvokeParticipantCapture()
    {
        RecordingRestoreParticipant participant = new("gsr.owner", 0)
        {
            CaptureHandler = _ => throw new InvalidOperationException("Capture must not be called during restore."),
        };
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(0, participant.CaptureCalls);
    }

    [Fact]
    public void Restore_PhaseAIdentityRegistry_AvailableToPhaseBAndHooks()
    {
        ObjectRef reference = RestoreTestSupport.Reference(10);
        RestoreLocator locator = RestoreTestSupport.Locator(10);
        bool phaseBResolved = false;
        bool hookResolved = false;
        RecordingRestoreParticipant referencesFirst = new("p.refs", 0);
        referencesFirst.RestoreReferencesHandler = (_, identities) =>
        {
            Result<RestoreLocator> found = identities.Find(reference);
            phaseBResolved = found.IsSuccess && found.Value == locator;
            return found.IsSuccess
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(found.Error);
        };
        RecordingRestoreParticipant primarySecond = new("p.primary", 1);
        primarySecond.RestorePrimaryHandler = (_, _, identities) => identities.Add(reference, locator);
        DelegateRestoreHook indexHook = new(
            "hooks.index",
            RestoreHookStage.RebuildIndexes,
            handler: context =>
            {
                Result<RestoreLocator> found = context.Identities.Find(reference);
                hookResolved = found.IsSuccess && found.Value == locator;
                return Result<Unit>.Success(Unit.Value);
            });
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("p.primary", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [referencesFirst, primarySecond],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(hooks: [indexHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.True(phaseBResolved);
        Assert.True(hookResolved);
        Assert.Same(
            Assert.Single(primarySecond.PrimaryIdentities),
            Assert.Single(referencesFirst.ReferenceIdentities));
        Assert.Equal(1, indexHook.Calls);
    }

    [Fact]
    public void Restore_Hooks_RunInStageOrderThenOrderThenHookId()
    {
        List<string> operations = new();
        RecordingRestoreParticipant participant = new("p.one", 0, operations);
        DelegateRestoreHook invariantHook = new(
            "hooks.invariant",
            RestoreHookStage.ValidateWorldInvariants,
            operations: operations);
        DelegateRestoreHook scheduleHook = new(
            "hooks.schedule",
            RestoreHookStage.RebuildSchedulePlan,
            operations: operations);
        DelegateRestoreHook timerHook = new(
            "hooks.timer",
            RestoreHookStage.RebuildRuntimeState,
            order: 5,
            operations: operations);
        DelegateRestoreHook rngHook = new(
            "hooks.rng",
            RestoreHookStage.RebuildRuntimeState,
            order: 5,
            operations: operations);
        DelegateRestoreHook earlyHook = new(
            "hooks.early",
            RestoreHookStage.RebuildRuntimeState,
            order: 1,
            operations: operations);
        DelegateRestoreHook indexHook = new(
            "hooks.index",
            RestoreHookStage.RebuildIndexes,
            order: 2,
            operations: operations);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("p.one", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [participant],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(
                hooks: [invariantHook, scheduleHook, timerHook, rngHook, earlyHook, indexHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(
            new[]
            {
                "p.one.primary",
                "p.one.references",
                "hooks.index",
                "hooks.early",
                "hooks.rng",
                "hooks.timer",
                "hooks.schedule",
                "p.one.validate",
                "hooks.invariant",
            },
            operations.ToArray());
        Assert.Equal(RestorePhase.PhaseB, Assert.Single(indexHook.Contexts).Phase);
        Assert.Equal(RestorePhase.PhaseB, Assert.Single(earlyHook.Contexts).Phase);
        Assert.Equal(RestorePhase.PhaseB, Assert.Single(rngHook.Contexts).Phase);
        Assert.Equal(RestorePhase.PhaseB, Assert.Single(timerHook.Contexts).Phase);
        Assert.Equal(RestorePhase.PhaseB, Assert.Single(scheduleHook.Contexts).Phase);
        Assert.Equal(RestorePhase.ValidateActivated, Assert.Single(invariantHook.Contexts).Phase);
    }

    [Fact]
    public void Restore_HookContext_StagingWorldIsConfiguredAndRejectsTickAdvance()
    {
        WorldState? observedState = null;
        TickStatus? observedTickStatus = null;
        DelegateRestoreHook runtimeHook = new(
            "hooks.runtime",
            RestoreHookStage.RebuildRuntimeState,
            handler: context =>
            {
                observedState = context.StagingWorld.State;
                observedTickStatus = context.StagingWorld.AdvanceOneTick().Status;
                return Result<Unit>.Success(Unit.Value);
            });
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(hooks: [runtimeHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(WorldState.Configured, observedState);
        Assert.Equal(TickStatus.Rejected, observedTickStatus);
    }

    [Fact]
    public void Restore_IntegrityValidator_AllowedMissingReferencesAndOrphans_ReportedWithoutFailing()
    {
        ObjectRef missingReference = RestoreTestSupport.Reference(5);
        DefinitionId definitionId = DefinitionId.Create("gsr", "def").Value;
        DefinitionRef definitionRef = new(definitionId, new DefinitionVersion(1, 0, 0), "hash-a");
        RestoreMissingReference allowed = new(
            missingReference,
            null,
            MissingReferencePolicy.AllowWithDiagnostic,
            "optional link");
        RestoreMissingReference dropped = new(
            null,
            definitionRef,
            MissingReferencePolicy.DropReference,
            "removed definition");
        ObjectRef timerOwner = RestoreTestSupport.Reference(11);
        RestoreOrphanFinding timerFinding = new(
            RestoreOrphanKind.Timer,
            RestoreOrphanPolicy.TransferToWorld,
            timerOwner,
            new StableId(9, 1),
            "timer owner missing");
        RestoreOrphanFinding resourceFinding = new(
            RestoreOrphanKind.OwnedResource,
            RestoreOrphanPolicy.Keep,
            RestoreTestSupport.Reference(12),
            new StableId(9, 2),
            "resource retained");
        RestoreOrphanFinding ownerFinding = new(
            RestoreOrphanKind.OwnerReference,
            RestoreOrphanPolicy.Remove,
            RestoreTestSupport.Reference(13),
            null,
            "dangling owner");
        DelegateIntegrityValidator validator = new()
        {
            Handler = _ => Result<RestoreIntegrityReport>.Success(new RestoreIntegrityReport(
                [allowed, dropped],
                [timerFinding, resourceFinding, ownerFinding])),
        };
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(integrityValidator: validator));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(1, validator.Calls);
        Assert.Equal(
            new[] { MissingReferencePolicy.AllowWithDiagnostic, MissingReferencePolicy.DropReference },
            report.MissingReferences.Select(finding => finding.Policy).ToArray());
        Assert.Equal(missingReference, report.MissingReferences[0].Reference);
        Assert.Equal(definitionRef, report.MissingReferences[1].Definition);
        Assert.Equal(
            new[] { RestoreOrphanKind.Timer, RestoreOrphanKind.OwnedResource, RestoreOrphanKind.OwnerReference },
            report.OrphanFindings.Select(finding => finding.Kind).ToArray());
        Assert.Equal(
            new[] { RestoreOrphanPolicy.TransferToWorld, RestoreOrphanPolicy.Keep, RestoreOrphanPolicy.Remove },
            report.OrphanFindings.Select(finding => finding.Policy).ToArray());
        Assert.Equal(timerOwner, report.OrphanFindings[0].Owner);
        Assert.Equal(new StableId(9, 1), report.OrphanFindings[0].ResourceId);
        Assert.Equal(5, report.Diagnostics.Count);
        Assert.All(report.Diagnostics, diagnostic => Assert.Equal(RestorePhase.PhaseB, diagnostic.Phase));
    }

    [Fact]
    public void Restore_Continuation_MatchesUninterruptedRun()
    {
        const int TickCount = 5;
        ContinuationModel initialModel = new(11, 7);
        SnapshotHeader header = RestoreTestSupport.Header(tick: 3, generation: 2);
        byte[] payload = RestoreTestSupport.EncodeModel(initialModel);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            header,
            RestoreTestSupport.Chunk("gsr.domain", "chunk.state", "gsr.test.state", 1, payload));
        DelegateRestoreHook stateHook = new(
            "hooks.runtime.state",
            RestoreHookStage.RebuildRuntimeState,
            handler: context =>
            {
                SnapshotChunk chunk = Assert.Single(context.Chunks);
                FakeRestoreWorld stagingWorld = Assert.IsType<FakeRestoreWorld>(context.StagingWorld);
                stagingWorld.Model = RestoreTestSupport.DecodeModel(chunk.Payload.Span);
                return Result<Unit>.Success(Unit.Value);
            });
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.domain", 0)],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(hooks: [stateHook]));

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        FakeRestoreWorld restoredWorld = Assert.IsType<FakeRestoreWorld>(report.World);
        (long Tick, ContinuationModel Model)[] restoredSequence = AdvanceAndCapture(restoredWorld, TickCount);
        FakeRestoreWorld directWorld = RestoreTestSupport.ActiveWorld(
            epoch: 1,
            completedTick: header.CompletedTick,
            model: initialModel);
        (long Tick, ContinuationModel Model)[] directSequence = AdvanceAndCapture(directWorld, TickCount);

        Assert.Equal(directSequence, restoredSequence);
        Assert.Equal(header.CompletedTick + TickCount, restoredWorld.CompletedTick);
        Assert.Equal(directWorld.Model, restoredWorld.Model);
    }

    [Fact]
    public void Restore_SameManifestAndOptionsTwice_ProducesIdenticalStateAndReport()
    {
        ContinuationModel initialModel = new(23, 4);
        SnapshotHeader header = RestoreTestSupport.Header(tick: 6, generation: 3);
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            header,
            RestoreTestSupport.Chunk("gsr.domain", "chunk.state", "gsr.test.state", 1, RestoreTestSupport.EncodeModel(initialModel)),
            RestoreTestSupport.Chunk(
                "gsr.unknown",
                "chunk.opaque",
                RestoreTestSupport.UnknownSchema.Value,
                9,
                [7, 8, 9],
                required: false));
        RestoreOptions options = RestoreTestSupport.Options();
        RestoreRunResult firstRun = RunDeterministicRestore(manifest, options);
        RestoreRunResult secondRun = RunDeterministicRestore(manifest, options);

        Assert.True(firstRun.Report.Succeeded);
        Assert.True(secondRun.Report.Succeeded);
        Assert.Equal(firstRun.Report.PostMigrationAggregateChecksum, secondRun.Report.PostMigrationAggregateChecksum);
        Assert.Equal(firstRun.FinalModel, secondRun.FinalModel);
        Assert.Equal(firstRun.FinalTick, secondRun.FinalTick);
        Assert.Equal(firstRun.Models, secondRun.Models);
        OpaqueRecord firstOpaque = Assert.Single(firstRun.Report.OpaqueRecords);
        OpaqueRecord secondOpaque = Assert.Single(secondRun.Report.OpaqueRecords);
        Assert.Equal(firstOpaque.Schema, secondOpaque.Schema);
        Assert.Equal(firstOpaque.SchemaVersion, secondOpaque.SchemaVersion);
        Assert.Equal(firstOpaque.OwnerModuleId, secondOpaque.OwnerModuleId);
        Assert.Equal(firstOpaque.Checksum, secondOpaque.Checksum);
        Assert.Equal(firstOpaque.RawPayload.ToArray(), secondOpaque.RawPayload.ToArray());
    }

    [Fact]
    public void Restore_PreviousWorldDisposeThrows_ReportsDiagnosticAndKeepsActivatedWorld()
    {
        FakeRestoreWorld oldWorld = RestoreTestSupport.ActiveWorld(epoch: 5, completedTick: 10);
        oldWorld.DisposeException = new InvalidOperationException("old world dispose failed");
        FakeRestoreHostSlot host = new(oldWorld);
        FakeStagingWorldFactory factory = new();
        SnapshotManifest manifest = RestoreTestSupport.Manifest(
            RestoreTestSupport.Chunk("gsr.owner", "chunk.state", "gsr.test.state", 1, [1]));
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.owner", 0)],
            factory,
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            host,
            RestoreTestSupport.Configuration());

        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, RestoreTestSupport.Options());

        Assert.True(report.Succeeded);
        Assert.Equal(RestorePhase.Activated, report.Phase);
        Assert.Same(factory.LastCreatedWorld, report.World);
        Assert.Same(report.World, host.Current);
        Assert.Equal(1, oldWorld.DisposeCalls);
        RestoreDiagnostic diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal(RestorePhase.Activated, diagnostic.Phase);
        Assert.Equal(ErrorCode.InternalError, diagnostic.Code);
        Assert.Contains("dispose failed", diagnostic.Detail, StringComparison.OrdinalIgnoreCase);
    }

    private static (long Tick, ContinuationModel Model)[] AdvanceAndCapture(
        FakeRestoreWorld world,
        int tickCount)
    {
        (long Tick, ContinuationModel Model)[] sequence = new (long Tick, ContinuationModel Model)[tickCount];
        for (int index = 0; index < tickCount; index++)
        {
            TickResult tickResult = world.AdvanceOneTick();
            Assert.Equal(TickStatus.Completed, tickResult.Status);
            sequence[index] = (world.CompletedTick, world.Model!);
        }

        return sequence;
    }

    private static RestoreRunResult RunDeterministicRestore(
        SnapshotManifest manifest,
        RestoreOptions options)
    {
        DelegateRestoreHook stateHook = new(
            "hooks.runtime.state",
            RestoreHookStage.RebuildRuntimeState,
            handler: context =>
            {
                SnapshotChunk chunk = Assert.Single(
                    context.Chunks,
                    candidate => candidate.Schema == RestoreTestSupport.StateSchema);
                FakeRestoreWorld stagingWorld = Assert.IsType<FakeRestoreWorld>(context.StagingWorld);
                stagingWorld.Model = RestoreTestSupport.DecodeModel(chunk.Payload.Span);
                return Result<Unit>.Success(Unit.Value);
            });
        StagingWorldRestoreCoordinator coordinator = new(
            [new RecordingRestoreParticipant("gsr.domain", 0)],
            new FakeStagingWorldFactory(),
            RestoreTestSupport.Catalog(RestoreTestSupport.StateSchema),
            new FakeRestoreHostSlot(),
            RestoreTestSupport.Configuration(hooks: [stateHook]));
        WorldRestoreReport report = coordinator.RestoreWithReport(manifest, options);
        if (!report.Succeeded)
        {
            return new RestoreRunResult(report, null, 0, Array.Empty<ContinuationModel>());
        }

        FakeRestoreWorld world = Assert.IsType<FakeRestoreWorld>(report.World);
        List<ContinuationModel> models = new();
        for (int index = 0; index < 3; index++)
        {
            TickResult tickResult = world.AdvanceOneTick();
            Assert.Equal(TickStatus.Completed, tickResult.Status);
            models.Add(world.Model!);
        }

        return new RestoreRunResult(report, world.Model, world.CompletedTick, models.ToArray());
    }

    private sealed record RestoreRunResult(
        WorldRestoreReport Report,
        ContinuationModel? FinalModel,
        long FinalTick,
        ContinuationModel[] Models);
}
