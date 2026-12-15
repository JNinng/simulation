using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

public sealed class ProjectileProcessorTests
{
    [Fact]
    public void ProcessTick_NoSpatialCandidates_MovesProjectileAndReturnsEmptyResult()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));

        Result<BatchUpdateResult> result = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.ProcessedCount);
        Assert.Empty(result.Value.Intents);
        Assert.Empty(result.Value.Events);
        Assert.Empty(result.Value.RetiredProjectileIds);
        Assert.Empty(result.Value.Errors);
        Assert.Equal(new SpatialCoordinate(1, 0, 0), harness.GetOk(id).Position.Coordinate);
    }

    [Fact]
    public void ProcessTick_SingleTargetWithinHitRadius_EmitsExactIntentAndEvents()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 1,
            maxHitSetSize: 1,
            hitRadiusQuantized: 10,
            lethalRadiusQuantized: 2,
            baseDamage: Fixed64.FromInt64(7),
            penetration: Fixed64.FromInt64(2),
            damagePayload: new byte[] { 9, 8 });
        harness.Register(definition);
        ObjectRef owner = ProjectileTestData.Owner(5);
        ObjectRef target = ProjectileTestData.Target(6);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(3, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            owner: owner,
            target: target);
        CausalityId causality = harness.GetOk(id).CausalityOfSpawn(harness);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        BatchUpdateResult result = tick.Value;
        Assert.Equal(1, result.ProcessedCount);
        Assert.Empty(result.Errors);
        ProjectileHitIntent intent = Assert.Single(result.Intents);
        Assert.Equal(id, intent.ProjectileId);
        Assert.Equal(owner, intent.Owner);
        Assert.Equal(definition.Definition, intent.Definition);
        Assert.Equal(target, intent.Target);
        Assert.Equal(ProjectileTestData.Anchor(0), intent.Position);
        Assert.Equal(new SpatialCoordinate(0, 0, 0), intent.Velocity);
        Assert.Equal(Fixed64.FromInt64(7), intent.BaseDamage);
        Assert.Equal(Fixed64.FromInt64(2), intent.Penetration);
        Assert.Equal(new Gsr.Abstractions.Serialization.SchemaId("test.damage"), intent.DamagePayloadSchema);
        Assert.Equal(1, intent.DamagePayloadSchemaVersion);
        Assert.Equal(new byte[] { 9, 8 }, intent.DamagePayload.ToArray());
        Assert.False(intent.WithinLethalRadius);
        Assert.Equal(causality, intent.Causality);
        Assert.Equal(1, intent.Tick);
        Assert.Equal(1, intent.HitOrdinal);

        Assert.Equal(2, result.Events.Count);
        ProjectileHit hit = Assert.IsType<ProjectileHit>(result.Events[0]);
        Assert.Equal(id, hit.ProjectileId);
        Assert.Equal(target, hit.Target);
        Assert.Equal(ProjectileTestData.Anchor(0), hit.Position);
        Assert.Equal(1, hit.HitOrdinal);
        Assert.False(hit.WithinLethalRadius);
        Assert.Equal(1, hit.Tick);
        Assert.Equal(1, hit.EventSequence);
        Assert.Equal(causality, hit.Causality);
        Assert.Equal(new EventTypeId("gsr.projectiles.hit"), hit.TypeId);
        ProjectileRetired retired = Assert.IsType<ProjectileRetired>(result.Events[1]);
        Assert.Equal(id, retired.ProjectileId);
        Assert.Equal("HitLimit", retired.Reason);
        Assert.Equal(2, retired.EventSequence);
        Assert.Equal(1, retired.Tick);
        Assert.Equal(causality, retired.Causality);
        Assert.Equal(new EventTypeId("gsr.projectiles.retired"), retired.TypeId);
        Assert.Equal(new[] { id }, result.RetiredProjectileIds);
        Assert.False(harness.Registry.Get(id).IsSuccess);
        Assert.Equal(2, harness.Registry.DrainCommittedEvents().Events.Count);
    }

    [Fact]
    public void ProcessTick_TargetWithinLethalRadius_SetsIntentFlagTrue()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            hitRadiusQuantized: 10,
            lethalRadiusQuantized: 5);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(7);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(3, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.True(Assert.Single(tick.Value.Intents).WithinLethalRadius);
        Assert.True(Assert.IsType<ProjectileHit>(tick.Value.Events[0]).WithinLethalRadius);
        Assert.Equal(id, tick.Value.Intents[0].ProjectileId);
    }

    [Fact]
    public void ProcessTick_CandidateOutsideDefinitionRadius_IsRejected()
    {
        ProjectileTestHarness harness = new();
        harness.Spatial.IgnoreRadiusFilter = true;
        ProjectileDefinition definition = ProjectileTestData.Definition(hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(8);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(20, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Intents);
        Assert.Empty(tick.Value.Events);
        Assert.Single(harness.Registry.EnumerateActive());
    }

    [Fact]
    public void ProcessTick_MultipleCandidates_HitsInDistanceThenStableIdOrder()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 100,
            lethalRadiusQuantized: 100);
        harness.Register(definition);
        ObjectRef target10 = ProjectileTestData.Target(10);
        ObjectRef target20 = ProjectileTestData.Target(20);
        ObjectRef target30 = ProjectileTestData.Target(30);
        ObjectRef target40 = ProjectileTestData.Target(40);
        harness.Spatial.SetAnchor(target10, new SpatialCoordinate(5, 0, 0));
        harness.Spatial.SetAnchor(target20, new SpatialCoordinate(2, 0, 0));
        harness.Spatial.SetAnchor(target30, new SpatialCoordinate(-2, 0, 0));
        harness.Spatial.SetAnchor(target40, new SpatialCoordinate(20, 0, 0));
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Equal(new[] { target20, target30, target10 }, tick.Value.Intents.Select(i => i.Target).ToArray());
        Assert.Equal(new long[] { 1, 2, 3 }, tick.Value.Intents.Select(i => i.HitOrdinal).ToArray());
        Assert.Equal(4, tick.Value.Events.Count);
        Assert.Equal("HitLimit", Assert.IsType<ProjectileRetired>(tick.Value.Events[3]).Reason);
    }

    [Fact]
    public void ProcessTick_PenetratingProjectile_HitsUpToMaxHitsEvenWithLargerHitSet()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 5,
            hitRadiusQuantized: 100);
        harness.Register(definition);
        for (int index = 1; index <= 4; index++)
        {
            harness.Spatial.SetAnchor(
                ProjectileTestData.Target((ulong)index),
                new SpatialCoordinate(index * 2, 0, 0));
        }

        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Equal(3, tick.Value.Intents.Count);
        Assert.Equal(new[] { id }, tick.Value.RetiredProjectileIds);
        Assert.Equal(4, tick.Value.Events.Count);
        ProjectileSnapshot snapshot = harness.Registry.ExportSnapshot();
        Assert.Equal(3, snapshot.Projectiles[0].HitTargets.Count);
        Assert.Equal(ProjectileLifecycleState.Retired, snapshot.Projectiles[0].Lifecycle);
    }

    [Fact]
    public void ProcessTick_HitSetSmallerThanMaxHits_CapsHitsAtHitSetLimit()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 5,
            maxHitSetSize: 2,
            hitRadiusQuantized: 100);
        harness.Register(definition);
        for (int index = 1; index <= 3; index++)
        {
            harness.Spatial.SetAnchor(
                ProjectileTestData.Target((ulong)index),
                new SpatialCoordinate(index, 0, 0));
        }

        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Equal(2, tick.Value.Intents.Count);
        Assert.Single(tick.Value.RetiredProjectileIds);
        Assert.Equal("HitLimit", Assert.IsType<ProjectileRetired>(tick.Value.Events[^1]).Reason);
    }

    [Fact]
    public void ProcessTick_AlreadyHitTarget_IsNotHitAgainOnNextTick()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(9);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(3, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        Assert.True(harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);

        Result<BatchUpdateResult> second = harness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);

        Assert.True(second.IsSuccess);
        Assert.Empty(second.Value.Intents);
        Assert.Empty(second.Value.Events);
        Assert.Empty(second.Value.RetiredProjectileIds);
        ProjectileState state = harness.GetOk(id);
        Result<ProjectileStatePayload> payload = ProjectileStatePayloadCodec.Decode(
            state.StatePayload,
            state.StateSchemaVersion);
        Assert.True(payload.IsSuccess);
        Assert.Equal(1, payload.Value.HitCount);
        Assert.Equal(new[] { target }, harness.Registry.ExportSnapshot().Projectiles[0].HitTargets.ToArray());
    }

    [Fact]
    public void ProcessTick_OwnerAppearingAsCandidate_IsIgnored()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef owner = ProjectileTestData.Target(60);
        harness.Spatial.SetAnchor(owner, new SpatialCoordinate(1, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            owner: owner);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Intents);
        Assert.Empty(tick.Value.Events);
        Assert.True(harness.Registry.Get(id).IsSuccess);
    }

    [Fact]
    public void ProcessTick_MissingTargetContinue_ClearsTargetAndContinuesFlight()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            targetLostPolicy: ProjectileTargetLostPolicy.Continue);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(11);
        harness.Resolver.MarkMissing(target);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(1, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(2, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Errors);
        Assert.Empty(tick.Value.RetiredProjectileIds);
        ProjectileState state = harness.GetOk(id);
        Assert.Null(state.Target);
        Assert.Equal(new SpatialCoordinate(2, 0, 0), state.Position.Coordinate);
    }

    [Fact]
    public void ProcessTick_MissingTargetDestroy_RetiresWithTargetLostEvent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            targetLostPolicy: ProjectileTargetLostPolicy.Destroy);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(12);
        harness.Resolver.MarkMissing(target);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(1, 2, 3),
            new SpatialCoordinate(2, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Intents);
        Assert.Equal(new[] { id }, tick.Value.RetiredProjectileIds);
        ProjectileRetired retired = Assert.IsType<ProjectileRetired>(Assert.Single(tick.Value.Events));
        Assert.Equal("TargetLost", retired.Reason);
        Assert.Equal(ProjectileTestData.Anchor(1, 2, 3), retired.Position);
        Assert.Equal(1, retired.EventSequence);
        Assert.False(harness.Registry.Get(id).IsSuccess);
    }

    [Fact]
    public void ProcessTick_MissingTargetRetarget_SelectsReplacementAndContinues()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            targetLostPolicy: ProjectileTargetLostPolicy.Retarget,
            retargetSearchRadiusQuantized: 50);
        harness.Register(definition);
        ObjectRef oldTarget = ProjectileTestData.Target(13);
        ObjectRef newTarget = ProjectileTestData.Target(14);
        harness.Resolver.MarkMissing(oldTarget);
        harness.Resolver.SetRetargetResult(
            oldTarget,
            Result<ObjectRef>.Success(newTarget));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            target: oldTarget);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Errors);
        Assert.Empty(tick.Value.RetiredProjectileIds);
        ProjectileRetargetQuery query = Assert.Single(harness.Resolver.RetargetQueries);
        Assert.Equal(id, query.ProjectileId);
        Assert.Equal(definition.Definition, query.Definition);
        Assert.Equal(definition.TargetKind, query.TargetKind);
        Assert.Equal(50, query.SearchRadiusQuantized);
        Assert.Equal(oldTarget, query.PreviousTarget);
        Assert.Equal(1, query.Tick);
        Assert.Equal(newTarget, harness.GetOk(id).Target);
    }

    [Fact]
    public void ProcessTick_RetargetWithoutCandidate_RecordsErrorAndRetires()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            targetLostPolicy: ProjectileTargetLostPolicy.Retarget,
            retargetSearchRadiusQuantized: 50);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(15);
        harness.Resolver.MarkMissing(target);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(id, error.ProjectileId);
        Assert.Equal(ErrorCode.NotFound, error.Error.Code);
        Assert.Equal(new[] { id }, tick.Value.RetiredProjectileIds);
        ProjectileRetired retired = Assert.IsType<ProjectileRetired>(Assert.Single(tick.Value.Events));
        Assert.Equal("RetargetFailed", retired.Reason);
    }

    [Fact]
    public void ProcessTick_RetargetSelectingMissingTarget_RecordsDomainRejectedAndRetires()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            targetLostPolicy: ProjectileTargetLostPolicy.Retarget,
            retargetSearchRadiusQuantized: 50);
        harness.Register(definition);
        ObjectRef oldTarget = ProjectileTestData.Target(16);
        ObjectRef newTarget = ProjectileTestData.Target(17);
        harness.Resolver.MarkMissing(oldTarget);
        harness.Resolver.MarkMissing(newTarget);
        harness.Resolver.SetRetargetResult(oldTarget, Result<ObjectRef>.Success(newTarget));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            target: oldTarget);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.DomainRejected, error.Error.Code);
        Assert.Equal(new[] { id }, tick.Value.RetiredProjectileIds);
        Assert.Equal("RetargetFailed", Assert.IsType<ProjectileRetired>(tick.Value.Events[0]).Reason);
    }

    [Fact]
    public void ProcessTick_LifetimeExpiry_EmitsExpiredEventAndIsIdempotent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(lifetimeUnits: 2);
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        CausalityId causality = harness.GetOk(id).CausalityOfSpawn(harness);
        Assert.True(harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);
        Assert.True(harness.Registry.Get(id).IsSuccess);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);

        Assert.True(tick.IsSuccess);
        Assert.Equal(new[] { id }, tick.Value.RetiredProjectileIds);
        ProjectileExpired expired = Assert.IsType<ProjectileExpired>(Assert.Single(tick.Value.Events));
        Assert.Equal(id, expired.ProjectileId);
        Assert.Equal(new SpatialCoordinate(2, 0, 0), expired.Position.Coordinate);
        Assert.Equal(2, expired.Tick);
        Assert.Equal(1, expired.EventSequence);
        Assert.Equal(causality, expired.Causality);
        Assert.Equal(new EventTypeId("gsr.projectiles.expired"), expired.TypeId);
        Assert.False(harness.Registry.Get(id).IsSuccess);
        Assert.Equal(
            ProjectileLifecycleState.Expired,
            harness.Registry.ExportSnapshot().Projectiles[0].Lifecycle);

        Result<BatchUpdateResult> duplicate = harness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);
        Assert.True(duplicate.IsSuccess);
        Assert.Equal(0, duplicate.Value.ProcessedCount);
        Assert.Empty(duplicate.Value.Events);
        Assert.True(harness.Registry.Retire(id, "manual").IsSuccess);
        Assert.Single(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void ProcessTick_HitAndExpirySameTick_EmitsHitThenExpiredInOrder()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            lifetimeUnits: 1,
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(18);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(0, 0, 0));
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            target: target);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Single(tick.Value.Intents);
        Assert.Equal(2, tick.Value.Events.Count);
        ProjectileHit hit = Assert.IsType<ProjectileHit>(tick.Value.Events[0]);
        ProjectileExpired expired = Assert.IsType<ProjectileExpired>(tick.Value.Events[1]);
        Assert.Equal(1, hit.EventSequence);
        Assert.Equal(2, expired.EventSequence);
        Assert.Single(tick.Value.RetiredProjectileIds);
        Assert.Equal(
            ProjectileLifecycleState.Expired,
            harness.Registry.ExportSnapshot().Projectiles[0].Lifecycle);
    }

    [Fact]
    public void ProcessTick_DuplicateSameTime_ReturnsEmptyAndDoesNotRepeatHit()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(19);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(0, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        Result<BatchUpdateResult> first = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);
        Assert.Single(first.Value.Intents);
        ProjectileState afterFirst = harness.GetOk(id);

        Result<BatchUpdateResult> duplicate = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(duplicate.IsSuccess);
        Assert.Equal(0, duplicate.Value.ProcessedCount);
        Assert.Empty(duplicate.Value.Intents);
        Assert.Empty(duplicate.Value.Events);
        Assert.Equal(afterFirst, harness.GetOk(id));
        Assert.Single(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void ProcessTick_TimeRollback_ReturnsDomainRejectedWithoutStateChange()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        Assert.True(harness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2).IsSuccess);
        ProjectileState before = harness.GetOk(id);

        Result<BatchUpdateResult> earlierTick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);
        Result<BatchUpdateResult> earlierUnits = harness.Processor.ProcessTick(ProjectileTestData.Domain, 3, 1);

        Assert.False(earlierTick.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, earlierTick.Error.Code);
        Assert.False(earlierUnits.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, earlierUnits.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void ProcessTick_Paused_SkipsMovementAndAgingUntilResume()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(2, 0, 0));

        Result<BatchUpdateResult> paused = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1, IsPaused: true));
        Assert.True(paused.IsSuccess);
        Assert.Equal(0, paused.Value.ProcessedCount);
        Assert.Equal(new SpatialCoordinate(0, 0, 0), harness.GetOk(id).Position.Coordinate);
        Assert.Equal(0, harness.GetOk(id).AgeUnits);

        Result<BatchUpdateResult> resumed = harness.Processor.ProcessTick(ProjectileTestData.Domain, 2, 2);

        Assert.True(resumed.IsSuccess);
        ProjectileState state = harness.GetOk(id);
        Assert.Equal(new SpatialCoordinate(2, 0, 0), state.Position.Coordinate);
        Assert.Equal(1, state.AgeUnits);
        Assert.Equal(99, state.RemainingLifetimeUnits);
    }

    [Fact]
    public void ProcessTick_SpeedMultiplier_ScalesElapsedDelta()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1, SpeedMultiplier: 2));

        Assert.True(tick.IsSuccess);
        ProjectileState state = harness.GetOk(id);
        Assert.Equal(new SpatialCoordinate(2, 0, 0), state.Position.Coordinate);
        Assert.Equal(2, state.AgeUnits);
        Assert.Equal(98, state.RemainingLifetimeUnits);
    }

    [Fact]
    public void ProcessTick_InvalidInputs_ReturnInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        Result<BatchUpdateResult> emptyDomain = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, default, 1));
        Result<BatchUpdateResult> negativeTick = harness.Processor.ProcessTick(
            new ProjectileTickInput(-1, ProjectileTestData.Domain, 1));
        Result<BatchUpdateResult> negativeUnits = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, -1));
        Result<BatchUpdateResult> zeroSpeed = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1, SpeedMultiplier: 0));

        Assert.Equal(ErrorCode.InvalidArgument, emptyDomain.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, negativeTick.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, negativeUnits.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, zeroSpeed.Error.Code);
    }

    [Fact]
    public void Advance_InjectedClock_ProcessesLogicalTimeAndPropagatesClockFailure()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        harness.Clock.Set(4, 4);

        Result<BatchUpdateResult> advanced = harness.Processor.Advance(ProjectileTestData.Domain);

        Assert.True(advanced.IsSuccess);
        Assert.Equal(new SpatialCoordinate(4, 0, 0), harness.GetOk(id).Position.Coordinate);
        harness.Clock.Fail = true;
        Result<BatchUpdateResult> failed = harness.Processor.Advance(ProjectileTestData.Domain);
        Assert.False(failed.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, failed.Error.Code);
    }

    [Fact]
    public void ProcessTick_SpatialQueryFailure_RecordsErrorAndKeepsProjectileUnchanged()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.Spatial.FailQueries = true;
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileState before = harness.GetOk(id);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.IoFailure, error.Error.Code);
        Assert.Empty(tick.Value.Events);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void ProcessTick_TargetValidationFailure_RecordsErrorAndKeepsProjectileUnchanged()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(21);
        harness.Resolver.SetValidationFailure(
            target,
            new GsrError(ErrorCode.IoFailure, "resolver failed"));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            target: target);
        ProjectileState before = harness.GetOk(id);

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.IoFailure, error.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void ProcessTick_CandidateValidationFailure_RecordsErrorAndSkipsCandidate()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(22);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(1, 0, 0));
        harness.Resolver.SetValidationFailure(
            target,
            new GsrError(ErrorCode.IoFailure, "candidate resolver failed"));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.IoFailure, error.Error.Code);
        Assert.Empty(tick.Value.Intents);
        Assert.True(harness.Registry.Get(id).IsSuccess);
    }

    [Fact]
    public void ProcessTick_CandidateMissingFromResolver_IsSkippedWithoutError()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(23);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(1, 0, 0));
        harness.Resolver.MarkMissing(target);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Empty(tick.Value.Errors);
        Assert.Empty(tick.Value.Intents);
        Assert.True(harness.Registry.Get(id).IsSuccess);
    }

    [Fact]
    public void ProcessTick_SpatialQuery_ReceivesDefinitionFrameRadiusKindAndBudget()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            hitRadiusQuantized: 12,
            maxHits: 3,
            maxHitSetSize: 3);
        harness.Register(definition);
        harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(4, 5, 6),
            new SpatialCoordinate(0, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        SpatialQuery? query = harness.Spatial.LastQuery;
        Assert.NotNull(query);
        Assert.Equal(ProjectileTestData.Frame3D.Id, query!.Frame);
        Assert.Equal(new SpatialCoordinate(4, 5, 6), query.Center);
        Assert.Equal(12, query.RadiusQuantized);
        Assert.Equal(ProjectileTestData.TargetKind, query.TargetKind);
        Assert.True(query.MaxResults >= definition.MaxHitSetSize);
    }

    [Fact]
    public void ProcessTick_ProjectileInOtherTimeDomain_IsNotProcessed()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        TimeDomainId otherDomain = new("other.domain");
        ProjectileDefinition otherDefinition = definition with
        {
            Definition = ProjectileTestData.DefRef("other"),
            TimeDomain = otherDomain,
        };
        harness.Register(definition);
        harness.Register(otherDefinition);
        StableId defaultId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        StableId otherId = harness.SpawnOk(
            otherDefinition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(2, 0, 0));

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Equal(1, tick.Value.ProcessedCount);
        Assert.Equal(new SpatialCoordinate(1, 0, 0), harness.GetOk(defaultId).Position.Coordinate);
        Assert.Equal(new SpatialCoordinate(0, 0, 0), harness.GetOk(otherId).Position.Coordinate);
    }

    [Fact]
    public void ProcessTick_ProjectionFailure_RecordsErrorAndKeepsProjectileState()
    {
        ProjectileTestHarness harness = new(useProjection: true);
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ProjectileState before = harness.GetOk(id);
        harness.Projection!.UpsertFailure = new GsrError(ErrorCode.IoFailure, "projection failed");

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        ProjectileBatchError error = Assert.Single(tick.Value.Errors);
        Assert.Equal(ErrorCode.IoFailure, error.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }

    [Fact]
    public void ProcessTick_ProjectionSuccess_UpsertsActiveStateAndRemovesRetiredState()
    {
        ProjectileTestHarness harness = new(useProjection: true);
        ProjectileDefinition activeDefinition = ProjectileTestData.Definition(
            definition: ProjectileTestData.DefRef("active"),
            lifetimeUnits: 100);
        ProjectileDefinition hitDefinition = ProjectileTestData.Definition(
            definition: ProjectileTestData.DefRef("hit", hash: "hash-2"),
            maxHits: 1,
            maxHitSetSize: 1,
            hitRadiusQuantized: 10);
        harness.Register(activeDefinition);
        harness.Register(hitDefinition);
        StableId activeId = harness.SpawnOk(
            activeDefinition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ObjectRef target = ProjectileTestData.Target(24);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(1000, 0, 0));
        StableId hitId = harness.SpawnOk(
            hitDefinition.Definition,
            ProjectileTestData.Anchor(1000),
            new SpatialCoordinate(0, 0, 0),
            target: target);
        int upsertsBefore = harness.Projection!.Upserts.Count;
        int removesBefore = harness.Projection.Removes.Count;

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Equal(upsertsBefore + 1, harness.Projection.Upserts.Count);
        Assert.Equal(activeId, harness.Projection.Upserts[^1].ProjectileId);
        Assert.Equal(removesBefore + 1, harness.Projection.Removes.Count);
        Assert.Equal(hitId, harness.Projection.Removes[^1]);
    }

    [Fact]
    public void ProcessTick_EmptyRegistry_StillTracksWatermarkForRollback()
    {
        ProjectileTestHarness harness = new();

        Result<BatchUpdateResult> first = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);
        Result<BatchUpdateResult> rollback = harness.Processor.ProcessTick(ProjectileTestData.Domain, 0, 0);

        Assert.True(first.IsSuccess);
        Assert.Equal(0, first.Value.ProcessedCount);
        Assert.False(rollback.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, rollback.Error.Code);
    }

    [Fact]
    public void Advance_ClockPausedAndSpeedMultiplier_AppliesLogicalInput()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        harness.Clock.Set(1, 1);
        harness.Clock.IsPaused = true;

        Result<BatchUpdateResult> paused = harness.Processor.Advance(ProjectileTestData.Domain);

        Assert.True(paused.IsSuccess);
        Assert.Equal(0, paused.Value.ProcessedCount);
        Assert.Equal(new SpatialCoordinate(0, 0, 0), harness.GetOk(id).Position.Coordinate);

        harness.Clock.IsPaused = false;
        harness.Clock.SpeedMultiplier = 2;
        harness.Clock.Set(2, 2);
        Result<BatchUpdateResult> resumed = harness.Processor.Advance(ProjectileTestData.Domain);

        Assert.True(resumed.IsSuccess);
        ProjectileState state = harness.GetOk(id);
        Assert.Equal(new SpatialCoordinate(2, 0, 0), state.Position.Coordinate);
        Assert.Equal(2, state.AgeUnits);
        Assert.Equal(98, state.RemainingLifetimeUnits);
    }

    [Fact]
    public void Advance_ClockInvalidSpeedMultiplier_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        harness.Clock.Set(1, 1);
        harness.Clock.SpeedMultiplier = 0;

        Result<BatchUpdateResult> result = harness.Processor.Advance(ProjectileTestData.Domain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ProcessTick_ElapsedDeltaOverflow_ReturnsBudgetExceededAndKeepsState()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        Assert.True(harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1).IsSuccess);
        ProjectileState before = harness.GetOk(id);

        Result<BatchUpdateResult> result = harness.Processor.ProcessTick(new ProjectileTickInput(
            2,
            ProjectileTestData.Domain,
            long.MaxValue,
            IsPaused: false,
            SpeedMultiplier: 2));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(before, harness.GetOk(id));
    }
}
