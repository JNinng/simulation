using System.Globalization;
using System.Runtime.CompilerServices;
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

    // A DefinitionRef is hashed through three strings on every lookup. Instances usually carry bitwise copies of
    // the registered reference, so this direct-mapped cache resolves them by string object identity instead and
    // only falls back to the dictionary (and its lock) for references built from other string objects.
    private readonly PlanIdentityEntry?[] _plansByIdentity = new PlanIdentityEntry[PlanIdentityCacheSize];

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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public Result<CompiledRulePlan> Get(DefinitionRef definition)
    {
        if (string.IsNullOrWhiteSpace(definition.Id.Namespace) ||
            string.IsNullOrWhiteSpace(definition.Id.Name))
        {
            return Result<CompiledRulePlan>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule definition reference identifier is empty."));
        }

        string? contentHash = definition.ContentHash;
        int slot = contentHash is null
            ? -1
            : (int)((uint)RuntimeHelpers.GetHashCode(contentHash) & (PlanIdentityCacheSize - 1));
        PlanIdentityEntry? identityEntry = slot < 0 ? null : Volatile.Read(ref _plansByIdentity[slot]);
        if (identityEntry is not null && HasSameIdentity(identityEntry.Definition, definition))
        {
            return Result<CompiledRulePlan>.Success(identityEntry.Plan);
        }

        lock (_sync)
        {
            if (_plans.TryGetValue(definition, out CompiledRulePlan? plan))
            {
                if (slot >= 0)
                {
                    Volatile.Write(ref _plansByIdentity[slot], new PlanIdentityEntry(definition, plan));
                }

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

    private const int PlanIdentityCacheSize = 16;

    /// <summary>
    /// Reference equality of all three strings plus an equal version implies value equality of the whole
    /// reference, because <see cref="DefinitionId"/> has no other fields.
    /// </summary>
    private static bool HasSameIdentity(DefinitionRef cached, DefinitionRef requested)
    {
        return ReferenceEquals(cached.ContentHash, requested.ContentHash) &&
            ReferenceEquals(cached.Id.Namespace, requested.Id.Namespace) &&
            ReferenceEquals(cached.Id.Name, requested.Id.Name) &&
            cached.Version == requested.Version;
    }

    private sealed class PlanIdentityEntry
    {
        public PlanIdentityEntry(DefinitionRef definition, CompiledRulePlan plan)
        {
            Definition = definition;
            Plan = plan;
        }

        public DefinitionRef Definition { get; }

        public CompiledRulePlan Plan { get; }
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
    private static readonly IReadOnlyList<RuleDiagnostic> EmptyDiagnostics =
        Array.Empty<RuleDiagnostic>();

    private static readonly IReadOnlyList<ICommand> EmptyCommands =
        Array.Empty<ICommand>();

    private static readonly IReadOnlyList<OwnedResourceIntent> EmptyResourceIntents =
        Array.Empty<OwnedResourceIntent>();

    private static readonly RuleEvaluationResult ConditionFalseResult = new(
        false,
        EmptyCommands,
        Array.AsReadOnly(new[]
        {
            new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.ConditionFalse,
                "Rule condition evaluated to false; no actions were planned.",
                "/condition",
                false),
        }),
        ErrorCode.None);

    private readonly IRuleInstanceStore _instances;
    private readonly IRulePlanProvider _plans;
    private readonly ITriggerPayloadSchemaRegistry _triggerSchemas;
    private readonly TargetResolverRegistry _targetResolvers;
    private readonly OwnedResourceLedger _ownedResources;
    private readonly IRuleActionBatchCommitter _committer;
    private readonly IRuleTimeProvider? _timeProvider;
    private readonly IRuleCausalityDepthProvider? _causalityDepthProvider;
    private readonly ActionPlanner _actionPlanner;
    private readonly ConditionalWeakTable<CompiledRulePlan, RulePlanMetadata> _planMetadata = new();
    private readonly ConditionalWeakTable<TriggerPayloadFieldNode, FieldValidationCache> _fieldValidationCache = new();
    private readonly object _subscriptionKeyCacheSync = new();
    private readonly Dictionary<SubscriptionKeyCacheKey, StableId> _subscriptionKeyCache = new();
    private PlanMetadataCacheEntry? _lastPlanMetadata;
    private const int MaxSubscriptionKeyCacheEntries = 65536;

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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public RuleEvaluationResult Evaluate(
        StableId instanceId,
        in RuleWakeup wakeup,
        in RuleEvaluationContext context,
        ushort causalDepth)
    {
        return EvaluateCore(instanceId, wakeup, context, causalDepth);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
        Span<PointerSegment> pointerBuffer = stackalloc PointerSegment[256];
        ConditionPath conditionPath = new("/condition", pointerBuffer);
        ConditionResult conditionResult = EvaluateCondition(
            definition.Condition,
            ref conditionPath,
            scope,
            wakeup,
            context,
            ref counter);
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

        if (conditionResult.Value.Type != RuleValueType.Boolean)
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

        if (!conditionResult.Value.Boolean)
        {
            if (definition.Lifecycle.Mode == RuleLifecycleMode.WhileConditionTrue)
            {
                return HandleWhileConditionTrueFalse(instance, context, Array.Empty<RuleDiagnostic>());
            }

            return ConditionFalseResult;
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

        Result<TargetEvaluationResult> targetResult = definition.Targets.BindingMode == TargetBindingMode.SnapshotAtTrigger
            ? _targetResolvers.ResolveForTriggerForEvaluation(definition.Targets, scope, wakeup, context.Query)
            : _targetResolvers.ResolveForExecutionForEvaluation(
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

        TargetEvaluationResult resolution = targetResult.Value;
        IReadOnlyList<RuleDiagnostic> resolutionDiagnostics = resolution.Diagnostics;
        List<RuleDiagnostic>? diagnostics = null;
        if (resolutionDiagnostics.Count > 0)
        {
            diagnostics = new List<RuleDiagnostic>(resolutionDiagnostics.Count);
            for (int index = 0; index < resolutionDiagnostics.Count; index++)
            {
                diagnostics.Add(resolutionDiagnostics[index]);
            }
        }

        int targetCount = resolution.TargetCount;
        if (targetCount > definition.Budget.MaxTargets)
        {
            diagnostics ??= new List<RuleDiagnostic>();
            diagnostics.Add(new RuleDiagnostic(
                RuleExecutionDiagnosticCodes.TargetBudgetExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolved {targetCount} targets exceeding rule budget MaxTargets " +
                    $"{definition.Budget.MaxTargets}."),
                "/targets",
                true));
            return FailureResult(instance, ErrorCode.BudgetExceeded, diagnostics, true);
        }

        if (targetCount == 0)
        {
            diagnostics ??= new List<RuleDiagnostic>();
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

        RulePlannedAction[] plannedActions = new RulePlannedAction[targetCount * actions.Count];
        int plannedCount = 0;
        int totalCommands = 0;
        for (int targetIndex = 0; targetIndex < targetCount; targetIndex++)
        {
            ObjectRef target = resolution.GetTarget(targetIndex);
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
                    diagnostics ??= new List<RuleDiagnostic>();
                    diagnostics.Add(new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded,
                        "Planned commands exceed the rule command budget.",
                        "/actions",
                        true));
                    return FailureResult(instance, ErrorCode.BudgetExceeded, diagnostics, true);
                }

                PlanCoreOutcome outcome = _actionPlanner.PlanForEvaluation(
                    action,
                    actionOrdinal,
                    scope,
                    target,
                    wakeup,
                    context,
                    remainingCommands);
                if (outcome.Failure is not null)
                {
                    ActionPlanOutcome failure = outcome.Failure;
                    List<RuleDiagnostic> failureDiagnostics = diagnostics is null
                        ? new List<RuleDiagnostic>()
                        : new List<RuleDiagnostic>(diagnostics);
                    for (int index = 0; index < failure.Diagnostics.Count; index++)
                    {
                        failureDiagnostics.Add(failure.Diagnostics[index]);
                    }

                    return FailureResult(
                        instance,
                        failure.ErrorCode,
                        failureDiagnostics,
                        failure.RequiresRuleFault);
                }

                ICommand[] actionCommands = outcome.Commands!;
                totalCommands += actionCommands.Length;
                if (totalCommands > definition.Budget.MaxCommands)
                {
                    diagnostics ??= new List<RuleDiagnostic>();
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

                plannedActions[plannedCount++] = new RulePlannedAction(
                    actionOrdinal,
                    action.Kind,
                    target,
                    actionCommands);
            }
        }

        Result<IReadOnlyList<OwnedResourceIntent>> intentsResult =
            BuildSubscriptionResourceIntents(plan, definition, instance);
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
        Result<Unit> validateAdds = _ownedResources.ValidateAdds(
            instance.InstanceId,
            newOwnedResources);
        if (!validateAdds.IsSuccess)
        {
            return FailureResult(
                instance,
                NormalizeErrorCode(validateAdds.Error.Code),
                new[]
                {
                    new RuleDiagnostic(
                        RuleExecutionDiagnosticCodes.OwnedResourceIntentInvalid,
                        AppendDetail(validateAdds.Error.Message, validateAdds.Error.Detail),
                        "/ownedResources",
                        true),
                },
                false);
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
            plannedCount,
            resourceIntents,
            context,
            wakeup.Signal,
            causalDepth,
            targetCount,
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
            RuleActionBatchValidator.Validate(
                batch,
                instance,
                plan,
                context,
                context.SimulationTick);
        if (!batchValidation.IsValid)
        {
            List<RuleDiagnostic> validationDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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

        if (latestResult.Value is null ||
            (!ReferenceEquals(latestResult.Value, instance) && !latestResult.Value.Equals(instance)))
        {
            List<RuleDiagnostic> conflictDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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
            List<RuleDiagnostic> commitExceptionDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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
            List<RuleDiagnostic> nullCommitDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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
            List<RuleDiagnostic> commitDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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
            List<RuleDiagnostic> eventBudgetDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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

        Result<Unit> instanceUpdate = _instances is RuleInstanceStore concreteInstanceStore
            ? concreteInstanceStore.UpdateValidated(instance, updatedRecord)
            : _instances.Update(instance, updatedRecord);
        if (!instanceUpdate.IsSuccess)
        {
            ErrorCode updateCode = NormalizeErrorCode(instanceUpdate.Error.Code);
            List<RuleDiagnostic> updateDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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

        Result<Unit> registerResources = _ownedResources.RegisterOwnedResourcesValidated(updatedRecord);
        if (!registerResources.IsSuccess)
        {
            List<RuleDiagnostic> resourceDiagnostics = diagnostics is null
                ? new List<RuleDiagnostic>()
                : new List<RuleDiagnostic>(diagnostics);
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
                    List<RuleDiagnostic> removeDiagnostics = diagnostics is null
                        ? new List<RuleDiagnostic>()
                        : new List<RuleDiagnostic>(diagnostics);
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
            diagnostics is null || diagnostics.Count == 0
                ? EmptyDiagnostics
                : Array.AsReadOnly(diagnostics.ToArray()),
            ErrorCode.None);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private ConditionResult EvaluateCondition(
        ConditionNode? node,
        ref ConditionPath path,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        ref InstructionCounter counter)
    {
        if (node is null)
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionNodeNull,
                "Rule condition node is null.",
                path.Pointer);
        }

        if (!counter.TryConsume())
        {
            return ConditionResult.Failure(
                ErrorCode.BudgetExceeded,
                RuleExecutionDiagnosticCodes.InstructionBudgetExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rule instruction budget of {counter.Cap} was exhausted while evaluating the condition."),
                path.Pointer);
        }

        switch (node)
        {
            case BooleanConstantNode booleanConstant:
                return ConditionResult.FromValue(EvalValue.FromBoolean(booleanConstant.Value));
            case Int64ConstantNode int64Constant:
                return ConditionResult.FromValue(EvalValue.FromInt64(int64Constant.Value));
            case Fixed64ConstantNode fixed64Constant:
                return ConditionResult.FromValue(EvalValue.FromFixed64(fixed64Constant.Value));
            case StringIdConstantNode stringConstant:
                if (string.IsNullOrWhiteSpace(stringConstant.Value))
                {
                    return ConditionResult.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                        "Rule string identifier constant is empty.",
                        path.Pointer);
                }

                return ConditionResult.FromValue(EvalValue.FromStringId(stringConstant.Value));
            case ObjectRefConstantNode objectConstant:
                if (!IsValidObjectRef(objectConstant.Value))
                {
                    return ConditionResult.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                        "Rule object reference constant is not a complete ObjectRef.",
                        path.Pointer);
                }

                if (objectConstant.Value.World != context.WorldId)
                {
                    return ConditionResult.Failure(
                        ErrorCode.WrongWorld,
                        RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch,
                        "Rule object reference constant belongs to a different world.",
                        path.Pointer);
                }

                return ConditionResult.FromValue(EvalValue.FromObjectRef(objectConstant.Value));
            case EnumIdConstantNode enumConstant:
                if (string.IsNullOrWhiteSpace(enumConstant.EnumNamespace) ||
                    string.IsNullOrWhiteSpace(enumConstant.Value))
                {
                    return ConditionResult.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                        "Rule enum identifier constant requires a namespace and value.",
                        path.Pointer);
                }

                return ConditionResult.FromValue(
                    EvalValue.FromEnumId(enumConstant.EnumNamespace, enumConstant.Value));
            case LogicalNode logical:
                return EvaluateLogical(logical, ref path, scope, wakeup, context, ref counter);
            case CompareNode compare:
                return EvaluateCompare(compare, ref path, scope, wakeup, context, ref counter);
            case AttributeReadNode attributeRead:
                {
                    if (attributeRead.Binding is null || string.IsNullOrWhiteSpace(attributeRead.AttributeId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Attribute read node has a missing binding or attribute identifier.",
                            path.Pointer);
                    }

                    ObjectRefResolution resolved = ResolveObjectBinding(
                        attributeRead.Binding,
                        ref path,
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
                            path.Pointer);
                    }

                    return ConditionResult.FromValue(EvalValue.FromFixed64(value.Value));
                }

            case TagCheckNode tagCheck:
                {
                    if (tagCheck.Binding is null || string.IsNullOrWhiteSpace(tagCheck.TagId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Tag check node has a missing binding or tag identifier.",
                            path.Pointer);
                    }

                    ObjectRefResolution resolved = ResolveObjectBinding(
                        tagCheck.Binding,
                        ref path,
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
                            path.Pointer);
                    }

                    return ConditionResult.FromValue(EvalValue.FromBoolean(value.Value));
                }

            case FieldReadNode fieldRead:
                {
                    if (fieldRead.Binding is null || string.IsNullOrWhiteSpace(fieldRead.FieldId))
                    {
                        return ConditionResult.Failure(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                            "Field read node has a missing binding or field identifier.",
                            path.Pointer);
                    }

                    ObjectRefResolution resolved = ResolveSpatialBinding(
                        fieldRead.Binding,
                        ref path,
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
                            path.Pointer);
                    }

                    return ConditionResult.FromValue(EvalValue.FromFixed64(value.Value));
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
                            path.Pointer);
                    }

                    ObjectRefResolution resolved = ResolveObjectBinding(
                        relationCount.Binding,
                        ref path,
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
                            path.Pointer);
                    }

                    return ConditionResult.FromValue(EvalValue.FromInt64(value.Value));
                }

            case TriggerPayloadFieldNode triggerField:
                return EvaluateTriggerPayloadField(triggerField, ref path, wakeup, context);
            default:
                return ConditionResult.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionUnknownNode,
                    "Rule condition node type is unknown.",
                    path.Pointer);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private ConditionResult EvaluateLogical(
        LogicalNode logical,
        ref ConditionPath path,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        ref InstructionCounter counter)
    {
        if (logical.Op is not (ConditionOp.And or ConditionOp.Or or ConditionOp.Not))
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionInvalidLogical,
                "Logical node operator must be And, Or, or Not.",
                path.Pointer);
        }

        IReadOnlyList<ConditionNode>? children = logical.Children;
        if (children is null || children.Count == 0)
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionInvalidLogical,
                "Logical node requires a non-empty child list.",
                path.Pointer);
        }

        if (logical.Op == ConditionOp.Not && children.Count != 1)
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionInvalidLogical,
                "Logical Not node requires exactly one child.",
                path.Pointer);
        }

        if (logical.Op == ConditionOp.And)
        {
            for (int index = 0; index < children.Count; index++)
            {
                path.PushChild(index);
                ConditionResult child = EvaluateCondition(
                    children[index],
                    ref path,
                    scope,
                    wakeup,
                    context,
                    ref counter);
                if (!child.Success)
                {
                    path.Pop();
                    return child;
                }

                if (child.Value.Type != RuleValueType.Boolean)
                {
                    string childPointer = path.Pointer;
                    path.Pop();
                    return ConditionResult.Failure(
                        ErrorCode.SchemaMismatch,
                        RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                        "Logical And child did not evaluate to a Boolean rule value.",
                        childPointer);
                }

                bool childValue = child.Value.Boolean;
                path.Pop();
                if (!childValue)
                {
                    return ConditionResult.FromValue(EvalValue.FromBoolean(false));
                }
            }

            return ConditionResult.FromValue(EvalValue.FromBoolean(true));
        }

        if (logical.Op == ConditionOp.Or)
        {
            for (int index = 0; index < children.Count; index++)
            {
                path.PushChild(index);
                ConditionResult child = EvaluateCondition(
                    children[index],
                    ref path,
                    scope,
                    wakeup,
                    context,
                    ref counter);
                if (!child.Success)
                {
                    path.Pop();
                    return child;
                }

                if (child.Value.Type != RuleValueType.Boolean)
                {
                    string childPointer = path.Pointer;
                    path.Pop();
                    return ConditionResult.Failure(
                        ErrorCode.SchemaMismatch,
                        RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                        "Logical Or child did not evaluate to a Boolean rule value.",
                        childPointer);
                }

                bool childValue = child.Value.Boolean;
                path.Pop();
                if (childValue)
                {
                    return ConditionResult.FromValue(EvalValue.FromBoolean(true));
                }
            }

            return ConditionResult.FromValue(EvalValue.FromBoolean(false));
        }

        path.PushChild(0);
        ConditionResult notChild = EvaluateCondition(
            children[0],
            ref path,
            scope,
            wakeup,
            context,
            ref counter);
        if (!notChild.Success)
        {
            path.Pop();
            return notChild;
        }

        if (notChild.Value.Type != RuleValueType.Boolean)
        {
            string notPointer = path.Pointer;
            path.Pop();
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch,
                "Logical Not child did not evaluate to a Boolean rule value.",
                notPointer);
        }

        bool notValue = notChild.Value.Boolean;
        path.Pop();
        return ConditionResult.FromValue(EvalValue.FromBoolean(!notValue));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private ConditionResult EvaluateCompare(
        CompareNode compare,
        ref ConditionPath path,
        RuleScope scope,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        ref InstructionCounter counter)
    {
        if (!IsDefinedComparisonOperator(compare.Operator))
        {
            return ConditionResult.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionCompareInvalidOperator,
                "Comparison operator is not defined.",
                path.Pointer);
        }

        path.PushLeft();
        ConditionResult leftResult = EvaluateCondition(
            compare.Left,
            ref path,
            scope,
            wakeup,
            context,
            ref counter);
        if (!leftResult.Success)
        {
            path.Pop();
            return leftResult;
        }

        path.Pop();
        path.PushRight();
        ConditionResult rightResult = EvaluateCondition(
            compare.Right,
            ref path,
            scope,
            wakeup,
            context,
            ref counter);
        if (!rightResult.Success)
        {
            path.Pop();
            return rightResult;
        }

        path.Pop();

        EvalValue left = leftResult.Value;
        EvalValue right = rightResult.Value;
        if (left.Type != right.Type)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionCompareTypeMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Comparison operand types do not match: left {left.Type}, right {right.Type}."),
                path.Pointer);
        }

        if (left.Type == RuleValueType.ObjectRef)
        {
            if (!IsValidObjectRef(left.ObjectRef) || !IsValidObjectRef(right.ObjectRef))
            {
                return ConditionResult.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionInvalidConstant,
                    "Comparison object reference operand is not a complete ObjectRef.",
                    path.Pointer);
            }

            if (left.ObjectRef.World != context.WorldId ||
                right.ObjectRef.World != context.WorldId)
            {
                return ConditionResult.Failure(
                    ErrorCode.WrongWorld,
                    RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch,
                    "Comparison object reference operand belongs to a different world.",
                    path.Pointer);
            }
        }

        if (compare.Operator is ComparisonOperator.Equal or ComparisonOperator.NotEqual)
        {
            bool equal = EqualValues(left, right);
            bool equalResult = compare.Operator == ComparisonOperator.Equal ? equal : !equal;
            return ConditionResult.FromValue(EvalValue.FromBoolean(equalResult));
        }

        int comparison;
        switch (left.Type)
        {
            case RuleValueType.Int64:
                comparison = left.Int64.CompareTo(right.Int64);
                break;
            case RuleValueType.Fixed64:
                comparison = left.Fixed64.Raw.CompareTo(right.Fixed64.Raw);
                break;
            case RuleValueType.StringId:
                comparison = string.CompareOrdinal(left.StringValue, right.StringValue);
                break;
            case RuleValueType.EnumId:
                {
                    int namespaceComparison = string.CompareOrdinal(
                        left.EnumNamespace,
                        right.EnumNamespace);
                    comparison = namespaceComparison != 0
                        ? namespaceComparison
                        : string.CompareOrdinal(left.EnumValue, right.EnumValue);
                    break;
                }

            default:
                return ConditionResult.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionCompareOperatorUnsupported,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Comparison operator {compare.Operator} is not supported for type {left.Type}."),
                    path.Pointer);
        }

        bool ordered = compare.Operator switch
        {
            ComparisonOperator.LessThan => comparison < 0,
            ComparisonOperator.LessOrEqual => comparison <= 0,
            ComparisonOperator.GreaterThan => comparison > 0,
            ComparisonOperator.GreaterOrEqual => comparison >= 0,
            _ => false,
        };
        return ConditionResult.FromValue(EvalValue.FromBoolean(ordered));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool EqualValues(EvalValue left, EvalValue right)
    {
        return left.Type switch
        {
            RuleValueType.Boolean => left.Boolean == right.Boolean,
            RuleValueType.Int64 => left.Int64 == right.Int64,
            RuleValueType.Fixed64 => left.Fixed64.Raw == right.Fixed64.Raw,
            RuleValueType.StringId => string.Equals(
                left.StringValue,
                right.StringValue,
                StringComparison.Ordinal),
            RuleValueType.ObjectRef => left.ObjectRef.Equals(right.ObjectRef),
            RuleValueType.EnumId =>
                string.Equals(left.EnumNamespace, right.EnumNamespace, StringComparison.Ordinal) &&
                string.Equals(left.EnumValue, right.EnumValue, StringComparison.Ordinal),
            RuleValueType.Vector3Fixed =>
                left.VectorX.Raw == right.VectorX.Raw &&
                left.VectorY.Raw == right.VectorY.Raw &&
                left.VectorZ.Raw == right.VectorZ.Raw,
            _ => false,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private ConditionResult EvaluateTriggerPayloadField(
        TriggerPayloadFieldNode node,
        ref ConditionPath path,
        RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        if (node.ResultType != node.ExpectedType)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldSchemaMismatch,
                "Trigger payload field node result type does not match its expected type.",
                path.Pointer);
        }

        TriggerPayloadFieldDefinition fieldDefinition;
        if (wakeup.Signal.PayloadSchema == node.PayloadSchema &&
            wakeup.Signal.PayloadSchemaVersion == node.PayloadSchemaVersion &&
            _fieldValidationCache.TryGetValue(node, out FieldValidationCache? cachedValidation))
        {
            fieldDefinition = cachedValidation.Definition;
        }
        else
        {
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
                    path.Pointer);
            }

            fieldDefinition = fieldValidation.Value;
            if (!_fieldValidationCache.TryGetValue(node, out _))
            {
                _fieldValidationCache.GetValue(node, _ => new FieldValidationCache(fieldDefinition));
            }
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
                path.Pointer);
        }

        RuleValue? readValue = read.Value;
        if (readValue is null)
        {
            return ConditionResult.Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldInvalid,
                "Rule value is null.",
                path.Pointer);
        }

        if (readValue.Type != fieldDefinition.ValueType)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldTypeMismatch,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rule value type does not match the expected type. " +
                    $"ExpectedType: {fieldDefinition.ValueType}; ActualType: {readValue.Type}."),
                path.Pointer);
        }

        if (readValue.Type != node.ExpectedType)
        {
            return ConditionResult.Failure(
                ErrorCode.SchemaMismatch,
                RuleExecutionDiagnosticCodes.ConditionTriggerFieldTypeMismatch,
                "Trigger payload field decoded type does not match the expected type.",
                path.Pointer);
        }

        return ConditionResult.FromValue(EvalValue.FromRuleValue(readValue));
    }

    private ObjectRefResolution ResolveObjectBinding(
        ObjectBinding binding,
        ref ConditionPath path,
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
                        path.Pointer);
                }

                return ValidateConditionObjectRef(anchor, ref path, context);
            case ObjectBindingKind.EventSource:
            case ObjectBindingKind.EventTarget:
                if (wakeup.Signal.Subject is not { } subject)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Trigger signal subject is not present for condition evaluation.",
                        path.Pointer);
                }

                return ValidateConditionObjectRef(subject, ref path, context);
            case ObjectBindingKind.Explicit:
                if (binding.ExplicitReference is not { } explicitReference)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Explicit object binding has no explicit reference.",
                        path.Pointer);
                }

                return ValidateConditionObjectRef(explicitReference, ref path, context);
            default:
                return ObjectRefResolution.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                    "Object binding kind is not defined.",
                    path.Pointer);
        }
    }

    private ObjectRefResolution ResolveSpatialBinding(
        SpatialBinding binding,
        ref ConditionPath path,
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
                        path.Pointer);
                }

                return ValidateConditionObjectRef(anchor, ref path, context);
            case SpatialBindingKind.EventSubject:
                if (wakeup.Signal.Subject is not { } subject)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Trigger signal subject is not present for condition evaluation.",
                        path.Pointer);
                }

                return ValidateConditionObjectRef(subject, ref path, context);
            case SpatialBindingKind.Explicit:
                if (binding.ExplicitReference is not { } explicitReference)
                {
                    return ObjectRefResolution.Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ConditionBindingMissing,
                        "Explicit spatial binding has no explicit reference.",
                        path.Pointer);
                }

                return ValidateConditionObjectRef(explicitReference, ref path, context);
            default:
                return ObjectRefResolution.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                    "Spatial binding kind is not defined.",
                    path.Pointer);
        }
    }

    private static ObjectRefResolution ValidateConditionObjectRef(
        ObjectRef reference,
        ref ConditionPath path,
        in RuleEvaluationContext context)
    {
        if (!IsValidObjectRef(reference))
        {
            return ObjectRefResolution.Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ConditionBindingInvalid,
                "Object binding reference is not a complete ObjectRef.",
                path.Pointer);
        }

        if (reference.World != context.WorldId)
        {
            return ObjectRefResolution.Failure(
                ErrorCode.WrongWorld,
                RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch,
                "Object binding reference belongs to a different world.",
                path.Pointer);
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<IReadOnlyList<OwnedResourceIntent>> BuildSubscriptionResourceIntents(
        CompiledRulePlan plan,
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

        RulePlanMetadata metadata = GetPlanMetadata(plan);
        IReadOnlyList<OwnedResourceKey> existing = instance.OwnedResources;
        List<OwnedResourceIntent>? intents = null;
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

            TriggerKeyInfo keyInfo = metadata.GetTriggerKeyInfo(ordinal);
            if (!keyInfo.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceIntent>>.Failure(keyInfo.Error);
            }

            StableId resourceId;
            if (!TryGetCachedSubscriptionId(instance.InstanceId, keyInfo.Ordinal, out resourceId))
            {
                Result<OwnedResourceKey> resourceKey =
                    RuleOwnedResourceKeys.CreateSubscriptionKeyFromOrdinal(instance.InstanceId, keyInfo.Ordinal);
                if (!resourceKey.IsSuccess)
                {
                    return Result<IReadOnlyList<OwnedResourceIntent>>.Failure(resourceKey.Error);
                }

                resourceId = resourceKey.Value.ResourceId;
                CacheSubscriptionId(instance.InstanceId, keyInfo.Ordinal, resourceId);
            }

            OwnedResourceKey candidate = new(
                instance.InstanceId,
                RuleOwnedResourceKeys.SubscriptionResourceKindId,
                resourceId);
            bool alreadyOwned = false;
            for (int index = 0; index < existing.Count; index++)
            {
                if (existing[index] == candidate)
                {
                    alreadyOwned = true;
                    break;
                }
            }

            if (!alreadyOwned)
            {
                intents ??= new List<OwnedResourceIntent>(triggers.Count);
                intents.Add(new OwnedResourceIntent(OwnedResourceOperation.Add, candidate));
            }
        }

        return Result<IReadOnlyList<OwnedResourceIntent>>.Success(
            intents is null
                ? EmptyResourceIntents
                : Array.AsReadOnly(intents.ToArray()));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private RulePlanMetadata GetPlanMetadata(CompiledRulePlan plan)
    {
        PlanMetadataCacheEntry? cached = Volatile.Read(ref _lastPlanMetadata);
        if (cached is not null && ReferenceEquals(cached.Plan, plan))
        {
            return cached.Metadata;
        }

        RulePlanMetadata metadata = _planMetadata.GetValue(
            plan,
            static compiledPlan => new RulePlanMetadata(compiledPlan.Definition));
        Volatile.Write(ref _lastPlanMetadata, new PlanMetadataCacheEntry(plan, metadata));
        return metadata;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool TryGetCachedSubscriptionId(
        StableId ownerInstanceId,
        ulong ordinal,
        out StableId resourceId)
    {
        lock (_subscriptionKeyCacheSync)
        {
            return _subscriptionKeyCache.TryGetValue(
                new SubscriptionKeyCacheKey(ownerInstanceId, ordinal),
                out resourceId);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void CacheSubscriptionId(StableId ownerInstanceId, ulong ordinal, StableId resourceId)
    {
        lock (_subscriptionKeyCacheSync)
        {
            if (_subscriptionKeyCache.Count < MaxSubscriptionKeyCacheEntries)
            {
                _subscriptionKeyCache[new SubscriptionKeyCacheKey(ownerInstanceId, ordinal)] = resourceId;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Result<IReadOnlyList<OwnedResourceKey>> ApplyResourceIntents(
        RuleInstanceRecord instance,
        IReadOnlyList<OwnedResourceIntent> intents)
    {
        Result<IReadOnlyList<OwnedResourceKey>> sorted =
            RuleOwnedResourceKeys.SortForEvaluation(instance.OwnedResources);
        if (!sorted.IsSuccess)
        {
            return sorted;
        }

        if (intents.Count == 0)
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
        };
        if (!ReferenceEquals(ownedResources, instance.OwnedResources))
        {
            updated = updated with { OwnedResources = ownedResources };
        }

        if (!IsStructurallyValidInstance(updated))
        {
            Result<Unit> validation = RuleInstanceContractValidator.Validate(updated);
            if (!validation.IsSuccess)
            {
                return ActivationRecordOutcome.Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.InstanceRecordInvalid,
                    AppendDetail(validation.Error.Message, validation.Error.Detail),
                    "/instance");
            }
        }

        return ActivationRecordOutcome.Success(updated);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IsStructurallyValidInstance(RuleInstanceRecord instance)
    {
        if (instance.InstanceId.IsEmpty)
        {
            return false;
        }

        DefinitionRef definition = instance.Definition;
        if (string.IsNullOrWhiteSpace(definition.Id.Namespace) ||
            string.IsNullOrWhiteSpace(definition.Id.Name) ||
            !definition.Version.IsValid ||
            string.IsNullOrWhiteSpace(definition.ContentHash))
        {
            return false;
        }

        RuleScope? scope = instance.Scope;
        if (scope is null ||
            scope.Kind is < RuleScopeKind.World or > RuleScopeKind.Explicit ||
            string.IsNullOrWhiteSpace(scope.ScopeKey))
        {
            return false;
        }

        if (!RuleInstanceStateMachine.IsDefined(instance.State) ||
            instance.InstalledTick < 0 ||
            instance.LastEvaluatedTick < 0 ||
            instance.StackCount < 0 ||
            instance.ActivationCount < 0)
        {
            return false;
        }

        if (instance.ExpiresAt is { } expiresAt &&
            string.IsNullOrWhiteSpace(expiresAt.Domain.Value))
        {
            return false;
        }

        if (instance.NextDueTime is { } nextDue &&
            string.IsNullOrWhiteSpace(nextDue.Domain.Value))
        {
            return false;
        }

        if (instance.CooldownUntil is { } cooldownUntil &&
            string.IsNullOrWhiteSpace(cooldownUntil.Domain.Value))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(instance.StateSchema.Value) ||
            instance.StateSchemaVersion <= 0)
        {
            return false;
        }

        IReadOnlyList<OwnedResourceKey>? resources = instance.OwnedResources;
        if (resources is null)
        {
            return false;
        }

        for (int index = 0; index < resources.Count; index++)
        {
            OwnedResourceKey resource = resources[index];
            if (resource.OwnerInstanceId.IsEmpty ||
                string.IsNullOrWhiteSpace(resource.ResourceKindId) ||
                resource.ResourceId.IsEmpty)
            {
                return false;
            }

            for (int previousIndex = 0; previousIndex < index; previousIndex++)
            {
                if (resources[previousIndex] == resource)
                {
                    return false;
                }
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private RuleActionBatch? BuildBatch(
        RuleInstanceRecord instance,
        RuleDefinition definition,
        CompiledRulePlan plan,
        RulePlannedAction[] plannedActions,
        int plannedActionCount,
        IReadOnlyList<OwnedResourceIntent> resourceIntents,
        in RuleEvaluationContext context,
        TriggerSignal signal,
        ushort causalDepth,
        int targetCount,
        int instructionUsed,
        out ErrorCode errorCode,
        out RuleDiagnostic? diagnostic)
    {
        ICommand[] commands;
        int commandCount;
        if (plannedActionCount == 1)
        {
            commands = plannedActions[0].Commands;
            commandCount = commands.Length;
        }
        else
        {
            commandCount = 0;
            for (int plannedIndex = 0; plannedIndex < plannedActionCount; plannedIndex++)
            {
                commandCount += plannedActions[plannedIndex].Commands.Length;
            }

            commands = new ICommand[commandCount];
            int commandOrdinal = 0;
            for (int plannedIndex = 0; plannedIndex < plannedActionCount; plannedIndex++)
            {
                ICommand[] plannedCommands = plannedActions[plannedIndex].Commands;
                for (int commandIndex = 0; commandIndex < plannedCommands.Length; commandIndex++)
                {
                    commands[commandOrdinal++] = plannedCommands[commandIndex];
                }
            }
        }

        int batchOrdinal = instance.ActivationCount > int.MaxValue
            ? int.MaxValue
            : (int)instance.ActivationCount;
        RuleExecutionBudget budget = definition.Budget;
        RuleActionBatchBudget batchBudget = GetPlanMetadata(plan).GetBatchBudget(
            budget,
            instructionUsed,
            targetCount,
            plannedActionCount,
            commandCount,
            resourceIntents.Count,
            causalDepth);
        RuleActionBatch batch = new(
            default,
            instance.InstanceId,
            plan.PlanHash!,
            0,
            context.Causality,
            signal.EventId,
            causalDepth,
            string.Empty,
            budget.MaxCommands,
            new TrustedReadOnlyList<ICommand>(commands),
            resourceIntents)
        {
            Budget = batchBudget,
            BatchOrdinal = batchOrdinal,
        };
        batch.MarkBatchIdPending(instance.InstanceId, unchecked((ulong)instance.ActivationCount));
        batch.MarkIdempotencyKeyPending(instance.ActivationCount);
        batch.MarkBatchHashPending();
        batch.MarkExpectedInstanceVersionPending(instance);
        batch.MarkCommandSourcesPending(plannedActions, plannedActionCount, commandCount);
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IsValidObjectRef(ObjectRef reference)
        => !reference.World.IsEmpty &&
            !string.IsNullOrWhiteSpace(reference.Kind.Value) &&
            !reference.Id.IsEmpty;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    private readonly record struct SubscriptionKeyCacheKey(StableId OwnerInstanceId, ulong Ordinal);

    private sealed record PlanMetadataCacheEntry(CompiledRulePlan Plan, RulePlanMetadata Metadata);

    private sealed class FieldValidationCache
    {
        public FieldValidationCache(TriggerPayloadFieldDefinition definition)
        {
            Definition = definition;
        }

        public TriggerPayloadFieldDefinition Definition { get; }
    }

    private readonly struct TriggerKeyInfo
    {
        public bool IsSuccess { get; init; }

        public ulong Ordinal { get; init; }

        public GsrError Error { get; init; }
    }

    private sealed class RulePlanMetadata
    {
        private readonly TriggerKeyInfo[] _triggerKeys;
        private BudgetCacheEntry? _lastBudget;

        public RulePlanMetadata(RuleDefinition definition)
        {
            IReadOnlyList<TriggerPlan>? triggers = definition.Triggers;
            if (triggers is null || triggers.Count == 0)
            {
                _triggerKeys = Array.Empty<TriggerKeyInfo>();
                return;
            }

            _triggerKeys = new TriggerKeyInfo[triggers.Count];
            for (int ordinal = 0; ordinal < triggers.Count; ordinal++)
            {
                TriggerPlan? trigger = triggers[ordinal];
                if (trigger is null)
                {
                    continue;
                }

                Result<string> stableKey =
                    RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(ordinal, trigger);
                if (!stableKey.IsSuccess)
                {
                    _triggerKeys[ordinal] = new TriggerKeyInfo
                    {
                        IsSuccess = false,
                        Error = stableKey.Error,
                    };
                    continue;
                }

                _triggerKeys[ordinal] = new TriggerKeyInfo
                {
                    IsSuccess = true,
                    Ordinal = RuleOwnedResourceKeys.ComputeSubscriptionOrdinal(stableKey.Value),
                };
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public TriggerKeyInfo GetTriggerKeyInfo(int ordinal) => _triggerKeys[ordinal];

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public RuleActionBatchBudget GetBatchBudget(
            RuleExecutionBudget budget,
            int instructionUsed,
            int targetCount,
            int actionCount,
            int commandCount,
            int resourceIntentCount,
            int causalDepth)
        {
            BudgetCacheEntry? cached = Volatile.Read(ref _lastBudget);
            if (cached is not null &&
                cached.InstructionUsed == instructionUsed &&
                cached.TargetCount == targetCount &&
                cached.ActionCount == actionCount &&
                cached.CommandCount == commandCount &&
                cached.ResourceIntentCount == resourceIntentCount &&
                cached.CausalDepth == causalDepth)
            {
                return cached.Budget;
            }

            RuleActionBatchBudget created = new(
                budget.MaxInstructions,
                budget.MaxTargets,
                budget.MaxCommands,
                budget.MaxEvents,
                budget.MaxCausalDepth,
                budget.MaxActivationsPerWindow,
                instructionUsed,
                targetCount,
                actionCount,
                commandCount,
                resourceIntentCount,
                causalDepth);
            Volatile.Write(ref _lastBudget, new BudgetCacheEntry(
                instructionUsed,
                targetCount,
                actionCount,
                commandCount,
                resourceIntentCount,
                causalDepth,
                created));
            return created;
        }
    }

    private sealed class BudgetCacheEntry
    {
        public BudgetCacheEntry(
            int instructionUsed,
            int targetCount,
            int actionCount,
            int commandCount,
            int resourceIntentCount,
            int causalDepth,
            RuleActionBatchBudget budget)
        {
            InstructionUsed = instructionUsed;
            TargetCount = targetCount;
            ActionCount = actionCount;
            CommandCount = commandCount;
            ResourceIntentCount = resourceIntentCount;
            CausalDepth = causalDepth;
            Budget = budget;
        }

        public int InstructionUsed { get; }

        public int TargetCount { get; }

        public int ActionCount { get; }

        public int CommandCount { get; }

        public int ResourceIntentCount { get; }

        public int CausalDepth { get; }

        public RuleActionBatchBudget Budget { get; }
    }

    private struct InstructionCounter
    {
        public InstructionCounter(int cap)
        {
            Cap = cap;
            Used = 0;
        }

        public int Cap { get; }

        public int Used { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    private struct EvalValue
    {
        public RuleValueType Type;
        public bool Boolean;
        public long Int64;
        public Fixed64 Fixed64;
        public ObjectRef ObjectRef;
        public string? StringValue;
        public string? EnumNamespace;
        public string? EnumValue;
        public Fixed64 VectorX;
        public Fixed64 VectorY;
        public Fixed64 VectorZ;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromBoolean(bool value)
            => new() { Type = RuleValueType.Boolean, Boolean = value };

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromInt64(long value)
            => new() { Type = RuleValueType.Int64, Int64 = value };

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromFixed64(Fixed64 value)
            => new() { Type = RuleValueType.Fixed64, Fixed64 = value };

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromStringId(string value)
            => new() { Type = RuleValueType.StringId, StringValue = value };

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromObjectRef(ObjectRef value)
            => new() { Type = RuleValueType.ObjectRef, ObjectRef = value };

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromEnumId(string enumNamespace, string value)
            => new()
            {
                Type = RuleValueType.EnumId,
                EnumNamespace = enumNamespace,
                EnumValue = value,
            };

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static EvalValue FromRuleValue(RuleValue value)
        {
            return value switch
            {
                BooleanRuleValue booleanValue => FromBoolean(booleanValue.Value),
                Int64RuleValue int64Value => FromInt64(int64Value.Value),
                Fixed64RuleValue fixed64Value => FromFixed64(fixed64Value.Value),
                StringIdRuleValue stringValue => FromStringId(stringValue.Value),
                ObjectRefRuleValue objectValue => FromObjectRef(objectValue.Value),
                EnumIdRuleValue enumValue => FromEnumId(enumValue.EnumNamespace, enumValue.Value),
                Vector3FixedRuleValue vectorValue => new EvalValue
                {
                    Type = RuleValueType.Vector3Fixed,
                    VectorX = vectorValue.X,
                    VectorY = vectorValue.Y,
                    VectorZ = vectorValue.Z,
                },
                _ => new EvalValue { Type = value.Type },
            };
        }
    }

    private readonly record struct PointerSegment(byte Kind, int Index);

    private ref struct ConditionPath
    {
        private readonly string _root;
        private readonly Span<PointerSegment> _segments;
        private int _length;

        public ConditionPath(string root, Span<PointerSegment> segments)
        {
            _root = root;
            _segments = segments;
            _length = 0;
        }

        public readonly string Pointer
        {
            get
            {
                if (_length == 0)
                {
                    return _root;
                }

                System.Text.StringBuilder builder = new(_root);
                int segmentCount = _length < _segments.Length ? _length : _segments.Length;
                for (int index = 0; index < segmentCount; index++)
                {
                    PointerSegment segment = _segments[index];
                    switch (segment.Kind)
                    {
                        case 1:
                            builder.Append("/left");
                            break;
                        case 2:
                            builder.Append("/right");
                            break;
                        default:
                            builder.Append("/children/");
                            builder.Append(segment.Index.ToString(CultureInfo.InvariantCulture));
                            break;
                    }
                }

                return builder.ToString();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void PushLeft() => Push(new PointerSegment(1, 0));

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void PushRight() => Push(new PointerSegment(2, 0));

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void PushChild(int index) => Push(new PointerSegment(3, index));

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Pop()
        {
            if (_length > 0)
            {
                _length--;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void Push(PointerSegment segment)
        {
            if (_length < _segments.Length)
            {
                _segments[_length] = segment;
            }

            _length++;
        }
    }

    private readonly record struct ConditionResult(
        bool Success,
        EvalValue Value,
        RuleDiagnostic? Diagnostic,
        ErrorCode ErrorCode)
    {
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static ConditionResult FromValue(EvalValue value)
            => new(true, value, null, ErrorCode.None);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static ConditionResult Failure(
            ErrorCode errorCode,
            string diagnosticCode,
            string message,
            string pointer)
            => new(
                false,
                default,
                new RuleDiagnostic(diagnosticCode, message, pointer, true),
                NormalizeErrorCode(errorCode));

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static ConditionResult FromResolutionFailure(ObjectRefResolution resolution)
            => new(false, default, resolution.Diagnostic, resolution.ErrorCode);
    }

    private readonly record struct ObjectRefResolution(
        ObjectRef? Value,
        RuleDiagnostic? Diagnostic,
        ErrorCode ErrorCode)
    {
        public bool IsSuccess => Diagnostic is null && ErrorCode == ErrorCode.None;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static ObjectRefResolution Success(ObjectRef value)
            => new(value, null, ErrorCode.None);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

    private readonly record struct ActivationRecordOutcome(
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
