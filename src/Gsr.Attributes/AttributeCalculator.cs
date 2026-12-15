using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Thread-safe six-stage attribute calculator. Stages are Base/PermanentAdd (no public PermanentAdd source yet),
/// FlatAdd, AdditivePercent by stacking group, Multiplicative in stable group order, winning Override, then
/// Clamp. All Fixed64 arithmetic is checked with ToEven rounding for multiplication and division. Successful
/// calculations are cached by (AttributeKey, SourceVersion); failures are never cached. Overflow and divide-by-zero
/// faults return DomainRejected. The calculator filters inactive modifiers and never uses wall-clock time.
/// </summary>
public sealed class AttributeCalculator : IAttributeCalculator
{
    private const FixedRoundingMode RoundingMode = FixedRoundingMode.ToEven;

    private readonly object _sync = new();
    private readonly IAttributeSchemaRegistry _schemaRegistry;
    private readonly IVersionedModifierStore _modifierStore;
    private readonly Dictionary<AttributeKey, CachedCalculation> _cache = new();
    private readonly Dictionary<AttributeKey, long> _computedVersions = new();

    public AttributeCalculator(IAttributeSchemaRegistry schemaRegistry, IModifierStore modifierStore)
    {
        ArgumentNullException.ThrowIfNull(schemaRegistry);
        ArgumentNullException.ThrowIfNull(modifierStore);
        if (modifierStore is not IVersionedModifierStore versionedStore)
        {
            throw new ArgumentException(
                "Modifier store must implement IVersionedModifierStore for versioned calculation.",
                nameof(modifierStore));
        }

        _schemaRegistry = schemaRegistry;
        _modifierStore = versionedStore;
    }

    public Result<AttributeCalculation> Calculate(AttributeKey key, bool includeExplanation)
    {
        Result<Unit> keyResult = ModifierRules.ValidateKeyArgument(key);
        if (!keyResult.IsSuccess)
        {
            return Failure<AttributeCalculation>(keyResult.Error);
        }

        lock (_sync)
        {
            Result<ModifierSnapshot> snapshotResult = _modifierStore.GetSnapshot(key);
            if (!snapshotResult.IsSuccess)
            {
                return Failure<AttributeCalculation>(snapshotResult.Error);
            }

            ModifierSnapshot? snapshot = snapshotResult.Value;
            if (snapshot is null)
            {
                return Failure<AttributeCalculation>(
                    ErrorCode.ValidationFailed,
                    "Modifier snapshot is null.",
                    $"AttributeId: '{key.Attribute.Value}'.");
            }

            if (_cache.TryGetValue(key, out CachedCalculation? cached) &&
                cached.SourceVersion == snapshot.SourceVersion)
            {
                if (snapshot.IsDirty)
                {
                    Result<Unit> markHitResult = _modifierStore.MarkComputed(key, snapshot.SourceVersion);
                    if (!markHitResult.IsSuccess)
                    {
                        return Failure<AttributeCalculation>(markHitResult.Error);
                    }
                }

                AttributeExplanation? cachedExplanation = includeExplanation
                    ? cached.Explanation with { WasCacheHit = true }
                    : null;
                return Result<AttributeCalculation>.Success(new AttributeCalculation(
                    cached.Value,
                    cached.Explanation.ComputedVersion,
                    cachedExplanation));
            }

            Result<AttributeDefinition> definitionResult = _schemaRegistry.Get(key.Attribute);
            if (!definitionResult.IsSuccess)
            {
                return Failure<AttributeCalculation>(definitionResult.Error);
            }

            AttributeDefinition? definition = definitionResult.Value;
            if (definition is null)
            {
                return Failure<AttributeCalculation>(
                    ErrorCode.ValidationFailed,
                    "Attribute definition is null.",
                    $"AttributeId: '{key.Attribute.Value}'.");
            }

            if (definition.Id != key.Attribute)
            {
                return Failure<AttributeCalculation>(
                    ErrorCode.ValidationFailed,
                    "Attribute definition identifier does not match requested attribute.",
                    $"Requested: '{key.Attribute.Value}'; returned: '{definition.Id.Value}'.");
            }

            Result<Unit> definitionValidation = ValidateDefinition(
                definition,
                out List<StackingGroupDefinition> orderedGroups,
                out Dictionary<string, StackingGroupDefinition> groupById);
            if (!definitionValidation.IsSuccess)
            {
                return Failure<AttributeCalculation>(definitionValidation.Error);
            }

            Result<Unit> modifierValidation = ValidateModifiers(
                key,
                snapshot,
                groupById,
                out List<ModifierRecord> sortedModifiers);
            if (!modifierValidation.IsSuccess)
            {
                return Failure<AttributeCalculation>(modifierValidation.Error);
            }

            CalculationCore core;
            try
            {
                core = Compute(
                    definition,
                    orderedGroups,
                    sortedModifiers);
            }
            catch (OverflowException exception)
            {
                return Failure<AttributeCalculation>(
                    ErrorCode.DomainRejected,
                    "Attribute calculation overflowed.",
                    $"AttributeId: '{key.Attribute.Value}'; {exception.Message}");
            }
            catch (DivideByZeroException exception)
            {
                return Failure<AttributeCalculation>(
                    ErrorCode.DomainRejected,
                    "Attribute calculation divided by zero.",
                    $"AttributeId: '{key.Attribute.Value}'; {exception.Message}");
            }

            Result<Unit> markResult = _modifierStore.MarkComputed(key, snapshot.SourceVersion);
            if (!markResult.IsSuccess)
            {
                return Failure<AttributeCalculation>(markResult.Error);
            }

            long previousVersion = _computedVersions.TryGetValue(key, out long version) ? version : 0;
            long computedVersion = previousVersion + 1;
            AttributeExplanation explanation = new(
                core.BaseValue,
                core.Contributions,
                core.FinalValue,
                core.Decisions,
                snapshot.SourceVersion,
                computedVersion,
                false);
            _computedVersions[key] = computedVersion;
            _cache[key] = new CachedCalculation(snapshot.SourceVersion, core.FinalValue, explanation);
            return Result<AttributeCalculation>.Success(new AttributeCalculation(
                core.FinalValue,
                computedVersion,
                includeExplanation ? explanation : null));
        }
    }

    private static Result<Unit> ValidateDefinition(
        AttributeDefinition definition,
        out List<StackingGroupDefinition> orderedGroups,
        out Dictionary<string, StackingGroupDefinition> groupById)
    {
        orderedGroups = new List<StackingGroupDefinition>();
        groupById = new Dictionary<string, StackingGroupDefinition>(StringComparer.Ordinal);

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
                $"AttributeId: '{definition.Id.Value}'; MinimumRaw: {definition.Minimum.Raw}; " +
                $"MaximumRaw: {definition.Maximum.Raw}.");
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
                $"AttributeId: '{definition.Id.Value}'; default base raw: {definition.DefaultBase.Value.Raw}; " +
                $"range raw: [{definition.Minimum.Raw}, {definition.Maximum.Raw}].");
        }

        if (definition.StackingGroups is null)
        {
            return ValidationFailure(
                "Attribute stacking groups list is null.",
                $"AttributeId: '{definition.Id.Value}'.");
        }

        foreach (StackingGroupDefinition? group in definition.StackingGroups)
        {
            if (group is null)
            {
                return ValidationFailure(
                    "Attribute stacking group is null.",
                    $"AttributeId: '{definition.Id.Value}'.");
            }

            if (!AttributeId.IsValidIdentifier(group.GroupId))
            {
                return ValidationFailure(
                    "Attribute stacking group identifier is invalid.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'.");
            }

            if (!IsDefinedPolicy(group.Policy))
            {
                return ValidationFailure(
                    "Attribute stacking policy is not defined.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'; " +
                    $"Policy: {(byte)group.Policy}.");
            }

            if (group.GroupOrder < 0)
            {
                return ValidationFailure(
                    "Attribute stacking group order must be non-negative.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'; " +
                    $"GroupOrder: {group.GroupOrder}.");
            }

            if (group.MaximumStacks <= 0)
            {
                return ValidationFailure(
                    "Attribute stacking group maximum stacks must be positive.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'; " +
                    $"MaximumStacks: {group.MaximumStacks}.");
            }

            if (!groupById.TryAdd(group.GroupId, group))
            {
                return ValidationFailure(
                    "Attribute definition contains duplicate stacking group identifier.",
                    $"AttributeId: '{definition.Id.Value}'; GroupId: '{group.GroupId}'.");
            }

            orderedGroups.Add(group);
        }

        orderedGroups.Sort(CompareStackingGroups);
        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateModifiers(
        AttributeKey key,
        ModifierSnapshot snapshot,
        IReadOnlyDictionary<string, StackingGroupDefinition> groupById,
        out List<ModifierRecord> sortedModifiers)
    {
        sortedModifiers = new List<ModifierRecord>();
        if (snapshot.SourceVersion < 0)
        {
            return ValidationFailure(
                "Modifier snapshot source version must be non-negative.",
                $"AttributeId: '{key.Attribute.Value}'; SourceVersion: {snapshot.SourceVersion}.");
        }

        if (snapshot.Modifiers is null)
        {
            return ValidationFailure(
                "Modifier snapshot modifiers list is null.",
                $"AttributeId: '{key.Attribute.Value}'.");
        }

        HashSet<ModifierId> seenIds = new();
        foreach (ModifierRecord? modifier in snapshot.Modifiers)
        {
            Result<Unit> shapeResult = ModifierRules.ValidateShape(modifier);
            if (!shapeResult.IsSuccess)
            {
                return shapeResult;
            }

            ModifierRecord record = modifier!;
            if (record.Target != key)
            {
                return ValidationFailure(
                    "Modifier snapshot contains a modifier for a different attribute key.",
                    $"Expected AttributeId: '{key.Attribute.Value}'; ModifierId: '{ModifierRules.FormatId(record.Id)}'.");
            }

            if (!seenIds.Add(record.Id))
            {
                return ValidationFailure(
                    "Modifier snapshot contains duplicate modifier identifiers.",
                    $"ModifierId: '{ModifierRules.FormatId(record.Id)}'.");
            }

            if (!groupById.ContainsKey(record.StackingGroupId))
            {
                return ValidationFailure(
                    "Modifier references unknown stacking group.",
                    $"ModifierId: '{ModifierRules.FormatId(record.Id)}'; " +
                    $"StackingGroupId: '{record.StackingGroupId}'.");
            }

            sortedModifiers.Add(record);
        }

        sortedModifiers.Sort((left, right) => ModifierRules.CompareCanonical(
            left,
            groupById[left.StackingGroupId].GroupOrder,
            right,
            groupById[right.StackingGroupId].GroupOrder));
        return Result<Unit>.Success(Unit.Value);
    }

    private static CalculationCore Compute(
        AttributeDefinition definition,
        IReadOnlyList<StackingGroupDefinition> orderedGroups,
        IReadOnlyList<ModifierRecord> sortedModifiers)
    {
        AttributeValue baseValue = new(definition.DefaultBase.Value, definition.UnitId);
        List<ModifierContribution> contributions = new(sortedModifiers.Count);
        List<string> decisions = new();
        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage Base: value={baseValue.Value.Raw}; unit={definition.UnitId}."));
        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage PermanentAdd: value={baseValue.Value.Raw}; source=none."));

        Fixed64 flatResult = ProcessFlatAdd(
            orderedGroups,
            sortedModifiers,
            baseValue.Value,
            contributions,
            decisions);
        Fixed64 percentResult = ProcessAdditivePercent(
            orderedGroups,
            sortedModifiers,
            flatResult,
            contributions,
            decisions);
        Fixed64 multiplicativeResult = ProcessMultiplicative(
            orderedGroups,
            sortedModifiers,
            percentResult,
            contributions,
            decisions);
        Fixed64 overrideResult = ProcessOverride(
            sortedModifiers,
            multiplicativeResult,
            contributions,
            decisions);
        Fixed64 finalValue = ProcessClamp(
            definition,
            sortedModifiers,
            overrideResult,
            contributions,
            decisions);

        foreach (ModifierContribution contribution in contributions)
        {
            if (!contribution.WasApplied)
            {
                decisions.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"NotApplied modifier {ModifierRules.FormatId(contribution.Modifier)} " +
                    $"[{contribution.Stage}]: {contribution.Decision}"));
            }
        }

        return new CalculationCore(
            baseValue,
            new AttributeValue(finalValue, definition.UnitId),
            Array.AsReadOnly(contributions.ToArray()),
            Array.AsReadOnly(decisions.ToArray()));
    }

    private static Fixed64 ProcessFlatAdd(
        IReadOnlyList<StackingGroupDefinition> orderedGroups,
        IReadOnlyList<ModifierRecord> sortedModifiers,
        Fixed64 input,
        List<ModifierContribution> contributions,
        List<string> decisions)
    {
        IReadOnlyList<ModifierRecord> stageRecords = SelectStage(sortedModifiers, AttributeStage.FlatAdd);
        Fixed64 current = input;
        List<string> groupLines = new();

        foreach (StackingGroupDefinition group in orderedGroups)
        {
            List<ModifierRecord> records = SelectGroup(stageRecords, group.GroupId);
            if (records.Count == 0)
            {
                continue;
            }

            GroupDecision[] groupDecisions = ResolveGroupPolicy(records, group);
            Fixed64 groupAggregate = Fixed64.Zero;
            for (int index = 0; index < records.Count; index++)
            {
                ModifierRecord record = records[index];
                GroupDecision groupDecision = groupDecisions[index];
                if (!groupDecision.WasApplied)
                {
                    contributions.Add(CreateContribution(
                        record,
                        AttributeStage.FlatAdd,
                        current,
                        current,
                        false,
                        groupDecision.Decision));
                    continue;
                }

                Fixed64 effective = group.Policy == StackingPolicy.DiminishingReturns
                    ? DivideByRank(record.Amount, groupDecision.Rank)
                    : record.Amount;
                Fixed64 before = current;
                Fixed64 after = FixedMath.Add(current, effective);
                current = after;
                groupAggregate = FixedMath.Add(groupAggregate, effective);
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.FlatAdd,
                    before,
                    after,
                    true,
                    groupDecision.Decision));
            }

            groupLines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Group {group.GroupId}: stage=FlatAdd; policy={group.Policy}; " +
                $"order={group.GroupOrder}; aggregate={groupAggregate.Raw}."));
        }

        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage FlatAdd: {input.Raw} -> {current.Raw}."));
        decisions.AddRange(groupLines);
        return current;
    }

    private static Fixed64 ProcessAdditivePercent(
        IReadOnlyList<StackingGroupDefinition> orderedGroups,
        IReadOnlyList<ModifierRecord> sortedModifiers,
        Fixed64 input,
        List<ModifierContribution> contributions,
        List<string> decisions)
    {
        IReadOnlyList<ModifierRecord> stageRecords =
            SelectStage(sortedModifiers, AttributeStage.AdditivePercent);
        Fixed64 totalAggregate = Fixed64.Zero;
        List<string> groupLines = new();

        foreach (StackingGroupDefinition group in orderedGroups)
        {
            List<ModifierRecord> records = SelectGroup(stageRecords, group.GroupId);
            if (records.Count == 0)
            {
                continue;
            }

            GroupDecision[] groupDecisions = ResolveGroupPolicy(records, group);
            Fixed64 groupAggregate = Fixed64.Zero;
            for (int index = 0; index < records.Count; index++)
            {
                ModifierRecord record = records[index];
                GroupDecision groupDecision = groupDecisions[index];
                if (!groupDecision.WasApplied)
                {
                    contributions.Add(CreateContribution(
                        record,
                        AttributeStage.AdditivePercent,
                        totalAggregate,
                        totalAggregate,
                        false,
                        groupDecision.Decision));
                    continue;
                }

                Fixed64 effective = group.Policy == StackingPolicy.DiminishingReturns
                    ? DivideByRank(record.Amount, groupDecision.Rank)
                    : record.Amount;
                Fixed64 before = totalAggregate;
                totalAggregate = FixedMath.Add(totalAggregate, effective);
                groupAggregate = FixedMath.Add(groupAggregate, effective);
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.AdditivePercent,
                    before,
                    totalAggregate,
                    true,
                    groupDecision.Decision));
            }

            groupLines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Group {group.GroupId}: stage=AdditivePercent; policy={group.Policy}; " +
                $"order={group.GroupOrder}; aggregate={groupAggregate.Raw}."));
        }

        Fixed64 multiplier = FixedMath.Add(Fixed64.One, totalAggregate);
        Fixed64 output = FixedMath.Multiply(input, multiplier, RoundingMode);
        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage AdditivePercent: {input.Raw} -> {output.Raw}; aggregate={totalAggregate.Raw}."));
        decisions.AddRange(groupLines);
        return output;
    }

    private static Fixed64 ProcessMultiplicative(
        IReadOnlyList<StackingGroupDefinition> orderedGroups,
        IReadOnlyList<ModifierRecord> sortedModifiers,
        Fixed64 input,
        List<ModifierContribution> contributions,
        List<string> decisions)
    {
        IReadOnlyList<ModifierRecord> stageRecords =
            SelectStage(sortedModifiers, AttributeStage.Multiplicative);
        Fixed64 current = input;
        List<string> groupLines = new();

        foreach (StackingGroupDefinition group in orderedGroups)
        {
            List<ModifierRecord> records = SelectGroup(stageRecords, group.GroupId);
            if (records.Count == 0)
            {
                continue;
            }

            GroupDecision[] groupDecisions = ResolveGroupPolicy(records, group);
            for (int index = 0; index < records.Count; index++)
            {
                ModifierRecord record = records[index];
                GroupDecision groupDecision = groupDecisions[index];
                if (!groupDecision.WasApplied)
                {
                    contributions.Add(CreateContribution(
                        record,
                        AttributeStage.Multiplicative,
                        current,
                        current,
                        false,
                        groupDecision.Decision));
                    continue;
                }

                Fixed64 factor = group.Policy == StackingPolicy.DiminishingReturns
                    ? ComputeDiminishingFactor(record.Amount, groupDecision.Rank)
                    : record.Amount;
                Fixed64 before = current;
                current = FixedMath.Multiply(current, factor, RoundingMode);
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Multiplicative,
                    before,
                    current,
                    true,
                    groupDecision.Decision));
            }

            groupLines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Group {group.GroupId}: stage=Multiplicative; policy={group.Policy}; " +
                $"order={group.GroupOrder}; value={current.Raw}."));
        }

        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage Multiplicative: {input.Raw} -> {current.Raw}."));
        decisions.AddRange(groupLines);
        return current;
    }

    private static Fixed64 ProcessOverride(
        IReadOnlyList<ModifierRecord> sortedModifiers,
        Fixed64 input,
        List<ModifierContribution> contributions,
        List<string> decisions)
    {
        IReadOnlyList<ModifierRecord> stageRecords = SelectStage(sortedModifiers, AttributeStage.Override);
        ModifierRecord? winner = null;
        foreach (ModifierRecord record in stageRecords)
        {
            if (!record.IsActive)
            {
                continue;
            }

            if (winner is null || CompareOverride(record, winner) < 0)
            {
                winner = record;
            }
        }

        Fixed64 output = winner?.Amount ?? input;
        foreach (ModifierRecord record in stageRecords)
        {
            if (!record.IsActive)
            {
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Override,
                    input,
                    input,
                    false,
                    "Rejected: inactive."));
                continue;
            }

            bool isWinner = winner is not null && ModifierRules.CompareIds(record.Id, winner.Id) == 0;
            if (isWinner)
            {
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Override,
                    input,
                    output,
                    true,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Applied: Override winner; priority={record.Priority}.")));
            }
            else
            {
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Override,
                    input,
                    input,
                    false,
                    $"Rejected: Override loser; winner={ModifierRules.FormatId(winner!.Id)}."));
            }
        }

        string winnerText = winner is null ? "none" : ModifierRules.FormatId(winner.Id);
        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage Override: {input.Raw} -> {output.Raw}; winner={winnerText}."));
        return output;
    }

    private static Fixed64 ProcessClamp(
        AttributeDefinition definition,
        IReadOnlyList<ModifierRecord> sortedModifiers,
        Fixed64 input,
        List<ModifierContribution> contributions,
        List<string> decisions)
    {
        IReadOnlyList<ModifierRecord> stageRecords = SelectStage(sortedModifiers, AttributeStage.Clamp);
        long effectiveMin = definition.Minimum.Raw;
        long effectiveMax = definition.Maximum.Raw;
        Fixed64 current = ClampRaw(input, effectiveMin, effectiveMax);
        List<string> diagnostics = new();

        foreach (ModifierRecord record in stageRecords)
        {
            if (!record.IsActive)
            {
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Clamp,
                    current,
                    current,
                    false,
                    "Rejected: inactive."));
                continue;
            }

            long amountRaw = record.Amount.Raw;
            Fixed64 before = current;
            if (record.Operation == ModifierOperation.MinClamp)
            {
                if (amountRaw <= effectiveMin)
                {
                    contributions.Add(CreateContribution(
                        record,
                        AttributeStage.Clamp,
                        current,
                        current,
                        false,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Rejected: MinClamp dominated by effectiveMin={effectiveMin}.")));
                    continue;
                }

                if (amountRaw > effectiveMax)
                {
                    string decision = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Rejected: MinClamp conflict; proposed effectiveMin={amountRaw} " +
                        $"exceeds effectiveMax={effectiveMax}.");
                    contributions.Add(CreateContribution(
                        record,
                        AttributeStage.Clamp,
                        current,
                        current,
                        false,
                        decision));
                    diagnostics.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Clamp conflict rejected: modifier={ModifierRules.FormatId(record.Id)}; " +
                        $"proposedEffectiveMin={amountRaw}; effectiveMax={effectiveMax}."));
                    continue;
                }

                long previousMin = effectiveMin;
                effectiveMin = amountRaw;
                current = ClampRaw(input, effectiveMin, effectiveMax);
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Clamp,
                    before,
                    current,
                    true,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Applied: MinClamp effectiveMin {previousMin} -> {effectiveMin}.")));
                continue;
            }

            if (amountRaw >= effectiveMax)
            {
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Clamp,
                    current,
                    current,
                    false,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Rejected: MaxClamp dominated by effectiveMax={effectiveMax}.")));
                continue;
            }

            if (amountRaw < effectiveMin)
            {
                string decision = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rejected: MaxClamp conflict; proposed effectiveMax={amountRaw} " +
                    $"is below effectiveMin={effectiveMin}.");
                contributions.Add(CreateContribution(
                    record,
                    AttributeStage.Clamp,
                    current,
                    current,
                    false,
                    decision));
                diagnostics.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Clamp conflict rejected: modifier={ModifierRules.FormatId(record.Id)}; " +
                    $"proposedEffectiveMax={amountRaw}; effectiveMin={effectiveMin}."));
                continue;
            }

            long previousMax = effectiveMax;
            effectiveMax = amountRaw;
            current = ClampRaw(input, effectiveMin, effectiveMax);
            contributions.Add(CreateContribution(
                record,
                AttributeStage.Clamp,
                before,
                current,
                true,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Applied: MaxClamp effectiveMax {previousMax} -> {effectiveMax}.")));
        }

        decisions.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"Stage Clamp: {input.Raw} -> {current.Raw}; effectiveMin={effectiveMin}; " +
            $"effectiveMax={effectiveMax}."));
        decisions.AddRange(diagnostics);
        return current;
    }

    private static GroupDecision[] ResolveGroupPolicy(
        IReadOnlyList<ModifierRecord> records,
        StackingGroupDefinition group)
    {
        GroupDecision[] result = new GroupDecision[records.Count];
        switch (group.Policy)
        {
            case StackingPolicy.Sum:
                for (int index = 0; index < records.Count; index++)
                {
                    result[index] = records[index].IsActive
                        ? new GroupDecision(true, "Applied: Sum.", -1)
                        : InactiveGroupDecision;
                }

                return result;

            case StackingPolicy.DiminishingReturns:
                int rank = 0;
                for (int index = 0; index < records.Count; index++)
                {
                    if (!records[index].IsActive)
                    {
                        result[index] = InactiveGroupDecision;
                        continue;
                    }

                    int currentRank = rank;
                    rank++;
                    result[index] = new GroupDecision(
                        true,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Applied: DiminishingReturns; rank={currentRank}; weight=1/{currentRank + 1}."),
                        currentRank);
                }

                return result;

            case StackingPolicy.HighestMagnitude:
                {
                    int winnerIndex = FindHighestMagnitudeWinner(records);
                    for (int index = 0; index < records.Count; index++)
                    {
                        if (!records[index].IsActive)
                        {
                            result[index] = InactiveGroupDecision;
                        }
                        else if (index == winnerIndex)
                        {
                            result[index] = new GroupDecision(true, "Applied: HighestMagnitude winner.", -1);
                        }
                        else
                        {
                            result[index] = new GroupDecision(
                                false,
                                $"Rejected: HighestMagnitude loser; winner=" +
                                $"{ModifierRules.FormatId(records[winnerIndex].Id)}.",
                                -1);
                        }
                    }

                    return result;
                }

            case StackingPolicy.HighestValue:
                {
                    int winnerIndex = FindHighestValueWinner(records);
                    for (int index = 0; index < records.Count; index++)
                    {
                        if (!records[index].IsActive)
                        {
                            result[index] = InactiveGroupDecision;
                        }
                        else if (index == winnerIndex)
                        {
                            result[index] = new GroupDecision(true, "Applied: HighestValue winner.", -1);
                        }
                        else
                        {
                            result[index] = new GroupDecision(
                                false,
                                $"Rejected: HighestValue loser; winner=" +
                                $"{ModifierRules.FormatId(records[winnerIndex].Id)}.",
                                -1);
                        }
                    }

                    return result;
                }

            case StackingPolicy.ReplaceByPriority:
                {
                    int winnerIndex = FindFirstActive(records);
                    for (int index = 0; index < records.Count; index++)
                    {
                        if (!records[index].IsActive)
                        {
                            result[index] = InactiveGroupDecision;
                        }
                        else if (index == winnerIndex)
                        {
                            result[index] = new GroupDecision(true, "Applied: ReplaceByPriority winner.", -1);
                        }
                        else
                        {
                            result[index] = new GroupDecision(
                                false,
                                $"Rejected: ReplaceByPriority loser; winner=" +
                                $"{ModifierRules.FormatId(records[winnerIndex].Id)}.",
                                -1);
                        }
                    }

                    return result;
                }

            case StackingPolicy.StackCapped:
                int activeOrdinal = 0;
                for (int index = 0; index < records.Count; index++)
                {
                    if (!records[index].IsActive)
                    {
                        result[index] = InactiveGroupDecision;
                        continue;
                    }

                    if (activeOrdinal < group.MaximumStacks)
                    {
                        activeOrdinal++;
                        result[index] = new GroupDecision(
                            true,
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"Applied: StackCapped; stack={activeOrdinal}/{group.MaximumStacks}."),
                            -1);
                    }
                    else
                    {
                        result[index] = new GroupDecision(
                            false,
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"Rejected: StackCapped limit exceeded; maximumStacks={group.MaximumStacks}."),
                            -1);
                    }
                }

                return result;

            case StackingPolicy.Exclusive:
                {
                    int winnerIndex = FindFirstActive(records);
                    for (int index = 0; index < records.Count; index++)
                    {
                        if (!records[index].IsActive)
                        {
                            result[index] = InactiveGroupDecision;
                        }
                        else if (index == winnerIndex)
                        {
                            result[index] = new GroupDecision(true, "Applied: Exclusive winner.", -1);
                        }
                        else
                        {
                            result[index] = new GroupDecision(
                                false,
                                $"Rejected: Exclusive conflict; winner=" +
                                $"{ModifierRules.FormatId(records[winnerIndex].Id)}.",
                                -1);
                        }
                    }

                    return result;
                }

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(group),
                    group.Policy,
                    "Undefined stacking policy.");
        }
    }

    private static int FindHighestMagnitudeWinner(IReadOnlyList<ModifierRecord> records)
    {
        int winnerIndex = -1;
        Int128 bestMagnitude = 0;
        for (int index = 0; index < records.Count; index++)
        {
            ModifierRecord record = records[index];
            if (!record.IsActive)
            {
                continue;
            }

            Int128 magnitude = AbsoluteRaw(record.Amount.Raw);
            if (winnerIndex < 0 || magnitude > bestMagnitude)
            {
                winnerIndex = index;
                bestMagnitude = magnitude;
            }
        }

        return winnerIndex;
    }

    private static int FindHighestValueWinner(IReadOnlyList<ModifierRecord> records)
    {
        int winnerIndex = -1;
        long bestValue = 0;
        for (int index = 0; index < records.Count; index++)
        {
            ModifierRecord record = records[index];
            if (!record.IsActive)
            {
                continue;
            }

            if (winnerIndex < 0 || record.Amount.Raw > bestValue)
            {
                winnerIndex = index;
                bestValue = record.Amount.Raw;
            }
        }

        return winnerIndex;
    }

    private static int FindFirstActive(IReadOnlyList<ModifierRecord> records)
    {
        for (int index = 0; index < records.Count; index++)
        {
            if (records[index].IsActive)
            {
                return index;
            }
        }

        return -1;
    }

    private static int CompareOverride(ModifierRecord left, ModifierRecord right)
    {
        int comparison = right.Priority.CompareTo(left.Priority);
        if (comparison != 0)
        {
            return comparison;
        }

        if (left.Source is { } leftSource && right.Source is { } rightSource)
        {
            comparison = leftSource.Id.CompareTo(rightSource.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            return ModifierRules.CompareIds(left.Id, right.Id);
        }

        if (left.Source is null && right.Source is null)
        {
            return ModifierRules.CompareIds(left.Id, right.Id);
        }

        return left.Source is null ? 1 : -1;
    }

    private static Fixed64 ComputeDiminishingFactor(Fixed64 amount, int rank)
    {
        Fixed64 delta = FixedMath.Subtract(amount, Fixed64.One);
        Fixed64 weighted = DivideByRank(delta, rank);
        return FixedMath.Add(Fixed64.One, weighted);
    }

    private static Fixed64 DivideByRank(Fixed64 amount, int rank)
    {
        long divisor = (long)rank + 1;
        return FixedMath.Divide(amount, Fixed64.FromInt64(divisor), RoundingMode);
    }

    private static Int128 AbsoluteRaw(long raw) => raw >= 0 ? raw : -(Int128)raw;

    private static Fixed64 ClampRaw(Fixed64 value, long minRaw, long maxRaw)
        => new(Math.Clamp(value.Raw, minRaw, maxRaw));

    private static IReadOnlyList<ModifierRecord> SelectStage(
        IReadOnlyList<ModifierRecord> sortedModifiers,
        AttributeStage stage)
    {
        List<ModifierRecord> records = new();
        foreach (ModifierRecord record in sortedModifiers)
        {
            if (ModifierRules.StageOf(record.Operation) == stage)
            {
                records.Add(record);
            }
        }

        return records;
    }

    private static List<ModifierRecord> SelectGroup(
        IReadOnlyList<ModifierRecord> stageRecords,
        string groupId)
    {
        List<ModifierRecord> records = new();
        foreach (ModifierRecord record in stageRecords)
        {
            if (string.Equals(record.StackingGroupId, groupId, StringComparison.Ordinal))
            {
                records.Add(record);
            }
        }

        return records;
    }

    private static ModifierContribution CreateContribution(
        ModifierRecord record,
        AttributeStage stage,
        Fixed64 beforeValue,
        Fixed64 afterValue,
        bool wasApplied,
        string decision)
        => new(
            record.Id,
            record.Source,
            record.SourceDefinition,
            stage,
            record.StackingGroupId,
            record.Amount,
            beforeValue,
            afterValue,
            wasApplied,
            decision);

    private static int CompareStackingGroups(StackingGroupDefinition left, StackingGroupDefinition right)
    {
        int comparison = left.GroupOrder.CompareTo(right.GroupOrder);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.GroupId, right.GroupId);
    }

    private static bool IsDefinedPolicy(StackingPolicy policy)
        => policy is StackingPolicy.Sum
            or StackingPolicy.HighestMagnitude
            or StackingPolicy.HighestValue
            or StackingPolicy.ReplaceByPriority
            or StackingPolicy.StackCapped
            or StackingPolicy.DiminishingReturns
            or StackingPolicy.Exclusive;

    private static Result<Unit> ValidationFailure(string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));

    private static Result<T> Failure<T>(GsrError error)
        => Result<T>.Failure(error);

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
        => Result<T>.Failure(new GsrError(code, message, detail));

    private static readonly GroupDecision InactiveGroupDecision =
        new(false, "Rejected: inactive.", -1);

    private readonly record struct GroupDecision(bool WasApplied, string Decision, int Rank);

    private sealed record CachedCalculation(
        long SourceVersion,
        AttributeValue Value,
        AttributeExplanation Explanation);

    private sealed record CalculationCore(
        AttributeValue BaseValue,
        AttributeValue FinalValue,
        IReadOnlyList<ModifierContribution> Contributions,
        IReadOnlyList<string> Decisions);
}
