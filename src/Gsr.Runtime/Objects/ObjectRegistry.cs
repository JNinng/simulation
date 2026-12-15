using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Runtime.Objects;

/// <summary>
/// Single-world object catalog and reference resolver. It stores only identity, handle, and life state,
/// never domain object state. Writes are serialized safe-point operations; reads use a shared lock.
/// </summary>
public sealed class ObjectRegistry : IObjectRegistry, IDisposable
{
    private readonly WorldId _worldId;
    private readonly ulong _worldEpoch;
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly Dictionary<ObjectKindId, ObjectKindDescriptor> _kinds = new();
    private readonly Dictionary<ObjectRef, RegistryEntry> _entriesByReference = new();
    private readonly Dictionary<StableId, ObjectRef> _referencesByStableId = new();
    private readonly Dictionary<RuntimeHandle, RegistryEntry> _entriesByHandle = new();
    private readonly HashSet<StableId> _stableIdTombstones = new();
    private readonly HashSet<RuntimeHandle> _handleTombstones = new();
    private int _disposed;

    /// <summary>
    /// Creates a catalog bound to one world and its current runtime epoch.
    /// </summary>
    public ObjectRegistry(WorldId worldId, ulong worldEpoch)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
        }

        if (worldEpoch == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(worldEpoch), "WorldEpoch must be non-zero.");
        }

        _worldId = worldId;
        _worldEpoch = worldEpoch;
    }

    public Result<Unit> RegisterKind(ObjectKindDescriptor descriptor)
    {
        if (descriptor is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Object kind descriptor is null."));
        }

        if (string.IsNullOrEmpty(descriptor.KindId.Value))
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Object kind identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(descriptor.OwnerModuleId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object kind owner module identifier is empty."));
        }

        _lock.EnterWriteLock();
        try
        {
            if (_kinds.TryGetValue(descriptor.KindId, out ObjectKindDescriptor? existing))
            {
                if (!string.Equals(existing.OwnerModuleId, descriptor.OwnerModuleId, StringComparison.Ordinal))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.OwnershipConflict,
                        "Object kind is already registered by another owner module.",
                        $"Kind '{descriptor.KindId.Value}' is owned by '{existing.OwnerModuleId}'."));
                }

                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Object kind is already registered.",
                    $"Kind '{descriptor.KindId.Value}' is already registered."));
            }

            _kinds.Add(descriptor.KindId, descriptor);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public Result<Unit> Register(ObjectRef reference, RuntimeHandle handle)
    {
        if (!IsValidReference(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object reference has an empty identity part."));
        }

        if (!IsValidHandle(handle))
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Runtime handle is invalid."));
        }

        if (reference.World != _worldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Object reference belongs to another world."));
        }

        if (handle.WorldEpoch != _worldEpoch)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "Runtime handle belongs to a stale world epoch."));
        }

        _lock.EnterWriteLock();
        try
        {
            if (!_kinds.ContainsKey(reference.Kind))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Object kind is not registered.",
                    $"Kind '{reference.Kind.Value}' is not registered."));
            }

            if (_stableIdTombstones.Contains(reference.Id))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "StableId belongs to an unregistered object and cannot be reused."));
            }

            if (_entriesByReference.ContainsKey(reference) || _referencesByStableId.ContainsKey(reference.Id))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Object reference is already registered."));
            }

            if (_entriesByHandle.ContainsKey(handle) || _handleTombstones.Contains(handle))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Runtime handle is already registered."));
            }

            RegistryEntry entry = new(reference, handle);
            _entriesByReference.Add(reference, entry);
            _referencesByStableId.Add(reference.Id, reference);
            _entriesByHandle.Add(handle, entry);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public Result<ObjectResolution> Resolve(ObjectRef reference)
    {
        if (!IsValidReference(reference))
        {
            return Result<ObjectResolution>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object reference has an empty identity part."));
        }

        if (reference.World != _worldId)
        {
            return Result<ObjectResolution>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Object reference belongs to another world."));
        }

        _lock.EnterReadLock();
        try
        {
            if (!_entriesByReference.TryGetValue(reference, out RegistryEntry? entry))
            {
                return Result<ObjectResolution>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Object reference is not registered."));
            }

            if (entry.State == ObjectLifeState.Retiring)
            {
                return Result<ObjectResolution>.Failure(new GsrError(
                    ErrorCode.ObjectRetiring,
                    "Object is retiring and cannot be resolved."));
            }

            return Result<ObjectResolution>.Success(
                new ObjectResolution(entry.Reference, entry.Handle, entry.State));
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public Result<ObjectResolution> Resolve(RuntimeHandle handle)
    {
        if (!IsValidHandle(handle))
        {
            return Result<ObjectResolution>.Failure(new GsrError(ErrorCode.InvalidArgument, "Runtime handle is invalid."));
        }

        if (handle.WorldEpoch != _worldEpoch)
        {
            return Result<ObjectResolution>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "Runtime handle belongs to a stale world epoch."));
        }

        _lock.EnterReadLock();
        try
        {
            if (!_entriesByHandle.TryGetValue(handle, out RegistryEntry? entry))
            {
                return Result<ObjectResolution>.Failure(new GsrError(
                    ErrorCode.StaleHandle,
                    "Runtime handle is stale or unknown."));
            }

            if (entry.Reference.World != _worldId)
            {
                return Result<ObjectResolution>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    "Runtime handle belongs to another world."));
            }

            if (entry.Handle.Generation != handle.Generation)
            {
                return Result<ObjectResolution>.Failure(new GsrError(
                    ErrorCode.StaleHandle,
                    "Runtime handle generation is stale."));
            }

            if (entry.State == ObjectLifeState.Retiring)
            {
                return Result<ObjectResolution>.Failure(new GsrError(
                    ErrorCode.ObjectRetiring,
                    "Object is retiring and cannot be resolved."));
            }

            return Result<ObjectResolution>.Success(
                new ObjectResolution(entry.Reference, entry.Handle, entry.State));
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public bool Exists(ObjectRef reference)
    {
        if (!IsValidReference(reference) || reference.World != _worldId)
        {
            return false;
        }

        _lock.EnterReadLock();
        try
        {
            return _entriesByReference.TryGetValue(reference, out RegistryEntry? entry) &&
                entry.State == ObjectLifeState.Alive;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public Result<Unit> MarkRetiring(ObjectRef reference)
    {
        if (!IsValidReference(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object reference has an empty identity part."));
        }

        if (reference.World != _worldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Object reference belongs to another world."));
        }

        _lock.EnterWriteLock();
        try
        {
            if (!_entriesByReference.TryGetValue(reference, out RegistryEntry? entry))
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "Object reference is not registered."));
            }

            if (entry.State == ObjectLifeState.Retiring)
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidState, "Object is already retiring."));
            }

            entry.State = ObjectLifeState.Retiring;
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public Result<Unit> Unregister(ObjectRef reference)
    {
        if (!IsValidReference(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object reference has an empty identity part."));
        }

        if (reference.World != _worldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Object reference belongs to another world."));
        }

        _lock.EnterWriteLock();
        try
        {
            if (!_entriesByReference.TryGetValue(reference, out RegistryEntry? entry))
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "Object reference is not registered."));
            }

            if (entry.State != ObjectLifeState.Retiring)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Object must be marked retiring before unregister."));
            }

            _entriesByReference.Remove(reference);
            _referencesByStableId.Remove(reference.Id);
            _entriesByHandle.Remove(entry.Handle);
            _stableIdTombstones.Add(reference.Id);
            _handleTombstones.Add(entry.Handle);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public IReadOnlyList<ObjectResolution> Enumerate(ObjectKindId kindId)
    {
        if (string.IsNullOrEmpty(kindId.Value))
        {
            return Array.Empty<ObjectResolution>();
        }

        _lock.EnterReadLock();
        try
        {
            if (!_kinds.ContainsKey(kindId))
            {
                return Array.Empty<ObjectResolution>();
            }

            List<ObjectResolution> results = new();
            foreach (RegistryEntry entry in _entriesByReference.Values)
            {
                if (entry.Reference.Kind == kindId)
                {
                    results.Add(new ObjectResolution(entry.Reference, entry.Handle, entry.State));
                }
            }

            results.Sort(static (left, right) => left.Reference.Id.CompareTo(right.Reference.Id));
            return Array.AsReadOnly(results.ToArray());
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _lock.Dispose();
        }
    }

    private static bool IsValidReference(ObjectRef reference)
    {
        return !reference.World.IsEmpty && !reference.Id.IsEmpty && !string.IsNullOrEmpty(reference.Kind.Value);
    }

    private static bool IsValidHandle(RuntimeHandle handle)
    {
        return handle.Index >= 0 && handle.Generation != 0 && handle.WorldEpoch != 0;
    }

    private sealed class RegistryEntry
    {
        public RegistryEntry(ObjectRef reference, RuntimeHandle handle)
        {
            Reference = reference;
            Handle = handle;
            State = ObjectLifeState.Alive;
        }

        public ObjectRef Reference { get; }

        public RuntimeHandle Handle { get; }

        public ObjectLifeState State { get; set; }
    }
}
