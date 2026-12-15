using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Thread-safe authoritative store of modifier records. Adding an identical duplicate identifier is idempotent;
/// adding the same identifier with different content returns DuplicateIdentity. Removing an unknown identifier is
/// idempotent. Every state-changing add/remove increments the source version and marks dirty the target attribute
/// and all transitive derived dependents on the same target object using the registered attribute dependency graph.
/// Clamp modifiers that would make the effective minimum exceed the effective maximum are rejected with
/// DomainRejected.
/// </summary>
public sealed class ModifierStore : IVersionedModifierStore
{
    private static readonly IReadOnlyList<ModifierRecord> EmptyModifiers =
        Array.AsReadOnly(Array.Empty<ModifierRecord>());

    private readonly object _sync = new();
    private readonly IAttributeSchemaRegistry _schemaRegistry;
    private readonly Dictionary<ModifierId, StoredModifier> _byId = new();
    private readonly Dictionary<AttributeKey, List<StoredModifier>> _byKey = new();
    private readonly Dictionary<AttributeKey, long> _sourceVersions = new();
    private readonly HashSet<AttributeKey> _dirtyKeys = new();

    public ModifierStore(IAttributeSchemaRegistry schemaRegistry)
    {
        ArgumentNullException.ThrowIfNull(schemaRegistry);
        _schemaRegistry = schemaRegistry;
    }

    public Result<Unit> Add(ModifierRecord modifier)
    {
        Result<Unit> shapeResult = ModifierRules.ValidateShape(modifier);
        if (!shapeResult.IsSuccess)
        {
            return shapeResult;
        }

        lock (_sync)
        {
            if (_byId.TryGetValue(modifier.Id, out StoredModifier existing))
            {
                if (existing.Record.Equals(modifier))
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "Modifier identifier is already registered with different content.",
                    $"ModifierId: '{ModifierRules.FormatId(modifier.Id)}'.");
            }

            Result<AttributeDefinition> definitionResult = _schemaRegistry.Get(modifier.Target.Attribute);
            if (!definitionResult.IsSuccess)
            {
                return Failure(definitionResult.Error);
            }

            Result<StackingGroupDefinition> groupResult =
                FindStackingGroup(definitionResult.Value, modifier.StackingGroupId);
            if (!groupResult.IsSuccess)
            {
                return Failure(groupResult.Error);
            }

            Result<Unit> clampResult = ValidateClampConflictLocked(modifier, definitionResult.Value);
            if (!clampResult.IsSuccess)
            {
                return clampResult;
            }

            Result<IReadOnlyList<AttributeId>> affectedResult =
                CollectAffectedAttributes(modifier.Target.Attribute);
            if (!affectedResult.IsSuccess)
            {
                return Failure(affectedResult.Error);
            }

            StoredModifier stored = new(modifier, groupResult.Value.GroupOrder);
            _byId.Add(modifier.Id, stored);
            if (!_byKey.TryGetValue(modifier.Target, out List<StoredModifier>? entries))
            {
                entries = new List<StoredModifier>();
                _byKey.Add(modifier.Target, entries);
            }

            entries.Add(stored);
            PropagateLocked(modifier.Target.Target, affectedResult.Value);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Remove(ModifierId modifierId)
    {
        if (modifierId.Value.IsEmpty)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                "Modifier identifier is empty.",
                "ModifierId must contain a non-empty StableId.");
        }

        lock (_sync)
        {
            if (!_byId.TryGetValue(modifierId, out StoredModifier stored))
            {
                return Result<Unit>.Success(Unit.Value);
            }

            AttributeKey key = stored.Record.Target;
            Result<IReadOnlyList<AttributeId>> affectedResult = CollectAffectedAttributes(key.Attribute);
            if (!affectedResult.IsSuccess)
            {
                return Failure(affectedResult.Error);
            }

            if (_byKey.TryGetValue(key, out List<StoredModifier>? entries))
            {
                int index = entries.FindIndex(entry => ModifierRules.CompareIds(entry.Record.Id, modifierId) == 0);
                if (index < 0)
                {
                    return Failure(
                        ErrorCode.CoreInvariantViolation,
                        "Modifier identifier index and per-key modifier list are inconsistent.",
                        $"ModifierId: '{ModifierRules.FormatId(modifierId)}'.");
                }

                entries.RemoveAt(index);
                if (entries.Count == 0)
                {
                    _byKey.Remove(key);
                }
            }

            _byId.Remove(modifierId);
            PropagateLocked(key.Target, affectedResult.Value);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public IReadOnlyList<ModifierRecord> GetFor(AttributeKey key)
    {
        lock (_sync)
        {
            return GetForLocked(key);
        }
    }

    public Result<ModifierSnapshot> GetSnapshot(AttributeKey key)
    {
        Result<Unit> keyResult = ModifierRules.ValidateKeyArgument(key);
        if (!keyResult.IsSuccess)
        {
            return Failure<ModifierSnapshot>(keyResult.Error);
        }

        lock (_sync)
        {
            long sourceVersion = _sourceVersions.TryGetValue(key, out long version) ? version : 0;
            bool isDirty = _dirtyKeys.Contains(key);
            return Result<ModifierSnapshot>.Success(
                new ModifierSnapshot(key, sourceVersion, isDirty, GetForLocked(key)));
        }
    }

    public Result<Unit> MarkComputed(AttributeKey key, long sourceVersion)
    {
        Result<Unit> keyResult = ModifierRules.ValidateKeyArgument(key);
        if (!keyResult.IsSuccess)
        {
            return keyResult;
        }

        if (sourceVersion < 0)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                "Computed source version must be non-negative.",
                $"SourceVersion: {sourceVersion}.");
        }

        lock (_sync)
        {
            long currentVersion = _sourceVersions.TryGetValue(key, out long version) ? version : 0;
            if (currentVersion != sourceVersion)
            {
                return Failure(
                    ErrorCode.ConcurrencyConflict,
                    "Computed source version is stale.",
                    $"AttributeId: '{key.Attribute.Value}'; current source version: {currentVersion}; " +
                    $"provided source version: {sourceVersion}.");
            }

            _dirtyKeys.Remove(key);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public IReadOnlyList<AttributeKey> GetDirtyKeys()
    {
        lock (_sync)
        {
            AttributeKey[] keys = new AttributeKey[_dirtyKeys.Count];
            _dirtyKeys.CopyTo(keys);
            Array.Sort(keys, CompareKeys);
            return Array.AsReadOnly(keys);
        }
    }

    private IReadOnlyList<ModifierRecord> GetForLocked(AttributeKey key)
    {
        if (!_byKey.TryGetValue(key, out List<StoredModifier>? entries) || entries.Count == 0)
        {
            return EmptyModifiers;
        }

        StoredModifier[] copy = entries.ToArray();
        Array.Sort(copy, CompareStoredModifiers);
        ModifierRecord[] records = new ModifierRecord[copy.Length];
        for (int index = 0; index < copy.Length; index++)
        {
            records[index] = copy[index].Record;
        }

        return Array.AsReadOnly(records);
    }

    private Result<StackingGroupDefinition> FindStackingGroup(AttributeDefinition definition, string groupId)
    {
        if (definition.StackingGroups is null)
        {
            return Failure<StackingGroupDefinition>(
                ErrorCode.ValidationFailed,
                "Attribute definition stacking groups list is null.",
                $"AttributeId: '{definition.Id.Value}'.");
        }

        StackingGroupDefinition? match = null;
        foreach (StackingGroupDefinition? group in definition.StackingGroups)
        {
            if (group is null)
            {
                return Failure<StackingGroupDefinition>(
                    ErrorCode.ValidationFailed,
                    "Attribute definition stacking group is null.",
                    $"AttributeId: '{definition.Id.Value}'.");
            }

            if (!string.Equals(group.GroupId, groupId, StringComparison.Ordinal))
            {
                continue;
            }

            if (match is not null)
            {
                return Failure<StackingGroupDefinition>(
                    ErrorCode.ValidationFailed,
                    "Attribute definition contains duplicate stacking group identifier.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{groupId}'.");
            }

            match = group;
        }

        if (match is null)
        {
            return Failure<StackingGroupDefinition>(
                ErrorCode.ValidationFailed,
                "Modifier stacking group is not declared by attribute definition.",
                $"AttributeId: '{definition.Id.Value}'; StackingGroupId: '{groupId}'.");
        }

        return Result<StackingGroupDefinition>.Success(match);
    }

    private Result<Unit> ValidateClampConflictLocked(
        ModifierRecord modifier,
        AttributeDefinition definition)
    {
        if (!modifier.IsActive ||
            modifier.Operation is not (ModifierOperation.MinClamp or ModifierOperation.MaxClamp))
        {
            return Result<Unit>.Success(Unit.Value);
        }

        long effectiveMin = definition.Minimum.Raw;
        long effectiveMax = definition.Maximum.Raw;
        if (_byKey.TryGetValue(modifier.Target, out List<StoredModifier>? entries))
        {
            foreach (StoredModifier entry in entries)
            {
                ModifierRecord record = entry.Record;
                if (!record.IsActive)
                {
                    continue;
                }

                if (record.Operation == ModifierOperation.MinClamp && record.Amount.Raw > effectiveMin)
                {
                    effectiveMin = record.Amount.Raw;
                }
                else if (record.Operation == ModifierOperation.MaxClamp && record.Amount.Raw < effectiveMax)
                {
                    effectiveMax = record.Amount.Raw;
                }
            }
        }

        if (modifier.Operation == ModifierOperation.MinClamp && modifier.Amount.Raw > effectiveMin)
        {
            effectiveMin = modifier.Amount.Raw;
        }
        else if (modifier.Operation == ModifierOperation.MaxClamp && modifier.Amount.Raw < effectiveMax)
        {
            effectiveMax = modifier.Amount.Raw;
        }

        if (effectiveMin > effectiveMax)
        {
            return Failure(
                ErrorCode.DomainRejected,
                "Clamp modifier would make effective minimum exceed effective maximum.",
                $"ModifierId: '{ModifierRules.FormatId(modifier.Id)}'; " +
                $"AttributeId: '{modifier.Target.Attribute.Value}'; " +
                $"proposed effective minimum: {effectiveMin}; proposed effective maximum: {effectiveMax}.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<IReadOnlyList<AttributeId>> CollectAffectedAttributes(AttributeId root)
    {
        Result<IReadOnlyList<AttributeId>> orderResult = _schemaRegistry.GetEvaluationOrder();
        if (!orderResult.IsSuccess)
        {
            return Failure<IReadOnlyList<AttributeId>>(orderResult.Error);
        }

        Dictionary<AttributeId, List<AttributeId>> directDependents = new();
        foreach (AttributeId attribute in orderResult.Value)
        {
            Result<AttributeDefinition> definitionResult = _schemaRegistry.Get(attribute);
            if (!definitionResult.IsSuccess)
            {
                return Failure<IReadOnlyList<AttributeId>>(definitionResult.Error);
            }

            foreach (AttributeId dependency in definitionResult.Value.DerivedDependencies)
            {
                if (!directDependents.TryGetValue(dependency, out List<AttributeId>? dependents))
                {
                    dependents = new List<AttributeId>();
                    directDependents.Add(dependency, dependents);
                }

                dependents.Add(attribute);
            }
        }

        SortedSet<AttributeId> affected = new() { root };
        Queue<AttributeId> pending = new();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            AttributeId current = pending.Dequeue();
            if (!directDependents.TryGetValue(current, out List<AttributeId>? dependents))
            {
                continue;
            }

            foreach (AttributeId dependent in dependents)
            {
                if (affected.Add(dependent))
                {
                    pending.Enqueue(dependent);
                }
            }
        }

        return Result<IReadOnlyList<AttributeId>>.Success(Array.AsReadOnly(affected.ToArray()));
    }

    private void PropagateLocked(ObjectRef target, IReadOnlyList<AttributeId> affectedAttributes)
    {
        foreach (AttributeId attribute in affectedAttributes)
        {
            AttributeKey key = new(target, attribute);
            long current = _sourceVersions.TryGetValue(key, out long version) ? version : 0;
            _sourceVersions[key] = current + 1;
            _dirtyKeys.Add(key);
        }
    }

    private static int CompareStoredModifiers(StoredModifier left, StoredModifier right)
        => ModifierRules.CompareCanonical(
            left.Record,
            left.GroupOrder,
            right.Record,
            right.GroupOrder);

    private static int CompareKeys(AttributeKey left, AttributeKey right)
    {
        int comparison = left.Target.World.High.CompareTo(right.Target.World.High);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Target.World.Low.CompareTo(right.Target.World.Low);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Target.Kind.Value, right.Target.Kind.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Target.Id.High.CompareTo(right.Target.Id.High);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Target.Id.Low.CompareTo(right.Target.Id.Low);
        if (comparison != 0)
        {
            return comparison;
        }

        return left.Attribute.CompareTo(right.Attribute);
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(code, message, detail));

    private static Result<Unit> Failure(GsrError error)
        => Result<Unit>.Failure(error);

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
        => Result<T>.Failure(new GsrError(code, message, detail));

    private static Result<T> Failure<T>(GsrError error)
        => Result<T>.Failure(error);

    private readonly record struct StoredModifier(ModifierRecord Record, int GroupOrder);
}
