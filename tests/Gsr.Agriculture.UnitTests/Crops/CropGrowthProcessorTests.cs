using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropGrowthProcessorTests
{
    [Fact]
    public void SowCrop_Valid_CreatesVersionOneCropWithBaseQualityAndRngState()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);

        CommandResult result = CropTestSupport.Sow(environment, cropId, plot, definition.Definition);

        CropTestSupport.AssertAccepted(result);
        Assert.Equal(1, result.NewVersion);
        Assert.Empty(result.Events);
        Result<CropInstance> instanceResult = environment.Processor.GetCrop(cropId);
        Assert.True(instanceResult.IsSuccess, instanceResult.Error.Message);
        CropInstance instance = instanceResult.Value;
        Assert.Equal(cropId, instance.CropId);
        Assert.Equal(plot, instance.Plot);
        Assert.Equal(definition.Definition, instance.CropDefinition);
        Assert.Equal("seedling", instance.GrowthStageId);
        Assert.Equal("calendar.main", instance.CalendarKey);
        Assert.Equal(string.Empty, instance.LastProcessedSeasonKey);
        Assert.Equal(0, instance.LastProcessedSeasonOrdinal);
        Assert.Equal(CropTestSupport.Half, instance.Quality);
        Assert.Equal(1, instance.Version);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal(0, state.StageProgressTicks);
        Assert.Equal(0, state.SownTick);
        Assert.Empty(state.SeasonRecords);
        Assert.Equal(0UL, state.RngState.DrawCount);
        Assert.Equal(CropRngContract.AlgorithmId, state.RngState.AlgorithmId);
        Assert.NotEmpty(state.StatePayload.ToArray());
        Result<CropState> decoded = CropStatePayloadCodec.Decode(state.StatePayload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(state, decoded.Value);
        Assert.Single(environment.Processor.EnumerateCrops());
    }

    [Fact]
    public void SowCrop_SameCommandReplay_ReturnsOriginalResultWithoutDuplicate()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        SowCropCommand command = CropTestSupport.SowCommand(cropId, plot, definition.Definition);
        CommandContext context = CropTestSupport.Context();

        CommandResult first = environment.Processor.SowCrop(in command, in context);
        CommandResult second = environment.Processor.SowCrop(in command, in context);

        CropTestSupport.AssertAccepted(first);
        CropTestSupport.AssertAccepted(second);
        Assert.Equal(first.CommandId, second.CommandId);
        Assert.Equal(first.NewVersion, second.NewVersion);
        Assert.Equal(1, environment.Processor.Crops.Count);
        Assert.Equal(1, environment.Processor.GetCropState(cropId).Value.Version);
    }

    [Fact]
    public void SowCrop_ReusedKeyForDifferentRequest_RejectsIdempotencyConflict()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot1,
            definition.Definition,
            ordinal: 1,
            key: "shared.key"));
        SowCropCommand conflicting = CropTestSupport.SowCommand(
            CropTestSupport.CropId(2),
            plot2,
            definition.Definition,
            ordinal: 2,
            key: "shared.key");
        CommandContext context = CropTestSupport.Context();

        CommandResult result = environment.Processor.SowCrop(in conflicting, in context);

        CropTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, "CropIdempotencyConflict");
        Assert.Equal(1, environment.Processor.Crops.Count);
    }

    [Fact]
    public void SowCrop_DuplicateCropId_RejectsAlreadyExists()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition, ordinal: 1));

        CommandResult result = CropTestSupport.Sow(
            environment,
            cropId,
            plot,
            definition.Definition,
            ordinal: 2);

        CropTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, "CropAlreadyExists");
    }

    [Fact]
    public void SowCrop_MissingDefinition_RejectsWithoutCreatingCrop()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment();
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);

        CommandResult result = CropTestSupport.Sow(environment, cropId, plot, definition.Definition);

        CropTestSupport.AssertRejected(result, ErrorCode.NotFound, "CropDefinitionNotFound");
        CropTestSupport.AssertFailure(environment.Processor.GetCrop(cropId), ErrorCode.NotFound, "CropNotFound");
        Assert.Equal(0, environment.Processor.Crops.Count);
    }

    [Fact]
    public void SowCrop_MissingPlot_RejectsWithoutCreatingCrop()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.Plot(1);

        CommandResult result = CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition);

        CropTestSupport.AssertRejected(result, ErrorCode.NotFound, "CropPlotNotFound");
        Assert.Equal(0, environment.Processor.Crops.Count);
    }

    [Fact]
    public void SowCrop_RetiredPlot_RejectsRetiredPlot()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        Assert.True(environment.Plots.Retire(plot, 1).IsSuccess);

        CommandResult result = CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition);

        CropTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "CropPlotRetired");
    }

    [Fact]
    public void SowCrop_UnauthorizedOrInvalidContext_Rejects()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        SowCropCommand command = CropTestSupport.SowCommand(CropTestSupport.CropId(1), plot, definition.Definition);

        CommandContext unauthorized = CropTestSupport.Context(authorized: false);
        CommandContext emptyWorld = CropTestSupport.Context(world: new WorldId(0, 0));
        CommandContext otherWorld = CropTestSupport.Context(world: CropTestSupport.OtherWorld);
        CommandContext negativeTick = CropTestSupport.Context(tick: -1);
        CommandContext emptyIssuer = CropTestSupport.Context(issuer: " ");
        CommandContext emptyCausality = CropTestSupport.Context(causality: new CausalityId(default));

        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in command, in unauthorized),
            ErrorCode.PermissionDenied,
            "AgricultureCommitNotAuthorized");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in command, in emptyWorld),
            ErrorCode.ValidationFailed,
            "EmptyWorld");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in command, in otherWorld),
            ErrorCode.WrongWorld,
            "CropWorldMismatch");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in command, in negativeTick),
            ErrorCode.ValidationFailed,
            "InvalidTick");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in command, in emptyIssuer),
            ErrorCode.ValidationFailed,
            "EmptyIssuer");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in command, in emptyCausality),
            ErrorCode.ValidationFailed,
            "EmptyCausality");
    }

    [Fact]
    public void SowCrop_InvalidCommandMetadata_Rejects()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CommandContext context = CropTestSupport.Context();

        SowCropCommand wrongSchema = CropTestSupport.SowCommand(cropId, plot, definition.Definition) with
        {
            Schema = new Gsr.Abstractions.Serialization.SchemaId("gsr.other"),
        };
        SowCropCommand wrongVersion = CropTestSupport.SowCommand(cropId, plot, definition.Definition) with
        {
            SchemaVersion = 2,
        };
        SowCropCommand emptyCommandId = CropTestSupport.SowCommand(cropId, plot, definition.Definition) with
        {
            Id = default,
        };
        SowCropCommand emptyKey = CropTestSupport.SowCommand(cropId, plot, definition.Definition) with
        {
            IdempotencyKey = CropTestSupport.Key(" "),
        };
        SowCropCommand emptyCausality = CropTestSupport.SowCommand(cropId, plot, definition.Definition) with
        {
            Causality = default,
        };
        SowCropCommand emptyCropId = CropTestSupport.SowCommand(default, plot, definition.Definition);
        SowCropCommand emptyCalendar = CropTestSupport.SowCommand(cropId, plot, definition.Definition, calendarKey: " ");
        SowCropCommand otherWorldPlot = CropTestSupport.SowCommand(
            cropId,
            CropTestSupport.Plot(1, CropTestSupport.OtherWorld),
            definition.Definition);

        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in wrongSchema, in context),
            ErrorCode.SchemaMismatch,
            "CommandSchemaMismatch");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in wrongVersion, in context),
            ErrorCode.SchemaMismatch,
            "CommandSchemaMismatch");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in emptyCommandId, in context),
            ErrorCode.ValidationFailed,
            "EmptyCommandId");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in emptyKey, in context),
            ErrorCode.ValidationFailed,
            "EmptyIdempotencyKey");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in emptyCausality, in context),
            ErrorCode.ValidationFailed,
            "EmptyCausality");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in emptyCropId, in context),
            ErrorCode.ValidationFailed,
            "CropInvalidState");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in emptyCalendar, in context),
            ErrorCode.ValidationFailed,
            "CropInvalidSeasonKey");
        CropTestSupport.AssertRejected(
            environment.Processor.SowCrop(in otherWorldPlot, in context),
            ErrorCode.WrongWorld,
            "CropPlotWorldMismatch");
        Assert.Equal(0, environment.Processor.Crops.Count);
    }

    [Fact]
    public void SowCrop_CalculatorMismatch_Rejects()
    {
        CropDefinition definition = CropTestSupport.Definition(calculatorId: "crop.calculator.other");
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);

        CommandResult result = CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition);

        CropTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "CropQualityCalculatorMismatch");
    }

    [Fact]
    public void EnumerateCrops_MultipleCrops_ReturnsSortedByCropId()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(2),
            plot,
            definition.Definition,
            ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition,
            ordinal: 2));

        IReadOnlyList<CropInstance> crops = environment.Processor.EnumerateCrops();

        Assert.Equal(
            [CropTestSupport.CropId(1), CropTestSupport.CropId(2)],
            crops.Select(crop => crop.CropId).ToArray());
        CropTestSupport.AssertFailure(
            environment.Processor.GetCrop(CropTestSupport.CropId(99)),
            ErrorCode.NotFound,
            "CropNotFound");
    }

    [Fact]
    public void ProcessTick_BeforeStageBoundary_AdvancesProgressWithoutEvent()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(CropTestSupport.Tick(5, 5));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Empty(result.Value.Events);
        Assert.Equal(1, result.Value.ProcessedCropCount);
        Assert.Equal(1, result.Value.UpdatedCropCount);
        Assert.Equal(5, result.Value.DeltaGrowthTicks);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("seedling", state.GrowthStageId);
        Assert.Equal(5, state.StageProgressTicks);
        Assert.Equal(2, state.Version);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
        CropSnapshot snapshot = environment.Processor.ExportSnapshot();
        CropTimeDomainWatermark watermark = Assert.Single(snapshot.TimeWatermarks);
        Assert.Equal(CropTestSupport.TickDomain, watermark.TimeDomain);
        Assert.Equal(5, watermark.LastTick);
        Assert.Equal(5, watermark.LastUnits);
    }

    [Fact]
    public void ProcessTick_AtStageBoundary_AdvancesStageAndEmitsEventAfterSuccess()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CausalityId causality = CropTestSupport.Causality(7);

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(10, 10, causality));

        Assert.True(result.IsSuccess, result.Error.Message);
        EventEnvelope envelope = Assert.Single(result.Value.Events);
        Assert.Equal(new EventTypeId(CropEventSchemas.StageChangedEventTypeIdValue), envelope.Type);
        Assert.Equal(CropEventSchemas.CropStageChanged, envelope.Schema);
        Assert.Equal(CropEventSchemas.SchemaVersion, envelope.SchemaVersion);
        Assert.Equal(CropTestSupport.World, envelope.World);
        Assert.Equal(10, envelope.SimulationTick);
        Assert.Equal(CropTestSupport.TickDomain, envelope.TimeDomain);
        Assert.Equal(10, envelope.DomainTimestamp);
        Assert.Equal(plot, envelope.Source);
        Assert.Equal(causality, envelope.Causality);
        Assert.Null(envelope.ParentEvent);
        Assert.Equal(0, envelope.CausalDepth);
        Assert.Equal(0U, envelope.Sequence);
        CropStageChanged stageChanged = CropTestSupport.DecodeStageChanged(envelope);
        Assert.Equal(cropId, stageChanged.CropId);
        Assert.Equal(plot, stageChanged.Plot);
        Assert.Equal("seedling", stageChanged.PreviousStageId);
        Assert.Equal("growing", stageChanged.GrowthStageId);
        Assert.Equal(2, stageChanged.NewVersion);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("growing", state.GrowthStageId);
        Assert.Equal(0, state.StageProgressTicks);
        Assert.Equal(2, state.Version);
        Assert.Equal(1U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessTick_SameSampleReplay_ReturnsEmptyWithoutChangingState()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        Assert.True(environment.Processor.ProcessTick(CropTestSupport.Tick(5, 5)).IsSuccess);
        CropState before = environment.Processor.GetCropState(cropId).Value;

        Result<CropGrowthTickResult> replay = environment.Processor.ProcessTick(CropTestSupport.Tick(5, 5));

        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.Empty(replay.Value.Events);
        Assert.Equal(0, replay.Value.ProcessedCropCount);
        Assert.Equal(0, replay.Value.UpdatedCropCount);
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessTick_BackwardTickOrUnits_RejectedWithStateUnchanged()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        Assert.True(environment.Processor.ProcessTick(CropTestSupport.Tick(10, 10)).IsSuccess);
        CropState before = environment.Processor.GetCropState(cropId).Value;

        Result<CropGrowthTickResult> tickRegression = environment.Processor.ProcessTick(
            CropTestSupport.Tick(9, 12));
        Result<CropGrowthTickResult> unitRegression = environment.Processor.ProcessTick(
            CropTestSupport.Tick(11, 9));

        CropTestSupport.AssertFailure(tickRegression, ErrorCode.DomainRejected, "CropGrowthTimeRegressed");
        CropTestSupport.AssertFailure(unitRegression, ErrorCode.DomainRejected, "CropGrowthTimeRegressed");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(1U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessTick_Paused_DoesNotGrowAndResumeStartsFromPausedWatermark()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));

        Result<CropGrowthTickResult> paused = environment.Processor.ProcessTick(
            CropTestSupport.Tick(5, 5, paused: true));
        Result<CropGrowthTickResult> resumed = environment.Processor.ProcessTick(
            CropTestSupport.Tick(8, 8));

        Assert.True(paused.IsSuccess, paused.Error.Message);
        Assert.Empty(paused.Value.Events);
        Assert.True(resumed.IsSuccess, resumed.Error.Message);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal(3, state.StageProgressTicks);
        Assert.Equal("seedling", state.GrowthStageId);
        Assert.Equal(2, state.Version);
    }

    [Fact]
    public void ProcessTick_SpeedMultiplier_ScalesElapsedGrowth()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        Assert.True(environment.Processor.ProcessTick(CropTestSupport.Tick(0, 0)).IsSuccess);

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(5, 5, speed: 2));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(10, result.Value.DeltaGrowthTicks);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("growing", state.GrowthStageId);
        Assert.Equal(2, state.Version);
        Assert.Single(result.Value.Events);
    }

    [Fact]
    public void ProcessTick_MultipleStagesCrossed_EmitsSingleStageEventToFinal()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(100, 100));

        Assert.True(result.IsSuccess, result.Error.Message);
        CropStageChanged stageChanged = CropTestSupport.DecodeStageChanged(Assert.Single(result.Value.Events));
        Assert.Equal("seedling", stageChanged.PreviousStageId);
        Assert.Equal("mature", stageChanged.GrowthStageId);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("mature", state.GrowthStageId);
        Assert.Equal(0, state.StageProgressTicks);
        Assert.Equal(2, state.Version);
    }

    [Fact]
    public void ProcessTick_FinalStageFurtherTime_DoesNotChangeVersionOrEmit()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        Assert.True(environment.Processor.ProcessTick(CropTestSupport.Tick(100, 100)).IsSuccess);
        CropState before = environment.Processor.GetCropState(cropId).Value;

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(110, 110));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Empty(result.Value.Events);
        Assert.Equal(1, result.Value.ProcessedCropCount);
        Assert.Equal(0, result.Value.UpdatedCropCount);
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(1U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessTick_MultipleCrops_OrdersEventsByCropIdWithContiguousSequences()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop2, plot2, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop1, plot1, definition.Definition, ordinal: 2));

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(10, 10));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, result.Value.Events.Count);
        Assert.Equal(crop1, CropTestSupport.DecodeStageChanged(result.Value.Events[0]).CropId);
        Assert.Equal(crop2, CropTestSupport.DecodeStageChanged(result.Value.Events[1]).CropId);
        Assert.Equal(0U, result.Value.Events[0].Sequence);
        Assert.Equal(1U, result.Value.Events[1].Sequence);
        Assert.NotEqual(result.Value.Events[0].Id, result.Value.Events[1].Id);
        Assert.Equal(2U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessTick_PlotMissing_RejectsAtomicallyWithoutEventsOrSequenceChange()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropState before = environment.Processor.GetCropState(cropId).Value;
        Assert.True(environment.Plots.RestoreSnapshot(Array.Empty<PlotSnapshot>()).IsSuccess);

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(10, 10));

        CropTestSupport.AssertFailure(result, ErrorCode.NotFound, "CropPlotNotFound");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
        Assert.Empty(environment.Processor.ExportSnapshot().TimeWatermarks);
    }

    [Fact]
    public void ProcessTick_PlotRetired_RejectsAndLeavesCropUnchanged()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        Assert.True(environment.Plots.Retire(plot, 1).IsSuccess);
        CropState before = environment.Processor.GetCropState(cropId).Value;

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(10, 10));

        CropTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "CropPlotRetired");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessTick_InvalidTimeInput_Rejects()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition));

        Result<CropGrowthTickResult> badDomain = environment.Processor.ProcessTick(
            new CropGrowthTickInput(1, new TimeDomainId(" "), 1, CropTestSupport.Causality()));
        Result<CropGrowthTickResult> negativeTick = environment.Processor.ProcessTick(
            new CropGrowthTickInput(-1, CropTestSupport.TickDomain, 1, CropTestSupport.Causality()));
        Result<CropGrowthTickResult> negativeUnits = environment.Processor.ProcessTick(
            new CropGrowthTickInput(1, CropTestSupport.TickDomain, -1, CropTestSupport.Causality()));
        Result<CropGrowthTickResult> zeroSpeed = environment.Processor.ProcessTick(
            new CropGrowthTickInput(1, CropTestSupport.TickDomain, 1, CropTestSupport.Causality(), false, 0));
        Result<CropGrowthTickResult> emptyCausality = environment.Processor.ProcessTick(
            new CropGrowthTickInput(1, CropTestSupport.TickDomain, 1, default));
        Result<CropGrowthTickResult> overflow = environment.Processor.ProcessTick(
            new CropGrowthTickInput(1, CropTestSupport.TickDomain, long.MaxValue, CropTestSupport.Causality(), false, 2));

        CropTestSupport.AssertFailure(badDomain, ErrorCode.ValidationFailed, "CropInvalidTimeDomain");
        CropTestSupport.AssertFailure(negativeTick, ErrorCode.ValidationFailed, "CropGrowthTimeRegressed");
        CropTestSupport.AssertFailure(negativeUnits, ErrorCode.ValidationFailed, "CropGrowthTimeRegressed");
        CropTestSupport.AssertFailure(zeroSpeed, ErrorCode.ValidationFailed, "CropInvalidSpeedMultiplier");
        CropTestSupport.AssertFailure(emptyCausality, ErrorCode.ValidationFailed, "EmptyCausality");
        CropTestSupport.AssertFailure(overflow, ErrorCode.DomainRejected, "CropGrowthTimeOverflow");
    }

    [Fact]
    public void ProcessTick_NoCrops_UpdatesWatermarkAndReturnsEmpty()
    {
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment();

        Result<CropGrowthTickResult> result = environment.Processor.ProcessTick(
            CropTestSupport.Tick(4, 4));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Empty(result.Value.Events);
        Assert.Equal(0, result.Value.ProcessedCropCount);
        Assert.Equal(0, result.Value.UpdatedCropCount);
        CropTimeDomainWatermark watermark = Assert.Single(environment.Processor.ExportSnapshot().TimeWatermarks);
        Assert.Equal(4, watermark.LastTick);
        Assert.Equal(4, watermark.LastUnits);
    }

    [Fact]
    public void CommitCropQuality_StaleExpectedVersion_ReturnsConcurrencyConflict()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        Assert.True(environment.Processor.ProcessTick(CropTestSupport.Tick(10, 10)).IsSuccess);
        CropState before = environment.Processor.GetCropState(cropId).Value;
        CropQualityResult quality = new(
            CropTestSupport.Half,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);

        Result<Unit> result = environment.Processor.CommitCropQuality(
            cropId,
            expectedCropVersion: 1,
            quality,
            "calendar.main",
            "spring",
            1,
            CropTestSupport.Key("quality.key.1"));

        CropTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, "CropExpectedVersionMismatch");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
    }

    [Fact]
    public void CommitCropQuality_Valid_UpdatesStateAndIsIdempotentForRepeatedKeyAndSeason()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropQualityResult quality = new(
            CropTestSupport.Raw(2_576_980_378L),
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);
        IdempotencyKey key = CropTestSupport.Key("quality.key.1");

        Result<Unit> first = environment.Processor.CommitCropQuality(
            cropId,
            1,
            quality,
            "calendar.main",
            "spring",
            1,
            key);
        CropState afterFirst = environment.Processor.GetCropState(cropId).Value;
        Result<Unit> replay = environment.Processor.CommitCropQuality(
            cropId,
            1,
            quality,
            "calendar.main",
            "spring",
            1,
            key);
        Result<Unit> duplicateSeasonNewKey = environment.Processor.CommitCropQuality(
            cropId,
            1,
            quality,
            "calendar.main",
            "spring",
            1,
            CropTestSupport.Key("quality.key.2"));

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.True(duplicateSeasonNewKey.IsSuccess, duplicateSeasonNewKey.Error.Message);
        Assert.Equal(afterFirst, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(2, afterFirst.Version);
        Assert.Equal(quality.Quality, afterFirst.Quality);
        Assert.Equal("spring", afterFirst.LastProcessedSeasonKey);
        Assert.Equal(1, afterFirst.LastProcessedSeasonOrdinal);
        Assert.Equal(CropQualityCalculator.Id, afterFirst.LastQualityCalculatorId);
        Assert.Equal(CropQualityCalculator.Version, afterFirst.LastQualityCalculatorVersion);
        Assert.Equal(CropQualityCalculator.ExplanationCodeValue, afterFirst.LastQualityExplanationCode);
        CropSeasonProcessingRecord record = Assert.Single(afterFirst.SeasonRecords);
        Assert.Equal("spring", record.SeasonKey);
        Assert.Equal(1, record.SeasonOrdinal);
        Assert.Equal(2, record.ResultingVersion);
        Assert.Null(record.Causality);
        Result<CropState> decoded = CropStatePayloadCodec.Decode(afterFirst.StatePayload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(afterFirst, decoded.Value);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void CommitCropQuality_ConflictingSeasonOrKeyOrRegressedOrdinal_Rejected()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropQualityResult quality = new(
            CropTestSupport.Half,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);
        IdempotencyKey key = CropTestSupport.Key("quality.key.1");
        Assert.True(environment.Processor.CommitCropQuality(
            cropId, 1, quality, "calendar.main", "spring", 1, key).IsSuccess);
        CropQualityResult different = quality with { Quality = CropTestSupport.Quarter };

        Result<Unit> conflictSeason = environment.Processor.CommitCropQuality(
            cropId, 2, different, "calendar.main", "spring", 1, CropTestSupport.Key("quality.key.2"));
        Result<Unit> conflictKey = environment.Processor.CommitCropQuality(
            cropId, 2, different, "calendar.main", "summer", 2, key);
        Result<Unit> conflictKeyMismatch = environment.Processor.CommitCropQuality(
            cropId, 2, quality, "calendar.main", "summer", 2, key);
        Result<Unit> regressed = environment.Processor.CommitCropQuality(
            cropId, 2, quality, "calendar.main", "winter", 0, CropTestSupport.Key("quality.key.3"));
        Result<Unit> seasonTwo = environment.Processor.CommitCropQuality(
            cropId, 2, quality, "calendar.main", "summer", 2, CropTestSupport.Key("quality.key.4"));
        Result<Unit> seasonFour = environment.Processor.CommitCropQuality(
            cropId, 3, quality, "calendar.main", "winter", 4, CropTestSupport.Key("quality.key.5"));
        Result<Unit> regressedSeason = environment.Processor.CommitCropQuality(
            cropId, 4, quality, "calendar.main", "autumn", 3, CropTestSupport.Key("quality.key.6"));

        CropTestSupport.AssertFailure(conflictSeason, ErrorCode.DomainRejected, "CropSeasonConflict");
        CropTestSupport.AssertFailure(conflictKey, ErrorCode.DuplicateIdentity, "CropIdempotencyConflict");
        CropTestSupport.AssertFailure(conflictKeyMismatch, ErrorCode.DuplicateIdentity, "CropIdempotencyConflict");
        CropTestSupport.AssertFailure(regressed, ErrorCode.ValidationFailed, "CropInvalidSeasonOrdinal");
        Assert.True(seasonTwo.IsSuccess, seasonTwo.Error.Message);
        Assert.True(seasonFour.IsSuccess, seasonFour.Error.Message);
        CropTestSupport.AssertFailure(regressedSeason, ErrorCode.DomainRejected, "CropSeasonOrdinalRegressed");
        Assert.Equal(4, environment.Processor.GetCropState(cropId).Value.Version);
    }

    [Fact]
    public void CommitCropQuality_InvalidResultOrUnknownCropOrRetiredPlot_Rejected()
    {
        CropDefinition definition = CropTestSupport.Definition(maximumQuality: CropTestSupport.ThreeQuarters);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropQualityResult wrongId = new(
            CropTestSupport.Half,
            "other.calculator",
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);
        CropQualityResult blankExplanation = new(
            CropTestSupport.Half,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            " ");
        CropQualityResult outOfRange = new(
            Fixed64.One,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);
        CropQualityResult valid = new(
            CropTestSupport.Half,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);

        CropTestSupport.AssertFailure(
            environment.Processor.CommitCropQuality(
                cropId, 1, wrongId, "calendar.main", "spring", 1, CropTestSupport.Key("k1")),
            ErrorCode.CoreInvariantViolation,
            "CropQualityResultContractViolation");
        CropTestSupport.AssertFailure(
            environment.Processor.CommitCropQuality(
                cropId, 1, blankExplanation, "calendar.main", "spring", 1, CropTestSupport.Key("k2")),
            ErrorCode.CoreInvariantViolation,
            "CropQualityResultContractViolation");
        CropTestSupport.AssertFailure(
            environment.Processor.CommitCropQuality(
                cropId, 1, outOfRange, "calendar.main", "spring", 1, CropTestSupport.Key("k3")),
            ErrorCode.DomainRejected,
            "CropQualityOutOfRange");
        CropTestSupport.AssertFailure(
            environment.Processor.CommitCropQuality(
                CropTestSupport.CropId(99), 1, valid, "calendar.main", "spring", 1, CropTestSupport.Key("k4")),
            ErrorCode.NotFound,
            "CropNotFound");
        Assert.Equal(1, environment.Processor.GetCropState(cropId).Value.Version);
        Assert.True(environment.Plots.Retire(plot, 1).IsSuccess);
        CropTestSupport.AssertFailure(
            environment.Processor.CommitCropQuality(
                cropId, 1, valid, "calendar.main", "spring", 1, CropTestSupport.Key("k5")),
            ErrorCode.DomainRejected,
            "CropPlotRetired");
        Assert.Equal(1, environment.Processor.GetCropState(cropId).Value.Version);
        CropTestSupport.AssertFailure(
            environment.Processor.CommitCropQuality(
                cropId, 1, null!, "calendar.main", "spring", 1, CropTestSupport.Key("k6")),
            ErrorCode.InvalidArgument,
            "CropInvalidQualityInput");
    }
}
