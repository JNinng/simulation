using System.Runtime.CompilerServices;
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
    private EntitySlot[] _entities = Array.Empty<EntitySlot>();
    private int _entityCount;
    private readonly Stack<int> _freeIndices = new();
    private readonly Dictionary<StableId, int> _indexByStableId = new();
    private readonly Dictionary<Type, ComponentTypeId> _componentIdsByType = new();
    private readonly Dictionary<Type, ComponentPool> _poolsByClrType = new();
    private readonly Dictionary<ComponentTypeId, ComponentPool> _poolsByTypeId = new();
    private readonly List<ComponentPool> _pools = new();
    private readonly SortedEntityIndex _sortedIndex = new();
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
            _poolsByClrType.Add(componentType, pool);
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

            if (!TryResolvePoolLocked<T>(out ComponentPool<T>? pool, out GsrError error))
            {
                return Result<T>.Failure(error);
            }

            T value;
            if (!pool!.TryGet(index, out value))
            {
                ComponentTypeId componentTypeId = _componentIdsByType[typeof(T)];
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
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

            if (!TryResolvePoolLocked<T>(out ComponentPool<T>? pool, out GsrError error))
            {
                return Result<Unit>.Failure(error);
            }

            pool!.Set(index, in value);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

            if (!TryResolvePoolLocked<T>(out ComponentPool<T>? pool, out GsrError error))
            {
                return Result<Unit>.Failure(error);
            }

            pool!.Remove(index);
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public IReadOnlyList<RuntimeHandle> Query(QueryDescriptor descriptor)
    {
        if (descriptor is null || descriptor.AllOf is null || descriptor.NoneOf is null)
        {
            return Array.Empty<RuntimeHandle>();
        }

        _lock.EnterReadLock();
        try
        {
            IReadOnlyList<ComponentTypeId> allOf = descriptor.AllOf;
            IReadOnlyList<ComponentTypeId> noneOf = descriptor.NoneOf;
            ComponentPool[] required = new ComponentPool[allOf.Count];
            int requiredCount = 0;
            for (int index = 0; index < allOf.Count; index++)
            {
                if (!_poolsByTypeId.TryGetValue(allOf[index], out ComponentPool? requiredPool))
                {
                    return Array.Empty<RuntimeHandle>();
                }

                bool duplicate = false;
                for (int existingIndex = 0; existingIndex < requiredCount; existingIndex++)
                {
                    if (ReferenceEquals(required[existingIndex], requiredPool))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    required[requiredCount++] = requiredPool;
                }
            }

            ComponentPool[] excluded = new ComponentPool[noneOf.Count];
            int excludedCount = 0;
            for (int index = 0; index < noneOf.Count; index++)
            {
                if (!_poolsByTypeId.TryGetValue(noneOf[index], out ComponentPool? excludedPool))
                {
                    continue;
                }

                bool duplicate = false;
                for (int existingIndex = 0; existingIndex < excludedCount; existingIndex++)
                {
                    if (ReferenceEquals(excluded[existingIndex], excludedPool))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    excluded[excludedCount++] = excludedPool;
                }
            }

            // Check the most selective component first so short-circuiting skips the remaining pools quickly.
            for (int left = 1; left < requiredCount; left++)
            {
                ComponentPool current = required[left];
                int right = left - 1;
                while (right >= 0 && required[right].DenseCount > current.DenseCount)
                {
                    required[right + 1] = required[right];
                    right--;
                }

                required[right + 1] = current;
            }

            if (requiredCount == 0 && excludedCount == 0)
            {
                int aliveCount = _sortedIndex.Count;
                if (aliveCount == 0)
                {
                    return Array.Empty<RuntimeHandle>();
                }

                RuntimeHandle[] all = new RuntimeHandle[aliveCount];
                _sortedIndex.CopyHandles(all);
                return Array.AsReadOnly(all);
            }

            int matches = 0;
            for (int blockIndex = 0; blockIndex < _sortedIndex.BlockCount; blockIndex++)
            {
                SortedBlockIndex block = _sortedIndex.BlockAt(blockIndex);
                RuntimeHandle[] handles = block.Handles;
                int count = _sortedIndex.BlockCountAt(blockIndex);
                for (int entry = 0; entry < count; entry++)
                {
                    if (Matches(handles[entry].Index, required, requiredCount, excluded, excludedCount))
                    {
                        matches++;
                    }
                }
            }

            if (matches == 0)
            {
                return Array.Empty<RuntimeHandle>();
            }

            RuntimeHandle[] results = new RuntimeHandle[matches];
            int destination = 0;
            for (int blockIndex = 0; blockIndex < _sortedIndex.BlockCount; blockIndex++)
            {
                SortedBlockIndex block = _sortedIndex.BlockAt(blockIndex);
                RuntimeHandle[] handles = block.Handles;
                int count = _sortedIndex.BlockCountAt(blockIndex);
                for (int entry = 0; entry < count; entry++)
                {
                    RuntimeHandle handle = handles[entry];
                    if (Matches(handle.Index, required, requiredCount, excluded, excludedCount))
                    {
                        results[destination++] = handle;
                    }
                }
            }

            return Array.AsReadOnly(results);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool Matches(
            int entityIndex,
            ComponentPool[] required,
            int requiredCount,
            ComponentPool[] excluded,
            int excludedCount)
    {
        for (int index = 0; index < requiredCount; index++)
        {
            if (!required[index].Contains(entityIndex))
            {
                return false;
            }
        }

        for (int index = 0; index < excludedCount; index++)
        {
            if (excluded[index].Contains(entityIndex))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
        int index = reuseSlot ? _freeIndices.Peek() : _entityCount;
        uint generation = reuseSlot ? _entities[index].Generation : 1u;
        Result<RuntimeHandle> handleResult = RuntimeHandle.Create(index, generation, _worldEpoch);
        if (!handleResult.IsSuccess)
        {
            return handleResult;
        }

        if (reuseSlot)
        {
            _freeIndices.Pop();
        }
        else
        {
            if (index == _entities.Length)
            {
                Array.Resize(ref _entities, Math.Max(4, _entities.Length * 2));
            }

            _entityCount = index + 1;
        }

        _entities[index].Alive = true;
        _entities[index].Generation = generation;
        _entities[index].StableId = stableId;
        _entities[index].Handle = handleResult.Value;

        _indexByStableId.Add(stableId, index);
        _sortedIndex.Insert(stableId, handleResult.Value);
        return handleResult;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DestroySlotCore(int index)
    {
        StableId stableId = _entities[index].StableId;
        _entities[index].Alive = false;
        _entities[index].StableId = default;
        _entities[index].Handle = default;

        for (int poolIndex = 0; poolIndex < _pools.Count; poolIndex++)
        {
            _pools[poolIndex].Remove(index);
        }

        _sortedIndex.Remove(stableId);

        if (_entities[index].Generation < uint.MaxValue)
        {
            _entities[index].Generation++;
            _freeIndices.Push(index);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool IsAliveLocked(RuntimeHandle entity)
    {
        if (entity.Index < 0 || entity.Generation == 0 || entity.WorldEpoch != _worldEpoch)
        {
            return false;
        }

        if (entity.Index >= _entityCount)
        {
            return false;
        }

        EntitySlot slot = _entities[entity.Index];
        return slot.Alive && slot.Generation == entity.Generation && slot.Handle == entity;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

        if (entity.Index >= _entityCount)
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool TryResolvePoolLocked<T>(out ComponentPool<T>? typedPool, out GsrError error)
            where T : struct, IComponentData
    {
        Type componentType = typeof(T);
        if (_poolsByClrType.TryGetValue(componentType, out ComponentPool? pool))
        {
            if (pool is ComponentPool<T> resolved)
            {
                typedPool = resolved;
                error = default;
                return true;
            }
        }

        if (!_componentIdsByType.TryGetValue(componentType, out ComponentTypeId componentTypeId))
        {
            typedPool = null;
            error = new GsrError(
                ErrorCode.NotFound,
                "Component type is not registered.",
                $"Component type '{componentType.Name}' has no ComponentTypeId registration.");
            return false;
        }

        typedPool = null;
        error = new GsrError(
            ErrorCode.CoreInvariantViolation,
            "Registered component pool is inconsistent.",
            $"ComponentTypeId '{componentTypeId.Value}' does not map to component type '{componentType.Name}'.");
        return false;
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

    private struct EntitySlot
    {
        public bool Alive;
        public uint Generation;
        public StableId StableId;
        public RuntimeHandle Handle;
    }

    private abstract class ComponentPool
    {
        protected int[] Sparse = Array.Empty<int>();

        public int DenseCount { get; protected set; }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public bool Contains(int entityIndex)
        {
            if ((uint)entityIndex >= (uint)Sparse.Length)
            {
                return false;
            }

            return Sparse[entityIndex] >= 0;
        }

        public abstract void Remove(int entityIndex);
    }

    private sealed class ComponentPool<T> : ComponentPool where T : struct, IComponentData
    {
        private int[] _denseEntityIndices = Array.Empty<int>();
        private T[] _denseValues = Array.Empty<T>();
        private int _denseCount;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Set(int entityIndex, in T value)
        {
            int denseIndex = FindDenseIndex(entityIndex);
            if (denseIndex >= 0)
            {
                _denseValues[denseIndex] = value;
                return;
            }

            EnsureSparseCapacity(entityIndex);
            denseIndex = _denseCount;
            if (denseIndex == _denseValues.Length)
            {
                int newLength = Math.Max(4, _denseValues.Length * 2);
                Array.Resize(ref _denseEntityIndices, newLength);
                Array.Resize(ref _denseValues, newLength);
            }

            _denseEntityIndices[denseIndex] = entityIndex;
            _denseValues[denseIndex] = value;
            Sparse[entityIndex] = denseIndex;
            _denseCount = denseIndex + 1;
            DenseCount = _denseCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override void Remove(int entityIndex)
        {
            int denseIndex = FindDenseIndex(entityIndex);
            if (denseIndex < 0)
            {
                return;
            }

            int lastIndex = _denseCount - 1;
            if (denseIndex != lastIndex)
            {
                int movedEntityIndex = _denseEntityIndices[lastIndex];
                _denseEntityIndices[denseIndex] = movedEntityIndex;
                _denseValues[denseIndex] = _denseValues[lastIndex];
                Sparse[movedEntityIndex] = denseIndex;
            }

            _denseValues[lastIndex] = default;
            _denseCount = lastIndex;
            DenseCount = lastIndex;
            Sparse[entityIndex] = -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private int FindDenseIndex(int entityIndex)
        {
            if ((uint)entityIndex >= (uint)Sparse.Length)
            {
                return -1;
            }

            int denseIndex = Sparse[entityIndex];
            return denseIndex >= 0 ? denseIndex : -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void EnsureSparseCapacity(int entityIndex)
        {
            int required = entityIndex + 1;
            if (required <= Sparse.Length)
            {
                return;
            }

            int newLength = Math.Max(required, Math.Max(4, Sparse.Length * 2));
            int oldLength = Sparse.Length;
            Array.Resize(ref Sparse, newLength);
            Array.Fill(Sparse, -1, oldLength, newLength - oldLength);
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

            if (!_store.TryResolvePoolLocked<T>(out ComponentPool<T>? pool, out GsrError error))
            {
                return Result<Unit>.Failure(error);
            }

            _operations.Add(new StagedSet<T>(stableId, pool!, in component));
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> StageRemove<T>(StableId stableId) where T : struct, IComponentData
        {
            Result<Unit> alive = EnsureVirtualAlive(stableId);
            if (!alive.IsSuccess)
            {
                return alive;
            }

            if (!_store.TryResolvePoolLocked<T>(out ComponentPool<T>? pool, out GsrError error))
            {
                return Result<Unit>.Failure(error);
            }

            _operations.Add(new StagedRemove(stableId, pool!));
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

    private sealed class SortedEntityIndex
    {
        private const int MaximumBlockLength = 1024;
        private const int MinimumBlockCapacity = 256;
        private readonly List<SortedBlockIndex> _blocks = new();

        public int BlockCount => _blocks.Count;

        public int Count
        {
            get
            {
                int total = 0;
                for (int index = 0; index < _blocks.Count; index++)
                {
                    total += _blocks[index].Count;
                }

                return total;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public SortedBlockIndex BlockAt(int index) => _blocks[index];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int BlockCountAt(int index) => _blocks[index].Count;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Insert(StableId key, RuntimeHandle handle)
        {
            if (_blocks.Count == 0)
            {
                SortedBlockIndex first = new(MinimumBlockCapacity);
                first.Keys[0] = key;
                first.Handles[0] = handle;
                first.Count = 1;
                _blocks.Add(first);
                return;
            }

            int blockIndex = FindBlockForKey(key);
            SortedBlockIndex block = _blocks[blockIndex];
            int position = block.LowerBound(key);
            if (position < block.Count && block.Keys[position] == key)
            {
                block.Handles[position] = handle;
                return;
            }

            block.InsertAt(position, key, handle);
            if (block.Count > MaximumBlockLength)
            {
                SortedBlockIndex split = block.Split();
                _blocks.Insert(blockIndex + 1, split);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Remove(StableId key)
        {
            if (_blocks.Count == 0)
            {
                return;
            }

            int blockIndex = FindBlockForKey(key);
            SortedBlockIndex block = _blocks[blockIndex];
            int position = block.LowerBound(key);
            if (position >= block.Count || block.Keys[position] != key)
            {
                return;
            }

            block.RemoveAt(position);
            if (block.Count == 0)
            {
                _blocks.RemoveAt(blockIndex);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void CopyHandles(RuntimeHandle[] destination)
        {
            int offset = 0;
            for (int blockIndex = 0; blockIndex < _blocks.Count; blockIndex++)
            {
                SortedBlockIndex block = _blocks[blockIndex];
                Array.Copy(block.Handles, 0, destination, offset, block.Count);
                offset += block.Count;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private int FindBlockForKey(StableId key)
        {
            int low = 0;
            int high = _blocks.Count - 1;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                SortedBlockIndex block = _blocks[middle];
                if (block.Keys[block.Count - 1].CompareTo(key) < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    private sealed class SortedBlockIndex
    {
        public StableId[] Keys;
        public RuntimeHandle[] Handles;
        public int Count;

        public SortedBlockIndex(int capacity)
        {
            Keys = new StableId[capacity];
            Handles = new RuntimeHandle[capacity];
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int LowerBound(StableId key)
        {
            int low = 0;
            int high = Count;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (Keys[middle].CompareTo(key) < 0)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void InsertAt(int position, StableId key, RuntimeHandle handle)
        {
            if (Count == Keys.Length)
            {
                int newLength = Keys.Length * 2;
                Array.Resize(ref Keys, newLength);
                Array.Resize(ref Handles, newLength);
            }

            if (position < Count)
            {
                Array.Copy(Keys, position, Keys, position + 1, Count - position);
                Array.Copy(Handles, position, Handles, position + 1, Count - position);
            }

            Keys[position] = key;
            Handles[position] = handle;
            Count++;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void RemoveAt(int position)
        {
            int remaining = Count - position - 1;
            if (remaining > 0)
            {
                Array.Copy(Keys, position + 1, Keys, position, remaining);
                Array.Copy(Handles, position + 1, Handles, position, remaining);
            }

            Count--;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public SortedBlockIndex Split()
        {
            int half = Count / 2;
            int secondCount = Count - half;
            SortedBlockIndex split = new(Keys.Length);
            Array.Copy(Keys, half, split.Keys, 0, secondCount);
            Array.Copy(Handles, half, split.Handles, 0, secondCount);
            split.Count = secondCount;

            for (int index = half; index < Count; index++)
            {
                Keys[index] = default;
                Handles[index] = default;
            }

            Count = half;
            return split;
        }
    }
}
