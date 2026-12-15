using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Storage.Abstractions;

namespace Gsr.Storage.Soa;

/// <summary>
/// Minimal sparse-set/SoA backend for <see cref="IEntityStore"/>. Each registered component owns a dense value
/// set and a sparse entity-index set; entity slots are reused only with an incremented generation while
/// <see cref="StableId"/> tombstones are retained permanently.
/// Component types are bound explicitly through <see cref="RegisterComponent{T}"/>; no CLR hash, type name, or
/// dictionary enumeration order participates in identity or output ordering. Reads take a shared lock and
/// structural commits take an exclusive lock under the single logical committer model.
/// Synchronizing creation with an object registry is the responsibility of the upper World/CommitCoordinator
/// layer because this assembly does not reference Gsr.Runtime.
/// </summary>
public sealed class SoaEntityStore : IEntityStore, IDisposable
{
    private readonly ulong _worldEpoch;
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly List<EntitySlot> _entities = new();
    private readonly Stack<int> _freeIndices = new();
    private readonly Dictionary<StableId, int> _indexByStableId = new();
    private readonly Dictionary<Type, ComponentTypeId> _componentIdsByType = new();
    private readonly Dictionary<ComponentTypeId, ComponentPool> _poolsByTypeId = new();
    private readonly List<ComponentPool> _pools = new();
    private int _disposed;

    /// <summary>Creates an empty store bound to a non-zero world epoch.</summary>
    public SoaEntityStore(ulong worldEpoch)
    {
        if (worldEpoch == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(worldEpoch), "WorldEpoch must be non-zero.");
        }

        _worldEpoch = worldEpoch;
    }

    /// <summary>Epoch embedded in every handle issued by this store instance.</summary>
    public ulong WorldEpoch => _worldEpoch;

    /// <summary>
    /// Binds <typeparamref name="T"/> to a stable <see cref="ComponentTypeId"/>. Registration is one-to-one:
    /// registering either the same component type again or reusing an existing identifier fails with
    /// <see cref="ErrorCode.DuplicateIdentity"/>.
    /// </summary>
    public Result<Unit> RegisterComponent<T>(ComponentTypeId componentTypeId) where T : struct, IComponentData
    {
        if (string.IsNullOrWhiteSpace(componentTypeId.Value))
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "ComponentTypeId is empty."));
        }

        _lock.EnterWriteLock();
        try
        {
            Type componentType = typeof(T);
            if (_componentIdsByType.ContainsKey(componentType))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Component type is already registered.",
                    $"Component type '{componentType.Name}' already has an identifier."));
            }

            if (_poolsByTypeId.ContainsKey(componentTypeId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "ComponentTypeId is already registered.",
                    $"ComponentTypeId '{componentTypeId.Value}' is already bound to a component type."));
            }

            ComponentPool<T> pool = new();
            _componentIdsByType.Add(componentType, componentTypeId);
            _poolsByTypeId.Add(componentTypeId, pool);
            _pools.Add(pool);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public Result<RuntimeHandle> CreateEntity(StableId stableId)
    {
        _lock.EnterWriteLock();
        try
        {
            return CreateEntityCoreLocked(stableId);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public Result<Unit> DestroyEntity(RuntimeHandle entity)
    {
        _lock.EnterWriteLock();
        try
        {
            Result<Unit> resolved = ResolveAliveLocked(entity, out int index);
            if (!resolved.IsSuccess)
            {
                return resolved;
            }

            DestroySlotCore(index);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public bool IsAlive(RuntimeHandle entity)
    {
        _lock.EnterReadLock();
        try
        {
            return IsAliveLocked(entity);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public Result<T> Read<T>(RuntimeHandle entity) where T : struct, IComponentData
    {
        _lock.EnterReadLock();
        try
        {
            Result<Unit> resolved = ResolveAliveLocked(entity, out int index);
            if (!resolved.IsSuccess)
            {
                return Result<T>.Failure(resolved.Error);
            }

            Result<ComponentPool<T>> poolResult = ResolvePoolLocked<T>(out ComponentTypeId componentTypeId);
            if (!poolResult.IsSuccess)
            {
                return Result<T>.Failure(poolResult.Error);
            }

            if (!poolResult.Value.TryGet(index, out T value))
            {
                return Result<T>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Entity does not have the requested component.",
                    $"Component '{componentTypeId.Value}' is absent from entity index {index}."));
            }

            return Result<T>.Success(value);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public Result<Unit> Set<T>(RuntimeHandle entity, in T value) where T : struct, IComponentData
    {
        _lock.EnterWriteLock();
        try
        {
            Result<Unit> resolved = ResolveAliveLocked(entity, out int index);
            if (!resolved.IsSuccess)
            {
                return resolved;
            }

            Result<ComponentPool<T>> poolResult = ResolvePoolLocked<T>(out _);
            if (!poolResult.IsSuccess)
            {
                return Result<Unit>.Failure(poolResult.Error);
            }

            poolResult.Value.Set(index, in value);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public Result<Unit> Remove<T>(RuntimeHandle entity) where T : struct, IComponentData
    {
        _lock.EnterWriteLock();
        try
        {
            Result<Unit> resolved = ResolveAliveLocked(entity, out int index);
            if (!resolved.IsSuccess)
            {
                return resolved;
            }

            Result<ComponentPool<T>> poolResult = ResolvePoolLocked<T>(out _);
            if (!poolResult.IsSuccess)
            {
                return Result<Unit>.Failure(poolResult.Error);
            }

            poolResult.Value.Remove(index);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RuntimeHandle> Query(QueryDescriptor descriptor)
    {
        if (descriptor is null || descriptor.AllOf is null || descriptor.NoneOf is null)
        {
            return Array.Empty<RuntimeHandle>();
        }

        _lock.EnterReadLock();
        try
        {
            foreach (ComponentTypeId requiredTypeId in descriptor.AllOf)
            {
                if (!_poolsByTypeId.ContainsKey(requiredTypeId))
                {
                    return Array.Empty<RuntimeHandle>();
                }
            }

            List<QueryMatch> matches = new();
            for (int entityIndex = 0; entityIndex < _entities.Count; entityIndex++)
            {
                EntitySlot slot = _entities[entityIndex];
                if (!slot.Alive)
                {
                    continue;
                }

                bool includesAll = true;
                foreach (ComponentTypeId requiredTypeId in descriptor.AllOf)
                {
                    if (!_poolsByTypeId[requiredTypeId].Contains(entityIndex))
                    {
                        includesAll = false;
                        break;
                    }
                }

                if (!includesAll)
                {
                    continue;
                }

                bool excludesAny = false;
                foreach (ComponentTypeId excludedTypeId in descriptor.NoneOf)
                {
                    if (_poolsByTypeId.TryGetValue(excludedTypeId, out ComponentPool? excludedPool) &&
                        excludedPool.Contains(entityIndex))
                    {
                        excludesAny = true;
                        break;
                    }
                }

                if (!excludesAny)
                {
                    matches.Add(new QueryMatch(slot.StableId, slot.Handle));
                }
            }

            if (matches.Count == 0)
            {
                return Array.Empty<RuntimeHandle>();
            }

            matches.Sort(static (left, right) => left.StableId.CompareTo(right.StableId));
            RuntimeHandle[] results = new RuntimeHandle[matches.Count];
            for (int index = 0; index < matches.Count; index++)
            {
                results[index] = matches[index].Handle;
            }

            return Array.AsReadOnly(results);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public Result<Unit> ApplyStructuralChanges(EntityCommandBuffer buffer)
    {
        if (buffer is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Entity command buffer is null."));
        }

        _lock.EnterWriteLock();
        try
        {
            return buffer.Apply(new StagingApplier(this));
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>Releases the store's synchronization primitive; repeated calls are safe.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _lock.Dispose();
        }
    }

    private Result<RuntimeHandle> CreateEntityCoreLocked(StableId stableId)
    {
        if (stableId.IsEmpty)
        {
            return Result<RuntimeHandle>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        if (_indexByStableId.ContainsKey(stableId))
        {
            return Result<RuntimeHandle>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "StableId is already known; tombstoned identifiers are never reused."));
        }

        bool reuseSlot = _freeIndices.Count > 0;
        int index = reuseSlot ? _freeIndices.Peek() : _entities.Count;
        uint generation = reuseSlot ? _entities[index].Generation : 1u;
        Result<RuntimeHandle> handleResult = RuntimeHandle.Create(index, generation, _worldEpoch);
        if (!handleResult.IsSuccess)
        {
            return handleResult;
        }

        if (reuseSlot)
        {
            _freeIndices.Pop();
            EntitySlot reusedSlot = _entities[index];
            reusedSlot.Alive = true;
            reusedSlot.StableId = stableId;
            reusedSlot.Handle = handleResult.Value;
        }
        else
        {
            _entities.Add(new EntitySlot
            {
                Alive = true,
                Generation = generation,
                StableId = stableId,
                Handle = handleResult.Value,
            });
        }

        _indexByStableId.Add(stableId, index);
        return handleResult;
    }

    private void DestroySlotCore(int index)
    {
        EntitySlot slot = _entities[index];
        slot.Alive = false;
        slot.StableId = default;
        slot.Handle = default;

        foreach (ComponentPool pool in _pools)
        {
            pool.Remove(index);
        }

        if (slot.Generation < uint.MaxValue)
        {
            slot.Generation++;
            _freeIndices.Push(index);
        }
    }

    private bool IsAliveLocked(RuntimeHandle entity)
    {
        if (entity.Index < 0 || entity.Generation == 0 || entity.WorldEpoch != _worldEpoch)
        {
            return false;
        }

        if (entity.Index >= _entities.Count)
        {
            return false;
        }

        EntitySlot slot = _entities[entity.Index];
        return slot.Alive && slot.Generation == entity.Generation && slot.Handle == entity;
    }

    private Result<Unit> ResolveAliveLocked(RuntimeHandle entity, out int index)
    {
        index = -1;
        if (entity.Index < 0 || entity.Generation == 0 || entity.WorldEpoch == 0)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "RuntimeHandle is invalid."));
        }

        if (entity.WorldEpoch != _worldEpoch)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "RuntimeHandle belongs to a stale world epoch."));
        }

        if (entity.Index >= _entities.Count)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "RuntimeHandle is stale or unknown."));
        }

        EntitySlot slot = _entities[entity.Index];
        if (!slot.Alive)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "RuntimeHandle refers to a destroyed entity."));
        }

        if (slot.Generation != entity.Generation || slot.Handle != entity)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "RuntimeHandle generation is stale."));
        }

        index = entity.Index;
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ResolveAliveByStableIdLocked(StableId stableId)
    {
        if (stableId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        if (!_indexByStableId.TryGetValue(stableId, out int index))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "StableId is not known to this store."));
        }

        EntitySlot slot = _entities[index];
        if (!slot.Alive || slot.StableId != stableId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.StaleHandle,
                "StableId refers to a destroyed entity."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<ComponentPool<T>> ResolvePoolLocked<T>(out ComponentTypeId componentTypeId)
        where T : struct, IComponentData
    {
        if (!_componentIdsByType.TryGetValue(typeof(T), out componentTypeId))
        {
            return Result<ComponentPool<T>>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Component type is not registered.",
                $"Component type '{typeof(T).Name}' has no ComponentTypeId registration."));
        }

        if (!_poolsByTypeId.TryGetValue(componentTypeId, out ComponentPool? pool) ||
            pool is not ComponentPool<T> typedPool)
        {
            return Result<ComponentPool<T>>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Registered component pool is inconsistent.",
                $"ComponentTypeId '{componentTypeId.Value}' does not map to component type '{typeof(T).Name}'."));
        }

        return Result<ComponentPool<T>>.Success(typedPool);
    }

    private Result<Unit> ResolveAliveIndexForCommitLocked(StableId stableId, out int index)
    {
        index = -1;
        if (stableId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        if (!_indexByStableId.TryGetValue(stableId, out int foundIndex))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Validated StableId is missing during commit."));
        }

        EntitySlot slot = _entities[foundIndex];
        if (!slot.Alive || slot.StableId != stableId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Validated entity is not alive during commit."));
        }

        index = foundIndex;
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ApplyCreateCoreLocked(StableId stableId)
    {
        Result<RuntimeHandle> created = CreateEntityCoreLocked(stableId);
        if (!created.IsSuccess)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Validated create failed during commit.",
                created.Error.Message));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ApplyDestroyCoreLocked(StableId stableId)
    {
        Result<Unit> resolved = ResolveAliveIndexForCommitLocked(stableId, out int index);
        if (!resolved.IsSuccess)
        {
            return resolved;
        }

        DestroySlotCore(index);
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ApplySetCoreLocked<T>(StableId stableId, ComponentPool<T> pool, T value)
        where T : struct, IComponentData
    {
        Result<Unit> resolved = ResolveAliveIndexForCommitLocked(stableId, out int index);
        if (!resolved.IsSuccess)
        {
            return resolved;
        }

        pool.Set(index, in value);
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ApplyRemoveCoreLocked(StableId stableId, ComponentPool pool)
    {
        Result<Unit> resolved = ResolveAliveIndexForCommitLocked(stableId, out int index);
        if (!resolved.IsSuccess)
        {
            return resolved;
        }

        pool.Remove(index);
        return Result<Unit>.Success(Unit.Value);
    }

    private readonly record struct QueryMatch(StableId StableId, RuntimeHandle Handle);

    private sealed class EntitySlot
    {
        public bool Alive { get; set; }
        public uint Generation { get; set; }
        public StableId StableId { get; set; }
        public RuntimeHandle Handle { get; set; }
    }

    private abstract class ComponentPool
    {
        public abstract bool Contains(int entityIndex);

        public abstract void Remove(int entityIndex);
    }

    private sealed class ComponentPool<T> : ComponentPool where T : struct, IComponentData
    {
        private int[] _sparse = Array.Empty<int>();
        private readonly List<int> _denseEntityIndices = new();
        private readonly List<T> _denseValues = new();

        public bool TryGet(int entityIndex, out T value)
        {
            int denseIndex = FindDenseIndex(entityIndex);
            if (denseIndex < 0)
            {
                value = default;
                return false;
            }

            value = _denseValues[denseIndex];
            return true;
        }

        public void Set(int entityIndex, in T value)
        {
            int denseIndex = FindDenseIndex(entityIndex);
            if (denseIndex >= 0)
            {
                _denseValues[denseIndex] = value;
                return;
            }

            EnsureSparseCapacity(entityIndex);
            denseIndex = _denseValues.Count;
            _sparse[entityIndex] = denseIndex;
            _denseEntityIndices.Add(entityIndex);
            _denseValues.Add(value);
        }

        public override bool Contains(int entityIndex)
        {
            return FindDenseIndex(entityIndex) >= 0;
        }

        public override void Remove(int entityIndex)
        {
            int denseIndex = FindDenseIndex(entityIndex);
            if (denseIndex < 0)
            {
                return;
            }

            int lastIndex = _denseValues.Count - 1;
            if (denseIndex != lastIndex)
            {
                int movedEntityIndex = _denseEntityIndices[lastIndex];
                T movedValue = _denseValues[lastIndex];
                _denseEntityIndices[denseIndex] = movedEntityIndex;
                _denseValues[denseIndex] = movedValue;
                _sparse[movedEntityIndex] = denseIndex;
            }

            _denseEntityIndices.RemoveAt(lastIndex);
            _denseValues.RemoveAt(lastIndex);
            _sparse[entityIndex] = -1;
        }

        private int FindDenseIndex(int entityIndex)
        {
            if (entityIndex < 0 || entityIndex >= _sparse.Length)
            {
                return -1;
            }

            int denseIndex = _sparse[entityIndex];
            return denseIndex >= 0 ? denseIndex : -1;
        }

        private void EnsureSparseCapacity(int entityIndex)
        {
            int required = entityIndex + 1;
            if (required <= _sparse.Length)
            {
                return;
            }

            int newLength = Math.Max(required, Math.Max(4, _sparse.Length * 2));
            int oldLength = _sparse.Length;
            Array.Resize(ref _sparse, newLength);
            Array.Fill(_sparse, -1, oldLength, newLength - oldLength);
        }
    }

    private abstract class StagedOperation
    {
        public abstract Result<Unit> Apply(SoaEntityStore store);
    }

    private sealed class StagedCreate : StagedOperation
    {
        private readonly StableId _stableId;

        public StagedCreate(StableId stableId) => _stableId = stableId;

        public override Result<Unit> Apply(SoaEntityStore store) => store.ApplyCreateCoreLocked(_stableId);
    }

    private sealed class StagedDestroy : StagedOperation
    {
        private readonly StableId _stableId;

        public StagedDestroy(StableId stableId) => _stableId = stableId;

        public override Result<Unit> Apply(SoaEntityStore store) => store.ApplyDestroyCoreLocked(_stableId);
    }

    private sealed class StagedSet<T> : StagedOperation where T : struct, IComponentData
    {
        private readonly StableId _stableId;
        private readonly ComponentPool<T> _pool;
        private readonly T _value;

        public StagedSet(StableId stableId, ComponentPool<T> pool, in T value)
        {
            _stableId = stableId;
            _pool = pool;
            _value = value;
        }

        public override Result<Unit> Apply(SoaEntityStore store)
        {
            return store.ApplySetCoreLocked(_stableId, _pool, _value);
        }
    }

    private sealed class StagedRemove : StagedOperation
    {
        private readonly StableId _stableId;
        private readonly ComponentPool _pool;

        public StagedRemove(StableId stableId, ComponentPool pool)
        {
            _stableId = stableId;
            _pool = pool;
        }

        public override Result<Unit> Apply(SoaEntityStore store) => store.ApplyRemoveCoreLocked(_stableId, _pool);
    }

    private sealed class StagingApplier : IEntityCommandBufferApplier
    {
        private readonly SoaEntityStore _store;
        private readonly List<StagedOperation> _operations = new();
        private readonly Dictionary<StableId, bool> _virtualAlive = new();
        private readonly HashSet<StableId> _createdStableIds = new();

        public StagingApplier(SoaEntityStore store)
        {
            _store = store;
        }

        public Result<Unit> StageCreate(StableId stableId)
        {
            if (stableId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
            }

            if (_store._indexByStableId.ContainsKey(stableId) || _createdStableIds.Contains(stableId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "StableId is already known; tombstoned identifiers are never reused."));
            }

            _createdStableIds.Add(stableId);
            _virtualAlive.Add(stableId, true);
            _operations.Add(new StagedCreate(stableId));
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> StageDestroy(StableId stableId)
        {
            Result<Unit> alive = EnsureVirtualAlive(stableId);
            if (!alive.IsSuccess)
            {
                return alive;
            }

            _virtualAlive[stableId] = false;
            _operations.Add(new StagedDestroy(stableId));
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> StageSet<T>(StableId stableId, in T component) where T : struct, IComponentData
        {
            Result<Unit> alive = EnsureVirtualAlive(stableId);
            if (!alive.IsSuccess)
            {
                return alive;
            }

            Result<ComponentPool<T>> poolResult = _store.ResolvePoolLocked<T>(out _);
            if (!poolResult.IsSuccess)
            {
                return Result<Unit>.Failure(poolResult.Error);
            }

            _operations.Add(new StagedSet<T>(stableId, poolResult.Value, in component));
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> StageRemove<T>(StableId stableId) where T : struct, IComponentData
        {
            Result<Unit> alive = EnsureVirtualAlive(stableId);
            if (!alive.IsSuccess)
            {
                return alive;
            }

            Result<ComponentPool<T>> poolResult = _store.ResolvePoolLocked<T>(out _);
            if (!poolResult.IsSuccess)
            {
                return Result<Unit>.Failure(poolResult.Error);
            }

            _operations.Add(new StagedRemove(stableId, poolResult.Value));
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> Commit()
        {
            foreach (StagedOperation operation in _operations)
            {
                Result<Unit> applied = operation.Apply(_store);
                if (!applied.IsSuccess)
                {
                    return applied;
                }
            }

            _operations.Clear();
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> EnsureVirtualAlive(StableId stableId)
        {
            if (_virtualAlive.TryGetValue(stableId, out bool virtualAlive))
            {
                if (!virtualAlive)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.StaleHandle,
                        "StableId refers to a destroyed entity."));
                }

                return Result<Unit>.Success(Unit.Value);
            }

            Result<Unit> resolved = _store.ResolveAliveByStableIdLocked(stableId);
            if (!resolved.IsSuccess)
            {
                return resolved;
            }

            _virtualAlive[stableId] = true;
            return resolved;
        }
    }
}
