using System.Collections.Concurrent;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Xunit;
using static Gsr.Attributes.UnitTests.Calculation.CalculationTestSupport;

namespace Gsr.Attributes.UnitTests.Calculation;

public sealed class AttributeDeterminismAndDirtyTests
{
    private static AttributeDefinition SimpleAttribute(string id, params string[] dependencies)
        => Definition(
            id,
            [Group("flat", StackingPolicy.Sum, 0)],
            minimum: Whole(-100),
            maximum: Whole(100),
            defaultBase: Whole(10),
            dependencies: dependencies.Select(dependency => new AttributeId(dependency)).ToArray());

    private static ModifierRecord FlatModifier(
        AttributeKey target,
        ulong id,
        Fixed64 amount,
        int priority = 0)
        => Modifier(
            id: Id(id),
            target: target,
            operation: ModifierOperation.FlatAdd,
            amount: amount,
            groupId: "flat",
            priority: priority);

    private static void AssertCalculationsEquivalent(
        AttributeCalculation expected,
        AttributeCalculation actual)
    {
        Assert.Equal(expected.Value, actual.Value);
        Assert.Equal(expected.AttributeVersion, actual.AttributeVersion);
        AttributeExplanation expectedExplanation = expected.Explanation!;
        AttributeExplanation actualExplanation = actual.Explanation!;
        Assert.Equal(expectedExplanation.Base, actualExplanation.Base);
        Assert.Equal(expectedExplanation.FinalValue, actualExplanation.FinalValue);
        Assert.Equal(expectedExplanation.Contributions, actualExplanation.Contributions);
        Assert.Equal(expectedExplanation.Decisions, actualExplanation.Decisions);
        Assert.Equal(expectedExplanation.SourceVersion, actualExplanation.SourceVersion);
        Assert.Equal(expectedExplanation.ComputedVersion, actualExplanation.ComputedVersion);
        Assert.Equal(expectedExplanation.WasCacheHit, actualExplanation.WasCacheHit);
    }

    [Fact]
    public void Calculate_ModifierInsertionOrderPermutations_ProduceIdenticalValueAndExplanation()
    {
        AttributeDefinition definition = PowerDefinition(
            [
                Group("flat", StackingPolicy.Sum, 0),
                Group("percent.a", StackingPolicy.Sum, 10),
                Group("percent.b", StackingPolicy.Sum, 20),
                Group("mult.a", StackingPolicy.Sum, 30),
                Group("mult.b", StackingPolicy.Sum, 40),
                Group("override", StackingPolicy.ReplaceByPriority, 50),
                Group("clamp.min", StackingPolicy.Sum, 60),
                Group("clamp.max", StackingPolicy.Sum, 70),
            ],
            defaultBase: Whole(10));
        ModifierRecord m0 = Modifier(
            id: Id(1),
            amount: Whole(2),
            groupId: "flat",
            priority: 1);
        ModifierRecord m1 = Modifier(
            id: Id(2),
            amount: Whole(3),
            groupId: "flat",
            priority: 5);
        ModifierRecord m2 = Modifier(
            id: Id(3),
            operation: ModifierOperation.AdditivePercent,
            amount: Quarter,
            groupId: "percent.a");
        ModifierRecord m3 = Modifier(
            id: Id(4),
            operation: ModifierOperation.AdditivePercent,
            amount: Eighth,
            groupId: "percent.a");
        ModifierRecord m4 = Modifier(
            id: Id(5),
            operation: ModifierOperation.AdditivePercent,
            amount: Raw(-(Q / 8)),
            groupId: "percent.b");
        ModifierRecord m5 = Modifier(
            id: Id(6),
            operation: ModifierOperation.Multiplicative,
            amount: Whole(2),
            groupId: "mult.a");
        ModifierRecord m6 = Modifier(
            id: Id(7),
            operation: ModifierOperation.Multiplicative,
            amount: Raw(3 * Q / 2),
            groupId: "mult.b");
        ModifierRecord m7 = Modifier(
            id: Id(8),
            operation: ModifierOperation.Override,
            amount: Whole(80),
            groupId: "override",
            priority: 1);
        ModifierRecord m8 = Modifier(
            id: Id(9),
            operation: ModifierOperation.MinClamp,
            amount: Whole(5),
            groupId: "clamp.min");
        ModifierRecord m9 = Modifier(
            id: Id(10),
            operation: ModifierOperation.MaxClamp,
            amount: Whole(60),
            groupId: "clamp.max");
        ModifierRecord[] original = [m0, m1, m2, m3, m4, m5, m6, m7, m8, m9];
        ModifierRecord[] reversed = [m9, m8, m7, m6, m5, m4, m3, m2, m1, m0];
        int[] permutation = [5, 0, 8, 2, 9, 1, 4, 7, 3, 6];
        ModifierRecord[] shuffled = permutation.Select(index => original[index]).ToArray();

        (_, ModifierStore storeOriginal, AttributeCalculator calculatorOriginal) =
            CreateCalculator(definition, original);
        (_, ModifierStore storeReversed, AttributeCalculator calculatorReversed) =
            CreateCalculator(definition, reversed);
        (_, ModifierStore storeShuffled, AttributeCalculator calculatorShuffled) =
            CreateCalculator(definition, shuffled);
        AttributeKey key = Key("attr.power");

        Result<AttributeCalculation> resultOriginal = calculatorOriginal.Calculate(key, true);
        Result<AttributeCalculation> resultReversed = calculatorReversed.Calculate(key, true);
        Result<AttributeCalculation> resultShuffled = calculatorShuffled.Calculate(key, true);

        Assert.True(resultOriginal.IsSuccess);
        Assert.True(resultReversed.IsSuccess);
        Assert.True(resultShuffled.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(60), UnitId), resultOriginal.Value.Value);
        AssertCalculationsEquivalent(resultOriginal.Value, resultReversed.Value);
        AssertCalculationsEquivalent(resultOriginal.Value, resultShuffled.Value);
        Assert.Equal(
            storeOriginal.GetFor(key),
            storeReversed.GetFor(key));
        Assert.Equal(
            storeOriginal.GetFor(key),
            storeShuffled.GetFor(key));
        Assert.Equal(10, resultOriginal.Value.Explanation!.SourceVersion);
    }

    [Fact]
    public void Calculate_StackingGroupDefinitionOrderAndIndependentRegistrationOrder_ProduceSameExplanation()
    {
        StackingGroupDefinition[] groupsForward =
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
        StackingGroupDefinition[] groupsReversed = groupsForward.Reverse().ToArray();
        AttributeDefinition definitionForward = PowerDefinition(groupsForward, defaultBase: Whole(10));
        AttributeDefinition definitionReversed = PowerDefinition(groupsReversed, defaultBase: Whole(10));
        AttributeDefinition independentOne = SimpleAttribute("attr.independent.one");
        AttributeDefinition independentTwo = SimpleAttribute("attr.independent.two");
        AttributeRegistry registryForward = Registry(
            independentOne,
            independentTwo,
            definitionForward);
        AttributeRegistry registryReversed = Registry(
            definitionReversed,
            independentTwo,
            independentOne);
        ModifierRecord[] modifiers =
        [
            Modifier(id: Id(1), amount: Whole(5), groupId: "flat"),
            Modifier(
                id: Id(2),
                operation: ModifierOperation.AdditivePercent,
                amount: Quarter,
                groupId: "percent.a"),
            Modifier(
                id: Id(3),
                operation: ModifierOperation.AdditivePercent,
                amount: Eighth,
                groupId: "percent.b"),
            Modifier(
                id: Id(4),
                operation: ModifierOperation.Multiplicative,
                amount: Whole(2),
                groupId: "mult.a"),
            Modifier(
                id: Id(5),
                operation: ModifierOperation.Multiplicative,
                amount: Raw(3 * Q / 2),
                groupId: "mult.b"),
            Modifier(
                id: Id(6),
                operation: ModifierOperation.Override,
                amount: Whole(70),
                groupId: "override"),
            Modifier(
                id: Id(7),
                operation: ModifierOperation.MinClamp,
                amount: Whole(5),
                groupId: "clamp.min"),
            Modifier(
                id: Id(8),
                operation: ModifierOperation.MaxClamp,
                amount: Whole(65),
                groupId: "clamp.max"),
        ];
        ModifierStore storeForward = new(registryForward);
        ModifierStore storeReversed = new(registryReversed);
        foreach (ModifierRecord modifier in modifiers)
        {
            Assert.True(storeForward.Add(modifier).IsSuccess);
        }

        foreach (ModifierRecord modifier in modifiers.Reverse())
        {
            Assert.True(storeReversed.Add(modifier).IsSuccess);
        }

        AttributeCalculator calculatorForward = new(registryForward, storeForward);
        AttributeCalculator calculatorReversed = new(registryReversed, storeReversed);
        AttributeKey key = Key("attr.power");

        Result<AttributeCalculation> resultForward = calculatorForward.Calculate(key, true);
        Result<AttributeCalculation> resultReversed = calculatorReversed.Calculate(key, true);

        Assert.True(resultForward.IsSuccess);
        Assert.True(resultReversed.IsSuccess);
        AssertCalculationsEquivalent(resultForward.Value, resultReversed.Value);
        Assert.Contains(
            "Group flat: stage=FlatAdd; policy=Sum; order=0; aggregate=21474836480.",
            resultForward.Value.Explanation!.Decisions,
            StringComparer.Ordinal);
        Assert.Contains(
            "Group percent.a: stage=AdditivePercent; policy=Sum; order=10; aggregate=1073741824.",
            resultForward.Value.Explanation.Decisions,
            StringComparer.Ordinal);
    }

    [Fact]
    public void AddModifier_OnRootChain_DirtiesOnlyTargetAndDownstreamAttributes()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.mid", "attr.root"),
            SimpleAttribute("attr.leaf", "attr.mid"),
            SimpleAttribute("attr.other"));
        ModifierStore store = new(registry);
        AttributeCalculator calculator = new(registry, store);
        AttributeKey root = Key("attr.root");
        AttributeKey mid = Key("attr.mid");
        AttributeKey leaf = Key("attr.leaf");
        AttributeKey other = Key("attr.other");
        foreach (AttributeKey key in new[] { root, mid, leaf, other })
        {
            Assert.True(calculator.Calculate(key, true).IsSuccess);
        }

        Result<Unit> addResult = store.Add(FlatModifier(root, 1, Whole(5)));

        Assert.True(addResult.IsSuccess);
        Assert.Equal(1, store.GetSnapshot(root).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(mid).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(leaf).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(other).Value.SourceVersion);
        Assert.True(store.GetSnapshot(root).Value.IsDirty);
        Assert.True(store.GetSnapshot(mid).Value.IsDirty);
        Assert.True(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.False(store.GetSnapshot(other).Value.IsDirty);
        Assert.Equal([leaf, mid, root], store.GetDirtyKeys());
    }

    [Fact]
    public void RemoveModifier_FromRoot_PropagatesVersionAndDirtyToDownstream()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.mid", "attr.root"),
            SimpleAttribute("attr.leaf", "attr.mid"),
            SimpleAttribute("attr.other"));
        ModifierStore store = new(registry);
        AttributeCalculator calculator = new(registry, store);
        AttributeKey root = Key("attr.root");
        AttributeKey mid = Key("attr.mid");
        AttributeKey leaf = Key("attr.leaf");
        AttributeKey other = Key("attr.other");
        ModifierRecord modifier = FlatModifier(root, 1, Whole(5));
        Assert.True(store.Add(modifier).IsSuccess);
        foreach (AttributeKey key in new[] { root, mid, leaf, other })
        {
            Assert.True(calculator.Calculate(key, true).IsSuccess);
        }

        Result<Unit> removeResult = store.Remove(modifier.Id);

        Assert.True(removeResult.IsSuccess);
        Assert.Equal(2, store.GetSnapshot(root).Value.SourceVersion);
        Assert.Equal(2, store.GetSnapshot(mid).Value.SourceVersion);
        Assert.Equal(2, store.GetSnapshot(leaf).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(other).Value.SourceVersion);
        Assert.True(store.GetSnapshot(root).Value.IsDirty);
        Assert.True(store.GetSnapshot(mid).Value.IsDirty);
        Assert.True(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.False(store.GetSnapshot(other).Value.IsDirty);
        Assert.Equal([leaf, mid, root], store.GetDirtyKeys());
    }

    [Fact]
    public void AddModifier_OnMiddleChain_DirtiesMiddleAndLeafOnly()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.mid", "attr.root"),
            SimpleAttribute("attr.leaf", "attr.mid"),
            SimpleAttribute("attr.other"));
        ModifierStore store = new(registry);
        AttributeKey root = Key("attr.root");
        AttributeKey mid = Key("attr.mid");
        AttributeKey leaf = Key("attr.leaf");
        AttributeKey other = Key("attr.other");

        Result<Unit> addResult = store.Add(FlatModifier(mid, 1, Whole(5)));

        Assert.True(addResult.IsSuccess);
        Assert.Equal(0, store.GetSnapshot(root).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(mid).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(leaf).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(other).Value.SourceVersion);
        Assert.False(store.GetSnapshot(root).Value.IsDirty);
        Assert.True(store.GetSnapshot(mid).Value.IsDirty);
        Assert.True(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.False(store.GetSnapshot(other).Value.IsDirty);
        Assert.Equal([leaf, mid], store.GetDirtyKeys());
    }

    [Fact]
    public void AddModifier_OnUnrelatedAttribute_DoesNotDirtyChain()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.mid", "attr.root"),
            SimpleAttribute("attr.leaf", "attr.mid"),
            SimpleAttribute("attr.other"));
        ModifierStore store = new(registry);
        AttributeKey root = Key("attr.root");
        AttributeKey mid = Key("attr.mid");
        AttributeKey leaf = Key("attr.leaf");
        AttributeKey other = Key("attr.other");

        Result<Unit> addResult = store.Add(FlatModifier(other, 1, Whole(5)));

        Assert.True(addResult.IsSuccess);
        Assert.Equal(0, store.GetSnapshot(root).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(mid).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(leaf).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(other).Value.SourceVersion);
        Assert.False(store.GetSnapshot(root).Value.IsDirty);
        Assert.False(store.GetSnapshot(mid).Value.IsDirty);
        Assert.False(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.True(store.GetSnapshot(other).Value.IsDirty);
        Assert.Equal([other], store.GetDirtyKeys());
    }

    [Fact]
    public void Calculate_ClearsOnlyComputedKeyDirtyFlagAndKeepsDownstreamDirty()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.mid", "attr.root"),
            SimpleAttribute("attr.leaf", "attr.mid"));
        ModifierStore store = new(registry);
        AttributeCalculator calculator = new(registry, store);
        AttributeKey root = Key("attr.root");
        AttributeKey mid = Key("attr.mid");
        AttributeKey leaf = Key("attr.leaf");
        Assert.True(store.Add(FlatModifier(root, 1, Whole(5))).IsSuccess);

        Assert.True(calculator.Calculate(root, true).IsSuccess);

        Assert.False(store.GetSnapshot(root).Value.IsDirty);
        Assert.True(store.GetSnapshot(mid).Value.IsDirty);
        Assert.True(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.Equal([leaf, mid], store.GetDirtyKeys());

        Assert.True(calculator.Calculate(mid, true).IsSuccess);

        Assert.False(store.GetSnapshot(mid).Value.IsDirty);
        Assert.True(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.Equal([leaf], store.GetDirtyKeys());

        Assert.True(calculator.Calculate(leaf, true).IsSuccess);

        Assert.False(store.GetSnapshot(leaf).Value.IsDirty);
        Assert.Empty(store.GetDirtyKeys());
    }

    [Fact]
    public void AddModifier_InDiamondGraph_DirtiesOnlyTransitiveDependentsAndIncrementsTheirVersions()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.left", "attr.root"),
            SimpleAttribute("attr.right", "attr.root"),
            SimpleAttribute("attr.join", "attr.left", "attr.right"),
            SimpleAttribute("attr.other"));
        ModifierStore store = new(registry);
        AttributeCalculator calculator = new(registry, store);
        AttributeKey root = Key("attr.root");
        AttributeKey left = Key("attr.left");
        AttributeKey right = Key("attr.right");
        AttributeKey join = Key("attr.join");
        AttributeKey other = Key("attr.other");
        Assert.True(store.Add(FlatModifier(root, 1, Whole(1))).IsSuccess);
        foreach (AttributeKey key in new[] { root, left, right, join, other })
        {
            Assert.True(calculator.Calculate(key, true).IsSuccess);
        }

        Result<Unit> leftAdd = store.Add(FlatModifier(left, 2, Whole(2)));

        Assert.True(leftAdd.IsSuccess);
        Assert.Equal(1, store.GetSnapshot(root).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(right).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(other).Value.SourceVersion);
        Assert.Equal(2, store.GetSnapshot(left).Value.SourceVersion);
        Assert.Equal(2, store.GetSnapshot(join).Value.SourceVersion);
        Assert.False(store.GetSnapshot(root).Value.IsDirty);
        Assert.False(store.GetSnapshot(right).Value.IsDirty);
        Assert.False(store.GetSnapshot(other).Value.IsDirty);
        Assert.True(store.GetSnapshot(left).Value.IsDirty);
        Assert.True(store.GetSnapshot(join).Value.IsDirty);
        Assert.Equal([join, left], store.GetDirtyKeys());
    }

    [Fact]
    public void AddModifier_OnOneObject_DoesNotDirtySameAttributeOnAnotherObject()
    {
        AttributeRegistry registry = Registry(
            SimpleAttribute("attr.root"),
            SimpleAttribute("attr.leaf", "attr.root"));
        ModifierStore store = new(registry);
        ObjectRef objectA = Target(objectLow: 100);
        ObjectRef objectB = Target(objectLow: 200);
        AttributeKey rootA = Key("attr.root", objectA);
        AttributeKey leafA = Key("attr.leaf", objectA);
        AttributeKey rootB = Key("attr.root", objectB);
        AttributeKey leafB = Key("attr.leaf", objectB);

        Result<Unit> addResult = store.Add(FlatModifier(rootA, 1, Whole(5)));

        Assert.True(addResult.IsSuccess);
        Assert.True(store.GetSnapshot(rootA).Value.IsDirty);
        Assert.True(store.GetSnapshot(leafA).Value.IsDirty);
        Assert.Equal(1, store.GetSnapshot(rootA).Value.SourceVersion);
        Assert.Equal(1, store.GetSnapshot(leafA).Value.SourceVersion);
        Assert.False(store.GetSnapshot(rootB).Value.IsDirty);
        Assert.False(store.GetSnapshot(leafB).Value.IsDirty);
        Assert.Equal(0, store.GetSnapshot(rootB).Value.SourceVersion);
        Assert.Equal(0, store.GetSnapshot(leafB).Value.SourceVersion);
        Assert.Equal([leafA, rootA], store.GetDirtyKeys());
    }

    [Fact]
    public void Register_SelfDependentAttribute_ReturnsValidationFailedCycleError()
    {
        AttributeRegistry registry = new();
        AttributeDefinition cyclic = Definition(
            "attr.cycle",
            dependencies: [new AttributeId("attr.cycle")]);

        Result<Unit> result = registry.Register(cyclic);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.cycle", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.NotFound, registry.Get(new AttributeId("attr.cycle")).Error.Code);
    }

    [Fact]
    public void AttributeDependencyGraphSort_TwoNodeCycle_ReturnsValidationFailedWithCyclePath()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(new AttributeId("attr.a"), [new AttributeId("attr.b")]),
            new AttributeDependencyNode(new AttributeId("attr.b"), [new AttributeId("attr.a")]),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.a -> attr.b -> attr.a", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_ManyConcurrentModifiers_StoresAllAndAdvancesSourceVersion()
    {
        AttributeRegistry registry = Registry(SimpleAttribute("attr.power"));
        ModifierStore store = new(registry);
        AttributeKey key = Key("attr.power");
        int failures = 0;

        Parallel.For(0, 32, index =>
        {
            Result<Unit> result = store.Add(FlatModifier(key, (ulong)(index + 1), Whole(1)));
            if (!result.IsSuccess)
            {
                Interlocked.Increment(ref failures);
            }
        });

        Assert.Equal(0, failures);
        IReadOnlyList<ModifierRecord> modifiers = store.GetFor(key);
        Assert.Equal(32, modifiers.Count);
        Assert.Equal(
            Enumerable.Range(1, 32).Select(index => Id((ulong)index)).ToArray(),
            modifiers.Select(modifier => modifier.Id).ToArray());
        ModifierSnapshot snapshot = store.GetSnapshot(key).Value;
        Assert.Equal(32, snapshot.SourceVersion);
        Assert.True(snapshot.IsDirty);
        AttributeCalculator calculator = new(registry, store);
        Result<AttributeCalculation> calculation = calculator.Calculate(key, false);
        Assert.True(calculation.IsSuccess);
        Assert.Equal(new AttributeValue(Whole(42), UnitId), calculation.Value.Value);
    }

    [Fact]
    public void Calculate_ConcurrentRequests_ReturnSingleComputedVersionWithCacheHits()
    {
        AttributeDefinition definition = Definition(
            "attr.power",
            [Group("flat", StackingPolicy.Sum, 0)],
            minimum: Fixed64.Zero,
            maximum: Whole(100),
            defaultBase: Whole(5));
        ModifierRecord modifier = Modifier(amount: Whole(2), groupId: "flat");
        (_, _, AttributeCalculator calculator) = CreateCalculator(definition, modifier);
        AttributeKey key = Key("attr.power");
        ConcurrentBag<(bool Success, long Version, Fixed64 Value, bool CacheHit)> results = new();

        Parallel.For(0, 16, _ =>
        {
            Result<AttributeCalculation> result = calculator.Calculate(key, true);
            results.Add((
                result.IsSuccess,
                result.IsSuccess ? result.Value.AttributeVersion : -1,
                result.IsSuccess ? result.Value.Value.Value : Fixed64.Zero,
                result.IsSuccess && result.Value.Explanation!.WasCacheHit));
        });

        Assert.Equal(16, results.Count);
        Assert.All(results, item =>
        {
            Assert.True(item.Success);
            Assert.Equal(1, item.Version);
            Assert.Equal(Whole(7), item.Value);
        });
        Assert.Equal(1, results.Count(item => !item.CacheHit));
        Assert.Equal(15, results.Count(item => item.CacheHit));
    }
}
