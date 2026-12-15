using Gsr.Abstractions.Results;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ScheduleGraphBuilderDeterminismTests
{
    private const string ExpectedComplexSignature =
        "processor.alpha,processor.epsilon|processor.delta,processor.gamma,processor.zeta|processor.beta|processor.omega,processor.sigma";

    [Fact]
    public void Build_ComplexGraph_ProducesExpectedCanonicalLevels()
    {
        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(42, CreateComplexProcessors());

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(ExpectedComplexSignature, GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_SameProcessorSetReversed_ReturnsIdenticalLevelsAndPlanHash()
    {
        StubSimulationProcessor[] processors = CreateComplexProcessors();
        ScheduleGraphBuilder builder = new();

        Result<SchedulePlan> forward = builder.Build(42, processors);
        Array.Reverse(processors);
        Result<SchedulePlan> reversed = builder.Build(42, processors);

        Assert.True(forward.IsSuccess, forward.Error.Message);
        Assert.True(reversed.IsSuccess, reversed.Error.Message);
        Assert.Equal(GraphTestData.PlanSignature(forward.Value), GraphTestData.PlanSignature(reversed.Value));
        Assert.Equal(GraphTestData.PlanHash(forward.Value), GraphTestData.PlanHash(reversed.Value));
    }

    [Fact]
    public void Build_SameProcessorSetPermuted_ReturnsIdenticalLevelsAndPlanHash()
    {
        StubSimulationProcessor[] processors = CreateComplexProcessors();
        ScheduleGraphBuilder builder = new();
        Result<SchedulePlan> baseline = builder.Build(42, processors);
        Assert.True(baseline.IsSuccess, baseline.Error.Message);
        string baselineSignature = GraphTestData.PlanSignature(baseline.Value);
        string baselineHash = GraphTestData.PlanHash(baseline.Value);

        int[][] permutations =
        {
            new[] { 0, 1, 2, 3, 4, 5, 6, 7 },
            new[] { 7, 6, 5, 4, 3, 2, 1, 0 },
            new[] { 3, 0, 6, 2, 7, 1, 5, 4 },
            new[] { 5, 7, 1, 3, 0, 4, 6, 2 },
            new[] { 2, 4, 0, 6, 1, 7, 3, 5 },
            new[] { 6, 1, 5, 0, 4, 2, 7, 3 },
        };

        foreach (int[] permutation in permutations)
        {
            ISimulationProcessor[] permuted = new ISimulationProcessor[processors.Length];
            for (int index = 0; index < permutation.Length; index++)
            {
                permuted[index] = processors[permutation[index]];
            }

            Result<SchedulePlan> result = builder.Build(42, permuted);

            Assert.True(result.IsSuccess, result.Error.Message);
            Assert.Equal(baselineSignature, GraphTestData.PlanSignature(result.Value));
            Assert.Equal(baselineHash, GraphTestData.PlanHash(result.Value));
        }
    }

    [Fact]
    public void Build_ConflictPairRegisteredInBothOrders_ProducesSameSerializedPlan()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            systemId: "system.a",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            systemId: "system.b",
            accesses: new[] { GraphTestData.Access("position", AccessMode.Write) });
        ScheduleGraphBuilder builder = new();

        Result<SchedulePlan> forward = builder.Build(
            5,
            new ISimulationProcessor[] { first, second });
        Result<SchedulePlan> reversed = builder.Build(
            5,
            new ISimulationProcessor[] { second, first });

        Assert.True(forward.IsSuccess, forward.Error.Message);
        Assert.True(reversed.IsSuccess, reversed.Error.Message);
        Assert.Equal("processor.a|processor.b", GraphTestData.PlanSignature(forward.Value));
        Assert.Equal(GraphTestData.PlanSignature(forward.Value), GraphTestData.PlanSignature(reversed.Value));
        Assert.Equal(GraphTestData.PlanHash(forward.Value), GraphTestData.PlanHash(reversed.Value));
    }

    [Fact]
    public void Build_ValidPlan_ExposesReadOnlyLevelCollections()
    {
        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[]
            {
                GraphTestData.Processor("processor.a"),
                GraphTestData.Processor("processor.b"),
            });

        Assert.True(result.IsSuccess, result.Error.Message);
        ICollection<IReadOnlyList<ISimulationProcessor>> outer =
            Assert.IsAssignableFrom<ICollection<IReadOnlyList<ISimulationProcessor>>>(result.Value.Levels);
        ICollection<ISimulationProcessor> inner =
            Assert.IsAssignableFrom<ICollection<ISimulationProcessor>>(result.Value.Levels[0]);
        Assert.True(outer.IsReadOnly);
        Assert.True(inner.IsReadOnly);
    }

    private static StubSimulationProcessor[] CreateComplexProcessors()
    {
        return new[]
        {
            GraphTestData.Processor(
                "processor.beta",
                systemId: "system.c",
                phase: ProcessorPhase.DomainPreUpdate,
                accesses: new[] { GraphTestData.Access("key.one", AccessMode.Read) }),
            GraphTestData.Processor(
                "processor.zeta",
                systemId: "system.z",
                phase: ProcessorPhase.DomainPreUpdate,
                after: new[] { "processor.alpha" }),
            GraphTestData.Processor(
                "processor.epsilon",
                systemId: "system.e",
                phase: ProcessorPhase.DomainPreUpdate,
                accesses: new[] { GraphTestData.Access("key.two", AccessMode.Write) }),
            GraphTestData.Processor(
                "processor.sigma",
                systemId: "system.s",
                phase: ProcessorPhase.DomainResolve,
                accesses: new[] { GraphTestData.Access("key.three", AccessMode.Write) }),
            GraphTestData.Processor(
                "processor.alpha",
                systemId: "system.a",
                phase: ProcessorPhase.DomainPreUpdate,
                accesses: new[] { GraphTestData.Access("key.one", AccessMode.Write) }),
            GraphTestData.Processor(
                "processor.gamma",
                systemId: "system.f",
                phase: ProcessorPhase.DomainPreUpdate,
                accesses: new[] { GraphTestData.Access("key.two", AccessMode.Read) }),
            GraphTestData.Processor(
                "processor.omega",
                systemId: "system.o",
                phase: ProcessorPhase.DomainResolve,
                accesses: new[] { GraphTestData.Access("key.one", AccessMode.Read) }),
            GraphTestData.Processor(
                "processor.delta",
                systemId: "system.b",
                phase: ProcessorPhase.DomainPreUpdate,
                accesses: new[] { GraphTestData.Access("key.one", AccessMode.Write) }),
        };
    }
}
