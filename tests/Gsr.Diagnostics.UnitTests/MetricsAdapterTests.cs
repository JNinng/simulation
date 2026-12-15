using System.Globalization;
using System.Text;
using Gsr.Diagnostics.Contracts;
using Gsr.Diagnostics.Runtime;
using Xunit;

namespace Gsr.Diagnostics.UnitTests;

public sealed class MetricsAdapterTests
{
    [Fact]
    public void MetricsAdapter_Constructor_NonPositiveMaxSeries_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new MetricsAdapter(new MetricsAdapterOptions { MaxSeries = 0 }));
    }

    [Fact]
    public void MetricsAdapter_Constructor_NegativeMaxDimensions_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new MetricsAdapter(new MetricsAdapterOptions { MaxDimensionsPerMetric = -1 }));
    }

    [Theory]
    [InlineData(0, 4, 4, 4)]
    [InlineData(4, 0, 4, 4)]
    [InlineData(4, 4, 0, 4)]
    [InlineData(4, 4, 4, 0)]
    public void MetricsAdapter_Constructor_NonPositiveLengthLimits_ThrowsArgumentOutOfRangeException(
        int maxKeyLength,
        int maxValueLength,
        int maxNameLength,
        int maxSeries)
    {
        MetricsAdapterOptions options = new()
        {
            MaxDimensionKeyLength = maxKeyLength,
            MaxDimensionValueLength = maxValueLength,
            MaxMetricNameLength = maxNameLength,
            MaxSeries = maxSeries,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => new MetricsAdapter(options));
    }

    [Fact]
    public void MetricsAdapter_Constructor_UndefinedExportPolicy_ThrowsArgumentOutOfRangeException()
    {
        MetricsAdapterOptions options = new()
        {
            ExportFailurePolicy = (MetricExportFailurePolicy)99,
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => new MetricsAdapter(options));
    }

    [Fact]
    public void MetricsAdapter_SetTick_Negative_ThrowsArgumentOutOfRangeException()
    {
        MetricsAdapter adapter = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.SetTick(-1));
    }

    [Fact]
    public void MetricsAdapter_SetTick_Valid_UsedBySubsequentIncrement()
    {
        MetricsAdapter adapter = new();
        adapter.SetTick(12);

        adapter.Increment("hits");

        Assert.Equal(12, adapter.CurrentTick);
        MetricSnapshotEntry entry = Assert.Single(adapter.Snapshot());
        Assert.Equal(12, entry.Tick);
    }

    [Fact]
    public void MetricsAdapter_Record_GaugeSameSeries_KeepsLatestSample()
    {
        MetricsAdapter adapter = new();

        adapter.Record(Gauge("temperature", 1, 3.5));
        adapter.Record(Gauge("temperature", 2, 7.25));

        MetricSnapshotEntry entry = Assert.Single(adapter.Snapshot());
        Assert.Equal(MetricKind.Gauge, entry.Kind);
        Assert.Equal("temperature", entry.Name);
        Assert.Equal(2, entry.Tick);
        Assert.Equal(7.25, entry.Value);
        Assert.Empty(entry.Dimensions);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.SeriesCount);
        Assert.Equal(2, stats.AcceptedSampleCount);
    }

    [Fact]
    public void MetricsAdapter_Record_Snapshot_DoesNotReflectLaterUpdates()
    {
        MetricsAdapter adapter = new();
        adapter.Record(Gauge("temperature", 1, 3.5));

        IReadOnlyList<MetricSnapshotEntry> first = adapter.Snapshot();
        adapter.Record(Gauge("temperature", 2, 9.0));
        IReadOnlyList<MetricSnapshotEntry> second = adapter.Snapshot();

        Assert.Equal(3.5, first[0].Value);
        Assert.Equal(9.0, second[0].Value);
    }

    [Fact]
    public void MetricsAdapter_Record_NullSample_RejectsInvalidSample()
    {
        MetricsAdapter adapter = new();
        MetricSample invalid = null!;

        adapter.Record(in invalid);

        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.RecordCallCount);
        Assert.Equal(1, stats.Rejections.InvalidSample);
        Assert.Equal(0, stats.SeriesCount);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void MetricsAdapter_Record_NonFiniteValue_RejectsInvalidValue(double value)
    {
        MetricsAdapter adapter = new();

        bool accepted = adapter.TryRecord(Gauge("temperature", 1, value), out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidValue, rejection);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.Rejections.InvalidValue);
        Assert.Equal(0, stats.SeriesCount);
    }

    [Fact]
    public void MetricsAdapter_Record_NegativeTick_RejectsInvalidTick()
    {
        MetricsAdapter adapter = new();

        bool accepted = adapter.TryRecord(Gauge("temperature", -1, 1.0), out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidTick, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.InvalidTick);
    }

    [Fact]
    public void MetricsAdapter_Record_NullDimensions_RejectsInvalidDimensions()
    {
        MetricsAdapter adapter = new();
        MetricSample sample = new("temperature", 1, 1.0, null!);

        bool accepted = adapter.TryRecord(in sample, out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidDimensions, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.InvalidDimensions);
    }

    [Fact]
    public void MetricsAdapter_Record_InvalidDimensionKey_RejectsInvalidDimensions()
    {
        MetricsAdapter adapter = new();
        IReadOnlyDictionary<string, string> dimensions = new Dictionary<string, string>
        {
            ["bad key"] = "value",
        };

        bool accepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, dimensions),
            out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidDimensions, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.InvalidDimensions);
    }

    [Fact]
    public void MetricsAdapter_Record_DimensionKeyLengthBoundary_AcceptsEqualAndRejectsExceeded()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxDimensionKeyLength = 4 });

        bool equalAccepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, new Dictionary<string, string> { ["abcd"] = "value" }),
            out _);
        bool exceededAccepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, new Dictionary<string, string> { ["abcde"] = "value" }),
            out MetricRejectionReason rejection);

        Assert.True(equalAccepted);
        Assert.False(exceededAccepted);
        Assert.Equal(MetricRejectionReason.DimensionLimitExceeded, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.DimensionLimitExceeded);
    }

    [Fact]
    public void MetricsAdapter_Record_DimensionValueLengthBoundary_AcceptsEqualAndRejectsExceeded()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxDimensionValueLength = 5 });

        bool equalAccepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, new Dictionary<string, string> { ["region"] = "12345" }),
            out _);
        bool exceededAccepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, new Dictionary<string, string> { ["region"] = "123456" }),
            out MetricRejectionReason rejection);

        Assert.True(equalAccepted);
        Assert.False(exceededAccepted);
        Assert.Equal(MetricRejectionReason.DimensionLimitExceeded, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.DimensionLimitExceeded);
    }

    [Fact]
    public void MetricsAdapter_Record_TooManyDimensions_RejectsTooManyDimensions()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxDimensionsPerMetric = 2 });
        IReadOnlyDictionary<string, string> dimensions = new Dictionary<string, string>
        {
            ["a"] = "1",
            ["b"] = "2",
            ["c"] = "3",
        };

        bool accepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, dimensions),
            out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.TooManyDimensions, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.TooManyDimensions);
        Assert.Equal(0, adapter.GetStatistics().SeriesCount);
    }

    [Fact]
    public void MetricsAdapter_Record_MaxDimensionsZero_AllowsEmptyAndRejectsAnyDimension()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxDimensionsPerMetric = 0 });

        bool emptyAccepted = adapter.TryRecord(Gauge("temperature", 1, 1.0), out _);
        bool dimensionAccepted = adapter.TryRecord(
            Gauge("temperature", 1, 1.0, new Dictionary<string, string> { ["a"] = "1" }),
            out MetricRejectionReason rejection);

        Assert.True(emptyAccepted);
        Assert.False(dimensionAccepted);
        Assert.Equal(MetricRejectionReason.TooManyDimensions, rejection);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void MetricsAdapter_Increment_NonPositiveAmount_RejectsInvalidAmount(long amount)
    {
        MetricsAdapter adapter = new();

        bool accepted = adapter.TryIncrement("hits", amount, out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidAmount, rejection);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.IncrementCallCount);
        Assert.Equal(1, stats.Rejections.InvalidAmount);
        Assert.Equal(0, stats.AcceptedIncrementCount);
        Assert.Empty(adapter.Snapshot());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1bad")]
    [InlineData("bad name")]
    [InlineData("bad:name")]
    public void MetricsAdapter_Increment_InvalidName_RejectsInvalidName(string? counterName)
    {
        MetricsAdapter adapter = new();

        bool accepted = adapter.TryIncrement(counterName!, 1, out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidName, rejection);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.Rejections.InvalidName);
        Assert.Equal(0, stats.SeriesCount);
    }

    [Fact]
    public void MetricsAdapter_Increment_NameLengthBoundary_AcceptsEqualAndRejectsExceeded()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxMetricNameLength = 4 });

        bool equalAccepted = adapter.TryIncrement("abcd", 1, out _);
        bool exceededAccepted = adapter.TryIncrement("abcde", 1, out MetricRejectionReason rejection);

        Assert.True(equalAccepted);
        Assert.False(exceededAccepted);
        Assert.Equal(MetricRejectionReason.InvalidName, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.InvalidName);
    }

    [Fact]
    public void MetricsAdapter_Increment_WithInvalidDimensionKey_RejectsInvalidDimensions()
    {
        MetricsAdapter adapter = new();

        bool accepted = adapter.TryIncrement(
            "hits",
            1,
            new Dictionary<string, string> { ["bad key"] = "value" },
            out MetricRejectionReason rejection);

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.InvalidDimensions, rejection);
        Assert.Equal(1, adapter.GetStatistics().Rejections.InvalidDimensions);
    }

    [Fact]
    public void MetricsAdapter_Increment_DifferentDimensionOrders_AggregatesSameSeries()
    {
        MetricsAdapter adapter = new();
        adapter.SetTick(4);
        IReadOnlyDictionary<string, string> forward = new Dictionary<string, string>
        {
            ["a"] = "1",
            ["b"] = "2",
        };
        IReadOnlyDictionary<string, string> reverse = new Dictionary<string, string>
        {
            ["b"] = "2",
            ["a"] = "1",
        };

        adapter.Increment("hits", 2, forward);
        adapter.Increment("hits", 3, reverse);

        MetricSnapshotEntry entry = Assert.Single(adapter.Snapshot());
        Assert.Equal(MetricKind.Counter, entry.Kind);
        Assert.Equal(5.0, entry.Value);
        Assert.Equal(4, entry.Tick);
        Assert.Equal(new[] { "a", "b" }, entry.Dimensions.Keys.ToArray());
        Assert.Equal("1", entry.Dimensions["a"]);
        Assert.Equal("2", entry.Dimensions["b"]);
        Assert.Equal(2, adapter.GetStatistics().AcceptedIncrementCount);
    }

    [Fact]
    public void MetricsAdapter_Increment_DifferentDimensionValues_CreatesSeparateSeries()
    {
        MetricsAdapter adapter = new();

        adapter.Increment("hits", 2, new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" });
        adapter.Increment("hits", 5, new Dictionary<string, string> { ["a"] = "1", ["b"] = "3" });

        IReadOnlyList<MetricSnapshotEntry> snapshot = adapter.Snapshot();
        Assert.Equal(2, snapshot.Count);
        Assert.Equal(2.0, snapshot[0].Value);
        Assert.Equal(5.0, snapshot[1].Value);
        Assert.Equal("2", snapshot[0].Dimensions["b"]);
        Assert.Equal("3", snapshot[1].Dimensions["b"]);
    }

    [Fact]
    public void MetricsAdapter_Increment_CounterOverflow_RejectsAndKeepsMaximum()
    {
        MetricsAdapter adapter = new();
        Assert.True(adapter.TryIncrement("huge", long.MaxValue, out _));

        bool overflowAccepted = adapter.TryIncrement("huge", 1, out MetricRejectionReason rejection);

        Assert.False(overflowAccepted);
        Assert.Equal(MetricRejectionReason.CounterOverflow, rejection);
        MetricSnapshotEntry entry = Assert.Single(adapter.Snapshot());
        Assert.Equal((double)long.MaxValue, entry.Value);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.Rejections.CounterOverflow);
        Assert.Equal(1, stats.AcceptedIncrementCount);
    }

    [Fact]
    public void MetricsAdapter_CardinalityLimit_NewSeriesRejectedExistingUpdatesAllowed()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxSeries = 2 });
        adapter.Record(Gauge("first", 1, 1.0));
        adapter.Record(Gauge("second", 1, 2.0));

        bool accepted = adapter.TryRecord(Gauge("third", 1, 3.0), out MetricRejectionReason rejection);
        adapter.Record(Gauge("first", 2, 9.0));

        Assert.False(accepted);
        Assert.Equal(MetricRejectionReason.CardinalityLimit, rejection);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(2, stats.SeriesCount);
        Assert.Equal(1, stats.Rejections.CardinalityLimit);
        Assert.Equal(3, stats.AcceptedSampleCount);
        Assert.Equal(2, adapter.Snapshot().Count);
        Assert.Equal(9.0, adapter.Snapshot()[0].Value);
    }

    [Fact]
    public void MetricsAdapter_CardinalityLimit_AfterDrain_AcceptsNewSeries()
    {
        MetricsAdapter adapter = new(new MetricsAdapterOptions { MaxSeries = 1 });
        adapter.Record(Gauge("first", 1, 1.0));
        Assert.False(adapter.TryRecord(Gauge("second", 1, 2.0), out _));

        adapter.Drain();
        bool accepted = adapter.TryRecord(Gauge("second", 1, 2.0), out _);

        Assert.True(accepted);
        Assert.Equal(1, adapter.GetStatistics().SeriesCount);
        Assert.Single(adapter.Snapshot());
    }

    [Fact]
    public void MetricsAdapter_Snapshot_OrdersSeriesAndDimensionsDeterministically()
    {
        MetricsAdapter forward = new();
        MetricsAdapter reverse = new();
        forward.SetTick(4);
        reverse.SetTick(4);
        forward.Record(Gauge("alpha", 1, 1.0, new Dictionary<string, string> { ["z"] = "9", ["a"] = "1" }));
        forward.Record(Gauge("alpha", 2, 2.0, new Dictionary<string, string> { ["a"] = "2" }));
        forward.Record(Gauge("Beta", 3, 3.0));
        reverse.Record(Gauge("Beta", 3, 3.0));
        reverse.Record(Gauge("alpha", 2, 2.0, new Dictionary<string, string> { ["a"] = "2" }));
        reverse.Record(Gauge("alpha", 1, 1.0, new Dictionary<string, string> { ["a"] = "1", ["z"] = "9" }));
        forward.Increment("beta", 5);
        reverse.Increment("beta", 5);

        string forwardText = SerializeSnapshot(forward.Snapshot());
        string reverseText = SerializeSnapshot(reverse.Snapshot());

        Assert.Equal(forwardText, reverseText);
        Assert.Equal(
            "Counter|beta|4|5|\n" +
            "Gauge|Beta|3|3|\n" +
            "Gauge|alpha|1|1|a=1;z=9;\n" +
            "Gauge|alpha|2|2|a=2;\n",
            forwardText);
        Assert.Equal(new[] { "a", "z" }, forward.Snapshot()[2].Dimensions.Keys.ToArray());
    }

    [Fact]
    public void MetricsAdapter_Drain_ReturnsSortedEntriesAndClearsSeries()
    {
        MetricsAdapter adapter = new();
        adapter.Record(Gauge("temperature", 1, 2.0));
        adapter.Increment("hits", 3);

        IReadOnlyList<MetricSnapshotEntry> drained = adapter.Drain();

        Assert.Equal(2, drained.Count);
        Assert.Equal(MetricKind.Counter, drained[0].Kind);
        Assert.Equal(MetricKind.Gauge, drained[1].Kind);
        Assert.Empty(adapter.Snapshot());
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(0, stats.SeriesCount);
        Assert.Equal(1, stats.AcceptedSampleCount);
        Assert.Equal(1, stats.AcceptedIncrementCount);
        Assert.Empty(adapter.Drain());
    }

    [Fact]
    public void MetricsAdapter_Clear_RemovesSeriesAndReturnsCount()
    {
        MetricsAdapter adapter = new();
        adapter.Record(Gauge("temperature", 1, 2.0));
        adapter.Increment("hits", 3);

        int removed = adapter.Clear();

        Assert.Equal(2, removed);
        Assert.Empty(adapter.Snapshot());
        Assert.Equal(0, adapter.GetStatistics().SeriesCount);
    }

    [Fact]
    public void MetricsAdapter_Flush_ExporterReceivesSortedSamplesAndClearsLiveState()
    {
        CollectingMetricsExporter exporter = new();
        MetricsAdapter adapter = new(exporter: exporter);
        adapter.SetTick(7);
        adapter.Increment("beta", 5);
        adapter.Record(Gauge("alpha", 2, 9.0, new Dictionary<string, string> { ["z"] = "2", ["a"] = "1" }));

        MetricFlushResult result = adapter.Flush();

        Assert.True(result.Succeeded);
        Assert.True(result.ExporterAvailable);
        Assert.Equal(2, result.AttemptedCount);
        Assert.Equal(2, result.ExportedCount);
        Assert.Equal(0, result.RetainedCount);
        Assert.Equal(0, result.DroppedCount);
        Assert.Null(result.Error);
        IReadOnlyList<MetricSample> samples = exporter.Samples;
        Assert.Equal(2, samples.Count);
        Assert.Equal("beta", samples[0].Name);
        Assert.Equal(5.0, samples[0].Value);
        Assert.Equal(7, samples[0].Tick);
        Assert.Equal("alpha", samples[1].Name);
        Assert.Equal(9.0, samples[1].Value);
        Assert.Equal(new[] { "a", "z" }, samples[1].Dimensions.Keys.ToArray());
        Assert.Empty(adapter.Snapshot());
        Assert.Equal(2, adapter.GetStatistics().ExportedCount);

        adapter.Increment("beta", 2);
        Assert.Equal(2.0, Assert.Single(adapter.Snapshot()).Value);
    }

    [Fact]
    public void MetricsAdapter_Flush_EmptyBuffer_DoesNotInvokeExporter()
    {
        CollectingMetricsExporter exporter = new();
        MetricsAdapter adapter = new(exporter: exporter);

        MetricFlushResult result = adapter.Flush();

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.AttemptedCount);
        Assert.Equal(0, exporter.ExportCallCount);
    }

    [Fact]
    public void MetricsAdapter_Flush_ExporterThrowsDropPolicy_DropsAggregatesAndCounts()
    {
        MetricsAdapter adapter = new(
            new MetricsAdapterOptions { ExportFailurePolicy = MetricExportFailurePolicy.DropBatch },
            new ThrowingMetricsExporter());
        adapter.Record(Gauge("temperature", 1, 5.0));
        adapter.Increment("hits", 2);

        MetricFlushResult result = adapter.Flush();

        Assert.True(result.ExporterAvailable);
        Assert.False(result.Succeeded);
        Assert.Equal(2, result.AttemptedCount);
        Assert.Equal(0, result.ExportedCount);
        Assert.Equal(0, result.RetainedCount);
        Assert.Equal(2, result.DroppedCount);
        Assert.NotNull(result.Error);
        Assert.Contains("InvalidOperationException", result.Error, StringComparison.Ordinal);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.SinkFailureCount);
        Assert.Equal(2, stats.DroppedAggregateCount);
        Assert.NotNull(stats.LastExporterError);
        Assert.Empty(adapter.Snapshot());

        adapter.Increment("hits", 3);
        Assert.Equal(3.0, Assert.Single(adapter.Snapshot()).Value);
    }

    [Fact]
    public void MetricsAdapter_Flush_ExporterThrowsRetainPolicy_RetainsForRetry()
    {
        ToggleMetricsExporter exporter = new(failFirst: true);
        MetricsAdapter adapter = new(
            new MetricsAdapterOptions { ExportFailurePolicy = MetricExportFailurePolicy.RetainBatch },
            exporter);
        adapter.Increment("hits", 2);

        MetricFlushResult first = adapter.Flush();
        adapter.Increment("hits", 3);
        MetricFlushResult second = adapter.Flush();

        Assert.False(first.Succeeded);
        Assert.Equal(1, first.AttemptedCount);
        Assert.Equal(0, first.ExportedCount);
        Assert.Equal(0, first.DroppedCount);
        Assert.Equal(1, first.RetainedCount);
        Assert.NotNull(first.Error);
        Assert.True(second.Succeeded);
        Assert.Equal(1, second.ExportedCount);
        MetricSample sample = Assert.Single(exporter.Samples);
        Assert.Equal(5.0, sample.Value);
        Assert.Empty(adapter.Snapshot());
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.SinkFailureCount);
        Assert.Equal(0, stats.DroppedAggregateCount);
    }

    [Fact]
    public void MetricsAdapter_Flush_NoExporterDropPolicy_DropsAndCountsUnavailable()
    {
        MetricsAdapter adapter = new(
            new MetricsAdapterOptions { ExportFailurePolicy = MetricExportFailurePolicy.DropBatch });
        adapter.Increment("hits", 2);

        MetricFlushResult result = adapter.Flush();

        Assert.False(result.ExporterAvailable);
        Assert.False(result.Succeeded);
        Assert.Equal(1, result.AttemptedCount);
        Assert.Equal(0, result.ExportedCount);
        Assert.Equal(0, result.RetainedCount);
        Assert.Equal(1, result.DroppedCount);
        Assert.NotNull(result.Error);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.SinkUnavailableCount);
        Assert.Equal(1, stats.DroppedAggregateCount);
        Assert.Empty(adapter.Snapshot());
    }

    [Fact]
    public void MetricsAdapter_Flush_NoExporterRetainPolicy_RetainsAndCountsUnavailable()
    {
        MetricsAdapter adapter = new(
            new MetricsAdapterOptions { ExportFailurePolicy = MetricExportFailurePolicy.RetainBatch });
        adapter.Increment("hits", 2);

        MetricFlushResult result = adapter.Flush();

        Assert.False(result.ExporterAvailable);
        Assert.False(result.Succeeded);
        Assert.Equal(1, result.AttemptedCount);
        Assert.Equal(0, result.DroppedCount);
        Assert.Equal(1, result.RetainedCount);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1, stats.SinkUnavailableCount);
        Assert.Equal(0, stats.DroppedAggregateCount);
        Assert.Equal(2.0, Assert.Single(adapter.Snapshot()).Value);
    }

    [Fact]
    public void MetricsAdapter_Flush_ExporterRecordsNewIncrementDuringExport_PreservesDelta()
    {
        MetricsAdapter adapter = null!;
        CallbackMetricsExporter exporter = new(_ => adapter.Increment("hits", 3));
        adapter = new MetricsAdapter(exporter: exporter);
        adapter.Increment("hits", 2);

        MetricFlushResult result = adapter.Flush();

        Assert.True(result.Succeeded);
        Assert.Equal(2.0, Assert.Single(exporter.Samples).Value);
        Assert.Equal(3.0, Assert.Single(adapter.Snapshot()).Value);
    }

    [Fact]
    public void MetricsAdapter_Reset_ClearsSeriesCountersRejectionsAndErrors()
    {
        MetricsAdapter adapter = new(
            new MetricsAdapterOptions { ExportFailurePolicy = MetricExportFailurePolicy.DropBatch },
            new ThrowingMetricsExporter());
        adapter.SetTick(9);
        adapter.Increment("hits", 2);
        adapter.Increment("hits", -1);
        adapter.Flush();

        adapter.Reset();

        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(0, stats.SeriesCount);
        Assert.Equal(0, stats.RecordCallCount);
        Assert.Equal(0, stats.IncrementCallCount);
        Assert.Equal(0, stats.AcceptedSampleCount);
        Assert.Equal(0, stats.AcceptedIncrementCount);
        Assert.Equal(0, stats.ExportedCount);
        Assert.Equal(0, stats.SinkFailureCount);
        Assert.Equal(0, stats.SinkUnavailableCount);
        Assert.Equal(0, stats.DroppedAggregateCount);
        Assert.Equal(0, stats.RejectedCount);
        Assert.Null(stats.LastExporterError);
        Assert.Null(stats.LastInternalError);
        Assert.Equal(0, adapter.CurrentTick);
        Assert.Empty(adapter.Snapshot());

        adapter.Increment("hits", 4);
        Assert.Equal(4.0, Assert.Single(adapter.Snapshot()).Value);
    }

    [Fact]
    public void MetricsAdapter_ParallelIncrement_PreservesTotal()
    {
        MetricsAdapter adapter = new();

        Parallel.For(0, 4, _ =>
        {
            for (int index = 0; index < 250; index++)
            {
                adapter.Increment("requests");
            }
        });

        MetricSnapshotEntry entry = Assert.Single(adapter.Snapshot());
        Assert.Equal(1000.0, entry.Value);
        MetricsAdapterStatistics stats = adapter.GetStatistics();
        Assert.Equal(1000, stats.AcceptedIncrementCount);
        Assert.Equal(0, stats.RejectedCount);
    }

    private static MetricSample Gauge(
        string name,
        long tick,
        double value,
        IReadOnlyDictionary<string, string>? dimensions = null) =>
        new(name, tick, value, dimensions ?? new Dictionary<string, string>());

    private static string SerializeSnapshot(IReadOnlyList<MetricSnapshotEntry> snapshot)
    {
        StringBuilder builder = new();
        foreach (MetricSnapshotEntry entry in snapshot)
        {
            builder.Append(entry.Kind.ToString());
            builder.Append('|');
            builder.Append(entry.Name);
            builder.Append('|');
            builder.Append(entry.Tick.ToString(CultureInfo.InvariantCulture));
            builder.Append('|');
            builder.Append(entry.Value.ToString("R", CultureInfo.InvariantCulture));
            builder.Append('|');
            foreach (KeyValuePair<string, string> pair in entry.Dimensions)
            {
                builder.Append(pair.Key);
                builder.Append('=');
                builder.Append(pair.Value);
                builder.Append(';');
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    private sealed class CollectingMetricsExporter : IMetricsExporter
    {
        private readonly object _sync = new();
        private readonly List<MetricSample> _samples = new();
        private int _exportCallCount;

        public int ExportCallCount
        {
            get
            {
                lock (_sync)
                {
                    return _exportCallCount;
                }
            }
        }

        public IReadOnlyList<MetricSample> Samples
        {
            get
            {
                lock (_sync)
                {
                    return _samples.ToArray();
                }
            }
        }

        public void Export(IReadOnlyList<MetricSample> samples)
        {
            lock (_sync)
            {
                _exportCallCount++;
                _samples.AddRange(samples);
            }
        }
    }

    private sealed class ThrowingMetricsExporter : IMetricsExporter
    {
        public void Export(IReadOnlyList<MetricSample> samples) =>
            throw new InvalidOperationException("metrics exporter offline");
    }

    private sealed class ToggleMetricsExporter : IMetricsExporter
    {
        private readonly object _sync = new();
        private readonly List<MetricSample> _samples = new();
        private bool _failNext;

        public ToggleMetricsExporter(bool failFirst)
        {
            _failNext = failFirst;
        }

        public IReadOnlyList<MetricSample> Samples
        {
            get
            {
                lock (_sync)
                {
                    return _samples.ToArray();
                }
            }
        }

        public void Export(IReadOnlyList<MetricSample> samples)
        {
            lock (_sync)
            {
                if (_failNext)
                {
                    _failNext = false;
                    throw new InvalidOperationException("metrics exporter offline");
                }

                _samples.AddRange(samples);
            }
        }
    }

    private sealed class CallbackMetricsExporter : IMetricsExporter
    {
        private readonly Action<IReadOnlyList<MetricSample>> _onExport;
        private readonly List<MetricSample> _samples = new();

        public CallbackMetricsExporter(Action<IReadOnlyList<MetricSample>> onExport)
        {
            _onExport = onExport;
        }

        public IReadOnlyList<MetricSample> Samples => _samples.ToArray();

        public void Export(IReadOnlyList<MetricSample> samples)
        {
            _samples.AddRange(samples);
            _onExport(samples);
        }
    }
}
