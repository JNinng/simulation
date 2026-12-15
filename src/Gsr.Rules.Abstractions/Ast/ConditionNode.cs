using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Rules.Abstractions;

/// <summary>Closed scalar type universe for rule AST values and typed trigger payload fields.</summary>
public enum RuleValueType : byte
{
    Boolean = 1,
    Int64 = 2,
    Fixed64 = 3,
    StringId = 4,
    ObjectRef = 5,
    EnumId = 6,
    Vector3Fixed = 7,
}

/// <summary>Closed condition node kind set for the serializable rule AST.</summary>
public enum ConditionOp : byte
{
    Constant = 1,
    And = 2,
    Or = 3,
    Not = 4,
    Compare = 5,
    HasTag = 6,
    ReadAttribute = 7,
    ReadField = 8,
    ReadRelationCount = 9,
    ReadTriggerField = 10,
}

/// <summary>Binding source for an object referenced by a condition node.</summary>
public enum ObjectBindingKind : byte
{
    ScopeAnchor = 1,
    EventSource = 2,
    EventTarget = 3,
    Explicit = 4,
}

/// <summary>Immutable object binding with an explicit reference only for <see cref="ObjectBindingKind.Explicit"/>.</summary>
public sealed record ObjectBinding(ObjectBindingKind Kind, ObjectRef? ExplicitReference = null);

/// <summary>Binding source for a spatial anchor referenced by a condition node.</summary>
public enum SpatialBindingKind : byte
{
    ScopeAnchor = 1,
    EventSubject = 2,
    Explicit = 3,
}

/// <summary>Immutable spatial binding with an explicit reference only for <see cref="SpatialBindingKind.Explicit"/>.</summary>
public sealed record SpatialBinding(SpatialBindingKind Kind, ObjectRef? ExplicitReference = null);

/// <summary>
/// Closed serializable condition AST root. Only sealed node types in this assembly may derive from this type;
/// the constructor is <c>private protected</c> to prevent mods or other assemblies from extending the node set.
/// </summary>
public abstract record ConditionNode
{
    public RuleValueType ResultType { get; }

    private protected ConditionNode(RuleValueType resultType) => ResultType = resultType;
}

public sealed record BooleanConstantNode(bool Value) : ConditionNode(RuleValueType.Boolean);

public sealed record Int64ConstantNode(long Value) : ConditionNode(RuleValueType.Int64);

public sealed record Fixed64ConstantNode(Fixed64 Value) : ConditionNode(RuleValueType.Fixed64);

public sealed record StringIdConstantNode(string Value) : ConditionNode(RuleValueType.StringId);

public sealed record ObjectRefConstantNode(ObjectRef Value) : ConditionNode(RuleValueType.ObjectRef);

public sealed record EnumIdConstantNode(string EnumNamespace, string Value)
    : ConditionNode(RuleValueType.EnumId);

public sealed record LogicalNode(ConditionOp Op, IReadOnlyList<ConditionNode> Children)
    : ConditionNode(RuleValueType.Boolean)
{
    private readonly IReadOnlyList<ConditionNode>? _children = RuleContractCopy.ReadOnlyList(Children);

    public IReadOnlyList<ConditionNode> Children
    {
        get => _children!;
        init => _children = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(LogicalNode? other)
    {
        return other is not null &&
            Op == other.Op &&
            RuleContractCopy.ListEquals(_children, other._children);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Op);
        hash.Add(RuleContractCopy.ListHashCode(_children));
        return hash.ToHashCode();
    }
}

/// <summary>Fixed comparison operator set for <see cref="CompareNode"/>.</summary>
public enum ComparisonOperator : byte
{
    Equal = 1,
    NotEqual = 2,
    LessThan = 3,
    LessOrEqual = 4,
    GreaterThan = 5,
    GreaterOrEqual = 6,
}

public sealed record CompareNode(ConditionNode Left, ComparisonOperator Operator, ConditionNode Right)
    : ConditionNode(RuleValueType.Boolean);

public sealed record AttributeReadNode(ObjectBinding Binding, string AttributeId)
    : ConditionNode(RuleValueType.Fixed64);

public sealed record TagCheckNode(ObjectBinding Binding, string TagId)
    : ConditionNode(RuleValueType.Boolean);

public sealed record FieldReadNode(SpatialBinding Binding, string FieldId)
    : ConditionNode(RuleValueType.Fixed64);

public sealed record RelationCountNode(ObjectBinding Binding, string RelationTypeId)
    : ConditionNode(RuleValueType.Int64);

/// <summary>
/// Typed read of one rule-queryable field of a trigger event payload. The declared payload schema, version, field
/// id, and expected type are all checked against <see cref="ITriggerPayloadSchemaRegistry"/>.
/// </summary>
public sealed record TriggerPayloadFieldNode(
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    string NamespacedFieldId,
    RuleValueType ExpectedType) : ConditionNode(ExpectedType);

/// <summary>
/// Closed scalar value union returned by typed payload decoders. No <c>object</c>, <c>dynamic</c>, or JSON token
/// may escape the schema boundary; each concrete type reports its exact <see cref="RuleValueType"/>.
/// </summary>
public abstract record RuleValue
{
    public abstract RuleValueType Type { get; }

    private protected RuleValue()
    {
    }
}

public sealed record BooleanRuleValue(bool Value) : RuleValue
{
    public override RuleValueType Type => RuleValueType.Boolean;
}

public sealed record Int64RuleValue(long Value) : RuleValue
{
    public override RuleValueType Type => RuleValueType.Int64;
}

public sealed record Fixed64RuleValue(Fixed64 Value) : RuleValue
{
    public override RuleValueType Type => RuleValueType.Fixed64;
}

public sealed record StringIdRuleValue(string Value) : RuleValue
{
    public override RuleValueType Type => RuleValueType.StringId;
}

public sealed record ObjectRefRuleValue(ObjectRef Value) : RuleValue
{
    public override RuleValueType Type => RuleValueType.ObjectRef;
}

public sealed record EnumIdRuleValue(string EnumNamespace, string Value) : RuleValue
{
    public override RuleValueType Type => RuleValueType.EnumId;
}

public sealed record Vector3FixedRuleValue(Fixed64 X, Fixed64 Y, Fixed64 Z) : RuleValue
{
    public override RuleValueType Type => RuleValueType.Vector3Fixed;
}

/// <summary>One field exposed by a typed trigger payload schema.</summary>
public sealed record TriggerPayloadFieldDefinition(
    string NamespacedFieldId,
    RuleValueType ValueType,
    bool IsRuleQueryable);

/// <summary>Immutable typed trigger payload schema definition with unique field identifiers.</summary>
public sealed record TriggerPayloadSchemaDefinition(
    SchemaId Schema,
    int SchemaVersion,
    IReadOnlyList<TriggerPayloadFieldDefinition> Fields)
{
    private readonly IReadOnlyList<TriggerPayloadFieldDefinition>? _fields =
        RuleContractCopy.ReadOnlyList(Fields);

    public IReadOnlyList<TriggerPayloadFieldDefinition> Fields
    {
        get => _fields!;
        init => _fields = RuleContractCopy.ReadOnlyList(value);
    }

    public bool Equals(TriggerPayloadSchemaDefinition? other)
    {
        return other is not null &&
            Schema == other.Schema &&
            SchemaVersion == other.SchemaVersion &&
            RuleContractCopy.ListEquals(_fields, other._fields);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Schema);
        hash.Add(SchemaVersion);
        hash.Add(RuleContractCopy.ListHashCode(_fields));
        return hash.ToHashCode();
    }
}

/// <summary>Read-only lookup of registered typed trigger payload schemas by exact schema and version.</summary>
public interface ITriggerPayloadSchemaRegistry
{
    Result<TriggerPayloadSchemaDefinition> Get(SchemaId schema, int schemaVersion);
}
