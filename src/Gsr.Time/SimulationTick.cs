namespace Gsr.Time.Contracts;

/// <summary>
/// Strictly monotonic simulation tick counter. Ticks advance only at the TimeAdvance phase boundary and are
/// accumulated as integers; wall-clock values and floating-point deltas never participate.
/// </summary>
public readonly record struct SimulationTick(long Value);
