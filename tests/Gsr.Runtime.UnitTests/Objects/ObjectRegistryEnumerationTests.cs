using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Objects;
using Xunit;

namespace Gsr.Runtime.UnitTests.Objects;

public sealed class ObjectRegistryEnumerationTests
{
    private static readonly WorldId WorldA = new(10, 20);
    private const ulong Epoch = 5;
    private const string OwnerModule = "gsr.test.module";

    [Fact]
    public void Enumerate_OutOfOrderRegistrations_ReturnsSortedByStableId()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        (ulong High, ulong Low)[] registrationOrder =
        [
            (1, 7),
            (0, 20),
            (1, 3),
            (0, 5),
            (2, 0),
            (0, 1),
        ];
        for (int index = 0; index < registrationOrder.Length; index++)
        {
            (ulong high, ulong low) = registrationOrder[index];
            registry.Register(Reference("gsr.entity", high, low), Handle(index, 1));
        }

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(Kind("gsr.entity"));

        StableId[] expected =
        [
            new(0, 1),
            new(0, 5),
            new(0, 20),
            new(1, 3),
            new(1, 7),
            new(2, 0),
        ];
        Assert.Equal(expected, results.Select(static resolution => resolution.Reference.Id).ToArray());
    }

    [Fact]
    public void Enumerate_MultipleKinds_ReturnsOnlyRequestedKind()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity", "gsr.aggregate");
        registry.Register(Reference("gsr.entity", 1, 2), Handle(0, 1));
        registry.Register(Reference("gsr.aggregate", 3, 1), Handle(1, 1));
        registry.Register(Reference("gsr.entity", 1, 1), Handle(2, 1));

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(Kind("gsr.entity"));

        ObjectRef[] expected =
        [
            Reference("gsr.entity", 1, 1),
            Reference("gsr.entity", 1, 2),
        ];
        Assert.Equal(expected, results.Select(static resolution => resolution.Reference).ToArray());
    }

    [Fact]
    public void Enumerate_UnknownKind_ReturnsEmpty()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        registry.Register(Reference("gsr.entity", 1, 1), Handle(0, 1));

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(Kind("gsr.unknown"));

        Assert.Empty(results);
    }

    [Fact]
    public void Enumerate_DefaultKindId_ReturnsEmpty()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        registry.Register(Reference("gsr.entity", 1, 1), Handle(0, 1));

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(default);

        Assert.Empty(results);
    }

    [Fact]
    public void Enumerate_WithRetiringObject_ReturnsEntriesWithLifeStates()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef firstReference = Reference("gsr.entity", 2, 2);
        ObjectRef secondReference = Reference("gsr.entity", 1, 1);
        RuntimeHandle firstHandle = Handle(0, 1);
        RuntimeHandle secondHandle = Handle(1, 1);
        registry.Register(firstReference, firstHandle);
        registry.Register(secondReference, secondHandle);
        registry.MarkRetiring(firstReference);

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(Kind("gsr.entity"));

        ObjectResolution[] expected =
        [
            new(secondReference, secondHandle, ObjectLifeState.Alive),
            new(firstReference, firstHandle, ObjectLifeState.Retiring),
        ];
        Assert.Equal(expected, results.ToArray());
    }

    [Fact]
    public void Enumerate_AfterUnregister_ExcludesUnregisteredObject()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef removedReference = Reference("gsr.entity", 1, 1);
        ObjectRef keptReference = Reference("gsr.entity", 1, 2);
        registry.Register(removedReference, Handle(0, 1));
        registry.Register(keptReference, Handle(1, 1));
        registry.MarkRetiring(removedReference);
        registry.Unregister(removedReference);

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(Kind("gsr.entity"));

        Assert.Equal(new[] { keptReference }, results.Select(static resolution => resolution.Reference).ToArray());
    }

    [Fact]
    public void Enumerate_ThenSafePointMutations_ReturnedSnapshotIsUnchanged()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef firstReference = Reference("gsr.entity", 1, 1);
        ObjectRef secondReference = Reference("gsr.entity", 1, 2);
        RuntimeHandle firstHandle = Handle(0, 1);
        RuntimeHandle secondHandle = Handle(1, 1);
        registry.Register(firstReference, firstHandle);
        registry.Register(secondReference, secondHandle);
        IReadOnlyList<ObjectResolution> snapshot = registry.Enumerate(Kind("gsr.entity"));

        registry.MarkRetiring(firstReference);
        registry.Unregister(firstReference);

        ObjectResolution[] expected =
        [
            new(firstReference, firstHandle, ObjectLifeState.Alive),
            new(secondReference, secondHandle, ObjectLifeState.Alive),
        ];
        Assert.Equal(expected, snapshot.ToArray());
    }

    [Fact]
    public void Enumerate_RegisteredKindWithoutObjects_ReturnsEmpty()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");

        IReadOnlyList<ObjectResolution> results = registry.Enumerate(Kind("gsr.entity"));

        Assert.Empty(results);
    }

    private static ObjectKindDescriptor Descriptor(string kind)
    {
        return new ObjectKindDescriptor(Kind(kind), OwnerModule, false);
    }

    private static ObjectKindId Kind(string value)
    {
        return ObjectKindId.Create(value).Value;
    }

    private static ObjectRef Reference(string kind, ulong high, ulong low)
    {
        return ObjectRef.Create(WorldA, Kind(kind), new StableId(high, low)).Value;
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
