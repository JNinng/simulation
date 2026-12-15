using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class SchemaIdAndMessageIdsTests
{
    private static readonly StableId FirstStableId = new(1, 2);
    private static readonly StableId SecondStableId = new(1, 3);

    [Fact]
    public void SchemaId_Construct_PreservesValue()
    {
        SchemaId schema = new("gsr.combat.damage-resolved.v1");

        Assert.Equal("gsr.combat.damage-resolved.v1", schema.Value);
    }

    [Fact]
    public void SchemaId_CompareTo_HyphenVsLetter_UsesOrdinalOrder()
    {
        SchemaId left = new("a-b");
        SchemaId right = new("ab");

        Assert.Equal(-1, Math.Sign(left.CompareTo(right)));
    }

    [Fact]
    public void SchemaId_CompareTo_EqualValues_ReturnsZero()
    {
        SchemaId left = new("gsr.schema");
        SchemaId right = new("gsr.schema");

        Assert.Equal(0, left.CompareTo(right));
    }

    [Fact]
    public void EventId_Construct_PreservesStableId()
    {
        EventId eventId = new(FirstStableId);

        Assert.Equal(FirstStableId, eventId.Value);
    }

    [Fact]
    public void EventId_CompareTo_UsesStableIdOrder()
    {
        EventId lower = new(FirstStableId);
        EventId higher = new(SecondStableId);

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CausalityId_Construct_PreservesStableId()
    {
        CausalityId causalityId = new(FirstStableId);

        Assert.Equal(FirstStableId, causalityId.Value);
    }

    [Fact]
    public void CausalityId_CompareTo_UsesStableIdOrder()
    {
        CausalityId lower = new(FirstStableId);
        CausalityId higher = new(SecondStableId);

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void EventTypeId_CompareTo_HyphenVsLetter_UsesOrdinalOrder()
    {
        EventTypeId left = new("gsr.damage-resolved");
        EventTypeId right = new("gsr.damageresolved");

        Assert.Equal(-1, Math.Sign(left.CompareTo(right)));
    }

    [Fact]
    public void TimeDomainId_CompareTo_HyphenVsLetter_UsesOrdinalOrder()
    {
        TimeDomainId left = new("game-time");
        TimeDomainId right = new("gametime");

        Assert.Equal(-1, Math.Sign(left.CompareTo(right)));
    }

    [Fact]
    public void TimePoint_Construct_PreservesDomainAndUnits()
    {
        TimeDomainId domain = new("gsr.time.game");
        TimePoint point = new(domain, 42);

        Assert.Equal(domain, point.Domain);
        Assert.Equal(42, point.Units);
    }

    [Fact]
    public void TimeDuration_Construct_PreservesDomainAndUnits()
    {
        TimeDomainId domain = new("gsr.time.calendar");
        TimeDuration duration = new(domain, -7);

        Assert.Equal(domain, duration.Domain);
        Assert.Equal(-7, duration.Units);
    }

    [Fact]
    public void TimePoint_DifferentDomainsWithSameUnits_AreNotEqual()
    {
        TimePoint first = new(new TimeDomainId("gsr.time.game"), 10);
        TimePoint second = new(new TimeDomainId("gsr.time.calendar"), 10);

        Assert.NotEqual(first, second);
    }
}
