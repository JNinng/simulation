using System.Globalization;

namespace Gsr.Benchmarks.Harness;

/// <summary>Shared metadata captured once per benchmark process invocation.</summary>
public sealed record BenchmarkContext(
    CliOptions Options,
    string Profile,
    string RuntimeVersion,
    string ContentSetHash,
    string DeterminismProfile,
    MachineInfo Machine,
    string TimestampUtc,
    string CommandLine);

/// <summary>Builds shared benchmark metadata and common report fields.</summary>
public static class BenchEnvironment
{
    public const string DefaultDeterminismProfile = "gsr.local-deterministic.v1";
    public const string DefaultRuntimeVersion = "gsr-benchmarks-1.0.0";

    public static BenchmarkContext CreateContext(
        string contentDescriptor,
        CliOptions options,
        string runtimeVersion = DefaultRuntimeVersion)
    {
        return new BenchmarkContext(
            options,
            options.Profile,
            runtimeVersion,
            DatasetHashBuilder.ComputeContentSetHash(contentDescriptor),
            DefaultDeterminismProfile,
            MachineInfoCollector.Capture(),
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Environment.CommandLine);
    }

    public static BenchmarkScenarioReport BuildReport(
        BenchmarkContext context,
        string benchmarkId,
        string scenario,
        ulong seed,
        string datasetHash,
        long tickCount,
        int warmup,
        int measure,
        LatencyStats latency,
        StageMetric[] perStage,
        ScenarioMetrics metrics,
        GcMetrics gc,
        BudgetInfo budget,
        string[] notes,
        string[] limitations,
        string status = "COMPLETED")
    {
        return new BenchmarkScenarioReport
        {
            BenchmarkId = benchmarkId,
            Scenario = scenario,
            Profile = context.Profile,
            Seed = seed,
            DatasetHash = datasetHash,
            RuntimeVersion = context.RuntimeVersion,
            ContentSetHash = context.ContentSetHash,
            DeterminismProfile = context.DeterminismProfile,
            Status = status,
            Machine = context.Machine,
            TimestampUtc = context.TimestampUtc,
            ReproduceCommand = context.CommandLine,
            TickCount = tickCount,
            WarmupIterations = warmup,
            MeasureIterations = measure,
            Latency = latency,
            PerStage = perStage,
            Metrics = metrics,
            Gc = gc,
            Budget = budget,
            Notes = notes,
            Limitations = limitations,
        };
    }

    public static BenchmarkSuiteReport BuildSuite(
        BenchmarkContext context,
        BenchmarkScenarioReport[] scenarios,
        int exitCode)
    {
        return new BenchmarkSuiteReport
        {
            Tool = "Gsr.Benchmarks",
            ToolVersion = DefaultRuntimeVersion,
            RuntimeVersion = context.RuntimeVersion,
            ContentSetHash = context.ContentSetHash,
            DeterminismProfile = context.DeterminismProfile,
            Machine = context.Machine,
            TimestampUtc = context.TimestampUtc,
            CommandLine = context.CommandLine,
            ExitCode = exitCode,
            Scenarios = scenarios,
        };
    }

    public static bool MatchesScenario(string filter, string benchmarkId, string shortName)
    {
        return string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(filter, benchmarkId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(filter, shortName, StringComparison.OrdinalIgnoreCase) ||
            benchmarkId.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            shortName.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    public static string DefaultOutputPath(string projectName, string profile)
    {
        return Path.Combine(
            "benchmarks",
            "reports",
            projectName + "-" + profile + ".json");
    }
}
