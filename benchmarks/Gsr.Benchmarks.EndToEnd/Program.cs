using System.Globalization;
using Gsr.Benchmarks.EndToEnd;
using Gsr.Benchmarks.Harness;

return Run(args);

static int Run(string[] args)
{
    if (!CliParser.TryParse(args, out CliOptions options, out string parseError))
    {
        Console.Error.WriteLine("Error: " + parseError);
        PrintHelp();
        return 2;
    }

    if (options.ShowHelp)
    {
        PrintHelp();
        return 0;
    }

    if (options.Aggregate)
    {
        return RunAggregate(options);
    }

    if (!CliParser.IsSupportedProfile(options.Profile))
    {
        Console.Error.WriteLine("Error: unsupported profile '" + options.Profile + "'.");
        PrintHelp();
        return 2;
    }

    if (options.Verify)
    {
        return RunVerify(options);
    }

    string outputPath = options.Output ??
        (options.Profile == "soak"
            ? Path.Combine("benchmarks", "reports", "longrun.json")
            : BenchEnvironment.DefaultOutputPath("endtoend", options.Profile));
    BenchmarkContext context = BenchEnvironment.CreateContext("endtoend-scenarios-v1", options);
    List<BenchmarkScenarioReport> reports = new();

    if (options.Profile == "soak")
    {
        if (options.Scenario == "all" ||
            BenchEnvironment.MatchesScenario(options.Scenario, LongRunBenchmark.BenchmarkId, LongRunBenchmark.ShortName))
        {
            long ticks = options.Ticks ?? EndToEndProfiles.DefaultSoakTicks;
            reports.Add(LongRunBenchmark.Run(context, options.Seed, ticks));
        }
    }
    else
    {
        if (BenchEnvironment.MatchesScenario(options.Scenario, E2EBenchmark.BenchmarkId, E2EBenchmark.ShortName))
        {
            EndToEndProfile profile = EndToEndProfiles.Resolve(options.Profile);
            int warmup = options.Warmup ?? profile.DefaultWarmup;
            int measure = options.Measure ?? profile.DefaultMeasure;
            reports.Add(E2EBenchmark.Run(context, profile, options.Seed, warmup, measure));
        }

        if (BenchEnvironment.MatchesScenario(options.Scenario, LongRunBenchmark.BenchmarkId, LongRunBenchmark.ShortName) &&
            options.Scenario != "all")
        {
            long ticks = options.Ticks ?? EndToEndProfiles.DefaultSoakTicks;
            reports.Add(LongRunBenchmark.Run(context, options.Seed, ticks));
        }
    }

    if (reports.Count == 0)
    {
        Console.Error.WriteLine("Error: no EndToEnd scenario matched '" + options.Scenario + "'.");
        PrintHelp();
        return 2;
    }

    BenchmarkScenarioReport[] scenarioArray = reports.ToArray();
    int exitCode = ProfileBudget.ExitCodeFor(scenarioArray);
    BenchmarkSuiteReport suite = BenchEnvironment.BuildSuite(context, scenarioArray, exitCode);
    BenchmarkSuiteReport written = ReportWriter.FinalizeBaselineAndWrite(suite, options, outputPath);
    Console.WriteLine("EndToEnd benchmark suite written to " + Path.GetFullPath(outputPath));
    PrintSummary(written.Scenarios);
    return written.ExitCode;
}

static int RunVerify(CliOptions options)
{
    BenchmarkContext context = BenchEnvironment.CreateContext("endtoend-scenarios-v1", options);
    string[] scenarioIds = [E2EBenchmark.BenchmarkId, LongRunBenchmark.BenchmarkId];
    BenchmarkScenarioReport verifyReport = SelfVerify.Verify(context, "endtoend", scenarioIds);
    BenchmarkSuiteReport suite = BenchEnvironment.BuildSuite(
        context,
        [verifyReport],
        string.Equals(verifyReport.Status, "VERIFY_OK", StringComparison.Ordinal) ? 0 : 1);
    string outputPath = options.Output ?? Path.Combine("benchmarks", "reports", "verify-endtoend.json");
    ReportWriter.WriteJsonFile(outputPath, suite);
    if (!options.NoMarkdown)
    {
        ReportWriter.WriteTextFile(ReportWriter.ResolveMarkdownPath(options, outputPath), ReportWriter.RenderMarkdown(suite));
    }

    Console.WriteLine("EndToEnd verify status: " + verifyReport.Status);
    if (verifyReport.Notes.Length > 0)
    {
        Console.WriteLine(verifyReport.Notes[0]);
    }

    return suite.ExitCode;
}

static int RunAggregate(CliOptions options)
{
    if (options.AggregateInputs.Length == 0)
    {
        Console.Error.WriteLine("Error: --aggregate requires at least one input report path (comma-separated).");
        return 2;
    }

    BenchmarkSuiteReport merged = ReportAggregator.Aggregate(options.AggregateInputs, "Gsr.Benchmarks.Aggregate");
    string outputPath = options.Output ?? Path.Combine("benchmarks", "reports", "summary.json");
    ReportWriter.WriteJsonFile(outputPath, merged);
    if (!options.NoMarkdown)
    {
        ReportWriter.WriteTextFile(ReportWriter.ResolveMarkdownPath(options, outputPath), ReportWriter.RenderMarkdown(merged));
    }

    Console.WriteLine("Aggregate benchmark report written to " + Path.GetFullPath(outputPath));
    PrintSummary(merged.Scenarios);
    return merged.ExitCode;
}

static void PrintSummary(BenchmarkScenarioReport[] scenarios)
{
    for (int index = 0; index < scenarios.Length; index++)
    {
        BenchmarkScenarioReport scenario = scenarios[index];
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{scenario.BenchmarkId} [{scenario.Profile}] status={scenario.Status} budget={scenario.Budget.StatusText} " +
            $"P50={scenario.Latency.P50Ms:F3}ms P95={scenario.Latency.P95Ms:F3}ms P99={scenario.Latency.P99Ms:F3}ms " +
            $"max={scenario.Latency.MaxMs:F3}ms dataset={scenario.DatasetHash}"));
    }
}

static void PrintHelp()
{
    Console.WriteLine("Gsr.Benchmarks.EndToEnd");
    Console.WriteLine("Usage: dotnet run --project benchmarks/Gsr.Benchmarks.EndToEnd -c Release -- [options]");
    Console.WriteLine();
    Console.WriteLine("Scenarios:");
    Console.WriteLine("  BENCH-E2E-001     (e2e)     scaled Fire-to-Fertility combat->rule->agriculture->season->crop chain");
    Console.WriteLine("  BENCH-LONGRUN-001 (lonrun)  long-running soak (default 1,000,000 ticks with --profile soak)");
    Console.WriteLine();
    Console.WriteLine("Options:");
    Console.WriteLine("  --profile <smoke|p0|p1|p2|soak>  Profile (default p0; soak selects BENCH-LONGRUN-001)");
    Console.WriteLine("  --scenario <id|name|all>          Scenario filter (default e2e, or lonrun for soak)");
    Console.WriteLine("  --ticks <n>                       Soak tick count override (soak default 1000000)");
    Console.WriteLine("  --seed <u64|0xhex>                Fixed dataset seed (default 0x5eed)");
    Console.WriteLine("  --warmup <n>                      E2E warmup iterations override");
    Console.WriteLine("  --measure <n>                     E2E measurement iterations override");
    Console.WriteLine("  --output <path>                   JSON report output path");
    Console.WriteLine("  --markdown-output <path>          Markdown report output path");
    Console.WriteLine("  --baseline <path>                 Baseline JSON path for comparison");
    Console.WriteLine("  --update-baseline                 Overwrite existing baseline with this run");
    Console.WriteLine("  --no-markdown                     Skip Markdown report output");
    Console.WriteLine("  --verify                          Run harness self-checks (does not measure performance)");
    Console.WriteLine("  --aggregate <paths>               Merge comma-separated suite JSON reports into one summary");
    Console.WriteLine("  --help                            Show this help");
    Console.WriteLine();
    Console.WriteLine("Examples:");
    Console.WriteLine("  dotnet run --project benchmarks/Gsr.Benchmarks.EndToEnd -c Release -- --profile p0 --output benchmarks/reports/p0-e2e.json");
    Console.WriteLine("  dotnet run --project benchmarks/Gsr.Benchmarks.EndToEnd -c Release -- --profile soak --ticks 10000 --output benchmarks/reports/longrun-smoke.json");
}
