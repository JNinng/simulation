using System.Globalization;

namespace Gsr.Benchmarks.Harness;

/// <summary>Quick harness self-checks used by --verify; never reports a performance budget pass.</summary>
public static class SelfVerify
{
    public static BenchmarkScenarioReport Verify(
        BenchmarkContext context,
        string projectName,
        string[] scenarioIds)
    {
        Fault[] faults =
        [
            new Fault("dataset-hash-repeatability", CheckHashRepeatability()),
            new Fault("deterministic-random-repeatability", CheckRandomRepeatability()),
            new Fault("report-json-roundtrip", CheckReportRoundTrip(context)),
            new Fault("budget-classifier", CheckBudgetClassifier()),
            new Fault("profile-parser", CheckProfileParser()),
        ];

        Fault[] failures = faults.Where(static fault => fault.Message is not null).ToArray();
        string status = failures.Length == 0 ? "VERIFY_OK" : "VERIFY_FAILED";
        string[] notes = failures.Length == 0
            ? ["Harness self-verification passed; this run does not measure target performance."]
            : failures.Select(static fault => fault.Name + ": " + fault.Message).ToArray();
        DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-VERIFY-V1");
        hashBuilder.AddString(projectName);
        for (int index = 0; index < scenarioIds.Length; index++)
        {
            hashBuilder.AddString(scenarioIds[index]);
        }

        string datasetHash = hashBuilder.Finish();
        BudgetInfo budget = new()
        {
            Status = BudgetStatus.NotRun,
            StatusText = BudgetStatus.NotRun.ToReportText(),
            Reason = "verify mode performs harness self-checks only and does not measure performance.",
            Bottleneck = string.Empty,
            OptimizationSuggestions = [],
        };
        return BenchEnvironment.BuildReport(
            context,
            "BENCH-VERIFY-" + projectName.ToUpperInvariant(),
            "Harness self-verification for " + projectName,
            context.Options.Seed,
            datasetHash,
            0,
            0,
            0,
            new LatencyStats(),
            [],
            new ScenarioMetrics(),
            new GcMetrics(),
            budget,
            notes,
            ["Verify mode does not validate P0/P1/P2 budgets."],
            status);
    }

    private static string? CheckHashRepeatability()
    {
        string first = BuildSampleHash();
        string second = BuildSampleHash();
        return string.Equals(first, second, StringComparison.Ordinal)
            ? null
            : "repeated dataset hashes differed.";
    }

    private static string BuildSampleHash()
    {
        using DatasetHashBuilder builder = new();
        builder.AddString("GSR-BENCH-VERIFY-SAMPLE");
        builder.AddInt32(7);
        builder.AddInt64(123456789L);
        builder.AddUInt64(0xDEADBEEFUL);
        builder.AddString("sample");
        builder.AddBytes([1, 2, 3, 4]);
        return builder.Finish();
    }

    private static string? CheckRandomRepeatability()
    {
        DeterministicRandom first = new(0x1234UL);
        DeterministicRandom second = new(0x1234UL);
        for (int index = 0; index < 32; index++)
        {
            if (first.NextUInt64() != second.NextUInt64())
            {
                return "identical seeds produced different streams.";
            }
        }

        return null;
    }

    private static string? CheckReportRoundTrip(BenchmarkContext context)
    {
        BenchmarkScenarioReport report = BenchEnvironment.BuildReport(
            context,
            "BENCH-VERIFY-ROUNDTRIP",
            "Report serialization round trip",
            context.Options.Seed,
            "sha256:roundtrip",
            1,
            0,
            1,
            new LatencyStats { P50Ms = 1, P95Ms = 2, P99Ms = 3, MaxMs = 4, MinMs = 1, MeanMs = 1.5, SampleCount = 1 },
            [new StageMetric { Stage = "verify", Latency = new LatencyStats(), Count = 1 }],
            new ScenarioMetrics { EntityCount = 1 },
            new GcMetrics { Gen0Collections = 0 },
            new BudgetInfo { Status = BudgetStatus.NotRun, StatusText = "NOT_RUN", Reason = "verify" },
            ["note"],
            ["limitation"]);
        BenchmarkSuiteReport suite = BenchEnvironment.BuildSuite(context, [report], 0);
        string json = ReportWriter.SerializeSuite(suite);
        BenchmarkSuiteReport decoded = ReportWriter.DeserializeSuite(json);
        if (decoded.Scenarios.Length != 1 ||
            !string.Equals(decoded.Scenarios[0].BenchmarkId, report.BenchmarkId, StringComparison.Ordinal) ||
            decoded.Scenarios[0].Latency.P95Ms != report.Latency.P95Ms)
        {
            return "decoded report did not match the original model.";
        }

        return null;
    }

    private static string? CheckBudgetClassifier()
    {
        BudgetInfo p0Pass = ProfileBudget.EvaluateLatency(
            "p0",
            new LatencyStats { P50Ms = 1, P95Ms = 10, P99Ms = 12, MaxMs = 15, SampleCount = 1 },
            string.Empty,
            []);
        if (p0Pass.Status != BudgetStatus.Pass)
        {
            return "synthetic P0 within-budget sample was not classified PASS.";
        }

        BudgetInfo p0Fail = ProfileBudget.EvaluateLatency(
            "p0",
            new LatencyStats { P50Ms = 10, P95Ms = 20, P99Ms = 25, MaxMs = 30, SampleCount = 1 },
            string.Empty,
            []);
        if (p0Fail.Status != BudgetStatus.Fail)
        {
            return "synthetic P0 over-budget sample was not classified FAIL.";
        }

        BudgetInfo smoke = ProfileBudget.EvaluateLatency("smoke", new LatencyStats { SampleCount = 1 }, string.Empty, []);
        if (smoke.Status != BudgetStatus.NotRun)
        {
            return "smoke profile must be classified NOT_RUN.";
        }

        return null;
    }

    private static string? CheckProfileParser()
    {
        string[] profiles = ["smoke", "p0", "p1", "p2", "soak"];
        for (int index = 0; index < profiles.Length; index++)
        {
            if (!CliParser.IsSupportedProfile(profiles[index]))
            {
                return "supported profile was rejected: " + profiles[index];
            }
        }

        if (!CliParser.TryParse(["--profile", "p0", "--seed", "0x10", "--measure", "3"], out CliOptions parsed, out string error))
        {
            return "valid argument sample failed to parse: " + error;
        }

        if (parsed.Seed != 0x10UL || parsed.Measure != 3 || parsed.Profile != "p0")
        {
            return "parsed options did not retain requested values.";
        }

        if (CliParser.TryParse(["--unknown"], out _, out _))
        {
            return "unknown argument was accepted.";
        }

        return null;
    }

    private static string FormatDouble(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private sealed record Fault(string Name, string? Message);
}
