using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Xunit;

namespace Gsr.Rules.UnitTests.Compilation;

public sealed class RuleCompilerValidationTests
{
    private static RuleCompileResult Compile(
        RuleDefinition definition,
        RuleCompileContext? context = null)
    {
        return new RuleCompiler().Compile(
            definition,
            context ?? RuleCompilerTestData.CreateContext());
    }

    private static RuleDefinition WithBudget(RuleDefinition definition, RuleExecutionBudget budget)
        => definition with { Budget = budget };

    [Fact]
    public void Compile_AllContextMembersNullAndNegativeLimits_ReturnsOrderedContextDiagnostics()
    {
        RuleCompileContext context = new(null!, null!, null!, null!, null!, -1, -2);

        RuleCompileResult result = Compile(RuleCompilerTestData.CreateDefinition(), context);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_CONTEXT_REGISTERED_TRIGGERS_NULL", "/context/registeredTriggers"),
            ("RULE_CONTEXT_REGISTERED_ACTIONS_NULL", "/context/registeredActions"),
            ("RULE_CONTEXT_REGISTERED_RESOLVERS_NULL", "/context/registeredResolvers"),
            ("RULE_CONTEXT_TRIGGER_PAYLOAD_SCHEMAS_NULL", "/context/triggerPayloadSchemas"),
            ("RULE_CONTEXT_ACTION_PARAMETER_SCHEMAS_NULL", "/context/actionParameterSchemas"),
            ("RULE_CONTEXT_MAX_INSTRUCTION_BUDGET_INVALID", "/context/maximumInstructionBudget"),
            ("RULE_CONTEXT_MAX_TARGET_BUDGET_INVALID", "/context/maximumTargetBudget"));
    }

    [Fact]
    public void Compile_EmptyDefinitionIdentifier_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        definition = definition with
        {
            Definition = new DefinitionRef(
                default,
                new DefinitionVersion(1, 0, 0),
                "sha256:rule-fixture"),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_DEFINITION_ID_INVALID", "/definition/id");
    }

    [Fact]
    public void Compile_UndefinedScopePolicy_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            ScopePolicy = (RuleScopeKind)99,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_SCOPE_POLICY_INVALID", "/scopePolicy");
    }

    [Fact]
    public void Compile_UndefinedTargetBinding_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            TargetBinding = (TargetBindingMode)99,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_TARGET_BINDING_INVALID", "/targetBinding");
    }

    [Fact]
    public void Compile_UndefinedRemovalPolicy_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            RemovalPolicy = (OwnedStateRemovalPolicy)99,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_REMOVAL_POLICY_INVALID", "/removalPolicy");
    }

    [Fact]
    public void Compile_UndefinedConflictPolicy_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            ConflictPolicy = (RuleConflictPolicy)99,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_CONFLICT_POLICY_INVALID", "/conflictPolicy");
    }

    [Fact]
    public void Compile_BlankConflictGroup_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            ConflictGroup = " ",
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_CONFLICT_GROUP_INVALID", "/conflictGroup");
    }

    [Fact]
    public void Compile_NullLifecycle_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Lifecycle = null!,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_LIFECYCLE_NULL", "/lifecycle");
    }

    [Fact]
    public void Compile_UndefinedLifecycleMode_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Lifecycle = new RuleLifecyclePolicy(
                (RuleLifecycleMode)99,
                RuleRefreshPolicy.RefreshDuration,
                0,
                null),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_LIFECYCLE_MODE_INVALID", "/lifecycle/mode");
    }

    [Fact]
    public void Compile_UndefinedRefreshPolicy_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Lifecycle = new RuleLifecyclePolicy(
                RuleLifecycleMode.Repeating,
                (RuleRefreshPolicy)99,
                0,
                null),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_LIFECYCLE_REFRESH_POLICY_INVALID",
            "/lifecycle/refreshPolicy");
    }

    [Fact]
    public void Compile_NegativeMaximumActivations_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Lifecycle = new RuleLifecyclePolicy(
                RuleLifecycleMode.Repeating,
                RuleRefreshPolicy.RefreshDuration,
                -1,
                null),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_LIFECYCLE_MAX_ACTIVATIONS_NEGATIVE",
            "/lifecycle/maximumActivations");
    }

    [Fact]
    public void Compile_ZeroMaximumActivations_Succeeds()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Lifecycle = new RuleLifecyclePolicy(
                RuleLifecycleMode.Once,
                RuleRefreshPolicy.KeepExisting,
                0,
                null),
        };

        RuleCompileResult result = Compile(definition);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Plan);
    }

    [Theory]
    [InlineData("", 10L)]
    [InlineData("gsr.time.game", -1L)]
    public void Compile_InvalidLifecycleDuration_ReturnsDiagnostic(string domain, long units)
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Lifecycle = new RuleLifecyclePolicy(
                RuleLifecycleMode.Repeating,
                RuleRefreshPolicy.RefreshDuration,
                0,
                new TimeDuration(new TimeDomainId(domain), units)),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_LIFECYCLE_DURATION_INVALID",
            "/lifecycle/duration");
    }

    [Fact]
    public void Compile_NullBudget_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Budget = null!,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_BUDGET_NULL", "/budget");
    }

    [Theory]
    [InlineData("maxInstructions")]
    [InlineData("maxTargets")]
    [InlineData("maxCommands")]
    [InlineData("maxEvents")]
    [InlineData("maxActivationsPerWindow")]
    public void Compile_NegativeBudgetField_ReturnsDiagnostic(string field)
    {
        RuleExecutionBudget budget = field switch
        {
            "maxInstructions" => RuleCompilerTestData.Budget(maxInstructions: -1),
            "maxTargets" => RuleCompilerTestData.Budget(maxTargets: -1),
            "maxCommands" => RuleCompilerTestData.Budget(maxCommands: -1),
            "maxEvents" => RuleCompilerTestData.Budget(maxEvents: -1),
            "maxActivationsPerWindow" => RuleCompilerTestData.Budget(maxActivationsPerWindow: -1),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        string code = field switch
        {
            "maxInstructions" => "RULE_BUDGET_MAX_INSTRUCTIONS_NEGATIVE",
            "maxTargets" => "RULE_BUDGET_MAX_TARGETS_NEGATIVE",
            "maxCommands" => "RULE_BUDGET_MAX_COMMANDS_NEGATIVE",
            "maxEvents" => "RULE_BUDGET_MAX_EVENTS_NEGATIVE",
            "maxActivationsPerWindow" => "RULE_BUDGET_MAX_ACTIVATIONS_PER_WINDOW_NEGATIVE",
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        RuleCompileResult result = Compile(
            WithBudget(RuleCompilerTestData.CreateDefinition(), budget));

        RuleCompilerAssertions.AssertSingleError(result, code, "/budget/" + field);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(8)]
    public void Compile_CausalDepthWithinContractLimit_Succeeds(int maxCausalDepth)
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxCausalDepth: (ushort)maxCausalDepth));

        RuleCompileResult result = Compile(definition);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Plan);
    }

    [Fact]
    public void Compile_CausalDepthAboveContractLimit_ReturnsDiagnostic()
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxCausalDepth: 9));

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_BUDGET_MAX_CAUSAL_DEPTH_EXCEEDED",
            "/budget/maxCausalDepth");
    }

    [Fact]
    public void Compile_BudgetMaxInstructionsExceedsContextLimit_ReturnsDiagnostic()
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxInstructions: 96));
        RuleCompileContext context = RuleCompilerTestData.CreateContext(maximumInstructionBudget: 95);

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_BUDGET_EXCEEDS_CONTEXT_INSTRUCTION_LIMIT",
            "/budget/maxInstructions");
    }

    [Fact]
    public void Compile_BudgetMaxTargetsExceedsContextLimit_ReturnsDiagnostic()
    {
        RuleCompileContext context = RuleCompilerTestData.CreateContext(maximumTargetBudget: 11);
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Budget = RuleCompilerTestData.Budget(maxInstructions: 96, maxTargets: 12),
        };

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_BUDGET_EXCEEDS_CONTEXT_TARGET_LIMIT", "/budget/maxTargets"),
            ("RULE_TARGET_MAX_EXCEEDS_CONTEXT_LIMIT", "/targets/maxTargets"));
    }

    [Fact]
    public void Compile_EstimatedCostExceedsBudget_ReturnsDiagnostic()
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxInstructions: 20));

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ESTIMATED_COST_EXCEEDS_BUDGET",
            "/budget/maxInstructions");
    }

    [Fact]
    public void Compile_EstimatedCostEqualsBudget_Succeeds()
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxInstructions: 21));

        RuleCompileResult result = Compile(definition);

        Assert.True(result.IsSuccess);
        Assert.Equal(21, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_EstimatedCostExceedsContextLimit_ReturnsOrderedDiagnostics()
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxInstructions: 30));
        RuleCompileContext context = RuleCompilerTestData.CreateContext(maximumInstructionBudget: 20);

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_BUDGET_EXCEEDS_CONTEXT_INSTRUCTION_LIMIT", "/budget/maxInstructions"),
            ("RULE_ESTIMATED_COST_EXCEEDS_CONTEXT_LIMIT", "/budget/maxInstructions"));
    }

    [Fact]
    public void Compile_ZeroMaxActivationsPerWindow_Succeeds()
    {
        RuleDefinition definition = WithBudget(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.Budget(maxActivationsPerWindow: 0));

        RuleCompileResult result = Compile(definition);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Compile_TriggersNull_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = null!,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_TRIGGERS_NULL", "/triggers");
    }

    [Fact]
    public void Compile_TriggersEmpty_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = Array.Empty<TriggerPlan>(),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_TRIGGERS_EMPTY", "/triggers");
    }

    [Fact]
    public void Compile_NullTriggerPlan_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = new TriggerPlan[] { null! },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_TRIGGER_NULL", "/triggers/0");
    }

    [Fact]
    public void Compile_EmptyTriggerKind_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = new[] { RuleCompilerTestData.CreateTriggerPlan(kindId: " ") },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_KIND_INVALID",
            "/triggers/0/kind");
    }

    [Fact]
    public void Compile_UnregisteredTriggerKind_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = new[] { RuleCompilerTestData.CreateTriggerPlan(kindId: "gsr.events.unknown") },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_KIND_NOT_REGISTERED",
            "/triggers/0/kind");
    }

    [Fact]
    public void Compile_EmptyTriggerSchema_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = new[] { RuleCompilerTestData.CreateTriggerPlan(schemaId: " ") },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_SCHEMA_INVALID",
            "/triggers/0/schema");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Compile_NonPositiveTriggerSchemaVersion_ReturnsDiagnostic(int version)
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Triggers = new[] { RuleCompilerTestData.CreateTriggerPlan(schemaVersion: version) },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_SCHEMA_VERSION_INVALID",
            "/triggers/0/schemaVersion");
    }

    [Fact]
    public void Compile_TriggerPayloadSchemaMissing_ReturnsDiagnostic()
    {
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            triggerSchemas: new TriggerPayloadSchemaRegistry());

        RuleCompileResult result = Compile(RuleCompilerTestData.CreateDefinition(), context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_PAYLOAD_SCHEMA_NOT_FOUND",
            "/triggers/0/schema");
    }

    [Fact]
    public void Compile_TriggerPayloadSchemaVersionMissing_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition(triggerSchemaVersion: 2);
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            triggerSchemas: RuleCompilerTestData.CreateTriggerRegistry(1));

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_PAYLOAD_SCHEMA_VERSION_NOT_FOUND",
            "/triggers/0/schemaVersion");
    }

    [Fact]
    public void Compile_MalformedTriggerPayloadSchemaFromRegistry_ReturnsDiagnostic()
    {
        TriggerPayloadSchemaDefinition malformed = new(
            new SchemaId(RuleCompilerTestData.TriggerSchemaId),
            1,
            null!);
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            triggerSchemas: new StaticTriggerPayloadSchemaRegistry(malformed));

        RuleCompileResult result = Compile(RuleCompilerTestData.CreateDefinition(), context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_PAYLOAD_SCHEMA_INVALID",
            "/triggers/0/schema");
    }

    [Fact]
    public void Compile_NullTargetPlan_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = null!,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_TARGET_PLAN_NULL", "/targets");
    }

    [Fact]
    public void Compile_EmptyTargetResolver_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(resolverId: " "),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_RESOLVER_INVALID",
            "/targets/resolver");
    }

    [Fact]
    public void Compile_UnregisteredTargetResolver_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(resolverId: "gsr.spatial.unknown"),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_RESOLVER_NOT_REGISTERED",
            "/targets/resolver");
    }

    [Fact]
    public void Compile_EmptyTargetSchema_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(schemaId: " "),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_SCHEMA_INVALID",
            "/targets/schema");
    }

    [Fact]
    public void Compile_NonPositiveTargetSchemaVersion_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(schemaVersion: 0),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_SCHEMA_VERSION_INVALID",
            "/targets/schemaVersion");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Compile_NonPositiveTargetMaxTargets_ReturnsDiagnostic(int maxTargets)
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(maxTargets: maxTargets),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_MAX_TARGETS_NOT_POSITIVE",
            "/targets/maxTargets");
    }

    [Fact]
    public void Compile_TargetMaxTargetsExceedsBudget_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(maxTargets: 12),
            Budget = RuleCompilerTestData.Budget(maxInstructions: 96, maxTargets: 11),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_MAX_EXCEEDS_BUDGET",
            "/targets/maxTargets");
    }

    [Fact]
    public void Compile_UndefinedTargetBindingMode_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(bindingMode: (TargetBindingMode)99),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_BINDING_MODE_INVALID",
            "/targets/bindingMode");
    }

    [Fact]
    public void Compile_TargetBindingModeMismatch_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(
                bindingMode: TargetBindingMode.ResolveAtExecution),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TARGET_BINDING_MODE_MISMATCH",
            "/targets/bindingMode");
    }

    [Fact]
    public void Compile_ActionsNull_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = null!,
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_ACTIONS_NULL", "/actions");
    }

    [Fact]
    public void Compile_ActionsEmpty_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = Array.Empty<ActionNode>(),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_ACTIONS_EMPTY", "/actions");
    }

    [Fact]
    public void Compile_NullActionNode_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new ActionNode[] { null! },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_ACTION_NULL", "/actions/0");
    }

    [Fact]
    public void Compile_EmptyActionKind_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode() with
        {
            Kind = new ActionKindId(" "),
        };
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_KIND_INVALID",
            "/actions/0/kind");
    }

    [Fact]
    public void Compile_UnregisteredActionKind_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode() with
        {
            Kind = new ActionKindId("gsr.agriculture.unknown"),
        };
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_KIND_NOT_REGISTERED",
            "/actions/0/kind");
    }

    [Fact]
    public void Compile_EmptyActionSchema_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode() with
        {
            Schema = new SchemaId(" "),
        };
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_SCHEMA_INVALID",
            "/actions/0/schema");
    }

    [Fact]
    public void Compile_NonPositiveActionSchemaVersion_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode() with
        {
            SchemaVersion = 0,
        };
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_SCHEMA_VERSION_INVALID",
            "/actions/0/schemaVersion");
    }

    [Fact]
    public void Compile_ActionParameterSchemaNotFound_ReturnsDiagnostic()
    {
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            actionSchemas: new EmptyActionParameterSchemaRegistry());

        RuleCompileResult result = Compile(RuleCompilerTestData.CreateDefinition(), context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_PARAMETER_SCHEMA_NOT_FOUND",
            "/actions/0/schema");
    }

    [Fact]
    public void Compile_ActionParameterSchemaVersionMissing_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode() with
        {
            SchemaVersion = 2,
        };
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_PARAMETER_SCHEMA_VERSION_NOT_FOUND",
            "/actions/0/schemaVersion");
    }

    [Fact]
    public void Compile_MalformedActionParameterSchemaFromRegistry_ReturnsDiagnostic()
    {
        ActionParameterSchemaDefinition malformed = new(
            new ActionKindId(RuleCompilerTestData.ActionKindValue),
            new SchemaId(RuleCompilerTestData.ActionSchemaId),
            1,
            null!);
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(malformed));

        RuleCompileResult result = Compile(RuleCompilerTestData.CreateDefinition(), context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_PARAMETER_SCHEMA_INVALID",
            "/actions/0");
    }

    [Fact]
    public void Compile_ActionInputsNull_ReturnsDiagnostic()
    {
        ActionNode action = new(
            new ActionKindId(RuleCompilerTestData.ActionKindValue),
            new SchemaId(RuleCompilerTestData.ActionSchemaId),
            1,
            new byte[] { 9 },
            null!);
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_INPUTS_NULL",
            "/actions/0/inputs");
    }

    [Fact]
    public void Compile_NullActionBinding_ReturnsDiagnostic()
    {
        ActionParameterSchemaDefinition schema = RuleCompilerTestData.CreateActionSchema(
            parameters: Array.Empty<ActionParameterDefinition>());
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(schema));
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new ActionParameterBinding[] { null! });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_NULL",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_BlankActionBindingParameterId_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new ActionParameterBinding[]
            {
                new(
                    " ",
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        RuleCompilerTestData.DamageAmountField,
                        RuleValueType.Fixed64)),
                new(
                    RuleCompilerTestData.ParameterDamageSource,
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        RuleCompilerTestData.DamageSourceField,
                        RuleValueType.ObjectRef)),
                new(RuleCompilerTestData.ParameterPlot, new TargetObjectActionValueBinding()),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_ACTION_BINDING_PARAMETER_ID_INVALID", "/actions/0/inputs/0"),
            ("RULE_ACTION_BINDING_REQUIRED_MISSING", "/actions/0/inputs"));
    }

    [Fact]
    public void Compile_DuplicateActionParameterBinding_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                defaultInputs[0],
                defaultInputs[0],
                defaultInputs[1],
                defaultInputs[2],
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_DUPLICATE",
            "/actions/0/inputs/1");
    }

    [Fact]
    public void Compile_UnknownActionBindingParameter_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                defaultInputs[0],
                defaultInputs[1],
                defaultInputs[2],
                new ActionParameterBinding(
                    "gsr.agriculture.input.unknown",
                    new TargetObjectActionValueBinding()),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_PARAMETER_UNKNOWN",
            "/actions/0/inputs/3");
    }

    [Fact]
    public void Compile_MissingRequiredActionParameter_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[] { defaultInputs[0], defaultInputs[1] });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleDiagnostic diagnostic = RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_REQUIRED_MISSING",
            "/actions/0/inputs");
        Assert.Contains(RuleCompilerTestData.ParameterPlot, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_ActionBindingTypeMismatch_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding(
                    RuleCompilerTestData.ParameterDamageAmount,
                    new TargetObjectActionValueBinding()),
                defaultInputs[1],
                defaultInputs[2],
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_TYPE_MISMATCH",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_TriggerFieldBindingTypeMismatch_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding(
                    RuleCompilerTestData.ParameterDamageAmount,
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        RuleCompilerTestData.DamageSourceField,
                        RuleValueType.ObjectRef)),
                defaultInputs[1],
                defaultInputs[2],
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_TYPE_MISMATCH",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_ActionTriggerFieldSchemaNotSubscribed_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding(
                    RuleCompilerTestData.ParameterDamageAmount,
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        2,
                        RuleCompilerTestData.DamageAmountField,
                        RuleValueType.Fixed64)),
                defaultInputs[1],
                defaultInputs[2],
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_SCHEMA_NOT_SUBSCRIBED",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_ActionTriggerFieldUnknown_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding(
                    RuleCompilerTestData.ParameterDamageAmount,
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        "gsr.combat.damage.unknown",
                        RuleValueType.Fixed64)),
                defaultInputs[1],
                defaultInputs[2],
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_NOT_FOUND",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_ActionTriggerFieldNotQueryable_ReturnsDiagnostic()
    {
        ActionParameterSchemaDefinition schema = RuleCompilerTestData.CreateActionSchema(
            parameters: new[]
            {
                new ActionParameterDefinition("gsr.agriculture.input.flag", RuleValueType.Boolean, true),
            });
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(schema));
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding(
                    "gsr.agriculture.input.flag",
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        RuleCompilerTestData.DamageInternalField,
                        RuleValueType.Boolean)),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_NOT_QUERYABLE",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_ActionTriggerFieldTypeMismatch_ReturnsDiagnostic()
    {
        ActionParameterSchemaDefinition schema = RuleCompilerTestData.CreateActionSchema(
            parameters: new[]
            {
                new ActionParameterDefinition("gsr.agriculture.input.count", RuleValueType.Int64, true),
            });
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(schema));
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding(
                    "gsr.agriculture.input.count",
                    new TriggerFieldActionValueBinding(
                        new SchemaId(RuleCompilerTestData.TriggerSchemaId),
                        1,
                        RuleCompilerTestData.DamageAmountField,
                        RuleValueType.Int64)),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition, context);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_TRIGGER_FIELD_TYPE_MISMATCH",
            "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_InvalidStringLiteralRuleValue_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                defaultInputs[0],
                defaultInputs[1],
                defaultInputs[2],
                new ActionParameterBinding(
                    RuleCompilerTestData.ParameterNote,
                    new LiteralActionValueBinding(new StringIdRuleValue(" "))),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_LITERAL_VALUE_INVALID",
            "/actions/0/inputs/3");
    }

    [Fact]
    public void Compile_InvalidObjectRefLiteralRuleValue_ReturnsDiagnostic()
    {
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                defaultInputs[0],
                defaultInputs[1],
                new ActionParameterBinding(
                    RuleCompilerTestData.ParameterPlot,
                    new LiteralActionValueBinding(new ObjectRefRuleValue(default))),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_LITERAL_VALUE_INVALID",
            "/actions/0/inputs/2");
    }

    [Fact]
    public void Compile_NullLiteralRuleValue_ReturnsDiagnostic()
    {
        LiteralActionValueBinding literal = new LiteralActionValueBinding(new BooleanRuleValue(true)) with
        {
            Value = null!,
        };
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                defaultInputs[0],
                defaultInputs[1],
                defaultInputs[2],
                new ActionParameterBinding(RuleCompilerTestData.ParameterNote, literal),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_LITERAL_VALUE_INVALID",
            "/actions/0/inputs/3");
    }

    [Fact]
    public void Compile_LiteralRuleValueTypeDiffersFromBindingResultType_ReturnsDiagnostic()
    {
        LiteralActionValueBinding literal = new LiteralActionValueBinding(new BooleanRuleValue(true)) with
        {
            Value = new Fixed64RuleValue(new Gsr.Abstractions.Numerics.Fixed64(1)),
        };
        ActionParameterBinding[] defaultInputs = RuleCompilerTestData.CreateDefaultActionInputs();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                defaultInputs[0],
                defaultInputs[1],
                defaultInputs[2],
                new ActionParameterBinding(RuleCompilerTestData.ParameterNote, literal),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_BINDING_TYPE_MISMATCH",
            "/actions/0/inputs/3");
    }

    [Fact]
    public void Compile_AllClosedActionValueBindingVariants_AreAccepted()
    {
        ActionParameterSchemaDefinition schema = RuleCompilerTestData.CreateActionSchema(
            parameters: new[]
            {
                new ActionParameterDefinition("gsr.p.target", RuleValueType.ObjectRef, true),
                new ActionParameterDefinition("gsr.p.scope", RuleValueType.ObjectRef, true),
                new ActionParameterDefinition("gsr.p.subject", RuleValueType.ObjectRef, true),
                new ActionParameterDefinition("gsr.p.literal-ref", RuleValueType.ObjectRef, true),
                new ActionParameterDefinition("gsr.p.flag", RuleValueType.Boolean, true),
            });
        RuleCompileContext context = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(schema));
        ObjectRef reference = RuleCompilerTestData.CreateObjectRef();
        ActionNode action = RuleCompilerTestData.CreateActionNode(
            inputs: new[]
            {
                new ActionParameterBinding("gsr.p.target", new TargetObjectActionValueBinding()),
                new ActionParameterBinding("gsr.p.scope", new ScopeAnchorActionValueBinding()),
                new ActionParameterBinding("gsr.p.subject", new TriggerSubjectActionValueBinding()),
                new ActionParameterBinding(
                    "gsr.p.literal-ref",
                    new LiteralActionValueBinding(new ObjectRefRuleValue(reference))),
                new ActionParameterBinding(
                    "gsr.p.flag",
                    new LiteralActionValueBinding(new BooleanRuleValue(true))),
            });
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action },
        };

        RuleCompileResult result = Compile(definition, context);

        Assert.True(result.IsSuccess);
        Assert.Equal(23, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_ActionCountExceedsMaxCommands_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action, action, action },
            Budget = RuleCompilerTestData.Budget(maxInstructions: 96, maxCommands: 2),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_COUNT_EXCEEDS_MAX_COMMANDS",
            "/actions");
    }

    [Fact]
    public void Compile_ActionCountEqualsMaxCommands_Succeeds()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action, action, action },
            Budget = RuleCompilerTestData.Budget(maxInstructions: 96, maxCommands: 3),
        };

        RuleCompileResult result = Compile(definition);

        Assert.True(result.IsSuccess);
        Assert.Equal(29, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_ActionCountExceedsMaxEvents_ReturnsDiagnostic()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action, action, action },
            Budget = RuleCompilerTestData.Budget(maxInstructions: 96, maxEvents: 2),
        };

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_ACTION_COUNT_EXCEEDS_MAX_EVENTS",
            "/actions");
    }

    [Fact]
    public void Compile_ActionCountEqualsMaxEvents_Succeeds()
    {
        ActionNode action = RuleCompilerTestData.CreateActionNode();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition() with
        {
            Actions = new[] { action, action, action },
            Budget = RuleCompilerTestData.Budget(maxInstructions: 96, maxEvents: 3),
        };

        RuleCompileResult result = Compile(definition);

        Assert.True(result.IsSuccess);
        Assert.Equal(29, result.Plan!.EstimatedCost);
    }

    [Fact]
    public void Compile_MultipleIndependentErrors_ReturnsDiagnosticsInDeterministicOrder()
    {
        RuleDefinition baseline = RuleCompilerTestData.CreateDefinition();
        RuleDefinition definition = baseline with
        {
            Triggers = new[] { baseline.Triggers[0] with { Kind = new TriggerKindId("gsr.events.unknown") } },
            Targets = baseline.Targets with { Resolver = new TargetResolverId("gsr.spatial.unknown") },
            Actions = new[]
            {
                baseline.Actions[0] with { Kind = new ActionKindId("gsr.agriculture.unknown") },
            },
            Condition = new Int64ConstantNode(1),
        };

        RuleCompileResult first = Compile(definition);
        RuleCompileResult second = Compile(definition);

        RuleCompilerAssertions.AssertErrors(
            first,
            ("RULE_TRIGGER_KIND_NOT_REGISTERED", "/triggers/0/kind"),
            ("RULE_TARGET_RESOLVER_NOT_REGISTERED", "/targets/resolver"),
            ("RULE_ACTION_KIND_NOT_REGISTERED", "/actions/0/kind"),
            ("RULE_CONDITION_RESULT_TYPE_NOT_BOOLEAN", "/condition"));
        Assert.Equal(
            first.Diagnostics.Select(d => (d.Code, d.JsonPointer)),
            second.Diagnostics.Select(d => (d.Code, d.JsonPointer)));
        Assert.All(first.Diagnostics, diagnostic => Assert.True(diagnostic.IsError));
    }

    [Fact]
    public void Compile_AllCollectionsNull_ReturnsDiagnosticsWithoutException()
    {
        RuleDefinition definition = new(
            RuleCompilerTestData.DefinitionReference(),
            RuleScopeKind.World,
            null!,
            null!,
            null!,
            null!,
            TargetBindingMode.SnapshotAtTrigger,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            RuleCompilerTestData.Lifecycle(),
            RuleConflictPolicy.StablePriorityWinner,
            0,
            null,
            RuleCompilerTestData.Budget());

        RuleCompileResult result = Compile(definition);

        RuleCompilerAssertions.AssertErrors(
            result,
            ("RULE_TRIGGERS_NULL", "/triggers"),
            ("RULE_TARGET_PLAN_NULL", "/targets"),
            ("RULE_ACTIONS_NULL", "/actions"),
            ("RULE_CONDITION_NULL", "/condition"));
    }

    private sealed class EmptyActionParameterSchemaRegistry : IActionParameterSchemaRegistry
    {
        public Result<ActionParameterSchemaDefinition> Get(
            ActionKindId kind,
            SchemaId schema,
            int schemaVersion)
        {
            return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Action parameter schema is not registered."));
        }
    }
}
