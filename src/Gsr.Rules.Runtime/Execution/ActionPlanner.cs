using System.Globalization;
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
    public bool IsSuccess => PlannedAction is not null &&
        ErrorCode == ErrorCode.None &&
        Diagnostics.All(static diagnostic => !diagnostic.IsError);
}

/// <summary>
/// Validates an <see cref="ActionNode"/> against <see cref="IActionParameterSchemaRegistry"/>, resolves every
/// closed <see cref="ActionValueBinding"/> into <see cref="RuleValue"/>, and invokes the registered
/// <see cref="IRuleActionProvider"/> exactly once to obtain typed <see cref="ICommand"/> values. The planner never
/// writes world state and returns resolved parameters in the schema's declared parameter order.
/// </summary>
public sealed class ActionPlanner
{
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

    public ActionPlanOutcome Plan(
        ActionNode? action,
        int actionOrdinal,
        RuleScope? scope,
        ObjectRef target,
        RuleWakeup? wakeup,
        in RuleEvaluationContext context,
        int maximumCommands = int.MaxValue)
    {
        string actionPointer = "/actions/" + actionOrdinal.ToString(CultureInfo.InvariantCulture);
        if (action is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionNull,
                "Action node is null.",
                actionPointer,
                false);
        }

        if (actionOrdinal < 0)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Action ordinal must be non-negative.",
                actionPointer,
                false);
        }

        if (maximumCommands < 0)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Maximum command budget must be non-negative.",
                actionPointer,
                false);
        }

        if (scope is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule scope is null.",
                actionPointer,
                false);
        }

        if (wakeup is null || wakeup.Signal is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule wakeup or trigger signal is null.",
                actionPointer,
                false);
        }

        if (context is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ContextNull,
                "Rule evaluation context is null.",
                actionPointer,
                false);
        }

        if (context.WorldId.IsEmpty || context.SimulationTick < 0 || context.Query is null)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule evaluation context is invalid.",
                actionPointer,
                false);
        }

        if (wakeup.RuleInstanceId.IsEmpty)
        {
            return Failure(
                ErrorCode.InvalidArgument,
                RuleExecutionDiagnosticCodes.ActionInvalidArgument,
                "Rule wakeup instance identifier is empty.",
                actionPointer,
                false);
        }

        Result<Unit> targetValidation = ValidateObjectRefStructure(target);
        if (!targetValidation.IsSuccess)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionBindingTargetInvalid,
                targetValidation.Error.Message,
                actionPointer,
                false);
        }

        if (target.World != context.WorldId)
        {
            return Failure(
                ErrorCode.WrongWorld,
                RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
                "Action target belongs to a different world than the evaluation context.",
                actionPointer,
                false);
        }

        Result<ActionParameterSchemaDefinition> schemaResult =
            _actionSchemas.Get(action.Kind, action.Schema, action.SchemaVersion);
        if (!schemaResult.IsSuccess)
        {
            return Failure(
                NormalizeErrorCode(schemaResult.Error.Code),
                RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
                AppendDetail(schemaResult.Error.Message, schemaResult.Error.Detail),
                actionPointer + "/schema",
                false);
        }

        ActionParameterSchemaDefinition schema = schemaResult.Value;
        if (schema is null)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
                "Action parameter schema lookup returned a null definition.",
                actionPointer + "/schema",
                false);
        }

        IReadOnlyList<ActionParameterBinding>? inputs = action.Inputs;
        if (inputs is null)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
                "Action input binding list is null.",
                actionPointer + "/inputs",
                false);
        }

        Result<Dictionary<string, ActionParameterDefinition>> parametersResult =
            BuildParameterMap(schema);
        if (!parametersResult.IsSuccess)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
                parametersResult.Error.Message,
                actionPointer + "/schema/parameters",
                false);
        }

        Dictionary<string, ActionParameterDefinition> parametersById = parametersResult.Value;
        Dictionary<string, ActionParameterBinding> bindingsByParameter = new(StringComparer.Ordinal);
        Dictionary<string, int> bindingIndexes = new(StringComparer.Ordinal);
        for (int index = 0; index < inputs.Count; index++)
        {
            string inputPointer = actionPointer + "/inputs/" + index.ToString(CultureInfo.InvariantCulture);
            ActionParameterBinding? binding = inputs[index];
            if (binding is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
                    "Action input binding is null.",
                    inputPointer,
                    false);
            }

            string parameterId = binding.NamespacedParameterId;
            if (string.IsNullOrWhiteSpace(parameterId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingParameterIdInvalid,
                    "Action input binding parameter identifier is empty.",
                    inputPointer,
                    false);
            }

            if (bindingsByParameter.ContainsKey(parameterId))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    RuleExecutionDiagnosticCodes.ActionBindingDuplicate,
                    "Action input parameter is bound more than once.",
                    inputPointer,
                    false);
            }

            if (!parametersById.TryGetValue(parameterId, out ActionParameterDefinition? parameterDefinition))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingParameterUnknown,
                    "Action input binding references an undefined parameter.",
                    inputPointer,
                    false);
            }

            if (binding.Value is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
                    "Action input binding value is null.",
                    inputPointer,
                    false);
            }

            if (binding.Value.ResultType != parameterDefinition.ValueType)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                    "Action input binding type does not match the parameter type.",
                    inputPointer,
                    false);
            }

            ActionPlanOutcome? bindingFailure = ValidateBindingSyntax(
                binding.Value,
                parameterDefinition,
                inputPointer,
                context.WorldId);
            if (bindingFailure is not null)
            {
                return bindingFailure;
            }

            bindingsByParameter.Add(parameterId, binding);
            bindingIndexes.Add(parameterId, index);
        }

        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition parameter = schema.Parameters[index];
            if (parameter.IsRequired && !bindingsByParameter.ContainsKey(parameter.NamespacedParameterId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingRequiredMissing,
                    "Required action input parameter is missing.",
                    actionPointer + "/inputs",
                    false);
            }
        }

        Result<Unit> sharedValidation =
            ActionParameterBindingValidator.Validate(action, _actionSchemas, _triggerSchemas);
        if (!sharedValidation.IsSuccess)
        {
            string code = sharedValidation.Error.Code switch
            {
                ErrorCode.DuplicateIdentity => RuleExecutionDiagnosticCodes.ActionBindingDuplicate,
                ErrorCode.SchemaMismatch => RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                _ => RuleExecutionDiagnosticCodes.ActionBindingValidationFailed,
            };
            return Failure(
                NormalizeErrorCode(sharedValidation.Error.Code),
                code,
                AppendDetail(sharedValidation.Error.Message, sharedValidation.Error.Detail),
                actionPointer + "/inputs",
                false);
        }

        List<ResolvedActionParameter> resolved = new(schema.Parameters.Count);
        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition parameter = schema.Parameters[index];
            if (!bindingsByParameter.TryGetValue(parameter.NamespacedParameterId, out ActionParameterBinding? binding))
            {
                continue;
            }

            int inputIndex = bindingIndexes[parameter.NamespacedParameterId];
            string inputPointer = actionPointer + "/inputs/" + inputIndex.ToString(CultureInfo.InvariantCulture);
            BindingResolution resolution = ResolveBinding(
                binding.Value!,
                inputPointer,
                scope,
                target,
                wakeup,
                context);
            if (!resolution.IsSuccess)
            {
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
            Result<Unit> valueValidation = RuleValueValidator.Validate(value, parameter.ValueType);
            if (!valueValidation.IsSuccess)
            {
                return Failure(
                    NormalizeErrorCode(valueValidation.Error.Code),
                    RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                    AppendDetail(valueValidation.Error.Message, valueValidation.Error.Detail),
                    inputPointer,
                    false);
            }

            resolved.Add(new ResolvedActionParameter(parameter.NamespacedParameterId, value));
        }

        Result<IRuleActionProvider> providerResult =
            _providers.Get(action.Kind, action.Schema, action.SchemaVersion);
        if (!providerResult.IsSuccess)
        {
            return Failure(
                NormalizeErrorCode(providerResult.Error.Code),
                RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
                AppendDetail(providerResult.Error.Message, providerResult.Error.Detail),
                actionPointer + "/provider",
                false);
        }

        IRuleActionProvider provider = providerResult.Value;
        if (provider is null)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
                "Action provider registry returned a null provider.",
                actionPointer + "/provider",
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
                actionPointer + "/provider",
                false);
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
        IReadOnlyList<ResolvedActionParameter> immutableParameters =
            Array.AsReadOnly(resolved.ToArray());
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
                actionPointer + "/provider",
                true);
        }

        if (!providerResultCommands.IsSuccess)
        {
            ErrorCode errorCode = NormalizeErrorCode(providerResultCommands.Error.Code);
            return Failure(
                errorCode,
                RuleExecutionDiagnosticCodes.ActionProviderFailed,
                AppendDetail(providerResultCommands.Error.Message, providerResultCommands.Error.Detail),
                actionPointer + "/provider",
                errorCode != ErrorCode.CoreInvariantViolation);
        }

        IReadOnlyList<ICommand>? commands = providerResultCommands.Value;
        if (commands is null)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                "Action provider returned a null command list.",
                actionPointer + "/commands",
                true);
        }

        HashSet<CommandId> seenCommandIds = new();
        ICommand[] copiedCommands = new ICommand[commands.Count];
        for (int index = 0; index < commands.Count; index++)
        {
            ICommand? command = commands[index];
            string commandPointer = actionPointer + "/commands/" + index.ToString(CultureInfo.InvariantCulture);
            if (command is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                    "Action provider returned a null command.",
                    commandPointer,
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
                    commandPointer,
                    true);
            }

            if (!seenCommandIds.Add(command.Id))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
                    "Action provider returned a duplicated command identifier.",
                    commandPointer,
                    true);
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
                actionPointer + "/commands",
                true);
        }

        PlannedRuleAction planned = new(
            actionOrdinal,
            action.Kind,
            action.Schema,
            action.SchemaVersion,
            target,
            immutableParameters,
            Array.AsReadOnly(copiedCommands));
        return new ActionPlanOutcome(
            planned,
            Array.AsReadOnly(Array.Empty<RuleDiagnostic>()),
            ErrorCode.None,
            false);
    }

    private ActionPlanOutcome? ValidateBindingSyntax(
        ActionValueBinding binding,
        ActionParameterDefinition parameterDefinition,
        string pointer,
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
                        pointer,
                        false);
                }

                if (literal.Value.Type != literal.ResultType)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        "Literal action input binding type does not match its rule value variant.",
                        pointer,
                        false);
                }

                return ValidateLiteralValue(literal.Value, pointer, worldId);
            case TriggerFieldActionValueBinding triggerField:
                if (triggerField.ExpectedType != triggerField.ResultType)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        "Trigger-field binding expected type does not match its result type.",
                        pointer,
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
                        pointer,
                        false);
                }

                if (parameterDefinition.ValueType != triggerField.ExpectedType)
                {
                    return Failure(
                        ErrorCode.SchemaMismatch,
                        RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
                        "Trigger-field binding type does not match the action parameter type.",
                        pointer,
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
                    pointer,
                    false);
        }
    }

    private static ActionPlanOutcome? ValidateLiteralValue(
        RuleValue value,
        string pointer,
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
                        pointer,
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
                        pointer,
                        false);
                }

                if (objectValue.Value.World != worldId)
                {
                    return Failure(
                        ErrorCode.WrongWorld,
                        RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
                        "Literal object reference belongs to a different world.",
                        pointer,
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
                        pointer,
                        false);
                }

                return null;
            default:
                return Failure(
                    ErrorCode.ValidationFailed,
                    RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
                    "Literal action input binding contains an unsupported rule value variant.",
                    pointer,
                    false);
        }
    }

    private BindingResolution ResolveBinding(
        ActionValueBinding binding,
        string pointer,
        RuleScope scope,
        ObjectRef target,
        RuleWakeup wakeup,
        in RuleEvaluationContext context)
    {
        switch (binding)
        {
            case LiteralActionValueBinding literal:
                {
                    ActionPlanOutcome? invalid = ValidateLiteralValue(literal.Value, pointer, context.WorldId);
                    return invalid is null
                        ? BindingResolution.Success(literal.Value)
                        : BindingResolution.FailureCode(
                            invalid.ErrorCode,
                            invalid.Diagnostics[0].Code,
                            invalid.Diagnostics[0].Message);
                }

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
                    Result<Unit> alive = ValidateBoundObject(target, pointer, context);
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

                    Result<Unit> alive = ValidateBoundObject(anchor, pointer, context);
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

                    Result<Unit> alive = ValidateBoundObject(subject, pointer, context);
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

    private static Result<Unit> ValidateBoundObject(
        ObjectRef reference,
        string pointer,
        in RuleEvaluationContext context)
    {
        Result<Unit> structure = ValidateObjectRefStructure(reference);
        if (!structure.IsSuccess)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                structure.Error.Message,
                "Binding=" + pointer + "; " + structure.Error.Detail));
        }

        if (reference.World != context.WorldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Bound object reference belongs to a different world than the evaluation context.",
                "Binding=" + pointer + "."));
        }

        Result<bool> alive = context.Query.IsAlive(reference);
        if (!alive.IsSuccess)
        {
            return Result<Unit>.Failure(new GsrError(
                NormalizeErrorCode(alive.Error.Code),
                AppendDetail(alive.Error.Message, alive.Error.Detail),
                "AliveQuery=" + pointer + "."));
        }

        if (!alive.Value)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Bound object reference is not alive.",
                "Binding=" + pointer + "."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Dictionary<string, ActionParameterDefinition>> BuildParameterMap(
        ActionParameterSchemaDefinition schema)
    {
        if (schema.Parameters is null)
        {
            return Result<Dictionary<string, ActionParameterDefinition>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action parameter schema parameter list is null."));
        }

        Dictionary<string, ActionParameterDefinition> map = new(StringComparer.Ordinal);
        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition? parameter = schema.Parameters[index];
            if (parameter is null ||
                string.IsNullOrWhiteSpace(parameter.NamespacedParameterId) ||
                !map.TryAdd(parameter.NamespacedParameterId, parameter))
            {
                return Result<Dictionary<string, ActionParameterDefinition>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter schema contains an invalid or duplicated parameter definition.",
                    "Index=" + index.ToString(CultureInfo.InvariantCulture) + "."));
            }
        }

        return Result<Dictionary<string, ActionParameterDefinition>>.Success(map);
    }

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

    private readonly record struct BindingResolution(
        RuleValue? Value,
        RuleDiagnostic? Diagnostic,
        ErrorCode ErrorCode)
    {
        public bool IsSuccess => Diagnostic is null && ErrorCode == ErrorCode.None;

        public static BindingResolution Success(RuleValue value)
            => new(value, null, ErrorCode.None);

        public static BindingResolution FailureCode(ErrorCode errorCode, string diagnosticCode, string message)
            => new(null, new RuleDiagnostic(diagnosticCode, message, "/binding", true), errorCode);
    }
}
