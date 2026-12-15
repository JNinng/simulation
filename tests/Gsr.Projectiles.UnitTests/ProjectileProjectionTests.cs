using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Gsr.Storage.Abstractions;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

public sealed class ProjectileProjectionTests
{
    [Fact]
    public void ProjectileComponents_AreStrongTypedComponentData()
    {
        Assert.True(typeof(IComponentData).IsAssignableFrom(typeof(ProjectilePositionComponent)));
        Assert.True(typeof(IComponentData).IsAssignableFrom(typeof(ProjectileVelocityComponent)));
    }

    [Fact]
    public void EntityStoreProjection_Upsert_CreatesTypedPositionAndVelocityComponents()
    {
        FakeEntityStore store = new();
        EntityStoreProjectileProjection projection = new(store);
        ProjectileState state = CreateState(
            ProjectileTestData.Stable(1),
            new SpatialCoordinate(1, 2, 3),
            new SpatialCoordinate(4, 5, 6));

        Result<Unit> result = projection.Upsert(state);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, store.CreateCount);
        Assert.True(store.TryGetHandle(state.ProjectileId, out RuntimeHandle handle));
        Assert.Equal(
            new ProjectilePositionComponent(1, 2, 3),
            store.Read<ProjectilePositionComponent>(handle).Value);
        Assert.Equal(
            new ProjectileVelocityComponent(4, 5, 6),
            store.Read<ProjectileVelocityComponent>(handle).Value);
    }

    [Fact]
    public void EntityStoreProjection_UpsertExisting_UpdatesComponentsWithoutCreatingAgain()
    {
        FakeEntityStore store = new();
        EntityStoreProjectileProjection projection = new(store);
        StableId id = ProjectileTestData.Stable(1);
        Assert.True(projection.Upsert(CreateState(
            id,
            new SpatialCoordinate(1, 2, 3),
            new SpatialCoordinate(4, 5, 6))).IsSuccess);

        Result<Unit> update = projection.Upsert(CreateState(
            id,
            new SpatialCoordinate(7, 8, 9),
            new SpatialCoordinate(10, 11, 12)));

        Assert.True(update.IsSuccess);
        Assert.Equal(1, store.CreateCount);
        Assert.True(store.TryGetHandle(id, out RuntimeHandle handle));
        Assert.Equal(
            new ProjectilePositionComponent(7, 8, 9),
            store.Read<ProjectilePositionComponent>(handle).Value);
        Assert.Equal(
            new ProjectileVelocityComponent(10, 11, 12),
            store.Read<ProjectileVelocityComponent>(handle).Value);
    }

    [Fact]
    public void EntityStoreProjection_Remove_DestroysEntityIdempotently()
    {
        FakeEntityStore store = new();
        EntityStoreProjectileProjection projection = new(store);
        StableId id = ProjectileTestData.Stable(1);
        Assert.True(projection.Upsert(CreateState(
            id,
            new SpatialCoordinate(1, 2, 3),
            new SpatialCoordinate(4, 5, 6))).IsSuccess);
        Assert.True(store.TryGetHandle(id, out RuntimeHandle handle));

        Result<Unit> first = projection.Remove(id);
        Result<Unit> second = projection.Remove(id);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, store.DestroyCount);
        Assert.False(store.IsAlive(handle));
        Assert.False(store.TryGetHandle(id, out _));
    }

    [Fact]
    public void EntityStoreProjection_Rebuild_SynchronizesActiveSetAndRemovesStale()
    {
        FakeEntityStore store = new();
        EntityStoreProjectileProjection projection = new(store);
        StableId removed = ProjectileTestData.Stable(1);
        StableId updated = ProjectileTestData.Stable(2);
        StableId added = ProjectileTestData.Stable(3);
        Assert.True(projection.Upsert(CreateState(
            removed,
            new SpatialCoordinate(1, 0, 0),
            new SpatialCoordinate(0, 0, 0))).IsSuccess);
        Assert.True(projection.Upsert(CreateState(
            updated,
            new SpatialCoordinate(2, 0, 0),
            new SpatialCoordinate(0, 0, 0))).IsSuccess);

        Result<Unit> rebuild = projection.Rebuild(new[]
        {
            CreateState(updated, new SpatialCoordinate(20, 0, 0), new SpatialCoordinate(2, 0, 0)),
            CreateState(added, new SpatialCoordinate(30, 0, 0), new SpatialCoordinate(3, 0, 0)),
        });

        Assert.True(rebuild.IsSuccess);
        Assert.Equal(3, store.CreateCount);
        Assert.Equal(1, store.DestroyCount);
        Assert.False(store.TryGetHandle(removed, out _));
        Assert.True(store.TryGetHandle(updated, out RuntimeHandle updatedHandle));
        Assert.Equal(
            new ProjectilePositionComponent(20, 0, 0),
            store.Read<ProjectilePositionComponent>(updatedHandle).Value);
        Assert.True(store.TryGetHandle(added, out RuntimeHandle addedHandle));
        Assert.Equal(
            new ProjectileVelocityComponent(3, 0, 0),
            store.Read<ProjectileVelocityComponent>(addedHandle).Value);
    }

    [Fact]
    public void EntityStoreProjection_InvalidArguments_ReturnInvalidArgument()
    {
        FakeEntityStore store = new();
        EntityStoreProjectileProjection projection = new(store);

        Assert.Equal(
            ErrorCode.InvalidArgument,
            projection.Upsert(null!).Error.Code);
        Assert.Equal(
            ErrorCode.InvalidArgument,
            projection.Remove(default).Error.Code);
        Assert.Equal(
            ErrorCode.InvalidArgument,
            projection.Rebuild(null!).Error.Code);
        Assert.Equal(
            ErrorCode.InvalidArgument,
            projection.Rebuild(new ProjectileState[] { null! }).Error.Code);
    }

    private static ProjectileState CreateState(
        StableId id,
        SpatialCoordinate position,
        SpatialCoordinate velocity)
    {
        return new ProjectileState(
            id,
            ProjectileTestData.DefRef(),
            ProjectileTestData.Owner(),
            null,
            new SpatialAnchor(ProjectileTestData.Frame3D.Id, position),
            velocity,
            ProjectileTestData.Domain,
            0,
            0,
            100,
            new RngStateDto("xoshiro256**", 1, "sha256-splitmix64", 1, 1, 2, 3, 4, 0),
            1,
            ProjectileStatePayloadCodec.Encode(new ProjectileStatePayload(
                id,
                ProjectileLifecycleState.Active,
                1,
                0,
                0,
                0,
                100)));
    }
}
