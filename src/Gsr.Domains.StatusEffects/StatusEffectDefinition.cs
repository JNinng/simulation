using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Time.Contracts;

namespace Gsr.Domains.StatusEffects.Contracts;

/// <summary>Stable identifier of one persisted status effect instance.</summary>
public readonly record struct EffectInstanceId(StableId Value);

/// <summary>Persistence-stable stacking policy for repeated applications of the same effect kind. Values are not
/// renumbered.</summary>
public enum EffectStackPolicy : byte
{
    Stack = 1,
    RefreshDuration = 2,
    ReplaceWeakest = 3,
    ReplaceOldest = 4,
    Ignore = 5,
    MergePayload = 6,
}

/// <summary>Persistence-stable lifecycle state of one status effect instance. Values are not renumbered.</summary>
public enum EffectInstanceState : byte
{
    Active = 1,
    Retiring = 2,
    RepairRequired = 3,
    Removed = 4,
}

/// <summary>
/// Immutable, versioned status effect definition. <see cref="Duration"/> is optional; when present it must bind to
/// the same time domain as the application time point and carry positive units. <see cref="MaximumStacks"/> bounds
/// stack counts for stack/merge policies and concurrent active instances for replace policies. Dispel and immunity
/// tags are canonicalized by <see cref="StatusEffectDefinitionRegistry"/> (trimmed, lowercase, deduplicated, ordinal
/// sorted).
/// </summary>
public sealed record StatusEffectDefinition(
    DefinitionRef Definition,
    string EffectKindId,
    TimeDuration? Duration,
    EffectStackPolicy StackPolicy,
    int MaximumStacks,
    IReadOnlyList<string> DispelTags,
    IReadOnlyList<string> ImmunityTags,
    SchemaId PayloadSchema,
    int PayloadSchemaVersion);

/// <summary>Request to apply one status effect to a target from a source.</summary>
public sealed record ApplyStatusEffectRequest(
    DefinitionRef Definition,
    ObjectRef Source,
    ObjectRef Target,
    ReadOnlyMemory<byte> Payload,
    CausalityId Causality,
    IdempotencyKey IdempotencyKey);

/// <summary>Typed trigger subscription staged by an effect handler. Payload bytes are schema-versioned opaque data
/// and are defensively copied by the install transaction.</summary>
public sealed record EffectTriggerSubscription(
    string TriggerKindId,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload);

/// <summary>Committed fact emitted after an effect application transaction commits.</summary>
public sealed record EffectApplied(
    EffectInstanceId EffectId,
    DefinitionRef Definition,
    ObjectRef Source,
    ObjectRef Target,
    TimePoint AppliedAt,
    TimePoint? ExpiresAt,
    EffectInstanceState State,
    int StackCount,
    long Version,
    CausalityId Causality) : IStatusEffectEvent
{
    public EventTypeId TypeId => new(StatusEffectEventSchemas.EffectAppliedTypeId);
}

/// <summary>Committed fact emitted after an effect instance finishes cleanup and reaches Removed.</summary>
public sealed record EffectRemoved(
    EffectInstanceId EffectId,
    DefinitionRef Definition,
    ObjectRef Target,
    string Reason,
    EffectInstanceState State,
    long Version) : IStatusEffectEvent
{
    public EventTypeId TypeId => new(StatusEffectEventSchemas.EffectRemovedTypeId);
}

/// <summary>Marker interface for committed status effect domain events.</summary>
public interface IStatusEffectEvent : Gsr.Events.Contracts.IGameEvent
{
}

/// <summary>Stable event type, payload schema, and schema version identities for committed status effect events.</summary>
public static class StatusEffectEventSchemas
{
    public const string EffectAppliedTypeId = "gsr.status-effects.applied";
    public const string EffectRemovedTypeId = "gsr.status-effects.removed";
    public const int EffectAppliedVersion = 1;
    public const int EffectRemovedVersion = 1;

    public static SchemaId EffectAppliedSchema { get; } = new("gsr.status-effects.applied");

    public static SchemaId EffectRemovedSchema { get; } = new("gsr.status-effects.removed");
}

/// <summary>Strongly typed batch of committed effect events returned by
/// <see cref="IStatusEffectEventSource.DrainCommittedEvents"/>.</summary>
public sealed record StatusEffectCommittedEvents(
    IReadOnlyList<EffectApplied> Applied,
    IReadOnlyList<EffectRemoved> Removed);

/// <summary>Read-only lookup contract for status effect definitions.</summary>
public interface IStatusEffectDefinitionProvider
{
    /// <summary>Returns the exact registered definition matching id, version, and content hash.</summary>
    Result<StatusEffectDefinition> Get(DefinitionRef reference);

    /// <summary>Returns all registered definitions in canonical deterministic order.</summary>
    IReadOnlyList<StatusEffectDefinition> Enumerate();
}

/// <summary>
/// Thread-safe registry of immutable status effect definitions. Registration validates all fields, canonicalizes
/// dispel and immunity tags, rejects conflicting duplicate identities, and stores only defensive immutable copies.
/// Lookups require the exact version and content hash; a known definition identifier with a different version or
/// hash fails explicitly with <see cref="ErrorCode.ValidationFailed"/>.
/// </summary>
public sealed class StatusEffectDefinitionRegistry : IStatusEffectDefinitionProvider
{
    private readonly object _sync = new();
    private readonly Dictionary<DefinitionRef, StatusEffectDefinition> _byReference = new();
    private readonly Dictionary<DefinitionId, List<DefinitionRef>> _referencesById = new();

    public Result<Unit> Register(StatusEffectDefinition? definition)
    {
        Result<StatusEffectDefinition> canonicalResult = StatusEffectValidation.CanonicalizeDefinition(definition);
        if (!canonicalResult.IsSuccess)
        {
            return Result<Unit>.Failure(canonicalResult.Error);
        }

        StatusEffectDefinition canonical = canonicalResult.Value;
        lock (_sync)
        {
            if (_byReference.TryGetValue(canonical.Definition, out StatusEffectDefinition? existing))
            {
                if (StatusEffectValidation.DefinitionsEqual(existing, canonical))
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect definition reference is already registered with different content.",
                    StatusEffectValidation.FormatDefinitionRef(canonical.Definition)));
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
                            "Status effect definition version is already registered with a different content hash.",
                            $"{StatusEffectValidation.FormatDefinitionRef(canonical.Definition)}; " +
                            $"registeredHash='{reference.ContentHash}'."));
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

    public Result<StatusEffectDefinition> Get(DefinitionRef reference)
    {
        Result<Unit> referenceResult = StatusEffectValidation.ValidateDefinitionRef(reference, "reference");
        if (!referenceResult.IsSuccess)
        {
            return Result<StatusEffectDefinition>.Failure(referenceResult.Error);
        }

        lock (_sync)
        {
            if (_byReference.TryGetValue(reference, out StatusEffectDefinition? definition))
            {
                return Result<StatusEffectDefinition>.Success(StatusEffectValidation.CopyDefinition(definition));
            }

            if (_referencesById.ContainsKey(reference.Id))
            {
                return Result<StatusEffectDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Status effect definition reference version or content hash does not match the registered definition.",
                    StatusEffectValidation.FormatDefinitionRef(reference)));
            }
        }

        return Result<StatusEffectDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Status effect definition is not registered.",
            StatusEffectValidation.FormatDefinitionRef(reference)));
    }

    public IReadOnlyList<StatusEffectDefinition> Enumerate()
    {
        lock (_sync)
        {
            StatusEffectDefinition[] definitions = new StatusEffectDefinition[_byReference.Count];
            int index = 0;
            foreach (StatusEffectDefinition definition in _byReference.Values)
            {
                definitions[index++] = StatusEffectValidation.CopyDefinition(definition);
            }

            Array.Sort(definitions, static (left, right) =>
                StatusEffectValidation.CompareDefinitionRefs(left.Definition, right.Definition));
            return Array.AsReadOnly(definitions);
        }
    }
}

/// <summary>Validation and canonicalization helpers shared by status effect registries, services, and snapshots.</summary>
internal static class StatusEffectValidation
{
    public const int MaxIdentifierLength = 128;
    public const int MaxStacksLimit = 1_000_000;
    public const int MaxContentHashLength = 512;

    public static bool IsDefinedStackPolicy(EffectStackPolicy policy)
        => policy is EffectStackPolicy.Stack
            or EffectStackPolicy.RefreshDuration
            or EffectStackPolicy.ReplaceWeakest
            or EffectStackPolicy.ReplaceOldest
            or EffectStackPolicy.Ignore
            or EffectStackPolicy.MergePayload;

    public static bool IsDefinedState(EffectInstanceState state)
        => state is EffectInstanceState.Active
            or EffectInstanceState.Retiring
            or EffectInstanceState.RepairRequired
            or EffectInstanceState.Removed;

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

    public static bool IsValidObjectRef(ObjectRef value)
        => !value.World.IsEmpty
            && !value.Id.IsEmpty
            && !string.IsNullOrWhiteSpace(value.Kind.Value);

    public static bool IsValidIdentifierList(IReadOnlyList<string>? values)
    {
        if (values is null)
        {
            return false;
        }

        for (int index = 0; index < values.Count; index++)
        {
            if (!IsValidIdentifier(values[index]))
            {
                return false;
            }
        }

        return true;
    }

    public static Result<Unit> ValidateDefinitionRef(DefinitionRef reference, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(reference.Id.Namespace) ||
            string.IsNullOrWhiteSpace(reference.Id.Name) ||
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

        if (duration.Units <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                $"{fieldName} duration units must be positive.",
                string.Create(CultureInfo.InvariantCulture, $"Units={duration.Units}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<TimePoint?> ComputeExpiry(TimePoint now, TimeDuration? duration)
    {
        Result<Unit> nowResult = ValidateTimePoint(now, "now");
        if (!nowResult.IsSuccess)
        {
            return Result<TimePoint?>.Failure(nowResult.Error);
        }

        if (!duration.HasValue)
        {
            return Result<TimePoint?>.Success(null);
        }

        Result<Unit> durationResult = ValidateDuration(duration.Value, "definition");
        if (!durationResult.IsSuccess)
        {
            return Result<TimePoint?>.Failure(durationResult.Error);
        }

        if (duration.Value.Domain != now.Domain)
        {
            return Result<TimePoint?>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect duration time domain must match the application time point domain.",
                $"NowDomain='{now.Domain.Value}'; DurationDomain='{duration.Value.Domain.Value}'."));
        }

        Int128 sum = (Int128)now.Units + duration.Value.Units;
        if (sum > long.MaxValue)
        {
            return Result<TimePoint?>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect expiry time point overflowed Int64.",
                $"NowUnits={now.Units}; DurationUnits={duration.Value.Units}."));
        }

        return Result<TimePoint?>.Success(new TimePoint(now.Domain, (long)sum));
    }

    public static Result<IReadOnlyList<string>> NormalizeTags(
        IReadOnlyList<string>? tags,
        string fieldName,
        ErrorCode nullErrorCode = ErrorCode.ValidationFailed)
    {
        if (tags is null)
        {
            return Result<IReadOnlyList<string>>.Failure(new GsrError(
                nullErrorCode,
                $"{fieldName} list is null."));
        }

        List<string> normalized = new(tags.Count);
        for (int index = 0; index < tags.Count; index++)
        {
            string? tag = tags[index];
            if (tag is null)
            {
                return Result<IReadOnlyList<string>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    $"{fieldName} contains a null tag.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            string candidate = tag.Trim().ToLowerInvariant();
            if (!IsValidIdentifier(candidate))
            {
                return Result<IReadOnlyList<string>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    $"{fieldName} contains an invalid tag.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}; Tag='{tag}'.")));
            }

            normalized.Add(candidate);
        }

        normalized.Sort(StringComparer.Ordinal);
        List<string> unique = new(normalized.Count);
        for (int index = 0; index < normalized.Count; index++)
        {
            if (unique.Count == 0 || !string.Equals(unique[^1], normalized[index], StringComparison.Ordinal))
            {
                unique.Add(normalized[index]);
            }
        }

        return Result<IReadOnlyList<string>>.Success(Array.AsReadOnly(unique.ToArray()));
    }

    public static Result<StatusEffectDefinition> CanonicalizeDefinition(StatusEffectDefinition? definition)
    {
        if (definition is null)
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Status effect definition is null."));
        }

        Result<Unit> referenceResult = ValidateDefinitionRef(definition.Definition, "status effect definition");
        if (!referenceResult.IsSuccess)
        {
            return Result<StatusEffectDefinition>.Failure(referenceResult.Error);
        }

        if (!IsValidIdentifier(definition.EffectKindId))
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect effect kind identifier is invalid.",
                $"Definition={FormatDefinitionRef(definition.Definition)}; EffectKindId='{definition.EffectKindId}'."));
        }

        if (definition.Duration.HasValue)
        {
            Result<Unit> durationResult = ValidateDuration(definition.Duration.Value, "status effect definition");
            if (!durationResult.IsSuccess)
            {
                return Result<StatusEffectDefinition>.Failure(durationResult.Error);
            }
        }

        if (!IsDefinedStackPolicy(definition.StackPolicy))
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect stacking policy is not defined.",
                $"Definition={FormatDefinitionRef(definition.Definition)}; StackPolicy={(byte)definition.StackPolicy}."));
        }

        if (definition.MaximumStacks < 1 || definition.MaximumStacks > MaxStacksLimit)
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect maximum stacks must be within the supported range.",
                $"Definition={FormatDefinitionRef(definition.Definition)}; MaximumStacks={definition.MaximumStacks}; " +
                $"SupportedRange=[1,{MaxStacksLimit}]."));
        }

        if (string.IsNullOrWhiteSpace(definition.PayloadSchema.Value) ||
            !string.Equals(definition.PayloadSchema.Value, definition.PayloadSchema.Value.Trim(), StringComparison.Ordinal) ||
            definition.PayloadSchema.Value.Length > 256)
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect payload schema identifier is invalid.",
                $"Definition={FormatDefinitionRef(definition.Definition)}; PayloadSchema='{definition.PayloadSchema.Value}'."));
        }

        if (definition.PayloadSchemaVersion <= 0)
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect payload schema version must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Definition={FormatDefinitionRef(definition.Definition)}; PayloadSchemaVersion={definition.PayloadSchemaVersion}.")));
        }

        Result<IReadOnlyList<string>> dispelTagsResult =
            NormalizeTags(definition.DispelTags, "dispel tags");
        if (!dispelTagsResult.IsSuccess)
        {
            return Result<StatusEffectDefinition>.Failure(dispelTagsResult.Error);
        }

        Result<IReadOnlyList<string>> immunityTagsResult =
            NormalizeTags(definition.ImmunityTags, "immunity tags");
        if (!immunityTagsResult.IsSuccess)
        {
            return Result<StatusEffectDefinition>.Failure(immunityTagsResult.Error);
        }

        StatusEffectDefinition canonical = definition with
        {
            DispelTags = dispelTagsResult.Value,
            ImmunityTags = immunityTagsResult.Value,
        };
        return Result<StatusEffectDefinition>.Success(canonical);
    }

    public static StatusEffectDefinition CopyDefinition(StatusEffectDefinition definition)
    {
        return definition with
        {
            DispelTags = CopyStrings(definition.DispelTags),
            ImmunityTags = CopyStrings(definition.ImmunityTags),
        };
    }

    public static IReadOnlyList<string> CopyStrings(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<string>());
        }

        string[] copy = new string[values.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = values[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static bool DefinitionsEqual(StatusEffectDefinition left, StatusEffectDefinition right)
        => left.Definition == right.Definition
            && string.Equals(left.EffectKindId, right.EffectKindId, StringComparison.Ordinal)
            && left.Duration == right.Duration
            && left.StackPolicy == right.StackPolicy
            && left.MaximumStacks == right.MaximumStacks
            && left.PayloadSchema == right.PayloadSchema
            && left.PayloadSchemaVersion == right.PayloadSchemaVersion
            && SequenceEquals(left.DispelTags, right.DispelTags)
            && SequenceEquals(left.ImmunityTags, right.ImmunityTags);

    public static bool SequenceEquals(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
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
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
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

    public static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
    {
        return payload.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(payload.ToArray());
    }
}
