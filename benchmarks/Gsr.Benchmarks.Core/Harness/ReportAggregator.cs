namespace Gsr.Benchmarks.Harness;

/// <summary>Merges multiple suite JSON reports into one summary suite without reinterpreting results.</summary>
public static class ReportAggregator
{
    public static BenchmarkSuiteReport Aggregate(IReadOnlyList<string> inputPaths, string toolName)
    {
        if (inputPaths.Count == 0)
        {
            throw new ArgumentException("At least one report path is required for aggregation.", nameof(inputPaths));
        }

        List<BenchmarkScenarioReport> scenarios = new();
        MachineInfo machine = new();
        string runtimeVersion = string.Empty;
        string contentSetHash = string.Empty;
        string determinismProfile = string.Empty;
        string timestampUtc = string.Empty;

        for (int index = 0; index < inputPaths.Count; index++)
        {
            string path = inputPaths[index];
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("Aggregate input report does not exist.", path);
            }

            BenchmarkSuiteReport suite = ReportWriter.DeserializeSuite(File.ReadAllText(path));
            if (index == 0)
            {
                machine = suite.Machine;
                runtimeVersion = suite.RuntimeVersion;
                contentSetHash = suite.ContentSetHash;
                determinismProfile = suite.DeterminismProfile;
                timestampUtc = suite.TimestampUtc;
            }

            for (int scenarioIndex = 0; scenarioIndex < suite.Scenarios.Length; scenarioIndex++)
            {
                scenarios.Add(suite.Scenarios[scenarioIndex]);
            }
        }

        BenchmarkScenarioReport[] scenarioArray = scenarios.ToArray();
        int exitCode = ProfileBudget.ExitCodeFor(scenarioArray);
        return new BenchmarkSuiteReport
        {
            Tool = toolName,
            ToolVersion = BenchEnvironment.DefaultRuntimeVersion,
            RuntimeVersion = runtimeVersion,
            ContentSetHash = contentSetHash,
            DeterminismProfile = determinismProfile,
            Machine = machine,
            TimestampUtc = timestampUtc,
            CommandLine = Environment.CommandLine,
            ExitCode = exitCode,
            Scenarios = scenarioArray,
        };
    }
}
