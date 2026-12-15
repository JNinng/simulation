using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;

namespace Gsr.Persistence.Contracts
{
    /// <summary>
    /// Immutable snapshot metadata captured at a coherent snapshot barrier. FormatVersion identifies the
    /// snapshot envelope format; WorldId, CompletedTick, SnapshotGeneration, and version fields must be the
    /// same values supplied to every snapshot participant.
    /// </summary>
    public sealed record SnapshotHeader(
        int FormatVersion,
        WorldId WorldId,
        long CompletedTick,
        long SnapshotGeneration,
        string RuntimeVersion,
        string ContentSetHash,
        string DeterminismProfile);

    /// <summary>
    /// Complete snapshot envelope manifest: immutable header, canonically ordered chunks, and the aggregate
    /// checksum covering the header and every chunk. Chunks are self-identifying and never rely on list
    /// position alone.
    /// </summary>
    public sealed record SnapshotManifest(
        SnapshotHeader Header,
        IReadOnlyList<SnapshotChunk> Chunks,
        string AggregateChecksum);

    /// <summary>
    /// Atomic snapshot persistence boundary. Implementations must not expose partially written snapshots and
    /// must preserve the previous valid snapshot when a write fails.
    /// </summary>
    public interface ISnapshotStore
    {
        Result<Unit> WriteAtomically(SnapshotManifest manifest);
        Result<SnapshotManifest> ReadLatest(WorldId worldId);
    }

    /// <summary>
    /// Typed DTO codec boundary. Encode failures that cannot be represented as a Result are reported with
    /// documented exceptions; Decode reports all expected failures as failed results.
    /// </summary>
    public interface ISnapshotCodec
    {
        byte[] Encode<TDto>(SchemaId schema, int version, TDto dto);
        Result<TDto> Decode<TDto>(SchemaId schema, int version, ReadOnlyMemory<byte> payload);
    }

    /// <summary>
    /// Pure data migration step from one schema version to the next. Migrations never touch a running world,
    /// call external services, or consume randomness.
    /// </summary>
    public interface IMigrationStep
    {
        SchemaId Schema { get; }
        int FromVersion { get; }
        int ToVersion { get; }
        Result<ReadOnlyMemory<byte>> Migrate(ReadOnlyMemory<byte> input);
    }

    /// <summary>
    /// Restore compatibility options applied while validating a snapshot before activation.
    /// </summary>
    public sealed record RestoreOptions(
        bool PreserveUnknownOptionalChunks,
        string ExpectedRuntimeVersion,
        string ExpectedContentSetHash,
        bool RequireDeterminismProfileMatch);

    /// <summary>
    /// Schema-versioned payload for data not understood by the current runtime. RawPayload is read-only;
    /// producers must not mutate the backing memory after the record is created.
    /// </summary>
    public sealed record OpaqueRecord(
        SchemaId Schema,
        int SchemaVersion,
        string OwnerModuleId,
        ObjectRef? Owner,
        bool Required,
        ReadOnlyMemory<byte> RawPayload,
        string Checksum);
}

namespace Gsr.Persistence.Json
{
    /// <summary>
    /// Snapshot envelope format constants. FormatVersion is stored in SnapshotHeader and must match the
    /// version understood by the active codec/store.
    /// </summary>
    public static class SnapshotFormat
    {
        public const int CurrentFormatVersion = 1;
        public const string ChecksumAlgorithm = "sha256";
    }

    /// <summary>
    /// Deterministic SHA-256 checksum helpers for snapshot chunks and manifests. Chunk checksums canonically
    /// use the <c>sha256:&lt;lowercase hex&gt;</c> form; validation also accepts the bare lowercase hex form.
    /// Aggregate checksums canonically use 64 lowercase hex characters.
    /// </summary>
    public static class SnapshotChecksum
    {
        private const string Prefix = SnapshotFormat.ChecksumAlgorithm + ":";

        public static string ComputeChunkChecksum(ReadOnlySpan<byte> payload)
        {
            return Prefix + Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        }

        public static string ComputeAggregateChecksum(SnapshotHeader header, IReadOnlyList<SnapshotChunk> chunks)
        {
            ArgumentNullException.ThrowIfNull(header);
            ArgumentNullException.ThrowIfNull(chunks);

            using MemoryStream stream = new();
            WriteAscii(stream, "GSR-SNAPSHOT-AGGREGATE-V1");
            WriteInt32(stream, header.FormatVersion);
            WriteUInt64(stream, header.WorldId.High);
            WriteUInt64(stream, header.WorldId.Low);
            WriteInt64(stream, header.CompletedTick);
            WriteInt64(stream, header.SnapshotGeneration);
            WriteString(stream, header.RuntimeVersion);
            WriteString(stream, header.ContentSetHash);
            WriteString(stream, header.DeterminismProfile);
            WriteInt32(stream, chunks.Count);

            for (int index = 0; index < chunks.Count; index++)
            {
                SnapshotChunk chunk = chunks[index];
                if (chunk is null)
                {
                    throw new ArgumentException("Snapshot chunk list contains a null chunk.", nameof(chunks));
                }

                WriteString(stream, chunk.ChunkId.Value);
                WriteString(stream, chunk.Schema.Value);
                WriteInt32(stream, chunk.SchemaVersion);
                WriteString(stream, chunk.OwnerModuleId);
                stream.WriteByte(chunk.Required ? (byte)1 : (byte)0);
                WriteInt32(stream, chunk.Payload.Length);
                stream.Write(chunk.Payload.Span);
                WriteString(stream, chunk.Checksum);
            }

            byte[] digest = SHA256.HashData(stream.ToArray());
            return Convert.ToHexString(digest).ToLowerInvariant();
        }

        internal static bool MatchesChunkChecksum(ReadOnlySpan<byte> payload, string? checksum)
        {
            if (string.IsNullOrWhiteSpace(checksum))
            {
                return false;
            }

            string hex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            return string.Equals(checksum, Prefix + hex, StringComparison.Ordinal) ||
                string.Equals(checksum, hex, StringComparison.Ordinal);
        }

        internal static bool MatchesAggregateChecksum(
            SnapshotHeader header,
            IReadOnlyList<SnapshotChunk> chunks,
            string? checksum)
        {
            if (string.IsNullOrWhiteSpace(checksum))
            {
                return false;
            }

            string hex = ComputeAggregateChecksum(header, chunks);
            return string.Equals(checksum, hex, StringComparison.Ordinal) ||
                string.Equals(checksum, Prefix + hex, StringComparison.Ordinal);
        }

        private static void WriteAscii(Stream stream, string value)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteInt32(Stream stream, int value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            stream.Write(buffer);
        }

        private static void WriteInt64(Stream stream, long value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
            stream.Write(buffer);
        }

        private static void WriteUInt64(Stream stream, ulong value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
            stream.Write(buffer);
        }

        private static void WriteString(Stream stream, string? value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
            WriteInt32(stream, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }
    }

    /// <summary>
    /// Shared structural, checksum, and identity validation for snapshot manifests.
    /// </summary>
    internal static class SnapshotManifestValidator
    {
        internal static Result<Unit> ValidateHeader(SnapshotHeader? header)
        {
            if (header is null)
            {
                return Failure(ErrorCode.InvalidArgument, "Snapshot header is null.");
            }

            if (header.FormatVersion != SnapshotFormat.CurrentFormatVersion)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Snapshot header format version is not supported.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"FormatVersion={header.FormatVersion}, Supported={SnapshotFormat.CurrentFormatVersion}."));
            }

            if (header.WorldId.IsEmpty)
            {
                return Failure(ErrorCode.ValidationFailed, "Snapshot header world identifier is empty.");
            }

            if (header.CompletedTick < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Snapshot header completed tick must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"CompletedTick={header.CompletedTick}."));
            }

            if (header.SnapshotGeneration < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Snapshot header snapshot generation must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"SnapshotGeneration={header.SnapshotGeneration}."));
            }

            if (string.IsNullOrWhiteSpace(header.RuntimeVersion))
            {
                return Failure(ErrorCode.ValidationFailed, "Snapshot header runtime version is empty.");
            }

            if (string.IsNullOrWhiteSpace(header.ContentSetHash))
            {
                return Failure(ErrorCode.ValidationFailed, "Snapshot header content set hash is empty.");
            }

            if (string.IsNullOrWhiteSpace(header.DeterminismProfile))
            {
                return Failure(ErrorCode.ValidationFailed, "Snapshot header determinism profile is empty.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateManifest(SnapshotManifest? manifest)
        {
            if (manifest is null)
            {
                return Failure(ErrorCode.InvalidArgument, "Snapshot manifest is null.");
            }

            Result<Unit> headerResult = ValidateHeader(manifest.Header);
            if (!headerResult.IsSuccess)
            {
                return headerResult;
            }

            if (manifest.Chunks is null)
            {
                return Failure(ErrorCode.ValidationFailed, "Snapshot manifest chunk list is null.");
            }

            Result<Unit> chunksResult = SnapshotContractValidator.ValidateChunks(manifest.Chunks);
            if (!chunksResult.IsSuccess)
            {
                return chunksResult;
            }

            for (int index = 0; index < manifest.Chunks.Count; index++)
            {
                SnapshotChunk chunk = manifest.Chunks[index];
                if (!SnapshotChecksum.MatchesChunkChecksum(chunk.Payload.Span, chunk.Checksum))
                {
                    return Failure(
                        ErrorCode.CorruptData,
                        "Snapshot chunk checksum does not match its payload.",
                        "ChunkId='" + chunk.ChunkId.Value + "'.");
                }
            }

            if (string.IsNullOrWhiteSpace(manifest.AggregateChecksum))
            {
                return Failure(ErrorCode.CorruptData, "Snapshot aggregate checksum is empty.");
            }

            if (!SnapshotChecksum.MatchesAggregateChecksum(manifest.Header, manifest.Chunks, manifest.AggregateChecksum))
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot aggregate checksum does not match the manifest content.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
        {
            return Result<Unit>.Failure(new GsrError(code, message, detail));
        }
    }

    internal sealed class WorldIdEnvelope
    {
        public ulong High { get; init; }

        public ulong Low { get; init; }
    }

    internal sealed class StableIdEnvelope
    {
        public ulong High { get; init; }

        public ulong Low { get; init; }
    }

    internal sealed class ObjectRefEnvelope
    {
        public WorldIdEnvelope? World { get; init; }

        public string? Kind { get; init; }

        public StableIdEnvelope? Id { get; init; }
    }

    internal sealed class SnapshotHeaderEnvelope
    {
        public int FormatVersion { get; init; }

        public WorldIdEnvelope? WorldId { get; init; }

        public long CompletedTick { get; init; }

        public long SnapshotGeneration { get; init; }

        public string? RuntimeVersion { get; init; }

        public string? ContentSetHash { get; init; }

        public string? DeterminismProfile { get; init; }
    }

    internal sealed class SnapshotChunkEnvelope
    {
        public string? ChunkId { get; init; }

        public string? Schema { get; init; }

        public int SchemaVersion { get; init; }

        public string? OwnerModuleId { get; init; }

        public bool Required { get; init; }

        public int PayloadLength { get; init; }

        public byte[]? Payload { get; init; }

        public string? Checksum { get; init; }
    }

    internal sealed class SnapshotManifestEnvelope
    {
        public SnapshotHeaderEnvelope? Header { get; init; }

        public SnapshotChunkEnvelope[]? Chunks { get; init; }

        public string? AggregateChecksum { get; init; }
    }

    internal sealed class OpaqueRecordEnvelope
    {
        public string? Schema { get; init; }

        public int SchemaVersion { get; init; }

        public string? OwnerModuleId { get; init; }

        public ObjectRefEnvelope? Owner { get; init; }

        public bool Required { get; init; }

        public byte[]? RawPayload { get; init; }

        public string? Checksum { get; init; }
    }

    internal sealed class RestoreOptionsEnvelope
    {
        public bool PreserveUnknownOptionalChunks { get; init; }

        public string? ExpectedRuntimeVersion { get; init; }

        public string? ExpectedContentSetHash { get; init; }

        public bool RequireDeterminismProfileMatch { get; init; }
    }

    [JsonSourceGenerationOptions(
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.Strict)]
    [JsonSerializable(typeof(SnapshotManifestEnvelope))]
    [JsonSerializable(typeof(SnapshotHeaderEnvelope))]
    [JsonSerializable(typeof(SnapshotChunkEnvelope))]
    [JsonSerializable(typeof(OpaqueRecordEnvelope))]
    [JsonSerializable(typeof(RestoreOptionsEnvelope))]
    internal sealed partial class SnapshotEnvelopeJsonContext : JsonSerializerContext
    {
    }

    /// <summary>
    /// Source-generated JSON envelope serializer for snapshot headers, chunks, manifests, opaque records, and
    /// restore options. Payload bytes are stored as base64 strings; no runtime reflection over domain object
    /// graphs is performed.
    /// </summary>
    public static class SnapshotEnvelopeSerializer
    {
        public static byte[] SerializeHeader(SnapshotHeader header)
        {
            ArgumentNullException.ThrowIfNull(header);
            Result<Unit> validation = SnapshotManifestValidator.ValidateHeader(header);
            if (!validation.IsSuccess)
            {
                throw new InvalidOperationException(validation.Error.Message);
            }

            return JsonSerializer.SerializeToUtf8Bytes(
                ToEnvelope(header),
                SnapshotEnvelopeJsonContext.Default.SnapshotHeaderEnvelope);
        }

        public static Result<SnapshotHeader> DeserializeHeader(ReadOnlyMemory<byte> payload)
        {
            if (payload.IsEmpty)
            {
                return Failure<SnapshotHeader>(ErrorCode.CorruptData, "Snapshot header payload is empty.");
            }

            SnapshotHeaderEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(
                    payload.Span,
                    SnapshotEnvelopeJsonContext.Default.SnapshotHeaderEnvelope);
            }
            catch (JsonException ex)
            {
                return Failure<SnapshotHeader>(ErrorCode.CorruptData, "Snapshot header JSON is corrupt.", ex.Message);
            }
            catch (NotSupportedException ex)
            {
                return Failure<SnapshotHeader>(ErrorCode.CorruptData, "Snapshot header JSON is not supported.", ex.Message);
            }

            if (envelope is null)
            {
                return Failure<SnapshotHeader>(ErrorCode.CorruptData, "Snapshot header JSON deserialized to null.");
            }

            if (!TryConvertHeader(envelope, out SnapshotHeader? header, out GsrError headerError))
            {
                return Failure<SnapshotHeader>(headerError.Code, headerError.Message, headerError.Detail);
            }

            Result<Unit> validation = SnapshotManifestValidator.ValidateHeader(header);
            if (!validation.IsSuccess)
            {
                return Failure<SnapshotHeader>(ErrorCode.CorruptData, validation.Error.Message, validation.Error.Detail);
            }

            return Result<SnapshotHeader>.Success(header);
        }

        public static byte[] SerializeChunk(SnapshotChunk chunk)
        {
            ArgumentNullException.ThrowIfNull(chunk);
            Result<Unit> validation = SnapshotContractValidator.ValidateChunk(chunk);
            if (!validation.IsSuccess)
            {
                throw new InvalidOperationException(validation.Error.Message);
            }

            return JsonSerializer.SerializeToUtf8Bytes(
                ToEnvelope(chunk),
                SnapshotEnvelopeJsonContext.Default.SnapshotChunkEnvelope);
        }

        public static Result<SnapshotChunk> DeserializeChunk(ReadOnlyMemory<byte> payload)
        {
            if (payload.IsEmpty)
            {
                return Failure<SnapshotChunk>(ErrorCode.CorruptData, "Snapshot chunk payload is empty.");
            }

            SnapshotChunkEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(
                    payload.Span,
                    SnapshotEnvelopeJsonContext.Default.SnapshotChunkEnvelope);
            }
            catch (JsonException ex)
            {
                return Failure<SnapshotChunk>(ErrorCode.CorruptData, "Snapshot chunk JSON is corrupt.", ex.Message);
            }
            catch (NotSupportedException ex)
            {
                return Failure<SnapshotChunk>(ErrorCode.CorruptData, "Snapshot chunk JSON is not supported.", ex.Message);
            }

            if (envelope is null)
            {
                return Failure<SnapshotChunk>(ErrorCode.CorruptData, "Snapshot chunk JSON deserialized to null.");
            }

            if (!TryConvertChunk(envelope, out SnapshotChunk? chunk, out GsrError chunkError))
            {
                return Failure<SnapshotChunk>(chunkError.Code, chunkError.Message, chunkError.Detail);
            }

            Result<Unit> validation = SnapshotContractValidator.ValidateChunk(chunk);
            if (!validation.IsSuccess)
            {
                return Failure<SnapshotChunk>(ErrorCode.CorruptData, validation.Error.Message, validation.Error.Detail);
            }

            return Result<SnapshotChunk>.Success(chunk);
        }

        public static byte[] SerializeManifest(SnapshotManifest manifest)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            Result<Unit> validation = SnapshotManifestValidator.ValidateManifest(manifest);
            if (!validation.IsSuccess)
            {
                throw new InvalidOperationException(validation.Error.Message);
            }

            return JsonSerializer.SerializeToUtf8Bytes(
                ToEnvelope(manifest),
                SnapshotEnvelopeJsonContext.Default.SnapshotManifestEnvelope);
        }

        public static Result<SnapshotManifest> DeserializeManifest(ReadOnlyMemory<byte> payload)
        {
            if (payload.IsEmpty)
            {
                return Failure<SnapshotManifest>(ErrorCode.CorruptData, "Snapshot manifest payload is empty.");
            }

            SnapshotManifestEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(
                    payload.Span,
                    SnapshotEnvelopeJsonContext.Default.SnapshotManifestEnvelope);
            }
            catch (JsonException ex)
            {
                return Failure<SnapshotManifest>(ErrorCode.CorruptData, "Snapshot manifest JSON is corrupt.", ex.Message);
            }
            catch (NotSupportedException ex)
            {
                return Failure<SnapshotManifest>(
                    ErrorCode.CorruptData,
                    "Snapshot manifest JSON is not supported.",
                    ex.Message);
            }

            if (envelope is null)
            {
                return Failure<SnapshotManifest>(ErrorCode.CorruptData, "Snapshot manifest JSON deserialized to null.");
            }

            if (envelope.Header is null)
            {
                return Failure<SnapshotManifest>(ErrorCode.CorruptData, "Snapshot manifest header is missing.");
            }

            if (envelope.Chunks is null)
            {
                return Failure<SnapshotManifest>(ErrorCode.CorruptData, "Snapshot manifest chunk list is missing.");
            }

            if (!TryConvertHeader(envelope.Header, out SnapshotHeader? header, out GsrError headerError))
            {
                return Failure<SnapshotManifest>(ErrorCode.CorruptData, headerError.Message, headerError.Detail);
            }

            SnapshotChunk[] chunks = new SnapshotChunk[envelope.Chunks.Length];
            for (int index = 0; index < envelope.Chunks.Length; index++)
            {
                SnapshotChunkEnvelope? chunkEnvelope = envelope.Chunks[index];
                if (chunkEnvelope is null)
                {
                    return Failure<SnapshotManifest>(
                        ErrorCode.CorruptData,
                        "Snapshot manifest chunk list contains a null chunk.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                }

                if (!TryConvertChunk(chunkEnvelope, out SnapshotChunk? chunk, out GsrError chunkError))
                {
                    return Failure<SnapshotManifest>(ErrorCode.CorruptData, chunkError.Message, chunkError.Detail);
                }

                chunks[index] = chunk;
            }

            SnapshotManifest manifest = new(header, Array.AsReadOnly(chunks), envelope.AggregateChecksum ?? string.Empty);
            Result<Unit> validation = SnapshotManifestValidator.ValidateManifest(manifest);
            if (!validation.IsSuccess)
            {
                return Failure<SnapshotManifest>(
                    ErrorCode.CorruptData,
                    validation.Error.Message,
                    validation.Error.Detail);
            }

            return Result<SnapshotManifest>.Success(manifest);
        }

        public static byte[] SerializeOpaqueRecord(OpaqueRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            OpaqueRecordEnvelope envelope = new()
            {
                Schema = record.Schema.Value,
                SchemaVersion = record.SchemaVersion,
                OwnerModuleId = record.OwnerModuleId,
                Owner = ToEnvelope(record.Owner),
                Required = record.Required,
                RawPayload = record.RawPayload.ToArray(),
                Checksum = record.Checksum,
            };

            return JsonSerializer.SerializeToUtf8Bytes(
                envelope,
                SnapshotEnvelopeJsonContext.Default.OpaqueRecordEnvelope);
        }

        public static Result<OpaqueRecord> DeserializeOpaqueRecord(ReadOnlyMemory<byte> payload)
        {
            if (payload.IsEmpty)
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record payload is empty.");
            }

            OpaqueRecordEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(
                    payload.Span,
                    SnapshotEnvelopeJsonContext.Default.OpaqueRecordEnvelope);
            }
            catch (JsonException ex)
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record JSON is corrupt.", ex.Message);
            }
            catch (NotSupportedException ex)
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record JSON is not supported.", ex.Message);
            }

            if (envelope is null)
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record JSON deserialized to null.");
            }

            if (string.IsNullOrWhiteSpace(envelope.Schema))
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record schema identifier is empty.");
            }

            if (envelope.SchemaVersion <= 0)
            {
                return Failure<OpaqueRecord>(
                    ErrorCode.CorruptData,
                    "Opaque record schema version must be positive.");
            }

            if (string.IsNullOrWhiteSpace(envelope.OwnerModuleId))
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record owner module identifier is empty.");
            }

            if (envelope.RawPayload is null)
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record payload is missing.");
            }

            if (string.IsNullOrWhiteSpace(envelope.Checksum))
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, "Opaque record checksum is empty.");
            }

            if (!TryConvertOwner(envelope.Owner, out ObjectRef? owner, out GsrError ownerError))
            {
                return Failure<OpaqueRecord>(ErrorCode.CorruptData, ownerError.Message, ownerError.Detail);
            }

            OpaqueRecord record = new(
                new SchemaId(envelope.Schema),
                envelope.SchemaVersion,
                envelope.OwnerModuleId ?? string.Empty,
                owner,
                envelope.Required,
                new ReadOnlyMemory<byte>(envelope.RawPayload),
                envelope.Checksum ?? string.Empty);
            return Result<OpaqueRecord>.Success(record);
        }

        public static byte[] SerializeRestoreOptions(RestoreOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            RestoreOptionsEnvelope envelope = new()
            {
                PreserveUnknownOptionalChunks = options.PreserveUnknownOptionalChunks,
                ExpectedRuntimeVersion = options.ExpectedRuntimeVersion,
                ExpectedContentSetHash = options.ExpectedContentSetHash,
                RequireDeterminismProfileMatch = options.RequireDeterminismProfileMatch,
            };

            return JsonSerializer.SerializeToUtf8Bytes(
                envelope,
                SnapshotEnvelopeJsonContext.Default.RestoreOptionsEnvelope);
        }

        public static Result<RestoreOptions> DeserializeRestoreOptions(ReadOnlyMemory<byte> payload)
        {
            if (payload.IsEmpty)
            {
                return Failure<RestoreOptions>(ErrorCode.CorruptData, "Restore options payload is empty.");
            }

            RestoreOptionsEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(
                    payload.Span,
                    SnapshotEnvelopeJsonContext.Default.RestoreOptionsEnvelope);
            }
            catch (JsonException ex)
            {
                return Failure<RestoreOptions>(ErrorCode.CorruptData, "Restore options JSON is corrupt.", ex.Message);
            }
            catch (NotSupportedException ex)
            {
                return Failure<RestoreOptions>(ErrorCode.CorruptData, "Restore options JSON is not supported.", ex.Message);
            }

            if (envelope is null)
            {
                return Failure<RestoreOptions>(ErrorCode.CorruptData, "Restore options JSON deserialized to null.");
            }

            if (envelope.ExpectedRuntimeVersion is null || envelope.ExpectedContentSetHash is null)
            {
                return Failure<RestoreOptions>(ErrorCode.CorruptData, "Restore options string fields are missing.");
            }

            RestoreOptions options = new(
                envelope.PreserveUnknownOptionalChunks,
                envelope.ExpectedRuntimeVersion,
                envelope.ExpectedContentSetHash,
                envelope.RequireDeterminismProfileMatch);
            return Result<RestoreOptions>.Success(options);
        }

        private static SnapshotHeaderEnvelope ToEnvelope(SnapshotHeader header)
        {
            return new SnapshotHeaderEnvelope
            {
                FormatVersion = header.FormatVersion,
                WorldId = new WorldIdEnvelope { High = header.WorldId.High, Low = header.WorldId.Low },
                CompletedTick = header.CompletedTick,
                SnapshotGeneration = header.SnapshotGeneration,
                RuntimeVersion = header.RuntimeVersion,
                ContentSetHash = header.ContentSetHash,
                DeterminismProfile = header.DeterminismProfile,
            };
        }

        private static SnapshotChunkEnvelope ToEnvelope(SnapshotChunk chunk)
        {
            byte[] payload = chunk.Payload.ToArray();
            return new SnapshotChunkEnvelope
            {
                ChunkId = chunk.ChunkId.Value,
                Schema = chunk.Schema.Value,
                SchemaVersion = chunk.SchemaVersion,
                OwnerModuleId = chunk.OwnerModuleId,
                Required = chunk.Required,
                PayloadLength = payload.Length,
                Payload = payload,
                Checksum = chunk.Checksum,
            };
        }

        private static SnapshotManifestEnvelope ToEnvelope(SnapshotManifest manifest)
        {
            SnapshotChunkEnvelope[] chunks = new SnapshotChunkEnvelope[manifest.Chunks.Count];
            for (int index = 0; index < manifest.Chunks.Count; index++)
            {
                chunks[index] = ToEnvelope(manifest.Chunks[index]);
            }

            return new SnapshotManifestEnvelope
            {
                Header = ToEnvelope(manifest.Header),
                Chunks = chunks,
                AggregateChecksum = manifest.AggregateChecksum,
            };
        }

        private static ObjectRefEnvelope? ToEnvelope(ObjectRef? owner)
        {
            if (!owner.HasValue)
            {
                return null;
            }

            ObjectRef reference = owner.Value;
            return new ObjectRefEnvelope
            {
                World = new WorldIdEnvelope
                {
                    High = reference.World.High,
                    Low = reference.World.Low,
                },
                Kind = reference.Kind.Value,
                Id = new StableIdEnvelope
                {
                    High = reference.Id.High,
                    Low = reference.Id.Low,
                },
            };
        }

        private static bool TryConvertHeader(
            SnapshotHeaderEnvelope envelope,
            out SnapshotHeader header,
            out GsrError error)
        {
            if (envelope.WorldId is null)
            {
                header = null!;
                error = new GsrError(ErrorCode.CorruptData, "Snapshot header world identifier is missing.");
                return false;
            }

            if (envelope.RuntimeVersion is null ||
                envelope.ContentSetHash is null ||
                envelope.DeterminismProfile is null)
            {
                header = null!;
                error = new GsrError(ErrorCode.CorruptData, "Snapshot header metadata strings are missing.");
                return false;
            }

            header = new SnapshotHeader(
                envelope.FormatVersion,
                new WorldId(envelope.WorldId.High, envelope.WorldId.Low),
                envelope.CompletedTick,
                envelope.SnapshotGeneration,
                envelope.RuntimeVersion,
                envelope.ContentSetHash,
                envelope.DeterminismProfile);
            error = default;
            return true;
        }

        private static bool TryConvertChunk(
            SnapshotChunkEnvelope envelope,
            out SnapshotChunk chunk,
            out GsrError error)
        {
            if (envelope.Payload is null)
            {
                chunk = null!;
                error = new GsrError(ErrorCode.CorruptData, "Snapshot chunk payload is missing.");
                return false;
            }

            if (envelope.Payload.Length != envelope.PayloadLength)
            {
                chunk = null!;
                error = new GsrError(
                    ErrorCode.CorruptData,
                    "Snapshot chunk payload length does not match its declared length.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"ChunkId='{envelope.ChunkId}', Declared={envelope.PayloadLength}, Actual={envelope.Payload.Length}."));
                return false;
            }

            if (envelope.ChunkId is null ||
                envelope.Schema is null ||
                envelope.OwnerModuleId is null ||
                envelope.Checksum is null)
            {
                chunk = null!;
                error = new GsrError(ErrorCode.CorruptData, "Snapshot chunk string fields are missing.");
                return false;
            }

            chunk = new SnapshotChunk(
                new SnapshotChunkId(envelope.ChunkId),
                new SchemaId(envelope.Schema),
                envelope.SchemaVersion,
                envelope.OwnerModuleId,
                envelope.Required,
                new ReadOnlyMemory<byte>(envelope.Payload),
                envelope.Checksum);
            error = default;
            return true;
        }

        private static bool TryConvertOwner(
            ObjectRefEnvelope? envelope,
            out ObjectRef? owner,
            out GsrError error)
        {
            if (envelope is null)
            {
                owner = null;
                error = default;
                return true;
            }

            if (envelope.World is null || envelope.Id is null || string.IsNullOrWhiteSpace(envelope.Kind))
            {
                owner = null;
                error = new GsrError(ErrorCode.CorruptData, "Opaque record owner reference is incomplete.");
                return false;
            }

            Result<ObjectKindId> kindResult = ObjectKindId.Create(envelope.Kind);
            if (!kindResult.IsSuccess)
            {
                owner = null;
                error = new GsrError(ErrorCode.CorruptData, kindResult.Error.Message, kindResult.Error.Detail);
                return false;
            }

            Result<ObjectRef> referenceResult = ObjectRef.Create(
                new WorldId(envelope.World.High, envelope.World.Low),
                kindResult.Value,
                new StableId(envelope.Id.High, envelope.Id.Low));
            if (!referenceResult.IsSuccess)
            {
                owner = null;
                error = new GsrError(ErrorCode.CorruptData, referenceResult.Error.Message, referenceResult.Error.Detail);
                return false;
            }

            owner = referenceResult.Value;
            error = default;
            return true;
        }

        private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
        {
            return Result<T>.Failure(new GsrError(code, message, detail));
        }
    }

    /// <summary>
    /// Deterministic snapshot capture coordinator. Captures all participants at one frozen context in
    /// (CaptureOrder, ParticipantId ordinal) order, freezes payload bytes, validates chunks/checksums/required
    /// schemas, sorts chunks by (SchemaId, OwnerModuleId, ChunkId), and produces an immutable manifest. It never
    /// mutates a simulation world; write failures are reported as failed results without reporting success.
    /// </summary>
    public sealed class SnapshotCaptureCoordinator
    {
        public const int CurrentFormatVersion = SnapshotFormat.CurrentFormatVersion;

        private readonly ISnapshotStore? _store;

        public SnapshotCaptureCoordinator(ISnapshotStore? store = null)
        {
            _store = store;
        }

        public Result<SnapshotManifest> Capture(
            SnapshotParticipantRegistry registry,
            SnapshotContext context,
            string determinismProfile,
            IReadOnlyList<SchemaId>? requiredSchemas = null,
            SnapshotContext? expectedContext = null)
        {
            if (registry is null)
            {
                return Failure(ErrorCode.InvalidArgument, "Snapshot participant registry is null.");
            }

            return Capture(registry.EnumerateOrdered(), context, determinismProfile, requiredSchemas, expectedContext);
        }

        public Result<SnapshotManifest> Capture(
            IReadOnlyList<ISnapshotParticipant> participants,
            SnapshotContext context,
            string determinismProfile,
            IReadOnlyList<SchemaId>? requiredSchemas = null,
            SnapshotContext? expectedContext = null)
        {
            Result<Unit> contextResult = SnapshotContractValidator.ValidateContext(context);
            if (!contextResult.IsSuccess)
            {
                return Result<SnapshotManifest>.Failure(contextResult.Error);
            }

            if (expectedContext is not null && context != expectedContext)
            {
                return Failure(
                    ErrorCode.ConcurrencyConflict,
                    "Snapshot context does not match the expected frozen generation context.",
                    FormatContext(context) + "; Expected=" + FormatContext(expectedContext));
            }

            if (string.IsNullOrWhiteSpace(determinismProfile))
            {
                return Failure(ErrorCode.ValidationFailed, "Snapshot determinism profile is empty.");
            }

            Result<IReadOnlyList<ISnapshotParticipant>> orderedResult = OrderParticipants(participants);
            if (!orderedResult.IsSuccess)
            {
                return Result<SnapshotManifest>.Failure(orderedResult.Error);
            }

            List<SnapshotChunk> capturedChunks = new();
            HashSet<ChunkIdentity> identities = new();
            IReadOnlyList<ISnapshotParticipant> ordered = orderedResult.Value;
            for (int participantIndex = 0; participantIndex < ordered.Count; participantIndex++)
            {
                ISnapshotParticipant participant = ordered[participantIndex];
                string participantId = participant.ParticipantId;
                IReadOnlyList<SnapshotChunk>? participantChunks;
                try
                {
                    participantChunks = participant.Capture(in context);
                }
                catch (Exception ex)
                {
                    return Failure(
                        ErrorCode.InternalError,
                        "Snapshot participant threw while capturing a chunk list.",
                        "ParticipantId='" + participantId + "', Exception=" + ex.GetType().Name + ": " + ex.Message);
                }

                if (participantChunks is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Snapshot participant returned a null chunk list.",
                        "ParticipantId='" + participantId + "'.");
                }

                for (int chunkIndex = 0; chunkIndex < participantChunks.Count; chunkIndex++)
                {
                    SnapshotChunk? chunk = participantChunks[chunkIndex];
                    if (chunk is null)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            "Snapshot participant returned a null chunk.",
                            "ParticipantId='" + participantId + "', Index=" + chunkIndex.ToString(CultureInfo.InvariantCulture) + ".");
                    }

                    Result<Unit> chunkResult = SnapshotContractValidator.ValidateChunk(chunk);
                    if (!chunkResult.IsSuccess)
                    {
                        return Result<SnapshotManifest>.Failure(chunkResult.Error);
                    }

                    if (!string.Equals(chunk.OwnerModuleId, participantId, StringComparison.Ordinal))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            "Snapshot chunk owner module does not match its participant identifier.",
                            "ParticipantId='" + participantId + "', OwnerModuleId='" + chunk.OwnerModuleId + "', ChunkId='" + chunk.ChunkId.Value + "'.");
                    }

                    ChunkIdentity identity = new(chunk.ChunkId, chunk.Schema, chunk.OwnerModuleId);
                    if (!identities.Add(identity))
                    {
                        return Failure(
                            ErrorCode.DuplicateIdentity,
                            "Snapshot chunk identity is duplicated across the capture.",
                            "ChunkId='" + chunk.ChunkId.Value + "', Schema='" + chunk.Schema.Value + "', OwnerModuleId='" + chunk.OwnerModuleId + "'.");
                    }

                    if (!SnapshotChecksum.MatchesChunkChecksum(chunk.Payload.Span, chunk.Checksum))
                    {
                        return Failure(
                            ErrorCode.CorruptData,
                            "Snapshot chunk checksum does not match its payload.",
                            "ParticipantId='" + participantId + "', ChunkId='" + chunk.ChunkId.Value + "'.");
                    }

                    byte[] frozenPayload = chunk.Payload.ToArray();
                    capturedChunks.Add(new SnapshotChunk(
                        chunk.ChunkId,
                        chunk.Schema,
                        chunk.SchemaVersion,
                        chunk.OwnerModuleId,
                        chunk.Required,
                        new ReadOnlyMemory<byte>(frozenPayload),
                        chunk.Checksum));
                }
            }

            Result<Unit> chunksResult = SnapshotContractValidator.ValidateChunks(
                capturedChunks,
                requiredSchemas ?? Array.Empty<SchemaId>());
            if (!chunksResult.IsSuccess)
            {
                return Result<SnapshotManifest>.Failure(chunksResult.Error);
            }

            SnapshotChunk[] sortedChunks = capturedChunks.ToArray();
            Array.Sort(sortedChunks, CompareChunks);

            SnapshotHeader header = new(
                CurrentFormatVersion,
                context.WorldId,
                context.CompletedTick,
                context.SnapshotGeneration,
                context.RuntimeVersion,
                context.ContentSetHash,
                determinismProfile);
            string aggregateChecksum = SnapshotChecksum.ComputeAggregateChecksum(header, sortedChunks);
            SnapshotManifest manifest = new(header, Array.AsReadOnly(sortedChunks), aggregateChecksum);
            return Result<SnapshotManifest>.Success(manifest);
        }

        public Result<SnapshotManifest> CaptureAtSnapshotBarrier(
            SnapshotParticipantRegistry registry,
            SnapshotContext context,
            string determinismProfile,
            IReadOnlyList<SchemaId>? requiredSchemas = null,
            SnapshotContext? expectedContext = null)
        {
            return Capture(registry, context, determinismProfile, requiredSchemas, expectedContext);
        }

        public Result<SnapshotManifest> CaptureAtSnapshotBarrier(
            IReadOnlyList<ISnapshotParticipant> participants,
            SnapshotContext context,
            string determinismProfile,
            IReadOnlyList<SchemaId>? requiredSchemas = null,
            SnapshotContext? expectedContext = null)
        {
            return Capture(participants, context, determinismProfile, requiredSchemas, expectedContext);
        }

        public Result<SnapshotManifest> CaptureAndWrite(
            SnapshotParticipantRegistry registry,
            SnapshotContext context,
            string determinismProfile,
            IReadOnlyList<SchemaId>? requiredSchemas = null,
            SnapshotContext? expectedContext = null)
        {
            return CaptureAndWriteCore(
                () => Capture(registry, context, determinismProfile, requiredSchemas, expectedContext));
        }

        public Result<SnapshotManifest> CaptureAndWrite(
            IReadOnlyList<ISnapshotParticipant> participants,
            SnapshotContext context,
            string determinismProfile,
            IReadOnlyList<SchemaId>? requiredSchemas = null,
            SnapshotContext? expectedContext = null)
        {
            return CaptureAndWriteCore(
                () => Capture(participants, context, determinismProfile, requiredSchemas, expectedContext));
        }

        private Result<SnapshotManifest> CaptureAndWriteCore(Func<Result<SnapshotManifest>> captureOperation)
        {
            Result<SnapshotManifest> captured = captureOperation();
            if (!captured.IsSuccess)
            {
                return captured;
            }

            if (_store is null)
            {
                return Failure(ErrorCode.InvalidState, "Snapshot store is not configured on this coordinator.");
            }

            Result<Unit> writeResult;
            try
            {
                writeResult = _store.WriteAtomically(captured.Value);
            }
            catch (Exception ex)
            {
                return Failure(
                    ErrorCode.IoFailure,
                    "Snapshot store threw while writing the captured manifest.",
                    ex.GetType().Name + ": " + ex.Message);
            }

            if (!writeResult.IsSuccess)
            {
                return Result<SnapshotManifest>.Failure(writeResult.Error);
            }

            return captured;
        }

        private static Result<IReadOnlyList<ISnapshotParticipant>> OrderParticipants(
            IReadOnlyList<ISnapshotParticipant>? participants)
        {
            if (participants is null)
            {
                return Result<IReadOnlyList<ISnapshotParticipant>>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Snapshot participant list is null."));
            }

            OrderedParticipant[] ordered = new OrderedParticipant[participants.Count];
            HashSet<string> participantIds = new(StringComparer.Ordinal);
            for (int index = 0; index < participants.Count; index++)
            {
                ISnapshotParticipant? participant = participants[index];
                if (participant is null)
                {
                    return Result<IReadOnlyList<ISnapshotParticipant>>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Snapshot participant list contains a null participant.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                string participantId;
                int captureOrder;
                try
                {
                    participantId = participant.ParticipantId;
                    captureOrder = participant.CaptureOrder;
                }
                catch (Exception ex)
                {
                    return Result<IReadOnlyList<ISnapshotParticipant>>.Failure(new GsrError(
                        ErrorCode.InternalError,
                        "Snapshot participant metadata access threw.",
                        "Index=" + index.ToString(CultureInfo.InvariantCulture) + ", Exception=" + ex.GetType().Name + ": " + ex.Message));
                }

                if (string.IsNullOrWhiteSpace(participantId))
                {
                    return Result<IReadOnlyList<ISnapshotParticipant>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Snapshot participant identifier is empty.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                if (captureOrder < 0)
                {
                    return Result<IReadOnlyList<ISnapshotParticipant>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Snapshot participant capture order must be non-negative.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"ParticipantId='{participantId}', CaptureOrder={captureOrder}.")));
                }

                if (!participantIds.Add(participantId))
                {
                    return Result<IReadOnlyList<ISnapshotParticipant>>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Snapshot participant identifier is duplicated.",
                        "ParticipantId='" + participantId + "'."));
                }

                ordered[index] = new OrderedParticipant(captureOrder, participantId, participant);
            }

            Array.Sort(ordered, static (left, right) =>
            {
                int orderComparison = left.CaptureOrder.CompareTo(right.CaptureOrder);
                return orderComparison != 0
                    ? orderComparison
                    : string.CompareOrdinal(left.ParticipantId, right.ParticipantId);
            });

            ISnapshotParticipant[] sorted = new ISnapshotParticipant[ordered.Length];
            for (int index = 0; index < ordered.Length; index++)
            {
                sorted[index] = ordered[index].Participant;
            }

            return Result<IReadOnlyList<ISnapshotParticipant>>.Success(Array.AsReadOnly(sorted));
        }

        private static int CompareChunks(SnapshotChunk left, SnapshotChunk right)
        {
            int schemaComparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
            if (schemaComparison != 0)
            {
                return schemaComparison;
            }

            int ownerComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
            if (ownerComparison != 0)
            {
                return ownerComparison;
            }

            return string.CompareOrdinal(left.ChunkId.Value, right.ChunkId.Value);
        }

        private static string FormatContext(SnapshotContext context)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"World={context.WorldId.High:x16}:{context.WorldId.Low:x16}, Tick={context.CompletedTick}, Generation={context.SnapshotGeneration}");
        }

        private static Result<SnapshotManifest> Failure(ErrorCode code, string message, string? detail = null)
        {
            return Result<SnapshotManifest>.Failure(new GsrError(code, message, detail));
        }

        private readonly record struct ChunkIdentity(SnapshotChunkId ChunkId, SchemaId Schema, string OwnerModuleId);

        private readonly record struct OrderedParticipant(
            int CaptureOrder,
            string ParticipantId,
            ISnapshotParticipant Participant);
    }
}
