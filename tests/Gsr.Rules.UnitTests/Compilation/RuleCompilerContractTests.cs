using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Xunit;

namespace Gsr.Rules.UnitTests.Compilation;

public sealed class RuleCompilerContractTests
{
    [Fact]
    public void Compile_ValidDefinition_ReturnsSuccessWithNoDiagnostics()
    {
        RuleCompiler compiler = new();

        RuleCompileResult result = compiler.Compile(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.CreateContext());

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Plan);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Compile_ValidDefinition_ProducesExactDependenciesAndEstimatedCost()
    {
        RuleCompiler compiler = new();

        RuleCompileResult result = compiler.Compile(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.CreateContext());

        CompiledRulePlan plan = Assert.IsType<CompiledRulePlan>(result.Plan);
        Assert.Equal(21, plan.EstimatedCost);
        Assert.Equal(RuleCompilerTestData.ExpectedDependencies, plan.Dependencies.ToArray());
        Assert.Equal(RuleCompilerTestData.ExpectedDependencies.Length, plan.Dependencies.Count);
        Assert.Equal(RuleCompilerTestData.CreateDefinition(), plan.Definition);
    }

    [Fact]
    public void Compile_ValidDefinition_ProducesGoldenPlanHash()
    {
        RuleCompiler compiler = new();

        RuleCompileResult result = compiler.Compile(
            RuleCompilerTestData.CreateDefinition(),
            RuleCompilerTestData.CreateContext());

        CompiledRulePlan plan = Assert.IsType<CompiledRulePlan>(result.Plan);
        Assert.Equal(RuleCompilerTestData.GoldenPlanHash, plan.PlanHash);
    }

    [Fact]
    public void Compile_ValidDefinitionTwice_PlanHashIsStable()
    {
        RuleCompiler compiler = new();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        RuleCompileContext context = RuleCompilerTestData.CreateContext();

        RuleCompileResult first = compiler.Compile(definition, context);
        RuleCompileResult second = compiler.Compile(definition, context);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_SameContextSetsInDifferentInsertionOrder_PlanHashIsStable()
    {
        RuleCompiler compiler = new();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        RuleCompileContext firstContext = RuleCompilerTestData.CreateContext(
            registeredTriggers: new HashSet<TriggerKindId>
            {
                new(RuleCompilerTestData.TriggerKindValue),
                new("gsr.events.other"),
            },
            registeredActions: new HashSet<ActionKindId>
            {
                new(RuleCompilerTestData.ActionKindValue),
                new("gsr.other.action"),
            },
            registeredResolvers: new HashSet<TargetResolverId>
            {
                new(RuleCompilerTestData.ResolverId),
                new("gsr.other.resolver"),
            });
        RuleCompileContext secondContext = RuleCompilerTestData.CreateContext(
            registeredTriggers: new HashSet<TriggerKindId>
            {
                new("gsr.events.other"),
                new(RuleCompilerTestData.TriggerKindValue),
            },
            registeredActions: new HashSet<ActionKindId>
            {
                new("gsr.other.action"),
                new(RuleCompilerTestData.ActionKindValue),
            },
            registeredResolvers: new HashSet<TargetResolverId>
            {
                new("gsr.other.resolver"),
                new(RuleCompilerTestData.ResolverId),
            });

        RuleCompileResult first = compiler.Compile(definition, firstContext);
        RuleCompileResult second = compiler.Compile(definition, secondContext);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_DefinitionContentHashChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition baseline = RuleCompilerTestData.CreateDefinition();
        RuleDefinition changed = baseline with
        {
            Definition = baseline.Definition with { ContentHash = "sha256:changed-content" },
        };
        RuleCompileContext context = RuleCompilerTestData.CreateContext();

        RuleCompileResult first = compiler.Compile(baseline, context);
        RuleCompileResult second = compiler.Compile(changed, context);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_BudgetChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition baseline = RuleCompilerTestData.CreateDefinition();
        RuleDefinition changed = baseline with
        {
            Budget = baseline.Budget with { MaxInstructions = baseline.Budget.MaxInstructions + 1 },
        };
        RuleCompileContext context = RuleCompilerTestData.CreateContext();

        RuleCompileResult first = compiler.Compile(baseline, context);
        RuleCompileResult second = compiler.Compile(changed, context);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_ContextBudgetLimitChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();

        RuleCompileResult first = compiler.Compile(
            definition,
            RuleCompilerTestData.CreateContext(maximumInstructionBudget: 512));
        RuleCompileResult second = compiler.Compile(
            definition,
            RuleCompilerTestData.CreateContext(maximumInstructionBudget: 513));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_ProviderPayloadSchemaFieldsChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        TriggerPayloadSchemaDefinition baselineSchema = RuleCompilerTestData.CreateTriggerSchema();
        TriggerPayloadSchemaDefinition expandedSchema = new(
            baselineSchema.Schema,
            baselineSchema.SchemaVersion,
            baselineSchema.Fields.Append(
                new TriggerPayloadFieldDefinition("gsr.combat.damage.extra", RuleValueType.Int64, true)).ToArray());
        RuleCompileContext baselineContext = RuleCompilerTestData.CreateContext(
            triggerSchemas: new StaticTriggerPayloadSchemaRegistry(baselineSchema));
        RuleCompileContext expandedContext = RuleCompilerTestData.CreateContext(
            triggerSchemas: new StaticTriggerPayloadSchemaRegistry(expandedSchema));

        RuleCompileResult first = compiler.Compile(definition, baselineContext);
        RuleCompileResult second = compiler.Compile(definition, expandedContext);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_TriggerSchemaVersionChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition versionOne = RuleCompilerTestData.CreateDefinition();
        RuleDefinition versionTwo = RuleCompilerTestData.CreateDefinition(triggerSchemaVersion: 2);
        RuleCompileContext versionOneContext = RuleCompilerTestData.CreateContext(
            triggerSchemas: RuleCompilerTestData.CreateTriggerRegistry(1));
        RuleCompileContext versionTwoContext = RuleCompilerTestData.CreateContext(
            triggerSchemas: RuleCompilerTestData.CreateTriggerRegistry(1, 2));

        RuleCompileResult first = compiler.Compile(versionOne, versionOneContext);
        RuleCompileResult second = compiler.Compile(versionTwo, versionTwoContext);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_NullDefinition_ReturnsDiagnosticAndNoPlan()
    {
        RuleCompiler compiler = new();

        RuleCompileResult result = compiler.Compile(null!, RuleCompilerTestData.CreateContext());

        RuleCompilerAssertions.AssertSingleError(result, "RULE_DEFINITION_NULL", "/");
    }

    [Fact]
    public void Compile_NullContext_ReturnsDiagnosticAndNoPlan()
    {
        RuleCompiler compiler = new();

        RuleCompileResult result = compiler.Compile(RuleCompilerTestData.CreateDefinition(), null!);

        RuleCompilerAssertions.AssertSingleError(result, "RULE_CONTEXT_NULL", "/context");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Compile_DefinitionContentHashEmpty_ReturnsDiagnostic(string contentHash)
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        definition = definition with
        {
            Definition = definition.Definition with { ContentHash = contentHash },
        };

        RuleCompileResult result = new RuleCompiler().Compile(
            definition,
            RuleCompilerTestData.CreateContext());

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_DEFINITION_CONTENT_HASH_INVALID",
            "/definition/contentHash");
    }

    [Fact]
    public void Compile_DefinitionVersionNegative_ReturnsDiagnostic()
    {
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        definition = definition with
        {
            Definition = definition.Definition with
            {
                Version = new DefinitionVersion(-1, 0, 0),
            },
        };

        RuleCompileResult result = new RuleCompiler().Compile(
            definition,
            RuleCompilerTestData.CreateContext());

        RuleCompilerAssertions.AssertSingleError(
            result,
            "RULE_DEFINITION_VERSION_INVALID",
            "/definition/version");
    }

    [Fact]
    public void Compile_ProviderActionSchemaFieldsChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        ActionParameterSchemaDefinition baselineSchema = RuleCompilerTestData.CreateActionSchema();
        ActionParameterSchemaDefinition expandedSchema = new(
            baselineSchema.Kind,
            baselineSchema.Schema,
            baselineSchema.SchemaVersion,
            baselineSchema.Parameters.Append(
                new ActionParameterDefinition("gsr.agriculture.input.extra", RuleValueType.Int64, false)).ToArray());
        RuleCompileContext baselineContext = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(baselineSchema));
        RuleCompileContext expandedContext = RuleCompilerTestData.CreateContext(
            actionSchemas: new StaticActionParameterSchemaRegistry(expandedSchema));

        RuleCompileResult first = compiler.Compile(definition, baselineContext);
        RuleCompileResult second = compiler.Compile(definition, expandedContext);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_ActionSchemaVersionChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition baseline = RuleCompilerTestData.CreateDefinition();
        RuleDefinition changed = baseline with
        {
            Actions = new[]
            {
                baseline.Actions[0] with { SchemaVersion = 2 },
            },
        };
        RuleCompileContext baselineContext = RuleCompilerTestData.CreateContext();
        RuleCompileContext changedContext = RuleCompilerTestData.CreateContext(
            actionSchemas: RuleCompilerTestData.CreateActionRegistry(1, 2));

        RuleCompileResult first = compiler.Compile(baseline, baselineContext);
        RuleCompileResult second = compiler.Compile(changed, changedContext);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_TargetSchemaVersionChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition baseline = RuleCompilerTestData.CreateDefinition();
        RuleDefinition changed = baseline with
        {
            Targets = RuleCompilerTestData.CreateTargetPlan(schemaVersion: 2),
        };
        RuleCompileContext context = RuleCompilerTestData.CreateContext();

        RuleCompileResult first = compiler.Compile(baseline, context);
        RuleCompileResult second = compiler.Compile(changed, context);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }

    [Fact]
    public void Compile_RegisteredProviderSetsChanged_PlanHashChanges()
    {
        RuleCompiler compiler = new();
        RuleDefinition definition = RuleCompilerTestData.CreateDefinition();
        RuleCompileContext baselineContext = RuleCompilerTestData.CreateContext();
        RuleCompileContext expandedContext = RuleCompilerTestData.CreateContext(
            registeredTriggers: new HashSet<TriggerKindId>
            {
                new(RuleCompilerTestData.TriggerKindValue),
                new("gsr.events.other"),
            });

        RuleCompileResult first = compiler.Compile(definition, baselineContext);
        RuleCompileResult second = compiler.Compile(definition, expandedContext);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Plan!.PlanHash, second.Plan!.PlanHash);
    }
}

internal static class RuleCompilerAssertions
{
    public static RuleDiagnostic AssertSingleError(
        RuleCompileResult result,
        string expectedCode,
        string expectedPointer)
    {
        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.True(diagnostic.IsError);
        Assert.Equal(expectedCode, diagnostic.Code);
        Assert.Equal(expectedPointer, diagnostic.JsonPointer);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
        return diagnostic;
    }

    public static void AssertErrors(
        RuleCompileResult result,
        params (string Code, string Pointer)[] expected)
    {
        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(expected.Length, result.Diagnostics.Count);
        for (int index = 0; index < expected.Length; index++)
        {
            RuleDiagnostic diagnostic = result.Diagnostics[index];
            Assert.True(diagnostic.IsError);
            Assert.Equal(expected[index].Code, diagnostic.Code);
            Assert.Equal(expected[index].Pointer, diagnostic.JsonPointer);
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
        }
    }
}

internal sealed class StaticTriggerPayloadSchemaRegistry : ITriggerPayloadSchemaRegistry
{
    private readonly TriggerPayloadSchemaDefinition _schema;

    public StaticTriggerPayloadSchemaRegistry(TriggerPayloadSchemaDefinition schema)
    {
        _schema = schema;
    }

    public Result<TriggerPayloadSchemaDefinition> Get(SchemaId schema, int schemaVersion)
    {
        if (schema == _schema.Schema && schemaVersion == _schema.SchemaVersion)
        {
            return Result<TriggerPayloadSchemaDefinition>.Success(_schema);
        }

        return Result<TriggerPayloadSchemaDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Trigger payload schema is not registered."));
    }
}

internal sealed class StaticActionParameterSchemaRegistry : IActionParameterSchemaRegistry
{
    private readonly ActionParameterSchemaDefinition _schema;

    public StaticActionParameterSchemaRegistry(ActionParameterSchemaDefinition schema)
    {
        _schema = schema;
    }

    public Result<ActionParameterSchemaDefinition> Get(
        ActionKindId kind,
        SchemaId schema,
        int schemaVersion)
    {
        if (kind == _schema.Kind && schema == _schema.Schema && schemaVersion == _schema.SchemaVersion)
        {
            return Result<ActionParameterSchemaDefinition>.Success(_schema);
        }

        return Result<ActionParameterSchemaDefinition>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Action parameter schema is not registered."));
    }
}

internal static class RuleCompilerTestData
{
    public const string TriggerKindValue = "gsr.events.event-type";
    public const string TriggerSchemaId = "gsr.combat.damage-resolved";
    public const string ActionKindValue = "gsr.agriculture.add-soil-amendment";
    public const string ActionSchemaId = "gsr.agriculture.add-soil-amendment";
    public const string ResolverId = "gsr.spatial.plots-within-radius-of-event-subject";
    public const string TargetSchemaId = "gsr.spatial.query.plots";
    public const string DamageTypeField = "gsr.combat.damage.type";
    public const string DamageAmountField = "gsr.combat.damage.amount-applied";
    public const string DamageSourceField = "gsr.combat.damage.source";
    public const string DamageInternalField = "gsr.combat.damage.internal";
    public const string ParameterDamageAmount = "gsr.agriculture.input.damage-amount";
    public const string ParameterDamageSource = "gsr.agriculture.input.damage-source";
    public const string ParameterPlot = "gsr.agriculture.input.plot";
    public const string ParameterNote = "gsr.agriculture.input.note";
    public const string GoldenPlanHash = "sha256:9c67c18f466d34aecf46e20e2bbf29363e24b8ac80fdd3a426b2a3d225b81890";

    public static readonly WorldId World = new(0x11, 0x22);
    public static readonly TimeDomainId GameDomain = new("gsr.time.game");

    public static readonly RuleDependencyKey[] ExpectedDependencies =
    [
        new(
            RuleDependencyKind.Spatial,
            ResolverId + "/" + TargetSchemaId + "@1"),
        new(RuleDependencyKind.Event, TriggerSchemaId + "@1"),
        new(RuleDependencyKind.Event, TriggerSchemaId + "@1/" + DamageAmountField),
        new(RuleDependencyKind.Event, TriggerSchemaId + "@1/" + DamageSourceField),
        new(RuleDependencyKind.Event, TriggerSchemaId + "@1/" + DamageTypeField),
    ];

    public static StableId Stable(ulong seed) => new(seed, seed + 1);

    public static ObjectRef CreateObjectRef(ulong seed = 1)
    {
        return ObjectRef.Create(
            World,
            ObjectKindId.Create("gsr.test.entity").Value,
            Stable(seed)).Value;
    }

    public static DefinitionRef DefinitionReference()
    {
        return new DefinitionRef(
            DefinitionId.Create("gsr.test", "fire-fertilizes-soil").Value,
            new DefinitionVersion(1, 0, 0),
            "sha256:rule-fixture");
    }

    public static RuleExecutionBudget Budget(
        int maxInstructions = 96,
        int maxTargets = 12,
        int maxCommands = 12,
        int maxEvents = 24,
        ushort maxCausalDepth = 4,
        int maxActivationsPerWindow = 32)
    {
        return new RuleExecutionBudget(
            maxInstructions,
            maxTargets,
            maxCommands,
            maxEvents,
            maxCausalDepth,
            maxActivationsPerWindow);
    }

    public static RuleLifecyclePolicy Lifecycle()
    {
        return new RuleLifecyclePolicy(
            RuleLifecycleMode.Repeating,
            RuleRefreshPolicy.RefreshDuration,
            0,
            new TimeDuration(GameDomain, 100));
    }

    public static TriggerPlan CreateTriggerPlan(
        int schemaVersion = 1,
        string schemaId = TriggerSchemaId,
        string kindId = TriggerKindValue)
    {
        return new TriggerPlan(
            new TriggerKindId(kindId),
            new SchemaId(schemaId),
            schemaVersion,
            new byte[] { 7 });
    }

    public static TargetQueryPlan CreateTargetPlan(
        int maxTargets = 12,
        TargetBindingMode bindingMode = TargetBindingMode.SnapshotAtTrigger,
        string resolverId = ResolverId,
        string schemaId = TargetSchemaId,
        int schemaVersion = 1)
    {
        return new TargetQueryPlan(
            new TargetResolverId(resolverId),
            new SchemaId(schemaId),
            schemaVersion,
            new byte[] { 1, 2 },
            maxTargets,
            bindingMode);
    }

    public static ConditionNode CreateCondition(
        int triggerSchemaVersion = 1,
        string triggerSchemaId = TriggerSchemaId)
    {
        return new CompareNode(
            new TriggerPayloadFieldNode(
                new SchemaId(triggerSchemaId),
                triggerSchemaVersion,
                DamageTypeField,
                RuleValueType.EnumId),
            ComparisonOperator.Equal,
            new EnumIdConstantNode("gsr.damage-type", "fire"));
    }

    public static ActionNode CreateActionNode(
        int triggerSchemaVersion = 1,
        string triggerSchemaId = TriggerSchemaId,
        IReadOnlyList<ActionParameterBinding>? inputs = null)
    {
        return new ActionNode(
            new ActionKindId(ActionKindValue),
            new SchemaId(ActionSchemaId),
            1,
            new byte[] { 9 },
            inputs ?? CreateDefaultActionInputs(triggerSchemaVersion, triggerSchemaId));
    }

    public static ActionParameterBinding[] CreateDefaultActionInputs(
        int triggerSchemaVersion = 1,
        string triggerSchemaId = TriggerSchemaId)
    {
        return
        [
            new ActionParameterBinding(
                ParameterDamageAmount,
                new TriggerFieldActionValueBinding(
                    new SchemaId(triggerSchemaId),
                    triggerSchemaVersion,
                    DamageAmountField,
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                ParameterDamageSource,
                new TriggerFieldActionValueBinding(
                    new SchemaId(triggerSchemaId),
                    triggerSchemaVersion,
                    DamageSourceField,
                    RuleValueType.ObjectRef)),
            new ActionParameterBinding(ParameterPlot, new TargetObjectActionValueBinding()),
        ];
    }

    public static RuleDefinition CreateDefinition(
        int triggerSchemaVersion = 1,
        ConditionNode? condition = null,
        IReadOnlyList<ActionNode>? actions = null)
    {
        return new RuleDefinition(
            DefinitionReference(),
            RuleScopeKind.World,
            new[] { CreateTriggerPlan(triggerSchemaVersion) },
            condition ?? CreateCondition(triggerSchemaVersion),
            CreateTargetPlan(),
            actions ?? new[] { CreateActionNode(triggerSchemaVersion) },
            TargetBindingMode.SnapshotAtTrigger,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            Lifecycle(),
            RuleConflictPolicy.StablePriorityWinner,
            10,
            "gsr.test.group",
            Budget());
    }

    public static TriggerPayloadSchemaDefinition CreateTriggerSchema(
        int schemaVersion = 1,
        string schemaId = TriggerSchemaId,
        IReadOnlyList<TriggerPayloadFieldDefinition>? fields = null)
    {
        return new TriggerPayloadSchemaDefinition(
            new SchemaId(schemaId),
            schemaVersion,
            fields ?? new[]
            {
                new TriggerPayloadFieldDefinition(DamageTypeField, RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition(DamageAmountField, RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(DamageSourceField, RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition(DamageInternalField, RuleValueType.Boolean, false),
            });
    }

    public static ActionParameterSchemaDefinition CreateActionSchema(
        int schemaVersion = 1,
        string schemaId = ActionSchemaId,
        IReadOnlyList<ActionParameterDefinition>? parameters = null)
    {
        return new ActionParameterSchemaDefinition(
            new ActionKindId(ActionKindValue),
            new SchemaId(schemaId),
            schemaVersion,
            parameters ?? new[]
            {
                new ActionParameterDefinition(ParameterDamageAmount, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(ParameterDamageSource, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition(ParameterPlot, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition(ParameterNote, RuleValueType.StringId, false),
            });
    }

    public static TriggerPayloadSchemaRegistry CreateTriggerRegistry(params int[] versions)
    {
        TriggerPayloadSchemaRegistry registry = new();
        if (versions.Length == 0)
        {
            Assert.True(registry.Register(CreateTriggerSchema()).IsSuccess);
            return registry;
        }

        foreach (int version in versions)
        {
            Assert.True(registry.Register(CreateTriggerSchema(version)).IsSuccess);
        }

        return registry;
    }

    public static ActionParameterSchemaRegistry CreateActionRegistry(params int[] versions)
    {
        ActionParameterSchemaRegistry registry = new();
        if (versions.Length == 0)
        {
            Assert.True(registry.Register(CreateActionSchema()).IsSuccess);
            return registry;
        }

        foreach (int version in versions)
        {
            Assert.True(registry.Register(CreateActionSchema(version)).IsSuccess);
        }

        return registry;
    }

    public static RuleCompileContext CreateContext(
        IReadOnlySet<TriggerKindId>? registeredTriggers = null,
        IReadOnlySet<ActionKindId>? registeredActions = null,
        IReadOnlySet<TargetResolverId>? registeredResolvers = null,
        ITriggerPayloadSchemaRegistry? triggerSchemas = null,
        IActionParameterSchemaRegistry? actionSchemas = null,
        int maximumInstructionBudget = 512,
        int maximumTargetBudget = 64)
    {
        return new RuleCompileContext(
            registeredTriggers ?? new HashSet<TriggerKindId> { new(TriggerKindValue) },
            registeredActions ?? new HashSet<ActionKindId> { new(ActionKindValue) },
            registeredResolvers ?? new HashSet<TargetResolverId> { new(ResolverId) },
            triggerSchemas ?? CreateTriggerRegistry(),
            actionSchemas ?? CreateActionRegistry(),
            maximumInstructionBudget,
            maximumTargetBudget);
    }
}
