using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Storage.Abstractions;
using Gsr.Storage.Soa;
using Xunit;

namespace Gsr.Storage.UnitTests;

public sealed class EntityStoreLifecycleTests
{
    private const ulong StoreWorldEpoch = 42;
    private static readonly ComponentTypeId PositionTypeId = new("test.lifecycle.position");

    [Fact]
    public void Constructor_ZeroWorldEpoch_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SoaEntityStore(0));
    }

    [Fact]
    public void WorldEpoch_ConstructedStore_ReturnsConfiguredEpoch()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);

        Assert.Equal(StoreWorldEpoch, store.WorldEpoch);
    }

    [Fact]
    public void CreateEntity_ValidStableId_ReturnsAliveHandleWithExpectedParts()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);

        Result<RuntimeHandle> result = store.CreateEntity(new StableId(1, 2));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.Index);
        Assert.Equal(1u, result.Value.Generation);
        Assert.Equal(StoreWorldEpoch, result.Value.WorldEpoch);
        Assert.True(store.IsAlive(result.Value));
    }

    [Fact]
    public void CreateEntity_EmptyStableId_ReturnsInvalidArgument()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);

        Result<RuntimeHandle> result = store.CreateEntity(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void CreateEntity_DuplicateAliveStableId_ReturnsDuplicateIdentity()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        StableId stableId = new(1, 2);
        RuntimeHandle first = store.CreateEntity(stableId).Value;

        Result<RuntimeHandle> second = store.CreateEntity(stableId);

        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, second.Error.Code);
        Assert.True(store.IsAlive(first));
        Assert.Single(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void CreateEntity_ReusedSlot_IncrementsGenerationAndKeepsOldHandleStale()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle first = store.CreateEntity(new StableId(1, 1)).Value;
        _ = store.CreateEntity(new StableId(1, 2)).Value;
        Assert.True(store.DestroyEntity(first).IsSuccess);

        RuntimeHandle reused = store.CreateEntity(new StableId(1, 3)).Value;

        Assert.Equal(first.Index, reused.Index);
        Assert.Equal(2u, reused.Generation);
        Assert.False(store.IsAlive(first));
        Assert.True(store.IsAlive(reused));
    }

    [Fact]
    public void DestroyEntity_AliveHandle_DestroysEntityAndRemovesItFromQuery()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Unit> result = store.DestroyEntity(handle);

        Assert.True(result.IsSuccess);
        Assert.False(store.IsAlive(handle));
        Assert.Empty(store.Query(new QueryDescriptor([], [])));
    }

    [Fact]
    public void DestroyEntity_AlreadyDestroyedHandle_ReturnsStaleHandle()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.DestroyEntity(handle).IsSuccess);

        Result<Unit> second = store.DestroyEntity(handle);

        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, second.Error.Code);
    }

    [Fact]
    public void DestroyEntity_DefaultHandle_ReturnsInvalidArgument()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);

        Result<Unit> result = store.DestroyEntity(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void DestroyEntity_WrongWorldEpochHandle_ReturnsStaleHandle()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        RuntimeHandle foreignEpoch = RuntimeHandle.Create(handle.Index, handle.Generation, StoreWorldEpoch + 1).Value;

        Result<Unit> result = store.DestroyEntity(foreignEpoch);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
        Assert.True(store.IsAlive(handle));
    }

    [Fact]
    public void IsAlive_WrongWorldEpochHandle_ReturnsFalse()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        RuntimeHandle foreignEpoch = RuntimeHandle.Create(handle.Index, handle.Generation, StoreWorldEpoch + 1).Value;

        Assert.False(store.IsAlive(foreignEpoch));
    }

    [Fact]
    public void IsAlive_DefaultHandle_ReturnsFalse()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);

        Assert.False(store.IsAlive(default));
    }

    [Fact]
    public void Read_Set_ThenRead_ReturnsStoredComponentValue()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Unit> setResult = store.Set(handle, new Position { X = 7, Y = 9 });
        Result<Position> readResult = store.Read<Position>(handle);

        Assert.True(setResult.IsSuccess);
        Assert.True(readResult.IsSuccess);
        Assert.Equal(new Position { X = 7, Y = 9 }, readResult.Value);
    }

    [Fact]
    public void Set_ExistingComponent_OverwritesValue()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);

        Result<Unit> setResult = store.Set(handle, new Position { X = 30, Y = 40 });
        Result<Position> readResult = store.Read<Position>(handle);

        Assert.True(setResult.IsSuccess);
        Assert.Equal(new Position { X = 30, Y = 40 }, readResult.Value);
    }

    [Fact]
    public void Remove_ExistingComponent_RemovesComponent()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);

        Result<Unit> removeResult = store.Remove<Position>(handle);
        Result<Position> readResult = store.Read<Position>(handle);

        Assert.True(removeResult.IsSuccess);
        Assert.False(readResult.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, readResult.Error.Code);
    }

    [Fact]
    public void Remove_AbsentComponent_ReturnsSuccess()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Unit> result = store.Remove<Position>(handle);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Read_ComponentNotPresent_ReturnsNotFound()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Position> result = store.Read<Position>(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Read_UnregisteredComponent_ReturnsNotFound()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Position> result = store.Read<Position>(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Set_UnregisteredComponent_ReturnsNotFound()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Unit> result = store.Set(handle, new Position { X = 1, Y = 2 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Remove_UnregisteredComponent_ReturnsNotFound()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;

        Result<Unit> result = store.Remove<Position>(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Read_StaleHandle_ReturnsStaleHandle()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);
        Assert.True(store.DestroyEntity(handle).IsSuccess);

        Result<Position> result = store.Read<Position>(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Set_StaleHandle_ReturnsStaleHandle()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.DestroyEntity(handle).IsSuccess);

        Result<Unit> result = store.Set(handle, new Position { X = 1, Y = 2 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Remove_StaleHandle_ReturnsStaleHandle()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.DestroyEntity(handle).IsSuccess);

        Result<Unit> result = store.Remove<Position>(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Read_WrongWorldEpochHandle_ReturnsStaleHandle()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle handle = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.Set(handle, new Position { X = 1, Y = 2 }).IsSuccess);
        RuntimeHandle foreignEpoch = RuntimeHandle.Create(handle.Index, handle.Generation, StoreWorldEpoch + 1).Value;

        Result<Position> result = store.Read<Position>(foreignEpoch);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void DestroyEntity_ComponentsAreNotCarriedToReusedSlot()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle first = store.CreateEntity(new StableId(1, 1)).Value;
        Assert.True(store.Set(first, new Position { X = 5, Y = 6 }).IsSuccess);
        Assert.True(store.DestroyEntity(first).IsSuccess);

        RuntimeHandle reused = store.CreateEntity(new StableId(1, 2)).Value;
        Result<Position> readResult = store.Read<Position>(reused);

        Assert.False(readResult.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, readResult.Error.Code);
    }

    [Fact]
    public void Set_ComponentsOnTwoEntities_StoresIndependentValues()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        RuntimeHandle first = store.CreateEntity(new StableId(1, 1)).Value;
        RuntimeHandle second = store.CreateEntity(new StableId(1, 2)).Value;

        Assert.True(store.Set(first, new Position { X = 1, Y = 2 }).IsSuccess);
        Assert.True(store.Set(second, new Position { X = 3, Y = 4 }).IsSuccess);

        Assert.Equal(new Position { X = 1, Y = 2 }, store.Read<Position>(first).Value);
        Assert.Equal(new Position { X = 3, Y = 4 }, store.Read<Position>(second).Value);
    }

    [Fact]
    public void RegisterComponent_DuplicateComponentType_ReturnsDuplicateIdentity()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);

        Result<Unit> result = store.RegisterComponent<Position>(new ComponentTypeId("test.lifecycle.position2"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void RegisterComponent_DuplicateTypeId_ReturnsDuplicateIdentity()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);

        Result<Unit> result = store.RegisterComponent<OtherPosition>(PositionTypeId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void RegisterComponent_EmptyTypeId_ReturnsInvalidArgument()
    {
        using SoaEntityStore store = new(StoreWorldEpoch);

        Result<Unit> result = store.RegisterComponent<Position>(new ComponentTypeId(" "));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Dispose_RepeatedCalls_DoNotThrow()
    {
        SoaEntityStore store = new(StoreWorldEpoch);

        Exception? exception = Record.Exception(() =>
        {
            store.Dispose();
            store.Dispose();
        });

        Assert.Null(exception);
    }

    private struct Position : IComponentData
    {
        public int X;
        public int Y;
    }

    private struct OtherPosition : IComponentData
    {
    }
}
