using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ProcessorDescriptorContractTests
{
    [Fact]
    public void ProcessorPhase_Values_MatchPersistedContract()
    {
        Assert.Equal((byte)0, (byte)ProcessorPhase.InputFreeze);
        Assert.Equal((byte)10, (byte)ProcessorPhase.TimeAdvance);
        Assert.Equal((byte)20, (byte)ProcessorPhase.TimerDelivery);
        Assert.Equal((byte)30, (byte)ProcessorPhase.DomainPreUpdate);
        Assert.Equal((byte)40, (byte)ProcessorPhase.DomainResolve);
        Assert.Equal((byte)50, (byte)ProcessorPhase.Commit);
        Assert.Equal((byte)60, (byte)ProcessorPhase.CausalEvents);
        Assert.Equal((byte)80, (byte)ProcessorPhase.LifecycleMaintenance);
        Assert.Equal((byte)90, (byte)ProcessorPhase.InvariantCheck);
    }

    [Fact]
    public void AccessMode_Values_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)AccessMode.Read);
        Assert.Equal((byte)2, (byte)AccessMode.Write);
    }

    [Fact]
    public void ProcessorFailurePolicy_Values_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)ProcessorFailurePolicy.FaultWorld);
        Assert.Equal((byte)2, (byte)ProcessorFailurePolicy.DisableProcessor);
        Assert.Equal((byte)3, (byte)ProcessorFailurePolicy.AbortTick);
    }

    [Fact]
    public void DeterminismClass_Values_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)DeterminismClass.Deterministic);
        Assert.Equal((byte)2, (byte)DeterminismClass.DeterministicWithinHost);
        Assert.Equal((byte)3, (byte)DeterminismClass.NonAuthoritative);
    }

    [Fact]
    public void ProcessorDescriptor_Construction_PreservesEveryField()
    {
        ResourceAccess access = new(new ResourceAccessKey("component", "world", "position"), AccessMode.Write);
        TimeDomainId timeDomainId = new("gsr.time.domain");

        ProcessorDescriptor descriptor = new(
            "system.combat",
            "processor.damage",
            ProcessorPhase.DomainResolve,
            new[] { access },
            new[] { "processor.before" },
            new[] { "processor.after" },
            timeDomainId,
            5,
            true,
            DeterminismClass.DeterministicWithinHost,
            ProcessorFailurePolicy.AbortTick,
            12,
            34);

        Assert.Equal("system.combat", descriptor.SystemId);
        Assert.Equal("processor.damage", descriptor.ProcessorId);
        Assert.Equal(ProcessorPhase.DomainResolve, descriptor.Phase);
        Assert.Equal(access, Assert.Single(descriptor.Accesses));
        Assert.Equal("processor.before", Assert.Single(descriptor.Before));
        Assert.Equal("processor.after", Assert.Single(descriptor.After));
        Assert.Equal(timeDomainId, descriptor.TimeDomainId);
        Assert.Equal(5, descriptor.FrequencyTicks);
        Assert.True(descriptor.CanRunInParallel);
        Assert.Equal(DeterminismClass.DeterministicWithinHost, descriptor.Determinism);
        Assert.Equal(ProcessorFailurePolicy.AbortTick, descriptor.FailurePolicy);
        Assert.Equal(12, descriptor.MaxCommands);
        Assert.Equal(34, descriptor.MaxEvents);
    }

    [Fact]
    public void TickReadSnapshot_Construction_PreservesAllFields()
    {
        WorldId worldId = new(11, 22);
        TickReadSnapshot snapshot = new(worldId, 33, 44, 55);

        Assert.Equal(worldId, snapshot.WorldId);
        Assert.Equal(33UL, snapshot.WorldEpoch);
        Assert.Equal(44L, snapshot.Tick);
        Assert.Equal(55L, snapshot.Generation);
    }

    [Fact]
    public void ProcessorContext_Construction_PreservesSnapshotTickAndCommands()
    {
        TickReadSnapshot snapshot = new(new WorldId(1, 2), 3, 4, 5);
        IReadOnlyList<ICommand> commands = Array.Empty<ICommand>();

        ProcessorContext context = new(snapshot, new SimulationTick(6), commands);

        Assert.Equal(snapshot, context.Snapshot);
        Assert.Equal(new SimulationTick(6), context.Tick);
        Assert.Same(commands, context.FrozenExternalCommands);
    }

    [Fact]
    public void SimulationProcessor_Descriptor_DoesNotInvokeExecute()
    {
        StubSimulationProcessor processor = GraphTestData.Processor("processor.a");

        ProcessorDescriptor descriptor = processor.Descriptor;

        Assert.Equal("processor.a", descriptor.ProcessorId);
        Assert.Equal(0, processor.ExecuteCount);
    }

    [Fact]
    public void ScheduleNode_Construction_PreservesProcessorIdAndDependsOn()
    {
        IReadOnlyList<string> dependsOn = new[] { "processor.a", "processor.b" };

        ScheduleNode node = new("processor.c", dependsOn);

        Assert.Equal("processor.c", node.ProcessorId);
        Assert.Same(dependsOn, node.DependsOn);
    }

    [Fact]
    public void SchedulePlan_Construction_PreservesDefinitionEpochAndLevels()
    {
        StubSimulationProcessor first = GraphTestData.Processor("processor.a");
        StubSimulationProcessor second = GraphTestData.Processor("processor.b");
        IReadOnlyList<IReadOnlyList<ISimulationProcessor>> levels = new[]
        {
            (IReadOnlyList<ISimulationProcessor>)new ISimulationProcessor[] { first, second },
        };

        SchedulePlan plan = new(77, levels);

        Assert.Equal(77, plan.DefinitionEpoch);
        Assert.Same(levels, plan.Levels);
    }

    [Fact]
    public void ScheduleGraphBuilder_ImplementsIScheduleBuilder()
    {
        IScheduleBuilder builder = new ScheduleGraphBuilder();

        Assert.IsType<ScheduleGraphBuilder>(builder);
    }
}
