using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Gsr.Diagnostics.Contracts;

namespace Gsr.Diagnostics.Runtime;

/// <summary>Strongly typed aggregation semantics for one metric series.</summary>
public enum MetricKind : byte
{
    Counter = 0,
    Gauge = 1,
}

/// <summary>Explicit reason why an <see cref="IMetricsSink"/> observation was rejected.</summary>
public enum MetricRejectionReason : byte
{
    None = 0,
    InvalidSample = 1,
    InvalidName = 2,
    InvalidAmount = 3,
    InvalidValue = 4,
    InvalidTick = 5,
    InvalidDimensions = 6,
    TooManyDimensions = 7,
    DimensionLimitExceeded = 8,
    CardinalityLimit = 9,
    CounterOverflow = 10,
    InternalFault = 11,
}

/// <summary>
/// Downstream metrics consumer port. It is invoked only from explicit <see cref="MetricsAdapter.Flush"/> calls so
/// the host controls threading and cancellation; the adapter never creates background tasks.
/// </summary>
public interface IMetricsExporter
{
    void Export(IReadOnlyList<MetricSample> samples);
}

/// <summary>Policy applied when the downstream metrics exporter is absent or throws during a flush.</summary>
public enum MetricExportFailurePolicy : byte
{
    /// <summary>Drop the failed snapshot portion and count the dropped aggregates.</summary>
    DropBatch = 0,

    /// <summary>Retain the live aggregates for a later flush without counting drops.</summary>
    RetainBatch = 1,
}

/// <summary>Immutable configuration for <see cref="MetricsAdapter"/>.</summary>
public sealed record MetricsAdapterOptions
{
    public int MaxSeries { get; init; } = 1024;

    public int MaxDimensionsPerMetric { get; init; } = 16;

    public int MaxDimensionKeyLength { get; init; } = 64;

    public int MaxDimensionValueLength { get; init; } = 256;

    public int MaxMetricNameLength { get; init; } = 128;

    public MetricExportFailurePolicy ExportFailurePolicy { get; init; } = MetricExportFailurePolicy.DropBatch;
}

/// <summary>
/// Immutable aggregated metric snapshot entry. <see cref="Dimensions"/> enumerates keys in ordinal order; counters
/// are exact integer totals internally and are exposed through <see cref="Value"/> as the API sample double.
/// </summary>
public sealed record MetricSnapshotEntry(
    MetricKind Kind,
    string Name,
    long Tick,
    double Value,
    IReadOnlyDictionary<string, string> Dimensions);

/// <summary>Rejection counters by explicit reason.</summary>
public readonly record struct MetricRejectionCounts(
    long InvalidSample,
    long InvalidName,
    long InvalidAmount,
    long InvalidValue,
    long InvalidTick,
    long InvalidDimensions,
    long TooManyDimensions,
    long DimensionLimitExceeded,
    long CardinalityLimit,
    long CounterOverflow,
    long InternalFault)
{
    public long Total =>
        InvalidSample +
        InvalidName +
        InvalidAmount +
        InvalidValue +
        InvalidTick +
        InvalidDimensions +
        TooManyDimensions +
        DimensionLimitExceeded +
        CardinalityLimit +
        CounterOverflow +
        InternalFault;
}

/// <summary>Immutable snapshot of <see cref="MetricsAdapter"/> counters and bounded cardinality state.</summary>
public sealed record MetricsAdapterStatistics(
    int SeriesCount,
    int MaxSeries,
    long RecordCallCount,
    long IncrementCallCount,
    long AcceptedSampleCount,
    long AcceptedIncrementCount,
    long ExportedCount,
    long SinkFailureCount,
    long SinkUnavailableCount,
    long DroppedAggregateCount,
    MetricRejectionCounts Rejections,
    string? LastExporterError,
    string? LastInternalError)
{
    public long RejectedCount => Rejections.Total;
}

/// <summary>Outcome of one explicit metrics flush. Exporter exceptions are isolated into this result.</summary>
public sealed record MetricFlushResult(
    int AttemptedCount,
    int ExportedCount,
    int RetainedCount,
    int DroppedCount,
    bool ExporterAvailable,
    string? Error)
{
    public bool Succeeded => ExporterAvailable && Error is null && DroppedCount == 0;
}

/// <summary>
/// Thread-safe, bounded-cardinality metrics adapter implementing <see cref="IMetricsSink"/>. Calls to
/// <see cref="Record"/> and <see cref="Increment"/> only validate and update in-memory aggregates under a short
/// lock. Counter series aggregate positive integer amounts; gauge series keep the most recent sample. Series names
/// must match <c>[A-Za-z_][A-Za-z0-9_.-]*</c>; dimension keys use the same token rule and dimensions are always
/// emitted in ordinal key order. Cardinality is capped by distinct series count, dimension count, and key/value
/// length limits. Rejected observations and isolated sink faults are counted and never thrown.
/// </summary>
public sealed class MetricsAdapter : IMetricsSink
{
    private static readonly IReadOnlyDictionary<string, string> EmptyDimensions =
        new ReadOnlyDictionary<string, string>(new SortedDictionary<string, string>(StringComparer.Ordinal));

    private readonly object _sync = new();
    private readonly object _flushSync = new();
    private readonly MetricsAdapterOptions _options;
    private readonly IMetricsExporter? _exporter;
    private readonly Dictionary<string, Aggregate> _series = new(StringComparer.Ordinal);
    private readonly RejectionAccumulator _rejections = new();
    private long _currentTick;
    private long _recordCallCount;
    private long _incrementCallCount;
    private long _acceptedSampleCount;
    private long _acceptedIncrementCount;
    private long _exportedCount;
    private long _sinkFailureCount;
    private long _sinkUnavailableCount;
    private long _droppedAggregateCount;
    private string? _lastExporterError;
    private string? _lastInternalError;

    public MetricsAdapter(MetricsAdapterOptions? options = null, IMetricsExporter? exporter = null)
    {
        MetricsAdapterOptions resolved = options ?? new MetricsAdapterOptions();
        ValidateOptions(resolved);
        _options = resolved;
        _exporter = exporter;
    }

    public long CurrentTick
    {
        get
        {
            lock (_sync)
            {
                return _currentTick;
            }
        }
    }

    public void SetTick(long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "Metric tick must be non-negative.");
        }

        lock (_sync)
        {
            _currentTick = tick;
        }
    }

    public void Record(in MetricSample sample)
    {
        TryRecord(in sample, out _);
    }

    public bool TryRecord(in MetricSample sample, out MetricRejectionReason rejection)
    {
        try
        {
            return RecordCore(in sample, out rejection);
        }
        catch (Exception exception)
        {
            rejection = MetricRejectionReason.InternalFault;
            lock (_sync)
            {
                _recordCallCount++;
                _rejections.Add(rejection);
            }

            Volatile.Write(ref _lastInternalError, DescribeException(exception));
            return false;
        }
    }

    public void Increment(string counterName, long amount = 1)
    {
        TryIncrement(counterName, amount, out _);
    }

    public void Increment(string counterName, long amount, IReadOnlyDictionary<string, string> dimensions)
    {
        TryIncrement(counterName, amount, dimensions, out _);
    }

    public bool TryIncrement(string counterName, long amount, out MetricRejectionReason rejection)
    {
        long tick = SnapshotTick();
        return TryIncrementAt(counterName, amount, tick, EmptyDimensions, out rejection);
    }

    public bool TryIncrement(
        string counterName,
        long amount,
        IReadOnlyDictionary<string, string>? dimensions,
        out MetricRejectionReason rejection)
    {
        long tick = SnapshotTick();
        return TryIncrementAt(counterName, amount, tick, dimensions ?? EmptyDimensions, out rejection);
    }

    public bool TryIncrement(
        string counterName,
        long amount,
        long tick,
        IReadOnlyDictionary<string, string>? dimensions,
        out MetricRejectionReason rejection) =>
        TryIncrementAt(counterName, amount, tick, dimensions ?? EmptyDimensions, out rejection);

    public IReadOnlyList<MetricSnapshotEntry> Snapshot()
    {
        lock (_sync)
        {
            return BuildSnapshotUnlocked();
        }
    }

    public IReadOnlyList<MetricSnapshotEntry> Drain()
    {
        lock (_sync)
        {
            IReadOnlyList<MetricSnapshotEntry> snapshot = BuildSnapshotUnlocked();
            _series.Clear();
            return snapshot;
        }
    }

    public MetricFlushResult Flush()
    {
        lock (_flushSync)
        {
            IMetricsExporter? exporter;
            List<SnapshotCapture> captures;
            lock (_sync)
            {
                exporter = _exporter;
                captures = BuildCapturesUnlocked();
            }

            int attempted = captures.Count;
            if (exporter is null)
            {
                lock (_sync)
                {
                    _sinkUnavailableCount++;
                    if (_options.ExportFailurePolicy == MetricExportFailurePolicy.DropBatch)
                    {
                        ApplyCompletedCapturesUnlocked(captures);
                        _droppedAggregateCount += attempted;
                        return new MetricFlushResult(
                            attempted,
                            0,
                            0,
                            attempted,
                            false,
                            "No metrics exporter is configured.");
                    }

                    return new MetricFlushResult(
                        attempted,
                        0,
                        attempted,
                        0,
                        false,
                        "No metrics exporter is configured.");
                }
            }

            if (captures.Count == 0)
            {
                return new MetricFlushResult(0, 0, 0, 0, true, null);
            }

            MetricSample[] samples = CreateSamples(captures);
            try
            {
                exporter.Export(Array.AsReadOnly(samples));
            }
            catch (Exception exception)
            {
                string error = DescribeException(exception);
                lock (_sync)
                {
                    _lastExporterError = error;
                    _sinkFailureCount++;
                    if (_options.ExportFailurePolicy == MetricExportFailurePolicy.DropBatch)
                    {
                        ApplyCompletedCapturesUnlocked(captures);
                        _droppedAggregateCount += attempted;
                        return new MetricFlushResult(attempted, 0, 0, attempted, true, error);
                    }

                    return new MetricFlushResult(attempted, 0, attempted, 0, true, error);
                }
            }

            lock (_sync)
            {
                ApplyCompletedCapturesUnlocked(captures);
                _exportedCount += attempted;
            }

            return new MetricFlushResult(attempted, attempted, 0, 0, true, null);
        }
    }

    public int Clear()
    {
        lock (_sync)
        {
            int removed = _series.Count;
            _series.Clear();
            return removed;
        }
    }

    public void Reset()
    {
        lock (_flushSync)
        {
            lock (_sync)
            {
                _series.Clear();
                _rejections.Reset();
                _currentTick = 0;
                _recordCallCount = 0;
                _incrementCallCount = 0;
                _acceptedSampleCount = 0;
                _acceptedIncrementCount = 0;
                _exportedCount = 0;
                _sinkFailureCount = 0;
                _sinkUnavailableCount = 0;
                _droppedAggregateCount = 0;
                _lastExporterError = null;
                Volatile.Write(ref _lastInternalError, null);
            }
        }
    }

    public MetricsAdapterStatistics GetStatistics()
    {
        lock (_sync)
        {
            return new MetricsAdapterStatistics(
                _series.Count,
                _options.MaxSeries,
                _recordCallCount,
                _incrementCallCount,
                _acceptedSampleCount,
                _acceptedIncrementCount,
                _exportedCount,
                _sinkFailureCount,
                _sinkUnavailableCount,
                _droppedAggregateCount,
                _rejections.ToCounts(),
                _lastExporterError,
                Volatile.Read(ref _lastInternalError));
        }
    }

    private bool RecordCore(in MetricSample sample, out MetricRejectionReason rejection)
    {
        rejection = MetricRejectionReason.None;
        if (sample is null)
        {
            return RejectRecord(MetricRejectionReason.InvalidSample, out rejection);
        }

        if (!IsValidName(sample.Name, _options.MaxMetricNameLength))
        {
            return RejectRecord(MetricRejectionReason.InvalidName, out rejection);
        }

        if (!double.IsFinite(sample.Value))
        {
            return RejectRecord(MetricRejectionReason.InvalidValue, out rejection);
        }

        if (sample.Tick < 0)
        {
            return RejectRecord(MetricRejectionReason.InvalidTick, out rejection);
        }

        if (!TryCanonicalizeDimensions(
                sample.Dimensions,
                out SortedDictionary<string, string> canonicalDimensions,
                out MetricRejectionReason dimensionReason))
        {
            return RejectRecord(dimensionReason, out rejection);
        }

        string signature = BuildDimensionSignature(canonicalDimensions);
        IReadOnlyDictionary<string, string> dimensions =
            new ReadOnlyDictionary<string, string>(canonicalDimensions);
        string key = BuildSeriesKey(MetricKind.Gauge, sample.Name, signature);
        lock (_sync)
        {
            _recordCallCount++;
            if (_series.TryGetValue(key, out Aggregate? existing))
            {
                existing.Tick = sample.Tick;
                existing.GaugeValue = sample.Value;
                existing.Version++;
            }
            else
            {
                if (_series.Count >= _options.MaxSeries)
                {
                    _rejections.Add(MetricRejectionReason.CardinalityLimit);
                    rejection = MetricRejectionReason.CardinalityLimit;
                    return false;
                }

                _series.Add(
                    key,
                    new Aggregate(
                        key,
                        MetricKind.Gauge,
                        sample.Name,
                        dimensions,
                        signature,
                        sample.Tick,
                        sample.Value,
                        counterValue: 0,
                        version: 1));
            }

            _acceptedSampleCount++;
        }

        return true;
    }

    private bool TryIncrementAt(
        string? counterName,
        long amount,
        long tick,
        IReadOnlyDictionary<string, string> dimensions,
        out MetricRejectionReason rejection)
    {
        try
        {
            return IncrementCore(counterName, amount, tick, dimensions, out rejection);
        }
        catch (Exception exception)
        {
            rejection = MetricRejectionReason.InternalFault;
            lock (_sync)
            {
                _incrementCallCount++;
                _rejections.Add(rejection);
            }

            Volatile.Write(ref _lastInternalError, DescribeException(exception));
            return false;
        }
    }

    private bool IncrementCore(
        string? counterName,
        long amount,
        long tick,
        IReadOnlyDictionary<string, string> dimensions,
        out MetricRejectionReason rejection)
    {
        rejection = MetricRejectionReason.None;
        if (amount <= 0)
        {
            return RejectIncrement(MetricRejectionReason.InvalidAmount, out rejection);
        }

        if (!IsValidName(counterName, _options.MaxMetricNameLength))
        {
            return RejectIncrement(MetricRejectionReason.InvalidName, out rejection);
        }

        if (tick < 0)
        {
            return RejectIncrement(MetricRejectionReason.InvalidTick, out rejection);
        }

        if (!TryCanonicalizeDimensions(
                dimensions,
                out SortedDictionary<string, string> canonicalDimensions,
                out MetricRejectionReason dimensionReason))
        {
            return RejectIncrement(dimensionReason, out rejection);
        }

        string signature = BuildDimensionSignature(canonicalDimensions);
        IReadOnlyDictionary<string, string> readOnlyDimensions =
            new ReadOnlyDictionary<string, string>(canonicalDimensions);
        string key = BuildSeriesKey(MetricKind.Counter, counterName!, signature);
        lock (_sync)
        {
            _incrementCallCount++;
            if (_series.TryGetValue(key, out Aggregate? existing))
            {
                if (existing.CounterValue > long.MaxValue - amount)
                {
                    _rejections.Add(MetricRejectionReason.CounterOverflow);
                    rejection = MetricRejectionReason.CounterOverflow;
                    return false;
                }

                existing.CounterValue += amount;
                existing.Tick = tick;
                existing.Version++;
            }
            else
            {
                if (_series.Count >= _options.MaxSeries)
                {
                    _rejections.Add(MetricRejectionReason.CardinalityLimit);
                    rejection = MetricRejectionReason.CardinalityLimit;
                    return false;
                }

                _series.Add(
                    key,
                    new Aggregate(
                        key,
                        MetricKind.Counter,
                        counterName!,
                        readOnlyDimensions,
                        signature,
                        tick,
                        gaugeValue: 0,
                        counterValue: amount,
                        version: 1));
            }

            _acceptedIncrementCount++;
        }

        return true;
    }

    private bool RejectRecord(MetricRejectionReason reason, out MetricRejectionReason rejection)
    {
        lock (_sync)
        {
            _recordCallCount++;
            _rejections.Add(reason);
        }

        rejection = reason;
        return false;
    }

    private bool RejectIncrement(MetricRejectionReason reason, out MetricRejectionReason rejection)
    {
        lock (_sync)
        {
            _incrementCallCount++;
            _rejections.Add(reason);
        }

        rejection = reason;
        return false;
    }

    private bool TryCanonicalizeDimensions(
        IReadOnlyDictionary<string, string>? dimensions,
        out SortedDictionary<string, string> canonical,
        out MetricRejectionReason rejection)
    {
        canonical = null!;
        rejection = MetricRejectionReason.None;
        if (dimensions is null)
        {
            rejection = MetricRejectionReason.InvalidDimensions;
            return false;
        }

        if (dimensions.Count > _options.MaxDimensionsPerMetric)
        {
            rejection = MetricRejectionReason.TooManyDimensions;
            return false;
        }

        SortedDictionary<string, string> sorted = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in dimensions)
        {
            if (pair.Key is null || pair.Value is null)
            {
                rejection = MetricRejectionReason.InvalidDimensions;
                return false;
            }

            if (pair.Key.Length > _options.MaxDimensionKeyLength ||
                pair.Value.Length > _options.MaxDimensionValueLength)
            {
                rejection = MetricRejectionReason.DimensionLimitExceeded;
                return false;
            }

            if (!IsValidName(pair.Key, _options.MaxDimensionKeyLength))
            {
                rejection = MetricRejectionReason.InvalidDimensions;
                return false;
            }

            if (sorted.ContainsKey(pair.Key))
            {
                rejection = MetricRejectionReason.InvalidDimensions;
                return false;
            }

            sorted.Add(pair.Key, pair.Value);
        }

        canonical = sorted;
        return true;
    }

    private IReadOnlyList<MetricSnapshotEntry> BuildSnapshotUnlocked()
    {
        if (_series.Count == 0)
        {
            return Array.Empty<MetricSnapshotEntry>();
        }

        List<SnapshotCapture> captures = BuildCapturesUnlocked();
        MetricSnapshotEntry[] entries = new MetricSnapshotEntry[captures.Count];
        for (int index = 0; index < captures.Count; index++)
        {
            SnapshotCapture capture = captures[index];
            entries[index] = new MetricSnapshotEntry(
                capture.Kind,
                capture.Name,
                capture.Tick,
                capture.Value,
                capture.Dimensions);
        }

        return Array.AsReadOnly(entries);
    }

    private List<SnapshotCapture> BuildCapturesUnlocked()
    {
        List<SnapshotCapture> captures = new(_series.Count);
        if (_series.Count == 0)
        {
            return captures;
        }

        List<Aggregate> ordered = new(_series.Values);
        ordered.Sort(CompareAggregates);
        foreach (Aggregate aggregate in ordered)
        {
            double value = aggregate.Kind == MetricKind.Counter
                ? (double)aggregate.CounterValue
                : aggregate.GaugeValue;
            captures.Add(new SnapshotCapture(
                aggregate.Key,
                aggregate.Kind,
                aggregate.Name,
                aggregate.Tick,
                value,
                aggregate.CounterValue,
                aggregate.Dimensions,
                aggregate.DimensionSignature,
                aggregate.Version));
        }

        return captures;
    }

    private void ApplyCompletedCapturesUnlocked(IReadOnlyList<SnapshotCapture> captures)
    {
        for (int index = 0; index < captures.Count; index++)
        {
            SnapshotCapture capture = captures[index];
            if (!_series.TryGetValue(capture.Key, out Aggregate? live))
            {
                continue;
            }

            if (live.Version == capture.Version)
            {
                _series.Remove(capture.Key);
                continue;
            }

            if (capture.Kind == MetricKind.Counter)
            {
                long remaining = live.CounterValue - capture.CounterValue;
                if (remaining <= 0)
                {
                    _series.Remove(capture.Key);
                }
                else
                {
                    live.CounterValue = remaining;
                    live.Version++;
                }
            }
        }
    }

    private static MetricSample[] CreateSamples(IReadOnlyList<SnapshotCapture> captures)
    {
        MetricSample[] samples = new MetricSample[captures.Count];
        for (int index = 0; index < captures.Count; index++)
        {
            SnapshotCapture capture = captures[index];
            samples[index] = new MetricSample(
                capture.Name,
                capture.Tick,
                capture.Value,
                capture.Dimensions);
        }

        return samples;
    }

    private static int CompareAggregates(Aggregate left, Aggregate right)
    {
        int comparison = ((byte)left.Kind).CompareTo((byte)right.Kind);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Name, right.Name);
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.DimensionSignature, right.DimensionSignature);
    }

    private static string BuildSeriesKey(MetricKind kind, string name, string dimensionSignature)
    {
        StringBuilder builder = new();
        builder.Append(((byte)kind).ToString(CultureInfo.InvariantCulture));
        builder.Append('|');
        AppendToken(builder, name);
        builder.Append(dimensionSignature);
        return builder.ToString();
    }

    private static string BuildDimensionSignature(IEnumerable<KeyValuePair<string, string>> sortedDimensions)
    {
        StringBuilder builder = new();
        foreach (KeyValuePair<string, string> pair in sortedDimensions)
        {
            AppendToken(builder, pair.Key);
            AppendToken(builder, pair.Value);
        }

        return builder.ToString();
    }

    private static void AppendToken(StringBuilder builder, string token)
    {
        builder.Append(token.Length.ToString(CultureInfo.InvariantCulture));
        builder.Append(':');
        builder.Append(token);
        builder.Append('|');
    }

    private static bool IsValidName(string? name, int maxLength)
    {
        if (string.IsNullOrEmpty(name) || name.Length > maxLength)
        {
            return false;
        }

        char first = name[0];
        if (!(char.IsAsciiLetter(first) || first == '_'))
        {
            return false;
        }

        for (int index = 1; index < name.Length; index++)
        {
            char current = name[index];
            if (!(char.IsAsciiLetterOrDigit(current) || current is '_' or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private long SnapshotTick()
    {
        lock (_sync)
        {
            return _currentTick;
        }
    }

    private static void ValidateOptions(MetricsAdapterOptions options)
    {
        if (options.MaxSeries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Maximum series count must be positive.");
        }

        if (options.MaxDimensionsPerMetric < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Maximum dimensions per metric must be non-negative.");
        }

        if (options.MaxDimensionKeyLength <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Maximum dimension key length must be positive.");
        }

        if (options.MaxDimensionValueLength <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Maximum dimension value length must be positive.");
        }

        if (options.MaxMetricNameLength <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Maximum metric name length must be positive.");
        }

        if (options.ExportFailurePolicy is not (MetricExportFailurePolicy.DropBatch or MetricExportFailurePolicy.RetainBatch))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Metric export failure policy is not defined.");
        }
    }

    private static string DescribeException(Exception exception) =>
        string.Create(CultureInfo.InvariantCulture, $"{exception.GetType().Name}: {exception.Message}");

    private sealed class Aggregate
    {
        public Aggregate(
            string key,
            MetricKind kind,
            string name,
            IReadOnlyDictionary<string, string> dimensions,
            string dimensionSignature,
            long tick,
            double gaugeValue,
            long counterValue,
            long version)
        {
            Key = key;
            Kind = kind;
            Name = name;
            Dimensions = dimensions;
            DimensionSignature = dimensionSignature;
            Tick = tick;
            GaugeValue = gaugeValue;
            CounterValue = counterValue;
            Version = version;
        }

        public string Key { get; }

        public MetricKind Kind { get; }

        public string Name { get; }

        public IReadOnlyDictionary<string, string> Dimensions { get; }

        public string DimensionSignature { get; }

        public long Tick { get; set; }

        public double GaugeValue { get; set; }

        public long CounterValue { get; set; }

        public long Version { get; set; }
    }

    private sealed record SnapshotCapture(
        string Key,
        MetricKind Kind,
        string Name,
        long Tick,
        double Value,
        long CounterValue,
        IReadOnlyDictionary<string, string> Dimensions,
        string DimensionSignature,
        long Version);

    private sealed class RejectionAccumulator
    {
        private long _invalidSample;
        private long _invalidName;
        private long _invalidAmount;
        private long _invalidValue;
        private long _invalidTick;
        private long _invalidDimensions;
        private long _tooManyDimensions;
        private long _dimensionLimitExceeded;
        private long _cardinalityLimit;
        private long _counterOverflow;
        private long _internalFault;

        public void Add(MetricRejectionReason reason)
        {
            switch (reason)
            {
                case MetricRejectionReason.InvalidSample:
                    _invalidSample++;
                    break;
                case MetricRejectionReason.InvalidName:
                    _invalidName++;
                    break;
                case MetricRejectionReason.InvalidAmount:
                    _invalidAmount++;
                    break;
                case MetricRejectionReason.InvalidValue:
                    _invalidValue++;
                    break;
                case MetricRejectionReason.InvalidTick:
                    _invalidTick++;
                    break;
                case MetricRejectionReason.InvalidDimensions:
                    _invalidDimensions++;
                    break;
                case MetricRejectionReason.TooManyDimensions:
                    _tooManyDimensions++;
                    break;
                case MetricRejectionReason.DimensionLimitExceeded:
                    _dimensionLimitExceeded++;
                    break;
                case MetricRejectionReason.CardinalityLimit:
                    _cardinalityLimit++;
                    break;
                case MetricRejectionReason.CounterOverflow:
                    _counterOverflow++;
                    break;
                case MetricRejectionReason.InternalFault:
                    _internalFault++;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(reason), "Metric rejection reason is not defined.");
            }
        }

        public void Reset()
        {
            _invalidSample = 0;
            _invalidName = 0;
            _invalidAmount = 0;
            _invalidValue = 0;
            _invalidTick = 0;
            _invalidDimensions = 0;
            _tooManyDimensions = 0;
            _dimensionLimitExceeded = 0;
            _cardinalityLimit = 0;
            _counterOverflow = 0;
            _internalFault = 0;
        }

        public MetricRejectionCounts ToCounts() => new(
            _invalidSample,
            _invalidName,
            _invalidAmount,
            _invalidValue,
            _invalidTick,
            _invalidDimensions,
            _tooManyDimensions,
            _dimensionLimitExceeded,
            _cardinalityLimit,
            _counterOverflow,
            _internalFault);
    }
}
