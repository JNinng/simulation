namespace Gsr.Abstractions.Numerics;

/// <summary>Rounding modes applied when an exact rational result must be converted to an integer or fixed-point value.</summary>
public enum FixedRoundingMode : byte
{
    TowardZero = 1,
    Floor = 2,
    Ceiling = 3,
    ToEven = 4,
}

/// <summary>
/// Signed Q32.32 fixed-point value. <see cref="Raw"/> is the exact two's-complement representation; all arithmetic
/// overflows are checked and never wrap silently.
/// </summary>
public readonly record struct Fixed64(long Raw)
{
    public const int FractionalBits = 32;

    public static Fixed64 Zero => new(0);

    public static Fixed64 One => new(1L << FractionalBits);

    public static Fixed64 FromInt64(long value)
    {
        Int128 raw = (Int128)value << FractionalBits;
        return new Fixed64(FixedMath.CheckedLong(raw));
    }

    public static Fixed64 FromRaw(long raw) => new(raw);

    public static long ToInt64(Fixed64 value, FixedRoundingMode mode)
        => FixedMath.RoundShift(value.Raw, FractionalBits, mode);
}

/// <summary>
/// Checked arithmetic and deterministic rounding for <see cref="Fixed64"/>. Intermediate products use
/// <see cref="Int128"/> so only the final Q32.32 result can overflow.
/// </summary>
public static class FixedMath
{
    public static Fixed64 Add(Fixed64 left, Fixed64 right)
        => new(checked(left.Raw + right.Raw));

    public static Fixed64 Subtract(Fixed64 left, Fixed64 right)
        => new(checked(left.Raw - right.Raw));

    public static Fixed64 Multiply(Fixed64 left, Fixed64 right, FixedRoundingMode mode)
    {
        Int128 product = (Int128)left.Raw * right.Raw;
        Int128 divisor = (Int128)1 << Fixed64.FractionalBits;
        Int128 quotient = product / divisor;
        Int128 remainder = product % divisor;
        return new Fixed64(CheckedLong(ApplyRounding(quotient, remainder, divisor, mode)));
    }

    public static Fixed64 Divide(Fixed64 numerator, Fixed64 denominator, FixedRoundingMode mode)
    {
        if (denominator.Raw == 0)
        {
            throw new DivideByZeroException();
        }

        Int128 scaled = (Int128)numerator.Raw << Fixed64.FractionalBits;
        Int128 quotient = scaled / denominator.Raw;
        Int128 remainder = scaled % denominator.Raw;
        return new Fixed64(CheckedLong(ApplyRounding(quotient, remainder, denominator.Raw, mode)));
    }

    public static Fixed64 Clamp(Fixed64 value, Fixed64 min, Fixed64 max)
    {
        if (min.Raw > max.Raw)
        {
            throw new ArgumentException("Minimum exceeds maximum.");
        }

        return new Fixed64(Math.Clamp(value.Raw, min.Raw, max.Raw));
    }

    internal static long RoundShift(long value, int bits, FixedRoundingMode mode)
    {
        Int128 divisor = (Int128)1 << bits;
        Int128 quotient = (Int128)value / divisor; // C# Int128 division truncates toward zero.
        Int128 remainder = (Int128)value % divisor;
        return CheckedLong(ApplyRounding(quotient, remainder, divisor, mode));
    }

    internal static long CheckedLong(Int128 value)
        => value < long.MinValue || value > long.MaxValue
            ? throw new OverflowException("Fixed64 overflow.")
            : (long)value;

    private static Int128 ApplyRounding(Int128 quotient, Int128 remainder, Int128 divisor, FixedRoundingMode mode)
    {
        switch (mode)
        {
            case FixedRoundingMode.TowardZero:
                return quotient;
            case FixedRoundingMode.Floor:
                return remainder != 0 && IsNegativeFraction(remainder, divisor) ? quotient - 1 : quotient;
            case FixedRoundingMode.Ceiling:
                return remainder != 0 && !IsNegativeFraction(remainder, divisor) ? quotient + 1 : quotient;
            case FixedRoundingMode.ToEven:
                if (remainder == 0)
                {
                    return quotient;
                }

                bool negative = IsNegativeFraction(remainder, divisor);
                Int128 twiceRemainder = Int128.Abs(remainder) * 2;
                Int128 absoluteDivisor = Int128.Abs(divisor);
                return twiceRemainder > absoluteDivisor ||
                    (twiceRemainder == absoluteDivisor && (quotient & 1) != 0)
                        ? quotient + (negative ? -1 : 1)
                        : quotient;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Undefined Fixed64 rounding mode.");
        }
    }

    private static bool IsNegativeFraction(Int128 remainder, Int128 divisor)
        => (remainder > 0) != (divisor > 0);
}
