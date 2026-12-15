using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Spatial.Contracts;

/// <summary>
/// Supported Euclidean spatial dimensions for the first spatial contract version.
/// </summary>
public enum SpatialDimension : byte
{
    Two = 2,
    Three = 3,
}

/// <summary>
/// Stable, namespaced spatial frame identifier. Validation requires a canonical identifier made of ASCII letters,
/// digits, '.', '_' or '-', with length 1 to 128. All ordering uses ordinal string comparison.
/// </summary>
public readonly record struct SpatialFrameId(string Value) : IComparable<SpatialFrameId>
{
    public bool IsValid => SpatialContractValidation.IsValidIdentifier(Value);

    public int CompareTo(SpatialFrameId other) => string.CompareOrdinal(Value, other.Value);

    public static Result<SpatialFrameId> Create(string? value)
    {
        if (!SpatialContractValidation.IsValidIdentifier(value))
        {
            return Result<SpatialFrameId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrameId,
                $"SpatialFrameId: '{value}'."));
        }

        return Result<SpatialFrameId>.Success(new SpatialFrameId(value!));
    }
}

/// <summary>
/// Integer quantized position in a <see cref="SpatialFrame"/>. Coordinates are compared only inside one frame;
/// 2D frames require <see cref="Z"/> to be zero.
/// </summary>
public readonly record struct SpatialCoordinate(long X, long Y, long Z);

/// <summary>
/// Immutable declaration of a coordinate system: dimension, unit, axis convention and quantization scale.
/// Coordinates and radius queries use the frame's quantized integer units. Frame declarations are never compared
/// across frames or converted between incompatible units.
/// </summary>
public sealed record SpatialFrame(
    SpatialFrameId Id,
    SpatialDimension Dimension,
    string UnitId,
    string AxisConvention,
    long QuantizationScale)
{
    /// <summary>
    /// Validates required frame metadata. Expected rejections are returned as failed results with an explicit
    /// <see cref="ErrorCode"/> and never mutate external state.
    /// </summary>
    public Result<Unit> Validate()
    {
        if (!Id.IsValid)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrameId,
                $"SpatialFrameId: '{Id.Value}'."));
        }

        if (Dimension is not (SpatialDimension.Two or SpatialDimension.Three))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrame,
                $"Spatial frame '{Id.Value}' has undefined dimension value {(byte)Dimension}."));
        }

        if (!SpatialContractValidation.IsValidMetadataText(UnitId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrame,
                $"Spatial frame '{Id.Value}' has an empty or invalid UnitId."));
        }

        if (!SpatialContractValidation.IsValidMetadataText(AxisConvention))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrame,
                $"Spatial frame '{Id.Value}' has an empty or invalid AxisConvention."));
        }

        if (QuantizationScale <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrame,
                $"Spatial frame '{Id.Value}' QuantizationScale must be positive, got {QuantizationScale}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>
/// Location of one object in a registered <see cref="SpatialFrame"/>. Anchors are index data only; the authoritative
/// object state remains owned by its domain.
/// </summary>
public sealed record SpatialAnchor(SpatialFrameId Frame, SpatialCoordinate Coordinate);

/// <summary>
/// Radius query over one spatial frame. <see cref="RadiusQuantized"/> is a non-negative quantized radius in the
/// frame's integer units; <see cref="MaxResults"/> must be positive and within the provider budget.
/// </summary>
public sealed record SpatialQuery(
    SpatialFrameId Frame,
    SpatialCoordinate Center,
    long RadiusQuantized,
    ObjectKindId TargetKind,
    int MaxResults);

/// <summary>
/// One candidate target returned by a spatial query, with its quantized squared distance from the query center.
/// </summary>
public sealed record SpatialCandidate(ObjectRef Target, UInt128 DistanceSquaredQuantized);

/// <summary>Stable diagnostic reason identifiers used in <see cref="GsrError.Message"/>.</summary>
public static class SpatialErrorReasons
{
    public const string InvalidFrameId = "InvalidFrameId";
    public const string InvalidFrame = "InvalidFrame";
    public const string FrameAlreadyRegistered = "FrameAlreadyRegistered";
    public const string FrameNotRegistered = "FrameNotRegistered";
    public const string InvalidTarget = "InvalidTarget";
    public const string WorldMismatch = "WorldMismatch";
    public const string InvalidAnchor = "InvalidAnchor";
    public const string InvalidCoordinate = "InvalidCoordinate";
    public const string InvalidTargetKind = "InvalidTargetKind";
    public const string TargetKindNotAllowed = "TargetKindNotAllowed";
    public const string InvalidRadius = "InvalidRadius";
    public const string InvalidMaxResults = "InvalidMaxResults";
    public const string MaxResultsExceeded = "MaxResultsExceeded";
    public const string DistanceOverflow = "DistanceOverflow";
    public const string AnchorNotFound = "AnchorNotFound";
    public const string TargetPolicyMismatch = "TargetPolicyMismatch";
    public const string TargetPolicyInvalidState = "TargetPolicyInvalidState";
    public const string SnapshotInvalid = "SnapshotInvalid";
    public const string SnapshotSchemaMismatch = "SnapshotSchemaMismatch";
    public const string IndexInconsistency = "IndexInconsistency";
}

internal static class SpatialContractValidation
{
    private const int MaxIdentifierLength = 128;
    private const int MaxMetadataLength = 128;

    internal static bool IsValidIdentifier(string? value)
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
}
