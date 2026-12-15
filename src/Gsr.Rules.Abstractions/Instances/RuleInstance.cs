using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Rules.Abstractions;

/// <summary>Persisted lifecycle state of one rule instance.</summary>
public enum RuleInstanceState : byte
{
    Created = 0,
    Installed = 1,
    Active = 2,
    Suspended = 3,
    Completed = 4,
    Expired = 5,
    Faulted = 6,
    Retiring = 7,
    Removed = 8,
}

/// <summary>
/// Persistent authoritative state of one rule instance. <see cref="StatePayload"/> is schema-versioned opaque
/// bytes owned by the rule state schema; <see cref="OwnedResources"/> lists logical derived resource keys.
/// </summary>
public sealed record RuleInstanceRecord(
    StableId InstanceId,
    DefinitionRef Definition,
    RuleScope Scope,
    RuleInstanceState State,
    long InstalledTick,
    TimePoint? ExpiresAt,
    long LastEvaluatedTick,
    TimePoint? NextDueTime,
    int StackCount,
    long ActivationCount,
    TimePoint? CooldownUntil,
    SchemaId StateSchema,
    int StateSchemaVersion,
    ReadOnlyMemory<byte> StatePayload,
    IReadOnlyList<OwnedResourceKey> OwnedResources)
{
    private readonly ReadOnlyMemory<byte> _statePayload = StatePayload.ToArray();
    private readonly IReadOnlyList<OwnedResourceKey>? _ownedResources =
        RuleContractCopy.ReadOnlyList(OwnedResources);

    public ReadOnlyMemory<byte> StatePayload
    {
        get => _statePayload;
        init => _statePayload = value.ToArray();
    }

    public IReadOnlyList<OwnedResourceKey> OwnedResources
    {
        get => _ownedResources!;
        init => _ownedResources = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(RuleInstanceRecord? other)
    {
        return other is not null &&
            InstanceId == other.InstanceId &&
            Definition == other.Definition &&
            Equals(Scope, other.Scope) &&
            State == other.State &&
            InstalledTick == other.InstalledTick &&
            ExpiresAt == other.ExpiresAt &&
            LastEvaluatedTick == other.LastEvaluatedTick &&
            NextDueTime == other.NextDueTime &&
            StackCount == other.StackCount &&
            ActivationCount == other.ActivationCount &&
            CooldownUntil == other.CooldownUntil &&
            StateSchema == other.StateSchema &&
            StateSchemaVersion == other.StateSchemaVersion &&
            RuleContractCopy.PayloadEquals(_statePayload, other._statePayload) &&
            RuleContractCopy.ListEquals(_ownedResources, other._ownedResources);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(InstanceId);
        hash.Add(Definition);
        hash.Add(Scope);
        hash.Add(State);
        hash.Add(InstalledTick);
        hash.Add(ExpiresAt);
        hash.Add(LastEvaluatedTick);
        hash.Add(NextDueTime);
        hash.Add(StackCount);
        hash.Add(ActivationCount);
        hash.Add(CooldownUntil);
        hash.Add(StateSchema);
        hash.Add(StateSchemaVersion);
        hash.Add(RuleContractCopy.PayloadHashCode(_statePayload));
        hash.Add(RuleContractCopy.ListHashCode(_ownedResources));
        return hash.ToHashCode();
    }
}

/// <summary>
/// Structural validator for persisted rule instance records. It enforces required definition version,
/// schema-versioned state payload, time-domain-qualified time points, defined lifecycle state, and logical
/// ownership key integrity without performing runtime evaluation.
/// </summary>
public static class RuleInstanceContractValidator
{
    /// <summary>Validates a complete rule instance record.</summary>
    public static Result<Unit> Validate(RuleInstanceRecord? instance)
    {
        if (instance is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance record is null."));
        }

        if (instance.InstanceId.IsEmpty)
        {
            return ValidationFailure("Rule instance identifier is empty.");
        }

        Result<Unit> referenceResult = RuleDefinitionContractValidator.ValidateDefinitionReference(instance.Definition);
        if (!referenceResult.IsSuccess)
        {
            return referenceResult;
        }

        Result<Unit> scopeResult = ValidateScope(instance.Scope);
        if (!scopeResult.IsSuccess)
        {
            return scopeResult;
        }

        if (!RuleInstanceStateMachine.IsDefined(instance.State))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Rule instance state is not defined.",
                $"State: {(byte)instance.State}."));
        }

        if (instance.InstalledTick < 0)
        {
            return ValidationFailure(
                "Rule instance installed tick must be non-negative.",
                $"InstalledTick: {instance.InstalledTick}.");
        }

        if (instance.LastEvaluatedTick < 0)
        {
            return ValidationFailure(
                "Rule instance last evaluated tick must be non-negative.",
                $"LastEvaluatedTick: {instance.LastEvaluatedTick}.");
        }

        if (instance.StackCount < 0)
        {
            return ValidationFailure(
                "Rule instance stack count must be non-negative.",
                $"StackCount: {instance.StackCount}.");
        }

        if (instance.ActivationCount < 0)
        {
            return ValidationFailure(
                "Rule instance activation count must be non-negative.",
                $"ActivationCount: {instance.ActivationCount}.");
        }

        Result<Unit> expiresResult = ValidateOptionalTimePoint(instance.ExpiresAt, "ExpiresAt");
        if (!expiresResult.IsSuccess)
        {
            return expiresResult;
        }

        Result<Unit> nextDueResult = ValidateOptionalTimePoint(instance.NextDueTime, "NextDueTime");
        if (!nextDueResult.IsSuccess)
        {
            return nextDueResult;
        }

        Result<Unit> cooldownResult = ValidateOptionalTimePoint(instance.CooldownUntil, "CooldownUntil");
        if (!cooldownResult.IsSuccess)
        {
            return cooldownResult;
        }

        Result<Unit> payloadResult = ValidateStatePayload(
            instance.StateSchema,
            instance.StateSchemaVersion,
            instance.StatePayload);
        if (!payloadResult.IsSuccess)
        {
            return payloadResult;
        }

        return ValidateOwnedResources(instance.OwnedResources);
    }

    /// <summary>Validates that a state payload carries a non-empty schema identifier and positive schema version.</summary>
    public static Result<Unit> ValidateStatePayload(
        SchemaId stateSchema,
        int stateSchemaVersion,
        ReadOnlyMemory<byte> statePayload)
    {
        _ = statePayload;
        if (string.IsNullOrWhiteSpace(stateSchema.Value))
        {
            return ValidationFailure("Rule instance state schema identifier is empty.");
        }

        if (stateSchemaVersion <= 0)
        {
            return ValidationFailure(
                "Rule instance state schema version must be positive.",
                $"StateSchema: '{stateSchema.Value}'; StateSchemaVersion: {stateSchemaVersion}.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateScope(RuleScope? scope)
    {
        if (scope is null)
        {
            return ValidationFailure("Rule instance scope is null.");
        }

        if (!RuleEnumValidation.IsDefined(scope.Kind))
        {
            return ValidationFailure(
                "Rule instance scope kind is not defined.",
                $"Kind: {(byte)scope.Kind}.");
        }

        if (string.IsNullOrWhiteSpace(scope.ScopeKey))
        {
            return ValidationFailure("Rule instance scope key is empty.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateOptionalTimePoint(TimePoint? timePoint, string fieldName)
    {
        if (timePoint is { } value && string.IsNullOrWhiteSpace(value.Domain.Value))
        {
            return ValidationFailure(
                "Rule instance time point must carry a time domain.",
                $"{fieldName} has an empty time domain.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateOwnedResources(IReadOnlyList<OwnedResourceKey>? resources)
    {
        if (resources is null)
        {
            return ValidationFailure("Rule instance owned resource list is null.");
        }

        HashSet<OwnedResourceKey> seen = new();
        for (int index = 0; index < resources.Count; index++)
        {
            OwnedResourceKey resource = resources[index];
            if (resource.OwnerInstanceId.IsEmpty)
            {
                return ValidationFailure(
                    "Rule instance owned resource owner is empty.",
                    $"Index: {index}.");
            }

            if (string.IsNullOrWhiteSpace(resource.ResourceKindId))
            {
                return ValidationFailure(
                    "Rule instance owned resource kind is empty.",
                    $"Index: {index}.");
            }

            if (resource.ResourceId.IsEmpty)
            {
                return ValidationFailure(
                    "Rule instance owned resource identifier is empty.",
                    $"Index: {index}.");
            }

            if (!seen.Add(resource))
            {
                return ValidationFailure(
                    "Rule instance owned resource key is duplicated.",
                    $"Index: {index}; ResourceKind: '{resource.ResourceKindId}'.");
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidationFailure(string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));
}
