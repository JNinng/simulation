using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropSeasonTests
{
    [Fact]
    public void ProcessCropSeason_Valid_CommitsQualitySeasonRecordAndOrderedEvents()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, CropTestSupport.Fixed(2));
        CausalityId commandCausality = CropTestSupport.Causality(42);

        CommandResult result = CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 100,
            tick: 7,
            causality: commandCausality);

        CropTestSupport.AssertAccepted(result);
        Assert.Null(result.NewVersion);
        Assert.Equal(3, result.Events.Count);
        Assert.Equal("gsr.agriculture.crop-stage-changed", result.Events[0].Type.Value);
        Assert.Equal("gsr.agriculture.crop-quality-committed", result.Events[1].Type.Value);
        Assert.Equal("gsr.agriculture.crop-season-processed", result.Events[2].Type.Value);
        Assert.Equal([0U, 1U, 2U], result.Events.Select(item => item.Sequence).ToArray());
        Assert.Equal(3, result.Events.Select(item => item.Id).Distinct().Count());
        foreach (EventEnvelope envelope in result.Events)
        {
            Assert.Equal(CropTestSupport.World, envelope.World);
            Assert.Equal(7, envelope.SimulationTick);
            Assert.Equal(AgricultureEventSchemas.SimulationTickTimeDomain, envelope.TimeDomain);
            Assert.Equal(7, envelope.DomainTimestamp);
            Assert.Equal(plot, envelope.Source);
            Assert.Equal(commandCausality, envelope.Causality);
            Assert.Null(envelope.ParentEvent);
            Assert.Equal(0, envelope.CausalDepth);
            Assert.Equal(CropEventSchemas.SchemaVersion, envelope.SchemaVersion);
        }

        CropStageChanged stageChanged = CropTestSupport.DecodeStageChanged(result.Events[0]);
        Assert.Equal(cropId, stageChanged.CropId);
        Assert.Equal(plot, stageChanged.Plot);
        Assert.Equal("seedling", stageChanged.PreviousStageId);
        Assert.Equal("growing", stageChanged.GrowthStageId);
        Assert.Equal(2, stageChanged.NewVersion);
        CropQualityCommitted qualityCommitted = CropTestSupport.DecodeQualityCommitted(result.Events[1]);
        Assert.Equal(cropId, qualityCommitted.CropId);
        Assert.Equal(plot, qualityCommitted.Plot);
        Assert.Equal("calendar.main", qualityCommitted.CalendarKey);
        Assert.Equal("spring", qualityCommitted.SeasonKey);
        Assert.Equal(1, qualityCommitted.SeasonOrdinal);
        Assert.Equal(CropTestSupport.Raw(3_006_477_107L), qualityCommitted.Quality);
        Assert.Equal(CropQualityCalculator.Id, qualityCommitted.CalculatorId);
        Assert.Equal(CropQualityCalculator.Version, qualityCommitted.CalculatorVersion);
        Assert.Equal(CropQualityCalculator.ExplanationCodeValue, qualityCommitted.ExplanationCode);
        Assert.Equal(2, qualityCommitted.NewVersion);
        CropSeasonProcessed seasonProcessed = CropTestSupport.DecodeSeasonProcessed(result.Events[2]);
        Assert.Equal(cropId, seasonProcessed.CropId);
        Assert.Equal("spring", seasonProcessed.SeasonKey);
        Assert.Equal(1, seasonProcessed.SeasonOrdinal);
        Assert.Equal(2, seasonProcessed.NewVersion);

        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("growing", state.GrowthStageId);
        Assert.Equal(0, state.StageProgressTicks);
        Assert.Equal(2, state.Version);
        Assert.Equal(CropTestSupport.Raw(3_006_477_107L), state.Quality);
        Assert.Equal("spring", state.LastProcessedSeasonKey);
        Assert.Equal(1, state.LastProcessedSeasonOrdinal);
        Assert.Equal(CropQualityCalculator.Id, state.LastQualityCalculatorId);
        Assert.Equal(CropQualityCalculator.Version, state.LastQualityCalculatorVersion);
        Assert.Equal(CropQualityCalculator.ExplanationCodeValue, state.LastQualityExplanationCode);
        Assert.Equal(1UL, state.RngState.DrawCount);
        CropSeasonProcessingRecord record = Assert.Single(state.SeasonRecords);
        Assert.Equal("spring", record.SeasonKey);
        Assert.Equal(1, record.SeasonOrdinal);
        Assert.Equal(7, record.ProcessedTick);
        Assert.Equal(state.Quality, record.Quality);
        Assert.Equal(2, record.ResultingVersion);
        Assert.Equal(commandCausality, record.Causality);
        Assert.Equal(3U, environment.Processor.NextEventSequence);
        Result<CropState> decoded = CropStatePayloadCodec.Decode(state.StatePayload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(state, decoded.Value);
    }

    [Fact]
    public void ProcessCropSeason_NoStageAdvancePolicy_EmitsQualityAndSeasonOnly()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 0);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal(CropEventSchemas.CropQualityCommitted, result.Events[0].Schema);
        Assert.Equal(CropEventSchemas.CropSeasonProcessed, result.Events[1].Schema);
        Assert.Equal([0U, 1U], result.Events.Select(item => item.Sequence).ToArray());
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("seedling", state.GrowthStageId);
        Assert.Equal(2, state.Version);
        Assert.Equal(CropTestSupport.Half, state.Quality);
    }

    [Fact]
    public void ProcessCropSeason_DifferentCalendarKey_DoesNotProcessOtherCrops()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment, crop1, plot1, definition.Definition, calendarKey: "calendar.a"));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment, crop2, plot2, definition.Definition, calendarKey: "calendar.b", ordinal: 2));
        CropTestSupport.SetSoil(environment, plot1, Fixed64.One);
        CropTestSupport.SetSoil(environment, plot2, Fixed64.One);
        CropState crop2Before = environment.Processor.GetCropState(crop2).Value;

        CommandResult result = CropTestSupport.Season(environment, calendarKey: "calendar.a");

        CropTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.Events.Count);
        Assert.All(result.Events, envelope => Assert.Equal(crop1, envelope.DecodeStageChangedOrQualityOrSeasonCropId()));
        Assert.Equal(2, environment.Processor.GetCropState(crop1).Value.Version);
        Assert.Equal(crop2Before, environment.Processor.GetCropState(crop2).Value);
        Assert.Equal(0UL, environment.Processor.GetCropState(crop2).Value.RngState.DrawCount);
    }

    [Fact]
    public void ProcessCropSeason_MultipleMatchingCrops_ProcessesSortedByCropId()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop2, plot2, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop1, plot1, definition.Definition, ordinal: 2));
        CropTestSupport.SetSoil(environment, plot1, Fixed64.One);
        CropTestSupport.SetSoil(environment, plot2, Fixed64.One);

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertAccepted(result);
        Assert.Equal(6, result.Events.Count);
        Assert.Equal(crop1, CropTestSupport.DecodeQualityCommitted(result.Events[1]).CropId);
        Assert.Equal(crop2, CropTestSupport.DecodeQualityCommitted(result.Events[4]).CropId);
        Assert.Equal([0U, 1U, 2U, 3U, 4U, 5U], result.Events.Select(item => item.Sequence).ToArray());
        Assert.Equal(2, environment.Processor.GetCropState(crop1).Value.Version);
        Assert.Equal(2, environment.Processor.GetCropState(crop2).Value.Version);
    }

    [Fact]
    public void ProcessCropSeason_DuplicateSeasonDistinctCommand_AcceptedEmptyAndReplayReturnsOriginal()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        ProcessCropSeasonCommand originalCommand = CropTestSupport.SeasonCommand();
        CommandContext context = CropTestSupport.Context(tick: 3, causality: CropTestSupport.Causality(100));
        CommandResult first = environment.Processor.ProcessCropSeason(in originalCommand, in context);
        CropTestSupport.AssertAccepted(first);
        CropState afterFirst = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal(3, first.Events.Count);

        CommandResult duplicateDistinct = CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 101,
            key: "season.key.101",
            tick: 4);
        CommandResult replay = environment.Processor.ProcessCropSeason(in originalCommand, in context);

        CropTestSupport.AssertAccepted(duplicateDistinct);
        Assert.Empty(duplicateDistinct.Events);
        Assert.Null(duplicateDistinct.NewVersion);
        CropTestSupport.AssertAccepted(replay);
        Assert.Equal(first.Events.Count, replay.Events.Count);
        for (int index = 0; index < first.Events.Count; index++)
        {
            Assert.Equal(first.Events[index].Id, replay.Events[index].Id);
            Assert.Equal(first.Events[index].Sequence, replay.Events[index].Sequence);
            Assert.Equal(first.Events[index].Payload.ToArray(), replay.Events[index].Payload.ToArray());
        }

        Assert.Equal(afterFirst, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(3U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessCropSeason_SameOrdinalDifferentSeasonKey_RejectsConflict()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CropTestSupport.AssertAccepted(CropTestSupport.Season(environment));
        CropState before = environment.Processor.GetCropState(cropId).Value;

        CommandResult result = CropTestSupport.Season(
            environment,
            seasonKey: "summer",
            seasonOrdinal: 1,
            ordinal: 101,
            key: "season.key.101");

        CropTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "CropSeasonConflict");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
    }

    [Fact]
    public void ProcessCropSeason_RegressedOrdinal_Rejects()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CropTestSupport.AssertAccepted(CropTestSupport.Season(
            environment,
            seasonKey: "summer",
            seasonOrdinal: 2,
            ordinal: 100));
        CropState before = environment.Processor.GetCropState(cropId).Value;

        CommandResult result = CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 101,
            key: "season.key.101");

        CropTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "CropSeasonOrdinalRegressed");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
    }

    [Fact]
    public void ProcessCropSeason_FertilityThresholdChange_AffectsNextSeasonQuality()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 0);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CommandResult firstAmendment = Amend(environment, plot, Fixed64.FromInt64(1), expectedVersion: 1, ordinal: 1);
        Assert.True(firstAmendment.Accepted, firstAmendment.Reason);
        CommandResult seasonOne = CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 100);
        CropTestSupport.AssertAccepted(seasonOne);
        CropState afterSeasonOne = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal(CropTestSupport.Half, afterSeasonOne.Quality);
        CommandResult secondAmendment = Amend(environment, plot, Fixed64.FromInt64(1), expectedVersion: 2, ordinal: 2);
        Assert.True(secondAmendment.Accepted, secondAmendment.Reason);
        Assert.Equal(2, secondAmendment.Events.Count);
        Assert.Equal("gsr.agriculture.soil-fertility-threshold-crossed", secondAmendment.Events[1].Type.Value);

        CommandResult seasonTwo = CropTestSupport.Season(
            environment,
            seasonKey: "summer",
            seasonOrdinal: 2,
            ordinal: 101,
            key: "season.key.101");

        CropTestSupport.AssertAccepted(seasonTwo);
        CropState afterSeasonTwo = environment.Processor.GetCropState(cropId).Value;
        Assert.NotEqual(afterSeasonOne.Quality, afterSeasonTwo.Quality);
        Assert.Equal(CropTestSupport.Raw(3_006_477_107L), afterSeasonTwo.Quality);
        Assert.Equal(2, afterSeasonTwo.SeasonRecords.Count);
        Assert.Equal(2UL, afterSeasonTwo.RngState.DrawCount);
        Assert.Equal(3, afterSeasonTwo.Version);
        CropQualityCommitted committed = CropTestSupport.DecodeQualityCommitted(seasonTwo.Events[0]);
        Assert.Equal(CropTestSupport.Raw(3_006_477_107L), committed.Quality);
        Assert.Equal(3, committed.NewVersion);
    }

    [Fact]
    public void ProcessCropSeason_GoldenFormulaWithPartialSensitivity_MatchesExactRawQuality()
    {
        CropDefinition definition = CropTestSupport.Definition(
            baseQuality: CropTestSupport.Half,
            sensitivity: CropTestSupport.Half,
            stagesPerSeason: 0);
        StubSoilFertilityReader reader = new()
        {
            DefaultValue = CropTestSupport.Raw(Fixed64.One.Raw + CropTestSupport.Quarter.Raw),
        };
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment(
            [definition],
            reader: reader);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertAccepted(result);
        CropState state = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal(CropTestSupport.Raw(2_684_354_560L), state.Quality);
    }

    [Fact]
    public void ProcessCropSeason_CalculatorFailure_RejectsAtomicallyAndRollsBackRng()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        StubQualityCalculator calculator = new()
        {
            OnCalculate = _ => Result<CropQualityResult>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "CalculatorRejected",
                "stub rejected")),
        };
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment(
            [definition],
            calculator: calculator);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CropState before = environment.Processor.GetCropState(cropId).Value;
        RngStreamKey rngKey = new(
            CropTestSupport.World,
            cropId,
            CropRngContract.DefaultStreamName,
            CropRngContract.DefaultStreamVersion);
        RngStateDto laneBefore = environment.Random.Open(rngKey).Value.Capture();

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "CalculatorRejected");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(before.RngState, environment.Random.Open(rngKey).Value.Capture());
        Assert.Equal(laneBefore, environment.Random.Open(rngKey).Value.Capture());
        Assert.Equal(0U, environment.Processor.NextEventSequence);
        Assert.DoesNotContain(
            environment.Processor.ExportSnapshot().CommandIdempotencyRecords,
            record => record.Schema == AgricultureCommandSchemas.ProcessCropSeason);

        calculator.OnCalculate = null;
        CommandResult retry = CropTestSupport.Season(environment);
        CropTestSupport.AssertAccepted(retry);
        Assert.Equal(2, environment.Processor.GetCropState(cropId).Value.Version);
    }

    [Fact]
    public void ProcessCropSeason_InvalidQualityProvenance_RejectsContractViolationWithoutChanges()
    {
        CropDefinition definition = CropTestSupport.Definition();
        StubQualityCalculator calculator = new()
        {
            OnCalculate = _ => Result<CropQualityResult>.Success(new CropQualityResult(
                CropTestSupport.Half,
                "wrong.calculator",
                CropQualityCalculator.Version,
                CropQualityCalculator.ExplanationCodeValue)),
        };
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment(
            [definition],
            calculator: calculator);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CropState before = environment.Processor.GetCropState(cropId).Value;

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertRejected(
            result,
            ErrorCode.CoreInvariantViolation,
            "CropQualityResultContractViolation");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessCropSeason_OutOfRangeQualityResult_RejectsDomainRejectedWithoutChanges()
    {
        CropDefinition definition = CropTestSupport.Definition(
            stagesPerSeason: 0,
            maximumQuality: CropTestSupport.ThreeQuarters);
        StubQualityCalculator calculator = new()
        {
            OnCalculate = _ => Result<CropQualityResult>.Success(new CropQualityResult(
                Fixed64.One,
                CropQualityCalculator.Id,
                CropQualityCalculator.Version,
                CropQualityCalculator.ExplanationCodeValue)),
        };
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment(
            [definition],
            calculator: calculator);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CropState before = environment.Processor.GetCropState(cropId).Value;

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "CropQualityOutOfRange");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
    }

    [Fact]
    public void ProcessCropSeason_SoilReadFailure_RejectsAtomicallyAndRollsBackRng()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        StubSoilFertilityReader reader = new() { DefaultValue = Fixed64.One };
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment(
            [definition],
            reader: reader);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop1, plot1, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop2, plot2, definition.Definition, ordinal: 2));
        reader.FailingPlots.Add(plot2);
        CropState before1 = environment.Processor.GetCropState(crop1).Value;
        CropState before2 = environment.Processor.GetCropState(crop2).Value;
        RngStreamKey key1 = new(
            CropTestSupport.World,
            crop1,
            CropRngContract.DefaultStreamName,
            CropRngContract.DefaultStreamVersion);
        RngStateDto laneBefore1 = environment.Random.Open(key1).Value.Capture();

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertRejected(result, ErrorCode.NotFound, AgricultureErrorReasons.PlotNotFound);
        Assert.Equal(before1, environment.Processor.GetCropState(crop1).Value);
        Assert.Equal(before2, environment.Processor.GetCropState(crop2).Value);
        Assert.Equal(laneBefore1, environment.Random.Open(key1).Value.Capture());
        Assert.Equal(0U, environment.Processor.NextEventSequence);
        Assert.Equal(2, reader.ReadCount);
    }

    [Fact]
    public void ProcessCropSeason_PlotMissingOrRetired_RejectsAtomically()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop1, plot1, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop2, plot2, definition.Definition, ordinal: 2));
        Assert.True(environment.Plots.Retire(plot2, 1).IsSuccess);
        CropState before1 = environment.Processor.GetCropState(crop1).Value;
        CropState before2 = environment.Processor.GetCropState(crop2).Value;

        CommandResult retired = CropTestSupport.Season(environment);
        CropTestSupport.AssertRejected(retired, ErrorCode.DomainRejected, "CropPlotRetired");
        Assert.Equal(before1, environment.Processor.GetCropState(crop1).Value);
        Assert.Equal(before2, environment.Processor.GetCropState(crop2).Value);

        Assert.True(environment.Plots.RestoreSnapshot(Array.Empty<PlotSnapshot>()).IsSuccess);
        CommandResult missing = CropTestSupport.Season(environment, ordinal: 101, key: "season.key.101");
        CropTestSupport.AssertRejected(missing, ErrorCode.NotFound, "CropPlotNotFound");
        Assert.Equal(before1, environment.Processor.GetCropState(crop1).Value);
        Assert.Equal(0U, environment.Processor.NextEventSequence);
    }

    [Fact]
    public void ProcessCropSeason_AndGrowthTick_MissingDefinition_RejectedWithoutChanges()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropState before = environment.Processor.GetCropState(cropId).Value;
        CropGrowthProcessor incomplete = new(
            CropTestSupport.World,
            new CropDefinitionRegistry(),
            environment.Plots,
            environment.Calculator,
            environment.SoilReader,
            environment.Random,
            environment.Processor.Crops);
        ProcessCropSeasonCommand command = CropTestSupport.SeasonCommand();
        CommandContext context = CropTestSupport.Context(tick: 3);

        CommandResult seasonResult = incomplete.ProcessCropSeason(in command, in context);
        Result<CropGrowthTickResult> tickResult = incomplete.ProcessTick(CropTestSupport.Tick(5, 5));

        CropTestSupport.AssertRejected(seasonResult, ErrorCode.NotFound, "CropDefinitionNotFound");
        CropTestSupport.AssertFailure(tickResult, ErrorCode.NotFound, "CropDefinitionNotFound");
        Assert.Equal(before, environment.Processor.GetCropState(cropId).Value);
        Assert.Equal(0U, incomplete.NextEventSequence);
        Assert.Empty(incomplete.ExportSnapshot().TimeWatermarks);
    }

    [Fact]
    public void ProcessCropSeason_InvalidCommandAndContext_Rejects()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition));
        CommandContext context = CropTestSupport.Context();
        ProcessCropSeasonCommand baseCommand = CropTestSupport.SeasonCommand();

        ProcessCropSeasonCommand wrongSchema = baseCommand with
        {
            Schema = new Gsr.Abstractions.Serialization.SchemaId("gsr.other"),
        };
        ProcessCropSeasonCommand wrongVersion = baseCommand with { SchemaVersion = 2 };
        ProcessCropSeasonCommand emptyId = baseCommand with { Id = default };
        ProcessCropSeasonCommand emptyKey = baseCommand with { IdempotencyKey = CropTestSupport.Key(" ") };
        ProcessCropSeasonCommand emptyCausality = baseCommand with { Causality = default };
        ProcessCropSeasonCommand emptyCalendar = baseCommand with { CalendarKey = " " };
        ProcessCropSeasonCommand emptySeason = baseCommand with { SeasonKey = string.Empty };
        ProcessCropSeasonCommand zeroOrdinal = baseCommand with { SeasonOrdinal = 0 };
        CommandContext unauthorized = CropTestSupport.Context(authorized: false);
        CommandContext otherWorld = CropTestSupport.Context(world: CropTestSupport.OtherWorld);

        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in wrongSchema, in context),
            ErrorCode.SchemaMismatch,
            "CommandSchemaMismatch");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in wrongVersion, in context),
            ErrorCode.SchemaMismatch,
            "CommandSchemaMismatch");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in emptyId, in context),
            ErrorCode.ValidationFailed,
            "EmptyCommandId");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in emptyKey, in context),
            ErrorCode.ValidationFailed,
            "EmptyIdempotencyKey");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in emptyCausality, in context),
            ErrorCode.ValidationFailed,
            "EmptyCausality");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in emptyCalendar, in context),
            ErrorCode.ValidationFailed,
            "CropInvalidSeasonKey");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in emptySeason, in context),
            ErrorCode.ValidationFailed,
            "CropInvalidSeasonKey");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in zeroOrdinal, in context),
            ErrorCode.ValidationFailed,
            "CropInvalidSeasonOrdinal");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in baseCommand, in unauthorized),
            ErrorCode.PermissionDenied,
            "AgricultureCommitNotAuthorized");
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in baseCommand, in otherWorld),
            ErrorCode.WrongWorld,
            "CropWorldMismatch");
        ProcessCropSeasonCommand missingCommand = null!;
        CropTestSupport.AssertRejected(
            environment.Processor.ProcessCropSeason(in missingCommand, in context),
            ErrorCode.InvalidArgument,
            "InvalidCropCommand");
    }

    [Fact]
    public void ProcessCropSeason_ReusedKeyDifferentRequest_RejectsIdempotencyConflict()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            CropTestSupport.CropId(1),
            plot,
            definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CropTestSupport.AssertAccepted(CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 100,
            key: "shared.season.key"));
        CropState before = environment.Processor.GetCropState(CropTestSupport.CropId(1)).Value;

        CommandResult result = CropTestSupport.Season(
            environment,
            seasonKey: "summer",
            seasonOrdinal: 2,
            ordinal: 101,
            key: "shared.season.key");

        CropTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, "CropIdempotencyConflict");
        Assert.Equal(before, environment.Processor.GetCropState(CropTestSupport.CropId(1)).Value);
    }

    [Fact]
    public void ProcessCropSeason_StageAdvanceStopsAtFinalStage()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 10);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, cropId, plot, definition.Definition));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CommandResult first = CropTestSupport.Season(environment, seasonKey: "spring", seasonOrdinal: 1);
        CropTestSupport.AssertAccepted(first);
        Assert.Equal(3, first.Events.Count);
        CropStageChanged stageChanged = CropTestSupport.DecodeStageChanged(first.Events[0]);
        Assert.Equal("seedling", stageChanged.PreviousStageId);
        Assert.Equal("mature", stageChanged.GrowthStageId);
        CropState afterFirst = environment.Processor.GetCropState(cropId).Value;
        Assert.Equal("mature", afterFirst.GrowthStageId);
        Assert.Equal(0, afterFirst.StageProgressTicks);

        CommandResult second = CropTestSupport.Season(
            environment,
            seasonKey: "summer",
            seasonOrdinal: 2,
            ordinal: 101,
            key: "season.key.101");

        CropTestSupport.AssertAccepted(second);
        Assert.Equal(2, second.Events.Count);
        Assert.Equal(CropEventSchemas.CropQualityCommitted, second.Events[0].Schema);
        Assert.Equal("mature", environment.Processor.GetCropState(cropId).Value.GrowthStageId);
    }

    private static CommandResult Amend(
        CropTestSupport.CropEnvironment environment,
        ObjectRef plot,
        Fixed64 amount,
        long expectedVersion,
        ulong ordinal)
    {
        AddSoilAmendmentCommand command = new(
            CropTestSupport.CommandId(0x5000 + ordinal),
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            plot,
            amount,
            null,
            expectedVersion,
            CropTestSupport.Key($"amend.key.{ordinal}"),
            CropTestSupport.Causality(ordinal));
        CommandContext context = CropTestSupport.Context(tick: 1, causality: CropTestSupport.Causality(ordinal));
        return environment.SoilHandler.AddSoilAmendment(in command, in context);
    }
}

internal static class CropEventDecodeExtensions
{
    internal static StableId DecodeStageChangedOrQualityOrSeasonCropId(this EventEnvelope envelope)
    {
        if (envelope.Type == new EventTypeId(CropEventSchemas.StageChangedEventTypeIdValue))
        {
            return CropTestSupport.DecodeStageChanged(envelope).CropId;
        }

        if (envelope.Type == new EventTypeId(CropEventSchemas.QualityCommittedEventTypeIdValue))
        {
            return CropTestSupport.DecodeQualityCommitted(envelope).CropId;
        }

        return CropTestSupport.DecodeSeasonProcessed(envelope).CropId;
    }
}
