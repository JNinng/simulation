using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class ActionPlannerTests
{
    private static ActionPlanOutcome Plan(
        EvaluationHarness harness,
        ActionNode? action,
        RuleScope? scope = null,
        ObjectRef? target = null,
        TriggerSignal? signal = null,
        RuleEvaluationContext? context = null,
        ActionPlanner? planner = null,
        int actionOrdinal = 0,
        int maximumCommands = int.MaxValue,
        bool configureTargetAlive = true)
    {
        ObjectRef effectiveTarget = target ?? ExecutionTestData.Ref(5);
        if (configureTargetAlive)
        {
            harness.Query.SetAlive(effectiveTarget);
        }

        TriggerSignal effectiveSignal = signal ?? ExecutionTestData.Signal();
        RuleWakeup wakeup = new(harness.Instance.InstanceId, effectiveSignal);
        RuleEvaluationContext effectiveContext = context ?? ExecutionTestData.Context(harness.Query);
        return (planner ?? harness.CreateActionPlanner()).Plan(
            action,
            actionOrdinal,
            scope ?? ExecutionTestData.Scope(),
            effectiveTarget,
            wakeup,
            effectiveContext,
            maximumCommands);
    }

    private static TestCommand Command(ulong seed, ObjectRef? target = null)
    {
        return new TestCommand(
            new CommandId(ExecutionTestData.Stable(seed)),
            new SchemaId(ExecutionTestData.CommandSchemaIdValue),
            1,
            ExecutionTestData.Stable(10),
            0,
            target ?? ExecutionTestData.Ref(5),
            target ?? ExecutionTestData.Ref(5),
            Fixed64.FromInt64(1),
            null,
            null,
            ExecutionTestData.DefaultCausality,
            new EventId(ExecutionTestData.Stable(30)));
    }

    private static RecordingActionProvider Provider(
        Func<ReadOnlyMemory<byte>, IReadOnlyList<ResolvedActionParameter>, RuleActionExecutionContext,
            Result<IReadOnlyList<ICommand>>> handler)
    {
        return new RecordingActionProvider(
            new ActionKindId(ExecutionTestData.ActionKindIdValue),
            new SchemaId(ExecutionTestData.ActionSchemaIdValue),
            1,
            handler);
    }

    private static void AssertFailure(
        ActionPlanOutcome outcome,
        ErrorCode expectedErrorCode,
        string expectedDiagnosticCode,
        bool expectedProviderFault)
    {
        Assert.False(outcome.IsSuccess);
        Assert.Null(outcome.PlannedAction);
        Assert.Equal(expectedErrorCode, outcome.ErrorCode);
        Assert.Equal(expectedProviderFault, outcome.RequiresRuleFault);
        Assert.Contains(
            outcome.Diagnostics,
            diagnostic => diagnostic.IsError && diagnostic.Code == expectedDiagnosticCode);
    }

    [Fact]
    public void Plan_AllClosedBindingTypes_ResolvesInSchemaOrderAndCallsProvider()
    {
        EvaluationHarness harness = new();
        ObjectRef target = ExecutionTestData.Ref(5);
        ObjectRef anchor = ExecutionTestData.Ref(7);
        ObjectRef subject = ExecutionTestData.Ref(8);
        harness.Query.SetAlive(anchor);
        harness.Query.SetAlive(subject);
        harness.Query.SetTriggerField(ExecutionTestData.FieldText, new StringIdRuleValue("warp"));
        TriggerSignal signal = ExecutionTestData.Signal(subject: subject);
        RuleScope scope = ExecutionTestData.Scope(anchor: anchor);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamTrait,
                new EnumIdRuleValue("gsr.test.type", "fire")),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamSubjectRef,
                new TriggerSubjectActionValueBinding()),
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.FromInt64(7))),
            new ActionParameterBinding(
                ExecutionTestData.ParamNote,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    ExecutionTestData.FieldText,
                    RuleValueType.StringId)),
            new ActionParameterBinding(
                ExecutionTestData.ParamAnchorRef,
                new ScopeAnchorActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action, scope: scope, target: target, signal: signal);

        Assert.True(outcome.IsSuccess);
        PlannedRuleAction planned = outcome.PlannedAction!;
        Assert.Equal(
            new[]
            {
                ExecutionTestData.ParamAmount,
                ExecutionTestData.ParamRef,
                ExecutionTestData.ParamNote,
                ExecutionTestData.ParamTrait,
                ExecutionTestData.ParamAnchorRef,
                ExecutionTestData.ParamSubjectRef,
            },
            planned.Parameters.Select(static parameter => parameter.NamespacedParameterId).ToArray());
        Assert.Equal(
            Fixed64.FromInt64(7),
            Assert.IsType<Fixed64RuleValue>(planned.Parameters[0].Value).Value);
        Assert.Equal(target, Assert.IsType<ObjectRefRuleValue>(planned.Parameters[1].Value).Value);
        Assert.Equal(
            "warp",
            Assert.IsType<StringIdRuleValue>(planned.Parameters[2].Value).Value);
        Assert.Equal(
            new EnumIdRuleValue("gsr.test.type", "fire"),
            Assert.IsType<EnumIdRuleValue>(planned.Parameters[3].Value));
        Assert.Equal(anchor, Assert.IsType<ObjectRefRuleValue>(planned.Parameters[4].Value).Value);
        Assert.Equal(subject, Assert.IsType<ObjectRefRuleValue>(planned.Parameters[5].Value).Value);
        RecordedActionCall call = Assert.Single(harness.DefaultProvider.Calls);
        Assert.Equal(action.Parameters.ToArray(), call.Parameters);
        Assert.Equal(6, call.Inputs.Count);
        Assert.Equal(target, call.Context.Target);
        Assert.Equal(scope, call.Context.Scope);
        Assert.Equal(signal, call.Context.Signal);
        Assert.Equal(harness.Instance.InstanceId, call.Context.RuleInstanceId);
        Assert.Equal(ExecutionTestData.World, call.Context.WorldId);
        Assert.Equal(10, call.Context.SimulationTick);
        Assert.Equal(0, call.Context.ActionOrdinal);
        Assert.Equal(ExecutionTestData.DefaultCausality, call.Context.Causality);
        Assert.Same(harness.Query, call.Context.Query);
        TestCommand command = Assert.IsType<TestCommand>(Assert.Single(planned.Commands));
        Assert.Equal(Fixed64.FromInt64(7), command.Amount);
        Assert.Equal(target, command.Target);
        Assert.Equal(target, command.Reference);
    }

    [Fact]
    public void Plan_DefaultBindings_BuildsTypedCommandWithContextMetadata()
    {
        EvaluationHarness harness = new();
        TriggerSignal signal = ExecutionTestData.Signal();
        ObjectRef target = ExecutionTestData.Ref(5);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode(), target: target, signal: signal);

        Assert.True(outcome.IsSuccess);
        TestCommand command = Assert.IsType<TestCommand>(Assert.Single(outcome.PlannedAction!.Commands));
        Assert.Equal(harness.Instance.InstanceId, command.RuleInstanceId);
        Assert.Equal(0, command.ActionOrdinal);
        Assert.Equal(target, command.Target);
        Assert.Equal(target, command.Reference);
        Assert.Equal(Fixed64.FromInt64(5), command.Amount);
        Assert.Equal(ExecutionTestData.DefaultCausality, command.Causality);
        Assert.Equal(signal.EventId, command.ParentEvent);
        Assert.Equal(new SchemaId(ExecutionTestData.CommandSchemaIdValue), command.Schema);
        Assert.Equal(1, command.SchemaVersion);
        Assert.False(command.Id.IsEmpty);
    }

    [Fact]
    public void Plan_NullAction_ReturnsActionNull()
    {
        EvaluationHarness harness = new();

        ActionPlanOutcome outcome = Plan(harness, null);

        AssertFailure(
            outcome,
            ErrorCode.InvalidArgument,
            RuleExecutionDiagnosticCodes.ActionNull,
            false);
    }

    [Fact]
    public void Plan_NegativeActionOrdinal_ReturnsInvalidArgument()
    {
        EvaluationHarness harness = new();

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode(), actionOrdinal: -1);

        AssertFailure(
            outcome,
            ErrorCode.InvalidArgument,
            RuleExecutionDiagnosticCodes.ActionInvalidArgument,
            false);
    }

    [Fact]
    public void Plan_UnknownActionSchema_ReturnsNotFound()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(
            kind: new ActionKindId("gsr.test.unknown-action"),
            schema: new SchemaId("gsr.test.unknown-schema"));

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
            false);
    }

    [Fact]
    public void Plan_ActionSchemaVersionMismatch_ReturnsSchemaMismatch()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(schemaVersion: 2);

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ActionSchemaNotRegistered,
            false);
    }

    [Fact]
    public void Plan_MissingRequiredParameter_ReturnsRequiredMissing()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingRequiredMissing,
            false);
        Assert.Empty(harness.DefaultProvider.Calls);
    }

    [Fact]
    public void Plan_DuplicateParameterBinding_ReturnsDuplicateIdentity()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.FromInt64(2))),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.DuplicateIdentity,
            RuleExecutionDiagnosticCodes.ActionBindingDuplicate,
            false);
    }

    [Fact]
    public void Plan_UnknownParameterBinding_ReturnsValidationFailed()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            ExecutionTestData.LiteralBinding(
                "gsr.test.param.unknown",
                new Fixed64RuleValue(Fixed64.One)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingParameterUnknown,
            false);
    }

    [Fact]
    public void Plan_BindingTypeMismatchWithParameter_ReturnsSchemaMismatch()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new StringIdRuleValue("wrong-type")),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ActionBindingTypeMismatch,
            false);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Plan_BlankStringLiteral_ReturnsLiteralInvalid(string value)
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamNote,
                new StringIdRuleValue(value)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
            false);
    }

    [Fact]
    public void Plan_InvalidEnumLiteral_ReturnsLiteralInvalid()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamTrait,
                new EnumIdRuleValue(string.Empty, "fire")),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
            false);
    }

    [Fact]
    public void Plan_InvalidObjectRefLiteral_ReturnsLiteralInvalid()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAnchorRef,
                new ObjectRefRuleValue(default)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingLiteralInvalid,
            false);
    }

    [Fact]
    public void Plan_OtherWorldObjectRefLiteral_ReturnsWrongWorld()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAnchorRef,
                new ObjectRefRuleValue(ExecutionTestData.Ref(8, world: ExecutionTestData.OtherWorld))),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.WrongWorld,
            RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
            false);
    }

    [Fact]
    public void Plan_TriggerFieldNotRegistered_ReturnsNotFound()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamNote,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    "gsr.test.field.missing",
                    RuleValueType.StringId)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldNotFound,
            false);
    }

    [Fact]
    public void Plan_TriggerFieldNotQueryable_ReturnsValidationFailed()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            new ActionParameterBinding(
                ExecutionTestData.ParamAmount,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    ExecutionTestData.FieldInternal,
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldInvalid,
            false);
    }

    [Fact]
    public void Plan_TriggerFieldExpectedTypeMismatch_ReturnsSchemaMismatch()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamNote,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    ExecutionTestData.FieldAmount,
                    RuleValueType.StringId)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldSchemaMismatch,
            false);
    }

    [Fact]
    public void Plan_TriggerSignalPayloadVersionMismatch_ReturnsSchemaMismatchWithoutQuery()
    {
        EvaluationHarness harness = new();
        TriggerSignal signal = ExecutionTestData.Signal(payloadSchemaVersion: 2);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamNote,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    ExecutionTestData.FieldText,
                    RuleValueType.StringId)),
        });

        ActionPlanOutcome outcome = Plan(harness, action, signal: signal);

        AssertFailure(
            outcome,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldSchemaMismatch,
            false);
        Assert.Empty(harness.Query.TriggerFieldCalls);
    }

    [Fact]
    public void Plan_TriggerFieldQueryReturnsWrongType_ReturnsTypeMismatch()
    {
        EvaluationHarness harness = new();
        harness.Query.SetTriggerFieldResult(
            ExecutionTestData.FieldText,
            Result<RuleValue>.Success(new Fixed64RuleValue(Fixed64.One)),
            ExecutionTestData.PayloadSchemaId,
            1,
            RuleValueType.StringId);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamNote,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    ExecutionTestData.FieldText,
                    RuleValueType.StringId)),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldTypeMismatch,
            false);
    }

    [Fact]
    public void Plan_TriggerFieldQueryFails_PropagatesErrorCode()
    {
        EvaluationHarness harness = new();
        harness.Query.SetTriggerFieldResult(
            ExecutionTestData.FieldAmount,
            Result<RuleValue>.Failure(new GsrError(ErrorCode.DomainRejected, "decode rejected")),
            ExecutionTestData.PayloadSchemaId,
            1,
            RuleValueType.Fixed64);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            new ActionParameterBinding(
                ExecutionTestData.ParamAmount,
                new TriggerFieldActionValueBinding(
                    new SchemaId(ExecutionTestData.PayloadSchemaId),
                    1,
                    ExecutionTestData.FieldAmount,
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ActionBindingTriggerFieldReadFailed,
            false);
    }

    [Fact]
    public void Plan_TargetObjectOtherWorld_ReturnsWrongWorld()
    {
        EvaluationHarness harness = new();
        ObjectRef target = ExecutionTestData.Ref(5, world: ExecutionTestData.OtherWorld);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode(), target: target);

        AssertFailure(
            outcome,
            ErrorCode.WrongWorld,
            RuleExecutionDiagnosticCodes.ActionBindingWorldMismatch,
            false);
    }

    [Fact]
    public void Plan_TargetObjectDead_ReturnsNotFound()
    {
        EvaluationHarness harness = new();
        ObjectRef target = ExecutionTestData.Ref(9);

        ActionPlanOutcome outcome = Plan(
            harness,
            ExecutionTestData.ActionNode(),
            target: target,
            configureTargetAlive: false);

        AssertFailure(
            outcome,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionBindingObjectNotAlive,
            false);
        Assert.Empty(harness.DefaultProvider.Calls);
    }

    [Fact]
    public void Plan_TargetObjectAliveQueryFails_PropagatesErrorCode()
    {
        EvaluationHarness harness = new();
        ObjectRef target = ExecutionTestData.Ref(9);
        harness.Query.SetIsAliveResult(
            target,
            Result<bool>.Failure(new GsrError(ErrorCode.DomainRejected, "alive query failed")));

        ActionPlanOutcome outcome = Plan(
            harness,
            ExecutionTestData.ActionNode(),
            target: target,
            configureTargetAlive: false);

        AssertFailure(
            outcome,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ActionBindingAliveQueryFailed,
            false);
    }

    [Fact]
    public void Plan_ScopeAnchorMissing_ReturnsTargetMissing()
    {
        EvaluationHarness harness = new();
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamAnchorRef,
                new ScopeAnchorActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingTargetMissing,
            false);
    }

    [Fact]
    public void Plan_ScopeAnchorDead_ReturnsNotFound()
    {
        EvaluationHarness harness = new();
        ObjectRef anchor = ExecutionTestData.Ref(8);
        RuleScope scope = ExecutionTestData.Scope(anchor: anchor);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamAnchorRef,
                new ScopeAnchorActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action, scope: scope);

        AssertFailure(
            outcome,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionBindingObjectNotAlive,
            false);
    }

    [Fact]
    public void Plan_TriggerSubjectMissing_ReturnsTargetMissing()
    {
        EvaluationHarness harness = new();
        TriggerSignal signal = new(
            new TriggerKindId(RuleTriggerKinds.EventType),
            10,
            new TimePoint(ExecutionTestData.GameDomain, 100),
            new EventId(ExecutionTestData.Stable(30)),
            new SchemaId(ExecutionTestData.PayloadSchemaId),
            1,
            ReadOnlyMemory<byte>.Empty,
            null,
            ExecutionTestData.DefaultCausality);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamSubjectRef,
                new TriggerSubjectActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action, signal: signal);

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingTargetMissing,
            false);
    }

    [Fact]
    public void Plan_TriggerSubjectDead_ReturnsNotFound()
    {
        EvaluationHarness harness = new();
        ObjectRef subject = ExecutionTestData.Ref(9);
        TriggerSignal signal = ExecutionTestData.Signal(subject: subject);
        ActionNode action = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                ExecutionTestData.ParamSubjectRef,
                new TriggerSubjectActionValueBinding()),
        });

        ActionPlanOutcome outcome = Plan(harness, action, signal: signal);

        AssertFailure(
            outcome,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionBindingObjectNotAlive,
            false);
    }

    [Fact]
    public void Plan_ProviderMetadataMismatch_ReturnsSchemaMismatch()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        RecordingActionProvider provider = new(
            new ActionKindId(ExecutionTestData.ActionKindIdValue),
            new SchemaId("gsr.test.other-action-schema"),
            1,
            ExecutionTestData.DefaultActionHandler);
        ActionPlanner planner = new(
            harness.ActionSchemas,
            harness.TriggerSchemas,
            new MismatchedProviderRegistry(provider));

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode(), planner: planner);

        AssertFailure(
            outcome,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
            false);
    }

    [Fact]
    public void Plan_ProviderMissing_ReturnsNotFoundWithoutFaultingRule()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionProviderNotRegistered,
            false);
    }

    [Fact]
    public void Plan_ProviderReturnsFailure_ReturnsProviderFailedAndFaultsRule()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Failure(
                new GsrError(ErrorCode.DomainRejected, "provider rejected")));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ActionProviderFailed,
            true);
        Assert.Single(provider.Calls);
    }

    [Fact]
    public void Plan_ProviderReturnsCoreInvariantFailure_PropagatesWithoutRuleFault()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Failure(
                new GsrError(ErrorCode.CoreInvariantViolation, "core invariant")));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.CoreInvariantViolation,
            RuleExecutionDiagnosticCodes.ActionProviderFailed,
            false);
    }

    [Fact]
    public void Plan_ProviderThrows_IsolatesAsProviderException()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        RecordingActionProvider provider = Provider(
            (_, _, _) => throw new InvalidOperationException("boom"));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.InternalError,
            RuleExecutionDiagnosticCodes.ActionProviderException,
            true);
    }

    [Fact]
    public void Plan_ProviderReturnsNullList_ReturnsInvalidOutput()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Success(null!));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
            true);
    }

    [Fact]
    public void Plan_ProviderReturnsNullCommand_ReturnsInvalidOutput()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { null! }));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
            true);
    }

    [Fact]
    public void Plan_ProviderReturnsInvalidCommandMetadata_ReturnsInvalidOutput()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        TestCommand invalid = Command(1) with
        {
            Id = new CommandId(default),
        };
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { invalid }));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
            true);
    }

    [Fact]
    public void Plan_ProviderReturnsDuplicateCommandIds_ReturnsInvalidOutput()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        TestCommand first = Command(1);
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { first, first }));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(harness, ExecutionTestData.ActionNode());

        AssertFailure(
            outcome,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionProviderInvalidOutput,
            true);
    }

    private sealed class MismatchedProviderRegistry : IRuleActionProviderRegistry
    {
        private readonly IRuleActionProvider _provider;

        public MismatchedProviderRegistry(IRuleActionProvider provider)
        {
            _provider = provider;
        }

        public Result<IRuleActionProvider> Get(ActionKindId kind, SchemaId schema, int schemaVersion)
        {
            _ = kind;
            _ = schema;
            _ = schemaVersion;
            return Result<IRuleActionProvider>.Success(_provider);
        }
    }

    [Fact]
    public void Plan_CommandCountExceedsBudget_ReturnsBudgetExceeded()
    {
        EvaluationHarness harness = new(registerDefaultProvider: false);
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        RecordingActionProvider provider = Provider(
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { first, second }));
        Assert.True(harness.Providers.Register(provider).IsSuccess);

        ActionPlanOutcome outcome = Plan(
            harness,
            ExecutionTestData.ActionNode(),
            maximumCommands: 1);

        AssertFailure(
            outcome,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded,
            true);
    }
}
