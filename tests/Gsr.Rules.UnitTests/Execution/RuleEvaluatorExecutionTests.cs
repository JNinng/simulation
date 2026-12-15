using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Targets;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class RuleEvaluatorExecutionTests
{
    private const string SecondActionKind = "gsr.test.action2";
    private const string SecondActionSchema = "gsr.test.action2";

    private static ActionParameterSchemaDefinition SecondActionSchemaDefinition()
    {
        return new ActionParameterSchemaDefinition(
            new ActionKindId(SecondActionKind),
            new SchemaId(SecondActionSchema),
            1,
            new[]
            {
                new ActionParameterDefinition(ExecutionTestData.ParamAmount, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(ExecutionTestData.ParamRef, RuleValueType.ObjectRef, true),
            });
    }

    private static ActionNode SecondActionNode(
        ulong amount = 2,
        IReadOnlyList<ActionParameterBinding>? inputs = null)
    {
        return new ActionNode(
            new ActionKindId(SecondActionKind),
            new SchemaId(SecondActionSchema),
            1,
            new byte[] { 8 },
            inputs ?? new[]
            {
                ExecutionTestData.LiteralBinding(
                    ExecutionTestData.ParamAmount,
                    new Fixed64RuleValue(Fixed64.FromInt64((long)amount))),
                new ActionParameterBinding(
                    ExecutionTestData.ParamRef,
                    new TargetObjectActionValueBinding()),
            });
    }

    private static ActionNode ActionWithAmount(ulong amountSeed)
    {
        return ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.FromInt64((long)amountSeed))),
            new ActionParameterBinding(
                ExecutionTestData.ParamRef,
                new TargetObjectActionValueBinding()),
        });
    }

    private static EvaluationHarness CreateTargetHarness(
        RecordingTargetResolver resolver,
        int maxTargets = 4,
        int budgetMaxTargets = 4,
        TargetBindingMode bindingMode = TargetBindingMode.SnapshotAtTrigger,
        TargetMissingPolicy missingPolicy = TargetMissingPolicy.Reject,
        int maximumTargetBudget = 64)
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            targets: ExecutionTestData.TargetPlan(
                resolver: resolver.ResolverKindId.Value,
                maxTargets: maxTargets,
                bindingMode: bindingMode),
            targetBinding: bindingMode,
            budget: ExecutionTestData.Budget(maxTargets: budgetMaxTargets));
        EvaluationHarness harness = new(
            definition,
            missingPolicy: missingPolicy,
            maximumTargetBudget: maximumTargetBudget);
        Assert.True(harness.Targets.Register(resolver).IsSuccess);
        return harness;
    }

    private static RuleEvaluationResult EvaluateTargetHarness(EvaluationHarness harness, TriggerSignal? signal = null)
    {
        return RuleEvaluatorTestHelper.Evaluate(harness, signal: signal);
    }

    [Fact]
    public void Evaluate_DefaultRule_CommitsBatchUpdatesInstanceAndRegistersOwnedSubscription()
    {
        EvaluationHarness harness = new();
        RuleEvaluator evaluator = harness.CreateEvaluator();
        TriggerSignal signal = ExecutionTestData.Signal();
        RuleEvaluationContext context = ExecutionTestData.Context(harness.Query);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(
            harness,
            evaluator,
            signal,
            context);

        Assert.True(result.Executable);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Empty(result.Diagnostics);
        TestCommand command = Assert.IsType<TestCommand>(Assert.Single(result.Commands));
        Assert.Equal(ExecutionTestData.DefaultSubject, command.Target);

        RuleActionBatch batch = Assert.Single(harness.Committer.Batches);
        Assert.Equal(10, Assert.Single(harness.Committer.Ticks));
        string stableKey = RuleOwnedResourceKeys
            .CreateStableTriggerSubscriptionKey(0, harness.Definition.Triggers[0])
            .Value;
        OwnedResourceKey expectedResource = RuleOwnedResourceKeys
            .CreateSubscriptionKey(harness.Instance.InstanceId, stableKey)
            .Value;
        Assert.False(batch.BatchId.IsEmpty);
        Assert.Equal(harness.Instance.InstanceId, batch.RuleInstanceId);
        Assert.Equal(harness.PlanHash, batch.DefinitionHash);
        Assert.Equal(RuleActionBatch.ComputeInstanceVersion(harness.Instance), batch.ExpectedInstanceVersion);
        Assert.Equal(ExecutionTestData.DefaultCausality, batch.Causality);
        Assert.Equal(signal.EventId, batch.ParentEvent);
        Assert.Equal(0, batch.CausalDepth);
        Assert.Equal(8, batch.ReservedCommandBudget);
        Assert.StartsWith("rule-batch:", batch.IdempotencyKey, StringComparison.Ordinal);
        Assert.Same(command, Assert.Single(batch.Commands));
        RuleActionCommandSource source = Assert.Single(batch.CommandSources);
        Assert.Equal(0, source.CommandOrdinal);
        Assert.Equal(0, source.ActionOrdinal);
        Assert.Equal(new ActionKindId(ExecutionTestData.ActionKindIdValue), source.ActionKind);
        Assert.Equal(ExecutionTestData.DefaultSubject, source.Target);
        OwnedResourceIntent intent = Assert.Single(batch.ResourceIntents);
        Assert.Equal(OwnedResourceOperation.Add, intent.Operation);
        Assert.Equal(expectedResource, intent.Key);
        Assert.Equal(RuleActionBatch.ComputeBatchHash(batch), batch.BatchHash);
        Assert.Equal(0, batch.BatchOrdinal);
        Assert.Equal(96, batch.Budget.InstructionCap);
        Assert.Equal(4, batch.Budget.TargetCap);
        Assert.Equal(8, batch.Budget.CommandCap);
        Assert.Equal(16, batch.Budget.EventCap);
        Assert.Equal(4, batch.Budget.CausalDepthCap);
        Assert.Equal(32, batch.Budget.ActivationWindowCap);
        Assert.True(batch.Budget.InstructionUsed >= 1);
        Assert.Equal(1, batch.Budget.TargetCount);
        Assert.Equal(1, batch.Budget.ActionCount);
        Assert.Equal(1, batch.Budget.CommandCount);
        Assert.Equal(1, batch.Budget.ResourceIntentCount);
        Assert.Equal(0, batch.Budget.CausalDepth);

        RuleInstanceRecord stored = harness.Store.Get(harness.Instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Active, stored.State);
        Assert.Equal(1, stored.ActivationCount);
        Assert.Equal(10, stored.LastEvaluatedTick);
        Assert.Equal(1, stored.StackCount);
        Assert.Equal(new[] { expectedResource }, stored.OwnedResources.ToArray());
        Assert.Null(stored.ExpiresAt);
        Assert.Null(stored.NextDueTime);
        Assert.Null(stored.CooldownUntil);
        Assert.Equal(new[] { expectedResource }, harness.Ledger.GetOwned(harness.Instance.InstanceId).Value.ToArray());
    }

    [Fact]
    public void Evaluate_PlanCompiledByRuleCompiler_UsesCompiledPlanHashInBatch()
    {
        EvaluationHarness harness = new();
        RuleCompileContext compileContext = new(
            new HashSet<TriggerKindId> { new(RuleTriggerKinds.EventType) },
            new HashSet<ActionKindId> { new(ExecutionTestData.ActionKindIdValue) },
            new HashSet<TargetResolverId> { new(TargetResolverKinds.TriggerSubject) },
            harness.TriggerSchemas,
            harness.ActionSchemas,
            200,
            64);
        RuleCompileResult compile = new RuleCompiler().Compile(harness.Definition, compileContext);
        Assert.True(compile.IsSuccess);
        CompiledRulePlan compiledPlan = compile.Plan!;
        EvaluationHarness scenario = new(
            harness.Definition,
            harness.Instance,
            compiledPlan.PlanHash);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(scenario);

        Assert.True(result.Executable);
        Assert.Equal(compiledPlan.PlanHash, Assert.Single(scenario.Committer.Batches).DefinitionHash);
    }

    [Fact]
    public void Evaluate_ExistingOwnedResource_PreservesResourceAndAddsSubscriptionIntent()
    {
        RuleInstanceRecord baseline = ExecutionTestData.Instance();
        OwnedResourceKey timerKey = new(
            baseline.InstanceId,
            RuleOwnedResourceKeys.TimerResourceKindId,
            ExecutionTestData.Stable(200));
        RuleInstanceRecord instance = baseline with
        {
            OwnedResources = new[] { timerKey },
        };
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        string stableKey = RuleOwnedResourceKeys
            .CreateStableTriggerSubscriptionKey(0, harness.Definition.Triggers[0])
            .Value;
        OwnedResourceKey subscriptionKey = RuleOwnedResourceKeys
            .CreateSubscriptionKey(instance.InstanceId, stableKey)
            .Value;
        Assert.True(result.Executable);
        RuleActionBatch batch = Assert.Single(harness.Committer.Batches);
        OwnedResourceIntent intent = Assert.Single(batch.ResourceIntents);
        Assert.Equal(subscriptionKey, intent.Key);
        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        Assert.Equal(new[] { subscriptionKey, timerKey }, stored.OwnedResources.ToArray());
        Assert.Equal(
            new[] { subscriptionKey, timerKey },
            harness.Ledger.GetOwned(instance.InstanceId).Value.ToArray());
    }

    [Fact]
    public void Evaluate_TargetResolverReturnsEmpty_SkipsWithoutCommit()
    {
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets("gsr.test.target.empty");
        EvaluationHarness harness = CreateTargetHarness(resolver);

        RuleEvaluationResult result = EvaluateTargetHarness(harness);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.NoTargets);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(harness.Instance, harness.Store.Get(harness.Instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_TargetMissingWithRejectPolicy_ReturnsNotFoundWithoutStateMutation()
    {
        ObjectRef deadTarget = ExecutionTestData.Ref(9);
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.dead",
            deadTarget);
        EvaluationHarness harness = CreateTargetHarness(resolver);

        RuleEvaluationResult result = EvaluateTargetHarness(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.TargetResolutionFailed);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(harness.Instance, harness.Store.Get(harness.Instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_TargetMissingWithIgnorePolicy_EmitsWarningAndSkips()
    {
        ObjectRef deadTarget = ExecutionTestData.Ref(9);
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.dead",
            deadTarget);
        EvaluationHarness harness = CreateTargetHarness(resolver, missingPolicy: TargetMissingPolicy.Ignore);

        RuleEvaluationResult result = EvaluateTargetHarness(harness);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.NoTargets);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => !diagnostic.IsError &&
                diagnostic.Code == TargetResolution.MissingTargetDiagnosticCode);
        Assert.Equal(0, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_TargetListTruncated_EmitsWarningAndUsesCappedOrderedTargets()
    {
        ObjectRef first = ExecutionTestData.Ref(6);
        ObjectRef second = ExecutionTestData.Ref(5);
        ObjectRef third = ExecutionTestData.Ref(7);
        RecordingTargetResolver resolver = new(
            "gsr.test.target.many",
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(new TargetSnapshot(
                wakeup.Signal.SimulationTick,
                new[] { first, second, third },
                string.Empty)));
        EvaluationHarness harness = CreateTargetHarness(resolver, maxTargets: 2);
        harness.Query.SetAlive(first);
        harness.Query.SetAlive(second);
        harness.Query.SetAlive(third);

        RuleEvaluationResult result = EvaluateTargetHarness(harness);

        ObjectRef ref5 = ExecutionTestData.Ref(5);
        ObjectRef ref6 = ExecutionTestData.Ref(6);
        Assert.True(result.Executable);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => !diagnostic.IsError &&
                diagnostic.Code == TargetResolution.TruncatedDiagnosticCode);
        RuleActionBatch batch = Assert.Single(harness.Committer.Batches);
        Assert.Equal(
            new[] { ref5, ref6 },
            batch.CommandSources.Select(static source => source.Target).ToArray());
    }

    [Fact]
    public void Evaluate_ResolvedTargetsExceedRuleTargetBudget_ReturnsBudgetExceededAndFaultsRule()
    {
        ObjectRef first = ExecutionTestData.Ref(5);
        ObjectRef second = ExecutionTestData.Ref(6);
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.two",
            first,
            second);
        EvaluationHarness harness = CreateTargetHarness(
            resolver,
            maxTargets: 2,
            budgetMaxTargets: 1);
        harness.Query.SetAlive(first);
        harness.Query.SetAlive(second);

        RuleEvaluationResult result = EvaluateTargetHarness(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.TargetBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(harness.Instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_TargetResolverBudgetRejectedByRegistry_FaultsRuleWithoutCommit()
    {
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.budget",
            ExecutionTestData.Ref(5));
        EvaluationHarness harness = CreateTargetHarness(
            resolver,
            maxTargets: 2,
            budgetMaxTargets: 2,
            maximumTargetBudget: 1);
        harness.Query.SetAlive(ExecutionTestData.Ref(5));

        RuleEvaluationResult result = EvaluateTargetHarness(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.TargetBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(harness.Instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_ResolveAtExecution_ResolvesTargetsAtExecutionEntry()
    {
        ObjectRef target = ExecutionTestData.Ref(5);
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.execution",
            target);
        EvaluationHarness harness = CreateTargetHarness(
            resolver,
            bindingMode: TargetBindingMode.ResolveAtExecution);
        harness.Query.SetAlive(target);
        TriggerSignal signal = ExecutionTestData.Signal(tick: 7);

        RuleEvaluationResult result = EvaluateTargetHarness(harness, signal);

        Assert.True(result.Executable);
        RecordedTargetCall call = Assert.Single(resolver.Calls);
        Assert.Equal(TargetBindingMode.ResolveAtExecution, call.Plan.BindingMode);
        Assert.Equal(7, call.Wakeup.Signal.SimulationTick);
        Assert.Equal(target, Assert.Single(harness.Committer.Batches).CommandSources[0].Target);
    }

    [Fact]
    public void Evaluate_SnapshotAtTrigger_ResolvesTargetsAtTriggerEntry()
    {
        ObjectRef target = ExecutionTestData.Ref(5);
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.snapshot",
            target);
        EvaluationHarness harness = CreateTargetHarness(resolver);
        harness.Query.SetAlive(target);
        TriggerSignal signal = ExecutionTestData.Signal(tick: 7);

        RuleEvaluationResult result = EvaluateTargetHarness(harness, signal);

        Assert.True(result.Executable);
        RecordedTargetCall call = Assert.Single(resolver.Calls);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, call.Plan.BindingMode);
        Assert.Equal(7, call.Wakeup.Signal.SimulationTick);
    }

    [Fact]
    public void Evaluate_TwoActionsSecondFailsParameterValidation_DoesNotCommitOrMutateState()
    {
        ActionNode failingSecond = ExecutionTestData.ActionNode(inputs: new[]
        {
            ExecutionTestData.LiteralBinding(
                ExecutionTestData.ParamAmount,
                new Fixed64RuleValue(Fixed64.One)),
        });
        RuleDefinition definition = ExecutionTestData.Definition(actions: new[]
        {
            ExecutionTestData.ActionNode(),
            failingSecond,
        });
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ActionBindingRequiredMissing);
        Assert.Single(harness.DefaultProvider.Calls);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(instance, harness.Store.Get(instance.InstanceId).Value);
        Assert.Empty(harness.Ledger.GetOwned(instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_TwoActionsSecondProviderMissing_DoesNotCommitOrMutateState()
    {
        RuleDefinition definition = ExecutionTestData.Definition(actions: new[]
        {
            ExecutionTestData.ActionNode(),
            SecondActionNode(),
        });
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        Assert.True(harness.ActionSchemas.Register(SecondActionSchemaDefinition()).IsSuccess);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.ActionProviderNotRegistered);
        Assert.Single(harness.DefaultProvider.Calls);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(instance, harness.Store.Get(instance.InstanceId).Value);
        Assert.Empty(harness.Ledger.GetOwned(instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_TwoActionsSecondProviderThrows_IsolatesFaultToRuleWithoutCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(actions: new[]
        {
            ExecutionTestData.ActionNode(),
            SecondActionNode(),
        });
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        Assert.True(harness.ActionSchemas.Register(SecondActionSchemaDefinition()).IsSuccess);
        RecordingActionProvider throwingProvider = new(
            new ActionKindId(SecondActionKind),
            new SchemaId(SecondActionSchema),
            1,
            (_, _, _) => throw new InvalidOperationException("provider boom"));
        Assert.True(harness.Providers.Register(throwingProvider).IsSuccess);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.InternalError,
            RuleExecutionDiagnosticCodes.ActionProviderException);
        Assert.NotEqual(ErrorCode.CoreInvariantViolation, result.ErrorCode);
        Assert.Single(harness.DefaultProvider.Calls);
        Assert.Equal(0, harness.Committer.CallCount);
        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Faulted, stored.State);
        Assert.Equal(0, stored.ActivationCount);
        Assert.Empty(stored.OwnedResources);
        Assert.Empty(harness.Ledger.GetOwned(instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_TwoActionsSecondProviderReturnsFailure_FaultsRuleWithoutCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(actions: new[]
        {
            ExecutionTestData.ActionNode(),
            SecondActionNode(),
        });
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        Assert.True(harness.ActionSchemas.Register(SecondActionSchemaDefinition()).IsSuccess);
        RecordingActionProvider failingProvider = new(
            new ActionKindId(SecondActionKind),
            new SchemaId(SecondActionSchema),
            1,
            (_, _, _) => Result<IReadOnlyList<ICommand>>.Failure(
                new GsrError(ErrorCode.DomainRejected, "second provider rejected")));
        Assert.True(harness.Providers.Register(failingProvider).IsSuccess);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.ActionProviderFailed);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(instance.InstanceId).Value.State);
        Assert.Equal(0, harness.Store.Get(instance.InstanceId).Value.ActivationCount);
    }

    [Fact]
    public void Evaluate_TwoActionsSecondExceedsCommandBudget_FaultsRuleWithoutCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            actions: new[]
            {
                ExecutionTestData.ActionNode(),
                ExecutionTestData.ActionNode(),
            },
            budget: ExecutionTestData.Budget(maxCommands: 1));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(instance.InstanceId).Value.State);
        Assert.Equal(0, harness.Store.Get(instance.InstanceId).Value.ActivationCount);
    }

    [Fact]
    public void Evaluate_TwoActionsTwoTargets_OrdersCommandsByTargetThenActionOrdinal()
    {
        ObjectRef targetA = ExecutionTestData.Ref(6);
        ObjectRef targetB = ExecutionTestData.Ref(5);
        RecordingTargetResolver resolver = new(
            "gsr.test.target.order",
            (plan, scope, wakeup, query) => Result<TargetSnapshot>.Success(new TargetSnapshot(
                wakeup.Signal.SimulationTick,
                new[] { targetA, targetB },
                string.Empty)));
        RuleDefinition definition = ExecutionTestData.Definition(
            targets: ExecutionTestData.TargetPlan(resolver: resolver.ResolverKindId.Value),
            actions: new[]
            {
                ActionWithAmount(1),
                ActionWithAmount(2),
            });
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        Assert.True(harness.Targets.Register(resolver).IsSuccess);
        harness.Query.SetAlive(targetA);
        harness.Query.SetAlive(targetB);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        RuleActionBatch batch = Assert.Single(harness.Committer.Batches);
        Assert.True(result.Executable);
        Assert.Equal(4, batch.Commands.Count);
        Assert.Equal(
            new[] { Fixed64.FromInt64(1), Fixed64.FromInt64(2), Fixed64.FromInt64(1), Fixed64.FromInt64(2) },
            batch.Commands.Cast<TestCommand>().Select(static command => command.Amount).ToArray());
        Assert.Equal(
            new[] { targetB, targetB, targetA, targetA },
            batch.CommandSources.Select(static source => source.Target).ToArray());
        Assert.Equal(
            new[] { 0, 1, 0, 1 },
            batch.CommandSources.Select(static source => source.ActionOrdinal).ToArray());
        Assert.Equal(
            new[] { (targetB, 0), (targetB, 1), (targetA, 0), (targetA, 1) },
            harness.DefaultProvider.Calls
                .Select(static call => (call.Context.Target, call.Context.ActionOrdinal))
                .ToArray());
    }

    [Fact]
    public void Evaluate_TargetsAcrossTargetsExceedCommandBudget_ReturnsBudgetExceededWithoutCommit()
    {
        ObjectRef first = ExecutionTestData.Ref(5);
        ObjectRef second = ExecutionTestData.Ref(6);
        RecordingTargetResolver resolver = RecordingTargetResolver.ForTargets(
            "gsr.test.target.budget-commands",
            first,
            second);
        RuleDefinition definition = ExecutionTestData.Definition(
            targets: ExecutionTestData.TargetPlan(resolver: resolver.ResolverKindId.Value, maxTargets: 2),
            budget: ExecutionTestData.Budget(maxCommands: 1));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        Assert.True(harness.Targets.Register(resolver).IsSuccess);
        harness.Query.SetAlive(first);
        harness.Query.SetAlive(second);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.ActionCommandBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_CommittedEventsExceedMaxEvents_ReturnsBudgetExceededAndFaultsRule()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetSuccess(eventCount: 20);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.EventBudgetExceeded);
        Assert.Equal(1, harness.Committer.CallCount);
        RuleInstanceRecord stored = harness.Store.Get(harness.Instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Faulted, stored.State);
        Assert.Equal(0, stored.ActivationCount);
    }

    [Fact]
    public void Evaluate_BatchCommandCountExceedsMaxEvents_FailsBeforeCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            budget: ExecutionTestData.Budget(maxEvents: 0));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.BatchEventBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_CommitRejectedByPort_ReturnsDiagnosticsAndFaultsRule()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetFailure(ErrorCode.DomainRejected, "domain rejected");

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.CommitFailed);
        Assert.Equal(1, harness.Committer.CallCount);
        RuleInstanceRecord stored = harness.Store.Get(harness.Instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Faulted, stored.State);
        Assert.Equal(0, stored.ActivationCount);
        Assert.Empty(stored.OwnedResources);
        Assert.Empty(harness.Ledger.GetOwned(harness.Instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_CommitConcurrencyConflict_ReturnsConflictWithoutFaultingRule()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetFailure(ErrorCode.ConcurrencyConflict, "conflict");

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ConcurrencyConflict,
            RuleExecutionDiagnosticCodes.CommitFailed);
        RuleInstanceRecord stored = harness.Store.Get(harness.Instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Active, stored.State);
        Assert.Equal(0, stored.ActivationCount);
    }

    [Fact]
    public void Evaluate_CommitCoreInvariantViolation_PropagatesCodeWithoutRuleFault()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetFailure(ErrorCode.CoreInvariantViolation, "world invariant");

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.CoreInvariantViolation,
            RuleExecutionDiagnosticCodes.CommitFailed);
        RuleInstanceRecord stored = harness.Store.Get(harness.Instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Active, stored.State);
        Assert.Equal(0, stored.ActivationCount);
    }

    [Fact]
    public void Evaluate_CommitReturnsRejectedCommandResult_AddsPerCommandDiagnostic()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetHandler((batch, tick) =>
        {
            _ = tick;
            ICommand command = batch.Commands[0];
            CommandResult rejected = new(
                command.Id,
                false,
                ErrorCode.DomainRejected,
                "target rejected",
                null,
                Array.Empty<EventEnvelope>());
            return new RuleActionBatchResult(
                false,
                ErrorCode.DomainRejected,
                "target rejected",
                new[] { rejected },
                Array.Empty<OwnedResourceKey>());
        });

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.CommandRejected);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(harness.Instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_CommitThrows_ReturnsCoreInvariantViolationWithoutRuleFault()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetHandler((_, _) => throw new InvalidOperationException("commit exploded"));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.CoreInvariantViolation,
            RuleExecutionDiagnosticCodes.CommitCoreInvariantViolation);
        Assert.Equal(
            RuleInstanceState.Active,
            harness.Store.Get(harness.Instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_CommitReturnsNull_ReturnsCoreInvariantViolation()
    {
        EvaluationHarness harness = new();
        harness.Committer.SetHandler((_, _) => null!);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.CoreInvariantViolation,
            RuleExecutionDiagnosticCodes.CommitCoreInvariantViolation);
    }

    [Fact]
    public void Evaluate_StaleSnapshotBeforeCommit_ReturnsConcurrencyConflictWithoutCommit()
    {
        EvaluationHarness harness = new();
        RuleInstanceRecord stale = harness.Instance with { LastEvaluatedTick = 5 };
        StaleSnapshotStore store = new(harness.Store, stale);
        RuleEvaluator evaluator = harness.CreateEvaluator(store: store);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ConcurrencyConflict,
            RuleExecutionDiagnosticCodes.ConcurrencyConflict);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(harness.Instance, harness.Store.Get(harness.Instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_UpdateConflictAfterCommit_ReturnsConcurrencyConflictAndLeavesRecord()
    {
        EvaluationHarness harness = new();
        ConflictOnUpdateStore store = new(harness.Store);
        RuleEvaluator evaluator = harness.CreateEvaluator(store: store);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ConcurrencyConflict,
            RuleExecutionDiagnosticCodes.ConcurrencyConflict);
        Assert.Equal(1, store.UpdateCalls);
        Assert.Equal(1, harness.Committer.CallCount);
        Assert.Equal(harness.Instance, harness.Store.Get(harness.Instance.InstanceId).Value);
        Assert.Empty(harness.Ledger.GetOwned(harness.Instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_FirstFaultedRule_SecondEvaluationRejectedAsInactive()
    {
        RuleDefinition definition = ExecutionTestData.Definition(actions: new[]
        {
            SecondActionNode(),
        });
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        Assert.True(harness.ActionSchemas.Register(SecondActionSchemaDefinition()).IsSuccess);
        RecordingActionProvider throwingProvider = new(
            new ActionKindId(SecondActionKind),
            new SchemaId(SecondActionSchema),
            1,
            (_, _, _) => throw new InvalidOperationException("boom"));
        Assert.True(harness.Providers.Register(throwingProvider).IsSuccess);
        RuleEvaluator evaluator = harness.CreateEvaluator();

        RuleEvaluationResult first = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);
        RuleEvaluationResult second = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        Assert.Equal(ErrorCode.InternalError, first.ErrorCode);
        ExecutionTestAssertions.AssertError(
            second,
            ErrorCode.InvalidState,
            RuleExecutionDiagnosticCodes.InstanceFaulted);
        Assert.Equal(0, harness.Committer.CallCount);
    }
}
