using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class RuleEvaluatorConditionTests
{
    private static ConditionNode TriggerFieldCompare(
        string fieldId,
        RuleValueType expectedType,
        ConditionNode right,
        ComparisonOperator comparison = ComparisonOperator.Equal,
        int schemaVersion = 1)
    {
        return new CompareNode(
            new TriggerPayloadFieldNode(
                new SchemaId(ExecutionTestData.PayloadSchemaId),
                schemaVersion,
                fieldId,
                expectedType),
            comparison,
            right);
    }

    [Fact]
    public void Evaluate_ConditionLogicalAndOrNot_ReturnsTrueAndExecutesAction()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[]
            {
                new LogicalNode(
                    ConditionOp.Or,
                    new ConditionNode[]
                    {
                        new BooleanConstantNode(false),
                        new BooleanConstantNode(true),
                    }),
                new LogicalNode(
                    ConditionOp.Not,
                    new ConditionNode[] { new BooleanConstantNode(false) }),
            });

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionFixed64Ordering_ReturnsExpectedBoolean()
    {
        ConditionNode condition = new CompareNode(
            new Fixed64ConstantNode(Fixed64.FromInt64(3)),
            ComparisonOperator.GreaterThan,
            new Fixed64ConstantNode(Fixed64.FromInt64(2)));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionStringIdOrdinalComparison_ReturnsExpectedBoolean()
    {
        ConditionNode condition = new CompareNode(
            new StringIdConstantNode("b"),
            ComparisonOperator.GreaterThan,
            new StringIdConstantNode("a"));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionEnumIdComparison_UsesNamespaceAndValueOrdinal()
    {
        ConditionNode condition = new CompareNode(
            new EnumIdConstantNode("gsr.test.type", "b"),
            ComparisonOperator.GreaterThan,
            new EnumIdConstantNode("gsr.test.type", "a"));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionObjectRefEqualitySameWorld_ReturnsTrue()
    {
        ObjectRef reference = ExecutionTestData.Ref(5);
        ConditionNode condition = new CompareNode(
            new ObjectRefConstantNode(reference),
            ComparisonOperator.Equal,
            new ObjectRefConstantNode(reference));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionObjectRefOtherWorld_ReturnsWrongWorld()
    {
        ConditionNode condition = new CompareNode(
            new ObjectRefConstantNode(ExecutionTestData.Ref(5, world: ExecutionTestData.OtherWorld)),
            ComparisonOperator.Equal,
            new ObjectRefConstantNode(ExecutionTestData.Ref(5, world: ExecutionTestData.OtherWorld)));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.WrongWorld,
            RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch);
    }

    [Fact]
    public void Evaluate_ConditionCompareTypeMismatch_ReturnsSchemaMismatch()
    {
        ConditionNode condition = new CompareNode(
            new Fixed64ConstantNode(Fixed64.Zero),
            ComparisonOperator.Equal,
            new Int64ConstantNode(1));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ConditionCompareTypeMismatch);
    }

    [Fact]
    public void Evaluate_ConditionBooleanOrdering_ReturnsValidationFailed()
    {
        ConditionNode condition = new CompareNode(
            new BooleanConstantNode(true),
            ComparisonOperator.GreaterThan,
            new BooleanConstantNode(false));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ConditionCompareOperatorUnsupported);
    }

    [Fact]
    public void Evaluate_ConditionLogicalNonBooleanChild_ReturnsSchemaMismatch()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[] { new Int64ConstantNode(1) });

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ConditionLogicalTypeMismatch);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldEqual_ReadsTypedValueAndExecutes()
    {
        EvaluationHarness harness = new();
        ConditionNode condition = TriggerFieldCompare(
            ExecutionTestData.FieldType,
            RuleValueType.EnumId,
            new EnumIdConstantNode("gsr.test.type", "fire"));
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTriggerField(
            ExecutionTestData.FieldType,
            new EnumIdRuleValue("gsr.test.type", "fire"));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        Assert.True(result.Executable);
        TriggerFieldCall call = Assert.Single(scenario.Query.TriggerFieldCalls);
        Assert.Equal(new SchemaId(ExecutionTestData.PayloadSchemaId), call.ExpectedSchema);
        Assert.Equal(1, call.ExpectedSchemaVersion);
        Assert.Equal(ExecutionTestData.FieldType, call.FieldId);
        Assert.Equal(RuleValueType.EnumId, call.ExpectedType);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldNotRegistered_ReturnsNotFound()
    {
        ConditionNode condition = TriggerFieldCompare(
            "gsr.test.field.missing",
            RuleValueType.Fixed64,
            new Fixed64ConstantNode(Fixed64.Zero));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ConditionTriggerFieldNotFound);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldNotQueryable_ReturnsValidationFailed()
    {
        ConditionNode condition = TriggerFieldCompare(
            ExecutionTestData.FieldInternal,
            RuleValueType.Fixed64,
            new Fixed64ConstantNode(Fixed64.Zero));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ConditionTriggerFieldInvalid);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldDeclaredTypeMismatch_ReturnsSchemaMismatch()
    {
        ConditionNode condition = TriggerFieldCompare(
            ExecutionTestData.FieldAmount,
            RuleValueType.StringId,
            new StringIdConstantNode("x"));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ConditionTriggerFieldSchemaMismatch);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldSignalVersionMismatch_ReturnsSchemaMismatchWithoutQuery()
    {
        EvaluationHarness harness = new();
        ConditionNode condition = TriggerFieldCompare(
            ExecutionTestData.FieldAmount,
            RuleValueType.Fixed64,
            new Fixed64ConstantNode(Fixed64.Zero));
        RuleDefinition definition = harness.Definition with
        {
            Condition = condition,
            Triggers = new[] { ExecutionTestData.TriggerPlan(payloadSchemaVersion: 2) },
        };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        TriggerSignal signal = ExecutionTestData.Signal(payloadSchemaVersion: 2);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario, signal: signal);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ConditionTriggerFieldSchemaMismatch);
        Assert.Empty(scenario.Query.TriggerFieldCalls);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldQueryWrongType_ReturnsTypeMismatch()
    {
        EvaluationHarness harness = new();
        ConditionNode condition = TriggerFieldCompare(
            ExecutionTestData.FieldAmount,
            RuleValueType.Fixed64,
            new Fixed64ConstantNode(Fixed64.Zero));
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTriggerFieldResult(
            ExecutionTestData.FieldAmount,
            Result<RuleValue>.Success(new StringIdRuleValue("wrong")),
            ExecutionTestData.PayloadSchemaId,
            1,
            RuleValueType.Fixed64);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ConditionTriggerFieldTypeMismatch);
    }

    [Fact]
    public void Evaluate_ConditionTriggerFieldQueryFails_PropagatesErrorCode()
    {
        EvaluationHarness harness = new();
        ConditionNode condition = TriggerFieldCompare(
            ExecutionTestData.FieldAmount,
            RuleValueType.Fixed64,
            new Fixed64ConstantNode(Fixed64.Zero));
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTriggerFieldResult(
            ExecutionTestData.FieldAmount,
            Result<RuleValue>.Failure(new GsrError(ErrorCode.DomainRejected, "decode rejected")),
            ExecutionTestData.PayloadSchemaId,
            1,
            RuleValueType.Fixed64);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ConditionTriggerFieldReadFailed);
    }

    [Fact]
    public void Evaluate_ConditionAttributeRead_ResolvesScopeAnchor()
    {
        ObjectRef anchor = ExecutionTestData.Ref(7);
        ConditionNode condition = new CompareNode(
            new AttributeReadNode(new ObjectBinding(ObjectBindingKind.ScopeAnchor), "gsr.test.attr"),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.FromInt64(10)));
        RuleDefinition definition = ExecutionTestData.Definition(condition: condition);
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            scope: ExecutionTestData.Scope(anchor: anchor));
        EvaluationHarness harness = new(definition, instance);
        harness.Query.SetAttribute(anchor, "gsr.test.attr", Fixed64.FromInt64(10));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionAttributeQueryFails_PropagatesErrorCode()
    {
        ObjectRef anchor = ExecutionTestData.Ref(7);
        ConditionNode condition = new CompareNode(
            new AttributeReadNode(new ObjectBinding(ObjectBindingKind.ScopeAnchor), "gsr.test.attr"),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.FromInt64(10)));
        RuleDefinition definition = ExecutionTestData.Definition(condition: condition);
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            scope: ExecutionTestData.Scope(anchor: anchor));
        EvaluationHarness harness = new(definition, instance);
        harness.Query.SetAttributeResult(
            anchor,
            "gsr.test.attr",
            Result<Fixed64>.Failure(new GsrError(ErrorCode.DomainRejected, "attribute failed")));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ConditionAttributeQueryFailed);
    }

    [Fact]
    public void Evaluate_ConditionScopeAnchorMissing_ReturnsValidationFailed()
    {
        ConditionNode condition = new CompareNode(
            new AttributeReadNode(new ObjectBinding(ObjectBindingKind.ScopeAnchor), "gsr.test.attr"),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.FromInt64(10)));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ConditionBindingMissing);
    }

    [Fact]
    public void Evaluate_ConditionEventTargetTagCheck_ReturnsTrueAndExecutes()
    {
        ConditionNode condition = new TagCheckNode(
            new ObjectBinding(ObjectBindingKind.EventTarget),
            "gsr.test.tag");
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTag(ExecutionTestData.DefaultSubject, "gsr.test.tag", true);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionEventSourceTagCheck_ReturnsTrueAndExecutes()
    {
        ConditionNode condition = new TagCheckNode(
            new ObjectBinding(ObjectBindingKind.EventSource),
            "gsr.test.tag");
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTag(ExecutionTestData.DefaultSubject, "gsr.test.tag", true);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionTagCheckFalse_Skips()
    {
        ConditionNode condition = new TagCheckNode(
            new ObjectBinding(ObjectBindingKind.EventTarget),
            "gsr.test.tag");
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTag(ExecutionTestData.DefaultSubject, "gsr.test.tag", false);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.ConditionFalse);
        Assert.Equal(0, scenario.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_ConditionTagQueryFails_PropagatesErrorCode()
    {
        ConditionNode condition = new TagCheckNode(
            new ObjectBinding(ObjectBindingKind.EventTarget),
            "gsr.test.tag");
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetTagResult(
            ExecutionTestData.DefaultSubject,
            "gsr.test.tag",
            Result<bool>.Failure(new GsrError(ErrorCode.DomainRejected, "tag failed")));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ConditionTagQueryFailed);
    }

    [Fact]
    public void Evaluate_ConditionExplicitBindingOtherWorld_ReturnsWrongWorld()
    {
        ConditionNode condition = new TagCheckNode(
            new ObjectBinding(
                ObjectBindingKind.Explicit,
                ExecutionTestData.Ref(7, world: ExecutionTestData.OtherWorld)),
            "gsr.test.tag");

        RuleEvaluationResult result = RuleEvaluatorTestHelper.EvaluateWithCondition(
            new EvaluationHarness(),
            condition);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.WrongWorld,
            RuleExecutionDiagnosticCodes.ConditionBindingWorldMismatch);
    }

    [Fact]
    public void Evaluate_ConditionFieldRead_ResolvesEventSubject()
    {
        ConditionNode condition = new CompareNode(
            new FieldReadNode(
                new SpatialBinding(SpatialBindingKind.EventSubject),
                "gsr.test.field"),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.FromInt64(5)));
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetField(
            ExecutionTestData.DefaultSubject,
            "gsr.test.field",
            Fixed64.FromInt64(5));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionFieldQueryFails_PropagatesErrorCode()
    {
        ConditionNode condition = new CompareNode(
            new FieldReadNode(
                new SpatialBinding(SpatialBindingKind.EventSubject),
                "gsr.test.field"),
            ComparisonOperator.Equal,
            new Fixed64ConstantNode(Fixed64.FromInt64(5)));
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetFieldResult(
            ExecutionTestData.DefaultSubject,
            "gsr.test.field",
            Result<Fixed64>.Failure(new GsrError(ErrorCode.DomainRejected, "field failed")));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ConditionFieldQueryFailed);
    }

    [Fact]
    public void Evaluate_ConditionRelationCount_ComparesInt64()
    {
        ObjectRef reference = ExecutionTestData.Ref(5);
        ConditionNode condition = new CompareNode(
            new RelationCountNode(
                new ObjectBinding(ObjectBindingKind.Explicit, reference),
                "gsr.test.relation"),
            ComparisonOperator.Equal,
            new Int64ConstantNode(3));
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetRelationCount(reference, "gsr.test.relation", 3);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void Evaluate_ConditionRelationQueryFails_PropagatesErrorCode()
    {
        ObjectRef reference = ExecutionTestData.Ref(5);
        ConditionNode condition = new CompareNode(
            new RelationCountNode(
                new ObjectBinding(ObjectBindingKind.Explicit, reference),
                "gsr.test.relation"),
            ComparisonOperator.Equal,
            new Int64ConstantNode(3));
        EvaluationHarness harness = new();
        RuleDefinition definition = harness.Definition with { Condition = condition };
        RuleInstanceRecord instance = harness.Instance with { Definition = definition.Definition };
        EvaluationHarness scenario = new(definition, instance);
        scenario.Query.SetAlive(ExecutionTestData.Ref(5));
        scenario.Query.SetRelationCountResult(
            reference,
            "gsr.test.relation",
            Result<long>.Failure(new GsrError(ErrorCode.DomainRejected, "relation failed")));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ConditionRelationQueryFailed);
    }

    [Fact]
    public void Evaluate_RemainingInstructionsZero_ReturnsBudgetExceededAndFaultsRule()
    {
        EvaluationHarness harness = new();
        RuleEvaluator evaluator = harness.CreateEvaluator();
        TriggerSignal signal = ExecutionTestData.Signal();
        RuleWakeup wakeup = new(harness.Instance.InstanceId, signal);
        RuleEvaluationContext context = ExecutionTestData.Context(harness.Query, remainingInstructions: 0);

        RuleEvaluationResult result = evaluator.Evaluate(harness.Instance.InstanceId, wakeup, context);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.InstructionBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(RuleInstanceState.Faulted, harness.Store.Get(harness.Instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_DefinitionInstructionCapExceeded_ReturnsBudgetExceededAndFaultsRule()
    {
        ConditionNode condition = new LogicalNode(
            ConditionOp.And,
            new ConditionNode[]
            {
                new BooleanConstantNode(true),
                new BooleanConstantNode(true),
            });
        RuleDefinition definition = ExecutionTestData.Definition(
            condition: condition,
            budget: ExecutionTestData.Budget(maxInstructions: 1));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.InstructionBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(RuleInstanceState.Faulted, harness.Store.Get(instance.InstanceId).Value.State);
    }
}
