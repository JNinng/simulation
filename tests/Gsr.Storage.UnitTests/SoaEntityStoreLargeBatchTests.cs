using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Storage.Abstractions;
using Gsr.Storage.Soa;
using Xunit;

namespace Gsr.Storage.UnitTests;

public sealed class SoaEntityStoreLargeBatchTests
{
    private const ulong StoreWorldEpoch = 1234;
    private static readonly ComponentTypeId PositionTypeId = new("test.large.position");

    [Fact]
    public void ApplyStructuralChanges_LargeBatchCreateAndSet_QueryMatchesExpectedSortedSnapshot()
    {
        const int EntityCount = 2048;
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        StableId[] stableIds = BuildStableIds(EntityCount);
        using EntityCommandBuffer buffer = new();
        for (int i = 0; i < EntityCount; i++)
        {
            Assert.True(buffer.Create(stableIds[i]).IsSuccess);
            Assert.True(buffer.Set(stableIds[i], new Position { X = (i * 3) + 7, Y = i * 11 }).IsSuccess);
        }

        Result<Unit> applied = store.ApplyStructuralChanges(buffer);

        Assert.True(applied.IsSuccess);
        RuntimeHandle[] expected = BuildExpectedHandlesSorted(stableIds);
        IReadOnlyList<RuntimeHandle> all = store.Query(new QueryDescriptor([], []));
        Assert.Equal(expected, all.ToArray());
        IReadOnlyList<RuntimeHandle> withPosition = store.Query(new QueryDescriptor([PositionTypeId], []));
        Assert.Equal(expected, withPosition.ToArray());
        for (int i = 0; i < withPosition.Count; i++)
        {
            RuntimeHandle handle = withPosition[i];
            Position position = store.Read<Position>(handle).Value;
            Assert.Equal((handle.Index * 3) + 7, position.X);
            Assert.Equal(handle.Index * 11, position.Y);
            Assert.True(store.IsAlive(handle));
        }
    }

    [Fact]
    public void ApplyStructuralChanges_LargeBatchUpdateAndDestroy_QueryAndValuesMatchExpected()
    {
        const int EntityCount = 1000;
        using SoaEntityStore store = new(StoreWorldEpoch);
        Assert.True(store.RegisterComponent<Position>(PositionTypeId).IsSuccess);
        StableId[] stableIds = BuildStableIds(EntityCount);
        using EntityCommandBuffer createBuffer = new();
        for (int i = 0; i < EntityCount; i++)
        {
            Assert.True(createBuffer.Create(stableIds[i]).IsSuccess);
            Assert.True(createBuffer.Set(stableIds[i], new Position { X = i * 2, Y = -i }).IsSuccess);
        }

        Assert.True(store.ApplyStructuralChanges(createBuffer).IsSuccess);

        using EntityCommandBuffer changeBuffer = new();
        bool[] destroyed = new bool[EntityCount];
        for (int i = 0; i < EntityCount; i++)
        {
            if (i % 5 == 0)
            {
                Assert.True(changeBuffer.Destroy(stableIds[i]).IsSuccess);
                destroyed[i] = true;
            }
            else if (i % 3 == 0)
            {
                Assert.True(changeBuffer.Set(stableIds[i], new Position { X = (i * 7) + 1, Y = i }).IsSuccess);
            }
        }

        Result<Unit> applied = store.ApplyStructuralChanges(changeBuffer);

        Assert.True(applied.IsSuccess);
        RuntimeHandle[] expected = BuildExpectedHandlesSorted(stableIds, destroyed);
        IReadOnlyList<RuntimeHandle> actual = store.Query(new QueryDescriptor([], []));
        Assert.Equal(expected, actual.ToArray());
        for (int i = 0; i < actual.Count; i++)
        {
            RuntimeHandle handle = actual[i];
            int sourceIndex = handle.Index;
            Position position = store.Read<Position>(handle).Value;
            bool updated = sourceIndex % 3 == 0;
            Assert.Equal(updated ? (sourceIndex * 7) + 1 : sourceIndex * 2, position.X);
            Assert.Equal(updated ? sourceIndex : -sourceIndex, position.Y);
        }

        for (int i = 0; i < EntityCount; i++)
        {
            if (destroyed[i])
            {
                RuntimeHandle staleHandle = RuntimeHandle.Create(i, 1, StoreWorldEpoch).Value;
                Assert.False(store.IsAlive(staleHandle));
            }
        }
    }

    private static StableId[] BuildStableIds(int count)
    {
        StableId[] ids = new StableId[count];
        for (int i = 0; i < count; i++)
        {
            ulong high = ((ulong)i * 2654435761UL) % 1000003UL;
            ids[i] = new StableId(high, (ulong)i + 1UL);
        }

        return ids;
    }

    private static RuntimeHandle[] BuildExpectedHandlesSorted(StableId[] stableIds, bool[]? excluded = null)
    {
        List<(StableId StableId, int EntityIndex)> ordered = new();
        for (int i = 0; i < stableIds.Length; i++)
        {
            if (excluded is not null && excluded[i])
            {
                continue;
            }

            ordered.Add((stableIds[i], i));
        }

        ordered.Sort(static (left, right) => left.StableId.CompareTo(right.StableId));
        RuntimeHandle[] handles = new RuntimeHandle[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            handles[i] = RuntimeHandle.Create(ordered[i].EntityIndex, 1, StoreWorldEpoch).Value;
        }

        return handles;
    }

    private struct Position : IComponentData
    {
        public int X;
        public int Y;
    }
}
