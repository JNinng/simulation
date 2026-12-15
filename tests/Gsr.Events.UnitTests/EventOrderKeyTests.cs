using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Events.Contracts;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventOrderKeyTests
{
    [Fact]
    public void EventOrderKey_Construction_PreservesAllFields()
    {
        StableId source = new(11, 12);
        EventId eventId = new(new StableId(13, 14));

        EventOrderKey key = new(10, 2, 7, 3, source, 9, eventId);

        Assert.Equal(10, key.DueTick);
        Assert.Equal(2, key.EventClassOrder);
        Assert.Equal(7, key.Priority);
        Assert.Equal((ushort)3, key.CausalDepth);
        Assert.Equal(source, key.SourceStableId);
        Assert.Equal((uint)9, key.Sequence);
        Assert.Equal(eventId, key.EventId);
    }

    [Fact]
    public void EventOrderKey_CompareTo_AllFieldsEqual_ReturnsZero()
    {
        EventOrderKey first = new(10, 2, 7, 3, new StableId(11, 12), 9, EventId(13, 14));
        EventOrderKey second = new(10, 2, 7, 3, new StableId(11, 12), 9, EventId(13, 14));

        Assert.Equal(0, first.CompareTo(second));
    }

    [Fact]
    public void EventOrderKey_CompareTo_DueTickDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(9, 99, 99, 99, new StableId(99, 99), 99, EventId(99, 99));
        EventOrderKey higher = new(10, 0, 0, 0, new StableId(0, 0), 0, EventId(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_EventClassOrderDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 1, 99, 99, new StableId(99, 99), 99, EventId(99, 99));
        EventOrderKey higher = new(10, 2, 0, 0, new StableId(0, 0), 0, EventId(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_PriorityDiffers_OrdersDescending()
    {
        EventOrderKey higherPriority = new(10, 0, 10, 99, new StableId(99, 99), 99, EventId(99, 99));
        EventOrderKey lowerPriority = new(10, 0, 9, 0, new StableId(0, 0), 0, EventId(0, 0));

        Assert.True(higherPriority.CompareTo(lowerPriority) < 0);
        Assert.True(lowerPriority.CompareTo(higherPriority) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_CausalDepthDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 0, 0, 1, new StableId(99, 99), 99, EventId(99, 99));
        EventOrderKey higher = new(10, 0, 0, 2, new StableId(0, 0), 0, EventId(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_SourceStableIdHighDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 0, 0, 0, new StableId(1, ulong.MaxValue), 99, EventId(99, 99));
        EventOrderKey higher = new(10, 0, 0, 0, new StableId(2, 0), 0, EventId(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_SourceStableIdLowDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 0, 0, 0, new StableId(1, 1), 99, EventId(99, 99));
        EventOrderKey higher = new(10, 0, 0, 0, new StableId(1, 2), 0, EventId(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_SequenceDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 0, 0, 0, new StableId(1, 1), 7, EventId(99, 99));
        EventOrderKey higher = new(10, 0, 0, 0, new StableId(1, 1), 8, EventId(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_EventIdHighDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 0, 0, 0, new StableId(1, 1), 0, EventId(1, ulong.MaxValue));
        EventOrderKey higher = new(10, 0, 0, 0, new StableId(1, 1), 0, EventId(2, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKey_CompareTo_EventIdLowDiffers_OrdersAscending()
    {
        EventOrderKey lower = new(10, 0, 0, 0, new StableId(1, 1), 0, EventId(1, 1));
        EventOrderKey higher = new(10, 0, 0, 0, new StableId(1, 1), 0, EventId(1, 2));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void EventOrderKeyComparer_Compare_FullMixedVector_OrdersByFieldPriority()
    {
        EventOrderKey[] keys =
        {
            new(2, 0, 0, 0, new StableId(1, 1), 0, EventId(1, 1)),
            new(1, 1, 9, 0, new StableId(1, 1), 0, EventId(2, 2)),
            new(1, 0, 0, 0, new StableId(9, 9), 1, EventId(3, 3)),
            new(1, 0, 0, 0, new StableId(1, 1), 2, EventId(4, 4)),
            new(1, 0, 0, 0, new StableId(1, 1), 1, EventId(5, 5)),
            new(1, 0, 5, 5, new StableId(9, 9), 9, EventId(6, 6)),
            new(1, 0, 5, 0, new StableId(9, 9), 0, EventId(7, 7)),
            new(1, 0, 5, 0, new StableId(1, 1), 0, EventId(8, 8)),
        };

        Array.Sort(keys, EventOrderKeyComparer.Instance);

        Assert.Equal(
            new ulong[] { 8, 7, 6, 5, 4, 3, 2, 1 },
            keys.Select(key => key.EventId.Value.Low).ToArray());
    }

    [Fact]
    public void EventOrderKeyComparer_Compare_EqualKeys_ReturnsZero()
    {
        EventOrderKey left = new(10, 1, 2, 3, new StableId(4, 5), 6, EventId(7, 8));
        EventOrderKey right = new(10, 1, 2, 3, new StableId(4, 5), 6, EventId(7, 8));

        Assert.Equal(0, EventOrderKeyComparer.Instance.Compare(left, right));
    }

    private static EventId EventId(ulong high, ulong low) => new(new StableId(high, low));
}
