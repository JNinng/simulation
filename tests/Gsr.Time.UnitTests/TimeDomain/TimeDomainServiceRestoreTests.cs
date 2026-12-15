using Gsr.Abstractions.Messages;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Time.UnitTests.TimeDomain;

public sealed class TimeDomainServiceRestoreTests
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId CalendarDomain = new("gsr.time.calendar");

    [Fact]
    public void Restore_MidFractionState_MatchesUninterruptedContinuation()
    {
        TimeDomainService original = new(
            new SimulationTick(0),
            new[] { State("gsr.time.game", 2, 3) });
        Assert.True(original.AdvanceTo(new SimulationTick(17)).IsSuccess);

        TimeDomainState restoredState = original.GetDomain(GameDomain).Value;
        Assert.Equal(11, restoredState.ElapsedUnits);
        Assert.Equal(1, restoredState.Remainder);
        Assert.Equal(17, restoredState.LastAdvancedTick);

        TimeDomainService restored = new(new SimulationTick(17), new[] { restoredState });
        Assert.True(original.AdvanceTo(new SimulationTick(20)).IsSuccess);
        Assert.True(restored.AdvanceTo(new SimulationTick(20)).IsSuccess);

        TimeDomainState expected = original.GetDomain(GameDomain).Value;
        TimeDomainState actual = restored.GetDomain(GameDomain).Value;
        Assert.Equal(13, actual.ElapsedUnits);
        Assert.Equal(1, actual.Remainder);
        Assert.Equal(20, actual.LastAdvancedTick);
        Assert.Equal(expected, actual);
        Assert.Equal(original.CurrentTick, restored.CurrentTick);
    }

    [Fact]
    public void Restore_PausedFreezeDomain_PreservesRemainderAndLastAdvancedTick()
    {
        TimeDomainService original = new(
            new SimulationTick(0),
            new[] { State("gsr.time.game", 3, 2), State("gsr.time.calendar", 1, 60) });
        Assert.True(original.AdvanceTo(new SimulationTick(100)).IsSuccess);
        Assert.True(original.SetPaused(CalendarDomain, true).IsSuccess);
        Assert.True(original.AdvanceTo(new SimulationTick(150)).IsSuccess);

        TimeDomainState gameState = original.GetDomain(GameDomain).Value;
        TimeDomainState calendarState = original.GetDomain(CalendarDomain).Value;
        Assert.Equal(1, calendarState.ElapsedUnits);
        Assert.Equal(40, calendarState.Remainder);
        Assert.Equal(100, calendarState.LastAdvancedTick);

        TimeDomainService restored = new(
            new SimulationTick(150),
            new[] { gameState, calendarState });
        Assert.True(original.AdvanceTo(new SimulationTick(200)).IsSuccess);
        Assert.True(restored.AdvanceTo(new SimulationTick(200)).IsSuccess);

        Assert.Equal(original.GetDomain(GameDomain).Value, restored.GetDomain(GameDomain).Value);
        Assert.Equal(original.GetDomain(CalendarDomain).Value, restored.GetDomain(CalendarDomain).Value);
        Assert.Equal(original.CurrentTick, restored.CurrentTick);
        Assert.Equal(300, restored.GetDomain(GameDomain).Value.ElapsedUnits);
        Assert.Equal(1, restored.GetDomain(CalendarDomain).Value.ElapsedUnits);
        Assert.Equal(40, restored.GetDomain(CalendarDomain).Value.Remainder);
        Assert.Equal(100, restored.GetDomain(CalendarDomain).Value.LastAdvancedTick);
    }

    [Fact]
    public void Restore_StateWithRemainder_AdvancesByOneTickUsingSavedRemainder()
    {
        TimeDomainState saved = new(
            GameDomain,
            5,
            2,
            new RationalRate(2, 3),
            false,
            TimeDomainPausePolicy.Freeze,
            10);
        TimeDomainService restored = new(new SimulationTick(10), new[] { saved });

        Assert.True(restored.AdvanceTo(new SimulationTick(11)).IsSuccess);

        TimeDomainState actual = restored.GetDomain(GameDomain).Value;
        Assert.Equal(6, actual.ElapsedUnits);
        Assert.Equal(1, actual.Remainder);
        Assert.Equal(11, actual.LastAdvancedTick);
    }

    private static TimeDomainState State(string domainId, long numerator, long denominator)
    {
        return new TimeDomainState(
            new TimeDomainId(domainId),
            0,
            0,
            new RationalRate(numerator, denominator),
            false,
            TimeDomainPausePolicy.Freeze,
            0);
    }
}
