using Gsr.Abstractions.Results;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ScheduleGraphBuilderConflictTests
{
    [Fact]
    public void Build_ReadReadSameResourceKey_PlacesProcessorsInSameLevel()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Read) });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Read) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Single(result.Value.Levels);
        Assert.Equal(new[] { "processor.a", "processor.b" }, GraphTestData.LevelIds(result.Value, 0));
    }

    [Fact]
    public void Build_ReadWriteSameResourceKey_SerializesBySystemIdOrdinal()
    {
        StubSimulationProcessor reader = GraphTestData.Processor(
            "processor.reader",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Read) });
        StubSimulationProcessor writer = GraphTestData.Processor(
            "processor.writer",
            systemId: "system.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { writer, reader });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.reader|processor.writer", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_WriteReadSameResourceKey_SerializesLowerSystemIdWriterFirst()
    {
        StubSimulationProcessor writer = GraphTestData.Processor(
            "processor.writer",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor reader = GraphTestData.Processor(
            "processor.reader",
            systemId: "system.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Read) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { reader, writer });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.writer|processor.reader", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_WriteWriteSameResourceKey_OrdersByProcessorIdWhenSystemIdsEqual()
    {
        StubSimulationProcessor later = GraphTestData.Processor(
            "processor.x",
            systemId: "system.same",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor earlier = GraphTestData.Processor(
            "processor.a",
            systemId: "system.same",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { later, earlier });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.x", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_ThreeWritersSameResourceKey_ProducesOrderedThreeLevels()
    {
        StubSimulationProcessor third = GraphTestData.Processor(
            "processor.c",
            systemId: "system.c",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { third, first, second });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b|processor.c", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_OneWriterAndMultipleReaders_SerializesWriterBeforeParallelReaders()
    {
        StubSimulationProcessor writer = GraphTestData.Processor(
            "processor.writer",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor readerOne = GraphTestData.Processor(
            "processor.reader.one",
            systemId: "system.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Read) });
        StubSimulationProcessor readerTwo = GraphTestData.Processor(
            "processor.reader.two",
            systemId: "system.c",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Read) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { readerTwo, writer, readerOne });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, result.Value.Levels.Count);
        Assert.Equal(new[] { "processor.writer" }, GraphTestData.LevelIds(result.Value, 0));
        Assert.Equal(
            new[] { "processor.reader.one", "processor.reader.two" },
            GraphTestData.LevelIds(result.Value, 1));
    }

    [Fact]
    public void Build_MultipleConflictingKeys_SerializesCombinedGraph()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[]
            {
                GraphTestData.Access("key.one", AccessMode.Write),
            });
        StubSimulationProcessor middle = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            accesses: new[]
            {
                GraphTestData.Access("key.one", AccessMode.Read),
                GraphTestData.Access("key.two", AccessMode.Write),
            });
        StubSimulationProcessor last = GraphTestData.Processor(
            "processor.c",
            systemId: "system.c",
            accesses: new[]
            {
                GraphTestData.Access("key.two", AccessMode.Read),
            });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { last, middle, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b|processor.c", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_SameProcessorPairConflictsOnMultipleKeys_UsesSingleDirection()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[]
            {
                GraphTestData.Access("key.one", AccessMode.Write),
                GraphTestData.Access("key.two", AccessMode.Read),
            });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            accesses: new[]
            {
                GraphTestData.Access("key.one", AccessMode.Read),
                GraphTestData.Access("key.two", AccessMode.Write),
            });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_DifferentResourceKeys_PlacesWritersInSameLevel()
    {
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            accesses: new[] { GraphTestData.Access("key.two", AccessMode.Write) });
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            accesses: new[] { GraphTestData.Access("key.one", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Single(result.Value.Levels);
        Assert.Equal(new[] { "processor.a", "processor.b" }, GraphTestData.LevelIds(result.Value, 0));
    }

    [Fact]
    public void Build_ReadOnlyKeySharedWithWriteOnAnotherKey_SerializesOnlyWrittenKey()
    {
        StubSimulationProcessor writer = GraphTestData.Processor(
            "processor.alpha",
            systemId: "system.a",
            accesses: new[]
            {
                GraphTestData.Access("key.one", AccessMode.Read),
                GraphTestData.Access("key.two", AccessMode.Write),
            });
        StubSimulationProcessor reader = GraphTestData.Processor(
            "processor.beta",
            systemId: "system.b",
            accesses: new[]
            {
                GraphTestData.Access("key.one", AccessMode.Read),
                GraphTestData.Access("key.two", AccessMode.Read),
            });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { reader, writer });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.alpha|processor.beta", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_ConflictAcrossPhases_OrdersByPhaseNotSystemId()
    {
        StubSimulationProcessor earlierPhase = GraphTestData.Processor(
            "processor.z",
            systemId: "system.z",
            phase: ProcessorPhase.DomainPreUpdate,
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor laterPhase = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            phase: ProcessorPhase.DomainResolve,
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { laterPhase, earlierPhase });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.z|processor.a", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_CompositeResourceAccessKey_MatchesOnlyIdenticalKeyComponents()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[]
            {
                GraphTestData.Access("position", AccessMode.Write, "field.chunk", "world"),
            });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            accesses: new[]
            {
                GraphTestData.Access("position", AccessMode.Read, "field.chunk", "world"),
            });
        StubSimulationProcessor third = GraphTestData.Processor(
            "processor.c",
            systemId: "system.c",
            accesses: new[]
            {
                GraphTestData.Access("position", AccessMode.Write, "component", "world"),
            });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { third, first, second });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, result.Value.Levels.Count);
        Assert.Equal(new[] { "processor.a", "processor.c" }, GraphTestData.LevelIds(result.Value, 0));
        Assert.Equal(new[] { "processor.b" }, GraphTestData.LevelIds(result.Value, 1));
    }
}
