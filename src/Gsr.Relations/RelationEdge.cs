using System.Collections.ObjectModel;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Relations.Contracts;

/// <summary>
/// Stable, namespaced relation type identifier. Validation requires a canonical identifier made of ASCII letters,
/// digits, '.', '_' or '-', with length 1 to 128. All ordering uses ordinal string comparison.
/// </summary>
public readonly record struct RelationTypeId(string Value) : IComparable<RelationTypeId>
{
    public bool IsValid => RelationContractValidation.IsValidIdentifier(Value);

    public int CompareTo(RelationTypeId other) => string.CompareOrdinal(Value, other.Value);

    public static Result<RelationTypeId> Create(string? value)
    {
        if (!RelationContractValidation.IsValidIdentifier(value))
        {
            return Result<RelationTypeId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidRelationTypeId,
                $"RelationTypeId: '{value}'."));
        }

        return Result<RelationTypeId>.Success(new RelationTypeId(value!));
    }
}

/// <summary>
/// Persistent identity of a relation edge. Edge identities are never reused after removal.
/// </summary>
public readonly record struct RelationEdgeId(StableId Value) : IComparable<RelationEdgeId>
{
    public bool IsEmpty => Value.IsEmpty;

    public int CompareTo(RelationEdgeId other) => Value.CompareTo(other.Value);

    public static Result<RelationEdgeId> Create(StableId value)
    {
        if (value.IsEmpty)
        {
            return Result<RelationEdgeId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidEdge,
                "RelationEdgeId value is empty."));
        }

        return Result<RelationEdgeId>.Success(new RelationEdgeId(value));
    }
}

/// <summary>
/// Immutable typed relation edge. <see cref="Attributes"/> is a schema-versioned opaque payload whose schema identity
/// is pinned by its <see cref="RelationTypeDescriptor"/>. The service defensively copies attributes on ingress, query
/// and snapshot boundaries.
/// </summary>
public sealed record RelationEdge(
    RelationEdgeId Id,
    RelationTypeId Type,
    ObjectRef Source,
    ObjectRef Target,
    long Version,
    SchemaId AttributesSchema,
    int AttributesSchemaVersion,
    ReadOnlyMemory<byte> Attributes);

/// <summary>
/// Cardinality semantics for a relation type:
/// <list type="bullet">
/// <item><see cref="ManyToMany"/>: no endpoint cardinality restriction beyond the declared unique key rule.</item>
/// <item><see cref="OneToMany"/>: one source may relate to many targets, while each target has at most one incoming
/// edge of this type (unique <c>(Type, Target)</c>).</item>
/// <item><see cref="OneToOne"/>: each source has at most one outgoing edge and each target has at most one incoming
/// edge of this type (unique <c>(Type, Source)</c> and unique <c>(Type, Target)</c>).</item>
/// </list>
/// </summary>
public enum RelationMultiplicity : byte
{
    ManyToMany = 1,
    OneToMany = 2,
    OneToOne = 3,
}

/// <summary>
/// Additional structural uniqueness rule declared by a relation type. Edge identity is always unique. Cardinality
/// constraints from <see cref="RelationMultiplicity"/> are enforced in addition to this rule.
/// </summary>
public enum RelationUniqueKeyKind : byte
{
    None = 1,
    SourceTarget = 2,
    Source = 3,
    Target = 4,
}

/// <summary>
/// Policy applied by <see cref="RelationService.RemoveEndpoint"/> to incident edges of a relation type.
/// </summary>
public enum RelationEndpointDeletePolicy : byte
{
    /// <summary>Remove every edge of the type incident to the endpoint as source or target.</summary>
    Cascade = 1,

    /// <summary>
    /// Remove every edge of the type incident to the endpoint as source or target. Intended for association-only
    /// edges; active graph state is equivalent to <see cref="Cascade"/> while idempotency history is retained.
    /// </summary>
    Detach = 2,

    /// <summary>Reject endpoint removal with <see cref="ErrorCode.DomainRejected"/> if any incident edge exists.</summary>
    Block = 3,

    /// <summary>Retain incident edges unchanged; queries continue to return them.</summary>
    Retain = 4,
}

/// <summary>
/// Allowed endpoint object kinds for one side of a relation. Either the wildcard accepts any valid kind, or an
/// explicit non-empty set of kinds is allowed. Kinds are stored sorted in ordinal order.
/// </summary>
public sealed class RelationEndpointKindRule : IEquatable<RelationEndpointKindRule>
{
    private RelationEndpointKindRule(bool allowAny, ReadOnlyCollection<ObjectKindId> kinds)
    {
        AllowAny = allowAny;
        Kinds = kinds;
    }

    /// <summary>Wildcard rule accepting every valid object kind.</summary>
    public static RelationEndpointKindRule Any { get; } = new(true, Array.AsReadOnly(Array.Empty<ObjectKindId>()));

    public bool AllowAny { get; }

    public IReadOnlyList<ObjectKindId> Kinds { get; }

    public bool Allows(ObjectKindId kind)
    {
        if (AllowAny)
        {
            return true;
        }

        foreach (ObjectKindId allowed in Kinds)
        {
            if (string.Equals(allowed.Value, kind.Value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public bool Equals(RelationEndpointKindRule? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || AllowAny != other.AllowAny || Kinds.Count != other.Kinds.Count)
        {
            return false;
        }

        for (int index = 0; index < Kinds.Count; index++)
        {
            if (!string.Equals(Kinds[index].Value, other.Kinds[index].Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as RelationEndpointKindRule);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = AllowAny ? 17 : 0;
            foreach (ObjectKindId kind in Kinds)
            {
                string value = kind.Value;
                hash = (hash * 31) + value.Length;
                foreach (char character in value)
                {
                    hash = (hash * 31) + character;
                }
            }

            return hash;
        }
    }

    public static Result<RelationEndpointKindRule> Create(bool allowAny, IReadOnlyList<ObjectKindId>? kinds)
    {
        if (allowAny)
        {
            if (kinds is { Count: > 0 })
            {
                return Result<RelationEndpointKindRule>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidRelationTypeDescriptor,
                    "Wildcard endpoint kind rule must not list explicit kinds."));
            }

            return Result<RelationEndpointKindRule>.Success(Any);
        }

        if (kinds is null || kinds.Count == 0)
        {
            return Result<RelationEndpointKindRule>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.InvalidRelationTypeDescriptor,
                "Non-wildcard endpoint kind rule must list at least one kind."));
        }

        List<ObjectKindId> sorted = new(kinds.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < kinds.Count; index++)
        {
            ObjectKindId kind = kinds[index];
            if (!RelationContractValidation.IsValidObjectKind(kind))
            {
                return Result<RelationEndpointKindRule>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidRelationTypeDescriptor,
                    $"Endpoint kind at index {index} is invalid."));
            }

            if (!seen.Add(kind.Value))
            {
                return Result<RelationEndpointKindRule>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidRelationTypeDescriptor,
                    $"Endpoint kind '{kind.Value}' is duplicated."));
            }

            sorted.Add(kind);
        }

        sorted.Sort(static (left, right) => left.CompareTo(right));
        return Result<RelationEndpointKindRule>.Success(
            new RelationEndpointKindRule(false, Array.AsReadOnly(sorted.ToArray())));
    }
}

/// <summary>
/// Declarative schema for a relation type: multiplicity, unique key rule, endpoint kinds, attributes schema and
/// endpoint deletion policy.
/// </summary>
public sealed record RelationTypeDescriptor(
    RelationTypeId Type,
    RelationMultiplicity Multiplicity,
    RelationUniqueKeyKind UniqueKey,
    RelationEndpointKindRule SourceKinds,
    RelationEndpointKindRule TargetKinds,
    SchemaId AttributesSchema,
    int AttributesSchemaVersion,
    RelationEndpointDeletePolicy DeletePolicy,
    bool AllowSelfEdge);

/// <summary>
/// Thread-safe registry of relation type descriptors. Registration validates the descriptor, rejects duplicate type
/// identities, and enumeration is ordered ascending by <see cref="RelationTypeId"/> using ordinal comparison.
/// </summary>
public sealed class RelationTypeRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<RelationTypeId, RelationTypeDescriptor> _types = new();

    public Result<Unit> Register(RelationTypeDescriptor? descriptor)
    {
        Result<RelationTypeDescriptor> validated = RelationDescriptorValidator.Validate(descriptor);
        if (!validated.IsSuccess)
        {
            return Result<Unit>.Failure(validated.Error);
        }

        RelationTypeDescriptor normalized = validated.Value;
        lock (_sync)
        {
            if (_types.ContainsKey(normalized.Type))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    RelationErrorReasons.RelationTypeAlreadyRegistered,
                    $"RelationTypeId: '{normalized.Type.Value}'."));
            }

            _types.Add(normalized.Type, normalized);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<RelationTypeDescriptor> Get(RelationTypeId type)
    {
        if (!type.IsValid)
        {
            return Result<RelationTypeDescriptor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidRelationTypeId,
                $"RelationTypeId: '{type.Value}'."));
        }

        lock (_sync)
        {
            if (_types.TryGetValue(type, out RelationTypeDescriptor? descriptor))
            {
                return Result<RelationTypeDescriptor>.Success(descriptor);
            }
        }

        return Result<RelationTypeDescriptor>.Failure(new GsrError(
            ErrorCode.NotFound,
            RelationErrorReasons.RelationTypeNotRegistered,
            $"RelationTypeId: '{type.Value}'."));
    }

    /// <summary>Returns a read-only snapshot ordered ascending by <see cref="RelationTypeId"/>.</summary>
    public IReadOnlyList<RelationTypeDescriptor> Enumerate()
    {
        lock (_sync)
        {
            RelationTypeDescriptor[] snapshot = new RelationTypeDescriptor[_types.Count];
            _types.Values.CopyTo(snapshot, 0);
            Array.Sort(snapshot, static (left, right) => left.Type.CompareTo(right.Type));
            return Array.AsReadOnly(snapshot);
        }
    }

    internal bool TryGet(RelationTypeId type, out RelationTypeDescriptor descriptor)
    {
        lock (_sync)
        {
            if (_types.TryGetValue(type, out RelationTypeDescriptor? found))
            {
                descriptor = found;
                return true;
            }
        }

        descriptor = null!;
        return false;
    }
}

/// <summary>Liveness state reported by an injected endpoint validation port.</summary>
public enum RelationEndpointState : byte
{
    Alive = 1,
    Retiring = 2,
    Missing = 3,
}

/// <summary>Validated endpoint identity and liveness state.</summary>
public readonly record struct RelationEndpointValidation(ObjectRef Reference, RelationEndpointState State);

/// <summary>
/// Optional port used by <see cref="RelationService"/> to verify that relation endpoints exist and are alive without
/// creating a compile-time dependency on Runtime/ObjectRegistry. When no validator is supplied the service performs
/// structural validation only.
/// </summary>
public interface IRelationEndpointValidator
{
    Result<RelationEndpointValidation> ValidateEndpoint(ObjectRef endpoint);
}

/// <summary>Stable diagnostic reason identifiers used in <see cref="GsrError.Message"/>.</summary>
public static class RelationErrorReasons
{
    public const string InvalidRelationTypeId = "InvalidRelationTypeId";
    public const string InvalidEdge = "InvalidEdge";
    public const string InvalidIdempotencyKey = "InvalidIdempotencyKey";
    public const string IdempotencyConflict = "IdempotencyConflict";
    public const string InvalidRelationTypeDescriptor = "InvalidRelationTypeDescriptor";
    public const string RelationTypeAlreadyRegistered = "RelationTypeAlreadyRegistered";
    public const string RelationTypeNotRegistered = "RelationTypeNotRegistered";
    public const string EdgeAlreadyExists = "EdgeAlreadyExists";
    public const string EdgeNotFound = "EdgeNotFound";
    public const string InvalidVersion = "InvalidVersion";
    public const string ExpectedVersionMismatch = "ExpectedVersionMismatch";
    public const string EdgeIdentityImmutable = "EdgeIdentityImmutable";
    public const string EndpointWorldMismatch = "EndpointWorldMismatch";
    public const string EndpointKindNotAllowed = "EndpointKindNotAllowed";
    public const string SelfEdgeNotAllowed = "SelfEdgeNotAllowed";
    public const string EndpointMissing = "EndpointMissing";
    public const string EndpointRetiring = "EndpointRetiring";
    public const string EndpointValidatorMismatch = "EndpointValidatorMismatch";
    public const string AttributesSchemaMismatch = "AttributesSchemaMismatch";
    public const string UniqueKeyConflict = "UniqueKeyConflict";
    public const string MultiplicityConflict = "MultiplicityConflict";
    public const string EndpointDeletionBlocked = "EndpointDeletionBlocked";
    public const string VersionOverflow = "VersionOverflow";
    public const string SnapshotInvalid = "SnapshotInvalid";
    public const string SnapshotSchemaMismatch = "SnapshotSchemaMismatch";
    public const string IndexInconsistency = "IndexInconsistency";
}

/// <summary>Schema identity and version for <see cref="RelationGraphSnapshot"/>.</summary>
public static class RelationSnapshotContract
{
    public const string SchemaIdValue = "gsr.relations.graph.snapshot";
    public const int SchemaVersion = 1;

    public static SchemaId Schema => new(SchemaIdValue);
}

/// <summary>Explicit persisted DTO for a relation type descriptor.</summary>
public sealed record RelationTypeSnapshot(
    RelationTypeId Type,
    RelationMultiplicity Multiplicity,
    RelationUniqueKeyKind UniqueKey,
    bool AllowAnySourceKind,
    IReadOnlyList<ObjectKindId> SourceKinds,
    bool AllowAnyTargetKind,
    IReadOnlyList<ObjectKindId> TargetKinds,
    SchemaId AttributesSchema,
    int AttributesSchemaVersion,
    RelationEndpointDeletePolicy DeletePolicy,
    bool AllowSelfEdge);

/// <summary>Explicit persisted DTO for a relation edge.</summary>
public sealed record RelationEdgeSnapshot(
    RelationEdgeId Id,
    RelationTypeId Type,
    ObjectRef Source,
    ObjectRef Target,
    long Version,
    SchemaId AttributesSchema,
    int AttributesSchemaVersion,
    ReadOnlyMemory<byte> Attributes);

/// <summary>Explicit persisted DTO for an Add idempotency record.</summary>
public sealed record RelationIdempotencySnapshot(
    IdempotencyKey Key,
    RelationEdgeId EdgeId,
    string RequestFingerprint);

/// <summary>
/// Explicit persisted snapshot of the complete relation graph: registered types, edges with versions and
/// schema-versioned attributes, and Add idempotency records. Adjacency and unique-key indexes are rebuilt on restore.
/// </summary>
public sealed record RelationGraphSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    IReadOnlyList<RelationTypeSnapshot> Types,
    IReadOnlyList<RelationEdgeSnapshot> Edges,
    IReadOnlyList<RelationIdempotencySnapshot> IdempotencyRecords);

/// <summary>Typed relation graph service contract (API-REL-001).</summary>
public interface IRelationService
{
    Result<RelationEdgeId> Add(RelationEdge edge, IdempotencyKey key);

    Result<Unit> Remove(RelationEdgeId edgeId, long expectedVersion);

    Result<Unit> Update(RelationEdge edge, long expectedVersion);

    IReadOnlyList<RelationEdge> QueryOutgoing(ObjectRef source, RelationTypeId type);

    IReadOnlyList<RelationEdge> QueryIncoming(ObjectRef target, RelationTypeId type);
}

internal static class RelationContractValidation
{
    private const int MaxIdentifierLength = 128;
    private const int MaxIdempotencyKeyLength = 256;
    private const int FingerprintLength = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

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

    internal static bool IsValidObjectKind(ObjectKindId kind)
    {
        string value = kind.Value;
        if (!IsValidIdentifier(value))
        {
            return false;
        }

        Result<ObjectKindId> created = ObjectKindId.Create(value);
        return created.IsSuccess && string.Equals(created.Value.Value, value, StringComparison.Ordinal);
    }

    internal static bool IsValidRef(ObjectRef reference)
    {
        return !reference.World.IsEmpty &&
            !reference.Id.IsEmpty &&
            IsValidObjectKind(reference.Kind);
    }

    internal static bool IsSameRef(ObjectRef left, ObjectRef right)
    {
        return left.World == right.World &&
            left.Id == right.Id &&
            string.Equals(left.Kind.Value, right.Kind.Value, StringComparison.Ordinal);
    }

    internal static bool IsValidIdempotencyKey(IdempotencyKey key)
    {
        string? value = key.Value;
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdempotencyKeyLength)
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

        return TryEncodeUtf8(value, out _);
    }

    internal static bool IsValidFingerprint(string? value)
    {
        if (value is null || value.Length != FingerprintLength)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!((character >= '0' && character <= '9') || (character >= 'a' && character <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool TryEncodeUtf8(string? value, out byte[] bytes)
    {
        if (value is null)
        {
            bytes = [];
            return false;
        }

        try
        {
            bytes = StrictUtf8.GetBytes(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }

    internal static bool IsDefinedMultiplicity(RelationMultiplicity value)
        => value is RelationMultiplicity.ManyToMany
            or RelationMultiplicity.OneToMany
            or RelationMultiplicity.OneToOne;

    internal static bool IsDefinedUniqueKey(RelationUniqueKeyKind value)
        => value is RelationUniqueKeyKind.None
            or RelationUniqueKeyKind.SourceTarget
            or RelationUniqueKeyKind.Source
            or RelationUniqueKeyKind.Target;

    internal static bool IsDefinedDeletePolicy(RelationEndpointDeletePolicy value)
        => value is RelationEndpointDeletePolicy.Cascade
            or RelationEndpointDeletePolicy.Detach
            or RelationEndpointDeletePolicy.Block
            or RelationEndpointDeletePolicy.Retain;
}

internal static class RelationDescriptorValidator
{
    internal static Result<RelationTypeDescriptor> Validate(RelationTypeDescriptor? descriptor)
    {
        if (descriptor is null)
        {
            return Result<RelationTypeDescriptor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidRelationTypeDescriptor,
                "Relation type descriptor is null."));
        }

        if (!descriptor.Type.IsValid)
        {
            return Invalid(
                "Relation type identifier is invalid.",
                $"RelationTypeId: '{descriptor.Type.Value}'.");
        }

        if (!RelationContractValidation.IsDefinedMultiplicity(descriptor.Multiplicity))
        {
            return Invalid(
                "Relation multiplicity is not defined.",
                $"RelationTypeId: '{descriptor.Type.Value}'; Multiplicity: {(byte)descriptor.Multiplicity}.");
        }

        if (!RelationContractValidation.IsDefinedUniqueKey(descriptor.UniqueKey))
        {
            return Invalid(
                "Relation unique key rule is not defined.",
                $"RelationTypeId: '{descriptor.Type.Value}'; UniqueKey: {(byte)descriptor.UniqueKey}.");
        }

        if (descriptor.SourceKinds is null)
        {
            return Invalid(
                "Relation source kind rule is null.",
                $"RelationTypeId: '{descriptor.Type.Value}'.");
        }

        if (descriptor.TargetKinds is null)
        {
            return Invalid(
                "Relation target kind rule is null.",
                $"RelationTypeId: '{descriptor.Type.Value}'.");
        }

        Result<RelationEndpointKindRule> sourceKinds = RelationEndpointKindRule.Create(
            descriptor.SourceKinds.AllowAny,
            descriptor.SourceKinds.Kinds);
        if (!sourceKinds.IsSuccess)
        {
            return Result<RelationTypeDescriptor>.Failure(sourceKinds.Error);
        }

        Result<RelationEndpointKindRule> targetKinds = RelationEndpointKindRule.Create(
            descriptor.TargetKinds.AllowAny,
            descriptor.TargetKinds.Kinds);
        if (!targetKinds.IsSuccess)
        {
            return Result<RelationTypeDescriptor>.Failure(targetKinds.Error);
        }

        if (!RelationContractValidation.IsValidIdentifier(descriptor.AttributesSchema.Value))
        {
            return Invalid(
                "Relation attributes schema identifier is invalid.",
                $"RelationTypeId: '{descriptor.Type.Value}'; SchemaId: '{descriptor.AttributesSchema.Value}'.");
        }

        if (descriptor.AttributesSchemaVersion <= 0)
        {
            return Invalid(
                "Relation attributes schema version must be positive.",
                $"RelationTypeId: '{descriptor.Type.Value}'; SchemaVersion: {descriptor.AttributesSchemaVersion}.");
        }

        if (!RelationContractValidation.IsDefinedDeletePolicy(descriptor.DeletePolicy))
        {
            return Invalid(
                "Relation endpoint delete policy is not defined.",
                $"RelationTypeId: '{descriptor.Type.Value}'; DeletePolicy: {(byte)descriptor.DeletePolicy}.");
        }

        if (descriptor.Multiplicity == RelationMultiplicity.OneToMany &&
            descriptor.UniqueKey == RelationUniqueKeyKind.Source)
        {
            return Invalid(
                "OneToMany relation cannot restrict sources to a single edge.",
                $"RelationTypeId: '{descriptor.Type.Value}'.");
        }

        return Result<RelationTypeDescriptor>.Success(descriptor);
    }

    private static Result<RelationTypeDescriptor> Invalid(string message, string? detail = null)
    {
        return Result<RelationTypeDescriptor>.Failure(new GsrError(
            ErrorCode.ValidationFailed,
            RelationErrorReasons.InvalidRelationTypeDescriptor,
            detail is null ? message : $"{message} {detail}"));
    }
}

internal static class RelationConstraintRules
{
    internal static bool RequireSourceUnique(RelationTypeDescriptor descriptor)
        => descriptor.Multiplicity == RelationMultiplicity.OneToOne ||
            descriptor.UniqueKey == RelationUniqueKeyKind.Source;

    internal static bool RequireTargetUnique(RelationTypeDescriptor descriptor)
        => descriptor.Multiplicity is RelationMultiplicity.OneToOne or RelationMultiplicity.OneToMany ||
            descriptor.UniqueKey == RelationUniqueKeyKind.Target;

    internal static bool RequirePairUnique(RelationTypeDescriptor descriptor)
        => descriptor.UniqueKey == RelationUniqueKeyKind.SourceTarget;
}

internal static class RelationEdgeRules
{
    internal static Result<Unit> ValidateShape(RelationEdge edge, RelationTypeDescriptor descriptor)
    {
        if (!string.Equals(edge.Type.Value, descriptor.Type.Value, StringComparison.Ordinal))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.InvalidEdge,
                $"Edge type '{edge.Type.Value}' does not match descriptor '{descriptor.Type.Value}'.");
        }

        if (!RelationContractValidation.IsValidRef(edge.Source))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.InvalidEdge,
                "Relation source reference is incomplete or invalid.");
        }

        if (!RelationContractValidation.IsValidRef(edge.Target))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.InvalidEdge,
                "Relation target reference is incomplete or invalid.");
        }

        if (edge.Source.World != edge.Target.World)
        {
            return Failure(
                ErrorCode.WrongWorld,
                RelationErrorReasons.EndpointWorldMismatch,
                "Relation source and target belong to different worlds.");
        }

        if (!descriptor.SourceKinds.Allows(edge.Source.Kind))
        {
            return Failure(
                ErrorCode.DomainRejected,
                RelationErrorReasons.EndpointKindNotAllowed,
                $"Source kind '{edge.Source.Kind.Value}' is not allowed for relation type '{descriptor.Type.Value}'.");
        }

        if (!descriptor.TargetKinds.Allows(edge.Target.Kind))
        {
            return Failure(
                ErrorCode.DomainRejected,
                RelationErrorReasons.EndpointKindNotAllowed,
                $"Target kind '{edge.Target.Kind.Value}' is not allowed for relation type '{descriptor.Type.Value}'.");
        }

        if (!descriptor.AllowSelfEdge && RelationContractValidation.IsSameRef(edge.Source, edge.Target))
        {
            return Failure(
                ErrorCode.DomainRejected,
                RelationErrorReasons.SelfEdgeNotAllowed,
                $"Self edges are not allowed for relation type '{descriptor.Type.Value}'.");
        }

        if (!string.Equals(edge.AttributesSchema.Value, descriptor.AttributesSchema.Value, StringComparison.Ordinal) ||
            edge.AttributesSchemaVersion != descriptor.AttributesSchemaVersion)
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                RelationErrorReasons.AttributesSchemaMismatch,
                $"Edge attributes schema '{edge.AttributesSchema.Value}' version {edge.AttributesSchemaVersion} " +
                $"does not match descriptor schema '{descriptor.AttributesSchema.Value}' version " +
                $"{descriptor.AttributesSchemaVersion}.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string detail)
        => Result<Unit>.Failure(new GsrError(code, message, detail));
}

internal static class RelationEdgeCopy
{
    internal static ReadOnlyMemory<byte> CopyAttributes(ReadOnlyMemory<byte> attributes)
    {
        return attributes.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(attributes.ToArray());
    }

    internal static RelationEdge Copy(RelationEdge edge)
    {
        return new RelationEdge(
            edge.Id,
            edge.Type,
            edge.Source,
            edge.Target,
            edge.Version,
            edge.AttributesSchema,
            edge.AttributesSchemaVersion,
            CopyAttributes(edge.Attributes));
    }
}

/// <summary>Contract ordering: (RelationTypeId, SourceStableId, TargetStableId, EdgeId) with ordinal comparisons.</summary>
internal sealed class RelationEdgeOrderComparer : IComparer<RelationEdge>
{
    public static RelationEdgeOrderComparer Instance { get; } = new();

    private RelationEdgeOrderComparer()
    {
    }

    public int Compare(RelationEdge? x, RelationEdge? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        int comparison = string.CompareOrdinal(x.Type.Value, y.Type.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.Source.Id.CompareTo(y.Source.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = x.Target.Id.CompareTo(y.Target.Id);
        return comparison != 0 ? comparison : x.Id.Value.CompareTo(y.Id.Value);
    }
}
