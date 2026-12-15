using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Fields.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class SoilContractTests
{
    [Fact]
    public void AgricultureCommandSchemas_ExposeStableApiDomain005Values()
    {
        Assert.Equal("gsr.agriculture.process-crop-season", AgricultureCommandSchemas.ProcessCropSeason.Value);
        Assert.Equal(1, AgricultureCommandSchemas.ProcessCropSeasonVersion);
        Assert.Equal("gsr.agriculture.add-soil-amendment", AgricultureCommandSchemas.AddSoilAmendment.Value);
        Assert.Equal(1, AgricultureCommandSchemas.AddSoilAmendmentVersion);
        Assert.Equal("gsr.agriculture.add-soil-amendments", AgricultureCommandSchemas.AddSoilAmendments.Value);
        Assert.Equal(1, AgricultureCommandSchemas.AddSoilAmendmentsVersion);
    }

    [Fact]
    public void SoilEvents_ExposeStableTypeIdsAndSchemas()
    {
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilFertilityChanged changed = new(plot, Fixed64.Zero, SoilTestSupport.Fixed(1), 2);
        SoilFertilityThresholdCrossed crossed = new(plot, "mid", Fixed64.Zero, SoilTestSupport.Fixed(1), 2);

        Assert.Equal("gsr.agriculture.soil-fertility-changed", changed.TypeId.Value);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", AgricultureEventSchemas.SoilFertilityChanged.Value);
        Assert.Equal("gsr.agriculture.soil-fertility-threshold-crossed", crossed.TypeId.Value);
        Assert.Equal(
            "gsr.agriculture.soil-fertility-threshold-crossed",
            AgricultureEventSchemas.SoilFertilityThresholdCrossed.Value);
        Assert.Equal(new TimeDomainId("gsr.tick"), AgricultureEventSchemas.SimulationTickTimeDomain);
    }

    [Fact]
    public void ApiDomain005Commands_ImplementICommandWithExpectedSchemas()
    {
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        ICommand amendment = new AddSoilAmendmentCommand(
            SoilTestSupport.CommandId(1),
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            plot,
            SoilTestSupport.Fixed(1),
            null,
            1,
            SoilTestSupport.Key("key"),
            SoilTestSupport.Causality());
        ICommand season = new ProcessCropSeasonCommand(
            SoilTestSupport.CommandId(2),
            AgricultureCommandSchemas.ProcessCropSeason,
            AgricultureCommandSchemas.ProcessCropSeasonVersion,
            "calendar.main",
            "season.spring",
            1,
            SoilTestSupport.Key("season.key"),
            SoilTestSupport.Causality());

        Assert.Equal(new SchemaId("gsr.agriculture.add-soil-amendment"), amendment.Schema);
        Assert.Equal(1, amendment.SchemaVersion);
        Assert.Equal(new SchemaId("gsr.agriculture.process-crop-season"), season.Schema);
        Assert.Equal(1, season.SchemaVersion);
    }

    [Fact]
    public void ApiDomain005CropContracts_PreserveFieldShapes()
    {
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        DefinitionRef cropDefinition = new(
            DefinitionId.Create("gsr.crops", "wheat").Value,
            new DefinitionVersion(1, 0, 0),
            "hash");
        CropQualityInput input = new(
            plot,
            new StableId(0x1, 0x2),
            cropDefinition,
            "calendar.main",
            "season.spring",
            3,
            SoilTestSupport.Fixed(1),
            SoilTestSupport.Fixed(2),
            SoilTestSupport.Fixed(3),
            2,
            4);
        CropQualityResult result = new(SoilTestSupport.Fixed(5), "gsr.calculator.sample", 1, "ok");
        CropInstance crop = new(
            new StableId(0x1, 0x2),
            plot,
            cropDefinition,
            "growth.seedling",
            "calendar.main",
            "season.spring",
            3,
            SoilTestSupport.Fixed(5),
            1);

        Assert.Equal(3, input.SeasonOrdinal);
        Assert.Equal("ok", result.ExplanationCode);
        Assert.Equal(1, crop.Version);
        Assert.NotNull(typeof(ICropQualityCalculator));
        Assert.NotNull(typeof(IAgricultureCommandService));
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateNonFixed64Field_ReturnsValidationFailed()
    {
        FieldDefinition field = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Int32,
            1000,
            4,
            false,
            Fixed64.Zero,
            SoilTestSupport.Fixed(10));

        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(field, []);

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidFieldDefinition);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateDuplicateThresholdIds_ReturnsDuplicateIdentity()
    {
        FieldDefinition field = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            4,
            false,
            Fixed64.Zero,
            SoilTestSupport.Fixed(10));

        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(
            field,
            [SoilTestSupport.Threshold("dup", 2), SoilTestSupport.Threshold("dup", 3)]);

        SoilTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, AgricultureErrorReasons.DuplicateThresholdId);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateInvalidThresholdId_ReturnsValidationFailed()
    {
        FieldDefinition field = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            4,
            false,
            Fixed64.Zero,
            SoilTestSupport.Fixed(10));

        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(
            field,
            [new SoilFertilityThreshold(" ", SoilTestSupport.Fixed(1))]);

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidThresholdId);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateNullField_ReturnsInvalidArgument()
    {
        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(null, []);

        SoilTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, AgricultureErrorReasons.NullFieldDefinition);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateNullThresholdList_ReturnsInvalidArgument()
    {
        FieldDefinition field = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            4,
            false,
            Fixed64.Zero,
            SoilTestSupport.Fixed(10));

        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(field, null);

        SoilTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, AgricultureErrorReasons.InvalidThresholdList);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateInvalidRange_ReturnsValidationFailed()
    {
        FieldDefinition field = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            4,
            false,
            SoilTestSupport.Fixed(10),
            SoilTestSupport.Fixed(0));

        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(field, []);

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidFieldDefinition);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_CreateInvalidChunkEdge_ReturnsValidationFailed()
    {
        FieldDefinition field = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            0,
            false,
            SoilTestSupport.Fixed(0),
            SoilTestSupport.Fixed(1));

        Result<SoilFertilityFieldDefinition> result = SoilFertilityFieldDefinition.Create(field, []);

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidFieldDefinition);
    }

    [Fact]
    public void SoilFertilityFieldDefinition_Thresholds_AreCanonicallySorted()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds:
            [
                SoilTestSupport.Threshold("z", 9),
                SoilTestSupport.Threshold("a", 3),
                SoilTestSupport.Threshold("b", 3),
            ]);

        Assert.Equal(
            ["a", "b", "z"],
            definition.Thresholds.Select(threshold => threshold.ThresholdId).ToArray());
        Assert.True(definition.Validate().IsSuccess);
    }

    [Fact]
    public void SoilFertilityFields_RegisterNullStore_ReturnsInvalidArgument()
    {
        Result<Unit> result = SoilFertilityFields.Register(null, null);

        SoilTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, AgricultureErrorReasons.InvalidFieldDefinition);
    }

    [Fact]
    public void SoilFertilityFields_RegisterNullDefinition_ReturnsInvalidArgument()
    {
        Result<Unit> result = SoilFertilityFields.Register(new FieldStore(), null);

        SoilTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, AgricultureErrorReasons.NullFieldDefinition);
    }

    [Fact]
    public void SoilFertilityFields_RegisterDuplicateField_ReturnsDuplicateIdentity()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        FieldStore store = SoilTestSupport.Store(definition);

        Result<Unit> result = SoilFertilityFields.Register(store, definition);

        SoilTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, FieldErrorReasons.FieldAlreadyRegistered);
    }

    [Fact]
    public void SoilFertilityCommandHandler_ImplementsTypedRuntimeCommandHandler()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        ICommandHandler<AddSoilAmendmentCommand> typedHandler = handler;
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 2, expectedVersion: 1, ordinal: 1);
        CommandContext context = SoilTestSupport.Context();

        CommandResult result = typedHandler.Handle(in command, in context);

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.NewVersion);
    }
}
