using Gsr.Abstractions.Messages;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Time.UnitTests.TimeDomain;

public sealed class TimeDomainContractTests
{
    [Fact]
    public void TimeDomainPausePolicy_NumericValues_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)TimeDomainPausePolicy.Freeze);
        Assert.Equal((byte)2, (byte)TimeDomainPausePolicy.Continue);
    }

    [Fact]
    public void TimeDomainState_Construct_PreservesAllFieldsIncludingRemainder()
    {
        TimeDomainId id = new("gsr.time.game");
        RationalRate rate = new(3, 2);
        TimeDomainState state = new(
            id,
            123,
            1,
            rate,
            IsPaused: true,
            TimeDomainPausePolicy.Continue,
            456);

        Assert.Equal(id, state.Id);
        Assert.Equal(123, state.ElapsedUnits);
        Assert.Equal(1, state.Remainder);
        Assert.Equal(rate, state.Rate);
        Assert.True(state.IsPaused);
        Assert.Equal(TimeDomainPausePolicy.Continue, state.PausePolicy);
        Assert.Equal(456, state.LastAdvancedTick);
    }

    [Fact]
    public void TimeDomainState_WithModifiedRemainder_PreservesOtherFields()
    {
        TimeDomainState original = new(
            new TimeDomainId("gsr.time.game"),
            10,
            0,
            new RationalRate(1, 3),
            false,
            TimeDomainPausePolicy.Freeze,
            20);

        TimeDomainState copy = original with { Remainder = 2 };

        Assert.Equal(2, copy.Remainder);
        Assert.Equal(10, copy.ElapsedUnits);
        Assert.Equal(original.Rate, copy.Rate);
        Assert.Equal(original.Id, copy.Id);
        Assert.Equal(original.LastAdvancedTick, copy.LastAdvancedTick);
    }
}
