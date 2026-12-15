using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Xunit;

namespace Gsr.Rules.UnitTests.Compilation;

public sealed class RuleCompilerAstTests
{
    private static RuleCompileResult CompileCondition(
        ConditionNode condition,
        RuleCompileContext? context = null,
        RuleDefinition? definition = null)
    {
        RuleDefinition compiled = definition ?? RuleCompilerTestData.CreateDefinition();
        compiled = compiled with { Condition = condition };
        return new RuleCompiler().Compile(compiled, context ?? RuleCompilerTestData.CreateContext());
    }

    private static CompareNode AttributeCompare(ObjectBinding? binding, string attributeId = "gsr.attr.health")
    {
        return new CompareNode(
            new AttributeReadNode(binding!, attributeId),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.Zero));
    }

    private static CompareNode FieldCompare(SpatialBinding? binding, string fieldId = "gsr.field.soil")
    {
        return new CompareNode(
            new FieldReadNode(binding!, fieldId),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.Zero));
    }

    private static CompareNode RelationCompare(ObjectBinding? binding, string relationTypeId = "gsr.rel.member")
    {
        return new CompareNode(
            new RelationCountNode(binding!, relationTypeId),
            ComparisonOperator.Equal,
            new Int64ConstantNode(0));
    }

    private static CompareNode TriggerFieldCompare(
        SchemaId schema,
        int schemaVersion,
        string fieldId,
        RuleValueType expectedType,
        ConditionNode right)
    {
        return new CompareNode(
            new TriggerPayloadFieldNode(schema, schemaVersion, fieldId, expectedType),
            ComparisonOperator.Equal,
            right);
    }

    private static ConditionNode NestedNot(int count, ConditionNode inner)
    {
        ConditionNode current = inner;
        for (int index = 0; index < count; index++)
        {
            current = new LogicalNode(ConditionOp.Not, new[] { current });
        }

        return current;
    }

    [Fact]
    public void Compile_LogicalNodeChildNotBoolean_ReturnsDiagnostic()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[]
            {
                new BooleanConstantNode(true),
                new Fixed64ConstantNode(Fixed64.One),
            });

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_LOGICAL_CHILD_TYPE_MISMATCH",
            "/condition/children/1");
    }

    [Fact]
    public void Compile_LogicalNodeEmptyChildren_ReturnsDiagnostic()
    {
        ConditionNode condition = new LogicalNode(ConditionOp.And, Array.Empty<ConditionNode>());

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_CHILDREN_EMPTY", "/condition");
    }

    [Fact]
    public void Compile_LogicalNodeNullChildren_ReturnsDiagnostic()
    {
        ConditionNode condition = new LogicalNode(ConditionOp.And, null!);

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_CHILDREN_NULL", "/condition");
    }

    [Fact]
    public void Compile_LogicalNodeNotWithTwoChildren_ReturnsDiagnostic()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.Not,
            new ConditionNode[]
            {
                new BooleanConstantNode(true),
                new BooleanConstantNode(false),
            });

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_NOT_ARITY_INVALID", "/condition");
    }

    [Fact]
    public void Compile_LogicalNodeInvalidOperator_ReturnsDiagnostic()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.Compare,
            new ConditionNode[] { new BooleanConstantNode(true) });

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_LOGICAL_OPERATOR_INVALID", "/condition");
    }

    [Fact]
    public void Compile_LogicalNodeNullChild_ReturnsDiagnostic()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[] { null!, new BooleanConstantNode(true) });

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_NODE_NULL",
            "/condition/children/0");
    }

    [Fact]
    public void Compile_LogicalNodeSharedChildReference_IsAcceptedAsDag()
    {
        BooleanConstantNode shared = new(true);
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[] { shared, shared });

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
        Assert.Equal(20, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_AstDepthAtLimit_Succeeds()
    {
        ConditionNode condition = NestedNot(64, new BooleanConstantNode(true));

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
        Assert.Equal(82, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_AstDepthAboveLimit_ReturnsDiagnostic()
    {
        ConditionNode condition = NestedNot(65, new BooleanConstantNode(true));
        string expectedPointer = "/condition" + string.Concat(Enumerable.Repeat("/children/0", 65));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_DEPTH_EXCEEDED", expectedPointer);
    }

    [Fact]
    public void Compile_AstNodeCountAtLimit_Succeeds()
    {
        ConditionNode[] children = new ConditionNode[511];
        for (int index = 0; index < children.Length; index++)
        {
            children[index] = new BooleanConstantNode(true);
        }

        ConditionNode condition = new LogicalNode(ConditionOp.And, children);
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Budget = RuleCompilerTestData.Budget(maxInstructions: 1000),
        };

        RuleCompileResult result = CompileCondition(
            condition,
            RuleCompilerTestData.CreateContext(maximumInstructionBudget: 2000),
            definition);

        Assert.True(result.IsSuccess);
        Assert.Equal(529, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_AstNodeCountAboveLimit_ReturnsDiagnostic()
    {
        ConditionNode[] children = new ConditionNode[512];
        for (int index = 0; index < children.Length; index++)
        {
            children[index] = new BooleanConstantNode(true);
        }

        ConditionNode condition = new LogicalNode(ConditionOp.And, children);
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Budget = RuleCompilerTestData.Budget(maxInstructions: 1000),
        };

        RuleCompileResult result = CompileCondition(
            condition,
            RuleCompilerTestData.CreateContext(maximumInstructionBudget: 2000),
            definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_NODE_LIMIT_EXCEEDED",
            "/condition/children/511");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Compile_CompareNodeNullOperand_ReturnsDiagnostic(bool leftNull)
    {
        ConditionNode condition = leftNull
            ? new CompareNode(null!, ComparisonOperator.Equal, new BooleanConstantNode(true))
            : new CompareNode(new BooleanConstantNode(true), ComparisonOperator.Equal, null!);
        string pointer = leftNull ? "/condition/left" : "/condition/right";

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_OPERAND_NULL", pointer);
    }

    [Fact]
    public void Compile_CompareNodeTypeMismatch_ReturnsDiagnostic()
    {
        ConditionNode condition = new CompareNode(
            new Fixed64ConstantNode(Fixed64.Zero),
            ComparisonOperator.Equal,
            new Int64ConstantNode(1));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_COMPARE_TYPE_MISMATCH", "/condition");
    }

    [Theory]
    [InlineData("boolean")]
    [InlineData("object-ref")]
    public void Compile_CompareOrderingUnsupportedType_ReturnsDiagnostic(string operandKind)
    {
        ConditionNode left;
        ConditionNode right;
        if (operandKind == "boolean")
        {
            left = new BooleanConstantNode(true);
            right = new BooleanConstantNode(false);
        }
        else
        {
            ObjectRef reference = RuleCompilerTestData.CreateObjectRef();
            left = new ObjectRefConstantNode(reference);
            right = new ObjectRefConstantNode(reference);
        }

        ConditionNode condition = new CompareNode(left, ComparisonOperator.LessThan, right);

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_COMPARISON_OPERATOR_UNSUPPORTED",
            "/condition");
    }

    [Theory]
    [InlineData("int64")]
    [InlineData("fixed64")]
    [InlineData("string-id")]
    [InlineData("enum-id")]
    public void Compile_CompareSupportedOrderingType_Succeeds(string valueKind)
    {
        ConditionNode condition = valueKind switch
        {
            "int64" => new CompareNode(
                new Int64ConstantNode(1),
                ComparisonOperator.LessThan,
                new Int64ConstantNode(2)),
            "fixed64" => new CompareNode(
                new Fixed64ConstantNode(Fixed64.Zero),
                ComparisonOperator.GreaterOrEqual,
                new Fixed64ConstantNode(Fixed64.One)),
            "string-id" => new CompareNode(
                new StringIdConstantNode("a"),
                ComparisonOperator.LessThan,
                new StringIdConstantNode("b")),
            "enum-id" => new CompareNode(
                new EnumIdConstantNode("gsr.damage-type", "fire"),
                ComparisonOperator.LessOrEqual,
                new EnumIdConstantNode("gsr.damage-type", "physical")),
            _ => throw new ArgumentOutOfRangeException(nameof(valueKind)),
        };

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
        Assert.Equal(20, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_CompareBooleanEquality_Succeeds()
    {
        ConditionNode condition = new CompareNode(
            new BooleanConstantNode(true),
            ComparisonOperator.NotEqual,
            new BooleanConstantNode(false));

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compile_CompareObjectRefConstantsDifferentWorlds_ReturnsDiagnostic()
    {
        ObjectRef left = ObjectRef.Create(
            new WorldId(1, 1),
            ObjectKindId.Create("gsr.test.entity").Value,
            RuleCompilerTestData.Stable(1)).Value;
        ObjectRef right = ObjectRef.Create(
            new WorldId(2, 2),
            ObjectKindId.Create("gsr.test.entity").Value,
            RuleCompilerTestData.Stable(2)).Value;
        ConditionNode condition = new CompareNode(
            new ObjectRefConstantNode(left),
            ComparisonOperator.Equal,
            new ObjectRefConstantNode(right));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_OBJECT_REF_WORLD_MISMATCH",
            "/condition");
    }

    [Fact]
    public void Compile_CompareObjectRefConstantsSameWorld_Succeeds()
    {
        ObjectRef reference = RuleCompilerTestData.CreateObjectRef();
        ConditionNode condition = new CompareNode(
            new ObjectRefConstantNode(reference),
            ComparisonOperator.Equal,
            new ObjectRefConstantNode(reference));

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compile_CompareUndefinedOperator_ReturnsDiagnostic()
    {
        ConditionNode condition = new CompareNode(
            new BooleanConstantNode(true),
            (ComparisonOperator)99,
            new BooleanConstantNode(false));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_COMPARISON_OPERATOR_INVALID",
            "/condition");
    }

    [Fact]
    public void Compile_CompareResultBooleanCanBeComparedForEquality_Succeeds()
    {
        ConditionNode inner = new CompareNode(
            new BooleanConstantNode(true),
            ComparisonOperator.Equal,
            new BooleanConstantNode(false));
        ConditionNode condition = new CompareNode(
            inner,
            ComparisonOperator.Equal,
            new BooleanConstantNode(true));

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
        Assert.Equal(22, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_ConditionRootNotBoolean_ReturnsDiagnostic()
    {
        ConditionNode condition = new Int64ConstantNode(1);

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_CONDITION_RESULT_TYPE_NOT_BOOLEAN",
            "/condition");
    }

    [Fact]
    public void Compile_ConditionRootTriggerFieldNonBoolean_ReturnsDiagnostic()
    {
        ConditionNode condition = new TriggerPayloadFieldNode(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            RuleCompilerTestData.DamageAmountField,
            RuleValueType.Fixed64);

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_CONDITION_RESULT_TYPE_NOT_BOOLEAN",
            "/condition");
    }

    [Fact]
    public void Compile_EmptyStringIdConstant_ReturnsDiagnostic()
    {
        ConditionNode condition = new CompareNode(
            new StringIdConstantNode(" "),
            ComparisonOperator.Equal,
            new StringIdConstantNode("valid"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_IDENTIFIER_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_EmptyEnumIdConstant_ReturnsDiagnostic()
    {
        ConditionNode condition = new CompareNode(
            new EnumIdConstantNode("", "fire"),
            ComparisonOperator.Equal,
            new EnumIdConstantNode("gsr.damage-type", "fire"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_ENUM_IDENTIFIER_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_InvalidObjectRefConstants_ReturnDiagnostics()
    {
        ConditionNode condition = new CompareNode(
            new ObjectRefConstantNode(default),
            ComparisonOperator.Equal,
            new ObjectRefConstantNode(default));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_AST_OBJECT_REF_INVALID", "/condition/left"),
            ("RULE_AST_OBJECT_REF_INVALID", "/condition/right"));
    }

    [Theory]
    [InlineData("attribute")]
    [InlineData("tag")]
    [InlineData("field")]
    [InlineData("relation")]
    public void Compile_BlankReadingNodeIdentifier_ReturnsDiagnostic(string nodeKind)
    {
        ConditionNode condition = nodeKind switch
        {
            "attribute" => AttributeCompare(new ObjectBinding(ObjectBindingKind.ScopeAnchor), " "),
            "tag" => new TagCheckNode(new ObjectBinding(ObjectBindingKind.ScopeAnchor), " "),
            "field" => FieldCompare(new SpatialBinding(SpatialBindingKind.EventSubject), " "),
            "relation" => RelationCompare(new ObjectBinding(ObjectBindingKind.ScopeAnchor), " "),
            _ => throw new ArgumentOutOfRangeException(nameof(nodeKind)),
        };
        string pointer = nodeKind == "tag" ? "/condition" : "/condition/left";

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_AST_IDENTIFIER_INVALID", pointer);
    }

    [Fact]
    public void Compile_AllReadingNodes_ProduceExactSortedDependencySet()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[]
            {
                new CompareNode(
                    new TriggerPayloadFieldNode(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        RuleCompilerTestData.DamageTypeField,
                        RuleValueType.EnumId),
                    ComparisonOperator.Equal,
                    new EnumIdConstantNode("gsr.damage-type", "fire")),
                new CompareNode(
                    new AttributeReadNode(
                        new ObjectBinding(ObjectBindingKind.ScopeAnchor),
                        "gsr.attr.health"),
                    ComparisonOperator.GreaterThan,
                    new Fixed64ConstantNode(Fixed64.Zero)),
                new TagCheckNode(
                    new ObjectBinding(ObjectBindingKind.EventTarget),
                    "gsr.tag.burning"),
                new CompareNode(
                    new FieldReadNode(
                        new SpatialBinding(SpatialBindingKind.EventSubject),
                        "gsr.field.soil"),
                    ComparisonOperator.GreaterThan,
                    new Fixed64ConstantNode(Fixed64.Zero)),
                new CompareNode(
                    new RelationCountNode(
                        new ObjectBinding(ObjectBindingKind.ScopeAnchor),
                        "gsr.rel.member"),
                    ComparisonOperator.GreaterThan,
                    new Int64ConstantNode(0)),
            });

        RuleCompileResult result = CompileCondition(condition);

        CompiledRulePlan plan = Assert.IsType<CompiledRulePlan>(result.Plan);
        Assert.Equal(38, plan.EstimatedCost);
        RuleDependencyKey[] expected =
        [
            new(RuleDependencyKind.Attribute, "gsr.attr.health"),
            new(RuleDependencyKind.Field, "gsr.field.soil"),
            new(RuleDependencyKind.Relation, "gsr.rel.member"),
            new(RuleDependencyKind.Tag, "gsr.tag.burning"),
            new(
                RuleDependencyKind.Spatial,
                RuleCompilerTestData.ResolverId + "/" + RuleCompilerTestData.TargetSchemaId + "@1"),
            new(
                RuleDependencyKind.Event,
                RuleCompilerTestData.TriggerSchemaId + "@1"),
            new(
                RuleDependencyKind.Event,
                RuleCompilerTestData.TriggerSchemaId + "@1/" + RuleCompilerTestData.DamageAmountField),
            new(
                RuleDependencyKind.Event,
                RuleCompilerTestData.TriggerSchemaId + "@1/" + RuleCompilerTestData.DamageSourceField),
            new(
                RuleDependencyKind.Event,
                RuleCompilerTestData.TriggerSchemaId + "@1/" + RuleCompilerTestData.DamageTypeField),
        ];
        Assert.Equal(expected, plan.Dependencies.ToArray());
    }

    [Fact]
    public void Compile_AttributeReadNullBinding_ReturnsDiagnostic()
    {
        RuleCompileResult result = CompileCondition(AttributeCompare(null));

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_BINDING_NULL",
            "/condition/left");
    }

    [Fact]
    public void Compile_ObjectBindingKindUndefined_ReturnsDiagnostic()
    {
        ConditionNode condition = AttributeCompare(new ObjectBinding((ObjectBindingKind)99));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_BINDING_KIND_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_ObjectBindingExplicitReferenceMissing_ReturnsDiagnostic()
    {
        ConditionNode condition = AttributeCompare(new ObjectBinding(ObjectBindingKind.Explicit));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_BINDING_REFERENCE_MISSING",
            "/condition/left");
    }

    [Fact]
    public void Compile_ObjectBindingExplicitReferenceInvalid_ReturnsDiagnostic()
    {
        ConditionNode condition = AttributeCompare(
            new ObjectBinding(ObjectBindingKind.Explicit, default(ObjectRef)));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_BINDING_REFERENCE_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_ObjectBindingNonExplicitWithReference_ReturnsDiagnostic()
    {
        ConditionNode condition = AttributeCompare(
            new ObjectBinding(ObjectBindingKind.ScopeAnchor, RuleCompilerTestData.CreateObjectRef()));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_BINDING_REFERENCE_NOT_ALLOWED",
            "/condition/left");
    }

    [Fact]
    public void Compile_ObjectBindingExplicitValidReference_Succeeds()
    {
        ConditionNode condition = AttributeCompare(
            new ObjectBinding(ObjectBindingKind.Explicit, RuleCompilerTestData.CreateObjectRef()));

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compile_FieldReadNullSpatialBinding_ReturnsDiagnostic()
    {
        RuleCompileResult result = CompileCondition(FieldCompare(null));

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_SPATIAL_BINDING_NULL",
            "/condition/left");
    }

    [Fact]
    public void Compile_SpatialBindingKindUndefined_ReturnsDiagnostic()
    {
        ConditionNode condition = FieldCompare(new SpatialBinding((SpatialBindingKind)99));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_SPATIAL_BINDING_KIND_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_SpatialBindingExplicitReferenceMissing_ReturnsDiagnostic()
    {
        ConditionNode condition = FieldCompare(new SpatialBinding(SpatialBindingKind.Explicit));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_SPATIAL_BINDING_REFERENCE_MISSING",
            "/condition/left");
    }

    [Fact]
    public void Compile_SpatialBindingExplicitReferenceInvalid_ReturnsDiagnostic()
    {
        ConditionNode condition = FieldCompare(
            new SpatialBinding(SpatialBindingKind.Explicit, default(ObjectRef)));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_SPATIAL_BINDING_REFERENCE_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_SpatialBindingNonExplicitWithReference_ReturnsDiagnostic()
    {
        ConditionNode condition = FieldCompare(
            new SpatialBinding(SpatialBindingKind.EventSubject, RuleCompilerTestData.CreateObjectRef()));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_AST_SPATIAL_BINDING_REFERENCE_NOT_ALLOWED",
            "/condition/left");
    }

    [Fact]
    public void Compile_SpatialBindingExplicitValidReference_Succeeds()
    {
        ConditionNode condition = FieldCompare(
            new SpatialBinding(SpatialBindingKind.Explicit, RuleCompilerTestData.CreateObjectRef()));

        RuleCompileResult result = CompileCondition(condition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compile_TriggerPayloadFieldUnknown_ReturnsDiagnostic()
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            "gsr.combat.damage.unknown",
            RuleValueType.EnumId,
            new EnumIdConstantNode("gsr.damage-type", "fire"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_NOT_FOUND",
            "/condition/left");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldNotQueryable_ReturnsDiagnostic()
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            RuleCompilerTestData.DamageInternalField,
            RuleValueType.Boolean,
            new BooleanConstantNode(true));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_NOT_QUERYABLE",
            "/condition/left");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldTypeMismatch_ReturnsDiagnostic()
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            RuleCompilerTestData.DamageTypeField,
            RuleValueType.Fixed64,
            new Fixed64ConstantNode(Fixed64.Zero));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_TYPE_MISMATCH",
            "/condition/left");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldSchemaNotSubscribed_ReturnsDiagnostic()
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            2,
            RuleCompilerTestData.DamageTypeField,
            RuleValueType.EnumId,
            new EnumIdConstantNode("gsr.damage-type", "fire"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_SCHEMA_NOT_SUBSCRIBED",
            "/condition/left");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldEmptySchema_ReturnsDiagnostic()
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(" "),
            1,
            RuleCompilerTestData.DamageTypeField,
            RuleValueType.EnumId,
            new EnumIdConstantNode("gsr.damage-type", "fire"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_SCHEMA_INVALID",
            "/condition/left");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Compile_TriggerPayloadFieldNonPositiveSchemaVersion_ReturnsDiagnostic(int version)
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            version,
            RuleCompilerTestData.DamageTypeField,
            RuleValueType.EnumId,
            new EnumIdConstantNode("gsr.damage-type", "fire"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_SCHEMA_VERSION_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldEmptyFieldId_ReturnsDiagnostic()
    {
        ConditionNode condition = TriggerFieldCompare(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            " ",
            RuleValueType.EnumId,
            new EnumIdConstantNode("gsr.damage-type", "fire"));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_ID_INVALID",
            "/condition/left");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldUndefinedExpectedType_ReturnsDiagnostic()
    {
        ConditionNode condition = new TriggerPayloadFieldNode(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            RuleCompilerTestData.DamageTypeField,
            (RuleValueType)99);

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_TYPE_INVALID",
            "/condition");
    }

    [Fact]
    public void Compile_TriggerPayloadFieldResultTypeMismatch_ReturnsDiagnosticsInOrder()
    {
        TriggerPayloadFieldNode node = new TriggerPayloadFieldNode(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            RuleCompilerTestData.DamageTypeField,
            RuleValueType.EnumId) with
        {
            ExpectedType = RuleValueType.Fixed64,
        };
        ConditionNode condition = new CompareNode(
            node,
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.Zero));

        RuleCompileResult result = CompileCondition(condition);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_AST_COMPARE_TYPE_MISMATCH", "/condition"),
            ("RULE_AST_RESULT_TYPE_MISMATCH", "/condition/left"),
            ("RULE_TRIGGER_FIELD_TYPE_MISMATCH", "/condition/left"));
    }

    [Fact]
    public void Compile_EstimatedCostOverflowsInt32_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(maxTargets: int.MaxValue),
            Budget = RuleCompilerTestData.Budget(
                maxInstructions: int.MaxValue,
                maxTargets: int.MaxValue),
        };
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            maximumInstructionBudget: int.MaxValue,
            maximumTargetBudget: int.MaxValue);

        RuleCompileResult result = new RuleCompiler().Compile(definition, context);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_ESTIMATED_COST_OVERFLOW", "/budget");
    }
}
