using System.Buffers.Binary;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;

namespace Gsr.Benchmarks.Core;

/// <summary>BENCH-EVENT-001: enqueue, metadata routing, causal rounds, DequeueBatch and hard backpressure.</summary>
public static class EventBenchmark
{
    public const string BenchmarkId = "BENCH-EVENT-001";
    public const string ShortName = "event";

    private const string DistributionVersion = "event-dataset-v1";
    private const int EventTypeCount = 8;
    private const int SourcePoolSize = 256;
    private const int CausalRoundCount = 8;
    private const int BackpressureProbeSlots = 65;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        CoreProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        WorldId world = new(0xB001, 0xE001);
        ObjectKindId sourceKind = ObjectKindId.Create("bench.event.source").Value;
        SchemaId payloadSchema = new("gsr.bench.event.payload");
        EventSchemaRegistry schemaRegistry = new(EventRequirement.Optional);
        EventTypeId[] types = new EventTypeId[EventTypeCount];
        DeterministicFold fold = new(seed);
        for (int index = 0; index < EventTypeCount; index++)
        {
            types[index] = new EventTypeId("gsr.bench.event.type" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Result<Unit> registered = schemaRegistry.Register(new EventTypeDescriptor(
                types[index],
                1,
                payloadSchema,
                index,
                index % 3,
                EventRequirement.Required));
            if (!registered.IsSuccess)
            {
                throw new InvalidOperationException("Event benchmark schema registration failed: " + registered.Error.Message);
            }

            fold.Add(index);
        }

        ObjectRef[] sources = new ObjectRef[SourcePoolSize];
        for (int index = 0; index < SourcePoolSize; index++)
        {
            Result<ObjectRef> source = ObjectRef.Create(world, sourceKind, new StableId(0xE100UL, checked((ulong)(index + 1))));
            if (!source.IsSuccess)
            {
                throw new InvalidOperationException("Event benchmark source creation failed: " + source.Error.Message);
            }

            sources[index] = source.Value;
            fold.Add(unchecked((long)source.Value.Id.Low));
        }

        int batchSize = profile.EventBatchPerTick;
        int capacity = batchSize + 64;
        StableId systemSourceId = new(0xE000UL, 1);
        TimeDomainId timeDomain = new("gsr.tick");
        CausalityId causality = new(new StableId(0xC000UL, 1));
        BoundedEventQueue queue = new(capacity, systemSourceId, schemaRegistry);

        int basePerRound = batchSize / CausalRoundCount;
        int remainder = batchSize % CausalRoundCount;

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-EVENT-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(batchSize);
        hashBuilder.AddInt32(capacity);
        hashBuilder.AddInt32(CausalRoundCount);
        hashBuilder.AddInt32(EventTypeCount);
        hashBuilder.AddInt32(SourcePoolSize);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        LatencyRecorder latency = new(measure);
        LatencyRecorder enqueueLatency = new(measure);
        LatencyRecorder dequeueLatency = new(measure);
        LatencyRecorder backpressureLatency = new(measure);
        MemorySlopeTracker memorySlope = new();

        long measuredEnqueued = 0;
        long measuredDequeued = 0;
        long measuredBackpressureRejections = 0;
        long measuredEvents = 0;
        double measuredTotalMs = 0;
        long queueBacklogPeak = 0;
        long nextSequence = 1;
        ProcessCounters measurementStart = default;
        ProcessCounters measurementEnd = default;
        bool hasStart = false;

        for (int iteration = 0; iteration < warmup + measure; iteration++)
        {
            bool measured = iteration >= warmup;
            if (measured && !hasStart)
            {
                measurementStart = ProcessCounters.Capture();
                hasStart = true;
            }

            long tick = iteration + 1;
            long tickStart = BenchClock.Now;

            long enqueueStart = BenchClock.Now;
            int sequenceInTick = 0;
            for (int round = 0; round < CausalRoundCount; round++)
            {
                int roundCount = basePerRound + (round < remainder ? 1 : 0);
                if (roundCount == 0)
                {
                    continue;
                }

                Result<IEventCapacityReservation> reserve = queue.ReserveCapacity(roundCount, (ushort)round);
                if (!reserve.IsSuccess)
                {
                    throw new InvalidOperationException("Event benchmark reservation failed: " + reserve.Error.Message);
                }

                EventEnvelope[] envelopes = new EventEnvelope[roundCount];
                for (int index = 0; index < roundCount; index++)
                {
                    long sequence = nextSequence++;
                    int sourceIndex = (int)(sequence % SourcePoolSize);
                    EventTypeId type = types[(int)(sequence % EventTypeCount)];
                    byte[] payload = new byte[16];
                    BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(0, 8), tick);
                    BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(8, 8), unchecked((ulong)sequence));
                    envelopes[index] = new EventEnvelope(
                        new EventId(new StableId(0xF000UL, unchecked((ulong)sequence))),
                        type,
                        world,
                        tick,
                        timeDomain,
                        tick,
                        sources[sourceIndex],
                        causality,
                        null,
                        (ushort)(sequence & 3),
                        0,
                        payloadSchema,
                        1,
                        payload);
                }

                Result<Unit> publish = reserve.Value.Publish(Array.AsReadOnly(envelopes));
                if (!publish.IsSuccess)
                {
                    throw new InvalidOperationException("Event benchmark publish failed: " + publish.Error.Message);
                }

                sequenceInTick += roundCount;
            }

            double enqueueMs = BenchClock.ElapsedMs(enqueueStart);

            int backlogAfterEnqueue = queue.Count;
            if (backlogAfterEnqueue > queueBacklogPeak)
            {
                queueBacklogPeak = backlogAfterEnqueue;
            }

            long backpressureStart = BenchClock.Now;
            Result<IEventCapacityReservation> probe = queue.ReserveCapacity(BackpressureProbeSlots, 0);
            bool probeRejected = false;
            if (probe.IsSuccess)
            {
                _ = probe.Value.Release();
            }
            else if (probe.Error.Code == ErrorCode.QueueCapacityExceeded)
            {
                probeRejected = true;
            }
            else
            {
                throw new InvalidOperationException("Event benchmark backpressure probe failed unexpectedly: " + probe.Error.Message);
            }

            double backpressureMs = BenchClock.ElapsedMs(backpressureStart);
            if (!probeRejected)
            {
                throw new InvalidOperationException("Hard event queue capacity backpressure did not reject an over-capacity reservation.");
            }

            long dequeueStart = BenchClock.Now;
            int dequeuedThisTick = 0;
            for (int round = 0; round < CausalRoundCount; round++)
            {
                int roundCount = basePerRound + (round < remainder ? 1 : 0);
                while (true)
                {
                    IReadOnlyList<EventEnvelope> batch = queue.DequeueBatch(roundCount, (ushort)round);
                    if (batch.Count == 0)
                    {
                        break;
                    }

                    dequeuedThisTick += batch.Count;
                    if (batch.Count < roundCount)
                    {
                        break;
                    }
                }
            }

            double dequeueMs = BenchClock.ElapsedMs(dequeueStart);
            if (queue.Count != 0)
            {
                throw new InvalidOperationException(
                    "Event queue retained " + queue.Count + " events after draining all causal rounds.");
            }

            if (dequeuedThisTick != sequenceInTick)
            {
                throw new InvalidOperationException(
                    "Dequeued event count " + dequeuedThisTick + " differs from enqueued count " + sequenceInTick + ".");
            }

            double totalMs = BenchClock.ElapsedMs(tickStart);
            if (measured)
            {
                latency.Add(totalMs);
                enqueueLatency.Add(enqueueMs);
                dequeueLatency.Add(dequeueMs);
                backpressureLatency.Add(backpressureMs);
                measuredEnqueued += sequenceInTick;
                measuredDequeued += dequeuedThisTick;
                measuredBackpressureRejections++;
                measuredEvents += dequeuedThisTick;
                measuredTotalMs += totalMs;
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
            }
        }

        measurementEnd = ProcessCounters.Capture();
        LatencyStats stats = latency.ToStats();
        double eventsPerSecond = measuredTotalMs > 0
            ? measuredEvents / (measuredTotalMs / 1000.0)
            : 0;
        GcMetrics gc = new()
        {
            Gen0Collections = measurementEnd.Gen0 - measurementStart.Gen0,
            Gen1Collections = measurementEnd.Gen1 - measurementStart.Gen1,
            Gen2Collections = measurementEnd.Gen2 - measurementStart.Gen2,
            AllocatedBytesTotal = measurementEnd.AllocatedBytes - measurementStart.AllocatedBytes,
            AllocatedBytesPerOp = measure > 0 ? (double)(measurementEnd.AllocatedBytes - measurementStart.AllocatedBytes) / measure : 0,
            AllocatedBytesPerTick = measure > 0 ? (double)(measurementEnd.AllocatedBytes - measurementStart.AllocatedBytes) / measure : 0,
            HeapBytesBefore = measurementStart.HeapBytes,
            HeapBytesAfter = measurementEnd.HeapBytes,
            WorkingSetBytesBefore = measurementStart.WorkingSetBytes,
            WorkingSetBytesAfter = measurementEnd.WorkingSetBytes,
            RetainedBytesDelta = measurementEnd.HeapBytes - measurementStart.HeapBytes,
            MemorySlopeBytesPerTick = memorySlope.ComputeBytesPerTick(),
            GcPauseMsDelta = measurementEnd.GcPauseMs - measurementStart.GcPauseMs,
            MemorySampleCount = memorySlope.SampleCount,
        };

        StageMetric[] stages =
        [
            new StageMetric { Stage = "enqueue_route", Latency = enqueueLatency.ToStats(), Count = measuredEnqueued, Notes = "ReserveCapacity + Publish through EventSchemaRegistry metadata" },
            new StageMetric { Stage = "backpressure_probe", Latency = backpressureLatency.ToStats(), Count = measuredBackpressureRejections, Notes = "over-capacity reservation rejected with QueueCapacityExceeded" },
            new StageMetric { Stage = "dequeue_causal_rounds", Latency = dequeueLatency.ToStats(), Count = measuredDequeued, Notes = "DequeueBatch drained across 8 causal rounds" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.",
            ["Use bucketed per-tick/per-round queues to reduce SortedSet comparisons", "Batch envelope creation and avoid per-event payload array allocation in the hot path"]);
        ScenarioMetrics metrics = new()
        {
            EventCount = measuredDequeued,
            EventEnqueued = measuredEnqueued,
            EventDequeued = measuredDequeued,
            EventBackpressureRejections = measuredBackpressureRejections,
            CausalRounds = CausalRoundCount,
            EventsPerSecond = eventsPerSecond,
            QueueBacklog = queue.Count,
            QueueBacklogPeak = queueBacklogPeak,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure",
            seed,
            datasetHash,
            measure,
            warmup,
            measure,
            stats,
            stages,
            metrics,
            gc,
            budget,
            [
                "Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.",
                "Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.",
            ],
            [
                "Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.",
                "Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.",
            ]);
    }
}
