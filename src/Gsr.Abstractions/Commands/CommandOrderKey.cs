namespace Gsr.Abstractions.Commands;

/// <summary>
/// Deterministic ordering key for command commit. Fields are compared in the fixed order
/// <c>(TargetTick, CommitPhaseOrdinal, ProcessorId, PartitionId, LocalSequence, CommandId)</c>
/// using ordinal string and numeric comparisons only.
/// </summary>
public readonly record struct CommandOrderKey(
    long TargetTick,
    int CommitPhaseOrdinal,
    string ProcessorId,
    int PartitionId,
    long LocalSequence,
    CommandId CommandId) : IComparable<CommandOrderKey>
{
    public int CompareTo(CommandOrderKey other) => CommandOrderKeyComparer.Instance.Compare(this, other);
}

/// <summary>
/// Culture-independent comparer for <see cref="CommandOrderKey"/>. String fields use
/// <see cref="string.CompareOrdinal(string?, string?)"/>; all other fields use their numeric or
/// <see cref="IComparable{T}"/> order.
/// </summary>
public sealed class CommandOrderKeyComparer : IComparer<CommandOrderKey>
{
    public static CommandOrderKeyComparer Instance { get; } = new();

    private CommandOrderKeyComparer()
    {
    }

    public int Compare(CommandOrderKey x, CommandOrderKey y)
    {
        int comparison = x.TargetTick.CompareTo(y.TargetTick);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.CommitPhaseOrdinal.CompareTo(y.CommitPhaseOrdinal);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(x.ProcessorId, y.ProcessorId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.PartitionId.CompareTo(y.PartitionId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.LocalSequence.CompareTo(y.LocalSequence);
        if (comparison != 0)
        {
            return comparison;
        }

        return x.CommandId.CompareTo(y.CommandId);
    }
}
