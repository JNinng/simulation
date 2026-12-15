using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Time.UnitTests.TimeDomain;

public sealed class RationalRateTests
{
    [Fact]
    public void Construct_SixOverFour_ReducesToThreeOverTwo()
    {
        RationalRate rate = new(6, 4);

        Assert.Equal(3, rate.Numerator);
        Assert.Equal(2, rate.Denominator);
    }

    [Fact]
    public void Construct_ZeroNumerator_ReducesDenominatorToOne()
    {
        RationalRate rate = new(0, 7);

        Assert.Equal(0, rate.Numerator);
        Assert.Equal(1, rate.Denominator);
    }

    [Fact]
    public void Construct_LargeCoprimeValues_PreservesValues()
    {
        long numerator = long.MaxValue;
        long denominator = long.MaxValue - 1;

        RationalRate rate = new(numerator, denominator);

        Assert.Equal(numerator, rate.Numerator);
        Assert.Equal(denominator, rate.Denominator);
    }

    [Fact]
    public void Construct_EquivalentFractions_ProduceEqualRates()
    {
        RationalRate reduced = new(3, 2);
        RationalRate unreduced = new(6, 4);

        Assert.Equal(reduced, unreduced);
        Assert.Equal(reduced.GetHashCode(), unreduced.GetHashCode());
    }

    [Fact]
    public void Deconstruct_ReducedRate_ProducesCanonicalParts()
    {
        RationalRate rate = new(10, 4);

        (long numerator, long denominator) = rate;

        Assert.Equal(5, numerator);
        Assert.Equal(2, denominator);
    }

    [Fact]
    public void Construct_NegativeNumerator_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RationalRate(-1, 2));
    }

    [Fact]
    public void Construct_MinimumNumerator_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RationalRate(long.MinValue, 1));
    }

    [Fact]
    public void Construct_ZeroDenominator_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RationalRate(1, 0));
    }

    [Fact]
    public void Construct_NegativeDenominator_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RationalRate(1, -2));
    }
}
