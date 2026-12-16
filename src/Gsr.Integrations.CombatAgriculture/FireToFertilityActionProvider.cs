using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Rules.Abstractions;

namespace Gsr.Integrations.CombatAgriculture;

/// <summary>Typed provider parameters of the fire-to-fertility soil amendment action.</summary>
public sealed record AddSoilAmendmentParameters(Fixed64 AmountPerAppliedDamage, Fixed64 MaximumPerPlot);

/// <summary>
/// Schema-versioned codec for the provider parameter payload carried by the action node. Decoding returns
/// explicit <see cref="Result{T}"/> failures for malformed, missing, unknown, duplicate or out-of-range values.
/// </summary>
public interface IAddSoilAmendmentParametersCodec
{
    Result<AddSoilAmendmentParameters> Decode(ReadOnlyMemory<byte> payload, int schemaVersion);
}

/// <summary>
/// Strict canonical-JSON decoder for <see cref="AddSoilAmendmentParameters"/> schema version 1. The payload
/// contains the two non-negative decimal fields <c>amountPerAppliedDamage</c> and <c>maximumPerPlot</c>.
/// </summary>
public sealed class AddSoilAmendmentParametersCodec : IAddSoilAmendmentParametersCodec
{
    private const int SupportedSchemaVersion = 1;
    private const string AmountField = "amountPerAppliedDamage";
    private const string MaximumField = "maximumPerPlot";

    public Result<AddSoilAmendmentParameters> Decode(ReadOnlyMemory<byte> payload, int schemaVersion)
    {
        if (schemaVersion != SupportedSchemaVersion)
        {
            return Result<AddSoilAmendmentParameters>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Unsupported soil amendment parameter schema version.",
                $"Expected={SupportedSchemaVersion}; Actual={schemaVersion}."));
        }

        if (payload.IsEmpty)
        {
            return Result<AddSoilAmendmentParameters>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Soil amendment parameter payload is empty."));
        }

        try
        {
            JsonReaderOptions options = new()
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 16,
            };
            Utf8JsonReader reader = new(payload.Span, options);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return Failure("Soil amendment parameter payload must be a JSON object.");
            }

            bool hasAmount = false;
            bool hasMaximum = false;
            Fixed64 amount = Fixed64.Zero;
            Fixed64 maximum = Fixed64.Zero;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    if (reader.Read())
                    {
                        return Failure("Soil amendment parameter payload contains trailing data.");
                    }

                    if (!hasAmount || !hasMaximum)
                    {
                        return Failure(
                            "Soil amendment parameters require both amountPerAppliedDamage and maximumPerPlot.");
                    }

                    return Result<AddSoilAmendmentParameters>.Success(
                        new AddSoilAmendmentParameters(amount, maximum));
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Failure("Soil amendment parameter payload contains an unexpected token.");
                }

                string? name = reader.GetString();
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
                {
                    return Failure(
                        $"Soil amendment parameter '{name ?? "<null>"}' must be a JSON number.");
                }

                if (string.Equals(name, AmountField, StringComparison.Ordinal))
                {
                    if (hasAmount)
                    {
                        return Failure("Soil amendment parameter 'amountPerAppliedDamage' is duplicated.");
                    }

                    Result<Fixed64> parsed = ParseNonNegativeFixed64(reader.ValueSpan, AmountField);
                    if (!parsed.IsSuccess)
                    {
                        return Result<AddSoilAmendmentParameters>.Failure(parsed.Error);
                    }

                    amount = parsed.Value;
                    hasAmount = true;
                }
                else if (string.Equals(name, MaximumField, StringComparison.Ordinal))
                {
                    if (hasMaximum)
                    {
                        return Failure("Soil amendment parameter 'maximumPerPlot' is duplicated.");
                    }

                    Result<Fixed64> parsed = ParseNonNegativeFixed64(reader.ValueSpan, MaximumField);
                    if (!parsed.IsSuccess)
                    {
                        return Result<AddSoilAmendmentParameters>.Failure(parsed.Error);
                    }

                    maximum = parsed.Value;
                    hasMaximum = true;
                }
                else
                {
                    return Failure($"Soil amendment parameter '{name ?? "<null>"}' is not supported.");
                }
            }

            return Failure("Soil amendment parameter payload is truncated.");
        }
        catch (JsonException exception)
        {
            return Failure("Soil amendment parameter payload is not valid JSON: " + exception.Message);
        }
    }

    private static Result<Fixed64> ParseNonNegativeFixed64(
        ReadOnlySpan<byte> rawUtf8,
        string fieldName)
    {
        if (rawUtf8.IsEmpty)
        {
            return ParameterFailure($"{fieldName} is empty.");
        }

        int index = 0;
        if (rawUtf8[index] == (byte)'-')
        {
            return ParameterFailure($"{fieldName} must be non-negative.");
        }

        if (rawUtf8[index] == (byte)'+')
        {
            return ParameterFailure($"{fieldName} must be a plain JSON decimal number.");
        }

        long integerValue = 0;
        int integerDigits = 0;
        bool hasDot = false;
        long fractionalValue = 0;
        int fractionalDigits = 0;
        for (; index < rawUtf8.Length; index++)
        {
            byte character = rawUtf8[index];
            if (character == (byte)'.')
            {
                if (hasDot)
                {
                    return ParameterFailure($"{fieldName} contains more than one decimal point.");
                }

                hasDot = true;
                continue;
            }

            if (character < (byte)'0' || character > (byte)'9')
            {
                return ParameterFailure(
                    $"{fieldName} contains a non-decimal character; exponent notation is not supported.");
            }

            int digit = character - (byte)'0';
            if (!hasDot)
            {
                integerDigits++;
                if (integerDigits > 10)
                {
                    return ParameterFailure($"{fieldName} integer part is too large.");
                }

                integerValue = checked((integerValue * 10) + digit);
            }
            else
            {
                fractionalDigits++;
                if (fractionalDigits > 18)
                {
                    return ParameterFailure($"{fieldName} fractional precision exceeds 18 digits.");
                }

                fractionalValue = checked((fractionalValue * 10) + digit);
            }
        }

        if (integerDigits == 0)
        {
            return ParameterFailure($"{fieldName} must contain an integer digit.");
        }

        try
        {
            Int128 denominator = 1;
            for (int power = 0; power < fractionalDigits; power++)
            {
                denominator *= 10;
            }

            Int128 numerator = checked(((Int128)integerValue * denominator) + fractionalValue);
            Int128 scaled = numerator << Fixed64.FractionalBits;
            Int128 quotient = scaled / denominator;
            Int128 remainder = scaled % denominator;
            Int128 twiceRemainder = remainder * 2;
            if (twiceRemainder > denominator ||
                (twiceRemainder == denominator && (quotient & 1) != 0))
            {
                quotient++;
            }

            if (quotient < 0 || quotient > long.MaxValue)
            {
                return ParameterFailure($"{fieldName} overflows Fixed64.");
            }

            return Result<Fixed64>.Success(new Fixed64((long)quotient));
        }
        catch (OverflowException)
        {
            return ParameterFailure($"{fieldName} overflows Fixed64.");
        }
    }

    private static Result<Fixed64> ParameterFailure(string message)
        => Result<Fixed64>.Failure(new GsrError(ErrorCode.ValidationFailed, message));

    private static Result<AddSoilAmendmentParameters> Failure(string message)
        => Result<AddSoilAmendmentParameters>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
}

/// <summary>
/// Deterministic identity factory for integration action commands. Identities depend only on the trigger event,
/// rule instance, action ordinal, world and target; no clock, random source or Guid is consulted.
/// </summary>
public interface IStableIntegrationCommandIdentityFactory
{
    (CommandId CommandId, IdempotencyKey IdempotencyKey) Create(
        WorldId world,
        EventId triggerEvent,
        StableId ruleInstance,
        int actionOrdinal,
        ObjectRef target);
}

/// <summary>Deterministic SHA-256 based implementation of <see cref="IStableIntegrationCommandIdentityFactory"/>.</summary>
public sealed class StableIntegrationCommandIdentityFactory : IStableIntegrationCommandIdentityFactory
{
    private const string DerivationNamespace = "gsr.integration.agriculture.soil-amendment";
    private const string IdempotencyPrefix = "gsr.integration.agriculture.soil-amendment";

    public (CommandId CommandId, IdempotencyKey IdempotencyKey) Create(
        WorldId world,
        EventId triggerEvent,
        StableId ruleInstance,
        int actionOrdinal,
        ObjectRef target)
    {
        if (world.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(world));
        }

        if (triggerEvent.Value.IsEmpty)
        {
            throw new ArgumentException("Trigger event identifier must not be empty.", nameof(triggerEvent));
        }

        if (ruleInstance.IsEmpty)
        {
            throw new ArgumentException("Rule instance identifier must not be empty.", nameof(ruleInstance));
        }

        if (actionOrdinal < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actionOrdinal), "Action ordinal must be non-negative.");
        }

        if (target.World != world || target.Id.IsEmpty || string.IsNullOrWhiteSpace(target.Kind.Value))
        {
            throw new ArgumentException("Target reference is invalid for the identity world.", nameof(target));
        }

        IntegrationIdentityHash hash = new("GSR-INTEGRATION-ACTION-IDENTITY", 1);
        hash.AddUInt64(world.High);
        hash.AddUInt64(world.Low);
        hash.AddStableId(triggerEvent.Value);
        hash.AddStableId(ruleInstance);
        hash.AddInt32(actionOrdinal);
        hash.AddObjectRef(target);
        byte[] digest = hash.Compute();
        ulong ordinal = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        Result<StableId> derived = StableIdDerivation.Derive(triggerEvent.Value, DerivationNamespace, ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(
                "Stable integration command identifier derivation failed: " + derived.Error.Message);
        }

        string idempotencyKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{IdempotencyPrefix}:{world.High:x16}:{world.Low:x16}:" +
            $"{triggerEvent.Value.High:x16}:{triggerEvent.Value.Low:x16}:" +
            $"{ruleInstance.High:x16}:{ruleInstance.Low:x16}:{actionOrdinal}:" +
            $"{target.Id.High:x16}:{target.Id.Low:x16}");
        return (new CommandId(derived.Value), new IdempotencyKey(idempotencyKey));
    }
}

/// <summary>
/// Rule action provider that converts a committed fire damage fact into typed agriculture soil amendment
/// commands. The provider only queries the plot version through <see cref="IAgricultureCommandService"/> and
/// returns commands to the rule runtime; it never writes fields, plots or aggregates itself.
/// </summary>
public sealed class FireToFertilityActionProvider : IRuleActionProvider
{
    public const string DamageAmountInputId = "gsr.agriculture.input.damage-amount";
    public const string DamageSourceInputId = "gsr.agriculture.input.damage-source";
    public const string PlotInputId = "gsr.agriculture.input.plot";

    private readonly IAddSoilAmendmentParametersCodec _codec;
    private readonly IAgricultureCommandService _agriculture;
    private readonly IStableIntegrationCommandIdentityFactory _identityFactory;

    public FireToFertilityActionProvider(
        IAddSoilAmendmentParametersCodec codec,
        IAgricultureCommandService agriculture,
        IStableIntegrationCommandIdentityFactory identityFactory)
    {
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _agriculture = agriculture ?? throw new ArgumentNullException(nameof(agriculture));
        _identityFactory = identityFactory ?? throw new ArgumentNullException(nameof(identityFactory));
    }

    public ActionKindId KindId => new("gsr.agriculture.add-soil-amendment");

    public SchemaId Schema => AgricultureCommandSchemas.AddSoilAmendment;

    public int SchemaVersion => AgricultureCommandSchemas.AddSoilAmendmentVersion;

    public Result<IReadOnlyList<ICommand>> BuildCommands(
        ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        in RuleActionExecutionContext context)
    {
        Result<AddSoilAmendmentParameters> decoded = _codec.Decode(parameters, SchemaVersion);
        if (!decoded.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(decoded.Error);
        }

        Result<Unit> contextValidation = ValidateContext(in context);
        if (!contextValidation.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(contextValidation.Error);
        }

        if (inputs is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Action inputs are null.");
        }

        if (!TryReadInputs(
                inputs,
                context.WorldId,
                out Fixed64 damageAmount,
                out ObjectRef source,
                out ObjectRef plot,
                out GsrError inputError))
        {
            return Result<IReadOnlyList<ICommand>>.Failure(inputError);
        }

        if (plot != context.Target)
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Plot input does not match the action target.",
                $"Plot={FormatObjectRef(plot)}; Target={FormatObjectRef(context.Target)}.");
        }

        if (damageAmount.Raw <= 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Damage amount input must be positive.",
                $"DamageAmountRaw={damageAmount.Raw}.");
        }

        Result<long> plotVersion = _agriculture.ReadPlotVersion(plot);
        if (!plotVersion.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(plotVersion.Error);
        }

        try
        {
            Fixed64 scaled = FixedMath.Multiply(
                damageAmount,
                decoded.Value.AmountPerAppliedDamage,
                FixedRoundingMode.ToEven);
            Fixed64 bounded = FixedMath.Clamp(scaled, Fixed64.Zero, decoded.Value.MaximumPerPlot);
            if (bounded.Raw <= 0)
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    "Computed soil amendment amount is not positive.",
                    $"ScaledRaw={scaled.Raw}; MaximumPerPlotRaw={decoded.Value.MaximumPerPlot.Raw}.");
            }

            if (context.Signal.EventId is not { } triggerEvent)
            {
                return Failure(ErrorCode.SchemaMismatch, "Trigger signal event identifier is missing.");
            }

            var identity = _identityFactory.Create(
                context.WorldId,
                triggerEvent,
                context.RuleInstanceId,
                context.ActionOrdinal,
                context.Target);
            AddSoilAmendmentCommand command = new(
                identity.CommandId,
                AgricultureCommandSchemas.AddSoilAmendment,
                AgricultureCommandSchemas.AddSoilAmendmentVersion,
                plot,
                bounded,
                source,
                plotVersion.Value,
                identity.IdempotencyKey,
                context.Causality);
            ICommand[] commands = [command];
            return Result<IReadOnlyList<ICommand>>.Success(Array.AsReadOnly(commands));
        }
        catch (OverflowException)
        {
            return Failure(ErrorCode.ValidationFailed, "Soil amendment amount overflowed Fixed64.");
        }
    }

    private static Result<Unit> ValidateContext(in RuleActionExecutionContext context)
    {
        if (context is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action execution context is null."));
        }

        if (context.WorldId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action execution world identifier is empty."));
        }

        if (context.SimulationTick < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action execution tick must be non-negative."));
        }

        if (context.RuleInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action execution instance identifier is empty."));
        }

        if (context.ActionOrdinal < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action ordinal must be non-negative."));
        }

        if (context.Causality.Value.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action execution causality is empty."));
        }

        if (!IsValidObjectRef(context.Target))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action target reference is incomplete."));
        }

        if (context.Target.World != context.WorldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Rule action target belongs to a different world."));
        }

        if (!string.Equals(
                context.Target.Kind.Value,
                AgricultureObjectKinds.Plot,
                StringComparison.Ordinal))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action target kind is not an agriculture plot.",
                $"Kind={context.Target.Kind.Value}."));
        }

        if (context.Signal is null || context.Signal.EventId is not { } triggerEvent ||
            triggerEvent.Value.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Trigger signal EventId is required to derive stable command identity."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool TryReadInputs(
        IReadOnlyList<ResolvedActionParameter> inputs,
        WorldId world,
        out Fixed64 damageAmount,
        out ObjectRef source,
        out ObjectRef plot,
        out GsrError error)
    {
        damageAmount = Fixed64.Zero;
        source = default;
        plot = default;
        error = default;
        HashSet<string> seen = new(StringComparer.Ordinal);
        bool hasDamage = false;
        bool hasSource = false;
        bool hasPlot = false;
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter? input = inputs[index];
            if (input is null)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action input at index is null.",
                    $"Index={index}.");
                return false;
            }

            if (input.Value is null)
            {
                error = new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Action input value is null.",
                    $"Parameter={input.NamespacedParameterId}.");
                return false;
            }

            if (!seen.Add(input.NamespacedParameterId))
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action input parameter is duplicated.",
                    $"Parameter={input.NamespacedParameterId}.");
                return false;
            }

            switch (input.NamespacedParameterId)
            {
                case DamageAmountInputId:
                    if (input.Value is not Fixed64RuleValue fixedValue)
                    {
                        error = new GsrError(
                            ErrorCode.SchemaMismatch,
                            "Damage amount input must be a Fixed64 rule value.",
                            $"ActualType={input.Value.Type}.");
                        return false;
                    }

                    damageAmount = fixedValue.Value;
                    hasDamage = true;
                    break;
                case DamageSourceInputId:
                    if (input.Value is not ObjectRefRuleValue sourceValue)
                    {
                        error = new GsrError(
                            ErrorCode.SchemaMismatch,
                            "Damage source input must be an ObjectRef rule value.",
                            $"ActualType={input.Value.Type}.");
                        return false;
                    }

                    source = sourceValue.Value;
                    hasSource = true;
                    break;
                case PlotInputId:
                    if (input.Value is not ObjectRefRuleValue plotValue)
                    {
                        error = new GsrError(
                            ErrorCode.SchemaMismatch,
                            "Plot input must be an ObjectRef rule value.",
                            $"ActualType={input.Value.Type}.");
                        return false;
                    }

                    plot = plotValue.Value;
                    hasPlot = true;
                    break;
                default:
                    error = new GsrError(
                        ErrorCode.ValidationFailed,
                        "Action input parameter is not supported by the soil amendment provider.",
                        $"Parameter={input.NamespacedParameterId}.");
                    return false;
            }
        }

        if (!hasDamage)
        {
            error = new GsrError(
                ErrorCode.SchemaMismatch,
                "Missing required action input parameter.",
                $"Parameter={DamageAmountInputId}.");
            return false;
        }

        if (!hasSource)
        {
            error = new GsrError(
                ErrorCode.SchemaMismatch,
                "Missing required action input parameter.",
                $"Parameter={DamageSourceInputId}.");
            return false;
        }

        if (!hasPlot)
        {
            error = new GsrError(
                ErrorCode.SchemaMismatch,
                "Missing required action input parameter.",
                $"Parameter={PlotInputId}.");
            return false;
        }

        if (!IsValidObjectRef(source))
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Damage source input reference is incomplete.");
            return false;
        }

        if (source.World != world)
        {
            error = new GsrError(
                ErrorCode.WrongWorld,
                "Damage source input belongs to a different world.");
            return false;
        }

        if (!IsValidObjectRef(plot))
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Plot input reference is incomplete.");
            return false;
        }

        if (plot.World != world)
        {
            error = new GsrError(
                ErrorCode.WrongWorld,
                "Plot input belongs to a different world.");
            return false;
        }

        if (!string.Equals(plot.Kind.Value, AgricultureObjectKinds.Plot, StringComparison.Ordinal))
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Plot input kind is not an agriculture plot.",
                $"Kind={plot.Kind.Value}.");
            return false;
        }

        return true;
    }

    private static bool IsValidObjectRef(ObjectRef reference)
        => !reference.World.IsEmpty &&
            !reference.Id.IsEmpty &&
            !string.IsNullOrWhiteSpace(reference.Kind.Value);

    private static string FormatObjectRef(ObjectRef reference)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.World.High:x16}:{reference.World.Low:x16}/{reference.Kind.Value}/" +
            $"{reference.Id.High:x16}:{reference.Id.Low:x16}");

    private static Result<IReadOnlyList<ICommand>> Failure(
        ErrorCode code,
        string message,
        string? detail = null)
        => Result<IReadOnlyList<ICommand>>.Failure(new GsrError(code, message, detail));
}

/// <summary>
/// Deterministic byte-oriented SHA-256 helper shared by integration identity factories. All multi-byte integers
/// are little-endian and strings are length-prefixed UTF-8; no process state participates.
/// </summary>
internal sealed class IntegrationIdentityHash
{
    private readonly List<byte> _buffer = new();

    internal IntegrationIdentityHash(string domain, int version)
    {
        ArgumentNullException.ThrowIfNull(domain);
        AddString(domain);
        AddInt32(version);
    }

    internal void AddInt32(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        Append(bytes);
    }

    internal void AddUInt64(ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        Append(bytes);
    }

    internal void AddStableId(StableId value)
    {
        AddUInt64(value.High);
        AddUInt64(value.Low);
    }

    internal void AddObjectRef(ObjectRef value)
    {
        AddUInt64(value.World.High);
        AddUInt64(value.World.Low);
        AddString(value.Kind.Value);
        AddStableId(value.Id);
    }

    internal void AddString(string? value)
    {
        if (value is null)
        {
            AddInt32(-1);
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(value);
        AddInt32(bytes.Length);
        Append(bytes);
    }

    internal byte[] Compute() => SHA256.HashData(_buffer.ToArray());

    private void Append(ReadOnlySpan<byte> value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            _buffer.Add(value[index]);
        }
    }
}
