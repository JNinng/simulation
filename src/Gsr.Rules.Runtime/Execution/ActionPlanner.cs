using System.Globalization;
using System.Runtime.CompilerServices;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Execution;

/// <summary>
/// Strongly typed registry of action providers keyed by action kind, schema, and schema version. Registration
/// rejects duplicates and invalid identities; lookups distinguish unknown providers from schema/version mismatches.
/// </summary>
public interface IRuleActionProviderRegistry
{
    Result<IRuleActionProvider> Get(ActionKindId kind, SchemaId schema, int schemaVersion);
}

/// <summary>Thread-safe action provider registry implementation with deterministic provider enumeration.</summary>
public sealed class RuleActionProviderRegistry : IRuleActionProviderRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<ProviderKey, IRuleActionProvider> _providers = new();

    public Result<Unit> Register(IRuleActionProvider provider)
    {
        if (provider is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action provider is null."));
        }

        if (string.IsNullOrWhiteSpace(provider.KindId.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action provider kind identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(provider.Schema.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action provider schema identifier is empty.",
                $"Kind: '{provider.KindId.Value}'."));
        }

        if (provider.SchemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule action provider schema version must be positive.",
                $"Kind: '{provider.KindId.Value}'; SchemaVersion: {provider.SchemaVersion}."));
        }

        ProviderKey key = new(provider.KindId.Value, provider.Schema.Value, provider.SchemaVersion);
        lock (_sync)
        {
            if (_providers.ContainsKey(key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Rule action provider is already registered for this kind and schema version.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Kind: '{provider.KindId.Value}'; Schema: '{provider.Schema.Value}'; " +
                        $"SchemaVersion: {provider.SchemaVersion}.")));
            }

            _providers.Add(key, provider);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<IRuleActionProvider> Get(ActionKindId kind, SchemaId schema, int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(kind.Value))
        {
            return Result<IRuleActionProvider>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action kind identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Result<IRuleActionProvider>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action schema identifier is empty.",
                $"Kind: '{kind.Value}'."));
        }

        if (schemaVersion <= 0)
        {
            return Result<IRuleActionProvider>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action schema version must be positive.",
                $"Kind: '{kind.Value}'; Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
        }

        ProviderKey key = new(kind.Value, schema.Value, schemaVersion);
        lock (_sync)
        {
            if (_providers.TryGetValue(key, out IRuleActionProvider? provider))
            {
                return Result<IRuleActionProvider>.Success(provider);
            }

            bool kindKnown = false;
            foreach (ProviderKey existing in _providers.Keys)
            {
                if (string.Equals(existing.Kind, kind.Value, StringComparison.Ordinal))
                {
                    kindKnown = true;
                    break;
                }
            }

            if (kindKnown)
            {
                return Result<IRuleActionProvider>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Rule action provider schema/version is not registered.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Kind: '{kind.Value}'; Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}.")));
            }
        }

        return Result<IRuleActionProvider>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Rule action provider is not registered.",
            $"Kind: '{kind.Value}'; Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
    }

    /// <summary>Returns registered providers ordered by kind, schema, and version.</summary>
    public IReadOnlyList<IRuleActionProvider> Providers
    {
        get
        {
            lock (_sync)
            {
                List<ProviderKey> keys = new(_providers.Keys);
                keys.Sort(static (left, right) =>
                {
                    int kindComparison = string.CompareOrdinal(left.Kind, right.Kind);
                    if (kindComparison != 0)
                    {
                        return kindComparison;
                    }

                    int schemaComparison = string.CompareOrdinal(left.Schema, right.Schema);
                    return schemaComparison != 0
                        ? schemaComparison
                        : left.Version.CompareTo(right.Version);
                });
                IRuleActionProvider[] providers = new IRuleActionProvider[keys.Count];
                for (int index = 0; index < keys.Count; index++)
                {
                    providers[index] = _providers[keys[index]];
                }

                return Array.AsReadOnly(providers);
            }
        }
    }

    private readonly record struct ProviderKey(string Kind, string Schema, int Version);
}

/// <summary>Typed output of one planned action for one target: resolved parameters and provider commands.</summary>
public sealed record PlannedRuleAction(
    int ActionOrdinal,
    ActionKindId Kind,
    SchemaId Schema,
    int SchemaVersion,
    ObjectRef Target,
    IReadOnlyList<ResolvedActionParameter> Parameters,
    IReadOnlyList<ICommand> Commands);

/// <summary>
/// Action planning outcome. Validation failures reject the action with <see cref="RequiresRuleFault"/> false;
/// provider runtime failures, exceptions, invalid provider output, and command budget overflows set
/// <see cref="RequiresRuleFault"/> true so the evaluator can isolate the rule without faulting the world.
/// </summary>
public sealed record ActionPlanOutcome(
    PlannedRuleAction? PlannedAction,
    IReadOnlyList<RuleDiagnostic> Diagnostics,
    ErrorCode ErrorCode,
    bool RequiresRuleFault)
{
    public bool IsSuccess
    {
        get
        {
            if (PlannedAction is null || ErrorCode != ErrorCode.None)
            {
                return false;
            }

            for (int index = 0; index < Diagnostics.Count; index++)
            {
                if (Diagnostics[index].IsError)
                {
                    return false;
                }
            }

            return true;
        }
    }
}

/// <summary>
/// Validates an <see cref="ActionNode"/> against <see cref="IActionParameterSchemaRegistry"/>, resolves every
/// closed <see cref="ActionValueBinding"/> into <see cref="RuleValue"/>, and invokes the registered
/// <see cref="IRuleActionProvider"/> exactly once to obtain typed <see cref="ICommand"/> values. The planner never
/// writes world state and returns resolved parameters in the schema's declared parameter order.
/// </summary>
internal readonly struct PlanCoreOutcome
{
    private PlanCoreOutcome(ActionPlanOutcome failure)
    {
        Failure = failure;
        Commands = null;
        Parameters = null;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public PlanCoreOutcome(
        ICommand[] commands,
        IReadOnlyList<ResolvedActionParameter> parameters)
    {
        Failure = null;
        Commands = commands;
        Parameters = parameters;
    }

    public ActionPlanOutcome? Failure { get; }

    public ICommand[]? Commands { get; }

    public IReadOnlyList<ResolvedActionParameter>? Parameters { get; }

    public static implicit operator PlanCoreOutcome(ActionPlanOutcome failure)
        => new(failure);
}

public sealed class ActionPlanner
{
    private static readonly IReadOnlyList<RuleDiagnostic> EmptyDiagnostics =
        Array.Empty<RuleDiagnostic>();

    private static readonly IReadOnlyList<ResolvedActionParameter> EmptyResolvedParameters =
        Array.AsReadOnly(Array.Empty<ResolvedActionParameter>());

    private readonly ConditionalWeakTable<ActionNode, ActionTemplate> _templates = new();
    private readonly IActionParameterSchemaRegistry _actionSchemas;
    private readonly ITriggerPayloadSchemaRegistry _triggerSchemas;
    private readonly IRuleActionProviderRegistry _providers;

    public ActionPlanner(
        IActionParameterSchemaRegistry actionSchemas,
        ITriggerPayloadSchemaRegistry triggerSchemas,
        IRuleActionProviderRegistry providers)
    {
        _actionSchemas = actionSchemas ?? throw new ArgumentNullException(nameof(actionSchemas));
        _triggerSchemas = triggerSchemas ?? throw new ArgumentNullException(nameof(triggerSchemas));
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public ActionPlanOutcome Plan(
        ActionNode? action,
        int actionOrdinal,
        RuleScope? scope,
        ObjectRef target,
        RuleWakeup? wakeup,
        in RuleEvaluationContext context,
        int maximumCommands = int.MaxValue)
    {
        PlanCoreOutcome core = PlanCore(
            action,
            actionOrdinal,
            scope,
            target,
            wakeup,
            context,
            maximumCommands);
        if (core.Failure is not null)
        {
            return core.Failure;
        }

        PlannedRuleAction planned = new(
            actionOrdinal,
            action!.Kind,
            action.Schema,
            action.SchemaVersion,
            target,
            core.Parameters!,
            Array.AsReadOnly(core.Commands!));
        return new ActionPlanOutcome(
            planned,
            EmptyDiagnostics,
            ErrorCode.None,
            false);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal PlanCoreOutcome PlanForEvaluation(
        ActionNode? action,
        int actionOrdinal,
        RuleScope? scope,
        ObjectRef target,
        RuleWakeup? wakeup,
        in RuleEvaluationContext context,
        int maximumCommands = int.MaxValue)
    {
        return PlanCore(
            action,
            actionOrdinal,
            scope,
            target,
            wakeup,
            context,
            maximumCommands);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private PlanCoreOutcome PlanCore(
        ActionNode? action,
        int actionOrdinal,
        RuleScope? scope,
        ObjectRef target,
        RuleWakeup? wakeup,
        in RuleEvaluationContext context,
        int maximumCommands = int.MaxValue)
    {
        if (action is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionNull,
                "Action node is null.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (actionOrdinal < 0)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Action ordinal must be non-negative.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (maximumCommands < 0)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Maximum command budget must be non-negative.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (scope is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule scope is null.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (wakeup is null || wakeup.Signal is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule wakeup or trigger signal is null.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (context is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ContextNull,
                "Rule evaluation context is null.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (context.WorldId.IsEmpty || context.SimulationTick < 0 || context.Query is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule evaluation context is invalid.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (wakeup.RuleInstanceId.IsEmpty)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule wakeup instance identifier is empty.",
                ActionPointer(actionOrdinal),
                false);
        }

        Result<Unit> targetValidation = ValidateObjectRefStructure(target);
        if (!targetValidation.IsSuccess)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionBindingTargetInvalid,
                targetValidation.Error.Message,
                ActionPointer(actionOrdinal),
                false);
        }

        if (target.World != context.WorldId)
        {
            return Failure(
                ErrorCode.WrongWorld,
                RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
                "Action target belongs to a different world than the evaluation context.",
                ActionPointer(actionOrdinal),
                false);
        }

        if (!_templates.TryGetValue(action, out ActionTemplate? template))
        {
            template = BuildTemplate(action, actionOrdinal, context.WorldId, out ActionPlanOutcome? templateFailure);
            if (template is null)
            {
                return templateFailure!;
            }
        }

        for (int index = 0; index < template.LiteralObjectChecks.Length; index++)
        {
            LiteralObjectCheck check = template.LiteralObjectChecks[index];
            if (check.Reference.World != context.WorldId)
            {
                return Failure(
                    ErrorCode.WrongWorld,
                    RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
                    "Literal object reference belongs to a different world.",
                    InputPointer(actionOrdinal, check.InputIndex),
                    false);
            }
        }

        IReadOnlyList<ResolvedActionParameter> immutableParameters;
        if (template.FixedParameters is not null)
        {
            immutableParameters = template.FixedParameters;
        }
        else if (template.CanCacheObjectParameters)
        {
            ref ActionBindingTemplate bindingTemplate = ref template.Bindings[template.ObjectBindingIndex];
            BindingResolution objectResolution = ResolveObjectBindingCached(
                ref bindingTemplate,
                actionOrdinal,
                scope,
                target,
                wakeup,
                context,
                out ResolvedActionParameter? cachedParameter,
                out ObjectRef resolvedTarget);
            if (!objectResolution.IsSuccess)
            {
                string inputPointer = InputPointer(actionOrdinal, bindingTemplate.InputIndex);
                return new ActionPlanOutcome(
                    null,
                    Array.AsReadOnly(new[]
                    {
                        objectResolution.Diagnostic! with { JsonPointer = inputPointer },
                    }),
                    objectResolution.ErrorCode,
                    false);
            }

            CachedParameterView? cachedView = Volatile.Read(ref template.CachedParameterView);
            if (cachedView is null || cachedView.Target != resolvedTarget)
            {
                cachedView = new CachedParameterView(
                    resolvedTarget,
                    BuildCachedParameters(template, template.ObjectBindingIndex, cachedParameter!));
                Volatile.Write(ref template.CachedParameterView, cachedView);
            }

            immutableParameters = cachedView.Parameters;
        }
        else
        {
            ResolvedActionParameter[] resolved = new ResolvedActionParameter[template.Bindings.Length];
            for (int index = 0; index < template.Bindings.Length; index++)
            {
                ref ActionBindingTemplate bindingTemplate = ref template.Bindings[index];
                if (bindingTemplate.LiteralResolved is not null)
                {
                    resolved[index] = bindingTemplate.LiteralResolved;
                    continue;
                }

                if (bindingTemplate.Binding is
                    TargetObjectActionValueBinding or
                    ScopeAnchorActionValueBinding or
                    TriggerSubjectActionValueBinding)
                {
                    BindingResolution objectResolution = ResolveObjectBindingCached(
                        ref bindingTemplate,
                        actionOrdinal,
                        scope,
                        target,
                        wakeup,
                        context,
                        out ResolvedActionParameter? cachedParameter,
                        out _);
                    if (!objectResolution.IsSuccess)
                    {
                        string inputPointer = InputPointer(actionOrdinal, bindingTemplate.InputIndex);
                        return new ActionPlanOutcome(
                            null,
                            Array.AsReadOnly(new[]
                            {
                                objectResolution.Diagnostic! with { JsonPointer = inputPointer },
                            }),
                            objectResolution.ErrorCode,
                            false);
                    }

                    resolved[index] = cachedParameter!;
                    continue;
                }

                BindingResolution resolution = ResolveBinding(
                    bindingTemplate.Binding,
                    actionOrdinal,
                    bindingTemplate.InputIndex,
                    scope,
                    target,
                    wakeup,
                    context);
                if (!resolution.IsSuccess)
                {
                    string inputPointer = InputPointer(actionOrdinal, bindingTemplate.InputIndex);
                    return new ActionPlanOutcome(
                        null,
                        Array.AsReadOnly(new[]
                        {
                            resolution.Diagnostic! with { JsonPointer = inputPointer },
                        }),
                        resolution.ErrorCode,
                        false);
                }

                RuleValue value = resolution.Value!;
                Result<Unit> valueValidation = RuleValueValidator.Validate(
                    value,
                    bindingTemplate.ExpectedType);
                if (!valueValidation.IsSuccess)
                {
                    return Failure(
                        NormalizeErrorCode(valueValidation.Error.Code),
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        AppendDetail(valueValidation.Error.Message, valueValidation.Error.Detail),
                        InputPointer(actionOrdinal, bindingTemplate.InputIndex),
                        false);
                }

                resolved[index] = new ResolvedActionParameter(bindingTemplate.ParameterId, value);
            }

            immutableParameters = Array.AsReadOnly(resolved);
        }

        IRuleActionProvider? provider = Volatile.Read(ref template.Provider);
        if (provider is null)
        {
            Result<IRuleActionProvider> providerResult =
                _providers.Get(action.Kind, action.Schema, action.SchemaVersion);
            if (!providerResult.IsSuccess)
            {
                return Failure(
                    NormalizeErrorCode(providerResult.Error.Code),
                    RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
                    AppendDetail(providerResult.Error.Message, providerResult.Error.Detail),
                    ActionPointer(actionOrdinal) + "/provider",
                    false);
            }

            provider = providerResult.Value;
            if (provider is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
                    "Action provider registry returned a null provider.",
                    ActionPointer(actionOrdinal) + "/provider",
                    false);
            }

            if (provider.KindId != action.Kind ||
                provider.Schema != action.Schema ||
                provider.SchemaVersion != action.SchemaVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
                    "Action provider metadata does not match the action node kind/schema/version.",
                    ActionPointer(actionOrdinal) + "/provider",
                    false);
            }

            Volatile.Write(ref template.Provider, provider);
        }

        RuleActionExecutionContext executionContext = new(
            context.WorldId,
            context.SimulationTick,
            wakeup.RuleInstanceId,
            actionOrdinal,
            scope,
            target,
            wakeup.Signal,
            context.Query,
            context.Causality);
        Result<IReadOnlyList<ICommand>> providerResultCommands;
        try
        {
            providerResultCommands = provider.BuildCommands(
                action.Parameters,
                immutableParameters,
                in executionContext);
        }
        catch (Exception exception)
        {
            return Failure(
                ErrorCode.InternalError,
                RuleExecutionDiagnosticCodes.ActionProviderException,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Action provider threw {exception.GetType().Name}: {exception.Message}"),
                ActionPointer(actionOrdinal) + "/provider",
                true);
        }

        if (!providerResultCommands.IsSuccess)
        {
            ErrorCode errorCode = NormalizeErrorCode(providerResultCommands.Error.Code);
            return Failure(
                errorCode,
                RuleExecutionDiagnosticCodes.ActionProviderFailed,
                AppendDetail(providerResultCommands.Error.Message, providerResultCommands.Error.Detail),
                ActionPointer(actionOrdinal) + "/provider",
                errorCode != ErrorCode.CoreInvariantViolation);
        }

        IReadOnlyList<ICommand>? commands = providerResultCommands.Value;
        if (commands is null)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                "Action provider returned a null command list.",
                ActionPointer(actionOrdinal) + "/commands",
                true);
        }

        ICommand[] copiedCommands = new ICommand[commands.Count];
        for (int index = 0; index < commands.Count; index++)
        {
            ICommand? command = commands[index];
            if (command is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                    "Action provider returned a null command.",
                    CommandPointer(actionOrdinal, index),
                    true);
            }

            if (command.Id.IsEmpty ||
                string.IsNullOrWhiteSpace(command.Schema.Value) ||
                command.SchemaVersion <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                    "Action provider returned a command with invalid identity metadata.",
                    CommandPointer(actionOrdinal, index),
                    true);
            }

            for (int previousIndex = 0; previousIndex < index; previousIndex++)
            {
                if (copiedCommands[previousIndex].Id.Equals(command.Id))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                        "Action provider returned a duplicated command identifier.",
                        CommandPointer(actionOrdinal, index),
                        true);
                }
            }

            copiedCommands[index] = command;
        }

        if (copiedCommands.Length > maximumCommands)
        {
            return Failure(
                ErrorCode.BudgetExceeded,
                RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Action produced {copiedCommands.Length} commands exceeding remaining command budget " +
                    $"{maximumCommands}."),
                ActionPointer(actionOrdinal) + "/commands",
                true);
        }

        return new PlanCoreOutcome(copiedCommands, immutableParameters);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private ActionTemplate? BuildTemplate(
        ActionNode action,
        int actionOrdinal,
        WorldId worldId,
        out ActionPlanOutcome? failure)
    {
        failure = null;
        Result<ActionParameterSchemaDefinition> schemaResult =
            _actionSchemas.Get(action.Kind, action.Schema, action.SchemaVersion);
        if (!schemaResult.IsSuccess)
        {
            failure = Failure(
                NormalizeErrorCode(schemaResult.Error.Code),
                RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
                AppendDetail(schemaResult.Error.Message, schemaResult.Error.Detail),
                ActionPointer(actionOrdinal) + "/schema",
                false);
            return null;
        }

        ActionParameterSchemaDefinition schema = schemaResult.Value;
        if (schema is null)
        {
            failure = Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
                "Action parameter schema lookup returned a null definition.",
                ActionPointer(actionOrdinal) + "/schema",
                false);
            return null;
        }

        IReadOnlyList<ActionParameterBinding>? inputs = action.Inputs;
        if (inputs is null)
        {
            failure = Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
                "Action input binding list is null.",
                ActionPointer(actionOrdinal) + "/inputs",
                false);
            return null;
        }

        IReadOnlyList<ActionParameterDefinition>? schemaParameters = schema.Parameters;
        if (schemaParameters is null)
        {
            failure = Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
                "Action parameter schema parameter list is null.",
                ActionPointer(actionOrdinal) + "/schema/parameters",
                false);
            return null;
        }

        for (int index = 0; index < schemaParameters.Count; index++)
        {
            ActionParameterDefinition? parameter = schemaParameters[index];
            if (parameter is null ||
                string.IsNullOrWhiteSpace(parameter.NamespacedParameterId))
            {
                failure = InvalidParametersFailure(actionOrdinal);
                return null;
            }

            for (int previousIndex = 0; previousIndex < index; previousIndex++)
            {
                if (string.Equals(
                        schemaParameters[previousIndex].NamespacedParameterId,
                        parameter.NamespacedParameterId,
                        StringComparison.Ordinal))
                {
                    failure = InvalidParametersFailure(actionOrdinal);
                    return null;
                }
            }
        }

        ActionParameterBinding?[] bindingsByParameter = new ActionParameterBinding?[schemaParameters.Count];
        int[] bindingInputIndexes = new int[schemaParameters.Count];
        List<LiteralObjectCheck>? literalObjectChecks = null;
        for (int index = 0; index < inputs.Count; index++)
        {
            ActionParameterBinding? binding = inputs[index];
            if (binding is null)
            {
                failure = Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
                    "Action input binding is null.",
                    InputPointer(actionOrdinal, index),
                    false);
                return null;
            }

            string parameterId = binding.NamespacedParameterId;
            if (string.IsNullOrWhiteSpace(parameterId))
            {
                failure = Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingParameterIdInvalid,
                    "Action input binding parameter identifier is empty.",
                    InputPointer(actionOrdinal, index),
                    false);
                return null;
            }

            int parameterIndex = -1;
            for (int parameterOrdinal = 0; parameterOrdinal < schemaParameters.Count; parameterOrdinal++)
            {
                if (string.Equals(
                        schemaParameters[parameterOrdinal].NamespacedParameterId,
                        parameterId,
                        StringComparison.Ordinal))
                {
                    parameterIndex = parameterOrdinal;
                    break;
                }
            }

            if (parameterIndex >= 0 && bindingsByParameter[parameterIndex] is not null)
            {
                failure = Failure(
                    ErrorCode.DuplicateIdentity,
                    RuleExecutionDiagnosticCodes.ActionBindingDuplicate,
                    "Action input parameter is bound more than once.",
                    InputPointer(actionOrdinal, index),
                    false);
                return null;
            }

            if (parameterIndex < 0)
            {
                failure = Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingParameterUnknown,
                    "Action input binding references an undefined parameter.",
                    InputPointer(actionOrdinal, index),
                    false);
                return null;
            }

            ActionParameterDefinition parameterDefinition = schemaParameters[parameterIndex];
            if (binding.Value is null)
            {
                failure = Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
                    "Action input binding value is null.",
                    InputPointer(actionOrdinal, index),
                    false);
                return null;
            }

            if (binding.Value.ResultType != parameterDefinition.ValueType)
            {
                failure = Failure(
                    ErrorCode.SchemaMismatch,
                    RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                    "Action input binding type does not match the parameter type.",
                    InputPointer(actionOrdinal, index),
                    false);
                return null;
            }

            ActionPlanOutcome? bindingFailure = ValidateBindingSyntax(
                binding.Value,
                parameterDefinition,
                actionOrdinal,
                index,
                worldId);
            if (bindingFailure is not null)
            {
                failure = bindingFailure;
                return null;
            }

            if (binding.Value is LiteralActionValueBinding { Value: ObjectRefRuleValue objectRefValue })
            {
                literalObjectChecks ??= new List<LiteralObjectCheck>(2);
                literalObjectChecks.Add(new LiteralObjectCheck(index, objectRefValue.Value));
            }

            bindingsByParameter[parameterIndex] = binding;
            bindingInputIndexes[parameterIndex] = index;
        }

        for (int index = 0; index < schemaParameters.Count; index++)
        {
            ActionParameterDefinition parameter = schemaParameters[index];
            if (parameter.IsRequired && bindingsByParameter[index] is null)
            {
                failure = Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingRequiredMissing,
                    "Required action input parameter is missing.",
                    ActionPointer(actionOrdinal) + "/inputs",
                    false);
                return null;
            }
        }

        int boundCount = 0;
        for (int index = 0; index < schemaParameters.Count; index++)
        {
            if (bindingsByParameter[index] is not null)
            {
                boundCount++;
            }
        }

        ActionBindingTemplate[] bindings = new ActionBindingTemplate[boundCount];
        int destination = 0;
        for (int index = 0; index < schemaParameters.Count; index++)
        {
            ActionParameterBinding? binding = bindingsByParameter[index];
            if (binding is null)
            {
                continue;
            }

            ActionParameterDefinition parameter = schemaParameters[index];
            ResolvedActionParameter? literalResolved = null;
            if (binding.Value is LiteralActionValueBinding { Value: RuleValue literalValue })
            {
                literalResolved = new ResolvedActionParameter(
                    parameter.NamespacedParameterId,
                    literalValue);
            }

            bindings[destination++] = new ActionBindingTemplate(
                parameter.NamespacedParameterId,
                binding.Value!,
                bindingInputIndexes[index],
                parameter.ValueType,
                literalResolved);
        }

        bool allLiteral = true;
        int objectBindingCount = 0;
        int objectBindingIndex = -1;
        bool hasOtherDynamicBinding = false;
        for (int index = 0; index < bindings.Length; index++)
        {
            ActionBindingTemplate bindingTemplate = bindings[index];
            if (bindingTemplate.LiteralResolved is not null)
            {
                continue;
            }

            allLiteral = false;
            if (bindingTemplate.Binding is
                TargetObjectActionValueBinding or
                ScopeAnchorActionValueBinding or
                TriggerSubjectActionValueBinding)
            {
                if (objectBindingCount == 0)
                {
                    objectBindingIndex = index;
                }

                objectBindingCount++;
            }
            else
            {
                hasOtherDynamicBinding = true;
            }
        }

        IReadOnlyList<ResolvedActionParameter>? fixedParameters = null;
        if (allLiteral)
        {
            if (bindings.Length == 0)
            {
                fixedParameters = EmptyResolvedParameters;
            }
            else
            {
                ResolvedActionParameter[] fixedArray = new ResolvedActionParameter[bindings.Length];
                for (int index = 0; index < bindings.Length; index++)
                {
                    fixedArray[index] = bindings[index].LiteralResolved!;
                }

                fixedParameters = Array.AsReadOnly(fixedArray);
            }
        }

        ActionTemplate built = new(
            bindings,
            literalObjectChecks is null
                ? Array.Empty<LiteralObjectCheck>()
                : literalObjectChecks.ToArray(),
            fixedParameters,
            !allLiteral && objectBindingCount == 1 && !hasOtherDynamicBinding,
            objectBindingIndex);
        return _templates.GetValue(action, _ => built);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static IReadOnlyList<ResolvedActionParameter> BuildCachedParameters(
        ActionTemplate template,
        int objectBindingIndex,
        ResolvedActionParameter objectParameter)
    {
        ResolvedActionParameter[] parameters = new ResolvedActionParameter[template.Bindings.Length];
        for (int index = 0; index < template.Bindings.Length; index++)
        {
            parameters[index] = index == objectBindingIndex
                ? objectParameter
                : template.Bindings[index].LiteralResolved!;
        }

        return Array.AsReadOnly(parameters);
    }

    private static ActionPlanOutcome InvalidParametersFailure(int actionOrdinal)
    {
        return Failure(
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
            "Action parameter schema contains an invalid or duplicated parameter definition.",
            ActionPointer(actionOrdinal) + "/schema/parameters",
            false);
    }

    private ActionPlanOutcome? ValidateBindingSyntax(
        ActionValueBinding binding,
        ActionParameterDefinition parameterDefinition,
        int actionOrdinal,
        int inputIndex,
        WorldId worldId)
    {
        switch (binding)
        {
            case LiteralActionValueBinding literal:
                if (literal.Value is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
                        "Literal action input binding has a null rule value.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                if (literal.Value.Type != literal.ResultType)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        "Literal action input binding type does not match its rule value variant.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                return ValidateLiteralValue(
                    literal.Value,
                    actionOrdinal,
                    inputIndex,
                    worldId);
            case TriggerFieldActionValueBinding triggerField:
                if (triggerField.ExpectedType != triggerField.ResultType)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        "Trigger-field binding expected type does not match its result type.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                Result<TriggerPayloadFieldDefinition> fieldValidation =
                    TriggerPayloadFieldValidator.ValidateDeclaration(
                        _triggerSchemas,
                        triggerField.PayloadSchema,
                        triggerField.PayloadSchemaVersion,
                        triggerField.NamespacedFieldId,
                        triggerField.ExpectedType);
                if (!fieldValidation.IsSuccess)
                {
                    return Failure(
                        NormalizeErrorCode(fieldValidation.Error.Code),
                        MapTriggerFieldDiagnosticCode(fieldValidation.Error.Code, isAction: true),
                        AppendDetail(fieldValidation.Error.Message, fieldValidation.Error.Detail),
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                if (parameterDefinition.ValueType != triggerField.ExpectedType)
                {
                    return Failure(
                        ErrorCode.SchemaMismatch,
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        "Trigger-field binding type does not match the action parameter type.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                return null;
            case TargetObjectActionValueBinding:
            case ScopeAnchorActionValueBinding:
            case TriggerSubjectActionValueBinding:
                return null;
            default:
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingUnknown,
                    "Action input binding uses an unknown binding variant.",
                    InputPointer(actionOrdinal, inputIndex),
                    false);
        }
    }

    private static ActionPlanOutcome? ValidateLiteralValue(
        RuleValue value,
        int actionOrdinal,
        int inputIndex,
        WorldId worldId)
    {
        switch (value)
        {
            case BooleanRuleValue:
            case Int64RuleValue:
            case Fixed64RuleValue:
            case Vector3FixedRuleValue:
                return null;
            case StringIdRuleValue stringValue:
                if (string.IsNullOrWhiteSpace(stringValue.Value))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
                        "Literal string identifier value is empty.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                return null;
            case ObjectRefRuleValue objectValue:
                Result<Unit> referenceValidation = ValidateObjectRefStructure(objectValue.Value);
                if (!referenceValidation.IsSuccess)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
                        "Literal object reference is not a complete ObjectRef.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                if (objectValue.Value.World != worldId)
                {
                    return Failure(
                        ErrorCode.WrongWorld,
                        RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
                        "Literal object reference belongs to a different world.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                return null;
            case EnumIdRuleValue enumValue:
                if (string.IsNullOrWhiteSpace(enumValue.EnumNamespace) ||
                    string.IsNullOrWhiteSpace(enumValue.Value))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
                        "Literal enum identifier requires a namespace and value.",
                        InputPointer(actionOrdinal, inputIndex),
                        false);
                }

                return null;
            default:
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
                    "Literal action input binding contains an unsupported rule value variant.",
                    InputPointer(actionOrdinal, inputIndex),
                    false);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private BindingResolution ResolveBinding(
        ActionValueBinding binding,
        int actionOrdinal,
        int inputIndex,
        RuleScope scope,
        ObjectRef target,
        RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        switch (binding)
        {
            case LiteralActionValueBinding literal:
                return BindingResolution.Success(literal.Value);

            case TriggerFieldActionValueBinding triggerField:
                {
                    Result<TriggerPayloadFieldDefinition> fieldValidation =
                        TriggerPayloadFieldValidator.ValidateRead(
                            _triggerSchemas,
                            wakeup.Signal,
                            triggerField.PayloadSchema,
                            triggerField.PayloadSchemaVersion,
                            triggerField.NamespacedFieldId,
                            triggerField.ExpectedType);
                    if (!fieldValidation.IsSuccess)
                    {
                        return BindingResolution.FailureCode(
                            NormalizeErrorCode(fieldValidation.Error.Code),
                            MapTriggerFieldDiagnosticCode(fieldValidation.Error.Code, isAction: true),
                            AppendDetail(fieldValidation.Error.Message, fieldValidation.Error.Detail));
                    }

                    Result<RuleValue> read = context.Query.ReadTriggerField(
                        wakeup.Signal,
                        triggerField.PayloadSchema,
                        triggerField.PayloadSchemaVersion,
                        triggerField.NamespacedFieldId,
                        triggerField.ExpectedType);
                    if (!read.IsSuccess)
                    {
                        return BindingResolution.FailureCode(
                            NormalizeErrorCode(read.Error.Code),
                            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldReadFailed,
                            AppendDetail(read.Error.Message, read.Error.Detail));
                    }

                    Result<RuleValue> decodedValidation =
                        TriggerPayloadFieldValidator.ValidateDecodedValue(fieldValidation.Value, read.Value);
                    if (!decodedValidation.IsSuccess)
                    {
                        return BindingResolution.FailureCode(
                            NormalizeErrorCode(decodedValidation.Error.Code),
                            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldTypeMismatch,
                            AppendDetail(decodedValidation.Error.Message, decodedValidation.Error.Detail));
                    }

                    if (decodedValidation.Value.Type != triggerField.ExpectedType)
                    {
                        return BindingResolution.FailureCode(
                            ErrorCode.SchemaMismatch,
                            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldTypeMismatch,
                            "Trigger-field decoded value type does not match the expected type.");
                    }

                    return BindingResolution.Success(decodedValidation.Value);
                }

            case TargetObjectActionValueBinding:
                {
                    Result<Unit> alive = ValidateBoundObject(
                        target,
                        actionOrdinal,
                        inputIndex,
                        context);
                    return alive.IsSuccess
                        ? BindingResolution.Success(new ObjectRefRuleValue(target))
                        : BindingResolution.FailureCode(
                            alive.Error.Code,
                            MapObjectBindingCode(alive.Error),
                            AppendDetail(alive.Error.Message, alive.Error.Detail));
                }

            case ScopeAnchorActionValueBinding:
                {
                    if (scope.Anchor is not { } anchor)
                    {
                        return BindingResolution.FailureCode(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ActionBindingTargetMissing,
                            "Scope anchor is not present for ScopeAnchorActionValueBinding.");
                    }

                    Result<Unit> alive = ValidateBoundObject(
                        anchor,
                        actionOrdinal,
                        inputIndex,
                        context);
                    return alive.IsSuccess
                        ? BindingResolution.Success(new ObjectRefRuleValue(anchor))
                        : BindingResolution.FailureCode(
                            alive.Error.Code,
                            MapObjectBindingCode(alive.Error),
                            AppendDetail(alive.Error.Message, alive.Error.Detail));
                }

            case TriggerSubjectActionValueBinding:
                {
                    if (wakeup.Signal.Subject is not { } subject)
                    {
                        return BindingResolution.FailureCode(
                            ErrorCode.ValidationFailed,
                            RuleExecutionDiagnosticCodes.ActionBindingTargetMissing,
                            "Trigger signal subject is not present for TriggerSubjectActionValueBinding.");
                    }

                    Result<Unit> alive = ValidateBoundObject(
                        subject,
                        actionOrdinal,
                        inputIndex,
                        context);
                    return alive.IsSuccess
                        ? BindingResolution.Success(new ObjectRefRuleValue(subject))
                        : BindingResolution.FailureCode(
                            alive.Error.Code,
                            MapObjectBindingCode(alive.Error),
                            AppendDetail(alive.Error.Message, alive.Error.Detail));
                }

            default:
                return BindingResolution.FailureCode(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingUnknown,
                    "Action input binding uses an unknown binding variant.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static BindingResolution ResolveObjectBindingCached(
        ref ActionBindingTemplate bindingTemplate,
        int actionOrdinal,
        RuleScope scope,
        ObjectRef target,
        RuleWakeup wakeup,
        in RuleEvaluationContext context,
        out ResolvedActionParameter? cachedParameter,
        out ObjectRef resolvedTarget)
    {
        cachedParameter = null;
        resolvedTarget = default;
        ObjectRef reference;
        if (bindingTemplate.Binding is TargetObjectActionValueBinding)
        {
            reference = target;
        }
        else if (bindingTemplate.Binding is ScopeAnchorActionValueBinding)
        {
            if (scope.Anchor is not { } anchor)
            {
                return BindingResolution.FailureCode(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingTargetMissing,
                    "Scope anchor is not present for ScopeAnchorActionValueBinding.");
            }

            reference = anchor;
        }
        else
        {
            if (wakeup.Signal.Subject is not { } subject)
            {
                return BindingResolution.FailureCode(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingTargetMissing,
                    "Trigger signal subject is not present for TriggerSubjectActionValueBinding.");
            }

            reference = subject;
        }

        Result<Unit> alive = ValidateBoundObject(
            reference,
            actionOrdinal,
            bindingTemplate.InputIndex,
            context);
        if (!alive.IsSuccess)
        {
            return BindingResolution.FailureCode(
                alive.Error.Code,
                MapObjectBindingCode(alive.Error),
                AppendDetail(alive.Error.Message, alive.Error.Detail));
        }

        CachedObjectResolution? cached = Volatile.Read(ref bindingTemplate.Cache);
        if (cached is null || cached.Target != reference)
        {
            RuleValue value = new ObjectRefRuleValue(reference);
            cached = new CachedObjectResolution(
                reference,
                new ResolvedActionParameter(bindingTemplate.ParameterId, value));
            Volatile.Write(ref bindingTemplate.Cache, cached);
        }

        cachedParameter = cached.Parameter;
        resolvedTarget = reference;
        return BindingResolution.Success(cached.Parameter.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Result<Unit> ValidateBoundObject(
        ObjectRef reference,
        int actionOrdinal,
        int inputIndex,
        in RuleEvaluationContext context)
    {
        Result<Unit> structure = ValidateObjectRefStructure(reference);
        if (!structure.IsSuccess)
        {
            string pointer = InputPointer(actionOrdinal, inputIndex);
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                structure.Error.Message,
                "Binding=" + pointer + "; " + structure.Error.Detail));
        }

        if (reference.World != context.WorldId)
        {
            string pointer = InputPointer(actionOrdinal, inputIndex);
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Bound object reference belongs to a different world than the evaluation context.",
                "Binding=" + pointer + "."));
        }

        Result<bool> alive = context.Query.IsAlive(reference);
        if (!alive.IsSuccess)
        {
            string pointer = InputPointer(actionOrdinal, inputIndex);
            return Result<Unit>.Failure(new GsrError(
                NormalizeErrorCode(alive.Error.Code),
                AppendDetail(alive.Error.Message, alive.Error.Detail),
                "AliveQuery=" + pointer + "."));
        }

        if (!alive.Value)
        {
            string pointer = InputPointer(actionOrdinal, inputIndex);
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Bound object reference is not alive.",
                "Binding=" + pointer + "."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Result<Unit> ValidateObjectRefStructure(ObjectRef reference)
    {
        if (reference.World.IsEmpty ||
            string.IsNullOrWhiteSpace(reference.Kind.Value) ||
            reference.Id.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "ObjectRef is not structurally complete."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static string MapObjectBindingCode(GsrError error)
    {
        if (error.Code == ErrorCode.WrongWorld)
        {
            return RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch;
        }

        if (error.Code == ErrorCode.NotFound)
        {
            return RuleExecutionDiagnosticCodes.ActionBindingObjectNotAlive;
        }

        if (!string.IsNullOrEmpty(error.Detail) &&
            error.Detail.StartsWith("AliveQuery=", StringComparison.Ordinal))
        {
            return RuleExecutionDiagnosticCodes.ActionBindingAliveQueryFailed;
        }

        return RuleExecutionDiagnosticCodes.ActionBindingTargetInvalid;
    }

    private static string MapTriggerFieldDiagnosticCode(ErrorCode errorCode, bool isAction)
    {
        return errorCode switch
        {
            ErrorCode.SchemaMismatch => isAction
                ? RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldSchemaMismatch
                : RuleExecutionDiagnosticCodes.ConditionTriggerFieldSchemaMismatch,
            ErrorCode.NotFound => isAction
                ? RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldNotFound
                : RuleExecutionDiagnosticCodes.ConditionTriggerFieldNotFound,
            _ => isAction
                ? RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldInvalid
                : RuleExecutionDiagnosticCodes.ConditionTriggerFieldInvalid,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string ActionPointer(int actionOrdinal)
        => "/actions/" + actionOrdinal.ToString(CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string InputPointer(int actionOrdinal, int inputIndex)
        => ActionPointer(actionOrdinal) + "/inputs/" + inputIndex.ToString(CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string CommandPointer(int actionOrdinal, int commandIndex)
        => ActionPointer(actionOrdinal) + "/commands/" + commandIndex.ToString(CultureInfo.InvariantCulture);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static ActionPlanOutcome Failure(
        ErrorCode errorCode,
        string diagnosticCode,
        string message,
        string pointer,
        bool requiresRuleFault)
    {
        return new ActionPlanOutcome(
            null,
            Array.AsReadOnly(new[] { new RuleDiagnostic(diagnosticCode, message, pointer, true) }),
            errorCode,
            requiresRuleFault);
    }

    private static ErrorCode NormalizeErrorCode(ErrorCode errorCode)
        => errorCode == ErrorCode.None ? ErrorCode.InternalError : errorCode;

    private static string AppendDetail(string message, string? detail)
        => string.IsNullOrWhiteSpace(detail) ? message : message + " " + detail;

    private readonly struct LiteralObjectCheck
    {
        public LiteralObjectCheck(int inputIndex, ObjectRef reference)
        {
            InputIndex = inputIndex;
            Reference = reference;
        }

        public int InputIndex { get; }

        public ObjectRef Reference { get; }
    }

    private struct ActionBindingTemplate
    {
        public ActionBindingTemplate(
            string parameterId,
            ActionValueBinding binding,
            int inputIndex,
            RuleValueType expectedType,
            ResolvedActionParameter? literalResolved)
        {
            ParameterId = parameterId;
            Binding = binding;
            InputIndex = inputIndex;
            ExpectedType = expectedType;
            LiteralResolved = literalResolved;
            Cache = null;
        }

        public string ParameterId { get; }

        public ActionValueBinding Binding { get; }

        public int InputIndex { get; }

        public RuleValueType ExpectedType { get; }

        public ResolvedActionParameter? LiteralResolved { get; }

        public CachedObjectResolution? Cache;
    }

    private sealed class CachedObjectResolution
    {
        public CachedObjectResolution(ObjectRef target, ResolvedActionParameter parameter)
        {
            Target = target;
            Parameter = parameter;
        }

        public ObjectRef Target { get; }

        public ResolvedActionParameter Parameter { get; }
    }

    private sealed class CachedParameterView
    {
        public CachedParameterView(ObjectRef target, IReadOnlyList<ResolvedActionParameter> parameters)
        {
            Target = target;
            Parameters = parameters;
        }

        public ObjectRef Target { get; }

        public IReadOnlyList<ResolvedActionParameter> Parameters { get; }
    }

    private sealed class ActionTemplate
    {
        public ActionTemplate(
            ActionBindingTemplate[] bindings,
            LiteralObjectCheck[] literalObjectChecks,
            IReadOnlyList<ResolvedActionParameter>? fixedParameters,
            bool canCacheObjectParameters,
            int objectBindingIndex)
        {
            Bindings = bindings;
            LiteralObjectChecks = literalObjectChecks;
            FixedParameters = fixedParameters;
            CanCacheObjectParameters = canCacheObjectParameters;
            ObjectBindingIndex = objectBindingIndex;
        }

        public ActionBindingTemplate[] Bindings { get; }

        public LiteralObjectCheck[] LiteralObjectChecks { get; }

        public IReadOnlyList<ResolvedActionParameter>? FixedParameters { get; }

        public bool CanCacheObjectParameters { get; }

        public int ObjectBindingIndex { get; }

        public CachedParameterView? CachedParameterView;

        public IRuleActionProvider? Provider;
    }

    private readonly record struct BindingResolution(
        RuleValue? Value,
        RuleDiagnostic? Diagnostic,
        ErrorCode ErrorCode)
    {
        public bool IsSuccess => Diagnostic is null && ErrorCode == ErrorCode.None;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static BindingResolution Success(RuleValue value)
            => new(value, null, ErrorCode.None);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static BindingResolution FailureCode(ErrorCode errorCode, string diagnosticCode, string message)
            => new(null, new RuleDiagnostic(diagnosticCode, message, "/binding", true), errorCode);
    }
}
