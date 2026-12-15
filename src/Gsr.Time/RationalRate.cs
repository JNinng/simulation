namespace Gsr.Time.Contracts;

/// <summary>
/// Exact rational domain-time rate in domain units per simulation tick. The constructor requires
/// <c>numerator &gt;= 0</c> and <c>denominator &gt; 0</c> and stores the fraction reduced by its greatest common
/// divisor. A zero numerator represents a frozen domain rate.
/// </summary>
public readonly record struct RationalRate
{
    public RationalRate(long numerator, long denominator)
    {
        if (numerator < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(numerator),
                numerator,
                "Rational rate numerator must be non-negative.");
        }

        if (denominator <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(denominator),
                denominator,
                "Rational rate denominator must be positive.");
        }

        long divisor = GreatestCommonDivisor(numerator, denominator);
        Numerator = numerator / divisor;
        Denominator = denominator / divisor;
    }

    public long Numerator { get; init; }

    public long Denominator { get; init; }

    public void Deconstruct(out long numerator, out long denominator)
    {
        numerator = Numerator;
        denominator = Denominator;
    }

    internal static long GreatestCommonDivisor(long left, long right)
    {
        while (right != 0)
        {
            long remainder = left % right;
            left = right;
            right = remainder;
        }

        return left;
    }
}
