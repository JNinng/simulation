using System.Globalization;

namespace Gsr.Benchmarks.Harness;

/// <summary>Profile budget helpers shared by all benchmark projects.</summary>
public static class ProfileBudget
{
    public const double P0TickP95Ms = 16.7;
    public const double P1TickP95Ms = 50.0;
    public const double P1TickP99Ms = 75.0;
    public const double P2TickP95Ms = 100.0;

    public static BudgetInfo EvaluateLatency(
        string profile,
        LatencyStats latency,
        string bottleneck,
        string[] suggestions)
    {
        if (profile == "smoke")
        {
            return NotRun(
                "smoke profile validates the harness and does not assert target budgets.",
                bottleneck,
                suggestions);
        }

        if (latency.SampleCount == 0)
        {
            return NotRun(
                "no latency samples were measured.",
                bottleneck,
                suggestions);
        }

        if (profile == "p0")
        {
            bool pass = latency.P95Ms < P0TickP95Ms;
            return Result(
                pass,
                P0TickP95Ms,
                0,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"P0 60Hz budget requires P95 < {P0TickP95Ms:F1} ms; measured P95={latency.P95Ms:F3} ms, P99={latency.P99Ms:F3} ms."),
                bottleneck,
                suggestions);
        }

        if (profile == "p1")
        {
            bool pass = latency.P95Ms < P1TickP95Ms && latency.P99Ms < P1TickP99Ms;
            return Result(
                pass,
                P1TickP95Ms,
                P1TickP99Ms,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"P1 20Hz budget requires P95 < {P1TickP95Ms:F1} ms and P99 < {P1TickP99Ms:F1} ms; measured P95={latency.P95Ms:F3} ms, P99={latency.P99Ms:F3} ms."),
                bottleneck,
                suggestions);
        }

        if (profile == "p2")
        {
            bool pass = latency.P95Ms < P2TickP95Ms;
            return Result(
                pass,
                P2TickP95Ms,
                0,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"P2 5-10Hz budget requires P95 < {P2TickP95Ms:F1} ms; measured P95={latency.P95Ms:F3} ms, P99={latency.P99Ms:F3} ms, max={latency.MaxMs:F3} ms."),
                bottleneck,
                suggestions);
        }

        return NotRun(
            "profile does not use the shared tick latency budget.",
            bottleneck,
            suggestions);
    }

    public static BudgetInfo Result(
        bool pass,
        double budgetMs,
        double budgetP99Ms,
        string reason,
        string bottleneck,
        string[] suggestions)
    {
        BudgetStatus status = pass ? BudgetStatus.Pass : BudgetStatus.Fail;
        return new BudgetInfo
        {
            Status = status,
            StatusText = status.ToReportText(),
            BudgetMs = budgetMs,
            BudgetP99Ms = budgetP99Ms,
            Reason = reason,
            Bottleneck = bottleneck,
            OptimizationSuggestions = suggestions,
        };
    }

    public static BudgetInfo NotRun(string reason, string bottleneck, string[] suggestions)
    {
        return new BudgetInfo
        {
            Status = BudgetStatus.NotRun,
            StatusText = BudgetStatus.NotRun.ToReportText(),
            Reason = reason,
            Bottleneck = bottleneck,
            OptimizationSuggestions = suggestions,
        };
    }

    public static int ExitCodeFor(BenchmarkScenarioReport[] scenarios)
    {
        for (int index = 0; index < scenarios.Length; index++)
        {
            BenchmarkScenarioReport scenario = scenarios[index];
            if (string.Equals(scenario.Status, "VERIFY_FAILED", StringComparison.Ordinal) ||
                string.Equals(scenario.Status, "FAILED", StringComparison.Ordinal) ||
                scenario.Budget.Status == BudgetStatus.Fail)
            {
                return 1;
            }
        }

        return 0;
    }
}
