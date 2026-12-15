using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;

namespace Gsr.Rules.Abstractions;

/// <summary>Scope policy that controls where a rule may be anchored.</summary>
public enum RuleScopeKind : byte
{
    World = 1,
    Region = 2,
    Organization = 3,
    Team = 4,
    Entity = 5,
    Aggregate = 6,
    Explicit = 7,
}

/// <summary>Controls whether target objects are snapshotted at trigger time or re-resolved at execution.</summary>
public enum TargetBindingMode : byte
{
    SnapshotAtTrigger = 1,
    ResolveAtExecution = 2,
}

/// <summary>Policy applied to derived state and resources when a rule instance is removed.</summary>
public enum OwnedStateRemovalPolicy : byte
{
    RemoveOwnedState = 1,
    LetExistingEffectsExpire = 2,
    TransferToReplacement = 3,
    BlockRemoval = 4,
}

/// <summary>Activation lifetime semantics of a rule definition.</summary>
public enum RuleLifecycleMode : byte
{
    Once = 1,
    WhileConditionTrue = 2,
    Repeating = 3,
    Persistent = 4,
}

/// <summary>Refresh behavior for an already active effect or rule instance.</summary>
public enum RuleRefreshPolicy : byte
{
    KeepExisting = 1,
    RefreshDuration = 2,
    ReplaceExisting = 3,
    StackCapped = 4,
}

/// <summary>
/// Immutable lifecycle configuration. <see cref="MaximumActivations"/> is zero for no limit or a positive cap.
/// Optional <see cref="Duration"/> carries its explicit <see cref="TimeDomainId"/>.
/// </summary>
public sealed record RuleLifecyclePolicy(
    RuleLifecycleMode Mode,
    RuleRefreshPolicy RefreshPolicy,
    int MaximumActivations,
    TimeDuration? Duration);

/// <summary>Conflict resolution policy when multiple rule activations compete for the same scope.</summary>
public enum RuleConflictPolicy : byte
{
    Reject = 1,
    StablePriorityWinner = 2,
    MergeCommands = 3,
}

/// <summary>Immutable rule scope. <see cref="Anchor"/> is null for world or explicit scopes without an anchor.</summary>
public sealed record RuleScope(RuleScopeKind Kind, ObjectRef? Anchor, string ScopeKey);

/// <summary>Static execution budget bounds enforced by compilation and runtime evaluation.</summary>
public sealed record RuleExecutionBudget(
    int MaxInstructions,
    int MaxTargets,
    int MaxCommands,
    int MaxEvents,
    ushort MaxCausalDepth,
    int MaxActivationsPerWindow);

/// <summary>
/// Immutable rule definition content. All child plans carry explicit schema/version identity and are never
/// replaced by untyped payloads.
/// </summary>
public sealed record RuleDefinition(
    DefinitionRef Definition,
    RuleScopeKind ScopePolicy,
    IReadOnlyList<TriggerPlan> Triggers,
    ConditionNode Condition,
    TargetQueryPlan Targets,
    IReadOnlyList<ActionNode> Actions,
    TargetBindingMode TargetBinding,
    OwnedStateRemovalPolicy RemovalPolicy,
    RuleLifecyclePolicy Lifecycle,
    RuleConflictPolicy ConflictPolicy,
    int Priority,
    string? ConflictGroup,
    RuleExecutionBudget Budget)
{
    private readonly IReadOnlyList<TriggerPlan>? _triggers = RuleContractCopy.ReadOnlyList(Triggers);
    private readonly IReadOnlyList<ActionNode>? _actions = RuleContractCopy.ReadOnlyList(Actions);

    public IReadOnlyList<TriggerPlan> Triggers
    {
        get => _triggers!;
        init => _triggers = RuleContractCopy.ReadOnlyList(value);
    }

    public IReadOnlyList<ActionNode> Actions
    {
        get => _actions!;
        init => _actions = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(RuleDefinition? other)
    {
        return other is not null &&
            Definition == other.Definition &&
            ScopePolicy == other.ScopePolicy &&
            RuleContractCopy.ListEquals(_triggers, other._triggers) &&
            Equals(Condition, other.Condition) &&
            Targets == other.Targets &&
            RuleContractCopy.ListEquals(_actions, other._actions) &&
            TargetBinding == other.TargetBinding &&
            RemovalPolicy == other.RemovalPolicy &&
            Lifecycle == other.Lifecycle &&
            ConflictPolicy == other.ConflictPolicy &&
            Priority == other.Priority &&
            string.Equals(ConflictGroup, other.ConflictGroup, StringComparison.Ordinal) &&
            Budget == other.Budget;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Definition);
        hash.Add(ScopePolicy);
        hash.Add(RuleContractCopy.ListHashCode(_triggers));
        hash.Add(Condition);
        hash.Add(Targets);
        hash.Add(RuleContractCopy.ListHashCode(_actions));
        hash.Add(TargetBinding);
        hash.Add(RemovalPolicy);
        hash.Add(Lifecycle);
        hash.Add(ConflictPolicy);
        hash.Add(Priority);
        hash.Add(ConflictGroup, StringComparer.Ordinal);
        hash.Add(Budget);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Structural DTO validation for rule definitions. This validator checks field presence, enum values, schema
/// identities, and non-negative budgets; AST type checking, dependency analysis, cost estimation, and plan
/// hashing remain compiler responsibilities (RULE-002).
/// </summary>
public static class RuleDefinitionContractValidator
{
    /// <summary>Validates a definition reference including a present semantic version and content hash.</summary>
    public static Result<Unit> ValidateDefinitionReference(DefinitionRef definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Id.Namespace) || string.IsNullOrWhiteSpace(definition.Id.Name))
        {
            return ValidationFailure(
                "Rule definition identifier is empty.",
                $"Namespace: '{definition.Id.Namespace}'; Name: '{definition.Id.Name}'.");
        }

        if (!definition.Version.IsValid)
        {
            return ValidationFailure(
                "Rule definition version is missing or invalid.",
                $"Version: {definition.Version.Major}.{definition.Version.Minor}.{definition.Version.Patch}.");
        }

        if (string.IsNullOrWhiteSpace(definition.ContentHash))
        {
            return ValidationFailure(
                "Rule definition content hash is empty.",
                $"Definition: '{definition.Id.Namespace}.{definition.Id.Name}'.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Validates the structural contract of an immutable rule definition.</summary>
    public static Result<Unit> Validate(RuleDefinition? definition)
    {
        if (definition is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule definition is null."));
        }

        Result<Unit> referenceResult = ValidateDefinitionReference(definition.Definition);
        if (!referenceResult.IsSuccess)
        {
            return referenceResult;
        }

        if (!RuleEnumValidation.IsDefined(definition.ScopePolicy))
        {
            return ValidationFailure(
                "Rule scope policy is not defined.",
                $"ScopePolicy: {(byte)definition.ScopePolicy}.");
        }

        if (definition.Triggers is null)
        {
            return ValidationFailure(
                "Rule trigger list is null.",
                $"Definition: '{definition.Definition.Id.Name}'.");
        }

        for (int index = 0; index < definition.Triggers.Count; index++)
        {
            TriggerPlan? trigger = definition.Triggers[index];
            if (trigger is null)
            {
                return ValidationFailure("Rule trigger plan is null.", $"Index: {index}.");
            }

            if (string.IsNullOrWhiteSpace(trigger.Kind.Value))
            {
                return ValidationFailure(
                    "Rule trigger kind is empty.",
                    $"Index: {index}.");
            }

            if (string.IsNullOrWhiteSpace(trigger.Schema.Value))
            {
                return ValidationFailure(
                    "Rule trigger schema identifier is empty.",
                    $"Index: {index}; Kind: '{trigger.Kind.Value}'.");
            }

            if (trigger.SchemaVersion <= 0)
            {
                return ValidationFailure(
                    "Rule trigger schema version must be positive.",
                    $"Index: {index}; Kind: '{trigger.Kind.Value}'; SchemaVersion: {trigger.SchemaVersion}.");
            }
        }

        if (definition.Condition is null)
        {
            return ValidationFailure(
                "Rule condition AST is null.",
                $"Definition: '{definition.Definition.Id.Name}'.");
        }

        Result<Unit> targetResult = ValidateTargetPlan(definition.Targets);
        if (!targetResult.IsSuccess)
        {
            return targetResult;
        }

        if (definition.Actions is null)
        {
            return ValidationFailure(
                "Rule action list is null.",
                $"Definition: '{definition.Definition.Id.Name}'.");
        }

        for (int index = 0; index < definition.Actions.Count; index++)
        {
            ActionNode? action = definition.Actions[index];
            if (action is null)
            {
                return ValidationFailure("Rule action node is null.", $"Index: {index}.");
            }

            if (string.IsNullOrWhiteSpace(action.Kind.Value))
            {
                return ValidationFailure("Rule action kind is empty.", $"Index: {index}.");
            }

            if (string.IsNullOrWhiteSpace(action.Schema.Value))
            {
                return ValidationFailure(
                    "Rule action schema identifier is empty.",
                    $"Index: {index}; Kind: '{action.Kind.Value}'.");
            }

            if (action.SchemaVersion <= 0)
            {
                return ValidationFailure(
                    "Rule action schema version must be positive.",
                    $"Index: {index}; Kind: '{action.Kind.Value}'; SchemaVersion: {action.SchemaVersion}.");
            }

            if (action.Inputs is null)
            {
                return ValidationFailure(
                    "Rule action input binding list is null.",
                    $"Index: {index}; Kind: '{action.Kind.Value}'.");
            }
        }

        if (!RuleEnumValidation.IsDefined(definition.TargetBinding))
        {
            return ValidationFailure(
                "Rule target binding mode is not defined.",
                $"TargetBinding: {(byte)definition.TargetBinding}.");
        }

        if (!RuleEnumValidation.IsDefined(definition.RemovalPolicy))
        {
            return ValidationFailure(
                "Rule owned-state removal policy is not defined.",
                $"RemovalPolicy: {(byte)definition.RemovalPolicy}.");
        }

        Result<Unit> lifecycleResult = ValidateLifecycle(definition.Lifecycle);
        if (!lifecycleResult.IsSuccess)
        {
            return lifecycleResult;
        }

        if (!RuleEnumValidation.IsDefined(definition.ConflictPolicy))
        {
            return ValidationFailure(
                "Rule conflict policy is not defined.",
                $"ConflictPolicy: {(byte)definition.ConflictPolicy}.");
        }

        if (definition.ConflictGroup is not null && string.IsNullOrWhiteSpace(definition.ConflictGroup))
        {
            return ValidationFailure(
                "Rule conflict group is blank when present.",
                $"Definition: '{definition.Definition.Id.Name}'.");
        }

        return ValidateBudget(definition.Budget);
    }

    private static Result<Unit> ValidateTargetPlan(TargetQueryPlan? target)
    {
        if (target is null)
        {
            return ValidationFailure("Rule target query plan is null.");
        }

        if (string.IsNullOrWhiteSpace(target.Resolver.Value))
        {
            return ValidationFailure("Rule target resolver identifier is empty.");
        }

        if (string.IsNullOrWhiteSpace(target.Schema.Value))
        {
            return ValidationFailure(
                "Rule target schema identifier is empty.",
                $"Resolver: '{target.Resolver.Value}'.");
        }

        if (target.SchemaVersion <= 0)
        {
            return ValidationFailure(
                "Rule target schema version must be positive.",
                $"Resolver: '{target.Resolver.Value}'; SchemaVersion: {target.SchemaVersion}.");
        }

        if (target.MaxTargets < 0)
        {
            return ValidationFailure(
                "Rule target maximum must be non-negative.",
                $"Resolver: '{target.Resolver.Value}'; MaxTargets: {target.MaxTargets}.");
        }

        if (!RuleEnumValidation.IsDefined(target.BindingMode))
        {
            return ValidationFailure(
                "Rule target binding mode is not defined.",
                $"BindingMode: {(byte)target.BindingMode}.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateLifecycle(RuleLifecyclePolicy? lifecycle)
    {
        if (lifecycle is null)
        {
            return ValidationFailure("Rule lifecycle policy is null.");
        }

        if (!RuleEnumValidation.IsDefined(lifecycle.Mode))
        {
            return ValidationFailure(
                "Rule lifecycle mode is not defined.",
                $"Mode: {(byte)lifecycle.Mode}.");
        }

        if (!RuleEnumValidation.IsDefined(lifecycle.RefreshPolicy))
        {
            return ValidationFailure(
                "Rule refresh policy is not defined.",
                $"RefreshPolicy: {(byte)lifecycle.RefreshPolicy}.");
        }

        if (lifecycle.MaximumActivations < 0)
        {
            return ValidationFailure(
                "Rule maximum activations must be non-negative.",
                $"MaximumActivations: {lifecycle.MaximumActivations}.");
        }

        if (lifecycle.Duration is { } duration && string.IsNullOrWhiteSpace(duration.Domain.Value))
        {
            return ValidationFailure("Rule lifecycle duration must carry a time domain.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateBudget(RuleExecutionBudget? budget)
    {
        if (budget is null)
        {
            return ValidationFailure("Rule execution budget is null.");
        }

        if (budget.MaxInstructions < 0 ||
            budget.MaxTargets < 0 ||
            budget.MaxCommands < 0 ||
            budget.MaxEvents < 0 ||
            budget.MaxActivationsPerWindow < 0)
        {
            return ValidationFailure(
                "Rule execution budget values must be non-negative.",
                $"MaxInstructions: {budget.MaxInstructions}; MaxTargets: {budget.MaxTargets}; " +
                $"MaxCommands: {budget.MaxCommands}; MaxEvents: {budget.MaxEvents}; " +
                $"MaxActivationsPerWindow: {budget.MaxActivationsPerWindow}.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidationFailure(string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));
}
