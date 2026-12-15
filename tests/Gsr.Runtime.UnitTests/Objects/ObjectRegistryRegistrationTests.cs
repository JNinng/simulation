using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Objects;
using Xunit;

namespace Gsr.Runtime.UnitTests.Objects;

public sealed class ObjectRegistryRegistrationTests
{
    private static readonly WorldId WorldA = new(10, 20);
    private static readonly WorldId WorldB = new(30, 40);
    private const ulong Epoch = 5;
    private const string OwnerModule = "gsr.test.module";

    [Fact]
    public void RegisterKind_ValidDescriptor_ReturnsSuccess()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);

        Result<Unit> result = registry.RegisterKind(Descriptor("gsr.entity"));

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void RegisterKind_NullDescriptor_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);

        Result<Unit> result = registry.RegisterKind(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RegisterKind_DefaultKindIdentifier_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        ObjectKindDescriptor descriptor = new(default, OwnerModule, false);

        Result<Unit> result = registry.RegisterKind(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RegisterKind_BlankOwnerModuleId_ReturnsInvalidArgument(string? ownerModuleId)
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        ObjectKindDescriptor descriptor = new(Kind("gsr.entity"), ownerModuleId!, false);

        Result<Unit> result = registry.RegisterKind(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RegisterKind_DuplicateKindSameOwner_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        registry.RegisterKind(Descriptor("gsr.entity", OwnerModule, false));

        Result<Unit> result = registry.RegisterKind(Descriptor("gsr.entity", OwnerModule, true));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void RegisterKind_DuplicateKindDifferentOwner_ReturnsOwnershipConflict()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        registry.RegisterKind(Descriptor("gsr.entity", "gsr.owner.a", false));

        Result<Unit> result = registry.RegisterKind(Descriptor("gsr.entity", "gsr.owner.b", false));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
    }

    [Fact]
    public void RegisterKind_OwnerModuleIdCaseDifference_ReturnsOwnershipConflict()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        registry.RegisterKind(Descriptor("gsr.entity", "gsr.owner", false));

        Result<Unit> result = registry.RegisterKind(Descriptor("gsr.entity", "GSR.OWNER", false));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
    }

    [Fact]
    public void RegisterKind_DifferentKinds_ReturnsSuccessForEach()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        registry.RegisterKind(Descriptor("gsr.entity"));

        Result<Unit> result = registry.RegisterKind(Descriptor("gsr.aggregate"));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_ValidReferenceAndHandle_ReturnsSuccess()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        RuntimeHandle handle = Handle(0, 1);

        Result<Unit> result = registry.Register(reference, handle);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_UnregisteredKind_ReturnsNotFound()
    {
        using ObjectRegistry registry = new(WorldA, Epoch);
        ObjectRef reference = Reference("gsr.unknown", 1, 1);
        RuntimeHandle handle = Handle(0, 1);

        Result<Unit> result = registry.Register(reference, handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateReference_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        registry.Register(reference, Handle(0, 1));

        Result<Unit> result = registry.Register(reference, Handle(1, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateStableIdWithDifferentKind_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity", "gsr.aggregate");
        registry.Register(Reference("gsr.entity", 1, 1), Handle(0, 1));

        Result<Unit> result = registry.Register(Reference("gsr.aggregate", 1, 1), Handle(1, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateHandleWithDifferentReference_ReturnsDuplicateIdentity()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        RuntimeHandle handle = Handle(0, 1);
        registry.Register(Reference("gsr.entity", 1, 1), handle);

        Result<Unit> result = registry.Register(Reference("gsr.entity", 1, 2), handle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_ReferenceFromDifferentWorld_ReturnsWrongWorld()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1, WorldB);

        Result<Unit> result = registry.Register(reference, Handle(0, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Register_StaleWorldEpochHandle_ReturnsStaleHandle()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);
        RuntimeHandle staleHandle = Handle(0, 1, Epoch + 1);

        Result<Unit> result = registry.Register(reference, staleHandle);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
    }

    [Fact]
    public void Register_DefaultReference_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");

        Result<Unit> result = registry.Register(default, Handle(0, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_DefaultHandle_ReturnsInvalidArgument()
    {
        using ObjectRegistry registry = CreateRegistryWithKind("gsr.entity");
        ObjectRef reference = Reference("gsr.entity", 1, 1);

        Result<Unit> result = registry.Register(reference, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    private static ObjectKindDescriptor Descriptor(
        string kind,
        string ownerModuleId = OwnerModule,
        bool isRequiredForRestore = false)
    {
        return new ObjectKindDescriptor(Kind(kind), ownerModuleId, isRequiredForRestore);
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
