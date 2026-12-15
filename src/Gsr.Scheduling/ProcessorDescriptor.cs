using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Time.Contracts;

namespace Gsr.Scheduling.Contracts;

/// <summary>
/// Fixed tick phase ordinal. Values are persisted diagnostics and must not be renumbered.
/// </summary>
public enum ProcessorPhase : byte
{
    InputFreeze = 0,
    TimeAdvance = 10,
    TimerDelivery = 20,
    DomainPreUpdate = 30,
    DomainResolve = 40,
    Commit = 50,
    CausalEvents = 60,
    LifecycleMaintenance = 80,
    InvariantCheck = 90,
}

/// <summary>Declared access mode for a <see cref="ResourceAccessKey"/>.</summary>
public enum AccessMode : byte
{
    Read = 1,
    Write = 2,
}

/// <summary>Failure policy applied when a processor faults during a tick.</summary>
public enum ProcessorFailurePolicy : byte
{
    FaultWorld = 1,
    DisableProcessor = 2,
    AbortTick = 3,
}

/// <summary>Determinism guarantee declared by a processor.</summary>
public enum DeterminismClass : byte
{
    Deterministic = 1,
    DeterministicWithinHost = 2,
    NonAuthoritative = 3,
}

/// <summary>
/// Complete scheduling declaration of one simulation processor. <see cref="Before"/> lists processor identifiers
/// that this processor must execute before; <see cref="After"/> lists processor identifiers that must execute
/// before this processor. Both lists are validated against the registered processor set by the schedule builder.
/// </summary>
public sealed record ProcessorDescriptor(
    string SystemId,
    string ProcessorId,
    ProcessorPhase Phase,
    IReadOnlyList<ResourceAccess> Accesses,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    TimeDomainId TimeDomainId,
    int FrequencyTicks,
    bool CanRunInParallel,
    DeterminismClass Determinism,
    ProcessorFailurePolicy FailurePolicy,
    int MaxCommands,
    int MaxEvents);

/// <summary>
/// Immutable read snapshot identity supplied to processors for one tick. The snapshot generation identifies the
/// consistent read view; processors never receive mutable world state.
/// </summary>
public sealed record TickReadSnapshot(WorldId WorldId, ulong WorldEpoch, long Tick, long Generation);

/// <summary>
/// Immutable context passed to a processor. <see cref="FrozenExternalCommands"/> is the frozen input batch for the
/// tick and must not be mutated by processors; command proposals are written to the processor's
/// <see cref="IntentBuffer"/>.
/// </summary>
public sealed record ProcessorContext(
    TickReadSnapshot Snapshot,
    SimulationTick Tick,
    IReadOnlyList<ICommand> FrozenExternalCommands);

/// <summary>
/// A simulation processor participating in the schedule DAG. <see cref="Execute"/> runs synchronously during its
/// scheduled phase and writes only to its own <see cref="IntentBuffer"/>.
/// </summary>
public interface ISimulationProcessor
{
    ProcessorDescriptor Descriptor { get; }

    void Execute(in ProcessorContext context, IntentBuffer output);
}
