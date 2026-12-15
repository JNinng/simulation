using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Objects;
using Xunit;

namespace Gsr.Runtime.UnitTests.Objects;

public sealed class ObjectRegistryLifecycleTests
{
    private static readonly WorldId WorldA = new(10, 20);
    private static readonly WorldId WorldB = new(30, 40);
    private const ulong Epoch = 5;
    private const string OwnerModule = "gsr.test.module";

    [Fact]
    public void MarkRetiring_AliveObject_ReturnsSuccess()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));

        Result<Unit> result = registry.MarkRetiring(reference);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void MarkRetiring_UnregisteredReference_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);

        Result<Unit> result = registry.MarkRetiring(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void MarkRetiring_ReferenceFromDifferentWorld_ReturnsWrongWorld()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1, WorldB);

        Result<Unit> result = registry.MarkRetiring(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void MarkRetiring_DefaultReference_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");

        Result<Unit> result = registry.MarkRetiring(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void MarkRetiring_AlreadyRetiringObject_ReturnsInvalidState()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);

        Result<Unit> result = registry.MarkRetiring(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void MarkRetiring_AfterUnregister_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<Unit> result = registry.MarkRetiring(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Unregister_AliveObject_ReturnsInvalidState()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));

        Result<Unit> result = registry.Unregister(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void Unregister_RetiringObject_ReturnsSuccess()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);

        Result<Unit> result = registry.Unregister(reference);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Unregister_UnregisteredReference_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);

        Result<Unit> result = registry.Unregister(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Unregister_AlreadyUnregisteredObject_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<Unit> result = registry.Unregister(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Unregister_ReferenceFromDifferentWorld_ReturnsWrongWorld()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1, WorldB);

        Result<Unit> result = registry.Unregister(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Unregister_DefaultReference_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");

        Result<Unit> result = registry.Unregister(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Resolve_UnregisteredReference_ReturnsNotFound()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<ObjectResolution> result = registry.Resolve(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_UnregisteredHandle_ReturnsStaleHandle()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        RuntimeHandle handle = Handle(0, 1);
        registry.Register(reference, handle);
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<ObjectResolution> result = registry.Resolve(handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Exists_AfterUnregister_ReturnsFalse()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        bool exists = registry.Exists(reference);

        Assert.False(exists);
    }

    [Fact]
    public void Register_AfterUnregisterSameReference_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<Unit> result = registry.Register(reference, Handle(1, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_AfterUnregisterSameStableIdDifferentKind_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity", "gsr.aggregate");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<Unit> result = registry.Register(Reference("gsr.aggregate", 1, 1), Handle(1, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_AfterUnregisterSameHandle_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        RuntimeHandle handle = Handle(0, 1);
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, handle);
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<Unit> result = registry.Register(Reference("gsr.entity", 1, 2), handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_AfterUnregisterNewGenerationSameIndex_ReturnsSuccess()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));
        registry.MarkRetiring(reference);
        registry.Unregister(reference);

        Result<Unit> result = registry.Register(Reference("gsr.entity", 1, 2), Handle(0, 2));

        Assert.True(result.IsSuccess);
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
