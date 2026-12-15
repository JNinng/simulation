using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Xunit;
using static Gsr.Attributes.UnitTests.Calculation.CalculationTestSupport;

namespace Gsr.Attributes.UnitTests.Calculation;

public sealed class AttributeCacheAndFailureTests
{
    private static AttributeDefinition FlatDefinition(
        string id = "attr.power",
        Fixed64? minimum = null,
        Fixed64? maximum = null,
        Fixed64? defaultBase = null,
        IReadOnlyList<AttributeId>? dependencies = null)
        => Definition(
            id,
            [Group("flat", StackingPolicy.Sum, 0)],
            minimum: minimum ?? Whole(-100),
            maximum: maximum ?? Whole(100),
            defaultBase: defaultBase ?? Whole(10),
            dependencies: dependencies);

    [Fact]
    public void Calculate_FirstCallWithoutExplanation_ReturnsNullExplanationAndCachesForLaterHit()
    {
        AttributeDefinition definition = FlatDefinition();
        (_, ModifierStore store, AttributeCalculator calculator) = CreateCalculator(definition);
        AttributeKey key = Key("attr.power");

        Result<AttributeCalculation> first = calculator.Calculate(key, false);
        Result<AttributeCalculation> second = calculator.Calculate(key, true);

        Assert.True(first.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), first.Value.Value);
        Assert.Equal(1, first.Value.AttributeVersion);
        Assert.Null(first.Value.Explanation);
        Assert.False(store.GetSnapshot(key).Value.IsDirty);
        Assert.True(second.IsSuccess);
        AttributeExplanation explanation = second.Value.Explanation!;
        Assert.True(explanation.WasCacheHit);
        Assert.Equal(0, explanation.SourceVersion);
        Assert.Equal(1, explanation.ComputedVersion);
        Assert.Equal(second.Value.AttributeVersion, explanation.ComputedVersion);
        Assert.Empty(explanation.Contributions);
    }

    [Fact]
    public void Calculate_SecondCallWithSameSource_ReturnsCacheHitAndEquivalentExplanation()
    {
        AttributeDefinition definition = FlatDefinition();
        ModifierRecord modifier = Modifier(amount: Whole(5), groupId: "flat");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, modifier);
        AttributeKey key = Key("attr.power");

        Result<AttributeCalculation> first = calculator.Calculate(key, true);
        Result<AttributeCalculation> second = calculator.Calculate(key, true);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        AttributeExplanation firstExplanation = first.Value.Explanation!;
        AttributeExplanation secondExplanation = second.Value.Explanation!;
        Assert.False(firstExplanation.WasCacheHit);
        Assert.True(secondExplanation.WasCacheHit);
        Assert.Equal(firstExplanation with { WasCacheHit = true }, secondExplanation);
        Assert.Equal(new AttributeValue(Whole(15), UnitId), second.Value.Value);
        Assert.Equal(1, second.Value.AttributeVersion);
        Assert.Equal(1, secondExplanation.SourceVersion);
        Assert.Equal(1, secondExplanation.ComputedVersion);
    }

    [Fact]
    public void Calculate_AddModifier_InvalidatesCacheAndIncrementsSourceAndComputedVersions()
    {
        AttributeDefinition definition = FlatDefinition();
        (_, ModifierStore store, AttributeCalculator calculator) = CreateCalculator(definition);
        AttributeKey key = Key("attr.power");
        Assert.True(calculator.Calculate(key, true).IsSuccess);
        ModifierRecord modifier = Modifier(amount: Whole(5), groupId: "flat");
        Assert.True(store.Add(modifier).IsSuccess);

        Result<AttributeCalculation> afterAdd = calculator.Calculate(key, true);

        Assert.True(afterAdd.IsSuccess);
        AttributeCalculation calculation = afterAdd.Value;
        Assert.Equal(new AttributeValue(Whole(15), UnitId), calculation.Value);
        Assert.Equal(2, calculation.AttributeVersion);
        Assert.False(calculation.Explanation!.WasCacheHit);
        Assert.Equal(1, calculation.Explanation.SourceVersion);
        Assert.Equal(2, calculation.Explanation.ComputedVersion);
        Assert.Single(calculation.Explanation.Contributions);
        Assert.Equal(modifier, store.GetFor(key)[0]);
        Assert.False(store.GetSnapshot(key).Value.IsDirty);
    }

    [Fact]
    public void Calculate_RemoveModifier_InvalidatesCacheAndIncrementsVersions()
    {
        AttributeDefinition definition = FlatDefinition();
        ModifierRecord modifier = Modifier(amount: Whole(5), groupId: "flat");
        (_, ModifierStore store, AttributeCalculator calculator) = CreateCalculator(definition, modifier);
        AttributeKey key = Key("attr.power");
        Assert.True(calculator.Calculate(key, true).IsSuccess);
        Assert.True(store.Remove(modifier.Id).IsSuccess);

        Result<AttributeCalculation> afterRemove = calculator.Calculate(key, true);

        Assert.True(afterRemove.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), afterRemove.Value.Value);
        Assert.Equal(2, afterRemove.Value.AttributeVersion);
        Assert.False(afterRemove.Value.Explanation!.WasCacheHit);
        Assert.Equal(2, afterRemove.Value.Explanation.SourceVersion);
        Assert.Equal(2, afterRemove.Value.Explanation.ComputedVersion);
        Assert.Empty(afterRemove.Value.Explanation.Contributions);
    }

    [Fact]
    public void Calculate_AfterIdempotentDuplicateAdd_RemainsCacheHitWithUnchangedSourceVersion()
    {
        AttributeDefinition definition = FlatDefinition();
        ModifierRecord modifier = Modifier(amount: Whole(5), groupId: "flat");
        (_, ModifierStore store, AttributeCalculator calculator) = CreateCalculator(definition, modifier);
        AttributeKey key = Key("attr.power");
        Assert.True(calculator.Calculate(key, true).IsSuccess);
        Assert.True(store.Add(modifier).IsSuccess);

        Result<AttributeCalculation> repeated = calculator.Calculate(key, true);

        Assert.True(repeated.IsSuccess);
        Assert.True(repeated.Value.Explanation!.WasCacheHit);
        Assert.Equal(1, repeated.Value.Explanation.SourceVersion);
        Assert.Equal(1, repeated.Value.AttributeVersion);
        Assert.Equal(1, repeated.Value.Explanation.ComputedVersion);
        Assert.Equal(new AttributeValue(Whole(15), UnitId), repeated.Value.Value);
    }

    [Fact]
    public void Calculate_IncludeExplanationFalseOnCacheHit_ReturnsNullExplanation()
    {
        AttributeDefinition definition = FlatDefinition();
        ModifierRecord modifier = Modifier(amount: Whole(5), groupId: "flat");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, modifier);
        AttributeKey key = Key("attr.power");
        Assert.True(calculator.Calculate(key, true).IsSuccess);

        Result<AttributeCalculation> result = calculator.Calculate(key, false);

        Assert.True(result.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(15), UnitId), result.Value.Value);
        Assert.Equal(1, result.Value.AttributeVersion);
        Assert.Null(result.Value.Explanation);
    }

    [Fact]
    public void Calculate_DifferentKeys_MaintainIndependentCachesAndVersions()
    {
        AttributeDefinition definitionA = FlatDefinition("attr.a");
        AttributeDefinition definitionB = FlatDefinition("attr.b");
        AttributeRegistry registry = Registry(definitionA, definitionB);
        ModifierStore store = new(registry);
        AttributeKey keyA = Key("attr.a");
        AttributeKey keyB = Key("attr.b");
        Assert.True(store.Add(Modifier(
            id: Id(1),
            target: keyA,
            amount: Whole(2),
            groupId: "flat")).IsSuccess);
        AttributeCalculator calculator = new(registry, store);
        Assert.True(calculator.Calculate(keyA, true).IsSuccess);
        Assert.True(calculator.Calculate(keyB, true).IsSuccess);
        Assert.True(store.Add(Modifier(
            id: Id(2),
            target: keyA,
            amount: Whole(3),
            groupId: "flat")).IsSuccess);

        Result<AttributeCalculation> resultA = calculator.Calculate(keyA, true);
        Result<AttributeCalculation> resultB = calculator.Calculate(keyB, true);

        Assert.True(resultA.IsSuccess);
        Assert.False(resultA.Value.Explanation!.WasCacheHit);
        Assert.Equal(2, resultA.Value.AttributeVersion);
        Assert.Equal(2, resultA.Value.Explanation.SourceVersion);
        Assert.Equal(new AttributeValue(Whole(15), UnitId), resultA.Value.Value);
        Assert.True(resultB.IsSuccess);
        Assert.True(resultB.Value.Explanation!.WasCacheHit);
        Assert.Equal(1, resultB.Value.AttributeVersion);
        Assert.Equal(0, resultB.Value.Explanation.SourceVersion);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), resultB.Value.Value);
    }

    [Fact]
    public void Calculate_DownstreamAttribute_InvalidatesCacheWhenUpstreamModifierChanges()
    {
        AttributeDefinition root = FlatDefinition("attr.root");
        AttributeDefinition leaf = FlatDefinition(
            "attr.leaf",
            defaultBase: Whole(20),
            dependencies: [new AttributeId("attr.root")]);
        AttributeRegistry registry = Registry(root, leaf);
        ModifierStore store = new(registry);
        AttributeCalculator calculator = new(registry, store);
        AttributeKey rootKey = Key("attr.root");
        AttributeKey leafKey = Key("attr.leaf");
        Assert.True(calculator.Calculate(leafKey, true).IsSuccess);
        Assert.True(calculator.Calculate(leafKey, true).Value.Explanation!.WasCacheHit);
        Assert.True(store.Add(Modifier(
            id: Id(1),
            target: rootKey,
            amount: Whole(1),
            groupId: "flat")).IsSuccess);

        Result<AttributeCalculation> result = calculator.Calculate(leafKey, true);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Explanation!.WasCacheHit);
        Assert.Equal(2, result.Value.AttributeVersion);
        Assert.Equal(1, result.Value.Explanation.SourceVersion);
        Assert.Equal(new AttributeValue(Whole(20), UnitId), result.Value.Value);
    }

    [Fact]
    public void Calculate_FlatAddOverflow_ReturnsDomainRejectedAndDoesNotCacheFailure()
    {
        AttributeDefinition definition = FlatDefinition(
            minimum: Fixed64.FromRaw(long.MinValue),
            maximum: Fixed64.FromRaw(long.MaxValue),
            defaultBase: Fixed64.Zero);
        ModifierRecord boundary = Modifier(
            id: Id(1),
            amount: Fixed64.FromRaw(long.MaxValue),
            groupId: "flat");
        ModifierRecord overflow = Modifier(
            id: Id(2),
            amount: Fixed64.FromRaw(1),
            groupId: "flat");
        (_, ModifierStore store, AttributeCalculator calculator) =
            CreateCalculator(definition, boundary, overflow);
        AttributeKey key = Key("attr.power");

        Result<AttributeCalculation> failure = calculator.Calculate(key, true);
        Result<AttributeCalculation> retry = calculator.Calculate(key, true);

        Assert.False(failure.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, failure.Error.Code);
        Assert.Equal("Attribute calculation overflowed.", failure.Error.Message);
        Assert.Contains("attr.power", failure.Error.Detail, StringComparison.Ordinal);
        Assert.False(retry.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, retry.Error.Code);
        Assert.True(store.GetSnapshot(key).Value.IsDirty);
        Assert.True(store.Remove(overflow.Id).IsSuccess);
        Result<AttributeCalculation> recovered = calculator.Calculate(key, true);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(long.MaxValue, recovered.Value.Value.Value.Raw);
        Assert.Equal(1, recovered.Value.AttributeVersion);
        Assert.False(recovered.Value.Explanation!.WasCacheHit);
        Assert.False(store.GetSnapshot(key).Value.IsDirty);
    }

    [Fact]
    public void Calculate_MultiplicativeOverflow_ReturnsDomainRejectedWithoutAdvancingVersion()
    {
        AttributeDefinition definition = Definition(
            "attr.power",
            [Group("mult", StackingPolicy.Sum, 0)],
            minimum: Fixed64.FromRaw(long.MinValue),
            maximum: Fixed64.FromRaw(long.MaxValue),
            defaultBase: Whole(10));
        ModifierRecord modifier = Modifier(
            operation: ModifierOperation.Multiplicative,
            amount: Fixed64.FromRaw(long.MaxValue),
            groupId: "mult");
        (_, ModifierStore store, AttributeCalculator calculator) =
            CreateCalculator(definition);
        AttributeKey key = Key("attr.power");
        Assert.True(calculator.Calculate(key, true).IsSuccess);
        Assert.True(store.Add(modifier).IsSuccess);

        Result<AttributeCalculation> result = calculator.Calculate(key, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.True(store.GetSnapshot(key).Value.IsDirty);
        Assert.True(store.Remove(modifier.Id).IsSuccess);
        Result<AttributeCalculation> recovered = calculator.Calculate(key, true);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(2, recovered.Value.AttributeVersion);
        Assert.False(recovered.Value.Explanation!.WasCacheHit);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), recovered.Value.Value);
    }

    [Fact]
    public void Calculate_AdditivePercentAggregateOverflow_ReturnsDomainRejected()
    {
        AttributeDefinition definition = Definition(
            "attr.power",
            [Group("percent", StackingPolicy.Sum, 0)],
            minimum: Fixed64.FromRaw(long.MinValue),
            maximum: Fixed64.FromRaw(long.MaxValue),
            defaultBase: Fixed64.Zero);
        ModifierRecord first = Modifier(
            id: Id(1),
            operation: ModifierOperation.AdditivePercent,
            amount: Fixed64.FromRaw(long.MaxValue),
            groupId: "percent");
        ModifierRecord second = Modifier(
            id: Id(2),
            operation: ModifierOperation.AdditivePercent,
            amount: Fixed64.FromRaw(1),
            groupId: "percent");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, first, second);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal("Attribute calculation overflowed.", result.Error.Message);
    }

    [Fact]
    public void Calculate_AfterSuccessfulCacheThenOverflow_DoesNotAdvanceComputedVersion()
    {
        AttributeDefinition definition = FlatDefinition(
            minimum: Fixed64.FromRaw(long.MinValue),
            maximum: Fixed64.FromRaw(long.MaxValue),
            defaultBase: Whole(10));
        (_, ModifierStore store, AttributeCalculator calculator) = CreateCalculator(definition);
        AttributeKey key = Key("attr.power");
        Assert.True(calculator.Calculate(key, true).IsSuccess);
        ModifierRecord modifier = Modifier(
            amount: Fixed64.FromRaw(long.MaxValue),
            groupId: "flat");
        Assert.True(store.Add(modifier).IsSuccess);

        Result<AttributeCalculation> failed = calculator.Calculate(key, true);
        Result<AttributeCalculation> failedAgain = calculator.Calculate(key, true);
        Assert.True(store.Remove(modifier.Id).IsSuccess);
        Result<AttributeCalculation> recovered = calculator.Calculate(key, true);

        Assert.False(failed.IsSuccess);
        Assert.False(failedAgain.IsSuccess);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(2, recovered.Value.AttributeVersion);
        Assert.Equal(2, recovered.Value.Explanation!.ComputedVersion);
        Assert.False(recovered.Value.Explanation.WasCacheHit);
        Assert.Equal(new AttributeValue(Whole(10), UnitId), recovered.Value.Value);
    }

    [Fact]
    public void Calculate_UnknownAttribute_ReturnsNotFound()
    {
        (_, _, AttributeCalculator calculator) = CreateCalculator(FlatDefinition());
        AttributeKey missing = Key("attr.missing");

        Result<AttributeCalculation> result = calculator.Calculate(missing, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Calculate_InvalidKey_ReturnsInvalidArgument()
    {
        (_, _, AttributeCalculator calculator) = CreateCalculator(FlatDefinition());
        AttributeKey invalid = new(default, new AttributeId("attr.power"));

        Result<AttributeCalculation> result = calculator.Calculate(invalid, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Calculate_ModifierWithUnknownStackingGroupFromStore_ReturnsValidationFailed()
    {
        AttributeDefinition definition = FlatDefinition();
        AttributeKey key = Key("attr.power");
        ModifierRecord modifier = Modifier(
            target: key,
            amount: Whole(5),
            groupId: "missing");
        FakeRegistry registry = new(definition);
        FakeVersionedStore store = new(key, [modifier]);
        AttributeCalculator calculator = new(registry, store);

        Result<AttributeCalculation> result = calculator.Calculate(key, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("unknown stacking group", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("missing", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Calculate_DefinitionWithDuplicateStackingGroups_ReturnsValidationFailed()
    {
        AttributeDefinition definition = Definition(
            "attr.power",
            [
                Group("dup", StackingPolicy.Sum, 0),
                Group("dup", StackingPolicy.StackCapped, 1, 2),
            ]);
        AttributeKey key = Key("attr.power");
        FakeRegistry registry = new(definition);
        FakeVersionedStore store = new(key, Array.Empty<ModifierRecord>());
        AttributeCalculator calculator = new(registry, store);

        Result<AttributeCalculation> result = calculator.Calculate(key, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("duplicate stacking group", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("dup", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Calculate_DefinitionWithMismatchedDefaultBaseUnit_ReturnsValidationFailed()
    {
        AttributeDefinition definition = PowerDefinition(defaultBase: Whole(10));
        definition = definition with
        {
            DefaultBase = new AttributeValue(Whole(10), "gsr.unit.percent"),
        };
        AttributeKey key = Key("attr.power");
        FakeRegistry registry = new(definition);
        FakeVersionedStore store = new(key, Array.Empty<ModifierRecord>());
        AttributeCalculator calculator = new(registry, store);

        Result<AttributeCalculation> result = calculator.Calculate(key, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("unit", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Calculate_Explain_IncludesSourceMetadataInactiveContributionAndReadOnlyCollections()
    {
        AttributeDefinition definition = FlatDefinition();
        ObjectRef source = Target(objectLow: 500);
        DefinitionRef sourceDefinition = SourceDefinition();
        ModifierRecord active = Modifier(
            id: Id(1),
            amount: Whole(5),
            groupId: "flat",
            source: source,
            sourceDefinition: sourceDefinition);
        ModifierRecord inactive = Modifier(
            id: Id(2),
            amount: Whole(7),
            groupId: "flat",
            source: source,
            sourceDefinition: sourceDefinition,
            isActive: false);
        (_, _, AttributeCalculator calculator) =
            CreateCalculator(definition, active, inactive);

        Result<AttributeCalculation> result = calculator.Calculate(Key("attr.power"), true);

        Assert.True(result.IsSuccess);
        AttributeExplanation explanation = result.Value.Explanation!;
        Assert.Equal(new AttributeValue(Whole(15), UnitId), result.Value.Value);
        ModifierContribution[] expected =
        [
            new ModifierContribution(
                Id(1),
                source,
                sourceDefinition,
                AttributeStage.FlatAdd,
                "flat",
                Whole(5),
                Whole(10),
                Whole(15),
                true,
                "Applied: Sum."),
            new ModifierContribution(
                Id(2),
                source,
                sourceDefinition,
                AttributeStage.FlatAdd,
                "flat",
                Whole(7),
                Whole(15),
                Whole(15),
                false,
                "Rejected: inactive."),
        ];
        Assert.Equal(expected, explanation.Contributions);
        Assert.Contains(
            "NotApplied modifier 1:2 [FlatAdd]: Rejected: inactive.",
            explanation.Decisions,
            StringComparer.Ordinal);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ModifierContribution>)explanation.Contributions).Add(expected[0]));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<string>)explanation.Decisions).Add("mutation"));
    }
}
