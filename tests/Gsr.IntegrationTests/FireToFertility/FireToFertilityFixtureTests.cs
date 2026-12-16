using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Combat.Contracts;
using Gsr.Mods.Contracts;
using Gsr.Mods.Dsl;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Xunit;

namespace Gsr.IntegrationTests.FireToFertility;

public sealed class FireToFertilityFixtureTests
{
    [Fact]
    public void Fixture_ParseCompileAndValidateModPackage_ProducesExpectedDefinitionAndPlan()
    {
        byte[] ruleJson = FireToFertilityTestFixture.LoadRuleJson();

        CompiledFixture first = FireToFertilityTestFixture.Compile(ruleJson);
        CompiledFixture second = FireToFertilityTestFixture.Compile(ruleJson);

        Assert.Equal("sample.firetofertility", first.Definition.Definition.Id.Namespace);
        Assert.Equal("fire-fertilizes-soil", first.Definition.Definition.Id.Name);
        Assert.Equal(new DefinitionVersion(1, 0, 0), first.Definition.Definition.Version);
        Assert.Equal(RuleScopeKind.World, first.Definition.ScopePolicy);
        Assert.Equal(new RuleExecutionBudget(96, 12, 12, 24, 4, 32), first.Definition.Budget);
        Assert.Equal(new RuleLifecyclePolicy(
            RuleLifecycleMode.Repeating,
            RuleRefreshPolicy.KeepExisting,
            0,
            null), first.Definition.Lifecycle);
        Assert.Equal(new TargetResolverId(FireToFertilityTestFixture.ResolverIdValue), first.Definition.Targets.Resolver);
        Assert.Equal(new SchemaId(FireToFertilityTestFixture.TargetSchemaValue), first.Definition.Targets.Schema);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, first.Definition.TargetBinding);
        Assert.Equal(12, first.Definition.Targets.MaxTargets);
        Assert.Equal("""{"radiusQuantized":3000}""", Encoding.UTF8.GetString(first.Definition.Targets.Parameters.Span));
        LogicalNode condition = Assert.IsType<LogicalNode>(first.Definition.Condition);
        Assert.Equal(ConditionOp.And, condition.Op);
        Assert.Equal(2, condition.Children.Count);
        CompareNode typeCompare = Assert.IsType<CompareNode>(condition.Children[0]);
        Assert.Equal(ComparisonOperator.Equal, typeCompare.Operator);
        Assert.Equal(
            new EnumIdConstantNode("gsr.damage-type", "fire"),
            Assert.IsType<EnumIdConstantNode>(typeCompare.Right));
        CompareNode amountCompare = Assert.IsType<CompareNode>(condition.Children[1]);
        Assert.Equal(ComparisonOperator.GreaterThan, amountCompare.Operator);
        Assert.Equal(0, Assert.IsType<Fixed64ConstantNode>(amountCompare.Right).Value.Raw);

        ActionNode action = Assert.Single(first.Definition.Actions);
        Assert.Equal(new ActionKindId(FireToFertilityTestFixture.ActionKindValue), action.Kind);
        Assert.Equal(new SchemaId(FireToFertilityTestFixture.ActionSchemaValue), action.Schema);
        Assert.Equal(FireToFertilityTestFixture.ActionSchemaVersion, action.SchemaVersion);
        Assert.Equal(
            """{"amountPerAppliedDamage":0.025,"maximumPerPlot":2.0}""",
            Encoding.UTF8.GetString(action.Parameters.Span));
        Assert.Equal(3, action.Inputs.Count);
        Assert.Equal(
            [
                FireToFertilityTestFixture.DamageAmountInput,
                FireToFertilityTestFixture.DamageSourceInput,
                FireToFertilityTestFixture.PlotInput,
            ],
            action.Inputs.Select(static input => input.NamespacedParameterId).ToArray());

        TriggerPlan trigger = Assert.Single(first.Definition.Triggers);
        Assert.Equal(new TriggerKindId(FireToFertilityTestFixture.TriggerKindValue), trigger.Kind);
        Assert.Equal(new SchemaId(FireToFertilityTestFixture.TriggerSchemaValue), trigger.Schema);
        Assert.Equal(CombatEventSchemas.DamageResolvedVersion, trigger.SchemaVersion);

        Assert.Equal(first.Plan.PlanHash, second.Plan.PlanHash);
        Assert.Equal(first.Manifest.ContentHash, second.Manifest.ContentHash);
        Assert.StartsWith("sha256:", first.Plan.PlanHash, StringComparison.Ordinal);
        Assert.StartsWith("sha256:", first.Manifest.ContentHash, StringComparison.Ordinal);
        Assert.NotNull(first.ParseResult.Document);
        Assert.True(first.ParseResult.IsSuccess);
        Assert.Single(first.Package.Contents);
        ModValidationResult validation = ModPackageValidator.ValidatePackage(
            first.Package,
            new ModSemanticVersion(1, 0, 0),
            FireToFertilityTestFixture.CreateHostPolicy());
        Assert.True(validation.IsValid);
        Assert.Empty(validation.Diagnostics);
    }

    [Fact]
    public void Fixture_TempDirectoryCopy_ParsesAndCompilesAndCleansUp()
    {
        string directory = Path.Combine(Path.GetTempPath(), "gsr-integration-fire-to-fertility-tests");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "fire-to-fertility.json");
            File.WriteAllBytes(path, FireToFertilityTestFixture.LoadRuleJson());
            byte[] copied = File.ReadAllBytes(path);

            RuleDslParseResult parsed = new RuleDslParser().Parse(copied);
            CompiledFixture compiled = FireToFertilityTestFixture.Compile(copied);

            Assert.True(parsed.IsSuccess, parsed.Diagnostics.FirstOrDefault()?.Message);
            Assert.True(compiled.ParseResult.IsSuccess);
            Assert.NotNull(compiled.Plan);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void Compile_MissingRequiredCapability_RejectedWithoutPlan()
    {
        const string original =
            "\"requiredCapabilities\": [\n    \"action.gsr.agriculture.add-soil-amendment\"\n  ]";
        const string replacement =
            "\"requiredCapabilities\": [\n    \"action.unknown.capability\"\n  ]";
        byte[] originalJson = FireToFertilityTestFixture.LoadRuleJson();
        CompiledFixture baseline = FireToFertilityTestFixture.Compile(originalJson);
        string mutatedText = FireToFertilityTestFixture.ReplaceActionParameter(
            FireToFertilityTestFixture.LoadRuleText(),
            original,
            replacement);
        RuleDslParseResult parsed = new RuleDslParser().Parse(Encoding.UTF8.GetBytes(mutatedText));
        RuleDslCompiler compiler = new(
            new RuleCompiler(),
            FireToFertilityTestFixture.CreateTriggerSchemas(),
            FireToFertilityTestFixture.CreateActionSchemas(),
            [new TriggerKindId(FireToFertilityTestFixture.TriggerKindValue)],
            [new ActionKindId(FireToFertilityTestFixture.ActionKindValue)],
            [new TargetResolverId(FireToFertilityTestFixture.ResolverIdValue)],
            FireToFertilityTestFixture.CreateHostPolicy(),
            256,
            32);

        RuleDslCompileResult result = compiler.Compile(parsed, baseline.Manifest);

        Assert.True(parsed.IsSuccess);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.IsError &&
                string.Equals(diagnostic.Code, "DSL_CAPABILITY_NOT_REQUESTED", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_UnknownRootField_RejectedByRestrictedParser()
    {
        string mutated = FireToFertilityTestFixture.ReplaceActionParameter(
            FireToFertilityTestFixture.LoadRuleText(),
            "\"priority\": 10,",
            "\"priority\": 10,\n  \"unexpected\": true,");

        RuleDslParseResult parsed = new RuleDslParser().Parse(Encoding.UTF8.GetBytes(mutated));

        Assert.False(parsed.IsSuccess);
        Assert.Contains(
            parsed.Diagnostics,
            diagnostic => string.Equals(diagnostic.Code, "DSL_UNKNOWN_FIELD", StringComparison.Ordinal));
    }

    [Fact]
    public void Compile_ModifiedActionParameter_ChangesPlanHashParametersAndModContentHash()
    {
        byte[] baselineJson = FireToFertilityTestFixture.LoadRuleJson();
        CompiledFixture baseline = FireToFertilityTestFixture.Compile(baselineJson);
        string mutatedText = FireToFertilityTestFixture.ReplaceActionParameter(
            FireToFertilityTestFixture.LoadRuleText(),
            "\"amountPerAppliedDamage\": 0.025",
            "\"amountPerAppliedDamage\": 0.05");
        byte[] mutatedJson = Encoding.UTF8.GetBytes(mutatedText);

        CompiledFixture mutated = FireToFertilityTestFixture.Compile(mutatedJson);

        Assert.NotEqual(baseline.Plan.PlanHash, mutated.Plan.PlanHash);
        Assert.NotEqual(baseline.Manifest.ContentHash, mutated.Manifest.ContentHash);
        ActionNode action = Assert.Single(mutated.Definition.Actions);
        Assert.Equal(
            """{"amountPerAppliedDamage":0.05,"maximumPerPlot":2.0}""",
            Encoding.UTF8.GetString(action.Parameters.Span));
    }
}
