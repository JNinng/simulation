using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Gsr.Benchmarks.Harness;

/// <summary>High-resolution monotonic clock helper for performance measurement only.</summary>
public static class BenchClock
{
    public static long Now => Stopwatch.GetTimestamp();

    public static double ElapsedMs(long startTimestamp)
    {
        return (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;
    }
}

/// <summary>Collects millisecond latency samples and produces nearest-rank percentile statistics.</summary>
public sealed class LatencyRecorder
{
    private readonly List<double> _samples = new();

    public LatencyRecorder()
    {
    }

    public LatencyRecorder(int capacity)
    {
        _samples.Capacity = capacity;
    }

    public int Count => _samples.Count;

    public void Add(double milliseconds)
    {
        if (double.IsNaN(milliseconds) || double.IsInfinity(milliseconds) || milliseconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds), "Latency sample must be finite and non-negative.");
        }

        _samples.Add(milliseconds);
    }

    public LatencyStats ToStats()
    {
        if (_samples.Count == 0)
        {
            return new LatencyStats();
        }

        double[] sorted = _samples.ToArray();
        Array.Sort(sorted, static (left, right) => left.CompareTo(right));
        double sum = 0;
        for (int index = 0; index < sorted.Length; index++)
        {
            sum += sorted[index];
        }

        return new LatencyStats
        {
            P50Ms = Percentile(sorted, 50.0),
            P95Ms = Percentile(sorted, 95.0),
            P99Ms = Percentile(sorted, 99.0),
            MaxMs = sorted[^1],
            MinMs = sorted[0],
            MeanMs = sum / sorted.Length,
            SampleCount = sorted.Length,
        };
    }

    public static double Percentile(double[] sortedAscending, double percentile)
    {
        if (sortedAscending.Length == 0)
        {
            return 0;
        }

        double rank = Math.Ceiling(percentile / 100.0 * sortedAscending.Length);
        int index = (int)rank - 1;
        if (index < 0)
        {
            index = 0;
        }

        if (index >= sortedAscending.Length)
        {
            index = sortedAscending.Length - 1;
        }

        return sortedAscending[index];
    }
}

/// <summary>Point-in-time process/GC counters used to build allocation, pause, and memory metrics.</summary>
public readonly record struct ProcessCounters(
    long TimestampUtcTicks,
    int Gen0,
    int Gen1,
    int Gen2,
    long AllocatedBytes,
    long HeapBytes,
    long WorkingSetBytes,
    double GcPauseMs)
{
    public static ProcessCounters Capture()
    {
        using Process process = Process.GetCurrentProcess();
        double pauseMs = GC.GetTotalPauseDuration().TotalMilliseconds;
        return new ProcessCounters(
            Stopwatch.GetTimestamp(),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            GC.GetAllocatedBytesForCurrentThread(),
            GC.GetTotalMemory(forceFullCollection: false),
            process.WorkingSet64,
            pauseMs);
    }
}

/// <summary>Linear regression helper for retained-memory slope sampling.</summary>
public sealed class MemorySlopeTracker
{
    private readonly List<double> _ticks = new();
    private readonly List<double> _bytes = new();

    public int SampleCount => _ticks.Count;

    public void Add(long tick, long bytes)
    {
        _ticks.Add(tick);
        _bytes.Add(bytes);
    }

    public double ComputeBytesPerTick()
    {
        if (_ticks.Count < 2)
        {
            return 0;
        }

        double meanX = 0;
        double meanY = 0;
        for (int index = 0; index < _ticks.Count; index++)
        {
            meanX += _ticks[index];
            meanY += _bytes[index];
        }

        meanX /= _ticks.Count;
        meanY /= _bytes.Count;
        double numerator = 0;
        double denominator = 0;
        for (int index = 0; index < _ticks.Count; index++)
        {
            double dx = _ticks[index] - meanX;
            numerator += dx * (_bytes[index] - meanY);
            denominator += dx * dx;
        }

        return denominator <= 0 ? 0 : numerator / denominator;
    }

    public long FirstBytes => _bytes.Count == 0 ? 0 : (long)_bytes[0];

    public long LastBytes => _bytes.Count == 0 ? 0 : (long)_bytes[^1];
}

/// <summary>Machine and runtime metadata captured for every report.</summary>
public static class MachineInfoCollector
{
    public static MachineInfo Capture()
    {
        using Process process = Process.GetCurrentProcess();
        GCMemoryInfo memoryInfo = GC.GetGCMemoryInfo();
        string processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? string.Empty;
        return new MachineInfo
        {
            MachineName = Environment.MachineName,
            OsDescription = RuntimeInformation.OSDescription,
            OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            ProcessorCount = Environment.ProcessorCount,
            ProcessorIdentifier = processor,
            DotNetRuntimeVersion = RuntimeInformation.FrameworkDescription,
            GcMode = GCSettings.IsServerGC ? "Server" : "Workstation",
            TotalAvailableMemoryBytes = memoryInfo.TotalAvailableMemoryBytes,
            ProcessWorkingSetBytes = process.WorkingSet64,
        };
    }
}
