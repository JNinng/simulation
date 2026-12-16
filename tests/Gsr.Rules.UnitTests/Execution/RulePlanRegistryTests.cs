using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class RulePlanRegistryTests
{
    [Fact]
    public void Get_RegisteredDefinition_ReturnsTheRegisteredPlan()
    {
        RulePlanRegistry registry = new();
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        registry.Register(plan);

        Result<CompiledRulePlan> result = registry.Get(plan.Definition.Definition);

        Assert.Same(plan, result.Value);
    }

    [Fact]
    public void Get_UnregisteredDefinition_ReturnsNotFound()
    {
        RulePlanRegistry registry = new();

        Result<CompiledRulePlan> result = registry.Get(ExecutionTestData.DefaultDefinitionRef());

        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_RepeatedlyForSameDefinition_ReturnsTheRegisteredPlanEveryTime()
    {
        RulePlanRegistry registry = new();
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        registry.Register(plan);
        DefinitionRef reference = plan.Definition.Definition;

        Result<CompiledRulePlan>[] results = Enumerable.Range(0, 4)
            .Select(_ => registry.Get(reference))
            .ToArray();

        Assert.All(results, result => Assert.Same(plan, result.Value));
    }

    [Fact]
    public void Get_EqualReferenceBuiltFromDistinctStringObjects_ReturnsTheRegisteredPlan()
    {
        RulePlanRegistry registry = new();
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        registry.Register(plan);
        DefinitionRef registered = plan.Definition.Definition;
        DefinitionRef equalCopy = new(
            DefinitionId.Create(Copy(registered.Id.Namespace), Copy(registered.Id.Name)).Value,
            registered.Version,
            Copy(registered.ContentHash));

        Result<CompiledRulePlan> result = registry.Get(equalCopy);

        Assert.Same(plan, result.Value);
    }

    [Fact]
    public void Get_ReferenceReusingRegisteredStringsWithOtherName_ReturnsNotFound()
    {
        RulePlanRegistry registry = new();
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        registry.Register(plan);
        DefinitionRef registered = plan.Definition.Definition;
        DefinitionRef other = new(
            DefinitionId.Create(registered.Id.Namespace, "rule-other").Value,
            registered.Version,
            registered.ContentHash);

        Result<CompiledRulePlan> result = registry.Get(other);

        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_ManyRegisteredPlansExceedingIdentityCache_ReturnsEachPlanForItsOwnDefinition()
    {
        const int planCount = 64;
        RulePlanRegistry registry = new();
        List<(DefinitionRef Reference, CompiledRulePlan Plan)> plans = new();
        for (int index = 0; index < planCount; index++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"rule-plan-{index}");
            DefinitionRef reference = new(
                DefinitionId.Create("gsr.test", name).Value,
                new DefinitionVersion(1, 0, 0),
                ExecutionTestData.DefinitionHash);
            string planHash = string.Create(CultureInfo.InvariantCulture, $"sha256:plan-{index}");
            CompiledRulePlan plan = ExecutionTestData.Plan(
                ExecutionTestData.Definition(reference),
                planHash);
            Assert.True(registry.Register(plan).IsSuccess);
            plans.Add((reference, plan));
        }

        CompiledRulePlan[] resolved = plans.Select(entry => registry.Get(entry.Reference).Value).ToArray();

        Assert.Equal(plans.Select(entry => entry.Plan).ToArray(), resolved);
    }

    [Fact]
    public void Register_DifferentPlanForRegisteredDefinition_ReturnsDuplicateIdentity()
    {
        RulePlanRegistry registry = new();
        CompiledRulePlan first = ExecutionTestData.Plan(ExecutionTestData.Definition());
        CompiledRulePlan second = ExecutionTestData.Plan(ExecutionTestData.Definition(), "sha256:other-plan");
        registry.Register(first);

        Result<Unit> result = registry.Register(second);

        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    private static string Copy(string value)
    {
        return new string(value.ToCharArray());
    }
}
