using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Objects;

namespace Gsr.Runtime.Worlds;

/// <summary>Lifecycle state of one simulation world.</summary>
public enum WorldState : byte
{
    Created = 0,
    Configured = 1,
    Initializing = 2,
    Active = 3,
    Paused = 4,
    Stopping = 5,
    Disposed = 6,
    Faulted = 7,
}

/// <summary>
/// Immutable world configuration. Defaults follow API-CORE-003 and must not be renumbered or reordered.
/// </summary>
public sealed record WorldOptions(
    WorldId WorldId,
    ulong WorldSeed,
    int MaxCausalRounds = 8,
    int MaxEventsPerTick = 100_000,
    int MaxCommandsPerTick = 100_000);

/// <summary>Context supplied to each world module exactly once during <see cref="ISimulationWorld.Initialize"/>.</summary>
public sealed record WorldInitializationContext(
    WorldOptions Options,
    IServiceProvider Services,
    IObjectRegistry ObjectRegistry);

/// <summary>Context supplied when a world stops, including whether the stop was triggered by a fault.</summary>
public sealed record WorldShutdownContext(WorldId WorldId, bool IsFaulted);

/// <summary>Outcome classification of one <see cref="ISimulationWorld.AdvanceOneTick"/> attempt.</summary>
public enum TickStatus : byte
{
    Completed = 1,
    Rejected = 2,
    Faulted = 3,
}

/// <summary>
/// Persisted Tick phase identity. Values match API-CORE-003 exactly; the phase sequence is strictly fixed by
/// CON-TIME and must never be skipped, reordered, or inferred from execution timing.
/// </summary>
public enum TickPhase : byte
{
    Idle = 0,
    InputFreeze = 1,
    TimeAdvance = 2,
    TimerDelivery = 3,
    DomainPreUpdate = 4,
    DomainResolve = 5,
    Commit = 6,
    CausalRounds = 7,
    LifecycleMaintenance = 8,
    InvariantCheck = 9,
    TickComplete = 10,
    SnapshotBarrier = 11,
    Faulted = 12,
}

/// <summary>Diagnostic result of one tick attempt. <see cref="CompletedTick"/> only advances at TickComplete.</summary>
public sealed record TickResult(
    WorldId WorldId,
    long AttemptedTick,
    long CompletedTick,
    TickStatus Status,
    TickPhase LastPhase,
    IReadOnlyList<CommandResult> CommandResults,
    IReadOnlyList<GsrError> Errors);

/// <summary>
/// Participates in world lifecycle. Modules are initialized in ascending <c>(InitializationOrder, ModuleId
/// ordinal)</c> order and stopped in reverse order.
/// </summary>
public interface IWorldModule
{
    string ModuleId { get; }

    int InitializationOrder { get; }

    Result<Unit> Initialize(WorldInitializationContext context);

    Result<Unit> Stop(WorldShutdownContext context);
}

/// <summary>
/// Public simulation world lifecycle and tick advancement surface. Only an <see cref="WorldState.Active"/> world
/// may advance; ticks are never reentrant.
/// </summary>
public interface ISimulationWorld : IDisposable
{
    WorldId Id { get; }

    ulong Epoch { get; }

    WorldState State { get; }

    long CompletedTick { get; }

    Result<Unit> Configure();

    Result<Unit> Initialize();

    Result<Unit> Pause();

    Result<Unit> Resume();

    TickResult AdvanceOneTick();

    Result<Unit> BeginStop();
}
