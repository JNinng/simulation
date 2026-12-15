using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Stable identifier of an attribute definition. Comparison is ordinal and culture-independent. Identifiers are
/// non-empty, trimmed tokens without whitespace or control characters; validation happens at registry boundaries.
/// </summary>
public readonly record struct AttributeId(string Value) : IComparable<AttributeId>
{
    /// <summary>True when <see cref="Value"/> is a non-empty, trimmed token without whitespace or control characters.</summary>
    public bool IsValid => IsValidIdentifier(Value);

    public int CompareTo(AttributeId other) => string.CompareOrdinal(Value, other.Value);

    internal static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length != value.Length)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Persistent reference to one attribute of one world object.</summary>
public readonly record struct AttributeKey(ObjectRef Target, AttributeId Attribute);

/// <summary>Explicitly unit-qualified attribute value. No implicit unit conversion is defined between units.</summary>
public readonly record struct AttributeValue(Fixed64 Value, string UnitId);

/// <summary>Fixed attribute composition stages. Values are stable and persisted by numeric value.</summary>
public enum AttributeStage : byte
{
    Base = 0,
    PermanentAdd = 10,
    FlatAdd = 20,
    AdditivePercent = 30,
    Multiplicative = 40,
    Override = 50,
    Clamp = 60,
}

/// <summary>Stacking resolution policy for one modifier group. Values are stable and persisted by numeric value.</summary>
public enum StackingPolicy : byte
{
    Sum = 1,
    HighestMagnitude = 2,
    HighestValue = 3,
    ReplaceByPriority = 4,
    StackCapped = 5,
    DiminishingReturns = 6,
    Exclusive = 7,
}

/// <summary>Validated stacking group declaration within an attribute definition.</summary>
public sealed record StackingGroupDefinition(
    string GroupId,
    StackingPolicy Policy,
    int GroupOrder,
    int MaximumStacks);

/// <summary>
/// Immutable versioned attribute schema. All numeric values are Q32.32 <see cref="Fixed64"/> values expressed in
/// the explicit <see cref="UnitId"/>; <see cref="DefaultBase"/> must use the same unit and lie within
/// [<see cref="Minimum"/>, <see cref="Maximum"/>].
/// </summary>
public sealed record AttributeDefinition(
    AttributeId Id,
    SchemaId Schema,
    int SchemaVersion,
    string UnitId,
    Fixed64 Minimum,
    Fixed64 Maximum,
    AttributeValue DefaultBase,
    IReadOnlyList<AttributeId> DerivedDependencies,
    IReadOnlyList<StackingGroupDefinition> StackingGroups,
    bool EnableExplain);

/// <summary>One node of the global attribute dependency graph; <see cref="Dependencies"/> must precede it.</summary>
public sealed record AttributeDependencyNode(AttributeId Attribute, IReadOnlyList<AttributeId> Dependencies);

/// <summary>Registry of immutable attribute definitions with deterministic dependency ordering.</summary>
public interface IAttributeSchemaRegistry
{
    /// <summary>Validates and registers one definition atomically; identical re-registration is idempotent.</summary>
    Result<Unit> Register(AttributeDefinition definition);

    /// <summary>Returns the registered immutable definition or an explicit failure.</summary>
    Result<AttributeDefinition> Get(AttributeId id);

    /// <summary>Returns the deterministic global dependency topological order; cycle registration fails.</summary>
    Result<IReadOnlyList<AttributeId>> GetEvaluationOrder();
}
