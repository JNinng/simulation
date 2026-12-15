using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Identity;

/// <summary>
/// Stable, namespace-qualified object kind identifier. Construction canonicalizes to invariant lowercase.
/// </summary>
public readonly record struct ObjectKindId : IComparable<ObjectKindId>
{
    private readonly string? _value;

    public string Value => _value ?? string.Empty;

    private ObjectKindId(string value) => _value = value;

    public static Result<ObjectKindId> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result<ObjectKindId>.Failure(new GsrError(ErrorCode.InvalidArgument, "ObjectKindId is empty."));
        }

        string canonical = value.Trim().ToLowerInvariant();
        if (canonical.Length > 128 || !IsCanonicalSegment(canonical))
        {
            return Result<ObjectKindId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "ObjectKindId has invalid characters."));
        }

        return Result<ObjectKindId>.Success(new ObjectKindId(canonical));
    }

    public int CompareTo(ObjectKindId other) => string.CompareOrdinal(Value, other.Value);

    private static bool IsCanonicalSegment(string value)
    {
        foreach (char c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Content definition identity composed of canonical namespace and name. Never derived from CLR type names.
/// </summary>
public readonly record struct DefinitionId : IComparable<DefinitionId>
{
    private readonly string? _namespace;
    private readonly string? _name;

    public string Namespace => _namespace ?? string.Empty;
    public string Name => _name ?? string.Empty;

    private DefinitionId(string ns, string name)
    {
        _namespace = ns;
        _name = name;
    }

    public static Result<DefinitionId> Create(string? ns, string? name)
    {
        if (string.IsNullOrWhiteSpace(ns) || string.IsNullOrWhiteSpace(name))
        {
            return Result<DefinitionId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Definition namespace/name is empty."));
        }

        string canonicalNamespace = ns.Trim().ToLowerInvariant();
        string canonicalName = name.Trim().ToLowerInvariant();
        if (canonicalNamespace.Length > 128 || canonicalName.Length > 128 ||
            !IsCanonicalSegment(canonicalNamespace) || !IsCanonicalSegment(canonicalName))
        {
            return Result<DefinitionId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "DefinitionId has invalid characters."));
        }

        return Result<DefinitionId>.Success(new DefinitionId(canonicalNamespace, canonicalName));
    }

    public int CompareTo(DefinitionId other)
    {
        int namespaceComparison = string.CompareOrdinal(Namespace, other.Namespace);
        return namespaceComparison != 0 ? namespaceComparison : string.CompareOrdinal(Name, other.Name);
    }

    private static bool IsCanonicalSegment(string value)
    {
        foreach (char c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Semantic definition version. This is independent from any serialization DTO schema version.
/// </summary>
public readonly record struct DefinitionVersion(int Major, int Minor, int Patch) : IComparable<DefinitionVersion>
{
    public bool IsValid => Major >= 0 && Minor >= 0 && Patch >= 0;

    public int CompareTo(DefinitionVersion other)
    {
        int majorComparison = Major.CompareTo(other.Major);
        if (majorComparison != 0)
        {
            return majorComparison;
        }

        int minorComparison = Minor.CompareTo(other.Minor);
        return minorComparison != 0 ? minorComparison : Patch.CompareTo(other.Patch);
    }
}

/// <summary>
/// Persistent reference to a logical object within a single world. Cross-world links require <see cref="WorldLink"/>.
/// </summary>
public readonly record struct ObjectRef
{
    public WorldId World { get; }
    public ObjectKindId Kind { get; }
    public StableId Id { get; }

    private ObjectRef(WorldId world, ObjectKindId kind, StableId id)
    {
        World = world;
        Kind = kind;
        Id = id;
    }

    public static Result<ObjectRef> Create(WorldId world, ObjectKindId kind, StableId id)
    {
        if (world.IsEmpty || id.IsEmpty || string.IsNullOrEmpty(kind.Value))
        {
            return Result<ObjectRef>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "ObjectRef has an empty identity part."));
        }

        return Result<ObjectRef>.Success(new ObjectRef(world, kind, id));
    }
}

/// <summary>
/// Reference to a content definition pinned to a version and content hash.
/// </summary>
public readonly record struct DefinitionRef(DefinitionId Id, DefinitionVersion Version, string ContentHash);

/// <summary>
/// Explicit relationship between objects in two different worlds.
/// </summary>
public readonly record struct WorldLink(WorldId SourceWorld, WorldId TargetWorld, StableId LinkId);
