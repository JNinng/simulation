using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Explain record for one modifier during one calculation. <see cref="RawAmount"/> is the modifier's original
/// amount. <see cref="BeforeValue"/> and <see cref="AfterValue"/> are stage accumulator values before and after
/// this contribution: for <see cref="AttributeStage.FlatAdd"/>, <see cref="AttributeStage.Multiplicative"/>,
/// <see cref="AttributeStage.Override"/>, and <see cref="AttributeStage.Clamp"/> they are attribute values; for
/// <see cref="AttributeStage.AdditivePercent"/> they are the running aggregate percent ratio; rejected or inactive
/// contributions leave the accumulator unchanged.
/// </summary>
public sealed record ModifierContribution(
    ModifierId Modifier,
    ObjectRef? Source,
    DefinitionRef? SourceDefinition,
    AttributeStage Stage,
    string StackingGroupId,
    Fixed64 RawAmount,
    Fixed64 BeforeValue,
    Fixed64 AfterValue,
    bool WasApplied,
    string Decision);

/// <summary>Result of one attribute calculation: value with unit, monotonic computed version, and optional explanation.</summary>
public sealed record AttributeCalculation(
    AttributeValue Value,
    long AttributeVersion,
    AttributeExplanation? Explanation);

/// <summary>
/// Complete deterministic trace of one attribute calculation. <see cref="Contributions"/> is ordered by stage
/// ordinal, stacking group order, stacking group identifier, descending priority, then modifier identifier.
/// <see cref="Decisions"/> records stage intermediate values, group policy results, override/clamp arbitration,
/// clamp conflict diagnostics, and not-applied contributions. <see cref="SourceVersion"/> is the modifier source
/// version the calculation was computed from; <see cref="ComputedVersion"/> is the monotonic successful
/// calculation version for the attribute key; <see cref="WasCacheHit"/> is true when returned from the cache.
/// </summary>
public sealed record AttributeExplanation(
    AttributeValue Base,
    IReadOnlyList<ModifierContribution> Contributions,
    AttributeValue FinalValue,
    IReadOnlyList<string> Decisions,
    long SourceVersion,
    long ComputedVersion,
    bool WasCacheHit);

/// <summary>Computes attribute values from immutable definitions and stored modifiers with optional explanation.</summary>
public interface IAttributeCalculator
{
    Result<AttributeCalculation> Calculate(AttributeKey key, bool includeExplanation);
}
