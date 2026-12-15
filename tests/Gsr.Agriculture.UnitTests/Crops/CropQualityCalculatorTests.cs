using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropQualityCalculatorTests
{
    private static CropQualityInput Input(
        Fixed64? baseQuality = null,
        Fixed64? soilFertility = null,
        Fixed64? sensitivity = null)
    {
        return CropTestSupport.QualityInput(
            CropTestSupport.Plot(1),
            CropTestSupport.CropId(1),
            CropTestSupport.DefRef(),
            baseQuality ?? CropTestSupport.Half,
            soilFertility ?? Fixed64.One,
            sensitivity ?? Fixed64.One);
    }

    [Fact]
    public void Calculate_NeutralFertility_ReturnsBaseQualityAndExactProvenance()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input();

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(CropTestSupport.Half, result.Value.Quality);
        Assert.Equal(CropQualityCalculator.Id, result.Value.CalculatorId);
        Assert.Equal(CropQualityCalculator.Version, result.Value.CalculatorVersion);
        Assert.Equal(CropQualityCalculator.ExplanationCodeValue, result.Value.ExplanationCode);
        Assert.Equal("gsr.agriculture.crop-quality.fertility-v1", calculator.CalculatorId);
        Assert.Equal(1, calculator.CalculatorVersion);
    }

    [Fact]
    public void Calculate_HighFertility_ClampsPositiveBonusToGoldenMaximum()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Half,
            soilFertility: CropTestSupport.Fixed(2),
            sensitivity: Fixed64.One);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(858_993_459L, CropQualityCalculator.MaximumFertilityBonus.Raw);
        Assert.Equal(CropTestSupport.Raw(2_147_483_648L + 858_993_459L), result.Value.Quality);
    }

    [Fact]
    public void Calculate_VeryHighFertility_SaturatesAtSameClampedBonus()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Half,
            soilFertility: CropTestSupport.Fixed(1_000_000),
            sensitivity: Fixed64.One);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(CropTestSupport.Raw(2_147_483_648L + 858_993_459L), result.Value.Quality);
    }

    [Fact]
    public void Calculate_LowFertility_ClampsNegativeBonusToGoldenMinimum()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Half,
            soilFertility: Fixed64.Zero,
            sensitivity: Fixed64.One);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(-429_496_729L, CropQualityCalculator.MinimumFertilityBonus.Raw);
        Assert.Equal(CropTestSupport.Raw(2_147_483_648L - 429_496_729L), result.Value.Quality);
    }

    [Fact]
    public void Calculate_PartialFertilitySensitivity_AppliesExactGoldenFormula()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Half,
            soilFertility: CropTestSupport.Fixed(2),
            sensitivity: CropTestSupport.Raw(429_496_730L));

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(CropTestSupport.Raw(2_147_483_648L + 429_496_730L), result.Value.Quality);
    }

    [Fact]
    public void Calculate_ResultBelowZero_ClampsToMinimumQuality()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Raw(100_000_000L),
            soilFertility: Fixed64.Zero,
            sensitivity: Fixed64.One);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(Fixed64.Zero, result.Value.Quality);
    }

    [Fact]
    public void Calculate_ResultAboveOne_ClampsToMaximumQuality()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Raw(Fixed64.One.Raw - 100_000_000L),
            soilFertility: CropTestSupport.Fixed(2),
            sensitivity: Fixed64.One);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(Fixed64.One, result.Value.Quality);
    }

    [Fact]
    public void Calculate_ZeroSensitivity_ReturnsBaseQuality()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.ThreeQuarters,
            soilFertility: CropTestSupport.Fixed(100),
            sensitivity: Fixed64.Zero);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(CropTestSupport.ThreeQuarters, result.Value.Quality);
    }

    [Fact]
    public void Calculate_NegativeSensitivity_AppliesInverseBonusClamp()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Half,
            soilFertility: CropTestSupport.Fixed(2),
            sensitivity: Fixed64.FromInt64(-1));

        Result<CropQualityResult> result = calculator.Calculate(in input);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(CropTestSupport.Raw(2_147_483_648L - 429_496_729L), result.Value.Quality);
    }

    [Fact]
    public void Calculate_OverflowingFixed64Product_ReturnsDomainRejectedFailure()
    {
        CropQualityCalculator calculator = new();
        Fixed64 huge = Fixed64.FromRaw(1L << 48);
        CropQualityInput input = Input(
            soilFertility: huge,
            sensitivity: huge);

        Result<CropQualityResult> result = calculator.Calculate(in input);

        AssertFailure(result, ErrorCode.DomainRejected, "CropQualityValueOverflow");
    }

    [Fact]
    public void Calculate_NullInput_ReturnsInvalidArgumentFailure()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput missing = null!;

        Result<CropQualityResult> result = calculator.Calculate(in missing);

        AssertFailure(result, ErrorCode.InvalidArgument, "CropInvalidQualityInput");
    }

    [Fact]
    public void Calculate_InvalidPlotOrDefinitionReference_ReturnsFailure()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput badPlot = Input() with { Plot = default };
        CropQualityInput badDefinition = Input() with
        {
            CropDefinition = new DefinitionRef(default, new DefinitionVersion(1, 0, 0), "hash-1"),
        };

        AssertFailure(calculator.Calculate(in badPlot), ErrorCode.ValidationFailed, "InvalidPlotReference");
        AssertFailure(calculator.Calculate(in badDefinition), ErrorCode.ValidationFailed, "InvalidCropDefinitionReference");
    }

    [Fact]
    public void Calculate_InvalidKeysAndOrdinal_ReturnsFailure()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput badCalendar = Input() with { CalendarKey = " " };
        CropQualityInput badSeason = Input() with { SeasonKey = string.Empty };
        CropQualityInput badOrdinal = Input() with { SeasonOrdinal = 0 };

        AssertFailure(calculator.Calculate(in badCalendar), ErrorCode.ValidationFailed, "CropInvalidSeasonKey");
        AssertFailure(calculator.Calculate(in badSeason), ErrorCode.ValidationFailed, "CropInvalidSeasonKey");
        AssertFailure(calculator.Calculate(in badOrdinal), ErrorCode.ValidationFailed, "CropInvalidSeasonOrdinal");
    }

    [Fact]
    public void Calculate_InvalidBaseQualityAndVersions_ReturnsFailure()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput negativeBase = Input(baseQuality: CropTestSupport.Raw(-1));
        CropQualityInput tooHighBase = Input(baseQuality: CropTestSupport.Raw(Fixed64.One.Raw + 1));
        CropQualityInput badPlotVersion = Input() with { PlotVersion = 0 };
        CropQualityInput badCropVersion = Input() with { CropVersion = 0 };

        AssertFailure(calculator.Calculate(in negativeBase), ErrorCode.ValidationFailed, "CropInvalidQualityInput");
        AssertFailure(calculator.Calculate(in tooHighBase), ErrorCode.ValidationFailed, "CropInvalidQualityInput");
        AssertFailure(calculator.Calculate(in badPlotVersion), ErrorCode.ValidationFailed, "CropInvalidQualityInput");
        AssertFailure(calculator.Calculate(in badCropVersion), ErrorCode.ValidationFailed, "CropInvalidQualityInput");
    }

    [Fact]
    public void Calculate_InvalidCropIdAndEmptyInput_ReturnsFailure()
    {
        CropQualityCalculator calculator = new();
        CropQualityInput emptyCrop = Input() with { CropId = default };

        AssertFailure(calculator.Calculate(in emptyCrop), ErrorCode.ValidationFailed, "CropInvalidQualityInput");
    }

    [Fact]
    public void Calculate_SameInputAcrossInstancesAndOrder_ReturnsIdenticalResult()
    {
        CropQualityCalculator first = new();
        CropQualityCalculator second = new();
        CropQualityInput input = Input(
            baseQuality: CropTestSupport.Half,
            soilFertility: CropTestSupport.Fixed(2),
            sensitivity: CropTestSupport.Raw(429_496_730L));

        Result<CropQualityResult> firstResult = first.Calculate(in input);
        Result<CropQualityResult> secondResult = second.Calculate(in input);
        Result<CropQualityResult> repeatedFirst = first.Calculate(in input);

        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsSuccess);
        Assert.True(repeatedFirst.IsSuccess);
        Assert.Equal(firstResult.Value, secondResult.Value);
        Assert.Equal(firstResult.Value, repeatedFirst.Value);
    }

    private static void AssertFailure<T>(Result<T> result, ErrorCode code, string reasonPrefix)
    {
        Assert.False(result.IsSuccess, "Result unexpectedly succeeded.");
        Assert.Equal(code, result.Error.Code);
        Assert.StartsWith(reasonPrefix, result.Error.Message, StringComparison.Ordinal);
    }
}
