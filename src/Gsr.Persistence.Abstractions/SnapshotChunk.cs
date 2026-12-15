using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Persistence.Contracts;

/// <summary>
/// Stable identifier of one snapshot chunk inside a snapshot manifest.
/// </summary>
public readonly record struct SnapshotChunkId(string Value);

/// <summary>
/// Coherent snapshot boundary identity. Every chunk captured for a snapshot shares the same world,
/// completed tick, snapshot generation, runtime version, and content set hash.
/// </summary>
public sealed record SnapshotContext(WorldId WorldId, long CompletedTick,
    long SnapshotGeneration, string RuntimeVersion, string ContentSetHash);

/// <summary>
/// Explicit, schema-versioned snapshot payload produced by one participant. The payload is an opaque
/// schema-versioned byte buffer; runtime-only values such as handles are never part of a chunk.
/// </summary>
public sealed record SnapshotChunk(SnapshotChunkId ChunkId, SchemaId Schema,
    int SchemaVersion, string OwnerModuleId, bool Required,
    ReadOnlyMemory<byte> Payload, string Checksum);

/// <summary>
/// Validates snapshot contracts before capture or restore proceeds. Expected rejections return failed
/// results with explicit error codes; exceptions are reserved for programming errors.
/// </summary>
public static class SnapshotContractValidator
{
    public static Result<Unit> ValidateContext(SnapshotContext context)
    {
        if (context is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Snapshot context is null."));
        }

        if (context.WorldId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot context world identifier is empty."));
        }

        if (context.CompletedTick < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot context completed tick must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"CompletedTick={context.CompletedTick}.")));
        }

        if (context.SnapshotGeneration < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot context snapshot generation must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"SnapshotGeneration={context.SnapshotGeneration}.")));
        }

        if (string.IsNullOrWhiteSpace(context.RuntimeVersion))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot context runtime version is empty."));
        }

        if (string.IsNullOrWhiteSpace(context.ContentSetHash))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot context content set hash is empty."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<Unit> ValidateChunk(SnapshotChunk chunk)
    {
        if (chunk is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Snapshot chunk is null."));
        }

        if (string.IsNullOrWhiteSpace(chunk.ChunkId.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot chunk identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(chunk.Schema.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot chunk schema identifier is empty.",
                "ChunkId='" + chunk.ChunkId.Value + "'."));
        }

        if (chunk.SchemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot chunk schema version must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ChunkId='{chunk.ChunkId.Value}', SchemaVersion={chunk.SchemaVersion}.")));
        }

        if (string.IsNullOrWhiteSpace(chunk.OwnerModuleId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot chunk owner module identifier is empty.",
                "ChunkId='" + chunk.ChunkId.Value + "'."));
        }

        if (chunk.Payload.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot chunk payload is empty.",
                "ChunkId='" + chunk.ChunkId.Value + "'."));
        }

        if (string.IsNullOrWhiteSpace(chunk.Checksum))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot chunk checksum is empty.",
                "ChunkId='" + chunk.ChunkId.Value + "'."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<Unit> ValidateChunks(IReadOnlyList<SnapshotChunk> chunks)
    {
        if (chunks is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Snapshot chunk list is null."));
        }

        HashSet<SnapshotChunkId> chunkIds = new();
        HashSet<SchemaId> schemas = new();
        for (int index = 0; index < chunks.Count; index++)
        {
            SnapshotChunk chunk = chunks[index];
            if (chunk is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Snapshot chunk list contains a null chunk.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            Result<Unit> chunkResult = ValidateChunk(chunk);
            if (!chunkResult.IsSuccess)
            {
                return chunkResult;
            }

            if (!chunkIds.Add(chunk.ChunkId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Snapshot chunk identifier is duplicated.",
                    "ChunkId='" + chunk.ChunkId.Value + "'."));
            }

            if (!schemas.Add(chunk.Schema))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Snapshot schema identifier is duplicated across chunks.",
                    "Schema='" + chunk.Schema.Value + "', ChunkId='" + chunk.ChunkId.Value + "'."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<Unit> ValidateChunks(
        IReadOnlyList<SnapshotChunk> chunks,
        IReadOnlyList<SchemaId> requiredSchemas)
    {
        if (chunks is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Snapshot chunk list is null."));
        }

        if (requiredSchemas is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Required schema list is null."));
        }

        Result<Unit> chunksResult = ValidateChunks(chunks);
        if (!chunksResult.IsSuccess)
        {
            return chunksResult;
        }

        HashSet<SchemaId> required = new();
        for (int index = 0; index < requiredSchemas.Count; index++)
        {
            SchemaId schema = requiredSchemas[index];
            if (string.IsNullOrWhiteSpace(schema.Value))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Required snapshot schema identifier is empty.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!required.Add(schema))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Required snapshot schema list contains a duplicate schema.",
                    "Schema='" + schema.Value + "'."));
            }
        }

        foreach (SchemaId requiredSchema in requiredSchemas)
        {
            bool found = false;
            for (int index = 0; index < chunks.Count; index++)
            {
                SnapshotChunk chunk = chunks[index];
                if (chunk.Schema != requiredSchema)
                {
                    continue;
                }

                found = true;
                if (!chunk.Required)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Required snapshot chunk is not marked required.",
                        "Schema='" + requiredSchema.Value + "', ChunkId='" + chunk.ChunkId.Value + "'."));
                }

                break;
            }

            if (!found)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Required snapshot chunk is missing.",
                    "Schema='" + requiredSchema.Value + "'."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }
}
