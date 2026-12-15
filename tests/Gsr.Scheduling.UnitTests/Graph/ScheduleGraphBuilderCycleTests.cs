using Gsr.Abstractions.Results;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ScheduleGraphBuilderCycleTests
{
    [Fact]
    public void Build_TwoNodeExplicitCycle_ReturnsValidationFailedWithCyclePath()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            before: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("processor.a -> processor.b -> processor.a", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ExplicitCycleOnly_DiagnosticReportsNoResourceKeys()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            before: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.Contains("ResourceKeys: none", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("explicit:", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("declares Before", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ThreeNodeExplicitCycle_ReportsFullCyclePath()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            before: new[] { "processor.c" });
        StubSimulationProcessor third = GraphTestData.Processor(
            "processor.c",
            before: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { third, first, second });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(
            "processor.a -> processor.b -> processor.c -> processor.a",
            result.Error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Build_TwoNodeExplicitAfterCycle_ReturnsValidationFailedWithCyclePath()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            after: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            after: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("processor.a -> processor.b -> processor.a", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ConflictAndExplicitOrderingCycle_ReportsResourceKeyAndSources()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            before: new[] { "processor.a" },
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("processor.a -> processor.b -> processor.a", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains(
            "ResourceKeys: component/world/position",
            result.Error.Message,
            StringComparison.Ordinal);
        Assert.Contains("conflict:", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("explicit:", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_ThreeNodeConflictAndExplicitCycle_ReportsAllNodesAndResourceKey()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor third = GraphTestData.Processor(
            "processor.c",
            systemId: "system.c",
            before: new[] { "processor.a" },
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, third, first });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(
            "processor.a -> processor.b -> processor.c -> processor.a",
            result.Error.Message,
            StringComparison.Ordinal);
        Assert.Contains("component/world/position", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_CycleOnMultipleResourceKeys_ReportsAllKeysInCanonicalOrder()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[]
            {
                GraphTestData.Access("key.two", AccessMode.Write),
                GraphTestData.Access("key.one", AccessMode.Write),
            });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            before: new[] { "processor.a" },
            accesses: new[]
            {
                GraphTestData.Access("key.two", AccessMode.Read),
                GraphTestData.Access("key.one", AccessMode.Read),
            });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.False(result.IsSuccess);
        Assert.Contains(
            "ResourceKeys: component/world/key.one, component/world/key.two",
            result.Error.Message,
            StringComparison.Ordinal);
    }
}
