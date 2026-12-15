using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;

namespace Gsr.Persistence.Json;

/// <summary>
/// Thread-safe, deterministic store for <see cref="OpaqueRecord"/> payloads that the current runtime does not
/// understand. Records are keyed by <c>(Schema, SchemaVersion, OwnerModuleId, Owner)</c>; adding the same key
/// with identical content is idempotent, while different content is an explicit conflict. Payload bytes, the
/// checksum representation, owner metadata, and the required flag are preserved byte-for-byte without
/// re-encoding or normalization, and every value entering or leaving the store is isolated by a defensive copy.
/// <para>
/// Unknown optional records are retained and can be converted back to snapshot chunks for re-saving. Required
/// records whose schema is not recognized by the active runtime are rejected by
/// <see cref="ValidateForActivation"/>, so they can never be silently ignored.
/// </para>
/// </summary>
public sealed class OpaqueRecordStore
{
    /// <summary>Deterministic chunk identifier prefix used when no explicit chunk identifier is supplied.</summary>
    public const string DerivedChunkIdPrefix = "gsr.opaque.";

    private readonly object _sync = new();
    private readonly Dictionary<OpaqueRecordKey, OpaqueRecord> _records = new();

    /// <summary>Number of distinct opaque records currently held by the store.</summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _records.Count;
            }
        }
    }

    /// <summary>
    /// Validates and stores one opaque record. Identical duplicates are idempotent successes; a duplicate key with
    /// different content returns <see cref="ErrorCode.DuplicateIdentity"/> and leaves the store unchanged.
    /// </summary>
    public Result<Unit> Add(OpaqueRecord record)
    {
        Result<Unit> validation = ValidateRecord(record);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        OpaqueRecordKey key = OpaqueRecordKey.Create(record);
        lock (_sync)
        {
            if (_records.TryGetValue(key, out OpaqueRecord? existing))
            {
                return MatchesContent(existing, record)
                    ? Result<Unit>.Success(Unit.Value)
                    : DuplicateFailure(existing, record);
            }

            _records.Add(key, CloneRecord(record));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Validates and stores a batch of opaque records atomically. If any record is invalid, conflicts with
    /// another record in the batch or existing store content, or repeats a key with different content, nothing
    /// from the batch is stored.
    /// </summary>
    public Result<Unit> AddRange(IEnumerable<OpaqueRecord> records)
    {
        if (records is null)
        {
            return Failure<Unit>(ErrorCode.InvalidArgument, "Opaque record sequence is null.");
        }

        List<OpaqueRecord> incoming = new();
        foreach (OpaqueRecord? record in records)
        {
            if (record is null)
            {
                return Failure<Unit>(ErrorCode.InvalidArgument, "Opaque record sequence contains a null record.");
            }

            Result<Unit> validation = ValidateRecord(record);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            incoming.Add(record);
        }

        Dictionary<OpaqueRecordKey, OpaqueRecord> pending = new();
        foreach (OpaqueRecord record in incoming)
        {
            OpaqueRecordKey key = OpaqueRecordKey.Create(record);
            if (pending.TryGetValue(key, out OpaqueRecord? existingInBatch))
            {
                if (!MatchesContent(existingInBatch, record))
                {
                    return Failure<Unit>(
                        ErrorCode.DuplicateIdentity,
                        "Opaque record key is duplicated within the batch with different content.",
                        FormatKey(record) + "; ExistingChecksum='" + existingInBatch.Checksum +
                        "'; IncomingChecksum='" + record.Checksum + "'.");
                }

                continue;
            }

            pending.Add(key, record);
        }

        lock (_sync)
        {
            OpaqueRecordKey[] pendingKeys = pending.Keys.ToArray();
            Array.Sort(pendingKeys, CompareKeys);
            List<KeyValuePair<OpaqueRecordKey, OpaqueRecord>> additions = new();
            foreach (OpaqueRecordKey key in pendingKeys)
            {
                OpaqueRecord record = pending[key];
                if (_records.TryGetValue(key, out OpaqueRecord? existingStored))
                {
                    if (!MatchesContent(existingStored, record))
                    {
                        return DuplicateFailure(existingStored, record);
                    }

                    continue;
                }

                additions.Add(new KeyValuePair<OpaqueRecordKey, OpaqueRecord>(key, CloneRecord(record)));
            }

            for (int index = 0; index < additions.Count; index++)
            {
                KeyValuePair<OpaqueRecordKey, OpaqueRecord> addition = additions[index];
                _records.Add(addition.Key, addition.Value);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Finds one stored record by its identity key and returns an isolated copy, or
    /// <see cref="ErrorCode.NotFound"/> when absent.
    /// </summary>
    public Result<OpaqueRecord> Find(
        SchemaId schema,
        int schemaVersion,
        string ownerModuleId,
        ObjectRef? owner)
    {
        Result<Unit> keyValidation = ValidateKey(schema, schemaVersion, ownerModuleId, owner);
        if (!keyValidation.IsSuccess)
        {
            return Result<OpaqueRecord>.Failure(keyValidation.Error);
        }

        OpaqueRecordKey key = new(schema, schemaVersion, ownerModuleId, owner);
        lock (_sync)
        {
            if (_records.TryGetValue(key, out OpaqueRecord? record))
            {
                return Result<OpaqueRecord>.Success(CloneRecord(record));
            }
        }

        return Failure<OpaqueRecord>(
            ErrorCode.NotFound,
            "Opaque record was not found.",
            FormatKey(schema, schemaVersion, ownerModuleId, owner));
    }

    /// <summary>Returns whether a record with the exact identity key is stored.</summary>
    public bool Contains(
        SchemaId schema,
        int schemaVersion,
        string ownerModuleId,
        ObjectRef? owner)
    {
        if (string.IsNullOrWhiteSpace(schema.Value) ||
            schemaVersion <= 0 ||
            string.IsNullOrWhiteSpace(ownerModuleId) ||
            owner is ObjectRef ownerReference && !IsValidOwner(ownerReference))
        {
            return false;
        }

        OpaqueRecordKey key = new(schema, schemaVersion, ownerModuleId, owner);
        lock (_sync)
        {
            return _records.ContainsKey(key);
        }
    }

    /// <summary>
    /// Returns isolated copies of all stored records ordered by
    /// <c>(Schema ordinal, OwnerModuleId ordinal, Owner, SchemaVersion)</c>. The order is deterministic and
    /// independent of insertion order or dictionary enumeration order.
    /// </summary>
    public IReadOnlyList<OpaqueRecord> GetAll()
    {
        OpaqueRecord[] snapshot;
        lock (_sync)
        {
            snapshot = _records.Values.ToArray();
        }

        Array.Sort(snapshot, CompareRecords);
        OpaqueRecord[] result = new OpaqueRecord[snapshot.Length];
        for (int index = 0; index < snapshot.Length; index++)
        {
            result[index] = CloneRecord(snapshot[index]);
        }

        return Array.AsReadOnly(result);
    }

    /// <summary>
    /// Filters stored records by optional exact schema, exact owner module identifier, and required flag
    /// constraints. Null arguments do not constrain the result; results preserve the deterministic
    /// <see cref="GetAll"/> order.
    /// </summary>
    public IReadOnlyList<OpaqueRecord> Query(
        SchemaId? schema = null,
        string? ownerModuleId = null,
        bool? required = null)
    {
        IReadOnlyList<OpaqueRecord> all = GetAll();
        List<OpaqueRecord> results = new();
        for (int index = 0; index < all.Count; index++)
        {
            OpaqueRecord record = all[index];
            if (schema is SchemaId schemaFilter && record.Schema != schemaFilter)
            {
                continue;
            }

            if (ownerModuleId is not null &&
                !string.Equals(record.OwnerModuleId, ownerModuleId, StringComparison.Ordinal))
            {
                continue;
            }

            if (required is bool requiredFilter && record.Required != requiredFilter)
            {
                continue;
            }

            results.Add(record);
        }

        return results.Count == 0 ? Array.Empty<OpaqueRecord>() : Array.AsReadOnly(results.ToArray());
    }

    /// <summary>Returns records with owner references matching <paramref name="owner"/> in deterministic order.</summary>
    public IReadOnlyList<OpaqueRecord> GetByOwner(ObjectRef owner)
    {
        if (!IsValidOwner(owner))
        {
            return Array.Empty<OpaqueRecord>();
        }

        IReadOnlyList<OpaqueRecord> all = GetAll();
        List<OpaqueRecord> results = new();
        for (int index = 0; index < all.Count; index++)
        {
            OpaqueRecord record = all[index];
            if (record.Owner.HasValue && record.Owner.Value == owner)
            {
                results.Add(record);
            }
        }

        return results.Count == 0 ? Array.Empty<OpaqueRecord>() : Array.AsReadOnly(results.ToArray());
    }

    /// <summary>Returns records with the exact schema identifier in deterministic order.</summary>
    public IReadOnlyList<OpaqueRecord> GetBySchema(SchemaId schema)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Array.Empty<OpaqueRecord>();
        }

        IReadOnlyList<OpaqueRecord> all = GetAll();
        List<OpaqueRecord> results = new();
        for (int index = 0; index < all.Count; index++)
        {
            OpaqueRecord record = all[index];
            if (record.Schema == schema)
            {
                results.Add(record);
            }
        }

        return results.Count == 0 ? Array.Empty<OpaqueRecord>() : Array.AsReadOnly(results.ToArray());
    }

    /// <summary>Returns records matching the required flag in deterministic order.</summary>
    public IReadOnlyList<OpaqueRecord> GetByRequired(bool required)
    {
        return Query(required: required);
    }

    /// <summary>Returns records with the exact owner module identifier in deterministic order.</summary>
    public IReadOnlyList<OpaqueRecord> GetByOwnerModule(string ownerModuleId)
    {
        if (string.IsNullOrWhiteSpace(ownerModuleId))
        {
            return Array.Empty<OpaqueRecord>();
        }

        return Query(ownerModuleId: ownerModuleId);
    }

    /// <summary>
    /// Validates that activation may proceed: every stored record with <c>Required == true</c> must have its
    /// schema present in <paramref name="knownSchemas"/>. Unknown optional records do not block activation and
    /// remain stored unchanged. This method never mutates the store.
    /// </summary>
    public Result<Unit> ValidateForActivation(IReadOnlyCollection<SchemaId> knownSchemas)
    {
        if (knownSchemas is null)
        {
            return Failure<Unit>(ErrorCode.InvalidArgument, "Known schema collection is null.");
        }

        HashSet<SchemaId> known = new();
        foreach (SchemaId schema in knownSchemas)
        {
            if (string.IsNullOrWhiteSpace(schema.Value))
            {
                return Failure<Unit>(
                    ErrorCode.ValidationFailed,
                    "Known schema collection contains an empty schema identifier.");
            }

            known.Add(schema);
        }

        OpaqueRecord[] snapshot;
        lock (_sync)
        {
            snapshot = _records.Values.ToArray();
        }

        Array.Sort(snapshot, CompareRecords);
        for (int index = 0; index < snapshot.Length; index++)
        {
            OpaqueRecord record = snapshot[index];
            if (!record.Required || known.Contains(record.Schema))
            {
                continue;
            }

            return Failure<Unit>(
                ErrorCode.SchemaMismatch,
                "Required opaque record schema is not recognized by the active runtime.",
                FormatKey(record) + "; Required=True.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Converts one validated snapshot chunk into an opaque record with <c>Owner == null</c>, cloning the
    /// payload and preserving schema, version, owner module, required flag, and checksum string exactly.
    /// </summary>
    public static Result<OpaqueRecord> FromChunk(SnapshotChunk chunk)
    {
        if (chunk is null)
        {
            return Failure<OpaqueRecord>(ErrorCode.InvalidArgument, "Snapshot chunk is null.");
        }

        Result<Unit> chunkValidation = SnapshotContractValidator.ValidateChunk(chunk);
        if (!chunkValidation.IsSuccess)
        {
            return Result<OpaqueRecord>.Failure(chunkValidation.Error);
        }

        OpaqueRecord record = new(
            chunk.Schema,
            chunk.SchemaVersion,
            chunk.OwnerModuleId,
            null,
            chunk.Required,
            new ReadOnlyMemory<byte>(chunk.Payload.ToArray()),
            chunk.Checksum);
        Result<Unit> recordValidation = ValidateRecord(record);
        if (!recordValidation.IsSuccess)
        {
            return Result<OpaqueRecord>.Failure(recordValidation.Error);
        }

        return Result<OpaqueRecord>.Success(record);
    }

    /// <summary>Converts a snapshot chunk and stores it as an opaque record; returns the stored copy.</summary>
    public Result<OpaqueRecord> AddFromChunk(SnapshotChunk chunk)
    {
        Result<OpaqueRecord> converted = FromChunk(chunk);
        if (!converted.IsSuccess)
        {
            return converted;
        }

        OpaqueRecord record = converted.Value;
        Result<Unit> addResult = Add(record);
        if (!addResult.IsSuccess)
        {
            return Result<OpaqueRecord>.Failure(addResult.Error);
        }

        OpaqueRecordKey key = OpaqueRecordKey.Create(record);
        lock (_sync)
        {
            if (_records.TryGetValue(key, out OpaqueRecord? stored))
            {
                return Result<OpaqueRecord>.Success(CloneRecord(stored));
            }
        }

        return Failure<OpaqueRecord>(
            ErrorCode.InternalError,
            "Opaque record disappeared after being added.",
            FormatKey(record) + ";");
    }

    /// <summary>
    /// Extracts chunks whose schema is not present in <paramref name="knownSchemas"/>, converts them to opaque
    /// records while preserving <c>Required</c> and checksum exactly, stores the batch atomically, and returns
    /// the extracted records in canonical <c>(Schema, OwnerModuleId, ChunkId)</c> chunk order. Known chunks are
    /// skipped; required unknown chunks are preserved here and rejected later by <see cref="ValidateForActivation"/>
    /// when no runtime schema claims them.
    /// </summary>
    public Result<IReadOnlyList<OpaqueRecord>> ImportUnknownChunks(
        IReadOnlyList<SnapshotChunk> chunks,
        IReadOnlyCollection<SchemaId> knownSchemas)
    {
        if (chunks is null)
        {
            return Failure<IReadOnlyList<OpaqueRecord>>(ErrorCode.InvalidArgument, "Snapshot chunk list is null.");
        }

        if (knownSchemas is null)
        {
            return Failure<IReadOnlyList<OpaqueRecord>>(ErrorCode.InvalidArgument, "Known schema collection is null.");
        }

        HashSet<SchemaId> known = new();
        foreach (SchemaId schema in knownSchemas)
        {
            if (string.IsNullOrWhiteSpace(schema.Value))
            {
                return Failure<IReadOnlyList<OpaqueRecord>>(
                    ErrorCode.ValidationFailed,
                    "Known schema collection contains an empty schema identifier.");
            }

            known.Add(schema);
        }

        Result<Unit> chunksValidation = SnapshotContractValidator.ValidateChunks(chunks);
        if (!chunksValidation.IsSuccess)
        {
            return Result<IReadOnlyList<OpaqueRecord>>.Failure(chunksValidation.Error);
        }

        SnapshotChunk[] ordered = new SnapshotChunk[chunks.Count];
        for (int index = 0; index < chunks.Count; index++)
        {
            ordered[index] = chunks[index];
        }

        Array.Sort(ordered, CompareChunks);
        List<OpaqueRecord> extracted = new();
        for (int index = 0; index < ordered.Length; index++)
        {
            SnapshotChunk chunk = ordered[index];
            if (known.Contains(chunk.Schema))
            {
                continue;
            }

            Result<OpaqueRecord> converted = FromChunk(chunk);
            if (!converted.IsSuccess)
            {
                return Result<IReadOnlyList<OpaqueRecord>>.Failure(converted.Error);
            }

            extracted.Add(converted.Value);
        }

        OpaqueRecord[] records = extracted.ToArray();
        Result<Unit> addResult = AddRange(records);
        if (!addResult.IsSuccess)
        {
            return Result<IReadOnlyList<OpaqueRecord>>.Failure(addResult.Error);
        }

        return Result<IReadOnlyList<OpaqueRecord>>.Success(Array.AsReadOnly(records));
    }

    /// <summary>
    /// Converts one opaque record back to a snapshot chunk using the supplied chunk identifier. Schema, version,
    /// owner module, required flag, payload bytes, and checksum string are preserved exactly. Records carrying an
    /// <see cref="OpaqueRecord.Owner"/> reference are rejected because a snapshot chunk cannot represent an owner
    /// without losing data.
    /// </summary>
    public static Result<SnapshotChunk> ToChunk(OpaqueRecord record, SnapshotChunkId chunkId)
    {
        Result<Unit> validation = ValidateRecord(record);
        if (!validation.IsSuccess)
        {
            return Result<SnapshotChunk>.Failure(validation.Error);
        }

        if (string.IsNullOrWhiteSpace(chunkId.Value))
        {
            return Failure<SnapshotChunk>(
                ErrorCode.ValidationFailed,
                "Snapshot chunk identifier is empty.",
                FormatKey(record) + ";");
        }

        if (record.Owner.HasValue)
        {
            return Failure<SnapshotChunk>(
                ErrorCode.ValidationFailed,
                "Opaque record with an owner reference cannot be represented as a snapshot chunk.",
                FormatKey(record) + ";");
        }

        SnapshotChunk chunk = new(
            chunkId,
            record.Schema,
            record.SchemaVersion,
            record.OwnerModuleId,
            record.Required,
            new ReadOnlyMemory<byte>(record.RawPayload.ToArray()),
            record.Checksum);
        Result<Unit> chunkValidation = SnapshotContractValidator.ValidateChunk(chunk);
        if (!chunkValidation.IsSuccess)
        {
            return Result<SnapshotChunk>.Failure(chunkValidation.Error);
        }

        return Result<SnapshotChunk>.Success(chunk);
    }

    /// <summary>
    /// Converts one opaque record back to a snapshot chunk using a deterministic derived chunk identifier
    /// <c>gsr.opaque.&lt;Schema&gt;@v&lt;Version&gt;:&lt;OwnerModuleId&gt;</c>.
    /// </summary>
    public static Result<SnapshotChunk> ToChunk(OpaqueRecord record)
    {
        Result<Unit> validation = ValidateRecord(record);
        if (!validation.IsSuccess)
        {
            return Result<SnapshotChunk>.Failure(validation.Error);
        }

        if (record.Owner.HasValue)
        {
            return Failure<SnapshotChunk>(
                ErrorCode.ValidationFailed,
                "Opaque record with an owner reference cannot be represented as a snapshot chunk.",
                FormatKey(record) + ";");
        }

        string derivedId = string.Create(
            CultureInfo.InvariantCulture,
            $"{DerivedChunkIdPrefix}{record.Schema.Value}@v{record.SchemaVersion}:{record.OwnerModuleId}");
        return ToChunk(record, new SnapshotChunkId(derivedId));
    }

    /// <summary>
    /// Converts all stored records back to snapshot chunks in canonical
    /// <c>(Schema, OwnerModuleId, ChunkId)</c> order. Fails without returning partial chunks if any stored
    /// record carries an owner reference and therefore cannot be represented as a chunk.
    /// </summary>
    public Result<IReadOnlyList<SnapshotChunk>> ToChunks()
    {
        IReadOnlyList<OpaqueRecord> records = GetAll();
        List<SnapshotChunk> chunks = new(records.Count);
        for (int index = 0; index < records.Count; index++)
        {
            Result<SnapshotChunk> conversion = ToChunk(records[index]);
            if (!conversion.IsSuccess)
            {
                return Result<IReadOnlyList<SnapshotChunk>>.Failure(conversion.Error);
            }

            chunks.Add(conversion.Value);
        }

        SnapshotChunk[] result = chunks.ToArray();
        Array.Sort(result, CompareChunks);
        return Result<IReadOnlyList<SnapshotChunk>>.Success(Array.AsReadOnly(result));
    }

    private static Result<Unit> ValidateRecord(OpaqueRecord? record)
    {
        if (record is null)
        {
            return Failure<Unit>(ErrorCode.InvalidArgument, "Opaque record is null.");
        }

        if (string.IsNullOrWhiteSpace(record.Schema.Value))
        {
            return Failure<Unit>(ErrorCode.ValidationFailed, "Opaque record schema identifier is empty.");
        }

        if (record.SchemaVersion <= 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record schema version must be positive.",
                "Schema='" + record.Schema.Value + "'; SchemaVersion=" +
                record.SchemaVersion.ToString(CultureInfo.InvariantCulture) + ".");
        }

        if (string.IsNullOrWhiteSpace(record.OwnerModuleId))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record owner module identifier is empty.",
                "Schema='" + record.Schema.Value + "'.");
        }

        if (record.RawPayload.IsEmpty)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record payload is empty.",
                "Schema='" + record.Schema.Value + "'.");
        }

        if (string.IsNullOrWhiteSpace(record.Checksum))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record checksum is empty.",
                "Schema='" + record.Schema.Value + "'.");
        }

        if (record.Owner is ObjectRef owner && !IsValidOwner(owner))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record owner reference is incomplete.",
                "Schema='" + record.Schema.Value + "'.");
        }

        if (!SnapshotChecksum.MatchesChunkChecksum(record.RawPayload.Span, record.Checksum))
        {
            return Failure<Unit>(
                ErrorCode.CorruptData,
                "Opaque record checksum does not match its payload.",
                "Schema='" + record.Schema.Value + "'; Checksum='" + record.Checksum + "'.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateKey(
        SchemaId schema,
        int schemaVersion,
        string ownerModuleId,
        ObjectRef? owner)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Failure<Unit>(ErrorCode.ValidationFailed, "Opaque record schema identifier is empty.");
        }

        if (schemaVersion <= 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record schema version must be positive.",
                "Schema='" + schema.Value + "'; SchemaVersion=" +
                schemaVersion.ToString(CultureInfo.InvariantCulture) + ".");
        }

        if (string.IsNullOrWhiteSpace(ownerModuleId))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record owner module identifier is empty.",
                "Schema='" + schema.Value + "'.");
        }

        if (owner is ObjectRef ownerReference && !IsValidOwner(ownerReference))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Opaque record owner reference is incomplete.",
                "Schema='" + schema.Value + "'.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool IsValidOwner(ObjectRef owner)
    {
        return !owner.World.IsEmpty && !owner.Id.IsEmpty && !string.IsNullOrWhiteSpace(owner.Kind.Value);
    }

    private static bool MatchesContent(OpaqueRecord left, OpaqueRecord right)
    {
        return left.Required == right.Required &&
            string.Equals(left.Checksum, right.Checksum, StringComparison.Ordinal) &&
            left.RawPayload.Span.SequenceEqual(right.RawPayload.Span);
    }

    private static OpaqueRecord CloneRecord(OpaqueRecord record)
    {
        return new OpaqueRecord(
            record.Schema,
            record.SchemaVersion,
            record.OwnerModuleId,
            record.Owner,
            record.Required,
            new ReadOnlyMemory<byte>(record.RawPayload.ToArray()),
            record.Checksum);
    }

    private static Result<Unit> DuplicateFailure(OpaqueRecord existing, OpaqueRecord incoming)
    {
        return Failure<Unit>(
            ErrorCode.DuplicateIdentity,
            "Opaque record key already exists with different content.",
            FormatKey(incoming) + "; ExistingChecksum='" + existing.Checksum +
            "'; IncomingChecksum='" + incoming.Checksum + "'.");
    }

    private static int CompareKeys(OpaqueRecordKey left, OpaqueRecordKey right)
    {
        int schemaComparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (schemaComparison != 0)
        {
            return schemaComparison;
        }

        int ownerModuleComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (ownerModuleComparison != 0)
        {
            return ownerModuleComparison;
        }

        int ownerComparison = CompareOwners(left.Owner, right.Owner);
        if (ownerComparison != 0)
        {
            return ownerComparison;
        }

        return left.SchemaVersion.CompareTo(right.SchemaVersion);
    }

    private static int CompareRecords(OpaqueRecord left, OpaqueRecord right)
    {
        int schemaComparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (schemaComparison != 0)
        {
            return schemaComparison;
        }

        int ownerModuleComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (ownerModuleComparison != 0)
        {
            return ownerModuleComparison;
        }

        int ownerComparison = CompareOwners(left.Owner, right.Owner);
        if (ownerComparison != 0)
        {
            return ownerComparison;
        }

        int versionComparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        if (versionComparison != 0)
        {
            return versionComparison;
        }

        int requiredComparison = left.Required.CompareTo(right.Required);
        if (requiredComparison != 0)
        {
            return requiredComparison;
        }

        return string.CompareOrdinal(left.Checksum, right.Checksum);
    }

    private static int CompareOwners(ObjectRef? left, ObjectRef? right)
    {
        if (!left.HasValue && !right.HasValue)
        {
            return 0;
        }

        if (!left.HasValue)
        {
            return -1;
        }

        if (!right.HasValue)
        {
            return 1;
        }

        ObjectRef leftValue = left.Value;
        ObjectRef rightValue = right.Value;
        int worldHighComparison = leftValue.World.High.CompareTo(rightValue.World.High);
        if (worldHighComparison != 0)
        {
            return worldHighComparison;
        }

        int worldLowComparison = leftValue.World.Low.CompareTo(rightValue.World.Low);
        if (worldLowComparison != 0)
        {
            return worldLowComparison;
        }

        int kindComparison = string.CompareOrdinal(leftValue.Kind.Value, rightValue.Kind.Value);
        if (kindComparison != 0)
        {
            return kindComparison;
        }

        int idHighComparison = leftValue.Id.High.CompareTo(rightValue.Id.High);
        if (idHighComparison != 0)
        {
            return idHighComparison;
        }

        return leftValue.Id.Low.CompareTo(rightValue.Id.Low);
    }

    private static int CompareChunks(SnapshotChunk left, SnapshotChunk right)
    {
        int schemaComparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (schemaComparison != 0)
        {
            return schemaComparison;
        }

        int ownerModuleComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (ownerModuleComparison != 0)
        {
            return ownerModuleComparison;
        }

        return string.CompareOrdinal(left.ChunkId.Value, right.ChunkId.Value);
    }

    private static string FormatKey(OpaqueRecord record)
    {
        return FormatKey(record.Schema, record.SchemaVersion, record.OwnerModuleId, record.Owner);
    }

    private static string FormatKey(
        SchemaId schema,
        int schemaVersion,
        string ownerModuleId,
        ObjectRef? owner)
    {
        string ownerText = FormatOwner(owner);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Schema='{schema.Value}'; SchemaVersion={schemaVersion}; OwnerModuleId='{ownerModuleId}'; Owner={ownerText}.");
    }

    private static string FormatOwner(ObjectRef? owner)
    {
        if (!owner.HasValue)
        {
            return "<null>";
        }

        ObjectRef reference = owner.Value;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.World.High:x16}:{reference.World.Low:x16}/{reference.Kind.Value}/" +
            $"{reference.Id.High:x16}:{reference.Id.Low:x16}");
    }

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
    {
        return Result<T>.Failure(new GsrError(code, message, detail));
    }

    private readonly record struct OpaqueRecordKey(
        SchemaId Schema,
        int SchemaVersion,
        string OwnerModuleId,
        ObjectRef? Owner)
    {
        public static OpaqueRecordKey Create(OpaqueRecord record)
        {
            return new OpaqueRecordKey(
                record.Schema,
                record.SchemaVersion,
                record.OwnerModuleId,
                record.Owner);
        }
    }
}
