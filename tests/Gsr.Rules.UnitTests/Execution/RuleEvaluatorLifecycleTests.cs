using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class RuleEvaluatorLifecycleTests
{
    [Fact]
    public void Evaluate_OnceLifecycle_TransitionsToCompletedAndRejectsSecondEvaluation()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(mode: RuleLifecycleMode.Once));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);
        RuleEvaluator evaluator = harness.CreateEvaluator();

        RuleEvaluationResult first = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);
        RuleEvaluationResult second = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        Assert.True(first.Executable);
        Assert.Equal(
            RuleInstanceState.Completed,
            harness.Store.Get(instance.InstanceId).Value.State);
        ExecutionTestAssertions.AssertError(
            second,
            ErrorCode.InvalidState,
            RuleExecutionDiagnosticCodes.InstanceCompleted);
        Assert.Equal(1, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_RepeatingLifecycle_RemainsActiveAfterActivation()
    {
        EvaluationHarness harness = new();

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(
            RuleInstanceState.Active,
            harness.Store.Get(harness.Instance.InstanceId).Value.State);
        Assert.Equal(1, harness.Store.Get(harness.Instance.InstanceId).Value.ActivationCount);
    }

    [Fact]
    public void Evaluate_PersistentLifecycle_RemainsActiveAfterActivation()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(mode: RuleLifecycleMode.Persistent));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(
            RuleInstanceState.Active,
            harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_ConditionFalse_DoesNotCommitOrMutateInstance()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            condition: new BooleanConstantNode(false));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.ConditionFalse);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(instance, harness.Store.Get(instance.InstanceId).Value);
        Assert.Empty(harness.Ledger.GetOwned(instance.InstanceId).Value);
    }

    [Theory]
    [InlineData(RuleInstanceState.Suspended, "RULE_INSTANCE_SUSPENDED")]
    [InlineData(RuleInstanceState.Completed, "RULE_INSTANCE_COMPLETED")]
    [InlineData(RuleInstanceState.Expired, "RULE_INSTANCE_EXPIRED")]
    [InlineData(RuleInstanceState.Faulted, "RULE_INSTANCE_FAULTED")]
    [InlineData(RuleInstanceState.Retiring, "RULE_INSTANCE_RETIRING")]
    [InlineData(RuleInstanceState.Removed, "RULE_INSTANCE_REMOVED")]
    [InlineData(RuleInstanceState.Created, "RULE_INSTANCE_NOT_ACTIVE")]
    [InlineData(RuleInstanceState.Installed, "RULE_INSTANCE_NOT_ACTIVE")]
    public void Evaluate_InactiveState_ReturnsInvalidStateWithoutMutation(
        RuleInstanceState state,
        string expectedDiagnosticCode)
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance(state: state);
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(result, ErrorCode.InvalidState, expectedDiagnosticCode);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(state, harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_MissingInstance_ReturnsNotFound()
    {
        EvaluationHarness harness = new(addInstance: false);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.InstanceNotFound);
    }

    [Fact]
    public void Evaluate_WakeupInstanceMismatch_ReturnsValidationFailed()
    {
        EvaluationHarness harness = new();

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(
            harness,
            wakeupInstanceId: ExecutionTestData.Stable(99));

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.WakeupInstanceMismatch);
    }

    [Theory]
    [InlineData("gsr.test.other-kind", "gsr.test.trigger", 1)]
    [InlineData("gsr.events.event-type", "gsr.test.other-schema", 1)]
    [InlineData("gsr.events.event-type", "gsr.test.trigger", 2)]
    public void Evaluate_TriggerSignalMismatch_ReturnsSchemaMismatch(
        string kind,
        string payloadSchema,
        int payloadVersion)
    {
        EvaluationHarness harness = new();
        TriggerSignal signal = ExecutionTestData.Signal(
            kind: kind,
            payloadSchema: payloadSchema,
            payloadSchemaVersion: payloadVersion);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, signal: signal);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.SchemaMismatch,
            RuleExecutionDiagnosticCodes.TriggerSignalMismatch);
    }

    [Fact]
    public void Evaluate_StalePlanDefinition_ReturnsDefinitionStale()
    {
        RuleDefinition otherDefinition = ExecutionTestData.Definition(
            definitionRef: new DefinitionRef(
                DefinitionId.Create("gsr.test", "other-rule").Value,
                new DefinitionVersion(1, 0, 0),
                "sha256:other-definition"));
        EvaluationHarness harness = new();
        RuleEvaluator evaluator = harness.CreateEvaluator(
            planProvider: new MismatchedPlanProvider(ExecutionTestData.Plan(otherDefinition)));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.DefinitionStale);
    }

    [Fact]
    public void Evaluate_MissingPlan_ReturnsPlanNotFound()
    {
        EvaluationHarness harness = new();
        RuleEvaluator evaluator = harness.CreateEvaluator(
            planProvider: new FixedPlanProvider(Result<CompiledRulePlan>.Failure(
                new GsrError(ErrorCode.NotFound, "plan missing"))));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.NotFound,
            RuleExecutionDiagnosticCodes.PlanNotFound);
    }

    [Fact]
    public void Evaluate_ScopePolicyMismatch_ReturnsValidationFailed()
    {
        RuleDefinition definition = ExecutionTestData.Definition(scopePolicy: RuleScopeKind.Entity);
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            scope: ExecutionTestData.Scope(RuleScopeKind.World));
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.ScopePolicyMismatch);
    }

    [Fact]
    public void Evaluate_ScopeAnchorOtherWorld_ReturnsWrongWorld()
    {
        ObjectRef otherWorldAnchor = ExecutionTestData.Ref(7, world: ExecutionTestData.OtherWorld);
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            scope: ExecutionTestData.Scope(anchor: otherWorldAnchor));
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.WrongWorld,
            RuleExecutionDiagnosticCodes.ScopeWorldMismatch);
    }

    [Fact]
    public void Evaluate_CausalityMismatch_ReturnsValidationFailed()
    {
        EvaluationHarness harness = new();
        RuleEvaluationContext context = ExecutionTestData.Context(
            harness.Query,
            causality: new CausalityId(ExecutionTestData.Stable(99)));

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, context: context);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.CausalityMismatch);
    }

    [Fact]
    public void Evaluate_NegativeRemainingInstructions_ReturnsValidationFailed()
    {
        EvaluationHarness harness = new();
        RuleEvaluationContext context = ExecutionTestData.Context(
            harness.Query,
            remainingInstructions: -1);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, context: context);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.RemainingInstructionsInvalid);
    }

    [Fact]
    public void Evaluate_NullQueryContext_ReturnsInvalidArgument()
    {
        EvaluationHarness harness = new();
        RuleEvaluationContext context = new(
            ExecutionTestData.World,
            10,
            null!,
            ExecutionTestData.DefaultCausality,
            96);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, context: context);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.InvalidArgument,
            RuleExecutionDiagnosticCodes.QueryContextNull);
    }

    [Fact]
    public void Evaluate_InstanceExpired_TransitionsToExpiredAndSkips()
    {
        TimePoint expiresAt = new(ExecutionTestData.GameDomain, 100);
        RuleInstanceRecord instance = ExecutionTestData.Instance(expiresAt: expiresAt);
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.InvalidState,
            RuleExecutionDiagnosticCodes.InstanceExpired);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Expired,
            harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_InstanceExpiresInFuture_ExecutesAndPreservesExpiry()
    {
        TimePoint expiresAt = new(ExecutionTestData.GameDomain, 101);
        RuleInstanceRecord instance = ExecutionTestData.Instance(expiresAt: expiresAt);
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(
            expiresAt,
            harness.Store.Get(instance.InstanceId).Value.ExpiresAt);
    }

    [Fact]
    public void Evaluate_NextDueTimeInFuture_SkipsWithNotDue()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            nextDueTime: new TimePoint(ExecutionTestData.GameDomain, 101));
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.NotDue);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(instance, harness.Store.Get(instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_CooldownInFuture_SkipsWithCooldownActive()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            cooldownUntil: new TimePoint(ExecutionTestData.GameDomain, 101));
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.CooldownActive);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(instance, harness.Store.Get(instance.InstanceId).Value);
    }

    [Fact]
    public void Evaluate_CooldownReached_Executes()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            cooldownUntil: new TimePoint(ExecutionTestData.GameDomain, 100));
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(1, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_CooldownOtherDomain_UsesConfiguredTimeProvider()
    {
        TimePoint cooldown = new(ExecutionTestData.OtherDomain, 500);
        RuleInstanceRecord instance = ExecutionTestData.Instance(cooldownUntil: cooldown);
        EvaluationHarness harness = new(instance: instance);
        FixedRuleTimeProvider timeProvider = new();
        timeProvider.SetTime(
            ExecutionTestData.OtherDomain,
            new TimePoint(ExecutionTestData.OtherDomain, 400));
        RuleEvaluator evaluator = harness.CreateEvaluator(timeProvider: timeProvider);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.CooldownActive);
        Assert.Equal(1, timeProvider.CallCount);
        Assert.Equal(new[] { ExecutionTestData.OtherDomain }, timeProvider.Requests.ToArray());
    }

    [Fact]
    public void Evaluate_CooldownOtherDomainWithoutProvider_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            cooldownUntil: new TimePoint(ExecutionTestData.OtherDomain, 500));
        EvaluationHarness harness = new(instance: instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.TimeDomainUnavailable);
        Assert.Equal(0, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_TimeProviderFailure_PropagatesErrorCode()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            cooldownUntil: new TimePoint(ExecutionTestData.OtherDomain, 500));
        EvaluationHarness harness = new(instance: instance);
        FixedRuleTimeProvider timeProvider = new();
        timeProvider.SetFailure(
            ExecutionTestData.OtherDomain,
            ErrorCode.DomainRejected,
            "time provider rejected");
        RuleEvaluator evaluator = harness.CreateEvaluator(timeProvider: timeProvider);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.TimeProviderFailed);
    }

    [Fact]
    public void Evaluate_MaximumActivationsReached_Skips()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(maximumActivations: 2));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            activationCount: 2);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertSkipped(
            result,
            RuleExecutionDiagnosticCodes.MaxActivationsReached);
        Assert.Equal(0, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_MaximumActivationsZero_AllowsActivationWithPriorCount()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(maximumActivations: 0));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            activationCount: 5);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(
            6,
            harness.Store.Get(instance.InstanceId).Value.ActivationCount);
    }

    [Fact]
    public void Evaluate_MaxActivationsPerWindowReached_FaultsRuleAndDoesNotCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            budget: ExecutionTestData.Budget(maxActivationsPerWindow: 2));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            activationCount: 2);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.ActivationWindowBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_MaxActivationsPerWindowZero_FaultsRuleAndDoesNotCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            budget: ExecutionTestData.Budget(maxActivationsPerWindow: 0));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.ActivationWindowBudgetExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_CausalDepthExceeded_ReturnsBudgetExceededAndFaultsRule()
    {
        EvaluationHarness harness = new();

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, causalDepth: 5);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.CausalDepthExceeded);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(
            RuleInstanceState.Faulted,
            harness.Store.Get(harness.Instance.InstanceId).Value.State);
    }

    [Fact]
    public void Evaluate_CausalDepthProviderWithinBudget_StampsBatchDepth()
    {
        EvaluationHarness harness = new();
        FixedCausalityDepthProvider depthProvider = new() { Depth = 2 };
        RuleEvaluator evaluator = harness.CreateEvaluator(depthProvider: depthProvider);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        Assert.True(result.Executable);
        Assert.Equal(1, depthProvider.CallCount);
        Assert.Equal(2, Assert.Single(harness.Committer.Batches).CausalDepth);
    }

    [Fact]
    public void Evaluate_CausalDepthProviderFailure_ReturnsFailureWithoutCommit()
    {
        EvaluationHarness harness = new();
        FixedCausalityDepthProvider depthProvider = new()
        {
            FailureResult = Result<ushort>.Failure(new GsrError(ErrorCode.DomainRejected, "depth unavailable")),
        };
        RuleEvaluator evaluator = harness.CreateEvaluator(depthProvider: depthProvider);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness, evaluator);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.CausalityDepthUnavailable);
        Assert.Equal(0, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_WhileConditionTrueFalseWithOwnedResources_CleansResourcesAndUpdatesRecord()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            condition: new BooleanConstantNode(false),
            lifecycle: ExecutionTestData.Lifecycle(mode: RuleLifecycleMode.WhileConditionTrue));
        OwnedResourceKey timerKey = new(
            ExecutionTestData.Stable(10),
            RuleOwnedResourceKeys.TimerResourceKindId,
            ExecutionTestData.Stable(200));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            ownedResources: new[] { timerKey });
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertSkipped(result, RuleExecutionDiagnosticCodes.ConditionFalse);
        Assert.Equal(new[] { timerKey }, harness.Cleaner.Cleaned.ToArray());
        Assert.Empty(harness.Ledger.GetOwned(instance.InstanceId).Value);
        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        Assert.Empty(stored.OwnedResources);
        Assert.Equal(0, stored.StackCount);
        Assert.Equal(10, stored.LastEvaluatedTick);
        Assert.Equal(RuleInstanceState.Active, stored.State);
        Assert.Equal(0, harness.Committer.CallCount);
    }

    [Fact]
    public void Evaluate_WhileConditionTrueFalseCleanupFails_RetainsRepairRequiredAndFaultsRule()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            condition: new BooleanConstantNode(false),
            lifecycle: ExecutionTestData.Lifecycle(mode: RuleLifecycleMode.WhileConditionTrue));
        OwnedResourceKey timerKey = new(
            ExecutionTestData.Stable(10),
            RuleOwnedResourceKeys.TimerResourceKindId,
            ExecutionTestData.Stable(200));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            ownedResources: new[] { timerKey });
        EvaluationHarness harness = new(definition, instance);
        harness.Cleaner.FailAlways(timerKey, ErrorCode.DomainRejected);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.DomainRejected,
            RuleExecutionDiagnosticCodes.OwnedResourceCleanupFailed);
        Assert.Equal(
            OwnedResourceLedgerState.RepairRequired,
            harness.Ledger.GetState(instance.InstanceId).Value);
        Assert.Equal(new[] { timerKey }, harness.Ledger.GetOwned(instance.InstanceId).Value.ToArray());
        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        Assert.Equal(RuleInstanceState.Faulted, stored.State);
        Assert.Equal(new[] { timerKey }, stored.OwnedResources.ToArray());
    }

    [Fact]
    public void Evaluate_KeepExistingInitialStack_UsesDurationToSetTimes()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                refreshPolicy: RuleRefreshPolicy.KeepExisting,
                duration: new TimeDuration(ExecutionTestData.GameDomain, 50)));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        TimePoint expected = new(ExecutionTestData.GameDomain, 150);
        Assert.True(result.Executable);
        Assert.Equal(1, stored.StackCount);
        Assert.Equal(expected, stored.ExpiresAt);
        Assert.Equal(expected, stored.NextDueTime);
        Assert.Equal(expected, stored.CooldownUntil);
    }

    [Fact]
    public void Evaluate_KeepExistingExistingStack_PreservesTimesAndStack()
    {
        TimePoint expiresAt = new(ExecutionTestData.GameDomain, 500);
        TimePoint nextDue = new(ExecutionTestData.GameDomain, 50);
        TimePoint cooldownUntil = new(ExecutionTestData.GameDomain, 50);
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                refreshPolicy: RuleRefreshPolicy.KeepExisting,
                duration: new TimeDuration(ExecutionTestData.GameDomain, 50)));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            expiresAt: expiresAt,
            nextDueTime: nextDue,
            stackCount: 2,
            cooldownUntil: cooldownUntil);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        Assert.True(result.Executable);
        Assert.Equal(2, stored.StackCount);
        Assert.Equal(expiresAt, stored.ExpiresAt);
        Assert.Equal(nextDue, stored.NextDueTime);
        Assert.Equal(cooldownUntil, stored.CooldownUntil);
    }

    [Fact]
    public void Evaluate_RefreshDuration_RefreshesExpiryTimesAndKeepsStack()
    {
        TimePoint expiresAt = new(ExecutionTestData.GameDomain, 500);
        TimePoint nextDue = new(ExecutionTestData.GameDomain, 50);
        TimePoint cooldownUntil = new(ExecutionTestData.GameDomain, 50);
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                refreshPolicy: RuleRefreshPolicy.RefreshDuration,
                duration: new TimeDuration(ExecutionTestData.GameDomain, 50)));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            expiresAt: expiresAt,
            nextDueTime: nextDue,
            stackCount: 2,
            cooldownUntil: cooldownUntil);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        TimePoint refreshed = new(ExecutionTestData.GameDomain, 150);
        Assert.True(result.Executable);
        Assert.Equal(2, stored.StackCount);
        Assert.Equal(refreshed, stored.ExpiresAt);
        Assert.Equal(refreshed, stored.NextDueTime);
        Assert.Equal(refreshed, stored.CooldownUntil);
    }

    [Fact]
    public void Evaluate_ReplaceExistingWithoutDuration_ResetsStackAndTimes()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                refreshPolicy: RuleRefreshPolicy.ReplaceExisting));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            expiresAt: new TimePoint(ExecutionTestData.GameDomain, 500),
            stackCount: 2);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        RuleInstanceRecord stored = harness.Store.Get(instance.InstanceId).Value;
        Assert.True(result.Executable);
        Assert.Equal(1, stored.StackCount);
        Assert.Null(stored.ExpiresAt);
        Assert.Null(stored.NextDueTime);
        Assert.Null(stored.CooldownUntil);
    }

    [Fact]
    public void Evaluate_StackCapped_IncrementsStackUpToMaximumActivationsCap()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                refreshPolicy: RuleRefreshPolicy.StackCapped,
                maximumActivations: 4));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            stackCount: 3);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(4, harness.Store.Get(instance.InstanceId).Value.StackCount);
    }

    [Fact]
    public void Evaluate_StackCappedAtCap_KeepsCapStackCount()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                refreshPolicy: RuleRefreshPolicy.StackCapped,
                maximumActivations: 4));
        RuleInstanceRecord instance = ExecutionTestData.Instance(
            definition: definition.Definition,
            stackCount: 4);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        Assert.True(result.Executable);
        Assert.Equal(4, harness.Store.Get(instance.InstanceId).Value.StackCount);
    }

    [Fact]
    public void Evaluate_LifecycleDurationOverflow_ReturnsValidationFailedWithoutCommit()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            lifecycle: ExecutionTestData.Lifecycle(
                duration: new TimeDuration(ExecutionTestData.GameDomain, long.MaxValue)));
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        EvaluationHarness harness = new(definition, instance);

        RuleEvaluationResult result = RuleEvaluatorTestHelper.Evaluate(harness);

        ExecutionTestAssertions.AssertError(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.DurationOverflow);
        Assert.Equal(0, harness.Committer.CallCount);
        Assert.Equal(instance, harness.Store.Get(instance.InstanceId).Value);
    }
}
