using Gsr.Abstractions.Identity;
using Gsr.Storage.Abstractions;
using Gsr.Storage.Soa;
using Xunit;

namespace Gsr.Storage.UnitTests;

public sealed class EntityStoreQueryTests
{
    private const ulong StoreWorldEpoch = 9;
    private static readonly ComponentTypeId PositionTypeId = new("test.query.position");
    private static readonly ComponentTypeId VelocityTypeId = new("test.query.velocity");
    private static readonly ComponentTypeId HealthTypeId = new("test.query.health");
    private static readonly ComponentTypeId UnknownTypeId = new("test.query.unknown");

    [Fact]
    public void Query_EmptyDescriptor_ReturnsAllAliveOrderedByStableId()
    {
        using SoaEntityStore store = CreateStore();
        StableId idA = new(2, 1);
        StableId idB = new(1, 5);
        StableId idC = new(1, 2);
        RuntimeHandle handleA = store.CreateEntity(idA).Value;
        RuntimeHandle handleB = store.CreateEntity(idB).Value;
        RuntimeHandle handleC = store.CreateEntity(idC).Value;

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([], []));

        Assert.Equal(new[] { handleC, handleB, handleA }, result.ToArray());
    }

    [Fact]
    public void Query_AfterDestroyAndSlotReuse_ReturnsOnlyAliveSortedHandles()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle first = store.CreateEntity(new StableId(3, 1)).Value;
        RuntimeHandle second = store.CreateEntity(new StableId(1, 2)).Value;
        Assert.True(store.DestroyEntity(first).IsSuccess);
        RuntimeHandle reused = store.CreateEntity(new StableId(2, 3)).Value;

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([], []));

        Assert.Equal(new[] { second, reused }, result.ToArray());
    }

    [Fact]
    public void Query_AllOfSingleComponent_ReturnsOnlyEntitiesWithComponentSorted()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle first = CreateWithPosition(store, new StableId(2, 1), new Position { X = 1 });
        RuntimeHandle second = CreateWithVelocity(store, new StableId(1, 2));
        RuntimeHandle third = CreateWithPosition(store, new StableId(1, 4), new Position { X = 3 });
        Assert.True(store.IsAlive(second));

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([PositionTypeId], []));

        Assert.Equal(new[] { third, first }, result.ToArray());
    }

    [Fact]
    public void Query_AllOfMultipleComponents_RequiresEveryComponent()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle onlyPosition = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });
        RuntimeHandle both = CreateWithPosition(store, new StableId(1, 3), new Position { X = 2 });
        Assert.True(store.Set(both, Velocity.Create(5)).IsSuccess);
        RuntimeHandle onlyVelocity = CreateWithVelocity(store, new StableId(1, 2));
        Assert.True(store.IsAlive(onlyPosition));
        Assert.True(store.IsAlive(onlyVelocity));

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([PositionTypeId, VelocityTypeId], []));

        Assert.Equal(new[] { both }, result.ToArray());
    }

    [Fact]
    public void Query_NoneOf_ExcludesEntitiesHavingExcludedComponent()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle withVelocity = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });
        Assert.True(store.Set(withVelocity, Velocity.Create(1)).IsSuccess);
        RuntimeHandle withoutVelocity = CreateWithPosition(store, new StableId(1, 2), new Position { X = 2 });

        IReadOnlyList<RuntimeHandle> result = store.Query(
            new QueryDescriptor([PositionTypeId], [VelocityTypeId]));

        Assert.Equal(new[] { withoutVelocity }, result.ToArray());
    }

    [Fact]
    public void Query_AllOfAndNoneOfCombined_AppliesBothFilters()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle exempt = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });
        Assert.True(store.Set(exempt, Velocity.Create(1)).IsSuccess);
        RuntimeHandle matched = CreateWithPosition(store, new StableId(1, 2), new Position { X = 2 });
        Assert.True(store.Set(matched, Health.Create(10)).IsSuccess);
        RuntimeHandle noHealth = CreateWithPosition(store, new StableId(1, 3), new Position { X = 3 });
        Assert.True(store.Set(noHealth, Velocity.Create(2)).IsSuccess);

        IReadOnlyList<RuntimeHandle> result = store.Query(
            new QueryDescriptor([PositionTypeId, HealthTypeId], [VelocityTypeId]));

        Assert.Equal(new[] { matched }, result.ToArray());
    }

    [Fact]
    public void Query_UnknownComponentInAllOf_ReturnsEmpty()
    {
        using SoaEntityStore store = CreateStore();
        _ = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([UnknownTypeId], []));

        Assert.Empty(result);
    }

    [Fact]
    public void Query_UnknownComponentInNoneOf_ReturnsAllAliveEntities()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle first = store.CreateEntity(new StableId(1, 1)).Value;
        RuntimeHandle second = store.CreateEntity(new StableId(1, 2)).Value;

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([], [UnknownTypeId]));

        Assert.Equal(new[] { first, second }, result.ToArray());
    }

    [Fact]
    public void Query_SameComponentInAllOfAndNoneOf_ReturnsEmpty()
    {
        using SoaEntityStore store = CreateStore();
        _ = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });

        IReadOnlyList<RuntimeHandle> result = store.Query(
            new QueryDescriptor([PositionTypeId], [PositionTypeId]));

        Assert.Empty(result);
    }

    [Fact]
    public void Query_DuplicateComponentIds_BehaveAsSetFilter()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle handle = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });

        IReadOnlyList<RuntimeHandle> result = store.Query(
            new QueryDescriptor([PositionTypeId, PositionTypeId], [UnknownTypeId, UnknownTypeId]));

        Assert.Equal(new[] { handle }, result.ToArray());
    }

    [Fact]
    public void Query_ResultSnapshot_IsUnaffectedByLaterStoreMutations()
    {
        using SoaEntityStore store = CreateStore();
        RuntimeHandle first = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });
        RuntimeHandle second = CreateWithPosition(store, new StableId(1, 2), new Position { X = 2 });
        RuntimeHandle[] snapshot = store.Query(new QueryDescriptor([], [])).ToArray();

        RuntimeHandle third = store.CreateEntity(new StableId(1, 3)).Value;
        Assert.True(store.DestroyEntity(first).IsSuccess);
        Assert.True(store.Remove<Position>(second).IsSuccess);

        Assert.Equal(new[] { first, second }, snapshot);
        Assert.Equal(new[] { second, third }, store.Query(new QueryDescriptor([], [])).ToArray());
    }

    [Fact]
    public void Query_Result_IsReadOnly()
    {
        using SoaEntityStore store = CreateStore();
        _ = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });
        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor([], []));
        IList<RuntimeHandle> asMutableList = Assert.IsAssignableFrom<IList<RuntimeHandle>>(result);

        Assert.Throws<NotSupportedException>(() =>
            asMutableList.Add(RuntimeHandle.Create(99, 1, StoreWorldEpoch).Value));
    }

    [Fact]
    public void Query_NullDescriptor_ReturnsEmpty()
    {
        using SoaEntityStore store = CreateStore();
        _ = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });

        IReadOnlyList<RuntimeHandle> result = store.Query(null!);

        Assert.Empty(result);
    }

    [Fact]
    public void Query_DescriptorWithNullList_ReturnsEmpty()
    {
        using SoaEntityStore store = CreateStore();
        _ = CreateWithPosition(store, new StableId(1, 1), new Position { X = 1 });

        IReadOnlyList<RuntimeHandle> result = store.Query(new QueryDescriptor(null!, []));

        Assert.Empty(result);
    }

    private static SoaEntityStore CreateStore()
    {
        SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        Assert.True(store.RegisterComponent<Velocity>(VelocityTypeId).IsSuccess);
        Assert.True(store.RegisterComponent<Health>(HealthTypeId).IsSuccess);
        return store;
    }

    private static RuntimeHandle CreateWithPosition(SoaEntityStore store, StableId stableId, Position position)
    {
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.Set(handle, position).IsSuccess);
        return handle;
    }

    private static RuntimeHandle CreateWithVelocity(SoaEntityStore store, StableId stableId)
    {
        RuntimeHandle handle = store.CreateEntity(stableId).Value;
        Assert.True(store.Set(handle, Velocity.Create(1)).IsSuccess);
        return handle;
    }

    private struct Position : IComponentData
    {
        public int X;
    }

    private struct Velocity : IComponentData
    {
        public int Value;

        public static Velocity Create(int value) => new() { Value = value };
    }

    private struct Health : IComponentData
    {
        public int Value;

        public static Health Create(int value) => new() { Value = value };
    }
}
