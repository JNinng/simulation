using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Mods.Contracts;

/// <summary>Mod trust levels. Values are persisted in manifests and must not be renumbered.</summary>
public enum ModTrustLevel : byte
{
    L0Data = 0,
    L1Rules = 1,
    L2Sandbox = 2,
    L3TrustedAssembly = 3,
}

/// <summary>Declared dependency on another mod with a semantic version range.</summary>
public sealed record ModDependency(string ModId, string VersionRange, bool Optional);

/// <summary>Host decision for one requested mod capability. Only the host may grant capabilities.</summary>
public sealed record CapabilityGrant(string CapabilityId, bool Granted, string GrantedBy);

/// <summary>
/// Immutable mod manifest. Collections are defensively copied and equality is content based so callers cannot
/// mutate a validated manifest after construction.
/// </summary>
public sealed record ModManifest(
    string ModId,
    string Version,
    string ApiRange,
    ModTrustLevel TrustLevel,
    IReadOnlyList<ModDependency> Dependencies,
    IReadOnlyList<string> RequestedCapabilities,
    string ContentHash,
    IReadOnlyList<SchemaId> OwnedSchemas)
{
    private readonly IReadOnlyList<ModDependency>? _dependencies = ModContractCopy.ReadOnlyList(Dependencies);

    private readonly IReadOnlyList<string>? _requestedCapabilities =
        ModContractCopy.ReadOnlyList(RequestedCapabilities);

    private readonly IReadOnlyList<SchemaId>? _ownedSchemas = ModContractCopy.ReadOnlyList(OwnedSchemas);

    public IReadOnlyList<ModDependency> Dependencies
    {
        get => _dependencies!;
        init => _dependencies = ModContractCopy.ReadOnlyList(value);
    }

    public IReadOnlyList<string> RequestedCapabilities
    {
        get => _requestedCapabilities!;
        init => _requestedCapabilities = ModContractCopy.ReadOnlyList(value);
    }

    public IReadOnlyList<SchemaId> OwnedSchemas
    {
        get => _ownedSchemas!;
        init => _ownedSchemas = ModContractCopy.ReadOnlyList(value);
    }

    public bool Equals(ModManifest? other)
    {
        return other is not null &&
            string.Equals(ModId, other.ModId, StringComparison.Ordinal) &&
            string.Equals(Version, other.Version, StringComparison.Ordinal) &&
            string.Equals(ApiRange, other.ApiRange, StringComparison.Ordinal) &&
            TrustLevel == other.TrustLevel &&
            ModContractCopy.ListEquals(_dependencies, other._dependencies) &&
            ModContractCopy.ListEquals(_requestedCapabilities, other._requestedCapabilities) &&
            string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal) &&
            ModContractCopy.ListEquals(_ownedSchemas, other._ownedSchemas);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ModId, StringComparer.Ordinal);
        hash.Add(Version, StringComparer.Ordinal);
        hash.Add(ApiRange, StringComparer.Ordinal);
        hash.Add(TrustLevel);
        hash.Add(ModContractCopy.ListHashCode(_dependencies));
        hash.Add(ModContractCopy.ListHashCode(_requestedCapabilities));
        hash.Add(ContentHash, StringComparer.Ordinal);
        hash.Add(ModContractCopy.ListHashCode(_ownedSchemas));
        return hash.ToHashCode();
    }
}

/// <summary>Mod content kinds. Values are persisted and must not be renumbered.</summary>
public enum ModContentKind : byte
{
    Definition = 1,
    Rule = 2,
    DataAsset = 3,
}

/// <summary>
/// One schema-versioned content record. <see cref="Payload"/> is defensively copied and compared by content.
/// </summary>
public sealed record ModContentRecord(
    ModContentKind Kind,
    string NamespacedContentId,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload,
    bool RequiredForActivation)
{
    private readonly ReadOnlyMemory<byte> _payload = Payload.ToArray();

    public ReadOnlyMemory<byte> Payload
    {
        get => _payload;
        init => _payload = value.ToArray();
    }

    public bool Equals(ModContentRecord? other)
    {
        return other is not null &&
            Kind == other.Kind &&
            string.Equals(NamespacedContentId, other.NamespacedContentId, StringComparison.Ordinal) &&
            Schema == other.Schema &&
            SchemaVersion == other.SchemaVersion &&
            ModContractCopy.PayloadEquals(_payload, other._payload) &&
            RequiredForActivation == other.RequiredForActivation;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Kind);
        hash.Add(NamespacedContentId, StringComparer.Ordinal);
        hash.Add(Schema);
        hash.Add(SchemaVersion);
        hash.Add(ModContractCopy.PayloadHashCode(_payload));
        hash.Add(RequiredForActivation);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable mod package with manifest, content records, and safe relative file table. Collections and payloads
/// are defensively copied and equality is content based.
/// </summary>
public sealed record ModPackage(
    ModManifest Manifest,
    IReadOnlyList<ModContentRecord> Contents,
    IReadOnlyList<string> RelativeFilePaths)
{
    private readonly IReadOnlyList<ModContentRecord>? _contents = ModContractCopy.ReadOnlyList(Contents);

    private readonly IReadOnlyList<string>? _relativeFilePaths = ModContractCopy.ReadOnlyList(RelativeFilePaths);

    public IReadOnlyList<ModContentRecord> Contents
    {
        get => _contents!;
        init => _contents = ModContractCopy.ReadOnlyList(value);
    }

    public IReadOnlyList<string> RelativeFilePaths
    {
        get => _relativeFilePaths!;
        init => _relativeFilePaths = ModContractCopy.ReadOnlyList(value);
    }

    public bool Equals(ModPackage? other)
    {
        return other is not null &&
            Equals(Manifest, other.Manifest) &&
            ModContractCopy.ListEquals(_contents, other._contents) &&
            ModContractCopy.ListEquals(_relativeFilePaths, other._relativeFilePaths);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Manifest);
        hash.Add(ModContractCopy.ListHashCode(_contents));
        hash.Add(ModContractCopy.ListHashCode(_relativeFilePaths));
        return hash.ToHashCode();
    }
}

/// <summary>Stable validation or resolution diagnostic code, message, and related mod identifier.</summary>
public sealed record ModValidationDiagnostic(string Code, string Message, string? RelatedModId);

/// <summary>Package source contract. Implementations must not load scripts, assemblies, or read untrusted IO.</summary>
public interface IModPackageSource
{
    Result<ModPackage> Load(string modId, string version);
}

/// <summary>Stable diagnostic codes emitted by manifest/package validation and dependency resolution.</summary>
public static class ModDiagnosticCodes
{
    public const string InvalidManifest = "InvalidManifest";
    public const string InvalidPackage = "InvalidPackage";
    public const string InvalidInput = "InvalidInput";
    public const string InvalidModId = "InvalidModId";
    public const string InvalidVersion = "InvalidVersion";
    public const string InvalidApiRange = "InvalidApiRange";
    public const string IncompatibleApiVersion = "IncompatibleApiVersion";
    public const string InvalidHostApiVersion = "InvalidHostApiVersion";
    public const string InvalidTrustLevel = "InvalidTrustLevel";
    public const string UnsupportedTrustLevel = "UnsupportedTrustLevel";
    public const string TrustedAssemblyNotApproved = "TrustedAssemblyNotApproved";
    public const string InvalidContentHash = "InvalidContentHash";
    public const string ContentHashMismatch = "ContentHashMismatch";
    public const string InvalidDependencies = "InvalidDependencies";
    public const string InvalidDependency = "InvalidDependency";
    public const string DuplicateDependency = "DuplicateDependency";
    public const string SelfDependency = "SelfDependency";
    public const string InvalidVersionRange = "InvalidVersionRange";
    public const string InvalidCapabilities = "InvalidCapabilities";
    public const string InvalidCapability = "InvalidCapability";
    public const string DuplicateCapability = "DuplicateCapability";
    public const string UnknownCapability = "UnknownCapability";
    public const string CapabilityDenied = "CapabilityDenied";
    public const string UntrustedGrantAuthority = "UntrustedGrantAuthority";
    public const string ConflictingCapabilityGrant = "ConflictingCapabilityGrant";
    public const string InvalidHostPolicy = "InvalidHostPolicy";
    public const string InvalidOwnedSchemas = "InvalidOwnedSchemas";
    public const string EmptyOwnedSchemas = "EmptyOwnedSchemas";
    public const string InvalidOwnedSchema = "InvalidOwnedSchema";
    public const string DuplicateOwnedSchema = "DuplicateOwnedSchema";
    public const string InvalidContents = "InvalidContents";
    public const string InvalidContent = "InvalidContent";
    public const string InvalidContentKind = "InvalidContentKind";
    public const string InvalidContentId = "InvalidContentId";
    public const string InvalidContentNamespace = "InvalidContentNamespace";
    public const string DuplicateContentId = "DuplicateContentId";
    public const string InvalidContentSchema = "InvalidContentSchema";
    public const string InvalidContentSchemaVersion = "InvalidContentSchemaVersion";
    public const string UndeclaredContentSchema = "UndeclaredContentSchema";
    public const string EmptyContentPayload = "EmptyContentPayload";
    public const string InvalidFilePaths = "InvalidFilePaths";
    public const string InvalidRelativeFilePath = "InvalidRelativeFilePath";
    public const string DuplicateRelativeFilePath = "DuplicateRelativeFilePath";
    public const string InvalidPackageSet = "InvalidPackageSet";
    public const string NamespaceConflict = "NamespaceConflict";
    public const string SchemaConflict = "SchemaConflict";
    public const string ContentIdConflict = "ContentIdConflict";
    public const string MissingDependency = "MissingDependency";
    public const string VersionConflict = "VersionConflict";
    public const string DependencyCycle = "DependencyCycle";
    public const string OptionalDependencyMissing = "OptionalDependencyMissing";
    public const string ResolutionFailed = "ResolutionFailed";
}

/// <summary>Immutable validation result with normalized diagnostics and host capability decisions.</summary>
public sealed record ModValidationResult(
    IReadOnlyList<ModValidationDiagnostic> Diagnostics,
    IReadOnlyList<CapabilityGrant> CapabilityGrants)
{
    private readonly IReadOnlyList<ModValidationDiagnostic>? _diagnostics =
        ModDiagnosticOrder.Normalize(Diagnostics);

    private readonly IReadOnlyList<CapabilityGrant>? _capabilityGrants =
        ModContractCopy.ReadOnlyListOrEmpty(CapabilityGrants);

    public IReadOnlyList<ModValidationDiagnostic> Diagnostics
    {
        get => _diagnostics!;
        init => _diagnostics = ModDiagnosticOrder.Normalize(value);
    }

    public IReadOnlyList<CapabilityGrant> CapabilityGrants
    {
        get => _capabilityGrants!;
        init => _capabilityGrants = ModContractCopy.ReadOnlyListOrEmpty(value);
    }

    public bool IsValid => Diagnostics.Count == 0;

    public bool Equals(ModValidationResult? other)
    {
        return other is not null &&
            ModContractCopy.ListEquals(Diagnostics, other.Diagnostics) &&
            ModContractCopy.ListEquals(CapabilityGrants, other.CapabilityGrants);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ModContractCopy.ListHashCode(Diagnostics));
        hash.Add(ModContractCopy.ListHashCode(CapabilityGrants));
        return hash.ToHashCode();
    }
}

/// <summary>
/// Strict SemVer 2.0.0 version value. Parsing enforces canonical major.minor.patch with optional prerelease and
/// build metadata. <see cref="CompareTo"/> implements SemVer precedence and ignores build metadata.
/// </summary>
public readonly record struct ModSemanticVersion(
    int Major,
    int Minor,
    int Patch,
    string? Prerelease,
    string? BuildMetadata) : IComparable<ModSemanticVersion>
{
    public ModSemanticVersion(int major, int minor, int patch)
        : this(major, minor, patch, null, null)
    {
    }

    public bool IsValid =>
        Major >= 0 &&
        Minor >= 0 &&
        Patch >= 0 &&
        IsValidIdentifierSet(Prerelease, allowLeadingZeros: false) &&
        IsValidIdentifierSet(BuildMetadata, allowLeadingZeros: true);

    public static Result<ModSemanticVersion> Parse(string? text)
    {
        if (TryParse(text, out ModSemanticVersion version))
        {
            return Result<ModSemanticVersion>.Success(version);
        }

        return Result<ModSemanticVersion>.Failure(new GsrError(
            ErrorCode.ValidationFailed,
            "Mod semantic version is not valid.",
            FormattableString.Invariant($"Version: '{text ?? "<null>"}'.")));
    }

    public static bool TryParse(string? text, out ModSemanticVersion version)
    {
        version = default(ModSemanticVersion);
        if (string.IsNullOrEmpty(text) || !string.Equals(text, text.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        int plusIndex = text.IndexOf('+');
        string coreAndPrerelease = plusIndex >= 0 ? text[..plusIndex] : text;
        string? buildMetadata = plusIndex >= 0 ? text[(plusIndex + 1)..] : null;
        if (buildMetadata is not null && !IsValidIdentifierSet(buildMetadata, allowLeadingZeros: true))
        {
            return false;
        }

        int dashIndex = coreAndPrerelease.IndexOf('-');
        string core = dashIndex >= 0 ? coreAndPrerelease[..dashIndex] : coreAndPrerelease;
        string? prerelease = dashIndex >= 0 ? coreAndPrerelease[(dashIndex + 1)..] : null;
        if (prerelease is not null && !IsValidIdentifierSet(prerelease, allowLeadingZeros: false))
        {
            return false;
        }

        string[] parts = core.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        if (!TryParseCoreNumber(parts[0], out int major) ||
            !TryParseCoreNumber(parts[1], out int minor) ||
            !TryParseCoreNumber(parts[2], out int patch))
        {
            return false;
        }

        version = new ModSemanticVersion(major, minor, patch, prerelease, buildMetadata);
        return true;
    }

    public int CompareTo(ModSemanticVersion other)
    {
        int comparison = Major.CompareTo(other.Major);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = Minor.CompareTo(other.Minor);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = Patch.CompareTo(other.Patch);
        if (comparison != 0)
        {
            return comparison;
        }

        bool hasPrerelease = !string.IsNullOrEmpty(Prerelease);
        bool otherHasPrerelease = !string.IsNullOrEmpty(other.Prerelease);
        if (!hasPrerelease && !otherHasPrerelease)
        {
            return 0;
        }

        if (!hasPrerelease)
        {
            return 1;
        }

        if (!otherHasPrerelease)
        {
            return -1;
        }

        string[] left = Prerelease!.Split('.');
        string[] right = other.Prerelease!.Split('.');
        int count = Math.Min(left.Length, right.Length);
        for (int index = 0; index < count; index++)
        {
            comparison = ComparePrereleaseIdentifier(left[index], right[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    public override string ToString()
    {
        string core = FormattableString.Invariant($"{Major}.{Minor}.{Patch}");
        if (Prerelease is not null)
        {
            core += "-" + Prerelease;
        }

        if (BuildMetadata is not null)
        {
            core += "+" + BuildMetadata;
        }

        return core;
    }

    private static bool TryParseCoreNumber(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        if (text.Length > 1 && text[0] == '0')
        {
            return false;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;
    }

    private static bool IsValidIdentifierSet(string? value, bool allowLeadingZeros)
    {
        if (value is null)
        {
            return true;
        }

        if (value.Length == 0)
        {
            return false;
        }

        string[] identifiers = value.Split('.');
        for (int index = 0; index < identifiers.Length; index++)
        {
            string identifier = identifiers[index];
            if (identifier.Length == 0)
            {
                return false;
            }

            bool allDigits = true;
            for (int characterIndex = 0; characterIndex < identifier.Length; characterIndex++)
            {
                char character = identifier[characterIndex];
                bool isDigit = character is >= '0' and <= '9';
                bool isLetter = character is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
                if (!isDigit && !isLetter && character != '-')
                {
                    return false;
                }

                if (!isDigit)
                {
                    allDigits = false;
                }
            }

            if (!allowLeadingZeros && allDigits && identifier.Length > 1 && identifier[0] == '0')
            {
                return false;
            }
        }

        return true;
    }

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        bool leftNumeric = IsNumericIdentifier(left);
        bool rightNumeric = IsNumericIdentifier(right);
        if (leftNumeric && rightNumeric)
        {
            string leftNormalized = left.TrimStart('0');
            string rightNormalized = right.TrimStart('0');
            if (leftNormalized.Length == 0)
            {
                leftNormalized = "0";
            }

            if (rightNormalized.Length == 0)
            {
                rightNormalized = "0";
            }

            int lengthComparison = leftNormalized.Length.CompareTo(rightNormalized.Length);
            return lengthComparison != 0
                ? lengthComparison
                : string.CompareOrdinal(leftNormalized, rightNormalized);
        }

        if (leftNumeric)
        {
            return -1;
        }

        if (rightNumeric)
        {
            return 1;
        }

        return string.CompareOrdinal(left, right);
    }

    private static bool IsNumericIdentifier(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Bounded semantic version range. Supports exact versions, comparator sets with >=, &lt;=, &gt;, &lt;, =,
/// bracket ranges <c>[a,b)</c>/<c>(a,b]</c>/<c>[a,b]</c>/<c>(a,b)</c>, caret, tilde, and x/* wildcard
/// components. Unbounded or malformed ranges are rejected. Matching uses SemVer precedence (build ignored).
/// </summary>
public sealed class ModVersionRange
{
    private readonly ModSemanticVersion _lowerBound;
    private readonly bool _lowerInclusive;
    private readonly ModSemanticVersion _upperBound;
    private readonly bool _upperInclusive;

    private ModVersionRange(
        ModSemanticVersion lowerBound,
        bool lowerInclusive,
        ModSemanticVersion upperBound,
        bool upperInclusive)
    {
        _lowerBound = lowerBound;
        _lowerInclusive = lowerInclusive;
        _upperBound = upperBound;
        _upperInclusive = upperInclusive;
    }

    public ModSemanticVersion LowerBound => _lowerBound;

    public bool LowerInclusive => _lowerInclusive;

    public ModSemanticVersion UpperBound => _upperBound;

    public bool UpperInclusive => _upperInclusive;

    public bool IsExact =>
        _lowerBound.CompareTo(_upperBound) == 0 && _lowerInclusive && _upperInclusive;

    public string CanonicalText
    {
        get
        {
            if (IsExact)
            {
                return _lowerBound.ToString();
            }

            string lowerBracket = _lowerInclusive ? "[" : "(";
            string upperBracket = _upperInclusive ? "]" : ")";
            return string.Concat(lowerBracket, _lowerBound.ToString(), ",", _upperBound.ToString(), upperBracket);
        }
    }

    public static Result<ModVersionRange> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Failure("Mod version range is empty.", text);
        }

        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return Failure("Mod version range is empty.", text);
        }

        char first = trimmed[0];
        if (first is '[' or '(')
        {
            return ParseBracketRange(trimmed, text);
        }

        if (first is ']' or ')')
        {
            return Failure("Mod version range has an unmatched closing bracket.", text);
        }

        if (first is '^' or '~')
        {
            return ParseCaretOrTilde(trimmed, text);
        }

        return ParseComparatorSet(trimmed, text);
    }

    public bool IsSatisfiedBy(ModSemanticVersion version)
    {
        if (!version.IsValid)
        {
            return false;
        }

        int lowerComparison = version.CompareTo(_lowerBound);
        if (lowerComparison < 0 || (lowerComparison == 0 && !_lowerInclusive))
        {
            return false;
        }

        int upperComparison = version.CompareTo(_upperBound);
        return upperComparison <= 0 && (upperComparison != 0 || _upperInclusive);
    }

    public Result<bool> Matches(string? versionText)
    {
        Result<ModSemanticVersion> parsed = ModSemanticVersion.Parse(versionText);
        if (!parsed.IsSuccess)
        {
            return Result<bool>.Failure(parsed.Error);
        }

        return Result<bool>.Success(IsSatisfiedBy(parsed.Value));
    }

    public override string ToString() => CanonicalText;

    private static Result<ModVersionRange> ParseBracketRange(string trimmed, string? original)
    {
        char closing = trimmed[^1];
        if (closing is not (']' or ')'))
        {
            return Failure("Bracket version range must end with ']' or ')'.", original);
        }

        string inner = trimmed[1..^1].Trim();
        int commaIndex = inner.IndexOf(',');
        if (commaIndex < 0 || inner.IndexOf(',', commaIndex + 1) >= 0)
        {
            return Failure("Bracket version range must contain exactly one comma.", original);
        }

        string lowerText = inner[..commaIndex].Trim();
        string upperText = inner[(commaIndex + 1)..].Trim();
        if (lowerText.Length == 0 || upperText.Length == 0)
        {
            return Failure("Bracket version range must declare both lower and upper bounds.", original);
        }

        if (!ModSemanticVersion.TryParse(lowerText, out ModSemanticVersion lower))
        {
            return Failure("Bracket version range lower bound is not a valid semantic version.", original);
        }

        if (!ModSemanticVersion.TryParse(upperText, out ModSemanticVersion upper))
        {
            return Failure("Bracket version range upper bound is not a valid semantic version.", original);
        }

        return CreateValidated(
            lower,
            trimmed[0] == '[',
            upper,
            closing == ']',
            original);
    }

    private static Result<ModVersionRange> ParseCaretOrTilde(string trimmed, string? original)
    {
        char sigil = trimmed[0];
        string versionText = trimmed[1..].Trim();
        if (versionText.Length == 0)
        {
            return Failure("Caret or tilde version range is missing its version.", original);
        }

        if (!ModSemanticVersion.TryParse(versionText, out ModSemanticVersion version))
        {
            return Failure("Caret or tilde version range contains an invalid semantic version.", original);
        }

        ModSemanticVersion upper;
        if (sigil == '^')
        {
            if (version.Major > 0)
            {
                if (version.Major == int.MaxValue)
                {
                    return Failure("Caret version range upper bound overflows.", original);
                }

                upper = new ModSemanticVersion(version.Major + 1, 0, 0);
            }
            else if (version.Minor > 0)
            {
                if (version.Minor == int.MaxValue)
                {
                    return Failure("Caret version range upper bound overflows.", original);
                }

                upper = new ModSemanticVersion(0, version.Minor + 1, 0);
            }
            else
            {
                if (version.Patch == int.MaxValue)
                {
                    return Failure("Caret version range upper bound overflows.", original);
                }

                upper = new ModSemanticVersion(0, 0, version.Patch + 1);
            }
        }
        else
        {
            if (version.Minor == int.MaxValue)
            {
                return Failure("Tilde version range upper bound overflows.", original);
            }

            upper = new ModSemanticVersion(version.Major, version.Minor + 1, 0);
        }

        return CreateValidated(version, lowerInclusive: true, upper, upperInclusive: false, original);
    }

    private static Result<ModVersionRange> ParseComparatorSet(string trimmed, string? original)
    {
        string normalized = trimmed.Replace(',', ' ');
        string[] tokens = normalized.Split(
            new[] { ' ', '\t', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return Failure("Mod version range is empty.", original);
        }

        List<VersionBound> lowerBounds = new();
        List<VersionBound> upperBounds = new();
        for (int index = 0; index < tokens.Length; index++)
        {
            string token = tokens[index];
            if (token.Contains('^', StringComparison.Ordinal) ||
                token.Contains('~', StringComparison.Ordinal) ||
                token.Contains('|', StringComparison.Ordinal))
            {
                return Failure("Unsupported syntax in mod version range.", original);
            }

            string? matchedOperator = MatchOperator(token);
            if (matchedOperator is not null)
            {
                string operand = token[matchedOperator.Length..];
                if (operand.Length == 0)
                {
                    index++;
                    if (index >= tokens.Length || MatchOperator(tokens[index]) is not null)
                    {
                        return Failure("Comparator operator is missing its version operand.", original);
                    }

                    operand = tokens[index];
                }

                if (!ModSemanticVersion.TryParse(operand, out ModSemanticVersion comparatorVersion))
                {
                    return Failure("Comparator operand is not a valid semantic version.", original);
                }

                AddComparator(matchedOperator, comparatorVersion, lowerBounds, upperBounds);
                continue;
            }

            if (ModSemanticVersion.TryParse(token, out ModSemanticVersion exactVersion))
            {
                lowerBounds.Add(new VersionBound(exactVersion, true));
                upperBounds.Add(new VersionBound(exactVersion, true));
                continue;
            }

            Result<(ModSemanticVersion Lower, ModSemanticVersion Upper)> wildcardResult =
                ParseWildcard(token);
            if (!wildcardResult.IsSuccess)
            {
                return Failure(wildcardResult.Error.Message, original);
            }

            lowerBounds.Add(new VersionBound(wildcardResult.Value.Lower, true));
            upperBounds.Add(new VersionBound(wildcardResult.Value.Upper, false));
        }

        if (lowerBounds.Count == 0 || upperBounds.Count == 0)
        {
            return Failure("Mod version range is unbounded; both lower and upper bounds are required.", original);
        }

        ModSemanticVersion effectiveLower = SelectMaximumLower(lowerBounds, out bool lowerInclusive);
        ModSemanticVersion effectiveUpper = SelectMinimumUpper(upperBounds, out bool upperInclusive);
        return CreateValidated(effectiveLower, lowerInclusive, effectiveUpper, upperInclusive, original);
    }

    private static string? MatchOperator(string token)
    {
        if (token.StartsWith(">=", StringComparison.Ordinal) ||
            token.StartsWith("<=", StringComparison.Ordinal))
        {
            return token[..2];
        }

        if (token.StartsWith(">", StringComparison.Ordinal) ||
            token.StartsWith("<", StringComparison.Ordinal) ||
            token.StartsWith("=", StringComparison.Ordinal))
        {
            return token[..1];
        }

        return null;
    }

    private static void AddComparator(
        string matchedOperator,
        ModSemanticVersion version,
        List<VersionBound> lowerBounds,
        List<VersionBound> upperBounds)
    {
        switch (matchedOperator)
        {
            case ">=":
                lowerBounds.Add(new VersionBound(version, true));
                break;
            case ">":
                lowerBounds.Add(new VersionBound(version, false));
                break;
            case "<=":
                upperBounds.Add(new VersionBound(version, true));
                break;
            case "<":
                upperBounds.Add(new VersionBound(version, false));
                break;
            default:
                lowerBounds.Add(new VersionBound(version, true));
                upperBounds.Add(new VersionBound(version, true));
                break;
        }
    }

    private static Result<(ModSemanticVersion Lower, ModSemanticVersion Upper)> ParseWildcard(string token)
    {
        if (!token.Contains('x', StringComparison.Ordinal) &&
            !token.Contains('X', StringComparison.Ordinal) &&
            !token.Contains('*', StringComparison.Ordinal))
        {
            return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Version token is not a valid semantic version."));
        }

        string[] parts = token.Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Wildcard version range must use at least one concrete version component."));
        }

        int wildcardIndex = -1;
        for (int index = 0; index < parts.Length; index++)
        {
            string part = parts[index];
            bool isWildcard = part is "x" or "X" or "*";
            if (wildcardIndex < 0)
            {
                if (isWildcard)
                {
                    wildcardIndex = index;
                }
                else if (!TryParseCorePart(part, out _))
                {
                    return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Wildcard version range contains an invalid concrete component."));
                }
            }
            else if (!isWildcard)
            {
                return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Wildcard version range components after a wildcard must also be wildcards."));
            }
        }

        if (wildcardIndex <= 0)
        {
            return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Wildcard version range is unbounded without a concrete major or minor component."));
        }

        if (!TryParseCorePart(parts[0], out int major))
        {
            return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Wildcard version range major component is invalid."));
        }

        if (wildcardIndex == 1)
        {
            if (major == int.MaxValue)
            {
                return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Wildcard version range upper bound overflows."));
            }

            return Result<(ModSemanticVersion, ModSemanticVersion)>.Success((
                new ModSemanticVersion(major, 0, 0),
                new ModSemanticVersion(major + 1, 0, 0)));
        }

        if (!TryParseCorePart(parts[1], out int minor))
        {
            return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Wildcard version range minor component is invalid."));
        }

        if (minor == int.MaxValue)
        {
            return Result<(ModSemanticVersion, ModSemanticVersion)>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Wildcard version range upper bound overflows."));
        }

        return Result<(ModSemanticVersion, ModSemanticVersion)>.Success((
            new ModSemanticVersion(major, minor, 0),
            new ModSemanticVersion(major, minor + 1, 0)));
    }

    private static bool TryParseCorePart(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] is < '0' or > '9')
            {
                return false;
            }
        }

        if (text.Length > 1 && text[0] == '0')
        {
            return false;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 0;
    }

    private static ModSemanticVersion SelectMaximumLower(List<VersionBound> bounds, out bool inclusive)
    {
        ModSemanticVersion selected = bounds[0].Version;
        inclusive = bounds[0].Inclusive;
        for (int index = 1; index < bounds.Count; index++)
        {
            VersionBound candidate = bounds[index];
            int comparison = candidate.Version.CompareTo(selected);
            if (comparison > 0)
            {
                selected = candidate.Version;
                inclusive = candidate.Inclusive;
            }
            else if (comparison == 0)
            {
                inclusive = inclusive && candidate.Inclusive;
                if (string.CompareOrdinal(candidate.Version.ToString(), selected.ToString()) > 0)
                {
                    selected = candidate.Version;
                }
            }
        }

        return selected;
    }

    private static ModSemanticVersion SelectMinimumUpper(List<VersionBound> bounds, out bool inclusive)
    {
        ModSemanticVersion selected = bounds[0].Version;
        inclusive = bounds[0].Inclusive;
        for (int index = 1; index < bounds.Count; index++)
        {
            VersionBound candidate = bounds[index];
            int comparison = candidate.Version.CompareTo(selected);
            if (comparison < 0)
            {
                selected = candidate.Version;
                inclusive = candidate.Inclusive;
            }
            else if (comparison == 0)
            {
                inclusive = inclusive && candidate.Inclusive;
                if (string.CompareOrdinal(candidate.Version.ToString(), selected.ToString()) < 0)
                {
                    selected = candidate.Version;
                }
            }
        }

        return selected;
    }

    private static Result<ModVersionRange> CreateValidated(
        ModSemanticVersion lower,
        bool lowerInclusive,
        ModSemanticVersion upper,
        bool upperInclusive,
        string? original)
    {
        if (!lower.IsValid || !upper.IsValid)
        {
            return Failure("Mod version range contains an invalid semantic version.", original);
        }

        int comparison = lower.CompareTo(upper);
        if (comparison > 0 || (comparison == 0 && (!lowerInclusive || !upperInclusive)))
        {
            return Failure("Mod version range is empty.", original);
        }

        return Result<ModVersionRange>.Success(new ModVersionRange(lower, lowerInclusive, upper, upperInclusive));
    }

    private static Result<ModVersionRange> Failure(string message, string? original)
    {
        return Result<ModVersionRange>.Failure(new GsrError(
            ErrorCode.ValidationFailed,
            message,
            FormattableString.Invariant($"Range: '{original ?? "<null>"}'.")));
    }

    private readonly record struct VersionBound(ModSemanticVersion Version, bool Inclusive);
}

/// <summary>Host API range compatibility checks shared by validation, source, and dependency resolution.</summary>
public static class ModVersionCompatibility
{
    public static Result<Unit> ValidateApiCompatibility(string? apiRange, ModSemanticVersion hostApiVersion)
    {
        if (!hostApiVersion.IsValid)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Host API version is not a valid semantic version.",
                FormattableString.Invariant($"HostApiVersion: '{hostApiVersion}'.")));
        }

        Result<ModVersionRange> rangeResult = ModVersionRange.Parse(apiRange);
        if (!rangeResult.IsSuccess)
        {
            return Result<Unit>.Failure(rangeResult.Error);
        }

        if (!rangeResult.Value.IsSatisfiedBy(hostApiVersion))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Host API version is outside the mod manifest API range.",
                FormattableString.Invariant(
                    $"HostApiVersion: '{hostApiVersion}'; ApiRange: '{apiRange}'; Range: '{rangeResult.Value.CanonicalText}'.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>
/// Host capability policy: known capabilities, explicit host grants, and the trusted host authority identifier.
/// Mods cannot add grants or choose GrantedBy; validation rejects grants not issued by this host authority.
/// </summary>
public sealed class ModHostCapabilityPolicy
{
    public const string DefaultHostAuthorityId = "host";

    public ModHostCapabilityPolicy(
        IEnumerable<string>? knownCapabilities = null,
        IEnumerable<CapabilityGrant>? grants = null,
        string? hostAuthorityId = null)
    {
        HostAuthorityId = hostAuthorityId ?? DefaultHostAuthorityId;
        KnownCapabilities = CopyKnownCapabilities(knownCapabilities);
        Grants = CopyGrants(grants);
    }

    public string HostAuthorityId { get; }

    public IReadOnlyList<string> KnownCapabilities { get; }

    public IReadOnlyList<CapabilityGrant> Grants { get; }

    private static IReadOnlyList<string> CopyKnownCapabilities(IEnumerable<string>? source)
    {
        if (source is null)
        {
            return Array.AsReadOnly(Array.Empty<string>());
        }

        List<string> copy = new();
        foreach (string capability in source)
        {
            copy.Add(capability);
        }

        copy.Sort(StringComparer.Ordinal);
        return Array.AsReadOnly(copy.ToArray());
    }

    private static IReadOnlyList<CapabilityGrant> CopyGrants(IEnumerable<CapabilityGrant>? source)
    {
        if (source is null)
        {
            return Array.AsReadOnly(Array.Empty<CapabilityGrant>());
        }

        List<CapabilityGrant> copy = new();
        foreach (CapabilityGrant grant in source)
        {
            copy.Add(grant);
        }

        copy.Sort(static (left, right) =>
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            int comparison = string.CompareOrdinal(left.CapabilityId, right.CapabilityId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.GrantedBy, right.GrantedBy);
            if (comparison != 0)
            {
                return comparison;
            }

            return left.Granted.CompareTo(right.Granted);
        });
        return Array.AsReadOnly(copy.ToArray());
    }
}

/// <summary>
/// Deterministic SHA-256 content hash over package manifest metadata, content records, and relative file paths.
/// Format is <c>sha256:&lt;64 lowercase hex&gt;</c>; raw 64 lowercase hex is accepted when normalizing.
/// </summary>
public static class ModContentHash
{
    private const string HashDomain = "GSR-MOD-CONTENT";
    private const int EncodingVersion = 1;

    public static string Compute(ModPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        ModManifest manifest = package.Manifest
            ?? throw new ArgumentException("Mod package manifest is null.", nameof(package));

        ModCanonicalWriter writer = new();
        writer.WriteString(HashDomain);
        writer.WriteInt32(EncodingVersion);
        writer.WriteString(manifest.ModId);
        writer.WriteString(manifest.Version);
        writer.WriteString(manifest.ApiRange);
        writer.WriteByte((byte)manifest.TrustLevel);

        WriteDependencies(writer, manifest.Dependencies);
        WriteRequestedCapabilities(writer, manifest.RequestedCapabilities);
        WriteOwnedSchemas(writer, manifest.OwnedSchemas);
        WriteContents(writer, package.Contents);
        WriteRelativePaths(writer, package.RelativeFilePaths);

        byte[] digest = SHA256.HashData(writer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    public static bool TryNormalize(string? contentHash, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(contentHash))
        {
            return false;
        }

        string hex;
        if (contentHash.StartsWith("sha256:", StringComparison.Ordinal))
        {
            hex = contentHash[7..];
        }
        else
        {
            hex = contentHash;
        }

        if (hex.Length != 64)
        {
            return false;
        }

        for (int index = 0; index < hex.Length; index++)
        {
            char character = hex[index];
            if (character is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        normalized = "sha256:" + hex;
        return true;
    }

    public static bool IsValid(string? contentHash) => TryNormalize(contentHash, out _);

    private static void WriteDependencies(ModCanonicalWriter writer, IReadOnlyList<ModDependency>? dependencies)
    {
        IReadOnlyList<ModDependency> source = dependencies ?? Array.Empty<ModDependency>();
        ModDependency?[] sorted = new ModDependency?[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            sorted[index] = source[index];
        }

        Array.Sort(sorted, CompareDependencies);
        writer.WriteInt32(sorted.Length);
        for (int index = 0; index < sorted.Length; index++)
        {
            ModDependency? dependency = sorted[index];
            writer.WriteBoolean(dependency is not null);
            if (dependency is null)
            {
                continue;
            }

            writer.WriteString(dependency.ModId);
            writer.WriteString(dependency.VersionRange);
            writer.WriteBoolean(dependency.Optional);
        }
    }

    private static void WriteRequestedCapabilities(ModCanonicalWriter writer, IReadOnlyList<string>? capabilities)
    {
        IReadOnlyList<string> source = capabilities ?? Array.Empty<string>();
        string?[] sorted = new string?[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            sorted[index] = source[index];
        }

        Array.Sort(sorted, StringComparer.Ordinal);
        writer.WriteInt32(sorted.Length);
        for (int index = 0; index < sorted.Length; index++)
        {
            writer.WriteString(sorted[index]);
        }
    }

    private static void WriteOwnedSchemas(ModCanonicalWriter writer, IReadOnlyList<SchemaId>? schemas)
    {
        IReadOnlyList<SchemaId> source = schemas ?? Array.Empty<SchemaId>();
        SchemaId[] sorted = new SchemaId[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            sorted[index] = source[index];
        }

        Array.Sort(sorted, static (left, right) => string.CompareOrdinal(left.Value, right.Value));
        writer.WriteInt32(sorted.Length);
        for (int index = 0; index < sorted.Length; index++)
        {
            writer.WriteString(sorted[index].Value);
        }
    }

    private static void WriteContents(ModCanonicalWriter writer, IReadOnlyList<ModContentRecord>? contents)
    {
        IReadOnlyList<ModContentRecord> source = contents ?? Array.Empty<ModContentRecord>();
        ModContentRecord?[] sorted = new ModContentRecord?[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            sorted[index] = source[index];
        }

        Array.Sort(sorted, CompareContents);
        writer.WriteInt32(sorted.Length);
        for (int index = 0; index < sorted.Length; index++)
        {
            ModContentRecord? content = sorted[index];
            writer.WriteBoolean(content is not null);
            if (content is null)
            {
                continue;
            }

            writer.WriteByte((byte)content.Kind);
            writer.WriteString(content.NamespacedContentId);
            writer.WriteString(content.Schema.Value);
            writer.WriteInt32(content.SchemaVersion);
            writer.WriteBoolean(content.RequiredForActivation);
            writer.WriteBytes(content.Payload.Span);
        }
    }

    private static void WriteRelativePaths(ModCanonicalWriter writer, IReadOnlyList<string>? paths)
    {
        IReadOnlyList<string> source = paths ?? Array.Empty<string>();
        string?[] sorted = new string?[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            sorted[index] = source[index];
        }

        Array.Sort(sorted, StringComparer.Ordinal);
        writer.WriteInt32(sorted.Length);
        for (int index = 0; index < sorted.Length; index++)
        {
            writer.WriteString(sorted[index]);
        }
    }

    private static int CompareDependencies(ModDependency? left, ModDependency? right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        int comparison = string.CompareOrdinal(left.ModId, right.ModId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.VersionRange, right.VersionRange);
        return comparison != 0 ? comparison : left.Optional.CompareTo(right.Optional);
    }

    private static int CompareContents(ModContentRecord? left, ModContentRecord? right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        int comparison = string.CompareOrdinal(left.NamespacedContentId, right.NamespacedContentId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = ((byte)left.Kind).CompareTo((byte)right.Kind);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        return comparison != 0 ? comparison : left.RequiredForActivation.CompareTo(right.RequiredForActivation);
    }
}

/// <summary>
/// Pure validation for mod manifests and packages. Always returns all diagnostics in stable order; validation
/// never executes content, loads assemblies, or reads files/network resources.
/// </summary>
public static class ModPackageValidator
{
    public static ModValidationResult ValidateHost(
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy? capabilityPolicy)
    {
        List<ModValidationDiagnostic> diagnostics = new();
        if (!hostApiVersion.IsValid)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidHostApiVersion,
                FormattableString.Invariant($"Host API version '{hostApiVersion}' is not a valid semantic version."),
                null));
        }

        ValidatePolicy(capabilityPolicy, null, diagnostics);
        return new ModValidationResult(diagnostics, Array.Empty<CapabilityGrant>());
    }

    public static ModValidationResult ValidateManifest(
        ModManifest? manifest,
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy? capabilityPolicy)
    {
        List<ModValidationDiagnostic> diagnostics = new();
        List<CapabilityGrant> grants = new();
        if (manifest is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidManifest,
                "Mod manifest is null.",
                null));
            return new ModValidationResult(diagnostics, grants);
        }

        string? relatedModId = string.IsNullOrWhiteSpace(manifest.ModId) ? null : manifest.ModId;
        bool hostVersionValid = hostApiVersion.IsValid;
        if (!hostVersionValid)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidHostApiVersion,
                FormattableString.Invariant($"Host API version '{hostApiVersion}' is not a valid semantic version."),
                relatedModId));
        }

        ValidatePolicy(capabilityPolicy, relatedModId, diagnostics);
        ValidateModId(manifest.ModId, diagnostics, relatedModId);
        ValidateVersion(manifest.Version, diagnostics, relatedModId);
        ValidateApiRange(manifest.ApiRange, hostVersionValid ? hostApiVersion : null, diagnostics, relatedModId);
        ValidateTrustLevel(manifest.TrustLevel, diagnostics, relatedModId);
        ValidateContentHashFormat(manifest.ContentHash, diagnostics, relatedModId);
        ValidateDependencies(manifest, diagnostics, relatedModId);
        ValidateCapabilities(manifest, capabilityPolicy, diagnostics, grants, relatedModId);
        ValidateOwnedSchemas(manifest.OwnedSchemas, diagnostics, relatedModId);
        return new ModValidationResult(diagnostics, grants);
    }

    public static ModValidationResult ValidatePackage(
        ModPackage? package,
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy? capabilityPolicy)
    {
        if (package is null)
        {
            return new ModValidationResult(
                new[]
                {
                    new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidPackage,
                        "Mod package is null.",
                        null),
                },
                Array.Empty<CapabilityGrant>());
        }

        ModManifest? manifest = package.Manifest;
        ModValidationResult manifestResult = ValidateManifest(manifest, hostApiVersion, capabilityPolicy);
        List<ModValidationDiagnostic> diagnostics = new(manifestResult.Diagnostics);
        List<CapabilityGrant> grants = new(manifestResult.CapabilityGrants);
        string? relatedModId = manifest is null || string.IsNullOrWhiteSpace(manifest.ModId)
            ? null
            : manifest.ModId;

        ValidateContents(package, manifest, diagnostics, relatedModId);
        ValidateRelativeFilePaths(package.RelativeFilePaths, diagnostics, relatedModId);

        if (manifest is not null &&
            ModContentHash.TryNormalize(manifest.ContentHash, out string normalizedHash) &&
            CanComputeContentHash(package, manifest))
        {
            string computedHash = ModContentHash.Compute(package);
            if (!string.Equals(normalizedHash, computedHash, StringComparison.Ordinal))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.ContentHashMismatch,
                    FormattableString.Invariant(
                        $"Manifest ContentHash '{manifest.ContentHash}' does not match computed package content hash '{computedHash}'."),
                    relatedModId));
            }
        }

        return new ModValidationResult(diagnostics, grants);
    }

    private static void ValidatePolicy(
        ModHostCapabilityPolicy? policy,
        string? relatedModId,
        List<ModValidationDiagnostic> diagnostics)
    {
        if (policy is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidHostPolicy,
                "Host capability policy is null.",
                relatedModId));
            return;
        }

        if (string.IsNullOrWhiteSpace(policy.HostAuthorityId))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidHostPolicy,
                "Host capability policy authority identifier is empty.",
                relatedModId));
        }

        if (policy.KnownCapabilities is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidHostPolicy,
                "Host capability policy known capability list is null.",
                relatedModId));
        }
        else
        {
            foreach (string? capability in policy.KnownCapabilities)
            {
                if (!ModIdentifierRules.IsCanonicalCapability(capability))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidHostPolicy,
                        FormattableString.Invariant(
                            $"Host capability policy contains invalid known capability '{capability ?? "<null>"}'."),
                        relatedModId));
                }
            }
        }

        if (policy.Grants is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidHostPolicy,
                "Host capability policy grant list is null.",
                relatedModId));
            return;
        }

        foreach (CapabilityGrant? grant in policy.Grants)
        {
            if (grant is null)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidHostPolicy,
                    "Host capability policy contains a null capability grant.",
                    relatedModId));
                continue;
            }

            if (!ModIdentifierRules.IsCanonicalCapability(grant.CapabilityId))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidHostPolicy,
                    FormattableString.Invariant(
                        $"Host capability policy contains invalid grant capability '{grant.CapabilityId ?? "<null>"}'."),
                    relatedModId));
                continue;
            }

            bool authorityMatchesHost = string.Equals(
                grant.GrantedBy,
                policy.HostAuthorityId,
                StringComparison.Ordinal);
            bool authorityMatchesMod = relatedModId is not null &&
                string.Equals(grant.GrantedBy, relatedModId, StringComparison.Ordinal);
            if (!authorityMatchesHost || authorityMatchesMod)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.UntrustedGrantAuthority,
                    FormattableString.Invariant(
                        $"Capability grant for '{grant.CapabilityId}' has untrusted authority '{grant.GrantedBy ?? "<null>"}'; only host authority '{policy.HostAuthorityId}' may grant capabilities."),
                    relatedModId));
            }
        }
    }

    private static void ValidateModId(
        string? modId,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (!ModIdentifierRules.IsCanonicalModId(modId))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidModId,
                FormattableString.Invariant($"Mod identifier '{modId ?? "<null>"}' is not canonical."),
                relatedModId));
        }
    }

    private static void ValidateVersion(
        string? version,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (!ModSemanticVersion.TryParse(version, out _))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidVersion,
                FormattableString.Invariant(
                    $"Mod version '{version ?? "<null>"}' is not a valid semantic version."),
                relatedModId));
        }
    }

    private static void ValidateApiRange(
        string? apiRange,
        ModSemanticVersion? hostApiVersion,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        Result<ModVersionRange> rangeResult = ModVersionRange.Parse(apiRange);
        if (!rangeResult.IsSuccess)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidApiRange,
                FormattableString.Invariant(
                    $"Mod API range '{apiRange ?? "<null>"}' is invalid: {rangeResult.Error.Message}"),
                relatedModId));
            return;
        }

        if (hostApiVersion is not null && !rangeResult.Value.IsSatisfiedBy(hostApiVersion.Value))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.IncompatibleApiVersion,
                FormattableString.Invariant(
                    $"Host API version '{hostApiVersion.Value}' is outside mod API range '{rangeResult.Value.CanonicalText}'."),
                relatedModId));
        }
    }

    private static void ValidateTrustLevel(
        ModTrustLevel trustLevel,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        switch (trustLevel)
        {
            case ModTrustLevel.L0Data:
            case ModTrustLevel.L1Rules:
                return;
            case ModTrustLevel.L2Sandbox:
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.UnsupportedTrustLevel,
                    "Mod trust level L2Sandbox is not approved; L2 script execution is disabled in this release.",
                    relatedModId));
                return;
            case ModTrustLevel.L3TrustedAssembly:
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.TrustedAssemblyNotApproved,
                    "Mod trust level L3TrustedAssembly is not approved; trusted in-process assemblies are rejected by default.",
                    relatedModId));
                return;
            default:
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidTrustLevel,
                    FormattableString.Invariant($"Mod trust level value {(byte)trustLevel} is not defined."),
                    relatedModId));
                return;
        }
    }

    private static void ValidateContentHashFormat(
        string? contentHash,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (!ModContentHash.TryNormalize(contentHash, out _))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidContentHash,
                FormattableString.Invariant(
                    $"Mod content hash '{contentHash ?? "<null>"}' must be sha256:<64 lowercase hex> or 64 lowercase hex characters."),
                relatedModId));
        }
    }

    private static void ValidateDependencies(
        ModManifest manifest,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (manifest.Dependencies is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidDependencies,
                "Mod dependency list is null.",
                relatedModId));
            return;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < manifest.Dependencies.Count; index++)
        {
            ModDependency? dependency = manifest.Dependencies[index];
            if (dependency is null)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidDependency,
                    FormattableString.Invariant($"Mod dependency at index {index} is null."),
                    relatedModId));
                continue;
            }

            bool idValid = ModIdentifierRules.IsCanonicalModId(dependency.ModId);
            if (!idValid)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidDependency,
                    FormattableString.Invariant(
                        $"Mod dependency at index {index} has invalid mod identifier '{dependency.ModId ?? "<null>"}'."),
                    relatedModId));
            }

            bool isSelf = idValid &&
                !string.IsNullOrWhiteSpace(manifest.ModId) &&
                string.Equals(dependency.ModId, manifest.ModId, StringComparison.Ordinal);
            if (isSelf)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.SelfDependency,
                    FormattableString.Invariant($"Mod '{manifest.ModId}' declares a dependency on itself."),
                    relatedModId));
            }
            else if (idValid && !seen.Add(dependency.ModId!))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.DuplicateDependency,
                    FormattableString.Invariant($"Mod dependency '{dependency.ModId}' is declared more than once."),
                    relatedModId));
            }

            if (!ModVersionRange.Parse(dependency.VersionRange).IsSuccess)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidVersionRange,
                    FormattableString.Invariant(
                        $"Mod dependency '{dependency.ModId ?? "<null>"}' has invalid version range '{dependency.VersionRange ?? "<null>"}'."),
                    relatedModId));
            }
        }
    }

    private static void ValidateCapabilities(
        ModManifest manifest,
        ModHostCapabilityPolicy? policy,
        List<ModValidationDiagnostic> diagnostics,
        List<CapabilityGrant> grants,
        string? relatedModId)
    {
        if (manifest.RequestedCapabilities is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidCapabilities,
                "Mod requested capability list is null.",
                relatedModId));
            return;
        }

        if (policy is null)
        {
            return;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        List<CapabilityGrant> produced = new();
        for (int index = 0; index < manifest.RequestedCapabilities.Count; index++)
        {
            string? capability = manifest.RequestedCapabilities[index];
            if (!ModIdentifierRules.IsCanonicalCapability(capability))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidCapability,
                    FormattableString.Invariant(
                        $"Requested capability at index {index} '{capability ?? "<null>"}' is not canonical."),
                    relatedModId));
                continue;
            }

            string capabilityId = capability!;
            if (!seen.Add(capabilityId))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.DuplicateCapability,
                    FormattableString.Invariant($"Requested capability '{capabilityId}' is duplicated."),
                    relatedModId));
                continue;
            }

            bool inKnown = false;
            if (policy.KnownCapabilities is not null)
            {
                for (int knownIndex = 0; knownIndex < policy.KnownCapabilities.Count; knownIndex++)
                {
                    if (string.Equals(
                        policy.KnownCapabilities[knownIndex],
                        capabilityId,
                        StringComparison.Ordinal))
                    {
                        inKnown = true;
                        break;
                    }
                }
            }

            bool hasAnyGrant = false;
            bool hasUntrustedGrant = false;
            bool seenGrantedTrue = false;
            bool seenGrantedFalse = false;
            if (policy.Grants is not null)
            {
                for (int grantIndex = 0; grantIndex < policy.Grants.Count; grantIndex++)
                {
                    CapabilityGrant? grant = policy.Grants[grantIndex];
                    if (grant is null ||
                        !string.Equals(grant.CapabilityId, capabilityId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    hasAnyGrant = true;
                    bool authorityMatchesHost = string.Equals(
                        grant.GrantedBy,
                        policy.HostAuthorityId,
                        StringComparison.Ordinal);
                    bool authorityMatchesMod = relatedModId is not null &&
                        string.Equals(grant.GrantedBy, relatedModId, StringComparison.Ordinal);
                    if (!authorityMatchesHost || authorityMatchesMod)
                    {
                        hasUntrustedGrant = true;
                        continue;
                    }

                    if (grant.Granted)
                    {
                        seenGrantedTrue = true;
                    }
                    else
                    {
                        seenGrantedFalse = true;
                    }
                }
            }

            bool known = inKnown || hasAnyGrant;
            bool granted = false;
            if (!known)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.UnknownCapability,
                    FormattableString.Invariant($"Requested capability '{capabilityId}' is not known to the host."),
                    relatedModId));
            }
            else if (hasUntrustedGrant)
            {
                // Untrusted grant authority diagnostics are emitted by policy validation.
                granted = false;
            }
            else if (seenGrantedTrue && seenGrantedFalse)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.ConflictingCapabilityGrant,
                    FormattableString.Invariant(
                        $"Host capability policy contains conflicting decisions for '{capabilityId}'."),
                    relatedModId));
            }
            else if (seenGrantedTrue)
            {
                granted = true;
            }
            else
            {
                string message = seenGrantedFalse
                    ? FormattableString.Invariant($"Capability '{capabilityId}' is denied by host policy.")
                    : FormattableString.Invariant($"Capability '{capabilityId}' is not granted by host policy.");
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.CapabilityDenied,
                    message,
                    relatedModId));
            }

            produced.Add(new CapabilityGrant(capabilityId, granted, policy.HostAuthorityId));
        }

        produced.Sort(static (left, right) => string.CompareOrdinal(left.CapabilityId, right.CapabilityId));
        grants.AddRange(produced);
    }

    private static void ValidateOwnedSchemas(
        IReadOnlyList<SchemaId>? schemas,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (schemas is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidOwnedSchemas,
                "Mod owned schema list is null.",
                relatedModId));
            return;
        }

        if (schemas.Count == 0)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.EmptyOwnedSchemas,
                "Mod must declare at least one owned schema.",
                relatedModId));
            return;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < schemas.Count; index++)
        {
            string? schemaValue = schemas[index].Value;
            if (string.IsNullOrWhiteSpace(schemaValue))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidOwnedSchema,
                    FormattableString.Invariant($"Owned schema at index {index} is empty."),
                    relatedModId));
                continue;
            }

            if (!seen.Add(schemaValue))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.DuplicateOwnedSchema,
                    FormattableString.Invariant($"Owned schema '{schemaValue}' is declared more than once."),
                    relatedModId));
            }
        }
    }

    private static void ValidateContents(
        ModPackage package,
        ModManifest? manifest,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (package.Contents is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidContents,
                "Mod package content list is null.",
                relatedModId));
            return;
        }

        HashSet<string>? ownedSchemas = null;
        if (manifest?.OwnedSchemas is not null)
        {
            ownedSchemas = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < manifest.OwnedSchemas.Count; index++)
            {
                string? value = manifest.OwnedSchemas[index].Value;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    ownedSchemas.Add(value);
                }
            }
        }

        HashSet<string> seenContentIds = new(StringComparer.Ordinal);
        for (int index = 0; index < package.Contents.Count; index++)
        {
            ModContentRecord? record = package.Contents[index];
            if (record is null)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidContent,
                    FormattableString.Invariant($"Mod content at index {index} is null."),
                    relatedModId));
                continue;
            }

            if (!IsDefinedContentKind(record.Kind))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidContentKind,
                    FormattableString.Invariant(
                        $"Mod content at index {index} has undefined kind value {(byte)record.Kind}."),
                    relatedModId));
            }

            ValidateContentIdentifier(record, manifest, seenContentIds, diagnostics, relatedModId);

            if (string.IsNullOrWhiteSpace(record.Schema.Value))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidContentSchema,
                    FormattableString.Invariant($"Mod content at index {index} has an empty schema identifier."),
                    relatedModId));
            }
            else if (ownedSchemas is not null &&
                ownedSchemas.Count > 0 &&
                !ownedSchemas.Contains(record.Schema.Value))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.UndeclaredContentSchema,
                    FormattableString.Invariant(
                        $"Mod content at index {index} uses schema '{record.Schema.Value}' that is not declared in OwnedSchemas."),
                    relatedModId));
            }

            if (record.SchemaVersion <= 0)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidContentSchemaVersion,
                    FormattableString.Invariant(
                        $"Mod content at index {index} has non-positive schema version {record.SchemaVersion}."),
                    relatedModId));
            }

            if (record.RequiredForActivation && record.Payload.IsEmpty)
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.EmptyContentPayload,
                    FormattableString.Invariant(
                        $"Mod content at index {index} is required for activation but has an empty payload."),
                    relatedModId));
            }
        }
    }

    private static void ValidateContentIdentifier(
        ModContentRecord record,
        ModManifest? manifest,
        HashSet<string> seenContentIds,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        string? contentId = record.NamespacedContentId;
        if (string.IsNullOrWhiteSpace(contentId))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidContentId,
                "Mod content identifier is empty.",
                relatedModId));
            return;
        }

        if (!ModIdentifierRules.IsCanonicalContentId(contentId))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidContentId,
                FormattableString.Invariant($"Mod content identifier '{contentId}' is not canonical."),
                relatedModId));
            return;
        }

        if (!seenContentIds.Add(contentId))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.DuplicateContentId,
                FormattableString.Invariant($"Mod content identifier '{contentId}' is duplicated in the package."),
                relatedModId));
        }

        if (manifest is not null &&
            !string.IsNullOrWhiteSpace(manifest.ModId) &&
            !contentId.StartsWith(manifest.ModId + ".", StringComparison.Ordinal))
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidContentNamespace,
                FormattableString.Invariant(
                    $"Mod content identifier '{contentId}' is outside mod namespace '{manifest.ModId}'."),
                relatedModId));
        }
    }

    private static void ValidateRelativeFilePaths(
        IReadOnlyList<string>? relativeFilePaths,
        List<ModValidationDiagnostic> diagnostics,
        string? relatedModId)
    {
        if (relativeFilePaths is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidFilePaths,
                "Mod relative file path list is null.",
                relatedModId));
            return;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < relativeFilePaths.Count; index++)
        {
            string? path = relativeFilePaths[index];
            if (!ModIdentifierRules.IsSafeRelativeFilePath(path))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidRelativeFilePath,
                    FormattableString.Invariant(
                        $"Mod relative file path at index {index} '{path ?? "<null>"}' is not a safe relative path."),
                    relatedModId));
                continue;
            }

            if (!seen.Add(path!))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.DuplicateRelativeFilePath,
                    FormattableString.Invariant($"Mod relative file path '{path}' is duplicated."),
                    relatedModId));
            }
        }
    }

    private static bool IsDefinedContentKind(ModContentKind kind)
    {
        return kind is ModContentKind.Definition or ModContentKind.Rule or ModContentKind.DataAsset;
    }

    private static bool CanComputeContentHash(ModPackage package, ModManifest manifest)
    {
        return manifest.Dependencies is not null &&
            manifest.RequestedCapabilities is not null &&
            manifest.OwnedSchemas is not null &&
            package.Contents is not null &&
            package.RelativeFilePaths is not null;
    }
}

internal static class ModIdentifierRules
{
    public static bool IsCanonicalModId(string? value) => IsCanonicalNamespacedName(value, 128);

    public static bool IsCanonicalCapability(string? value) => IsCanonicalNamespacedName(value, 128);

    public static bool IsCanonicalContentId(string? value) => IsCanonicalNamespacedName(value, 256);

    public static bool IsSafeRelativeFilePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 256 || !string.Equals(path, path.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (path[0] is '/' or '\\' || path[^1] == '/')
        {
            return false;
        }

        if (path.Length >= 2 && path[1] == ':')
        {
            return false;
        }

        if (path.Contains('\\', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        string[] segments = path.Split('/');
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            if (segment.Length == 0 || segment is "." or "..")
            {
                return false;
            }

            for (int characterIndex = 0; characterIndex < segment.Length; characterIndex++)
            {
                char character = segment[characterIndex];
                bool allowed =
                    character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' ||
                    character is '.' or '_' or '-';
                if (!allowed)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsCanonicalNamespacedName(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length > maxLength ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        string[] segments = value.Split('.');
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            if (segment.Length == 0 || segment.Length > 64)
            {
                return false;
            }

            if (!IsLowerAsciiAlphanumeric(segment[0]) || !IsLowerAsciiAlphanumeric(segment[^1]))
            {
                return false;
            }

            for (int characterIndex = 1; characterIndex < segment.Length - 1; characterIndex++)
            {
                char character = segment[characterIndex];
                bool allowed =
                    IsLowerAsciiAlphanumeric(character) ||
                    character is '-' or '_';
                if (!allowed)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsLowerAsciiAlphanumeric(char character)
    {
        return character is >= 'a' and <= 'z' or >= '0' and <= '9';
    }
}

internal static class ModDiagnosticOrder
{
    public static IReadOnlyList<ModValidationDiagnostic> Normalize(IEnumerable<ModValidationDiagnostic>? source)
    {
        if (source is null)
        {
            return Array.AsReadOnly(Array.Empty<ModValidationDiagnostic>());
        }

        List<ModValidationDiagnostic> sorted = new();
        foreach (ModValidationDiagnostic diagnostic in source)
        {
            if (diagnostic is not null)
            {
                sorted.Add(diagnostic);
            }
        }

        sorted.Sort(Compare);
        if (sorted.Count <= 1)
        {
            return Array.AsReadOnly(sorted.ToArray());
        }

        List<ModValidationDiagnostic> deduplicated = new(sorted.Count) { sorted[0] };
        for (int index = 1; index < sorted.Count; index++)
        {
            ModValidationDiagnostic previous = deduplicated[^1];
            ModValidationDiagnostic current = sorted[index];
            bool same =
                string.Equals(previous.Code, current.Code, StringComparison.Ordinal) &&
                string.Equals(previous.Message, current.Message, StringComparison.Ordinal) &&
                string.Equals(previous.RelatedModId, current.RelatedModId, StringComparison.Ordinal);
            if (!same)
            {
                deduplicated.Add(current);
            }
        }

        return Array.AsReadOnly(deduplicated.ToArray());
    }

    private static int Compare(ModValidationDiagnostic left, ModValidationDiagnostic right)
    {
        int comparison = string.CompareOrdinal(left.Code, right.Code);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.RelatedModId, right.RelatedModId);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.Message, right.Message);
    }
}

internal static class ModContractCopy
{
    public static IReadOnlyList<T> ReadOnlyList<T>(IReadOnlyList<T>? source)
    {
        if (source is null)
        {
            return null!;
        }

        T[] copy = new T[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            copy[index] = source[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static IReadOnlyList<T> ReadOnlyListOrEmpty<T>(IReadOnlyList<T>? source)
    {
        if (source is null)
        {
            return Array.AsReadOnly(Array.Empty<T>());
        }

        return ReadOnlyList(source);
    }

    public static bool PayloadEquals(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
        => left.Span.SequenceEqual(right.Span);

    public static int PayloadHashCode(ReadOnlyMemory<byte> payload)
    {
        HashCode hash = new();
        foreach (byte value in payload.Span)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    public static bool ListEquals<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        EqualityComparer<T> comparer = EqualityComparer<T>.Default;
        for (int index = 0; index < left.Count; index++)
        {
            if (!comparer.Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    public static int ListHashCode<T>(IReadOnlyList<T>? list)
    {
        if (list is null)
        {
            return 0;
        }

        HashCode hash = new();
        for (int index = 0; index < list.Count; index++)
        {
            hash.Add(list[index]);
        }

        return hash.ToHashCode();
    }
}

internal sealed class ModCanonicalWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new();

    public void WriteByte(byte value)
    {
        Span<byte> destination = _buffer.GetSpan(1);
        destination[0] = value;
        _buffer.Advance(1);
    }

    public void WriteBoolean(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteInt32(int value)
    {
        Span<byte> destination = _buffer.GetSpan(4);
        BinaryPrimitives.WriteInt32LittleEndian(destination, value);
        _buffer.Advance(4);
    }

    public void WriteString(string? value)
    {
        if (value is null)
        {
            WriteByte(0);
            return;
        }

        WriteByte(1);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(bytes.Length);
        WriteBytes(bytes);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (bytes.Length == 0)
        {
            return;
        }

        Span<byte> destination = _buffer.GetSpan(bytes.Length);
        bytes.CopyTo(destination);
        _buffer.Advance(bytes.Length);
    }

    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
}
