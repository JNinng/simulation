using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Time.UnitTests.TimeDomain;

public sealed class TimeDomainServiceLongRunTests
{
    private const long TickCount = 10_000_000;
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");

    [Theory]
    [InlineData(1L, 1L, 10_000_000L, 0L)]
    [InlineData(3L, 2L, 15_000_000L, 0L)]
    [InlineData(2L, 3L, 6_666_666L, 2L)]
    [InlineData(1L, 60L, 166_666L, 40L)]
    public void AdvanceTo_TenMillionTicks_AccumulatesExactUnitsWithoutDrift(
        long numerator,
        long denominator,
        long expectedElapsedUnits,
        long expectedRemainder)
    {
        TimeDomainState initial = new(
            GameDomain,
            0,
            0,
            new RationalRate(numerator, denominator),
            false,
            TimeDomainPausePolicy.Freeze,
            0);
        TimeDomainService service = new(new SimulationTick(0), new[] { initial });

        Result<Unit> lastResult = Result<Unit>.Success(Unit.Value);
        for (long tick = 1; tick <= TickCount; tick++)
        {
            lastResult = service.AdvanceTo(new SimulationTick(tick));
        }

        Assert.True(lastResult.IsSuccess);
        Assert.Equal(new SimulationTick(TickCount), service.CurrentTick);
        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(expectedElapsedUnits, state.ElapsedUnits);
        Assert.Equal(expectedRemainder, state.Remainder);
        Assert.Equal(TickCount, state.LastAdvancedTick);
    }

    [Fact]
    public void AdvanceTo_TenMillionTicksInChunks_AccumulatesExactUnitsWithoutDrift()
    {
        TimeDomainState initial = new(
            GameDomain,
            0,
            0,
            new RationalRate(1, 3),
            false,
            TimeDomainPausePolicy.Freeze,
            0);
        TimeDomainService service = new(new SimulationTick(0), new[] { initial });
        long tick = 0;
        for (int chunk = 0; chunk < 10; chunk++)
        {
            tick += 1_000_000;
            Assert.True(service.AdvanceTo(new SimulationTick(tick)).IsSuccess);
        }

        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(3_333_333, state.ElapsedUnits);
        Assert.Equal(1, state.Remainder);
        Assert.Equal(TickCount, state.LastAdvancedTick);
    }
}
