using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Objects;
using Xunit;

namespace Gsr.Runtime.UnitTests.Objects;

public sealed class ObjectRegistryConcurrencyTests
{
    private static readonly WorldId WorldA = new(10, 20);
    private const ulong Epoch = 5;
    private const string OwnerModule = "gsr.test.module";
    private const string EntityKind = "gsr.entity";

    [Fact]
    public async Task ResolveConcurrentQueries_AllObjectsRegistered_ReturnsAliveResolutionsOnly()
    {
        using ObjectRegistry registry = CreateRegistryWithKind(EntityKind);
        const int objectCount = 64;
        const int workerCount = 8;
        const int roundsPerWorker = 100;
        ObjectRef[] references = new ObjectRef[objectCount];
        RuntimeHandle[] handles = new RuntimeHandle[objectCount];
        for (int index = 0; index < objectCount; index++)
        {
            references[index] = Reference((ulong)index + 1);
            handles[index] = Handle(index, 1);
            Result<Unit> registered = registry.Register(references[index], handles[index]);
            Assert.True(registered.IsSuccess);
        }

        ObjectKindId kindId = Kind(EntityKind);
        Task<bool>[] tasks = new Task<bool>[workerCount];
        for (int worker = 0; worker < workerCount; worker++)
        {
            int workerSeed = worker;
            tasks[worker] = Task.Run(() =>
            {
                for (int round = 0; round < roundsPerWorker; round++)
                {
                    int index = (workerSeed * 17 + round) % objectCount;
                    Result<ObjectResolution> byReference = registry.Resolve(references[index]);
                    if (!byReference.IsSuccess ||
                        byReference.Value != new ObjectResolution(
                            references[index],
                            handles[index],
                            ObjectLifeState.Alive))
                    {
                        return false;
                    }

                    Result<ObjectResolution> byHandle = registry.Resolve(handles[index]);
                    if (!byHandle.IsSuccess ||
                        byHandle.Value != new ObjectResolution(
                            references[index],
                            handles[index],
                            ObjectLifeState.Alive))
                    {
                        return false;
                    }

                    if (!registry.Exists(references[index]))
                    {
                        return false;
                    }

                    IReadOnlyList<ObjectResolution> enumerated = registry.Enumerate(kindId);
                    if (enumerated.Count != objectCount)
                    {
                        return false;
                    }

                    for (int entryIndex = 1; entryIndex < enumerated.Count; entryIndex++)
                    {
                        if (enumerated[entryIndex - 1].Reference.Id.CompareTo(
                                enumerated[entryIndex].Reference.Id) >= 0)
                        {
                            return false;
                        }
                    }
                }

                return true;
            });
        }

        bool[] results = await Task.WhenAll(tasks);

        Assert.All(results, static result => Assert.True(result));
    }

    [Fact]
    public async Task ConcurrentQueriesDuringSafePointWrites_ValidRegistrationLifecycle_RemainSortedAndConsistent()
    {
        using ObjectRegistry registry = CreateRegistryWithKind(EntityKind);
        const int baseCount = 16;
        const int writeCount = 100;
        const int readerCount = 4;
        const int roundsPerReader = 500;
        ObjectRef[] baseReferences = new ObjectRef[baseCount];
        for (int index = 0; index < baseCount; index++)
        {
            baseReferences[index] = Reference((ulong)index + 1);
            Result<Unit> registered = registry.Register(baseReferences[index], Handle(index, 1));
            Assert.True(registered.IsSuccess);
        }

        ObjectKindId kindId = Kind(EntityKind);
        using ManualResetEventSlim start = new(false);
        Task<bool> writer = Task.Run(() =>
        {
            start.Wait();
            for (int index = 0; index < writeCount; index++)
            {
                ObjectRef reference = ObjectRef.Create(
                    WorldA,
                    kindId,
                    new StableId(2, (ulong)index + 1)).Value;
                RuntimeHandle handle = Handle(1000 + index, 1);
                if (!registry.Register(reference, handle).IsSuccess)
                {
                    return false;
                }

                if (!registry.MarkRetiring(reference).IsSuccess)
                {
                    return false;
                }

                if (!registry.Unregister(reference).IsSuccess)
                {
                    return false;
                }
            }

            return true;
        });

        Task<bool>[] readers = new Task<bool>[readerCount];
        for (int reader = 0; reader < readerCount; reader++)
        {
            readers[reader] = Task.Run(() =>
            {
                start.Wait();
                for (int round = 0; round < roundsPerReader; round++)
                {
                    foreach (ObjectRef baseReference in baseReferences)
                    {
                        Result<ObjectResolution> resolved = registry.Resolve(baseReference);
                        if (!resolved.IsSuccess || resolved.Value.State != ObjectLifeState.Alive)
                        {
                            return false;
                        }

                        if (!registry.Exists(baseReference))
                        {
                            return false;
                        }
                    }

                    IReadOnlyList<ObjectResolution> enumerated = registry.Enumerate(kindId);
                    if (enumerated.Count < baseCount)
                    {
                        return false;
                    }

                    for (int entryIndex = 1; entryIndex < enumerated.Count; entryIndex++)
                    {
                        if (enumerated[entryIndex - 1].Reference.Id.CompareTo(
                                enumerated[entryIndex].Reference.Id) >= 0)
                        {
                            return false;
                        }
                    }

                    foreach (ObjectResolution resolution in enumerated)
                    {
                        if (resolution.Reference.Kind != kindId ||
                            resolution.State is not (ObjectLifeState.Alive or ObjectLifeState.Retiring))
                        {
                            return false;
                        }
                    }
                }

                return true;
            });
        }

        start.Set();
        Task<bool>[] allTasks = new Task<bool>[readers.Length + 1];
        allTasks[0] = writer;
        readers.CopyTo(allTasks, 1);
        bool[] results = await Task.WhenAll(allTasks);

        Assert.All(results, static result => Assert.True(result));
    }

    private static ObjectKindDescriptor Descriptor(string kind)
    {
        return new ObjectKindDescriptor(Kind(kind), OwnerModule, false);
    }

    private static ObjectKindId Kind(string value)
    {
        return ObjectKindId.Create(value).Value;
    }

    private static ObjectRef Reference(ulong low)
    {
        return ObjectRef.Create(WorldA, Kind(EntityKind), new StableId(1, low)).Value;
    }

    private static RuntimeHandle Handle(int index, uint generation, ulong epoch = Epoch)
    {
        return RuntimeHandle.Create(index, generation, epoch).Value;
    }

    private static ObjectRegistry CreateRegistryWithKind(params string[] kinds)
    {
        ObjectRegistry registry = new(WorldA, Epoch);
        foreach (string kind in kinds)
        {
            Result<Unit> result = registry.RegisterKind(Descriptor(kind));
            Assert.True(result.IsSuccess);
        }

        return registry;
    }
}
