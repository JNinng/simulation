using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Storage.Abstractions;

/// <summary>
/// Marker interface for component data stored as plain value payloads in an <see cref="IEntityStore"/>.
/// </summary>
public interface IComponentData
{
}

/// <summary>
/// Stable identifier of a component type. Values are assigned by an explicit component registry and are
/// never derived from CLR hashes, type names, or reflection order.
/// </summary>
public readonly record struct ComponentTypeId(string Value);

/// <summary>
/// Backend-neutral access port for high-frequency entities and their components.
/// Structural changes are staged through <see cref="EntityCommandBuffer"/> and become visible only after
/// <see cref="ApplyStructuralChanges"/> commits the complete batch.
/// Object-registry registration is orchestrated by the owning World/CommitCoordinator after this store
/// accepts a create; storage assemblies do not depend on Gsr.Runtime.
/// </summary>
public interface IEntityStore
{
    /// <summary>Epoch of the owning world instance; handles from another epoch are stale.</summary>
    ulong WorldEpoch { get; }

    /// <summary>
    /// Creates an entity with the supplied persistent identity. The caller confirms acceptance and then
    /// registers the returned handle with the object registry; a <see cref="StableId"/> is never reused.
    /// </summary>
    Result<RuntimeHandle> CreateEntity(StableId stableId);

    /// <summary>
    /// Destroys an alive entity and invalidates its handle. Destroying a stale, foreign-epoch, or
    /// already-destroyed handle fails with <see cref="ErrorCode.StaleHandle"/>.
    /// </summary>
    Result<Unit> DestroyEntity(RuntimeHandle entity);

    /// <summary>Returns whether the handle resolves to an alive entity in this world epoch and generation.</summary>
    bool IsAlive(RuntimeHandle entity);

    /// <summary>
    /// Reads a component value by copy. A stale handle fails with <see cref="ErrorCode.StaleHandle"/>;
    /// an unregistered component type or absent component fails with <see cref="ErrorCode.NotFound"/>.
    /// </summary>
    Result<T> Read<T>(RuntimeHandle entity) where T : struct, IComponentData;

    /// <summary>
    /// Adds or overwrites a component value. Stale handles fail with <see cref="ErrorCode.StaleHandle"/>;
    /// unregistered component types fail with <see cref="ErrorCode.NotFound"/>.
    /// </summary>
    Result<Unit> Set<T>(RuntimeHandle entity, in T value) where T : struct, IComponentData;

    /// <summary>
    /// Removes a component value; removing an already absent component is a successful no-op.
    /// Stale handles fail with <see cref="ErrorCode.StaleHandle"/>; unregistered component types fail
    /// with <see cref="ErrorCode.NotFound"/>.
    /// </summary>
    Result<Unit> Remove<T>(RuntimeHandle entity) where T : struct, IComponentData;

    /// <summary>
    /// Returns a read-only snapshot of alive entities matching <paramref name="descriptor"/>, ordered by
    /// <see cref="StableId"/> ascending. An unknown <see cref="ComponentTypeId"/> in AllOf matches no entity;
    /// an unknown identifier in NoneOf excludes no entity. A null descriptor or null list yields an empty result.
    /// </summary>
    IReadOnlyList<RuntimeHandle> Query(QueryDescriptor descriptor);

    /// <summary>
    /// Atomically validates and applies all commands in <paramref name="buffer"/>. Any validation failure
    /// leaves store state unchanged and leaves the buffer uncommitted for <see cref="EntityCommandBuffer.Abort"/>
    /// or disposal. A successful apply seals and clears the buffer.
    /// </summary>
    Result<Unit> ApplyStructuralChanges(EntityCommandBuffer buffer);
}
