using Gsr.Abstractions.Results;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ScheduleGraphBuilderOrderingTests
{
    [Fact]
    public void Build_ExplicitBeforeSamePhase_OrdersDeclaringProcessorFirst()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor("processor.b");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_ExplicitAfterSamePhase_OrdersTargetProcessorFirst()
    {
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            after: new[] { "processor.a" });
        StubSimulationProcessor first = GraphTestData.Processor("processor.a");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_ExplicitThreeNodeChain_ProducesThreeLevels()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            before: new[] { "processor.c" });
        StubSimulationProcessor third = GraphTestData.Processor("processor.c");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { third, first, second });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b|processor.c", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_ExplicitBeforeAndAfter_ProducesLongestPathLevels()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            after: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor("processor.b");
        StubSimulationProcessor third = GraphTestData.Processor(
            "processor.c",
            after: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, third, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.b|processor.a|processor.c", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_ExplicitBeforeAndReverseAfterDeclaration_DeduplicatesSameEdge()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            after: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_DuplicateBeforeEntries_DoNotChangeLevels()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.b", "processor.b" });
        StubSimulationProcessor second = GraphTestData.Processor("processor.b");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.a|processor.b", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_PhaseOrdering_PlacesLowerOrdinalPhasesBeforeHigherOrdinalPhases()
    {
        StubSimulationProcessor invariant = GraphTestData.Processor(
            "processor.a",
            phase: ProcessorPhase.InvariantCheck);
        StubSimulationProcessor inputFreeze = GraphTestData.Processor(
            "processor.z",
            phase: ProcessorPhase.InputFreeze);
        StubSimulationProcessor domainPreUpdate = GraphTestData.Processor(
            "processor.m",
            phase: ProcessorPhase.DomainPreUpdate);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { invariant, domainPreUpdate, inputFreeze });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.z|processor.m|processor.a", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_MultipleProcessorsSamePhaseWithoutConflicts_ShareSingleLevel()
    {
        StubSimulationProcessor third = GraphTestData.Processor("processor.c");
        StubSimulationProcessor first = GraphTestData.Processor("processor.a");
        StubSimulationProcessor second = GraphTestData.Processor("processor.b");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { third, second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Single(result.Value.Levels);
        Assert.Equal(
            new[] { "processor.a", "processor.b", "processor.c" },
            GraphTestData.LevelIds(result.Value, 0));
    }

    [Fact]
    public void Build_SameLevelOrdering_UsesProcessorIdOrdinalComparison()
    {
        StubSimulationProcessor upper = GraphTestData.Processor("processor.B");
        StubSimulationProcessor lower = GraphTestData.Processor("processor.a");
        StubSimulationProcessor mixedCase = GraphTestData.Processor("processor.A");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { upper, lower, mixedCase });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            new[] { "processor.A", "processor.B", "processor.a" },
            GraphTestData.LevelIds(result.Value, 0));
    }

    [Fact]
    public void Build_MultiplePhasesWithoutDependencies_KeepPhasesInSeparateLevels()
    {
        StubSimulationProcessor first = GraphTestData.Processor(
            "processor.a",
            phase: ProcessorPhase.DomainPreUpdate);
        StubSimulationProcessor second = GraphTestData.Processor(
            "processor.b",
            phase: ProcessorPhase.DomainPreUpdate);
        StubSimulationProcessor third = GraphTestData.Processor(
            "processor.c",
            phase: ProcessorPhase.DomainResolve);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { third, second, first });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, result.Value.Levels.Count);
        Assert.Equal(new[] { "processor.a", "processor.b" }, GraphTestData.LevelIds(result.Value, 0));
        Assert.Equal(new[] { "processor.c" }, GraphTestData.LevelIds(result.Value, 1));
    }

    [Fact]
    public void Build_CrossPhaseExplicitEdges_PreservePhaseBarrierAndWithinPhaseLayers()
    {
        StubSimulationProcessor earlyFirst = GraphTestData.Processor(
            "processor.a",
            phase: ProcessorPhase.DomainPreUpdate,
            before: new[] { "processor.b" });
        StubSimulationProcessor late = GraphTestData.Processor(
            "processor.b",
            phase: ProcessorPhase.DomainResolve);
        StubSimulationProcessor earlySecond = GraphTestData.Processor(
            "processor.z",
            phase: ProcessorPhase.DomainPreUpdate);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { late, earlySecond, earlyFirst });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, result.Value.Levels.Count);
        Assert.Equal(
            new[] { "processor.a", "processor.z" },
            GraphTestData.LevelIds(result.Value, 0));
        Assert.Equal(new[] { "processor.b" }, GraphTestData.LevelIds(result.Value, 1));
    }

    [Fact]
    public void Build_AllPhaseKinds_ProduceOnePhaseOrderedLevelEach()
    {
        ProcessorPhase[] phases =
        {
            ProcessorPhase.InvariantCheck,
            ProcessorPhase.LifecycleMaintenance,
            ProcessorPhase.CausalEvents,
            ProcessorPhase.Commit,
            ProcessorPhase.DomainResolve,
            ProcessorPhase.DomainPreUpdate,
            ProcessorPhase.TimerDelivery,
            ProcessorPhase.TimeAdvance,
            ProcessorPhase.InputFreeze,
        };

        List<ISimulationProcessor> processors = new(phases.Length);
        for (int index = 0; index < phases.Length; index++)
        {
            processors.Add(GraphTestData.Processor(
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"processor.{index:D2}"),
                phase: phases[index]));
        }

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, processors);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(9, result.Value.Levels.Count);
        Assert.Equal("processor.08|processor.07|processor.06|processor.05|processor.04|processor.03|processor.02|processor.01|processor.00", GraphTestData.PlanSignature(result.Value));
    }
}
