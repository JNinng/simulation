using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;

namespace Gsr.Domains.Agriculture.Runtime
{
    /// <summary>
    /// Pure, stateless, deterministic crop quality calculator implementing <see cref="ICropQualityCalculator"/>.
    /// The fixed v1 formula is:
    /// <code>
    /// fertilityBonus = clamp((soilFertility - 1.0) * fertilitySensitivity, -0.10, +0.20)
    /// quality        = clamp(baseQuality + fertilityBonus, 0.0, 1.0)
    /// </code>
    /// All arithmetic uses checked Q32.32 <see cref="Fixed64"/> operations with
    /// <see cref="FixedRoundingMode.ToEven"/>; overflow is rejected rather than wrapped or masked. The class holds
    /// no mutable state, uses no wall clock and no ambient random source, so identical inputs always produce
    /// identical results regardless of instance or call order.
    /// </summary>
    public sealed class CropQualityCalculator : ICropQualityCalculator
    {
        /// <summary>Stable calculator identifier persisted in crop state and events.</summary>
        public const string Id = "gsr.agriculture.crop-quality.fertility-v1";

        /// <summary>Stable calculator version persisted in crop state and events.</summary>
        public const int Version = 1;

        /// <summary>Stable explanation code describing the v1 fertility-adjusted formula.</summary>
        public const string ExplanationCodeValue = "gsr.agriculture.crop-quality.fertility-adjusted.v1";

        /// <summary>Canonical minimum clamped bonus raw value (-0.10 truncated toward zero in Q32.32).</summary>
        public const long MinimumFertilityBonusRaw = -429_496_729L;

        /// <summary>Canonical maximum clamped bonus raw value (+0.20 truncated toward zero in Q32.32).</summary>
        public const long MaximumFertilityBonusRaw = 858_993_459L;

        /// <summary>Reference soil fertility (1.0) at which the fertility bonus is zero.</summary>
        public static Fixed64 ReferenceFertility => Fixed64.One;

        /// <summary>Inclusive minimum fruit quality (0.0).</summary>
        public static Fixed64 MinimumQuality => Fixed64.Zero;

        /// <summary>Inclusive maximum fruit quality (1.0).</summary>
        public static Fixed64 MaximumQuality => Fixed64.One;

        /// <summary>Minimum fertility bonus (-0.10).</summary>
        public static Fixed64 MinimumFertilityBonus => new(MinimumFertilityBonusRaw);

        /// <summary>Maximum fertility bonus (+0.20).</summary>
        public static Fixed64 MaximumFertilityBonus => new(MaximumFertilityBonusRaw);

        /// <inheritdoc />
        public string CalculatorId => Id;

        /// <inheritdoc />
        public int CalculatorVersion => Version;

        /// <inheritdoc />
        public Result<CropQualityResult> Calculate(in CropQualityInput input)
        {
            if (input is null)
            {
                return Failure(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.CropInvalidQualityInput,
                    "Crop quality input is null.");
            }

            Result<Unit> plotResult = AgricultureContractValidation.ValidatePlotReference(
                input.Plot,
                "Crop quality input plot reference");
            if (!plotResult.IsSuccess)
            {
                return Result<CropQualityResult>.Failure(plotResult.Error);
            }

            if (input.CropId.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidQualityInput,
                    "Crop quality input CropId is empty.");
            }

            Result<Unit> definitionRefResult = CropDefinitionValidator.ValidateDefinitionReference(
                input.CropDefinition,
                "Crop quality input definition reference");
            if (!definitionRefResult.IsSuccess)
            {
                return Result<CropQualityResult>.Failure(definitionRefResult.Error);
            }

            if (!CropContractValidation.IsValidStableKey(input.CalendarKey) ||
                !CropContractValidation.IsValidStableKey(input.SeasonKey))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "Crop quality input calendar or season key is empty or invalid.");
            }

            if (input.SeasonOrdinal <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonOrdinal,
                    $"Crop quality input SeasonOrdinal must be positive, got {input.SeasonOrdinal}.");
            }

            if (input.BaseQuality.Raw < MinimumQuality.Raw || input.BaseQuality.Raw > MaximumQuality.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidQualityInput,
                    "Crop quality input BaseQuality must lie in [0, 1].");
            }

            if (input.PlotVersion < 1 || input.CropVersion < 1)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidQualityInput,
                    $"Crop quality input versions must be positive, got plot {input.PlotVersion} and crop {input.CropVersion}.");
            }

            try
            {
                Fixed64 variance = FixedMath.Subtract(input.SoilFertility, ReferenceFertility);
                Fixed64 rawBonus = FixedMath.Multiply(variance, input.FertilitySensitivity, FixedRoundingMode.ToEven);
                Fixed64 bonus = FixedMath.Clamp(rawBonus, MinimumFertilityBonus, MaximumFertilityBonus);
                Fixed64 combined = FixedMath.Add(input.BaseQuality, bonus);
                Fixed64 quality = FixedMath.Clamp(combined, MinimumQuality, MaximumQuality);
                return Result<CropQualityResult>.Success(new CropQualityResult(
                    quality,
                    Id,
                    Version,
                    ExplanationCodeValue));
            }
            catch (OverflowException)
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    CropErrorReasons.CropQualityValueOverflow,
                    "Crop quality calculation overflowed Fixed64.");
            }
        }

        private static Result<CropQualityResult> Failure(ErrorCode code, string message, string detail)
            => Result<CropQualityResult>.Failure(new GsrError(code, message, detail));
    }
}
