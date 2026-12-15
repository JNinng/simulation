using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Xunit;
using static Gsr.Attributes.UnitTests.Calculation.CalculationTestSupport;

namespace Gsr.Attributes.UnitTests.Calculation;

public sealed class ModifierStoreTests
{
    [Fact]
    public void Add_ValidModifier_StoresRecordAndMarksTargetDirty()
    {
        AttributeDefinition definition = PowerDefinition();
        AttributeRegistry registry = Registry(definition);
        ModifierStore store = new(registry);
        ModifierRecord modifier = Modifier(amount: Whole(5));

        Result<Unit> result = store.Add(modifier);

        Assert.True(result.IsSuccess);
        Assert.Equal([modifier], store.GetFor(modifier.Target));
        ModifierSnapshot snapshot = store.GetSnapshot(modifier.Target).Value;
        Assert.Equal(1, snapshot.SourceVersion);
        Assert.True(snapshot.IsDirty);
        Assert.Equal([modifier.Target], store.GetDirtyKeys());
    }

    [Fact]
    public void Add_NullModifier_ReturnsInvalidArgument()
    {
        ModifierStore store = new(Registry(PowerDefinition()));

        Result<Unit> result = store.Add(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_EmptyModifierId_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(id: new ModifierId(default));

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_InvalidTargetObject_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(target: new AttributeKey(default, new AttributeId("attr.power")));

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_InvalidTargetAttribute_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(target: new AttributeKey(Target(), new AttributeId("")));

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_UndefinedOperation_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with { Operation = (ModifierOperation)99 };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" bad")]
    [InlineData("bad id")]
    public void Add_InvalidStackingGroupId_ReturnsValidationFailed(string? groupId)
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with { StackingGroupId = groupId! };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_UndeclaredStackingGroup_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(groupId: "missing");

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("missing", result.Error.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Add_NegativePriority_ReturnsValidationFailed(int priority)
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with { Priority = priority };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Add_NonPositiveVersion_ReturnsValidationFailed(long version)
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with { Version = version };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_EmptyCreationTimeDomain_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with
        {
            CreatedAt = new TimePoint(new TimeDomainId(""), 0),
        };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_ExpirationInDifferentTimeDomain_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with
        {
            ExpiresAt = new TimePoint(new TimeDomainId("other.domain"), 10),
        };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Add_ExpirationNotAfterCreation_ReturnsValidationFailed(long expiresUnits)
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier() with
        {
            ExpiresAt = new TimePoint(new TimeDomainId(DomainId), expiresUnits),
        };

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_NegativeMultiplicativeAmount_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(
            operation: ModifierOperation.Multiplicative,
            amount: Whole(-2),
            groupId: "mult");

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_InvalidSourceReference_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(source: default(ObjectRef));

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_InvalidSourceDefinitionReference_ReturnsValidationFailed()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        ModifierRecord modifier = Modifier(sourceDefinition: new DefinitionRef(default, default, ""));

        Result<Unit> result = store.Add(modifier);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_DuplicateIdenticalRecord_IsIdempotentWithoutVersionOrDirtyChange()
    {
        ModifierRecord modifier = Modifier(amount: Whole(5));
        (_, ModifierStore store) = CreateStore(PowerDefinition(), modifier);
        Assert.True(store.MarkComputed(modifier.Target, 1).IsSuccess);

        Result<Unit> result = store.Add(modifier);

        Assert.True(result.IsSuccess);
        Assert.Single(store.GetFor(modifier.Target));
        ModifierSnapshot snapshot = store.GetSnapshot(modifier.Target).Value;
        Assert.Equal(1, snapshot.SourceVersion);
        Assert.False(snapshot.IsDirty);
        Assert.Empty(store.GetDirtyKeys());
    }

    [Fact]
    public void Add_DuplicateIdDifferentContent_ReturnsDuplicateIdentityWithoutMutation()
    {
        ModifierRecord original = Modifier(id: Id(1), amount: Whole(5));
        (_, ModifierStore store) = CreateStore(PowerDefinition(), original);
        Assert.True(store.MarkComputed(original.Target, 1).IsSuccess);
        ModifierRecord conflicting = original with { Amount = Whole(7) };

        Result<Unit> result = store.Add(conflicting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal([original], store.GetFor(original.Target));
        ModifierSnapshot snapshot = store.GetSnapshot(original.Target).Value;
        Assert.Equal(1, snapshot.SourceVersion);
        Assert.False(snapshot.IsDirty);
    }

    [Fact]
    public void Remove_ExistingModifier_RemovesRecordAndPropagatesVersionAndDirty()
    {
        ModifierRecord modifier = Modifier(amount: Whole(5));
        (_, ModifierStore store) = CreateStore(PowerDefinition(), modifier);
        Assert.True(store.MarkComputed(modifier.Target, 1).IsSuccess);

        Result<Unit> result = store.Remove(modifier.Id);

        Assert.True(result.IsSuccess);
        Assert.Empty(store.GetFor(modifier.Target));
        ModifierSnapshot snapshot = store.GetSnapshot(modifier.Target).Value;
        Assert.Equal(2, snapshot.SourceVersion);
        Assert.True(snapshot.IsDirty);
        Assert.Equal([modifier.Target], store.GetDirtyKeys());
    }

    [Fact]
    public void Remove_UnknownModifier_IsIdempotentWithoutVersionOrDirtyChange()
    {
        AttributeKey key = Key("attr.power");
        ModifierStore store = new(Registry(PowerDefinition()));

        Result<Unit> result = store.Remove(Id(99));

        Assert.True(result.IsSuccess);
        ModifierSnapshot snapshot = store.GetSnapshot(key).Value;
        Assert.Equal(0, snapshot.SourceVersion);
        Assert.False(snapshot.IsDirty);
        Assert.Empty(store.GetDirtyKeys());
    }

    [Fact]
    public void Remove_AlreadyRemovedModifier_IsIdempotent()
    {
        ModifierRecord modifier = Modifier(amount: Whole(5));
        (_, ModifierStore store) = CreateStore(PowerDefinition(), modifier);
        Assert.True(store.Remove(modifier.Id).IsSuccess);
        Assert.True(store.MarkComputed(modifier.Target, 2).IsSuccess);

        Result<Unit> second = store.Remove(modifier.Id);

        Assert.True(second.IsSuccess);
        ModifierSnapshot snapshot = store.GetSnapshot(modifier.Target).Value;
        Assert.Equal(2, snapshot.SourceVersion);
        Assert.False(snapshot.IsDirty);
    }

    [Fact]
    public void Remove_EmptyModifierId_ReturnsInvalidArgument()
    {
        ModifierStore store = new(Registry(PowerDefinition()));

        Result<Unit> result = store.Remove(new ModifierId(default));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void GetFor_InsertionOrderVariants_ReturnsSameCanonicalStableOrder()
    {
        StackingGroupDefinition[] groups =
        [
            Group("flat", StackingPolicy.Sum, 0),
            Group("percent", StackingPolicy.Sum, 10),
            Group("mult", StackingPolicy.Sum, 20),
            Group("override", StackingPolicy.ReplaceByPriority, 30),
            Group("clamp", StackingPolicy.Sum, 40),
        ];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord flatLow = Modifier(
            id: Id(5),
            operation: ModifierOperation.FlatAdd,
            amount: Whole(1),
            groupId: "flat",
            priority: 1);
        ModifierRecord flatHigh = Modifier(
            id: Id(6),
            operation: ModifierOperation.FlatAdd,
            amount: Whole(2),
            groupId: "flat",
            priority: 9);
        ModifierRecord percent = Modifier(
            id: Id(4),
            operation: ModifierOperation.AdditivePercent,
            amount: Quarter,
            groupId: "percent");
        ModifierRecord mult = Modifier(
            id: Id(3),
            operation: ModifierOperation.Multiplicative,
            amount: Whole(2),
            groupId: "mult");
        ModifierRecord overrideModifier = Modifier(
            id: Id(2),
            operation: ModifierOperation.Override,
            amount: Whole(10),
            groupId: "override");
        ModifierRecord clamp = Modifier(
            id: Id(1),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(50),
            groupId: "clamp");
        ModifierRecord[] expected =
            [flatHigh, flatLow, percent, mult, overrideModifier, clamp];

        (_, ModifierStore first) = CreateStore(
            definition,
            clamp,
            percent,
            flatLow,
            overrideModifier,
            mult,
            flatHigh);
        (_, ModifierStore second) = CreateStore(
            definition,
            flatHigh,
            mult,
            clamp,
            flatLow,
            overrideModifier,
            percent);

        Assert.Equal(expected, first.GetFor(Key("attr.power")));
        Assert.Equal(expected, second.GetFor(Key("attr.power")));
    }

    [Fact]
    public void GetFor_ReturnedList_CannotBeMutated()
    {
        (_, ModifierStore store) = CreateStore(PowerDefinition(), Modifier(amount: Whole(5)));
        IReadOnlyList<ModifierRecord> result = store.GetFor(Key("attr.power"));

        Assert.Throws<NotSupportedException>(() =>
            ((IList<ModifierRecord>)result).Add(Modifier(id: Id(2), amount: Whole(1))));
    }

    [Fact]
    public void GetSnapshot_InvalidKey_ReturnsInvalidArgument()
    {
        ModifierStore store = new(Registry(PowerDefinition()));
        AttributeKey invalid = new(default, new AttributeId("attr.power"));

        Result<ModifierSnapshot> result = store.GetSnapshot(invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void MarkComputed_MatchingSourceVersion_ClearsDirtyFlag()
    {
        ModifierRecord modifier = Modifier(amount: Whole(5));
        (_, ModifierStore store) = CreateStore(PowerDefinition(), modifier);

        Result<Unit> result = store.MarkComputed(modifier.Target, 1);

        Assert.True(result.IsSuccess);
        ModifierSnapshot snapshot = store.GetSnapshot(modifier.Target).Value;
        Assert.False(snapshot.IsDirty);
        Assert.Empty(store.GetDirtyKeys());
        Assert.Equal([modifier], store.GetFor(modifier.Target));
    }

    [Fact]
    public void MarkComputed_StaleSourceVersion_ReturnsConcurrencyConflictAndKeepsDirty()
    {
        ModifierRecord modifier = Modifier(amount: Whole(5));
        (_, ModifierStore store) = CreateStore(PowerDefinition(), modifier);

        Result<Unit> result = store.MarkComputed(modifier.Target, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.True(store.GetSnapshot(modifier.Target).Value.IsDirty);
        Assert.Equal([modifier.Target], store.GetDirtyKeys());
    }

    [Fact]
    public void MarkComputed_InvalidKeyOrNegativeVersion_ReturnsInvalidArgument()
    {
        (_, ModifierStore store) = CreateStore(PowerDefinition(), Modifier(amount: Whole(5)));
        AttributeKey invalid = new(default, new AttributeId("attr.power"));

        Result<Unit> invalidKey = store.MarkComputed(invalid, 0);
        Result<Unit> negativeVersion = store.MarkComputed(Key("attr.power"), -1);

        Assert.Equal(ErrorCode.InvalidArgument, invalidKey.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, negativeVersion.Error.Code);
    }

    [Fact]
    public void Add_MinClampAboveExistingMaxClamp_ReturnsDomainRejectedWithoutMutation()
    {
        ModifierRecord maxClamp = Modifier(
            id: Id(1),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(20),
            groupId: "clamp");
        (_, ModifierStore store) = CreateStore(PowerDefinition(), maxClamp);
        Assert.True(store.MarkComputed(maxClamp.Target, 1).IsSuccess);
        ModifierRecord minClamp = Modifier(
            id: Id(2),
            operation: ModifierOperation.MinClamp,
            amount: Whole(30),
            groupId: "clamp");

        Result<Unit> result = store.Add(minClamp);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains("proposed effective minimum: 128849018880", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("proposed effective maximum: 85899345920", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal([maxClamp], store.GetFor(maxClamp.Target));
        ModifierSnapshot snapshot = store.GetSnapshot(maxClamp.Target).Value;
        Assert.Equal(1, snapshot.SourceVersion);
        Assert.False(snapshot.IsDirty);
    }

    [Fact]
    public void Add_MaxClampBelowExistingMinClamp_ReturnsDomainRejected()
    {
        ModifierRecord minClamp = Modifier(
            id: Id(1),
            operation: ModifierOperation.MinClamp,
            amount: Whole(30),
            groupId: "clamp");
        (_, ModifierStore store) = CreateStore(PowerDefinition(), minClamp);
        ModifierRecord maxClamp = Modifier(
            id: Id(2),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(20),
            groupId: "clamp");

        Result<Unit> result = store.Add(maxClamp);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal([minClamp], store.GetFor(minClamp.Target));
    }

    [Fact]
    public void Add_MinClampAboveDefinitionMaximum_ReturnsDomainRejected()
    {
        (_, ModifierStore store) = CreateStore(PowerDefinition());
        ModifierRecord minClamp = Modifier(
            operation: ModifierOperation.MinClamp,
            amount: Whole(120),
            groupId: "clamp");

        Result<Unit> result = store.Add(minClamp);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Empty(store.GetFor(minClamp.Target));
    }

    [Fact]
    public void Add_MaxClampBelowDefinitionMinimum_ReturnsDomainRejected()
    {
        AttributeDefinition definition = PowerDefinition(minimum: Whole(10), defaultBase: Whole(50));
        (_, ModifierStore store) = CreateStore(definition);
        ModifierRecord maxClamp = Modifier(
            operation: ModifierOperation.MaxClamp,
            amount: Whole(5),
            groupId: "clamp");

        Result<Unit> result = store.Add(maxClamp);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Empty(store.GetFor(maxClamp.Target));
    }

    [Fact]
    public void Add_ClampBoundsEqual_ReturnsSuccess()
    {
        ModifierRecord minClamp = Modifier(
            id: Id(1),
            operation: ModifierOperation.MinClamp,
            amount: Whole(50),
            groupId: "clamp");
        ModifierRecord maxClamp = Modifier(
            id: Id(2),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(50),
            groupId: "clamp");
        (_, ModifierStore store) = CreateStore(PowerDefinition(), minClamp);

        Result<Unit> result = store.Add(maxClamp);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, store.GetFor(minClamp.Target).Count);
    }
}
