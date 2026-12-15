using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class ConditionAstContractTests
{
    [Theory]
    [InlineData(RuleValueType.Boolean, 1)]
    [InlineData(RuleValueType.Int64, 2)]
    [InlineData(RuleValueType.Fixed64, 3)]
    [InlineData(RuleValueType.StringId, 4)]
    [InlineData(RuleValueType.ObjectRef, 5)]
    [InlineData(RuleValueType.EnumId, 6)]
    [InlineData(RuleValueType.Vector3Fixed, 7)]
    public void RuleValueType_DefinedValue_MatchesContractNumber(RuleValueType valueType, int expected)
    {
        Assert.Equal((byte)expected, (byte)valueType);
    }

    [Theory]
    [InlineData(ConditionOp.Constant, 1)]
    [InlineData(ConditionOp.And, 2)]
    [InlineData(ConditionOp.Or, 3)]
    [InlineData(ConditionOp.Not, 4)]
    [InlineData(ConditionOp.Compare, 5)]
    [InlineData(ConditionOp.HasTag, 6)]
    [InlineData(ConditionOp.ReadAttribute, 7)]
    [InlineData(ConditionOp.ReadField, 8)]
    [InlineData(ConditionOp.ReadRelationCount, 9)]
    [InlineData(ConditionOp.ReadTriggerField, 10)]
    public void ConditionOp_DefinedValue_MatchesContractNumber(ConditionOp op, int expected)
    {
        Assert.Equal((byte)expected, (byte)op);
    }

    [Theory]
    [InlineData(ComparisonOperator.Equal, 1)]
    [InlineData(ComparisonOperator.NotEqual, 2)]
    [InlineData(ComparisonOperator.LessThan, 3)]
    [InlineData(ComparisonOperator.LessOrEqual, 4)]
    [InlineData(ComparisonOperator.GreaterThan, 5)]
    [InlineData(ComparisonOperator.GreaterOrEqual, 6)]
    public void ComparisonOperator_DefinedValue_MatchesContractNumber(ComparisonOperator op, int expected)
    {
        Assert.Equal((byte)expected, (byte)op);
    }

    [Theory]
    [InlineData(ObjectBindingKind.ScopeAnchor, 1)]
    [InlineData(ObjectBindingKind.EventSource, 2)]
    [InlineData(ObjectBindingKind.EventTarget, 3)]
    [InlineData(ObjectBindingKind.Explicit, 4)]
    public void ObjectBindingKind_DefinedValue_MatchesContractNumber(ObjectBindingKind kind, int expected)
    {
        Assert.Equal((byte)expected, (byte)kind);
    }

    [Theory]
    [InlineData(SpatialBindingKind.ScopeAnchor, 1)]
    [InlineData(SpatialBindingKind.EventSubject, 2)]
    [InlineData(SpatialBindingKind.Explicit, 3)]
    public void SpatialBindingKind_DefinedValue_MatchesContractNumber(SpatialBindingKind kind, int expected)
    {
        Assert.Equal((byte)expected, (byte)kind);
    }

    [Fact]
    public void ObjectBinding_Construction_PreservesKindAndOptionalReference()
    {
        ObjectRef reference = RuleContractTestData.CreateObjectRef(5);

        ObjectBinding binding = new(ObjectBindingKind.Explicit, reference);

        Assert.Equal(ObjectBindingKind.Explicit, binding.Kind);
        Assert.Equal(reference, binding.ExplicitReference);
    }

    [Fact]
    public void ObjectBinding_DefaultExplicitReference_IsNull()
    {
        ObjectBinding binding = new(ObjectBindingKind.ScopeAnchor);

        Assert.Null(binding.ExplicitReference);
    }

    [Fact]
    public void SpatialBinding_Construction_PreservesKindAndOptionalReference()
    {
        ObjectRef reference = RuleContractTestData.CreateObjectRef(6);

        SpatialBinding binding = new(SpatialBindingKind.Explicit, reference);

        Assert.Equal(SpatialBindingKind.Explicit, binding.Kind);
        Assert.Equal(reference, binding.ExplicitReference);
    }

    [Fact]
    public void SpatialBinding_DefaultExplicitReference_IsNull()
    {
        SpatialBinding binding = new(SpatialBindingKind.EventSubject);

        Assert.Null(binding.ExplicitReference);
    }

    [Fact]
    public void ConditionNode_DerivedTypes_AreClosedSealedContractSet()
    {
        Type[] derived = typeof(ConditionNode)
            .Assembly
            .GetExportedTypes()
            .Where(type => typeof(ConditionNode).IsAssignableFrom(type) && type != typeof(ConditionNode))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();

        string[] expectedNames =
        [
            "AttributeReadNode",
            "BooleanConstantNode",
            "CompareNode",
            "EnumIdConstantNode",
            "FieldReadNode",
            "Fixed64ConstantNode",
            "Int64ConstantNode",
            "LogicalNode",
            "ObjectRefConstantNode",
            "RelationCountNode",
            "StringIdConstantNode",
            "TagCheckNode",
            "TriggerPayloadFieldNode",
        ];
        Assert.Equal(expectedNames, derived.Select(type => type.Name).ToArray());
        Assert.All(derived, type => Assert.True(type.IsSealed));
        Assert.All(derived, type => Assert.False(type.IsAbstract));
    }

    [Fact]
    public void ConditionNode_BaseConstructor_IsPrivateProtectedAndNotPublic()
    {
        Type type = typeof(ConditionNode);

        Assert.True(type.IsAbstract);
        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        ConstructorInfo constructor = Assert.Single(constructors, item => item.IsFamilyAndAssembly);
        Assert.True(constructor.IsFamilyAndAssembly);
        Assert.False(constructor.IsPublic);
        Assert.False(constructor.IsFamily);
        Assert.Empty(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public));
    }

    [Theory]
    [InlineData(nameof(BooleanConstantNode), RuleValueType.Boolean)]
    [InlineData(nameof(Int64ConstantNode), RuleValueType.Int64)]
    [InlineData(nameof(Fixed64ConstantNode), RuleValueType.Fixed64)]
    [InlineData(nameof(StringIdConstantNode), RuleValueType.StringId)]
    [InlineData(nameof(ObjectRefConstantNode), RuleValueType.ObjectRef)]
    [InlineData(nameof(EnumIdConstantNode), RuleValueType.EnumId)]
    [InlineData(nameof(LogicalNode), RuleValueType.Boolean)]
    [InlineData(nameof(CompareNode), RuleValueType.Boolean)]
    [InlineData(nameof(AttributeReadNode), RuleValueType.Fixed64)]
    [InlineData(nameof(TagCheckNode), RuleValueType.Boolean)]
    [InlineData(nameof(FieldReadNode), RuleValueType.Fixed64)]
    [InlineData(nameof(RelationCountNode), RuleValueType.Int64)]
    [InlineData(nameof(TriggerPayloadFieldNode), RuleValueType.Vector3Fixed)]
    public void ConditionNode_ResultType_MatchesNodeContract(string nodeKind, RuleValueType expectedType)
    {
        ConditionNode node = CreateNode(nodeKind);

        Assert.Equal(expectedType, node.ResultType);
    }

    [Fact]
    public void TriggerPayloadFieldNode_Construction_PreservesSchemaVersionFieldAndType()
    {
        SchemaId schema = new("gsr.combat.damage-resolved");
        TriggerPayloadFieldNode node = new(schema, 2, "gsr.combat.damage.amount-applied", RuleValueType.Fixed64);

        Assert.Equal(schema, node.PayloadSchema);
        Assert.Equal(2, node.PayloadSchemaVersion);
        Assert.Equal("gsr.combat.damage.amount-applied", node.NamespacedFieldId);
        Assert.Equal(RuleValueType.Fixed64, node.ExpectedType);
        Assert.Equal(RuleValueType.Fixed64, node.ResultType);
    }

    [Fact]
    public void LogicalNode_EquivalentChildren_IsValueEqual()
    {
        LogicalNode first = new(
            ConditionOp.And,
            new ConditionNode[] { new BooleanConstantNode(true), new StringIdConstantNode("id") });
        LogicalNode second = new(
            ConditionOp.And,
            new ConditionNode[] { new BooleanConstantNode(true), new StringIdConstantNode("id") });

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void LogicalNode_Children_AreReadOnlyCopyOfInputList()
    {
        List<ConditionNode> children = new() { new BooleanConstantNode(true) };
        LogicalNode node = new(ConditionOp.Not, children);

        children.Clear();

        Assert.Single(node.Children);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ConditionNode>)node.Children).Add(new BooleanConstantNode(false)));
    }

    [Fact]
    public void RuleValue_DerivedTypes_AreClosedSealedContractSet()
    {
        Type[] derived = typeof(RuleValue)
            .Assembly
            .GetExportedTypes()
            .Where(type => typeof(RuleValue).IsAssignableFrom(type) && type != typeof(RuleValue))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();

        string[] expectedNames =
        [
            "BooleanRuleValue",
            "EnumIdRuleValue",
            "Fixed64RuleValue",
            "Int64RuleValue",
            "ObjectRefRuleValue",
            "StringIdRuleValue",
            "Vector3FixedRuleValue",
        ];
        Assert.Equal(expectedNames, derived.Select(type => type.Name).ToArray());
        Assert.All(derived, type => Assert.True(type.IsSealed));
    }

    [Fact]
    public void RuleValue_BaseConstructor_IsPrivateProtectedAndNotPublic()
    {
        Type type = typeof(RuleValue);

        Assert.True(type.IsAbstract);
        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        ConstructorInfo constructor = Assert.Single(constructors, item => item.IsFamilyAndAssembly);
        Assert.True(constructor.IsFamilyAndAssembly);
        Assert.False(constructor.IsPublic);
        Assert.False(constructor.IsFamily);
        Assert.Empty(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public));
    }

    [Theory]
    [InlineData(nameof(BooleanRuleValue), RuleValueType.Boolean)]
    [InlineData(nameof(Int64RuleValue), RuleValueType.Int64)]
    [InlineData(nameof(Fixed64RuleValue), RuleValueType.Fixed64)]
    [InlineData(nameof(StringIdRuleValue), RuleValueType.StringId)]
    [InlineData(nameof(ObjectRefRuleValue), RuleValueType.ObjectRef)]
    [InlineData(nameof(EnumIdRuleValue), RuleValueType.EnumId)]
    [InlineData(nameof(Vector3FixedRuleValue), RuleValueType.Vector3Fixed)]
    public void RuleValue_Type_MatchesVariantContract(string variantKind, RuleValueType expectedType)
    {
        RuleValue value = CreateRuleValue(variantKind);

        Assert.Equal(expectedType, value.Type);
    }

    [Fact]
    public void BooleanRuleValue_Construction_PreservesValue()
    {
        Assert.True(new BooleanRuleValue(true).Value);
    }

    [Fact]
    public void Int64RuleValue_Construction_PreservesValue()
    {
        Assert.Equal(long.MinValue, new Int64RuleValue(long.MinValue).Value);
    }

    [Fact]
    public void Fixed64RuleValue_Construction_PreservesRawValue()
    {
        Assert.Equal(1234, new Fixed64RuleValue(Fixed64.FromRaw(1234)).Value.Raw);
    }

    [Fact]
    public void StringIdRuleValue_Construction_PreservesValue()
    {
        Assert.Equal("gsr.test.id", new StringIdRuleValue("gsr.test.id").Value);
    }

    [Fact]
    public void ObjectRefRuleValue_Construction_PreservesValue()
    {
        ObjectRef reference = RuleContractTestData.CreateObjectRef(4);

        Assert.Equal(reference, new ObjectRefRuleValue(reference).Value);
    }

    [Fact]
    public void EnumIdRuleValue_Construction_PreservesNamespaceAndValue()
    {
        EnumIdRuleValue value = new("gsr.damage-type", "fire");

        Assert.Equal("gsr.damage-type", value.EnumNamespace);
        Assert.Equal("fire", value.Value);
    }

    [Fact]
    public void Vector3FixedRuleValue_Construction_PreservesAllComponents()
    {
        Vector3FixedRuleValue value = new(
            Fixed64.FromRaw(1),
            Fixed64.FromRaw(2),
            Fixed64.FromRaw(3));

        Assert.Equal(1, value.X.Raw);
        Assert.Equal(2, value.Y.Raw);
        Assert.Equal(3, value.Z.Raw);
    }

    [Fact]
    public void RuleValueValidator_ExactMatchingVariant_ReturnsSuccess()
    {
        Result<Unit> result = RuleValueValidator.Validate(
            new Fixed64RuleValue(Fixed64.FromRaw(5)),
            RuleValueType.Fixed64);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void RuleValueValidator_NullValue_ReturnsInvalidArgument()
    {
        Result<Unit> result = RuleValueValidator.Validate(null, RuleValueType.Boolean);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RuleValueValidator_MismatchedType_ReturnsSchemaMismatch()
    {
        Result<Unit> result = RuleValueValidator.Validate(
            new Int64RuleValue(1),
            RuleValueType.Fixed64);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void RuleValueValidator_UndefinedExpectedType_ReturnsValidationFailed()
    {
        Result<Unit> result = RuleValueValidator.Validate(
            new BooleanRuleValue(true),
            (RuleValueType)99);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_EnumIdsWithSameNamespaceAndValue_ReturnsTrue()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new EnumIdRuleValue("gsr.damage-type", "fire"),
            new EnumIdRuleValue("gsr.damage-type", "fire"));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_EnumValueCaseDiffers_ReturnsFalse()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new EnumIdRuleValue("gsr.damage-type", "fire"),
            new EnumIdRuleValue("gsr.damage-type", "Fire"));

        Assert.True(result.IsSuccess);
        Assert.False(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_EnumNamespaceDiffers_ReturnsFalse()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new EnumIdRuleValue("gsr.damage-type", "fire"),
            new EnumIdRuleValue("gsr.damage-kind", "fire"));

        Assert.True(result.IsSuccess);
        Assert.False(result.Value);
    }

    [Fact]
    public void RuleValueComparer_CompareEnumId_SameNamespace_UsesValueOrdinalOrder()
    {
        Result<int> result = RuleValueComparer.CompareEnumId(
            new EnumIdRuleValue("gsr.damage-type", "Z"),
            new EnumIdRuleValue("gsr.damage-type", "a"));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value < 0);
    }

    [Fact]
    public void RuleValueComparer_CompareEnumId_DifferentNamespace_UsesNamespaceOrdinalOrder()
    {
        Result<int> result = RuleValueComparer.CompareEnumId(
            new EnumIdRuleValue("GSR.damage-type", "a"),
            new EnumIdRuleValue("gsr.damage-type", "a"));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value < 0);
    }

    [Fact]
    public void RuleValueComparer_CompareEnumId_NullArgument_ReturnsInvalidArgument()
    {
        Result<int> leftNull = RuleValueComparer.CompareEnumId(null, new EnumIdRuleValue("ns", "v"));
        Result<int> rightNull = RuleValueComparer.CompareEnumId(new EnumIdRuleValue("ns", "v"), null);

        Assert.False(leftNull.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, leftNull.Error.Code);
        Assert.False(rightNull.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, rightNull.Error.Code);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_DifferentVariants_ReturnsSchemaMismatch()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new Int64RuleValue(1),
            new BooleanRuleValue(true));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_NullArgument_ReturnsInvalidArgument()
    {
        Result<bool> result = RuleValueComparer.AreEqual(null, new BooleanRuleValue(true));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_BooleanVariants_RespectsExactValue()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new BooleanRuleValue(false),
            new BooleanRuleValue(false));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_Int64Variants_RespectsExactValue()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new Int64RuleValue(-5),
            new Int64RuleValue(-5));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_Fixed64Variants_RespectsExactRawValue()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new Fixed64RuleValue(Fixed64.FromRaw(9)),
            new Fixed64RuleValue(Fixed64.FromRaw(9)));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_StringIdVariants_RespectsExactValue()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new StringIdRuleValue("abc"),
            new StringIdRuleValue("abc"));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_ObjectRefVariants_RespectsExactReference()
    {
        ObjectRef reference = RuleContractTestData.CreateObjectRef(4);

        Result<bool> result = RuleValueComparer.AreEqual(
            new ObjectRefRuleValue(reference),
            new ObjectRefRuleValue(reference));

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_Vector3FixedVariants_RespectsAllComponents()
    {
        Vector3FixedRuleValue first = new(
            Fixed64.FromRaw(1),
            Fixed64.FromRaw(2),
            Fixed64.FromRaw(3));
        Vector3FixedRuleValue second = new(
            Fixed64.FromRaw(1),
            Fixed64.FromRaw(2),
            Fixed64.FromRaw(3));

        Result<bool> result = RuleValueComparer.AreEqual(first, second);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value);
    }

    [Fact]
    public void RuleValueComparer_AreEqual_StringIdCaseDiffers_ReturnsFalse()
    {
        Result<bool> result = RuleValueComparer.AreEqual(
            new StringIdRuleValue("id"),
            new StringIdRuleValue("ID"));

        Assert.True(result.IsSuccess);
        Assert.False(result.Value);
    }

    [Fact]
    public void TriggerPayloadFieldDefinition_Construction_PreservesFields()
    {
        TriggerPayloadFieldDefinition field = new("gsr.combat.damage.type", RuleValueType.EnumId, true);

        Assert.Equal("gsr.combat.damage.type", field.NamespacedFieldId);
        Assert.Equal(RuleValueType.EnumId, field.ValueType);
        Assert.True(field.IsRuleQueryable);
    }

    [Fact]
    public void TriggerPayloadSchemaDefinition_Construction_PreservesFields()
    {
        TriggerPayloadSchemaDefinition schema = RuleContractTestData.TriggerSchema();

        Assert.Equal(new SchemaId(RuleContractTestData.DamageSchemaId), schema.Schema);
        Assert.Equal(1, schema.SchemaVersion);
        Assert.Equal(4, schema.Fields.Count);
        Assert.Equal("gsr.combat.damage.type", schema.Fields[0].NamespacedFieldId);
        Assert.Equal(RuleValueType.EnumId, schema.Fields[0].ValueType);
        Assert.True(schema.Fields[0].IsRuleQueryable);
        Assert.False(schema.Fields[3].IsRuleQueryable);
    }

    [Fact]
    public void TriggerPayloadSchemaDefinition_Fields_AreReadOnlyCopyOfInputList()
    {
        List<TriggerPayloadFieldDefinition> fields = new()
        {
            new TriggerPayloadFieldDefinition("gsr.test.field", RuleValueType.Fixed64, true),
        };
        TriggerPayloadSchemaDefinition schema = new(new SchemaId("gsr.test.schema"), 1, fields);

        fields.Clear();

        Assert.Single(schema.Fields);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<TriggerPayloadFieldDefinition>)schema.Fields).Add(
                new TriggerPayloadFieldDefinition("gsr.test.other", RuleValueType.Boolean, true)));
    }

    [Fact]
    public void TriggerPayloadSchemaDefinition_EquivalentContent_IsValueEqual()
    {
        TriggerPayloadSchemaDefinition first = RuleContractTestData.TriggerSchema();
        TriggerPayloadSchemaDefinition second = RuleContractTestData.TriggerSchema();

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void TriggerPayloadFieldValidator_ValidateDecodedValue_ExactVariant_ReturnsSameValue()
    {
        TriggerPayloadFieldDefinition field = new(
            "gsr.combat.damage.amount-applied",
            RuleValueType.Fixed64,
            true);
        Fixed64RuleValue value = new(Fixed64.FromRaw(42));

        Result<RuleValue> result = TriggerPayloadFieldValidator.ValidateDecodedValue(field, value);

        Assert.True(result.IsSuccess);
        Assert.Same(value, result.Value);
    }

    [Fact]
    public void TriggerPayloadFieldValidator_ValidateDecodedValue_WrongVariant_ReturnsSchemaMismatch()
    {
        TriggerPayloadFieldDefinition field = new(
            "gsr.combat.damage.amount-applied",
            RuleValueType.Fixed64,
            true);

        Result<RuleValue> result = TriggerPayloadFieldValidator.ValidateDecodedValue(
            field,
            new Int64RuleValue(42));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void TriggerPayloadFieldValidator_ValidateDecodedValue_NullField_ReturnsInvalidArgument()
    {
        Result<RuleValue> result = TriggerPayloadFieldValidator.ValidateDecodedValue(
            null,
            new BooleanRuleValue(true));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    private static ConditionNode CreateNode(string nodeKind)
    {
        ObjectRef reference = RuleContractTestData.CreateObjectRef(2);
        return nodeKind switch
        {
            nameof(BooleanConstantNode) => new BooleanConstantNode(true),
            nameof(Int64ConstantNode) => new Int64ConstantNode(5),
            nameof(Fixed64ConstantNode) => new Fixed64ConstantNode(Fixed64.FromRaw(5)),
            nameof(StringIdConstantNode) => new StringIdConstantNode("gsr.test.id"),
            nameof(ObjectRefConstantNode) => new ObjectRefConstantNode(reference),
            nameof(EnumIdConstantNode) => new EnumIdConstantNode("gsr.test.enum", "value"),
            nameof(LogicalNode) => new LogicalNode(ConditionOp.And, Array.Empty<ConditionNode>()),
            nameof(CompareNode) => new CompareNode(
                new BooleanConstantNode(true),
                ComparisonOperator.Equal,
                new BooleanConstantNode(true)),
            nameof(AttributeReadNode) => new AttributeReadNode(
                new ObjectBinding(ObjectBindingKind.ScopeAnchor),
                "gsr.test.attribute"),
            nameof(TagCheckNode) => new TagCheckNode(
                new ObjectBinding(ObjectBindingKind.EventTarget),
                "gsr.test.tag"),
            nameof(FieldReadNode) => new FieldReadNode(
                new SpatialBinding(SpatialBindingKind.EventSubject),
                "gsr.test.field"),
            nameof(RelationCountNode) => new RelationCountNode(
                new ObjectBinding(ObjectBindingKind.EventSource),
                "gsr.test.relation"),
            nameof(TriggerPayloadFieldNode) => new TriggerPayloadFieldNode(
                new SchemaId("gsr.test.payload"),
                1,
                "gsr.test.field",
                RuleValueType.Vector3Fixed),
            _ => throw new ArgumentOutOfRangeException(nameof(nodeKind), nodeKind, "Unknown condition node fixture."),
        };
    }

    private static RuleValue CreateRuleValue(string variantKind)
    {
        return variantKind switch
        {
            nameof(BooleanRuleValue) => new BooleanRuleValue(true),
            nameof(Int64RuleValue) => new Int64RuleValue(5),
            nameof(Fixed64RuleValue) => new Fixed64RuleValue(Fixed64.FromRaw(5)),
            nameof(StringIdRuleValue) => new StringIdRuleValue("gsr.test.id"),
            nameof(ObjectRefRuleValue) => new ObjectRefRuleValue(RuleContractTestData.CreateObjectRef(2)),
            nameof(EnumIdRuleValue) => new EnumIdRuleValue("gsr.test.enum", "value"),
            nameof(Vector3FixedRuleValue) => new Vector3FixedRuleValue(
                Fixed64.FromRaw(1),
                Fixed64.FromRaw(2),
                Fixed64.FromRaw(3)),
            _ => throw new ArgumentOutOfRangeException(nameof(variantKind), variantKind, "Unknown rule value fixture."),
        };
    }
}
