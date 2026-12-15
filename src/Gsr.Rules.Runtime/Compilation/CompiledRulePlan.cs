using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Compilation;

/// <summary>
/// Deterministic ordering for <see cref="RuleDependencyKey"/> collections. Dependencies compare by numeric
/// dependency kind and then by ordinal namespaced key so enumeration never depends on hash codes or culture.
/// </summary>
internal static class RuleDependencyOrder
{
    public static int Compare(RuleDependencyKey left, RuleDependencyKey right)
    {
        int kindComparison = ((byte)left.Kind).CompareTo((byte)right.Kind);
        return kindComparison != 0
            ? kindComparison
            : string.CompareOrdinal(left.NamespacedKey, right.NamespacedKey);
    }
}

/// <summary>
/// Builds the stable SHA-256 plan hash over canonical little-endian binary input. The encoding is independent of
/// process hash codes, culture, dictionary enumeration order, and platform byte order.
/// </summary>
internal static class RulePlanHashBuilder
{
    private const string HashDomain = "GSR-RULE-PLAN";
    private const int EncodingVersion = 1;

    private const byte NodeBooleanConstant = 1;
    private const byte NodeInt64Constant = 2;
    private const byte NodeFixed64Constant = 3;
    private const byte NodeStringIdConstant = 4;
    private const byte NodeObjectRefConstant = 5;
    private const byte NodeEnumIdConstant = 6;
    private const byte NodeLogical = 7;
    private const byte NodeCompare = 8;
    private const byte NodeAttributeRead = 9;
    private const byte NodeTagCheck = 10;
    private const byte NodeFieldRead = 11;
    private const byte NodeRelationCount = 12;
    private const byte NodeTriggerPayloadField = 13;

    private const byte ValueBoolean = 1;
    private const byte ValueInt64 = 2;
    private const byte ValueFixed64 = 3;
    private const byte ValueStringId = 4;
    private const byte ValueObjectRef = 5;
    private const byte ValueEnumId = 6;
    private const byte ValueVector3Fixed = 7;

    private const byte BindingLiteral = 1;
    private const byte BindingTriggerField = 2;
    private const byte BindingTargetObject = 3;
    private const byte BindingScopeAnchor = 4;
    private const byte BindingTriggerSubject = 5;

    public static string BuildPlanHash(
        RuleDefinition definition,
        RuleCompileContext context,
        IReadOnlyList<RuleDependencyKey> sortedDependencies,
        int estimatedCost,
        IReadOnlyList<TriggerPayloadSchemaDefinition?> triggerSchemas,
        IReadOnlyList<ActionParameterSchemaDefinition?> actionSchemas)
    {
        CanonicalWriter writer = new();
        writer.WriteString(HashDomain);
        writer.WriteInt32(EncodingVersion);
        writer.WriteString(RuleCompiler.CompilerVersion);

        WriteContext(writer, context);
        WriteDefinition(writer, definition, triggerSchemas, actionSchemas);
        WriteDependencies(writer, sortedDependencies);
        writer.WriteInt32(estimatedCost);

        byte[] digest = SHA256.HashData(writer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void WriteContext(CanonicalWriter writer, RuleCompileContext context)
    {
        writer.WriteInt32(context.MaximumInstructionBudget);
        writer.WriteInt32(context.MaximumTargetBudget);
        WriteStringSet(writer, context.RegisteredTriggers is null
            ? null
            : context.RegisteredTriggers.Select(static kind => kind.Value));
        WriteStringSet(writer, context.RegisteredActions is null
            ? null
            : context.RegisteredActions.Select(static kind => kind.Value));
        WriteStringSet(writer, context.RegisteredResolvers is null
            ? null
            : context.RegisteredResolvers.Select(static resolver => resolver.Value));
    }

    private static void WriteStringSet(CanonicalWriter writer, IEnumerable<string>? values)
    {
        if (values is null)
        {
            writer.WriteInt32(0);
            return;
        }

        List<string> sorted = new(values);
        sorted.Sort(StringComparer.Ordinal);
        writer.WriteInt32(sorted.Count);
        for (int index = 0; index < sorted.Count; index++)
        {
            writer.WriteString(sorted[index]);
        }
    }

    private static void WriteDefinition(
        CanonicalWriter writer,
        RuleDefinition definition,
        IReadOnlyList<TriggerPayloadSchemaDefinition?> triggerSchemas,
        IReadOnlyList<ActionParameterSchemaDefinition?> actionSchemas)
    {
        DefinitionRef reference = definition.Definition;
        writer.WriteString(reference.Id.Namespace);
        writer.WriteString(reference.Id.Name);
        writer.WriteInt32(reference.Version.Major);
        writer.WriteInt32(reference.Version.Minor);
        writer.WriteInt32(reference.Version.Patch);
        writer.WriteString(reference.ContentHash);
        writer.WriteByte((byte)definition.ScopePolicy);

        IReadOnlyList<TriggerPlan>? triggers = definition.Triggers;
        writer.WriteInt32(triggers?.Count ?? 0);
        if (triggers is not null)
        {
            for (int index = 0; index < triggers.Count; index++)
            {
                TriggerPlan trigger = triggers[index];
                writer.WriteString(trigger.Kind.Value);
                writer.WriteString(trigger.Schema.Value);
                writer.WriteInt32(trigger.SchemaVersion);
                writer.WriteBytes(trigger.Parameters.Span);
                WriteTriggerSchema(
                    writer,
                    index < triggerSchemas.Count ? triggerSchemas[index] : null);
            }
        }

        WriteConditionNode(writer, definition.Condition);
        WriteTarget(writer, definition.Targets);

        IReadOnlyList<ActionNode>? actions = definition.Actions;
        writer.WriteInt32(actions?.Count ?? 0);
        if (actions is not null)
        {
            for (int index = 0; index < actions.Count; index++)
            {
                ActionNode action = actions[index];
                writer.WriteString(action.Kind.Value);
                writer.WriteString(action.Schema.Value);
                writer.WriteInt32(action.SchemaVersion);
                writer.WriteBytes(action.Parameters.Span);
                IReadOnlyList<ActionParameterBinding>? inputs = action.Inputs;
                writer.WriteInt32(inputs?.Count ?? 0);
                if (inputs is not null)
                {
                    for (int inputIndex = 0; inputIndex < inputs.Count; inputIndex++)
                    {
                        ActionParameterBinding binding = inputs[inputIndex];
                        writer.WriteString(binding.NamespacedParameterId);
                        WriteActionValueBinding(writer, binding.Value);
                    }
                }

                WriteActionSchema(
                    writer,
                    index < actionSchemas.Count ? actionSchemas[index] : null);
            }
        }

        writer.WriteByte((byte)definition.TargetBinding);
        writer.WriteByte((byte)definition.RemovalPolicy);
        WriteLifecycle(writer, definition.Lifecycle);
        writer.WriteByte((byte)definition.ConflictPolicy);
        writer.WriteInt32(definition.Priority);
        writer.WriteString(definition.ConflictGroup);
        WriteBudget(writer, definition.Budget);
    }

    private static void WriteTriggerSchema(
        CanonicalWriter writer,
        TriggerPayloadSchemaDefinition? schema)
    {
        if (schema is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteString(schema.Schema.Value);
        writer.WriteInt32(schema.SchemaVersion);
        List<TriggerPayloadFieldDefinition> fields = new();
        if (schema.Fields is not null)
        {
            for (int index = 0; index < schema.Fields.Count; index++)
            {
                TriggerPayloadFieldDefinition? field = schema.Fields[index];
                if (field is not null)
                {
                    fields.Add(field);
                }
            }
        }

        fields.Sort(static (left, right) =>
        {
            int idComparison = string.CompareOrdinal(left.NamespacedFieldId, right.NamespacedFieldId);
            if (idComparison != 0)
            {
                return idComparison;
            }

            int typeComparison = ((byte)left.ValueType).CompareTo((byte)right.ValueType);
            return typeComparison != 0
                ? typeComparison
                : left.IsRuleQueryable.CompareTo(right.IsRuleQueryable);
        });
        writer.WriteInt32(fields.Count);
        for (int index = 0; index < fields.Count; index++)
        {
            TriggerPayloadFieldDefinition field = fields[index];
            writer.WriteString(field.NamespacedFieldId);
            writer.WriteByte((byte)field.ValueType);
            writer.WriteBoolean(field.IsRuleQueryable);
        }
    }

    private static void WriteActionSchema(
        CanonicalWriter writer,
        ActionParameterSchemaDefinition? schema)
    {
        if (schema is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteString(schema.Kind.Value);
        writer.WriteString(schema.Schema.Value);
        writer.WriteInt32(schema.SchemaVersion);
        List<ActionParameterDefinition> parameters = new();
        if (schema.Parameters is not null)
        {
            for (int index = 0; index < schema.Parameters.Count; index++)
            {
                ActionParameterDefinition? parameter = schema.Parameters[index];
                if (parameter is not null)
                {
                    parameters.Add(parameter);
                }
            }
        }

        parameters.Sort(static (left, right) =>
        {
            int idComparison = string.CompareOrdinal(
                left.NamespacedParameterId,
                right.NamespacedParameterId);
            if (idComparison != 0)
            {
                return idComparison;
            }

            int typeComparison = ((byte)left.ValueType).CompareTo((byte)right.ValueType);
            return typeComparison != 0
                ? typeComparison
                : left.IsRequired.CompareTo(right.IsRequired);
        });
        writer.WriteInt32(parameters.Count);
        for (int index = 0; index < parameters.Count; index++)
        {
            ActionParameterDefinition parameter = parameters[index];
            writer.WriteString(parameter.NamespacedParameterId);
            writer.WriteByte((byte)parameter.ValueType);
            writer.WriteBoolean(parameter.IsRequired);
        }
    }

    private static void WriteConditionNode(CanonicalWriter writer, ConditionNode? node)
    {
        if (node is null)
        {
            writer.WriteByte(0);
            return;
        }

        switch (node)
        {
            case BooleanConstantNode constant:
                writer.WriteByte(NodeBooleanConstant);
                writer.WriteBoolean(constant.Value);
                break;
            case Int64ConstantNode constant:
                writer.WriteByte(NodeInt64Constant);
                writer.WriteInt64(constant.Value);
                break;
            case Fixed64ConstantNode constant:
                writer.WriteByte(NodeFixed64Constant);
                writer.WriteInt64(constant.Value.Raw);
                break;
            case StringIdConstantNode constant:
                writer.WriteByte(NodeStringIdConstant);
                writer.WriteString(constant.Value);
                break;
            case ObjectRefConstantNode constant:
                writer.WriteByte(NodeObjectRefConstant);
                WriteObjectRef(writer, constant.Value);
                break;
            case EnumIdConstantNode constant:
                writer.WriteByte(NodeEnumIdConstant);
                writer.WriteString(constant.EnumNamespace);
                writer.WriteString(constant.Value);
                break;
            case LogicalNode logical:
                writer.WriteByte(NodeLogical);
                writer.WriteByte((byte)logical.Op);
                IReadOnlyList<ConditionNode>? children = logical.Children;
                writer.WriteInt32(children?.Count ?? 0);
                if (children is not null)
                {
                    for (int index = 0; index < children.Count; index++)
                    {
                        WriteConditionNode(writer, children[index]);
                    }
                }

                break;
            case CompareNode compare:
                writer.WriteByte(NodeCompare);
                writer.WriteByte((byte)compare.Operator);
                WriteConditionNode(writer, compare.Left);
                WriteConditionNode(writer, compare.Right);
                break;
            case AttributeReadNode attributeRead:
                writer.WriteByte(NodeAttributeRead);
                WriteObjectBinding(writer, attributeRead.Binding);
                writer.WriteString(attributeRead.AttributeId);
                break;
            case TagCheckNode tagCheck:
                writer.WriteByte(NodeTagCheck);
                WriteObjectBinding(writer, tagCheck.Binding);
                writer.WriteString(tagCheck.TagId);
                break;
            case FieldReadNode fieldRead:
                writer.WriteByte(NodeFieldRead);
                WriteSpatialBinding(writer, fieldRead.Binding);
                writer.WriteString(fieldRead.FieldId);
                break;
            case RelationCountNode relationCount:
                writer.WriteByte(NodeRelationCount);
                WriteObjectBinding(writer, relationCount.Binding);
                writer.WriteString(relationCount.RelationTypeId);
                break;
            case TriggerPayloadFieldNode triggerField:
                writer.WriteByte(NodeTriggerPayloadField);
                writer.WriteString(triggerField.PayloadSchema.Value);
                writer.WriteInt32(triggerField.PayloadSchemaVersion);
                writer.WriteString(triggerField.NamespacedFieldId);
                writer.WriteByte((byte)triggerField.ExpectedType);
                break;
            default:
                writer.WriteByte(255);
                break;
        }
    }

    private static void WriteObjectBinding(CanonicalWriter writer, ObjectBinding? binding)
    {
        if (binding is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteByte((byte)binding.Kind);
        WriteOptionalObjectRef(writer, binding.ExplicitReference);
    }

    private static void WriteSpatialBinding(CanonicalWriter writer, SpatialBinding? binding)
    {
        if (binding is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteByte((byte)binding.Kind);
        WriteOptionalObjectRef(writer, binding.ExplicitReference);
    }

    private static void WriteOptionalObjectRef(CanonicalWriter writer, ObjectRef? reference)
    {
        if (reference is not { } value)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        WriteObjectRef(writer, value);
    }

    private static void WriteObjectRef(CanonicalWriter writer, ObjectRef reference)
    {
        writer.WriteUInt64(reference.World.High);
        writer.WriteUInt64(reference.World.Low);
        writer.WriteString(reference.Kind.Value);
        writer.WriteUInt64(reference.Id.High);
        writer.WriteUInt64(reference.Id.Low);
    }

    private static void WriteTarget(CanonicalWriter writer, TargetQueryPlan? target)
    {
        if (target is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteString(target.Resolver.Value);
        writer.WriteString(target.Schema.Value);
        writer.WriteInt32(target.SchemaVersion);
        writer.WriteBytes(target.Parameters.Span);
        writer.WriteInt32(target.MaxTargets);
        writer.WriteByte((byte)target.BindingMode);
    }

    private static void WriteActionValueBinding(CanonicalWriter writer, ActionValueBinding? binding)
    {
        switch (binding)
        {
            case LiteralActionValueBinding literal:
                writer.WriteByte(BindingLiteral);
                WriteRuleValue(writer, literal.Value);
                break;
            case TriggerFieldActionValueBinding triggerField:
                writer.WriteByte(BindingTriggerField);
                writer.WriteString(triggerField.PayloadSchema.Value);
                writer.WriteInt32(triggerField.PayloadSchemaVersion);
                writer.WriteString(triggerField.NamespacedFieldId);
                writer.WriteByte((byte)triggerField.ExpectedType);
                break;
            case TargetObjectActionValueBinding:
                writer.WriteByte(BindingTargetObject);
                break;
            case ScopeAnchorActionValueBinding:
                writer.WriteByte(BindingScopeAnchor);
                break;
            case TriggerSubjectActionValueBinding:
                writer.WriteByte(BindingTriggerSubject);
                break;
            default:
                writer.WriteByte(0);
                break;
        }
    }

    private static void WriteRuleValue(CanonicalWriter writer, RuleValue? value)
    {
        switch (value)
        {
            case BooleanRuleValue booleanValue:
                writer.WriteByte(ValueBoolean);
                writer.WriteBoolean(booleanValue.Value);
                break;
            case Int64RuleValue int64Value:
                writer.WriteByte(ValueInt64);
                writer.WriteInt64(int64Value.Value);
                break;
            case Fixed64RuleValue fixed64Value:
                writer.WriteByte(ValueFixed64);
                writer.WriteInt64(fixed64Value.Value.Raw);
                break;
            case StringIdRuleValue stringIdValue:
                writer.WriteByte(ValueStringId);
                writer.WriteString(stringIdValue.Value);
                break;
            case ObjectRefRuleValue objectRefValue:
                writer.WriteByte(ValueObjectRef);
                WriteObjectRef(writer, objectRefValue.Value);
                break;
            case EnumIdRuleValue enumIdValue:
                writer.WriteByte(ValueEnumId);
                writer.WriteString(enumIdValue.EnumNamespace);
                writer.WriteString(enumIdValue.Value);
                break;
            case Vector3FixedRuleValue vectorValue:
                writer.WriteByte(ValueVector3Fixed);
                writer.WriteInt64(vectorValue.X.Raw);
                writer.WriteInt64(vectorValue.Y.Raw);
                writer.WriteInt64(vectorValue.Z.Raw);
                break;
            default:
                writer.WriteByte(0);
                break;
        }
    }

    private static void WriteLifecycle(CanonicalWriter writer, RuleLifecyclePolicy? lifecycle)
    {
        if (lifecycle is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteByte((byte)lifecycle.Mode);
        writer.WriteByte((byte)lifecycle.RefreshPolicy);
        writer.WriteInt32(lifecycle.MaximumActivations);
        if (lifecycle.Duration is { } duration)
        {
            writer.WriteByte(1);
            writer.WriteString(duration.Domain.Value);
            writer.WriteInt64(duration.Units);
        }
        else
        {
            writer.WriteByte(0);
        }
    }

    private static void WriteBudget(CanonicalWriter writer, RuleExecutionBudget? budget)
    {
        if (budget is null)
        {
            writer.WriteByte(0);
            return;
        }

        writer.WriteByte(1);
        writer.WriteInt32(budget.MaxInstructions);
        writer.WriteInt32(budget.MaxTargets);
        writer.WriteInt32(budget.MaxCommands);
        writer.WriteInt32(budget.MaxEvents);
        writer.WriteInt32(budget.MaxCausalDepth);
        writer.WriteInt32(budget.MaxActivationsPerWindow);
    }

    private static void WriteDependencies(
        CanonicalWriter writer,
        IReadOnlyList<RuleDependencyKey> dependencies)
    {
        RuleDependencyKey[] sorted = dependencies.ToArray();
        Array.Sort(sorted, static (left, right) => RuleDependencyOrder.Compare(left, right));
        writer.WriteInt32(sorted.Length);
        for (int index = 0; index < sorted.Length; index++)
        {
            RuleDependencyKey dependency = sorted[index];
            writer.WriteByte((byte)dependency.Kind);
            writer.WriteString(dependency.NamespacedKey);
        }
    }

    private sealed class CanonicalWriter
    {
        private readonly List<byte> _bytes = new();

        public void WriteByte(byte value) => _bytes.Add(value);

        public void WriteBoolean(bool value) => _bytes.Add(value ? (byte)1 : (byte)0);

        public void WriteInt32(int value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            Append(buffer);
        }

        public void WriteInt64(long value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
            Append(buffer);
        }

        public void WriteUInt64(ulong value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
            Append(buffer);
        }

        public void WriteString(string? value)
        {
            if (value is null)
            {
                _bytes.Add(0);
                return;
            }

            _bytes.Add(1);
            byte[] encoded = Encoding.UTF8.GetBytes(value);
            WriteInt32(encoded.Length);
            Append(encoded);
        }

        public void WriteBytes(ReadOnlySpan<byte> value)
        {
            WriteInt32(value.Length);
            Append(value);
        }

        public byte[] ToArray() => _bytes.ToArray();

        private void Append(ReadOnlySpan<byte> value)
        {
            for (int index = 0; index < value.Length; index++)
            {
                _bytes.Add(value[index]);
            }
        }
    }
}
