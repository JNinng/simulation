using System.Globalization;
using Gsr.Benchmarks.Core;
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

    if (options.Profile == "soak")
    {
        Console.Error.WriteLine(
            "Error: profile 'soak' belongs to Gsr.Benchmarks.EndToEnd (BENCH-LONGRUN-001); Core supports smoke/p0/p1/p2.");
        return 2;
    }

    if (options.Verify)
    {
        return RunVerify(options);
    }

    CoreProfile profile = CoreProfiles.Resolve(options.Profile);
    int warmup = CoreProfiles.ResolveWarmup(profile, options.Warmup);
    int measure = CoreProfiles.ResolveMeasure(profile, options.Measure);
    string outputPath = options.Output ?? BenchEnvironment.DefaultOutputPath("bench-core", options.Profile);
    BenchmarkContext context = BenchEnvironment.CreateContext("core-scenarios-v1", options);
    List<BenchmarkScenarioReport> reports = new();

    if (BenchEnvironment.MatchesScenario(options.Scenario, EntityBenchmark.BenchmarkId, EntityBenchmark.ShortName))
    {
        reports.Add(EntityBenchmark.Run(context, profile, options.Seed, warmup, measure));
    }

    if (BenchEnvironment.MatchesScenario(options.Scenario, EventBenchmark.BenchmarkId, EventBenchmark.ShortName))
    {
        reports.Add(EventBenchmark.Run(context, profile, options.Seed, warmup, measure));
    }

    if (BenchEnvironment.MatchesScenario(options.Scenario, TimerBenchmark.BenchmarkId, TimerBenchmark.ShortName))
    {
        reports.Add(TimerBenchmark.Run(context, profile, options.Seed, warmup, measure));
    }

    if (BenchEnvironment.MatchesScenario(options.Scenario, RelationBenchmark.BenchmarkId, RelationBenchmark.ShortName))
    {
        reports.Add(RelationBenchmark.Run(context, profile, options.Seed, warmup, measure));
    }

    if (reports.Count == 0)
    {
        Console.Error.WriteLine("Error: no Core scenario matched '" + options.Scenario + "'.");
        PrintHelp();
        return 2;
    }

    BenchmarkScenarioReport[] scenarioArray = reports.ToArray();
    int exitCode = ProfileBudget.ExitCodeFor(scenarioArray);
    BenchmarkSuiteReport suite = BenchEnvironment.BuildSuite(context, scenarioArray, exitCode);
    BenchmarkSuiteReport written = ReportWriter.FinalizeBaselineAndWrite(suite, options, outputPath);
    Console.WriteLine("Core benchmark suite written to " + Path.GetFullPath(outputPath));
    PrintSummary(written.Scenarios);
    return written.ExitCode;
}

static int RunVerify(CliOptions options)
{
    BenchmarkContext context = BenchEnvironment.CreateContext("core-scenarios-v1", options);
    string[] scenarioIds =
    [
        EntityBenchmark.BenchmarkId,
        EventBenchmark.BenchmarkId,
        TimerBenchmark.BenchmarkId,
        RelationBenchmark.BenchmarkId,
    ];
    BenchmarkScenarioReport verifyReport = SelfVerify.Verify(context, "core", scenarioIds);
    BenchmarkSuiteReport suite = BenchEnvironment.BuildSuite(
        context,
        [verifyReport],
        string.Equals(verifyReport.Status, "VERIFY_OK", StringComparison.Ordinal) ? 0 : 1);
    string outputPath = options.Output ?? Path.Combine("benchmarks", "reports", "verify-core.json");
    ReportWriter.WriteJsonFile(outputPath, suite);
    if (!options.NoMarkdown)
    {
        ReportWriter.WriteTextFile(ReportWriter.ResolveMarkdownPath(options, outputPath), ReportWriter.RenderMarkdown(suite));
    }

    Console.WriteLine("Core verify status: " + verifyReport.Status);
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
    Console.WriteLine("Gsr.Benchmarks.Core");
    Console.WriteLine("Usage: dotnet run --project benchmarks/Gsr.Benchmarks.Core -c Release -- [options]");
    Console.WriteLine();
    Console.WriteLine("Scenarios:");
    Console.WriteLine("  BENCH-ENTITY-001 (entity)     SoaEntityStore multi-component queries, structural changes, batch updates");
    Console.WriteLine("  BENCH-EVENT-001  (event)      BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/backpressure");
    Console.WriteLine("  BENCH-TIMER-001  (timer)      TimerService short/far mix, same-bucket expiry, CatchUp/Coalesce/Skip");
    Console.WriteLine("  BENCH-REL-001    (relation)   RelationService edge scale, add/remove, dual adjacency indexes");
    Console.WriteLine();
    Console.WriteLine("Options:");
    Console.WriteLine("  --profile <smoke|p0|p1|p2>    Profile (default p0; soak runs in Gsr.Benchmarks.EndToEnd)");
    Console.WriteLine("  --scenario <id|name|all>      Scenario filter (default all)");
    Console.WriteLine("  --seed <u64|0xhex>            Fixed dataset seed (default 0x5eed)");
    Console.WriteLine("  --warmup <n>                  Warmup iterations override");
    Console.WriteLine("  --measure <n>                 Measurement iterations override");
    Console.WriteLine("  --output <path>               JSON report output path");
    Console.WriteLine("  --markdown-output <path>      Markdown report output path");
    Console.WriteLine("  --baseline <path>             Baseline JSON path for comparison");
    Console.WriteLine("  --update-baseline             Overwrite existing baseline with this run");
    Console.WriteLine("  --no-markdown                 Skip Markdown report output");
    Console.WriteLine("  --verify                      Run harness self-checks (does not measure performance)");
    Console.WriteLine("  --aggregate <paths>           Merge comma-separated suite JSON reports into one summary");
    Console.WriteLine("  --help                        Show this help");
}
