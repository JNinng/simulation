using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

public sealed class ProjectileSnapshotAndRngTests
{
    [Fact]
    public void ProjectileRandomService_OpenSameKey_ReturnsSameInstanceAndDeterministicState()
    {
        ProjectileRandomService service = new(ProjectileTestData.World, ProjectileTestData.DefaultSeed);
        RngStreamKey key = new(ProjectileTestData.World, ProjectileTestData.Stable(1), "stream", 1);
        RngStateDto expected = service.DeriveInitialState(key).Value;

        Result<IRandomStream> first = service.Open(key);
        Result<IRandomStream> second = service.Open(key);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Same(first.Value, second.Value);
        Assert.Equal(expected, first.Value.Capture());
        Assert.Equal(0UL, first.Value.DrawCount);
    }

    [Fact]
    public void ProjectileRandomService_DifferentKeys_ProduceDistinctIsolatedStreams()
    {
        ProjectileRandomService service = new(ProjectileTestData.World, ProjectileTestData.DefaultSeed);
        RngStreamKey keyA = new(ProjectileTestData.World, ProjectileTestData.Stable(1), "stream", 1);
        RngStreamKey keyB = new(ProjectileTestData.World, ProjectileTestData.Stable(2), "stream", 1);
        RngStateDto initialStateB = service.DeriveInitialState(keyB).Value;
        IRandomStream streamA = service.Open(keyA).Value;
        IRandomStream streamB = service.Open(keyB).Value;

        ulong firstA = streamA.NextUInt64();

        Assert.Equal(1UL, streamA.DrawCount);
        Assert.Equal(0UL, streamB.DrawCount);
        Assert.Equal(initialStateB, streamB.Capture());
        Assert.NotEqual(streamA.Capture(), streamB.Capture());
        Assert.NotEqual(firstA, streamB.NextUInt64());
    }

    [Fact]
    public void ProjectileRandomService_RestoreCapturedState_ContinuesExactDrawSequence()
    {
        RngStreamKey key = new(ProjectileTestData.World, ProjectileTestData.Stable(1), "stream", 1);
        ProjectileRandomService source = new(ProjectileTestData.World, ProjectileTestData.DefaultSeed);
        IRandomStream sourceStream = source.Open(key).Value;
        _ = sourceStream.NextUInt64();
        _ = sourceStream.NextUInt64();
        RngStateDto captured = sourceStream.Capture();
        ulong[] expected = { sourceStream.NextUInt64(), sourceStream.NextUInt64(), (ulong)sourceStream.NextInt32(1000) };
        RngStateDto expectedFinalState = sourceStream.Capture();

        ProjectileRandomService restored = new(ProjectileTestData.World, ProjectileTestData.DefaultSeed);
        Result<IRandomStream> restoreResult = restored.Restore(key, captured);
        Assert.True(restoreResult.IsSuccess);
        ulong actual0 = restoreResult.Value.NextUInt64();
        ulong actual1 = restoreResult.Value.NextUInt64();
        int actual2 = restoreResult.Value.NextInt32(1000);

        Assert.Equal(expected[0], actual0);
        Assert.Equal(expected[1], actual1);
        Assert.Equal((ulong)expected[2], (ulong)actual2);
        Assert.Equal(expectedFinalState, restoreResult.Value.Capture());
    }

    [Fact]
    public void ProjectileRandomService_NextUnitFixed64_ProducesValuesInUnitInterval()
    {
        ProjectileRandomService service = new(ProjectileTestData.World, ProjectileTestData.DefaultSeed);
        IRandomStream stream = service.Open(new RngStreamKey(
            ProjectileTestData.World,
            ProjectileTestData.Stable(1),
            "stream",
            1)).Value;

        for (int index = 0; index < 64; index++)
        {
            ulong raw = (ulong)stream.NextUnitFixed64().Raw;
            Assert.True(raw < (1UL << 32));
        }

        Assert.Equal(64UL, stream.DrawCount);
    }

    [Fact]
    public void ProjectileRandomService_RestoreInvalidKeyOrState_ReturnsTypedFailure()
    {
        ProjectileRandomService service = new(ProjectileTestData.World, ProjectileTestData.DefaultSeed);
        RngStreamKey validKey = new(ProjectileTestData.World, ProjectileTestData.Stable(1), "stream", 1);
        RngStreamKey wrongWorldKey = new(ProjectileTestData.OtherWorld, ProjectileTestData.Stable(1), "stream", 1);
        RngStateDto zeroState = new("xoshiro256**", 1, "sha256-splitmix64", 1, 0, 0, 0, 0, 0);
        RngStateDto badAlgorithm = new("other", 1, "sha256-splitmix64", 1, 1, 2, 3, 4, 0);

        Result<IRandomStream> wrongWorld = service.Open(wrongWorldKey);
        Result<IRandomStream> zero = service.Restore(validKey, zeroState);
        Result<IRandomStream> algorithm = service.Restore(validKey, badAlgorithm);
        Result<IRandomStream> nullState = service.Restore(validKey, null!);

        Assert.False(wrongWorld.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, wrongWorld.Error.Code);
        Assert.False(zero.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, zero.Error.Code);
        Assert.False(algorithm.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, algorithm.Error.Code);
        Assert.False(nullState.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullState.Error.Code);
    }

    [Fact]
    public void ProcessTick_HomingScatter_UsesIndependentPerProjectileStreams()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            homing: new HomingMotionParameters(
                MaxTurnPerUnitQuantized: 5,
                ScatterAmplitudeQuantized: 4),
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(200);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(0, 100, 0));
        StableId first = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(10, 0, 0),
            target: target);
        StableId second = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(10, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileState firstState = harness.GetOk(first);
        ProjectileState secondState = harness.GetOk(second);
        Assert.Equal(3UL, firstState.RngState.DrawCount);
        Assert.Equal(3UL, secondState.RngState.DrawCount);
        Assert.NotEqual(firstState.RngState, secondState.RngState);
        Assert.NotEqual(firstState.Position, secondState.Position);
    }

    [Fact]
    public void ProcessTick_HomingScatter_ContinuationAfterSnapshotRestoreMatchesUninterrupted()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: ProjectileMotionModelKinds.Homing,
            lifetimeUnits: 100,
            homing: new HomingMotionParameters(
                MaxTurnPerUnitQuantized: 5,
                ScatterAmplitudeQuantized: 4),
            targetLostPolicy: ProjectileTargetLostPolicy.Continue);
        ProjectileTestHarness original = new();
        original.Register(definition);
        ObjectRef target = ProjectileTestData.Target(201);
        SpatialAnchor targetAnchor = new(
            ProjectileTestData.Frame3D.Id,
            new SpatialCoordinate(0, 100, 0));
        original.Spatial.SetAnchor(target, targetAnchor);
        StableId projectileId = original.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(10, 0, 0),
            target: target);
        for (long tick = 1; tick <= 3; tick++)
        {
            Assert.True(original.Processor.ProcessTick(ProjectileTestData.Domain, tick, tick).IsSuccess);
        }

        ProjectileSnapshot snapshot = original.Processor.CaptureSnapshot();
        ProjectileTestHarness restored = new();
        restored.Register(definition);
        restored.Spatial.SetAnchor(target, targetAnchor);
        Assert.True(restored.Processor.RestoreSnapshot(snapshot).IsSuccess);

        for (long tick = 4; tick <= 7; tick++)
        {
            Result<BatchUpdateResult> originalResult =
                original.Processor.ProcessTick(ProjectileTestData.Domain, tick, tick);
            Result<BatchUpdateResult> restoredResult =
                restored.Processor.ProcessTick(ProjectileTestData.Domain, tick, tick);
            Assert.True(originalResult.IsSuccess);
            Assert.True(restoredResult.IsSuccess);
            Assert.Equal(originalResult.Value.Intents, restoredResult.Value.Intents);
            Assert.Equal(originalResult.Value.Events, restoredResult.Value.Events);
            Assert.Equal(
                originalResult.Value.RetiredProjectileIds,
                restoredResult.Value.RetiredProjectileIds);
        }

        ProjectileState originalState = original.GetOk(projectileId);
        ProjectileState restoredState = restored.GetOk(projectileId);
        Assert.Equal(originalState, restoredState);
        Assert.Equal(originalState.Position, restoredState.Position);
        Assert.Equal(originalState.Velocity, restoredState.Velocity);
        Assert.Equal(originalState.RngState, restoredState.RngState);
        Assert.True(restoredState.RngState.DrawCount > 0);
    }

    [Fact]
    public void ProcessTick_PenetratingHitSet_ContinuationAfterSnapshotRestoreMatchesUninterrupted()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        ProjectileTestHarness original = new();
        original.Register(definition);
        ObjectRef target1 = ProjectileTestData.Target(202);
        ObjectRef target2 = ProjectileTestData.Target(203);
        SpatialAnchor target1Anchor = new(
            ProjectileTestData.Frame3D.Id,
            new SpatialCoordinate(3, 0, 0));
        SpatialAnchor target2Anchor = new(
            ProjectileTestData.Frame3D.Id,
            new SpatialCoordinate(3, 1, 0));
        original.Spatial.SetAnchor(target1, target1Anchor);
        StableId projectileId = original.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        Result<BatchUpdateResult> firstTick = original.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);
        Assert.True(firstTick.IsSuccess);
        Assert.Single(firstTick.Value.Intents);

        ProjectileSnapshot snapshot = original.Processor.CaptureSnapshot();
        ProjectileTestHarness restored = new();
        restored.Register(definition);
        restored.Spatial.SetAnchor(target1, target1Anchor);
        Assert.True(restored.Processor.RestoreSnapshot(snapshot).IsSuccess);
        original.Spatial.SetAnchor(target2, target2Anchor);
        restored.Spatial.SetAnchor(target2, target2Anchor);

        Result<BatchUpdateResult> originalSecond = original.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);
        Result<BatchUpdateResult> restoredSecond = restored.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);

        Assert.True(originalSecond.IsSuccess);
        Assert.True(restoredSecond.IsSuccess);
        Assert.Equal(new[] { target2 }, restoredSecond.Value.Intents.Select(i => i.Target).ToArray());
        Assert.Equal(originalSecond.Value.Intents, restoredSecond.Value.Intents);
        Assert.Equal(originalSecond.Value.Events, restoredSecond.Value.Events);
        ProjectileState originalState = original.GetOk(projectileId);
        ProjectileState restoredState = restored.GetOk(projectileId);
        Assert.Equal(originalState, restoredState);
        ProjectileStatePayload payload = ProjectileStatePayloadCodec.Decode(
            restoredState.StatePayload,
            restoredState.StateSchemaVersion).Value;
        Assert.Equal(2, payload.HitCount);
        Assert.Equal(
            new[] { target1, target2 },
            restored.Registry.ExportSnapshot().Projectiles[0].HitTargets
                .OrderBy(target => target.Id)
                .ToArray());
    }

    [Fact]
    public void ProcessTick_LifetimeExpiry_ContinuationAfterSnapshotRestoreMatchesUninterrupted()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition(lifetimeUnits: 2);
        ProjectileTestHarness original = new();
        original.Register(definition);
        StableId projectileId = original.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        Assert.True(original.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);
        ProjectileSnapshot snapshot = original.Processor.CaptureSnapshot();
        ProjectileTestHarness restored = new();
        restored.Register(definition);
        Assert.True(restored.Processor.RestoreSnapshot(snapshot).IsSuccess);

        Result<BatchUpdateResult> originalTick = original.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);
        Result<BatchUpdateResult> restoredTick = restored.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);

        Assert.True(originalTick.IsSuccess);
        Assert.True(restoredTick.IsSuccess);
        Assert.Equal(originalTick.Value.Intents, restoredTick.Value.Intents);
        Assert.Equal(originalTick.Value.Events, restoredTick.Value.Events);
        Assert.Equal(originalTick.Value.RetiredProjectileIds, restoredTick.Value.RetiredProjectileIds);
        Assert.Equal(new[] { projectileId }, restoredTick.Value.RetiredProjectileIds);
        Assert.False(original.Registry.Get(projectileId).IsSuccess);
        Assert.False(restored.Registry.Get(projectileId).IsSuccess);
    }

    [Fact]
    public void Snapshot_Export_CapturesAllLogicalStateAndPendingEvents()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId first = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        StableId second = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(1),
            new SpatialCoordinate(2, 0, 0));
        Assert.True(harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);
        harness.Clock.Set(1, 1);
        Assert.True(harness.Registry.Retire(first, "manual").IsSuccess);

        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();

        Assert.Equal(ProjectileSchemas.SnapshotSchema, snapshot.Schema);
        Assert.Equal(ProjectileSchemas.SnapshotSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(ProjectileTestData.World, snapshot.World);
        Assert.Equal(ProjectileTestData.DefaultSeed, snapshot.WorldSeed);
        Assert.Equal(StableIdDerivation.AlgorithmId, snapshot.StableIdAlgorithmId);
        Assert.Equal(StableIdDerivation.AlgorithmVersion, snapshot.StableIdAlgorithmVersion);
        Assert.Single(snapshot.Definitions);
        Assert.Equal(definition, snapshot.Definitions[0]);
        Assert.Equal(2, snapshot.Projectiles.Count);
        Assert.Equal(2, snapshot.IdempotencyRecords.Count);
        ProjectileDomainWatermark watermark = Assert.Single(snapshot.Watermarks);
        Assert.Equal(ProjectileTestData.Domain, watermark.Domain);
        Assert.Equal(1, watermark.LastTick);
        Assert.Equal(1, watermark.LastUnits);
        ProjectileRetired pending = Assert.IsType<ProjectileRetired>(Assert.Single(snapshot.PendingEvents));
        Assert.Equal(first, pending.ProjectileId);
        Assert.Equal("manual", pending.Reason);
        Assert.Equal(2, snapshot.NextEventSequence);
        ProjectileSnapshotRecord retiredRecord = snapshot.Projectiles.Single(r => r.State.ProjectileId == first);
        ProjectileSnapshotRecord activeRecord = snapshot.Projectiles.Single(r => r.State.ProjectileId == second);
        Assert.Equal(ProjectileLifecycleState.Retired, retiredRecord.Lifecycle);
        Assert.Equal("manual", retiredRecord.RetirementReason);
        Assert.Equal(1, retiredRecord.RetiredTick);
        Assert.Equal(ProjectileLifecycleState.Active, activeRecord.Lifecycle);
        Assert.Null(activeRecord.RetirementReason);
        Assert.Equal(new SpatialCoordinate(3, 0, 0), activeRecord.State.Position.Coordinate);
    }

    [Fact]
    public void Snapshot_RestoreRoundTrip_PreservesStateEventsAndReplayIdempotency()
    {
        ProjectileTestHarness original = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        original.Register(definition);
        CommandId commandId = new(ProjectileTestData.Stable(0xC001));
        CausalityId causality = new(ProjectileTestData.Stable(0xC002));
        Result<StableId> spawned = original.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(1, 2, 3),
            new SpatialCoordinate(4, 5, 6),
            causality: causality,
            commandId: commandId);
        Assert.True(spawned.IsSuccess);
        Assert.True(original.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);
        ProjectileSnapshot snapshot = original.Registry.ExportSnapshot();

        ProjectileTestHarness restored = new();
        restored.Register(definition);
        Result<Unit> restoreResult = restored.Registry.RestoreSnapshot(snapshot);

        Assert.True(restoreResult.IsSuccess);
        Assert.Equal(original.GetOk(spawned.Value), restored.GetOk(spawned.Value));
        ProjectileSnapshot restoredSnapshot = restored.Registry.ExportSnapshot();
        Assert.Equal(snapshot.World, restoredSnapshot.World);
        Assert.Equal(snapshot.WorldSeed, restoredSnapshot.WorldSeed);
        Assert.Equal(snapshot.NextEventSequence, restoredSnapshot.NextEventSequence);
        Assert.Equal(snapshot.Definitions, restoredSnapshot.Definitions);
        Assert.Equal(snapshot.IdempotencyRecords, restoredSnapshot.IdempotencyRecords);
        Assert.Equal(snapshot.Watermarks, restoredSnapshot.Watermarks);
        Assert.Equal(snapshot.PendingEvents, restoredSnapshot.PendingEvents);
        Assert.Equal(snapshot, restoredSnapshot);
        ProjectileSnapshotRecord beforeRecord = Assert.Single(snapshot.Projectiles);
        ProjectileSnapshotRecord afterRecord = Assert.Single(restoredSnapshot.Projectiles);
        Assert.Equal(beforeRecord.State, afterRecord.State);
        Assert.Equal(beforeRecord.Lifecycle, afterRecord.Lifecycle);
        Assert.Equal(beforeRecord.Version, afterRecord.Version);
        Assert.Equal(beforeRecord.LaunchUnits, afterRecord.LaunchUnits);
        Assert.Equal(beforeRecord.Causality, afterRecord.Causality);
        Assert.Equal(beforeRecord.HitTargets, afterRecord.HitTargets);

        ProjectileSpawnCommand replay = new(
            commandId,
            ProjectileSchemas.SpawnCommandSchema,
            ProjectileSchemas.SpawnCommandSchemaVersion,
            definition.Definition,
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(1, 2, 3),
            new SpatialCoordinate(4, 5, 6),
            causality);
        Result<StableId> replayed = restored.Registry.Spawn(replay);
        Assert.True(replayed.IsSuccess);
        Assert.Equal(spawned.Value, replayed.Value);
        Assert.Single(restored.Registry.EnumerateActive());
    }

    [Fact]
    public void Snapshot_RestoreCorruptedStatePayload_RejectedAndCurrentStateUnchanged()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();
        ProjectileSnapshotRecord record = snapshot.Projectiles[0];
        ProjectileSnapshotRecord corruptRecord = record with
        {
            State = record.State with { StatePayload = new byte[] { 1, 2, 3 } },
        };
        ProjectileSnapshot corrupt = snapshot with
        {
            Projectiles = new[] { corruptRecord },
        };
        ProjectileState before = harness.GetOk(id);

        Result<Unit> result = harness.Registry.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
        Assert.Single(harness.Registry.EnumerateActive());
    }

    [Fact]
    public void Snapshot_RestoreUnknownSchema_ReturnsSchemaMismatchAndPreservesState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileState before = harness.GetOk(id);
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();

        Result<Unit> result = harness.Registry.RestoreSnapshot(snapshot with
        {
            Schema = new SchemaId("unknown.snapshot"),
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void Snapshot_RestoreUnknownSchemaVersion_ReturnsSchemaMismatchAndPreservesState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileState before = harness.GetOk(id);
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();

        Result<Unit> result = harness.Registry.RestoreSnapshot(snapshot with
        {
            SchemaVersion = 2,
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void Snapshot_RestoreUnknownDerivationAlgorithm_ReturnsSchemaMismatch()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();

        Result<Unit> result = harness.Registry.RestoreSnapshot(snapshot with
        {
            IdDerivationId = "unsupported-derivation",
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreDuplicateProjectileRecord_ReturnsCorruptData()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();
        ProjectileTestHarness target = new();
        target.Register(definition);

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot with
        {
            Projectiles = new[] { snapshot.Projectiles[0], snapshot.Projectiles[0] },
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Empty(target.Registry.EnumerateActive());
    }

    [Fact]
    public void Snapshot_RestoreDuplicateIdempotencyRecord_ReturnsCorruptData()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();
        ProjectileTestHarness target = new();
        target.Register(definition);

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot with
        {
            IdempotencyRecords = new[]
            {
                snapshot.IdempotencyRecords[0],
                snapshot.IdempotencyRecords[0],
            },
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreDanglingIdempotencyRecord_ReturnsCorruptData()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();
        ProjectileSpawnIdempotencyRecord dangling = snapshot.IdempotencyRecords[0] with
        {
            ProjectileId = ProjectileTestData.Stable(0xDEAD),
        };
        ProjectileTestHarness target = new();
        target.Register(definition);

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot with
        {
            IdempotencyRecords = new[] { dangling },
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreWrongWorld_ReturnsWrongWorld()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness source = new();
        source.Register(definition);
        source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = source.Registry.ExportSnapshot();
        ProjectileTestHarness target = new(world: ProjectileTestData.OtherWorld);
        target.Register(definition);

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreWrongWorldSeed_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness source = new();
        source.Register(definition);
        source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = source.Registry.ExportSnapshot();
        ProjectileTestHarness target = new(seed: ProjectileTestData.DefaultSeed + 1);
        target.Register(definition);

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreMissingRegisteredDefinition_ReturnsNotFound()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness source = new();
        source.Register(definition);
        source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = source.Registry.ExportSnapshot();
        ProjectileTestHarness target = new();

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreMismatchedRegisteredDefinition_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness source = new();
        source.Register(definition);
        source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshot snapshot = source.Registry.ExportSnapshot();
        ProjectileTestHarness target = new();
        target.Register(definition with { LifetimeUnits = 999 });

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Snapshot_RestoreInvalidPendingEventSequence_ReturnsCorruptData()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        Assert.True(harness.Registry.Retire(id, "manual").IsSuccess);
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();
        ProjectileTestHarness target = new();
        target.Register(definition);

        Result<Unit> result = target.Registry.RestoreSnapshot(snapshot with
        {
            NextEventSequence = 1,
        });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Snapshot_Restore_RebuildProjectionFromActiveStatesOnly()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness source = new();
        source.Register(definition);
        StableId retiredId = source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        StableId activeId = source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(1),
            new SpatialCoordinate(2, 0, 0));
        Assert.True(source.Registry.Retire(retiredId, "manual").IsSuccess);
        ProjectileSnapshot snapshot = source.Registry.ExportSnapshot();

        ProjectileTestHarness target = new(useProjection: true);
        target.Register(definition);
        Assert.True(target.Registry.RestoreSnapshot(snapshot).IsSuccess);
        Assert.Empty(target.Projection!.Upserts);
        Assert.Empty(target.Projection.Removes);

        Result<Unit> rebuild = target.Registry.RebuildProjection();

        Assert.True(rebuild.IsSuccess);
        Assert.Equal(1, target.Projection.RebuildCount);
        Assert.NotNull(target.Projection.LastRebuild);
        ProjectileState rebuilt = Assert.Single(target.Projection.LastRebuild!);
        Assert.Equal(activeId, rebuilt.ProjectileId);
        Assert.Equal(target.GetOk(activeId), rebuilt);
    }

    [Fact]
    public void SnapshotParticipant_CaptureAndRestore_DelegatesToRegistry()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness source = new();
        source.Register(definition);
        source.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileSnapshotParticipant participant = new(source.Registry);

        ProjectileSnapshot snapshot = participant.Capture();

        ProjectileTestHarness target = new();
        target.Register(definition);
        ProjectileSnapshotParticipant targetParticipant = new(target.Registry);
        Assert.True(targetParticipant.Restore(snapshot).IsSuccess);
        Assert.Equal("gsr.projectiles", participant.ParticipantId);
        Assert.Equal(600, participant.CaptureOrder);
        Assert.Single(target.Registry.EnumerateActive());
    }

    [Fact]
    public void Snapshot_RestoreNull_ReturnsInvalidArgumentAndPreservesState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileState before = harness.GetOk(id);

        Result<Unit> result = harness.Registry.RestoreSnapshot(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void Snapshot_PublicTypes_DoNotExposeRuntimeHandlesDelegatesOrTasks()
    {
        Type[] types =
        {
            typeof(ProjectileSnapshot),
            typeof(ProjectileSnapshotRecord),
            typeof(ProjectileState),
            typeof(ProjectileDefinition),
            typeof(ProjectileSpawnIdempotencyRecord),
            typeof(ProjectileDomainWatermark),
            typeof(ProjectileHitIntent),
            typeof(ProjectileHit),
            typeof(ProjectileExpired),
            typeof(ProjectileRetired),
        };

        foreach (Type type in types)
        {
            foreach (System.Reflection.PropertyInfo property in type.GetProperties())
            {
                string typeName = property.PropertyType.FullName ?? property.PropertyType.Name;
                Assert.DoesNotContain("RuntimeHandle", typeName, StringComparison.Ordinal);
                Assert.DoesNotContain("Delegate", typeName, StringComparison.Ordinal);
                Assert.DoesNotContain("Task", typeName, StringComparison.Ordinal);
                Assert.DoesNotContain("Thread", typeName, StringComparison.Ordinal);
            }
        }
    }
}
