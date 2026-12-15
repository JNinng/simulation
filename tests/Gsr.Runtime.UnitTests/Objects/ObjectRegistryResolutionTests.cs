using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Objects;
using Xunit;

namespace Gsr.Runtime.UnitTests.Objects;

public sealed class ObjectRegistryResolutionTests
{
    private static readonly WorldId WorldA = new(10, 20);
    private static readonly WorldId WorldB = new(30, 40);
    private const ulong Epoch = 5;
    private const string OwnerModule = "gsr.test.module";

    [Fact]
    public void Resolve_RegisteredReference_ReturnsAliveResolution()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        RuntimeHandle handle = Handle(4, 7);
        registry.Register(reference, handle);

        Result<ObjectResolution> result = registry.Resolve(reference);

        Assert.True(result.IsSuccess);
        Assert.Equal(new ObjectResolution(reference, handle, ObjectLifeState.Alive), result.Value);
    }

    [Fact]
    public void Resolve_RegisteredHandle_ReturnsAliveResolution()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        RuntimeHandle handle = Handle(4, 7);
        registry.Register(reference, handle);

        Result<ObjectResolution> result = registry.Resolve(handle);

        Assert.True(result.IsSuccess);
        Assert.Equal(new ObjectResolution(reference, handle, ObjectLifeState.Alive), result.Value);
    }

    [Fact]
    public void Resolve_UnregisteredReference_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);

        Result<ObjectResolution> result = registry.Resolve(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_ReferenceWithDifferentKind_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity", "gsr.aggregate");
        registry.Register(Reference("gsr.entity", 2, 3), Handle(0, 1));

        Result<ObjectResolution> result = registry.Resolve(Reference("gsr.aggregate", 2, 3));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_ReferenceFromDifferentWorld_ReturnsWrongWorld()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3, WorldB);

        Result<ObjectResolution> result = registry.Resolve(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Resolve_DefaultReference_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");

        Result<ObjectResolution> result = registry.Resolve(default(ObjectRef));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Resolve_UnknownHandle_ReturnsStaleHandle()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        RuntimeHandle handle = Handle(9, 1);

        Result<ObjectResolution> result = registry.Resolve(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Resolve_HandleWithDifferentWorldEpoch_ReturnsStaleHandle()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        registry.Register(Reference("gsr.entity", 2, 3), Handle(0, 1));
        RuntimeHandle wrongEpochHandle = Handle(0, 1, Epoch + 1);

        Result<ObjectResolution> result = registry.Resolve(wrongEpochHandle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Theory]
    [InlineData(1u, 2u)]
    [InlineData(2u, 1u)]
    public void Resolve_HandleWithMismatchedGeneration_ReturnsStaleHandle(
        uint registeredGeneration,
        uint resolvedGeneration)
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        registry.Register(Reference("gsr.entity", 2, 3), Handle(0, registeredGeneration));
        RuntimeHandle mismatchedHandle = Handle(0, resolvedGeneration);

        Result<ObjectResolution> result = registry.Resolve(mismatchedHandle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Resolve_DefaultHandle_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");

        Result<ObjectResolution> result = registry.Resolve(default(RuntimeHandle));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Resolve_RetiringReference_ReturnsObjectRetiring()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);

        Result<ObjectResolution> result = registry.Resolve(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ObjectRetiring, result.Error.Code);
    }

    [Fact]
    public void Resolve_RetiringHandle_ReturnsObjectRetiring()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        RuntimeHandle handle = Handle(0, 1);
        registry.Register(reference, handle);
        registry.MarkRetiring(reference);

        Result<ObjectResolution> result = registry.Resolve(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ObjectRetiring, result.Error.Code);
    }

    [Fact]
    public void Resolve_RetiringHandleWithMismatchedGeneration_ReturnsStaleHandle()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        registry.Register(reference, Handle(0, 2));
        registry.MarkRetiring(reference);
        RuntimeHandle staleHandle = Handle(0, 1);

        Result<ObjectResolution> result = registry.Resolve(staleHandle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Exists_RegisteredReference_ReturnsTrue()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        registry.Register(reference, Handle(0, 1));

        bool exists = registry.Exists(reference);

        Assert.True(exists);
    }

    [Fact]
    public void Exists_UnregisteredReference_ReturnsFalse()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);

        bool exists = registry.Exists(reference);

        Assert.False(exists);
    }

    [Fact]
    public void Exists_ReferenceFromDifferentWorld_ReturnsFalse()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3, WorldB);

        bool exists = registry.Exists(reference);

        Assert.False(exists);
    }

    [Fact]
    public void Exists_RetiringReference_ReturnsFalse()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 2, 3);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);

        bool exists = registry.Exists(reference);

        Assert.False(exists);
    }

    private static ObjectKindDescriptor Descriptor(string kind)
    {
        return new ObjectKindDescriptor(Kind(kind), OwnerModule, false);
    }

    private static ObjectKindId Kind(string value)
    {
        return ObjectKindId.Create(value).Value;
    }

    private static ObjectRef Reference(
        string kind,
        ulong high,
        ulong low,
        WorldId? world = null)
    {
        return ObjectRef.Create(world ?? WorldA, Kind(kind), new StableId(high, low)).Value;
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
