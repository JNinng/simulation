using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Fields.Contracts;

/// <summary>
/// Stable identifier of a numeric field data set. Values are trimmed canonical identifiers made of ASCII letters,
/// digits, '.', '_' or '-' with length 1 to 128. All ordering uses ordinal string comparison.
/// </summary>
public readonly record struct FieldId(string Value) : IComparable<FieldId>
{
    /// <summary>True when <see cref="Value"/> satisfies the canonical field identifier contract.</summary>
    public bool IsValid => FieldContractValidation.IsValidFieldId(Value);

    public int CompareTo(FieldId other) => string.CompareOrdinal(Value, other.Value);

    /// <summary>Validates and creates a <see cref="FieldId"/>.</summary>
    public static Result<FieldId> Create(string? value)
    {
        if (!FieldContractValidation.IsValidFieldId(value))
        {
            return Result<FieldId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidFieldId,
                $"FieldId: '{value}'."));
        }

        return Result<FieldId>.Success(new FieldId(value!));
    }
}

/// <summary>
/// Stable address of one cubic field chunk. Ordering is fixed to
/// <c>(FieldId ordinal, ChunkX, ChunkY, ChunkZ)</c> and is independent of input or dictionary order.
/// </summary>
public readonly record struct FieldChunkKey(FieldId Field, int ChunkX, int ChunkY, int ChunkZ)
    : IComparable<FieldChunkKey>
{
    public int CompareTo(FieldChunkKey other)
    {
        int comparison = Field.CompareTo(other.Field);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = ChunkX.CompareTo(other.ChunkX);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = ChunkY.CompareTo(other.ChunkY);
        return comparison != 0 ? comparison : ChunkZ.CompareTo(other.ChunkZ);
    }
}

/// <summary>Numeric semantics of a field. Values are stable and must not be renumbered.</summary>
public enum FieldNumericKind : byte
{
    /// <summary>
    /// Integral 32-bit values. Values are stored in <see cref="Fixed64"/> form with zero fractional bits; every
    /// input and intermediate result must be an exact integer in the signed 32-bit range.
    /// </summary>
    Int32 = 1,

    /// <summary>Signed Q32.32 <see cref="Fixed64"/> values with checked arithmetic.</summary>
    Fixed64 = 2,
}

/// <summary>
/// Immutable declaration of one numeric field: identity, unit, numeric kind, quantized cell size, chunk edge length,
/// storage layout and inclusive [<see cref="Minimum"/>, <see cref="Maximum"/>] value range. Definitions are
/// registered once in a <see cref="FieldStore"/>; duplicate identities are rejected and definitions are never
/// mutated after registration.
/// </summary>
public sealed record FieldDefinition(
    FieldId Id,
    string UnitId,
    FieldNumericKind NumericKind,
    int CellSizeQuantized,
    int ChunkEdgeLength,
    bool IsSparse,
    Fixed64 Minimum,
    Fixed64 Maximum);

/// <summary>
/// Field store contract (API-FIELD-001). A single logical committer serializes chunk writes. Reads return value
/// copies; write batches only hold a bounded local buffer and never expose storage arrays or spans.
/// </summary>
public interface IFieldStore
{
    /// <summary>
    /// Reads the cell at global coordinates <c>(x, y, z)</c>. Negative coordinates are mapped with mathematical floor
    /// division. Unwritten cells return <see cref="Fixed64.Zero"/>.
    /// </summary>
    Result<Fixed64> Read(FieldId field, int x, int y, int z);

    /// <summary>
    /// Creates a write buffer bound to one existing chunk and expected chunk version without modifying storage.
    /// <paramref name="expectedVersion"/> must be non-negative and <paramref name="writerId"/> non-empty.
    /// </summary>
    Result<FieldWriteBatch> BeginWrite(FieldChunkKey chunk, long expectedVersion, string writerId);

    /// <summary>Commits one batch; equivalent to a single-element <see cref="CommitAtomically"/>.</summary>
    Result<Unit> Commit(FieldWriteBatch batch);

    /// <summary>
    /// Validates every batch in full, then applies all of them in one atomic field commit barrier ordered by
    /// <see cref="FieldChunkKey"/>. Any validation or version failure leaves every chunk unchanged.
    /// </summary>
    Result<Unit> CommitAtomically(IReadOnlyList<FieldWriteBatch> batches);

    /// <summary>
    /// Returns the committed version of <paramref name="chunk"/>, or 0 when the chunk has never been committed or
    /// the key is invalid/unregistered.
    /// </summary>
    long GetChunkVersion(FieldChunkKey chunk);
}

/// <summary>Explicit persisted snapshot of one nonzero field cell.</summary>
public readonly record struct FieldCellSnapshot(int LocalX, int LocalY, int LocalZ, Fixed64 Value);

/// <summary>
/// Explicit persisted snapshot of one chunk. <see cref="Cells"/> contains only nonzero cells sorted by local linear
/// index; absent cells read as zero. Sparse chunks must not contain zero cells.
/// </summary>
public sealed record FieldChunkSnapshot(
    FieldChunkKey Chunk,
    long Version,
    bool IsSparse,
    IReadOnlyList<FieldCellSnapshot> Cells);

/// <summary>
/// Explicit persisted snapshot of the complete field store: registered definitions, chunks with versions and
/// nonzero cell values, and the sorted dirty chunk keys. Indexes and runtime state are not persisted; restore
/// validates the snapshot in staging and rebuilds authoritative state atomically.
/// </summary>
public sealed record FieldStoreSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    IReadOnlyList<FieldDefinition> Fields,
    IReadOnlyList<FieldChunkSnapshot> Chunks,
    IReadOnlyList<FieldChunkKey> DirtyChunks);

/// <summary>Schema identity and version for <see cref="FieldStoreSnapshot"/>.</summary>
public static class FieldStoreSnapshotContract
{
    public const string SchemaIdValue = "gsr.fields.store.snapshot";
    public const int SchemaVersion = 1;

    public static SchemaId Schema => new(SchemaIdValue);
}

/// <summary>Stable diagnostic reason identifiers used in <see cref="GsrError.Message"/>.</summary>
public static class FieldErrorReasons
{
    public const string InvalidFieldId = "InvalidFieldId";
    public const string InvalidFieldDefinition = "InvalidFieldDefinition";
    public const string FieldAlreadyRegistered = "FieldAlreadyRegistered";
    public const string FieldNotRegistered = "FieldNotRegistered";
    public const string UndefinedNumericKind = "UndefinedNumericKind";
    public const string InvalidCellSize = "InvalidCellSize";
    public const string InvalidChunkEdgeLength = "InvalidChunkEdgeLength";
    public const string InvalidRange = "InvalidRange";
    public const string InvalidChunkCoordinate = "InvalidChunkCoordinate";
    public const string InvalidLocalCoordinate = "InvalidLocalCoordinate";
    public const string InvalidVersion = "InvalidVersion";
    public const string VersionOverflow = "VersionOverflow";
    public const string ExpectedVersionMismatch = "ExpectedVersionMismatch";
    public const string InvalidWriterId = "InvalidWriterId";
    public const string InvalidBatch = "InvalidBatch";
    public const string BatchAlreadyClosed = "BatchAlreadyClosed";
    public const string BatchForeign = "BatchForeign";
    public const string WriterMismatch = "WriterMismatch";
    public const string DuplicateChunk = "DuplicateChunk";
    public const string NonIntegerValue = "NonIntegerValue";
    public const string ValueOutOfRange = "ValueOutOfRange";
    public const string ValueOverflow = "ValueOverflow";
    public const string SnapshotInvalid = "SnapshotInvalid";
    public const string SnapshotSchemaMismatch = "SnapshotSchemaMismatch";
    public const string IndexInconsistency = "IndexInconsistency";
}

internal static class FieldContractValidation
{
    internal const int MaxIdentifierLength = 128;
    internal const int MaxMetadataLength = 128;
    internal const int MaxChunkEdgeLength = 128;

    internal static bool IsValidFieldId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidMetadataText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxMetadataLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsDefinedNumericKind(FieldNumericKind kind)
        => kind is FieldNumericKind.Int32 or FieldNumericKind.Fixed64;

    internal static Result<FieldDefinition> ValidateDefinition(FieldDefinition? definition)
    {
        if (definition is null)
        {
            return Failure(ErrorCode.InvalidArgument, FieldErrorReasons.InvalidFieldDefinition, "Field definition is null.");
        }

        if (!IsValidFieldId(definition.Id.Value))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidFieldId,
                $"FieldId: '{definition.Id.Value}'.");
        }

        if (!IsValidMetadataText(definition.UnitId))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidFieldDefinition,
                $"Field '{definition.Id.Value}' has an empty or invalid UnitId.");
        }

        if (!IsDefinedNumericKind(definition.NumericKind))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.UndefinedNumericKind,
                $"Field '{definition.Id.Value}' has undefined NumericKind value {(byte)definition.NumericKind}.");
        }

        if (definition.CellSizeQuantized <= 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidCellSize,
                $"Field '{definition.Id.Value}' CellSizeQuantized must be positive, got {definition.CellSizeQuantized}.");
        }

        if (definition.ChunkEdgeLength <= 0 || definition.ChunkEdgeLength > MaxChunkEdgeLength)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidChunkEdgeLength,
                $"Field '{definition.Id.Value}' ChunkEdgeLength must be between 1 and {MaxChunkEdgeLength}, " +
                $"got {definition.ChunkEdgeLength}.");
        }

        if (definition.Minimum.Raw > definition.Maximum.Raw)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidRange,
                $"Field '{definition.Id.Value}' Minimum exceeds Maximum.");
        }

        if (definition.NumericKind == FieldNumericKind.Int32 &&
            (!FieldNumericPolicy.IsInt32Representable(definition.Minimum) ||
             !FieldNumericPolicy.IsInt32Representable(definition.Maximum)))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidRange,
                $"Field '{definition.Id.Value}' Int32 bounds must be exact signed 32-bit integers.");
        }

        return Result<FieldDefinition>.Success(definition);
    }

    internal static bool TryValidateChunkKey(FieldDefinition definition, FieldChunkKey key, out GsrError error)
    {
        if (!string.Equals(key.Field.Value, definition.Id.Value, StringComparison.Ordinal))
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                FieldErrorReasons.InvalidFieldDefinition,
                $"Chunk field '{key.Field.Value}' does not match definition '{definition.Id.Value}'.");
            return false;
        }

        int minChunk = FloorDiv(int.MinValue, definition.ChunkEdgeLength);
        int maxChunk = FloorDiv(int.MaxValue, definition.ChunkEdgeLength);
        if (key.ChunkX < minChunk || key.ChunkX > maxChunk ||
            key.ChunkY < minChunk || key.ChunkY > maxChunk ||
            key.ChunkZ < minChunk || key.ChunkZ > maxChunk)
        {
            error = new GsrError(
                ErrorCode.InvalidArgument,
                FieldErrorReasons.InvalidChunkCoordinate,
                $"Chunk ({key.ChunkX}, {key.ChunkY}, {key.ChunkZ}) is outside the representable int32 coordinate " +
                $"range [{minChunk}, {maxChunk}] for edge length {definition.ChunkEdgeLength}.");
            return false;
        }

        error = default;
        return true;
    }

    internal static void ComputeChunkAndLocal(int coordinate, int edgeLength, out int chunk, out int local)
    {
        int quotient = coordinate / edgeLength;
        int remainder = coordinate % edgeLength;
        if (remainder < 0)
        {
            quotient--;
            remainder += edgeLength;
        }

        chunk = quotient;
        local = remainder;
    }

    internal static int FloorDiv(int coordinate, int edgeLength)
    {
        int quotient = coordinate / edgeLength;
        if (coordinate % edgeLength < 0)
        {
            quotient--;
        }

        return quotient;
    }

    private static Result<FieldDefinition> Failure(ErrorCode code, string message, string detail)
        => Result<FieldDefinition>.Failure(new GsrError(code, message, detail));
}

internal static class FieldNumericPolicy
{
    internal const long Int32MinRaw = (long)int.MinValue << Fixed64.FractionalBits;
    internal const long Int32MaxRaw = (long)int.MaxValue << Fixed64.FractionalBits;

    private const long FractionMask = (1L << Fixed64.FractionalBits) - 1;

    internal static bool IsIntegral(Fixed64 value) => (value.Raw & FractionMask) == 0;

    internal static bool IsInt32Representable(Fixed64 value)
        => IsIntegral(value) && value.Raw >= Int32MinRaw && value.Raw <= Int32MaxRaw;

    internal static Result<Fixed64> ValidateSet(FieldDefinition definition, Fixed64 value)
    {
        if (definition.NumericKind == FieldNumericKind.Int32)
        {
            if (!IsIntegral(value))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.NonIntegerValue,
                    $"Field '{definition.Id.Value}' requires an exact integer, got raw {value.Raw}.");
            }

            if (!IsInt32Representable(value))
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    FieldErrorReasons.ValueOverflow,
                    $"Field '{definition.Id.Value}' value raw {value.Raw} overflows Int32.");
            }
        }

        if (value.Raw < definition.Minimum.Raw || value.Raw > definition.Maximum.Raw)
        {
            return Failure(
                ErrorCode.DomainRejected,
                FieldErrorReasons.ValueOutOfRange,
                $"Field '{definition.Id.Value}' value raw {value.Raw} is outside " +
                $"[{definition.Minimum.Raw}, {definition.Maximum.Raw}].");
        }

        return Result<Fixed64>.Success(value);
    }

    internal static Result<Fixed64> AddChecked(FieldDefinition definition, Fixed64 current, Fixed64 delta)
    {
        if (definition.NumericKind == FieldNumericKind.Int32)
        {
            if (!IsIntegral(delta))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FieldErrorReasons.NonIntegerValue,
                    $"Field '{definition.Id.Value}' requires an exact integer delta, got raw {delta.Raw}.");
            }

            if (!IsInt32Representable(current))
            {
                return Failure(
                    ErrorCode.CoreInvariantViolation,
                    FieldErrorReasons.IndexInconsistency,
                    $"Field '{definition.Id.Value}' stored Int32 cell value raw {current.Raw} is not representable.");
            }
        }

        Int128 sum = (Int128)current.Raw + (Int128)delta.Raw;
        if (definition.NumericKind == FieldNumericKind.Int32)
        {
            if (sum < Int32MinRaw || sum > Int32MaxRaw)
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    FieldErrorReasons.ValueOverflow,
                    $"Field '{definition.Id.Value}' Int32 addition overflows.");
            }

            return ValidateSet(definition, new Fixed64((long)sum));
        }

        if (sum < long.MinValue || sum > long.MaxValue)
        {
            return Failure(
                ErrorCode.DomainRejected,
                FieldErrorReasons.ValueOverflow,
                $"Field '{definition.Id.Value}' Fixed64 addition overflows.");
        }

        return ValidateSet(definition, new Fixed64((long)sum));
    }

    internal static bool IsStorageValueValid(FieldDefinition definition, Fixed64 value)
    {
        if (value.Raw == 0)
        {
            return true;
        }

        if (definition.NumericKind == FieldNumericKind.Int32 && !IsInt32Representable(value))
        {
            return false;
        }

        return value.Raw >= definition.Minimum.Raw && value.Raw <= definition.Maximum.Raw;
    }

    private static Result<Fixed64> Failure(ErrorCode code, string message, string detail)
        => Result<Fixed64>.Failure(new GsrError(code, message, detail));
}
