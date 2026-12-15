using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Time.UnitTests.TimeDomain;

public sealed class SimulationTickTests
{
    [Fact]
    public void Construct_PositiveValue_PreservesValue()
    {
        SimulationTick tick = new(42);

        Assert.Equal(42, tick.Value);
    }

    [Fact]
    public void Construct_ZeroValue_IsDefaultValue()
    {
        SimulationTick tick = new(0);

        Assert.Equal(default(SimulationTick), tick);
    }

    [Fact]
    public void Equality_DifferentValues_AreNotEqual()
    {
        SimulationTick first = new(1);
        SimulationTick second = new(2);

        Assert.NotEqual(first, second);
    }
}
