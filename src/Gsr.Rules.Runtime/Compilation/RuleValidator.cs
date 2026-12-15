using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Compilation;

internal static class RuleCompilerLimits
{
    public const int MaxConditionDepth = 64;
    public const int MaxConditionNodeCount = 512;
    public const ushort MaxCausalDepth = 8;
}

internal sealed class RuleValidationOutcome
{
    public RuleValidationOutcome(
        IReadOnlyList<RuleDiagnostic> diagnostics,
        int estimatedCost,
        IReadOnlyList<RuleDependencyKey> sortedDependencies,
        IReadOnlyList<TriggerPayloadSchemaDefinition?> triggerPayloadSchemas,
        IReadOnlyList<ActionParameterSchemaDefinition?> actionParameterSchemas)
    {
        Diagnostics = diagnostics;
        EstimatedCost = estimatedCost;
        SortedDependencies = sortedDependencies;
        Dependencies = new SortedRuleDependencySet(sortedDependencies);
        TriggerPayloadSchemas = triggerPayloadSchemas;
        ActionParameterSchemas = actionParameterSchemas;
    }

    public IReadOnlyList<RuleDiagnostic> Diagnostics { get; }

    public int EstimatedCost { get; }

    public IReadOnlyList<RuleDependencyKey> SortedDependencies { get; }

    public IReadOnlySet<RuleDependencyKey> Dependencies { get; }

    public IReadOnlyList<TriggerPayloadSchemaDefinition?> TriggerPayloadSchemas { get; }

    public IReadOnlyList<ActionParameterSchemaDefinition?> ActionParameterSchemas { get; }
}

internal sealed class SortedRuleDependencySet : IReadOnlySet<RuleDependencyKey>
{
    private readonly RuleDependencyKey[] _items;
    private readonly HashSet<RuleDependencyKey> _lookup;

    public SortedRuleDependencySet(IReadOnlyList<RuleDependencyKey> sortedDependencies)
    {
        _items = new RuleDependencyKey[sortedDependencies.Count];
        for (int index = 0; index < sortedDependencies.Count; index++)
        {
            _items[index] = sortedDependencies[index];
        }

        _lookup = new HashSet<RuleDependencyKey>(_items);
    }

    public int Count => _items.Length;

    public bool Contains(RuleDependencyKey item) => _lookup.Contains(item);

    public bool IsProperSubsetOf(IEnumerable<RuleDependencyKey> other) => _lookup.IsProperSubsetOf(other);

    public bool IsProperSupersetOf(IEnumerable<RuleDependencyKey> other) => _lookup.IsProperSupersetOf(other);

    public bool IsSubsetOf(IEnumerable<RuleDependencyKey> other) => _lookup.IsSubsetOf(other);

    public bool IsSupersetOf(IEnumerable<RuleDependencyKey> other) => _lookup.IsSupersetOf(other);

    public bool Overlaps(IEnumerable<RuleDependencyKey> other) => _lookup.Overlaps(other);

    public bool SetEquals(IEnumerable<RuleDependencyKey> other) => _lookup.SetEquals(other);

    public IEnumerator<RuleDependencyKey> GetEnumerator()
        => ((IEnumerable<RuleDependencyKey>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class RuleDependencyCollector
{
    private readonly SortedSet<RuleDependencyKey> _dependencies =
        new(DependencyKeyComparer.Instance);

    public void Add(RuleDependencyKind kind, string namespacedKey)
    {
        if (string.IsNullOrWhiteSpace(namespacedKey))
        {
            return;
        }

        _dependencies.Add(new RuleDependencyKey(kind, namespacedKey));
    }

    public void AddTrigger(string schema, int schemaVersion)
    {
        Add(
            RuleDependencyKind.Event,
            schema + "@" + schemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    public void AddTriggerField(string schema, int schemaVersion, string namespacedFieldId)
    {
        Add(
            RuleDependencyKind.Event,
            schema + "@" + schemaVersion.ToString(CultureInfo.InvariantCulture) + "/" + namespacedFieldId);
    }

    public void AddTarget(TargetQueryPlan target)
    {
        Add(
            RuleDependencyKind.Spatial,
            target.Resolver.Value + "/" + target.Schema.Value + "@" +
                target.SchemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    public IReadOnlyList<RuleDependencyKey> ToSortedArray() => _dependencies.ToArray();

    private sealed class DependencyKeyComparer : IComparer<RuleDependencyKey>
    {
        public static DependencyKeyComparer Instance { get; } = new();

        public int Compare(RuleDependencyKey left, RuleDependencyKey right)
            => RuleDependencyOrder.Compare(left, right);
    }
}

internal static class RuleCostEstimator
{
    public const long TriggerCost = 1;
    public const long ActionBaseCost = 1;

    public static long GetNodeCost(ConditionNode node)
    {
        return node switch
        {
            AttributeReadNode or TagCheckNode or TriggerPayloadFieldNode => 2,
            FieldReadNode or RelationCountNode => 3,
            _ => 1,
        };
    }

    public static long GetActionCost(int inputCount) => ActionBaseCost + inputCount;

    public static bool TryAdd(ref long total, long delta)
    {
        if (delta < 0)
        {
            return false;
        }

        if (total > long.MaxValue - delta)
        {
            return false;
        }

        total += delta;
        return true;
    }
}

/// <summary>
/// Stateless compiler validation pipeline: validates definition identity, providers, schema bindings, closed AST
/// types, dependencies, budgets, and cost, and returns structured diagnostics in deterministic traversal order.
/// </summary>
internal static class RuleValidator
{
    internal const string CodeDefinitionNull = "RULE_DEFINITION_NULL";
    internal const string CodeContextNull = "RULE_CONTEXT_NULL";
    internal const string CodeDefinitionIdInvalid = "RULE_DEFINITION_ID_INVALID";
    internal const string CodeDefinitionVersionInvalid = "RULE_DEFINITION_VERSION_INVALID";
    internal const string CodeDefinitionContentHashInvalid = "RULE_DEFINITION_CONTENT_HASH_INVALID";
    internal const string CodeDefinitionContractInvalid = "RULE_DEFINITION_CONTRACT_INVALID";

    public static RuleValidationOutcome Validate(
        RuleDefinition? definition,
        RuleCompileContext? context)
    {
        if (definition is null || context is null)
        {
            List<RuleDiagnostic> errors = new();
            if (definition is null)
            {
                errors.Add(Error(CodeDefinitionNull, "/", "Rule definition is null."));
            }

            if (context is null)
            {
                errors.Add(Error(CodeContextNull, "/context", "Rule compile context is null."));
            }

            return new RuleValidationOutcome(
                errors,
                0,
                Array.Empty<RuleDependencyKey>(),
                Array.Empty<TriggerPayloadSchemaDefinition?>(),
                Array.Empty<ActionParameterSchemaDefinition?>());
        }

        ValidationState state = new(definition, context);
        ValidateDefinitionReference(state);
        ValidateContext(state);
        ValidateDefinitionMetadata(state);
        ValidateBudget(state);
        ValidateTriggers(state);
        ValidateTarget(state);
        ValidateActions(state);
        ValidateCondition(state);
        ValidateEstimatedCost(state);

        if (state.Diagnostics.Count == 0)
        {
            ValidateContractFallback(state);
        }

        int estimatedCost = state.EstimatedCost > int.MaxValue
            ? int.MaxValue
            : (int)state.EstimatedCost;
        return new RuleValidationOutcome(
            state.Diagnostics.ToArray(),
            estimatedCost,
            state.Dependencies.ToSortedArray(),
            state.TriggerSchemas,
            state.ActionSchemas);
    }

    private static void ValidateDefinitionReference(ValidationState state)
    {
        DefinitionRef reference = state.Definition.Definition;
        if (string.IsNullOrWhiteSpace(reference.Id.Namespace) || string.IsNullOrWhiteSpace(reference.Id.Name))
        {
            AddDiagnostic(
                state,
                CodeDefinitionIdInvalid,
                "/definition/id",
                "Rule definition identifier must have a non-empty namespace and name.");
        }

        if (!reference.Version.IsValid)
        {
            AddDiagnostic(
                state,
                CodeDefinitionVersionInvalid,
                "/definition/version",
                Format(
                    $"Rule definition version is invalid: {reference.Version.Major}.{reference.Version.Minor}.{reference.Version.Patch}."));
        }

        if (string.IsNullOrWhiteSpace(reference.ContentHash))
        {
            AddDiagnostic(
                state,
                CodeDefinitionContentHashInvalid,
                "/definition/contentHash",
                "Rule definition content hash must be non-empty.");
        }
    }

    private static void ValidateContext(ValidationState state)
    {
        RuleCompileContext context = state.Context;
        if (context.RegisteredTriggers is null)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_REGISTERED_TRIGGERS_NULL",
                "/context/registeredTriggers",
                "Rule compile context registered trigger set is null.");
        }

        if (context.RegisteredActions is null)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_REGISTERED_ACTIONS_NULL",
                "/context/registeredActions",
                "Rule compile context registered action set is null.");
        }

        if (context.RegisteredResolvers is null)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_REGISTERED_RESOLVERS_NULL",
                "/context/registeredResolvers",
                "Rule compile context registered resolver set is null.");
        }

        if (context.TriggerPayloadSchemas is null)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_TRIGGER_PAYLOAD_SCHEMAS_NULL",
                "/context/triggerPayloadSchemas",
                "Rule compile context trigger payload schema registry is null.");
        }

        if (context.ActionParameterSchemas is null)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_ACTION_PARAMETER_SCHEMAS_NULL",
                "/context/actionParameterSchemas",
                "Rule compile context action parameter schema registry is null.");
        }

        if (context.MaximumInstructionBudget < 0)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_MAX_INSTRUCTION_BUDGET_INVALID",
                "/context/maximumInstructionBudget",
                Format(
                    $"Rule compile context maximum instruction budget must be non-negative: {context.MaximumInstructionBudget}."));
        }

        if (context.MaximumTargetBudget < 0)
        {
            AddDiagnostic(
                state,
                "RULE_CONTEXT_MAX_TARGET_BUDGET_INVALID",
                "/context/maximumTargetBudget",
                Format(
                    $"Rule compile context maximum target budget must be non-negative: {context.MaximumTargetBudget}."));
        }
    }

    private static void ValidateDefinitionMetadata(ValidationState state)
    {
        RuleDefinition definition = state.Definition;
        if (!IsDefinedScopePolicy(definition.ScopePolicy))
        {
            AddDiagnostic(
                state,
                "RULE_SCOPE_POLICY_INVALID",
                "/scopePolicy",
                Format($"Rule scope policy is not defined: {(byte)definition.ScopePolicy}."));
        }

        if (!IsDefinedTargetBinding(definition.TargetBinding))
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_BINDING_INVALID",
                "/targetBinding",
                Format($"Rule target binding mode is not defined: {(byte)definition.TargetBinding}."));
        }

        if (!IsDefinedRemovalPolicy(definition.RemovalPolicy))
        {
            AddDiagnostic(
                state,
                "RULE_REMOVAL_POLICY_INVALID",
                "/removalPolicy",
                Format($"Rule owned-state removal policy is not defined: {(byte)definition.RemovalPolicy}."));
        }

        ValidateLifecycle(state, definition.Lifecycle);

        if (!IsDefinedConflictPolicy(definition.ConflictPolicy))
        {
            AddDiagnostic(
                state,
                "RULE_CONFLICT_POLICY_INVALID",
                "/conflictPolicy",
                Format($"Rule conflict policy is not defined: {(byte)definition.ConflictPolicy}."));
        }

        if (definition.ConflictGroup is not null && string.IsNullOrWhiteSpace(definition.ConflictGroup))
        {
            AddDiagnostic(
                state,
                "RULE_CONFLICT_GROUP_INVALID",
                "/conflictGroup",
                "Rule conflict group must not be blank when present.");
        }
    }

    private static void ValidateLifecycle(ValidationState state, RuleLifecyclePolicy? lifecycle)
    {
        if (lifecycle is null)
        {
            AddDiagnostic(state, "RULE_LIFECYCLE_NULL", "/lifecycle", "Rule lifecycle policy is null.");
            return;
        }

        if (!IsDefinedLifecycleMode(lifecycle.Mode))
        {
            AddDiagnostic(
                state,
                "RULE_LIFECYCLE_MODE_INVALID",
                "/lifecycle/mode",
                Format($"Rule lifecycle mode is not defined: {(byte)lifecycle.Mode}."));
        }

        if (!IsDefinedRefreshPolicy(lifecycle.RefreshPolicy))
        {
            AddDiagnostic(
                state,
                "RULE_LIFECYCLE_REFRESH_POLICY_INVALID",
                "/lifecycle/refreshPolicy",
                Format($"Rule refresh policy is not defined: {(byte)lifecycle.RefreshPolicy}."));
        }

        if (lifecycle.MaximumActivations < 0)
        {
            AddDiagnostic(
                state,
                "RULE_LIFECYCLE_MAX_ACTIVATIONS_NEGATIVE",
                "/lifecycle/maximumActivations",
                Format(
                    $"Rule maximum activations must be non-negative: {lifecycle.MaximumActivations}."));
        }

        if (lifecycle.Duration is { } duration &&
            (string.IsNullOrWhiteSpace(duration.Domain.Value) || duration.Units < 0))
        {
            AddDiagnostic(
                state,
                "RULE_LIFECYCLE_DURATION_INVALID",
                "/lifecycle/duration",
                "Rule lifecycle duration must carry a non-empty time domain and non-negative units.");
        }
    }

    private static void ValidateBudget(ValidationState state)
    {
        RuleExecutionBudget? budget = state.Definition.Budget;
        if (budget is null)
        {
            AddDiagnostic(state, "RULE_BUDGET_NULL", "/budget", "Rule execution budget is null.");
            return;
        }

        if (budget.MaxInstructions < 0)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_MAX_INSTRUCTIONS_NEGATIVE",
                "/budget/maxInstructions",
                Format($"Rule max instructions must be non-negative: {budget.MaxInstructions}."));
        }

        if (budget.MaxTargets < 0)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_MAX_TARGETS_NEGATIVE",
                "/budget/maxTargets",
                Format($"Rule max targets must be non-negative: {budget.MaxTargets}."));
        }

        if (budget.MaxCommands < 0)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_MAX_COMMANDS_NEGATIVE",
                "/budget/maxCommands",
                Format($"Rule max commands must be non-negative: {budget.MaxCommands}."));
        }

        if (budget.MaxEvents < 0)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_MAX_EVENTS_NEGATIVE",
                "/budget/maxEvents",
                Format($"Rule max events must be non-negative: {budget.MaxEvents}."));
        }

        if (budget.MaxCausalDepth > RuleCompilerLimits.MaxCausalDepth)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_MAX_CAUSAL_DEPTH_EXCEEDED",
                "/budget/maxCausalDepth",
                Format(
                    $"Rule max causal depth must not exceed {RuleCompilerLimits.MaxCausalDepth}: {budget.MaxCausalDepth}."));
        }

        if (budget.MaxActivationsPerWindow < 0)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_MAX_ACTIVATIONS_PER_WINDOW_NEGATIVE",
                "/budget/maxActivationsPerWindow",
                Format(
                    $"Rule max activations per window must be non-negative: {budget.MaxActivationsPerWindow}."));
        }

        if (budget.MaxInstructions >= 0 &&
            state.Context.MaximumInstructionBudget >= 0 &&
            budget.MaxInstructions > state.Context.MaximumInstructionBudget)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_EXCEEDS_CONTEXT_INSTRUCTION_LIMIT",
                "/budget/maxInstructions",
                Format(
                    $"Rule max instructions {budget.MaxInstructions} exceeds context maximum {state.Context.MaximumInstructionBudget}."));
        }

        if (budget.MaxTargets >= 0 &&
            state.Context.MaximumTargetBudget >= 0 &&
            budget.MaxTargets > state.Context.MaximumTargetBudget)
        {
            AddDiagnostic(
                state,
                "RULE_BUDGET_EXCEEDS_CONTEXT_TARGET_LIMIT",
                "/budget/maxTargets",
                Format(
                    $"Rule max targets {budget.MaxTargets} exceeds context maximum {state.Context.MaximumTargetBudget}."));
        }
    }

    private static void ValidateTriggers(ValidationState state)
    {
        IReadOnlyList<TriggerPlan>? triggers = state.Definition.Triggers;
        if (triggers is null)
        {
            AddDiagnostic(state, "RULE_TRIGGERS_NULL", "/triggers", "Rule trigger list is null.");
            return;
        }

        if (triggers.Count == 0)
        {
            AddDiagnostic(state, "RULE_TRIGGERS_EMPTY", "/triggers", "Rule must define at least one trigger.");
            return;
        }

        for (int index = 0; index < triggers.Count; index++)
        {
            string pointer = "/triggers/" + index.ToString(CultureInfo.InvariantCulture);
            TriggerPlan? trigger = triggers[index];
            if (trigger is null)
            {
                AddDiagnostic(state, "RULE_TRIGGER_NULL", pointer, "Rule trigger plan is null.");
                continue;
            }

            AddCost(state, RuleCostEstimator.TriggerCost);

            bool kindValid = !string.IsNullOrWhiteSpace(trigger.Kind.Value);
            if (!kindValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_TRIGGER_KIND_INVALID",
                    pointer + "/kind",
                    "Rule trigger kind is empty.");
            }
            else if (state.Context.RegisteredTriggers is not null &&
                !state.Context.RegisteredTriggers.Contains(trigger.Kind))
            {
                AddDiagnostic(
                    state,
                    "RULE_TRIGGER_KIND_NOT_REGISTERED",
                    pointer + "/kind",
                    Format($"Rule trigger kind is not registered: '{trigger.Kind.Value}'."));
            }

            bool schemaValid = !string.IsNullOrWhiteSpace(trigger.Schema.Value);
            if (!schemaValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_TRIGGER_SCHEMA_INVALID",
                    pointer + "/schema",
                    "Rule trigger schema identifier is empty.");
            }

            bool versionValid = trigger.SchemaVersion > 0;
            if (!versionValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_TRIGGER_SCHEMA_VERSION_INVALID",
                    pointer + "/schemaVersion",
                    Format($"Rule trigger schema version must be positive: {trigger.SchemaVersion}."));
            }

            if (!schemaValid || !versionValid)
            {
                continue;
            }

            TriggerSchemaKey key = new(trigger.Schema.Value, trigger.SchemaVersion);
            state.SubscribedSchemas.Add(key);
            if (state.Context.TriggerPayloadSchemas is null)
            {
                continue;
            }

            TriggerSchemaLookup lookup = GetTriggerSchemaLookup(state, key);
            if (lookup.Schema is not null)
            {
                state.TriggerSchemas[index] = lookup.Schema;
                state.Dependencies.AddTrigger(trigger.Schema.Value, trigger.SchemaVersion);
                continue;
            }

            if (lookup.FailureCode is not null)
            {
                string failurePointer = lookup.FailureCode == "RULE_TRIGGER_PAYLOAD_SCHEMA_VERSION_NOT_FOUND"
                    ? pointer + "/schemaVersion"
                    : pointer + "/schema";
                AddDiagnostic(
                    state,
                    lookup.FailureCode,
                    failurePointer,
                    lookup.FailureMessage ?? "Trigger payload schema lookup failed.");
            }
        }
    }

    private static void ValidateTarget(ValidationState state)
    {
        TargetQueryPlan? target = state.Definition.Targets;
        if (target is null)
        {
            AddDiagnostic(state, "RULE_TARGET_PLAN_NULL", "/targets", "Rule target query plan is null.");
            return;
        }

        bool resolverValid = !string.IsNullOrWhiteSpace(target.Resolver.Value);
        if (!resolverValid)
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_RESOLVER_INVALID",
                "/targets/resolver",
                "Rule target resolver identifier is empty.");
        }
        else if (state.Context.RegisteredResolvers is not null &&
            !state.Context.RegisteredResolvers.Contains(target.Resolver))
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_RESOLVER_NOT_REGISTERED",
                "/targets/resolver",
                Format($"Rule target resolver is not registered: '{target.Resolver.Value}'."));
        }

        bool schemaValid = !string.IsNullOrWhiteSpace(target.Schema.Value);
        if (!schemaValid)
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_SCHEMA_INVALID",
                "/targets/schema",
                "Rule target schema identifier is empty.");
        }

        bool versionValid = target.SchemaVersion > 0;
        if (!versionValid)
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_SCHEMA_VERSION_INVALID",
                "/targets/schemaVersion",
                Format($"Rule target schema version must be positive: {target.SchemaVersion}."));
        }

        if (target.MaxTargets <= 0)
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_MAX_TARGETS_NOT_POSITIVE",
                "/targets/maxTargets",
                Format($"Rule target max targets must be positive: {target.MaxTargets}."));
        }
        else
        {
            if (state.Context.MaximumTargetBudget >= 0 &&
                target.MaxTargets > state.Context.MaximumTargetBudget)
            {
                AddDiagnostic(
                    state,
                    "RULE_TARGET_MAX_EXCEEDS_CONTEXT_LIMIT",
                    "/targets/maxTargets",
                    Format(
                        $"Rule target max targets {target.MaxTargets} exceeds context maximum {state.Context.MaximumTargetBudget}."));
            }

            if (state.Budget is { MaxTargets: >= 0 } budget &&
                target.MaxTargets > budget.MaxTargets)
            {
                AddDiagnostic(
                    state,
                    "RULE_TARGET_MAX_EXCEEDS_BUDGET",
                    "/targets/maxTargets",
                    Format(
                        $"Rule target max targets {target.MaxTargets} exceeds execution budget {budget.MaxTargets}."));
            }

            AddCost(state, target.MaxTargets);
        }

        if (!IsDefinedTargetBinding(target.BindingMode))
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_BINDING_MODE_INVALID",
                "/targets/bindingMode",
                Format($"Rule target binding mode is not defined: {(byte)target.BindingMode}."));
        }
        else if (IsDefinedTargetBinding(state.Definition.TargetBinding) &&
            target.BindingMode != state.Definition.TargetBinding)
        {
            AddDiagnostic(
                state,
                "RULE_TARGET_BINDING_MODE_MISMATCH",
                "/targets/bindingMode",
                Format(
                    $"Target plan binding mode {target.BindingMode} does not match definition target binding {state.Definition.TargetBinding}."));
        }

        if (resolverValid && schemaValid && versionValid)
        {
            state.Dependencies.AddTarget(target);
        }
    }

    private static void ValidateActions(ValidationState state)
    {
        IReadOnlyList<ActionNode>? actions = state.Definition.Actions;
        if (actions is null)
        {
            AddDiagnostic(state, "RULE_ACTIONS_NULL", "/actions", "Rule action list is null.");
            return;
        }

        if (actions.Count == 0)
        {
            AddDiagnostic(state, "RULE_ACTIONS_EMPTY", "/actions", "Rule must define at least one action.");
            return;
        }

        if (state.Budget is { } budget)
        {
            if (budget.MaxCommands >= 0 && actions.Count > budget.MaxCommands)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_COUNT_EXCEEDS_MAX_COMMANDS",
                    "/actions",
                    Format(
                        $"Rule action count {actions.Count} exceeds execution budget MaxCommands {budget.MaxCommands}."));
            }

            if (budget.MaxEvents >= 0 && actions.Count > budget.MaxEvents)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_COUNT_EXCEEDS_MAX_EVENTS",
                    "/actions",
                    Format(
                        $"Rule action count {actions.Count} exceeds execution budget MaxEvents {budget.MaxEvents}."));
            }
        }

        for (int index = 0; index < actions.Count; index++)
        {
            string pointer = "/actions/" + index.ToString(CultureInfo.InvariantCulture);
            ActionNode? action = actions[index];
            if (action is null)
            {
                AddDiagnostic(state, "RULE_ACTION_NULL", pointer, "Rule action node is null.");
                continue;
            }

            int inputCount = action.Inputs?.Count ?? 0;
            AddCost(state, RuleCostEstimator.GetActionCost(inputCount));

            bool kindValid = !string.IsNullOrWhiteSpace(action.Kind.Value);
            bool kindRegistered = false;
            if (!kindValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_KIND_INVALID",
                    pointer + "/kind",
                    "Rule action kind is empty.");
            }
            else if (state.Context.RegisteredActions is not null)
            {
                kindRegistered = state.Context.RegisteredActions.Contains(action.Kind);
                if (!kindRegistered)
                {
                    AddDiagnostic(
                        state,
                        "RULE_ACTION_KIND_NOT_REGISTERED",
                        pointer + "/kind",
                        Format($"Rule action kind is not registered: '{action.Kind.Value}'."));
                }
            }

            bool schemaValid = !string.IsNullOrWhiteSpace(action.Schema.Value);
            if (!schemaValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_SCHEMA_INVALID",
                    pointer + "/schema",
                    "Rule action schema identifier is empty.");
            }

            bool versionValid = action.SchemaVersion > 0;
            if (!versionValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_SCHEMA_VERSION_INVALID",
                    pointer + "/schemaVersion",
                    Format($"Rule action schema version must be positive: {action.SchemaVersion}."));
            }

            ActionParameterSchemaDefinition? schema = null;
            if (kindRegistered && schemaValid && versionValid &&
                state.Context.ActionParameterSchemas is not null)
            {
                ActionSchemaKey key = new(action.Kind.Value, action.Schema.Value, action.SchemaVersion);
                ActionSchemaLookup lookup = GetActionSchemaLookup(state, key);
                if (lookup.Schema is not null)
                {
                    schema = lookup.Schema;
                    state.ActionSchemas[index] = lookup.Schema;
                }
                else if (lookup.FailureCode is not null)
                {
                    string failurePointer = lookup.FailureCode switch
                    {
                        "RULE_ACTION_PARAMETER_SCHEMA_VERSION_NOT_FOUND" => pointer + "/schemaVersion",
                        "RULE_ACTION_PARAMETER_SCHEMA_NOT_FOUND" => pointer + "/schema",
                        _ => pointer,
                    };
                    AddDiagnostic(
                        state,
                        lookup.FailureCode,
                        failurePointer,
                        lookup.FailureMessage ?? "Action parameter schema lookup failed.");
                }
            }

            IReadOnlyList<ActionParameterBinding>? inputs = action.Inputs;
            if (inputs is null)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_INPUTS_NULL",
                    pointer + "/inputs",
                    "Rule action input binding list is null.");
                continue;
            }

            ValidateActionInputs(state, inputs, schema, pointer);
        }
    }

    private static void ValidateActionInputs(
        ValidationState state,
        IReadOnlyList<ActionParameterBinding> inputs,
        ActionParameterSchemaDefinition? schema,
        string actionPointer)
    {
        string inputsPointer = actionPointer + "/inputs";
        Dictionary<string, ActionParameterDefinition>? parametersById = null;
        if (schema is not null)
        {
            parametersById = new Dictionary<string, ActionParameterDefinition>(StringComparer.Ordinal);
            IReadOnlyList<ActionParameterDefinition>? parameters = schema.Parameters;
            if (parameters is not null)
            {
                for (int index = 0; index < parameters.Count; index++)
                {
                    ActionParameterDefinition parameter = parameters[index];
                    parametersById.TryAdd(parameter.NamespacedParameterId, parameter);
                }
            }
        }

        HashSet<string> boundIds = new(StringComparer.Ordinal);
        for (int index = 0; index < inputs.Count; index++)
        {
            string pointer = inputsPointer + "/" + index.ToString(CultureInfo.InvariantCulture);
            ActionParameterBinding? binding = inputs[index];
            if (binding is null)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_BINDING_NULL",
                    pointer,
                    "Rule action input binding is null.");
                continue;
            }

            string parameterId = binding.NamespacedParameterId;
            bool parameterIdValid = !string.IsNullOrWhiteSpace(parameterId);
            if (!parameterIdValid)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_BINDING_PARAMETER_ID_INVALID",
                    pointer,
                    "Rule action input binding parameter identifier is empty.");
            }
            else if (!boundIds.Add(parameterId))
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_BINDING_DUPLICATE",
                    pointer,
                    Format($"Rule action input parameter is bound more than once: '{parameterId}'."));
            }

            ActionParameterDefinition? parameterDefinition = null;
            bool parameterKnown = false;
            if (parametersById is not null && parameterIdValid)
            {
                if (parametersById.TryGetValue(parameterId, out parameterDefinition))
                {
                    parameterKnown = true;
                }
                else
                {
                    AddDiagnostic(
                        state,
                        "RULE_ACTION_BINDING_PARAMETER_UNKNOWN",
                        pointer,
                        Format($"Rule action input binding references an unknown parameter: '{parameterId}'."));
                }
            }

            ActionValueBinding? value = binding.Value;
            if (value is null)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_BINDING_VALUE_NULL",
                    pointer,
                    "Rule action input binding value is null.");
                continue;
            }

            RuleValueType? bindingType = ValidateActionValueBinding(state, value, pointer);
            if (parameterKnown &&
                parameterDefinition is not null &&
                IsDefinedRuleValueType(parameterDefinition.ValueType) &&
                bindingType is { } declaredType &&
                IsDefinedRuleValueType(declaredType) &&
                declaredType != parameterDefinition.ValueType)
            {
                AddDiagnostic(
                    state,
                    "RULE_ACTION_BINDING_TYPE_MISMATCH",
                    pointer,
                    Format(
                        $"Action input binding type {declaredType} does not match parameter '{parameterId}' type {parameterDefinition.ValueType}."));
            }
        }

        if (schema?.Parameters is not null)
        {
            IReadOnlyList<ActionParameterDefinition> parameters = schema.Parameters;
            for (int index = 0; index < parameters.Count; index++)
            {
                ActionParameterDefinition parameter = parameters[index];
                if (parameter.IsRequired && !boundIds.Contains(parameter.NamespacedParameterId))
                {
                    AddDiagnostic(
                        state,
                        "RULE_ACTION_BINDING_REQUIRED_MISSING",
                        inputsPointer,
                        Format(
                            $"Required action input parameter is not bound: '{parameter.NamespacedParameterId}'."));
                }
            }
        }
    }

    private static RuleValueType? ValidateActionValueBinding(
        ValidationState state,
        ActionValueBinding binding,
        string pointer)
    {
        switch (binding)
        {
            case LiteralActionValueBinding literal:
                return ValidateLiteralBinding(state, literal, pointer);
            case TriggerFieldActionValueBinding triggerField:
                return ValidateTriggerFieldBinding(state, triggerField, pointer);
            case TargetObjectActionValueBinding:
                return RuleValueType.ObjectRef;
            case ScopeAnchorActionValueBinding:
                return RuleValueType.ObjectRef;
            case TriggerSubjectActionValueBinding:
                return RuleValueType.ObjectRef;
            default:
                AddDiagnostic(
                    state,
                    "RULE_ACTION_BINDING_UNKNOWN",
                    pointer,
                    "Rule action input binding uses an unknown binding variant.");
                return null;
        }
    }

    private static RuleValueType? ValidateLiteralBinding(
        ValidationState state,
        LiteralActionValueBinding literal,
        string pointer)
    {
        RuleValue? value = literal.Value;
        if (value is null)
        {
            AddDiagnostic(
                state,
                "RULE_ACTION_LITERAL_VALUE_INVALID",
                pointer,
                "Literal action input binding has a null rule value.");
            return null;
        }

        bool resultTypeMismatch = value.Type != literal.ResultType;
        if (resultTypeMismatch)
        {
            AddDiagnostic(
                state,
                "RULE_ACTION_BINDING_TYPE_MISMATCH",
                pointer,
                Format(
                    $"Literal rule value type {value.Type} does not match binding result type {literal.ResultType}."));
        }

        bool valid = value switch
        {
            BooleanRuleValue or Int64RuleValue or Fixed64RuleValue or Vector3FixedRuleValue => true,
            StringIdRuleValue stringId => !string.IsNullOrWhiteSpace(stringId.Value),
            ObjectRefRuleValue objectRef => IsValidObjectRef(objectRef.Value),
            EnumIdRuleValue enumId =>
                !string.IsNullOrWhiteSpace(enumId.EnumNamespace) &&
                !string.IsNullOrWhiteSpace(enumId.Value),
            _ => false,
        };
        if (!valid)
        {
            AddDiagnostic(
                state,
                "RULE_ACTION_LITERAL_VALUE_INVALID",
                pointer,
                "Literal action input binding contains an invalid rule value.");
        }

        return resultTypeMismatch ? null : literal.ResultType;
    }

    private static RuleValueType? ValidateTriggerFieldBinding(
        ValidationState state,
        TriggerFieldActionValueBinding binding,
        string pointer)
    {
        if (binding.ResultType != binding.ExpectedType)
        {
            AddDiagnostic(
                state,
                "RULE_ACTION_BINDING_TYPE_MISMATCH",
                pointer,
                Format(
                    $"Trigger-field binding expected type {binding.ExpectedType} does not match result type {binding.ResultType}."));
        }

        ValidateTriggerFieldDeclaration(
            state,
            binding.PayloadSchema,
            binding.PayloadSchemaVersion,
            binding.NamespacedFieldId,
            binding.ExpectedType,
            pointer);
        return binding.ExpectedType;
    }

    private static void ValidateCondition(ValidationState state)
    {
        ConditionNode? condition = state.Definition.Condition;
        if (condition is null)
        {
            AddDiagnostic(state, "RULE_CONDITION_NULL", "/condition", "Rule condition AST is null.");
            return;
        }

        ValidateConditionNode(state, condition, "/condition", 0);
        if (IsDefinedRuleValueType(condition.ResultType) &&
            condition.ResultType != RuleValueType.Boolean)
        {
            AddDiagnostic(
                state,
                "RULE_CONDITION_RESULT_TYPE_NOT_BOOLEAN",
                "/condition",
                Format($"Rule condition root must evaluate to Boolean: {condition.ResultType}."));
        }
    }

    private static void ValidateConditionNode(
        ValidationState state,
        ConditionNode? node,
        string pointer,
        int depth)
    {
        if (state.NodeLimitExceeded)
        {
            return;
        }

        if (node is null)
        {
            AddDiagnostic(state, "RULE_AST_NODE_NULL", pointer, "Rule condition node is null.");
            return;
        }

        if (depth > RuleCompilerLimits.MaxConditionDepth)
        {
            AddDiagnostic(
                state,
                "RULE_AST_DEPTH_EXCEEDED",
                pointer,
                Format(
                    $"Rule condition AST depth {depth} exceeds limit {RuleCompilerLimits.MaxConditionDepth}."));
            return;
        }

        state.ConditionNodeCount++;
        if (state.ConditionNodeCount > RuleCompilerLimits.MaxConditionNodeCount)
        {
            state.NodeLimitExceeded = true;
            AddDiagnostic(
                state,
                "RULE_AST_NODE_LIMIT_EXCEEDED",
                pointer,
                Format(
                    $"Rule condition AST node count exceeds limit {RuleCompilerLimits.MaxConditionNodeCount}."));
            return;
        }

        if (!state.ActivePath.Add(node))
        {
            AddDiagnostic(
                state,
                "RULE_AST_CYCLE_DETECTED",
                pointer,
                "Rule condition AST contains a cyclic node reference.");
            return;
        }

        try
        {
            AddCost(state, RuleCostEstimator.GetNodeCost(node));

            switch (node)
            {
                case BooleanConstantNode:
                case Int64ConstantNode:
                case Fixed64ConstantNode:
                    break;
                case StringIdConstantNode stringConstant:
                    if (string.IsNullOrWhiteSpace(stringConstant.Value))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_IDENTIFIER_INVALID",
                            pointer,
                            "Rule string identifier constant is empty.");
                    }

                    break;
                case ObjectRefConstantNode objectRefConstant:
                    if (!IsValidObjectRef(objectRefConstant.Value))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_OBJECT_REF_INVALID",
                            pointer,
                            "Rule object reference constant is not a complete ObjectRef.");
                    }

                    break;
                case EnumIdConstantNode enumConstant:
                    if (string.IsNullOrWhiteSpace(enumConstant.EnumNamespace) ||
                        string.IsNullOrWhiteSpace(enumConstant.Value))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_ENUM_IDENTIFIER_INVALID",
                            pointer,
                            "Rule enum identifier constant must have a namespace and value.");
                    }

                    break;
                case LogicalNode logical:
                    ValidateLogicalNode(state, logical, pointer, depth);
                    break;
                case CompareNode compare:
                    ValidateCompareNode(state, compare, pointer, depth);
                    break;
                case AttributeReadNode attributeRead:
                    ValidateObjectBinding(state, attributeRead.Binding, pointer);
                    if (string.IsNullOrWhiteSpace(attributeRead.AttributeId))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_IDENTIFIER_INVALID",
                            pointer,
                            "Rule attribute read identifier is empty.");
                    }
                    else
                    {
                        state.Dependencies.Add(RuleDependencyKind.Attribute, attributeRead.AttributeId);
                    }

                    break;
                case TagCheckNode tagCheck:
                    ValidateObjectBinding(state, tagCheck.Binding, pointer);
                    if (string.IsNullOrWhiteSpace(tagCheck.TagId))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_IDENTIFIER_INVALID",
                            pointer,
                            "Rule tag check identifier is empty.");
                    }
                    else
                    {
                        state.Dependencies.Add(RuleDependencyKind.Tag, tagCheck.TagId);
                    }

                    break;
                case FieldReadNode fieldRead:
                    ValidateSpatialBinding(state, fieldRead.Binding, pointer);
                    if (string.IsNullOrWhiteSpace(fieldRead.FieldId))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_IDENTIFIER_INVALID",
                            pointer,
                            "Rule field read identifier is empty.");
                    }
                    else
                    {
                        state.Dependencies.Add(RuleDependencyKind.Field, fieldRead.FieldId);
                    }

                    break;
                case RelationCountNode relationCount:
                    ValidateObjectBinding(state, relationCount.Binding, pointer);
                    if (string.IsNullOrWhiteSpace(relationCount.RelationTypeId))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_IDENTIFIER_INVALID",
                            pointer,
                            "Rule relation count identifier is empty.");
                    }
                    else
                    {
                        state.Dependencies.Add(RuleDependencyKind.Relation, relationCount.RelationTypeId);
                    }

                    break;
                case TriggerPayloadFieldNode triggerField:
                    if (triggerField.ResultType != triggerField.ExpectedType)
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_RESULT_TYPE_MISMATCH",
                            pointer,
                            Format(
                                $"Trigger payload field node result type {triggerField.ResultType} does not match declared expected type {triggerField.ExpectedType}."));
                    }

                    ValidateTriggerFieldDeclaration(
                        state,
                        triggerField.PayloadSchema,
                        triggerField.PayloadSchemaVersion,
                        triggerField.NamespacedFieldId,
                        triggerField.ExpectedType,
                        pointer);
                    break;
                default:
                    if (!IsDefinedRuleValueType(node.ResultType))
                    {
                        AddDiagnostic(
                            state,
                            "RULE_AST_RESULT_TYPE_INVALID",
                            pointer,
                            Format($"Rule condition node result type is not defined: {(byte)node.ResultType}."));
                    }

                    AddDiagnostic(
                        state,
                        "RULE_AST_UNKNOWN_NODE",
                        pointer,
                        "Rule condition node type is unknown.");
                    break;
            }
        }
        finally
        {
            state.ActivePath.Remove(node);
        }
    }

    private static void ValidateLogicalNode(
        ValidationState state,
        LogicalNode logical,
        string pointer,
        int depth)
    {
        if (logical.Op is not (ConditionOp.And or ConditionOp.Or or ConditionOp.Not))
        {
            AddDiagnostic(
                state,
                "RULE_AST_LOGICAL_OPERATOR_INVALID",
                pointer,
                Format($"Logical node operator is not And/Or/Not: {logical.Op}."));
        }

        IReadOnlyList<ConditionNode>? children = logical.Children;
        if (children is null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_CHILDREN_NULL",
                pointer,
                "Logical node child list is null.");
            return;
        }

        if (children.Count == 0)
        {
            AddDiagnostic(
                state,
                "RULE_AST_CHILDREN_EMPTY",
                pointer,
                "Logical node child list is empty.");
            return;
        }

        if (logical.Op == ConditionOp.Not && children.Count != 1)
        {
            AddDiagnostic(
                state,
                "RULE_AST_NOT_ARITY_INVALID",
                pointer,
                Format($"Logical Not node requires exactly one child: {children.Count}."));
        }

        for (int index = 0; index < children.Count; index++)
        {
            string childPointer = pointer + "/children/" + index.ToString(CultureInfo.InvariantCulture);
            ConditionNode? child = children[index];
            if (child is not null &&
                IsDefinedRuleValueType(child.ResultType) &&
                child.ResultType != RuleValueType.Boolean)
            {
                AddDiagnostic(
                    state,
                    "RULE_AST_LOGICAL_CHILD_TYPE_MISMATCH",
                    childPointer,
                    Format($"Logical node child must evaluate to Boolean: {child.ResultType}."));
            }

            ValidateConditionNode(state, child, childPointer, depth + 1);
        }
    }

    private static void ValidateCompareNode(
        ValidationState state,
        CompareNode compare,
        string pointer,
        int depth)
    {
        if (!IsDefinedComparisonOperator(compare.Operator))
        {
            AddDiagnostic(
                state,
                "RULE_AST_COMPARISON_OPERATOR_INVALID",
                pointer,
                Format($"Comparison operator is not defined: {(byte)compare.Operator}."));
        }

        ConditionNode? left = compare.Left;
        ConditionNode? right = compare.Right;
        if (left is null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_OPERAND_NULL",
                pointer + "/left",
                "Comparison left operand is null.");
        }

        if (right is null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_OPERAND_NULL",
                pointer + "/right",
                "Comparison right operand is null.");
        }

        if (left is not null && right is not null)
        {
            RuleValueType leftType = left.ResultType;
            RuleValueType rightType = right.ResultType;
            if (leftType != rightType)
            {
                AddDiagnostic(
                    state,
                    "RULE_AST_COMPARE_TYPE_MISMATCH",
                    pointer,
                    Format(
                        $"Comparison operand types do not match: left {leftType}, right {rightType}."));
            }
            else if (IsDefinedRuleValueType(leftType))
            {
                if (IsOrderingOperator(compare.Operator) && !IsOrderableType(leftType))
                {
                    AddDiagnostic(
                        state,
                        "RULE_AST_COMPARISON_OPERATOR_UNSUPPORTED",
                        pointer,
                        Format(
                            $"Comparison operator {compare.Operator} is not supported for type {leftType}."));
                }

                if (IsEqualityOperator(compare.Operator) &&
                    left is ObjectRefConstantNode leftObjectRef &&
                    right is ObjectRefConstantNode rightObjectRef &&
                    leftObjectRef.Value.World != rightObjectRef.Value.World)
                {
                    AddDiagnostic(
                        state,
                        "RULE_AST_OBJECT_REF_WORLD_MISMATCH",
                        pointer,
                        "ObjectRef comparison operands belong to different worlds.");
                }
            }
        }

        if (left is not null)
        {
            ValidateConditionNode(state, left, pointer + "/left", depth + 1);
        }

        if (right is not null)
        {
            ValidateConditionNode(state, right, pointer + "/right", depth + 1);
        }
    }

    private static void ValidateTriggerFieldDeclaration(
        ValidationState state,
        SchemaId payloadSchema,
        int payloadSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType,
        string pointer)
    {
        bool schemaValid = !string.IsNullOrWhiteSpace(payloadSchema.Value);
        if (!schemaValid)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_SCHEMA_INVALID",
                pointer,
                "Trigger payload field schema identifier is empty.");
        }

        bool versionValid = payloadSchemaVersion > 0;
        if (!versionValid)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_SCHEMA_VERSION_INVALID",
                pointer,
                Format(
                    $"Trigger payload field schema version must be positive: {payloadSchemaVersion}."));
        }

        bool fieldValid = !string.IsNullOrWhiteSpace(namespacedFieldId);
        if (!fieldValid)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_ID_INVALID",
                pointer,
                "Trigger payload field identifier is empty.");
        }

        bool typeValid = IsDefinedRuleValueType(expectedType);
        if (!typeValid)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_TYPE_INVALID",
                pointer,
                Format($"Trigger payload field expected type is not defined: {(byte)expectedType}."));
        }

        if (!schemaValid || !versionValid || !fieldValid || !typeValid)
        {
            return;
        }

        if (state.SubscribedSchemas.Count == 0)
        {
            return;
        }

        TriggerSchemaKey key = new(payloadSchema.Value, payloadSchemaVersion);
        if (!state.SubscribedSchemas.Contains(key))
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_SCHEMA_NOT_SUBSCRIBED",
                pointer,
                Format(
                    $"Trigger payload field schema/version '{payloadSchema.Value}'@{payloadSchemaVersion} does not match any subscribed trigger plan."));
            return;
        }

        if (state.Context.TriggerPayloadSchemas is null)
        {
            return;
        }

        TriggerSchemaLookup lookup = GetTriggerSchemaLookup(state, key);
        if (lookup.Schema is null)
        {
            return;
        }

        TriggerPayloadFieldDefinition? field = FindTriggerPayloadField(lookup.Schema, namespacedFieldId);
        if (field is null)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_NOT_FOUND",
                pointer,
                Format(
                    $"Trigger payload field '{namespacedFieldId}' is not registered in '{payloadSchema.Value}'@{payloadSchemaVersion}."));
            return;
        }

        if (!field.IsRuleQueryable)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_NOT_QUERYABLE",
                pointer,
                Format(
                    $"Trigger payload field '{namespacedFieldId}' is not rule-queryable."));
            return;
        }

        if (field.ValueType != expectedType)
        {
            AddDiagnostic(
                state,
                "RULE_TRIGGER_FIELD_TYPE_MISMATCH",
                pointer,
                Format(
                    $"Trigger payload field '{namespacedFieldId}' has type {field.ValueType}, expected {expectedType}."));
            return;
        }

        state.Dependencies.AddTriggerField(payloadSchema.Value, payloadSchemaVersion, namespacedFieldId);
    }

    private static void ValidateObjectBinding(
        ValidationState state,
        ObjectBinding? binding,
        string pointer)
    {
        if (binding is null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_BINDING_NULL",
                pointer,
                "Rule object binding is null.");
            return;
        }

        bool kindDefined = IsDefinedObjectBindingKind(binding.Kind);
        if (!kindDefined)
        {
            AddDiagnostic(
                state,
                "RULE_AST_BINDING_KIND_INVALID",
                pointer,
                Format($"Rule object binding kind is not defined: {(byte)binding.Kind}."));
        }

        if (!kindDefined)
        {
            return;
        }

        if (binding.Kind == ObjectBindingKind.Explicit)
        {
            if (binding.ExplicitReference is not { } reference)
            {
                AddDiagnostic(
                    state,
                    "RULE_AST_BINDING_REFERENCE_MISSING",
                    pointer,
                    "Explicit object binding requires an explicit reference.");
            }
            else if (!IsValidObjectRef(reference))
            {
                AddDiagnostic(
                    state,
                    "RULE_AST_BINDING_REFERENCE_INVALID",
                    pointer,
                    "Explicit object binding reference is not a complete ObjectRef.");
            }
        }
        else if (binding.ExplicitReference is not null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_BINDING_REFERENCE_NOT_ALLOWED",
                pointer,
                "Non-explicit object binding must not carry an explicit reference.");
        }
    }

    private static void ValidateSpatialBinding(
        ValidationState state,
        SpatialBinding? binding,
        string pointer)
    {
        if (binding is null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_SPATIAL_BINDING_NULL",
                pointer,
                "Rule spatial binding is null.");
            return;
        }

        bool kindDefined = IsDefinedSpatialBindingKind(binding.Kind);
        if (!kindDefined)
        {
            AddDiagnostic(
                state,
                "RULE_AST_SPATIAL_BINDING_KIND_INVALID",
                pointer,
                Format($"Rule spatial binding kind is not defined: {(byte)binding.Kind}."));
            return;
        }

        if (binding.Kind == SpatialBindingKind.Explicit)
        {
            if (binding.ExplicitReference is not { } reference)
            {
                AddDiagnostic(
                    state,
                    "RULE_AST_SPATIAL_BINDING_REFERENCE_MISSING",
                    pointer,
                    "Explicit spatial binding requires an explicit reference.");
            }
            else if (!IsValidObjectRef(reference))
            {
                AddDiagnostic(
                    state,
                    "RULE_AST_SPATIAL_BINDING_REFERENCE_INVALID",
                    pointer,
                    "Explicit spatial binding reference is not a complete ObjectRef.");
            }
        }
        else if (binding.ExplicitReference is not null)
        {
            AddDiagnostic(
                state,
                "RULE_AST_SPATIAL_BINDING_REFERENCE_NOT_ALLOWED",
                pointer,
                "Non-explicit spatial binding must not carry an explicit reference.");
        }
    }

    private static void ValidateEstimatedCost(ValidationState state)
    {
        if (state.CostOverflowReported)
        {
            return;
        }

        if (state.EstimatedCost > int.MaxValue)
        {
            if (!state.CostOverflowReported)
            {
                AddDiagnostic(
                    state,
                    "RULE_ESTIMATED_COST_OVERFLOW",
                    "/budget",
                    Format($"Estimated rule instruction cost overflows Int32: {state.EstimatedCost}."));
                state.CostOverflowReported = true;
            }

            return;
        }

        int cost = (int)state.EstimatedCost;
        if (state.Budget is { MaxInstructions: >= 0 } budget && cost > budget.MaxInstructions)
        {
            AddDiagnostic(
                state,
                "RULE_ESTIMATED_COST_EXCEEDS_BUDGET",
                "/budget/maxInstructions",
                Format(
                    $"Estimated rule instruction cost {cost} exceeds budget MaxInstructions {budget.MaxInstructions}."));
        }

        if (state.Context.MaximumInstructionBudget >= 0 &&
            cost > state.Context.MaximumInstructionBudget)
        {
            AddDiagnostic(
                state,
                "RULE_ESTIMATED_COST_EXCEEDS_CONTEXT_LIMIT",
                "/budget/maxInstructions",
                Format(
                    $"Estimated rule instruction cost {cost} exceeds context maximum {state.Context.MaximumInstructionBudget}."));
        }
    }

    private static void ValidateContractFallback(ValidationState state)
    {
        Result<Unit> contractResult = RuleDefinitionContractValidator.Validate(state.Definition);
        if (contractResult.IsSuccess)
        {
            return;
        }

        GsrError error = contractResult.Error;
        string message = string.IsNullOrEmpty(error.Detail)
            ? error.Message
            : error.Message + " " + error.Detail;
        AddDiagnostic(
            state,
            CodeDefinitionContractInvalid,
            "/",
            string.IsNullOrWhiteSpace(message)
                ? "Rule definition failed contract validation."
                : message);
    }

    private static TriggerSchemaLookup GetTriggerSchemaLookup(
        ValidationState state,
        TriggerSchemaKey key)
    {
        if (state.TriggerLookups.TryGetValue(key, out TriggerSchemaLookup? cached))
        {
            return cached;
        }

        TriggerSchemaLookup lookup;
        ITriggerPayloadSchemaRegistry? registry = state.Context.TriggerPayloadSchemas;
        if (registry is null)
        {
            lookup = new TriggerSchemaLookup(null, null, null);
        }
        else
        {
            Result<TriggerPayloadSchemaDefinition> result =
                registry.Get(new SchemaId(key.SchemaValue), key.Version);
            if (!result.IsSuccess)
            {
                string code = result.Error.Code switch
                {
                    ErrorCode.NotFound => "RULE_TRIGGER_PAYLOAD_SCHEMA_NOT_FOUND",
                    ErrorCode.SchemaMismatch => "RULE_TRIGGER_PAYLOAD_SCHEMA_VERSION_NOT_FOUND",
                    _ => "RULE_TRIGGER_PAYLOAD_SCHEMA_LOOKUP_FAILED",
                };
                lookup = new TriggerSchemaLookup(null, code, BuildMessage(result.Error));
            }
            else if (!IsValidTriggerPayloadSchema(result.Value, key))
            {
                lookup = new TriggerSchemaLookup(
                    null,
                    "RULE_TRIGGER_PAYLOAD_SCHEMA_INVALID",
                    "Trigger payload schema registry returned a malformed or mismatched schema definition.");
            }
            else
            {
                lookup = new TriggerSchemaLookup(result.Value, null, null);
            }
        }

        state.TriggerLookups.Add(key, lookup);
        return lookup;
    }

    private static ActionSchemaLookup GetActionSchemaLookup(
        ValidationState state,
        ActionSchemaKey key)
    {
        if (state.ActionLookups.TryGetValue(key, out ActionSchemaLookup? cached))
        {
            return cached;
        }

        ActionSchemaLookup lookup;
        IActionParameterSchemaRegistry? registry = state.Context.ActionParameterSchemas;
        if (registry is null)
        {
            lookup = new ActionSchemaLookup(null, null, null);
        }
        else
        {
            Result<ActionParameterSchemaDefinition> result = registry.Get(
                new ActionKindId(key.Kind),
                new SchemaId(key.Schema),
                key.Version);
            if (!result.IsSuccess)
            {
                string code = result.Error.Code switch
                {
                    ErrorCode.NotFound => "RULE_ACTION_PARAMETER_SCHEMA_NOT_FOUND",
                    ErrorCode.SchemaMismatch => "RULE_ACTION_PARAMETER_SCHEMA_VERSION_NOT_FOUND",
                    _ => "RULE_ACTION_PARAMETER_SCHEMA_LOOKUP_FAILED",
                };
                lookup = new ActionSchemaLookup(null, code, BuildMessage(result.Error));
            }
            else if (!IsValidActionParameterSchema(result.Value, key))
            {
                lookup = new ActionSchemaLookup(
                    null,
                    "RULE_ACTION_PARAMETER_SCHEMA_INVALID",
                    "Action parameter schema registry returned a malformed or mismatched schema definition.");
            }
            else
            {
                lookup = new ActionSchemaLookup(result.Value, null, null);
            }
        }

        state.ActionLookups.Add(key, lookup);
        return lookup;
    }

    private static bool IsValidTriggerPayloadSchema(
        TriggerPayloadSchemaDefinition? schema,
        TriggerSchemaKey key)
    {
        if (schema is null ||
            !string.Equals(schema.Schema.Value, key.SchemaValue, StringComparison.Ordinal) ||
            schema.SchemaVersion != key.Version ||
            schema.Fields is null)
        {
            return false;
        }

        HashSet<string> fieldIds = new(StringComparer.Ordinal);
        for (int index = 0; index < schema.Fields.Count; index++)
        {
            TriggerPayloadFieldDefinition? field = schema.Fields[index];
            if (field is null ||
                string.IsNullOrWhiteSpace(field.NamespacedFieldId) ||
                !IsDefinedRuleValueType(field.ValueType) ||
                !fieldIds.Add(field.NamespacedFieldId))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidActionParameterSchema(
        ActionParameterSchemaDefinition? schema,
        ActionSchemaKey key)
    {
        if (schema is null ||
            !string.Equals(schema.Kind.Value, key.Kind, StringComparison.Ordinal) ||
            !string.Equals(schema.Schema.Value, key.Schema, StringComparison.Ordinal) ||
            schema.SchemaVersion != key.Version ||
            schema.Parameters is null)
        {
            return false;
        }

        HashSet<string> parameterIds = new(StringComparer.Ordinal);
        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition? parameter = schema.Parameters[index];
            if (parameter is null ||
                string.IsNullOrWhiteSpace(parameter.NamespacedParameterId) ||
                !IsDefinedRuleValueType(parameter.ValueType) ||
                !parameterIds.Add(parameter.NamespacedParameterId))
            {
                return false;
            }
        }

        return true;
    }

    private static TriggerPayloadFieldDefinition? FindTriggerPayloadField(
        TriggerPayloadSchemaDefinition schema,
        string namespacedFieldId)
    {
        IReadOnlyList<TriggerPayloadFieldDefinition>? fields = schema.Fields;
        if (fields is null)
        {
            return null;
        }

        for (int index = 0; index < fields.Count; index++)
        {
            TriggerPayloadFieldDefinition? field = fields[index];
            if (field is not null &&
                string.Equals(field.NamespacedFieldId, namespacedFieldId, StringComparison.Ordinal))
            {
                return field;
            }
        }

        return null;
    }

    private static void AddCost(ValidationState state, long cost)
    {
        if (state.CostOverflowReported)
        {
            return;
        }

        if (!state.TryAddCost(cost))
        {
            state.CostOverflowReported = true;
            AddDiagnostic(
                state,
                "RULE_ESTIMATED_COST_OVERFLOW",
                "/budget",
                "Estimated rule instruction cost overflows Int64.");
        }
    }

    private static bool IsValidObjectRef(ObjectRef reference)
    {
        return !reference.World.IsEmpty &&
            !string.IsNullOrWhiteSpace(reference.Kind.Value) &&
            !reference.Id.IsEmpty;
    }

    private static bool IsDefinedRuleValueType(RuleValueType value)
    {
        return value is RuleValueType.Boolean
            or RuleValueType.Int64
            or RuleValueType.Fixed64
            or RuleValueType.StringId
            or RuleValueType.ObjectRef
            or RuleValueType.EnumId
            or RuleValueType.Vector3Fixed;
    }

    private static bool IsDefinedComparisonOperator(ComparisonOperator value)
    {
        return value is ComparisonOperator.Equal
            or ComparisonOperator.NotEqual
            or ComparisonOperator.LessThan
            or ComparisonOperator.LessOrEqual
            or ComparisonOperator.GreaterThan
            or ComparisonOperator.GreaterOrEqual;
    }

    private static bool IsEqualityOperator(ComparisonOperator value)
        => value is ComparisonOperator.Equal or ComparisonOperator.NotEqual;

    private static bool IsOrderingOperator(ComparisonOperator value)
    {
        return value is ComparisonOperator.LessThan
            or ComparisonOperator.LessOrEqual
            or ComparisonOperator.GreaterThan
            or ComparisonOperator.GreaterOrEqual;
    }

    private static bool IsOrderableType(RuleValueType value)
    {
        return value is RuleValueType.Int64
            or RuleValueType.Fixed64
            or RuleValueType.StringId
            or RuleValueType.EnumId;
    }

    private static bool IsDefinedObjectBindingKind(ObjectBindingKind value)
    {
        return value is ObjectBindingKind.ScopeAnchor
            or ObjectBindingKind.EventSource
            or ObjectBindingKind.EventTarget
            or ObjectBindingKind.Explicit;
    }

    private static bool IsDefinedSpatialBindingKind(SpatialBindingKind value)
    {
        return value is SpatialBindingKind.ScopeAnchor
            or SpatialBindingKind.EventSubject
            or SpatialBindingKind.Explicit;
    }

    private static bool IsDefinedScopePolicy(RuleScopeKind value)
    {
        return value is RuleScopeKind.World
            or RuleScopeKind.Region
            or RuleScopeKind.Organization
            or RuleScopeKind.Team
            or RuleScopeKind.Entity
            or RuleScopeKind.Aggregate
            or RuleScopeKind.Explicit;
    }

    private static bool IsDefinedTargetBinding(TargetBindingMode value)
        => value is TargetBindingMode.SnapshotAtTrigger or TargetBindingMode.ResolveAtExecution;

    private static bool IsDefinedRemovalPolicy(OwnedStateRemovalPolicy value)
    {
        return value is OwnedStateRemovalPolicy.RemoveOwnedState
            or OwnedStateRemovalPolicy.LetExistingEffectsExpire
            or OwnedStateRemovalPolicy.TransferToReplacement
            or OwnedStateRemovalPolicy.BlockRemoval;
    }

    private static bool IsDefinedLifecycleMode(RuleLifecycleMode value)
    {
        return value is RuleLifecycleMode.Once
            or RuleLifecycleMode.WhileConditionTrue
            or RuleLifecycleMode.Repeating
            or RuleLifecycleMode.Persistent;
    }

    private static bool IsDefinedRefreshPolicy(RuleRefreshPolicy value)
    {
        return value is RuleRefreshPolicy.KeepExisting
            or RuleRefreshPolicy.RefreshDuration
            or RuleRefreshPolicy.ReplaceExisting
            or RuleRefreshPolicy.StackCapped;
    }

    private static bool IsDefinedConflictPolicy(RuleConflictPolicy value)
    {
        return value is RuleConflictPolicy.Reject
            or RuleConflictPolicy.StablePriorityWinner
            or RuleConflictPolicy.MergeCommands;
    }

    private static RuleDiagnostic Error(string code, string pointer, string message)
        => new(code, message, pointer, true);

    private static void AddDiagnostic(
        ValidationState state,
        string code,
        string pointer,
        string message)
    {
        state.Diagnostics.Add(new RuleDiagnostic(code, message, pointer, true));
    }

    private static string BuildMessage(GsrError error)
    {
        return string.IsNullOrEmpty(error.Detail)
            ? error.Message
            : error.Message + " " + error.Detail;
    }

    private static string Format(FormattableString value)
        => value.ToString(CultureInfo.InvariantCulture);


    private sealed class ValidationState
    {
        public ValidationState(RuleDefinition definition, RuleCompileContext context)
        {
            Definition = definition;
            Context = context;
            TriggerSchemas = definition.Triggers is null
                ? Array.Empty<TriggerPayloadSchemaDefinition?>()
                : new TriggerPayloadSchemaDefinition?[definition.Triggers.Count];
            ActionSchemas = definition.Actions is null
                ? Array.Empty<ActionParameterSchemaDefinition?>()
                : new ActionParameterSchemaDefinition?[definition.Actions.Count];
        }

        public RuleDefinition Definition { get; }

        public RuleCompileContext Context { get; }

        public List<RuleDiagnostic> Diagnostics { get; } = new();

        public RuleDependencyCollector Dependencies { get; } = new();

        public RuleExecutionBudget? Budget => Definition.Budget;

        public TriggerPayloadSchemaDefinition?[] TriggerSchemas { get; }

        public ActionParameterSchemaDefinition?[] ActionSchemas { get; }

        public HashSet<TriggerSchemaKey> SubscribedSchemas { get; } = new();

        public Dictionary<TriggerSchemaKey, TriggerSchemaLookup> TriggerLookups { get; } = new();

        public Dictionary<ActionSchemaKey, ActionSchemaLookup> ActionLookups { get; } = new();

        public HashSet<ConditionNode> ActivePath { get; } = new(NodeReferenceComparer.Instance);

        public long EstimatedCost => _estimatedCost;

        public int ConditionNodeCount { get; set; }

        public bool NodeLimitExceeded { get; set; }

        public bool CostOverflowReported { get; set; }

        private long _estimatedCost;

        public bool TryAddCost(long delta)
            => RuleCostEstimator.TryAdd(ref _estimatedCost, delta);
    }

    private readonly record struct TriggerSchemaKey(string SchemaValue, int Version);

    private readonly record struct ActionSchemaKey(string Kind, string Schema, int Version);

    private sealed class TriggerSchemaLookup
    {
        public TriggerSchemaLookup(
            TriggerPayloadSchemaDefinition? schema,
            string? failureCode,
            string? failureMessage)
        {
            Schema = schema;
            FailureCode = failureCode;
            FailureMessage = failureMessage;
        }

        public TriggerPayloadSchemaDefinition? Schema { get; }

        public string? FailureCode { get; }

        public string? FailureMessage { get; }
    }

    private sealed class ActionSchemaLookup
    {
        public ActionSchemaLookup(
            ActionParameterSchemaDefinition? schema,
            string? failureCode,
            string? failureMessage)
        {
            Schema = schema;
            FailureCode = failureCode;
            FailureMessage = failureMessage;
        }

        public ActionParameterSchemaDefinition? Schema { get; }

        public string? FailureCode { get; }

        public string? FailureMessage { get; }
    }

    private sealed class NodeReferenceComparer : IEqualityComparer<ConditionNode>
    {
        public static NodeReferenceComparer Instance { get; } = new();

        public bool Equals(ConditionNode? x, ConditionNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(ConditionNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
