using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Xunit;
using static Gsr.Attributes.UnitTests.Calculation.CalculationTestSupport;

namespace Gsr.Attributes.UnitTests.Calculation;

public sealed class AttributeCalculatorSixStageTests
{
    private static AttributeDefinition GoldenDefinition()
    {
        StackingGroupDefinition[] groups =
        [
            Group("flat", StackingPolicy.Sum, 0),
            Group("percent.a", StackingPolicy.Sum, 10),
            Group("percent.b", StackingPolicy.Sum, 20),
            Group("mult.a", StackingPolicy.Sum, 30),
            Group("mult.b", StackingPolicy.Sum, 40),
            Group("override", StackingPolicy.ReplaceByPriority, 50),
            Group("clamp.min", StackingPolicy.Sum, 60),
            Group("clamp.max", StackingPolicy.Sum, 70),
        ];
        return PowerDefinition(groups, defaultBase: Whole(10));
    }

    [Fact]
    public void Calculate_SixStagePipeline_ProducesExactGoldenValuesContributionsAndDecisions()
    {
        ModifierRecord m1 = Modifier(id: Id(1), amount: Whole(5), groupId: "flat");
        ModifierRecord m2 = Modifier(id: Id(2), amount: Whole(3), groupId: "flat");
        ModifierRecord m3 = Modifier(
            id: Id(3),
            operation: ModifierOperation.AdditivePercent,
            amount: Quarter,
            groupId: "percent.a");
        ModifierRecord m4 = Modifier(
            id: Id(4),
            operation: ModifierOperation.AdditivePercent,
            amount: Eighth,
            groupId: "percent.a");
        ModifierRecord m5 = Modifier(
            id: Id(5),
            operation: ModifierOperation.AdditivePercent,
            amount: Raw(-(Q / 8)),
            groupId: "percent.b");
        ModifierRecord m6 = Modifier(
            id: Id(6),
            operation: ModifierOperation.Multiplicative,
            amount: Whole(2),
            groupId: "mult.a");
        ModifierRecord m7 = Modifier(
            id: Id(7),
            operation: ModifierOperation.Multiplicative,
            amount: Raw(3 * Q / 2),
            groupId: "mult.b");
        ModifierRecord m8 = Modifier(
            id: Id(8),
            operation: ModifierOperation.Override,
            amount: Whole(80),
            groupId: "override");
        ModifierRecord m9 = Modifier(
            id: Id(9),
            operation: ModifierOperation.MinClamp,
            amount: Whole(5),
            groupId: "clamp.min");
        ModifierRecord m10 = Modifier(
            id: Id(10),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(60),
            groupId: "clamp.max");
        (_, ModifierStore store, AttributeCalculator calculator) = CreateCalculator(
            GoldenDefinition(),
            m1,
            m2,
            m3,
            m4,
            m5,
            m6,
            m7,
            m8,
            m9,
            m10);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        AttributeCalculation calculation = result.Value;
        Assert.Equal(new AttributeValue(Whole(60), UnitId), calculation.Value);
        Assert.Equal(1, calculation.AttributeVersion);
        AttributeExplanation explanation = calculation.Explanation!;
        Assert.Equal(Whole(10), explanation.Base.Value);
        Assert.Equal(UnitId, explanation.Base.UnitId);
        Assert.Equal(calculation.Value, explanation.FinalValue);
        Assert.Equal(10, explanation.SourceVersion);
        Assert.Equal(1, explanation.ComputedVersion);
        Assert.False(explanation.WasCacheHit);

        ModifierContribution[] expectedContributions =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.FlatAdd,
                "flat",
                Whole(5),
                Whole(10),
                Whole(15),
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.FlatAdd,
                "flat",
                Whole(3),
                Whole(15),
                Whole(18),
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(3),
                null,
                null,
                AttributeStage.AdditivePercent,
                "percent.a",
                Quarter,
                Fixed64.Zero,
                Quarter,
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(4),
                null,
                null,
                AttributeStage.AdditivePercent,
                "percent.a",
                Eighth,
                Quarter,
                Raw(3 * Q / 8),
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(5),
                null,
                null,
                AttributeStage.AdditivePercent,
                "percent.b",
                Raw(-(Q / 8)),
                Raw(3 * Q / 8),
                Quarter,
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(6),
                null,
                null,
                AttributeStage.Multiplicative,
                "mult.a",
                Whole(2),
                Raw(22 * Q + Q / 2),
                Raw(45 * Q),
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(7),
                null,
                null,
                AttributeStage.Multiplicative,
                "mult.b",
                Raw(3 * Q / 2),
                Raw(45 * Q),
                Raw(67 * Q + Q / 2),
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(8),
                null,
                null,
                AttributeStage.Override,
                "override",
                Whole(80),
                Raw(67 * Q + Q / 2),
                Whole(80),
                true,
                "Applied: Override winner; priority=0."),
            new ModifierContribution(
                Id(9),
                null,
                null,
                AttributeStage.Clamp,
                "clamp.min",
                Whole(5),
                Whole(80),
                Whole(80),
                true,
                "Applied: MinClamp effectiveMin 0 -> 21474836480."),
            new ModifierContribution(
                Id(10),
                null,
                null,
                AttributeStage.Clamp,
                "clamp.max",
                Whole(60),
                Whole(80),
                Whole(60),
                true,
                "Applied: MaxClamp effectiveMax 429496729600 -> 257698037760."),
        ];
        Assert.Equal(expectedContributions, explanation.Contributions);

        string[] expectedDecisions =
        [
            "Stage Base: value=42949672960; unit=gsr.unit.point.",
            "Stage PermanentAdd: value=42949672960; source=none.",
            "Stage FlatAdd: 42949672960 -> 77309411328.",
            "Group flat: stage=FlatAdd; policy=Sum; order=0; aggregate=34359738368.",
            "Stage AdditivePercent: 77309411328 -> 96636764160; aggregate=1073741824.",
            "Group percent.a: stage=AdditivePercent; policy=Sum; order=10; aggregate=1610612736.",
            "Group percent.b: stage=AdditivePercent; policy=Sum; order=20; aggregate=-536870912.",
            "Stage Multiplicative: 96636764160 -> 289910292480.",
            "Group mult.a: stage=Multiplicative; policy=Sum; order=30; value=193273528320.",
            "Group mult.b: stage=Multiplicative; policy=Sum; order=40; value=289910292480.",
            "Stage Override: 289910292480 -> 343597383680; winner=1:8.",
            "Stage Clamp: 343597383680 -> 257698037760; effectiveMin=21474836480; " +
            "effectiveMax=257698037760.",
        ];
        Assert.Equal(expectedDecisions, explanation.Decisions);
        Assert.False(store.GetSnapshot(Key("attr.power")).Value.IsDirty);
        Assert.Empty(store.GetDirtyKeys());
    }

    [Fact]
    public void Calculate_NoModifiers_ProducesBaseAndPermanentAddStageTrace()
    {
        AttributeDefinition definition = Definition(defaultBase: Whole(10));
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), result.Value.Value);
        AttributeExplanation explanation = result.Value.Explanation!;
        Assert.Empty(explanation.Contributions);
        string[] expectedDecisions =
        [
            "Stage Base: value=42949672960; unit=gsr.unit.point.",
            "Stage PermanentAdd: value=42949672960; source=none.",
            "Stage FlatAdd: 42949672960 -> 42949672960.",
            "Stage AdditivePercent: 42949672960 -> 42949672960; aggregate=0.",
            "Stage Multiplicative: 42949672960 -> 42949672960.",
            "Stage Override: 42949672960 -> 42949672960; winner=none.",
            "Stage Clamp: 42949672960 -> 42949672960; effectiveMin=0; " +
            "effectiveMax=429496729600.",
        ];
        Assert.Equal(expectedDecisions, explanation.Decisions);
    }

    [Fact]
    public void Calculate_AdditivePercentGroups_AppliesGroupOrderAndReportsRunningAggregate()
    {
        StackingGroupDefinition[] groups =
        [
            Group("percent.b", StackingPolicy.Sum, 20),
            Group("percent.a", StackingPolicy.Sum, 10),
        ];
        AttributeDefinition definition = PowerDefinition(groups, defaultBase: Whole(10));
        ModifierRecord modifierB = Modifier(
            id: Id(2),
            operation: ModifierOperation.AdditivePercent,
            amount: Eighth,
            groupId: "percent.b");
        ModifierRecord modifierA = Modifier(
            id: Id(1),
            operation: ModifierOperation.AdditivePercent,
            amount: Quarter,
            groupId: "percent.a");
        (_, _, AttributeCalculator calculator) =
            CreateCalculator(definition, modifierB, modifierA);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Raw(13 * Q + 3 * Q / 4), UnitId), result.Value.Value);
        ModifierContribution[] expectedContributions =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.AdditivePercent,
                "percent.a",
                Quarter,
                Fixed64.Zero,
                Quarter,
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.AdditivePercent,
                "percent.b",
                Eighth,
                Quarter,
                Raw(3 * Q / 8),
                true,
                "Applied: Sum."),
        ];
        Assert.Equal(expectedContributions, result.Value.Explanation!.Contributions);
        string[] expectedDecisions =
        [
            "Stage Base: value=42949672960; unit=gsr.unit.point.",
            "Stage PermanentAdd: value=42949672960; source=none.",
            "Stage FlatAdd: 42949672960 -> 42949672960.",
            "Stage AdditivePercent: 42949672960 -> 59055800320; aggregate=1610612736.",
            "Group percent.a: stage=AdditivePercent; policy=Sum; order=10; aggregate=1073741824.",
            "Group percent.b: stage=AdditivePercent; policy=Sum; order=20; aggregate=536870912.",
            "Stage Multiplicative: 59055800320 -> 59055800320.",
            "Stage Override: 59055800320 -> 59055800320; winner=none.",
            "Stage Clamp: 59055800320 -> 59055800320; effectiveMin=0; " +
            "effectiveMax=429496729600.",
        ];
        Assert.Equal(expectedDecisions, result.Value.Explanation.Decisions);
    }

    [Fact]
    public void Calculate_NegativeFlatAddAndAdditivePercent_ProducesExpectedReducedValue()
    {
        StackingGroupDefinition[] groups =
        [
            Group("flat", StackingPolicy.Sum, 0),
            Group("percent", StackingPolicy.Sum, 10),
        ];
        AttributeDefinition definition = PowerDefinition(
            groups,
            minimum: Whole(-100),
            maximum: Whole(100),
            defaultBase: Whole(10));
        ModifierRecord flat = Modifier(id: Id(1), amount: Whole(-4), groupId: "flat");
        ModifierRecord percent = Modifier(
            id: Id(2),
            operation: ModifierOperation.AdditivePercent,
            amount: Raw(-(Q / 4)),
            groupId: "percent");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, flat, percent);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Raw(4 * Q + Q / 2), UnitId), result.Value.Value);
        Assert.Contains(
            "Stage AdditivePercent: 25769803776 -> 19327352832; aggregate=-1073741824.",
            result.Value.Explanation!.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_AdditivePercentAggregateBelowNegativeOne_ProducesNegativeValueClampedByMinimum()
    {
        StackingGroupDefinition[] groups = [Group("percent", StackingPolicy.Sum, 10)];
        AttributeDefinition definition = PowerDefinition(
            groups,
            minimum: Whole(-100),
            maximum: Whole(100),
            defaultBase: Whole(10));
        ModifierRecord percent = Modifier(
            operation: ModifierOperation.AdditivePercent,
            amount: Raw(-(3 * Q / 2)),
            groupId: "percent");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, percent);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(-5), UnitId), result.Value.Value);
        Assert.Contains(
            "Stage AdditivePercent: 42949672960 -> -21474836480; aggregate=-6442450944.",
            result.Value.Explanation!.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_OverrideHigherPriority_SelectsPriorityWinnerAndRejectsLoser()
    {
        StackingGroupDefinition[] groups = [Group("override", StackingPolicy.ReplaceByPriority, 0)];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord loser = Modifier(
            id: Id(1),
            operation: ModifierOperation.Override,
            amount: Whole(30),
            groupId: "override",
            priority: 2);
        ModifierRecord winner = Modifier(
            id: Id(2),
            operation: ModifierOperation.Override,
            amount: Whole(50),
            groupId: "override",
            priority: 5);
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, loser, winner);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(50), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.Override,
                "override",
                Whole(50),
                Fixed64.Zero,
                Whole(50),
                true,
                "Applied: Override winner; priority=5."),
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.Override,
                "override",
                Whole(30),
                Fixed64.Zero,
                Fixed64.Zero,
                false,
                "Rejected: Override loser; winner=1:2."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
        Assert.Contains(
            "Stage Override: 0 -> 214748364800; winner=1:2.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_OverrideEqualPriorityWithSources_SelectsSmallerSourceStableId()
    {
        StackingGroupDefinition[] groups = [Group("override", StackingPolicy.ReplaceByPriority, 0)];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord loser = Modifier(
            id: Id(1),
            operation: ModifierOperation.Override,
            amount: Whole(30),
            groupId: "override",
            priority: 5,
            source: Target(worldLow: 1, objectLow: 500));
        ModifierRecord winner = Modifier(
            id: Id(2),
            operation: ModifierOperation.Override,
            amount: Whole(50),
            groupId: "override",
            priority: 5,
            source: Target(worldLow: 1, objectLow: 400));
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, loser, winner);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(50), UnitId), result.Value.Value);
        Assert.Contains(
            "Stage Override: 0 -> 214748364800; winner=1:2.",
            result.Value.Explanation!.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_OverrideEqualPriorityWithNullSource_NonNullSourceWins()
    {
        StackingGroupDefinition[] groups = [Group("override", StackingPolicy.ReplaceByPriority, 0)];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord nullSource = Modifier(
            id: Id(1),
            operation: ModifierOperation.Override,
            amount: Whole(30),
            groupId: "override",
            priority: 5,
            source: null);
        ModifierRecord sourced = Modifier(
            id: Id(2),
            operation: ModifierOperation.Override,
            amount: Whole(50),
            groupId: "override",
            priority: 5,
            source: Target(objectLow: 400));
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, nullSource, sourced);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(50), UnitId), result.Value.Value);
        Assert.Contains(
            "Applied: Override winner; priority=5.",
            result.Value.Explanation!.Contributions[1].Decision,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Calculate_OverrideEqualPriorityWithNullSources_SelectsSmallestModifierId()
    {
        StackingGroupDefinition[] groups = [Group("override", StackingPolicy.ReplaceByPriority, 0)];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord smallerId = Modifier(
            id: Id(1),
            operation: ModifierOperation.Override,
            amount: Whole(30),
            groupId: "override",
            priority: 5);
        ModifierRecord largerId = Modifier(
            id: Id(2),
            operation: ModifierOperation.Override,
            amount: Whole(50),
            groupId: "override",
            priority: 5);
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, largerId, smallerId);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(30), UnitId), result.Value.Value);
        Assert.Contains(
            "Stage Override: 0 -> 128849018880; winner=1:1.",
            result.Value.Explanation!.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_OverrideInactiveHigherPriorityRecord_IsIgnoredAndRecordedNotApplied()
    {
        StackingGroupDefinition[] groups = [Group("override", StackingPolicy.ReplaceByPriority, 0)];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord inactive = Modifier(
            id: Id(1),
            operation: ModifierOperation.Override,
            amount: Whole(90),
            groupId: "override",
            priority: 9,
            isActive: false);
        ModifierRecord active = Modifier(
            id: Id(2),
            operation: ModifierOperation.Override,
            amount: Whole(40),
            groupId: "override",
            priority: 1);
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, inactive, active);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(40), UnitId), result.Value.Value);
        ModifierContribution inactiveContribution = result.Value.Explanation!.Contributions[0];
        Assert.Equal(Id(1), inactiveContribution.Modifier);
        Assert.False(inactiveContribution.WasApplied);
        Assert.Equal("Rejected: inactive.", inactiveContribution.Decision);
        Assert.Contains(
            "NotApplied modifier 1:1 [Override]: Rejected: inactive.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
        Assert.Contains(
            "Stage Override: 0 -> 171798691840; winner=1:2.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_ClampBounds_MergesMostRestrictiveBoundsAndRejectsDominatedContribution()
    {
        StackingGroupDefinition[] groups = [Group("clamp", StackingPolicy.Sum, 0)];
        AttributeDefinition definition = PowerDefinition(
            groups,
            minimum: Fixed64.Zero,
            maximum: Whole(100),
            defaultBase: Whole(5));
        ModifierRecord minHigh = Modifier(
            id: Id(1),
            operation: ModifierOperation.MinClamp,
            amount: Whole(20),
            groupId: "clamp",
            priority: 5);
        ModifierRecord minLow = Modifier(
            id: Id(2),
            operation: ModifierOperation.MinClamp,
            amount: Whole(10),
            groupId: "clamp",
            priority: 1);
        ModifierRecord maxClamp = Modifier(
            id: Id(3),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(80),
            groupId: "clamp",
            priority: 0);
        (_, _, AttributeCalculator calculator) =
            CreateCalculator(definition, minHigh, minLow, maxClamp);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(20), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(1),
                null,
                null,
                AttributeStage.Clamp,
                "clamp",
                Whole(20),
                Whole(5),
                Whole(20),
                true,
                "Applied: MinClamp effectiveMin 0 -> 85899345920."),
            new ModifierContribution(
                Id(2),
                null,
                null,
                AttributeStage.Clamp,
                "clamp",
                Whole(10),
                Whole(20),
                Whole(20),
                false,
                "Rejected: MinClamp dominated by effectiveMin=85899345920."),
            new ModifierContribution(
                Id(3),
                null,
                null,
                AttributeStage.Clamp,
                "clamp",
                Whole(80),
                Whole(20),
                Whole(20),
                true,
                "Applied: MaxClamp effectiveMax 429496729600 -> 343597383680."),
        ];
        Assert.Equal(expected, result.Value.Explanation!.Contributions);
        Assert.Contains(
            "Stage Clamp: 21474836480 -> 85899345920; effectiveMin=85899345920; " +
            "effectiveMax=343597383680.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
        Assert.Contains(
            "NotApplied modifier 1:2 [Clamp]: Rejected: MinClamp dominated by effectiveMin=85899345920.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_ClampDefinitionMinimumDominatesWeakerMinClamp_RecordsRejectedContribution()
    {
        StackingGroupDefinition[] groups = [Group("clamp", StackingPolicy.Sum, 0)];
        AttributeDefinition definition = PowerDefinition(
            groups,
            minimum: Whole(10),
            maximum: Whole(100),
            defaultBase: Whole(20));
        ModifierRecord minClamp = Modifier(
            operation: ModifierOperation.MinClamp,
            amount: Whole(5),
            groupId: "clamp");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, minClamp);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(20), UnitId), result.Value.Value);
        ModifierContribution contribution = Assert.Single(result.Value.Explanation!.Contributions);
        Assert.False(contribution.WasApplied);
        Assert.Equal(
            "Rejected: MinClamp dominated by effectiveMin=42949672960.",
            contribution.Decision);
        Assert.Contains(
            "Stage Clamp: 85899345920 -> 85899345920; effectiveMin=42949672960; " +
            "effectiveMax=429496729600.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_ValueAboveMaxClamp_ClampsToEffectiveMaximum()
    {
        StackingGroupDefinition[] groups = [Group("clamp", StackingPolicy.Sum, 0)];
        AttributeDefinition definition = PowerDefinition(
            groups,
            defaultBase: Whole(95));
        ModifierRecord maxClamp = Modifier(
            operation: ModifierOperation.MaxClamp,
            amount: Whole(80),
            groupId: "clamp");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, maxClamp);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(80), UnitId), result.Value.Value);
        ModifierContribution contribution = Assert.Single(result.Value.Explanation!.Contributions);
        Assert.True(contribution.WasApplied);
        Assert.Equal(Whole(95), contribution.BeforeValue);
        Assert.Equal(Whole(80), contribution.AfterValue);
        Assert.Equal(
            "Applied: MaxClamp effectiveMax 429496729600 -> 343597383680.",
            contribution.Decision);
    }

    [Fact]
    public void Calculate_ConflictingClampContributionsFromStore_RejectsLaterContributionAndRecordsDiagnostic()
    {
        StackingGroupDefinition[] groups = [Group("clamp", StackingPolicy.Sum, 0)];
        AttributeDefinition definition = PowerDefinition(
            groups,
            minimum: Fixed64.Zero,
            maximum: Whole(100),
            defaultBase: Whole(50));
        AttributeKey key = Key("attr.power");
        ModifierRecord minClamp = Modifier(
            id: Id(1),
            target: key,
            operation: ModifierOperation.MinClamp,
            amount: Whole(30),
            groupId: "clamp",
            priority: 5);
        ModifierRecord maxClamp = Modifier(
            id: Id(2),
            target: key,
            operation: ModifierOperation.MaxClamp,
            amount: Whole(20),
            groupId: "clamp",
            priority: 5);
        FakeRegistry registry = new(definition);
        FakeVersionedStore store = new(key, [minClamp, maxClamp]);
        AttributeCalculator calculator = new(registry, store);

        Result<AttributeCalculation> result = calculator.Calculate(key, true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(50), UnitId), result.Value.Value);
        ModifierContribution conflict = result.Value.Explanation!.Contributions[1];
        Assert.Equal(Id(2), conflict.Modifier);
        Assert.False(conflict.WasApplied);
        Assert.Equal(
            "Rejected: MaxClamp conflict; proposed effectiveMax=85899345920 is below " +
            "effectiveMin=128849018880.",
            conflict.Decision);
        Assert.Contains(
            "Clamp conflict rejected: modifier=1:2; proposedEffectiveMax=85899345920; " +
            "effectiveMin=128849018880.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
        Assert.Contains(
            "Stage Clamp: 214748364800 -> 214748364800; effectiveMin=128849018880; " +
            "effectiveMax=429496729600.",
            result.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void Calculate_ExtremeFixed64Boundary_ReturnsExactLongRangeValue()
    {
        StackingGroupDefinition[] groups = [Group("flat", StackingPolicy.Sum, 0)];
        AttributeDefinition definition = PowerDefinition(
            groups,
            minimum: Fixed64.FromRaw(long.MinValue),
            maximum: Fixed64.FromRaw(long.MaxValue),
            defaultBase: Fixed64.Zero);
        ModifierRecord flat = Modifier(
            operation: ModifierOperation.FlatAdd,
            amount: Fixed64.FromRaw(long.MaxValue),
            groupId: "flat");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, flat);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(long.MaxValue, result.Value.Value.Value.Raw);
        Assert.Equal(new AttributeValue(Fixed64.FromRaw(long.MaxValue), UnitId), result.Value.Explanation!.FinalValue);
    }

    [Fact]
    public void Calculate_TimePointExpirationMetadata_DoesNotUseWallClock()
    {
        StackingGroupDefinition[] groups = [Group("flat", StackingPolicy.Sum, 0)];
        AttributeDefinition definition = PowerDefinition(groups);
        ModifierRecord modifier = Modifier(
            operation: ModifierOperation.FlatAdd,
            amount: Whole(7),
            groupId: "flat",
            expiresAt: new TimePoint(new TimeDomainId(DomainId), 100));
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, modifier);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(7), UnitId), result.Value.Value);
        Assert.True(Assert.Single(result.Value.Explanation!.Contributions).WasApplied);
    }
}
