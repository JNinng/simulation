using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Runtime.Objects;

/// <summary>
/// Resolved directory entry binding a persistent identity to its runtime handle and current life state.
/// </summary>
public readonly record struct ObjectResolution(
    ObjectRef Reference,
    RuntimeHandle Handle,
    ObjectLifeState State);

/// <summary>
/// Read-only resolution of persistent references and runtime handles for a single world.
/// </summary>
public interface IObjectResolver
{
    Result<ObjectResolution> Resolve(ObjectRef reference);

    Result<ObjectResolution> Resolve(RuntimeHandle handle);

    bool Exists(ObjectRef reference);
}

/// <summary>
/// World object catalog. Mutating methods are safe-point writes; read methods may be called concurrently.
/// </summary>
public interface IObjectRegistry : IObjectResolver
{
    Result<Unit> RegisterKind(ObjectKindDescriptor descriptor);

    Result<Unit> Register(ObjectRef reference, RuntimeHandle handle);

    Result<Unit> MarkRetiring(ObjectRef reference);

    Result<Unit> Unregister(ObjectRef reference);

    /// <summary>Returns a snapshot of entries for the kind, ordered ascending by <see cref="StableId"/>.</summary>
    IReadOnlyList<ObjectResolution> Enumerate(ObjectKindId kindId);
}
