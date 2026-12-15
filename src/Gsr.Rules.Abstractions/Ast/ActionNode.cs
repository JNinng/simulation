using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Rules.Abstractions;

/// <summary>
/// Closed set of typed value sources for action input parameters. Only sealed binding types in this assembly may
/// derive from this type; each binding reports its exact <see cref="RuleValueType"/>.
/// </summary>
public abstract record ActionValueBinding
{
    public RuleValueType ResultType { get; }

    private protected ActionValueBinding(RuleValueType resultType) => ResultType = resultType;
}

public sealed record LiteralActionValueBinding(RuleValue Value) : ActionValueBinding(Value.Type);

/// <summary>Binding to one typed field of the triggering event payload.</summary>
public sealed record TriggerFieldActionValueBinding(
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    string NamespacedFieldId,
    RuleValueType ExpectedType) : ActionValueBinding(ExpectedType);

public sealed record TargetObjectActionValueBinding() : ActionValueBinding(RuleValueType.ObjectRef);

public sealed record ScopeAnchorActionValueBinding() : ActionValueBinding(RuleValueType.ObjectRef);

public sealed record TriggerSubjectActionValueBinding() : ActionValueBinding(RuleValueType.ObjectRef);

/// <summary>Named typed input value bound for one action parameter.</summary>
public sealed record ActionParameterBinding(string NamespacedParameterId, ActionValueBinding Value);

/// <summary>One action parameter declaration in an action provider parameter schema.</summary>
public sealed record ActionParameterDefinition(
    string NamespacedParameterId,
    RuleValueType ValueType,
    bool IsRequired);

/// <summary>Immutable action parameter schema with unique parameter identifiers.</summary>
public sealed record ActionParameterSchemaDefinition(
    ActionKindId Kind,
    SchemaId Schema,
    int SchemaVersion,
    IReadOnlyList<ActionParameterDefinition> Parameters)
{
    private readonly IReadOnlyList<ActionParameterDefinition>? _parameters =
        RuleContractCopy.ReadOnlyList(Parameters);

    public IReadOnlyList<ActionParameterDefinition> Parameters
    {
        get => _parameters!;
        init => _parameters = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(ActionParameterSchemaDefinition? other)
    {
        return other is not null &&
            Kind == other.Kind &&
            Schema == other.Schema &&
            SchemaVersion == other.SchemaVersion &&
            RuleContractCopy.ListEquals(_parameters, other._parameters);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Kind);
        hash.Add(Schema);
        hash.Add(SchemaVersion);
        hash.Add(RuleContractCopy.ListHashCode(_parameters));
        return hash.ToHashCode();
    }
}

/// <summary>Read-only lookup of registered action parameter schemas by kind, schema, and version.</summary>
public interface IActionParameterSchemaRegistry
{
    Result<ActionParameterSchemaDefinition> Get(ActionKindId kind, SchemaId schema, int schemaVersion);
}

/// <summary>Strongly typed resolved action input passed to an action provider.</summary>
public sealed record ResolvedActionParameter(string NamespacedParameterId, RuleValue Value);

/// <summary>Typed action plan node with provider-specific parameter bytes and closed typed input bindings.</summary>
public sealed record ActionNode(
    ActionKindId Kind,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Parameters,
    IReadOnlyList<ActionParameterBinding> Inputs)
{
    private readonly ReadOnlyMemory<byte> _parameters = Parameters.ToArray();
    private readonly IReadOnlyList<ActionParameterBinding>? _inputs =
        RuleContractCopy.ReadOnlyList(Inputs);

    public ReadOnlyMemory<byte> Parameters
    {
        get => _parameters;
        init => _parameters = value.ToArray();
    }

    public IReadOnlyList<ActionParameterBinding> Inputs
    {
        get => _inputs!;
        init => _inputs = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(ActionNode? other)
    {
        return other is not null &&
            Kind == other.Kind &&
            Schema == other.Schema &&
            SchemaVersion == other.SchemaVersion &&
            RuleContractCopy.PayloadEquals(_parameters, other._parameters) &&
            RuleContractCopy.ListEquals(_inputs, other._inputs);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Kind);
        hash.Add(Schema);
        hash.Add(SchemaVersion);
        hash.Add(RuleContractCopy.PayloadHashCode(_parameters));
        hash.Add(RuleContractCopy.ListHashCode(_inputs));
        return hash.ToHashCode();
    }
}

/// <summary>Typed execution context passed to one action provider invocation.</summary>
public sealed record RuleActionExecutionContext(
    WorldId WorldId,
    long SimulationTick,
    StableId RuleInstanceId,
    int ActionOrdinal,
    RuleScope Scope,
    ObjectRef Target,
    TriggerSignal Signal,
    IRuleQueryContext Query,
    CausalityId Causality);

/// <summary>
/// Typed action provider port. Providers decode their own schema-versioned parameter DTO, consume resolved
/// <see cref="RuleValue"/> inputs, and return typed commands only; they never receive world write authority.
/// </summary>
public interface IRuleActionProvider
{
    ActionKindId KindId { get; }

    SchemaId Schema { get; }

    int SchemaVersion { get; }

    Result<IReadOnlyList<ICommand>> BuildCommands(
        ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        in RuleActionExecutionContext context);
}

/// <summary>Structured compile or validation diagnostic carrying stable code, message, and JSON pointer.</summary>
public sealed record RuleDiagnostic(string Code, string Message, string JsonPointer, bool IsError);

/// <summary>Logical operation applied to an owned resource key.</summary>
public enum OwnedResourceOperation : byte
{
    Add = 1,
    Remove = 2,
    Transfer = 3,
}

/// <summary>Typed intent to add, remove, or transfer one owned resource key.</summary>
public sealed record OwnedResourceIntent(OwnedResourceOperation Operation, OwnedResourceKey Key);
