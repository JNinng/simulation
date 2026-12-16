using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Persistence.Contracts;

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
