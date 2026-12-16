using System.Text.Json.Serialization;

namespace Gsr.Benchmarks.Harness;

/// <summary>Source-generated JSON contract for benchmark report models; no runtime reflection scanning is used.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BenchmarkSuiteReport))]
[JsonSerializable(typeof(BenchmarkScenarioReport))]
[JsonSerializable(typeof(MachineInfo))]
[JsonSerializable(typeof(LatencyStats))]
[JsonSerializable(typeof(StageMetric))]
[JsonSerializable(typeof(ScenarioMetrics))]
[JsonSerializable(typeof(GcMetrics))]
[JsonSerializable(typeof(BudgetInfo))]
[JsonSerializable(typeof(BaselineComparison))]
internal sealed partial class BenchJsonContext : JsonSerializerContext
{
}
