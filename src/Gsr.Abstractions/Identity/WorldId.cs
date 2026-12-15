namespace Gsr.Abstractions.Identity;

/// <summary>
/// Stable 128-bit identity of a simulation world. <see cref="IsEmpty"/> identifies the unassigned sentinel.
/// </summary>
public readonly record struct WorldId(ulong High, ulong Low) : IComparable<WorldId>
{
    public bool IsEmpty => High == 0 && Low == 0;

    public int CompareTo(WorldId other)
    {
        int highComparison = High.CompareTo(other.High);
        return highComparison != 0 ? highComparison : Low.CompareTo(other.Low);
    }
}
