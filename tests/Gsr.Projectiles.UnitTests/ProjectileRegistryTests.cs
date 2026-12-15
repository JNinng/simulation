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

public sealed class ProjectileRegistryTests
{
    [Fact]
    public void Spawn_ValidCommand_PersistsAllLogicalFieldsAndActiveEnumeration()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.Clock.Set(5, 10);
        ObjectRef owner = ProjectileTestData.Owner(2);
        ObjectRef target = ProjectileTestData.Target(3);
        SpatialAnchor position = ProjectileTestData.Anchor(1, 2, 3);
        SpatialCoordinate velocity = new(4, 5, 6);

        Result<StableId> spawned = harness.Spawn(
            definition.Definition,
            position,
            velocity,
            owner,
            target);

        Assert.True(spawned.IsSuccess);
        ProjectileState state = harness.GetOk(spawned.Value);
        Assert.Equal(spawned.Value, state.ProjectileId);
        Assert.Equal(definition.Definition, state.Definition);
        Assert.Equal(owner, state.Owner);
        Assert.Equal(target, state.Target);
        Assert.Equal(position, state.Position);
        Assert.Equal(velocity, state.Velocity);
        Assert.Equal(ProjectileTestData.Domain, state.TimeDomain);
        Assert.Equal(5, state.LaunchTick);
        Assert.Equal(0, state.AgeUnits);
        Assert.Equal(100, state.RemainingLifetimeUnits);
        Assert.Equal(1, state.StateSchemaVersion);
        Assert.Equal("xoshiro256**", state.RngState.AlgorithmId);
        Assert.Equal(1, state.RngState.AlgorithmVersion);
        Assert.Equal("sha256-splitmix64", state.RngState.SeedDerivationId);
        Assert.Equal(1, state.RngState.SeedDerivationVersion);
        Assert.Equal(0UL, state.RngState.DrawCount);
        Assert.NotEqual(0UL, state.RngState.S0 | state.RngState.S1 | state.RngState.S2 | state.RngState.S3);

        Result<ProjectileStatePayload> payload = ProjectileStatePayloadCodec.Decode(
            state.StatePayload,
            state.StateSchemaVersion);
        Assert.True(payload.IsSuccess);
        Assert.Equal(new ProjectileStatePayload(
            spawned.Value,
            ProjectileLifecycleState.Active,
            1,
            0,
            5,
            0,
            100), payload.Value);
        Assert.Equal(new[] { state }, harness.Registry.EnumerateActive());
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void Spawn_ReplaySameCommand_ReturnsSameIdWithoutDuplicateOrEvent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        ProjectileSpawnCommand command = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));

        Result<StableId> first = harness.Registry.Spawn(command);
        Result<StableId> second = harness.Registry.Spawn(command);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.Single(harness.Registry.EnumerateActive());
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
        Assert.Equal(harness.GetOk(first.Value), harness.GetOk(second.Value));
    }

    [Fact]
    public void Spawn_SameCausalityDifferentRequest_ReturnsDuplicateIdentity()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        CausalityId causality = new(ProjectileTestData.Stable(0x500));
        ProjectileSpawnCommand first = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            causality: causality);
        ProjectileSpawnCommand second = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(2, 0, 0),
            causality: causality);
        Assert.True(harness.Registry.Spawn(first).IsSuccess);

        Result<StableId> replay = harness.Registry.Spawn(second);

        Assert.False(replay.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, replay.Error.Code);
        Assert.Single(harness.Registry.EnumerateActive());
    }

    [Fact]
    public void Spawn_SameCommandIdDifferentRequest_ReturnsDuplicateIdentity()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        CommandId commandId = new(ProjectileTestData.Stable(0x600));
        ProjectileSpawnCommand first = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            commandId: commandId);
        ProjectileSpawnCommand second = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(3, 0, 0),
            commandId: commandId);
        Assert.True(harness.Registry.Spawn(first).IsSuccess);

        Result<StableId> replay = harness.Registry.Spawn(second);

        Assert.False(replay.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, replay.Error.Code);
    }

    [Fact]
    public void Spawn_SameCausalityDifferentCommandIdSamePayload_ReturnsDuplicateIdentity()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        CausalityId causality = new(ProjectileTestData.Stable(0x700));
        ProjectileSpawnCommand first = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            causality: causality);
        ProjectileSpawnCommand second = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            target: null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            causality: causality);
        Assert.True(harness.Registry.Spawn(first).IsSuccess);

        Result<StableId> replay = harness.Registry.Spawn(second);

        Assert.False(replay.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, replay.Error.Code);
    }

    [Fact]
    public void Spawn_SameRequestAcrossRegistries_DerivesSameDeterministicProjectileId()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();
        ProjectileTestHarness first = new();
        ProjectileTestHarness second = new();
        first.Register(definition);
        second.Register(definition);
        CommandId commandId = new(ProjectileTestData.Stable(0x800));
        CausalityId causality = new(ProjectileTestData.Stable(0x900));
        ProjectileSpawnCommand commandA = new(
            commandId,
            ProjectileSchemas.SpawnCommandSchema,
            ProjectileSchemas.SpawnCommandSchemaVersion,
            definition.Definition,
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(4, 5, 6),
            new SpatialCoordinate(7, 8, 9),
            causality);
        ProjectileSpawnCommand commandB = commandA;
        ProjectileSpawnCommand differentCausality = commandA with
        {
            Id = new CommandId(ProjectileTestData.Stable(0x801)),
            Causality = new CausalityId(ProjectileTestData.Stable(0xA00)),
        };

        Result<StableId> idA = first.Registry.Spawn(commandA);
        Result<StableId> idB = second.Registry.Spawn(commandB);
        Result<StableId> idDifferent = second.Registry.Spawn(differentCausality);

        Assert.True(idA.IsSuccess);
        Assert.True(idB.IsSuccess);
        Assert.True(idDifferent.IsSuccess);
        Assert.Equal(idA.Value, idB.Value);
        Assert.NotEqual(idA.Value, idDifferent.Value);
    }

    [Fact]
    public void Spawn_UnknownDefinition_ReturnsNotFound()
    {
        ProjectileTestHarness harness = new();
        Result<StableId> result = harness.Spawn(
            ProjectileTestData.DefRef(),
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Spawn_WrongCommandSchema_ReturnsSchemaMismatch()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            schema: new SchemaId("wrong.schema"));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Spawn_WrongCommandSchemaVersion_ReturnsSchemaMismatch()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            schemaVersion: 2);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Spawn_EmptyCommandId_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            commandId: new CommandId(default));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Spawn_EmptyCausality_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            causality: new CausalityId(default));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Spawn_CrossWorldOwner_ReturnsWrongWorld()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            owner: ProjectileTestData.Object(1, "test.owner", ProjectileTestData.OtherWorld));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Spawn_CrossWorldTarget_ReturnsWrongWorld()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            target: ProjectileTestData.Object(2, "test.target", ProjectileTestData.OtherWorld));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Spawn_InvalidOwnerReference_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        ObjectRef invalidOwner = default;
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            owner: invalidOwner);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Spawn_NullPosition_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        ProjectileSpawnCommand command = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            null,
            position: null!,
            new SpatialCoordinate(0, 0, 0));

        Result<StableId> result = harness.Registry.Spawn(command);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Spawn_PositionFrameMismatch_ReturnsValidationFailed()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0, frame: ProjectileTestData.Frame2D),
            new SpatialCoordinate(0, 0, 0));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Spawn_2DPositionNonZeroZ_ReturnsValidationFailed()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(frame: ProjectileTestData.Frame2D);
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 1, ProjectileTestData.Frame2D),
            new SpatialCoordinate(0, 0, 0));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Spawn_2DVelocityNonZeroZ_ReturnsValidationFailed()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(frame: ProjectileTestData.Frame2D);
        harness.Register(definition);
        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0, 0, 0, ProjectileTestData.Frame2D),
            new SpatialCoordinate(0, 0, 1));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Spawn_ClockFailure_ReturnsClockErrorAndCreatesNothing()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.Clock.Fail = true;
        harness.Clock.Failure = new GsrError(ErrorCode.IoFailure, "clock failed");

        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Empty(harness.Registry.EnumerateActive());
    }

    [Fact]
    public void Spawn_ProjectionFailure_ReturnsErrorAndDoesNotPersistLogicalState()
    {
        ProjectileTestHarness harness = new(useProjection: true);
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.Projection!.UpsertFailure = new GsrError(ErrorCode.IoFailure, "projection failed");

        Result<StableId> result = harness.Spawn(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Empty(harness.Registry.EnumerateActive());
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void Get_EmptyId_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        Result<ProjectileState> result = harness.Registry.Get(default);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Get_UnknownProjectile_ReturnsNotFound()
    {
        ProjectileTestHarness harness = new();
        Result<ProjectileState> result = harness.Registry.Get(ProjectileTestData.Stable(0xDEAD));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void EnumerateActive_MultipleProjectiles_ReturnsStableIdSortedStates()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        for (int index = 0; index < 5; index++)
        {
            Assert.True(harness.Spawn(
                definition.Definition,
                ProjectileTestData.Anchor(index),
                new SpatialCoordinate(index, 0, 0)).IsSuccess);
        }

        IReadOnlyList<ProjectileState> active = harness.Registry.EnumerateActive();

        Assert.Equal(5, active.Count);
        for (int index = 1; index < active.Count; index++)
        {
            Assert.True(active[index - 1].ProjectileId.CompareTo(active[index].ProjectileId) < 0);
        }
    }

    [Fact]
    public void Retire_ActiveProjectile_RemovesFromActiveAndEmitsRetiredEvent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        harness.Clock.Set(7, 70);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(1, 2, 3),
            new SpatialCoordinate(4, 5, 6),
            target: ProjectileTestData.Target(9));
        ProjectileState before = harness.GetOk(projectileId);

        Result<Unit> retired = harness.Registry.Retire(projectileId, "manual");

        Assert.True(retired.IsSuccess);
        Result<ProjectileState> get = harness.Registry.Get(projectileId);
        Assert.False(get.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, get.Error.Code);
        Assert.Empty(harness.Registry.EnumerateActive());

        ProjectileCommittedEvents committed = harness.Registry.DrainCommittedEvents();
        Assert.Single(committed.Events);
        ProjectileRetired gameEvent = Assert.IsType<ProjectileRetired>(committed.Events[0]);
        Assert.Equal(projectileId, gameEvent.ProjectileId);
        Assert.Equal(before.Owner, gameEvent.Owner);
        Assert.Equal(before.Definition, gameEvent.Definition);
        Assert.Equal("manual", gameEvent.Reason);
        Assert.Equal(before.Position, gameEvent.Position);
        Assert.Equal(7, gameEvent.Tick);
        Assert.Equal(1, gameEvent.EventSequence);
        Assert.Equal(before.CausalityOfSpawn(harness), gameEvent.Causality);
        Assert.Equal(new EventTypeId("gsr.projectiles.retired"), gameEvent.TypeId);
    }

    [Fact]
    public void Retire_Repeated_IsIdempotentWithoutDuplicateEvent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        Assert.True(harness.Registry.Retire(projectileId, "first").IsSuccess);
        ProjectileSnapshot afterFirst = harness.Registry.ExportSnapshot();

        Result<Unit> second = harness.Registry.Retire(projectileId, "second");

        Assert.True(second.IsSuccess);
        ProjectileCommittedEvents committed = harness.Registry.DrainCommittedEvents();
        Assert.Single(committed.Events);
        Assert.Equal(2, afterFirst.Projectiles[0].Version);
        Assert.Equal(
            afterFirst.Projectiles[0].Lifecycle,
            harness.Registry.ExportSnapshot().Projectiles[0].Lifecycle);
    }

    [Fact]
    public void Retire_AfterExpiry_IsIdempotentWithoutNewEvent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(lifetimeUnits: 1);
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(
            new ProjectileTickInput(1, ProjectileTestData.Domain, 1));
        Assert.True(tick.IsSuccess);
        Assert.NotEmpty(tick.Value.RetiredProjectileIds);
        harness.Registry.DrainCommittedEvents();

        Result<Unit> retire = harness.Registry.Retire(projectileId, "manual");

        Assert.True(retire.IsSuccess);
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
        Assert.Equal(
            ProjectileLifecycleState.Expired,
            harness.Registry.ExportSnapshot().Projectiles[0].Lifecycle);
    }

    [Fact]
    public void Retire_UnknownId_ReturnsNotFound()
    {
        ProjectileTestHarness harness = new();
        Result<Unit> result = harness.Registry.Retire(ProjectileTestData.Stable(0xBEEF), "manual");
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Retire_EmptyId_ReturnsInvalidArgument()
    {
        ProjectileTestHarness harness = new();
        Result<Unit> result = harness.Registry.Retire(default, "manual");
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Retire_InvalidReason_ReturnsValidationFailure()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));

        Result<Unit> nullReason = harness.Registry.Retire(projectileId, null!);
        Result<Unit> emptyReason = harness.Registry.Retire(projectileId, " ");

        Assert.False(nullReason.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullReason.Error.Code);
        Assert.False(emptyReason.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, emptyReason.Error.Code);
        Assert.Single(harness.Registry.EnumerateActive());
    }

    [Fact]
    public void Retire_ProjectionFailure_LeavesProjectileActiveWithoutEvent()
    {
        ProjectileTestHarness harness = new(useProjection: true);
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        harness.Projection!.RemoveFailure = new GsrError(ErrorCode.IoFailure, "projection remove failed");

        Result<Unit> retire = harness.Registry.Retire(projectileId, "manual");

        Assert.False(retire.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, retire.Error.Code);
        Assert.Single(harness.Registry.EnumerateActive());
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void DrainCommittedEvents_MultipleRetires_ReturnsInSequenceAndClears()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        StableId first = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        StableId second = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(1),
            new SpatialCoordinate(0, 0, 0));
        Assert.True(harness.Registry.Retire(first, "a").IsSuccess);
        Assert.True(harness.Registry.Retire(second, "b").IsSuccess);

        ProjectileCommittedEvents drained = harness.Registry.DrainCommittedEvents();

        Assert.Equal(2, drained.Events.Count);
        Assert.Equal(1, drained.Events[0].EventSequence);
        Assert.Equal(2, drained.Events[1].EventSequence);
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void Spawn_ProjectionSuccess_RecordsUpsertWithSpawnedState()
    {
        ProjectileTestHarness harness = new(useProjection: true);
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);

        StableId projectileId = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(2, 3, 4),
            new SpatialCoordinate(5, 6, 7));

        Assert.Single(harness.Projection!.Upserts);
        Assert.Equal(projectileId, harness.Projection.Upserts[0].ProjectileId);
        Assert.Equal(new SpatialCoordinate(2, 3, 4), harness.Projection.Upserts[0].Position.Coordinate);
    }

    [Fact]
    public void Spawn_ReplayAfterRetire_ReturnsSameIdWithoutReactivating()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        ProjectileSpawnCommand command = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        Result<StableId> first = harness.Registry.Spawn(command);
        Assert.True(first.IsSuccess);
        Assert.True(harness.Registry.Retire(first.Value, "manual").IsSuccess);
        harness.Registry.DrainCommittedEvents();

        Result<StableId> replay = harness.Registry.Spawn(command);

        Assert.True(replay.IsSuccess);
        Assert.Equal(first.Value, replay.Value);
        Assert.Empty(harness.Registry.EnumerateActive());
        Assert.Equal(
            ProjectileLifecycleState.Retired,
            harness.Registry.ExportSnapshot().Projectiles[0].Lifecycle);
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
    }

    [Fact]
    public void Spawn_ReplaySameCommand_DoesNotOpenSecondRngStream()
    {
        ProjectileDefinitionRegistry definitions = new(new MotionModelRegistry());
        ProjectileDefinition definition = ProjectileTestData.Definition();
        Assert.True(definitions.Register(definition).IsSuccess);
        FakeProjectileClock clock = new();
        CountingRandomService random = new(new ProjectileRandomService(
            ProjectileTestData.World,
            ProjectileTestData.DefaultSeed));
        ProjectileRegistry registry = new(
            ProjectileTestData.World,
            ProjectileTestData.DefaultSeed,
            definitions,
            clock,
            random);
        ProjectileSpawnCommand command = new(
            new CommandId(ProjectileTestData.Stable(1)),
            ProjectileSchemas.SpawnCommandSchema,
            ProjectileSchemas.SpawnCommandSchemaVersion,
            definition.Definition,
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            new CausalityId(ProjectileTestData.Stable(2)));

        Result<StableId> first = registry.Spawn(command);
        Result<StableId> second = registry.Spawn(command);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.Equal(1, random.OpenCount);
        RngStreamKey expectedKey = new(
            ProjectileTestData.World,
            first.Value,
            definition.Rng.StreamName,
            definition.Rng.StreamVersion);
        Assert.Equal(expectedKey, random.LastOpenedKey);
        Assert.Equal(0, random.RestoreCount);
    }

    private sealed class CountingRandomService : IRandomService
    {
        private readonly IRandomService _inner;

        public CountingRandomService(IRandomService inner)
        {
            _inner = inner;
        }

        public int OpenCount { get; private set; }

        public int RestoreCount { get; private set; }

        public RngStreamKey? LastOpenedKey { get; private set; }

        public Result<IRandomStream> Open(RngStreamKey key)
        {
            OpenCount++;
            LastOpenedKey = key;
            return _inner.Open(key);
        }

        public Result<IRandomStream> Restore(RngStreamKey key, RngStateDto state)
        {
            RestoreCount++;
            return _inner.Restore(key, state);
        }
    }
}

internal static class ProjectileStateTestExtensions
{
    public static CausalityId CausalityOfSpawn(this ProjectileState state, ProjectileTestHarness harness)
    {
        foreach (ProjectileSpawnIdempotencyRecord record in harness.Registry.ExportSnapshot().IdempotencyRecords)
        {
            if (record.ProjectileId == state.ProjectileId)
            {
                return record.Causality;
            }
        }

        throw new InvalidOperationException("Spawn idempotency record was not found.");
    }
}
