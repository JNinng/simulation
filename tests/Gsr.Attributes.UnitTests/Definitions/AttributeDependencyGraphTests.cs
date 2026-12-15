using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Xunit;

namespace Gsr.Attributes.UnitTests.Definitions;

public sealed class AttributeDependencyGraphTests
{
    private const long Q = 1L << 32;

    private static AttributeDefinition Definition(
        string id,
        string unitId = "gsr.unit.point",
        params string[] dependencies)
    {
        AttributeId[] parsedDependencies = dependencies
            .Select(dependency => new AttributeId(dependency))
            .ToArray();
        return new AttributeDefinition(
            new AttributeId(id),
            new SchemaId("gsr.attribute.schema." + id),
            1,
            unitId,
            Fixed64.FromRaw(0),
            Fixed64.FromRaw(100 * Q),
            new AttributeValue(Fixed64.FromRaw(0), unitId),
            parsedDependencies,
            Array.Empty<StackingGroupDefinition>(),
            true);
    }

    private static AttributeRegistry RegisterAll(params AttributeDefinition[] definitions)
    {
        AttributeRegistry registry = new();
        foreach (AttributeDefinition definition in definitions)
        {
            Result<Unit> result = registry.Register(definition);
            Assert.True(result.IsSuccess);
        }

        return registry;
    }

    [Fact]
    public void GetEvaluationOrder_EmptyRegistry_ReturnsEmptyList()
    {
        AttributeRegistry registry = new();

        Result<IReadOnlyList<AttributeId>> result = registry.GetEvaluationOrder();

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public void GetEvaluationOrder_IndependentAttributes_ReturnsOrdinalOrder()
    {
        AttributeRegistry registry = RegisterAll(
            Definition("attr.c"),
            Definition("attr.a"),
            Definition("attr.b"));

        Result<IReadOnlyList<AttributeId>> result = registry.GetEvaluationOrder();

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [new AttributeId("attr.a"), new AttributeId("attr.b"), new AttributeId("attr.c")],
            result.Value);
    }

    [Fact]
    public void GetEvaluationOrder_ChainGraph_ReturnsDependenciesBeforeDependents()
    {
        AttributeRegistry registry = RegisterAll(
            Definition("attr.a.root"),
            Definition("attr.b.mid", dependencies: ["attr.a.root"]),
            Definition("attr.c.leaf", dependencies: ["attr.b.mid"]));

        Result<IReadOnlyList<AttributeId>> result = registry.GetEvaluationOrder();

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [
                new AttributeId("attr.a.root"),
                new AttributeId("attr.b.mid"),
                new AttributeId("attr.c.leaf"),
            ],
            result.Value);
    }

    [Fact]
    public void GetEvaluationOrder_DiamondGraph_ReturnsStableOrdinalTopologicalOrder()
    {
        AttributeRegistry registry = RegisterAll(
            Definition("attr.a.root"),
            Definition("attr.b.left", dependencies: ["attr.a.root"]),
            Definition("attr.c.right", dependencies: ["attr.a.root"]),
            Definition("attr.d.join", dependencies: ["attr.b.left", "attr.c.right"]));

        Result<IReadOnlyList<AttributeId>> result = registry.GetEvaluationOrder();

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [
                new AttributeId("attr.a.root"),
                new AttributeId("attr.b.left"),
                new AttributeId("attr.c.right"),
                new AttributeId("attr.d.join"),
            ],
            result.Value);
    }

    [Fact]
    public void GetEvaluationOrder_RegistrationOrderVariants_ReturnSameOrder()
    {
        AttributeDefinition root = Definition("attr.a.root");
        AttributeDefinition left = Definition("attr.b.left", dependencies: ["attr.a.root"]);
        AttributeDefinition right = Definition("attr.c.right", dependencies: ["attr.a.root"]);
        AttributeDefinition join = Definition("attr.d.join", dependencies: ["attr.b.left", "attr.c.right"]);
        AttributeDefinition independent = Definition("attr.e.independent");
        AttributeRegistry first = RegisterAll(root, left, right, join, independent);
        AttributeRegistry second = RegisterAll(independent, root, right, left, join);

        Result<IReadOnlyList<AttributeId>> firstOrder = first.GetEvaluationOrder();
        Result<IReadOnlyList<AttributeId>> secondOrder = second.GetEvaluationOrder();

        AttributeId[] expected =
        [
            new AttributeId("attr.a.root"),
            new AttributeId("attr.b.left"),
            new AttributeId("attr.c.right"),
            new AttributeId("attr.d.join"),
            new AttributeId("attr.e.independent"),
        ];
        Assert.Equal(expected, firstOrder.Value);
        Assert.Equal(expected, secondOrder.Value);
    }

    [Fact]
    public void GetEvaluationOrder_ReturnedList_CannotBeMutated()
    {
        AttributeRegistry registry = RegisterAll(Definition("attr.a"), Definition("attr.b"));
        IReadOnlyList<AttributeId> order = registry.GetEvaluationOrder().Value;

        Assert.Throws<NotSupportedException>(() =>
            ((IList<AttributeId>)order).Add(new AttributeId("attr.c")));
    }

    [Fact]
    public void GetEvaluationOrder_AfterLaterRegistration_PreviousSnapshotIsUnchanged()
    {
        AttributeRegistry registry = RegisterAll(Definition("attr.a"), Definition("attr.b"));
        IReadOnlyList<AttributeId> earlier = registry.GetEvaluationOrder().Value;

        Assert.True(registry.Register(Definition("attr.c")).IsSuccess);

        Assert.Equal(2, earlier.Count);
        Assert.Equal(3, registry.GetEvaluationOrder().Value.Count);
    }

    [Fact]
    public void Register_UnknownDependency_ReturnsValidationFailedWithMissingIdAndNoMutation()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(
            Definition("attr.dependent", dependencies: ["attr.missing"]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.missing", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.NotFound, registry.Get(new AttributeId("attr.dependent")).Error.Code);
        Assert.Empty(registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_SelfDependency_ReturnsValidationFailedWithCyclePathAndNoMutation()
    {
        AttributeRegistry registry = new();

        Result<Unit> result = registry.Register(
            Definition("attr.self", dependencies: ["attr.self"]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.self -> attr.self", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.NotFound, registry.Get(new AttributeId("attr.self")).Error.Code);
        Assert.Empty(registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_DerivedDependencyUnitMismatch_ReturnsValidationFailedAndNoMutation()
    {
        AttributeRegistry registry = RegisterAll(Definition("attr.base", unitId: "gsr.unit.point"));

        Result<Unit> result = registry.Register(
            Definition("attr.derived", unitId: "gsr.unit.percent", dependencies: ["attr.base"]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("gsr.unit.point", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("gsr.unit.percent", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.NotFound, registry.Get(new AttributeId("attr.derived")).Error.Code);
        Assert.Equal([new AttributeId("attr.base")], registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Register_DerivedDependencySameUnit_ReturnsSuccessAndOrderedEvaluation()
    {
        AttributeRegistry registry = new();
        Assert.True(registry.Register(Definition("attr.base", unitId: "gsr.unit.point")).IsSuccess);

        Result<Unit> result = registry.Register(
            Definition("attr.derived", unitId: "gsr.unit.point", dependencies: ["attr.base"]));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [new AttributeId("attr.base"), new AttributeId("attr.derived")],
            registry.GetEvaluationOrder().Value);
    }

    [Fact]
    public void Sort_TwoNodeCycle_ReturnsValidationFailedWithCyclePath()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(new AttributeId("attr.b"), [new AttributeId("attr.a")]),
            new AttributeDependencyNode(new AttributeId("attr.a"), [new AttributeId("attr.b")]),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.a -> attr.b -> attr.a", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Sort_ThreeNodeCycle_ReturnsValidationFailedWithFullCyclePath()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(new AttributeId("attr.c"), [new AttributeId("attr.a")]),
            new AttributeDependencyNode(new AttributeId("attr.b"), [new AttributeId("attr.c")]),
            new AttributeDependencyNode(new AttributeId("attr.a"), [new AttributeId("attr.b")]),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(
            "attr.a -> attr.b -> attr.c -> attr.a",
            result.Error.Detail,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Sort_UnknownDependency_ReturnsValidationFailedWithMissingId()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(
                new AttributeId("attr.a"),
                [new AttributeId("attr.missing")]),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("attr.missing", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Sort_PermutedNodeInput_ReturnsSameOrdinalTopologicalOrder()
    {
        AttributeDependencyNode[] firstInput =
        [
            new AttributeDependencyNode(
                new AttributeId("attr.c"),
                Array.Empty<AttributeId>()),
            new AttributeDependencyNode(
                new AttributeId("attr.a"),
                Array.Empty<AttributeId>()),
            new AttributeDependencyNode(
                new AttributeId("attr.b"),
                [new AttributeId("attr.a")]),
        ];
        AttributeDependencyNode[] secondInput =
        [
            new AttributeDependencyNode(
                new AttributeId("attr.b"),
                [new AttributeId("attr.a")]),
            new AttributeDependencyNode(
                new AttributeId("attr.c"),
                Array.Empty<AttributeId>()),
            new AttributeDependencyNode(
                new AttributeId("attr.a"),
                Array.Empty<AttributeId>()),
        ];

        Result<IReadOnlyList<AttributeId>> first = AttributeDependencyGraph.Sort(firstInput);
        Result<IReadOnlyList<AttributeId>> second = AttributeDependencyGraph.Sort(secondInput);

        AttributeId[] expected =
        [
            new AttributeId("attr.a"),
            new AttributeId("attr.b"),
            new AttributeId("attr.c"),
        ];
        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(expected, first.Value);
        Assert.Equal(expected, second.Value);
    }

    [Fact]
    public void Sort_DuplicateNodeId_ReturnsDuplicateIdentity()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(new AttributeId("attr.a"), Array.Empty<AttributeId>()),
            new AttributeDependencyNode(new AttributeId("attr.a"), Array.Empty<AttributeId>()),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Sort_DuplicateDependency_ReturnsValidationFailed()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(new AttributeId("attr.a"), Array.Empty<AttributeId>()),
            new AttributeDependencyNode(
                new AttributeId("attr.b"),
                [new AttributeId("attr.a"), new AttributeId("attr.a")]),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Sort_InvalidNodeAttributeId_ReturnsValidationFailed()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(default, Array.Empty<AttributeId>()),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Sort_NullDependenciesList_ReturnsValidationFailed()
    {
        AttributeDependencyNode[] nodes =
        [
            new AttributeDependencyNode(new AttributeId("attr.a"), null!),
        ];

        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(nodes);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Sort_NullNodeCollection_ReturnsInvalidArgument()
    {
        Result<IReadOnlyList<AttributeId>> result = AttributeDependencyGraph.Sort(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Sort_EmptyNodeSet_ReturnsEmptyOrder()
    {
        Result<IReadOnlyList<AttributeId>> result =
            AttributeDependencyGraph.Sort(Array.Empty<AttributeDependencyNode>());

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }
}
