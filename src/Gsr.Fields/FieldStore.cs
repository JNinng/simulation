using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Fields.Contracts;

/// <summary>
/// Thread-safe chunked field store implementing <see cref="IFieldStore"/> (API-FIELD-001). A single logical
/// committer guards registered definitions, chunk storage, versions and dirty tracking under one lock.
/// <para>
/// Chunk coordinates use mathematical floor division over global int32 cell coordinates; local coordinates are
/// always in <c>[0, ChunkEdgeLength - 1]</c>. Unwritten or absent cells read as <see cref="Fixed64.Zero"/>.
/// Values are checked and rejected when outside the inclusive definition range or when arithmetic overflows;
/// values are never clamped. Sparse chunks store only nonzero cells and clear an entry when its final value
/// becomes zero. Dense chunks use a private lazily allocated array.
/// </para>
/// <para>
/// <see cref="CommitAtomically"/> validates writer consistency, duplicate chunks, every expected chunk version and
/// every cell operation/intermediate value before mutating any state, then applies batches ordered by
/// <see cref="FieldChunkKey"/> in one commit barrier. Empty batch lists are rejected with
/// <see cref="ErrorCode.InvalidArgument"/>; a valid batch with no cell operations still increments its chunk
/// version once and marks the chunk dirty.
/// </para>
/// </summary>
public sealed class FieldStore : IFieldStore
{
    private readonly object _sync = new();
    private Dictionary<FieldId, FieldDefinition> _fields = new();
    private Dictionary<FieldChunkKey, FieldChunk> _chunks = new();
    private HashSet<FieldChunkKey> _dirtyChunks = new();

    /// <summary>Creates an empty field store with no registered field definitions.</summary>
    public FieldStore()
    {
    }

    private FieldStore(StoreState state)
    {
        _fields = state.Fields;
        _chunks = state.Chunks;
        _dirtyChunks = state.DirtyChunks;
    }

    /// <summary>
    /// Registers an immutable field definition after validating identity, unit, numeric kind, quantized cell size,
    /// chunk edge length (1..128), and range rules. Duplicate field identities fail with
    /// <see cref="ErrorCode.DuplicateIdentity"/>; invalid definitions fail with
    /// <see cref="ErrorCode.ValidationFailed"/>.
    /// </summary>
    public Result<Unit> RegisterField(FieldDefinition? field)
    {
        Result<FieldDefinition> validated = FieldContractValidation.ValidateDefinition(field);
        if (!validated.IsSuccess)
        {
            return Result<Unit>.Failure(validated.Error);
        }

        FieldDefinition definition = validated.Value;
        lock (_sync)
        {
            if (!_fields.TryAdd(definition.Id, definition))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    FieldErrorReasons.FieldAlreadyRegistered,
                    $"FieldId: '{definition.Id.Value}'."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Returns a registered field definition, or NotFound/InvalidArgument.</summary>
    public Result<FieldDefinition> GetField(FieldId field)
    {
        if (!field.IsValid)
        {
            return Result<FieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidFieldId,
                $"FieldId: '{field.Value}'."));
        }

        lock (_sync)
        {
            if (_fields.TryGetValue(field, out FieldDefinition? definition))
            {
                return Result<FieldDefinition>.Success(definition);
            }
        }

        return Result<FieldDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            FieldErrorReasons.FieldNotRegistered,
            $"FieldId: '{field.Value}'."));
    }

    /// <summary>Returns registered definitions ordered ascending by ordinal <see cref="FieldId"/>.</summary>
    public IReadOnlyList<FieldDefinition> EnumerateFields()
    {
        lock (_sync)
        {
            return Array.AsReadOnly(SnapshotFieldsLocked());
        }
    }

    /// <inheritdoc />
    public Result<Fixed64> Read(FieldId field, int x, int y, int z)
    {
        if (!field.IsValid)
        {
            return Result<Fixed64>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidFieldId,
                $"FieldId: '{field.Value}'."));
        }

        lock (_sync)
        {
            if (!_fields.TryGetValue(field, out FieldDefinition? definition))
            {
                return Result<Fixed64>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    FieldErrorReasons.FieldNotRegistered,
                    $"FieldId: '{field.Value}'."));
            }

            int edgeLength = definition.ChunkEdgeLength;
            FieldContractValidation.ComputeChunkAndLocal(x, edgeLength, out int chunkX, out int localX);
            FieldContractValidation.ComputeChunkAndLocal(y, edgeLength, out int chunkY, out int localY);
            FieldContractValidation.ComputeChunkAndLocal(z, edgeLength, out int chunkZ, out int localZ);
            var key = new FieldChunkKey(field, chunkX, chunkY, chunkZ);
            if (!_chunks.TryGetValue(key, out FieldChunk? chunk))
            {
                return Result<Fixed64>.Success(Fixed64.Zero);
            }

            int index = FieldChunk.ComputeCellIndex(localX, localY, localZ, edgeLength);
            return Result<Fixed64>.Success(chunk.GetValue(index));
        }
    }

    /// <inheritdoc />
    public Result<FieldWriteBatch> BeginWrite(FieldChunkKey chunk, long expectedVersion, string writerId)
    {
        if (!chunk.Field.IsValid)
        {
            return Result<FieldWriteBatch>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidFieldId,
                $"FieldId: '{chunk.Field.Value}'."));
        }

        if (expectedVersion < 0)
        {
            return Result<FieldWriteBatch>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidVersion,
                $"ExpectedVersion must be non-negative, got {expectedVersion}."));
        }

        if (!FieldContractValidation.IsValidMetadataText(writerId))
        {
            return Result<FieldWriteBatch>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidWriterId,
                "WriterId is empty or invalid."));
        }

        lock (_sync)
        {
            if (!_fields.TryGetValue(chunk.Field, out FieldDefinition? definition))
            {
                return Result<FieldWriteBatch>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    FieldErrorReasons.FieldNotRegistered,
                    $"FieldId: '{chunk.Field.Value}'."));
            }

            if (!FieldContractValidation.TryValidateChunkKey(definition, chunk, out GsrError keyError))
            {
                return Result<FieldWriteBatch>.Failure(keyError);
            }

            return Result<FieldWriteBatch>.Success(new FieldWriteBatch(
                this,
                definition,
                chunk,
                expectedVersion,
                writerId!));
        }
    }

    /// <inheritdoc />
    public Result<Unit> Commit(FieldWriteBatch batch)
    {
        if (batch is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidBatch,
                "Write batch is null."));
        }

        return CommitAtomically([batch]);
    }

    /// <inheritdoc />
    public Result<Unit> CommitAtomically(IReadOnlyList<FieldWriteBatch> batches)
    {
        if (batches is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidBatch,
                "Batch list is null."));
        }

        if (batches.Count == 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidBatch,
                "Batch list is empty."));
        }

        FieldWriteBatch[] snapshot = new FieldWriteBatch[batches.Count];
        for (int index = 0; index < batches.Count; index++)
        {
            FieldWriteBatch? batch = batches[index];
            if (batch is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    FieldErrorReasons.InvalidBatch,
                    $"Batch at index {index} is null."));
            }

            snapshot[index] = batch;
        }

        lock (_sync)
        {
            List<FieldWriteBatch> lockTargets = new();
            HashSet<FieldWriteBatch> distinct = new(ReferenceEqualityComparer.Instance);
            foreach (FieldWriteBatch batch in snapshot)
            {
                if (!ReferenceEquals(batch.OwnerStore, this))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.OwnershipConflict,
                        FieldErrorReasons.BatchForeign,
                        $"Batch for chunk '{batch.Chunk}' belongs to a different field store."));
                }

                if (distinct.Add(batch))
                {
                    lockTargets.Add(batch);
                }
            }

            object[] monitors = new object[lockTargets.Count];
            int acquired = 0;
            try
            {
                for (int index = 0; index < lockTargets.Count; index++)
                {
                    monitors[index] = lockTargets[index].SyncRoot;
                    Monitor.Enter(monitors[index]);
                    acquired = index + 1;
                }

                return CommitAtomicallyLocked(snapshot);
            }
            finally
            {
                for (int index = acquired - 1; index >= 0; index--)
                {
                    Monitor.Exit(monitors[index]);
                }
            }
        }
    }

    /// <inheritdoc />
    public long GetChunkVersion(FieldChunkKey chunk)
    {
        lock (_sync)
        {
            return _chunks.TryGetValue(chunk, out FieldChunk? stored) ? stored.Version : 0;
        }
    }

    /// <summary>
    /// Returns dirty chunk keys ordered ascending by <see cref="FieldChunkKey"/>. A chunk becomes dirty when a
    /// commit increments its version; failures never mark chunks dirty.
    /// </summary>
    public IReadOnlyList<FieldChunkKey> GetDirtyChunks()
    {
        lock (_sync)
        {
            return Array.AsReadOnly(SnapshotDirtyLocked());
        }
    }

    /// <summary>Clears dirty tracking without changing stored values or chunk versions. Repeated calls are safe.</summary>
    public void ClearDirtyTracking()
    {
        lock (_sync)
        {
            _dirtyChunks.Clear();
        }
    }

    /// <summary>
    /// Exports a deterministic immutable snapshot containing sorted definitions, sorted chunks with versions and
    /// nonzero cells ordered by local linear index, and sorted dirty chunk keys. Returned collections are read-only
    /// copies and are unaffected by later store mutations.
    /// </summary>
    public FieldStoreSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            FieldDefinition[] fields = SnapshotFieldsLocked();
            FieldChunkKey[] chunkKeys = new FieldChunkKey[_chunks.Count];
            _chunks.Keys.CopyTo(chunkKeys, 0);
            Array.Sort(chunkKeys, static (left, right) => left.CompareTo(right));
            FieldChunkSnapshot[] chunkSnapshots = new FieldChunkSnapshot[chunkKeys.Length];
            for (int index = 0; index < chunkKeys.Length; index++)
            {
                FieldChunkKey key = chunkKeys[index];
                if (!_chunks.TryGetValue(key, out FieldChunk? chunk))
                {
                    throw new InvalidOperationException(
                        "CoreInvariantViolation: chunk key disappeared during snapshot export.");
                }

                FieldCellSnapshot[] cells = chunk.ExportCells();
                chunkSnapshots[index] = new FieldChunkSnapshot(
                    key,
                    chunk.Version,
                    chunk.IsSparse,
                    Array.AsReadOnly(cells));
            }

            FieldChunkKey[] dirty = SnapshotDirtyLocked();
            return new FieldStoreSnapshot(
                FieldStoreSnapshotContract.Schema,
                FieldStoreSnapshotContract.SchemaVersion,
                Array.AsReadOnly(fields),
                Array.AsReadOnly(chunkSnapshots),
                Array.AsReadOnly(dirty));
        }
    }

    /// <summary>
    /// Validates a snapshot and builds a new store in staging. Invalid, corrupt, duplicate, out-of-range or
    /// version-invalid snapshots fail with an explicit error code and never create a partially restored store.
    /// </summary>
    public static Result<FieldStore> Restore(FieldStoreSnapshot? snapshot)
    {
        Result<StoreState> state = BuildState(snapshot);
        if (!state.IsSuccess)
        {
            return Result<FieldStore>.Failure(state.Error);
        }

        return Result<FieldStore>.Success(new FieldStore(state.Value));
    }

    /// <summary>
    /// Replaces this store's definitions, chunks, versions and dirty tracking from a fully validated snapshot.
    /// Staging happens before the swap; any failure leaves the existing store untouched.
    /// </summary>
    public Result<Unit> Rebuild(FieldStoreSnapshot? snapshot)
    {
        Result<StoreState> state = BuildState(snapshot);
        if (!state.IsSuccess)
        {
            return Result<Unit>.Failure(state.Error);
        }

        lock (_sync)
        {
            _fields = state.Value.Fields;
            _chunks = state.Value.Chunks;
            _dirtyChunks = state.Value.DirtyChunks;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Verifies that registered definitions, chunk storage invariants, sparse zero-cell rules, versions and dirty
    /// keys agree. Inconsistency is reported as <see cref="ErrorCode.CoreInvariantViolation"/> and never repaired
    /// silently.
    /// </summary>
    public Result<Unit> ValidateConsistency()
    {
        lock (_sync)
        {
            return ValidateState(_fields, _chunks, _dirtyChunks);
        }
    }

    private Result<Unit> CommitAtomicallyLocked(FieldWriteBatch[] batches)
    {
        foreach (FieldWriteBatch batch in batches)
        {
            if (batch.State != FieldWriteBatchState.Active)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    FieldErrorReasons.BatchAlreadyClosed,
                    $"Write batch for chunk '{batch.Chunk}' is {batch.State}."));
            }
        }

        string writerId = batches[0].WriterId;
        for (int index = 1; index < batches.Length; index++)
        {
            if (!string.Equals(batches[index].WriterId, writerId, StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.WriterMismatch,
                    $"Batch for chunk '{batches[index].Chunk}' has writer '{batches[index].WriterId}' but the " +
                    $"transaction writer is '{writerId}'."));
            }
        }

        HashSet<FieldChunkKey> seenChunks = new();
        foreach (FieldWriteBatch batch in batches)
        {
            FieldChunkKey key = batch.Chunk;
            if (!seenChunks.Add(key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.DuplicateChunk,
                    $"Commit contains duplicate chunk '{key}'."));
            }

            if (!_fields.TryGetValue(key.Field, out FieldDefinition? definition))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.FieldNotRegistered,
                    $"Chunk references unregistered field '{key.Field.Value}'."));
            }

            if (!FieldContractValidation.TryValidateChunkKey(definition, key, out GsrError keyError))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    keyError.Message,
                    keyError.Detail));
            }

            long currentVersion = _chunks.TryGetValue(key, out FieldChunk? currentChunk) ? currentChunk.Version : 0;
            if (currentVersion != batch.ExpectedVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    FieldErrorReasons.ExpectedVersionMismatch,
                    $"Chunk '{key}' expected version {batch.ExpectedVersion} but current version is {currentVersion}."));
            }

            if (currentVersion == long.MaxValue)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.VersionOverflow,
                    $"Chunk '{key}' version cannot be incremented beyond {long.MaxValue}."));
            }
        }

        FieldWriteBatch[] ordered = (FieldWriteBatch[])batches.Clone();
        Array.Sort(ordered, static (left, right) => left.Chunk.CompareTo(right.Chunk));
        List<BatchCommitPlan> plans = new(ordered.Length);
        foreach (FieldWriteBatch batch in ordered)
        {
            FieldChunkKey key = batch.Chunk;
            FieldDefinition definition = _fields[key.Field];
            _chunks.TryGetValue(key, out FieldChunk? currentChunk);
            Result<List<CellWrite>> planResult = PlanBatchWrites(batch, definition, currentChunk);
            if (!planResult.IsSuccess)
            {
                return Result<Unit>.Failure(planResult.Error);
            }

            plans.Add(new BatchCommitPlan(batch, definition, planResult.Value));
        }

        foreach (BatchCommitPlan plan in plans)
        {
            FieldChunkKey key = plan.Batch.Chunk;
            if (!_chunks.TryGetValue(key, out FieldChunk? chunk))
            {
                if (plan.Batch.ExpectedVersion != 0)
                {
                    throw new InvalidOperationException(
                        "CoreInvariantViolation: prechecked absent chunk requires expected version 0.");
                }

                chunk = new FieldChunk(key, plan.Definition.IsSparse, plan.Definition.ChunkEdgeLength, 0);
                _chunks.Add(key, chunk);
            }

            if (chunk.Version != plan.Batch.ExpectedVersion)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: prechecked chunk version changed before commit apply.");
            }

            foreach (CellWrite write in plan.Writes)
            {
                chunk.ApplyFinalValue(write.CellIndex, write.Value);
            }

            chunk.Version = chunk.Version + 1;
            _dirtyChunks.Add(key);
            plan.Batch.MarkCommitted();
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<List<CellWrite>> PlanBatchWrites(
        FieldWriteBatch batch,
        FieldDefinition definition,
        FieldChunk? currentChunk)
    {
        int edgeLength = definition.ChunkEdgeLength;
        Dictionary<int, Fixed64> working = new();
        foreach (FieldWriteOperation operation in batch.Operations)
        {
            if (operation.LocalX < 0 || operation.LocalX >= edgeLength ||
                operation.LocalY < 0 || operation.LocalY >= edgeLength ||
                operation.LocalZ < 0 || operation.LocalZ >= edgeLength)
            {
                return Failure<List<CellWrite>>(new GsrError(
                    ErrorCode.InvalidArgument,
                    FieldErrorReasons.InvalidLocalCoordinate,
                    $"Buffered local cell ({operation.LocalX}, {operation.LocalY}, {operation.LocalZ}) is outside " +
                    $"[0, {edgeLength - 1}]."));
            }

            int cellIndex = FieldChunk.ComputeCellIndex(
                operation.LocalX,
                operation.LocalY,
                operation.LocalZ,
                edgeLength);
            if (!working.TryGetValue(cellIndex, out Fixed64 current))
            {
                current = currentChunk is not null ? currentChunk.GetValue(cellIndex) : Fixed64.Zero;
            }

            Result<Fixed64> next;
            switch (operation.Kind)
            {
                case FieldWriteOperationKind.Set:
                    next = FieldNumericPolicy.ValidateSet(definition, operation.Value);
                    break;
                case FieldWriteOperationKind.AddDelta:
                    next = FieldNumericPolicy.AddChecked(definition, current, operation.Value);
                    break;
                default:
                    next = Result<Fixed64>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        FieldErrorReasons.IndexInconsistency,
                        $"Write batch contains undefined operation kind {(byte)operation.Kind}."));
                    break;
            }

            if (!next.IsSuccess)
            {
                return Result<List<CellWrite>>.Failure(next.Error);
            }

            working[cellIndex] = next.Value;
        }

        if (working.Count == 0)
        {
            return Result<List<CellWrite>>.Success([]);
        }

        int[] indices = new int[working.Count];
        working.Keys.CopyTo(indices, 0);
        Array.Sort(indices);
        List<CellWrite> writes = new List<CellWrite>(indices.Length);
        foreach (int index in indices)
        {
            writes.Add(new CellWrite(index, working[index]));
        }

        return Result<List<CellWrite>>.Success(writes);
    }

    private static Result<StoreState> BuildState(FieldStoreSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return Failure<StoreState>(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.SnapshotInvalid,
                "Field store snapshot is null."));
        }

        if (!string.Equals(
                snapshot.Schema.Value,
                FieldStoreSnapshotContract.SchemaIdValue,
                StringComparison.Ordinal) ||
            snapshot.SchemaVersion != FieldStoreSnapshotContract.SchemaVersion)
        {
            return Failure<StoreState>(new GsrError(
                ErrorCode.SchemaMismatch,
                FieldErrorReasons.SnapshotSchemaMismatch,
                $"Snapshot schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is not supported."));
        }

        if (snapshot.Fields is null || snapshot.Chunks is null || snapshot.DirtyChunks is null)
        {
            return Failure<StoreState>(new GsrError(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.SnapshotInvalid,
                "Snapshot contains a null collection."));
        }

        Dictionary<FieldId, FieldDefinition> fields = new();
        foreach (FieldDefinition? field in snapshot.Fields)
        {
            if (field is null)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null field definition."));
            }

            Result<FieldDefinition> validated = FieldContractValidation.ValidateDefinition(field);
            if (!validated.IsSuccess)
            {
                return Failure<StoreState>(validated.Error);
            }

            if (!fields.TryAdd(validated.Value.Id, validated.Value))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate field '{field.Id.Value}'."));
            }
        }

        Dictionary<FieldChunkKey, FieldChunk> chunks = new();
        foreach (FieldChunkSnapshot? chunkSnapshot in snapshot.Chunks)
        {
            if (chunkSnapshot is null)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null chunk entry."));
            }

            FieldChunkKey key = chunkSnapshot.Chunk;
            if (!key.Field.IsValid)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.InvalidFieldId,
                    $"Snapshot chunk has invalid field identifier '{key.Field.Value}'."));
            }

            if (!fields.TryGetValue(key.Field, out FieldDefinition? definition))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.FieldNotRegistered,
                    $"Snapshot chunk references unregistered field '{key.Field.Value}'."));
            }

            if (!FieldContractValidation.TryValidateChunkKey(definition, key, out GsrError keyError))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.InvalidChunkCoordinate,
                    $"{keyError.Message} {keyError.Detail}"));
            }

            if (chunkSnapshot.Version < 1)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.InvalidVersion,
                    $"Snapshot chunk '{key}' has invalid version {chunkSnapshot.Version}."));
            }

            if (chunkSnapshot.IsSparse != definition.IsSparse)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot chunk '{key}' sparse flag does not match field definition."));
            }

            if (chunkSnapshot.Cells is null)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot chunk '{key}' has a null cell collection."));
            }

            if (chunks.ContainsKey(key))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate chunk '{key}'."));
            }

            FieldChunk chunk = new(key, definition.IsSparse, definition.ChunkEdgeLength, chunkSnapshot.Version);
            HashSet<int> seenCells = new();
            int edgeLength = definition.ChunkEdgeLength;
            foreach (FieldCellSnapshot cell in chunkSnapshot.Cells)
            {
                if (cell.LocalX < 0 || cell.LocalX >= edgeLength ||
                    cell.LocalY < 0 || cell.LocalY >= edgeLength ||
                    cell.LocalZ < 0 || cell.LocalZ >= edgeLength)
                {
                    return Failure<StoreState>(new GsrError(
                        ErrorCode.ValidationFailed,
                        FieldErrorReasons.InvalidLocalCoordinate,
                        $"Snapshot chunk '{key}' cell ({cell.LocalX}, {cell.LocalY}, {cell.LocalZ}) is outside " +
                        $"[0, {edgeLength - 1}]."));
                }

                int cellIndex = FieldChunk.ComputeCellIndex(cell.LocalX, cell.LocalY, cell.LocalZ, edgeLength);
                if (!seenCells.Add(cellIndex))
                {
                    return Failure<StoreState>(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        FieldErrorReasons.SnapshotInvalid,
                        $"Snapshot chunk '{key}' contains duplicate cell ({cell.LocalX}, {cell.LocalY}, {cell.LocalZ})."));
                }

                Result<Fixed64> cellValue = ValidateSnapshotCellValue(definition, cell);
                if (!cellValue.IsSuccess)
                {
                    return Failure<StoreState>(cellValue.Error);
                }

                chunk.ApplyFinalValue(cellIndex, cellValue.Value);
            }

            chunks.Add(key, chunk);
        }

        HashSet<FieldChunkKey> dirtyChunks = new();
        foreach (FieldChunkKey dirtyKey in snapshot.DirtyChunks)
        {
            if (!dirtyKey.Field.IsValid)
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    "Snapshot dirty chunk has an invalid field identifier."));
            }

            if (!fields.TryGetValue(dirtyKey.Field, out FieldDefinition? definition))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot dirty chunk references unregistered field '{dirtyKey.Field.Value}'."));
            }

            if (!FieldContractValidation.TryValidateChunkKey(definition, dirtyKey, out _))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot dirty chunk '{dirtyKey}' has invalid coordinates."));
            }

            if (!chunks.ContainsKey(dirtyKey))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot dirty chunk '{dirtyKey}' does not exist."));
            }

            if (!dirtyChunks.Add(dirtyKey))
            {
                return Failure<StoreState>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate dirty chunk '{dirtyKey}'."));
            }
        }

        Result<Unit> consistency = ValidateState(fields, chunks, dirtyChunks);
        if (!consistency.IsSuccess)
        {
            return Failure<StoreState>(consistency.Error);
        }

        return Result<StoreState>.Success(new StoreState(fields, chunks, dirtyChunks));
    }

    private static Result<Fixed64> ValidateSnapshotCellValue(FieldDefinition definition, FieldCellSnapshot cell)
    {
        if (definition.IsSparse && cell.Value.Raw == 0)
        {
            return Failure<Fixed64>(new GsrError(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.SnapshotInvalid,
                $"Sparse field '{definition.Id.Value}' snapshot must not store a zero cell at " +
                $"({cell.LocalX}, {cell.LocalY}, {cell.LocalZ})."));
        }

        if (definition.NumericKind == FieldNumericKind.Int32)
        {
            if (!FieldNumericPolicy.IsIntegral(cell.Value))
            {
                return Failure<Fixed64>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.NonIntegerValue,
                    $"Int32 field '{definition.Id.Value}' snapshot cell has non-integer raw {cell.Value.Raw}."));
            }

            if (!FieldNumericPolicy.IsInt32Representable(cell.Value))
            {
                return Failure<Fixed64>(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.SnapshotInvalid,
                    $"Int32 field '{definition.Id.Value}' snapshot cell overflows Int32."));
            }
        }

        if (cell.Value.Raw < definition.Minimum.Raw || cell.Value.Raw > definition.Maximum.Raw)
        {
            return Failure<Fixed64>(new GsrError(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.SnapshotInvalid,
                $"Field '{definition.Id.Value}' snapshot cell raw {cell.Value.Raw} is outside " +
                $"[{definition.Minimum.Raw}, {definition.Maximum.Raw}]."));
        }

        return Result<Fixed64>.Success(cell.Value);
    }

    private static Result<Unit> ValidateState(
        Dictionary<FieldId, FieldDefinition> fields,
        Dictionary<FieldChunkKey, FieldChunk> chunks,
        HashSet<FieldChunkKey> dirtyChunks)
    {
        foreach (KeyValuePair<FieldId, FieldDefinition> entry in fields)
        {
            if (entry.Key != entry.Value.Id ||
                !FieldContractValidation.ValidateDefinition(entry.Value).IsSuccess)
            {
                return Failure<Unit>(Inconsistent("Field registry key does not match a valid field definition."));
            }
        }

        foreach (KeyValuePair<FieldChunkKey, FieldChunk> entry in chunks)
        {
            FieldChunkKey key = entry.Key;
            FieldChunk chunk = entry.Value;
            if (!fields.TryGetValue(key.Field, out FieldDefinition? definition))
            {
                return Failure<Unit>(Inconsistent($"Chunk '{key}' references an unregistered field."));
            }

            if (!FieldContractValidation.TryValidateChunkKey(definition, key, out _))
            {
                return Failure<Unit>(Inconsistent($"Chunk '{key}' has invalid coordinates."));
            }

            if (chunk.Key != key)
            {
                return Failure<Unit>(Inconsistent($"Chunk '{key}' storage key does not match its dictionary key."));
            }

            if (!chunk.ValidateStorage(definition, out string? detail))
            {
                return Failure<Unit>(Inconsistent(detail ?? $"Chunk '{key}' storage is inconsistent."));
            }
        }

        foreach (FieldChunkKey dirtyKey in dirtyChunks)
        {
            if (!chunks.ContainsKey(dirtyKey))
            {
                return Failure<Unit>(Inconsistent($"Dirty chunk '{dirtyKey}' does not exist in chunk storage."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private FieldDefinition[] SnapshotFieldsLocked()
    {
        FieldDefinition[] fields = new FieldDefinition[_fields.Count];
        _fields.Values.CopyTo(fields, 0);
        Array.Sort(fields, static (left, right) => left.Id.CompareTo(right.Id));
        return fields;
    }

    private FieldChunkKey[] SnapshotDirtyLocked()
    {
        FieldChunkKey[] dirty = new FieldChunkKey[_dirtyChunks.Count];
        _dirtyChunks.CopyTo(dirty, 0);
        Array.Sort(dirty, static (left, right) => left.CompareTo(right));
        return dirty;
    }

    private static GsrError Inconsistent(string detail)
    {
        return new GsrError(ErrorCode.CoreInvariantViolation, FieldErrorReasons.IndexInconsistency, detail);
    }

    private static Result<T> Failure<T>(GsrError error) => Result<T>.Failure(error);

    private readonly record struct CellWrite(int CellIndex, Fixed64 Value);

    private sealed class BatchCommitPlan
    {
        internal BatchCommitPlan(FieldWriteBatch batch, FieldDefinition definition, List<CellWrite> writes)
        {
            Batch = batch;
            Definition = definition;
            Writes = writes;
        }

        internal FieldWriteBatch Batch { get; }

        internal FieldDefinition Definition { get; }

        internal List<CellWrite> Writes { get; }
    }

    private sealed class StoreState
    {
        internal StoreState(
            Dictionary<FieldId, FieldDefinition> fields,
            Dictionary<FieldChunkKey, FieldChunk> chunks,
            HashSet<FieldChunkKey> dirtyChunks)
        {
            Fields = fields;
            Chunks = chunks;
            DirtyChunks = dirtyChunks;
        }

        internal Dictionary<FieldId, FieldDefinition> Fields { get; }

        internal Dictionary<FieldChunkKey, FieldChunk> Chunks { get; }

        internal HashSet<FieldChunkKey> DirtyChunks { get; }
    }
}
