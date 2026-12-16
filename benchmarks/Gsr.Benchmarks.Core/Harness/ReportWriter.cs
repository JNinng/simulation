using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Gsr.Benchmarks.Harness;

/// <summary>
/// Deterministic report serialization, Markdown rendering, and baseline comparison. JSON uses the source-generated
/// <see cref="BenchJsonContext"/> only; no reflection-based object graph scanning is used.
/// </summary>
public static class ReportWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string SerializeSuite(BenchmarkSuiteReport suite)
    {
        return JsonSerializer.Serialize(suite, BenchJsonContext.Default.BenchmarkSuiteReport);
    }

    public static BenchmarkSuiteReport DeserializeSuite(string json)
    {
        BenchmarkSuiteReport? suite = JsonSerializer.Deserialize(
            json,
            BenchJsonContext.Default.BenchmarkSuiteReport);
        if (suite is null)
        {
            throw new InvalidDataException("Benchmark report JSON deserialized to null.");
        }

        return suite;
    }

    public static BenchmarkSuiteReport FinalizeBaselineAndWrite(
        BenchmarkSuiteReport suite,
        CliOptions options,
        string outputPath)
    {
        string baselinePath = ResolveBaselinePath(options, outputPath);
        BenchmarkSuiteReport? baselineSuite = null;
        if (File.Exists(baselinePath) &&
            !string.Equals(Path.GetFullPath(baselinePath), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
        {
            baselineSuite = DeserializeSuite(File.ReadAllText(baselinePath, Utf8NoBom));
        }

        bool baselineMissing = baselineSuite is null;
        BenchmarkScenarioReport[] scenarios = new BenchmarkScenarioReport[suite.Scenarios.Length];
        for (int index = 0; index < suite.Scenarios.Length; index++)
        {
            BenchmarkScenarioReport scenario = suite.Scenarios[index];
            BaselineComparison comparison = CompareScenario(scenario, baselineSuite, baselinePath, baselineMissing);
            scenarios[index] = scenario with { Baseline = comparison };
        }

        BenchmarkSuiteReport updated = suite with { Scenarios = scenarios };
        int exitCode = suite.ExitCode == 0 ? ProfileBudget.ExitCodeFor(scenarios) : suite.ExitCode;
        updated = updated with { ExitCode = exitCode };

        WriteJsonFile(outputPath, updated);
        string markdownPath = ResolveMarkdownPath(options, outputPath);
        if (!options.NoMarkdown && !string.IsNullOrWhiteSpace(markdownPath))
        {
            WriteTextFile(markdownPath, RenderMarkdown(updated));
        }

        bool shouldEstablish = baselineMissing || options.UpdateBaseline;
        if (shouldEstablish)
        {
            string? directory = Path.GetDirectoryName(baselinePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            WriteJsonFile(baselinePath, updated);
        }

        return updated;
    }

    public static string ResolveBaselinePath(CliOptions options, string outputPath)
    {
        if (!string.IsNullOrWhiteSpace(options.Baseline))
        {
            return Path.GetFullPath(options.Baseline);
        }

        string fullOutput = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullOutput) ?? Directory.GetCurrentDirectory();
        return Path.Combine(directory, "baseline", Path.GetFileName(fullOutput));
    }

    public static string ResolveMarkdownPath(CliOptions options, string outputPath)
    {
        if (!string.IsNullOrWhiteSpace(options.MarkdownOutput))
        {
            return options.MarkdownOutput;
        }

        string fullOutput = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullOutput) ?? Directory.GetCurrentDirectory();
        string name = Path.GetFileNameWithoutExtension(fullOutput) + ".md";
        return Path.Combine(directory, name);
    }

    public static void WriteJsonFile(string path, BenchmarkSuiteReport suite)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, SerializeSuite(suite) + Environment.NewLine, Utf8NoBom);
    }

    public static void WriteTextFile(string path, string content)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content, Utf8NoBom);
    }

    public static string RenderMarkdown(BenchmarkSuiteReport suite)
    {
        StringBuilder builder = new();
        builder.AppendLine("# " + suite.Tool + " Report");
        builder.AppendLine();
        builder.AppendLine("| Field | Value |");
        builder.AppendLine("| --- | --- |");
        builder.AppendLine("| ToolVersion | " + Escape(suite.ToolVersion) + " |");
        builder.AppendLine("| RuntimeVersion | " + Escape(suite.RuntimeVersion) + " |");
        builder.AppendLine("| ContentSetHash | " + Escape(suite.ContentSetHash) + " |");
        builder.AppendLine("| DeterminismProfile | " + Escape(suite.DeterminismProfile) + " |");
        builder.AppendLine("| TimestampUtc (diagnostic) | " + Escape(suite.TimestampUtc) + " |");
        builder.AppendLine("| CommandLine | " + Escape(suite.CommandLine) + " |");
        builder.AppendLine("| ExitCode | " + suite.ExitCode.ToString(CultureInfo.InvariantCulture) + " |");
        builder.AppendLine("| Machine | " + Escape(FormatMachine(suite.Machine)) + " |");
        builder.AppendLine();

        builder.AppendLine("## Scenario Summary");
        builder.AppendLine();
        builder.AppendLine("| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        for (int index = 0; index < suite.Scenarios.Length; index++)
        {
            BenchmarkScenarioReport scenario = suite.Scenarios[index];
            string baselineText;
            if (scenario.Baseline.Available)
            {
                baselineText = FormatDelta(scenario.Baseline.MedianDeltaPercent) + " / " +
                    FormatDelta(scenario.Baseline.P95DeltaPercent) +
                    (scenario.Baseline.ExceededThreshold ? " REGRESSION>10%" : string.Empty);
            }
            else
            {
                baselineText = scenario.Baseline.Established ? "baseline established" : "not available";
            }
            builder.AppendLine(
                "| " + Escape(scenario.BenchmarkId) +
                " | " + Escape(scenario.Profile) +
                " | " + DatasetHashBuilder.FormatSeed(scenario.Seed) +
                " | " + Escape(scenario.DatasetHash) +
                " | " + FormatNumber(scenario.Latency.P50Ms) +
                " | " + FormatNumber(scenario.Latency.P95Ms) +
                " | " + FormatNumber(scenario.Latency.P99Ms) +
                " | " + FormatNumber(scenario.Latency.MaxMs) +
                " | " + Escape(scenario.Budget.StatusText) +
                " | " + Escape(baselineText) + " |");
        }

        builder.AppendLine();
        for (int index = 0; index < suite.Scenarios.Length; index++)
        {
            AppendScenarioDetail(builder, suite.Scenarios[index]);
        }

        return builder.ToString();
    }

    private static void AppendScenarioDetail(StringBuilder builder, BenchmarkScenarioReport scenario)
    {
        builder.AppendLine("## " + scenario.BenchmarkId + " (" + scenario.Scenario + ")");
        builder.AppendLine();
        builder.AppendLine(
            "- Status: " + scenario.Status +
            "; Profile: " + scenario.Profile +
            "; Warmup/Measure: " + scenario.WarmupIterations.ToString(CultureInfo.InvariantCulture) +
            "/" + scenario.MeasureIterations.ToString(CultureInfo.InvariantCulture) +
            "; Ticks: " + scenario.TickCount.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine("- Reproduce: `" + scenario.ReproduceCommand + "`");
        builder.AppendLine("- DatasetHash: " + scenario.DatasetHash);
        builder.AppendLine("- Budget: " + scenario.Budget.StatusText + " - " + scenario.Budget.Reason);
        if (!string.IsNullOrWhiteSpace(scenario.Budget.Bottleneck))
        {
            builder.AppendLine("- Bottleneck: " + scenario.Budget.Bottleneck);
        }

        if (scenario.Budget.OptimizationSuggestions.Length > 0)
        {
            builder.AppendLine("- Optimization suggestions: " + string.Join("; ", scenario.Budget.OptimizationSuggestions));
        }

        if (scenario.Baseline.Available)
        {
            builder.AppendLine(
                "- Baseline comparison: P50 " + FormatDelta(scenario.Baseline.MedianDeltaPercent) +
                "%, P95 " + FormatDelta(scenario.Baseline.P95DeltaPercent) +
                "%, P99 " + FormatDelta(scenario.Baseline.P99DeltaPercent) +
                "%; >10% threshold exceeded=" + (scenario.Baseline.ExceededThreshold ? "true" : "false") +
                "; baseline=" + scenario.Baseline.BaselinePath +
                (string.IsNullOrWhiteSpace(scenario.Baseline.Notes) ? string.Empty : "; " + scenario.Baseline.Notes));
        }
        else if (scenario.Baseline.Established)
        {
            builder.AppendLine("- Baseline: established at " + scenario.Baseline.BaselinePath);
        }
        else if (!string.IsNullOrWhiteSpace(scenario.Baseline.Notes))
        {
            builder.AppendLine("- Baseline: " + scenario.Baseline.Notes);
        }

        builder.AppendLine(
            "- Latency: P50=" + FormatNumber(scenario.Latency.P50Ms) +
            " ms, P95=" + FormatNumber(scenario.Latency.P95Ms) +
            " ms, P99=" + FormatNumber(scenario.Latency.P99Ms) +
            " ms, max=" + FormatNumber(scenario.Latency.MaxMs) +
            " ms, samples=" + scenario.Latency.SampleCount.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine(
            "- GC: gen0=" + scenario.Gc.Gen0Collections.ToString(CultureInfo.InvariantCulture) +
            ", gen1=" + scenario.Gc.Gen1Collections.ToString(CultureInfo.InvariantCulture) +
            ", gen2=" + scenario.Gc.Gen2Collections.ToString(CultureInfo.InvariantCulture) +
            ", allocatedBytes=" + scenario.Gc.AllocatedBytesTotal.ToString(CultureInfo.InvariantCulture) +
            ", bytes/op=" + FormatNumber(scenario.Gc.AllocatedBytesPerOp) +
            ", bytes/tick=" + FormatNumber(scenario.Gc.AllocatedBytesPerTick) +
            ", pauseDeltaMs=" + FormatNumber(scenario.Gc.GcPauseMsDelta) +
            ", slopeBytes/tick=" + FormatNumber(scenario.Gc.MemorySlopeBytesPerTick) +
            ", retainedDeltaBytes=" + scenario.Gc.RetainedBytesDelta.ToString(CultureInfo.InvariantCulture));
        builder.AppendLine();
        builder.AppendLine("### Metrics");
        builder.AppendLine();
        builder.AppendLine("```json");
        builder.AppendLine(JsonSerializer.Serialize(scenario.Metrics, BenchJsonContext.Default.ScenarioMetrics));
        builder.AppendLine("```");
        builder.AppendLine();
        if (scenario.PerStage.Length > 0)
        {
            builder.AppendLine("### Stages");
            builder.AppendLine();
            builder.AppendLine("| Stage | Count | P50 ms | P95 ms | P99 ms | Max ms | Notes |");
            builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
            for (int index = 0; index < scenario.PerStage.Length; index++)
            {
                StageMetric stage = scenario.PerStage[index];
                builder.AppendLine(
                    "| " + Escape(stage.Stage) +
                    " | " + stage.Count.ToString(CultureInfo.InvariantCulture) +
                    " | " + FormatNumber(stage.Latency.P50Ms) +
                    " | " + FormatNumber(stage.Latency.P95Ms) +
                    " | " + FormatNumber(stage.Latency.P99Ms) +
                    " | " + FormatNumber(stage.Latency.MaxMs) +
                    " | " + Escape(stage.Notes) + " |");
            }

            builder.AppendLine();
        }

        if (scenario.Notes.Length > 0)
        {
            builder.AppendLine("### Notes");
            builder.AppendLine();
            for (int index = 0; index < scenario.Notes.Length; index++)
            {
                builder.AppendLine("- " + scenario.Notes[index]);
            }

            builder.AppendLine();
        }

        if (scenario.Limitations.Length > 0)
        {
            builder.AppendLine("### Limitations");
            builder.AppendLine();
            for (int index = 0; index < scenario.Limitations.Length; index++)
            {
                builder.AppendLine("- " + scenario.Limitations[index]);
            }

            builder.AppendLine();
        }
    }

    private static BaselineComparison CompareScenario(
        BenchmarkScenarioReport scenario,
        BenchmarkSuiteReport? baselineSuite,
        string baselinePath,
        bool baselineMissing)
    {
        if (baselineMissing || baselineSuite is null)
        {
            return new BaselineComparison
            {
                Available = false,
                Established = true,
                BaselinePath = baselinePath,
                CurrentDatasetHash = scenario.DatasetHash,
                Notes = "No prior baseline report was present; this run establishes the baseline.",
            };
        }

        BenchmarkScenarioReport? match = null;
        for (int index = 0; index < baselineSuite.Scenarios.Length; index++)
        {
            BenchmarkScenarioReport candidate = baselineSuite.Scenarios[index];
            if (string.Equals(candidate.BenchmarkId, scenario.BenchmarkId, StringComparison.Ordinal) &&
                string.Equals(candidate.Profile, scenario.Profile, StringComparison.Ordinal))
            {
                match = candidate;
                break;
            }
        }

        if (match is null)
        {
            return new BaselineComparison
            {
                Available = false,
                Established = false,
                BaselinePath = baselinePath,
                CurrentDatasetHash = scenario.DatasetHash,
                Notes = "No matching BenchmarkId/Profile entry exists in the baseline report.",
            };
        }

        double medianDelta = DeltaPercent(scenario.Latency.P50Ms, match.Latency.P50Ms);
        double p95Delta = DeltaPercent(scenario.Latency.P95Ms, match.Latency.P95Ms);
        double p99Delta = DeltaPercent(scenario.Latency.P99Ms, match.Latency.P99Ms);
        bool exceeded = medianDelta > 10.0 || p95Delta > 10.0;
        string notes = string.Equals(scenario.DatasetHash, match.DatasetHash, StringComparison.Ordinal)
            ? string.Empty
            : "DatasetHash differs from baseline; latency comparison may not be equivalent.";
        return new BaselineComparison
        {
            Available = true,
            Established = false,
            BaselinePath = baselinePath,
            BaselineDatasetHash = match.DatasetHash,
            CurrentDatasetHash = scenario.DatasetHash,
            MedianDeltaPercent = medianDelta,
            P95DeltaPercent = p95Delta,
            P99DeltaPercent = p99Delta,
            ExceededThreshold = exceeded,
            Notes = notes,
        };
    }

    private static double DeltaPercent(double current, double baseline)
    {
        if (baseline <= 0)
        {
            return current <= 0 ? 0 : 100.0;
        }

        return (current - baseline) / baseline * 100.0;
    }

    private static string FormatNumber(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string FormatDelta(double value)
    {
        return value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
    }

    private static string FormatMachine(MachineInfo machine)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"OS={machine.OsDescription}; Arch={machine.OsArchitecture}/{machine.ProcessArchitecture}; " +
            $"CPU={machine.ProcessorCount} ({machine.ProcessorIdentifier}); Runtime={machine.DotNetRuntimeVersion}; " +
            $"GC={machine.GcMode}; AvailableMemoryBytes={machine.TotalAvailableMemoryBytes}");
    }

    private static string Escape(string value)
    {
        return value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
    }
}
