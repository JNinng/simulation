using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Diagnostics.Contracts;
using Gsr.Diagnostics.Runtime;
using Xunit;

namespace Gsr.Diagnostics.UnitTests;

public sealed class DiagnosticsDeterminismTests
{
    [Fact]
    public void RunSimulation_DiagnosticsDisabledAndEnabled_ProducesSameStateHash()
    {
        long[] baseline = RunSimulation(trace: null, metrics: null, variant: "baseline");
        TraceBuffer trace = new(new TraceBufferOptions { Capacity = 16, SamplingRate = 0.75 });
        MetricsAdapter metrics = new(new MetricsAdapterOptions { MaxSeries = 8 });

        long[] withDiagnostics = RunSimulation(trace, metrics, variant: "enabled");

        Assert.Equal(ComputeStateHash(baseline), ComputeStateHash(withDiagnostics));
        Assert.Equal(baseline, withDiagnostics);
    }

    [Fact]
    public void RunSimulation_DifferentDiagnosticTags_ProducesSameStateHash()
    {
        long[] firstState = RunSimulation(
            new TraceBuffer(new TraceBufferOptions { Capacity = 16, SamplingRate = 0.75 }),
            new MetricsAdapter(new MetricsAdapterOptions { MaxSeries = 8 }),
            variant: "alpha");
        long[] secondState = RunSimulation(
            new TraceBuffer(new TraceBufferOptions { Capacity = 16, SamplingRate = 0.75 }),
            new MetricsAdapter(new MetricsAdapterOptions { MaxSeries = 8 }),
            variant: "omega");

        Assert.Equal(ComputeStateHash(firstState), ComputeStateHash(secondState));
        Assert.Equal(firstState, secondState);
    }

    [Fact]
    public void RunSimulation_DiagnosticSinkFailures_ProducesSameStateHash()
    {
        long[] baseline = RunSimulation(trace: null, metrics: null, variant: "baseline");
        TraceBuffer trace = new(
            new TraceBufferOptions
            {
                Capacity = 8,
                SamplingRate = 0.5,
                SinkFailurePolicy = TraceSinkFailurePolicy.RetainBatch,
            },
            new FailingTraceSink());
        MetricsAdapter metrics = new(
            new MetricsAdapterOptions
            {
                MaxSeries = 4,
                ExportFailurePolicy = MetricExportFailurePolicy.RetainBatch,
            },
            new FailingMetricsExporter());

        long[] withFailingDiagnostics = RunSimulation(trace, metrics, variant: "fault");

        Assert.Equal(ComputeStateHash(baseline), ComputeStateHash(withFailingDiagnostics));
        Assert.Equal(baseline, withFailingDiagnostics);
        Assert.NotNull(trace.GetStatistics().LastSinkError);
        Assert.True(metrics.GetStatistics().SinkFailureCount > 0);
    }

    private static long[] RunSimulation(TraceBuffer? trace, MetricsAdapter? metrics, string variant)
    {
        long[] state = new long[16];
        for (long tick = 0; tick < 40; tick++)
        {
            for (int slot = 0; slot < state.Length; slot++)
            {
                ulong mixed = unchecked(
                    ((ulong)(tick + 1) * 0x9E3779B97F4A7C15UL) ^
                    ((ulong)(slot + 1) * 0xBF58476D1CE4E5B9UL));
                state[slot] = unchecked((state[slot] * 31) + (long)(mixed % 1009) + slot);

                if (trace is null || metrics is null)
                {
                    continue;
                }

                CausalityId causality = new(new StableId((ulong)(tick + 1), (ulong)(slot + 1)));
                TraceRecord record = new(
                    TraceCorrelation.FromCausality(causality),
                    tick,
                    "simulation." + variant,
                    "step." + variant,
                    "system.determinism",
                    causality,
                    ParentOperation: variant,
                    DurationTicks: slot,
                    DiagnosticSeverity.Info,
                    new Dictionary<string, string>
                    {
                        ["variant"] = variant,
                        ["slot"] = slot.ToString(CultureInfo.InvariantCulture),
                    });
                trace.Record(in record);
                metrics.Increment("simulation.steps");
                metrics.Record(new MetricSample(
                    "simulation.value",
                    tick,
                    state[slot] % 1000,
                    new Dictionary<string, string> { ["variant"] = variant }));
                if ((slot & 3) == 0)
                {
                    trace.Flush();
                }

                if ((slot & 7) == 0)
                {
                    metrics.Flush();
                }
            }
        }

        return state;
    }

    private static string ComputeStateHash(long[] state)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        foreach (long value in state)
        {
            ulong bits = unchecked((ulong)value);
            for (int shift = 0; shift < 64; shift += 8)
            {
                hash ^= (bits >> shift) & 0xFFUL;
                hash *= prime;
            }
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    private sealed class FailingTraceSink : ITraceSink
    {
        public void Write(IReadOnlyList<TraceRecord> batch) =>
            throw new IOException("trace sink offline");
    }

    private sealed class FailingMetricsExporter : IMetricsExporter
    {
        public void Export(IReadOnlyList<MetricSample> samples) =>
            throw new InvalidOperationException("metrics exporter offline");
    }
}
