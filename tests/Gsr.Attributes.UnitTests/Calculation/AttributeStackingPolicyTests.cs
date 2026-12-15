using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Xunit;
using static Gsr.Attributes.UnitTests.Calculation.CalculationTestSupport;

namespace Gsr.Attributes.UnitTests.Calculation;

public sealed class AttributeStackingPolicyTests
{
    private static (ModifierStore Store, AttributeCalculator Calculator) SingleGroupCalculator(
        StackingPolicy policy,
        Fixed64 defaultBase,
        int maximumStacks = 10,
        params ModifierRecord[] modifiers)
    {
        AttributeDefinition definition = Definition(
            "attr.power",
            [Group("g", policy, 0, maximumStacks)],
            minimum: Whole(-100),
            maximum: Whole(100),
            defaultBase: defaultBase);
        (AttributeRegistry registry, ModifierStore store) = CreateStore(definition, modifiers);
        return (store, new AttributeCalculator(registry, store));
    }

    [Fact]
    public void Calculate_SumPolicy_SumsAllActiveContributions()
    {
        ModifierRecord first = Modifier(id: Id(1), amount: Whole(2), groupId: "g");
        ModifierRecord second = Modifier(id: Id(2), amount: Whole(3), groupId: "g");
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.Sum,
            Whole(10),
            modifiers: [first, second]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(15), UnitId), result.Value.Value);
        Assert.Equal([true, true], result.Value.Explanation!.Contributions.Select(c => c.WasApplied));
        Assert.Equal(Whole(10), result.Value.Explanation.Contributions[0].BeforeValue);
        Assert.Equal(Whole(12), result.Value.Explanation.Contributions[0].AfterValue);
        Assert.Equal(Whole(12), result.Value.Explanation.Contributions[1].BeforeValue);
        Assert.Equal(Whole(15), result.Value.Explanation.Contributions[1].AfterValue);
        Assert.Contains(
            "Group g: stage=FlatAdd; policy=Sum; order=0; aggregate=21474836480.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_HighestMagnitudePolicy_SelectsLargestAbsoluteContribution()
    {
        ModifierRecord smaller = Modifier(id: Id(1), amount: Whole(3), groupId: "g");
        ModifierRecord largerMagnitude = Modifier(id: Id(2), amount: Whole(-5), groupId: "g");
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.HighestMagnitude,
            Fixed64.Zero,
            modifiers: [smaller, largerMagnitude]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(-5), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(3),
                Fixed64.Zero,
                Fixed64.Zero,
                false,
                "Rejected: HighestMagnitude loser; winner=1:2."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(-5),
                Fixed64.Zero,
                Whole(-5),
                true,
                "Applied: HighestMagnitude winner."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
        Assert.Contains(
            "Group g: stage=FlatAdd; policy=HighestMagnitude; order=0; aggregate=-21474836480.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_HighestMagnitudeTie_SelectsHigherPriority()
    {
        ModifierRecord lowerPriority = Modifier(
            id: Id(1),
            amount: Whole(5),
            groupId: "g",
            priority: 1);
        ModifierRecord higherPriority = Modifier(
            id: Id(2),
            amount: Whole(-5),
            groupId: "g",
            priority: 5);
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.HighestMagnitude,
            Fixed64.Zero,
            modifiers: [lowerPriority, higherPriority]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(-5), UnitId), result.Value.Value);
        Assert.True(result.Value.Explanation!.Contributions[0].WasApplied);
        Assert.Equal(Id(2), result.Value.Explanation.Contributions[0].Modifier);
        Assert.False(result.Value.Explanation.Contributions[1].WasApplied);
    }

    [Fact]
    public void Calculate_HighestValuePolicy_SelectsLargestSignedContribution()
    {
        ModifierRecord negative = Modifier(id: Id(1), amount: Whole(-5), groupId: "g");
        ModifierRecord positive = Modifier(id: Id(2), amount: Whole(3), groupId: "g");
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.HighestValue,
            Fixed64.Zero,
            modifiers: [negative, positive]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(3), UnitId), result.Value.Value);
        ModifierContribution[] contributions = result.Value.Explanation!.Contributions.ToArray();
        Assert.False(contributions[0].WasApplied);
        Assert.Equal("Rejected: HighestValue loser; winner=1:2.", contributions[0].Decision);
        Assert.True(contributions[1].WasApplied);
        Assert.Equal("Applied: HighestValue winner.", contributions[1].Decision);
    }

    [Fact]
    public void Calculate_HighestValuePolicyOnAdditivePercent_SelectsLargestPercent()
    {
        ModifierRecord smaller = Modifier(
            id: Id(1),
            operation: ModifierOperation.AdditivePercent,
            amount: Quarter,
            groupId: "g");
        ModifierRecord larger = Modifier(
            id: Id(2),
            operation: ModifierOperation.AdditivePercent,
            amount: HalfRatio,
            groupId: "g");
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.HighestValue,
            Whole(10),
            modifiers: [smaller, larger]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(15), UnitId), result.Value.Value);
        Assert.False(result.Value.Explanation!.Contributions[0].WasApplied);
        Assert.True(result.Value.Explanation.Contributions[1].WasApplied);
    }

    [Fact]
    public void Calculate_ReplaceByPriorityPolicy_SelectsHighestPriorityThenModifierId()
    {
        ModifierRecord lowPriority = Modifier(
            id: Id(1),
            amount: Whole(2),
            groupId: "g",
            priority: 1);
        ModifierRecord winner = Modifier(
            id: Id(2),
            amount: Whole(7),
            groupId: "g",
            priority: 5);
        ModifierRecord priorityTieLoser = Modifier(
            id: Id(3),
            amount: Whole(4),
            groupId: "g",
            priority: 5);
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.ReplaceByPriority,
            Fixed64.Zero,
            modifiers: [lowPriority, winner, priorityTieLoser]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(7), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(7),
                Fixed64.Zero,
                Whole(7),
                true,
                "Applied: ReplaceByPriority winner."),
            new ModifierContribution(
                Id(3),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(4),
                Whole(7),
                Whole(7),
                false,
                "Rejected: ReplaceByPriority loser; winner=1:2."),
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(2),
                Whole(7),
                Whole(7),
                false,
                "Rejected: ReplaceByPriority loser; winner=1:2."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
    }

    [Fact]
    public void Calculate_StackCappedPolicy_AppliesMaximumStacksInPriorityOrder()
    {
        ModifierRecord first = Modifier(
            id: Id(1),
            amount: Whole(2),
            groupId: "g",
            priority: 5);
        ModifierRecord second = Modifier(
            id: Id(2),
            amount: Whole(3),
            groupId: "g",
            priority: 4);
        ModifierRecord rejected = Modifier(
            id: Id(3),
            amount: Whole(4),
            groupId: "g",
            priority: 3);
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.StackCapped,
            Fixed64.Zero,
            maximumStacks: 2,
            modifiers: [first, second, rejected]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(5), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(2),
                Fixed64.Zero,
                Whole(2),
                true,
                "Applied: StackCapped; stack=1/2."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(3),
                Whole(2),
                Whole(5),
                true,
                "Applied: StackCapped; stack=2/2."),
            new ModifierContribution(
                Id(3),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(4),
                Whole(5),
                Whole(5),
                false,
                "Rejected: StackCapped limit exceeded; maximumStacks=2."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
        Assert.Contains(
            "NotApplied modifier 1:3 [FlatAdd]: Rejected: StackCapped limit exceeded; maximumStacks=2.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_DiminishingReturnsPolicy_AppliesHarmonicWeightsByPriorityRank()
    {
        ModifierRecord first = Modifier(
            id: Id(1),
            amount: Whole(8),
            groupId: "g",
            priority: 5);
        ModifierRecord second = Modifier(
            id: Id(2),
            amount: Whole(4),
            groupId: "g",
            priority: 4);
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.DiminishingReturns,
            Fixed64.Zero,
            modifiers: [second, first]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(8),
                Fixed64.Zero,
                Whole(8),
                true,
                "Applied: DiminishingReturns; rank=0; weight=1/1."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(4),
                Whole(8),
                Whole(10),
                true,
                "Applied: DiminishingReturns; rank=1; weight=1/2."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
        Assert.Contains(
            "Group g: stage=FlatAdd; policy=DiminishingReturns; order=0; aggregate=42949672960.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_DiminishingReturnsPolicyOnMultiplicative_AppliesWeightedFactorIncrements()
    {
        ModifierRecord first = Modifier(
            id: Id(1),
            operation: ModifierOperation.Multiplicative,
            amount: Whole(3),
            groupId: "g",
            priority: 2);
        ModifierRecord second = Modifier(
            id: Id(2),
            operation: ModifierOperation.Multiplicative,
            amount: Whole(3),
            groupId: "g",
            priority: 1);
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.DiminishingReturns,
            Whole(1),
            modifiers: [first, second]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(6), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.Multiplicative,
                "g",
                Whole(3),
                Whole(1),
                Whole(3),
                true,
                "Applied: DiminishingReturns; rank=0; weight=1/1."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.Multiplicative,
                "g",
                Whole(3),
                Whole(3),
                Whole(6),
                true,
                "Applied: DiminishingReturns; rank=1; weight=1/2."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
        Assert.Contains(
            "Group g: stage=Multiplicative; policy=DiminishingReturns; order=0; value=25769803776.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_ExclusivePolicy_AppliesOnlyHighestPriorityContribution()
    {
        ModifierRecord loser = Modifier(
            id: Id(1),
            amount: Whole(5),
            groupId: "g",
            priority: 1);
        ModifierRecord winner = Modifier(
            id: Id(2),
            amount: Whole(9),
            groupId: "g",
            priority: 3);
        (_, AttributeCalculator calculator) = SingleGroupCalculator(
            StackingPolicy.Exclusive,
            Fixed64.Zero,
            modifiers: [loser, winner]);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(9), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(9),
                Fixed64.Zero,
                Whole(9),
                true,
                "Applied: Exclusive winner."),
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.FlatAdd,
                "g",
                Whole(5),
                Whole(9),
                Whole(9),
                false,
                "Rejected: Exclusive conflict; winner=1:2."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
    }

    [Fact]
    public void Calculate_SameGroupOrder_GroupsAreOrderedByGroupIdOrdinal()
    {
        StackingGroupDefinition[] groups =
        [
            Group("b", StackingPolicy.Sum, 5),
            Group("a", StackingPolicy.Sum, 5),
        ];
        AttributeDefinition definition = Definition(
            "attr.power",
            groups,
            minimum: Fixed64.Zero,
            maximum: Whole(100),
            defaultBase: Whole(10));
        ModifierRecord modifierB = Modifier(
            id: Id(2),
            operation: ModifierOperation.AdditivePercent,
            amount: Quarter,
            groupId: "b");
        ModifierRecord modifierA = Modifier(
            id: Id(1),
            operation: ModifierOperation.AdditivePercent,
            amount: Eighth,
            groupId: "a");
        (_, _, AttributeCalculator calculator) =
            CreateCalculator(definition, modifierB, modifierA);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Raw(13 * Q + 3 * Q / 4), UnitId), result.Value.Value);
        ModifierContribution[] contributions = result.Value.Explanation!.Contributions.ToArray();
        Assert.Equal("a", contributions[0].StackingGroupId);
        Assert.Equal("b", contributions[1].StackingGroupId);
        Assert.Contains(
            "Group a: stage=AdditivePercent; policy=Sum; order=5; aggregate=536870912.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
        Assert.Contains(
            "Group b: stage=AdditivePercent; policy=Sum; order=5; aggregate=1073741824.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }
}
