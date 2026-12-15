using System.Collections.ObjectModel;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Rules.Abstractions;

/// <summary>Stable registered trigger kind identifier.</summary>
public readonly record struct TriggerKindId(string Value);

/// <summary>Stable registered action kind identifier.</summary>
public readonly record struct ActionKindId(string Value);

/// <summary>Stable registered target resolver identifier.</summary>
public readonly record struct TargetResolverId(string Value);

/// <summary>Static dependency kind used by compiled rule plans without referencing scheduling types.</summary>
public enum RuleDependencyKind : byte
{
    Attribute = 1,
    Field = 2,
    Relation = 3,
    Tag = 4,
    Spatial = 5,
    Event = 6,
    Timer = 7,
    Global = 8,
}

/// <summary>
/// Namespaced rule dependency key. This type intentionally belongs to Rules.Abstractions and never references
/// scheduling resource keys, avoiding a reverse or circular assembly dependency.
/// </summary>
public readonly record struct RuleDependencyKey(RuleDependencyKind Kind, string NamespacedKey);

/// <summary>Typed trigger plan with a stable trigger kind and schema-versioned typed parameter bytes.</summary>
public sealed record TriggerPlan(
    TriggerKindId Kind,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Parameters)
{
    private readonly ReadOnlyMemory<byte> _parameters = Parameters.ToArray();

    public ReadOnlyMemory<byte> Parameters
    {
        get => _parameters;
        init => _parameters = value.ToArray();
    }

    public bool Equals(TriggerPlan? other)
    {
        return other is not null &&
            Kind == other.Kind &&
            Schema == other.Schema &&
            SchemaVersion == other.SchemaVersion &&
            RuleContractCopy.PayloadEquals(_parameters, other._parameters);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Kind);
        hash.Add(Schema);
        hash.Add(SchemaVersion);
        hash.Add(RuleContractCopy.PayloadHashCode(_parameters));
        return hash.ToHashCode();
    }
}

/// <summary>Typed target query plan with resolver kind, schema-versioned parameters, and deterministic cap.</summary>
public sealed record TargetQueryPlan(
    TargetResolverId Resolver,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Parameters,
    int MaxTargets,
    TargetBindingMode BindingMode)
{
    private readonly ReadOnlyMemory<byte> _parameters = Parameters.ToArray();

    public ReadOnlyMemory<byte> Parameters
    {
        get => _parameters;
        init => _parameters = value.ToArray();
    }

    public bool Equals(TargetQueryPlan? other)
    {
        return other is not null &&
            Resolver == other.Resolver &&
            Schema == other.Schema &&
            SchemaVersion == other.SchemaVersion &&
            RuleContractCopy.PayloadEquals(_parameters, other._parameters) &&
            MaxTargets == other.MaxTargets &&
            BindingMode == other.BindingMode;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Resolver);
        hash.Add(Schema);
        hash.Add(SchemaVersion);
        hash.Add(RuleContractCopy.PayloadHashCode(_parameters));
        hash.Add(MaxTargets);
        hash.Add(BindingMode);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable resolved target set captured at a simulation tick together with the deterministic query-plan hash
/// of the resolution inputs. Targets are stored in canonical registry order and never expose mutable arrays.
/// </summary>
public sealed record TargetSnapshot(long CapturedTick, IReadOnlyList<ObjectRef> Targets, string QueryPlanHash)
{
    private readonly IReadOnlyList<ObjectRef>? _targets = RuleContractCopy.ReadOnlyList(Targets);

    public IReadOnlyList<ObjectRef> Targets
    {
        get => _targets!;
        init => _targets = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(TargetSnapshot? other)
    {
        return other is not null &&
            CapturedTick == other.CapturedTick &&
            RuleContractCopy.ListEquals(_targets, other._targets) &&
            string.Equals(QueryPlanHash, other.QueryPlanHash, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(CapturedTick);
        hash.Add(RuleContractCopy.ListHashCode(_targets));
        hash.Add(QueryPlanHash, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>
/// API-RULE-004 target resolver contract. Implementations resolve a read-only target snapshot from a typed query
/// plan, scope, wakeup, and query context without mutating world state or query state.
/// </summary>
public interface ITargetResolver
{
    TargetResolverId ResolverKindId { get; }

    Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query);
}

/// <summary>Stable trigger index subscription key bound to one rule instance.</summary>
public sealed record TriggerSubscription(TriggerPlan Plan, string StableSubscriptionKey);

/// <summary>Immutable trigger signal delivered to rule instances and query contexts.</summary>
public sealed record TriggerSignal(
    TriggerKindId Kind,
    long SimulationTick,
    TimePoint? Time,
    EventId? EventId,
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    ReadOnlyMemory<byte> Payload,
    ObjectRef? Subject,
    CausalityId Causality)
{
    private readonly ReadOnlyMemory<byte> _payload = Payload.ToArray();

    public ReadOnlyMemory<byte> Payload
    {
        get => _payload;
        init => _payload = value.ToArray();
    }

    public bool Equals(TriggerSignal? other)
    {
        return other is not null &&
            Kind == other.Kind &&
            SimulationTick == other.SimulationTick &&
            Time == other.Time &&
            EventId == other.EventId &&
            PayloadSchema == other.PayloadSchema &&
            PayloadSchemaVersion == other.PayloadSchemaVersion &&
            RuleContractCopy.PayloadEquals(_payload, other._payload) &&
            Subject == other.Subject &&
            Causality == other.Causality;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Kind);
        hash.Add(SimulationTick);
        hash.Add(Time);
        hash.Add(EventId);
        hash.Add(PayloadSchema);
        hash.Add(PayloadSchemaVersion);
        hash.Add(RuleContractCopy.PayloadHashCode(_payload));
        hash.Add(Subject);
        hash.Add(Causality);
        return hash.ToHashCode();
    }
}

/// <summary>Typed wakeup pairing one rule instance with the trigger signal being evaluated.</summary>
public sealed record RuleWakeup(StableId RuleInstanceId, TriggerSignal Signal);

/// <summary>
/// API-RULE-003 trigger index contract. Subscriptions are keyed per rule instance by a stable subscription
/// key and expose deterministic candidate lookup for one immutable trigger signal.
/// </summary>
public interface ITriggerIndex
{
    Result<Unit> Subscribe(StableId ruleInstanceId, TriggerSubscription subscription);

    Result<Unit> Unsubscribe(StableId ruleInstanceId, string stableSubscriptionKey);

    IReadOnlyList<StableId> FindCandidates(in TriggerSignal signal);
}

/// <summary>
/// API-RULE-003 rule instance store contract. Mutations are explicit Result outcomes; compare-and-update
/// prevents stale state from overwriting newer instance records.
/// </summary>
public interface IRuleInstanceStore
{
    Result<RuleInstanceRecord> Get(StableId instanceId);

    Result<Unit> Add(RuleInstanceRecord instance);

    Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated);

    Result<Unit> Remove(StableId instanceId);
}

/// <summary>Read-only evaluation query context exposed to conditions and action binding resolution.</summary>
public interface IRuleQueryContext
{
    Result<bool> IsAlive(ObjectRef target);

    Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId);

    Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId);

    Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId);

    Result<bool> HasTag(ObjectRef target, string namespacedTagId);

    Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType);
}

/// <summary>Evaluation window and read context supplied by the rule runtime to one evaluate call.</summary>
public sealed record RuleEvaluationContext(
    WorldId WorldId,
    long SimulationTick,
    IRuleQueryContext Query,
    CausalityId Causality,
    int RemainingInstructions);

/// <summary>API-RULE-003 rule evaluator contract: validation, condition, targets, actions, batch and lifecycle.</summary>
public interface IRuleEvaluator
{
    RuleEvaluationResult Evaluate(
        StableId instanceId,
        in RuleWakeup wakeup,
        in RuleEvaluationContext context);
}

/// <summary>Typed evaluation outcome with executable flag, produced commands, diagnostics, and error code.</summary>
public sealed record RuleEvaluationResult(
    bool Executable,
    IReadOnlyList<ICommand> Commands,
    IReadOnlyList<RuleDiagnostic> Diagnostics,
    ErrorCode ErrorCode);

/// <summary>Compiled immutable plan with static dependency set, cost estimate, and stable plan hash.</summary>
public sealed record CompiledRulePlan(
    RuleDefinition Definition,
    IReadOnlySet<RuleDependencyKey> Dependencies,
    int EstimatedCost,
    string PlanHash)
{
    private readonly IReadOnlySet<RuleDependencyKey>? _dependencies =
        RuleContractCopy.ReadOnlySet(Dependencies);

    public IReadOnlySet<RuleDependencyKey> Dependencies
    {
        get => _dependencies!;
        init => _dependencies = RuleContractCopy.ReadOnlySet(value);
    }

    public bool Equals(CompiledRulePlan? other)
    {
        return other is not null &&
            Equals(Definition, other.Definition) &&
            RuleContractCopy.SetEquals(_dependencies, other._dependencies) &&
            EstimatedCost == other.EstimatedCost &&
            string.Equals(PlanHash, other.PlanHash, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Definition);
        hash.Add(RuleContractCopy.SetHashCode(_dependencies));
        hash.Add(EstimatedCost);
        hash.Add(PlanHash, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>Declaration-only compiler contract implemented by the rule runtime in RULE-002.</summary>
public interface IRuleCompiler
{
    RuleCompileResult Compile(RuleDefinition definition, RuleCompileContext context);
}

/// <summary>Inputs supplied to a compiler invocation, including registered provider sets and budget caps.</summary>
public sealed record RuleCompileContext(
    IReadOnlySet<TriggerKindId> RegisteredTriggers,
    IReadOnlySet<ActionKindId> RegisteredActions,
    IReadOnlySet<TargetResolverId> RegisteredResolvers,
    ITriggerPayloadSchemaRegistry TriggerPayloadSchemas,
    IActionParameterSchemaRegistry ActionParameterSchemas,
    int MaximumInstructionBudget,
    int MaximumTargetBudget)
{
    private readonly IReadOnlySet<TriggerKindId>? _registeredTriggers =
        RuleContractCopy.ReadOnlySet(RegisteredTriggers);

    private readonly IReadOnlySet<ActionKindId>? _registeredActions =
        RuleContractCopy.ReadOnlySet(RegisteredActions);

    private readonly IReadOnlySet<TargetResolverId>? _registeredResolvers =
        RuleContractCopy.ReadOnlySet(RegisteredResolvers);

    public IReadOnlySet<TriggerKindId> RegisteredTriggers
    {
        get => _registeredTriggers!;
        init => _registeredTriggers = RuleContractCopy.ReadOnlySet(value);
    }

    public IReadOnlySet<ActionKindId> RegisteredActions
    {
        get => _registeredActions!;
        init => _registeredActions = RuleContractCopy.ReadOnlySet(value);
    }

    public IReadOnlySet<TargetResolverId> RegisteredResolvers
    {
        get => _registeredResolvers!;
        init => _registeredResolvers = RuleContractCopy.ReadOnlySet(value);
    }

    public bool Equals(RuleCompileContext? other)
    {
        return other is not null &&
            RuleContractCopy.SetEquals(_registeredTriggers, other._registeredTriggers) &&
            RuleContractCopy.SetEquals(_registeredActions, other._registeredActions) &&
            RuleContractCopy.SetEquals(_registeredResolvers, other._registeredResolvers) &&
            Equals(TriggerPayloadSchemas, other.TriggerPayloadSchemas) &&
            Equals(ActionParameterSchemas, other.ActionParameterSchemas) &&
            MaximumInstructionBudget == other.MaximumInstructionBudget &&
            MaximumTargetBudget == other.MaximumTargetBudget;
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(RuleContractCopy.SetHashCode(_registeredTriggers));
        hash.Add(RuleContractCopy.SetHashCode(_registeredActions));
        hash.Add(RuleContractCopy.SetHashCode(_registeredResolvers));
        hash.Add(TriggerPayloadSchemas);
        hash.Add(ActionParameterSchemas);
        hash.Add(MaximumInstructionBudget);
        hash.Add(MaximumTargetBudget);
        return hash.ToHashCode();
    }
}

/// <summary>Compiler outcome with an optional plan and structured diagnostics.</summary>
public sealed record RuleCompileResult(CompiledRulePlan? Plan, IReadOnlyList<RuleDiagnostic> Diagnostics)
{
    public bool IsSuccess => Plan is not null && Diagnostics.All(x => !x.IsError);
}

/// <summary>
/// Deterministic lifecycle transition table for rule instances:
/// <c>Created → Installed → Active ↔ Suspended → Completed|Expired|Faulted → Retiring → Removed</c>.
/// Illegal or undefined states return explicit <see cref="ErrorCode.InvalidState"/> failures.
/// </summary>
public static class RuleInstanceStateMachine
{
    private static readonly IReadOnlyList<RuleInstanceState> NoTransitions =
        Array.AsReadOnly(Array.Empty<RuleInstanceState>());

    private static readonly IReadOnlyList<RuleInstanceState> CreatedTransitions =
        Array.AsReadOnly(new[] { RuleInstanceState.Installed });

    private static readonly IReadOnlyList<RuleInstanceState> InstalledTransitions =
        Array.AsReadOnly(new[] { RuleInstanceState.Active });

    private static readonly IReadOnlyList<RuleInstanceState> ActiveTransitions =
        Array.AsReadOnly(new[]
        {
            RuleInstanceState.Suspended,
            RuleInstanceState.Completed,
            RuleInstanceState.Expired,
            RuleInstanceState.Faulted,
        });

    private static readonly IReadOnlyList<RuleInstanceState> SuspendedTransitions =
        Array.AsReadOnly(new[]
        {
            RuleInstanceState.Active,
            RuleInstanceState.Completed,
            RuleInstanceState.Expired,
            RuleInstanceState.Faulted,
        });

    private static readonly IReadOnlyList<RuleInstanceState> CompletedTransitions =
        Array.AsReadOnly(new[] { RuleInstanceState.Retiring });

    private static readonly IReadOnlyList<RuleInstanceState> ExpiredTransitions =
        Array.AsReadOnly(new[] { RuleInstanceState.Retiring });

    private static readonly IReadOnlyList<RuleInstanceState> FaultedTransitions =
        Array.AsReadOnly(new[] { RuleInstanceState.Retiring });

    private static readonly IReadOnlyList<RuleInstanceState> RetiringTransitions =
        Array.AsReadOnly(new[] { RuleInstanceState.Removed });

    /// <summary>True when the numeric value is one of the defined lifecycle states.</summary>
    public static bool IsDefined(RuleInstanceState state)
    {
        return state is RuleInstanceState.Created
            or RuleInstanceState.Installed
            or RuleInstanceState.Active
            or RuleInstanceState.Suspended
            or RuleInstanceState.Completed
            or RuleInstanceState.Expired
            or RuleInstanceState.Faulted
            or RuleInstanceState.Retiring
            or RuleInstanceState.Removed;
    }

    /// <summary>Returns the immutable ordered list of states reachable from the supplied state in one step.</summary>
    public static IReadOnlyList<RuleInstanceState> GetAllowedTransitions(RuleInstanceState state)
    {
        return state switch
        {
            RuleInstanceState.Created => CreatedTransitions,
            RuleInstanceState.Installed => InstalledTransitions,
            RuleInstanceState.Active => ActiveTransitions,
            RuleInstanceState.Suspended => SuspendedTransitions,
            RuleInstanceState.Completed => CompletedTransitions,
            RuleInstanceState.Expired => ExpiredTransitions,
            RuleInstanceState.Faulted => FaultedTransitions,
            RuleInstanceState.Retiring => RetiringTransitions,
            RuleInstanceState.Removed => NoTransitions,
            _ => NoTransitions,
        };
    }

    /// <summary>True only for a defined source state and a directly permitted destination state.</summary>
    public static bool IsTransitionAllowed(RuleInstanceState current, RuleInstanceState next)
    {
        if (!IsDefined(current) || !IsDefined(next))
        {
            return false;
        }

        IReadOnlyList<RuleInstanceState> allowed = GetAllowedTransitions(current);
        for (int index = 0; index < allowed.Count; index++)
        {
            if (allowed[index] == next)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Validates and returns the destination state when the transition is permitted. Unknown or illegal states
    /// fail with <see cref="ErrorCode.InvalidState"/> and deterministic details.
    /// </summary>
    public static Result<RuleInstanceState> Transition(RuleInstanceState current, RuleInstanceState next)
    {
        if (!IsDefined(current))
        {
            return Result<RuleInstanceState>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Current rule instance state is not defined.",
                $"Current: {(byte)current}."));
        }

        if (!IsDefined(next))
        {
            return Result<RuleInstanceState>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Next rule instance state is not defined.",
                $"Current: {current}; Next: {(byte)next}."));
        }

        if (!IsTransitionAllowed(current, next))
        {
            return Result<RuleInstanceState>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Rule instance state transition is not allowed.",
                $"From: {current}; To: {next}."));
        }

        return Result<RuleInstanceState>.Success(next);
    }
}

/// <summary>
/// In-memory typed trigger payload schema registry. Registration rejects duplicate schema/version keys and
/// malformed field definitions; lookups distinguish unknown schemas from missing versions.
/// </summary>
public sealed class TriggerPayloadSchemaRegistry : ITriggerPayloadSchemaRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<SchemaVersionKey, TriggerPayloadSchemaDefinition> _schemas = new();

    /// <summary>Validates and registers one trigger payload schema.</summary>
    public Result<Unit> Register(TriggerPayloadSchemaDefinition definition)
    {
        if (definition is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema definition is null."));
        }

        if (string.IsNullOrWhiteSpace(definition.Schema.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger payload schema identifier is empty."));
        }

        if (definition.SchemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger payload schema version must be positive.",
                $"Schema: '{definition.Schema.Value}'; SchemaVersion: {definition.SchemaVersion}."));
        }

        if (definition.Fields is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger payload field list is null.",
                $"Schema: '{definition.Schema.Value}'; SchemaVersion: {definition.SchemaVersion}."));
        }

        TriggerPayloadFieldDefinition[] fields = new TriggerPayloadFieldDefinition[definition.Fields.Count];
        HashSet<string> fieldIds = new(StringComparer.Ordinal);
        for (int index = 0; index < definition.Fields.Count; index++)
        {
            TriggerPayloadFieldDefinition? field = definition.Fields[index];
            if (field is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger payload field definition is null.",
                    $"Schema: '{definition.Schema.Value}'; Index: {index}."));
            }

            if (string.IsNullOrWhiteSpace(field.NamespacedFieldId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger payload field identifier is empty.",
                    $"Schema: '{definition.Schema.Value}'; Index: {index}."));
            }

            if (!RuleEnumValidation.IsDefined(field.ValueType))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger payload field value type is not defined.",
                    $"Field: '{field.NamespacedFieldId}'; ValueType: {(byte)field.ValueType}."));
            }

            if (!fieldIds.Add(field.NamespacedFieldId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger payload field identifier is duplicated.",
                    $"Schema: '{definition.Schema.Value}'; Field: '{field.NamespacedFieldId}'."));
            }

            fields[index] = field;
        }

        TriggerPayloadSchemaDefinition normalized = new(
            definition.Schema,
            definition.SchemaVersion,
            fields);
        SchemaVersionKey key = new(definition.Schema.Value, definition.SchemaVersion);
        lock (_sync)
        {
            if (_schemas.ContainsKey(key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Trigger payload schema/version is already registered.",
                    $"Schema: '{definition.Schema.Value}'; SchemaVersion: {definition.SchemaVersion}."));
            }

            _schemas.Add(key, normalized);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<TriggerPayloadSchemaDefinition> Get(SchemaId schema, int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Result<TriggerPayloadSchemaDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema identifier is empty."));
        }

        if (schemaVersion <= 0)
        {
            return Result<TriggerPayloadSchemaDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema version must be positive.",
                $"Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
        }

        SchemaVersionKey key = new(schema.Value, schemaVersion);
        lock (_sync)
        {
            if (_schemas.TryGetValue(key, out TriggerPayloadSchemaDefinition? definition))
            {
                return Result<TriggerPayloadSchemaDefinition>.Success(definition);
            }

            bool schemaKnown = false;
            foreach (SchemaVersionKey existing in _schemas.Keys)
            {
                if (string.Equals(existing.SchemaId, schema.Value, StringComparison.Ordinal))
                {
                    schemaKnown = true;
                    break;
                }
            }

            if (schemaKnown)
            {
                return Result<TriggerPayloadSchemaDefinition>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Trigger payload schema version is not registered.",
                    $"Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
            }
        }

        return Result<TriggerPayloadSchemaDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Trigger payload schema is not registered.",
            $"Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
    }

    private readonly record struct SchemaVersionKey(string SchemaId, int Version);
}

/// <summary>
/// In-memory typed action parameter schema registry keyed by action kind, schema, and schema version.
/// </summary>
public sealed class ActionParameterSchemaRegistry : IActionParameterSchemaRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<ActionSchemaKey, ActionParameterSchemaDefinition> _schemas = new();

    /// <summary>Validates and registers one action parameter schema.</summary>
    public Result<Unit> Register(ActionParameterSchemaDefinition definition)
    {
        if (definition is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action parameter schema definition is null."));
        }

        if (string.IsNullOrWhiteSpace(definition.Kind.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action kind identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(definition.Schema.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action schema identifier is empty.",
                $"Kind: '{definition.Kind.Value}'."));
        }

        if (definition.SchemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action schema version must be positive.",
                $"Kind: '{definition.Kind.Value}'; Schema: '{definition.Schema.Value}'; " +
                $"SchemaVersion: {definition.SchemaVersion}."));
        }

        if (definition.Parameters is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action parameter list is null.",
                $"Kind: '{definition.Kind.Value}'; Schema: '{definition.Schema.Value}'."));
        }

        ActionParameterDefinition[] parameters = new ActionParameterDefinition[definition.Parameters.Count];
        HashSet<string> parameterIds = new(StringComparer.Ordinal);
        for (int index = 0; index < definition.Parameters.Count; index++)
        {
            ActionParameterDefinition? parameter = definition.Parameters[index];
            if (parameter is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter definition is null.",
                    $"Kind: '{definition.Kind.Value}'; Index: {index}."));
            }

            if (string.IsNullOrWhiteSpace(parameter.NamespacedParameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter identifier is empty.",
                    $"Kind: '{definition.Kind.Value}'; Index: {index}."));
            }

            if (!RuleEnumValidation.IsDefined(parameter.ValueType))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter value type is not defined.",
                    $"Parameter: '{parameter.NamespacedParameterId}'; " +
                    $"ValueType: {(byte)parameter.ValueType}."));
            }

            if (!parameterIds.Add(parameter.NamespacedParameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter identifier is duplicated.",
                    $"Kind: '{definition.Kind.Value}'; Parameter: '{parameter.NamespacedParameterId}'."));
            }

            parameters[index] = parameter;
        }

        ActionParameterSchemaDefinition normalized = new(
            definition.Kind,
            definition.Schema,
            definition.SchemaVersion,
            parameters);
        ActionSchemaKey key = new(definition.Kind.Value, definition.Schema.Value, definition.SchemaVersion);
        lock (_sync)
        {
            if (_schemas.ContainsKey(key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Action parameter schema/version is already registered.",
                    $"Kind: '{definition.Kind.Value}'; Schema: '{definition.Schema.Value}'; " +
                    $"SchemaVersion: {definition.SchemaVersion}."));
            }

            _schemas.Add(key, normalized);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<ActionParameterSchemaDefinition> Get(
        ActionKindId kind,
        SchemaId schema,
        int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(kind.Value))
        {
            return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action kind identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action schema identifier is empty.",
                $"Kind: '{kind.Value}'."));
        }

        if (schemaVersion <= 0)
        {
            return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action schema version must be positive.",
                $"Kind: '{kind.Value}'; Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
        }

        ActionSchemaKey key = new(kind.Value, schema.Value, schemaVersion);
        lock (_sync)
        {
            if (_schemas.TryGetValue(key, out ActionParameterSchemaDefinition? definition))
            {
                return Result<ActionParameterSchemaDefinition>.Success(definition);
            }

            bool kindKnown = false;
            bool kindAndSchemaKnown = false;
            foreach (ActionSchemaKey existing in _schemas.Keys)
            {
                if (!string.Equals(existing.KindId, kind.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                kindKnown = true;
                if (string.Equals(existing.SchemaId, schema.Value, StringComparison.Ordinal))
                {
                    kindAndSchemaKnown = true;
                    break;
                }
            }

            if (kindAndSchemaKnown || kindKnown)
            {
                return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Action parameter schema or version is not registered.",
                    $"Kind: '{kind.Value}'; Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
            }
        }

        return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Action parameter schema is not registered.",
            $"Kind: '{kind.Value}'; Schema: '{schema.Value}'; SchemaVersion: {schemaVersion}."));
    }

    private readonly record struct ActionSchemaKey(string KindId, string SchemaId, int Version);
}

/// <summary>
/// Validates typed trigger payload field declarations and signal readability against a schema registry.
/// This is the standalone field compatibility boundary shared by compiler and runtime; it does not decode
/// provider-specific payload bytes.
/// </summary>
public static class TriggerPayloadFieldValidator
{
    /// <summary>
    /// Validates that a field is registered for the exact schema/version, is rule-queryable, and matches the
    /// expected value type independently of any runtime trigger signal.
    /// </summary>
    public static Result<TriggerPayloadFieldDefinition> ValidateDeclaration(
        ITriggerPayloadSchemaRegistry registry,
        SchemaId payloadSchema,
        int payloadSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
    {
        if (registry is null)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema registry is null."));
        }

        if (string.IsNullOrWhiteSpace(payloadSchema.Value))
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema identifier is empty."));
        }

        if (payloadSchemaVersion <= 0)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema version must be positive.",
                $"Schema: '{payloadSchema.Value}'; SchemaVersion: {payloadSchemaVersion}."));
        }

        if (string.IsNullOrWhiteSpace(namespacedFieldId))
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload field identifier is empty."));
        }

        if (!RuleEnumValidation.IsDefined(expectedType))
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Expected trigger payload field type is not defined.",
                $"ExpectedType: {(byte)expectedType}."));
        }

        Result<TriggerPayloadSchemaDefinition> schemaResult = registry.Get(payloadSchema, payloadSchemaVersion);
        if (!schemaResult.IsSuccess)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(schemaResult.Error);
        }

        TriggerPayloadSchemaDefinition schema = schemaResult.Value;
        if (schema.Fields is null)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger payload schema field list is null.",
                $"Schema: '{payloadSchema.Value}'; SchemaVersion: {payloadSchemaVersion}."));
        }

        for (int index = 0; index < schema.Fields.Count; index++)
        {
            TriggerPayloadFieldDefinition field = schema.Fields[index];
            if (!string.Equals(field.NamespacedFieldId, namespacedFieldId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!field.IsRuleQueryable)
            {
                return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger payload field is not queryable by rules.",
                    $"Schema: '{payloadSchema.Value}'; SchemaVersion: {payloadSchemaVersion}; " +
                    $"Field: '{namespacedFieldId}'."));
            }

            if (field.ValueType != expectedType)
            {
                return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Trigger payload field type does not match the expected type.",
                    $"Field: '{namespacedFieldId}'; Expected: {expectedType}; Actual: {field.ValueType}."));
            }

            return Result<TriggerPayloadFieldDefinition>.Success(field);
        }

        return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Trigger payload field is not registered.",
            $"Schema: '{payloadSchema.Value}'; SchemaVersion: {payloadSchemaVersion}; " +
            $"Field: '{namespacedFieldId}'."));
    }

    /// <summary>
    /// Validates runtime signal payload schema/version equality and then applies declaration checks.
    /// </summary>
    public static Result<TriggerPayloadFieldDefinition> ValidateRead(
        ITriggerPayloadSchemaRegistry registry,
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
    {
        if (registry is null)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload schema registry is null."));
        }

        if (signal is null)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger signal is null."));
        }

        if (string.IsNullOrWhiteSpace(expectedSchema.Value))
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Expected trigger payload schema identifier is empty."));
        }

        if (expectedSchemaVersion <= 0)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Expected trigger payload schema version must be positive.",
                $"Schema: '{expectedSchema.Value}'; SchemaVersion: {expectedSchemaVersion}."));
        }

        if (signal.PayloadSchema != expectedSchema ||
            signal.PayloadSchemaVersion != expectedSchemaVersion)
        {
            return Result<TriggerPayloadFieldDefinition>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Trigger signal payload schema/version does not match the expected schema/version.",
                $"Expected: '{expectedSchema.Value}'@{expectedSchemaVersion}; " +
                $"Actual: '{signal.PayloadSchema.Value}'@{signal.PayloadSchemaVersion}."));
        }

        return ValidateDeclaration(
            registry,
            expectedSchema,
            expectedSchemaVersion,
            namespacedFieldId,
            expectedType);
    }

    /// <summary>
    /// Validates that a decoded <see cref="RuleValue"/> is one of the exact closed variants matching the field's
    /// declared <see cref="RuleValueType"/>.
    /// </summary>
    public static Result<RuleValue> ValidateDecodedValue(
        TriggerPayloadFieldDefinition? field,
        RuleValue? decodedValue)
    {
        if (field is null)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger payload field definition is null."));
        }

        if (!RuleEnumValidation.IsDefined(field.ValueType))
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger payload field value type is not defined.",
                $"Field: '{field.NamespacedFieldId}'; ValueType: {(byte)field.ValueType}."));
        }

        Result<Unit> validationResult = RuleValueValidator.Validate(decodedValue, field.ValueType);
        if (!validationResult.IsSuccess)
        {
            return Result<RuleValue>.Failure(validationResult.Error);
        }

        return Result<RuleValue>.Success(decodedValue!);
    }
}

/// <summary>
/// Validates action input bindings against an action parameter schema: duplicate, unknown, missing required, and
/// mismatched binding types are rejected with explicit error codes. Trigger-field binding declarations can also
/// be checked against the shared trigger payload schema registry.
/// </summary>
public static class ActionParameterBindingValidator
{
    /// <summary>Validates all input bindings of one action node against its registered parameter schema.</summary>
    public static Result<Unit> Validate(
        ActionNode? node,
        IActionParameterSchemaRegistry actionSchemaRegistry,
        ITriggerPayloadSchemaRegistry? triggerPayloadSchemaRegistry = null)
    {
        if (actionSchemaRegistry is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action parameter schema registry is null."));
        }

        if (node is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action node is null."));
        }

        Result<ActionParameterSchemaDefinition> schemaResult =
            actionSchemaRegistry.Get(node.Kind, node.Schema, node.SchemaVersion);
        if (!schemaResult.IsSuccess)
        {
            return Result<Unit>.Failure(schemaResult.Error);
        }

        return ValidateBindings(node.Inputs, schemaResult.Value, triggerPayloadSchemaRegistry);
    }

    /// <summary>Validates an input binding list against an action parameter schema definition.</summary>
    public static Result<Unit> ValidateBindings(
        IReadOnlyList<ActionParameterBinding>? inputs,
        ActionParameterSchemaDefinition? schema,
        ITriggerPayloadSchemaRegistry? triggerPayloadSchemaRegistry = null)
    {
        if (schema is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Action parameter schema definition is null."));
        }

        if (schema.Parameters is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action parameter schema parameter list is null.",
                $"Kind: '{schema.Kind.Value}'; Schema: '{schema.Schema.Value}'."));
        }

        if (inputs is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Action input binding list is null.",
                $"Kind: '{schema.Kind.Value}'; Schema: '{schema.Schema.Value}'."));
        }

        Dictionary<string, ActionParameterDefinition> parametersById = new(StringComparer.Ordinal);
        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition? parameter = schema.Parameters[index];
            if (parameter is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter schema contains a null parameter definition.",
                    $"Index: {index}."));
            }

            if (string.IsNullOrWhiteSpace(parameter.NamespacedParameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter schema contains an empty parameter identifier.",
                    $"Index: {index}."));
            }

            if (!parametersById.TryAdd(parameter.NamespacedParameterId, parameter))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action parameter schema contains a duplicated parameter identifier.",
                    $"Parameter: '{parameter.NamespacedParameterId}'."));
            }
        }

        HashSet<string> boundIds = new(StringComparer.Ordinal);
        for (int index = 0; index < inputs.Count; index++)
        {
            ActionParameterBinding? binding = inputs[index];
            if (binding is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action input binding is null.",
                    $"Index: {index}."));
            }

            string parameterId = binding.NamespacedParameterId;
            if (string.IsNullOrWhiteSpace(parameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action input binding parameter identifier is empty.",
                    $"Index: {index}."));
            }

            if (!boundIds.Add(parameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Action input parameter binding is duplicated.",
                    $"Parameter: '{parameterId}'."));
            }

            if (!parametersById.TryGetValue(parameterId, out ActionParameterDefinition? definition))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action input binding references an undefined parameter.",
                    $"Parameter: '{parameterId}'."));
            }

            if (binding.Value is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Action input binding has a null value binding.",
                    $"Parameter: '{parameterId}'."));
            }

            if (binding.Value is LiteralActionValueBinding literal)
            {
                if (literal.Value is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Literal action input binding has a null rule value.",
                        $"Parameter: '{parameterId}'."));
                }

                if (literal.Value.Type != literal.ResultType)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Literal action input binding type does not match its rule value variant.",
                        $"Parameter: '{parameterId}'; BindingType: {literal.ResultType}; " +
                        $"ValueType: {literal.Value.Type}."));
                }
            }

            if (binding.Value is TriggerFieldActionValueBinding triggerFieldBinding &&
                triggerFieldBinding.ExpectedType != triggerFieldBinding.ResultType)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger-field action input binding expected type does not match its result type.",
                    $"Parameter: '{parameterId}'; ExpectedType: {triggerFieldBinding.ExpectedType}; " +
                    $"ResultType: {triggerFieldBinding.ResultType}."));
            }

            if (binding.Value.ResultType != definition.ValueType)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Action input binding type does not match the parameter type.",
                    $"Parameter: '{parameterId}'; Expected: {definition.ValueType}; " +
                    $"Actual: {binding.Value.ResultType}."));
            }

            if (binding.Value is TriggerFieldActionValueBinding triggerField &&
                triggerPayloadSchemaRegistry is not null)
            {
                Result<TriggerPayloadFieldDefinition> fieldResult =
                    TriggerPayloadFieldValidator.ValidateDeclaration(
                        triggerPayloadSchemaRegistry,
                        triggerField.PayloadSchema,
                        triggerField.PayloadSchemaVersion,
                        triggerField.NamespacedFieldId,
                        triggerField.ExpectedType);
                if (!fieldResult.IsSuccess)
                {
                    return Result<Unit>.Failure(fieldResult.Error);
                }
            }
        }

        for (int index = 0; index < schema.Parameters.Count; index++)
        {
            ActionParameterDefinition parameter = schema.Parameters[index];
            if (parameter.IsRequired && !boundIds.Contains(parameter.NamespacedParameterId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Required action input parameter is missing.",
                    $"Parameter: '{parameter.NamespacedParameterId}'."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>Validates decoded <see cref="RuleValue"/> variants against exact expected rule value types.</summary>
public static class RuleValueValidator
{
    /// <summary>Validates that a non-null value is the exact closed variant matching the expected type.</summary>
    public static Result<Unit> Validate(RuleValue? value, RuleValueType expectedType)
    {
        if (value is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule value is null."));
        }

        if (!RuleEnumValidation.IsDefined(expectedType))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Expected rule value type is not defined.",
                $"ExpectedType: {(byte)expectedType}."));
        }

        if (value.Type != expectedType)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Rule value type does not match the expected type.",
                $"ExpectedType: {expectedType}; ActualType: {value.Type}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>
/// Typed scalar comparison helpers for the closed <see cref="RuleValue"/> union. Enum identifiers compare both
/// namespace and value using ordinal, culture-independent semantics.
/// </summary>
public static class RuleValueComparer
{
    /// <summary>Compares two enum identifier values with ordinal semantics on namespace and value.</summary>
    public static Result<int> CompareEnumId(EnumIdRuleValue? left, EnumIdRuleValue? right)
    {
        if (left is null)
        {
            return Result<int>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Left enum identifier rule value is null."));
        }

        if (right is null)
        {
            return Result<int>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Right enum identifier rule value is null."));
        }

        int namespaceComparison = string.CompareOrdinal(left.EnumNamespace, right.EnumNamespace);
        return namespaceComparison != 0
            ? Result<int>.Success(namespaceComparison)
            : Result<int>.Success(string.CompareOrdinal(left.Value, right.Value));
    }

    /// <summary>
    /// Compares two typed rule values for exact equality. Values of different declared types fail with
    /// <see cref="ErrorCode.SchemaMismatch"/> instead of being coerced.
    /// </summary>
    public static Result<bool> AreEqual(RuleValue? left, RuleValue? right)
    {
        if (left is null)
        {
            return Result<bool>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Left rule value is null."));
        }

        if (right is null)
        {
            return Result<bool>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Right rule value is null."));
        }

        if (left.Type != right.Type)
        {
            return Result<bool>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Rule values have different declared types.",
                $"LeftType: {left.Type}; RightType: {right.Type}."));
        }

        return left switch
        {
            BooleanRuleValue leftValue when right is BooleanRuleValue rightValue =>
                Result<bool>.Success(leftValue.Value == rightValue.Value),
            Int64RuleValue leftValue when right is Int64RuleValue rightValue =>
                Result<bool>.Success(leftValue.Value == rightValue.Value),
            Fixed64RuleValue leftValue when right is Fixed64RuleValue rightValue =>
                Result<bool>.Success(leftValue.Value.Raw == rightValue.Value.Raw),
            StringIdRuleValue leftValue when right is StringIdRuleValue rightValue =>
                Result<bool>.Success(string.Equals(leftValue.Value, rightValue.Value, StringComparison.Ordinal)),
            ObjectRefRuleValue leftValue when right is ObjectRefRuleValue rightValue =>
                Result<bool>.Success(leftValue.Value.Equals(rightValue.Value)),
            EnumIdRuleValue leftValue when right is EnumIdRuleValue rightValue =>
                Result<bool>.Success(
                    string.Equals(leftValue.EnumNamespace, rightValue.EnumNamespace, StringComparison.Ordinal) &&
                    string.Equals(leftValue.Value, rightValue.Value, StringComparison.Ordinal)),
            Vector3FixedRuleValue leftValue when right is Vector3FixedRuleValue rightValue =>
                Result<bool>.Success(
                    leftValue.X.Raw == rightValue.X.Raw &&
                    leftValue.Y.Raw == rightValue.Y.Raw &&
                    leftValue.Z.Raw == rightValue.Z.Raw),
            _ => Result<bool>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule value variant does not match its declared type.")),
        };
    }
}

/// <summary>Defensive copying and content equality helpers for rule DTO collections and payload bytes.</summary>
internal static class RuleContractCopy
{
    public static IReadOnlyList<T> ReadOnlyList<T>(IReadOnlyList<T>? source)
    {
        if (source is null)
        {
            return null!;
        }

        T[] copy = new T[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            copy[index] = source[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static IReadOnlySet<T> ReadOnlySet<T>(IReadOnlySet<T>? source)
    {
        if (source is null)
        {
            return null!;
        }

        HashSet<T> copy = new();
        foreach (T item in source)
        {
            copy.Add(item);
        }

        return new ReadOnlySet<T>(copy);
    }

    public static bool PayloadEquals(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
        => left.Span.SequenceEqual(right.Span);

    public static int PayloadHashCode(ReadOnlyMemory<byte> payload)
    {
        HashCode hash = new();
        foreach (byte value in payload.Span)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    public static bool ListEquals<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        EqualityComparer<T> comparer = EqualityComparer<T>.Default;
        for (int index = 0; index < left.Count; index++)
        {
            if (!comparer.Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    public static int ListHashCode<T>(IReadOnlyList<T>? list)
    {
        if (list is null)
        {
            return 0;
        }

        HashCode hash = new();
        for (int index = 0; index < list.Count; index++)
        {
            hash.Add(list[index]);
        }

        return hash.ToHashCode();
    }

    public static bool SetEquals<T>(IReadOnlySet<T>? left, IReadOnlySet<T>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return left.SetEquals(right);
    }

    public static int SetHashCode<T>(IReadOnlySet<T>? set)
    {
        if (set is null)
        {
            return 0;
        }

        int combined = 0;
        foreach (T item in set)
        {
            combined ^= item is null ? 0 : item.GetHashCode();
        }

        return combined;
    }
}

/// <summary>Enum range validation helpers shared by rule contract validators.</summary>
internal static class RuleEnumValidation
{
    public static bool IsDefined(RuleValueType value)
    {
        return value is RuleValueType.Boolean
            or RuleValueType.Int64
            or RuleValueType.Fixed64
            or RuleValueType.StringId
            or RuleValueType.ObjectRef
            or RuleValueType.EnumId
            or RuleValueType.Vector3Fixed;
    }

    public static bool IsDefined(RuleScopeKind value)
    {
        return value is RuleScopeKind.World
            or RuleScopeKind.Region
            or RuleScopeKind.Organization
            or RuleScopeKind.Team
            or RuleScopeKind.Entity
            or RuleScopeKind.Aggregate
            or RuleScopeKind.Explicit;
    }

    public static bool IsDefined(TargetBindingMode value)
        => value is TargetBindingMode.SnapshotAtTrigger or TargetBindingMode.ResolveAtExecution;

    public static bool IsDefined(OwnedStateRemovalPolicy value)
    {
        return value is OwnedStateRemovalPolicy.RemoveOwnedState
            or OwnedStateRemovalPolicy.LetExistingEffectsExpire
            or OwnedStateRemovalPolicy.TransferToReplacement
            or OwnedStateRemovalPolicy.BlockRemoval;
    }

    public static bool IsDefined(RuleLifecycleMode value)
    {
        return value is RuleLifecycleMode.Once
            or RuleLifecycleMode.WhileConditionTrue
            or RuleLifecycleMode.Repeating
            or RuleLifecycleMode.Persistent;
    }

    public static bool IsDefined(RuleRefreshPolicy value)
    {
        return value is RuleRefreshPolicy.KeepExisting
            or RuleRefreshPolicy.RefreshDuration
            or RuleRefreshPolicy.ReplaceExisting
            or RuleRefreshPolicy.StackCapped;
    }

    public static bool IsDefined(RuleConflictPolicy value)
        => value is RuleConflictPolicy.Reject
            or RuleConflictPolicy.StablePriorityWinner
            or RuleConflictPolicy.MergeCommands;
}
