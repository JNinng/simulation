using Gsr.Abstractions.Identity;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class WorldIdTests
{
    [Fact]
    public void IsEmpty_ZeroHighAndLow_ReturnsTrue()
    {
        WorldId id = new(0, 0);

        Assert.True(id.IsEmpty);
    }

    [Theory]
    [InlineData(1UL, 0UL)]
    [InlineData(0UL, 1UL)]
    [InlineData(ulong.MaxValue, 0UL)]
    [InlineData(0UL, ulong.MaxValue)]
    public void IsEmpty_AnyComponentSet_ReturnsFalse(ulong high, ulong low)
    {
        WorldId id = new(high, low);

        Assert.False(id.IsEmpty);
    }

    [Fact]
    public void CompareTo_HigherHigh_OrdersAfterLowerHigh()
    {
        WorldId lower = new(1, ulong.MaxValue);
        WorldId higher = new(2, 0);

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CompareTo_SameHighLowerLow_OrdersBeforeHigherLow()
    {
        WorldId lower = new(7, 1);
        WorldId higher = new(7, 2);

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CompareTo_SameValues_ReturnsZero()
    {
        WorldId first = new(7, 9);
        WorldId second = new(7, 9);

        Assert.Equal(0, first.CompareTo(second));
    }
}
