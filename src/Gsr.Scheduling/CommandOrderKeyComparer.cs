using Gsr.Abstractions.Commands;

namespace Gsr.Scheduling.Contracts;

/// <summary>
/// Scheduling-side adapter for the canonical <see cref="CommandOrderKey"/> ordering. Comparisons are delegated
/// to <see cref="Gsr.Abstractions.Commands.CommandOrderKeyComparer"/> so scheduling merge logic and command
/// contracts always share the exact <c>(TargetTick, CommitPhaseOrdinal, ProcessorId, PartitionId,
/// LocalSequence, CommandId)</c> semantics. The type name is intentionally distinct from the abstraction
/// comparer so importing both namespaces never introduces an ambiguous reference.
/// </summary>
public sealed class SchedulingCommandOrderKeyComparer : IComparer<CommandOrderKey>
{
    public static SchedulingCommandOrderKeyComparer Instance { get; } = new();

    private SchedulingCommandOrderKeyComparer()
    {
    }

    public int Compare(CommandOrderKey x, CommandOrderKey y)
    {
        return Gsr.Abstractions.Commands.CommandOrderKeyComparer.Instance.Compare(x, y);
    }
}
