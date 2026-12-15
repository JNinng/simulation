using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Rules.Abstractions;

namespace Gsr.Mods.Dsl;

/// <summary>Stable diagnostic codes emitted by the restricted rule DSL parser and compiler.</summary>
public static class DslDiagnosticCodes
{
    public const string InvalidArgument = "DSL_INVALID_ARGUMENT";
    public const string InvalidJson = "DSL_INVALID_JSON";
    public const string InvalidUtf8 = "DSL_INVALID_UTF8";
    public const string DuplicateKey = "DSL_DUPLICATE_KEY";
    public const string TrailingData = "DSL_TRAILING_DATA";
    public const string InputTooLarge = "DSL_INPUT_TOO_LARGE";
    public const string DepthExceeded = "DSL_DEPTH_EXCEEDED";
    public const string NodeLimitExceeded = "DSL_NODE_LIMIT_EXCEEDED";
    public const string ArrayLimitExceeded = "DSL_ARRAY_LIMIT_EXCEEDED";
    public const string PropertyLimitExceeded = "DSL_PROPERTY_LIMIT_EXCEEDED";
    public const string StringLimitExceeded = "DSL_STRING_LIMIT_EXCEEDED";
    public const string OpaqueFieldLimitExceeded = "DSL_OPAQUE_FIELD_LIMIT_EXCEEDED";
    public const string UnknownField = "DSL_UNKNOWN_FIELD";
    public const string MissingRequiredField = "DSL_MISSING_REQUIRED_FIELD";
    public const string InvalidFieldValue = "DSL_INVALID_FIELD_VALUE";
    public const string InvalidIdentifier = "DSL_INVALID_IDENTIFIER";
    public const string UnknownNodeType = "DSL_UNKNOWN_NODE_TYPE";
    public const string UnsupportedNode = "DSL_UNSUPPORTED_NODE";
    public const string InvalidConditionArity = "DSL_INVALID_CONDITION_ARITY";
    public const string InvalidOpaqueField = "DSL_INVALID_OPAQUE_FIELD";
    public const string ForbiddenContent = "DSL_FORBIDDEN_CONTENT";
    public const string OpaqueDisguisedExecution = "DSL_OPAQUE_DISGUISED_EXECUTION";
    public const string UnknownActionBinding = "DSL_UNKNOWN_ACTION_BINDING";
    public const string TargetBindingMismatch = "DSL_TARGET_BINDING_MISMATCH";
    public const string DuplicateCapability = "DSL_DUPLICATE_CAPABILITY";
    public const string DefinitionMappingFailed = "DSL_DEFINITION_MAPPING_FAILED";
    public const string CompilerFailed = "DSL_COMPILER_FAILED";
    public const string CompilerReturnedNoPlan = "DSL_COMPILER_RETURNED_NO_PLAN";
    public const string TrustLevelMismatch = "DSL_TRUST_LEVEL_MISMATCH";
    public const string CapabilityNotRequested = "DSL_CAPABILITY_NOT_REQUESTED";

    // Reuse manifest diagnostic codes for trust-level and capability decisions so hosts can correlate them.
    public const string UnsupportedTrustLevel = ModDiagnosticCodes.UnsupportedTrustLevel;
    public const string TrustedAssemblyNotApproved = ModDiagnosticCodes.TrustedAssemblyNotApproved;
    public const string InvalidTrustLevel = ModDiagnosticCodes.InvalidTrustLevel;
    public const string UnknownCapability = ModDiagnosticCodes.UnknownCapability;
    public const string CapabilityDenied = ModDiagnosticCodes.CapabilityDenied;
    public const string UntrustedGrantAuthority = ModDiagnosticCodes.UntrustedGrantAuthority;
    public const string ConflictingCapabilityGrant = ModDiagnosticCodes.ConflictingCapabilityGrant;
}

/// <summary>
/// Hard bounds enforced before and while parsing untrusted DSL bytes. All limits are inclusive maxima; a value
/// above its limit is rejected with a stable diagnostic. The parser never performs IO, reflection, script
/// evaluation, or unbounded iteration.
/// </summary>
public sealed record RuleDslParserLimits(
    int MaxBytes = 65536,
    int MaxDepth = 32,
    int MaxNodes = 2048,
    int MaxPropertiesPerObject = 64,
    int MaxArrayItems = 256,
    int MaxStringLength = 1024,
    int MaxOpaqueFields = 16)
{
    public static RuleDslParserLimits Default { get; } = new();

    internal void Validate()
    {
        if (MaxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBytes), MaxBytes, "MaxBytes must be positive.");
        }

        if (MaxDepth <= 0 || MaxDepth > 256)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxDepth),
                MaxDepth,
                "MaxDepth must be between 1 and 256.");
        }

        if (MaxNodes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxNodes), MaxNodes, "MaxNodes must be positive.");
        }

        if (MaxPropertiesPerObject <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxPropertiesPerObject),
                MaxPropertiesPerObject,
                "MaxPropertiesPerObject must be positive.");
        }

        if (MaxArrayItems <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxArrayItems),
                MaxArrayItems,
                "MaxArrayItems must be positive.");
        }

        if (MaxStringLength <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxStringLength),
                MaxStringLength,
                "MaxStringLength must be positive.");
        }

        if (MaxOpaqueFields < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxOpaqueFields),
                MaxOpaqueFields,
                "MaxOpaqueFields must be non-negative.");
        }
    }
}

/// <summary>
/// Unknown optional extension field preserved as canonical UTF-8 JSON bytes. The field is retained for
/// diagnostics, pass-through, and round trips only; it never participates in authoritative rule execution.
/// </summary>
public sealed record OpaqueDslField
{
    private readonly ReadOnlyMemory<byte> _canonicalJson;

    public OpaqueDslField(string name, string jsonPointer, ReadOnlyMemory<byte> canonicalJson)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Opaque DSL field name is empty.", nameof(name));
        }

        if (string.IsNullOrWhiteSpace(jsonPointer))
        {
            throw new ArgumentException("Opaque DSL field pointer is empty.", nameof(jsonPointer));
        }

        Name = name;
        JsonPointer = jsonPointer;
        _canonicalJson = canonicalJson.ToArray();
    }

    /// <summary>JSON property name, always a canonical <c>x-...</c> extension key.</summary>
    public string Name { get; }

    /// <summary>Stable JSON pointer to this field in the source document.</summary>
    public string JsonPointer { get; }

    /// <summary>Canonical compact UTF-8 JSON value with object properties sorted ordinally.</summary>
    public ReadOnlyMemory<byte> CanonicalJson => _canonicalJson;

    /// <summary>Encodes <see cref="CanonicalJson"/> with a four-byte little-endian UTF-8 byte length prefix.</summary>
    public byte[] EncodeLengthPrefixedUtf8()
    {
        byte[] payload = _canonicalJson.ToArray();
        byte[] encoded = new byte[sizeof(int) + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(0, sizeof(int)), payload.Length);
        payload.CopyTo(encoded.AsSpan(sizeof(int)));
        return encoded;
    }

    /// <summary>Decodes a length-prefixed canonical UTF-8 JSON payload produced by <see cref="EncodeLengthPrefixedUtf8"/>.</summary>
    public static Result<ReadOnlyMemory<byte>> DecodeLengthPrefixedUtf8(ReadOnlyMemory<byte> encoded)
    {
        if (encoded.Length < sizeof(int))
        {
            return Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Length-prefixed opaque field is shorter than its length header."));
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(encoded.Span[..sizeof(int)]);
        if (length < 0 || length != encoded.Length - sizeof(int))
        {
            return Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Length-prefixed opaque field length does not match payload size.",
                FormattableString.Invariant(
                    $"DeclaredLength: {length}; ActualLength: {encoded.Length - sizeof(int)}.")));
        }

        return Result<ReadOnlyMemory<byte>>.Success(encoded.Slice(sizeof(int), length).ToArray());
    }

    public bool Equals(OpaqueDslField? other)
    {
        return other is not null &&
            string.Equals(Name, other.Name, StringComparison.Ordinal) &&
            string.Equals(JsonPointer, other.JsonPointer, StringComparison.Ordinal) &&
            _canonicalJson.Span.SequenceEqual(other._canonicalJson.Span);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(JsonPointer, StringComparer.Ordinal);
        hash.AddBytes(_canonicalJson.Span);
        return hash.ToHashCode();
    }
}

/// <summary>Typed trigger DTO with schema-versioned provider parameter bytes.</summary>
public sealed record RuleDslTrigger(
    TriggerKindId Kind,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Parameters)
{
    private readonly ReadOnlyMemory<byte> _parameters = Parameters.ToArray();

    public ReadOnlyMemory<byte> Parameters
    {
        get => _parameters;
        init => _parameters = value.ToArray();
    }
}

/// <summary>Typed target query DTO with resolver identity, schema version, parameter bytes, and cap.</summary>
public sealed record RuleDslTargets(
    TargetResolverId Resolver,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Parameters,
    int MaxTargets,
    TargetBindingMode BindingMode)
{
    private readonly ReadOnlyMemory<byte> _parameters = Parameters.ToArray();

    public ReadOnlyMemory<byte> Parameters
    {
        get => _parameters;
        init => _parameters = value.ToArray();
    }
}

/// <summary>Typed action DTO with provider parameter bytes, closed input bindings, and required capability.</summary>
public sealed record RuleDslAction(
    ActionKindId Kind,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Parameters,
    IReadOnlyList<RuleDslActionInput> Inputs,
    string RequiredCapability)
{
    private readonly ReadOnlyMemory<byte> _parameters = Parameters.ToArray();

    public ReadOnlyMemory<byte> Parameters
    {
        get => _parameters;
        init => _parameters = value.ToArray();
    }
}

/// <summary>One action input binding keyed by a canonical namespaced parameter identifier.</summary>
public sealed record RuleDslActionInput(string NamespacedParameterId, RuleDslActionValueBinding Value);

/// <summary>Closed typed action value binding DTO hierarchy.</summary>
public abstract record RuleDslActionValueBinding;

/// <summary>Literal value binding carrying the closed typed <see cref="RuleValue"/> union.</summary>
public sealed record RuleDslLiteralBinding(RuleValue Value) : RuleDslActionValueBinding;

/// <summary>Trigger payload field binding with explicit schema, version, field, and expected type.</summary>
public sealed record RuleDslTriggerFieldBinding(
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    string NamespacedFieldId,
    RuleValueType ExpectedType) : RuleDslActionValueBinding;

/// <summary>Binding to the action's resolved target object.</summary>
public sealed record RuleDslTargetObjectBinding : RuleDslActionValueBinding;

/// <summary>Binding to the rule scope anchor object.</summary>
public sealed record RuleDslScopeAnchorBinding : RuleDslActionValueBinding;

/// <summary>Binding to the trigger signal subject object.</summary>
public sealed record RuleDslTriggerSubjectBinding : RuleDslActionValueBinding;

/// <summary>Closed typed condition AST DTO hierarchy mirroring the restricted rules contract.</summary>
public abstract record RuleDslCondition;

public sealed record RuleDslBooleanConstant(bool Value) : RuleDslCondition;

public sealed record RuleDslInt64Constant(long Value) : RuleDslCondition;

public sealed record RuleDslFixed64Constant(long Raw) : RuleDslCondition;

public sealed record RuleDslStringIdConstant(string Value) : RuleDslCondition;

public sealed record RuleDslObjectRefConstant(ObjectRef Value) : RuleDslCondition;

public sealed record RuleDslEnumIdConstant(string EnumNamespace, string Value) : RuleDslCondition;

public sealed record RuleDslLogical(ConditionOp Op, IReadOnlyList<RuleDslCondition> Children) : RuleDslCondition;

public sealed record RuleDslCompare(
    RuleDslCondition Left,
    ComparisonOperator Operator,
    RuleDslCondition Right) : RuleDslCondition;

public sealed record RuleDslAttributeRead(ObjectBinding Binding, string AttributeId) : RuleDslCondition;

public sealed record RuleDslTagCheck(ObjectBinding Binding, string TagId) : RuleDslCondition;

public sealed record RuleDslFieldRead(SpatialBinding Binding, string FieldId) : RuleDslCondition;

public sealed record RuleDslRelationCount(ObjectBinding Binding, string RelationTypeId) : RuleDslCondition;

public sealed record RuleDslTriggerFieldRead(
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    string NamespacedFieldId,
    RuleValueType ExpectedType) : RuleDslCondition;

/// <summary>Typed lifecycle DTO.</summary>
public sealed record RuleDslLifecycle(
    RuleLifecycleMode Mode,
    RuleRefreshPolicy RefreshPolicy,
    int MaximumActivations,
    TimeDuration? Duration);

/// <summary>Typed execution budget DTO.</summary>
public sealed record RuleDslBudget(
    int MaxInstructions,
    int MaxTargets,
    int MaxCommands,
    int MaxEvents,
    ushort MaxCausalDepth,
    int MaxActivationsPerWindow);

/// <summary>
/// Strongly typed restricted DSL document. The document contains only closed typed fields, lists, and
/// schema-versioned parameter bytes; unknown optional root fields are isolated in <see cref="OpaqueFields"/>.
/// </summary>
public sealed record RuleDslDocument(
    string Namespace,
    string Id,
    DefinitionVersion Version,
    string ContentHash,
    ModTrustLevel TrustLevel,
    RuleScopeKind ScopePolicy,
    IReadOnlyList<RuleDslTrigger> Triggers,
    RuleDslCondition Condition,
    RuleDslTargets Targets,
    IReadOnlyList<RuleDslAction> Actions,
    TargetBindingMode TargetBinding,
    OwnedStateRemovalPolicy RemovalPolicy,
    RuleDslLifecycle Lifecycle,
    RuleConflictPolicy ConflictPolicy,
    int Priority,
    string? ConflictGroup,
    RuleDslBudget Budget,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<OpaqueDslField> OpaqueFields,
    ReadOnlyMemory<byte> CanonicalJson)
{
    private readonly ReadOnlyMemory<byte> _canonicalJson = CanonicalJson.ToArray();

    public ReadOnlyMemory<byte> CanonicalJson
    {
        get => _canonicalJson;
        init => _canonicalJson = value.ToArray();
    }
}

/// <summary>Parser outcome with either a typed document or stable diagnostics.</summary>
public sealed record RuleDslParseResult
{
    private readonly IReadOnlyList<RuleDiagnostic> _diagnostics;

    public RuleDslParseResult(RuleDslDocument? document, IReadOnlyList<RuleDiagnostic>? diagnostics)
    {
        Document = document;
        _diagnostics = RuleDslDiagnosticOrder.Normalize(diagnostics);
    }

    public RuleDslDocument? Document { get; }

    public IReadOnlyList<RuleDiagnostic> Diagnostics => _diagnostics;

    public bool IsSuccess => Document is not null && _diagnostics.All(static diagnostic => !diagnostic.IsError);
}

/// <summary>
/// Restricted JSON parser for L0/L1 rule DSL content.
/// </summary>
/// <remarks>
/// Security checklist enforced by this parser:
/// <list type="bullet">
/// <item>Only L0/L1 declarative content is accepted; L2/L3 trust levels are rejected.</item>
/// <item>No reflection, assembly loading, arbitrary C#/script/eval, file/network/process API, or expression syntax.</item>
/// <item>Strict JSON only: comments, trailing commas, duplicate keys, invalid UTF-8, and trailing data are rejected.</item>
/// <item>All loops and recursion are bounded by <see cref="RuleDslParserLimits"/> (bytes, depth, nodes, arrays,
/// properties, strings, opaque fields); unbounded iteration and cyclic references are impossible.</item>
/// <item>Unknown non-extension fields and unknown core node/trigger/action/condition types are rejected; only
/// canonical <c>x-...</c> root extension fields are preserved as opaque canonical JSON bytes.</item>
/// </list>
/// </remarks>
public sealed class RuleDslParser
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly RuleDslParserLimits _limits;

    public RuleDslParser(RuleDslParserLimits? limits = null)
    {
        _limits = limits ?? RuleDslParserLimits.Default;
        _limits.Validate();
    }

    /// <summary>Parses strict UTF-8 JSON DSL bytes into a typed document.</summary>
    public RuleDslParseResult Parse(ReadOnlyMemory<byte> utf8Json)
    {
        try
        {
            if (utf8Json.IsEmpty)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON input is empty.",
                    "/");
            }

            if (utf8Json.Length > _limits.MaxBytes)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InputTooLarge,
                    FormattableString.Invariant(
                        $"DSL input size {utf8Json.Length} bytes exceeds limit {_limits.MaxBytes} bytes."),
                    "/");
            }

            ValidateUtf8(utf8Json.Span);
            DslJsonValue rootValue = DslJsonStrictReader.Read(utf8Json.Span, _limits);
            if (rootValue is not DslJsonObject root)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL document root must be a JSON object.",
                    "/");
            }

            RuleDslDocument document = DslDocumentMapper.Map(root, _limits);
            return new RuleDslParseResult(document, Array.Empty<RuleDiagnostic>());
        }
        catch (RuleDslRejectException exception)
        {
            return new RuleDslParseResult(null, new[] { exception.Diagnostic });
        }
        catch (JsonException)
        {
            return new RuleDslParseResult(
                null,
                new[]
                {
                    new RuleDiagnostic(
                        DslDiagnosticCodes.InvalidJson,
                        "DSL JSON is malformed.",
                        "/",
                        true),
                });
        }
    }

    /// <summary>Parses a UTF-16 JSON string after strict UTF-8 encoding and byte-size validation.</summary>
    public RuleDslParseResult ParseString(string? json)
    {
        if (json is null)
        {
            return new RuleDslParseResult(
                null,
                new[]
                {
                    new RuleDiagnostic(
                        DslDiagnosticCodes.InvalidArgument,
                        "DSL JSON string is null.",
                        "/",
                        true),
                });
        }

        if (json.Length > _limits.MaxBytes)
        {
            return new RuleDslParseResult(
                null,
                new[]
                {
                    new RuleDiagnostic(
                        DslDiagnosticCodes.InputTooLarge,
                        FormattableString.Invariant(
                            $"DSL input length {json.Length} characters exceeds byte limit {_limits.MaxBytes}."),
                        "/",
                        true),
                });
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            return new RuleDslParseResult(
                null,
                new[]
                {
                    new RuleDiagnostic(
                        DslDiagnosticCodes.InvalidUtf8,
                        "DSL input contains invalid UTF-16 surrogate data.",
                        "/",
                        true),
                });
        }

        return Parse(bytes);
    }

    private static void ValidateUtf8(ReadOnlySpan<byte> bytes)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidUtf8,
                "DSL input is not valid UTF-8.",
                "/");
        }
    }
}

internal sealed class RuleDslRejectException : Exception
{
    public RuleDslRejectException(RuleDiagnostic diagnostic)
        : base(diagnostic.Message)
    {
        Diagnostic = diagnostic;
    }

    public RuleDiagnostic Diagnostic { get; }

    public static RuleDslRejectException Create(string code, string message, string pointer)
        => new(new RuleDiagnostic(code, message, pointer, true));
}

internal static class RuleDslDiagnosticOrder
{
    public static IReadOnlyList<RuleDiagnostic> Normalize(IEnumerable<RuleDiagnostic>? source)
    {
        if (source is null)
        {
            return Array.AsReadOnly(Array.Empty<RuleDiagnostic>());
        }

        List<RuleDiagnostic> diagnostics = new();
        foreach (RuleDiagnostic? diagnostic in source)
        {
            if (diagnostic is not null)
            {
                diagnostics.Add(diagnostic);
            }
        }

        diagnostics.Sort(Compare);
        if (diagnostics.Count <= 1)
        {
            return Array.AsReadOnly(diagnostics.ToArray());
        }

        List<RuleDiagnostic> deduplicated = new(diagnostics.Count) { diagnostics[0] };
        for (int index = 1; index < diagnostics.Count; index++)
        {
            RuleDiagnostic previous = deduplicated[^1];
            RuleDiagnostic current = diagnostics[index];
            if (!Equals(previous, current))
            {
                deduplicated.Add(current);
            }
        }

        return Array.AsReadOnly(deduplicated.ToArray());
    }

    private static int Compare(RuleDiagnostic left, RuleDiagnostic right)
    {
        int comparison = string.CompareOrdinal(left.JsonPointer, right.JsonPointer);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Code, right.Code);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Message, right.Message);
        return comparison != 0 ? comparison : left.IsError.CompareTo(right.IsError);
    }
}

internal abstract class DslJsonValue;

internal sealed class DslJsonObject : DslJsonValue
{
    public List<KeyValuePair<string, DslJsonValue>> Properties { get; } = new();

    public DslJsonValue? Get(string name)
    {
        foreach (KeyValuePair<string, DslJsonValue> property in Properties)
        {
            if (string.Equals(property.Key, name, StringComparison.Ordinal))
            {
                return property.Value;
            }
        }

        return null;
    }

    public bool Contains(string name) => Get(name) is not null;
}

internal sealed class DslJsonArray : DslJsonValue
{
    public List<DslJsonValue> Items { get; } = new();
}

internal sealed class DslJsonString : DslJsonValue
{
    public DslJsonString(string value) => Value = value;

    public string Value { get; }
}

internal sealed class DslJsonNumber : DslJsonValue
{
    public DslJsonNumber(string raw) => Raw = raw;

    public string Raw { get; }
}

internal sealed class DslJsonBoolean : DslJsonValue
{
    public DslJsonBoolean(bool value) => Value = value;

    public bool Value { get; }
}

internal sealed class DslJsonNull : DslJsonValue
{
    public static DslJsonNull Instance { get; } = new();

    private DslJsonNull()
    {
    }
}

internal static class DslJsonStrictReader
{
    public static DslJsonValue Read(ReadOnlySpan<byte> utf8, RuleDslParserLimits limits)
    {
        JsonReaderOptions options = new()
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = limits.MaxDepth + 1,
        };
        Utf8JsonReader reader = new(utf8, options);
        ReaderState state = new(limits);
        if (!reader.Read())
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidJson,
                "DSL JSON input is empty.",
                "/");
        }

        DslJsonValue root = ParseValue(ref reader, ref state, depth: 1, path: string.Empty);
        int consumed = (int)reader.BytesConsumed;
        for (int index = consumed; index < utf8.Length; index++)
        {
            byte trailing = utf8[index];
            if (trailing is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.TrailingData,
                    "DSL JSON contains trailing content after the root value.",
                    "/");
            }
        }

        return root;
    }

    private static DslJsonValue ParseValue(
        ref Utf8JsonReader reader,
        ref ReaderState state,
        int depth,
        string path)
    {
        RuleDslParserLimits limits = state.Limits;
        if (depth > limits.MaxDepth)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.DepthExceeded,
                FormattableString.Invariant(
                    $"DSL JSON nesting depth {depth} exceeds limit {limits.MaxDepth}."),
                DslJsonPath.ToPointer(path));
        }

        state.NodeCount++;
        if (state.NodeCount > limits.MaxNodes)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.NodeLimitExceeded,
                FormattableString.Invariant(
                    $"DSL JSON node count exceeds limit {limits.MaxNodes}."),
                DslJsonPath.ToPointer(path));
        }

        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                return ParseObject(ref reader, ref state, depth, path);
            case JsonTokenType.StartArray:
                return ParseArray(ref reader, ref state, depth, path);
            case JsonTokenType.String:
                {
                    string value = reader.GetString() ?? string.Empty;
                    if (value.Length > limits.MaxStringLength)
                    {
                        throw RuleDslRejectException.Create(
                            DslDiagnosticCodes.StringLimitExceeded,
                            FormattableString.Invariant(
                                $"DSL string length {value.Length} exceeds limit {limits.MaxStringLength}."),
                            DslJsonPath.ToPointer(path));
                    }

                    DslSecurity.ValidateStringValue(value, DslJsonPath.ToPointer(path));
                    return new DslJsonString(value);
                }

            case JsonTokenType.Number:
                {
                    string raw = Encoding.UTF8.GetString(reader.ValueSpan);
                    if (raw.Length > limits.MaxStringLength)
                    {
                        throw RuleDslRejectException.Create(
                            DslDiagnosticCodes.StringLimitExceeded,
                            FormattableString.Invariant(
                                $"DSL number token length {raw.Length} exceeds limit {limits.MaxStringLength}."),
                            DslJsonPath.ToPointer(path));
                    }

                    return new DslJsonNumber(raw);
                }

            case JsonTokenType.True:
                return new DslJsonBoolean(true);
            case JsonTokenType.False:
                return new DslJsonBoolean(false);
            case JsonTokenType.Null:
                return DslJsonNull.Instance;
            default:
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON contains an unexpected token.",
                    DslJsonPath.ToPointer(path));
        }
    }

    private static DslJsonObject ParseObject(
        ref Utf8JsonReader reader,
        ref ReaderState state,
        int depth,
        string path)
    {
        RuleDslParserLimits limits = state.Limits;
        DslJsonObject result = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (true)
        {
            if (!reader.Read())
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON object is incomplete.",
                    DslJsonPath.ToPointer(path));
            }

            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return result;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON object property name is expected.",
                    DslJsonPath.ToPointer(path));
            }

            string name = reader.GetString() ?? string.Empty;
            string declaredPath = DslJsonPath.Join(path, name);
            if (name.Length > limits.MaxStringLength)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.StringLimitExceeded,
                    FormattableString.Invariant(
                        $"DSL property name length {name.Length} exceeds limit {limits.MaxStringLength}."),
                    DslJsonPath.ToPointer(declaredPath));
            }

            DslSecurity.ValidatePropertyName(name, DslJsonPath.ToPointer(declaredPath));
            if (!seen.Add(name))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.DuplicateKey,
                    FormattableString.Invariant(
                        $"DSL JSON object contains duplicate property '{name}'."),
                    DslJsonPath.ToPointer(DslJsonPath.Join(path, name)));
            }

            if (result.Properties.Count >= limits.MaxPropertiesPerObject)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.PropertyLimitExceeded,
                    FormattableString.Invariant(
                        $"DSL JSON object property count exceeds limit {limits.MaxPropertiesPerObject}."),
                    DslJsonPath.ToPointer(path));
            }

            if (!reader.Read())
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON property value is missing.",
                    DslJsonPath.ToPointer(DslJsonPath.Join(path, name)));
            }

            string childPath = DslJsonPath.Join(path, name);
            DslJsonValue value = ParseValue(ref reader, ref state, depth + 1, childPath);
            result.Properties.Add(new KeyValuePair<string, DslJsonValue>(name, value));
        }
    }

    private static DslJsonArray ParseArray(
        ref Utf8JsonReader reader,
        ref ReaderState state,
        int depth,
        string path)
    {
        RuleDslParserLimits limits = state.Limits;
        DslJsonArray result = new();
        while (true)
        {
            if (!reader.Read())
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON array is incomplete.",
                    DslJsonPath.ToPointer(path));
            }

            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return result;
            }

            if (result.Items.Count >= limits.MaxArrayItems)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.ArrayLimitExceeded,
                    FormattableString.Invariant(
                        $"DSL JSON array item count exceeds limit {limits.MaxArrayItems}."),
                    DslJsonPath.ToPointer(path));
            }

            string itemPath = DslJsonPath.Index(path, result.Items.Count);
            DslJsonValue item = ParseValue(ref reader, ref state, depth + 1, itemPath);
            result.Items.Add(item);
        }
    }

    private sealed class ReaderState
    {
        public ReaderState(RuleDslParserLimits limits) => Limits = limits;

        public RuleDslParserLimits Limits { get; }

        public int NodeCount { get; set; }
    }
}

internal static class DslJsonPath
{
    public static string Join(string path, string token)
    {
        string escaped = Escape(token);
        return path.Length == 0 ? "/" + escaped : path + "/" + escaped;
    }

    public static string Index(string path, int index)
    {
        string token = index.ToString(CultureInfo.InvariantCulture);
        return path.Length == 0 ? "/" + token : path + "/" + token;
    }

    public static string ToPointer(string path) => path.Length == 0 ? "/" : path;

    public static string Escape(string token)
    {
        if (!token.Contains('~', StringComparison.Ordinal) &&
            !token.Contains('/', StringComparison.Ordinal))
        {
            return token;
        }

        return token.Replace("~", "~0", StringComparison.Ordinal)
            .Replace("/", "~1", StringComparison.Ordinal);
    }
}

internal static class DslIdentifiers
{
    public static bool IsCanonicalNamespacedId(string? value, int maxLength = 256)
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

            if (!IsLowerAsciiLetterOrDigit(segment[0]) || !IsLowerAsciiLetterOrDigit(segment[^1]))
            {
                return false;
            }

            for (int characterIndex = 1; characterIndex < segment.Length - 1; characterIndex++)
            {
                char character = segment[characterIndex];
                if (!IsLowerAsciiLetterOrDigit(character) && character is not ('-' or '_'))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static bool IsCanonicalCapability(string? value) => IsCanonicalNamespacedId(value, 128);

    public static bool IsCanonicalExtensionKey(string? value)
    {
        if (string.IsNullOrEmpty(value) ||
            !value.StartsWith("x-", StringComparison.Ordinal) ||
            value.Length > 64 ||
            value.Length < 3)
        {
            return false;
        }

        for (int index = 2; index < value.Length; index++)
        {
            char character = value[index];
            if (!IsLowerAsciiLetterOrDigit(character) && character != '-')
            {
                return false;
            }
        }

        return IsLowerAsciiLetterOrDigit(value[2]) && IsLowerAsciiLetterOrDigit(value[^1]);
    }

    private static bool IsLowerAsciiLetterOrDigit(char character)
        => character is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}

internal static class DslSecurity
{
    private static readonly string[] ForbiddenPatterns =
    {
        "system.",
        "microsoft.",
        "netstandard",
        "mscorlib",
        "gsr.rules.runtime",
        "gsr.mods.runtime",
        "gsr.mods.dsl",
        "gsr.domains.",
        "gsr.integrations.",
        "assembly.load",
        "activator.createinstance",
        "type.gettype",
        "gettype(",
        "getmethod(",
        "process.start",
        ".invoke(",
        "invoke(",
        "methodinfo",
        ".dll",
        ".exe",
        "eval(",
        "eval ",
        "eval ",
        "script:",
        "javascript:",
        "vbscript:",
        "lua:",
        "python:",
        "powershell",
        "pwsh",
        "cmd.exe",
        "/bin/sh",
        "#!",
        "<script",
        "file://",
        "http://",
        "https://",
        "ftp://",
        "typeof(",
        "nameof(",
        "::",
        "$type",
        "$ref",
        "../",
        "..\\",
        ":/",
    };

    private static readonly HashSet<string> ForbiddenOpaqueKeys = new(StringComparer.Ordinal)
    {
        "$type",
        "$ref",
        "type",
        "typeName",
        "assembly",
        "assemblyname",
        "assemblyName",
        "method",
        "methodname",
        "methodName",
        "script",
        "eval",
        "expression",
        "code",
        "delegate",
        "handler",
        "reflect",
        "reflection",
        "invoke",
        "process",
        "command",
        "exec",
        "file",
        "filepath",
        "filePath",
        "path",
        "url",
        "uri",
        "import",
        "include",
        "template",
        "lambda",
        "function",
        "shell",
    };

    private static readonly HashSet<string> ForbiddenOpaqueNameTokens = new(StringComparer.Ordinal)
    {
        "script",
        "eval",
        "expr",
        "expression",
        "code",
        "type",
        "assembly",
        "method",
        "reflect",
        "reflection",
        "invoke",
        "process",
        "file",
        "path",
        "url",
        "http",
        "exec",
        "delegate",
        "handler",
        "command",
        "shell",
        "cmd",
        "load",
        "import",
        "include",
        "ret",
        "ref",
    };

    public static void ValidatePropertyName(string name, string pointer)
    {
        foreach (char character in name)
        {
            if (character < 0x20 || character == 0x7F)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.ForbiddenContent,
                    "DSL property name contains control characters.",
                    pointer);
            }
        }
    }

    public static void ValidateStringValue(string value, string pointer)
    {
        if (value.Length == 0)
        {
            return;
        }

        foreach (char character in value)
        {
            if (character < 0x20 || character == 0x7F)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.ForbiddenContent,
                    "DSL string contains control characters.",
                    pointer);
            }
        }

        if (value.StartsWith('/') || value.Contains('\\', StringComparison.Ordinal))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.ForbiddenContent,
                "DSL string contains a forbidden path or escape sequence.",
                pointer);
        }

        if (value.Contains("System.", StringComparison.Ordinal) ||
            value.Contains("Gsr.", StringComparison.Ordinal) ||
            value.Contains("Microsoft.", StringComparison.Ordinal))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.ForbiddenContent,
                "DSL string contains a forbidden CLR type name.",
                pointer);
        }

        string lowered = value.ToLowerInvariant();
        foreach (string pattern in ForbiddenPatterns)
        {
            if (lowered.Contains(pattern, StringComparison.Ordinal))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.ForbiddenContent,
                    FormattableString.Invariant(
                        $"DSL string contains forbidden content pattern '{pattern}'."),
                    pointer);
            }
        }
    }

    public static void ValidateOpaqueFieldName(string name, string pointer)
    {
        if (!DslIdentifiers.IsCanonicalExtensionKey(name))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidOpaqueField,
                FormattableString.Invariant(
                    $"Opaque DSL field '{name}' must use a canonical lowercase x-... extension key."),
                pointer);
        }

        string suffix = name[2..];
        string[] tokens = suffix.Split('-');
        for (int index = 0; index < tokens.Length; index++)
        {
            if (ForbiddenOpaqueNameTokens.Contains(tokens[index]))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.OpaqueDisguisedExecution,
                    FormattableString.Invariant(
                        $"Opaque DSL field '{name}' uses a forbidden execution-related name token."),
                    pointer);
            }
        }
    }

    public static void ValidateOpaqueValue(DslJsonValue value, string path)
    {
        switch (value)
        {
            case DslJsonObject obj:
                foreach (KeyValuePair<string, DslJsonValue> property in obj.Properties)
                {
                    string propertyPath = DslJsonPath.Join(path, property.Key);
                    string lowered = property.Key.ToLowerInvariant();
                    if (ForbiddenOpaqueKeys.Contains(property.Key) ||
                        ForbiddenOpaqueKeys.Contains(lowered))
                    {
                        throw RuleDslRejectException.Create(
                            DslDiagnosticCodes.OpaqueDisguisedExecution,
                            FormattableString.Invariant(
                                $"Opaque DSL field contains forbidden execution-related property '{property.Key}'."),
                            propertyPath);
                    }

                    ValidateOpaqueValue(property.Value, propertyPath);
                }

                break;
            case DslJsonArray array:
                for (int index = 0; index < array.Items.Count; index++)
                {
                    ValidateOpaqueValue(array.Items[index], DslJsonPath.Index(path, index));
                }

                break;
        }
    }
}

internal static class DslJsonCanonicalizer
{
    public static byte[] Write(DslJsonValue value, bool excludeRootExtensions)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = false }))
        {
            WriteValue(writer, value, isRoot: true, excludeRootExtensions);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteValue(
        Utf8JsonWriter writer,
        DslJsonValue value,
        bool isRoot,
        bool excludeRootExtensions)
    {
        switch (value)
        {
            case DslJsonObject obj:
                writer.WriteStartObject();
                List<KeyValuePair<string, DslJsonValue>> properties = new(obj.Properties.Count);
                foreach (KeyValuePair<string, DslJsonValue> property in obj.Properties)
                {
                    if (isRoot &&
                        excludeRootExtensions &&
                        property.Key.StartsWith("x-", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    properties.Add(property);
                }

                properties.Sort(static (left, right) =>
                    string.CompareOrdinal(left.Key, right.Key));
                for (int index = 0; index < properties.Count; index++)
                {
                    KeyValuePair<string, DslJsonValue> property = properties[index];
                    writer.WritePropertyName(property.Key);
                    WriteValue(writer, property.Value, isRoot: false, excludeRootExtensions);
                }

                writer.WriteEndObject();
                break;
            case DslJsonArray array:
                writer.WriteStartArray();
                for (int index = 0; index < array.Items.Count; index++)
                {
                    WriteValue(writer, array.Items[index], isRoot: false, excludeRootExtensions);
                }

                writer.WriteEndArray();
                break;
            case DslJsonString text:
                writer.WriteStringValue(text.Value);
                break;
            case DslJsonNumber number:
                writer.WriteRawValue(number.Raw, skipInputValidation: true);
                break;
            case DslJsonBoolean boolean:
                writer.WriteBooleanValue(boolean.Value);
                break;
            case DslJsonNull:
                writer.WriteNullValue();
                break;
            default:
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidJson,
                    "DSL JSON value is not a supported typed node.",
                    "/");
        }
    }
}

internal static class DslDocumentMapper
{
    private static readonly string[] NoFields = Array.Empty<string>();
    private static readonly string[] TriggerFields = { "kind", "schema", "schemaVersion", "parameters" };
    private static readonly string[] TargetFields =
    {
        "resolver", "schema", "schemaVersion", "parameters", "maxTargets", "binding",
    };
    private static readonly string[] ActionFields =
    {
        "kind", "schema", "schemaVersion", "parameters", "inputs", "capability",
    };
    private static readonly string[] LifecycleFields =
    {
        "mode", "refreshPolicy", "maximumActivations", "duration",
    };
    private static readonly string[] DurationFields = { "domain", "units" };
    private static readonly string[] BudgetFields =
    {
        "maxInstructions", "maxTargets", "maxCommands", "maxEvents", "maxCausalDepth",
        "maxActivationsPerWindow",
    };
    private static readonly string[] ObjectBindingFields = { "kind", "worldHigh", "worldLow", "objectKind", "stableHigh", "stableLow" };

    public static RuleDslDocument Map(DslJsonObject root, RuleDslParserLimits limits)
    {
        ValidateRootFields(root, limits, out List<OpaqueDslField> opaqueFields);

        string id = RequireString(root, "id", string.Empty);
        if (!DslIdentifiers.IsCanonicalNamespacedId(id, 128))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidIdentifier,
                FormattableString.Invariant($"DSL rule id '{id}' is not a canonical identifier."),
                "/id");
        }

        string ns = RequireString(root, "namespace", string.Empty);
        if (!DslIdentifiers.IsCanonicalNamespacedId(ns, 128))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidIdentifier,
                FormattableString.Invariant($"DSL rule namespace '{ns}' is not a canonical identifier."),
                "/namespace");
        }

        DefinitionVersion version = ReadVersion(RequireString(root, "version", string.Empty), "/version");
        ModTrustLevel trustLevel = ReadOptionalString(root, "trustLevel", string.Empty, "L1") is { } trustText
            ? ParseTrustLevel(trustText, "/trustLevel")
            : ModTrustLevel.L1Rules;
        RuleScopeKind scopePolicy = ParseScopePolicy(
            RequireString(root, "scopePolicy", string.Empty),
            "/scopePolicy");
        TargetBindingMode targetBinding = ReadOptionalString(root, "targetBinding", string.Empty, null) is { } bindingText
            ? ParseTargetBinding(bindingText, "/targetBinding")
            : TargetBindingMode.SnapshotAtTrigger;
        OwnedStateRemovalPolicy removalPolicy = ReadOptionalString(root, "removalPolicy", string.Empty, null) is { } removalText
            ? ParseRemovalPolicy(removalText, "/removalPolicy")
            : OwnedStateRemovalPolicy.RemoveOwnedState;
        RuleConflictPolicy conflictPolicy = ReadOptionalString(root, "conflictPolicy", string.Empty, null) is { } conflictText
            ? ParseConflictPolicy(conflictText, "/conflictPolicy")
            : RuleConflictPolicy.Reject;
        int priority = ReadOptionalInt32(root, "priority", string.Empty, 0);
        string? conflictGroup = ReadOptionalString(root, "conflictGroup", string.Empty, null);
        if (conflictGroup is not null && !DslIdentifiers.IsCanonicalNamespacedId(conflictGroup, 128))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidIdentifier,
                FormattableString.Invariant($"DSL conflict group '{conflictGroup}' is not canonical."),
                "/conflictGroup");
        }

        IReadOnlyList<string> requiredCapabilities = ReadRequiredCapabilities(root);
        RuleDslBudget budget = ReadBudget(RequireObject(root, "budget", string.Empty));
        RuleDslLifecycle lifecycle = ReadLifecycle(RequireObject(root, "lifecycle", string.Empty));
        IReadOnlyList<RuleDslTrigger> triggers = ReadTriggers(RequireArray(root, "triggers", string.Empty));
        RuleDslCondition condition = ReadCondition(RequireField(root, "condition", string.Empty), "/condition");
        RuleDslTargets targets = ReadTargets(RequireObject(root, "targets", string.Empty), targetBinding);
        IReadOnlyList<RuleDslAction> actions = ReadActions(RequireArray(root, "actions", string.Empty));

        byte[] canonicalJson = DslJsonCanonicalizer.Write(root, excludeRootExtensions: false);
        string contentHash;
        DslJsonValue? contentHashValue = root.Get("contentHash");
        if (contentHashValue is null)
        {
            byte[] semanticCanonical = DslJsonCanonicalizer.Write(root, excludeRootExtensions: true);
            byte[] digest = SHA256.HashData(semanticCanonical);
            contentHash = "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
        }
        else
        {
            if (contentHashValue is not DslJsonString contentHashString ||
                !ModContentHash.TryNormalize(contentHashString.Value, out string normalized))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidFieldValue,
                    "DSL contentHash must be sha256:<64 lowercase hex> or 64 lowercase hex characters.",
                    "/contentHash");
            }

            contentHash = normalized;
        }

        return new RuleDslDocument(
            ns,
            id,
            version,
            contentHash,
            trustLevel,
            scopePolicy,
            triggers,
            condition,
            targets,
            actions,
            targetBinding,
            removalPolicy,
            lifecycle,
            conflictPolicy,
            priority,
            conflictGroup,
            budget,
            requiredCapabilities,
            Array.AsReadOnly(opaqueFields.ToArray()),
            canonicalJson);
    }

    private static void ValidateRootFields(
        DslJsonObject root,
        RuleDslParserLimits limits,
        out List<OpaqueDslField> opaqueFields)
    {
        opaqueFields = new List<OpaqueDslField>();
        foreach (KeyValuePair<string, DslJsonValue> property in root.Properties)
        {
            string pointer = DslJsonPath.Join(string.Empty, property.Key);
            if (property.Key.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
            {
                DslSecurity.ValidateOpaqueFieldName(property.Key, pointer);
                if (opaqueFields.Count >= limits.MaxOpaqueFields)
                {
                    throw RuleDslRejectException.Create(
                        DslDiagnosticCodes.OpaqueFieldLimitExceeded,
                        FormattableString.Invariant(
                            $"Opaque DSL field count exceeds limit {limits.MaxOpaqueFields}."),
                        pointer);
                }

                DslSecurity.ValidateOpaqueValue(property.Value, pointer);
                byte[] canonical = DslJsonCanonicalizer.Write(property.Value, excludeRootExtensions: false);
                opaqueFields.Add(new OpaqueDslField(property.Key, pointer, canonical));
                continue;
            }

            if (!IsKnownRootField(property.Key))
            {
                string code = property.Key.StartsWith('$')
                    ? DslDiagnosticCodes.ForbiddenContent
                    : DslDiagnosticCodes.UnknownField;
                throw RuleDslRejectException.Create(
                    code,
                    FormattableString.Invariant(
                        $"DSL field '{property.Key}' is not part of the restricted DSL schema."),
                    pointer);
            }
        }

        opaqueFields.Sort(static (left, right) =>
        {
            int pointerComparison = string.CompareOrdinal(left.JsonPointer, right.JsonPointer);
            return pointerComparison != 0
                ? pointerComparison
                : string.CompareOrdinal(left.Name, right.Name);
        });
    }

    private static bool IsKnownRootField(string name)
    {
        return name switch
        {
            "id" or "namespace" or "version" or "contentHash" or "trustLevel" or
            "scopePolicy" or "triggers" or "condition" or "targets" or "actions" or
            "targetBinding" or "removalPolicy" or "lifecycle" or "conflictPolicy" or
            "priority" or "conflictGroup" or "budget" or "requiredCapabilities" => true,
            _ => false,
        };
    }

    private static DefinitionVersion ReadVersion(string text, string pointer)
    {
        if (!ModSemanticVersion.TryParse(text, out ModSemanticVersion parsed) ||
            parsed.Prerelease is not null ||
            parsed.BuildMetadata is not null)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL version '{text}' must be canonical major.minor.patch without prerelease or build metadata."),
                pointer);
        }

        return new DefinitionVersion(parsed.Major, parsed.Minor, parsed.Patch);
    }

    private static ModTrustLevel ParseTrustLevel(string value, string pointer)
    {
        return value switch
        {
            "L0" or "L0Data" or "l0" or "l0_data" or "l0data" => ModTrustLevel.L0Data,
            "L1" or "L1Rules" or "l1" or "l1_rules" or "l1rules" => ModTrustLevel.L1Rules,
            "L2" or "L2Sandbox" or "l2" or "l2_sandbox" or "l2sandbox" => throw RuleDslRejectException.Create(
                DslDiagnosticCodes.UnsupportedTrustLevel,
                "Mod trust level L2Sandbox is not approved; L2 script execution is disabled in this release.",
                pointer),
            "L3" or "L3TrustedAssembly" or "l3" or "l3_trusted_assembly" or "l3trustedassembly" =>
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.TrustedAssemblyNotApproved,
                    "Mod trust level L3TrustedAssembly is not approved; trusted in-process assemblies are rejected by default.",
                    pointer),
            _ => throw InvalidEnumValue("trustLevel", value, pointer),
        };
    }

    private static RuleScopeKind ParseScopePolicy(string value, string pointer)
    {
        return value switch
        {
            "World" or "world" => RuleScopeKind.World,
            "Region" or "region" => RuleScopeKind.Region,
            "Organization" or "organization" => RuleScopeKind.Organization,
            "Team" or "team" => RuleScopeKind.Team,
            "Entity" or "entity" => RuleScopeKind.Entity,
            "Aggregate" or "aggregate" => RuleScopeKind.Aggregate,
            "Explicit" or "explicit" => RuleScopeKind.Explicit,
            _ => throw InvalidEnumValue("scopePolicy", value, pointer),
        };
    }

    private static TargetBindingMode ParseTargetBinding(string value, string pointer)
    {
        return value switch
        {
            "SnapshotAtTrigger" or "snapshot_at_trigger" or "snapshotattrigger" =>
                TargetBindingMode.SnapshotAtTrigger,
            "ResolveAtExecution" or "resolve_at_execution" or "resolveatexecution" =>
                TargetBindingMode.ResolveAtExecution,
            _ => throw InvalidEnumValue("binding", value, pointer),
        };
    }

    private static OwnedStateRemovalPolicy ParseRemovalPolicy(string value, string pointer)
    {
        return value switch
        {
            "RemoveOwnedState" or "remove_owned_state" or "removeownedstate" =>
                OwnedStateRemovalPolicy.RemoveOwnedState,
            "LetExistingEffectsExpire" or "let_existing_effects_expire" or "letexistingeffectsexpire" =>
                OwnedStateRemovalPolicy.LetExistingEffectsExpire,
            "TransferToReplacement" or "transfer_to_replacement" or "transfertoreplacement" =>
                OwnedStateRemovalPolicy.TransferToReplacement,
            "BlockRemoval" or "block_removal" or "blockremoval" =>
                OwnedStateRemovalPolicy.BlockRemoval,
            _ => throw InvalidEnumValue("removalPolicy", value, pointer),
        };
    }

    private static RuleConflictPolicy ParseConflictPolicy(string value, string pointer)
    {
        return value switch
        {
            "Reject" or "reject" => RuleConflictPolicy.Reject,
            "StablePriorityWinner" or "stable_priority_winner" or "stableprioritywinner" =>
                RuleConflictPolicy.StablePriorityWinner,
            "MergeCommands" or "merge_commands" or "mergecommands" =>
                RuleConflictPolicy.MergeCommands,
            _ => throw InvalidEnumValue("conflictPolicy", value, pointer),
        };
    }

    private static RuleLifecycleMode ParseLifecycleMode(string value, string pointer)
    {
        return value switch
        {
            "Once" or "once" => RuleLifecycleMode.Once,
            "WhileConditionTrue" or "while_condition_true" or "whileconditiontrue" =>
                RuleLifecycleMode.WhileConditionTrue,
            "Repeating" or "repeating" => RuleLifecycleMode.Repeating,
            "Persistent" or "persistent" => RuleLifecycleMode.Persistent,
            _ => throw InvalidEnumValue("mode", value, pointer),
        };
    }

    private static RuleRefreshPolicy ParseRefreshPolicy(string value, string pointer)
    {
        return value switch
        {
            "KeepExisting" or "keep_existing" or "keepexisting" => RuleRefreshPolicy.KeepExisting,
            "RefreshDuration" or "refresh_duration" or "refreshduration" =>
                RuleRefreshPolicy.RefreshDuration,
            "ReplaceExisting" or "replace_existing" or "replaceexisting" =>
                RuleRefreshPolicy.ReplaceExisting,
            "StackCapped" or "stack_capped" or "stackcapped" => RuleRefreshPolicy.StackCapped,
            _ => throw InvalidEnumValue("refreshPolicy", value, pointer),
        };
    }

    private static ComparisonOperator ParseComparison(string value, string pointer)
    {
        return value switch
        {
            "Equal" or "equal" => ComparisonOperator.Equal,
            "NotEqual" or "not_equal" or "notequal" => ComparisonOperator.NotEqual,
            "LessThan" or "less_than" or "lessthan" => ComparisonOperator.LessThan,
            "LessOrEqual" or "less_or_equal" or "lessorequal" => ComparisonOperator.LessOrEqual,
            "GreaterThan" or "greater_than" or "greaterthan" => ComparisonOperator.GreaterThan,
            "GreaterOrEqual" or "greater_or_equal" or "greaterorequal" => ComparisonOperator.GreaterOrEqual,
            _ => throw InvalidEnumValue("comparison", value, pointer),
        };
    }

    private static RuleValueType ParseRuleValueType(string value, string pointer)
    {
        return value switch
        {
            "Boolean" or "boolean" => RuleValueType.Boolean,
            "Int64" or "int64" => RuleValueType.Int64,
            "Fixed64" or "fixed64" => RuleValueType.Fixed64,
            "StringId" or "string_id" or "stringid" => RuleValueType.StringId,
            "ObjectRef" or "object_ref" or "objectref" => RuleValueType.ObjectRef,
            "EnumId" or "enum_id" or "enumid" => RuleValueType.EnumId,
            "Vector3Fixed" or "vector3_fixed" or "vector3fixed" => RuleValueType.Vector3Fixed,
            _ => throw InvalidEnumValue("resultType", value, pointer),
        };
    }

    private static IReadOnlyList<string> ReadRequiredCapabilities(DslJsonObject root)
    {
        DslJsonValue? value = root.Get("requiredCapabilities");
        if (value is null)
        {
            return Array.AsReadOnly(Array.Empty<string>());
        }

        if (value is not DslJsonArray array)
        {
            throw InvalidField("requiredCapabilities", "array", "/requiredCapabilities");
        }

        List<string> capabilities = new(array.Items.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < array.Items.Count; index++)
        {
            string pointer = DslJsonPath.Index("/requiredCapabilities", index);
            if (array.Items[index] is not DslJsonString text)
            {
                throw InvalidFieldValue("requiredCapabilities entry", "string", pointer);
            }

            if (!DslIdentifiers.IsCanonicalCapability(text.Value))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidIdentifier,
                    FormattableString.Invariant(
                        $"DSL required capability '{text.Value}' is not canonical."),
                    pointer);
            }

            if (!seen.Add(text.Value))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.DuplicateCapability,
                    FormattableString.Invariant(
                        $"DSL required capability '{text.Value}' is duplicated."),
                    pointer);
            }

            capabilities.Add(text.Value);
        }

        return Array.AsReadOnly(capabilities.ToArray());
    }

    private static RuleDslBudget ReadBudget(DslJsonObject budget)
    {
        EnsureKnownFields(budget, "/budget", BudgetFields);
        int maxInstructions = ReadNonNegativeInt32(budget, "maxInstructions", "/budget");
        int maxTargets = ReadNonNegativeInt32(budget, "maxTargets", "/budget");
        int maxCommands = ReadNonNegativeInt32(budget, "maxCommands", "/budget");
        int maxEvents = ReadNonNegativeInt32(budget, "maxEvents", "/budget");
        int maxCausalDepth = ReadNonNegativeInt32(budget, "maxCausalDepth", "/budget");
        if (maxCausalDepth > ushort.MaxValue)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL budget maxCausalDepth {maxCausalDepth} exceeds {ushort.MaxValue}."),
                "/budget/maxCausalDepth");
        }

        int maxActivationsPerWindow = ReadNonNegativeInt32(
            budget,
            "maxActivationsPerWindow",
            "/budget");
        return new RuleDslBudget(
            maxInstructions,
            maxTargets,
            maxCommands,
            maxEvents,
            (ushort)maxCausalDepth,
            maxActivationsPerWindow);
    }

    private static RuleDslLifecycle ReadLifecycle(DslJsonObject lifecycle)
    {
        EnsureKnownFields(lifecycle, "/lifecycle", LifecycleFields);
        RuleLifecycleMode mode = ParseLifecycleMode(
            RequireString(lifecycle, "mode", "/lifecycle"),
            "/lifecycle/mode");
        RuleRefreshPolicy refreshPolicy = ReadOptionalString(lifecycle, "refreshPolicy", "/lifecycle", "KeepExisting") is { } refresh
            ? ParseRefreshPolicy(refresh, "/lifecycle/refreshPolicy")
            : RuleRefreshPolicy.KeepExisting;
        int maximumActivations = ReadOptionalInt32(lifecycle, "maximumActivations", "/lifecycle", 0);
        if (maximumActivations < 0)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL lifecycle maximumActivations must be non-negative: {maximumActivations}."),
                "/lifecycle/maximumActivations");
        }

        TimeDuration? duration = null;
        DslJsonValue? durationValue = lifecycle.Get("duration");
        if (durationValue is not null)
        {
            if (durationValue is not DslJsonObject durationObject)
            {
                throw InvalidField("duration", "object", "/lifecycle/duration");
            }

            EnsureKnownFields(durationObject, "/lifecycle/duration", DurationFields);
            string domain = RequireString(durationObject, "domain", "/lifecycle/duration");
            if (!DslIdentifiers.IsCanonicalNamespacedId(domain, 128))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidIdentifier,
                    FormattableString.Invariant(
                        $"DSL lifecycle duration domain '{domain}' is not canonical."),
                    "/lifecycle/duration/domain");
            }

            long units = RequireInt64(durationObject, "units", "/lifecycle/duration");
            if (units < 0)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidFieldValue,
                    FormattableString.Invariant(
                        $"DSL lifecycle duration units must be non-negative: {units}."),
                    "/lifecycle/duration/units");
            }

            duration = new TimeDuration(new TimeDomainId(domain), units);
        }

        return new RuleDslLifecycle(mode, refreshPolicy, maximumActivations, duration);
    }

    private static IReadOnlyList<RuleDslTrigger> ReadTriggers(DslJsonArray triggers)
    {
        if (triggers.Items.Count == 0)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                "DSL triggers must contain at least one trigger.",
                "/triggers");
        }

        List<RuleDslTrigger> result = new(triggers.Items.Count);
        for (int index = 0; index < triggers.Items.Count; index++)
        {
            string pointer = DslJsonPath.Index("/triggers", index);
            if (triggers.Items[index] is not DslJsonObject trigger)
            {
                throw InvalidFieldValue("triggers entry", "object", pointer);
            }

            EnsureKnownFields(trigger, pointer, TriggerFields);
            string kind = RequireCanonicalId(trigger, "kind", pointer, 256, "trigger kind");
            string schema = RequireCanonicalId(trigger, "schema", pointer, 256, "trigger schema");
            int version = RequirePositiveInt32(trigger, "schemaVersion", pointer, "trigger schemaVersion");
            ReadOnlyMemory<byte> parameters = ReadOptionalParameters(trigger, pointer);
            result.Add(new RuleDslTrigger(
                new TriggerKindId(kind),
                new SchemaId(schema),
                version,
                parameters));
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private static RuleDslTargets ReadTargets(DslJsonObject targets, TargetBindingMode definitionBinding)
    {
        EnsureKnownFields(targets, "/targets", TargetFields);
        string resolver = RequireCanonicalId(targets, "resolver", "/targets", 256, "target resolver");
        string schema = RequireCanonicalId(targets, "schema", "/targets", 256, "target schema");
        int version = RequirePositiveInt32(targets, "schemaVersion", "/targets", "target schemaVersion");
        ReadOnlyMemory<byte> parameters = ReadOptionalParameters(targets, "/targets");
        int maxTargets = RequirePositiveInt32(targets, "maxTargets", "/targets", "target maxTargets");
        TargetBindingMode bindingMode = definitionBinding;
        string? explicitBinding = ReadOptionalString(targets, "binding", "/targets", null);
        if (explicitBinding is not null)
        {
            bindingMode = ParseTargetBinding(explicitBinding, "/targets/binding");
            if (bindingMode != definitionBinding)
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.TargetBindingMismatch,
                    "DSL targets binding does not match the rule targetBinding.",
                    "/targets/binding");
            }
        }

        return new RuleDslTargets(
            new TargetResolverId(resolver),
            new SchemaId(schema),
            version,
            parameters,
            maxTargets,
            bindingMode);
    }

    private static IReadOnlyList<RuleDslAction> ReadActions(DslJsonArray actions)
    {
        if (actions.Items.Count == 0)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                "DSL actions must contain at least one action.",
                "/actions");
        }

        List<RuleDslAction> result = new(actions.Items.Count);
        for (int index = 0; index < actions.Items.Count; index++)
        {
            string pointer = DslJsonPath.Index("/actions", index);
            if (actions.Items[index] is not DslJsonObject action)
            {
                throw InvalidFieldValue("actions entry", "object", pointer);
            }

            EnsureKnownFields(action, pointer, ActionFields);
            string kind = RequireCanonicalId(action, "kind", pointer, 256, "action kind");
            string schema = RequireCanonicalId(action, "schema", pointer, 256, "action schema");
            int version = RequirePositiveInt32(action, "schemaVersion", pointer, "action schemaVersion");
            ReadOnlyMemory<byte> parameters = ReadOptionalParameters(action, pointer);
            string? capabilityText = ReadOptionalString(action, "capability", pointer, null);
            string requiredCapability;
            if (capabilityText is null)
            {
                requiredCapability = "action." + kind;
            }
            else
            {
                if (!DslIdentifiers.IsCanonicalCapability(capabilityText))
                {
                    throw RuleDslRejectException.Create(
                        DslDiagnosticCodes.InvalidIdentifier,
                        FormattableString.Invariant(
                            $"DSL action capability '{capabilityText}' is not canonical."),
                        pointer + "/capability");
                }

                requiredCapability = capabilityText;
            }

            IReadOnlyList<RuleDslActionInput> inputs = ReadActionInputs(action, pointer);
            result.Add(new RuleDslAction(
                new ActionKindId(kind),
                new SchemaId(schema),
                version,
                parameters,
                inputs,
                requiredCapability));
        }

        return Array.AsReadOnly(result.ToArray());
    }

    private static IReadOnlyList<RuleDslActionInput> ReadActionInputs(DslJsonObject action, string actionPointer)
    {
        DslJsonValue? inputsValue = action.Get("inputs");
        if (inputsValue is null)
        {
            return Array.AsReadOnly(Array.Empty<RuleDslActionInput>());
        }

        string inputsPointer = actionPointer + "/inputs";
        if (inputsValue is not DslJsonObject inputs)
        {
            throw InvalidField("inputs", "object", inputsPointer);
        }

        List<RuleDslActionInput> result = new(inputs.Properties.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, DslJsonValue> property in inputs.Properties)
        {
            string bindingPointer = DslJsonPath.Join(inputsPointer, property.Key);
            if (!DslIdentifiers.IsCanonicalNamespacedId(property.Key, 256))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidIdentifier,
                    FormattableString.Invariant(
                        $"DSL action input parameter '{property.Key}' is not canonical."),
                    bindingPointer);
            }

            if (!seen.Add(property.Key))
            {
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.DuplicateKey,
                    FormattableString.Invariant(
                        $"DSL action input parameter '{property.Key}' is duplicated."),
                    bindingPointer);
            }

            RuleDslActionValueBinding binding = ReadActionValueBinding(property.Value, bindingPointer);
            result.Add(new RuleDslActionInput(property.Key, binding));
        }

        result.Sort(static (left, right) =>
            string.CompareOrdinal(left.NamespacedParameterId, right.NamespacedParameterId));
        return Array.AsReadOnly(result.ToArray());
    }

    private static RuleDslActionValueBinding ReadActionValueBinding(DslJsonValue value, string pointer)
    {
        if (value is not DslJsonObject binding)
        {
            throw InvalidFieldValue("action binding", "object", pointer);
        }

        string from = RequireString(binding, "from", pointer);
        switch (from)
        {
            case "trigger_field":
                EnsureKnownFields(
                    binding,
                    pointer,
                    "from",
                    "schema",
                    "schemaVersion",
                    "field",
                    "resultType");
                return new RuleDslTriggerFieldBinding(
                    new SchemaId(RequireCanonicalId(binding, "schema", pointer, 256, "trigger field schema")),
                    RequirePositiveInt32(binding, "schemaVersion", pointer, "trigger field schemaVersion"),
                    RequireCanonicalId(binding, "field", pointer, 256, "trigger field"),
                    ParseRuleValueType(
                        RequireString(binding, "resultType", pointer),
                        pointer + "/resultType"));
            case "literal":
                return ReadLiteralBinding(binding, pointer);
            case "target_object":
                EnsureKnownFields(binding, pointer, "from");
                return new RuleDslTargetObjectBinding();
            case "scope_anchor":
                EnsureKnownFields(binding, pointer, "from");
                return new RuleDslScopeAnchorBinding();
            case "trigger_subject":
                EnsureKnownFields(binding, pointer, "from");
                return new RuleDslTriggerSubjectBinding();
            default:
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.UnknownActionBinding,
                    FormattableString.Invariant(
                        $"DSL action binding source '{from}' is not supported."),
                    pointer + "/from");
        }
    }

    private static RuleDslActionValueBinding ReadLiteralBinding(DslJsonObject binding, string pointer)
    {
        string typeText = RequireString(binding, "type", pointer);
        RuleValueType type;
        try
        {
            type = ParseRuleValueType(typeText, pointer + "/type");
        }
        catch (RuleDslRejectException exception)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                exception.Diagnostic.Message,
                pointer + "/type");
        }

        RuleValue value;
        switch (type)
        {
            case RuleValueType.Boolean:
                EnsureKnownFields(binding, pointer, "from", "type", "value");
                value = new BooleanRuleValue(RequireBoolean(binding, "value", pointer));
                break;
            case RuleValueType.Int64:
                EnsureKnownFields(binding, pointer, "from", "type", "value");
                value = new Int64RuleValue(RequireInt64(binding, "value", pointer));
                break;
            case RuleValueType.Fixed64:
                EnsureKnownFields(binding, pointer, "from", "type", "raw");
                value = new Fixed64RuleValue(new Fixed64(RequireInt64(binding, "raw", pointer)));
                break;
            case RuleValueType.StringId:
                EnsureKnownFields(binding, pointer, "from", "type", "value");
                value = new StringIdRuleValue(RequireNonBlankString(binding, "value", pointer));
                break;
            case RuleValueType.EnumId:
                EnsureKnownFields(binding, pointer, "from", "type", "enumNamespace", "value");
                value = new EnumIdRuleValue(
                    RequireCanonicalId(binding, "enumNamespace", pointer, 256, "enum namespace"),
                    RequireCanonicalId(binding, "value", pointer, 256, "enum value"));
                break;
            case RuleValueType.ObjectRef:
                EnsureKnownFields(
                    binding,
                    pointer,
                    "from",
                    "type",
                    "worldHigh",
                    "worldLow",
                    "objectKind",
                    "stableHigh",
                    "stableLow");
                value = new ObjectRefRuleValue(ReadObjectRef(binding, pointer));
                break;
            case RuleValueType.Vector3Fixed:
                EnsureKnownFields(binding, pointer, "from", "type", "x", "y", "z");
                value = new Vector3FixedRuleValue(
                    new Fixed64(RequireInt64(binding, "x", pointer)),
                    new Fixed64(RequireInt64(binding, "y", pointer)),
                    new Fixed64(RequireInt64(binding, "z", pointer)));
                break;
            default:
                throw InvalidFieldValue("literal type", "defined RuleValueType", pointer + "/type");
        }

        return new RuleDslLiteralBinding(value);
    }

    private static RuleDslCondition ReadCondition(DslJsonValue value, string pointer)
    {
        if (value is not DslJsonObject node)
        {
            throw InvalidFieldValue("condition node", "object", pointer);
        }

        if (!node.Contains("op"))
        {
            if (node.Contains("all") || node.Contains("any"))
            {
                if (node.Contains("all") && node.Contains("any"))
                {
                    throw InvalidFieldValue("condition node", "single all or any", pointer);
                }

                string key = node.Contains("all") ? "all" : "any";
                EnsureKnownFields(node, pointer, key);
                RuleDslCondition[] children = ReadConditionChildren(
                    RequireArray(node, key, pointer),
                    pointer + "/" + key,
                    key == "all" ? ConditionOp.And : ConditionOp.Or);
                return new RuleDslLogical(
                    key == "all" ? ConditionOp.And : ConditionOp.Or,
                    children);
            }

            foreach (KeyValuePair<string, DslJsonValue> property in node.Properties)
            {
                if (property.Key.StartsWith('$'))
                {
                    throw RuleDslRejectException.Create(
                        DslDiagnosticCodes.ForbiddenContent,
                        FormattableString.Invariant(
                            $"DSL condition node field '{property.Key}' is forbidden."),
                        DslJsonPath.Join(pointer, property.Key));
                }
            }

            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.MissingRequiredField,
                "DSL condition node requires an 'op' field.",
                pointer + "/op");
        }

        if (node.Get("op") is not DslJsonString opText)
        {
            throw InvalidFieldValue("condition op", "string", pointer + "/op");
        }

        string op = opText.Value;
        switch (op)
        {
            case "boolean_constant":
                {
                    EnsureKnownFields(node, pointer, "op", "value");
                    return new RuleDslBooleanConstant(RequireBoolean(node, "value", pointer));
                }

            case "int64_constant":
                {
                    EnsureKnownFields(node, pointer, "op", "value");
                    return new RuleDslInt64Constant(RequireInt64(node, "value", pointer));
                }

            case "fixed64_constant":
                {
                    EnsureKnownFields(node, pointer, "op", "raw");
                    return new RuleDslFixed64Constant(RequireInt64(node, "raw", pointer));
                }

            case "string_id_constant":
                {
                    EnsureKnownFields(node, pointer, "op", "value");
                    return new RuleDslStringIdConstant(RequireNonBlankString(node, "value", pointer));
                }

            case "object_ref_constant":
                {
                    EnsureKnownFields(
                        node,
                        pointer,
                        "op",
                        "worldHigh",
                        "worldLow",
                        "objectKind",
                        "stableHigh",
                        "stableLow");
                    return new RuleDslObjectRefConstant(ReadObjectRef(node, pointer));
                }

            case "enum_constant":
                {
                    EnsureKnownFields(node, pointer, "op", "enumNamespace", "value");
                    return new RuleDslEnumIdConstant(
                        RequireCanonicalId(node, "enumNamespace", pointer, 256, "enum namespace"),
                        RequireCanonicalId(node, "value", pointer, 256, "enum value"));
                }

            case "and":
            case "or":
            case "not":
                {
                    EnsureKnownFields(node, pointer, "op", "children");
                    ConditionOp logicalOp = op switch
                    {
                        "and" => ConditionOp.And,
                        "or" => ConditionOp.Or,
                        _ => ConditionOp.Not,
                    };
                    RuleDslCondition[] children = ReadConditionChildren(
                        RequireArray(node, "children", pointer),
                        pointer + "/children",
                        logicalOp);
                    return new RuleDslLogical(logicalOp, children);
                }

            case "all":
            case "any":
                {
                    EnsureKnownFields(node, pointer, "op");
                    throw RuleDslRejectException.Create(
                        DslDiagnosticCodes.UnsupportedNode,
                        "DSL condition op all/any must be written as a wrapper field, not an op value.",
                        pointer + "/op");
                }

            case "compare":
                {
                    EnsureKnownFields(node, pointer, "op", "left", "comparison", "right");
                    RuleDslCondition left = ReadCondition(RequireField(node, "left", pointer), pointer + "/left");
                    ComparisonOperator comparison = ParseComparison(
                        RequireString(node, "comparison", pointer),
                        pointer + "/comparison");
                    RuleDslCondition right = ReadCondition(RequireField(node, "right", pointer), pointer + "/right");
                    return new RuleDslCompare(left, comparison, right);
                }

            case "read_attribute":
                {
                    EnsureKnownFields(node, pointer, "op", "binding", "attributeId");
                    return new RuleDslAttributeRead(
                        ReadObjectBinding(RequireObject(node, "binding", pointer), pointer + "/binding"),
                        RequireCanonicalId(node, "attributeId", pointer, 256, "attributeId"));
                }

            case "has_tag":
                {
                    EnsureKnownFields(node, pointer, "op", "binding", "tagId");
                    return new RuleDslTagCheck(
                        ReadObjectBinding(RequireObject(node, "binding", pointer), pointer + "/binding"),
                        RequireCanonicalId(node, "tagId", pointer, 256, "tagId"));
                }

            case "read_field":
                {
                    EnsureKnownFields(node, pointer, "op", "binding", "fieldId");
                    return new RuleDslFieldRead(
                        ReadSpatialBinding(RequireObject(node, "binding", pointer), pointer + "/binding"),
                        RequireCanonicalId(node, "fieldId", pointer, 256, "fieldId"));
                }

            case "read_relation_count":
                {
                    EnsureKnownFields(node, pointer, "op", "binding", "relationTypeId");
                    return new RuleDslRelationCount(
                        ReadObjectBinding(RequireObject(node, "binding", pointer), pointer + "/binding"),
                        RequireCanonicalId(node, "relationTypeId", pointer, 256, "relationTypeId"));
                }

            case "read_trigger_field":
                {
                    EnsureKnownFields(node, pointer, "op", "schema", "schemaVersion", "field", "resultType");
                    return new RuleDslTriggerFieldRead(
                        new SchemaId(RequireCanonicalId(node, "schema", pointer, 256, "trigger field schema")),
                        RequirePositiveInt32(node, "schemaVersion", pointer, "trigger field schemaVersion"),
                        RequireCanonicalId(node, "field", pointer, 256, "trigger field"),
                        ParseRuleValueType(
                            RequireString(node, "resultType", pointer),
                            pointer + "/resultType"));
                }

            default:
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.UnknownNodeType,
                    FormattableString.Invariant(
                        $"DSL condition node op '{op}' is not a supported restricted AST node."),
                    pointer + "/op");
        }
    }

    private static RuleDslCondition[] ReadConditionChildren(
        DslJsonArray children,
        string pointer,
        ConditionOp op)
    {
        if (children.Items.Count == 0)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidConditionArity,
                "DSL logical condition node must contain at least one child.",
                pointer);
        }

        if (op == ConditionOp.Not && children.Items.Count != 1)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidConditionArity,
                FormattableString.Invariant(
                    $"DSL logical Not node requires exactly one child: {children.Items.Count}."),
                pointer);
        }

        RuleDslCondition[] result = new RuleDslCondition[children.Items.Count];
        for (int index = 0; index < children.Items.Count; index++)
        {
            string childPointer = DslJsonPath.ToPointer(DslJsonPath.Index(pointer, index));
            result[index] = ReadCondition(children.Items[index], childPointer);
        }

        return result;
    }

    private static ObjectBinding ReadObjectBinding(DslJsonObject binding, string pointer)
    {
        string kindText = RequireString(binding, "kind", pointer);
        switch (kindText)
        {
            case "scope_anchor":
                EnsureKnownFields(binding, pointer, "kind");
                return new ObjectBinding(ObjectBindingKind.ScopeAnchor);
            case "event_source":
                EnsureKnownFields(binding, pointer, "kind");
                return new ObjectBinding(ObjectBindingKind.EventSource);
            case "event_target":
                EnsureKnownFields(binding, pointer, "kind");
                return new ObjectBinding(ObjectBindingKind.EventTarget);
            case "explicit":
                EnsureKnownFields(binding, pointer, ObjectBindingFields);
                return new ObjectBinding(ObjectBindingKind.Explicit, ReadObjectRef(binding, pointer));
            default:
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidFieldValue,
                    FormattableString.Invariant(
                        $"DSL object binding kind '{kindText}' is not supported."),
                    pointer + "/kind");
        }
    }

    private static SpatialBinding ReadSpatialBinding(DslJsonObject binding, string pointer)
    {
        string kindText = RequireString(binding, "kind", pointer);
        switch (kindText)
        {
            case "scope_anchor":
                EnsureKnownFields(binding, pointer, "kind");
                return new SpatialBinding(SpatialBindingKind.ScopeAnchor);
            case "event_subject":
                EnsureKnownFields(binding, pointer, "kind");
                return new SpatialBinding(SpatialBindingKind.EventSubject);
            case "explicit":
                EnsureKnownFields(binding, pointer, ObjectBindingFields);
                return new SpatialBinding(SpatialBindingKind.Explicit, ReadObjectRef(binding, pointer));
            default:
                throw RuleDslRejectException.Create(
                    DslDiagnosticCodes.InvalidFieldValue,
                    FormattableString.Invariant(
                        $"DSL spatial binding kind '{kindText}' is not supported."),
                    pointer + "/kind");
        }
    }

    private static ObjectRef ReadObjectRef(DslJsonObject obj, string pointer)
    {
        ulong worldHigh = RequireUInt64(obj, "worldHigh", pointer);
        ulong worldLow = RequireUInt64(obj, "worldLow", pointer);
        string kindText = RequireCanonicalId(obj, "objectKind", pointer, 128, "objectKind");
        ulong stableHigh = RequireUInt64(obj, "stableHigh", pointer);
        ulong stableLow = RequireUInt64(obj, "stableLow", pointer);
        Result<ObjectKindId> kind = ObjectKindId.Create(kindText);
        if (!kind.IsSuccess)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                kind.Error.Message,
                pointer + "/objectKind");
        }

        Result<ObjectRef> reference = ObjectRef.Create(
            new WorldId(worldHigh, worldLow),
            kind.Value,
            new StableId(stableHigh, stableLow));
        if (!reference.IsSuccess)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                reference.Error.Message,
                pointer);
        }

        return reference.Value;
    }

    private static ReadOnlyMemory<byte> ReadOptionalParameters(DslJsonObject obj, string pointer)
    {
        DslJsonValue? value = obj.Get("parameters");
        if (value is null)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        if (value is DslJsonNull)
        {
            throw InvalidField("parameters", "non-null JSON value", pointer + "/parameters");
        }

        byte[] canonical = DslJsonCanonicalizer.Write(value, excludeRootExtensions: false);
        return canonical;
    }

    private static void EnsureKnownFields(DslJsonObject obj, string pointer, params string[] allowed)
    {
        foreach (KeyValuePair<string, DslJsonValue> property in obj.Properties)
        {
            bool known = false;
            for (int index = 0; index < allowed.Length; index++)
            {
                if (string.Equals(property.Key, allowed[index], StringComparison.Ordinal))
                {
                    known = true;
                    break;
                }
            }

            if (!known)
            {
                string propertyPath = DslJsonPath.Join(pointer, property.Key);
                string code = property.Key.StartsWith('$')
                    ? DslDiagnosticCodes.ForbiddenContent
                    : DslDiagnosticCodes.UnknownField;
                throw RuleDslRejectException.Create(
                    code,
                    FormattableString.Invariant(
                        $"DSL field '{property.Key}' is not allowed at '{DslJsonPath.ToPointer(pointer)}'."),
                    propertyPath);
            }
        }
    }

    private static DslJsonValue RequireField(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue? value = obj.Get(name);
        if (value is null)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.MissingRequiredField,
                FormattableString.Invariant($"DSL field '{name}' is required."),
                DslJsonPath.ToPointer(DslJsonPath.Join(pointer, name)));
        }

        return value;
    }

    private static string RequireString(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        if (value is not DslJsonString text)
        {
            throw InvalidField(name, "string", DslJsonPath.Join(pointer, name));
        }

        return text.Value;
    }

    private static string RequireNonBlankString(DslJsonObject obj, string name, string pointer)
    {
        string value = RequireString(obj, name, pointer);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant($"DSL field '{name}' must not be blank."),
                DslJsonPath.Join(pointer, name));
        }

        return value;
    }

    private static string? ReadOptionalString(
        DslJsonObject obj,
        string name,
        string pointer,
        string? defaultValue)
    {
        DslJsonValue? value = obj.Get(name);
        if (value is null)
        {
            return defaultValue;
        }

        if (value is not DslJsonString text)
        {
            throw InvalidField(name, "string", DslJsonPath.Join(pointer, name));
        }

        return text.Value;
    }

    private static string RequireCanonicalId(
        DslJsonObject obj,
        string name,
        string pointer,
        int maxLength,
        string description)
    {
        string value = RequireString(obj, name, pointer);
        if (!DslIdentifiers.IsCanonicalNamespacedId(value, maxLength))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidIdentifier,
                FormattableString.Invariant(
                    $"DSL {description} '{value}' is not a canonical namespaced identifier."),
                DslJsonPath.Join(pointer, name));
        }

        return value;
    }

    private static DslJsonObject RequireObject(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        return value is DslJsonObject valueObject
            ? valueObject
            : throw InvalidField(name, "object", DslJsonPath.Join(pointer, name));
    }

    private static DslJsonArray RequireArray(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        return value is DslJsonArray array
            ? array
            : throw InvalidField(name, "array", DslJsonPath.Join(pointer, name));
    }

    private static bool RequireBoolean(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        return value is DslJsonBoolean boolean
            ? boolean.Value
            : throw InvalidField(name, "boolean", DslJsonPath.Join(pointer, name));
    }

    private static int RequireInt32(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        if (value is not DslJsonNumber number)
        {
            throw InvalidField(name, "integer", DslJsonPath.Join(pointer, name));
        }

        if (!long.TryParse(
                number.Raw,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out long parsed) ||
            parsed < int.MinValue ||
            parsed > int.MaxValue)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL field '{name}' must be a 32-bit integer: '{number.Raw}'."),
                DslJsonPath.Join(pointer, name));
        }

        return (int)parsed;
    }

    private static int RequirePositiveInt32(
        DslJsonObject obj,
        string name,
        string pointer,
        string description)
    {
        int value = RequireInt32(obj, name, pointer);
        if (value <= 0)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL {description} must be positive: {value}."),
                DslJsonPath.Join(pointer, name));
        }

        return value;
    }

    private static int ReadOptionalInt32(
        DslJsonObject obj,
        string name,
        string pointer,
        int defaultValue)
    {
        return obj.Get(name) is null ? defaultValue : RequireInt32(obj, name, pointer);
    }

    private static int ReadNonNegativeInt32(DslJsonObject obj, string name, string pointer)
    {
        int value = RequireInt32(obj, name, pointer);
        if (value < 0)
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL field '{name}' must be non-negative: {value}."),
                DslJsonPath.Join(pointer, name));
        }

        return value;
    }

    private static long RequireInt64(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        if (value is not DslJsonNumber number)
        {
            throw InvalidField(name, "integer", DslJsonPath.Join(pointer, name));
        }

        if (!long.TryParse(
                number.Raw,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out long parsed))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL field '{name}' must be a signed 64-bit integer: '{number.Raw}'."),
                DslJsonPath.Join(pointer, name));
        }

        return parsed;
    }

    private static ulong RequireUInt64(DslJsonObject obj, string name, string pointer)
    {
        DslJsonValue value = RequireField(obj, name, pointer);
        if (value is not DslJsonNumber number)
        {
            throw InvalidField(name, "unsigned integer", DslJsonPath.Join(pointer, name));
        }

        if (!ulong.TryParse(
                number.Raw,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out ulong parsed))
        {
            throw RuleDslRejectException.Create(
                DslDiagnosticCodes.InvalidFieldValue,
                FormattableString.Invariant(
                    $"DSL field '{name}' must be an unsigned 64-bit integer: '{number.Raw}'."),
                DslJsonPath.Join(pointer, name));
        }

        return parsed;
    }

    private static RuleDslRejectException InvalidField(string name, string expected, string pointer)
    {
        return RuleDslRejectException.Create(
            DslDiagnosticCodes.InvalidFieldValue,
            FormattableString.Invariant(
                $"DSL field '{name}' must be a JSON {expected}."),
            pointer);
    }

    private static RuleDslRejectException InvalidFieldValue(string name, string expected, string pointer)
    {
        return RuleDslRejectException.Create(
            DslDiagnosticCodes.InvalidFieldValue,
            FormattableString.Invariant(
                $"DSL {name} must be {expected}."),
            pointer);
    }

    private static RuleDslRejectException InvalidEnumValue(string name, string value, string pointer)
    {
        return RuleDslRejectException.Create(
            DslDiagnosticCodes.InvalidFieldValue,
            FormattableString.Invariant(
                $"DSL field '{name}' has unsupported value '{value}'."),
            pointer);
    }
}
