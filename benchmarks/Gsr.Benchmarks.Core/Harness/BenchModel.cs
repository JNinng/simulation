namespace Gsr.Benchmarks.Harness;

/// <summary>Budget outcome for one benchmark scenario.</summary>
public enum BudgetStatus : byte
{
    NotRun = 0,
    Pass = 1,
    Fail = 2,
}

/// <summary>Diagnostic machine and runtime metadata attached to every report.</summary>
public sealed record MachineInfo
{
    public string MachineName { get; init; } = string.Empty;

    public string OsDescription { get; init; } = string.Empty;

    public string OsArchitecture { get; init; } = string.Empty;

    public string ProcessArchitecture { get; init; } = string.Empty;

    public int ProcessorCount { get; init; }

    public string ProcessorIdentifier { get; init; } = string.Empty;

    public string DotNetRuntimeVersion { get; init; } = string.Empty;

    public string GcMode { get; init; } = string.Empty;

    public long TotalAvailableMemoryBytes { get; init; }

    public long ProcessWorkingSetBytes { get; init; }
}

/// <summary>Latency distribution in milliseconds using nearest-rank percentiles.</summary>
public sealed record LatencyStats
{
    public double P50Ms { get; init; }

    public double P95Ms { get; init; }

    public double P99Ms { get; init; }

    public double MaxMs { get; init; }

    public double MinMs { get; init; }

    public double MeanMs { get; init; }

    public int SampleCount { get; init; }
}

/// <summary>Latency and operation count for one internal scenario stage.</summary>
public sealed record StageMetric
{
    public string Stage { get; init; } = string.Empty;

    public LatencyStats Latency { get; init; } = new();

    public long Count { get; init; }

    public string Notes { get; init; } = string.Empty;
}

/// <summary>Strongly typed operation counters collected by one scenario run.</summary>
public sealed record ScenarioMetrics
{
    public long EntityCount { get; init; }

    public long ActiveEntityCount { get; init; }

    public long QueryCount { get; init; }

    public long QueryMatchCount { get; init; }

    public long StructuralOps { get; init; }

    public long ComponentUpdates { get; init; }

    public long EventCount { get; init; }

    public long EventEnqueued { get; init; }

    public long EventDequeued { get; init; }

    public long EventBackpressureRejections { get; init; }

    public long CausalRounds { get; init; }

    public double EventsPerSecond { get; init; }

    public long QueueBacklog { get; init; }

    public long QueueBacklogPeak { get; init; }

    public long TimerCount { get; init; }

    public long TimerScheduled { get; init; }

    public long TimerDue { get; init; }

    public long TimerPending { get; init; }

    public long TimerOrphans { get; init; }

    public long TimerCatchUpEmissions { get; init; }

    public long TimerCoalesceEmissions { get; init; }

    public long RuleInstanceCount { get; init; }

    public long RulePlanCount { get; init; }

    public long RuleWakeupCount { get; init; }

    public long RuleConditionHit { get; init; }

    public long RuleConditionMiss { get; init; }

    public long RuleTargetCount { get; init; }

    public long RuleCommandCount { get; init; }

    public long RuleBudgetRejections { get; init; }

    public long ModifierCount { get; init; }

    public long AttributeDefinitionCount { get; init; }

    public long AttributeEvaluationCount { get; init; }

    public long AttributeDerivedDepth { get; init; }

    public long AttributeDerivedFanout { get; init; }

    public long AttributeExplainOnCount { get; init; }

    public long RelationEdgeCount { get; init; }

    public long RelationQueryCount { get; init; }

    public long RelationMutationCount { get; init; }

    public long FieldChunkCount { get; init; }

    public long FieldCellCount { get; init; }

    public long FieldDirtyChunkCount { get; init; }

    public long FieldReadCount { get; init; }

    public long FieldWriteCount { get; init; }

    public long FieldSnapshotCount { get; init; }

    public long CommandProposed { get; init; }

    public long CommandCommitted { get; init; }

    public long CommandRejected { get; init; }

    public long CommandConflict { get; init; }

    public long WorldCount { get; init; }

    public long PlotCount { get; init; }

    public long DamageEventCount { get; init; }

    public long SeasonEventCount { get; init; }

    public long CropQualityCount { get; init; }

    public long MigrationCount { get; init; }

    public long SnapshotBytes { get; init; }

    public long SnapshotChunkCount { get; init; }

    public double SnapshotEncodeMs { get; init; }

    public double SnapshotWriteMs { get; init; }

    public double SnapshotReadMs { get; init; }

    public double SnapshotRestoreMs { get; init; }

    public long OwnedResourceActive { get; init; }

    public long OwnedResourceOrphans { get; init; }
}

/// <summary>Garbage collection, allocation, and memory measurements for one scenario run.</summary>
public sealed record GcMetrics
{
    public int Gen0Collections { get; init; }

    public int Gen1Collections { get; init; }

    public int Gen2Collections { get; init; }

    public long AllocatedBytesTotal { get; init; }

    public double AllocatedBytesPerOp { get; init; }

    public double AllocatedBytesPerTick { get; init; }

    public long HeapBytesBefore { get; init; }

    public long HeapBytesAfter { get; init; }

    public long WorkingSetBytesBefore { get; init; }

    public long WorkingSetBytesAfter { get; init; }

    public long RetainedBytesDelta { get; init; }

    public double MemorySlopeBytesPerTick { get; init; }

    public double GcPauseMsDelta { get; init; }

    public int MemorySampleCount { get; init; }
}

/// <summary>Budget thresholds, outcome, and failure/bottleneck diagnosis.</summary>
public sealed record BudgetInfo
{
    public BudgetStatus Status { get; init; }

    public string StatusText { get; init; } = "NOT_RUN";

    public double BudgetMs { get; init; }

    public double BudgetP99Ms { get; init; }

    public string Reason { get; init; } = string.Empty;

    public string Bottleneck { get; init; } = string.Empty;

    public string[] OptimizationSuggestions { get; init; } = [];
}

/// <summary>Comparison of median and P95 latency against a previously recorded baseline report.</summary>
public sealed record BaselineComparison
{
    public bool Available { get; init; }

    public bool Established { get; init; }

    public string BaselinePath { get; init; } = string.Empty;

    public string BaselineDatasetHash { get; init; } = string.Empty;

    public string CurrentDatasetHash { get; init; } = string.Empty;

    public double MedianDeltaPercent { get; init; }

    public double P95DeltaPercent { get; init; }

    public double P99DeltaPercent { get; init; }

    public bool ExceededThreshold { get; init; }

    public string Notes { get; init; } = string.Empty;
}

/// <summary>Complete strongly typed result for one benchmark scenario.</summary>
public sealed record BenchmarkScenarioReport
{
    public string BenchmarkId { get; init; } = string.Empty;

    public string Scenario { get; init; } = string.Empty;

    public string Profile { get; init; } = string.Empty;

    public ulong Seed { get; init; }

    public string DatasetHash { get; init; } = string.Empty;

    public string RuntimeVersion { get; init; } = string.Empty;

    public string ContentSetHash { get; init; } = string.Empty;

    public string DeterminismProfile { get; init; } = string.Empty;

    public string Status { get; init; } = "COMPLETED";

    public MachineInfo Machine { get; init; } = new();

    public string TimestampUtc { get; init; } = string.Empty;

    public string ReproduceCommand { get; init; } = string.Empty;

    public long TickCount { get; init; }

    public int WarmupIterations { get; init; }

    public int MeasureIterations { get; init; }

    public LatencyStats Latency { get; init; } = new();

    public StageMetric[] PerStage { get; init; } = [];

    public ScenarioMetrics Metrics { get; init; } = new();

    public GcMetrics Gc { get; init; } = new();

    public BudgetInfo Budget { get; init; } = new();

    public BaselineComparison Baseline { get; init; } = new();

    public string[] Notes { get; init; } = [];

    public string[] Limitations { get; init; } = [];
}

/// <summary>Suite-level report containing metadata and all scenarios executed by one project invocation.</summary>
public sealed record BenchmarkSuiteReport
{
    public int SchemaVersion { get; init; } = 1;

    public string Tool { get; init; } = "Gsr.Benchmarks";

    public string ToolVersion { get; init; } = "1.0.0";

    public string RuntimeVersion { get; init; } = string.Empty;

    public string ContentSetHash { get; init; } = string.Empty;

    public string DeterminismProfile { get; init; } = string.Empty;

    public MachineInfo Machine { get; init; } = new();

    public string TimestampUtc { get; init; } = string.Empty;

    public string CommandLine { get; init; } = string.Empty;

    public int ExitCode { get; init; }

    public BenchmarkScenarioReport[] Scenarios { get; init; } = [];
}

/// <summary>Converts budget status enum values to report tokens.</summary>
public static class BudgetStatusExtensions
{
    public static string ToReportText(this BudgetStatus status)
    {
        return status switch
        {
            BudgetStatus.Pass => "PASS",
            BudgetStatus.Fail => "FAIL",
            _ => "NOT_RUN",
        };
    }
}
