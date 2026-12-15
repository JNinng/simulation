using Gsr.Abstractions.Identity;
using Gsr.Diagnostics.Contracts;
using Gsr.Diagnostics.Runtime;
using Xunit;

namespace Gsr.Diagnostics.UnitTests;

public sealed class TraceBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TraceBuffer_Constructor_NonPositiveCapacity_ThrowsArgumentOutOfRangeException(int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuffer(capacity));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void TraceBuffer_Constructor_InvalidSamplingRate_ThrowsArgumentOutOfRangeException(double rate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new TraceBuffer(new TraceBufferOptions { SamplingRate = rate }));
    }

    [Fact]
    public void TraceBuffer_Constructor_UndefinedOverflowPolicy_ThrowsArgumentOutOfRangeException()
    {
        TraceBufferOptions options = new() { OverflowPolicy = (TraceOverflowPolicy)99 };

        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuffer(options));
    }

    [Fact]
    public void TraceBuffer_Constructor_UndefinedSinkFailurePolicy_ThrowsArgumentOutOfRangeException()
    {
        TraceBufferOptions options = new() { SinkFailurePolicy = (TraceSinkFailurePolicy)99 };

        Assert.Throws<ArgumentOutOfRangeException>(() => new TraceBuffer(options));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void DeterministicTraceSampler_Constructor_InvalidRate_ThrowsArgumentOutOfRangeException(double rate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeterministicTraceSampler(rate));
    }

    [Fact]
    public void DeterministicTraceSampler_RateZero_ReturnsFalse()
    {
        DeterministicTraceSampler sampler = new(0.0);
        TraceRecord record = RecordAt(1);

        Assert.False(sampler.ShouldSample(in record));
    }

    [Fact]
    public void DeterministicTraceSampler_RateOne_ReturnsTrue()
    {
        DeterministicTraceSampler sampler = new(1.0);
        TraceRecord record = RecordAt(1);

        Assert.True(sampler.ShouldSample(in record));
    }

    [Fact]
    public void DeterministicTraceSampler_RateHalf_PerTraceIdDecisionIsStable()
    {
        DeterministicTraceSampler sampler = new(0.5);
        TraceRecord sampled = RecordWithTraceId(new StableId(0, 1));
        TraceRecord notSampled = RecordWithTraceId(new StableId(0, 3));

        Assert.True(sampler.ShouldSample(in sampled));
        Assert.False(sampler.ShouldSample(in notSampled));
        Assert.True(sampler.ShouldSample(in sampled));
        Assert.False(sampler.ShouldSample(in notSampled));
        Assert.True(new DeterministicTraceSampler(0.5).ShouldSample(in sampled));
        Assert.False(new DeterministicTraceSampler(0.5).ShouldSample(in notSampled));
    }

    [Fact]
    public void TraceBuffer_Record_SamplingRateZero_DropsAllAsSampledOut()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4, SamplingRate = 0.0 });

        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));
        buffer.Record(DiagnosticTestData.Record(tick: 3));

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(3, stats.RecordCallCount);
        Assert.Equal(3, stats.Drops.SampledOut);
        Assert.Equal(3, stats.DroppedCount);
        Assert.Equal(0, stats.BufferedCount);
        Assert.Empty(buffer.Drain());
    }

    [Fact]
    public void TraceBuffer_Record_SamplingRateOne_AcceptsAll()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4, SamplingRate = 1.0 });

        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.RecordCallCount);
        Assert.Equal(0, stats.DroppedCount);
        Assert.Equal(2, stats.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Record_InjectedSampler_UsesSamplerDecision()
    {
        OperationTraceSampler sampler = new("keep");
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4, Sampler = sampler });

        buffer.Record(DiagnosticTestData.Record(operation: "keep"));
        buffer.Record(DiagnosticTestData.Record(operation: "drop"));
        IReadOnlyList<TraceRecord> drained = buffer.Drain();

        Assert.Single(drained);
        Assert.Equal("keep", drained[0].Operation);
        Assert.Equal(2, buffer.GetStatistics().RecordCallCount);
        Assert.Equal(1, buffer.GetStatistics().Drops.SampledOut);
    }

    [Fact]
    public void TraceBuffer_Record_SamplerThrows_IsolatesFaultAndCounts()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4, Sampler = new ThrowingTraceSampler() });

        buffer.Record(DiagnosticTestData.Record(tick: 1));

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(1, stats.RecordCallCount);
        Assert.Equal(1, stats.Drops.SamplerFault);
        Assert.Equal(0, stats.BufferedCount);
        Assert.NotNull(stats.LastSamplerError);
        Assert.Contains("InvalidOperationException", stats.LastSamplerError, StringComparison.Ordinal);
    }

    [Fact]
    public void TraceBuffer_Record_BufferFullDropNewest_DropsIncomingAndCounts()
    {
        TraceBuffer buffer = new(new TraceBufferOptions
        {
            Capacity = 2,
            OverflowPolicy = TraceOverflowPolicy.DropNewest,
        });

        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));
        buffer.Record(DiagnosticTestData.Record(tick: 3));

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.BufferedCount);
        Assert.Equal(3, stats.RecordCallCount);
        Assert.Equal(1, stats.Drops.BufferOverflow);
        Assert.Equal(new long[] { 1, 2 }, buffer.Drain().Select(record => record.Tick).ToArray());
    }

    [Fact]
    public void TraceBuffer_Record_BufferFullDropOldest_EvictsOldestAndKeepsNewest()
    {
        TraceBuffer buffer = new(new TraceBufferOptions
        {
            Capacity = 2,
            OverflowPolicy = TraceOverflowPolicy.DropOldest,
        });

        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));
        buffer.Record(DiagnosticTestData.Record(tick: 3));

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.BufferedCount);
        Assert.Equal(3, stats.RecordCallCount);
        Assert.Equal(1, stats.Drops.BufferOverflow);
        Assert.Equal(new long[] { 2, 3 }, buffer.Drain().Select(record => record.Tick).ToArray());
    }

    [Fact]
    public void TraceBuffer_Record_NullRecord_CountsInvalidRecord()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 });
        TraceRecord invalid = null!;

        buffer.Record(in invalid);

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(1, stats.RecordCallCount);
        Assert.Equal(1, stats.Drops.InvalidRecord);
        Assert.Equal(0, stats.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Record_NullTags_CountsInvalidRecord()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 });
        TraceRecord invalid = new(
            DiagnosticTestData.Trace,
            1,
            "category",
            "operation",
            "owner",
            Causality: null,
            ParentOperation: null,
            DurationTicks: 0,
            DiagnosticSeverity.Info,
            Tags: null!);

        buffer.Record(in invalid);

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(1, stats.Drops.InvalidRecord);
        Assert.Equal(0, stats.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Record_CanonicalizesTagsAndCopiesDictionary()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 });
        Dictionary<string, string> tags = new()
        {
            ["z"] = "9",
            ["a"] = "1",
        };

        buffer.Record(DiagnosticTestData.Record(tags: tags));
        tags["a"] = "mutated";
        TraceRecord drained = buffer.Drain().Single();

        Assert.Equal(new[] { "a", "z" }, drained.Tags.Keys.ToArray());
        Assert.Equal("1", drained.Tags["a"]);
        Assert.Equal("9", drained.Tags["z"]);
    }

    [Fact]
    public void TraceBuffer_Drain_RemovesPendingAndCountsDrained()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 });
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        IReadOnlyList<TraceRecord> drained = buffer.Drain();

        Assert.Equal(new long[] { 1, 2 }, drained.Select(record => record.Tick).ToArray());
        Assert.Equal(0, buffer.BufferedCount);
        Assert.Empty(buffer.Drain());
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.DrainedCount);
        Assert.Equal(0, stats.DroppedCount);
    }

    [Fact]
    public void TraceBuffer_Clear_RemovesPendingAndCountsCleared()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 });
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        int removed = buffer.Clear();

        Assert.Equal(2, removed);
        Assert.Equal(0, buffer.BufferedCount);
        Assert.Empty(buffer.Drain());
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.RecordCallCount);
        Assert.Equal(2, stats.Drops.Cleared);
        Assert.Equal(2, stats.DroppedCount);
    }

    [Fact]
    public void TraceBuffer_Reset_ClearsBufferCountersAndErrors()
    {
        TraceBuffer buffer = new(
            new TraceBufferOptions
            {
                Capacity = 2,
                SinkFailurePolicy = TraceSinkFailurePolicy.DropBatch,
            },
            new ThrowingTraceSink());
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Flush();
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        buffer.Reset();

        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.Capacity);
        Assert.Equal(0, stats.BufferedCount);
        Assert.Equal(0, stats.RecordCallCount);
        Assert.Equal(0, stats.EnqueuedCount);
        Assert.Equal(0, stats.DeliveredCount);
        Assert.Equal(0, stats.DrainedCount);
        Assert.Equal(0, stats.SinkUnavailableCount);
        Assert.Equal(0, stats.SinkFailureCount);
        Assert.Equal(0, stats.DroppedCount);
        Assert.Null(stats.LastSinkError);
        Assert.Null(stats.LastSamplerError);
        Assert.Null(stats.LastInternalError);

        buffer.Record(DiagnosticTestData.Record(tick: 3));
        TraceBufferStatistics afterReset = buffer.GetStatistics();
        Assert.Equal(1, afterReset.RecordCallCount);
        Assert.Equal(1, afterReset.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Flush_NoSink_ReturnsUnavailableAndRetainsRecords()
    {
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 });
        buffer.Record(DiagnosticTestData.Record(tick: 1));

        TraceFlushResult result = buffer.Flush();

        Assert.False(result.SinkAvailable);
        Assert.Equal(0, result.AttemptedCount);
        Assert.Equal(0, result.DeliveredCount);
        Assert.Equal(0, result.DroppedCount);
        Assert.Equal(1, result.RetainedCount);
        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.Equal(1, buffer.BufferedCount);
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(1, stats.SinkUnavailableCount);
        Assert.Equal(0, stats.DroppedCount);
        Assert.Single(buffer.Drain());
    }

    [Fact]
    public void TraceBuffer_Flush_EmptyBuffer_DoesNotInvokeSink()
    {
        CollectingTraceSink sink = new();
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 }, sink);

        TraceFlushResult result = buffer.Flush();

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.AttemptedCount);
        Assert.Equal(0, result.DeliveredCount);
        Assert.Equal(0, sink.WriteCallCount);
    }

    [Fact]
    public void TraceBuffer_Flush_WithSink_DeliversBatchAndCounts()
    {
        CollectingTraceSink sink = new();
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 }, sink);
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        TraceFlushResult result = buffer.Flush();

        Assert.True(result.SinkAvailable);
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.AttemptedCount);
        Assert.Equal(2, result.DeliveredCount);
        Assert.Equal(0, result.DroppedCount);
        Assert.Equal(0, result.RetainedCount);
        Assert.Null(result.Error);
        Assert.Equal(new long[] { 1, 2 }, sink.Records.Select(record => record.Tick).ToArray());
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.DeliveredCount);
        Assert.Equal(0, stats.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Pump_DelegatesToFlushAndDelivers()
    {
        CollectingTraceSink sink = new();
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4 }, sink);
        buffer.Record(DiagnosticTestData.Record(tick: 1));

        TraceFlushResult result = buffer.Pump();

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.DeliveredCount);
        Assert.Single(sink.Records);
        Assert.Equal(0, buffer.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Flush_SinkThrowsDropPolicy_IsolatesAndDropsBatch()
    {
        TraceBuffer buffer = new(
            new TraceBufferOptions
            {
                Capacity = 4,
                SinkFailurePolicy = TraceSinkFailurePolicy.DropBatch,
            },
            new ThrowingTraceSink());
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        TraceFlushResult result = buffer.Flush();

        Assert.True(result.SinkAvailable);
        Assert.False(result.Succeeded);
        Assert.Equal(2, result.AttemptedCount);
        Assert.Equal(0, result.DeliveredCount);
        Assert.Equal(2, result.DroppedCount);
        Assert.Equal(0, result.RetainedCount);
        Assert.NotNull(result.Error);
        Assert.Contains("IOException", result.Error, StringComparison.Ordinal);
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(2, stats.Drops.SinkFault);
        Assert.Equal(1, stats.SinkFailureCount);
        Assert.Equal(2, stats.DroppedCount);
        Assert.Equal(0, stats.BufferedCount);
        Assert.NotNull(stats.LastSinkError);
    }

    [Fact]
    public void TraceBuffer_Flush_SinkThrowsRetainPolicy_RetainsBatchForRetry()
    {
        ToggleTraceSink sink = new(failFirst: true);
        TraceBuffer buffer = new(
            new TraceBufferOptions
            {
                Capacity = 4,
                SinkFailurePolicy = TraceSinkFailurePolicy.RetainBatch,
            },
            sink);
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        TraceFlushResult first = buffer.Flush();
        int bufferedAfterFirst = buffer.BufferedCount;
        buffer.Record(DiagnosticTestData.Record(tick: 3));
        TraceFlushResult second = buffer.Flush();

        Assert.False(first.Succeeded);
        Assert.Equal(0, first.DeliveredCount);
        Assert.Equal(0, first.DroppedCount);
        Assert.Equal(2, first.RetainedCount);
        Assert.Equal(2, bufferedAfterFirst);
        Assert.True(second.Succeeded);
        Assert.Equal(3, second.AttemptedCount);
        Assert.Equal(3, second.DeliveredCount);
        Assert.Equal(new long[] { 1, 2, 3 }, sink.Records.Select(record => record.Tick).ToArray());
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(0, stats.DroppedCount);
        Assert.Equal(1, stats.SinkFailureCount);
        Assert.Equal(3, stats.DeliveredCount);
        Assert.Equal(0, stats.BufferedCount);
    }

    [Fact]
    public void TraceBuffer_Flush_RetainPolicyCapacityOverflow_TrimsNewestAndCountsOverflow()
    {
        TraceBuffer buffer = null!;
        CallbackTraceSink sink = new(_ =>
        {
            buffer.Record(DiagnosticTestData.Record(tick: 3));
            throw new IOException("trace sink offline");
        });
        buffer = new TraceBuffer(
            new TraceBufferOptions
            {
                Capacity = 2,
                SinkFailurePolicy = TraceSinkFailurePolicy.RetainBatch,
            },
            sink);
        buffer.Record(DiagnosticTestData.Record(tick: 1));
        buffer.Record(DiagnosticTestData.Record(tick: 2));

        TraceFlushResult result = buffer.Flush();

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.DeliveredCount);
        Assert.Equal(1, result.DroppedCount);
        Assert.Equal(2, result.RetainedCount);
        Assert.Equal(new long[] { 1, 2 }, buffer.Drain().Select(record => record.Tick).ToArray());
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(1, stats.Drops.BufferOverflow);
        Assert.Equal(0, stats.Drops.SinkFault);
    }

    [Fact]
    public async Task TraceBuffer_ConcurrentRecordAndFlush_PreservesAllRecords()
    {
        const int workerCount = 4;
        const int recordsPerWorker = 250;
        const int totalRecords = workerCount * recordsPerWorker;
        CollectingTraceSink sink = new();
        TraceBuffer buffer = new(new TraceBufferOptions { Capacity = 4096, SamplingRate = 1.0 }, sink);
        int completedWorkers = 0;
        using Barrier barrier = new(workerCount + 1);
        Task[] producers = new Task[workerCount];
        for (int worker = 0; worker < workerCount; worker++)
        {
            int workerIndex = worker;
            producers[worker] = Task.Run(() =>
            {
                barrier.SignalAndWait();
                for (int recordIndex = 0; recordIndex < recordsPerWorker; recordIndex++)
                {
                    int sequence = (workerIndex * recordsPerWorker) + recordIndex;
                    TraceId traceId = new(new StableId((ulong)(workerIndex + 1), (ulong)(recordIndex + 1)));
                    buffer.Record(DiagnosticTestData.Record(
                        tick: sequence,
                        traceId: traceId,
                        operation: "concurrent"));
                }

                Interlocked.Increment(ref completedWorkers);
            });
        }

        Task flusher = Task.Run(() =>
        {
            barrier.SignalAndWait();
            while (Volatile.Read(ref completedWorkers) < workerCount)
            {
                buffer.Flush();
                Thread.Yield();
            }

            buffer.Flush();
        });

        await Task.WhenAll(producers.Append(flusher));
        TraceFlushResult finalFlush = buffer.Flush();

        Assert.True(finalFlush.Succeeded);
        Assert.Equal(0, finalFlush.AttemptedCount);
        TraceBufferStatistics stats = buffer.GetStatistics();
        Assert.Equal(totalRecords, stats.RecordCallCount);
        Assert.Equal(totalRecords, stats.DeliveredCount);
        Assert.Equal(0, stats.BufferedCount);
        Assert.Equal(0, stats.DroppedCount);
        IReadOnlyList<TraceRecord> delivered = sink.Records;
        Assert.Equal(totalRecords, delivered.Count);
        Assert.Equal(totalRecords, delivered.Select(record => record.TraceId).Distinct().Count());
    }

    private static TraceRecord RecordAt(long tick) => DiagnosticTestData.Record(tick: tick);

    private static TraceRecord RecordWithTraceId(StableId stableId) =>
        DiagnosticTestData.Record(traceId: new TraceId(stableId));

    private sealed class OperationTraceSampler : ITraceSampler
    {
        private readonly string _operation;

        public OperationTraceSampler(string operation)
        {
            _operation = operation;
        }

        public bool ShouldSample(in TraceRecord record) =>
            string.Equals(record.Operation, _operation, StringComparison.Ordinal);
    }

    private sealed class ThrowingTraceSampler : ITraceSampler
    {
        public bool ShouldSample(in TraceRecord record) =>
            throw new InvalidOperationException("trace sampler offline");
    }

    private sealed class CollectingTraceSink : ITraceSink
    {
        private readonly object _sync = new();
        private readonly List<TraceRecord> _records = new();
        private int _writeCallCount;

        public int WriteCallCount
        {
            get
            {
                lock (_sync)
                {
                    return _writeCallCount;
                }
            }
        }

        public IReadOnlyList<TraceRecord> Records
        {
            get
            {
                lock (_sync)
                {
                    return _records.ToArray();
                }
            }
        }

        public void Write(IReadOnlyList<TraceRecord> batch)
        {
            lock (_sync)
            {
                _writeCallCount++;
                _records.AddRange(batch);
            }
        }
    }

    private sealed class ThrowingTraceSink : ITraceSink
    {
        public void Write(IReadOnlyList<TraceRecord> batch) =>
            throw new IOException("trace sink offline");
    }

    private sealed class ToggleTraceSink : ITraceSink
    {
        private readonly object _sync = new();
        private readonly List<TraceRecord> _records = new();
        private bool _failNext;

        public ToggleTraceSink(bool failFirst)
        {
            _failNext = failFirst;
        }

        public IReadOnlyList<TraceRecord> Records
        {
            get
            {
                lock (_sync)
                {
                    return _records.ToArray();
                }
            }
        }

        public void Write(IReadOnlyList<TraceRecord> batch)
        {
            lock (_sync)
            {
                if (_failNext)
                {
                    _failNext = false;
                    throw new IOException("trace sink offline");
                }

                _records.AddRange(batch);
            }
        }
    }

    private sealed class CallbackTraceSink : ITraceSink
    {
        private readonly Action<IReadOnlyList<TraceRecord>> _onWrite;

        public CallbackTraceSink(Action<IReadOnlyList<TraceRecord>> onWrite)
        {
            _onWrite = onWrite;
        }

        public void Write(IReadOnlyList<TraceRecord> batch) => _onWrite(batch);
    }
}
