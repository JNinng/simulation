using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Thread-safe registry of immutable attribute definitions. Registration validates all definition fields, duplicate
/// identities, schema ownership, unit consistency, and the global dependency DAG before publishing atomically.
/// </summary>
public sealed class AttributeRegistry : IAttributeSchemaRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<AttributeId, AttributeDefinition> _definitions = new();
    private readonly Dictionary<SchemaKey, AttributeId> _schemaOwners = new();

    public Result<Unit> Register(AttributeDefinition definition)
    {
        Result<AttributeDefinition> normalized = Normalize(definition);
        if (!normalized.IsSuccess)
        {
            return Result<Unit>.Failure(normalized.Error);
        }

        AttributeDefinition snapshot = normalized.Value;
        lock (_sync)
        {
            if (_definitions.TryGetValue(snapshot.Id, out AttributeDefinition? existing))
            {
                if (DefinitionsEqual(existing, snapshot))
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Attribute identifier is already registered with a different definition.",
                    $"AttributeId: '{snapshot.Id.Value}'."));
            }

            SchemaKey schemaKey = new(snapshot.Schema.Value, snapshot.SchemaVersion);
            if (_schemaOwners.TryGetValue(schemaKey, out AttributeId schemaOwner))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Attribute schema/version is already registered.",
                    $"Schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is already registered " +
                    $"to attribute '{schemaOwner.Value}'."));
            }

            List<AttributeDefinition> tentative = new(_definitions.Count + 1);
            tentative.AddRange(_definitions.Values);
            tentative.Add(snapshot);
            Result<IReadOnlyList<AttributeId>> graphResult =
                AttributeDependencyGraph.ValidateDefinitions(tentative);
            if (!graphResult.IsSuccess)
            {
                return Result<Unit>.Failure(graphResult.Error);
            }

            _definitions.Add(snapshot.Id, snapshot);
            _schemaOwners.Add(schemaKey, snapshot.Id);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<AttributeDefinition> Get(AttributeId id)
    {
        if (!id.IsValid)
        {
            return Result<AttributeDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Attribute identifier is invalid.",
                $"AttributeId: '{id.Value}'."));
        }

        lock (_sync)
        {
            if (_definitions.TryGetValue(id, out AttributeDefinition? definition))
            {
                return Result<AttributeDefinition>.Success(definition);
            }
        }

        return Result<AttributeDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Attribute is not registered.",
            $"AttributeId: '{id.Value}'."));
    }

    public Result<IReadOnlyList<AttributeId>> GetEvaluationOrder()
    {
        lock (_sync)
        {
            List<AttributeDefinition> definitions = new(_definitions.Values);
            return AttributeDependencyGraph.ValidateDefinitions(definitions);
        }
    }

    private static Result<AttributeDefinition> Normalize(AttributeDefinition? definition)
    {
        if (definition is null)
        {
            return Result<AttributeDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Attribute definition is null."));
        }

        if (!definition.Id.IsValid)
        {
            return ValidationFailure(
                "Attribute identifier is invalid.",
                $"AttributeId: '{definition.Id.Value}'.");
        }

        if (!AttributeId.IsValidIdentifier(definition.Schema.Value))
        {
            return ValidationFailure(
                "Attribute schema identifier is invalid.",
                $"SchemaId: '{definition.Schema.Value}'.");
        }

        if (definition.SchemaVersion <= 0)
        {
            return ValidationFailure(
                "Attribute schema version must be positive.",
                $"SchemaVersion: {definition.SchemaVersion}.");
        }

        if (!AttributeId.IsValidIdentifier(definition.UnitId))
        {
            return ValidationFailure(
                "Attribute unit identifier is invalid.",
                $"AttributeId: '{definition.Id.Value}'; UnitId: '{definition.UnitId}'.");
        }

        if (definition.Minimum.Raw > definition.Maximum.Raw)
        {
            return ValidationFailure(
                "Attribute minimum exceeds maximum.",
                $"AttributeId: '{definition.Id.Value}'; Minimum: {definition.Minimum.Raw}; " +
                $"Maximum: {definition.Maximum.Raw}.");
        }

        if (!string.Equals(definition.DefaultBase.UnitId, definition.UnitId, StringComparison.Ordinal))
        {
            return ValidationFailure(
                "Attribute default base unit does not match the attribute unit.",
                $"AttributeId: '{definition.Id.Value}'; attribute unit: '{definition.UnitId}'; " +
                $"default base unit: '{definition.DefaultBase.UnitId}'.");
        }

        if (definition.DefaultBase.Value.Raw < definition.Minimum.Raw ||
            definition.DefaultBase.Value.Raw > definition.Maximum.Raw)
        {
            return ValidationFailure(
                "Attribute default base value is outside the attribute range.",
                $"AttributeId: '{definition.Id.Value}'; default base: {definition.DefaultBase.Value.Raw}; " +
                $"range: [{definition.Minimum.Raw}, {definition.Maximum.Raw}].");
        }

        if (definition.DerivedDependencies is null)
        {
            return ValidationFailure(
                "Attribute derived dependencies list is null.",
                $"AttributeId: '{definition.Id.Value}'.");
        }

        if (definition.StackingGroups is null)
        {
            return ValidationFailure(
                "Attribute stacking groups list is null.",
                $"AttributeId: '{definition.Id.Value}'.");
        }

        AttributeId[] dependencies = new AttributeId[definition.DerivedDependencies.Count];
        HashSet<AttributeId> seenDependencies = new();
        for (int index = 0; index < definition.DerivedDependencies.Count; index++)
        {
            AttributeId dependency = definition.DerivedDependencies[index];
            if (!dependency.IsValid)
            {
                return ValidationFailure(
                    "Attribute derived dependency identifier is invalid.",
                    $"AttributeId: '{definition.Id.Value}'; index: {index}.");
            }

            if (!seenDependencies.Add(dependency))
            {
                return ValidationFailure(
                    "Attribute derived dependency is duplicated.",
                    $"AttributeId: '{definition.Id.Value}'; dependency: '{dependency.Value}'.");
            }

            dependencies[index] = dependency;
        }

        StackingGroupDefinition[] stackingGroups = new StackingGroupDefinition[definition.StackingGroups.Count];
        HashSet<string> seenGroups = new(StringComparer.Ordinal);
        for (int index = 0; index < definition.StackingGroups.Count; index++)
        {
            StackingGroupDefinition group = definition.StackingGroups[index];
            if (group is null)
            {
                return ValidationFailure(
                    "Attribute stacking group is null.",
                    $"AttributeId: '{definition.Id.Value}'; index: {index}.");
            }

            if (!AttributeId.IsValidIdentifier(group.GroupId))
            {
                return ValidationFailure(
                    "Stacking group identifier is invalid.",
                    $"AttributeId: '{definition.Id.Value}'; index: {index}; GroupId: '{group.GroupId}'.");
            }

            if (!IsDefinedPolicy(group.Policy))
            {
                return ValidationFailure(
                    "Stacking group policy is not defined.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'; " +
                    $"Policy: {(byte)group.Policy}.");
            }

            if (group.GroupOrder < 0)
            {
                return ValidationFailure(
                    "Stacking group order must be non-negative.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'; " +
                    $"GroupOrder: {group.GroupOrder}.");
            }

            if (group.MaximumStacks <= 0)
            {
                return ValidationFailure(
                    "Stacking group maximum stacks must be positive.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'; " +
                    $"MaximumStacks: {group.MaximumStacks}.");
            }

            if (!seenGroups.Add(group.GroupId))
            {
                return ValidationFailure(
                    "Stacking group identifier is duplicated.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'.");
            }

            stackingGroups[index] = group;
        }

        return Result<AttributeDefinition>.Success(new AttributeDefinition(
            definition.Id,
            definition.Schema,
            definition.SchemaVersion,
            definition.UnitId,
            definition.Minimum,
            definition.Maximum,
            definition.DefaultBase,
            Array.AsReadOnly(dependencies),
            Array.AsReadOnly(stackingGroups),
            definition.EnableExplain));
    }

    private static bool DefinitionsEqual(AttributeDefinition left, AttributeDefinition right)
    {
        if (left.Id != right.Id ||
            !string.Equals(left.Schema.Value, right.Schema.Value, StringComparison.Ordinal) ||
            left.SchemaVersion != right.SchemaVersion ||
            !string.Equals(left.UnitId, right.UnitId, StringComparison.Ordinal) ||
            left.Minimum.Raw != right.Minimum.Raw ||
            left.Maximum.Raw != right.Maximum.Raw ||
            left.DefaultBase.Value.Raw != right.DefaultBase.Value.Raw ||
            !string.Equals(left.DefaultBase.UnitId, right.DefaultBase.UnitId, StringComparison.Ordinal) ||
            left.EnableExplain != right.EnableExplain ||
            left.DerivedDependencies.Count != right.DerivedDependencies.Count ||
            left.StackingGroups.Count != right.StackingGroups.Count)
        {
            return false;
        }

        for (int index = 0; index < left.DerivedDependencies.Count; index++)
        {
            if (left.DerivedDependencies[index] != right.DerivedDependencies[index])
            {
                return false;
            }
        }

        for (int index = 0; index < left.StackingGroups.Count; index++)
        {
            if (!string.Equals(
                    left.StackingGroups[index].GroupId,
                    right.StackingGroups[index].GroupId,
                    StringComparison.Ordinal) ||
                left.StackingGroups[index].Policy != right.StackingGroups[index].Policy ||
                left.StackingGroups[index].GroupOrder != right.StackingGroups[index].GroupOrder ||
                left.StackingGroups[index].MaximumStacks != right.StackingGroups[index].MaximumStacks)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDefinedPolicy(StackingPolicy policy)
        => policy is StackingPolicy.Sum
            or StackingPolicy.HighestMagnitude
            or StackingPolicy.HighestValue
            or StackingPolicy.ReplaceByPriority
            or StackingPolicy.StackCapped
            or StackingPolicy.DiminishingReturns
            or StackingPolicy.Exclusive;

    private static Result<AttributeDefinition> ValidationFailure(string message, string detail)
        => Result<AttributeDefinition>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));

    private readonly record struct SchemaKey(string SchemaId, int Version);
}
