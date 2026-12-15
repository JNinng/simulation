using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Mods.Dsl;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Mods.UnitTests.Dsl;

public sealed class RuleDslCompilerTests
{
    private const string RequiredCapabilityExtra =
        ", \"requiredCapabilities\": [\"action.gsr.agriculture.add-soil-amendment\"]";

    [Fact]
    public void Compile_RichDocument_ReturnsPlanWithDependenciesCostAndStableHash()
    {
        RuleDslCompileResult result = DslTestSupport.CreateCompiler().Compile(
            DslTestSupport.Utf8(DslTestSupport.RichDocumentJson),
            DslTestSupport.CreateManifest());

        Assert.True(result.IsSuccess);
        CompiledRulePlan plan = Assert.IsType<CompiledRulePlan>(result.Plan);
        Assert.Equal(26, plan.EstimatedCost);
        RuleDependencyKey[] expectedDependencies =
        {
            new(
                RuleDependencyKind.Spatial,
                DslTestSupport.ResolverId + "/" + DslTestSupport.TargetSchema + "@1"),
            new(
                RuleDependencyKind.Event,
                DslTestSupport.TriggerSchema + "@1"),
            new(
                RuleDependencyKind.Event,
                DslTestSupport.TriggerSchema + "@1/" + DslTestSupport.DamageAmountField),
            new(
                RuleDependencyKind.Event,
                DslTestSupport.TriggerSchema + "@1/" + DslTestSupport.DamageSourceField),
            new(
                RuleDependencyKind.Event,
                DslTestSupport.TriggerSchema + "@1/" + DslTestSupport.DamageTypeField),
        };
        Assert.Equal(expectedDependencies, plan.Dependencies.ToArray());
        Assert.Equal(plan.Definition, result.Definition);
        Assert.StartsWith("sha256:", plan.PlanHash, StringComparison.Ordinal);
        Assert.StartsWith("sha256:", result.DslPlanHash, StringComparison.Ordinal);
        Assert.Equal("sha256:".Length + 64, result.DslPlanHash!.Length);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.OpaqueFields);
    }

    [Fact]
    public void Compile_RichDocument_MapsRuleDefinitionExactly()
    {
        RuleDslCompileResult result = DslTestSupport.CreateCompiler().Compile(
            DslTestSupport.Utf8(DslTestSupport.RichDocumentJson),
            DslTestSupport.CreateManifest());

        RuleDefinition definition = Assert.IsType<RuleDefinition>(result.Definition);
        Assert.Equal("example.mod", definition.Definition.Id.Namespace);
        Assert.Equal("fire-fertilizes-soil", definition.Definition.Id.Name);
        Assert.Equal(new DefinitionVersion(1, 0, 0), definition.Definition.Version);
        Assert.Equal(result.Definition!.Definition.ContentHash, definition.Definition.ContentHash);
        Assert.Equal(RuleScopeKind.World, definition.ScopePolicy);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, definition.TargetBinding);
        Assert.Equal(OwnedStateRemovalPolicy.RemoveOwnedState, definition.RemovalPolicy);
        Assert.Equal(RuleConflictPolicy.StablePriorityWinner, definition.ConflictPolicy);
        Assert.Equal(10, definition.Priority);
        Assert.Equal("gsr.test.group", definition.ConflictGroup);
        Assert.Equal(
            new RuleExecutionBudget(96, 12, 12, 24, 4, 32),
            definition.Budget);
        Assert.Equal(
            new RuleLifecyclePolicy(
                RuleLifecycleMode.Repeating,
                RuleRefreshPolicy.KeepExisting,
                0,
                null),
            definition.Lifecycle);

        TriggerPlan trigger = Assert.Single(definition.Triggers);
        Assert.Equal(new TriggerKindId(DslTestSupport.TriggerKind), trigger.Kind);
        Assert.Equal(new SchemaId(DslTestSupport.TriggerSchema), trigger.Schema);
        Assert.Equal(1, trigger.SchemaVersion);
        Assert.Equal(
            """{"eventType":"gsr.combat.damage-resolved"}""",
            System.Text.Encoding.UTF8.GetString(trigger.Parameters.Span));

        Assert.Equal(new TargetResolverId(DslTestSupport.ResolverId), definition.Targets.Resolver);
        Assert.Equal(new SchemaId(DslTestSupport.TargetSchema), definition.Targets.Schema);
        Assert.Equal(1, definition.Targets.SchemaVersion);
        Assert.Equal(12, definition.Targets.MaxTargets);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, definition.Targets.BindingMode);
        Assert.Equal(
            """{"radiusQuantized":3000}""",
            System.Text.Encoding.UTF8.GetString(definition.Targets.Parameters.Span));

        LogicalNode condition = Assert.IsType<LogicalNode>(definition.Condition);
        Assert.Equal(ConditionOp.And, condition.Op);
        Assert.Equal(2, condition.Children.Count);
        CompareNode typeCompare = Assert.IsType<CompareNode>(condition.Children[0]);
        Assert.Equal(ComparisonOperator.Equal, typeCompare.Operator);
        TriggerPayloadFieldNode typeRead = Assert.IsType<TriggerPayloadFieldNode>(typeCompare.Left);
        Assert.Equal(new SchemaId(DslTestSupport.TriggerSchema), typeRead.PayloadSchema);
        Assert.Equal(1, typeRead.PayloadSchemaVersion);
        Assert.Equal(DslTestSupport.DamageTypeField, typeRead.NamespacedFieldId);
        Assert.Equal(RuleValueType.EnumId, typeRead.ExpectedType);
        EnumIdConstantNode enumConstant = Assert.IsType<EnumIdConstantNode>(typeCompare.Right);
        Assert.Equal("gsr.damage-type", enumConstant.EnumNamespace);
        Assert.Equal("fire", enumConstant.Value);
        CompareNode amountCompare = Assert.IsType<CompareNode>(condition.Children[1]);
        Assert.Equal(ComparisonOperator.GreaterThan, amountCompare.Operator);
        Fixed64ConstantNode fixedConstant = Assert.IsType<Fixed64ConstantNode>(amountCompare.Right);
        Assert.Equal(0, fixedConstant.Value.Raw);

        ActionNode action = Assert.Single(definition.Actions);
        Assert.Equal(new ActionKindId(DslTestSupport.ActionKind), action.Kind);
        Assert.Equal(new SchemaId(DslTestSupport.ActionSchema), action.Schema);
        Assert.Equal(1, action.SchemaVersion);
        Assert.Equal(
            """{"amountPerAppliedDamage":0.025,"maximumPerPlot":2.0}""",
            System.Text.Encoding.UTF8.GetString(action.Parameters.Span));
        Assert.Equal(3, action.Inputs.Count);
        Assert.Equal(DslTestSupport.ParameterDamageAmount, action.Inputs[0].NamespacedParameterId);
        TriggerFieldActionValueBinding amountBinding =
            Assert.IsType<TriggerFieldActionValueBinding>(action.Inputs[0].Value);
        Assert.Equal(new SchemaId(DslTestSupport.TriggerSchema), amountBinding.PayloadSchema);
        Assert.Equal(1, amountBinding.PayloadSchemaVersion);
        Assert.Equal(DslTestSupport.DamageAmountField, amountBinding.NamespacedFieldId);
        Assert.Equal(RuleValueType.Fixed64, amountBinding.ExpectedType);
        Assert.Equal(DslTestSupport.ParameterDamageSource, action.Inputs[1].NamespacedParameterId);
        Assert.IsType<TriggerFieldActionValueBinding>(action.Inputs[1].Value);
        Assert.Equal(DslTestSupport.ParameterPlot, action.Inputs[2].NamespacedParameterId);
        Assert.IsType<TargetObjectActionValueBinding>(action.Inputs[2].Value);
    }

    [Fact]
    public void Compile_ValidDocumentTwice_DslPlanHashAndPlanHashAreStable()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        byte[] json = DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson());
        ModManifest manifest = DslTestSupport.CreateManifest();

        RuleDslCompileResult first = compiler.Compile(json, manifest);
        RuleDslCompileResult second = compiler.Compile(json, manifest);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Plan!.PlanHash, second.Plan!.PlanHash);
        Assert.Equal(first.DslPlanHash, second.DslPlanHash);
    }

    [Fact]
    public void Compile_ReorderedJsonObjectFields_DslPlanHashIsStable()
    {
        const string reorderedCondition =
            """{"right":{"op":"fixed64_constant","raw":0},"comparison":"greater_than","op":"compare","left":{"resultType":"Fixed64","field":"gsr.combat.damage.amount-applied","schemaVersion":1,"schema":"gsr.combat.damage-resolved","op":"read_trigger_field"}}""";
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest();

        RuleDslCompileResult baseline = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);
        RuleDslCompileResult reordered = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(conditionJson: reorderedCondition)),
            manifest);

        Assert.True(baseline.IsSuccess);
        Assert.True(reordered.IsSuccess);
        Assert.Equal(baseline.Plan!.PlanHash, reordered.Plan!.PlanHash);
        Assert.Equal(baseline.DslPlanHash, reordered.DslPlanHash);
    }

    [Fact]
    public void Compile_ReorderedOpaqueFields_DslPlanHashIsStable()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest();
        string firstJson = DslTestSupport.CreateDocumentJson(
            extraRoot: ", \"x-a\": { \"b\": 1, \"a\": 2 }, \"x-b\": [1, 2]");
        string secondJson = DslTestSupport.CreateDocumentJson(
            extraRoot: ", \"x-b\": [1, 2], \"x-a\": { \"a\": 2, \"b\": 1 }");

        RuleDslCompileResult first = compiler.Compile(DslTestSupport.Utf8(firstJson), manifest);
        RuleDslCompileResult second = compiler.Compile(DslTestSupport.Utf8(secondJson), manifest);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Plan!.PlanHash, second.Plan!.PlanHash);
        Assert.Equal(first.DslPlanHash, second.DslPlanHash);
    }

    [Fact]
    public void Compile_ReorderedActionInputs_PlanHashAndDslPlanHashAreStable()
    {
        const string reorderedInputs =
            """{"gsr.agriculture.input.plot":{"from":"target_object"},"gsr.agriculture.input.damage-source":{"from":"trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.source","resultType":"ObjectRef"},"gsr.agriculture.input.damage-amount":{"from":"trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.amount-applied","resultType":"Fixed64"}}""";
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest();

        RuleDslCompileResult baseline = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);
        RuleDslCompileResult reordered = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(inputsJson: reorderedInputs)),
            manifest);

        Assert.True(baseline.IsSuccess);
        Assert.True(reordered.IsSuccess);
        Assert.Equal(baseline.Plan!.PlanHash, reordered.Plan!.PlanHash);
        Assert.Equal(baseline.DslPlanHash, reordered.DslPlanHash);
    }

    [Fact]
    public void Compile_ConditionChanged_DslPlanHashChanges()
    {
        const string changedCondition =
            """{"op":"compare","left":{"op":"read_trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.amount-applied","resultType":"Fixed64"},"comparison":"greater_than","right":{"op":"fixed64_constant","raw":1}}""";
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest();

        RuleDslCompileResult baseline = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);
        RuleDslCompileResult changed = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(conditionJson: changedCondition)),
            manifest);

        Assert.True(baseline.IsSuccess);
        Assert.True(changed.IsSuccess);
        Assert.NotEqual(baseline.Plan!.PlanHash, changed.Plan!.PlanHash);
        Assert.NotEqual(baseline.DslPlanHash, changed.DslPlanHash);
    }

    [Fact]
    public void Compile_OpaqueFieldAdded_PreservesRulePlanHashButChangesDslPlanHash()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest();

        RuleDslCompileResult baseline = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);
        RuleDslCompileResult withOpaque = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(
                extraRoot: ", \"x-meta\": { \"author\": \"modder\" }")),
            manifest);

        Assert.True(baseline.IsSuccess);
        Assert.True(withOpaque.IsSuccess);
        Assert.Equal(baseline.Definition, withOpaque.Definition);
        Assert.Equal(baseline.Plan!.PlanHash, withOpaque.Plan!.PlanHash);
        Assert.NotEqual(baseline.DslPlanHash, withOpaque.DslPlanHash);
        OpaqueDslField opaque = Assert.Single(withOpaque.OpaqueFields);
        Assert.Equal("x-meta", opaque.Name);
        Assert.Equal("/x-meta", opaque.JsonPointer);
    }

    [Fact]
    public void Compile_ProviderSchemaChanged_DslPlanHashChanges()
    {
        RuleDslCompiler baselineCompiler = DslTestSupport.CreateCompiler();
        TriggerPayloadSchemaRegistry changedSchemas = new();
        Assert.True(changedSchemas.Register(new TriggerPayloadSchemaDefinition(
            new SchemaId(DslTestSupport.TriggerSchema),
            1,
            new[]
            {
                new TriggerPayloadFieldDefinition(DslTestSupport.DamageTypeField, RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition(DslTestSupport.DamageAmountField, RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(DslTestSupport.DamageSourceField, RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.extra", RuleValueType.Int64, true),
            })).IsSuccess);
        RuleDslCompiler changedCompiler = DslTestSupport.CreateCompiler(triggerSchemas: changedSchemas);
        ModManifest manifest = DslTestSupport.CreateManifest();
        byte[] json = DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson());

        RuleDslCompileResult baseline = baselineCompiler.Compile(json, manifest);
        RuleDslCompileResult changed = changedCompiler.Compile(json, manifest);

        Assert.True(baseline.IsSuccess);
        Assert.True(changed.IsSuccess);
        Assert.NotEqual(baseline.Plan!.PlanHash, changed.Plan!.PlanHash);
        Assert.NotEqual(baseline.DslPlanHash, changed.DslPlanHash);
    }

    [Fact]
    public void Compile_CapabilityGrantDecisionsChanged_DslPlanHashChanges()
    {
        const string extraCapability = "action.example.optional";
        ModManifest manifest = DslTestSupport.CreateManifest(
            requestedCapabilities: new[] { DslTestSupport.Capability, extraCapability });
        RuleDslCompiler restrictedCompiler = DslTestSupport.CreateCompiler(
            policy: DslTestSupport.CreatePolicy(
                new[] { DslTestSupport.Capability, extraCapability },
                new[] { new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.HostAuthority) }));
        RuleDslCompiler expandedCompiler = DslTestSupport.CreateCompiler(
            policy: DslTestSupport.CreatePolicy(
                new[] { DslTestSupport.Capability, extraCapability },
                new[]
                {
                    new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.HostAuthority),
                    new CapabilityGrant(extraCapability, true, DslTestSupport.HostAuthority),
                }));
        byte[] json = DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson());

        RuleDslCompileResult restricted = restrictedCompiler.Compile(json, manifest);
        RuleDslCompileResult expanded = expandedCompiler.Compile(json, manifest);

        Assert.True(restricted.IsSuccess);
        Assert.True(expanded.IsSuccess);
        Assert.Equal(restricted.Plan!.PlanHash, expanded.Plan!.PlanHash);
        Assert.NotEqual(restricted.DslPlanHash, expanded.DslPlanHash);
    }

    [Fact]
    public void Compile_UnregisteredActionKind_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            registeredActions: Array.Empty<ActionKindId>());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Null(result.DslPlanHash);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_ACTION_KIND_NOT_REGISTERED" &&
                diagnostic.JsonPointer == "/actions/0/kind");
    }

    [Fact]
    public void Compile_UnregisteredTriggerKind_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            registeredTriggers: Array.Empty<TriggerKindId>());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_TRIGGER_KIND_NOT_REGISTERED" &&
                diagnostic.JsonPointer == "/triggers/0/kind");
    }

    [Fact]
    public void Compile_UnregisteredTargetResolver_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            registeredResolvers: Array.Empty<TargetResolverId>());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_TARGET_RESOLVER_NOT_REGISTERED" &&
                diagnostic.JsonPointer == "/targets/resolver");
    }

    [Fact]
    public void Compile_ActionParameterSchemaMissing_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            actionSchemas: new ActionParameterSchemaRegistry());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_ACTION_PARAMETER_SCHEMA_NOT_FOUND" &&
                diagnostic.JsonPointer == "/actions/0/schema");
    }

    [Fact]
    public void Compile_ActionParameterSchemaVersionMismatch_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            actionSchemas: DslTestSupport.CreateActionSchemas(schemaVersion: 2));

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_ACTION_PARAMETER_SCHEMA_VERSION_NOT_FOUND" &&
                diagnostic.JsonPointer == "/actions/0/schemaVersion");
    }

    [Fact]
    public void Compile_TriggerPayloadSchemaMissing_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            triggerSchemas: new TriggerPayloadSchemaRegistry());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_TRIGGER_PAYLOAD_SCHEMA_NOT_FOUND" &&
                diagnostic.JsonPointer == "/triggers/0/schema");
    }

    [Fact]
    public void Compile_TriggerPayloadSchemaVersionMismatch_ReturnsRuleDiagnosticAndNoPlan()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            triggerSchemas: DslTestSupport.CreateTriggerSchemas(schemaVersion: 2));

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_TRIGGER_PAYLOAD_SCHEMA_VERSION_NOT_FOUND" &&
                diagnostic.JsonPointer == "/triggers/0/schemaVersion");
    }

    [Fact]
    public void Compile_ActionRequiredParameterMissing_ReturnsRuleDiagnosticAndNoPlan()
    {
        ActionParameterSchemaRegistry schemas = DslTestSupport.CreateActionSchemas(
            new[]
            {
                new ActionParameterDefinition(DslTestSupport.ParameterDamageAmount, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(DslTestSupport.ParameterDamageSource, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition(DslTestSupport.ParameterPlot, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition("gsr.agriculture.input.extra", RuleValueType.Int64, true),
            });
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(actionSchemas: schemas);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_ACTION_BINDING_REQUIRED_MISSING" &&
                diagnostic.JsonPointer == "/actions/0/inputs");
    }

    [Fact]
    public void Compile_ActionInputTypeMismatch_ReturnsRuleDiagnosticAndNoPlan()
    {
        string inputs = DslTestSupport.DefaultInputsJson.Replace(
            "\"field\":\"gsr.combat.damage.amount-applied\",\"resultType\":\"Fixed64\"",
            "\"field\":\"gsr.combat.damage.amount-applied\",\"resultType\":\"Int64\"",
            StringComparison.Ordinal);
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(inputsJson: inputs)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_ACTION_BINDING_TYPE_MISMATCH" &&
                diagnostic.JsonPointer == "/actions/0/inputs/0");
    }

    [Fact]
    public void Compile_TriggerFieldNotQueryable_ReturnsRuleDiagnosticAndNoPlan()
    {
        const string condition =
            """{"op":"compare","left":{"op":"read_trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.internal","resultType":"Int64"},"comparison":"greater_than","right":{"op":"int64_constant","value":0}}""";
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(conditionJson: condition)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == "RULE_TRIGGER_FIELD_NOT_QUERYABLE" &&
                diagnostic.JsonPointer == "/condition/left");
    }

    [Fact]
    public void Compile_RequiredCapabilityNotGranted_ReturnsCapabilityDenied()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(policy: DslTestSupport.DeniedPolicy());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Null(result.DslPlanHash);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.CapabilityDenied &&
                diagnostic.JsonPointer == "/requiredCapabilities/0");
    }

    [Fact]
    public void Compile_UnknownRequiredCapability_ReturnsUnknownCapability()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            policy: DslTestSupport.UnknownCapabilityPolicy());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.UnknownCapability &&
                diagnostic.JsonPointer == "/requiredCapabilities/0");
    }

    [Fact]
    public void Compile_RequiredCapabilityNotRequestedByManifest_ReturnsCapabilityNotRequested()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest(
            requestedCapabilities: Array.Empty<string>());

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra)),
            manifest);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.CapabilityNotRequested &&
                diagnostic.JsonPointer == "/requiredCapabilities/0");
    }

    [Fact]
    public void Compile_SelfGrantedCapability_ReturnsUntrustedGrantAuthority()
    {
        ModHostCapabilityPolicy policy = DslTestSupport.CreatePolicy(
            new[] { DslTestSupport.Capability },
            new[] { new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.ModId) });
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(policy: policy);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.UntrustedGrantAuthority &&
                diagnostic.JsonPointer == "/requiredCapabilities/0");
    }

    [Fact]
    public void Compile_ConflictingCapabilityGrants_ReturnsConflictingCapabilityGrant()
    {
        ModHostCapabilityPolicy policy = DslTestSupport.CreatePolicy(
            new[] { DslTestSupport.Capability },
            new[]
            {
                new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.HostAuthority),
                new CapabilityGrant(DslTestSupport.Capability, false, DslTestSupport.HostAuthority),
            });
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(policy: policy);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.ConflictingCapabilityGrant &&
                diagnostic.JsonPointer == "/requiredCapabilities/0");
    }

    [Fact]
    public void Compile_ManifestTrustLevelL2_ReturnsUnsupportedTrustLevel()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest(trustLevel: ModTrustLevel.L2Sandbox);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.UnsupportedTrustLevel &&
                diagnostic.JsonPointer == "/manifest/trustLevel");
    }

    [Fact]
    public void Compile_ManifestTrustLevelL3_ReturnsTrustedAssemblyNotApproved()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest(trustLevel: ModTrustLevel.L3TrustedAssembly);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.TrustedAssemblyNotApproved &&
                diagnostic.JsonPointer == "/manifest/trustLevel");
    }

    [Fact]
    public void Compile_DocumentTrustLevelL2_ReturnsUnsupportedTrustLevel()
    {
        RuleDslParseResult parsed = DslTestSupport.Parse(DslTestSupport.CreateDocumentJson());
        RuleDslParseResult l2Result = new(
            parsed.Document! with { TrustLevel = ModTrustLevel.L2Sandbox },
            Array.Empty<RuleDiagnostic>());
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();

        RuleDslCompileResult result = compiler.Compile(l2Result, DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.UnsupportedTrustLevel &&
                diagnostic.JsonPointer == "/trustLevel");
    }

    [Fact]
    public void Compile_ManifestAndDocumentTrustLevelMismatch_ReturnsTrustLevelMismatch()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest(trustLevel: ModTrustLevel.L0Data);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            manifest);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.TrustLevelMismatch &&
                diagnostic.JsonPointer == "/trustLevel");
    }

    [Fact]
    public void Compile_L0DocumentAndManifest_Succeeds()
    {
        RuleDslParseResult parsed = DslTestSupport.Parse(DslTestSupport.CreateDocumentJson());
        RuleDslParseResult l0Result = new(
            parsed.Document! with { TrustLevel = ModTrustLevel.L0Data },
            Array.Empty<RuleDiagnostic>());
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();
        ModManifest manifest = DslTestSupport.CreateManifest(trustLevel: ModTrustLevel.L0Data);

        RuleDslCompileResult result = compiler.Compile(l0Result, manifest);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Plan);
        Assert.NotEmpty(result.DslPlanHash!);
    }

    [Fact]
    public void Compile_DslAndRuleDiagnostics_AreMergedInStableOrder()
    {
        DelegateRuleCompiler fake = new((_, _) => new RuleCompileResult(
            null,
            new[] { new RuleDiagnostic("RULE_TEST_ERROR", "Rule test error.", "/targets", true) }));
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            policy: DslTestSupport.DeniedPolicy(),
            ruleCompiler: fake);
        byte[] json = DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra));

        RuleDslCompileResult first = compiler.Compile(json, DslTestSupport.CreateManifest());
        RuleDslCompileResult second = compiler.Compile(json, DslTestSupport.CreateManifest());

        Assert.False(first.IsSuccess);
        Assert.Null(first.Plan);
        Assert.Equal(
            new[] { DslDiagnosticCodes.CapabilityDenied, "RULE_TEST_ERROR" },
            first.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal(first.Diagnostics, second.Diagnostics);
        Assert.Equal(2, fake.CompileCount);
    }

    [Fact]
    public void Compile_DslErrorAndCompilerPlan_ReturnsFailureWithoutPlan()
    {
        DelegateRuleCompiler fake = new((definition, _) => new RuleCompileResult(
            new CompiledRulePlan(
                definition,
                new HashSet<RuleDependencyKey>(),
                1,
                "sha256:" + new string('b', 64)),
            Array.Empty<RuleDiagnostic>()));
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(
            policy: DslTestSupport.DeniedPolicy(),
            ruleCompiler: fake);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson(extraRoot: RequiredCapabilityExtra)),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Null(result.DslPlanHash);
        Assert.NotNull(result.Definition);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == DslDiagnosticCodes.CapabilityDenied);
    }

    [Fact]
    public void Compile_CompilerReturnsNoPlanWithoutDiagnostic_ReturnsCompilerReturnedNoPlan()
    {
        DelegateRuleCompiler fake = new((_, _) => new RuleCompileResult(null, Array.Empty<RuleDiagnostic>()));
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(ruleCompiler: fake);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.CompilerReturnedNoPlan &&
                diagnostic.JsonPointer == "/");
    }

    [Fact]
    public void Compile_CompilerThrows_ReturnsCompilerFailedDiagnostic()
    {
        DelegateRuleCompiler fake = new((_, _) => throw new InvalidOperationException("boom"));
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler(ruleCompiler: fake);

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8(DslTestSupport.CreateDocumentJson()),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.CompilerFailed &&
                diagnostic.JsonPointer == "/");
    }

    [Fact]
    public void Compile_ParseFailure_ReturnsParseDiagnosticsWithoutDefinition()
    {
        RuleDslCompiler compiler = DslTestSupport.CreateCompiler();

        RuleDslCompileResult result = compiler.Compile(
            DslTestSupport.Utf8("""{"id":"rule-one"}"""),
            DslTestSupport.CreateManifest());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Definition);
        Assert.Null(result.Plan);
        Assert.Null(result.DslPlanHash);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Code == DslDiagnosticCodes.MissingRequiredField &&
                diagnostic.JsonPointer == "/namespace");
    }
}
