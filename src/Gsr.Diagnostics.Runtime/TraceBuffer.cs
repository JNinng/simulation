using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Diagnostics.Contracts;
using Gsr.Events.Contracts;
using Gsr.Scheduling.Contracts;

namespace Gsr.Diagnostics.Runtime;

/// <summary>Deterministic sampling decision for one trace record.</summary>
public interface ITraceSampler
{
    bool ShouldSample(in TraceRecord record);
}

/// <summary>
/// Downstream consumer port for buffered trace batches. Implementations may block or perform IO because they are
/// invoked only from explicit <see cref="TraceBuffer.Flush"/> / <see cref="TraceBuffer.Pump"/> calls, never from
/// the simulation recording path.
/// </summary>
public interface ITraceSink
{
    void Write(IReadOnlyList<TraceRecord> batch);
}

/// <summary>Overflow policy applied when a sampled trace record arrives at a full buffer.</summary>
public enum TraceOverflowPolicy : byte
{
    /// <summary>Reject the incoming record and keep the oldest buffered records.</summary>
    DropNewest = 0,

    /// <summary>Evict the oldest buffered record and store the incoming record.</summary>
    DropOldest = 1,
}

/// <summary>Policy applied when a configured trace sink throws during an explicit flush.</summary>
public enum TraceSinkFailurePolicy : byte
{
    /// <summary>Drop the failed batch and count every affected record as a sink fault.</summary>
    DropBatch = 0,

    /// <summary>Retain the failed batch at the front of the buffer for a later flush.</summary>
    RetainBatch = 1,
}

/// <summary>Explicit reason counters for trace records that never reached a consumer or sink.</summary>
public readonly record struct TraceDropCounts(
    long InvalidRecord,
    long SampledOut,
    long SamplerFault,
    long BufferOverflow,
    long SinkFault,
    long Cleared,
    long InternalFault)
{
    public long Total =>
        InvalidRecord + SampledOut + SamplerFault + BufferOverflow + SinkFault + Cleared + InternalFault;
}

/// <summary>Immutable snapshot of <see cref="TraceBuffer"/> counters and current buffered record count.</summary>
public sealed record TraceBufferStatistics(
    int Capacity,
    int BufferedCount,
    long RecordCallCount,
    long EnqueuedCount,
    long DeliveredCount,
    long DrainedCount,
    long SinkUnavailableCount,
    long SinkFailureCount,
    TraceDropCounts Drops,
    string? LastSinkError,
    string? LastSamplerError,
    string? LastInternalError)
{
    public long DroppedCount => Drops.Total;
}

/// <summary>Outcome of one explicit trace flush. No sink exception escapes this result.</summary>
public sealed record TraceFlushResult(
    bool SinkAvailable,
    int AttemptedCount,
    int DeliveredCount,
    int DroppedCount,
    int RetainedCount,
    string? Error)
{
    public bool Succeeded => SinkAvailable && Error is null && DroppedCount == 0;
}

/// <summary>
/// Deterministic trace sampler using only the stable 128-bit <see cref="TraceId"/> value. The same identifier
/// always produces the same decision for the same rate; no wall clock, thread identity, or shared random source
/// is consulted.
/// </summary>
public sealed class DeterministicTraceSampler : ITraceSampler
{
    private const double UnitIntervalScale = 1.0 / 9007199254740992.0;

    public DeterministicTraceSampler(double samplingRate)
    {
        if (!double.IsFinite(samplingRate) || samplingRate < 0.0 || samplingRate > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(samplingRate),
                "Sampling rate must be finite and between 0 and 1 inclusive.");
        }

        SamplingRate = samplingRate;
    }

    public double SamplingRate { get; }

    public bool ShouldSample(in TraceRecord record)
    {
        if (SamplingRate <= 0.0)
        {
            return false;
        }

        if (SamplingRate >= 1.0)
        {
            return true;
        }

        if (record is null)
        {
            return false;
        }

        return UnitInterval(record.TraceId.Value) < SamplingRate;
    }

    private static double UnitInterval(StableId id)
    {
        ulong mixed = Mix(id.High) ^ Mix(id.Low ^ 0xD6E8FEB86659FD93UL);
        return (mixed >> 11) * UnitIntervalScale;
    }

    private static ulong Mix(ulong value)
    {
        value += 0x9E3779B97F4A7C15UL;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }
}

/// <summary>Configuration for <see cref="TraceBuffer"/>.</summary>
public sealed record TraceBufferOptions
{
    public int Capacity { get; init; } = 1024;

    public double SamplingRate { get; init; } = 1.0;

    public ITraceSampler? Sampler { get; init; }

    public TraceOverflowPolicy OverflowPolicy { get; init; } = TraceOverflowPolicy.DropNewest;

    public TraceSinkFailurePolicy SinkFailurePolicy { get; init; } = TraceSinkFailurePolicy.DropBatch;
}

/// <summary>
/// Bounded, thread-safe trace buffer implementing <see cref="ISimulationTrace"/>. <see cref="Record"/> performs
/// only bounded in-memory work under a short lock and never calls a sink, performs IO, or throws to the simulated
/// caller. Sink delivery happens only through explicit <see cref="Flush"/>, <see cref="Pump"/>, or
/// <see cref="Drain"/> calls so the host owns asynchronous consumption without hidden background tasks.
/// </summary>
public sealed class TraceBuffer : ISimulationTrace
{
    private readonly object _sync = new();
    private readonly object _flushSync = new();
    private readonly int _capacity;
    private readonly ITraceSink? _sink;
    private readonly ITraceSampler _sampler;
    private readonly TraceOverflowPolicy _overflowPolicy;
    private readonly TraceSinkFailurePolicy _sinkFailurePolicy;
    private readonly Queue<TraceRecord> _pending = new();
    private long _recordCallCount;
    private long _enqueuedCount;
    private long _deliveredCount;
    private long _drainedCount;
    private long _sinkUnavailableCount;
    private long _sinkFailureCount;
    private long _dropInvalidRecord;
    private long _dropSampledOut;
    private long _dropSamplerFault;
    private long _dropBufferOverflow;
    private long _dropSinkFault;
    private long _dropCleared;
    private long _internalFaults;
    private string? _lastSinkError;
    private string? _lastSamplerError;
    private string? _lastInternalError;

    public TraceBuffer(TraceBufferOptions? options = null, ITraceSink? sink = null)
    {
        TraceBufferOptions resolved = options ?? new TraceBufferOptions();
        ValidateOptions(resolved);
        _capacity = resolved.Capacity;
        _sink = sink;
        _sampler = resolved.Sampler ?? new DeterministicTraceSampler(resolved.SamplingRate);
        _overflowPolicy = resolved.OverflowPolicy;
        _sinkFailurePolicy = resolved.SinkFailurePolicy;
    }

    public TraceBuffer(int capacity, ITraceSink? sink = null)
        : this(new TraceBufferOptions { Capacity = capacity }, sink)
    {
    }

    public int Capacity => _capacity;

    public ITraceSink? Sink => _sink;

    public int BufferedCount
    {
        get
        {
            lock (_sync)
            {
                return _pending.Count;
            }
        }
    }

    public void Record(in TraceRecord record)
    {
        try
        {
            RecordCore(in record);
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref _internalFaults);
            Volatile.Write(ref _lastInternalError, DescribeException(exception));
        }
    }

    public IReadOnlyList<TraceRecord> Drain()
    {
        lock (_sync)
        {
            if (_pending.Count == 0)
            {
                return Array.Empty<TraceRecord>();
            }

            TraceRecord[] records = _pending.ToArray();
            _pending.Clear();
            _drainedCount += records.Length;
            return Array.AsReadOnly(records);
        }
    }

    public TraceFlushResult Flush()
    {
        lock (_flushSync)
        {
            ITraceSink? sink;
            TraceRecord[] batch;
            lock (_sync)
            {
                sink = _sink;
                if (sink is null)
                {
                    _sinkUnavailableCount++;
                    return new TraceFlushResult(
                        false,
                        0,
                        0,
                        0,
                        _pending.Count,
                        "No trace sink is configured.");
                }

                if (_pending.Count == 0)
                {
                    return new TraceFlushResult(true, 0, 0, 0, 0, null);
                }

                batch = _pending.ToArray();
                _pending.Clear();
            }

            try
            {
                sink.Write(Array.AsReadOnly(batch));
            }
            catch (Exception exception)
            {
                string error = DescribeException(exception);
                lock (_sync)
                {
                    _lastSinkError = error;
                    _sinkFailureCount++;
                    if (_sinkFailurePolicy == TraceSinkFailurePolicy.DropBatch)
                    {
                        _dropSinkFault += batch.Length;
                        return new TraceFlushResult(true, batch.Length, 0, batch.Length, 0, error);
                    }

                    List<TraceRecord> combined = new(batch.Length + _pending.Count);
                    combined.AddRange(batch);
                    combined.AddRange(_pending);
                    int overflow = Math.Max(0, combined.Count - _capacity);
                    if (overflow > 0)
                    {
                        _dropBufferOverflow += overflow;
                    }

                    _pending.Clear();
                    int keptCount = combined.Count - overflow;
                    for (int index = 0; index < keptCount; index++)
                    {
                        _pending.Enqueue(combined[index]);
                    }

                    return new TraceFlushResult(true, batch.Length, 0, overflow, batch.Length, error);
                }
            }

            lock (_sync)
            {
                _deliveredCount += batch.Length;
            }

            return new TraceFlushResult(true, batch.Length, batch.Length, 0, 0, null);
        }
    }

    public TraceFlushResult Pump() => Flush();

    public int Clear()
    {
        lock (_sync)
        {
            int removed = _pending.Count;
            if (removed > 0)
            {
                _pending.Clear();
                _dropCleared += removed;
            }

            return removed;
        }
    }

    public void Reset()
    {
        lock (_flushSync)
        {
            lock (_sync)
            {
                _pending.Clear();
                _recordCallCount = 0;
                _enqueuedCount = 0;
                _deliveredCount = 0;
                _drainedCount = 0;
                _sinkUnavailableCount = 0;
                _sinkFailureCount = 0;
                _dropInvalidRecord = 0;
                _dropSampledOut = 0;
                _dropSamplerFault = 0;
                _dropBufferOverflow = 0;
                _dropSinkFault = 0;
                _dropCleared = 0;
                Interlocked.Exchange(ref _internalFaults, 0);
                _lastSinkError = null;
                _lastSamplerError = null;
                Volatile.Write(ref _lastInternalError, null);
            }
        }
    }

    public TraceBufferStatistics GetStatistics()
    {
        lock (_sync)
        {
            TraceDropCounts drops = new(
                _dropInvalidRecord,
                _dropSampledOut,
                _dropSamplerFault,
                _dropBufferOverflow,
                _dropSinkFault,
                _dropCleared,
                Interlocked.Read(ref _internalFaults));
            return new TraceBufferStatistics(
                _capacity,
                _pending.Count,
                _recordCallCount,
                _enqueuedCount,
                _deliveredCount,
                _drainedCount,
                _sinkUnavailableCount,
                _sinkFailureCount,
                drops,
                _lastSinkError,
                _lastSamplerError,
                Volatile.Read(ref _lastInternalError));
        }
    }

    private void RecordCore(in TraceRecord record)
    {
        if (!TryCanonicalize(in record, out TraceRecord canonical))
        {
            lock (_sync)
            {
                _recordCallCount++;
                _dropInvalidRecord++;
            }

            return;
        }

        bool shouldSample;
        try
        {
            shouldSample = _sampler.ShouldSample(in canonical);
        }
        catch (Exception exception)
        {
            string error = DescribeException(exception);
            lock (_sync)
            {
                _recordCallCount++;
                _dropSamplerFault++;
                _lastSamplerError = error;
            }

            return;
        }

        lock (_sync)
        {
            _recordCallCount++;
            if (!shouldSample)
            {
                _dropSampledOut++;
                return;
            }

            if (_pending.Count < _capacity)
            {
                _pending.Enqueue(canonical);
                _enqueuedCount++;
                return;
            }

            if (_overflowPolicy == TraceOverflowPolicy.DropNewest)
            {
                _dropBufferOverflow++;
                return;
            }

            _pending.Dequeue();
            _dropBufferOverflow++;
            _pending.Enqueue(canonical);
            _enqueuedCount++;
        }
    }

    private static bool TryCanonicalize(in TraceRecord record, out TraceRecord canonical)
    {
        canonical = null!;
        if (record is null)
        {
            return false;
        }

        if (record.Category is null ||
            record.Operation is null ||
            record.OwnerId is null ||
            record.Tags is null)
        {
            return false;
        }

        SortedDictionary<string, string> sortedTags = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in record.Tags)
        {
            if (pair.Key is null || pair.Value is null || sortedTags.ContainsKey(pair.Key))
            {
                return false;
            }

            sortedTags.Add(pair.Key, pair.Value);
        }

        IReadOnlyDictionary<string, string> tags = new ReadOnlyDictionary<string, string>(sortedTags);
        canonical = record with { Tags = tags };
        return true;
    }

    private static void ValidateOptions(TraceBufferOptions options)
    {
        if (options.Capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Trace buffer capacity must be positive.");
        }

        if (!double.IsFinite(options.SamplingRate) ||
            options.SamplingRate < 0.0 ||
            options.SamplingRate > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Trace sampling rate must be finite and between 0 and 1 inclusive.");
        }

        if (options.OverflowPolicy is not (TraceOverflowPolicy.DropNewest or TraceOverflowPolicy.DropOldest))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Trace overflow policy is not defined.");
        }

        if (options.SinkFailurePolicy is not (TraceSinkFailurePolicy.DropBatch or TraceSinkFailurePolicy.RetainBatch))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Trace sink failure policy is not defined.");
        }
    }

    private static string DescribeException(Exception exception) =>
        string.Create(CultureInfo.InvariantCulture, $"{exception.GetType().Name}: {exception.Message}");
}

/// <summary>Canonical trace tag keys used for cross-stage correlation and diagnostic entry points.</summary>
public static class TraceTagKeys
{
    public const string TraceId = "trace.id";
    public const string CausalityId = "causality.id";
    public const string SystemId = "system.id";
    public const string ProcessorId = "processor.id";
    public const string CommandId = "command.id";
    public const string EventId = "event.id";
    public const string EventTypeId = "event.type";
    public const string ParentEventId = "event.parent.id";
    public const string CausalDepth = "event.causal.depth";
    public const string EventSequence = "event.sequence";
    public const string SourceStableId = "source.stable.id";
    public const string RuleId = "rule.id";
    public const string TransactionId = "transaction.id";
    public const string Stage = "stage";
    public const string QueueName = "queue.name";
    public const string QueueDepth = "queue.depth";
    public const string QueueCapacity = "queue.capacity";
    public const string BudgetName = "budget.name";
    public const string BudgetRequested = "budget.requested";
    public const string BudgetLimit = "budget.limit";
    public const string RejectReason = "reject.reason";
    public const string AttributeId = "attribute.id";
    public const string ModifierId = "modifier.id";
    public const string ExplainStage = "explain.stage";
    public const string ExplainDetail = "explain.detail";
}

/// <summary>Stable trace category names emitted by correlation helpers.</summary>
public static class TraceCategories
{
    public const string Processor = "simulation.processor";
    public const string Command = "simulation.command";
    public const string Event = "simulation.event";
    public const string Rule = "simulation.rule";
    public const string Transaction = "simulation.transaction";
    public const string Phase = "simulation.phase";
    public const string Queue = "simulation.queue";
    public const string Budget = "simulation.budget";
    public const string AttributeExplain = "attributes.explain";
}

/// <summary>
/// Deterministic correlation identity derivation and stable identifier formatting. All derivations use a fixed
/// SHA-256 domain label and canonical encodings; no wall clock, process-randomized hash, or random source is used.
/// </summary>
public static class TraceCorrelation
{
    public const string AlgorithmId = "gsr.trace-id.sha256";
    public const int AlgorithmVersion = 1;

    private static readonly byte[] DomainLabel = Encoding.ASCII.GetBytes("GSR-TRACE-ID");

    public static TraceId FromCausality(CausalityId causality) =>
        Derive("causality", StableIdDerivation.Encode(causality.Value));

    public static TraceId FromProcessor(string processorId)
    {
        string validated = RequireText(processorId, nameof(processorId));
        return Derive("processor", Encoding.UTF8.GetBytes(validated));
    }

    public static TraceId FromProcessor(ProcessorDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        string systemId = RequireText(descriptor.SystemId, nameof(descriptor));
        string processorId = RequireText(descriptor.ProcessorId, nameof(descriptor));
        return Derive("processor.descriptor", EncodeTextPair(systemId, processorId));
    }

    public static TraceId FromCommand(CommandId commandId) =>
        Derive("command", StableIdDerivation.Encode(commandId.Value));

    public static TraceId FromEvent(EventId eventId) =>
        Derive("event", StableIdDerivation.Encode(eventId.Value));

    public static string FormatStableId(StableId id) =>
        string.Concat(
            id.High.ToString("x16", CultureInfo.InvariantCulture),
            id.Low.ToString("x16", CultureInfo.InvariantCulture));

    private static TraceId Derive(string kind, ReadOnlySpan<byte> payload)
    {
        byte[] kindBytes = Encoding.ASCII.GetBytes(kind);
        byte[] intBuffer = new byte[sizeof(int)];
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(DomainLabel);
        BinaryPrimitives.WriteInt32LittleEndian(intBuffer, AlgorithmVersion);
        hash.AppendData(intBuffer);
        BinaryPrimitives.WriteInt32LittleEndian(intBuffer, kindBytes.Length);
        hash.AppendData(intBuffer);
        hash.AppendData(kindBytes);
        BinaryPrimitives.WriteInt32LittleEndian(intBuffer, payload.Length);
        hash.AppendData(intBuffer);
        hash.AppendData(payload);
        byte[] digest = hash.GetHashAndReset();
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong)));
        if (high == 0 && low == 0)
        {
            low = 1;
        }

        return new TraceId(new StableId(high, low));
    }

    private static byte[] EncodeTextPair(string first, string second)
    {
        byte[] firstBytes = Encoding.UTF8.GetBytes(first);
        byte[] secondBytes = Encoding.UTF8.GetBytes(second);
        byte[] payload = new byte[(sizeof(int) * 2) + firstBytes.Length + secondBytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, sizeof(int)), firstBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(sizeof(int), sizeof(int)), secondBytes.Length);
        firstBytes.CopyTo(payload.AsSpan(sizeof(int) * 2, firstBytes.Length));
        secondBytes.CopyTo(payload.AsSpan((sizeof(int) * 2) + firstBytes.Length, secondBytes.Length));
        return payload;
    }

    private static string RequireText(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value must not be null or whitespace.", paramName);
        }

        return value;
    }
}

/// <summary>
/// Fluent builder for <see cref="TraceRecord"/> with strongly typed stage enrichment. Tag keys are emitted in
/// ordinal order regardless of insertion order; builder instances are not thread-safe and should be scoped to one
/// record.
/// </summary>
public sealed class TraceRecordBuilder
{
    private static readonly IReadOnlyDictionary<string, string> EmptyTags =
        new ReadOnlyDictionary<string, string>(new SortedDictionary<string, string>(StringComparer.Ordinal));

    private readonly SortedDictionary<string, string> _tags = new(StringComparer.Ordinal);
    private readonly TraceId _traceId;
    private readonly long _tick;
    private readonly string _category;
    private readonly string _operation;
    private readonly string _ownerId;
    private CausalityId? _causality;
    private string? _parentOperation;
    private long _durationTicks;
    private DiagnosticSeverity _severity = DiagnosticSeverity.Info;

    public TraceRecordBuilder(
        TraceId traceId,
        long tick,
        string category,
        string operation,
        string ownerId)
    {
        _traceId = traceId;
        _tick = tick;
        _category = RequireText(category, nameof(category));
        _operation = RequireText(operation, nameof(operation));
        _ownerId = RequireText(ownerId, nameof(ownerId));
    }

    public static TraceRecordBuilder Create(
        TraceId traceId,
        long tick,
        string category,
        string operation,
        string ownerId) => new(traceId, tick, category, operation, ownerId);

    public static TraceRecordBuilder ForProcessor(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string processorId,
        string operation,
        string ownerId)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Processor,
            operation,
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        builder.WithProcessor(processorId);
        return builder;
    }

    public static TraceRecordBuilder ForProcessor(
        long tick,
        CausalityId causality,
        string processorId,
        string operation,
        string ownerId) =>
        ForProcessor(
            TraceCorrelation.FromCausality(causality),
            tick,
            causality,
            processorId,
            operation,
            ownerId);

    public static TraceRecordBuilder ForCommand(
        TraceId traceId,
        long tick,
        CausalityId causality,
        CommandId commandId,
        string operation,
        string ownerId)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Command,
            operation,
            ownerId);
        builder.WithCausality(causality);
        builder.WithCommand(commandId);
        return builder;
    }

    public static TraceRecordBuilder ForCommand(
        long tick,
        CausalityId causality,
        CommandId commandId,
        string operation,
        string ownerId) =>
        ForCommand(
            TraceCorrelation.FromCausality(causality),
            tick,
            causality,
            commandId,
            operation,
            ownerId);

    public static TraceRecordBuilder ForEvent(
        TraceId traceId,
        EventEnvelope envelope,
        string operation,
        string ownerId)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        TraceRecordBuilder builder = new(
            traceId,
            envelope.SimulationTick,
            TraceCategories.Event,
            operation,
            ownerId);
        builder.WithCausality(envelope.Causality);
        builder.WithEvent(envelope);
        return builder;
    }

    public static TraceRecordBuilder ForEvent(
        EventEnvelope envelope,
        string operation,
        string ownerId) =>
        ForEvent(
            TraceCorrelation.FromCausality(envelope.Causality),
            envelope,
            operation,
            ownerId);

    public static TraceRecordBuilder ForRule(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string ruleId,
        string operation,
        string ownerId)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Rule,
            operation,
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        builder.WithRule(ruleId);
        return builder;
    }

    public static TraceRecordBuilder ForRule(
        long tick,
        CausalityId causality,
        string ruleId,
        string operation,
        string ownerId) =>
        ForRule(
            TraceCorrelation.FromCausality(causality),
            tick,
            causality,
            ruleId,
            operation,
            ownerId);

    public static TraceRecordBuilder ForTransaction(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string transactionId,
        string operation,
        string ownerId)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Transaction,
            operation,
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        builder.WithTransaction(transactionId);
        return builder;
    }

    public static TraceRecordBuilder ForTransaction(
        long tick,
        CausalityId causality,
        string transactionId,
        string operation,
        string ownerId) =>
        ForTransaction(
            TraceCorrelation.FromCausality(causality),
            tick,
            causality,
            transactionId,
            operation,
            ownerId);

    public TraceRecordBuilder WithCausality(CausalityId causality)
    {
        _causality = causality;
        _tags[TraceTagKeys.CausalityId] = TraceCorrelation.FormatStableId(causality.Value);
        return this;
    }

    public TraceRecordBuilder WithProcessor(string processorId)
    {
        _tags[TraceTagKeys.ProcessorId] = RequireText(processorId, nameof(processorId));
        return this;
    }

    public TraceRecordBuilder WithProcessor(ProcessorDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        _tags[TraceTagKeys.SystemId] = RequireText(descriptor.SystemId, nameof(descriptor));
        _tags[TraceTagKeys.ProcessorId] = RequireText(descriptor.ProcessorId, nameof(descriptor));
        return this;
    }

    public TraceRecordBuilder WithCommand(CommandId commandId)
    {
        if (commandId.IsEmpty)
        {
            throw new ArgumentException("Command identifier must not be empty.", nameof(commandId));
        }

        _tags[TraceTagKeys.CommandId] = TraceCorrelation.FormatStableId(commandId.Value);
        return this;
    }

    public TraceRecordBuilder WithEvent(EventId eventId)
    {
        if (eventId.Value.IsEmpty)
        {
            throw new ArgumentException("Event identifier must not be empty.", nameof(eventId));
        }

        _tags[TraceTagKeys.EventId] = TraceCorrelation.FormatStableId(eventId.Value);
        return this;
    }

    public TraceRecordBuilder WithEvent(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope.Id.Value.IsEmpty)
        {
            throw new ArgumentException("Event identifier must not be empty.", nameof(envelope));
        }

        _tags[TraceTagKeys.EventId] = TraceCorrelation.FormatStableId(envelope.Id.Value);
        _tags[TraceTagKeys.EventTypeId] = RequireText(envelope.Type.Value, nameof(envelope));
        _tags[TraceTagKeys.CausalDepth] = envelope.CausalDepth.ToString(CultureInfo.InvariantCulture);
        _tags[TraceTagKeys.EventSequence] = envelope.Sequence.ToString(CultureInfo.InvariantCulture);
        if (envelope.ParentEvent is { } parentEvent)
        {
            _tags[TraceTagKeys.ParentEventId] = TraceCorrelation.FormatStableId(parentEvent.Value);
        }

        if (envelope.Source is { } source)
        {
            _tags[TraceTagKeys.SourceStableId] = TraceCorrelation.FormatStableId(source.Id);
        }

        return this;
    }

    public TraceRecordBuilder WithRule(string ruleId)
    {
        _tags[TraceTagKeys.RuleId] = RequireText(ruleId, nameof(ruleId));
        return this;
    }

    public TraceRecordBuilder WithTransaction(string transactionId)
    {
        _tags[TraceTagKeys.TransactionId] = RequireText(transactionId, nameof(transactionId));
        return this;
    }

    public TraceRecordBuilder WithParentOperation(string? parentOperation)
    {
        _parentOperation = parentOperation is null
            ? null
            : RequireText(parentOperation, nameof(parentOperation));
        return this;
    }

    public TraceRecordBuilder WithDurationTicks(long durationTicks)
    {
        if (durationTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationTicks),
                "Duration ticks must be non-negative.");
        }

        _durationTicks = durationTicks;
        return this;
    }

    public TraceRecordBuilder WithSeverity(DiagnosticSeverity severity)
    {
        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentOutOfRangeException(nameof(severity), "Diagnostic severity is not defined.");
        }

        _severity = severity;
        return this;
    }

    public TraceRecordBuilder WithTag(string key, string value)
    {
        string validatedKey = RequireText(key, nameof(key));
        ArgumentNullException.ThrowIfNull(value, nameof(value));
        _tags[validatedKey] = value;
        return this;
    }

    public TraceRecordBuilder WithTags(IReadOnlyDictionary<string, string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        foreach (KeyValuePair<string, string> pair in tags)
        {
            WithTag(pair.Key, pair.Value);
        }

        return this;
    }

    public TraceRecordBuilder WithQueueDepth(string queueName, long depth, long? capacity = null)
    {
        string validatedName = RequireText(queueName, nameof(queueName));
        if (depth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(depth), "Queue depth must be non-negative.");
        }

        if (capacity is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Queue capacity must be positive.");
        }

        _tags[TraceTagKeys.QueueName] = validatedName;
        _tags[TraceTagKeys.QueueDepth] = depth.ToString(CultureInfo.InvariantCulture);
        if (capacity is { } value)
        {
            _tags[TraceTagKeys.QueueCapacity] = value.ToString(CultureInfo.InvariantCulture);
        }

        return this;
    }

    public TraceRecordBuilder WithBudgetReject(string budgetName, long requested, long limit, string reason)
    {
        string validatedName = RequireText(budgetName, nameof(budgetName));
        if (requested < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requested), "Requested budget must be non-negative.");
        }

        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Budget limit must be non-negative.");
        }

        _tags[TraceTagKeys.BudgetName] = validatedName;
        _tags[TraceTagKeys.BudgetRequested] = requested.ToString(CultureInfo.InvariantCulture);
        _tags[TraceTagKeys.BudgetLimit] = limit.ToString(CultureInfo.InvariantCulture);
        _tags[TraceTagKeys.RejectReason] = RequireText(reason, nameof(reason));
        return this;
    }

    public TraceRecordBuilder WithModifierExplain(
        string attributeId,
        string modifierId,
        string explanationStage,
        string detail)
    {
        _tags[TraceTagKeys.AttributeId] = RequireText(attributeId, nameof(attributeId));
        _tags[TraceTagKeys.ModifierId] = RequireText(modifierId, nameof(modifierId));
        _tags[TraceTagKeys.ExplainStage] = RequireText(explanationStage, nameof(explanationStage));
        _tags[TraceTagKeys.ExplainDetail] = RequireText(detail, nameof(detail));
        return this;
    }

    public TraceRecord Build()
    {
        IReadOnlyDictionary<string, string> tags;
        if (_tags.Count == 0)
        {
            tags = EmptyTags;
        }
        else
        {
            SortedDictionary<string, string> sorted = new(_tags, StringComparer.Ordinal);
            tags = new ReadOnlyDictionary<string, string>(sorted);
        }

        return new TraceRecord(
            _traceId,
            _tick,
            _category,
            _operation,
            _ownerId,
            _causality,
            _parentOperation,
            _durationTicks,
            _severity,
            tags);
    }

    private static string RequireText(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value must not be null or whitespace.", paramName);
        }

        return value;
    }
}

/// <summary>
/// Typed diagnostic record entry points for common telemetry shapes (phase duration, queue depth, budget reject,
/// modifier explain). These helpers do not depend on rule or attribute runtime projects; callers supply stable
/// string identifiers and durations in logical ticks.
/// </summary>
public static class SimulationDiagnostics
{
    public static TraceRecord PhaseDuration(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string ownerId,
        string stage,
        string operation,
        long durationTicks,
        string? parentOperation = null,
        DiagnosticSeverity severity = DiagnosticSeverity.Info)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Phase,
            operation,
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        return builder
            .WithTag(TraceTagKeys.Stage, RequireText(stage, nameof(stage)))
            .WithParentOperation(parentOperation)
            .WithDurationTicks(durationTicks)
            .WithSeverity(severity)
            .Build();
    }

    public static TraceRecord QueueDepth(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string ownerId,
        string queueName,
        long depth,
        long capacity,
        string? parentOperation = null)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Queue,
            "queue.depth",
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        return builder
            .WithQueueDepth(queueName, depth, capacity)
            .WithParentOperation(parentOperation)
            .Build();
    }

    public static TraceRecord BudgetRejected(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string ownerId,
        string budgetName,
        long requested,
        long limit,
        string reason,
        string? parentOperation = null)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.Budget,
            "budget.rejected",
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        return builder
            .WithBudgetReject(budgetName, requested, limit, reason)
            .WithParentOperation(parentOperation)
            .WithSeverity(DiagnosticSeverity.Warning)
            .Build();
    }

    public static TraceRecord ModifierExplain(
        TraceId traceId,
        long tick,
        CausalityId? causality,
        string ownerId,
        string attributeId,
        string modifierId,
        string explanationStage,
        string detail,
        long durationTicks = 0,
        string? parentOperation = null)
    {
        TraceRecordBuilder builder = new(
            traceId,
            tick,
            TraceCategories.AttributeExplain,
            "modifier.explain",
            ownerId);
        if (causality is { } value)
        {
            builder.WithCausality(value);
        }

        return builder
            .WithModifierExplain(attributeId, modifierId, explanationStage, detail)
            .WithParentOperation(parentOperation)
            .WithDurationTicks(durationTicks)
            .Build();
    }

    private static string RequireText(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Value must not be null or whitespace.", paramName);
        }

        return value;
    }
}
