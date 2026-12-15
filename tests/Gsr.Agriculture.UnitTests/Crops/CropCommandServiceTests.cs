using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropCommandServiceTests
{
    [Fact]
    public void AgricultureCommandService_SoilAndCropOperations_DelegateAndSucceed()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 1);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        IAgricultureCommandService service = environment.Service;
        StableId cropId = CropTestSupport.CropId(1);

        Result<long> initialPlotVersion = service.ReadPlotVersion(plot);
        Result<Fixed64> initialSoil = service.ReadSoilFertility(plot);
        AddSoilAmendmentCommand amendment = new(
            CropTestSupport.CommandId(0x6001),
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            plot,
            Fixed64.FromInt64(1),
            null,
            1,
            CropTestSupport.Key("service.amend.1"),
            CropTestSupport.Causality(1));
        CommandContext context = CropTestSupport.Context(tick: 2, causality: CropTestSupport.Causality(1));
        CommandResult amended = service.AddSoilAmendment(in amendment, in context);
        Result<long> amendedPlotVersion = service.ReadPlotVersion(plot);
        Result<Fixed64> amendedSoil = service.ReadSoilFertility(plot);
        CommandResult sowed = environment.Service.SowCrop(
            CropTestSupport.SowCommand(cropId, plot, definition.Definition),
            in context);
        Result<CropInstance> beforeSeason = service.GetCrop(cropId);
        ProcessCropSeasonCommand seasonCommand = CropTestSupport.SeasonCommand();
        CommandResult season = service.ProcessCropSeason(in seasonCommand, in context);
        Result<CropInstance> afterSeason = service.GetCrop(cropId);
        CropQualityResult quality = new(
            CropTestSupport.ThreeQuarters,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);
        Result<Unit> committed = service.CommitCropQuality(
            cropId,
            2,
            quality,
            "calendar.main",
            "summer",
            2,
            CropTestSupport.Key("service.quality.1"));
        Result<CropInstance> afterDirectCommit = service.GetCrop(cropId);
        Result<CropInstance> unknown = service.GetCrop(CropTestSupport.CropId(99));

        Assert.True(initialPlotVersion.IsSuccess && initialPlotVersion.Value == 1);
        Assert.True(initialSoil.IsSuccess && initialSoil.Value == Fixed64.Zero);
        CropTestSupport.AssertAccepted(amended);
        Assert.Equal(2, amended.NewVersion);
        Assert.True(amendedPlotVersion.IsSuccess && amendedPlotVersion.Value == 2);
        Assert.True(amendedSoil.IsSuccess && amendedSoil.Value == Fixed64.One);
        CropTestSupport.AssertAccepted(sowed);
        Assert.True(beforeSeason.IsSuccess);
        Assert.Equal(1, beforeSeason.Value.Version);
        CropTestSupport.AssertAccepted(season);
        Assert.Equal(3, season.Events.Count);
        Assert.True(afterSeason.IsSuccess);
        Assert.Equal(2, afterSeason.Value.Version);
        Assert.Equal(CropTestSupport.Half, afterSeason.Value.Quality);
        Assert.Equal("spring", afterSeason.Value.LastProcessedSeasonKey);
        Assert.Equal(1, afterSeason.Value.LastProcessedSeasonOrdinal);
        Assert.True(committed.IsSuccess, committed.Error.Message);
        Assert.True(afterDirectCommit.IsSuccess);
        Assert.Equal(3, afterDirectCommit.Value.Version);
        Assert.Equal(CropTestSupport.ThreeQuarters, afterDirectCommit.Value.Quality);
        Assert.Equal("summer", afterDirectCommit.Value.LastProcessedSeasonKey);
        Assert.Equal(2, afterDirectCommit.Value.LastProcessedSeasonOrdinal);
        CropTestSupport.AssertFailure(unknown, ErrorCode.NotFound, "CropNotFound");
    }

    [Fact]
    public void AgricultureCommandService_InvalidCropAndSeasonCommands_DelegateRejections()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        IAgricultureCommandService service = environment.Service;
        CommandContext context = CropTestSupport.Context();
        SowCropCommand invalidSow = CropTestSupport.SowCommand(
            CropTestSupport.CropId(1),
            plot,
            definition.Definition) with
        {
            Schema = new Gsr.Abstractions.Serialization.SchemaId("other"),
        };
        CommandResult sowResult = environment.Service.SowCrop(in invalidSow, in context);
        CropTestSupport.AssertAccepted(environment.Service.SowCrop(
            CropTestSupport.SowCommand(CropTestSupport.CropId(1), plot, definition.Definition),
            in context));
        ProcessCropSeasonCommand invalidSeason = CropTestSupport.SeasonCommand() with { SeasonOrdinal = 0 };

        CommandResult seasonResult = service.ProcessCropSeason(in invalidSeason, in context);

        CropTestSupport.AssertRejected(sowResult, ErrorCode.SchemaMismatch, "CommandSchemaMismatch");
        CropTestSupport.AssertRejected(seasonResult, ErrorCode.ValidationFailed, "CropInvalidSeasonOrdinal");
    }
}
