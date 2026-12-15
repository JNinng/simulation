using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Runtime.Worlds;

namespace Gsr.Persistence.Runtime;

/// <summary>
/// Ordered phases of the staging-world restore pipeline. Values are stable and describe the phase whose
/// validation or execution is in progress; <see cref="Failed"/> is the terminal outcome for any rejected restore.
/// </summary>
public enum RestorePhase : byte
{
    Validate = 0,
    Migrate = 1,
    StagingCreate = 2,
    PhaseA = 3,
    PhaseB = 4,
    ValidateActivated = 5,
    Activated = 6,
    Failed = 7,
}

/// <summary>
/// Policy applied when a restored reference cannot be resolved. <see cref="Reject"/> fails the restore;
/// <see cref="AllowWithDiagnostic"/> keeps the missing reference as a diagnostic; <see cref="DropReference"/>
/// removes the dangling reference and records the same diagnostic category.
/// </summary>
public enum MissingReferencePolicy : byte
{
    Reject = 1,
    AllowWithDiagnostic = 2,
    DropReference = 3,
}

/// <summary>Strongly typed record of a reference that could not be resolved during Phase B.</summary>
public sealed record RestoreMissingReference(
    ObjectRef? Reference,
    DefinitionRef? Definition,
    MissingReferencePolicy Policy,
    string? Detail = null);

/// <summary>Runtime-owned resource classes checked for orphan ownership during restore.</summary>
public enum RestoreOrphanKind : byte
{
    Timer = 1,
    OwnedResource = 2,
    OwnerReference = 3,
    Workflow = 4,
}

/// <summary>
/// Explicit disposition for an orphan finding. <see cref="Reject"/> fails the restore; the other values record a
/// diagnostic and permit activation under the declared policy.
/// </summary>
public enum RestoreOrphanPolicy : byte
{
    Remove = 1,
    TransferToWorld = 2,
    Keep = 3,
    Reject = 4,
}

/// <summary>Strongly typed orphan timer, owned resource, owner reference, or workflow finding.</summary>
public sealed record RestoreOrphanFinding(
    RestoreOrphanKind Kind,
    RestoreOrphanPolicy Policy,
    ObjectRef? Owner,
    StableId? ResourceId,
    string? Detail = null);

/// <summary>
/// Typed integrity check result collected during Phase B. Missing references and orphan findings with a
/// rejecting policy fail the restore; allowed findings are surfaced on the restore report.
/// </summary>
public sealed record RestoreIntegrityReport(
    IReadOnlyList<RestoreMissingReference> MissingReferences,
    IReadOnlyList<RestoreOrphanFinding> Orphans);

/// <summary>Non-fatal diagnostic surfaced on a restore report.</summary>
public sealed record RestoreDiagnostic(
    RestorePhase Phase,
    ErrorCode Code,
    string Message,
    string? Detail = null);

/// <summary>Structured failure location and error for a rejected restore.</summary>
public sealed record RestoreFailure(
    RestorePhase Phase,
    GsrError Error,
    string? ParticipantId,
    SnapshotChunkId? ChunkId,
    SchemaId? Schema);

/// <summary>
/// Strongly typed report of one restore attempt. On success <see cref="Phase"/> is
/// <see cref="RestorePhase.Activated"/>, <see cref="Failure"/> is null, and <see cref="World"/> is the activated
/// world. On failure <see cref="Phase"/> is <see cref="RestorePhase.Failed"/>, <see cref="Failure"/> identifies
/// the failing phase and location, and <see cref="World"/> is null.
/// </summary>
public sealed record WorldRestoreReport(
    WorldId WorldId,
    RestorePhase Phase,
    bool Succeeded,
    RestoreFailure? Failure,
    IReadOnlyList<RestoreDiagnostic> Diagnostics,
    IReadOnlyList<OpaqueRecord> OpaqueRecords,
    IReadOnlyList<RestoreMissingReference> MissingReferences,
    IReadOnlyList<RestoreOrphanFinding> OrphanFindings,
    string? PostMigrationAggregateChecksum,
    ISimulationWorld? World);
