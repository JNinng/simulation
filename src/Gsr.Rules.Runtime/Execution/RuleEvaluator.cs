using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Targets;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Runtime.Commands;

namespace Gsr.Rules.Runtime.Execution;

/// <summary>Strongly typed lookup for compiled rule plans pinned by exact <see cref="DefinitionRef"/>.</summary>
public interface IRulePlanProvider
{
    Result<CompiledRulePlan> Get(DefinitionRef definition);
}

/// <summary>Thread-safe in-memory compiled plan registry keyed by exact definition reference.</summary>
public sealed class RulePlanRegistry : IRulePlanProvider
{
    private readonly object _sync = new();
    private readonly Dictionary<DefinitionRef, CompiledRulePlan> _plans = new();

    public Result<Unit> Register(CompiledRulePlan? plan)
    {
        if (plan is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Compiled rule plan is null."));
        }

        if (plan.Definition is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Compiled rule plan definition is null."));
        }

        Result<Unit> definitionValidation =
            RuleDefinitionContractValidator.ValidateDefinitionReference(plan.Definition.Definition);
        if (!definitionValidation.IsSuccess)
        {
            return definitionValidation;
        }

        if (string.IsNullOrWhiteSpace(plan.PlanHash))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Compiled rule plan hash is empty."));
        }

        DefinitionRef reference = plan.Definition.Definition;
        lock (_sync)
        {
            if (_plans.TryGetValue(reference, out CompiledRulePlan? existing))
            {
                return existing.Equals(plan)
                    ? Result<Unit>.Success(Unit.Value)
                    : Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "A different compiled rule plan is already registered for this definition reference.",
                        $"Definition={reference.Id.Namespace}.{reference.Id.Name}; Hash={reference.ContentHash}."));
            }

            _plans.Add(reference, plan);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<CompiledRulePlan> Get(DefinitionRef definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Id.Namespace) ||
            string.IsNullOrWhiteSpace(definition.Id.Name))
        {
            return Result<CompiledRulePlan>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule definition reference identifier is empty."));
        }

        lock (_sync)
        {
            if (_plans.TryGetValue(definition, out CompiledRulePlan? plan))
            {
                return Result<CompiledRulePlan>.Success(plan);
            }
        }

        return Result<CompiledRulePlan>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Compiled rule plan is not registered for this definition reference.",
            $"Definition={definition.Id.Namespace}.{definition.Id.Name}; " +
            $"Version={definition.Version.Major}.{definition.Version.Minor}.{definition.Version.Patch}; " +
            $"Hash={definition.ContentHash}."));
    }
}

/// <summary>
/// Deterministic time-domain conversion provider used for cooldown, expiry, due-time, and duration updates.
/// Implementations must never consult wall-clock time.
/// </summary>
public interface IRuleTimeProvider
{
    Result<TimePoint> GetTime(TimeDomainId domain, long simulationTick);
}

/// <summary>Optional strong-typed causal depth source for evaluations whose signal DTO carries no depth field.</summary>
public interface IRuleCausalityDepthProvider
{
    Result<ushort> GetCausalDepth(CausalityId causality, TriggerSignal signal);
}

/// <summary>
/// Deterministic rule evaluator implementing API-RULE-003: instance/lifecycle/cooldown/cap checks, closed AST
/// condition evaluation with instruction budgeting, target resolution through the target registry, action
/// planning through <see cref="ActionPlanner"/>, pre-commit batch validation, commit through
/// <see cref="IRuleActionBatchCommitter"/>, compare-and-update persistence of rule instance state and owned
/// resources, and ModFault isolation to the rule instance.
/// </summary>
public sealed class RuleEvaluator : IRuleEvaluator
{
    private readonly IRuleInstanceStore _instances;
    private readonly IRulePlanProvider _plans;
    private readonly ITriggerPayloadSchemaRegistry _triggerSchemas;
    private readonly TargetResolverRegistry _targetResolvers;
    private readonly OwnedResourceLedger _ownedResources;
    private readonly IRuleActionBatchCommitter _committer;
    private readonly IRuleTimeProvider? _timeProvider;
    private readonly IRuleCausalityDepthProvider? _causalityDepthProvider;
    private readonly ActionPlanner _actionPlanner;

    public RuleEvaluator(
        IRuleInstanceStore instanceStore,
        IRulePlanProvider planProvider,
        ITriggerPayloadSchemaRegistry triggerPayloadSchemas,
        IActionParameterSchemaRegistry actionParameterSchemas,
        IRuleActionProviderRegistry actionProviders,
        TargetResolverRegistry targetResolvers,
        OwnedResourceLedger ownedResources,
        IRuleActionBatchCommitter committer,
        IRuleTimeProvider? timeProvider = null,
        IRuleCausalityDepthProvider? causalityDepthProvider = null)
    {
        _instances = instanceStore ?? throw new ArgumentNullException(nameof(instanceStore));
        _plans = planProvider ?? throw new ArgumentNullException(nameof(planProvider));
        _triggerSchemas = triggerPayloadSchemas ?? throw new ArgumentNullException(nameof(triggerPayloadSchemas));
        ArgumentNullException.ThrowIfNull(actionParameterSchemas);
        ArgumentNullException.ThrowIfNull(actionProviders);
        _targetResolvers = targetResolvers ?? throw new ArgumentNullException(nameof(targetResolvers));
        _ownedResources = ownedResources ?? throw new ArgumentNullException(nameof(ownedResources));
        _committer = committer ?? throw new ArgumentNullException(nameof(committer));
        _timeProvider = timeProvider;
        _causalityDepthProvider = causalityDepthProvider;
        _actionPlanner = new ActionPlanner(actionParameterSchemas, triggerPayloadSchemas, actionProviders);
    }

    public RuleEvaluator(
        IRuleInstanceStore instanceStore,
        IRulePlanProvider planProvider,
        ITriggerPayloadSchemaRegistry triggerPayloadSchemas,
        IActionParameterSchemaRegistry actionParameterSchemas,
        IRuleActionProviderRegistry actionProviders,
        TargetResolverRegistry targetResolvers,
        OwnedResourceLedger ownedResources,
        ICommitCoordinator commitCoordinator,
        IRuleTimeProvider? timeProvider = null,
        IRuleCausalityDepthProvider? causalityDepthProvider = null,
        string processorId = RuleActionBatchCommitter.DefaultProcessorId,
        int partitionId = 0)
        : this(
            instanceStore,
            planProvider,
            triggerPayloadSchemas,
            actionParameterSchemas,
            actionProviders,
            targetResolvers,
            ownedResources,
            new RuleActionBatchCommitter(
                commitCoordinator ?? throw new ArgumentNullException(nameof(commitCoordinator)),
                processorId,
                partitionId),
            timeProvider,
            causalityDepthProvider)
    {
    }

    public RuleEvaluationResult Evaluate(
        StableId instanceId,
        in RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        if (wakeup is not null &&
            wakeup.Signal is not null &&
            _causalityDepthProvider is not null)
        {
            Result<ushort> depth = _causalityDepthProvider.GetCausalDepth(
                wakeup.Signal.Causality,
                wakeup.Signal);
            if (!depth.IsSuccess)
            {
                return ImmediateFailure(
                    NormalizeErrorCode(depth.Error.Code),
                    RuleExecutionDiagnosticCodes.CausalityDepthUnavailable,
                    AppendDetail(depth.Error.Message, depth.Error.Detail),
                    "/causality");
            }

            return EvaluateCore(instanceId, wakeup, context, depth.Value);
        }

        return EvaluateCore(instanceId, wakeup, context, 0);
    }

    public RuleEvaluationResult Evaluate(
        StableId instanceId,
        in RuleWakeup wakeup,
        in RuleEvaluationContext context,
        ushort causalDepth)
    {
        return EvaluateCore(instanceId, wakeup, context, causalDepth);
    }

    private RuleEvaluationResult EvaluateCore(
        StableId instanceId,
        RuleWakeup? wakeup,
        in RuleEvaluationContext context,
        ushort causalDepth)
    {
        if (instanceId.IsEmpty)
        {
            return ImmediateFailure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.InstanceIdInvalid,
                "Rule instance identifier is empty.",
                "/instanceId");
        }

        if (wakeup is null)
        {
            return ImmediateFailure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.WakeupNull,
                "Rule wakeup is null.",
                "/wakeup");
        }

        if (wakeup.Signal is null)
        {
            return ImmediateFailure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.SignalNull,
                "Trigger signal is null.",
                "/wakeup/signal");
        }

        if (context is null)
        {
            return ImmediateFailure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ContextNull,
                "Rule evaluation context is null.",
                "/context");
        }

        if (context.Query is null)
        {
            return ImmediateFailure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.QueryContextNull,
                "Rule query context is null.",
                "/context/query");
        }

        if (context.WorldId.IsEmpty || context.SimulationTick < 0)
        {
            return ImmediateFailure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.WorldInvalid,
                "Rule evaluation world or simulation tick is invalid.",
                "/context");
        }

        if (context.RemainingInstructions < 0)
        {
            return ImmediateFailure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.RemainingInstructionsInvalid,
                "Rule evaluation remaining instruction budget is negative.",
                "/context/remainingInstructions");
        }

        if (wakeup.RuleInstanceId != instanceId)
        {
            return ImmediateFailure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.WakeupInstanceMismatch,
                "Rule wakeup instance identifier does not match the evaluated instance.",
                "/wakeup/ruleInstanceId");
        }

        if (wakeup.Signal.Causality != context.Causality)
        {
            return ImmediateFailure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.CausalityMismatch,
                "Trigger signal causality does not match the evaluation context causality.",
                "/wakeup/signal/causality");
        }

        if (wakeup.Signal.SimulationTick < 0 ||
            wakeup.Signal.SimulationTick > context.SimulationTick)
        {
            return ImmediateFailure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.TriggerSignalMismatch,
                "Trigger signal tick is invalid or after the evaluation tick.",
                "/wakeup/signal/simulationTick");
        }

        Result<RuleInstanceRecord> getResult = _instances.Get(instanceId);
        if (!getResult.IsSuccess)
        {
            ErrorCode errorCode = NormalizeErrorCode(getResult.Error.Code);
            string diagnosticCode = errorCode == ErrorCode.NotFound
                ? RuleExecutionDiagnosticCodes.InstanceNotFound
                : RuleExecutionDiagnosticCodes.InstanceNotActive;
            return ImmediateFailure(
                errorCode,
                diagnosticCode,
                AppendDetail(getResult.Error.Message, getResult.Error.Detail),
                "/instanceId");
        }

        RuleInstanceRecord? instance = getResult.Value;
        if (instance is null)
        {
            return ImmediateFailure(
                ErrorCode.InternalError,
                RuleExecutionDiagnosticCodes.InstanceNotFound,
                "Rule instance store returned a null record.",
                "/instanceId");
        }

        if (instance.State != RuleInstanceState.Active)
        {
            return InactiveStateFailure(instance.State);
        }

        Result<CompiledRulePlan> planResult = _plans.Get(instance.Definition);
        if (!planResult.IsSuccess)
        {
            ErrorCode errorCode = NormalizeErrorCode(planResult.Error.Code);
            return FailureResult(
                instance,
                errorCode,
                new[]
                {
                    new RuleDiagnostic(
                        errorCode == ErrorCode.NotFound
                            ? RuleExecutionDiagnosticCodes.PlanNotFound
                            : RuleExecutionDiagnosticCodes.PlanLookupFailed,
                        AppendDetail(planResult.Error.Message, planResult.Error.Detail),
                        "/definition",
                        true),
                },
                false);
        }

        CompiledRulePlan? plan = planResult.Value;
        if (plan?.Definition is null)
        {
            return FailureResult(
                instance,
                ErrorCode.InternalError,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.PlanLookupFailed,
                        "Compiled rule plan or definition is null.",
                        "/definition",
                        true),
                },
                false);
        }

        RuleDefinition definition = plan.Definition;
        if (definition.Definition != instance.Definition)
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.DefinitionStale,
                        "Rule instance definition reference or content hash does not match the compiled plan.",
                        "/instance/definition",
                        true),
                },
                false);
        }

        if (string.IsNullOrWhiteSpace(plan.PlanHash))
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.PlanHashInvalid,
                        "Compiled rule plan hash is empty.",
                        "/definition/planHash",
                        true),
                },
                false);
        }

        RuleScope? scope = instance.Scope;
        if (scope is null || string.IsNullOrWhiteSpace(scope.ScopeKey))
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ScopeInvalid,
                        "Rule instance scope or scope key is missing.",
                        "/instance/scope",
                        true),
                },
                false);
        }

        if (scope.Kind != definition.ScopePolicy)
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ScopePolicyMismatch,
                        "Rule instance scope kind does not match the definition scope policy.",
                        "/instance/scope/kind",
                        true),
                },
                false);
        }

        if (scope.Anchor is { } anchor &&
            (!IsValidObjectRef(anchor) || anchor.World != context.WorldId))
        {
            return FailureResult(
                instance,
                anchor.World != context.WorldId ? ErrorCode.WrongWorld : ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        anchor.World != context.WorldId
                            ? RuleExecutionDiagnosticCodes.ScopeWorldMismatch
                            : RuleExecutionDiagnosticCodes.ScopeInvalid,
                        "Rule scope anchor is invalid or belongs to a different world.",
                        "/instance/scope/anchor",
                        true),
                },
                false);
        }

        Result<Unit> triggerMatch = MatchTrigger(definition, wakeup.Signal);
        if (!triggerMatch.IsSuccess)
        {
            string triggerDiagnosticCode = triggerMatch.Error.Message;
            string triggerMessage = string.Equals(
                triggerDiagnosticCode,
                RuleExecutionDiagnosticCodes.TriggerPlanMissing,
                StringComparison.Ordinal)
                ? "Rule definition has no trigger plans."
                : AppendDetail(
                    "Trigger signal does not match any definition trigger plan.",
                    triggerMatch.Error.Detail);
            return FailureResult(
                instance,
                NormalizeErrorCode(triggerMatch.Error.Code),
                new[]
                {
                    new RuleDiagnostic(
                        triggerDiagnosticCode,
                        triggerMessage,
                        "/triggers",
                        true),
                },
                false);
        }

        if (causalDepth > definition.Budget.MaxCausalDepth)
        {
            return FailureResult(
                instance,
                ErrorCode.BudgetExceeded,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.CausalDepthExceeded,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Causal depth {causalDepth} exceeds rule budget MaxCausalDepth " +
                            $"{definition.Budget.MaxCausalDepth}."),
                        "/causalDepth",
                        true),
                },
                true);
        }

        if (instance.ActivationCount >= definition.Budget.MaxActivationsPerWindow)
        {
            return FailureResult(
                instance,
                ErrorCode.BudgetExceeded,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ActivationWindowBudgetExceeded,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Activation count {instance.ActivationCount} reached the per-window budget " +
                            $"{definition.Budget.MaxActivationsPerWindow}."),
                        "/instance/activationCount",
                        true),
                },
                true);
        }

        if (instance.ExpiresAt is { } expiresAt)
        {
            TimeResolution expiresTime = ResolveTime(expiresAt.Domain, context, wakeup.Signal);
            if (!expiresTime.IsSuccess)
            {
                return FailureResult(
                    instance,
                    expiresTime.ErrorCode,
                    new[]
                    {
                        new RuleDiagnostic(
                            expiresTime.DiagnosticCode!,
                            expiresTime.Message!,
                            "/instance/expiresAt",
                            true),
                    },
                    false);
            }

            if (expiresTime.Time.Units >= expiresAt.Units)
            {
                RuleInstanceRecord expired = instance with { State = RuleInstanceState.Expired };
                Result<Unit> expireUpdate = _instances.Update(instance, expired);
                if (!expireUpdate.IsSuccess)
                {
                    ErrorCode updateCode = NormalizeErrorCode(expireUpdate.Error.Code);
                    return ImmediateFailure(
                        updateCode,
                        updateCode == ErrorCode.ConcurrencyConflict
                            ? RuleExecutionDiagnosticCodes.ConcurrencyConflict
                            : RuleExecutionDiagnosticCodes.InstanceExpired,
                        AppendDetail("Failed to persist expired rule instance state.", expireUpdate.Error.Message),
                        "/instance/state");
                }

                return ImmediateFailure(
                    ErrorCode.InvalidState,
                    RuleExecutionDiagnosticCodes.InstanceExpired,
                    "Rule instance is expired and transitioned to Expired.",
                    "/instance/expiresAt");
            }
        }

        if (instance.NextDueTime is { } nextDue)
        {
            TimeResolution dueTime = ResolveTime(nextDue.Domain, context, wakeup.Signal);
            if (!dueTime.IsSuccess)
            {
                return FailureResult(
                    instance,
                    dueTime.ErrorCode,
                    new[]
                    {
                        new RuleDiagnostic(
                            dueTime.DiagnosticCode!,
                            dueTime.Message!,
                            "/instance/nextDueTime",
                            true),
                    },
                    false);
            }

            if (dueTime.Time.Units < nextDue.Units)
            {
                return Skip(new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.NotDue,
                        "Rule instance next due time has not been reached.",
                        "/instance/nextDueTime",
                        false),
                });
            }
        }

        if (instance.CooldownUntil is { } cooldownUntil)
        {
            TimeResolution cooldownTime = ResolveTime(cooldownUntil.Domain, context, wakeup.Signal);
            if (!cooldownTime.IsSuccess)
            {
                return FailureResult(
                    instance,
                    cooldownTime.ErrorCode,
                    new[]
                    {
                        new RuleDiagnostic(
                            cooldownTime.DiagnosticCode!,
                            cooldownTime.Message!,
                            "/instance/cooldownUntil",
                            true),
                    },
                    false);
            }

            if (cooldownTime.Time.Units < cooldownUntil.Units)
            {
                return Skip(new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.CooldownActive,
                        "Rule instance cooldown has not elapsed.",
                        "/instance/cooldownUntil",
                        false),
                });
            }
        }

        if (definition.Lifecycle.MaximumActivations > 0 &&
            instance.ActivationCount >= definition.Lifecycle.MaximumActivations)
        {
            return Skip(new[]
            {
                new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.MaxActivationsReached,
                    "Rule instance reached its maximum activation count.",
                    "/instance/activationCount",
                    false),
            });
        }

        int instructionCap = context.RemainingInstructions;
        if (definition.Budget.MaxInstructions < instructionCap)
        {
            instructionCap = definition.Budget.MaxInstructions;
        }

        if (instructionCap < 0)
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.RemainingInstructionsInvalid,
                        "Rule instruction budget is negative.",
                        "/budget/maxInstructions",
                        true),
                },
                false);
        }

        InstructionCounter counter = new(instructionCap);
        ConditionResult conditionResult = EvaluateCondition(
            definition.Condition,
            "/condition",
            scope,
            wakeup,
            context,
            counter);
        if (!conditionResult.Success)
        {
            ErrorCode conditionError = NormalizeErrorCode(conditionResult.ErrorCode);
            RuleDiagnostic conditionDiagnostic = conditionResult.Diagnostic!;
            return FailureResult(
                instance,
                conditionError,
                new[] { conditionDiagnostic },
                conditionError == ErrorCode.BudgetExceeded);
        }

        if (conditionResult.Value is not BooleanRuleValue conditionBoolean)
        {
            return FailureResult(
                instance,
                ErrorCode.SchemaMismatch,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                        "Rule condition root did not evaluate to a Boolean rule value.",
                        "/condition",
                        true),
                },
                false);
        }

        if (!conditionBoolean.Value)
        {
            if (definition.Lifecycle.Mode == RuleLifecycleMode.WhileConditionTrue)
            {
                return HandleWhileConditionTrueFalse(instance, context, Array.Empty<RuleDiagnostic>());
            }

            return Skip(new[]
            {
                new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.ConditionFalse,
                    "Rule condition evaluated to false; no actions were planned.",
                    "/condition",
                    false),
            });
        }

        if (definition.TargetBinding != definition.Targets?.BindingMode ||
            definition.Targets is null)
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.TargetBindingModeMismatch,
                        "Rule definition target binding mode does not match its target query plan.",
                        "/targets/bindingMode",
                        true),
                },
                false);
        }

        Result<TargetResolution> targetResult = definition.Targets.BindingMode == TargetBindingMode.SnapshotAtTrigger
            ? _targetResolvers.ResolveForTrigger(definition.Targets, scope, wakeup, context.Query)
            : _targetResolvers.ResolveForExecution(
                definition.Targets,
                scope,
                wakeup,
                context.SimulationTick,
                context.Query);
        if (!targetResult.IsSuccess)
        {
            ErrorCode targetError = NormalizeErrorCode(targetResult.Error.Code);
            bool budgetFailure = targetError == ErrorCode.BudgetExceeded;
            return FailureResult(
                instance,
                targetError,
                new[]
                {
                    new RuleDiagnostic(
                        budgetFailure
                            ? RuleExecutionDiagnosticCodes.TargetBudgetExceeded
                            : RuleExecutionDiagnosticCodes.TargetResolutionFailed,
                        AppendDetail(targetResult.Error.Message, targetResult.Error.Detail),
                        "/targets",
                        true),
                },
                budgetFailure);
        }

        TargetResolution? resolution = targetResult.Value;
        if (resolution?.Snapshot?.Targets is null)
        {
            return FailureResult(
                instance,
                ErrorCode.InternalError,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.TargetResolutionFailed,
                        "Target resolver returned a null snapshot or target list.",
                        "/targets",
                        true),
                },
                false);
        }

        List<RuleDiagnostic> diagnostics = new();
        for (int index = 0; index < resolution.Diagnostics.Count; index++)
        {
            diagnostics.Add(resolution.Diagnostics[index]);
        }

        IReadOnlyList<ObjectRef> targets = resolution.Snapshot.Targets;
        if (targets.Count > definition.Budget.MaxTargets)
        {
            diagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.TargetBudgetExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolved {targets.Count} targets exceeding rule budget MaxTargets " +
                    $"{definition.Budget.MaxTargets}."),
                "/targets",
                true));
            return FailureResult(instance, ErrorCode.BudgetExceeded, diagnostics, true);
        }

        if (targets.Count == 0)
        {
            diagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.NoTargets,
                "Target resolution returned no targets; evaluation skipped.",
                "/targets",
                false));
            return Skip(diagnostics);
        }

        IReadOnlyList<ActionNode>? actions = definition.Actions;
        if (actions is null || actions.Count == 0)
        {
            return FailureResult(
                instance,
                ErrorCode.ValidationFailed,
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ActionsEmpty,
                        "Rule definition has no actions.",
                        "/actions",
                        true),
                },
                false);
        }

        List<PlannedRuleAction> plannedActions = new();
        int totalCommands = 0;
        for (int targetIndex = 0; targetIndex < targets.Count; targetIndex++)
        {
            ObjectRef target = targets[targetIndex];
            for (int actionOrdinal = 0; actionOrdinal < actions.Count; actionOrdinal++)
            {
                ActionNode? action = actions[actionOrdinal];
                if (action is null)
                {
                    return FailureResult(
                        instance,
                        ErrorCode.ValidationFailed,
                        new[]
                        {
                            new RuleDiagnostic(
                                RuleExecutionDiagnosticCodes.ActionNull,
                                "Rule action node is null.",
                                "/actions/" + actionOrdinal.ToString(CultureInfo.InvariantCulture),
                                true),
                        },
                        false);
                }

                int remainingCommands = definition.Budget.MaxCommands - totalCommands;
                if (remainingCommands < 0)
                {
                    diagnostics.Add(new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded,
                        "Planned commands exceed the rule command budget.",
                        "/actions",
                        true));
                    return FailureResult(instance, ErrorCode.BudgetExceeded, diagnostics, true);
                }

                ActionPlanOutcome outcome = _actionPlanner.Plan(
                    action,
                    actionOrdinal,
                    scope,
                    target,
                    wakeup,
                    context,
                    remainingCommands);
                if (!outcome.IsSuccess)
                {
                    List<RuleDiagnostic> failureDiagnostics = new(diagnostics);
                    for (int index = 0; index < outcome.Diagnostics.Count; index++)
                    {
                        failureDiagnostics.Add(outcome.Diagnostics[index]);
                    }

                    return FailureResult(
                        instance,
                        outcome.ErrorCode,
                        failureDiagnostics,
                        outcome.RequiresRuleFault);
                }

                PlannedRuleAction planned = outcome.PlannedAction!;
                plannedActions.Add(planned);
                totalCommands += planned.Commands.Count;
                if (totalCommands > definition.Budget.MaxCommands)
                {
                    diagnostics.Add(new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Planned command count {totalCommands} exceeds rule budget MaxCommands " +
                            $"{definition.Budget.MaxCommands}."),
                        "/actions",
                        true));
                    return FailureResult(instance, ErrorCode.BudgetExceeded, diagnostics, true);
                }
            }
        }

        Result<IReadOnlyList<OwnedResourceIntent>> intentsResult =
            BuildSubscriptionResourceIntents(definition, instance);
        if (!intentsResult.IsSuccess)
        {
            return FailureResult(
                instance,
                NormalizeErrorCode(intentsResult.Error.Code),
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.OwnedResourceIntentInvalid,
                        AppendDetail(intentsResult.Error.Message, intentsResult.Error.Detail),
                        "/ownedResources",
                        true),
                },
                false);
        }

        IReadOnlyList<OwnedResourceIntent> resourceIntents = intentsResult.Value;
        Result<IReadOnlyList<OwnedResourceKey>> ownedResult =
            ApplyResourceIntents(instance, resourceIntents);
        if (!ownedResult.IsSuccess)
        {
            return FailureResult(
                instance,
                NormalizeErrorCode(ownedResult.Error.Code),
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.OwnedResourceIntentInvalid,
                        AppendDetail(ownedResult.Error.Message, ownedResult.Error.Detail),
                        "/ownedResources",
                        true),
                },
                false);
        }

        IReadOnlyList<OwnedResourceKey> newOwnedResources = ownedResult.Value;
        for (int index = 0; index < newOwnedResources.Count; index++)
        {
            Result<Unit> canAdd = _ownedResources.ValidateAdd(newOwnedResources[index]);
            if (!canAdd.IsSuccess)
            {
                return FailureResult(
                    instance,
                    NormalizeErrorCode(canAdd.Error.Code),
                    new[]
                    {
                        new RuleDiagnostic(
                            RuleExecutionDiagnosticCodes.OwnedResourceIntentInvalid,
                            AppendDetail(canAdd.Error.Message, canAdd.Error.Detail),
                            "/ownedResources",
                            true),
                    },
                    false);
            }
        }

        ActivationRecordOutcome activated = ComputeActivatedRecord(
            instance,
            definition,
            context,
            wakeup.Signal,
            newOwnedResources);
        if (!activated.IsSuccess)
        {
            return FailureResult(
                instance,
                activated.ErrorCode,
                new[] { activated.Diagnostic! },
                false);
        }

        RuleInstanceRecord updatedRecord = activated.Record!;
        RuleActionBatch? batch = BuildBatch(
            instance,
            definition,
            plan,
            plannedActions,
            resourceIntents,
            context,
            wakeup.Signal,
            causalDepth,
            targets.Count,
            counter.Used,
            out ErrorCode batchError,
            out RuleDiagnostic? batchDiagnostic);
        if (batch is null)
        {
            return FailureResult(
                instance,
                batchError,
                new[] { batchDiagnostic! },
                false);
        }

        RuleActionBatchValidationResult batchValidation =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, context.SimulationTick);
        if (!batchValidation.IsValid)
        {
            List<RuleDiagnostic> validationDiagnostics = new(diagnostics);
            for (int index = 0; index < batchValidation.Diagnostics.Count; index++)
            {
                validationDiagnostics.Add(batchValidation.Diagnostics[index]);
            }

            return FailureResult(
                instance,
                batchValidation.ErrorCode,
                validationDiagnostics,
                batchValidation.ErrorCode == ErrorCode.BudgetExceeded);
        }

        Result<RuleInstanceRecord> latestResult = _instances.Get(instanceId);
        if (!latestResult.IsSuccess)
        {
            return FailureResult(
                instance,
                NormalizeErrorCode(latestResult.Error.Code),
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ConcurrencyConflict,
                        AppendDetail(
                            "Reloading the rule instance before commit failed.",
                            latestResult.Error.Message),
                        "/instance",
                        true),
                },
                false);
        }

        if (latestResult.Value is null || !latestResult.Value.Equals(instance))
        {
            List<RuleDiagnostic> conflictDiagnostics = new(diagnostics);
            conflictDiagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.ConcurrencyConflict,
                "Rule instance CAS token changed before the action batch commit.",
                "/instance",
                true));
            return FailureResult(instance, ErrorCode.ConcurrencyConflict, conflictDiagnostics, false);
        }

        RuleActionBatchResult commitResult;
        try
        {
            commitResult = _committer.Commit(batch, context.SimulationTick);
        }
        catch (Exception exception)
        {
            List<RuleDiagnostic> commitExceptionDiagnostics = new(diagnostics);
            commitExceptionDiagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.CommitCoreInvariantViolation,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Action batch committer threw {exception.GetType().Name}: {exception.Message}"),
                "/commands",
                true));
            return FailureResult(
                instance,
                ErrorCode.CoreInvariantViolation,
                commitExceptionDiagnostics,
                false);
        }

        if (commitResult is null)
        {
            List<RuleDiagnostic> nullCommitDiagnostics = new(diagnostics);
            nullCommitDiagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.CommitCoreInvariantViolation,
                "Action batch committer returned a null result.",
                "/commands",
                true));
            return FailureResult(
                instance,
                ErrorCode.CoreInvariantViolation,
                nullCommitDiagnostics,
                false);
        }

        if (!commitResult.Committed)
        {
            List<RuleDiagnostic> commitDiagnostics = new(diagnostics);
            for (int index = 0; index < commitResult.Diagnostics.Count; index++)
            {
                commitDiagnostics.Add(commitResult.Diagnostics[index]);
            }

            bool hasRejectedDiagnostic = false;
            for (int index = 0; index < commitResult.CommandResults.Count; index++)
            {
                CommandResult? commandResult = commitResult.CommandResults[index];
                if (commandResult is null || commandResult.Accepted)
                {
                    continue;
                }

                hasRejectedDiagnostic = true;
                string reason = string.IsNullOrWhiteSpace(commandResult.Reason)
                    ? "Command rejected."
                    : commandResult.Reason!;
                commitDiagnostics.Add(new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.CommandRejected,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Command {commandResult.CommandId.Value.High}:{commandResult.CommandId.Value.Low} " +
                        $"was rejected with {commandResult.ErrorCode}: {reason}"),
                    "/commands",
                    true));
            }

            if (!hasRejectedDiagnostic)
            {
                commitDiagnostics.Add(new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.CommitFailed,
                    string.IsNullOrWhiteSpace(commitResult.Reason)
                        ? "Action batch commit failed."
                        : commitResult.Reason!,
                    "/commands",
                    true));
            }

            ErrorCode commitCode = NormalizeErrorCode(commitResult.ErrorCode);
            bool faultRule = commitCode is not (ErrorCode.ConcurrencyConflict or ErrorCode.CoreInvariantViolation);
            return FailureResult(instance, commitCode, commitDiagnostics, faultRule);
        }

        if (commitResult.EventCount > definition.Budget.MaxEvents)
        {
            List<RuleDiagnostic> eventBudgetDiagnostics = new(diagnostics);
            eventBudgetDiagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.EventBudgetExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Committed event count {commitResult.EventCount} exceeds rule event budget " +
                    $"{definition.Budget.MaxEvents}."),
                "/commands",
                true));
            return FailureResult(instance, ErrorCode.BudgetExceeded, eventBudgetDiagnostics, true);
        }

        Result<Unit> instanceUpdate = _instances.Update(instance, updatedRecord);
        if (!instanceUpdate.IsSuccess)
        {
            ErrorCode updateCode = NormalizeErrorCode(instanceUpdate.Error.Code);
            List<RuleDiagnostic> updateDiagnostics = new(diagnostics);
            updateDiagnostics.Add(new RuleDiagnostic(
                updateCode == ErrorCode.ConcurrencyConflict
                    ? RuleExecutionDiagnosticCodes.ConcurrencyConflict
                    : RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                AppendDetail(
                    "Rule instance compare-and-update failed after the action batch commit.",
                    instanceUpdate.Error.Message),
                "/instance",
                true));
            return FailureResult(instance, updateCode, updateDiagnostics, false);
        }

        Result<Unit> registerResources = _ownedResources.RegisterOwnedResources(updatedRecord);
        if (!registerResources.IsSuccess)
        {
            List<RuleDiagnostic> resourceDiagnostics = new(diagnostics);
            resourceDiagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.OwnedResourceIntentInvalid,
                AppendDetail(
                    "Rule instance was updated but owned-resource registration failed.",
                    registerResources.Error.Message),
                "/ownedResources",
                true));
            return new RuleEvaluationResult(
                false,
                Array.AsReadOnly(Array.Empty<ICommand>()),
                Array.AsReadOnly(resourceDiagnostics.ToArray()),
                ErrorCode.CoreInvariantViolation);
        }

        for (int index = 0; index < resourceIntents.Count; index++)
        {
            OwnedResourceIntent intent = resourceIntents[index];
            if (intent.Operation == OwnedResourceOperation.Remove)
            {
                Result<Unit> remove = _ownedResources.Remove(intent.Key);
                if (!remove.IsSuccess)
                {
                    List<RuleDiagnostic> removeDiagnostics = new(diagnostics);
                    removeDiagnostics.Add(new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.OwnedResourceIntentInvalid,
                        AppendDetail(
                            "Rule instance was updated but owned-resource removal failed.",
                            remove.Error.Message),
                        "/ownedResources",
                        true));
                    return new RuleEvaluationResult(
                        false,
                        Array.AsReadOnly(Array.Empty<ICommand>()),
                        Array.AsReadOnly(removeDiagnostics.ToArray()),
                        ErrorCode.CoreInvariantViolation);
                }
            }
        }

        return new RuleEvaluationResult(
            true,
            batch.Commands,
            Array.AsReadOnly(diagnostics.ToArray()),
            ErrorCode.None);
    }

    private ConditionResult EvaluateCondition(
        ConditionNode? node,
        string pointer,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        InstructionCounter counter)
    {
        if (node is null)
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionNodeNull,
                "Rule condition node is null.",
                pointer);
        }

        if (!counter.TryConsume())
        {
            return ConditionResult.Failure(
                ErrorCode.BudgetExceeded,
                RuleExecutionDiagnosticCodes.InstructionBudgetExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rule instruction budget of {counter.Cap} was exhausted while evaluating the condition."),
                pointer);
        }

        switch (node)
        {
            case BooleanConstantNode booleanConstant:
                return ConditionResult.FromValue(new BooleanRuleValue(booleanConstant.Value));
            case Int64ConstantNode int64Constant:
                return ConditionResult.FromValue(new Int64RuleValue(int64Constant.Value));
            case Fixed64ConstantNode fixed64Constant:
                return ConditionResult.FromValue(new Fixed64RuleValue(fixed64Constant.Value));
            case StringIdConstantNode stringConstant:
                if (string.IsNullOrWhiteSpace(stringConstant.Value))
                {
                    return ConditionResult.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                        "Rule string identifier constant is empty.",
                        pointer);
                }

                return ConditionResult.FromValue(new StringIdRuleValue(stringConstant.Value));
            case ObjectRefConstantNode objectConstant:
                if (!IsValidObjectRef(objectConstant.Value))
                {
                    return ConditionResult.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                        "Rule object reference constant is not a complete ObjectRef.",
                        pointer);
                }

                if (objectConstant.Value.World != context.WorldId)
                {
                    return ConditionResult.Failure(
                        ErrorCode.WrongWorld,
                        RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch,
                        "Rule object reference constant belongs to a different world.",
                        pointer);
                }

                return ConditionResult.FromValue(new ObjectRefRuleValue(objectConstant.Value));
            case EnumIdConstantNode enumConstant:
                if (string.IsNullOrWhiteSpace(enumConstant.EnumNamespace) ||
                    string.IsNullOrWhiteSpace(enumConstant.Value))
                {
                    return ConditionResult.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                        "Rule enum identifier constant requires a namespace and value.",
                        pointer);
                }

                return ConditionResult.FromValue(
                    new EnumIdRuleValue(enumConstant.EnumNamespace, enumConstant.Value));
            case LogicalNode logical:
                return EvaluateLogical(logical, pointer, scope, wakeup, context, counter);
            case CompareNode compare:
                return EvaluateCompare(compare, pointer, scope, wakeup, context, counter);
            case AttributeReadNode attributeRead:
                {
                    if (attributeRead.Binding is null || string.IsNullOrWhiteSpace(attributeRead.AttributeId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Attribute read node has a missing binding or attribute identifier.",
                            pointer);
                    }

                    ObjectRefResolution resolved = ResolveObjectBinding(
                        attributeRead.Binding,
                        pointer,
                        scope,
                        wakeup,
                        context);
                    if (!resolved.IsSuccess)
                    {
                        return ConditionResult.FromResolutionFailure(resolved);
                    }

                    Result<Fixed64> value = context.Query.ReadAttribute(
                        resolved.Value!.Value,
                        attributeRead.AttributeId);
                    if (!value.IsSuccess)
                    {
                        return ConditionResult.Failure(
                            NormalizeErrorCode(value.Error.Code),
                            RuleExecutionDiagnosticCodes.ConditionAttributeQueryFailed,
                            AppendDetail(value.Error.Message, value.Error.Detail),
                            pointer);
                    }

                    return ConditionResult.FromValue(new Fixed64RuleValue(value.Value));
                }

            case TagCheckNode tagCheck:
                {
                    if (tagCheck.Binding is null || string.IsNullOrWhiteSpace(tagCheck.TagId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Tag check node has a missing binding or tag identifier.",
                            pointer);
                    }

                    ObjectRefResolution resolved = ResolveObjectBinding(
                        tagCheck.Binding,
                        pointer,
                        scope,
                        wakeup,
                        context);
                    if (!resolved.IsSuccess)
                    {
                        return ConditionResult.FromResolutionFailure(resolved);
                    }

                    Result<bool> value = context.Query.HasTag(resolved.Value!.Value, tagCheck.TagId);
                    if (!value.IsSuccess)
                    {
                        return ConditionResult.Failure(
                            NormalizeErrorCode(value.Error.Code),
                            RuleExecutionDiagnosticCodes.ConditionTagQueryFailed,
                            AppendDetail(value.Error.Message, value.Error.Detail),
                            pointer);
                    }

                    return ConditionResult.FromValue(new BooleanRuleValue(value.Value));
                }

            case FieldReadNode fieldRead:
                {
                    if (fieldRead.Binding is null || string.IsNullOrWhiteSpace(fieldRead.FieldId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Field read node has a missing binding or field identifier.",
                            pointer);
                    }

                    ObjectRefResolution resolved = ResolveSpatialBinding(
                        fieldRead.Binding,
                        pointer,
                        scope,
                        wakeup,
                        context);
                    if (!resolved.IsSuccess)
                    {
                        return ConditionResult.FromResolutionFailure(resolved);
                    }

                    Result<Fixed64> value = context.Query.ReadField(
                        resolved.Value!.Value,
                        fieldRead.FieldId);
                    if (!value.IsSuccess)
                    {
                        return ConditionResult.Failure(
                            NormalizeErrorCode(value.Error.Code),
                            RuleExecutionDiagnosticCodes.ConditionFieldQueryFailed,
                            AppendDetail(value.Error.Message, value.Error.Detail),
                            pointer);
                    }

                    return ConditionResult.FromValue(new Fixed64RuleValue(value.Value));
                }

            case RelationCountNode relationCount:
                {
                    if (relationCount.Binding is null ||
                        string.IsNullOrWhiteSpace(relationCount.RelationTypeId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Relation count node has a missing binding or relation type identifier.",
                            pointer);
                    }

                    ObjectRefResolution resolved = ResolveObjectBinding(
                        relationCount.Binding,
                        pointer,
                        scope,
                        wakeup,
                        context);
                    if (!resolved.IsSuccess)
                    {
                        return ConditionResult.FromResolutionFailure(resolved);
                    }

                    Result<long> value = context.Query.ReadRelationCount(
                        resolved.Value!.Value,
                        relationCount.RelationTypeId);
                    if (!value.IsSuccess)
                    {
                        return ConditionResult.Failure(
                            NormalizeErrorCode(value.Error.Code),
                            RuleExecutionDiagnosticCodes.ConditionRelationQueryFailed,
                            AppendDetail(value.Error.Message, value.Error.Detail),
                            pointer);
                    }

                    return ConditionResult.FromValue(new Int64RuleValue(value.Value));
                }

            case TriggerPayloadFieldNode triggerField:
                return EvaluateTriggerPayloadField(triggerField, pointer, wakeup, context);
            default:
                return ConditionResult.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionUnknownNode,
                    "Rule condition node type is unknown.",
                    pointer);
        }
    }

    private ConditionResult EvaluateLogical(
        LogicalNode logical,
        string pointer,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        InstructionCounter counter)
    {
        if (logical.Op is not (ConditionOp.And or ConditionOp.Or or ConditionOp.Not))
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionInvalidLogical,
                "Logical node operator must be And, Or, or Not.",
                pointer);
        }

        IReadOnlyList<ConditionNode>? children = logical.Children;
        if (children is null || children.Count == 0)
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionInvalidLogical,
                "Logical node requires a non-empty child list.",
                pointer);
        }

        if (logical.Op == ConditionOp.Not && children.Count != 1)
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionInvalidLogical,
                "Logical Not node requires exactly one child.",
                pointer);
        }

        if (logical.Op == ConditionOp.And)
        {
            for (int index = 0; index < children.Count; index++)
            {
                string childPointer = pointer + "/children/" +
                    index.ToString(CultureInfo.InvariantCulture);
                ConditionResult child = EvaluateCondition(
                    children[index],
                    childPointer,
                    scope,
                    wakeup,
                    context,
                    counter);
                if (!child.Success)
                {
                    return child;
                }

                if (child.Value is not BooleanRuleValue booleanChild)
                {
                    return ConditionResult.Failure(
                        ErrorCode.SchemaMismatch,
                        RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                        "Logical And child did not evaluate to a Boolean rule value.",
                        childPointer);
                }

                if (!booleanChild.Value)
                {
                    return ConditionResult.FromValue(new BooleanRuleValue(false));
                }
            }

            return ConditionResult.FromValue(new BooleanRuleValue(true));
        }

        if (logical.Op == ConditionOp.Or)
        {
            for (int index = 0; index < children.Count; index++)
            {
                string childPointer = pointer + "/children/" +
                    index.ToString(CultureInfo.InvariantCulture);
                ConditionResult child = EvaluateCondition(
                    children[index],
                    childPointer,
                    scope,
                    wakeup,
                    context,
                    counter);
                if (!child.Success)
                {
                    return child;
                }

                if (child.Value is not BooleanRuleValue booleanChild)
                {
                    return ConditionResult.Failure(
                        ErrorCode.SchemaMismatch,
                        RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                        "Logical Or child did not evaluate to a Boolean rule value.",
                        childPointer);
                }

                if (booleanChild.Value)
                {
                    return ConditionResult.FromValue(new BooleanRuleValue(true));
                }
            }

            return ConditionResult.FromValue(new BooleanRuleValue(false));
        }

        string notPointer = pointer + "/children/0";
        ConditionResult notChild = EvaluateCondition(
            children[0],
            notPointer,
            scope,
            wakeup,
            context,
            counter);
        if (!notChild.Success)
        {
            return notChild;
        }

        if (notChild.Value is not BooleanRuleValue booleanNotChild)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                "Logical Not child did not evaluate to a Boolean rule value.",
                notPointer);
        }

        return ConditionResult.FromValue(new BooleanRuleValue(!booleanNotChild.Value));
    }

    private ConditionResult EvaluateCompare(
        CompareNode compare,
        string pointer,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        InstructionCounter counter)
    {
        if (!IsDefinedComparisonOperator(compare.Operator))
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionCompareInvalidOperator,
                "Comparison operator is not defined.",
                pointer);
        }

        ConditionResult leftResult = EvaluateCondition(
            compare.Left,
            pointer + "/left",
            scope,
            wakeup,
            context,
            counter);
        if (!leftResult.Success)
        {
            return leftResult;
        }

        ConditionResult rightResult = EvaluateCondition(
            compare.Right,
            pointer + "/right",
            scope,
            wakeup,
            context,
            counter);
        if (!rightResult.Success)
        {
            return rightResult;
        }

        RuleValue left = leftResult.Value!;
        RuleValue right = rightResult.Value!;
        if (left.Type != right.Type)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionCompareTypeMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Comparison operand types do not match: left {left.Type}, right {right.Type}."),
                pointer);
        }

        if (left is ObjectRefRuleValue leftObject && right is ObjectRefRuleValue rightObject)
        {
            if (!IsValidObjectRef(leftObject.Value) || !IsValidObjectRef(rightObject.Value))
            {
                return ConditionResult.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                    "Comparison object reference operand is not a complete ObjectRef.",
                    pointer);
            }

            if (leftObject.Value.World != context.WorldId ||
                rightObject.Value.World != context.WorldId)
            {
                return ConditionResult.Failure(
                    ErrorCode.WrongWorld,
                    RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch,
                    "Comparison object reference operand belongs to a different world.",
                    pointer);
            }
        }

        if (compare.Operator is ComparisonOperator.Equal or ComparisonOperator.NotEqual)
        {
            Result<bool> equality = RuleValueComparer.AreEqual(left, right);
            if (!equality.IsSuccess)
            {
                return ConditionResult.Failure(
                    NormalizeErrorCode(equality.Error.Code),
                    RuleExecutionDiagnosticCodes.ConditionCompareTypeMismatch,
                    AppendDetail(equality.Error.Message, equality.Error.Detail),
                    pointer);
            }

            bool equalResult = compare.Operator == ComparisonOperator.Equal
                ? equality.Value
                : !equality.Value;
            return ConditionResult.FromValue(new BooleanRuleValue(equalResult));
        }

        int comparison;
        switch (left)
        {
            case Int64RuleValue leftInt64 when right is Int64RuleValue rightInt64:
                comparison = leftInt64.Value.CompareTo(rightInt64.Value);
                break;
            case Fixed64RuleValue leftFixed when right is Fixed64RuleValue rightFixed:
                comparison = leftFixed.Value.Raw.CompareTo(rightFixed.Value.Raw);
                break;
            case StringIdRuleValue leftString when right is StringIdRuleValue rightString:
                comparison = string.CompareOrdinal(leftString.Value, rightString.Value);
                break;
            case EnumIdRuleValue leftEnum when right is EnumIdRuleValue rightEnum:
                {
                    Result<int> enumComparison = RuleValueComparer.CompareEnumId(leftEnum, rightEnum);
                    if (!enumComparison.IsSuccess)
                    {
                        return ConditionResult.Failure(
                            NormalizeErrorCode(enumComparison.Error.Code),
                            RuleExecutionDiagnosticCodes.ConditionCompareTypeMismatch,
                            AppendDetail(enumComparison.Error.Message, enumComparison.Error.Detail),
                            pointer);
                    }

                    comparison = enumComparison.Value;
                    break;
                }

            default:
                return ConditionResult.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionCompareOperatorUnsupported,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Comparison operator {compare.Operator} is not supported for type {left.Type}."),
                    pointer);
        }

        bool ordered = compare.Operator switch
        {
            ComparisonOperator.LessThan => comparison < 0,
            ComparisonOperator.LessOrEqual => comparison <= 0,
            ComparisonOperator.GreaterThan => comparison > 0,
            ComparisonOperator.GreaterOrEqual => comparison >= 0,
            _ => false,
        };
        return ConditionResult.FromValue(new BooleanRuleValue(ordered));
    }

    private ConditionResult EvaluateTriggerPayloadField(
        TriggerPayloadFieldNode node,
        string pointer,
        RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        if (node.ResultType != node.ExpectedType)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldSchemaMismatch,
                "Trigger payload field node result type does not match its expected type.",
                pointer);
        }

        Result<TriggerPayloadFieldDefinition> fieldValidation =
            TriggerPayloadFieldValidator.ValidateRead(
                _triggerSchemas,
                wakeup.Signal,
                node.PayloadSchema,
                node.PayloadSchemaVersion,
                node.NamespacedFieldId,
                node.ExpectedType);
        if (!fieldValidation.IsSuccess)
        {
            ErrorCode errorCode = NormalizeErrorCode(fieldValidation.Error.Code);
            string diagnosticCode = fieldValidation.Error.Code switch
            {
                ErrorCode.SchemaMismatch => RuleExecutionDiagnosticCodes.ConditionTriggerFieldSchemaMismatch,
                ErrorCode.NotFound => RuleExecutionDiagnosticCodes.ConditionTriggerFieldNotFound,
                _ => RuleExecutionDiagnosticCodes.ConditionTriggerFieldInvalid,
            };
            return ConditionResult.Failure(
                errorCode,
                diagnosticCode,
                AppendDetail(fieldValidation.Error.Message, fieldValidation.Error.Detail),
                pointer);
        }

        Result<RuleValue> read = context.Query.ReadTriggerField(
            wakeup.Signal,
            node.PayloadSchema,
            node.PayloadSchemaVersion,
            node.NamespacedFieldId,
            node.ExpectedType);
        if (!read.IsSuccess)
        {
            return ConditionResult.Failure(
                NormalizeErrorCode(read.Error.Code),
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldReadFailed,
                AppendDetail(read.Error.Message, read.Error.Detail),
                pointer);
        }

        Result<RuleValue> decoded = TriggerPayloadFieldValidator.ValidateDecodedValue(
            fieldValidation.Value,
            read.Value);
        if (!decoded.IsSuccess)
        {
            ErrorCode errorCode = NormalizeErrorCode(decoded.Error.Code);
            string diagnosticCode = errorCode == ErrorCode.SchemaMismatch
                ? RuleExecutionDiagnosticCodes.ConditionTriggerFieldTypeMismatch
                : RuleExecutionDiagnosticCodes.ConditionTriggerFieldInvalid;
            return ConditionResult.Failure(
                errorCode,
                diagnosticCode,
                AppendDetail(decoded.Error.Message, decoded.Error.Detail),
                pointer);
        }

        if (decoded.Value.Type != node.ExpectedType)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldTypeMismatch,
                "Trigger payload field decoded type does not match the expected type.",
                pointer);
        }

        return ConditionResult.FromValue(decoded.Value);
    }

    private ObjectRefResolution ResolveObjectBinding(
        ObjectBinding binding,
        string pointer,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        switch (binding.Kind)
        {
            case ObjectBindingKind.ScopeAnchor:
                if (scope.Anchor is not { } anchor)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Rule scope anchor is not present for condition evaluation.",
                        pointer);
                }

                return ValidateConditionObjectRef(anchor, pointer, context);
            case ObjectBindingKind.EventSource:
            case ObjectBindingKind.EventTarget:
                if (wakeup.Signal.Subject is not { } subject)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Trigger signal subject is not present for condition evaluation.",
                        pointer);
                }

                return ValidateConditionObjectRef(subject, pointer, context);
            case ObjectBindingKind.Explicit:
                if (binding.ExplicitReference is not { } explicitReference)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Explicit object binding has no explicit reference.",
                        pointer);
                }

                return ValidateConditionObjectRef(explicitReference, pointer, context);
            default:
                return ObjectRefResolution.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                    "Object binding kind is not defined.",
                    pointer);
        }
    }

    private ObjectRefResolution ResolveSpatialBinding(
        SpatialBinding binding,
        string pointer,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        switch (binding.Kind)
        {
            case SpatialBindingKind.ScopeAnchor:
                if (scope.Anchor is not { } anchor)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Rule scope anchor is not present for condition evaluation.",
                        pointer);
                }

                return ValidateConditionObjectRef(anchor, pointer, context);
            case SpatialBindingKind.EventSubject:
                if (wakeup.Signal.Subject is not { } subject)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Trigger signal subject is not present for condition evaluation.",
                        pointer);
                }

                return ValidateConditionObjectRef(subject, pointer, context);
            case SpatialBindingKind.Explicit:
                if (binding.ExplicitReference is not { } explicitReference)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Explicit spatial binding has no explicit reference.",
                        pointer);
                }

                return ValidateConditionObjectRef(explicitReference, pointer, context);
            default:
                return ObjectRefResolution.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                    "Spatial binding kind is not defined.",
                    pointer);
        }
    }

    private static ObjectRefResolution ValidateConditionObjectRef(
        ObjectRef reference,
        string pointer,
        in RuleEvaluationContext context)
    {
        if (!IsValidObjectRef(reference))
        {
            return ObjectRefResolution.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                "Object binding reference is not a complete ObjectRef.",
                pointer);
        }

        if (reference.World != context.WorldId)
        {
            return ObjectRefResolution.Failure(
                ErrorCode.WrongWorld,
                RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch,
                "Object binding reference belongs to a different world.",
                pointer);
        }

        return ObjectRefResolution.Success(reference);
    }

    private TimeResolution ResolveTime(
        TimeDomainId domain,
        in RuleEvaluationContext context,
        TriggerSignal signal)
    {
        if (signal.Time is { } signalTime && signalTime.Domain == domain)
        {
            return TimeResolution.Success(signalTime);
        }

        if (_timeProvider is null)
        {
            return TimeResolution.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.TimeDomainUnavailable,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"No trigger signal time matches time domain '{domain.Value}' and no time provider is configured."));
        }

        Result<TimePoint> provided = _timeProvider.GetTime(domain, context.SimulationTick);
        if (!provided.IsSuccess)
        {
            return TimeResolution.Failure(
                NormalizeErrorCode(provided.Error.Code),
                RuleExecutionDiagnosticCodes.TimeProviderFailed,
                AppendDetail(provided.Error.Message, provided.Error.Detail));
        }

        if (provided.Value.Domain != domain)
        {
            return TimeResolution.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.TimeProviderFailed,
                "Time provider returned a time point for a different domain.");
        }

        return TimeResolution.Success(provided.Value);
    }

    private static Result<Unit> MatchTrigger(RuleDefinition definition, TriggerSignal signal)
    {
        IReadOnlyList<TriggerPlan>? triggers = definition.Triggers;
        if (triggers is null || triggers.Count == 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.TriggerPlanMissing));
        }

        for (int index = 0; index < triggers.Count; index++)
        {
            TriggerPlan? trigger = triggers[index];
            if (trigger is null)
            {
                continue;
            }

            if (trigger.Kind == signal.Kind &&
                trigger.Schema == signal.PayloadSchema &&
                trigger.SchemaVersion == signal.PayloadSchemaVersion)
            {
                return Result<Unit>.Success(Unit.Value);
            }
        }

        return Result<Unit>.Failure(new GsrError(
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.TriggerSignalMismatch,
            $"Signal={signal.Kind.Value}/{signal.PayloadSchema.Value}@{signal.PayloadSchemaVersion}."));
    }

    private static RuleEvaluationResult InactiveStateFailure(RuleInstanceState state)
    {
        (string code, string message) = state switch
        {
            RuleInstanceState.Suspended => (
                RuleExecutionDiagnosticCodes.InstanceSuspended,
                "Rule instance is suspended and cannot be evaluated."),
            RuleInstanceState.Completed => (
                RuleExecutionDiagnosticCodes.InstanceCompleted,
                "Rule instance is completed and cannot be evaluated."),
            RuleInstanceState.Expired => (
                RuleExecutionDiagnosticCodes.InstanceExpired,
                "Rule instance is expired and cannot be evaluated."),
            RuleInstanceState.Faulted => (
                RuleExecutionDiagnosticCodes.InstanceFaulted,
                "Rule instance is faulted and cannot be evaluated."),
            RuleInstanceState.Retiring => (
                RuleExecutionDiagnosticCodes.InstanceRetiring,
                "Rule instance is retiring and cannot be evaluated."),
            RuleInstanceState.Removed => (
                RuleExecutionDiagnosticCodes.InstanceRemoved,
                "Rule instance is removed and cannot be evaluated."),
            _ => (
                RuleExecutionDiagnosticCodes.InstanceNotActive,
                "Rule instance is not active and cannot be evaluated."),
        };

        return new RuleEvaluationResult(
            false,
            Array.AsReadOnly(Array.Empty<ICommand>()),
            Array.AsReadOnly(new[]
            {
                new RuleDiagnostic(code, message, "/instance/state", true),
            }),
            ErrorCode.InvalidState);
    }

    private RuleEvaluationResult HandleWhileConditionTrueFalse(
        RuleInstanceRecord instance,
        in RuleEvaluationContext context,
        IReadOnlyList<RuleDiagnostic> warnings)
    {
        Result<IReadOnlyList<OwnedResourceKey>> ownedResult = _ownedResources.GetOwned(instance.InstanceId);
        if (!ownedResult.IsSuccess)
        {
            List<RuleDiagnostic> diagnostics = new(warnings);
            diagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.OwnedResourceCleanupFailed,
                AppendDetail(ownedResult.Error.Message, ownedResult.Error.Detail),
                "/ownedResources",
                true));
            return FailureResult(instance, ownedResult.Error.Code, diagnostics, false);
        }

        if (instance.OwnedResources.Count == 0 && ownedResult.Value.Count == 0)
        {
            List<RuleDiagnostic> skipDiagnostics = new(warnings);
            skipDiagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.ConditionFalse,
                "Rule condition evaluated to false; no actions were planned.",
                "/condition",
                false));
            return Skip(skipDiagnostics);
        }

        if (ownedResult.Value.Count == 0 && instance.OwnedResources.Count > 0)
        {
            Result<Unit> registration = _ownedResources.RegisterOwnedResources(instance);
            if (!registration.IsSuccess)
            {
                List<RuleDiagnostic> diagnostics = new(warnings);
                diagnostics.Add(new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.OwnedResourceCleanupFailed,
                    AppendDetail(registration.Error.Message, registration.Error.Detail),
                    "/ownedResources",
                    true));
                return FailureResult(
                    instance,
                    NormalizeErrorCode(registration.Error.Code),
                    diagnostics,
                    true);
            }
        }

        Result<OwnedResourceRetirement> retire = _ownedResources.Retire(
            instance.InstanceId,
            OwnedStateRemovalPolicy.RemoveOwnedState);
        if (!retire.IsSuccess)
        {
            List<RuleDiagnostic> diagnostics = new(warnings);
            RuleInstanceRecord current = instance;
            Result<IReadOnlyList<OwnedResourceKey>> remainingResult =
                _ownedResources.GetOwned(instance.InstanceId);
            if (remainingResult.IsSuccess &&
                !ResourcesEqual(instance.OwnedResources, remainingResult.Value))
            {
                RuleInstanceRecord updated = instance with
                {
                    OwnedResources = remainingResult.Value,
                };
                Result<Unit> update = _instances.Update(instance, updated);
                if (!update.IsSuccess)
                {
                    diagnostics.Add(new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.OwnedResourceCleanupFailed,
                        AppendDetail(
                            "Owned resource cleanup failed and remaining resource persistence failed.",
                            update.Error.Message),
                        "/instance",
                        true));
                    return FailureResult(
                        instance,
                        NormalizeErrorCode(update.Error.Code),
                        diagnostics,
                        false);
                }

                current = updated;
            }

            diagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.OwnedResourceCleanupFailed,
                AppendDetail(retire.Error.Message, retire.Error.Detail),
                "/ownedResources",
                true));
            return FailureResult(current, retire.Error.Code, diagnostics, true);
        }

        RuleInstanceRecord cleanedRecord = instance with
        {
            OwnedResources = retire.Value.RemainingResources,
            StackCount = 0,
            LastEvaluatedTick = context.SimulationTick,
        };
        Result<Unit> cleanedUpdate = _instances.Update(instance, cleanedRecord);
        if (!cleanedUpdate.IsSuccess)
        {
            List<RuleDiagnostic> diagnostics = new(warnings);
            ErrorCode updateCode = NormalizeErrorCode(cleanedUpdate.Error.Code);
            diagnostics.Add(new RuleDiagnostic(
                updateCode == ErrorCode.ConcurrencyConflict
                    ? RuleExecutionDiagnosticCodes.ConcurrencyConflict
                    : RuleExecutionDiagnosticCodes.OwnedResourceCleanupFailed,
                AppendDetail(
                    "Failed to persist cleaned rule instance after WhileConditionTrue condition became false.",
                    cleanedUpdate.Error.Message),
                "/instance",
                true));
            return FailureResult(instance, updateCode, diagnostics, false);
        }

        List<RuleDiagnostic> finalDiagnostics = new(warnings);
        finalDiagnostics.Add(new RuleDiagnostic(
            RuleExecutionDiagnosticCodes.ConditionFalse,
            "Rule condition evaluated to false; owned state was cleaned.",
            "/condition",
            false));
        return Skip(finalDiagnostics);
    }

    private static Result<IReadOnlyList<OwnedResourceIntent>> BuildSubscriptionResourceIntents(
        RuleDefinition definition,
        RuleInstanceRecord instance)
    {
        IReadOnlyList<TriggerPlan>? triggers = definition.Triggers;
        if (triggers is null)
        {
            return Result<IReadOnlyList<OwnedResourceIntent>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule definition trigger list is null."));
        }

        HashSet<OwnedResourceKey> existing = new();
        for (int index = 0; index < instance.OwnedResources.Count; index++)
        {
            existing.Add(instance.OwnedResources[index]);
        }

        List<OwnedResourceIntent> intents = new();
        for (int ordinal = 0; ordinal < triggers.Count; ordinal++)
        {
            TriggerPlan? trigger = triggers[ordinal];
            if (trigger is null)
            {
                return Result<IReadOnlyList<OwnedResourceIntent>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Rule definition trigger plan is null.",
                    "Ordinal=" + ordinal.ToString(CultureInfo.InvariantCulture) + "."));
            }

            Result<string> stableKey = RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(ordinal, trigger);
            if (!stableKey.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceIntent>>.Failure(stableKey.Error);
            }

            Result<OwnedResourceKey> resourceKey =
                RuleOwnedResourceKeys.CreateSubscriptionKey(instance.InstanceId, stableKey.Value);
            if (!resourceKey.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceIntent>>.Failure(resourceKey.Error);
            }

            if (existing.Add(resourceKey.Value))
            {
                intents.Add(new OwnedResourceIntent(OwnedResourceOperation.Add, resourceKey.Value));
            }
        }

        return Result<IReadOnlyList<OwnedResourceIntent>>.Success(Array.AsReadOnly(intents.ToArray()));
    }

    private static Result<IReadOnlyList<OwnedResourceKey>> ApplyResourceIntents(
        RuleInstanceRecord instance,
        IReadOnlyList<OwnedResourceIntent> intents)
    {
        Result<IReadOnlyList<OwnedResourceKey>> sorted =
            RuleOwnedResourceKeys.Sort(instance.OwnedResources);
        if (!sorted.IsSuccess)
        {
            return sorted;
        }

        IReadOnlyList<OwnedResourceKey> current = sorted.Value;
        for (int index = 0; index < intents.Count; index++)
        {
            OwnedResourceIntent? intent = intents[index];
            if (intent is null || intent.Key.OwnerInstanceId != instance.InstanceId)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.OwnershipConflict,
                    "Owned resource intent key does not belong to the rule instance.",
                    "Index=" + index.ToString(CultureInfo.InvariantCulture) + "."));
            }

            switch (intent.Operation)
            {
                case OwnedResourceOperation.Add:
                    {
                        Result<IReadOnlyList<OwnedResourceKey>> added =
                            RuleOwnedResourceKeys.Add(current, intent.Key);
                        if (!added.IsSuccess)
                        {
                            return added;
                        }

                        current = added.Value;
                        break;
                    }

                case OwnedResourceOperation.Remove:
                    {
                        Result<IReadOnlyList<OwnedResourceKey>> removed =
                            RuleOwnedResourceKeys.Remove(current, intent.Key);
                        if (!removed.IsSuccess)
                        {
                            return removed;
                        }

                        current = removed.Value;
                        break;
                    }

                default:
                    return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Owned resource intent operation is not supported during rule activation.",
                        "Index=" + index.ToString(CultureInfo.InvariantCulture) + "."));
            }
        }

        return Result<IReadOnlyList<OwnedResourceKey>>.Success(current);
    }

    private ActivationRecordOutcome ComputeActivatedRecord(
        RuleInstanceRecord instance,
        RuleDefinition definition,
        in RuleEvaluationContext context,
        TriggerSignal signal,
        IReadOnlyList<OwnedResourceKey> ownedResources)
    {
        RuleLifecyclePolicy lifecycle = definition.Lifecycle;
        if (lifecycle is null)
        {
            return ActivationRecordOutcome.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                "Rule lifecycle policy is null.",
                "/lifecycle");
        }

        TimePoint? refreshedPoint = null;
        if (lifecycle.Duration is { } duration)
        {
            if (string.IsNullOrWhiteSpace(duration.Domain.Value) || duration.Units < 0)
            {
                return ActivationRecordOutcome.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                    "Rule lifecycle duration is invalid.",
                    "/lifecycle/duration");
            }

            TimeResolution now = ResolveTime(duration.Domain, context, signal);
            if (!now.IsSuccess)
            {
                return ActivationRecordOutcome.Failure(
                    now.ErrorCode,
                    now.DiagnosticCode!,
                    now.Message!,
                    "/lifecycle/duration");
            }

            if (now.Time.Units > long.MaxValue - duration.Units)
            {
                return ActivationRecordOutcome.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.DurationOverflow,
                    "Rule lifecycle duration arithmetic overflowed.",
                    "/lifecycle/duration");
            }

            refreshedPoint = new TimePoint(duration.Domain, now.Time.Units + duration.Units);
        }

        if (instance.ActivationCount == long.MaxValue)
        {
            return ActivationRecordOutcome.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActivationCountOverflow,
                "Rule instance activation count overflowed.",
                "/instance/activationCount");
        }

        TimePoint? expiresAt = instance.ExpiresAt;
        TimePoint? nextDueTime = instance.NextDueTime;
        TimePoint? cooldownUntil = instance.CooldownUntil;
        int stackCount = instance.StackCount;
        switch (lifecycle.RefreshPolicy)
        {
            case RuleRefreshPolicy.KeepExisting:
                if (instance.StackCount <= 0)
                {
                    stackCount = 1;
                    if (refreshedPoint is not null)
                    {
                        expiresAt = refreshedPoint;
                        nextDueTime = refreshedPoint;
                        cooldownUntil = refreshedPoint;
                    }
                }

                break;
            case RuleRefreshPolicy.RefreshDuration:
                stackCount = Math.Max(1, instance.StackCount);
                if (refreshedPoint is not null)
                {
                    expiresAt = refreshedPoint;
                    nextDueTime = refreshedPoint;
                    cooldownUntil = refreshedPoint;
                }

                break;
            case RuleRefreshPolicy.ReplaceExisting:
                stackCount = 1;
                if (refreshedPoint is not null)
                {
                    expiresAt = refreshedPoint;
                    nextDueTime = refreshedPoint;
                    cooldownUntil = refreshedPoint;
                }
                else
                {
                    expiresAt = null;
                    nextDueTime = null;
                    cooldownUntil = null;
                }

                break;
            case RuleRefreshPolicy.StackCapped:
                {
                    int cap = lifecycle.MaximumActivations > 0
                        ? lifecycle.MaximumActivations
                        : int.MaxValue;
                    int incremented = instance.StackCount >= int.MaxValue
                        ? int.MaxValue
                        : instance.StackCount + 1;
                    if (incremented < 1)
                    {
                        incremented = 1;
                    }

                    stackCount = Math.Min(incremented, cap);
                    if (refreshedPoint is not null)
                    {
                        expiresAt = refreshedPoint;
                        nextDueTime = refreshedPoint;
                        cooldownUntil = refreshedPoint;
                    }

                    break;
                }

            default:
                return ActivationRecordOutcome.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                    "Rule refresh policy is not defined.",
                    "/lifecycle/refreshPolicy");
        }

        RuleInstanceState nextState = lifecycle.Mode == RuleLifecycleMode.Once
            ? RuleInstanceState.Completed
            : RuleInstanceState.Active;
        RuleInstanceRecord updated = instance with
        {
            State = nextState,
            LastEvaluatedTick = context.SimulationTick,
            ActivationCount = instance.ActivationCount + 1,
            StackCount = stackCount,
            ExpiresAt = expiresAt,
            NextDueTime = nextDueTime,
            CooldownUntil = cooldownUntil,
            OwnedResources = ownedResources,
        };
        Result<Unit> validation = RuleInstanceContractValidator.Validate(updated);
        if (!validation.IsSuccess)
        {
            return ActivationRecordOutcome.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                AppendDetail(validation.Error.Message, validation.Error.Detail),
                "/instance");
        }

        return ActivationRecordOutcome.Success(updated);
    }

    private static RuleActionBatch? BuildBatch(
        RuleInstanceRecord instance,
        RuleDefinition definition,
        CompiledRulePlan plan,
        IReadOnlyList<PlannedRuleAction> plannedActions,
        IReadOnlyList<OwnedResourceIntent> resourceIntents,
        in RuleEvaluationContext context,
        TriggerSignal signal,
        ushort causalDepth,
        int targetCount,
        int instructionUsed,
        out ErrorCode errorCode,
        out RuleDiagnostic? diagnostic)
    {
        List<ICommand> commands = new();
        List<RuleActionCommandSource> sources = new();
        for (int plannedIndex = 0; plannedIndex < plannedActions.Count; plannedIndex++)
        {
            PlannedRuleAction planned = plannedActions[plannedIndex];
            for (int commandIndex = 0; commandIndex < planned.Commands.Count; commandIndex++)
            {
                ICommand command = planned.Commands[commandIndex];
                int commandOrdinal = commands.Count;
                commands.Add(command);
                sources.Add(new RuleActionCommandSource(
                    commandOrdinal,
                    planned.ActionOrdinal,
                    planned.Kind,
                    planned.Target));
            }
        }

        Result<StableId> batchIdResult = StableIdDerivation.Derive(
            instance.InstanceId,
            "gsr.rule.action-batch",
            unchecked((ulong)instance.ActivationCount));
        if (!batchIdResult.IsSuccess)
        {
            errorCode = NormalizeErrorCode(batchIdResult.Error.Code);
            diagnostic = new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                AppendDetail(batchIdResult.Error.Message, batchIdResult.Error.Detail),
                "/batch/batchId",
                true);
            return null;
        }

        int batchOrdinal = instance.ActivationCount > int.MaxValue
            ? int.MaxValue
            : (int)instance.ActivationCount;
        string idempotencyKey = string.Create(
            CultureInfo.InvariantCulture,
            $"rule-batch:{instance.InstanceId.High:x16}:{instance.InstanceId.Low:x16}:{instance.ActivationCount}");
        RuleExecutionBudget budget = definition.Budget;
        RuleActionBatchBudget batchBudget = new(
            budget.MaxInstructions,
            budget.MaxTargets,
            budget.MaxCommands,
            budget.MaxEvents,
            budget.MaxCausalDepth,
            budget.MaxActivationsPerWindow,
            instructionUsed,
            targetCount,
            plannedActions.Count,
            commands.Count,
            resourceIntents.Count,
            causalDepth);
        RuleActionBatch batch = new(
            batchIdResult.Value,
            instance.InstanceId,
            plan.PlanHash!,
            RuleActionBatch.ComputeInstanceVersion(instance),
            context.Causality,
            signal.EventId,
            causalDepth,
            idempotencyKey,
            budget.MaxCommands,
            Array.AsReadOnly(commands.ToArray()),
            resourceIntents)
        {
            CommandSources = Array.AsReadOnly(sources.ToArray()),
            Budget = batchBudget,
            BatchOrdinal = batchOrdinal,
        };
        batch = batch with { BatchHash = RuleActionBatch.ComputeBatchHash(batch) };
        errorCode = ErrorCode.None;
        diagnostic = null;
        return batch;
    }

    private RuleEvaluationResult FailureResult(
        RuleInstanceRecord? current,
        ErrorCode errorCode,
        IReadOnlyList<RuleDiagnostic> diagnostics,
        bool faultRule)
    {
        ErrorCode normalizedCode = NormalizeErrorCode(errorCode);
        List<RuleDiagnostic> resultDiagnostics = new(diagnostics.Count);
        for (int index = 0; index < diagnostics.Count; index++)
        {
            resultDiagnostics.Add(diagnostics[index]);
        }

        if (faultRule &&
            current is not null &&
            RuleInstanceStateMachine.IsTransitionAllowed(current.State, RuleInstanceState.Faulted))
        {
            RuleInstanceRecord faulted = current with { State = RuleInstanceState.Faulted };
            Result<Unit> faultUpdate = _instances.Update(current, faulted);
            if (faultUpdate.IsSuccess)
            {
                resultDiagnostics.Add(new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.InstanceFaulted,
                    "Rule instance transitioned to Faulted after an isolated rule fault.",
                    "/state",
                    false));
            }
            else
            {
                resultDiagnostics.Add(new RuleDiagnostic(
                    RuleExecutionDiagnosticCodes.FaultStatePersistFailed,
                    AppendDetail(
                        "Failed to persist Faulted rule instance state.",
                        faultUpdate.Error.Message),
                    "/state",
                    true));
            }
        }

        return new RuleEvaluationResult(
            false,
            Array.AsReadOnly(Array.Empty<ICommand>()),
            Array.AsReadOnly(resultDiagnostics.ToArray()),
            normalizedCode);
    }

    private static RuleEvaluationResult ImmediateFailure(
        ErrorCode errorCode,
        string diagnosticCode,
        string message,
        string pointer)
    {
        return new RuleEvaluationResult(
            false,
            Array.AsReadOnly(Array.Empty<ICommand>()),
            Array.AsReadOnly(new[] { new RuleDiagnostic(diagnosticCode, message, pointer, true) }),
            NormalizeErrorCode(errorCode));
    }

    private static RuleEvaluationResult Skip(IReadOnlyList<RuleDiagnostic> diagnostics)
    {
        RuleDiagnostic[] copy = new RuleDiagnostic[diagnostics.Count];
        for (int index = 0; index < diagnostics.Count; index++)
        {
            copy[index] = diagnostics[index];
        }

        return new RuleEvaluationResult(
            false,
            Array.AsReadOnly(Array.Empty<ICommand>()),
            Array.AsReadOnly(copy),
            ErrorCode.None);
    }

    private static bool IsValidObjectRef(ObjectRef reference)
        => !reference.World.IsEmpty &&
            !string.IsNullOrWhiteSpace(reference.Kind.Value) &&
            !reference.Id.IsEmpty;

    private static bool IsDefinedComparisonOperator(ComparisonOperator value)
    {
        return value is ComparisonOperator.Equal
            or ComparisonOperator.NotEqual
            or ComparisonOperator.LessThan
            or ComparisonOperator.LessOrEqual
            or ComparisonOperator.GreaterThan
            or ComparisonOperator.GreaterOrEqual;
    }

    private static bool ResourcesEqual(
        IReadOnlyList<OwnedResourceKey> left,
        IReadOnlyList<OwnedResourceKey> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static ErrorCode NormalizeErrorCode(ErrorCode errorCode)
        => errorCode == ErrorCode.None ? ErrorCode.InternalError : errorCode;

    private static string AppendDetail(string message, string? detail)
        => string.IsNullOrWhiteSpace(detail) ? message : message + " " + detail;

    private sealed class InstructionCounter
    {
        public InstructionCounter(int cap)
        {
            Cap = cap;
        }

        public int Cap { get; }

        public int Used { get; private set; }

        public bool TryConsume()
        {
            if (Used >= Cap)
            {
                return false;
            }

            Used++;
            return true;
        }
    }

    private sealed record ConditionResult(
        bool Success,
        RuleValue? Value,
        RuleDiagnostic? Diagnostic,
        ErrorCode ErrorCode)
    {
        public static ConditionResult FromValue(RuleValue value)
            => new(true, value, null, ErrorCode.None);

        public static ConditionResult Failure(
            ErrorCode errorCode,
            string diagnosticCode,
            string message,
            string pointer)
            => new(
                false,
                null,
                new RuleDiagnostic(diagnosticCode, message, pointer, true),
                NormalizeErrorCode(errorCode));

        public static ConditionResult FromResolutionFailure(ObjectRefResolution resolution)
            => new(false, null, resolution.Diagnostic, resolution.ErrorCode);
    }

    private readonly record struct ObjectRefResolution(
        ObjectRef? Value,
        RuleDiagnostic? Diagnostic,
        ErrorCode ErrorCode)
    {
        public bool IsSuccess => Diagnostic is null && ErrorCode == ErrorCode.None;

        public static ObjectRefResolution Success(ObjectRef value)
            => new(value, null, ErrorCode.None);

        public static ObjectRefResolution Failure(
            ErrorCode errorCode,
            string diagnosticCode,
            string message,
            string pointer)
            => new(null, new RuleDiagnostic(diagnosticCode, message, pointer, true), errorCode);
    }

    private readonly record struct TimeResolution(
        TimePoint Time,
        string? DiagnosticCode,
        string? Message,
        ErrorCode ErrorCode)
    {
        public bool IsSuccess => ErrorCode == ErrorCode.None && DiagnosticCode is null;

        public static TimeResolution Success(TimePoint time)
            => new(time, null, null, ErrorCode.None);

        public static TimeResolution Failure(ErrorCode errorCode, string diagnosticCode, string message)
            => new(default, diagnosticCode, message, NormalizeErrorCode(errorCode));
    }

    private sealed record ActivationRecordOutcome(
        RuleInstanceRecord? Record,
        ErrorCode ErrorCode,
        RuleDiagnostic? Diagnostic)
    {
        public bool IsSuccess => Record is not null && ErrorCode == ErrorCode.None;

        public static ActivationRecordOutcome Success(RuleInstanceRecord record)
            => new(record, ErrorCode.None, null);

        public static ActivationRecordOutcome Failure(
            ErrorCode errorCode,
            string diagnosticCode,
            string message,
            string pointer)
            => new(
                null,
                NormalizeErrorCode(errorCode),
                new RuleDiagnostic(diagnosticCode, message, pointer, true));
    }
}
