using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Storage.Abstractions;
using Gsr.Storage.Soa;
using Xunit;

namespace Gsr.Storage.UnitTests;

public sealed class EntityCommandBufferTests
{
    private const ulong StoreWorldEpoch = 17;
    private static readonly ComponentTypeId PositionTypeId = new("test.buffer.position");
    private static readonly ComponentTypeId VelocityTypeId = new("test.buffer.velocity");

    [Fact]
    public void EntityCommandBuffer_Create_ValidStableId_IncrementsCount()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Create(new StableId(1, 1));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void EntityCommandBuffer_Destroy_ValidStableId_IncrementsCount()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Destroy(new StableId(1, 1));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void EntityCommandBuffer_Set_ValidStableId_IncrementsCount()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Set(new StableId(1, 1), new Position { X = 1, Y = 2 });

        Assert.True(result.IsSuccess);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void EntityCommandBuffer_Remove_ValidStableId_IncrementsCount()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Remove<Position>(new StableId(1, 1));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void EntityCommandBuffer_Create_EmptyStableId_ReturnsInvalidArgument()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Create(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void EntityCommandBuffer_Destroy_EmptyStableId_ReturnsInvalidArgument()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Destroy(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EntityCommandBuffer_Set_EmptyStableId_ReturnsInvalidArgument()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Set(default, new Position { X = 1, Y = 2 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EntityCommandBuffer_Remove_EmptyStableId_ReturnsInvalidArgument()
    {
        using EntityCommandBuffer buffer = new();

        Result<Unit> result = buffer.Remove<Position>(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EntityCommandBuffer_Abort_DiscardsCommandsAndSealsBuffer()
    {
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(new StableId(1, 1)).IsSuccess);

        buffer.Abort();
        Result<Unit> afterAbort = buffer.Create(new StableId(1, 2));

        Assert.Equal(0, buffer.Count);
        Assert.False(afterAbort.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, afterAbort.Error.Code);
    }

    [Fact]
    public void EntityCommandBuffer_Dispose_DiscardsCommandsAndSealsBuffer()
    {
        EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(new StableId(1, 1)).IsSuccess);

        buffer.Dispose();
        Result<Unit> afterDispose = buffer.Destroy(new StableId(1, 2));

        Assert.Equal(0, buffer.Count);
        Assert.False(afterDispose.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, afterDispose.Error.Code);
    }

    [Fact]
    public void EntityCommandBuffer_Dispose_RepeatedCalls_AreSafe()
    {
        EntityCommandBuffer buffer = new();

        Exception? exception = Record.Exception(() =>
        {
            buffer.Dispose();
            buffer.Dispose();
        });

        Assert.Null(exception);
    }

    [Fact]
    public void ApplyStructuralChanges_NullBuffer_ReturnsInvalidArgument()
    {
        using SoaEntityStore store = CreateStore();

        Result<Unit> result = store.ApplyStructuralChanges(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_AbortedBuffer_ReturnsInvalidState()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(new StableId(1, 1)).IsSuccess);
        buffer.Abort();

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void ApplyStructuralChanges_EmptyBuffer_SucceedsAndSealsBuffer()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();

        Result<Unit> first = store.ApplyStructuralChanges(buffer);
        Result<Unit> second = store.ApplyStructuralChanges(buffer);

        Assert.True(first.IsSuccess);
        Assert.Equal(0, buffer.Count);
        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, second.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_Create_CommitsAliveEntity()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        StableId stableId = new(1, 1);
        Assert.True(buffer.Create(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        RuntimeHandle handle = Assert.Single(store.Query(new QueryDescriptor([], [])));
        Assert.Equal(0, handle.Index);
        Assert.Equal(1u, handle.Generation);
        Assert.Equal(StoreWorldEpoch, handle.WorldEpoch);
        Assert.True(store.IsAlive(handle));
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void ApplyStructuralChanges_CreateThenSetSameBatch_CommitsComponentValue()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        StableId stableId = new(1, 1);
        Position position = new() { X = 11, Y = 22 };
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(buffer.Set(stableId, position).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        RuntimeHandle handle = Assert.Single(store.Query(new QueryDescriptor([], [])));
        Assert.Equal(position, store.Read<Position>(handle).Value);
    }

    [Fact]
    public void ApplyStructuralChanges_CreateThenRemoveSameBatch_LeavesComponentAbsent()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        StableId stableId = new(1, 1);
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(buffer.Set(stableId, new Position { X = 1, Y = 2 }).IsSuccess);
        Assert.True(buffer.Remove<Position>(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        RuntimeHandle handle = Assert.Single(store.Query(new QueryDescriptor([], [])));
        Assert.False(store.Read<Position>(handle).IsSuccess);
    }

    [Fact]
    public void ApplyStructuralChanges_CreateThenDestroySameBatch_LeavesNoAliveEntityAndTombstonesStableId()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        StableId stableId = new(1, 1);
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(buffer.Destroy(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
        Result<RuntimeHandle> recreate = store.CreateEntity(stableId);
        Assert.False(recreate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, recreate.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_DestroyExisting_InvalidatesHandleAndQuery()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Destroy(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        Assert.False(store.IsAlive(handle));
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void ApplyStructuralChanges_SetExisting_UpdatesComponent()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Set(stableId, new Position { X = 5, Y = 6 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        Assert.Equal(new Position { X = 5, Y = 6 }, store.Read<Position>(handle).Value);
    }

    [Fact]
    public void ApplyStructuralChanges_RemoveExisting_RemovesComponent()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Remove<Position>(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        Assert.True(store.IsAlive(handle));
        Assert.False(store.Read<Position>(handle).IsSuccess);
    }

    [Fact]
    public void ApplyStructuralChanges_CreateExistingAliveStableId_ReturnsDuplicateIdentity()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(new[] { handle }, store.Query(new QueryDescriptor([], [])).ToArray());
    }

    [Fact]
    public void ApplyStructuralChanges_CreateDestroyedStableId_ReturnsDuplicateIdentity()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.DestroyEntity(handle).IsSuccess);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void ApplyStructuralChanges_DestroyUnknownStableId_ReturnsNotFound()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Destroy(new StableId(5, 5)).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_DestroyDestroyedStableId_ReturnsStaleHandle()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.DestroyEntity(handle).IsSuccess);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Destroy(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_SetUnknownStableId_ReturnsNotFound()
    {
        using SoaEntityStore store = CreateStore();
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Set(new StableId(2, 2), new Position { X = 1, Y = 2 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_SetDestroyedStableId_ReturnsStaleHandle()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.DestroyEntity(handle).IsSuccess);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Set(stableId, new Position { X = 1, Y = 2 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void ApplyStructuralChanges_SetUnregisteredComponent_ReturnsNotFoundWithoutCreatingEntity()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        using EntityCommandBuffer buffer = new();
        StableId stableId = new(1, 1);
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(buffer.Set(stableId, new Position { X = 1, Y = 2 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void ApplyStructuralChanges_RemoveUnregisteredComponent_ReturnsNotFoundWithoutCreatingEntity()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        using EntityCommandBuffer buffer = new();
        StableId stableId = new(1, 1);
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(buffer.Remove<Position>(stableId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void ApplyStructuralChanges_FailureMidBatch_DoesNotPartiallyCommit()
    {
        using SoaEntityStore store = CreateStore();
        StableId existingId = new(1, 1);
        RuntimeHandle existing = store.CreateEntity(existingId).Value;
        Assert.True(store.Set(existing, new Position { X = 1, Y = 2 }).IsSuccess);
        StableId pendingId = new(2, 2);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Set(existingId, new Position { X = 50, Y = 60 }).IsSuccess);
        Assert.True(buffer.Create(pendingId).IsSuccess);
        Assert.True(buffer.Destroy(new StableId(9, 9)).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(new[] { existing }, store.Query(new QueryDescriptor([], [])).ToArray());
        Assert.Equal(new Position { X = 1, Y = 2 }, store.Read<Position>(existing).Value);
        Assert.True(store.CreateEntity(pendingId).IsSuccess);
        Assert.Equal(3, buffer.Count);
    }

    [Fact]
    public void ApplyStructuralChanges_DuplicateCreateInBatch_DoesNotPartiallyCommit()
    {
        using SoaEntityStore store = CreateStore();
        StableId firstId = new(1, 1);
        StableId secondId = new(2, 2);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(firstId).IsSuccess);
        Assert.True(buffer.Create(secondId).IsSuccess);
        Assert.True(buffer.Create(firstId).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
        Assert.True(store.CreateEntity(firstId).IsSuccess);
        Assert.True(store.CreateEntity(secondId).IsSuccess);
    }

    [Fact]
    public void ApplyStructuralChanges_SetAfterDestroyInSameBatch_ReturnsStaleHandleWithoutDestroyingEntity()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Destroy(stableId).IsSuccess);
        Assert.True(buffer.Set(stableId, new Position { X = 9, Y = 9 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
        Assert.True(store.IsAlive(handle));
        Assert.Equal(new Position { X = 1, Y = 2 }, store.Read<Position>(handle).Value);
    }

    [Fact]
    public void ApplyStructuralChanges_DestroyThenCreateNewInBatch_ReusesSlotWithNextGeneration()
    {
        using SoaEntityStore store = CreateStore();
        StableId oldId = new(1, 1);
        StableId newId = new(1, 2);
        RuntimeHandle oldHandle = store.CreateEntity(oldId).Value;
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Destroy(oldId).IsSuccess);
        Assert.True(buffer.Create(newId).IsSuccess);
        Assert.True(buffer.Set(newId, new Position { X = 7, Y = 8 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        RuntimeHandle newHandle = Assert.Single(store.Query(new QueryDescriptor([], [])));
        Assert.Equal(oldHandle.Index, newHandle.Index);
        Assert.Equal(2u, newHandle.Generation);
        Assert.False(store.IsAlive(oldHandle));
        Assert.Equal(new Position { X = 7, Y = 8 }, store.Read<Position>(newHandle).Value);
    }

    [Fact]
    public void ApplyStructuralChanges_Set_ComponentValueIsCapturedAtQueueTime()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Position position = new() { X = 1, Y = 2 };
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Set(stableId, position).IsSuccess);
        position.X = 99;

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        Assert.Equal(new Position { X = 1, Y = 2 }, store.Read<Position>(handle).Value);
    }

    [Fact]
    public void ApplyStructuralChanges_AppliedBuffer_ReturnsInvalidStateOnSecondApply()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(store.ApplyStructuralChanges(buffer).IsSuccess);

        Result<Unit> second = store.ApplyStructuralChanges(buffer);

        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, second.Error.Code);
        Assert.Single(store.Query(new QueryDescriptor([], [])));
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void ApplyStructuralChanges_CreateThenSetMultipleComponents_CommitsAllValues()
    {
        using SoaEntityStore store = CreateStore();
        StableId stableId = new(1, 1);
        using EntityCommandBuffer buffer = new();
        Assert.True(buffer.Create(stableId).IsSuccess);
        Assert.True(buffer.Set(stableId, new Position { X = 3, Y = 4 }).IsSuccess);
        Assert.True(buffer.Set(stableId, new Velocity { Dx = 5 }).IsSuccess);

        Result<Unit> result = store.ApplyStructuralChanges(buffer);

        Assert.True(result.IsSuccess);
        RuntimeHandle handle = Assert.Single(store.Query(
            new QueryDescriptor([PositionTypeId, VelocityTypeId], [])).ToArray());
        Assert.Equal(new Position { X = 3, Y = 4 }, store.Read<Position>(handle).Value);
        Assert.Equal(new Velocity { Dx = 5 }, store.Read<Velocity>(handle).Value);
    }

    private static SoaEntityStore CreateStore()
    {
        SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        Assert.True(store.RegisterComponent<Velocity>(VelocityTypeId).IsSuccess);
        return store;
    }

    private struct Position : IComponentData
    {
        public int X;
        public int Y;
    }

    private struct Velocity : IComponentData
    {
        public int Dx;
    }
}
