using Gsr.Abstractions.Numerics;
using Xunit;

namespace Gsr.Attributes.UnitTests.Definitions;

public sealed class Fixed64GoldenVectorTests
{
    private const long Q = 1L << 32;

    [Fact]
    public void Constants_Q32Point32Contract_ExposesFixedRawLayout()
    {
        Assert.Equal(32, Fixed64.FractionalBits);
        Assert.Equal(0, Fixed64.Zero.Raw);
        Assert.Equal(Q, Fixed64.One.Raw);
    }

    [Fact]
    public void EnumValues_DefinedRoundingModes_MatchContractNumbers()
    {
        Assert.Equal(1, (byte)FixedRoundingMode.TowardZero);
        Assert.Equal(2, (byte)FixedRoundingMode.Floor);
        Assert.Equal(3, (byte)FixedRoundingMode.Ceiling);
        Assert.Equal(4, (byte)FixedRoundingMode.ToEven);
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1L, 4294967296L)]
    [InlineData(-1L, -4294967296L)]
    [InlineData(2147483647L, 9223372032559808512L)]
    [InlineData(-2147483648L, -9223372036854775808L)]
    public void FromInt64_RepresentableGoldenValues_ReturnScaledRaw(long value, long expectedRaw)
    {
        Fixed64 result = Fixed64.FromInt64(value);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(2147483648L)]
    [InlineData(-2147483649L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void FromInt64_OutsideQ32Point32Range_ThrowsOverflowException(long value)
    {
        Assert.Throws<OverflowException>(() => Fixed64.FromInt64(value));
    }

    [Theory]
    [InlineData(0L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(4294967296L, FixedRoundingMode.TowardZero, 1L)]
    [InlineData(6442450944L, FixedRoundingMode.TowardZero, 1L)]
    [InlineData(6442450944L, FixedRoundingMode.Floor, 1L)]
    [InlineData(6442450944L, FixedRoundingMode.Ceiling, 2L)]
    [InlineData(6442450944L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(-4294967296L, FixedRoundingMode.TowardZero, -1L)]
    [InlineData(-6442450944L, FixedRoundingMode.TowardZero, -1L)]
    [InlineData(-6442450944L, FixedRoundingMode.Floor, -2L)]
    [InlineData(-6442450944L, FixedRoundingMode.Ceiling, -1L)]
    [InlineData(-6442450944L, FixedRoundingMode.ToEven, -2L)]
    public void ToInt64_GoldenPositiveAndNegativeValues_ApplySelectedRoundingMode(
        long raw,
        FixedRoundingMode mode,
        long expected)
    {
        long result = Fixed64.ToInt64(Fixed64.FromRaw(raw), mode);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(2147483648L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(2147483648L, FixedRoundingMode.Floor, 0L)]
    [InlineData(2147483648L, FixedRoundingMode.Ceiling, 1L)]
    [InlineData(2147483648L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(-2147483648L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(-2147483648L, FixedRoundingMode.Floor, -1L)]
    [InlineData(-2147483648L, FixedRoundingMode.Ceiling, 0L)]
    [InlineData(-2147483648L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(6442450944L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(6442450944L, FixedRoundingMode.Floor, 1L)]
    [InlineData(6442450944L, FixedRoundingMode.Ceiling, 2L)]
    [InlineData(6442450944L, FixedRoundingMode.TowardZero, 1L)]
    [InlineData(-6442450944L, FixedRoundingMode.ToEven, -2L)]
    [InlineData(-6442450944L, FixedRoundingMode.Floor, -2L)]
    [InlineData(-6442450944L, FixedRoundingMode.Ceiling, -1L)]
    [InlineData(-6442450944L, FixedRoundingMode.TowardZero, -1L)]
    public void ToInt64_HalfRawTies_ApplyAllFourRoundingModes(
        long raw,
        FixedRoundingMode mode,
        long expected)
    {
        long result = Fixed64.ToInt64(Fixed64.FromRaw(raw), mode);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(long.MinValue, FixedRoundingMode.TowardZero, -2147483648L)]
    [InlineData(long.MinValue, FixedRoundingMode.Floor, -2147483648L)]
    [InlineData(long.MinValue, FixedRoundingMode.Ceiling, -2147483648L)]
    [InlineData(long.MinValue, FixedRoundingMode.ToEven, -2147483648L)]
    [InlineData(long.MaxValue, FixedRoundingMode.TowardZero, 2147483647L)]
    [InlineData(long.MaxValue, FixedRoundingMode.Floor, 2147483647L)]
    [InlineData(long.MaxValue, FixedRoundingMode.Ceiling, 2147483648L)]
    [InlineData(long.MaxValue, FixedRoundingMode.ToEven, 2147483648L)]
    public void ToInt64_MinAndMaxRaw_ReturnBoundaryIntegers(
        long raw,
        FixedRoundingMode mode,
        long expected)
    {
        long result = Fixed64.ToInt64(Fixed64.FromRaw(raw), mode);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void FromRaw_MinMaxRaw_PreservesExactBits()
    {
        Assert.Equal(long.MinValue, Fixed64.FromRaw(long.MinValue).Raw);
        Assert.Equal(long.MaxValue, Fixed64.FromRaw(long.MaxValue).Raw);
    }

    [Theory]
    [InlineData(6442450944L, -1073741824L, 5368709120L)]
    [InlineData(-6442450944L, 1073741824L, -5368709120L)]
    [InlineData(long.MaxValue, 0L, long.MaxValue)]
    [InlineData(long.MinValue, 0L, long.MinValue)]
    public void Add_GoldenPositiveAndNegativeValues_ReturnExactRawSum(
        long leftRaw,
        long rightRaw,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Add(Fixed64.FromRaw(leftRaw), Fixed64.FromRaw(rightRaw));

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MaxValue, long.MaxValue)]
    [InlineData(long.MinValue, -1L)]
    [InlineData(long.MinValue, long.MinValue)]
    public void Add_OutOfLongRange_ThrowsOverflowException(long leftRaw, long rightRaw)
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Add(Fixed64.FromRaw(leftRaw), Fixed64.FromRaw(rightRaw)));
    }

    [Theory]
    [InlineData(6442450944L, -1073741824L, 7516192768L)]
    [InlineData(-6442450944L, 1073741824L, -7516192768L)]
    [InlineData(long.MaxValue, 0L, long.MaxValue)]
    [InlineData(long.MinValue, 0L, long.MinValue)]
    [InlineData(long.MinValue, long.MinValue, 0L)]
    public void Subtract_GoldenPositiveAndNegativeValues_ReturnExactRawDifference(
        long leftRaw,
        long rightRaw,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Subtract(Fixed64.FromRaw(leftRaw), Fixed64.FromRaw(rightRaw));

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(long.MaxValue, -1L)]
    [InlineData(long.MinValue, 1L)]
    [InlineData(long.MaxValue, long.MinValue)]
    public void Subtract_OutOfLongRange_ThrowsOverflowException(long leftRaw, long rightRaw)
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Subtract(Fixed64.FromRaw(leftRaw), Fixed64.FromRaw(rightRaw)));
    }

    [Theory]
    [InlineData(6442450944L, 8589934592L, 12884901888L)]
    [InlineData(-6442450944L, 2147483648L, -3221225472L)]
    [InlineData(6442450944L, -2147483648L, -3221225472L)]
    [InlineData(-6442450944L, -8589934592L, 12884901888L)]
    [InlineData(long.MaxValue, 4294967296L, long.MaxValue)]
    [InlineData(long.MinValue, 4294967296L, long.MinValue)]
    [InlineData(123456789L, 0L, 0L)]
    public void Multiply_GoldenPositiveAndNegativeValues_ReturnExactRawProduct(
        long leftRaw,
        long rightRaw,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Multiply(
            Fixed64.FromRaw(leftRaw),
            Fixed64.FromRaw(rightRaw),
            FixedRoundingMode.ToEven);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(1L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(1L, FixedRoundingMode.Floor, 0L)]
    [InlineData(1L, FixedRoundingMode.Ceiling, 1L)]
    [InlineData(1L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(3L, FixedRoundingMode.TowardZero, 1L)]
    [InlineData(3L, FixedRoundingMode.Floor, 1L)]
    [InlineData(3L, FixedRoundingMode.Ceiling, 2L)]
    [InlineData(3L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(-3L, FixedRoundingMode.TowardZero, -1L)]
    [InlineData(-3L, FixedRoundingMode.Floor, -2L)]
    [InlineData(-3L, FixedRoundingMode.Ceiling, -1L)]
    [InlineData(-3L, FixedRoundingMode.ToEven, -2L)]
    [InlineData(5L, FixedRoundingMode.TowardZero, 2L)]
    [InlineData(5L, FixedRoundingMode.Floor, 2L)]
    [InlineData(5L, FixedRoundingMode.Ceiling, 3L)]
    [InlineData(5L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(-5L, FixedRoundingMode.TowardZero, -2L)]
    [InlineData(-5L, FixedRoundingMode.Floor, -3L)]
    [InlineData(-5L, FixedRoundingMode.Ceiling, -2L)]
    [InlineData(-5L, FixedRoundingMode.ToEven, -2L)]
    public void Multiply_HalfRawTies_ApplyAllFourRoundingModes(
        long leftRaw,
        FixedRoundingMode mode,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Multiply(
            Fixed64.FromRaw(leftRaw),
            Fixed64.FromRaw(1L << 31),
            mode);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(long.MaxValue, 2L)]
    [InlineData(long.MinValue, 2L)]
    public void Multiply_OutOfLongRange_ThrowsOverflowException(long leftRaw, long rightFixed)
    {
        Assert.Throws<OverflowException>(() => FixedMath.Multiply(
            Fixed64.FromRaw(leftRaw),
            Fixed64.FromInt64(rightFixed),
            FixedRoundingMode.ToEven));
    }

    [Theory]
    [InlineData(4294967296L, 8589934592L, 2147483648L)]
    [InlineData(-4294967296L, 8589934592L, -2147483648L)]
    [InlineData(25769803776L, 12884901888L, 8589934592L)]
    [InlineData(-25769803776L, 12884901888L, -8589934592L)]
    [InlineData(0L, 4294967296L, 0L)]
    public void Divide_GoldenPositiveAndNegativeValues_ReturnExactRawQuotient(
        long numeratorRaw,
        long denominatorRaw,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Divide(
            Fixed64.FromRaw(numeratorRaw),
            Fixed64.FromRaw(denominatorRaw),
            FixedRoundingMode.ToEven);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(4294967296L, 12884901888L, FixedRoundingMode.TowardZero, 1431655765L)]
    [InlineData(4294967296L, 12884901888L, FixedRoundingMode.Floor, 1431655765L)]
    [InlineData(4294967296L, 12884901888L, FixedRoundingMode.Ceiling, 1431655766L)]
    [InlineData(4294967296L, 12884901888L, FixedRoundingMode.ToEven, 1431655765L)]
    [InlineData(-4294967296L, 12884901888L, FixedRoundingMode.TowardZero, -1431655765L)]
    [InlineData(-4294967296L, 12884901888L, FixedRoundingMode.Floor, -1431655766L)]
    [InlineData(-4294967296L, 12884901888L, FixedRoundingMode.Ceiling, -1431655765L)]
    [InlineData(-4294967296L, 12884901888L, FixedRoundingMode.ToEven, -1431655765L)]
    public void Divide_NonTerminatingGoldenQuotients_ApplyAllFourRoundingModes(
        long numeratorRaw,
        long denominatorRaw,
        FixedRoundingMode mode,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Divide(
            Fixed64.FromRaw(numeratorRaw),
            Fixed64.FromRaw(denominatorRaw),
            mode);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(1L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(1L, FixedRoundingMode.Floor, 0L)]
    [InlineData(1L, FixedRoundingMode.Ceiling, 1L)]
    [InlineData(1L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(3L, FixedRoundingMode.TowardZero, 1L)]
    [InlineData(3L, FixedRoundingMode.Floor, 1L)]
    [InlineData(3L, FixedRoundingMode.Ceiling, 2L)]
    [InlineData(3L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(-3L, FixedRoundingMode.TowardZero, -1L)]
    [InlineData(-3L, FixedRoundingMode.Floor, -2L)]
    [InlineData(-3L, FixedRoundingMode.Ceiling, -1L)]
    [InlineData(-3L, FixedRoundingMode.ToEven, -2L)]
    [InlineData(5L, FixedRoundingMode.TowardZero, 2L)]
    [InlineData(5L, FixedRoundingMode.Floor, 2L)]
    [InlineData(5L, FixedRoundingMode.Ceiling, 3L)]
    [InlineData(5L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(-5L, FixedRoundingMode.TowardZero, -2L)]
    [InlineData(-5L, FixedRoundingMode.Floor, -3L)]
    [InlineData(-5L, FixedRoundingMode.Ceiling, -2L)]
    [InlineData(-5L, FixedRoundingMode.ToEven, -2L)]
    public void Divide_HalfRawTies_ApplyAllFourRoundingModes(
        long numeratorRaw,
        FixedRoundingMode mode,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Divide(
            Fixed64.FromRaw(numeratorRaw),
            Fixed64.FromRaw(1L << 33),
            mode);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Fact]
    public void Divide_ZeroDenominator_ThrowsDivideByZeroException()
    {
        Assert.Throws<DivideByZeroException>(() =>
            FixedMath.Divide(Fixed64.One, Fixed64.Zero, FixedRoundingMode.ToEven));
    }

    [Theory]
    [InlineData(long.MaxValue, 1L)]
    [InlineData(long.MinValue, 1L)]
    public void Divide_OutOfLongRange_ThrowsOverflowException(long numeratorRaw, long denominatorRaw)
    {
        Assert.Throws<OverflowException>(() => FixedMath.Divide(
            Fixed64.FromRaw(numeratorRaw),
            Fixed64.FromRaw(denominatorRaw),
            FixedRoundingMode.ToEven));
    }

    [Theory]
    [InlineData(-7L, -2L, 3L, -2L)]
    [InlineData(1L, -2L, 3L, 1L)]
    [InlineData(7L, -2L, 3L, 3L)]
    [InlineData(-2L, -2L, 3L, -2L)]
    [InlineData(3L, -2L, 3L, 3L)]
    [InlineData(0L, 0L, 0L, 0L)]
    public void Clamp_GoldenPositiveAndNegativeBounds_ReturnBoundedRaw(
        long valueRaw,
        long minimumRaw,
        long maximumRaw,
        long expectedRaw)
    {
        Fixed64 result = FixedMath.Clamp(
            Fixed64.FromRaw(valueRaw),
            Fixed64.FromRaw(minimumRaw),
            Fixed64.FromRaw(maximumRaw));

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Fact]
    public void Clamp_MinMaxRawBounds_ClampWithoutOverflow()
    {
        Fixed64 minimum = Fixed64.FromRaw(long.MinValue);
        Fixed64 maximum = Fixed64.FromRaw(long.MaxValue);

        Assert.Equal(long.MinValue, FixedMath.Clamp(minimum, minimum, maximum).Raw);
        Assert.Equal(long.MaxValue, FixedMath.Clamp(maximum, minimum, maximum).Raw);
    }

    [Fact]
    public void Clamp_MinimumExceedsMaximum_ThrowsArgumentExceptionWithMessage()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() =>
            FixedMath.Clamp(Fixed64.Zero, Fixed64.One, Fixed64.Zero));

        Assert.Equal("Minimum exceeds maximum.", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(255)]
    public void ToInt64_UndefinedRoundingMode_ThrowsArgumentOutOfRangeException(int rawMode)
    {
        FixedRoundingMode mode = (FixedRoundingMode)rawMode;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Fixed64.ToInt64(Fixed64.FromRaw(Q), mode));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(255)]
    public void MultiplyAndDivide_UndefinedRoundingModeOnExactValues_ThrowArgumentOutOfRangeException(
        int rawMode)
    {
        FixedRoundingMode mode = (FixedRoundingMode)rawMode;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FixedMath.Multiply(Fixed64.One, Fixed64.One, mode));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FixedMath.Divide(Fixed64.One, Fixed64.One, mode));
    }

    [Fact]
    public void Operations_RepeatedInvocation_ReturnIdenticalGoldenRawResults()
    {
        Fixed64 left = Fixed64.FromRaw(6442450945L);
        Fixed64 right = Fixed64.FromRaw(3221225472L);
        Fixed64 multiplier = Fixed64.FromRaw(2147483648L);
        Fixed64 divisor = Fixed64.FromRaw(12884901888L);

        long expectedProduct = FixedMath.Multiply(left, right, FixedRoundingMode.ToEven).Raw;
        long expectedHalf = FixedMath.Multiply(left, multiplier, FixedRoundingMode.ToEven).Raw;
        long expectedQuotient = FixedMath.Divide(left, divisor, FixedRoundingMode.Floor).Raw;

        for (int iteration = 0; iteration < 100; iteration++)
        {
            Assert.Equal(expectedProduct, FixedMath.Multiply(left, right, FixedRoundingMode.ToEven).Raw);
            Assert.Equal(expectedHalf, FixedMath.Multiply(left, multiplier, FixedRoundingMode.ToEven).Raw);
            Assert.Equal(expectedQuotient, FixedMath.Divide(left, divisor, FixedRoundingMode.Floor).Raw);
        }
    }
}
