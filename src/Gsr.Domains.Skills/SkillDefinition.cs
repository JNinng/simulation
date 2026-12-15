using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;

namespace Gsr.Domains.Skills.Contracts;

/// <summary>Persistence-stable target snapshot policy. Values are never renumbered.</summary>
public enum SkillTargetSnapshotPolicy : byte
{
    /// <summary>Snapshot targets at request time preserving the caller-supplied order.</summary>
    RequestOrder = 1,

    /// <summary>Snapshot targets at request time sorted deterministically by stable identity.</summary>
    StableIdSorted = 2,
}

/// <summary>Persistence-stable policy applied when the caster is reported destroyed or missing.</summary>
public enum SkillOwnerLostPolicy : byte
{
    /// <summary>Transition the cast to Interrupted and release any uncommitted reservations.</summary>
    Interrupt = 1,

    /// <summary>Transition the cast to Failed and release any uncommitted reservations.</summary>
    Failed = 2,
}

/// <summary>Canonical identifier of a resource kind consumed by a skill cast.</summary>
public readonly record struct SkillResourceKindId(string Value) : IComparable<SkillResourceKindId>
{
    /// <summary>True when <see cref="Value"/> is a canonical non-empty identifier.</summary>
    public bool IsValid => SkillCastValidation.IsValidIdentifier(Value);

    public int CompareTo(SkillResourceKindId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>
/// Phase durations of a skill cast bound to one explicit time domain. Zero duration explicitly skips the phase.
/// All three durations must use the same valid time domain and non-negative units; validation happens at definition
/// registration and definition canonicalization.
/// </summary>
public readonly record struct SkillCastTiming(
    TimeDuration Windup,
    TimeDuration Channeling,
    TimeDuration Recovery);

/// <summary>
/// One resource cost declared by a skill definition. Amounts use Q32.32 and must be positive. Reserve, commit, and
/// release idempotency keys are deterministically derived from the derived cast identifier, resource kind, amount
/// raw value, and operation name using SHA-256 lowercase hex; no runtime randomness or wall clock participates.
/// </summary>
public sealed record SkillResourceCost(
    SkillResourceKindId ResourceKind,
    Fixed64 Amount);

/// <summary>
/// Typed release consequence emitted with <c>CastReleased</c>. <see cref="ConsequenceKindId"/> names the
/// integration-level consequence handler; <see cref="Payload"/> is schema-versioned opaque data that is defensively
/// copied on construction and <c>with</c> mutation.
/// </summary>
public sealed record SkillReleaseConsequence(
    string ConsequenceKindId,
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    ReadOnlyMemory<byte> Payload)
{
    private readonly ReadOnlyMemory<byte> _payload = SkillCastValidation.CopyPayload(Payload);

    /// <summary>Defensive copy of the schema-versioned release consequence payload.</summary>
    public ReadOnlyMemory<byte> Payload
    {
        get => _payload;
        init => _payload = SkillCastValidation.CopyPayload(value);
    }

    public bool Equals(SkillReleaseConsequence? other)
    {
        return other is not null &&
            string.Equals(ConsequenceKindId, other.ConsequenceKindId, StringComparison.Ordinal) &&
            PayloadSchema == other.PayloadSchema &&
            PayloadSchemaVersion == other.PayloadSchemaVersion &&
            _payload.Span.SequenceEqual(other._payload.Span);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ConsequenceKindId, StringComparer.Ordinal);
        hash.Add(PayloadSchema);
        hash.Add(PayloadSchemaVersion);
        hash.Add(_payload.Length);
        foreach (byte value in _payload.Span)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable, versioned skill definition. <see cref="Definition"/> pins identifier, semantic version, and content
/// hash. <see cref="ResourceCosts"/> is stored in canonical ordinal order of
/// <see cref="SkillResourceCost.ResourceKind"/> with duplicate resource kinds rejected at registration.
/// <see cref="ReleaseConsequence"/> describes the typed consequence emitted at the release commit point.
/// <see cref="StateSchema"/> and <see cref="StateSchemaVersion"/> must match the supported cast state payload schema.
/// </summary>
public sealed record SkillDefinition(
    DefinitionRef Definition,
    SkillCastTiming Timing,
    SkillTargetSnapshotPolicy TargetSnapshotPolicy,
    bool AllowEmptyTargets,
    SkillOwnerLostPolicy OwnerLostPolicy,
    IReadOnlyList<SkillResourceCost> ResourceCosts,
    SkillReleaseConsequence ReleaseConsequence,
    SchemaId StateSchema,
    int StateSchemaVersion)
{
    private readonly IReadOnlyList<SkillResourceCost> _resourceCosts =
        SkillCastValidation.CopyCosts(ResourceCosts);

    /// <summary>Defensive, immutable list of resource costs in canonical resource kind order.</summary>
    public IReadOnlyList<SkillResourceCost> ResourceCosts
    {
        get => _resourceCosts;
        init => _resourceCosts = SkillCastValidation.CopyCosts(value);
    }

    public bool Equals(SkillDefinition? other)
    {
        return other is not null &&
            Definition == other.Definition &&
            Timing == other.Timing &&
            TargetSnapshotPolicy == other.TargetSnapshotPolicy &&
            AllowEmptyTargets == other.AllowEmptyTargets &&
            OwnerLostPolicy == other.OwnerLostPolicy &&
            Equals(ReleaseConsequence, other.ReleaseConsequence) &&
            StateSchema == other.StateSchema &&
            StateSchemaVersion == other.StateSchemaVersion &&
            SkillCastValidation.CostsEqual(_resourceCosts, other._resourceCosts);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Definition);
        hash.Add(Timing);
        hash.Add(TargetSnapshotPolicy);
        hash.Add(AllowEmptyTargets);
        hash.Add(OwnerLostPolicy);
        hash.Add(ReleaseConsequence);
        hash.Add(StateSchema);
        hash.Add(StateSchemaVersion);
        hash.Add(_resourceCosts.Count);
        foreach (SkillResourceCost cost in _resourceCosts)
        {
            hash.Add(cost.ResourceKind);
            hash.Add(cost.Amount.Raw);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Read-only lookup contract for versioned skill definitions.</summary>
public interface ISkillDefinitionProvider
{
    /// <summary>Returns the immutable definition matching the exact identifier, version, and content hash.</summary>
    Result<SkillDefinition> Get(DefinitionRef reference);

    /// <summary>Returns all registered definitions in canonical deterministic order.</summary>
    IReadOnlyList<SkillDefinition> Enumerate();
}

/// <summary>
/// Thread-safe registry of immutable skill definitions. Registration validates the complete definition, canonicalizes
/// resource cost order, rejects conflicting duplicate identities, and stores defensive immutable copies. Lookups
/// require the exact version and content hash; a known identifier with a mismatched version or hash fails with
/// <see cref="ErrorCode.ValidationFailed"/>.
/// </summary>
public sealed class SkillDefinitionRegistry : ISkillDefinitionProvider
{
    private readonly object _sync = new();
    private readonly Dictionary<DefinitionRef, SkillDefinition> _byReference = new();
    private readonly Dictionary<DefinitionId, List<DefinitionRef>> _referencesById = new();

    /// <summary>Registers one definition. Identical content re-registration is idempotent; conflicts fail.</summary>
    public Result<Unit> Register(SkillDefinition? definition)
    {
        Result<SkillDefinition> canonicalResult = SkillDefinitionValidation.Canonicalize(definition);
        if (!canonicalResult.IsSuccess)
        {
            return Result<Unit>.Failure(canonicalResult.Error);
        }

        SkillDefinition canonical = canonicalResult.Value;
        lock (_sync)
        {
            if (_byReference.TryGetValue(canonical.Definition, out SkillDefinition? existing))
            {
                if (existing.Equals(canonical))
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill definition reference is already registered with different content.",
                    SkillCastValidation.FormatDefinitionRef(canonical.Definition)));
            }

            if (_referencesById.TryGetValue(canonical.Definition.Id, out List<DefinitionRef>? references))
            {
                for (int index = 0; index < references.Count; index++)
                {
                    DefinitionRef reference = references[index];
                    if (reference.Version == canonical.Definition.Version)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.DuplicateIdentity,
                            "Skill definition version is already registered with a different content hash.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"{SkillCastValidation.FormatDefinitionRef(canonical.Definition)}; RegisteredHash='{reference.ContentHash}'.")));
                    }
                }

                references.Add(canonical.Definition);
            }
            else
            {
                List<DefinitionRef> created = new() { canonical.Definition };
                _referencesById.Add(canonical.Definition.Id, created);
            }

            _byReference.Add(canonical.Definition, canonical);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<SkillDefinition> Get(DefinitionRef reference)
    {
        Result<Unit> referenceResult = SkillCastValidation.ValidateDefinitionRef(reference, "skill definition");
        if (!referenceResult.IsSuccess)
        {
            return Result<SkillDefinition>.Failure(referenceResult.Error);
        }

        lock (_sync)
        {
            if (_byReference.TryGetValue(reference, out SkillDefinition? definition))
            {
                return Result<SkillDefinition>.Success(SkillDefinitionValidation.CopyDefinition(definition));
            }

            if (_referencesById.ContainsKey(reference.Id))
            {
                return Result<SkillDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill definition reference version or content hash does not match the registered definition.",
                    SkillCastValidation.FormatDefinitionRef(reference)));
            }
        }

        return Result<SkillDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Skill definition is not registered.",
            SkillCastValidation.FormatDefinitionRef(reference)));
    }

    public IReadOnlyList<SkillDefinition> Enumerate()
    {
        lock (_sync)
        {
            SkillDefinition[] definitions = new SkillDefinition[_byReference.Count];
            int index = 0;
            foreach (SkillDefinition definition in _byReference.Values)
            {
                definitions[index++] = SkillDefinitionValidation.CopyDefinition(definition);
            }

            Array.Sort(definitions, static (left, right) =>
                SkillCastValidation.CompareDefinitionRefs(left.Definition, right.Definition));
            return Array.AsReadOnly(definitions);
        }
    }
}

internal static class SkillDefinitionValidation
{
    public static Result<SkillDefinition> Canonicalize(SkillDefinition? definition)
    {
        if (definition is null)
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Skill definition is null."));
        }

        Result<Unit> referenceResult =
            SkillCastValidation.ValidateDefinitionRef(definition.Definition, "skill definition");
        if (!referenceResult.IsSuccess)
        {
            return Result<SkillDefinition>.Failure(referenceResult.Error);
        }

        Result<Unit> timingResult = ValidateTiming(definition.Timing);
        if (!timingResult.IsSuccess)
        {
            return Result<SkillDefinition>.Failure(timingResult.Error);
        }

        if (definition.TargetSnapshotPolicy is not (SkillTargetSnapshotPolicy.RequestOrder
            or SkillTargetSnapshotPolicy.StableIdSorted))
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill target snapshot policy is not defined.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition.Definition)}; " +
                    $"Policy={(byte)definition.TargetSnapshotPolicy}.")));
        }

        if (definition.OwnerLostPolicy is not (SkillOwnerLostPolicy.Interrupt or SkillOwnerLostPolicy.Failed))
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill owner lost policy is not defined.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition.Definition)}; " +
                    $"Policy={(byte)definition.OwnerLostPolicy}.")));
        }

        Result<IReadOnlyList<SkillResourceCost>> costsResult =
            CanonicalizeCosts(definition.Definition, definition.ResourceCosts);
        if (!costsResult.IsSuccess)
        {
            return Result<SkillDefinition>.Failure(costsResult.Error);
        }

        if (definition.ReleaseConsequence is null)
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill release consequence is null.",
                SkillCastValidation.FormatDefinitionRef(definition.Definition)));
        }

        Result<Unit> consequenceResult = ValidateReleaseConsequence(
            definition.Definition,
            definition.ReleaseConsequence);
        if (!consequenceResult.IsSuccess)
        {
            return Result<SkillDefinition>.Failure(consequenceResult.Error);
        }

        if (definition.StateSchema != SkillCastSchemas.StateSchema)
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill definition declares an unsupported state payload schema.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition.Definition)}; " +
                    $"StateSchema='{definition.StateSchema.Value}'.")));
        }

        if (definition.StateSchemaVersion != SkillCastSchemas.StateSchemaVersion)
        {
            return Result<SkillDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill definition declares an unsupported state payload schema version.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition.Definition)}; " +
                    $"StateSchemaVersion={definition.StateSchemaVersion}.")));
        }

        SkillDefinition canonical = definition with
        {
            ResourceCosts = costsResult.Value,
            ReleaseConsequence = definition.ReleaseConsequence with
            {
                Payload = definition.ReleaseConsequence.Payload,
            },
        };
        return Result<SkillDefinition>.Success(canonical);
    }

    public static SkillDefinition CopyDefinition(SkillDefinition definition)
    {
        return definition with
        {
            ResourceCosts = definition.ResourceCosts,
            ReleaseConsequence = definition.ReleaseConsequence with
            {
                Payload = definition.ReleaseConsequence.Payload,
            },
        };
    }

    private static Result<Unit> ValidateTiming(SkillCastTiming timing)
    {
        Result<Unit> windupResult = SkillCastValidation.ValidateDuration(timing.Windup, "windup");
        if (!windupResult.IsSuccess)
        {
            return windupResult;
        }

        Result<Unit> channelingResult = SkillCastValidation.ValidateDuration(timing.Channeling, "channeling");
        if (!channelingResult.IsSuccess)
        {
            return channelingResult;
        }

        Result<Unit> recoveryResult = SkillCastValidation.ValidateDuration(timing.Recovery, "recovery");
        if (!recoveryResult.IsSuccess)
        {
            return recoveryResult;
        }

        if (timing.Windup.Domain != timing.Channeling.Domain ||
            timing.Windup.Domain != timing.Recovery.Domain)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill cast phase durations must share one time domain.",
                $"WindupDomain='{timing.Windup.Domain.Value}'; " +
                $"ChannelingDomain='{timing.Channeling.Domain.Value}'; " +
                $"RecoveryDomain='{timing.Recovery.Domain.Value}'."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<IReadOnlyList<SkillResourceCost>> CanonicalizeCosts(
        DefinitionRef definition,
        IReadOnlyList<SkillResourceCost>? costs)
    {
        if (costs is null)
        {
            return Result<IReadOnlyList<SkillResourceCost>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill resource cost list is null.",
                SkillCastValidation.FormatDefinitionRef(definition)));
        }

        SkillResourceCost[] copy = new SkillResourceCost[costs.Count];
        HashSet<SkillResourceKindId> seen = new();
        for (int index = 0; index < costs.Count; index++)
        {
            SkillResourceCost? cost = costs[index];
            if (cost is null)
            {
                return Result<IReadOnlyList<SkillResourceCost>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill resource cost list contains a null entry.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; Index={index}.")));
            }

            if (!cost.ResourceKind.IsValid)
            {
                return Result<IReadOnlyList<SkillResourceCost>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill resource cost kind identifier is invalid.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; " +
                        $"ResourceKind='{cost.ResourceKind.Value}'.")));
            }

            if (cost.Amount.Raw <= 0)
            {
                return Result<IReadOnlyList<SkillResourceCost>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Skill resource cost amount must be positive.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; " +
                        $"ResourceKind='{cost.ResourceKind.Value}'; AmountRaw={cost.Amount.Raw}.")));
            }

            if (!seen.Add(cost.ResourceKind))
            {
                return Result<IReadOnlyList<SkillResourceCost>>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Skill resource cost kind is duplicated within the definition.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; " +
                        $"ResourceKind='{cost.ResourceKind.Value}'.")));
            }

            copy[index] = cost;
        }

        Array.Sort(copy, static (left, right) => left.ResourceKind.CompareTo(right.ResourceKind));
        return Result<IReadOnlyList<SkillResourceCost>>.Success(Array.AsReadOnly(copy));
    }

    private static Result<Unit> ValidateReleaseConsequence(
        DefinitionRef definition,
        SkillReleaseConsequence consequence)
    {
        if (!SkillCastValidation.IsValidIdentifier(consequence.ConsequenceKindId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill release consequence kind identifier is invalid.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; " +
                    $"ConsequenceKindId='{consequence.ConsequenceKindId}'.")));
        }

        if (!SkillCastValidation.IsValidSchemaId(consequence.PayloadSchema))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill release consequence payload schema identifier is invalid.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; " +
                    $"PayloadSchema='{consequence.PayloadSchema.Value}'.")));
        }

        if (consequence.PayloadSchemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Skill release consequence payload schema version must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={SkillCastValidation.FormatDefinitionRef(definition)}; " +
                    $"PayloadSchemaVersion={consequence.PayloadSchemaVersion}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

internal static class SkillCastValidation
{
    public const int MaxIdentifierLength = 128;
    public const int MaxContentHashLength = 512;
    public const int MaxSchemaIdLength = 256;
    public const int MaxReasonLength = 512;

    public static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        for (int index = 0; index < value.Length; index++)
        {
            char character = value[index];
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidDomainId(TimeDomainId domain)
    {
        if (string.IsNullOrWhiteSpace(domain.Value))
        {
            return false;
        }

        if (!string.Equals(domain.Value, domain.Value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        for (int index = 0; index < domain.Value.Length; index++)
        {
            char character = domain.Value[index];
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidSchemaId(SchemaId schema)
    {
        if (string.IsNullOrWhiteSpace(schema.Value) || schema.Value.Length > MaxSchemaIdLength)
        {
            return false;
        }

        if (!string.Equals(schema.Value, schema.Value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        for (int index = 0; index < schema.Value.Length; index++)
        {
            char character = schema.Value[index];
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidObjectRef(ObjectRef value)
    {
        return !value.World.IsEmpty &&
            !value.Id.IsEmpty &&
            !string.IsNullOrWhiteSpace(value.Kind.Value) &&
            string.Equals(value.Kind.Value, value.Kind.Value.Trim(), StringComparison.Ordinal);
    }

    public static Result<Unit> ValidateDefinitionRef(DefinitionRef reference, string fieldName)
    {
        Result<DefinitionId> idResult = DefinitionId.Create(reference.Id.Namespace, reference.Id.Name);
        if (!idResult.IsSuccess ||
            idResult.Value != reference.Id ||
            !reference.Version.IsValid ||
            string.IsNullOrWhiteSpace(reference.ContentHash) ||
            reference.ContentHash.Length > MaxContentHashLength ||
            !string.Equals(reference.ContentHash, reference.ContentHash.Trim(), StringComparison.Ordinal))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} definition reference is invalid.",
                FormatDefinitionRef(reference)));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<Unit> ValidateTimePoint(TimePoint value, string fieldName)
    {
        if (!IsValidDomainId(value.Domain))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} time domain is invalid.",
                $"Domain='{value.Domain.Value}'."));
        }

        if (value.Units < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} time units must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"Units={value.Units}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<Unit> ValidateDuration(TimeDuration duration, string fieldName)
    {
        if (!IsValidDomainId(duration.Domain))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} duration time domain is invalid.",
                $"Domain='{duration.Domain.Value}'."));
        }

        if (duration.Units < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} duration units must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"Units={duration.Units}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<TimePoint> AddDuration(TimePoint start, TimeDuration duration, string fieldName)
    {
        if (start.Domain != duration.Domain)
        {
            return Result<TimePoint>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} duration domain does not match the time point domain.",
                $"StartDomain='{start.Domain.Value}'; DurationDomain='{duration.Domain.Value}'."));
        }

        Int128 sum = (Int128)start.Units + duration.Units;
        if (sum > long.MaxValue)
        {
            return Result<TimePoint>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} completion time overflowed Int64.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"StartUnits={start.Units}; DurationUnits={duration.Units}.")));
        }

        return Result<TimePoint>.Success(new TimePoint(start.Domain, (long)sum));
    }

    public static Result<Unit> ValidateReason(string? reason)
    {
        if (reason is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Reason is null."));
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaxReasonLength)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Reason must be a non-empty string within the supported length."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static IReadOnlyList<SkillResourceCost> CopyCosts(IReadOnlyList<SkillResourceCost>? costs)
    {
        if (costs is null || costs.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<SkillResourceCost>());
        }

        SkillResourceCost[] copy = new SkillResourceCost[costs.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            SkillResourceCost? cost = costs[index];
            copy[index] = cost is null
                ? null!
                : new SkillResourceCost(cost.ResourceKind, cost.Amount);
        }

        return Array.AsReadOnly(copy);
    }

    public static IReadOnlyList<ObjectRef> CopyTargets(IReadOnlyList<ObjectRef>? targets)
    {
        if (targets is null || targets.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<ObjectRef>());
        }

        ObjectRef[] copy = new ObjectRef[targets.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = targets[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static IReadOnlyList<ReservationToken> CopyReservations(IReadOnlyList<ReservationToken>? tokens)
    {
        if (tokens is null || tokens.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<ReservationToken>());
        }

        ReservationToken[] copy = new ReservationToken[tokens.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = tokens[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
    {
        return payload.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(payload.ToArray());
    }

    public static bool CostsEqual(
        IReadOnlyList<SkillResourceCost> left,
        IReadOnlyList<SkillResourceCost> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    public static bool TargetsEqual(IReadOnlyList<ObjectRef> left, IReadOnlyList<ObjectRef> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    public static bool TokensEqual(IReadOnlyList<ReservationToken> left, IReadOnlyList<ReservationToken> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    public static int CompareObjectRefs(ObjectRef left, ObjectRef right)
    {
        int comparison = left.Id.CompareTo(right.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
        return comparison != 0 ? comparison : left.World.CompareTo(right.World);
    }

    public static int CompareDefinitionRefs(DefinitionRef left, DefinitionRef right)
    {
        int comparison = left.Id.CompareTo(right.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Version.CompareTo(right.Version);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.ContentHash, right.ContentHash);
    }

    public static string FormatDefinitionRef(DefinitionRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Id='{reference.Id.Namespace}.{reference.Id.Name}@{reference.Version.Major}.{reference.Version.Minor}.{reference.Version.Patch}'; " +
            $"Hash='{reference.ContentHash}'.");
    }

    public static string FormatObjectRef(ObjectRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"World={reference.World.High:x16}:{reference.World.Low:x16}; Kind='{reference.Kind.Value}'; " +
            $"Id={reference.Id.High:x16}:{reference.Id.Low:x16}.");
    }
}
