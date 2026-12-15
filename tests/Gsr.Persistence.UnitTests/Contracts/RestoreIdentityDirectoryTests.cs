using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Persistence.Contracts;
using Xunit;

namespace Gsr.Persistence.UnitTests.Contracts;

public sealed class RestoreIdentityDirectoryTests
{
    private static readonly WorldId World = new(10, 20);
    private static readonly WorldId OtherWorld = new(30, 40);
    private static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.entity").Value;
    private static readonly ObjectKindId AggregateKind = ObjectKindId.Create("gsr.aggregate").Value;

    [Fact]
    public void RestoreStoreId_Construct_PreservesValue()
    {
        RestoreStoreId store = new("gsr.store.entities");

        Assert.Equal("gsr.store.entities", store.Value);
    }

    [Fact]
    public void RestoreLocator_Construct_PreservesFields()
    {
        RestoreLocator locator = new(EntityKind, new RestoreStoreId("gsr.store.entities"), new StableId(3, 4));

        Assert.Equal(EntityKind, locator.Kind);
        Assert.Equal(new RestoreStoreId("gsr.store.entities"), locator.Store);
        Assert.Equal(new StableId(3, 4), locator.OwnerRecordId);
    }

    [Fact]
    public void RestoreIdentityDirectory_ImplementsContract()
    {
        RestoreIdentityDirectory directory = new(World);

        Assert.IsAssignableFrom<IRestoreIdentityDirectory>(directory);
    }

    [Fact]
    public void RestoreIdentityDirectory_Constructor_EmptyWorld_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new RestoreIdentityDirectory(default));
    }

    [Fact]
    public void Add_ValidReferenceAndLocator_ReturnsSuccess()
    {
        RestoreIdentityDirectory directory = new(World);

        Result<Unit> result = directory.Add(Reference(1), Locator(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Add_ValidReferenceAndLocator_ContainsReturnsTrue()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef reference = Reference(1);
        directory.Add(reference, Locator(1));

        bool contains = directory.Contains(reference);

        Assert.True(contains);
    }

    [Fact]
    public void Add_ValidReferenceAndLocator_FindReturnsSameLocator()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef reference = Reference(1);
        RestoreLocator locator = Locator(1);
        directory.Add(reference, locator);

        Result<RestoreLocator> found = directory.Find(reference);

        Assert.True(found.IsSuccess);
        Assert.Equal(locator, found.Value);
    }

    [Fact]
    public void Add_SharedOwnerRecordDifferentKinds_ReturnsSuccess()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef entityReference = Reference(1, kind: EntityKind);
        ObjectRef aggregateReference = Reference(1, kind: AggregateKind);
        RestoreLocator entityLocator = new(EntityKind, new RestoreStoreId("gsr.store"), new StableId(1, 1));
        RestoreLocator aggregateLocator = new(AggregateKind, new RestoreStoreId("gsr.store"), new StableId(1, 1));
        directory.Add(entityReference, entityLocator);

        Result<Unit> result = directory.Add(aggregateReference, aggregateLocator);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Add_DefaultReference_ReturnsInvalidArgument()
    {
        RestoreIdentityDirectory directory = new(World);

        Result<Unit> result = directory.Add(default, Locator(1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_ReferenceFromOtherWorld_ReturnsWrongWorld()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef reference = Reference(1, world: OtherWorld);

        Result<Unit> result = directory.Add(reference, Locator(1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Add_DefaultLocator_ReturnsInvalidArgument()
    {
        RestoreIdentityDirectory directory = new(World);

        Result<Unit> result = directory.Add(Reference(1), default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Add_BlankStoreId_ReturnsInvalidArgument(string? storeId)
    {
        RestoreIdentityDirectory directory = new(World);
        RestoreLocator locator = Locator(1) with { Store = new RestoreStoreId(storeId!) };

        Result<Unit> result = directory.Add(Reference(1), locator);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_DefaultLocatorKind_ReturnsInvalidArgument()
    {
        RestoreIdentityDirectory directory = new(World);
        RestoreLocator locator = Locator(1) with { Kind = default };

        Result<Unit> result = directory.Add(Reference(1), locator);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_DefaultOwnerRecordId_ReturnsInvalidArgument()
    {
        RestoreIdentityDirectory directory = new(World);
        RestoreLocator locator = Locator(1) with { OwnerRecordId = default };

        Result<Unit> result = directory.Add(Reference(1), locator);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_LocatorKindMismatch_ReturnsValidationFailed()
    {
        RestoreIdentityDirectory directory = new(World);
        RestoreLocator locator = Locator(1) with { Kind = AggregateKind };

        Result<Unit> result = directory.Add(Reference(1), locator);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_DuplicateReferenceSameLocator_ReturnsDuplicateIdentity()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef reference = Reference(1);
        RestoreLocator locator = Locator(1);
        directory.Add(reference, locator);

        Result<Unit> result = directory.Add(reference, locator);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Add_DuplicateReferenceDifferentLocator_ReturnsDuplicateIdentity()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef reference = Reference(1);
        directory.Add(reference, Locator(1));

        Result<Unit> result = directory.Add(reference, Locator(1) with { OwnerRecordId = new StableId(9, 9) });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Add_DuplicateLocatorDifferentReference_ReturnsOwnershipConflict()
    {
        RestoreIdentityDirectory directory = new(World);
        RestoreLocator locator = Locator(1);
        directory.Add(Reference(1), locator);

        Result<Unit> result = directory.Add(Reference(2), locator);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
    }

    [Fact]
    public void Add_DuplicateLocatorDifferentReference_KeepsOriginalMapping()
    {
        RestoreIdentityDirectory directory = new(World);
        ObjectRef originalReference = Reference(1);
        ObjectRef conflictingReference = Reference(2);
        RestoreLocator locator = Locator(1);
        directory.Add(originalReference, locator);
        directory.Add(conflictingReference, locator);

        Result<RestoreLocator> found = directory.Find(originalReference);
        bool conflictingContains = directory.Contains(conflictingReference);

        Assert.True(found.IsSuccess);
        Assert.Equal(locator, found.Value);
        Assert.False(conflictingContains);
    }

    [Fact]
    public void Find_UnknownReference_ReturnsNotFound()
    {
        RestoreIdentityDirectory directory = new(World);

        Result<RestoreLocator> result = directory.Find(Reference(1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Find_DefaultReference_ReturnsInvalidArgument()
    {
        RestoreIdentityDirectory directory = new(World);

        Result<RestoreLocator> result = directory.Find(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Find_ReferenceFromOtherWorld_ReturnsWrongWorld()
    {
        RestoreIdentityDirectory directory = new(World);

        Result<RestoreLocator> result = directory.Find(Reference(1, world: OtherWorld));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
    }

    [Fact]
    public void Contains_UnknownReference_ReturnsFalse()
    {
        RestoreIdentityDirectory directory = new(World);

        bool contains = directory.Contains(Reference(1));

        Assert.False(contains);
    }

    [Fact]
    public void Contains_DefaultReference_ReturnsFalse()
    {
        RestoreIdentityDirectory directory = new(World);

        bool contains = directory.Contains(default);

        Assert.False(contains);
    }

    [Fact]
    public void Contains_ReferenceFromOtherWorld_ReturnsFalse()
    {
        RestoreIdentityDirectory directory = new(World);

        bool contains = directory.Contains(Reference(1, world: OtherWorld));

        Assert.False(contains);
    }

    private static ObjectRef Reference(ulong id, WorldId? world = null, ObjectKindId? kind = null)
    {
        return ObjectRef.Create(world ?? World, kind ?? EntityKind, new StableId(1, id)).Value;
    }

    private static RestoreLocator Locator(ulong ownerRecordId)
    {
        return new RestoreLocator(EntityKind, new RestoreStoreId("gsr.store.entities"), new StableId(2, ownerRecordId));
    }
}
