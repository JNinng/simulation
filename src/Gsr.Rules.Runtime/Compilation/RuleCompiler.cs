using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Compilation;

/// <summary>
/// Deterministic rule compiler. Validates a declarative <see cref="RuleDefinition"/> against registered provider
/// sets and schema registries, checks closed AST types, dependencies, and budgets, and produces an immutable
/// <see cref="CompiledRulePlan"/> with a stable SHA-256 plan hash. Any validation error produces diagnostics and
/// no plan.
/// </summary>
public sealed class RuleCompiler : IRuleCompiler
{
    internal const string CompilerVersion = "1.0.0";

    public RuleCompileResult Compile(RuleDefinition definition, RuleCompileContext context)
    {
        RuleValidationOutcome outcome = RuleValidator.Validate(definition, context);
        if (outcome.Diagnostics.Count > 0)
        {
            RuleDiagnostic[] diagnostics = new RuleDiagnostic[outcome.Diagnostics.Count];
            for (int index = 0; index < outcome.Diagnostics.Count; index++)
            {
                diagnostics[index] = outcome.Diagnostics[index];
            }

            return new RuleCompileResult(null, Array.AsReadOnly(diagnostics));
        }

        string planHash = RulePlanHashBuilder.BuildPlanHash(
            definition,
            context,
            outcome.SortedDependencies,
            outcome.EstimatedCost,
            outcome.TriggerPayloadSchemas,
            outcome.ActionParameterSchemas);
        CompiledRulePlan plan = new(
            definition,
            outcome.Dependencies,
            outcome.EstimatedCost,
            planHash);
        return new RuleCompileResult(plan, Array.Empty<RuleDiagnostic>());
    }
}
