using Gsr.Abstractions.Identity;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Targets;

/// <summary>
/// Outcome of one registry target resolution. <see cref="Snapshot"/> is the canonical, deduplicated, sorted,
/// truncated target set; <see cref="Diagnostics"/> carries deterministic non-error warnings such as missing
/// target drops and truncation. Resolution failures are returned as failed results instead.
/// </summary>
public sealed record TargetResolution(TargetSnapshot Snapshot, IReadOnlyList<RuleDiagnostic> Diagnostics)
{
    /// <summary>Diagnostic code emitted when resolved targets exceeded the effective MaxTargets limit.</summary>
    public const string TruncatedDiagnosticCode = "TARGET_TRUNCATED";

    /// <summary>Diagnostic code emitted when a missing or non-alive target was ignored by MissingPolicy.</summary>
    public const string MissingTargetDiagnosticCode = "TARGET_MISSING";

    private static readonly IReadOnlyList<RuleDiagnostic> EmptyDiagnostics =
        Array.AsReadOnly(Array.Empty<RuleDiagnostic>());

    private readonly IReadOnlyList<RuleDiagnostic>? _diagnostics = CopyDiagnostics(Diagnostics);

    public IReadOnlyList<RuleDiagnostic> Diagnostics
    {
        get => _diagnostics!;
        init => _diagnostics = CopyDiagnostics(value);
    }

    /// <summary>True when a deterministic truncation warning is present.</summary>
    public bool WasTruncated
    {
        get
        {
            if (_diagnostics is null)
            {
                return false;
            }

            for (int index = 0; index < _diagnostics.Count; index++)
            {
                RuleDiagnostic diagnostic = _diagnostics[index];
                if (!diagnostic.IsError &&
                    string.Equals(diagnostic.Code, TruncatedDiagnosticCode, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public bool Equals(TargetResolution? other)
    {
        return other is not null &&
            Equals(Snapshot, other.Snapshot) &&
            RuleDiagnosticListEquals(_diagnostics, other._diagnostics);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Snapshot);
        hash.Add(DiagnosticListHashCode(_diagnostics));
        return hash.ToHashCode();
    }

    private static IReadOnlyList<RuleDiagnostic> CopyDiagnostics(IReadOnlyList<RuleDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return null!;
        }

        if (diagnostics.Count == 0)
        {
            return EmptyDiagnostics;
        }

        RuleDiagnostic[] copy = new RuleDiagnostic[diagnostics.Count];
        for (int index = 0; index < diagnostics.Count; index++)
        {
            copy[index] = diagnostics[index];
        }

        return Array.AsReadOnly(copy);
    }

    private static bool RuleDiagnosticListEquals(
        IReadOnlyList<RuleDiagnostic>? left,
        IReadOnlyList<RuleDiagnostic>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (!Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static int DiagnosticListHashCode(IReadOnlyList<RuleDiagnostic>? diagnostics)
    {
        if (diagnostics is null)
        {
            return 0;
        }

        HashCode hash = new();
        for (int index = 0; index < diagnostics.Count; index++)
        {
            hash.Add(diagnostics[index]);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Canonical target ordering: StableId ascending first, then ordinal ObjectKindId, then WorldId. The total
/// order is unique per distinct ObjectRef and never depends on resolver return order, hash codes, or culture.
/// </summary>
internal static class TargetRefOrder
{
    public static int CompareCanonical(ObjectRef left, ObjectRef right)
    {
        int idComparison = left.Id.CompareTo(right.Id);
        if (idComparison != 0)
        {
            return idComparison;
        }

        int kindComparison = string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
        return kindComparison != 0
            ? kindComparison
            : left.World.CompareTo(right.World);
    }
}
