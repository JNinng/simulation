using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Attributes.Contracts;
using Xunit;

namespace Gsr.Attributes.UnitTests.Definitions;

public sealed class AttributeContractTests
{
    [Theory]
    [InlineData(AttributeStage.Base, 0)]
    [InlineData(AttributeStage.PermanentAdd, 10)]
    [InlineData(AttributeStage.FlatAdd, 20)]
    [InlineData(AttributeStage.AdditivePercent, 30)]
    [InlineData(AttributeStage.Multiplicative, 40)]
    [InlineData(AttributeStage.Override, 50)]
    [InlineData(AttributeStage.Clamp, 60)]
    public void AttributeStage_DefinedValue_MatchesContractNumber(AttributeStage stage, int expectedValue)
    {
        Assert.Equal((byte)expectedValue, (byte)stage);
    }

    [Theory]
    [InlineData(StackingPolicy.Sum, 1)]
    [InlineData(StackingPolicy.HighestMagnitude, 2)]
    [InlineData(StackingPolicy.HighestValue, 3)]
    [InlineData(StackingPolicy.ReplaceByPriority, 4)]
    [InlineData(StackingPolicy.StackCapped, 5)]
    [InlineData(StackingPolicy.DiminishingReturns, 6)]
    [InlineData(StackingPolicy.Exclusive, 7)]
    public void StackingPolicy_DefinedValue_MatchesContractNumber(
        StackingPolicy policy,
        int expectedValue)
    {
        Assert.Equal((byte)expectedValue, (byte)policy);
    }

    [Theory]
    [InlineData("health")]
    [InlineData("combat.attack-power")]
    [InlineData("gsr.attribute.movement_speed")]
    [InlineData("m/s")]
    public void AttributeId_ValidToken_ReportsValidAndPreservesValue(string value)
    {
        AttributeId id = new(value);

        Assert.True(id.IsValid);
        Assert.Equal(value, id.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" health")]
    [InlineData("health ")]
    [InlineData("he alth")]
    [InlineData("health\t")]
    [InlineData("health\n")]
    public void AttributeId_InvalidToken_ReportsInvalid(string? value)
    {
        AttributeId id = new(value!);

        Assert.False(id.IsValid);
    }

    [Fact]
    public void AttributeId_CompareTo_UsesOrdinalOrderingAndEquality()
    {
        AttributeId[] ids =
        [
            new("a"),
            new("B"),
            new("b"),
            new("A"),
        ];

        Array.Sort(ids);

        Assert.Equal(new AttributeId("A"), ids[0]);
        Assert.Equal(new AttributeId("B"), ids[1]);
        Assert.Equal(new AttributeId("a"), ids[2]);
        Assert.Equal(new AttributeId("b"), ids[3]);
        Assert.Equal(0, new AttributeId("health").CompareTo(new AttributeId("health")));
    }

    [Fact]
    public void AttributeKey_Construct_PreservesTargetAndAttribute()
    {
        ObjectRef target = ObjectRef.Create(
            new WorldId(1, 2),
            ObjectKindId.Create("gsr.entity").Value,
            new StableId(3, 4)).Value;
        AttributeId attribute = new("combat.health");

        AttributeKey key = new(target, attribute);

        Assert.Equal(target, key.Target);
        Assert.Equal(attribute, key.Attribute);
    }

    [Fact]
    public void AttributeValue_Construct_PreservesFixedValueAndUnit()
    {
        Fixed64 value = Fixed64.FromInt64(42);

        AttributeValue result = new(value, "gsr.unit.point");

        Assert.Equal(value, result.Value);
        Assert.Equal("gsr.unit.point", result.UnitId);
    }

    [Fact]
    public void AttributeValue_DifferentUnitsSameRaw_AreNotEqual()
    {
        AttributeValue points = new(Fixed64.FromInt64(5), "gsr.unit.point");
        AttributeValue percent = new(Fixed64.FromInt64(5), "gsr.unit.percent");

        Assert.NotEqual(points, percent);
    }

    [Fact]
    public void AttributeDependencyNode_Construct_PreservesAttributeAndDependencies()
    {
        AttributeId attribute = new("combat.attack");
        IReadOnlyList<AttributeId> dependencies = [new AttributeId("base.attack")];

        AttributeDependencyNode node = new(attribute, dependencies);

        Assert.Equal(attribute, node.Attribute);
        Assert.Equal(dependencies, node.Dependencies);
    }
}
