using Gsr.Abstractions.Numerics;
using Xunit;

namespace Gsr.DeterminismTests.Rng;

public sealed class Fixed64Tests
{
    [Fact]
    public void Constants_FractionalBitsAndUnits_MatchQ32Point32Contract()
    {
        Assert.Equal(32, Fixed64.FractionalBits);
        Assert.Equal(0, Fixed64.Zero.Raw);
        Assert.Equal(1L << 32, Fixed64.One.Raw);
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1L, 1L << 32)]
    [InlineData(-1L, -(1L << 32))]
    [InlineData(2147483647L, 0x7FFFFFFF00000000L)]
    [InlineData(-2147483648L, long.MinValue)]
    public void FromInt64_RepresentableValue_ReturnsScaledRaw(long value, long expectedRaw)
    {
        Fixed64 result = Fixed64.FromInt64(value);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(long.MaxValue)]
    [InlineData(2147483648L)]
    [InlineData(long.MinValue)]
    [InlineData(-2147483649L)]
    public void FromInt64_OutOfQ32Point32Range_ThrowsOverflowException(long value)
    {
        Assert.Throws<OverflowException>(() => Fixed64.FromInt64(value));
    }

    [Fact]
    public void FromRaw_ArbitraryBits_ReturnsExactValue()
    {
        const long Raw = unchecked(0x123456789ABCDEF0L);

        Fixed64 value = Fixed64.FromRaw(Raw);

        Assert.Equal(Raw, value.Raw);
    }

    [Theory]
    [InlineData(0L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(1L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(1L, FixedRoundingMode.Floor, 0L)]
    [InlineData(1L, FixedRoundingMode.Ceiling, 1L)]
    [InlineData(1L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(-1L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(-1L, FixedRoundingMode.Floor, -1L)]
    [InlineData(-1L, FixedRoundingMode.Ceiling, 0L)]
    [InlineData(-1L, FixedRoundingMode.ToEven, 0L)]
    public void ToInt64_FractionBelowOne_AppliesRoundingMode(long raw, FixedRoundingMode mode, long expected)
    {
        long result = Fixed64.ToInt64(Fixed64.FromRaw(raw), mode);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(0x180000000L, FixedRoundingMode.TowardZero, 1L)]
    [InlineData(0x180000000L, FixedRoundingMode.Floor, 1L)]
    [InlineData(0x180000000L, FixedRoundingMode.Ceiling, 2L)]
    [InlineData(0x180000000L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(0x280000000L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(0x280000000L, FixedRoundingMode.Floor, 2L)]
    [InlineData(0x280000000L, FixedRoundingMode.Ceiling, 3L)]
    [InlineData(-0x180000000L, FixedRoundingMode.TowardZero, -1L)]
    [InlineData(-0x180000000L, FixedRoundingMode.Floor, -2L)]
    [InlineData(-0x180000000L, FixedRoundingMode.Ceiling, -1L)]
    [InlineData(-0x180000000L, FixedRoundingMode.ToEven, -2L)]
    [InlineData(-0x280000000L, FixedRoundingMode.ToEven, -2L)]
    [InlineData(-0x280000000L, FixedRoundingMode.Floor, -3L)]
    [InlineData(-0x280000000L, FixedRoundingMode.Ceiling, -2L)]
    public void ToInt64_HalfTies_ApplySelectedRoundingMode(
        long raw,
        FixedRoundingMode mode,
        long expected)
    {
        long result = Fixed64.ToInt64(Fixed64.FromRaw(raw), mode);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void ToInt64_UndefinedRoundingModeWithFraction_ThrowsArgumentOutOfRangeException()
    {
        Fixed64 value = Fixed64.FromRaw(1);

        Assert.Throws<ArgumentOutOfRangeException>(() => Fixed64.ToInt64(value, (FixedRoundingMode)0));
    }

    [Fact]
    public void Add_RepresentableValues_ReturnsSum()
    {
        Fixed64 result = FixedMath.Add(Fixed64.FromRaw(3), Fixed64.FromRaw(4));

        Assert.Equal(7, result.Raw);
    }

    [Fact]
    public void Add_PositiveOverflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Add(Fixed64.FromRaw(long.MaxValue), Fixed64.One));
    }

    [Fact]
    public void Add_NegativeOverflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Add(Fixed64.FromRaw(long.MinValue), Fixed64.FromRaw(-1)));
    }

    [Fact]
    public void Subtract_RepresentableValues_ReturnsDifference()
    {
        Fixed64 result = FixedMath.Subtract(Fixed64.FromRaw(4), Fixed64.FromRaw(3));

        Assert.Equal(1, result.Raw);
    }

    [Fact]
    public void Subtract_PositiveOverflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Subtract(Fixed64.FromRaw(long.MaxValue), Fixed64.FromRaw(-1)));
    }

    [Fact]
    public void Subtract_NegativeOverflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Subtract(Fixed64.FromRaw(long.MinValue), Fixed64.One));
    }

    [Fact]
    public void Multiply_OneByOne_ReturnsOne()
    {
        Fixed64 result = FixedMath.Multiply(Fixed64.One, Fixed64.One, FixedRoundingMode.ToEven);

        Assert.Equal(Fixed64.One.Raw, result.Raw);
    }

    [Theory]
    [InlineData(1L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(1L, FixedRoundingMode.Floor, 0L)]
    [InlineData(1L, FixedRoundingMode.Ceiling, 1L)]
    [InlineData(1L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(-1L, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(-1L, FixedRoundingMode.Floor, -1L)]
    [InlineData(-1L, FixedRoundingMode.Ceiling, 0L)]
    [InlineData(-1L, FixedRoundingMode.ToEven, 0L)]
    [InlineData(3L, FixedRoundingMode.ToEven, 2L)]
    [InlineData(3L, FixedRoundingMode.Floor, 1L)]
    [InlineData(3L, FixedRoundingMode.Ceiling, 2L)]
    [InlineData(-3L, FixedRoundingMode.ToEven, -2L)]
    [InlineData(-3L, FixedRoundingMode.Floor, -2L)]
    [InlineData(-3L, FixedRoundingMode.Ceiling, -1L)]
    public void Multiply_HalfRawTie_AppliesRoundingMode(long leftRaw, FixedRoundingMode mode, long expectedRaw)
    {
        // right = 2^-1 (raw 2^31); product = leftRaw / 2 raw units.
        Fixed64 left = Fixed64.FromRaw(leftRaw);
        Fixed64 right = Fixed64.FromRaw(1L << 31);

        Fixed64 result = FixedMath.Multiply(left, right, mode);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Fact]
    public void Multiply_Overflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Multiply(Fixed64.FromRaw(long.MaxValue), Fixed64.FromInt64(2), FixedRoundingMode.ToEven));
    }

    [Theory]
    [InlineData(FixedRoundingMode.TowardZero, 1431655765L)]
    [InlineData(FixedRoundingMode.Floor, 1431655765L)]
    [InlineData(FixedRoundingMode.Ceiling, 1431655766L)]
    [InlineData(FixedRoundingMode.ToEven, 1431655765L)]
    public void Divide_OneByThree_RoundsExactQuotient(FixedRoundingMode mode, long expectedRaw)
    {
        Fixed64 result = FixedMath.Divide(Fixed64.One, Fixed64.FromInt64(3), mode);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(FixedRoundingMode.TowardZero, -1431655765L)]
    [InlineData(FixedRoundingMode.Floor, -1431655766L)]
    [InlineData(FixedRoundingMode.Ceiling, -1431655765L)]
    [InlineData(FixedRoundingMode.ToEven, -1431655765L)]
    public void Divide_NegativeOneByThree_RoundsExactQuotient(FixedRoundingMode mode, long expectedRaw)
    {
        Fixed64 result = FixedMath.Divide(Fixed64.FromRaw(-(1L << 32)), Fixed64.FromInt64(3), mode);

        Assert.Equal(expectedRaw, result.Raw);
    }

    [Theory]
    [InlineData(1L, 1L << 33, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(1L, 1L << 33, FixedRoundingMode.Floor, 0L)]
    [InlineData(1L, 1L << 33, FixedRoundingMode.Ceiling, 1L)]
    [InlineData(1L, 1L << 33, FixedRoundingMode.ToEven, 0L)]
    [InlineData(-1L, 1L << 33, FixedRoundingMode.TowardZero, 0L)]
    [InlineData(-1L, 1L << 33, FixedRoundingMode.Floor, -1L)]
    [InlineData(-1L, 1L << 33, FixedRoundingMode.Ceiling, 0L)]
    [InlineData(-1L, 1L << 33, FixedRoundingMode.ToEven, 0L)]
    [InlineData(1L, -(1L << 33), FixedRoundingMode.Floor, -1L)]
    [InlineData(1L, -(1L << 33), FixedRoundingMode.Ceiling, 0L)]
    public void Divide_HalfRawTie_AppliesRoundingMode(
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

    [Fact]
    public void Divide_ZeroDenominator_ThrowsDivideByZeroException()
    {
        Assert.Throws<DivideByZeroException>(() =>
            FixedMath.Divide(Fixed64.One, Fixed64.Zero, FixedRoundingMode.ToEven));
    }

    [Fact]
    public void Divide_Overflow_ThrowsOverflowException()
    {
        Assert.Throws<OverflowException>(() =>
            FixedMath.Divide(Fixed64.FromRaw(long.MaxValue), Fixed64.FromRaw(1), FixedRoundingMode.ToEven));
    }

    [Theory]
    [InlineData(-1L, 0L, 10L, 0L)]
    [InlineData(5L, 0L, 10L, 5L)]
    [InlineData(11L, 0L, 10L, 10L)]
    public void Clamp_ValueAroundBounds_ReturnsClampedValue(long value, long min, long max, long expected)
    {
        Fixed64 result = FixedMath.Clamp(Fixed64.FromRaw(value), Fixed64.FromRaw(min), Fixed64.FromRaw(max));

        Assert.Equal(expected, result.Raw);
    }

    [Fact]
    public void Clamp_MinimumExceedsMaximum_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            FixedMath.Clamp(Fixed64.Zero, Fixed64.One, Fixed64.Zero));
    }
}
