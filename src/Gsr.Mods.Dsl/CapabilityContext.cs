using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Rules.Abstractions;

namespace Gsr.Mods.Dsl;

/// <summary>
/// Deterministic per-execution budget counter for instruction, target, command, and event budgets. The context is
/// intentionally not thread-safe; one instance belongs to one rule execution flow. Consumption never overflows or
/// mutates counters on failure.
/// </summary>
public sealed class RuleBudgetContext
{
    private readonly RuleExecutionBudget _limits;
    private int _remainingInstructions;
    private int _remainingTargets;
    private int _remainingCommands;
    private int _remainingEvents;

    public RuleBudgetContext(RuleExecutionBudget limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (limits.MaxInstructions < 0 ||
            limits.MaxTargets < 0 ||
            limits.MaxCommands < 0 ||
            limits.MaxEvents < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                limits,
                "Rule execution budget limits must be non-negative.");
        }

        _limits = limits;
        _remainingInstructions = limits.MaxInstructions;
        _remainingTargets = limits.MaxTargets;
        _remainingCommands = limits.MaxCommands;
        _remainingEvents = limits.MaxEvents;
    }

    public RuleExecutionBudget Limits => _limits;

    public int RemainingInstructions => _remainingInstructions;

    public int RemainingTargets => _remainingTargets;

    public int RemainingCommands => _remainingCommands;

    public int RemainingEvents => _remainingEvents;

    public int UsedInstructions => _limits.MaxInstructions - _remainingInstructions;

    public int UsedTargets => _limits.MaxTargets - _remainingTargets;

    public int UsedCommands => _limits.MaxCommands - _remainingCommands;

    public int UsedEvents => _limits.MaxEvents - _remainingEvents;

    public Result<Unit> ConsumeInstructions(int count = 1)
        => Consume(ref _remainingInstructions, count, "Instruction");

    public Result<Unit> ConsumeTargets(int count = 1)
        => Consume(ref _remainingTargets, count, "Target");

    public Result<Unit> ConsumeCommands(int count = 1)
        => Consume(ref _remainingCommands, count, "Command");

    public Result<Unit> ConsumeEvents(int count = 1)
        => Consume(ref _remainingEvents, count, "Event");

    /// <summary>Checks a whole batch demand without mutating counters.</summary>
    public Result<Unit> CheckAvailable(int instructions, int targets, int commands, int events)
    {
        if (instructions < 0 || targets < 0 || commands < 0 || events < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Budget demand counts must be non-negative."));
        }

        if (instructions > _remainingInstructions)
        {
            return BudgetFailure("Instruction", instructions, _remainingInstructions);
        }

        if (targets > _remainingTargets)
        {
            return BudgetFailure("Target", targets, _remainingTargets);
        }

        if (commands > _remainingCommands)
        {
            return BudgetFailure("Command", commands, _remainingCommands);
        }

        if (events > _remainingEvents)
        {
            return BudgetFailure("Event", events, _remainingEvents);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Atomically consumes a whole batch demand; on any exceedance no counter changes.</summary>
    public Result<Unit> ConsumeBatch(int instructions, int targets, int commands, int events)
    {
        Result<Unit> check = CheckAvailable(instructions, targets, commands, events);
        if (!check.IsSuccess)
        {
            return check;
        }

        _remainingInstructions -= instructions;
        _remainingTargets -= targets;
        _remainingCommands -= commands;
        _remainingEvents -= events;
        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> Consume(ref int remaining, int count, string resource)
    {
        if (count < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                FormattableString.Invariant(
                    $"{resource} budget consumption must be non-negative.")));
        }

        if (count == 0)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (count > remaining)
        {
            return BudgetFailure(resource, count, remaining);
        }

        remaining -= count;
        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> BudgetFailure(string resource, int requested, int remaining)
    {
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.BudgetExceeded,
            FormattableString.Invariant(
                $"{resource} budget exceeded: requested {requested}, remaining {remaining}.")));
    }
}

/// <summary>
/// Strongly typed command output port for capability-scoped action bindings. Implementations should stage or
/// commit commands atomically; the commit coordinator or composition layer supplies the adapter. No world state
/// is written directly by this port.
/// </summary>
public interface ICapabilityCommandSink
{
    Result<Unit> AddBatch(IReadOnlyList<ICommand> commands);
}

/// <summary>
/// Adapter from a command proposal sink to <see cref="ICapabilityCommandSink"/>. It pre-validates the whole batch
/// for null commands before calling the sink, then forwards commands in order and propagates the first failure.
/// Because <see cref="ICommandProposalSink"/> has a single-command API, hosts that require atomic multi-command
/// rollback should provide a transactional <see cref="ICapabilityCommandSink"/> directly.
/// </summary>
public sealed class CommandProposalSinkAdapter : ICapabilityCommandSink
{
    private readonly ICommandProposalSink _sink;

    public CommandProposalSinkAdapter(ICommandProposalSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        _sink = sink;
    }

    public Result<Unit> AddBatch(IReadOnlyList<ICommand> commands)
    {
        if (commands is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Command batch is null."));
        }

        for (int index = 0; index < commands.Count; index++)
        {
            if (commands[index] is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Command batch contains a null command."));
            }
        }

        for (int index = 0; index < commands.Count; index++)
        {
            Result<Unit> addResult = _sink.Add(commands[index]);
            if (!addResult.IsSuccess)
            {
                return Result<Unit>.Failure(addResult.Error);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>
/// Runtime capability and identity context for executing L1 rule actions. It carries ModId/RuleInstanceId/
/// CausalityId/budget, holds an immutable host-granted capability set, and wraps action provider invocation so
/// providers can only return typed commands through a command sink.
/// </summary>
/// <remarks>
/// Security checklist enforced by this type:
/// <list type="bullet">
/// <item>Only host-authority <see cref="CapabilityGrant"/> entries are accepted; a Mod identifier cannot grant
/// itself capabilities and the granted set has no mutation API.</item>
/// <item>Unknown or ungranted capabilities are rejected with explicit Result failures before provider execution.</item>
/// <item>Provider kind/schema/version metadata and resolved inputs are validated before <c>BuildCommands</c>.</item>
/// <item>Instruction/target/command/event budgets are decremented deterministically; exhaustion returns
/// <see cref="ErrorCode.BudgetExceeded"/> without partial command submission or counter overrun.</item>
/// <item>No reflection, file/network/process IO, arbitrary CLR/script execution, delegate persistence, wall clock,
/// random, Guid, or unbounded loops are used; actions only propose commands to the injected sink and never write
/// world or domain storage directly.</item>
/// </list>
/// </remarks>
public sealed class CapabilityContext
{
    private readonly HashSet<string> _granted;
    private readonly HashSet<string>? _known;
    private readonly IReadOnlyList<string> _grantedSorted;

    private CapabilityContext(
        string modId,
        StableId ruleInstanceId,
        CausalityId causalityId,
        RuleBudgetContext budget,
        HashSet<string> granted,
        HashSet<string>? known)
    {
        ModId = modId;
        RuleInstanceId = ruleInstanceId;
        CausalityId = causalityId;
        Budget = budget;
        _granted = granted;
        _known = known;
        string[] sorted = granted.ToArray();
        Array.Sort(sorted, StringComparer.Ordinal);
        _grantedSorted = Array.AsReadOnly(sorted);
    }

    public string ModId { get; }

    public StableId RuleInstanceId { get; }

    public CausalityId CausalityId { get; }

    public RuleBudgetContext Budget { get; }

    /// <summary>Immutable snapshot of granted capability identifiers in ordinal order.</summary>
    public IReadOnlyList<string> GrantedCapabilities => _grantedSorted;

    public bool HasCapability(string? capabilityId)
    {
        if (!DslIdentifiers.IsCanonicalCapability(capabilityId) || capabilityId is null)
        {
            return false;
        }

        return _granted.Contains(capabilityId);
    }

    public Result<Unit> RequireCapability(string? capabilityId)
    {
        if (!DslIdentifiers.IsCanonicalCapability(capabilityId) || capabilityId is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Capability identifier is empty or not canonical."));
        }

        if (_granted.Contains(capabilityId))
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (_known is not null && !_known.Contains(capabilityId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                FormattableString.Invariant(
                    $"Capability '{capabilityId}' is not known to the host.")));
        }

        return Result<Unit>.Failure(new GsrError(
            ErrorCode.PermissionDenied,
            FormattableString.Invariant(
                $"Capability '{capabilityId}' is not granted to Mod '{ModId}'.")));
    }

    /// <summary>Builds a capability context from explicit host grants and an optional known-capability set.</summary>
    public static Result<CapabilityContext> Create(
        string? modId,
        StableId ruleInstanceId,
        CausalityId causalityId,
        RuleBudgetContext? budget,
        IEnumerable<CapabilityGrant>? hostGrants,
        IEnumerable<string>? knownCapabilities,
        string? hostAuthorityId)
    {
        if (!DslIdentifiers.IsCanonicalNamespacedId(modId, 128) || modId is null)
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "ModId is empty or not canonical."));
        }

        if (ruleInstanceId.IsEmpty)
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "RuleInstanceId is empty."));
        }

        if (causalityId.Value.IsEmpty)
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "CausalityId is empty."));
        }

        if (budget is null)
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Budget context is null."));
        }

        if (string.IsNullOrWhiteSpace(hostAuthorityId))
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Host capability authority identifier is empty."));
        }

        if (hostGrants is null)
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Host capability grant list is null."));
        }

        HashSet<string>? known = null;
        if (knownCapabilities is not null)
        {
            known = new HashSet<string>(StringComparer.Ordinal);
            foreach (string? capability in knownCapabilities)
            {
                if (!DslIdentifiers.IsCanonicalCapability(capability) || capability is null)
                {
                    return Result<CapabilityContext>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Known capability list contains an invalid capability identifier."));
                }

                known.Add(capability);
            }
        }

        HashSet<string> granted = new(StringComparer.Ordinal);
        HashSet<string> denied = new(StringComparer.Ordinal);
        foreach (CapabilityGrant? grant in hostGrants)
        {
            if (grant is null)
            {
                return Result<CapabilityContext>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Host capability grant list contains a null entry."));
            }

            if (!DslIdentifiers.IsCanonicalCapability(grant.CapabilityId))
            {
                return Result<CapabilityContext>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Host capability grant has an invalid capability identifier."));
            }

            bool authorityMatchesHost = string.Equals(
                grant.GrantedBy,
                hostAuthorityId,
                StringComparison.Ordinal);
            bool authorityMatchesMod = string.Equals(grant.GrantedBy, modId, StringComparison.Ordinal);
            if (!authorityMatchesHost || authorityMatchesMod)
            {
                return Result<CapabilityContext>.Failure(new GsrError(
                    ErrorCode.PermissionDenied,
                    FormattableString.Invariant(
                        $"Capability grant for '{grant.CapabilityId}' has untrusted authority '{grant.GrantedBy ?? "<null>"}'; only host authority '{hostAuthorityId}' may grant capabilities.")));
            }

            if (grant.Granted)
            {
                if (denied.Contains(grant.CapabilityId))
                {
                    return Result<CapabilityContext>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        FormattableString.Invariant(
                            $"Host capability grants conflict for '{grant.CapabilityId}'.")));
                }

                granted.Add(grant.CapabilityId);
            }
            else
            {
                if (granted.Contains(grant.CapabilityId))
                {
                    return Result<CapabilityContext>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        FormattableString.Invariant(
                            $"Host capability grants conflict for '{grant.CapabilityId}'.")));
                }

                denied.Add(grant.CapabilityId);
            }
        }

        return Result<CapabilityContext>.Success(new CapabilityContext(
            modId,
            ruleInstanceId,
            causalityId,
            budget,
            granted,
            known));
    }

    /// <summary>Convenience overload deriving grants and known capabilities from a host capability policy.</summary>
    public static Result<CapabilityContext> Create(
        string? modId,
        StableId ruleInstanceId,
        CausalityId causalityId,
        RuleBudgetContext? budget,
        ModHostCapabilityPolicy? hostPolicy)
    {
        if (hostPolicy is null)
        {
            return Result<CapabilityContext>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Host capability policy is null."));
        }

        return Create(
            modId,
            ruleInstanceId,
            causalityId,
            budget,
            hostPolicy.Grants,
            hostPolicy.KnownCapabilities,
            hostPolicy.HostAuthorityId);
    }

    /// <summary>Builds an action through the provider and proposes its commands to a command proposal sink.</summary>
    public Result<IReadOnlyList<ICommand>> ExecuteAction(
        IRuleActionProvider? provider,
        ActionNode? action,
        IReadOnlyList<ResolvedActionParameter>? inputs,
        in RuleActionExecutionContext context,
        string? requiredCapability,
        ICommandProposalSink? sink,
        int instructionCost = 1,
        int targetCost = 0,
        int eventCost = 0)
    {
        if (sink is null)
        {
            return ActionFailure(new GsrError(
                ErrorCode.InvalidArgument,
                "Command proposal sink is null."));
        }

        Result<PreparedAction> preparedResult = PrepareAction(
            provider,
            action,
            inputs,
            in context,
            requiredCapability,
            instructionCost,
            targetCost,
            eventCost);
        if (!preparedResult.IsSuccess)
        {
            return ActionFailure(preparedResult.Error);
        }

        PreparedAction prepared = preparedResult.Value;
        for (int index = 0; index < prepared.Commands.Count; index++)
        {
            Result<Unit> addResult = sink.Add(prepared.Commands[index]);
            if (!addResult.IsSuccess)
            {
                return ActionFailure(addResult.Error);
            }
        }

        Result<Unit> consumeResult = Budget.ConsumeBatch(
            prepared.InstructionCost,
            prepared.TargetCost,
            prepared.Commands.Count,
            prepared.EventCost);
        if (!consumeResult.IsSuccess)
        {
            return ActionFailure(consumeResult.Error);
        }

        return Result<IReadOnlyList<ICommand>>.Success(prepared.Commands);
    }

    /// <summary>Builds an action through the provider and submits commands atomically to a capability sink.</summary>
    public Result<IReadOnlyList<ICommand>> ExecuteAction(
        IRuleActionProvider? provider,
        ActionNode? action,
        IReadOnlyList<ResolvedActionParameter>? inputs,
        in RuleActionExecutionContext context,
        string? requiredCapability,
        ICapabilityCommandSink? sink,
        int instructionCost = 1,
        int targetCost = 0,
        int eventCost = 0)
    {
        if (sink is null)
        {
            return ActionFailure(new GsrError(
                ErrorCode.InvalidArgument,
                "Capability command sink is null."));
        }

        Result<PreparedAction> preparedResult = PrepareAction(
            provider,
            action,
            inputs,
            in context,
            requiredCapability,
            instructionCost,
            targetCost,
            eventCost);
        if (!preparedResult.IsSuccess)
        {
            return ActionFailure(preparedResult.Error);
        }

        PreparedAction prepared = preparedResult.Value;
        if (prepared.Commands.Count > 0)
        {
            Result<Unit> addResult = sink.AddBatch(prepared.Commands);
            if (!addResult.IsSuccess)
            {
                return ActionFailure(addResult.Error);
            }
        }

        Result<Unit> consumeResult = Budget.ConsumeBatch(
            prepared.InstructionCost,
            prepared.TargetCost,
            prepared.Commands.Count,
            prepared.EventCost);
        if (!consumeResult.IsSuccess)
        {
            return ActionFailure(consumeResult.Error);
        }

        return Result<IReadOnlyList<ICommand>>.Success(prepared.Commands);
    }

    private Result<PreparedAction> PrepareAction(
        IRuleActionProvider? provider,
        ActionNode? action,
        IReadOnlyList<ResolvedActionParameter>? inputs,
        in RuleActionExecutionContext context,
        string? requiredCapability,
        int instructionCost,
        int targetCost,
        int eventCost)
    {
        if (provider is null)
        {
            return PreparedFailure(new GsrError(ErrorCode.InvalidArgument, "Action provider is null."));
        }

        if (action is null)
        {
            return PreparedFailure(new GsrError(ErrorCode.InvalidArgument, "Action node is null."));
        }

        if (string.IsNullOrWhiteSpace(action.Kind.Value) ||
            string.IsNullOrWhiteSpace(action.Schema.Value) ||
            action.SchemaVersion <= 0)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action node metadata is invalid."));
        }

        if (string.IsNullOrWhiteSpace(provider.KindId.Value) ||
            string.IsNullOrWhiteSpace(provider.Schema.Value) ||
            provider.SchemaVersion <= 0)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action provider metadata is invalid."));
        }

        if (provider.KindId != action.Kind ||
            provider.Schema != action.Schema ||
            provider.SchemaVersion != action.SchemaVersion)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Action provider kind/schema/version does not match the action node.",
                FormattableString.Invariant(
                    $"Provider: '{provider.KindId.Value}' '{provider.Schema.Value}'@{provider.SchemaVersion}; Action: '{action.Kind.Value}' '{action.Schema.Value}'@{action.SchemaVersion}.")));
        }

        if (context is null)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action execution context is null."));
        }

        if (context.RuleInstanceId != RuleInstanceId || context.Causality != CausalityId)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule action execution context does not match the capability context identity or causality."));
        }

        Result<Unit> capabilityResult = RequireCapability(requiredCapability);
        if (!capabilityResult.IsSuccess)
        {
            return PreparedFailure(capabilityResult.Error);
        }

        Result<Unit> inputResult = ValidateInputs(inputs);
        if (!inputResult.IsSuccess)
        {
            return PreparedFailure(inputResult.Error);
        }

        if (instructionCost < 0 || targetCost < 0 || eventCost < 0)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action budget demand counts must be non-negative."));
        }

        Result<Unit> precheck = Budget.CheckAvailable(instructionCost, targetCost, 0, eventCost);
        if (!precheck.IsSuccess)
        {
            return PreparedFailure(precheck.Error);
        }

        Result<IReadOnlyList<ICommand>> providerResult;
        try
        {
            providerResult = provider.BuildCommands(action.Parameters, inputs!, in context);
        }
        catch (Exception)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.InternalError,
                "Action provider threw an unexpected exception."));
        }

        if (!providerResult.IsSuccess)
        {
            return PreparedFailure(providerResult.Error);
        }

        IReadOnlyList<ICommand>? commands = providerResult.Value;
        if (commands is null)
        {
            return PreparedFailure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action provider returned a null command list."));
        }

        ICommand[] copied = new ICommand[commands.Count];
        HashSet<CommandId> seenCommandIds = new();
        for (int index = 0; index < commands.Count; index++)
        {
            ICommand? command = commands[index];
            if (command is null)
            {
                return PreparedFailure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action provider returned a null command."));
            }

            if (command.Id.IsEmpty ||
                string.IsNullOrWhiteSpace(command.Schema.Value) ||
                command.SchemaVersion <= 0)
            {
                return PreparedFailure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action provider returned a command with invalid identity metadata."));
            }

            if (!seenCommandIds.Add(command.Id))
            {
                return PreparedFailure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action provider returned a duplicated command identifier."));
            }

            copied[index] = command;
        }

        Result<Unit> commandBudget = Budget.CheckAvailable(
            instructionCost,
            targetCost,
            copied.Length,
            eventCost);
        if (!commandBudget.IsSuccess)
        {
            return PreparedFailure(commandBudget.Error);
        }

        return Result<PreparedAction>.Success(new PreparedAction(
            Array.AsReadOnly(copied),
            instructionCost,
            targetCost,
            eventCost));
    }

    private static Result<Unit> ValidateInputs(IReadOnlyList<ResolvedActionParameter>? inputs)
    {
        if (inputs is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Resolved action inputs are null."));
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter? input = inputs[index];
            if (input is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Resolved action input is null."));
            }

            if (string.IsNullOrWhiteSpace(input.NamespacedParameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Resolved action input parameter identifier is empty."));
            }

            if (!seen.Add(input.NamespacedParameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Resolved action input parameter '{input.NamespacedParameterId}' is duplicated.")));
            }

            if (input.Value is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Resolved action input value is null."));
            }

            Result<Unit> valueResult = RuleValueValidator.Validate(input.Value, input.Value.Type);
            if (!valueResult.IsSuccess)
            {
                return valueResult;
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<IReadOnlyList<ICommand>> ActionFailure(GsrError error)
        => Result<IReadOnlyList<ICommand>>.Failure(error);

    private static Result<PreparedAction> PreparedFailure(GsrError error)
        => Result<PreparedAction>.Failure(error);

    private sealed record PreparedAction(
        IReadOnlyList<ICommand> Commands,
        int InstructionCost,
        int TargetCost,
        int EventCost);
}

/// <summary>
/// L1 action execution binding helper combining <see cref="IRuleActionProvider.BuildCommands"/> with
/// <see cref="CapabilityContext"/>, schema-aware input validation, and a command output sink. It passes the
/// immutable <see cref="RuleActionExecutionContext"/> through unchanged, only proposes commands, never invokes
/// command handlers, and never writes world state.
/// </summary>
/// <remarks>
/// ModId, RuleInstanceId, budget, and capability grants are carried by <see cref="CapabilityContext"/>; the
/// provider receives the fixed <see cref="RuleActionExecutionContext"/> contract (RuleInstanceId/Causality are
/// checked for equality). L2/L3 content is rejected before compilation/execution by the DSL parser and compiler.
/// </remarks>
public sealed class RuleDslExecutionBinder
{
    private readonly IActionParameterSchemaRegistry? _actionParameterSchemas;

    public RuleDslExecutionBinder(IActionParameterSchemaRegistry? actionParameterSchemas = null)
    {
        _actionParameterSchemas = actionParameterSchemas;
    }

    public Result<IReadOnlyList<ICommand>> ExecuteAction(
        CapabilityContext? capabilityContext,
        IRuleActionProvider? provider,
        ActionNode? action,
        IReadOnlyList<ResolvedActionParameter>? inputs,
        in RuleActionExecutionContext context,
        string? requiredCapability,
        ICommandProposalSink? sink,
        int instructionCost = 1,
        int targetCost = 0,
        int eventCost = 0)
    {
        Result<Unit> validation = ValidateBinderArguments(
            capabilityContext,
            provider,
            action,
            inputs,
            in context);
        if (!validation.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(validation.Error);
        }

        return capabilityContext!.ExecuteAction(
            provider,
            action,
            inputs,
            in context,
            requiredCapability,
            sink,
            instructionCost,
            targetCost,
            eventCost);
    }

    public Result<IReadOnlyList<ICommand>> ExecuteAction(
        CapabilityContext? capabilityContext,
        IRuleActionProvider? provider,
        ActionNode? action,
        IReadOnlyList<ResolvedActionParameter>? inputs,
        in RuleActionExecutionContext context,
        string? requiredCapability,
        ICapabilityCommandSink? sink,
        int instructionCost = 1,
        int targetCost = 0,
        int eventCost = 0)
    {
        Result<Unit> validation = ValidateBinderArguments(
            capabilityContext,
            provider,
            action,
            inputs,
            in context);
        if (!validation.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(validation.Error);
        }

        return capabilityContext!.ExecuteAction(
            provider,
            action,
            inputs,
            in context,
            requiredCapability,
            sink,
            instructionCost,
            targetCost,
            eventCost);
    }

    private Result<Unit> ValidateBinderArguments(
        CapabilityContext? capabilityContext,
        IRuleActionProvider? provider,
        ActionNode? action,
        IReadOnlyList<ResolvedActionParameter>? inputs,
        in RuleActionExecutionContext context)
    {
        if (capabilityContext is null)
        {
            return BinderFailure(ErrorCode.InvalidArgument, "Capability context is null.");
        }

        if (provider is null)
        {
            return BinderFailure(ErrorCode.InvalidArgument, "Action provider is null.");
        }

        if (action is null)
        {
            return BinderFailure(ErrorCode.InvalidArgument, "Action node is null.");
        }

        if (context is null)
        {
            return BinderFailure(ErrorCode.InvalidArgument, "Rule action execution context is null.");
        }

        if (context.RuleInstanceId != capabilityContext.RuleInstanceId ||
            context.Causality != capabilityContext.CausalityId)
        {
            return BinderFailure(
                ErrorCode.InvalidArgument,
                "Rule action execution context does not match the capability context identity or causality.");
        }

        if (_actionParameterSchemas is null)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        Result<ActionParameterSchemaDefinition> schemaResult = _actionParameterSchemas.Get(
            action.Kind,
            action.Schema,
            action.SchemaVersion);
        if (!schemaResult.IsSuccess)
        {
            return Result<Unit>.Failure(schemaResult.Error);
        }

        ActionParameterSchemaDefinition schema = schemaResult.Value;
        if (schema is null ||
            schema.Kind != action.Kind ||
            schema.Schema != action.Schema ||
            schema.SchemaVersion != action.SchemaVersion)
        {
            return BinderFailure(
                ErrorCode.SchemaMismatch,
                "Action parameter schema registry returned a mismatched schema definition.");
        }

        return ValidateInputsAgainstSchema(inputs, schema);
    }

    private static Result<Unit> ValidateInputsAgainstSchema(
        IReadOnlyList<ResolvedActionParameter>? inputs,
        ActionParameterSchemaDefinition schema)
    {
        if (inputs is null)
        {
            return BinderFailure(ErrorCode.ValidationFailed, "Resolved action inputs are null.");
        }

        if (schema.Parameters is null)
        {
            return BinderFailure(
                ErrorCode.ValidationFailed,
                "Action parameter schema parameter list is null.");
        }

        Dictionary<string, ActionParameterDefinition> parametersById = new(StringComparer.Ordinal);
        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition? parameter = schema.Parameters[index];
            if (parameter is null ||
                string.IsNullOrWhiteSpace(parameter.NamespacedParameterId) ||
                !parametersById.TryAdd(parameter.NamespacedParameterId, parameter))
            {
                return BinderFailure(
                    ErrorCode.ValidationFailed,
                    "Action parameter schema contains an invalid or duplicated parameter definition.");
            }
        }

        HashSet<string> boundIds = new(StringComparer.Ordinal);
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter? input = inputs[index];
            if (input is null || string.IsNullOrWhiteSpace(input.NamespacedParameterId))
            {
                return BinderFailure(
                    ErrorCode.ValidationFailed,
                    "Resolved action input is null or has an empty parameter identifier.");
            }

            if (!boundIds.Add(input.NamespacedParameterId))
            {
                return BinderFailure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Resolved action input parameter '{input.NamespacedParameterId}' is duplicated."));
            }

            if (!parametersById.TryGetValue(
                    input.NamespacedParameterId,
                    out ActionParameterDefinition? definition))
            {
                return BinderFailure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Resolved action input parameter '{input.NamespacedParameterId}' is not defined by the action schema."));
            }

            if (input.Value is null)
            {
                return BinderFailure(ErrorCode.ValidationFailed, "Resolved action input value is null.");
            }

            Result<Unit> typeResult = RuleValueValidator.Validate(input.Value, definition.ValueType);
            if (!typeResult.IsSuccess)
            {
                return typeResult;
            }
        }

        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition parameter = schema.Parameters[index];
            if (parameter.IsRequired && !boundIds.Contains(parameter.NamespacedParameterId))
            {
                return BinderFailure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Required action input parameter '{parameter.NamespacedParameterId}' is missing."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> BinderFailure(ErrorCode code, string message)
        => Result<Unit>.Failure(new GsrError(code, message));
}
