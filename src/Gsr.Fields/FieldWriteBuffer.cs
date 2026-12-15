using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Fields.Contracts;

internal enum FieldWriteOperationKind : byte
{
    Set = 1,
    AddDelta = 2,
}

internal readonly record struct FieldWriteOperation(
    FieldWriteOperationKind Kind,
    int LocalX,
    int LocalY,
    int LocalZ,
    Fixed64 Value);

internal enum FieldWriteBatchState : byte
{
    Active = 1,
    Committed = 2,
    Disposed = 3,
}

/// <summary>
/// Write buffer bound to one chunk and expected chunk version. Operations are recorded in call order and applied
/// in that order during commit precheck: a delta is added to the current working value and a set replaces it.
/// The buffer never exposes storage arrays or spans. A successful commit seals and clears the buffer; disposing an
/// uncommitted buffer aborts it, clears all operations and rejects further mutation or commit attempts.
/// </summary>
public sealed class FieldWriteBatch : IDisposable
{
    private readonly object _sync = new();
    private readonly FieldStore _owner;
    private readonly FieldDefinition _definition;
    private readonly List<FieldWriteOperation> _operations = [];
    private FieldWriteBatchState _state = FieldWriteBatchState.Active;

    internal FieldWriteBatch(
        FieldStore owner,
        FieldDefinition definition,
        FieldChunkKey chunk,
        long expectedVersion,
        string writerId)
    {
        _owner = owner;
        _definition = definition;
        Chunk = chunk;
        ExpectedVersion = expectedVersion;
        WriterId = writerId;
    }

    /// <summary>Chunk key targeted by this write batch.</summary>
    public FieldChunkKey Chunk { get; }

    /// <summary>Chunk version observed by the caller; commit requires an exact match with the current version.</summary>
    public long ExpectedVersion { get; }

    /// <summary>Writer identity recorded by <see cref="IFieldStore.BeginWrite"/>.</summary>
    public string WriterId { get; }

    internal object SyncRoot => _sync;

    internal FieldStore OwnerStore => _owner;

    internal FieldDefinition Definition => _definition;

    internal FieldWriteBatchState State => _state;

    internal IReadOnlyList<FieldWriteOperation> Operations => _operations;

    /// <summary>Appends a checked delta operation for one local cell.</summary>
    public Result<Unit> AddDelta(int localX, int localY, int localZ, Fixed64 delta)
        => Append(FieldWriteOperationKind.AddDelta, localX, localY, localZ, delta);

    /// <summary>Appends a set operation for one local cell.</summary>
    public Result<Unit> SetValue(int localX, int localY, int localZ, Fixed64 value)
        => Append(FieldWriteOperationKind.Set, localX, localY, localZ, value);

    /// <summary>
    /// Aborts an uncommitted batch by discarding buffered operations and sealing it. Repeated calls and calls after
    /// a successful commit are safe no-ops.
    /// </summary>
    public void Dispose()
    {
        lock (_sync)
        {
            if (_state == FieldWriteBatchState.Active)
            {
                _operations.Clear();
                _state = FieldWriteBatchState.Disposed;
            }
        }
    }

    internal void MarkCommitted()
    {
        if (_state != FieldWriteBatchState.Active)
        {
            throw new InvalidOperationException(
                $"CoreInvariantViolation: cannot commit batch in state {_state}.");
        }

        _state = FieldWriteBatchState.Committed;
        _operations.Clear();
    }

    private Result<Unit> Append(
        FieldWriteOperationKind kind,
        int localX,
        int localY,
        int localZ,
        Fixed64 value)
    {
        lock (_sync)
        {
            if (_state != FieldWriteBatchState.Active)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    FieldErrorReasons.BatchAlreadyClosed,
                    $"Write batch for chunk '{Chunk}' is {_state}."));
            }

            int edgeLength = _definition.ChunkEdgeLength;
            if (localX < 0 || localX >= edgeLength ||
                localY < 0 || localY >= edgeLength ||
                localZ < 0 || localZ >= edgeLength)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    FieldErrorReasons.InvalidLocalCoordinate,
                    $"Local cell ({localX}, {localY}, {localZ}) is outside [0, {edgeLength - 1}]."));
            }

            if (_definition.NumericKind == FieldNumericKind.Int32 && !FieldNumericPolicy.IsIntegral(value))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.NonIntegerValue,
                    $"Field '{_definition.Id.Value}' requires exact integer values, got raw {value.Raw}."));
            }

            _operations.Add(new FieldWriteOperation(kind, localX, localY, localZ, value));
            return Result<Unit>.Success(Unit.Value);
        }
    }
}
