namespace Gsr.Diagnostics.Contracts;

/// <summary>
/// One non-authoritative metric observation. <see cref="Dimensions"/> is telemetry metadata only and must not
/// participate in gameplay rules, authoritative state, or deterministic ordering.
/// </summary>
public sealed record MetricSample(
    string Name,
    long Tick,
    double Value,
    IReadOnlyDictionary<string, string> Dimensions);

/// <summary>
/// Non-blocking telemetry metrics port. Implementations must bound cardinality and isolate sink faults.
/// </summary>
public interface IMetricsSink
{
    void Record(in MetricSample sample);

    void Increment(string counterName, long amount = 1);
}
