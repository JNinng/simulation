using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Spatial.Contracts;

/// <summary>
/// Read-only spatial candidate query service (API-SPAT-001). Implementations return stable candidate snapshots and
/// never perform collision, line-of-sight or navigation resolution.
/// </summary>
public interface ISpatialQueryService
{
    Result<IReadOnlyList<SpatialCandidate>> QueryRadius(in SpatialQuery query);

    Result<SpatialAnchor> GetAnchor(ObjectRef target);
}

/// <summary>Liveness state reported by an injected spatial target policy.</summary>
public enum SpatialTargetState : byte
{
    Alive = 1,
    Missing = 2,
    Stale = 3,
}

/// <summary>Validated target identity and liveness state returned by <see cref="ISpatialTargetPolicy"/>.</summary>
public readonly record struct SpatialTargetStatus(ObjectRef Target, SpatialTargetState State);

/// <summary>
/// Optional port used by spatial providers to filter indexed targets whose authoritative object is missing or stale
/// without creating a compile-time dependency on the runtime object registry. When no policy is injected, queries
/// consider every anchor stored in the index.
/// </summary>
public interface ISpatialTargetPolicy
{
    Result<SpatialTargetStatus> ValidateTarget(ObjectRef target);
}

/// <summary>Schema identity and version for <see cref="SpatialIndexSnapshot"/>.</summary>
public static class SpatialIndexSnapshotContract
{
    public const string SchemaIdValue = "gsr.spatial.index.snapshot";
    public const int SchemaVersion = 1;

    public static SchemaId Schema => new(SchemaIdValue);
}

/// <summary>Explicit persisted snapshot entry mapping one object reference to its anchor.</summary>
public sealed record SpatialAnchorSnapshot(ObjectRef Target, SpatialAnchor Anchor);

/// <summary>
/// Explicit persisted snapshot of a spatial index: world identity, registered frames and anchors ordered
/// deterministically by frame identifier and target identity. Only logical identifiers and quantized coordinates are
/// stored; runtime handles, threads, delegates and provider indexes are never persisted and are rebuilt on restore.
/// </summary>
public sealed record SpatialIndexSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    WorldId World,
    IReadOnlyList<SpatialFrame> Frames,
    IReadOnlyList<SpatialAnchorSnapshot> Anchors);
