using Gsr.Abstractions.Identity;

namespace Gsr.Abstractions.Messages;

/// <summary>Stable identifier of a committed event.</summary>
public readonly record struct EventId(StableId Value) : IComparable<EventId>
{
    public int CompareTo(EventId other) => Value.CompareTo(other.Value);
}

/// <summary>Stable type identifier of an event payload contract.</summary>
public readonly record struct EventTypeId(string Value) : IComparable<EventTypeId>
{
    public int CompareTo(EventTypeId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>Stable identifier of a simulation time domain.</summary>
public readonly record struct TimeDomainId(string Value) : IComparable<TimeDomainId>
{
    public int CompareTo(TimeDomainId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>Point in time bound to a specific <see cref="TimeDomainId"/>; units are not comparable across domains.</summary>
public readonly record struct TimePoint(TimeDomainId Domain, long Units);

/// <summary>Duration bound to a specific <see cref="TimeDomainId"/>; units are not comparable across domains.</summary>
public readonly record struct TimeDuration(TimeDomainId Domain, long Units);

/// <summary>Root correlation identifier for a causal chain.</summary>
public readonly record struct CausalityId(StableId Value) : IComparable<CausalityId>
{
    public int CompareTo(CausalityId other) => Value.CompareTo(other.Value);
}
