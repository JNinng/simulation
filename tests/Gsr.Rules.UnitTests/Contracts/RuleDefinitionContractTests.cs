using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class RuleDefinitionContractTests
{
    [Theory]
    [InlineData(RuleScopeKind.World, 1)]
    [InlineData(RuleScopeKind.Region, 2)]
    [InlineData(RuleScopeKind.Organization, 3)]
    [InlineData(RuleScopeKind.Team, 4)]
    [InlineData(RuleScopeKind.Entity, 5)]
    [InlineData(RuleScopeKind.Aggregate, 6)]
    [InlineData(RuleScopeKind.Explicit, 7)]
    public void RuleScopeKind_DefinedValue_MatchesContractNumber(RuleScopeKind kind, int expected)
    {
        Assert.Equal((byte)expected, (byte)kind);
    }

    [Theory]
    [InlineData(TargetBindingMode.SnapshotAtTrigger, 1)]
    [InlineData(TargetBindingMode.ResolveAtExecution, 2)]
    public void TargetBindingMode_DefinedValue_MatchesContractNumber(TargetBindingMode mode, int expected)
    {
        Assert.Equal((byte)expected, (byte)mode);
    }

    [Theory]
    [InlineData(OwnedStateRemovalPolicy.RemoveOwnedState, 1)]
    [InlineData(OwnedStateRemovalPolicy.LetExistingEffectsExpire, 2)]
    [InlineData(OwnedStateRemovalPolicy.TransferToReplacement, 3)]
    [InlineData(OwnedStateRemovalPolicy.BlockRemoval, 4)]
    public void OwnedStateRemovalPolicy_DefinedValue_MatchesContractNumber(
        OwnedStateRemovalPolicy policy,
        int expected)
    {
        Assert.Equal((byte)expected, (byte)policy);
    }

    [Theory]
    [InlineData(RuleLifecycleMode.Once, 1)]
    [InlineData(RuleLifecycleMode.WhileConditionTrue, 2)]
    [InlineData(RuleLifecycleMode.Repeating, 3)]
    [InlineData(RuleLifecycleMode.Persistent, 4)]
    public void RuleLifecycleMode_DefinedValue_MatchesContractNumber(RuleLifecycleMode mode, int expected)
    {
        Assert.Equal((byte)expected, (byte)mode);
    }

    [Theory]
    [InlineData(RuleRefreshPolicy.KeepExisting, 1)]
    [InlineData(RuleRefreshPolicy.RefreshDuration, 2)]
    [InlineData(RuleRefreshPolicy.ReplaceExisting, 3)]
    [InlineData(RuleRefreshPolicy.StackCapped, 4)]
    public void RuleRefreshPolicy_DefinedValue_MatchesContractNumber(RuleRefreshPolicy policy, int expected)
    {
        Assert.Equal((byte)expected, (byte)policy);
    }

    [Theory]
    [InlineData(RuleConflictPolicy.Reject, 1)]
    [InlineData(RuleConflictPolicy.StablePriorityWinner, 2)]
    [InlineData(RuleConflictPolicy.MergeCommands, 3)]
    public void RuleConflictPolicy_DefinedValue_MatchesContractNumber(RuleConflictPolicy policy, int expected)
    {
        Assert.Equal((byte)expected, (byte)policy);
    }

    [Fact]
    public void RuleLifecyclePolicy_Construction_PreservesFields()
    {
        TimeDuration duration = new(RuleContractTestData.GameDomain, 100);

        RuleLifecyclePolicy policy = new(
            RuleLifecycleMode.WhileConditionTrue,
            RuleRefreshPolicy.StackCapped,
            5,
            duration);

        Assert.Equal(RuleLifecycleMode.WhileConditionTrue, policy.Mode);
        Assert.Equal(RuleRefreshPolicy.StackCapped, policy.RefreshPolicy);
        Assert.Equal(5, policy.MaximumActivations);
        Assert.Equal(duration, policy.Duration);
    }

    [Fact]
    public void RuleLifecyclePolicy_OptionalDurationNull_PreservesNull()
    {
        RuleLifecyclePolicy policy = new(
            RuleLifecycleMode.Once,
            RuleRefreshPolicy.KeepExisting,
            0,
            null);

        Assert.Null(policy.Duration);
    }

    [Fact]
    public void RuleScope_Construction_PreservesKindAnchorAndKey()
    {
        ObjectRef anchor = RuleContractTestData.CreateObjectRef(2);

        RuleScope scope = new(RuleScopeKind.Entity, anchor, "entity.anchor");

        Assert.Equal(RuleScopeKind.Entity, scope.Kind);
        Assert.Equal(anchor, scope.Anchor);
        Assert.Equal("entity.anchor", scope.ScopeKey);
    }

    [Fact]
    public void RuleScope_WorldAnchorNull_PreservesNull()
    {
        RuleScope scope = new(RuleScopeKind.World, null, "gsr.world");

        Assert.Null(scope.Anchor);
    }

    [Fact]
    public void RuleExecutionBudget_Construction_PreservesAllFields()
    {
        RuleExecutionBudget budget = new(10, 20, 30, 40, 5, 60);

        Assert.Equal(10, budget.MaxInstructions);
        Assert.Equal(20, budget.MaxTargets);
        Assert.Equal(30, budget.MaxCommands);
        Assert.Equal(40, budget.MaxEvents);
        Assert.Equal((ushort)5, budget.MaxCausalDepth);
        Assert.Equal(60, budget.MaxActivationsPerWindow);
    }

    [Fact]
    public void RuleDefinition_PublicConstructor_MatchesApiRule001ParameterOrder()
    {
        ParameterInfo[] parameters = Assert.Single(
            typeof(RuleDefinition).GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            .GetParameters();

        Assert.Equal(
            new[]
            {
                "Definition",
                "ScopePolicy",
                "Triggers",
                "Condition",
                "Targets",
                "Actions",
                "TargetBinding",
                "RemovalPolicy",
                "Lifecycle",
                "ConflictPolicy",
                "Priority",
                "ConflictGroup",
                "Budget",
            },
            parameters.Select(parameter => parameter.Name).ToArray());
    }

    [Fact]
    public void RuleDefinition_Construction_PreservesAllFieldsInContractOrder()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition();

        Assert.Equal(RuleContractTestData.DefinitionRef(), definition.Definition);
        Assert.Equal(RuleScopeKind.World, definition.ScopePolicy);
        Assert.Single(definition.Triggers);
        Assert.IsType<CompareNode>(definition.Condition);
        Assert.Equal(new TargetResolverId("gsr.spatial.plots-within-radius-of-event-subject"), definition.Targets.Resolver);
        Assert.Single(definition.Actions);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, definition.TargetBinding);
        Assert.Equal(OwnedStateRemovalPolicy.RemoveOwnedState, definition.RemovalPolicy);
        Assert.Equal(RuleLifecycleMode.Repeating, definition.Lifecycle.Mode);
        Assert.Equal(RuleConflictPolicy.StablePriorityWinner, definition.ConflictPolicy);
        Assert.Equal(10, definition.Priority);
        Assert.Equal("gsr.test.group", definition.ConflictGroup);
        Assert.Equal(RuleContractTestData.Budget(), definition.Budget);
    }

    [Fact]
    public void RuleDefinition_OptionalConflictGroupNull_PreservesNull()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { ConflictGroup = null };

        Assert.Null(definition.ConflictGroup);
    }

    [Fact]
    public void RuleDefinition_EquivalentConstruction_IsValueEqualWithEqualHashCode()
    {
        RuleDefinition first = RuleContractTestData.CreateDefinition();
        RuleDefinition second = RuleContractTestData.CreateDefinition();

        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void RuleDefinition_WithExpression_ReturnsModifiedCopyWithoutMutatingOriginal()
    {
        RuleDefinition original = RuleContractTestData.CreateDefinition();

        RuleDefinition copy = original with { Priority = 99 };

        Assert.Equal(10, original.Priority);
        Assert.Equal(99, copy.Priority);
        Assert.NotEqual(original, copy);
    }

    [Fact]
    public void RuleDefinition_TriggersAndActions_AreReadOnlyCopiesOfInputLists()
    {
        List<TriggerPlan> triggers = new() { RuleContractTestData.TriggerPlan(1) };
        List<ActionNode> actions = new() { RuleContractTestData.ActionNode(1) };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Triggers = triggers,
            Actions = actions,
        };

        triggers.Add(RuleContractTestData.TriggerPlan(2));
        actions.Clear();

        Assert.Single(definition.Triggers);
        Assert.Single(definition.Actions);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<TriggerPlan>)definition.Triggers).Add(RuleContractTestData.TriggerPlan(3)));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ActionNode>)definition.Actions).Add(RuleContractTestData.ActionNode(2)));
    }

    [Fact]
    public void TriggerPlan_Parameters_AreDefensivelyCopiedFromCallerBuffer()
    {
        byte[] source = new byte[] { 1, 2, 3 };
        TriggerPlan plan = RuleContractTestData.TriggerPlan() with { Parameters = source };

        source[0] = 99;

        Assert.Equal(new byte[] { 1, 2, 3 }, plan.Parameters.ToArray());
    }

    [Fact]
    public void TriggerPlan_EquivalentContent_IsValueEqualWithEqualHashCode()
    {
        TriggerPlan first = new(new TriggerKindId("k"), new SchemaId("s"), 1, new byte[] { 1, 2 });
        TriggerPlan second = new(new TriggerKindId("k"), new SchemaId("s"), 1, new byte[] { 1, 2 });

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void TriggerPlan_DifferentPayloadLength_IsNotEqual()
    {
        TriggerPlan first = new(new TriggerKindId("k"), new SchemaId("s"), 1, new byte[] { 1, 2 });
        TriggerPlan second = new(new TriggerKindId("k"), new SchemaId("s"), 1, new byte[] { 1, 2, 0 });

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TargetQueryPlan_Parameters_AreDefensivelyCopiedFromCallerBuffer()
    {
        byte[] source = new byte[] { 4, 5 };
        TargetQueryPlan plan = RuleContractTestData.TargetPlan() with { Parameters = source };

        source[1] = 88;

        Assert.Equal(new byte[] { 4, 5 }, plan.Parameters.ToArray());
    }

    [Fact]
    public void TargetQueryPlan_Construction_PreservesAllFields()
    {
        TargetQueryPlan plan = RuleContractTestData.TargetPlan();

        Assert.Equal(
            new TargetResolverId("gsr.spatial.plots-within-radius-of-event-subject"),
            plan.Resolver);
        Assert.Equal(new SchemaId("gsr.spatial.query.plots"), plan.Schema);
        Assert.Equal(1, plan.SchemaVersion);
        Assert.Equal(new byte[] { 1, 2 }, plan.Parameters.ToArray());
        Assert.Equal(12, plan.MaxTargets);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, plan.BindingMode);
    }

    [Fact]
    public void Validate_ValidDefinition_ReturnsSuccess()
    {
        Result<Unit> result = RuleDefinitionContractValidator.Validate(RuleContractTestData.CreateDefinition());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Validate_NullDefinition_ReturnsInvalidArgument()
    {
        Result<Unit> result = RuleDefinitionContractValidator.Validate(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Validate_DefaultDefinitionReference_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Definition = default };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    public void Validate_NegativeDefinitionVersion_ReturnsValidationFailed(int major, int minor, int patch)
    {
        DefinitionRef reference = new(
            DefinitionId.Create("gsr.test", "rule").Value,
            new DefinitionVersion(major, minor, patch),
            "sha256:hash");
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Definition = reference };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_BlankContentHash_ReturnsValidationFailed()
    {
        DefinitionRef reference = RuleContractTestData.DefinitionRef() with { ContentHash = "   " };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Definition = reference };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullCondition_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Condition = null! };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullTriggers_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Triggers = null! };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_TriggerWithEmptyKind_ReturnsValidationFailed()
    {
        TriggerPlan trigger = RuleContractTestData.TriggerPlan() with { Kind = new TriggerKindId(" ") };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Triggers = new[] { trigger },
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_TriggerWithEmptySchema_ReturnsValidationFailed()
    {
        TriggerPlan trigger = RuleContractTestData.TriggerPlan() with { Schema = new SchemaId("") };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Triggers = new[] { trigger },
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_TriggerSchemaVersionNonPositive_ReturnsValidationFailed(int version)
    {
        TriggerPlan trigger = RuleContractTestData.TriggerPlan() with { SchemaVersion = version };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Triggers = new[] { trigger },
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullTargets_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Targets = null! };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_TargetWithEmptyResolver_ReturnsValidationFailed()
    {
        TargetQueryPlan targets = RuleContractTestData.TargetPlan() with { Resolver = new TargetResolverId("") };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Targets = targets };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_TargetWithNegativeMaxTargets_ReturnsValidationFailed()
    {
        TargetQueryPlan targets = RuleContractTestData.TargetPlan() with { MaxTargets = -1 };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Targets = targets };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullActions_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Actions = null! };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_ActionWithEmptyKind_ReturnsValidationFailed()
    {
        ActionNode action = RuleContractTestData.ActionNode() with { Kind = new ActionKindId("") };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ActionSchemaVersionNonPositive_ReturnsValidationFailed(int version)
    {
        ActionNode action = RuleContractTestData.ActionNode() with { SchemaVersion = version };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UndefinedScopePolicy_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            ScopePolicy = (RuleScopeKind)99,
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UndefinedTargetBinding_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            TargetBinding = (TargetBindingMode)0,
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UndefinedRemovalPolicy_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            RemovalPolicy = (OwnedStateRemovalPolicy)99,
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullLifecycle_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Lifecycle = null! };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NegativeMaximumActivations_ReturnsValidationFailed()
    {
        RuleLifecyclePolicy lifecycle = RuleContractTestData.Lifecycle() with { MaximumActivations = -1 };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Lifecycle = lifecycle };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_LifecycleDurationWithoutTimeDomain_ReturnsValidationFailed()
    {
        RuleLifecyclePolicy lifecycle = RuleContractTestData.Lifecycle() with
        {
            Duration = new TimeDuration(new TimeDomainId(" "), 10),
        };
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Lifecycle = lifecycle };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UndefinedConflictPolicy_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            ConflictPolicy = (RuleConflictPolicy)0,
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_BlankConflictGroup_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { ConflictGroup = " " };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullBudget_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with { Budget = null! };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NegativeBudgetField_ReturnsValidationFailed()
    {
        RuleDefinition definition = RuleContractTestData.CreateDefinition() with
        {
            Budget = RuleContractTestData.Budget(maxEvents: -1),
        };

        Result<Unit> result = RuleDefinitionContractValidator.Validate(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }
}
