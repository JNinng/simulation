using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Objects;
using Xunit;

namespace Gsr.Runtime.UnitTests.Objects;

public sealed class ObjectRegistryContractTests
{
    [Fact]
    public void ObjectLifeState_Alive_HasContractValueOne()
    {
        Assert.Equal(1, (int)ObjectLifeState.Alive);
    }

    [Fact]
    public void ObjectLifeState_Retiring_HasContractValueTwo()
    {
        Assert.Equal(2, (int)ObjectLifeState.Retiring);
    }

    [Fact]
    public void ObjectKindDescriptor_Construction_PreservesAllFields()
    {
        ObjectKindId kindId = ObjectKindId.Create("gsr.entity").Value;

        ObjectKindDescriptor descriptor = new(kindId, "gsr.module", true);

        Assert.Equal(new ObjectKindDescriptor(kindId, "gsr.module", true), descriptor);
    }

    [Fact]
    public void ObjectResolution_Construction_PreservesAllFields()
    {
        WorldId world = new(1, 2);
        ObjectRef reference = ObjectRef.Create(
            world,
            ObjectKindId.Create("gsr.entity").Value,
            new StableId(3, 4)).Value;
        RuntimeHandle handle = RuntimeHandle.Create(5, 6, 7).Value;
        ObjectResolution resolution = new(reference, handle, ObjectLifeState.Retiring);

        Assert.Equal(new ObjectResolution(reference, handle, ObjectLifeState.Retiring), resolution);
    }

    [Fact]
    public void ObjectRegistry_EmptyWorldId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new ObjectRegistry(default, 1));
    }

    [Fact]
    public void ObjectRegistry_ZeroWorldEpoch_ThrowsArgumentOutOfRangeException()
    {
        WorldId world = new(1, 2);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ObjectRegistry(world, 0));
    }

    [Fact]
    public void ObjectRegistry_ValidArguments_ConstructsSuccessfully()
    {
        WorldId world = new(1, 2);

        using ObjectRegistry registry = new(world, 1);

        Assert.NotNull(registry);
    }

    [Fact]
    public void Dispose_RepeatedCalls_DoNotThrow()
    {
        WorldId world = new(1, 2);
        using ObjectRegistry registry = new(world, 1);

        Exception? exception = Record.Exception(() =>
        {
            registry.Dispose();
            registry.Dispose();
        });

        Assert.Null(exception);
    }

    [Fact]
    public void Resolve_AfterDispose_ThrowsObjectDisposedException()
    {
        WorldId world = new(1, 2);
        ObjectRegistry registry = new(world, 1);
        registry.Dispose();
        ObjectRef reference = ObjectRef.Create(
            world,
            ObjectKindId.Create("gsr.entity").Value,
            new StableId(3, 4)).Value;

        Assert.Throws<ObjectDisposedException>(() => registry.Resolve(reference));
    }
}
