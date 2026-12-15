using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Targets;

/// <summary>
/// Validates target query requests against the frozen API-RULE-004 plan/scope/wakeup shape. Structural checks
/// are shared by the registry and built-in resolvers so direct resolver calls fail with the same explicit
/// error codes as registry calls.
/// </summary>
internal static class TargetQueryPlanValidator
{
    private const int MaximumResolverKindIdLength = 256;

    public static bool IsValidResolverKindId(TargetResolverId resolver)
    {
        string? value = resolver.Value;
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumResolverKindIdLength)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    public static Result<Unit> ValidateRequest(
        TargetQueryPlan? plan,
        RuleScope? scope,
        RuleWakeup? wakeup,
        IRuleQueryContext? query,
        int maximumTargetBudget,
        int maximumParameterBytes)
    {
        if (plan is null)
        {
            return ValidationFailure(
                ErrorCode.InvalidArgument,
                "Target query plan is null.");
        }

        if (scope is null)
        {
            return ValidationFailure(
                ErrorCode.InvalidArgument,
                "Rule scope is null.");
        }

        if (wakeup is null)
        {
            return ValidationFailure(
                ErrorCode.InvalidArgument,
                "Rule wakeup is null.");
        }

        if (query is null)
        {
            return ValidationFailure(
                ErrorCode.InvalidArgument,
                "Rule query context is null.");
        }

        if (!IsValidResolverKindId(plan.Resolver))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Target resolver identifier is empty or invalid.",
                $"Resolver: '{plan.Resolver.Value}'.");
        }

        if (string.IsNullOrWhiteSpace(plan.Schema.Value))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Target query schema identifier is empty.",
                $"Resolver: '{plan.Resolver.Value}'.");
        }

        if (plan.SchemaVersion <= 0)
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Target query schema version must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolver: '{plan.Resolver.Value}'; SchemaVersion: {plan.SchemaVersion}."));
        }

        if (plan.MaxTargets <= 0)
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Target query MaxTargets must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolver: '{plan.Resolver.Value}'; MaxTargets: {plan.MaxTargets}."));
        }

        if (plan.MaxTargets > maximumTargetBudget)
        {
            return ValidationFailure(
                ErrorCode.BudgetExceeded,
                "Target query MaxTargets exceeds the configured target fan-out budget.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolver: '{plan.Resolver.Value}'; MaxTargets: {plan.MaxTargets}; " +
                    $"MaximumTargetBudget: {maximumTargetBudget}."));
        }

        if (!IsDefinedBindingMode(plan.BindingMode))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Target binding mode is not defined.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"BindingMode: {(byte)plan.BindingMode}."));
        }

        if (plan.Parameters.Length > maximumParameterBytes)
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Target query parameter payload exceeds the configured bound.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolver: '{plan.Resolver.Value}'; ParametersLength: {plan.Parameters.Length}; " +
                    $"MaximumParameterBytes: {maximumParameterBytes}."));
        }

        if (!IsDefinedScopeKind(scope.Kind))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Rule scope kind is not defined.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ScopeKind: {(byte)scope.Kind}; ScopeKey: '{scope.ScopeKey}'."));
        }

        if (string.IsNullOrWhiteSpace(scope.ScopeKey))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Rule scope key is empty.");
        }

        if (scope.Anchor is { } anchor)
        {
            Result<Unit> anchorResult = ValidateObjectRef(anchor, "Rule scope anchor");
            if (!anchorResult.IsSuccess)
            {
                return anchorResult;
            }
        }

        if (wakeup.RuleInstanceId.IsEmpty)
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Rule wakeup instance identifier is empty.");
        }

        if (wakeup.Signal is null)
        {
            return ValidationFailure(
                ErrorCode.InvalidArgument,
                "Trigger signal is null.");
        }

        if (string.IsNullOrWhiteSpace(wakeup.Signal.Kind.Value))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Trigger signal kind identifier is empty.");
        }

        if (wakeup.Signal.SimulationTick < 0)
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                "Trigger signal simulation tick must be non-negative.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SimulationTick: {wakeup.Signal.SimulationTick}."));
        }

        if (wakeup.Signal.Subject is { } subject)
        {
            Result<Unit> subjectResult = ValidateObjectRef(subject, "Trigger signal subject");
            if (!subjectResult.IsSuccess)
            {
                return subjectResult;
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static Result<WorldId?> ResolveExpectedWorld(RuleScope scope, RuleWakeup wakeup)
    {
        WorldId? expectedWorld = null;
        if (scope.Anchor is { } anchor)
        {
            expectedWorld = anchor.World;
        }

        if (wakeup.Signal.Subject is { } subject)
        {
            if (expectedWorld.HasValue && expectedWorld.Value != subject.World)
            {
                return Result<WorldId?>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    "Rule scope anchor and trigger subject belong to different worlds.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"AnchorWorld=({expectedWorld.Value.High},{expectedWorld.Value.Low}); " +
                        $"SubjectWorld=({subject.World.High},{subject.World.Low}).")));
            }

            expectedWorld = subject.World;
        }

        return Result<WorldId?>.Success(expectedWorld);
    }

    public static Result<Unit> ValidateObjectRef(ObjectRef reference, string description)
    {
        if (reference.World.IsEmpty ||
            reference.Id.IsEmpty ||
            string.IsNullOrWhiteSpace(reference.Kind.Value))
        {
            return ValidationFailure(
                ErrorCode.ValidationFailed,
                description + " has an empty identity part.",
                FormatObjectRef(reference));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static string FormatObjectRef(ObjectRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"World=({reference.World.High},{reference.World.Low})" +
            $" Kind='{reference.Kind.Value}'" +
            $" StableId=({reference.Id.High},{reference.Id.Low})");
    }

    private static Result<Unit> ValidationFailure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }

    private static bool IsDefinedBindingMode(TargetBindingMode mode)
    {
        return mode is TargetBindingMode.SnapshotAtTrigger or TargetBindingMode.ResolveAtExecution;
    }

    private static bool IsDefinedScopeKind(RuleScopeKind kind)
    {
        return kind is RuleScopeKind.World
            or RuleScopeKind.Region
            or RuleScopeKind.Organization
            or RuleScopeKind.Team
            or RuleScopeKind.Entity
            or RuleScopeKind.Aggregate
            or RuleScopeKind.Explicit;
    }
}

/// <summary>
/// Builds the canonical SHA-256 query-plan hash over plan, scope, and wakeup inputs. Encoding is
/// length-prefixed little-endian binary data with UTF-8 strings and is independent of process hash codes,
/// culture, dictionary enumeration order, and resolver output order.
/// </summary>
internal static class TargetQueryPlanHashBuilder
{
    private const string HashDomain = "GSR-RULE-TARGET-QUERY-PLAN";
    private const int EncodingVersion = 1;

    public static string Build(TargetQueryPlan plan, RuleScope scope, RuleWakeup wakeup)
    {
        CanonicalWriter writer = new();
        writer.WriteString(HashDomain);
        writer.WriteInt32(EncodingVersion);
        writer.WriteString(plan.Resolver.Value);
        writer.WriteString(plan.Schema.Value);
        writer.WriteInt32(plan.SchemaVersion);
        writer.WriteBytes(plan.Parameters.Span);
        writer.WriteInt32(plan.MaxTargets);
        writer.WriteByte((byte)plan.BindingMode);
        WriteScope(writer, scope);
        WriteWakeup(writer, wakeup);

        byte[] digest = SHA256.HashData(writer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void WriteScope(CanonicalWriter writer, RuleScope scope)
    {
        writer.WriteByte((byte)scope.Kind);
        writer.WriteString(scope.ScopeKey);
        WriteNullableObjectRef(writer, scope.Anchor);
    }

    private static void WriteWakeup(CanonicalWriter writer, RuleWakeup wakeup)
    {
        writer.WriteUInt64(wakeup.RuleInstanceId.High);
        writer.WriteUInt64(wakeup.RuleInstanceId.Low);
        TriggerSignal signal = wakeup.Signal;
        writer.WriteString(signal.Kind.Value);
        writer.WriteInt64(signal.SimulationTick);
        if (signal.Time is { } time)
        {
            writer.WriteByte(1);
            writer.WriteString(time.Domain.Value);
            writer.WriteInt64(time.Units);
        }
        else
        {
            writer.WriteByte(0);
        }

        if (signal.EventId is { } eventId)
        {
            writer.WriteByte(1);
            writer.WriteUInt64(eventId.Value.High);
            writer.WriteUInt64(eventId.Value.Low);
        }
        else
        {
            writer.WriteByte(0);
        }

        writer.WriteString(signal.PayloadSchema.Value);
        writer.WriteInt32(signal.PayloadSchemaVersion);
        writer.WriteBytes(signal.Payload.Span);
        WriteNullableObjectRef(writer, signal.Subject);
        writer.WriteUInt64(signal.Causality.Value.High);
        writer.WriteUInt64(signal.Causality.Value.Low);
    }

    private static void WriteNullableObjectRef(CanonicalWriter writer, ObjectRef? reference)
    {
        if (reference is not { } value)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteUInt64(value.World.High);
        writer.WriteUInt64(value.World.Low);
        writer.WriteString(value.Kind.Value);
        writer.WriteUInt64(value.Id.High);
        writer.WriteUInt64(value.Id.Low);
    }

    private sealed class CanonicalWriter
    {
        private readonly List<byte> _bytes = new();

        public void WriteByte(byte value) => _bytes.Add(value);

        public void WriteInt32(int value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            Append(buffer);
        }

        public void WriteInt64(long value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
            Append(buffer);
        }

        public void WriteUInt64(ulong value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
            Append(buffer);
        }

        public void WriteString(string? value)
        {
            if (value is null)
            {
                _bytes.Add(0);
                return;
            }

            _bytes.Add(1);
            byte[] encoded = Encoding.UTF8.GetBytes(value);
            WriteInt32(encoded.Length);
            Append(encoded);
        }

        public void WriteBytes(ReadOnlySpan<byte> value)
        {
            WriteInt32(value.Length);
            Append(value);
        }

        public byte[] ToArray() => _bytes.ToArray();

        private void Append(ReadOnlySpan<byte> value)
        {
            for (int index = 0; index < value.Length; index++)
            {
                _bytes.Add(value[index]);
            }
        }
    }
}
