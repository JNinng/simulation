using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Arithmetic contribution kind of a modifier. Values are stable and persisted by numeric value.
/// </summary>
public enum ModifierOperation : byte
{
    FlatAdd = 1,
    AdditivePercent = 2,
    Multiplicative = 3,
    Override = 4,
    MinClamp = 5,
    MaxClamp = 6,
}

/// <summary>Stable identity of one modifier record.</summary>
public readonly record struct ModifierId(StableId Value);

/// <summary>
/// Persistent, immutable modifier record targeting one attribute of one object. <see cref="Amount"/> is expressed
/// in the target attribute unit except for <see cref="ModifierOperation.AdditivePercent"/> (a ratio added to one)
/// and <see cref="ModifierOperation.Multiplicative"/> (a direct non-negative multiplier factor).
/// <see cref="ExpiresAt"/> is optional metadata validated against <see cref="CreatedAt"/>; activation lifecycle
/// is represented by <see cref="IsActive"/>.
/// </summary>
public sealed record ModifierRecord(
    ModifierId Id,
    AttributeKey Target,
    ModifierOperation Operation,
    Fixed64 Amount,
    string StackingGroupId,
    int Priority,
    ObjectRef? Source,
    DefinitionRef? SourceDefinition,
    TimePoint CreatedAt,
    TimePoint? ExpiresAt,
    bool IsActive,
    long Version);

/// <summary>
/// Immutable snapshot of the modifiers and source version for one attribute key. <see cref="Modifiers"/> is ordered
/// by stage ordinal, stacking group order, stacking group identifier, descending priority, then modifier identifier.
/// </summary>
public sealed record ModifierSnapshot(
    AttributeKey Key,
    long SourceVersion,
    bool IsDirty,
    IReadOnlyList<ModifierRecord> Modifiers);

/// <summary>
/// Authoritative mutator of attribute modifier records. <see cref="GetFor"/> returns a read-only snapshot in a
/// stable order independent of insertion order.
/// </summary>
public interface IModifierStore
{
    Result<Unit> Add(ModifierRecord modifier);

    Result<Unit> Remove(ModifierId modifierId);

    /// <summary>
    /// Returns all stored modifiers for <paramref name="key"/> (including inactive records) in deterministic order:
    /// stage ordinal, stacking group order, stacking group identifier, descending priority, modifier identifier.
    /// </summary>
    IReadOnlyList<ModifierRecord> GetFor(AttributeKey key);
}

/// <summary>
/// Versioned view of a modifier store used by calculators for cache invalidation and dirty tracking. Source
/// versions start at zero and increment on every successful state-changing add/remove for the target attribute and
/// all transitive derived dependents on the same target object.
/// </summary>
public interface IVersionedModifierStore : IModifierStore
{
    /// <summary>Returns an atomic snapshot of modifiers, source version, and dirty flag for <paramref name="key"/>.</summary>
    Result<ModifierSnapshot> GetSnapshot(AttributeKey key);

    /// <summary>
    /// Clears the dirty flag for <paramref name="key"/> when <paramref name="sourceVersion"/> matches its current
    /// source version. A stale version returns ConcurrencyConflict and leaves state unchanged.
    /// </summary>
    Result<Unit> MarkComputed(AttributeKey key, long sourceVersion);

    /// <summary>Returns dirty keys in deterministic order: target (World, Kind, StableId), then AttributeId.</summary>
    IReadOnlyList<AttributeKey> GetDirtyKeys();
}

internal static class ModifierRules
{
    public static bool IsDefined(ModifierOperation operation)
        => operation is ModifierOperation.FlatAdd
            or ModifierOperation.AdditivePercent
            or ModifierOperation.Multiplicative
            or ModifierOperation.Override
            or ModifierOperation.MinClamp
            or ModifierOperation.MaxClamp;

    public static AttributeStage StageOf(ModifierOperation operation)
        => operation switch
        {
            ModifierOperation.FlatAdd => AttributeStage.FlatAdd,
            ModifierOperation.AdditivePercent => AttributeStage.AdditivePercent,
            ModifierOperation.Multiplicative => AttributeStage.Multiplicative,
            ModifierOperation.Override => AttributeStage.Override,
            ModifierOperation.MinClamp or ModifierOperation.MaxClamp => AttributeStage.Clamp,
            _ => throw new ArgumentOutOfRangeException(
                nameof(operation),
                operation,
                "Undefined modifier operation."),
        };

    public static int CompareIds(ModifierId left, ModifierId right) => left.Value.CompareTo(right.Value);

    public static string FormatId(ModifierId id)
        => string.Create(CultureInfo.InvariantCulture, $"{id.Value.High}:{id.Value.Low}");

    public static int CompareCanonical(
        ModifierRecord left,
        int leftGroupOrder,
        ModifierRecord right,
        int rightGroupOrder)
    {
        int comparison = ((byte)StageOf(left.Operation)).CompareTo((byte)StageOf(right.Operation));
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = leftGroupOrder.CompareTo(rightGroupOrder);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.StackingGroupId, right.StackingGroupId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = right.Priority.CompareTo(left.Priority);
        if (comparison != 0)
        {
            return comparison;
        }

        return CompareIds(left.Id, right.Id);
    }

    public static bool IsValidObjectRef(ObjectRef value)
        => !value.World.IsEmpty && !value.Id.IsEmpty && !string.IsNullOrWhiteSpace(value.Kind.Value);

    public static bool IsValidTarget(AttributeKey key)
        => IsValidObjectRef(key.Target) && key.Attribute.IsValid;

    public static Result<Unit> ValidateKeyArgument(AttributeKey key)
        => IsValidTarget(key)
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Attribute key is invalid.",
                "AttributeKey requires a valid target ObjectRef and AttributeId."));

    public static Result<Unit> ValidateShape(ModifierRecord? modifier)
    {
        if (modifier is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Modifier record is null."));
        }

        if (modifier.Id.Value.IsEmpty)
        {
            return ValidationFailure(
                "Modifier identifier is empty.",
                "ModifierId must contain a non-empty StableId.");
        }

        if (!IsValidTarget(modifier.Target))
        {
            return ValidationFailure(
                "Modifier target is invalid.",
                $"ModifierId: '{FormatId(modifier.Id)}'.");
        }

        if (!IsDefined(modifier.Operation))
        {
            return ValidationFailure(
                "Modifier operation is not defined.",
                $"ModifierId: '{FormatId(modifier.Id)}'; Operation: {(byte)modifier.Operation}.");
        }

        if (!AttributeId.IsValidIdentifier(modifier.StackingGroupId))
        {
            return ValidationFailure(
                "Modifier stacking group identifier is invalid.",
                $"ModifierId: '{FormatId(modifier.Id)}'; StackingGroupId: '{modifier.StackingGroupId}'.");
        }

        if (modifier.Priority < 0)
        {
            return ValidationFailure(
                "Modifier priority must be non-negative.",
                $"ModifierId: '{FormatId(modifier.Id)}'; Priority: {modifier.Priority}.");
        }

        if (modifier.Version <= 0)
        {
            return ValidationFailure(
                "Modifier version must be positive.",
                $"ModifierId: '{FormatId(modifier.Id)}'; Version: {modifier.Version}.");
        }

        if (modifier.Operation == ModifierOperation.Multiplicative && modifier.Amount.Raw < 0)
        {
            return ValidationFailure(
                "Multiplicative modifier amount must be non-negative.",
                $"ModifierId: '{FormatId(modifier.Id)}'; AmountRaw: {modifier.Amount.Raw}.");
        }

        if (modifier.Source is { } source && !IsValidObjectRef(source))
        {
            return ValidationFailure(
                "Modifier source reference is invalid.",
                $"ModifierId: '{FormatId(modifier.Id)}'.");
        }

        if (modifier.SourceDefinition is { } sourceDefinition && !IsValidDefinitionRef(sourceDefinition))
        {
            return ValidationFailure(
                "Modifier source definition reference is invalid.",
                $"ModifierId: '{FormatId(modifier.Id)}'.");
        }

        if (!IsValidTimePoint(modifier.CreatedAt))
        {
            return ValidationFailure(
                "Modifier creation time point must carry a time domain.",
                $"ModifierId: '{FormatId(modifier.Id)}'.");
        }

        if (modifier.ExpiresAt is { } expiresAt)
        {
            if (!IsValidTimePoint(expiresAt))
            {
                return ValidationFailure(
                    "Modifier expiration time point must carry a time domain.",
                    $"ModifierId: '{FormatId(modifier.Id)}'.");
            }

            if (!string.Equals(
                    expiresAt.Domain.Value,
                    modifier.CreatedAt.Domain.Value,
                    StringComparison.Ordinal))
            {
                return ValidationFailure(
                    "Modifier expiration time point must use the creation time domain.",
                    $"ModifierId: '{FormatId(modifier.Id)}'; CreatedAtDomain: '{modifier.CreatedAt.Domain.Value}'; " +
                    $"ExpiresAtDomain: '{expiresAt.Domain.Value}'.");
            }

            if (expiresAt.Units <= modifier.CreatedAt.Units)
            {
                return ValidationFailure(
                    "Modifier expiration time must be later than its creation time.",
                    $"ModifierId: '{FormatId(modifier.Id)}'; CreatedAtUnits: {modifier.CreatedAt.Units}; " +
                    $"ExpiresAtUnits: {expiresAt.Units}.");
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool IsValidTimePoint(TimePoint timePoint)
        => !string.IsNullOrWhiteSpace(timePoint.Domain.Value)
            && timePoint.Domain.Value.Trim().Length == timePoint.Domain.Value.Length;

    private static bool IsValidDefinitionRef(DefinitionRef reference)
    {
        if (string.IsNullOrWhiteSpace(reference.Id.Namespace) ||
            string.IsNullOrWhiteSpace(reference.Id.Name) ||
            !reference.Version.IsValid ||
            string.IsNullOrWhiteSpace(reference.ContentHash))
        {
            return false;
        }

        return true;
    }

    private static Result<Unit> ValidationFailure(string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));
}
