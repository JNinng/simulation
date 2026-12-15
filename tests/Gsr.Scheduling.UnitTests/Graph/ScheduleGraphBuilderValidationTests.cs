using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ScheduleGraphBuilderValidationTests
{
    [Fact]
    public void Build_NullProcessorList_ReturnsInvalidArgument()
    {
        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Build_NullProcessorElement_ReturnsInvalidArgument()
    {
        ISimulationProcessor[] processors = new ISimulationProcessor[] { null! };

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, processors);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Build_NullDescriptor_ReturnsValidationFailed()
    {
        ISimulationProcessor[] processors = new ISimulationProcessor[]
        {
            new StubSimulationProcessor(null!),
        };

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, processors);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_BlankSystemId_ReturnsValidationFailed(string? systemId)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { SystemId = systemId! });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_BlankProcessorId_ReturnsValidationFailed(string? processorId)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { ProcessorId = processorId! });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)15)]
    [InlineData((byte)100)]
    public void Build_InvalidProcessorPhase_ReturnsValidationFailed(byte rawPhase)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { Phase = (ProcessorPhase)rawPhase });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_BlankTimeDomainId_ReturnsValidationFailed(string? timeDomainValue)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { TimeDomainId = new TimeDomainId(timeDomainValue!) });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Build_NonPositiveFrequencyTicks_ReturnsValidationFailed(int frequencyTicks)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a", frequencyTicks: frequencyTicks));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_NegativeMaxCommands_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a", maxCommands: -1));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_NegativeMaxEvents_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a", maxEvents: -1));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)4)]
    public void Build_InvalidDeterminismClass_ReturnsValidationFailed(byte rawDeterminism)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { Determinism = (DeterminismClass)rawDeterminism });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)4)]
    public void Build_InvalidFailurePolicy_ReturnsValidationFailed(byte rawFailurePolicy)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { FailurePolicy = (ProcessorFailurePolicy)rawFailurePolicy });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_NullAccesses_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { Accesses = null! });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)3)]
    public void Build_InvalidAccessMode_ReturnsValidationFailed(byte rawAccessMode)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor(
                "processor.a",
                accesses: new[] { new ResourceAccess(GraphTestData.Key("position"), (AccessMode)rawAccessMode) }));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_IncompleteResourceAccessKey_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor(
                "processor.a",
                accesses: new[] { new ResourceAccess(default, AccessMode.Read) }));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_NullBeforeList_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { Before = null! });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_NullAfterList_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a") with { After = null! });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_BlankBeforeEntry_ReturnsValidationFailed(string? targetId)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a", before: new[] { targetId! }));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Build_BlankAfterEntry_ReturnsValidationFailed(string? targetId)
    {
        StubSimulationProcessor processor = new(
            GraphTestData.Descriptor("processor.a", after: new[] { targetId! }));

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_DuplicateProcessorId_ReturnsDuplicateIdentity()
    {
        StubSimulationProcessor first = GraphTestData.Processor("processor.a", systemId: "system.one");
        StubSimulationProcessor second = GraphTestData.Processor("processor.a", systemId: "system.two");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { first, second });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Contains("processor.a", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_UnknownBeforeDependency_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.missing" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("processor.missing", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_UnknownAfterDependency_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = GraphTestData.Processor(
            "processor.a",
            after: new[] { "processor.missing" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("processor.missing", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_SelfBeforeDependency_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = GraphTestData.Processor(
            "processor.a",
            before: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_SelfAfterDependency_ReturnsValidationFailed()
    {
        StubSimulationProcessor processor = GraphTestData.Processor(
            "processor.a",
            after: new[] { "processor.a" });

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(1, new ISimulationProcessor[] { processor });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_CrossPhaseReverseBeforeDependency_ReturnsValidationFailed()
    {
        StubSimulationProcessor later = GraphTestData.Processor(
            "processor.later",
            phase: ProcessorPhase.DomainResolve,
            before: new[] { "processor.earlier" });
        StubSimulationProcessor earlier = GraphTestData.Processor(
            "processor.earlier",
            phase: ProcessorPhase.DomainPreUpdate);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { earlier, later });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_CrossPhaseReverseAfterDependency_ReturnsValidationFailed()
    {
        StubSimulationProcessor earlier = GraphTestData.Processor(
            "processor.earlier",
            phase: ProcessorPhase.DomainPreUpdate,
            after: new[] { "processor.later" });
        StubSimulationProcessor later = GraphTestData.Processor(
            "processor.later",
            phase: ProcessorPhase.DomainResolve);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { earlier, later });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Build_CrossPhaseForwardBeforeDependency_ReturnsSuccess()
    {
        StubSimulationProcessor earlier = GraphTestData.Processor(
            "processor.earlier",
            phase: ProcessorPhase.DomainPreUpdate,
            before: new[] { "processor.later" });
        StubSimulationProcessor later = GraphTestData.Processor(
            "processor.later",
            phase: ProcessorPhase.DomainResolve);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { later, earlier });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.earlier|processor.later", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_CrossPhaseForwardAfterDependency_ReturnsSuccess()
    {
        StubSimulationProcessor later = GraphTestData.Processor(
            "processor.later",
            phase: ProcessorPhase.DomainResolve,
            after: new[] { "processor.earlier" });
        StubSimulationProcessor earlier = GraphTestData.Processor(
            "processor.earlier",
            phase: ProcessorPhase.DomainPreUpdate);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { later, earlier });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("processor.earlier|processor.later", GraphTestData.PlanSignature(result.Value));
    }

    [Fact]
    public void Build_EmptyProcessorList_ReturnsEmptyLevels()
    {
        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            9,
            Array.Empty<ISimulationProcessor>());

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Levels);
    }

    [Fact]
    public void Build_DefinitionEpoch_ReturnsPlanWithSameEpoch()
    {
        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1234567890123,
            new ISimulationProcessor[] { GraphTestData.Processor("processor.a") });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(1234567890123, result.Value.DefinitionEpoch);
    }

    [Fact]
    public void Build_ValidDescriptor_DoesNotExecuteProcessor()
    {
        StubSimulationProcessor processor = GraphTestData.Processor("processor.a");

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { processor });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(0, processor.ExecuteCount);
    }

    [Fact]
    public void Build_CanRunInParallelFalse_StillBuildsPlanWithoutExecuting()
    {
        StubSimulationProcessor processor = GraphTestData.Processor(
            "processor.a",
            canRunInParallel: false);

        Result<SchedulePlan> result = new ScheduleGraphBuilder().Build(
            1,
            new ISimulationProcessor[] { processor });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(0, processor.ExecuteCount);
    }
}
