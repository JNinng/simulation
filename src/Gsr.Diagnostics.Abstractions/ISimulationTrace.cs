using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;

namespace Gsr.Diagnostics.Contracts;

/// <summary>
/// Severity of one structured trace record. Values are persisted diagnostics and must not be renumbered.
/// </summary>
public enum DiagnosticSeverity : byte
{
    Trace = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
    Critical = 4,
}

/// <summary>
/// Stable correlation identifier of one traced simulation operation chain.
/// </summary>
public readonly record struct TraceId(StableId Value) : IComparable<TraceId>
{
    public bool IsEmpty => Value.IsEmpty;

    public int CompareTo(TraceId other) => Value.CompareTo(other.Value);
}

/// <summary>
/// One non-authoritative structured diagnostic record. <see cref="Tags"/> is immutable telemetry metadata and
/// must never participate in gameplay rules, authoritative state, or deterministic ordering.
/// </summary>
public sealed record TraceRecord(
    TraceId TraceId,
    long Tick,
    string Category,
    string Operation,
    string OwnerId,
    CausalityId? Causality,
    string? ParentOperation,
    long DurationTicks,
    DiagnosticSeverity Severity,
    IReadOnlyDictionary<string, string> Tags);

/// <summary>
/// Non-blocking telemetry trace port. Implementations must isolate sink faults and must not alter gameplay state.
/// </summary>
public interface ISimulationTrace
{
    void Record(in TraceRecord record);
}
