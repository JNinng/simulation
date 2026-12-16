using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Benchmarks.Harness;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Fields.Contracts;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Storage.Abstractions;
using Gsr.Storage.Soa;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;

namespace Gsr.Benchmarks.EndToEnd;

internal readonly record struct SoakPosition(long X, long Y) : IComponentData;

internal readonly record struct SoakVelocity(long Dx, long Dy) : IComponentData;

/// <summary>BENCH-LONGRUN-001: long-running mixed tick loop checking memory slope, GC, queue backlog, timer and owned-resource orphans.</summary>
public static class LongRunBenchmark
{
    public const string BenchmarkId = "BENCH-LONGRUN-001";
    public const string ShortName = "lonrun";

    private const string DistributionVersion = "longrun-dataset-v1";
    private const int EntityCount = 512;
    private const int ActiveEntityUpdatesPerTick = 16;
    private const int TimerCount = 4;
    private const int EventCapacity = 64;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        ulong seed,
        long ticks)
    {
        if (ticks <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ticks), "Soak tick count must be positive.");
        }

        WorldId world = new(0xB007, 0xE007);
        ObjectKindId entityKind = ObjectKindId.Create("gsr.bench.soak.entity").Value;
        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-LONGRUN-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt64(ticks);
        hashBuilder.AddInt32(EntityCount);
        hashBuilder.AddInt32(ActiveEntityUpdatesPerTick);
        hashBuilder.AddInt32(TimerCount);
        hashBuilder.AddInt32(EventCapacity);
        DeterministicFold fold = new(seed);
        for (int index = 0; index < EntityCount; index++)
        {
            fold.Add(index);
        }

        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        using SoaEntityStore store = new(1);
        Ensure(store.RegisterComponent<SoakPosition>(new ComponentTypeId("soak.position")), "register position");
        Ensure(store.RegisterComponent<SoakVelocity>(new ComponentTypeId("soak.velocity")), "register velocity");
        RuntimeHandle[] activeHandles = new RuntimeHandle[ActiveEntityUpdatesPerTick];
        DeterministicRandom random = new(seed ^ 0x50A4UL);
        for (int index = 0; index < EntityCount; index++)
        {
            RuntimeHandle handle = Ensure(
                store.CreateEntity(new StableId(0x8000UL, checked((ulong)(index + 1)))),
                "create entity");
            Ensure(store.Set(handle, new SoakPosition(random.NextInt64(-1000, 1000), random.NextInt64(-1000, 1000))), "set position");
            Ensure(store.Set(handle, new SoakVelocity(index & 3, (index + 1) & 3)), "set velocity");
            if (index < activeHandles.Length)
            {
                activeHandles[index] = handle;
            }
        }

        QueryDescriptor query = new(
            [new ComponentTypeId("soak.position"), new ComponentTypeId("soak.velocity")],
            []);

        EventSchemaRegistry eventSchemas = new();
        EventTypeId soakEventType = new("gsr.bench.soak.event");
        SchemaId soakEventSchema = new("gsr.bench.soak.event-payload");
        Ensure(
            eventSchemas.Register(new EventTypeDescriptor(
                soakEventType,
                1,
                soakEventSchema,
                EventClassOrder: 0,
                Priority: 0,
                EventRequirement.Optional)),
            "register event schema");
        BoundedEventQueue eventQueue = new(EventCapacity, new StableId(0xE000UL, 1), eventSchemas);
        TimeDomainId tickDomain = new("gsr.tick");

        TimeDomainId timerDomain = new("gsr.bench.soak.time");
        TimerKindId timerKind = new("gsr.bench.soak.timer");
        TimerService timerService = new();
        Ensure(
            timerService.RegisterTimerKind(new TimerKindDescriptor(timerKind, OwnerMissingPolicy.Keep)),
            "register timer kind");
        long[] periods = [10, 50, 100, 997];
        for (int index = 0; index < TimerCount; index++)
        {
            long period = periods[index];
            Result<TimerId> scheduled = timerService.Schedule(new TimerRecord(
                new TimerId(new StableId(0x7400UL, checked((ulong)(index + 1)))),
                null,
                timerKind,
                timerDomain,
                period,
                period,
                TimerRepeatPolicy.FixedRate,
                TimerCatchUpPolicy.Coalesce,
                new SchemaId("gsr.bench.soak.timer-payload"),
                1,
                ReadOnlyMemory<byte>.Empty,
                false,
                index));
            Ensure(scheduled, "schedule timer");
        }

        AttributeRegistry attributeRegistry = new();
        AttributeId attributeId = new("soak.attr");
        Ensure(
            attributeRegistry.Register(new AttributeDefinition(
                attributeId,
                new SchemaId("gsr.bench.soak.attr.schema"),
                1,
                "gsr.unit.point",
                Fixed64.Zero,
                Fixed64.FromInt64(1_000_000),
                new AttributeValue(Fixed64.FromInt64(10), "gsr.unit.point"),
                Array.Empty<AttributeId>(),
                [new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 8)],
                EnableExplain: false)),
            "register attribute");
        ModifierStore modifierStore = new(attributeRegistry);
        ObjectRef soakTarget = Ensure(
            ObjectRef.Create(world, entityKind, new StableId(0x8000UL, 1)),
            "create soak target");
        AttributeKey attributeKey = new(soakTarget, attributeId);
        TimePoint created = new(tickDomain, 0);
        Result<Unit> baseModifierAdded = modifierStore.Add(new ModifierRecord(
            new ModifierId(new StableId(0x6400UL, 1)),
            attributeKey,
            ModifierOperation.FlatAdd,
            Fixed64.FromInt64(1),
            "flat",
            Priority: 0,
            Source: null,
            SourceDefinition: null,
            CreatedAt: created,
            ExpiresAt: null,
            IsActive: true,
            Version: 1));
        Ensure(baseModifierAdded, "add base modifier");
        AttributeCalculator calculator = new(attributeRegistry, modifierStore);

        FieldStore fieldStore = new();
        Result<FieldId> fieldIdResult = FieldId.Create("soak.field");
        Ensure(fieldIdResult, "create field id");
        FieldId soakField = fieldIdResult.Value;
        Ensure(
            fieldStore.RegisterField(new FieldDefinition(
                soakField,
                "gsr.unit.point",
                FieldNumericKind.Fixed64,
                1_000,
                16,
                IsSparse: false,
                Fixed64.Zero,
                Fixed64.FromInt64(100_000))),
            "register field");
        FieldChunkKey fieldChunk = new(soakField, 0, 0, 0);

        OwnedResourceLedger ownedLedger = new();
        StableId ownerInstanceId = new(0x1000UL, 1);

        int sampleInterval = (int)Math.Max(1L, ticks / 1_000L);
        LatencyRecorder latency = new((int)Math.Min(ticks, 2_000_000L));
        LatencyRecorder queryLatency = new();
        LatencyRecorder attributeLatency = new();
        LatencyRecorder ownedLatency = new();
        LatencyRecorder fieldLatency = new();
        MemorySlopeTracker slopeTracker = new();
        long queryCount = 0;
        long queryMatches = 0;
        long componentUpdates = 0;
        long eventsEnqueued = 0;
        long eventsDequeued = 0;
        long timerDue = 0;
        long attributeEvaluations = 0;
        long ownedResourceOps = 0;
        long fieldWrites = 0;
        long fieldReads = 0;
        long queueBacklogPeak = 0;
        long nextTempModifier = 2;
        long nextOwnedResource = 1;

        FullCollect();
        ProcessCounters startCounters = ProcessCounters.Capture();
        long retainedStart = GC.GetTotalMemory(forceFullCollection: false);

        for (long tick = 1; tick <= ticks; tick++)
        {
            long tickStart = BenchClock.Now;

            for (int index = 0; index < activeHandles.Length; index++)
            {
                RuntimeHandle handle = activeHandles[index];
                long x = tick + index;
                long y = (tick * 3) + (index & 7);
                Ensure(store.Set(handle, new SoakPosition(x, y)), "update position");
                Ensure(store.Set(handle, new SoakVelocity(x & 7, y & 7)), "update velocity");
                componentUpdates += 2;
            }

            if (tick % 100 == 0)
            {
                long queryStart = BenchClock.Now;
                IReadOnlyList<RuntimeHandle> matches = store.Query(query);
                queryLatency.Add(BenchClock.ElapsedMs(queryStart));
                queryCount++;
                queryMatches += matches.Count;
                if (matches.Count != EntityCount)
                {
                    throw new InvalidOperationException(
                        "Soak query returned " + matches.Count + " matches instead of " + EntityCount + ".");
                }
            }

            long eventStart = BenchClock.Now;
            Result<IEventCapacityReservation> reserve = eventQueue.ReserveCapacity(1, 0);
            Ensure(reserve, "reserve event slot");
            EventEnvelope envelope = new(
                new EventId(new StableId(0xF100UL, checked((ulong)tick))),
                soakEventType,
                world,
                tick,
                tickDomain,
                tick,
                Source: null,
                new CausalityId(new StableId(0xC100UL, 1)),
                ParentEvent: null,
                CausalDepth: 0,
                Sequence: 0,
                soakEventSchema,
                1,
                ReadOnlyMemory<byte>.Empty);
            Result<Unit> published = reserve.Value.Publish(new[] { envelope });
            Ensure(published, "publish event");
            int backlog = eventQueue.Count;
            if (backlog > queueBacklogPeak)
            {
                queueBacklogPeak = backlog;
            }

            IReadOnlyList<EventEnvelope> dequeued = eventQueue.DequeueBatch(1, 0);
            if (dequeued.Count != 1)
            {
                throw new InvalidOperationException("Soak event dequeue did not return the published event.");
            }

            eventsEnqueued++;
            eventsDequeued++;
            if (BenchClock.ElapsedMs(eventStart) < 0)
            {
                throw new InvalidOperationException("Impossible event timing sentinel.");
            }

            IReadOnlyList<TimerRecord> due = timerService.PopDue(timerDomain, tick, TimerCount * 2);
            timerDue += due.Count;

            if (tick % 100 == 0)
            {
                long attributeStart = BenchClock.Now;
                long modifierLow = nextTempModifier++;
                Result<Unit> tempAdd = modifierStore.Add(new ModifierRecord(
                    new ModifierId(new StableId(0x6400UL, checked((ulong)modifierLow))),
                    attributeKey,
                    ModifierOperation.FlatAdd,
                    Fixed64.One,
                    "flat",
                    Priority: 0,
                    Source: null,
                    SourceDefinition: null,
                    CreatedAt: created,
                    ExpiresAt: null,
                    IsActive: true,
                    Version: 1));
                Ensure(tempAdd, "add temporary modifier");
                Result<AttributeCalculation> calculation = calculator.Calculate(attributeKey, includeExplanation: false);
                if (!calculation.IsSuccess || calculation.Value.Explanation is not null)
                {
                    throw new InvalidOperationException(
                        "Soak attribute calculation failed: " +
                        (calculation.IsSuccess ? "unexpected explanation" : calculation.Error.Message));
                }

                Result<Unit> tempRemove = modifierStore.Remove(new ModifierId(new StableId(0x6400UL, checked((ulong)modifierLow))));
                Ensure(tempRemove, "remove temporary modifier");
                attributeLatency.Add(BenchClock.ElapsedMs(attributeStart));
                attributeEvaluations++;
            }

            if (tick % 500 == 0)
            {
                long fieldStart = BenchClock.Now;
                long version = fieldStore.GetChunkVersion(fieldChunk);
                Result<FieldWriteBatch> begin = fieldStore.BeginWrite(fieldChunk, version, "soak");
                Ensure(begin, "begin field write");
                using FieldWriteBatch batch = begin.Value;
                Result<Unit> add = batch.AddDelta(0, 0, 0, new Fixed64(1L << 16));
                Ensure(add, "field add delta");
                Result<Unit> commit = fieldStore.Commit(batch);
                Ensure(commit, "field commit");
                Result<Fixed64> read = fieldStore.Read(soakField, 0, 0, 0);
                Ensure(read, "field read");
                fieldLatency.Add(BenchClock.ElapsedMs(fieldStart));
                fieldWrites++;
                fieldReads++;
            }

            if (tick % 1_000 == 0)
            {
                long ownedStart = BenchClock.Now;
                OwnedResourceKey key = new(
                    ownerInstanceId,
                    "gsr.bench.soak.resource",
                    new StableId(0xA200UL, checked((ulong)nextOwnedResource++)));
                Result<Unit> ownedAdd = ownedLedger.Add(key);
                Ensure(ownedAdd, "owned resource add");
                Result<Unit> ownedRemove = ownedLedger.Remove(key);
                Ensure(ownedRemove, "owned resource remove");
                ownedLatency.Add(BenchClock.ElapsedMs(ownedStart));
                ownedResourceOps += 2;
            }

            latency.Add(BenchClock.ElapsedMs(tickStart));

            if (tick % sampleInterval == 0)
            {
                long heap = GC.GetTotalMemory(forceFullCollection: false);
                if (tick >= ticks / 2)
                {
                    slopeTracker.Add(tick, heap);
                }
            }
        }

        bool queueDrained = eventQueue.Count == 0;
        Result<TimerSnapshot> timerSnapshot = timerService.ExportSnapshot();
        if (!timerSnapshot.IsSuccess)
        {
            throw new InvalidOperationException("Soak timer snapshot export failed: " + timerSnapshot.Error.Message);
        }

        long timerPending = timerSnapshot.Value.Timers.Count;
        long timerOrphans = Math.Abs(timerPending - TimerCount);
        long ownedActive = ownedLedger.GetAllOwned().Count;
        long ownedOrphans = ownedActive;
        long fieldDirty = fieldStore.GetDirtyChunks().Count;
        if (fieldDirty < 0)
        {
            throw new InvalidOperationException("Impossible field dirty count sentinel.");
        }

        FullCollect();
        ProcessCounters endCounters = ProcessCounters.Capture();
        long retainedEnd = GC.GetTotalMemory(forceFullCollection: false);
        double slope = slopeTracker.ComputeBytesPerTick();
        long allocated = endCounters.AllocatedBytes - startCounters.AllocatedBytes;

        LatencyStats latencyStats = latency.ToStats();
        GcMetrics gc = new()
        {
            Gen0Collections = endCounters.Gen0 - startCounters.Gen0,
            Gen1Collections = endCounters.Gen1 - startCounters.Gen1,
            Gen2Collections = endCounters.Gen2 - startCounters.Gen2,
            AllocatedBytesTotal = allocated,
            AllocatedBytesPerOp = (double)allocated / ticks,
            AllocatedBytesPerTick = (double)allocated / ticks,
            HeapBytesBefore = retainedStart,
            HeapBytesAfter = retainedEnd,
            WorkingSetBytesBefore = startCounters.WorkingSetBytes,
            WorkingSetBytesAfter = endCounters.WorkingSetBytes,
            RetainedBytesDelta = retainedEnd - retainedStart,
            MemorySlopeBytesPerTick = slope,
            GcPauseMsDelta = endCounters.GcPauseMs - startCounters.GcPauseMs,
            MemorySampleCount = slopeTracker.SampleCount,
        };

        StageMetric[] stages =
        [
            new StageMetric { Stage = "tick_total", Latency = latencyStats, Count = ticks, Notes = "full mixed soak tick loop" },
            new StageMetric { Stage = "entity_query", Latency = queryLatency.ToStats(), Count = queryCount, Notes = "every 100 ticks" },
            new StageMetric { Stage = "attribute_eval", Latency = attributeLatency.ToStats(), Count = attributeEvaluations, Notes = "every 100 ticks" },
            new StageMetric { Stage = "field_update", Latency = fieldLatency.ToStats(), Count = fieldWrites, Notes = "every 500 ticks" },
            new StageMetric { Stage = "owned_resource_churn", Latency = ownedLatency.ToStats(), Count = ownedResourceOps, Notes = "add+remove every 1000 ticks" },
        ];

        bool soakProfile = context.Profile == "soak";
        BudgetInfo budget;
        if (!soakProfile)
        {
            budget = ProfileBudget.NotRun(
                "non-soak profile run: soak invariants are reported but not asserted against soak budget.",
                "Memory slope and orphan checks are evaluated only for profile soak.",
                []);
        }
        else
        {
            bool pass = queueDrained &&
                timerOrphans == 0 &&
                ownedOrphans == 0 &&
                slope <= EndToEndProfiles.MaxSoakHeapSlopeBytesPerTick;
            string reason = string.Create(
                CultureInfo.InvariantCulture,
                $"Soak checks: ticks={ticks}; queueDrained={queueDrained}; timerPending={timerPending}/{TimerCount}; " +
                $"timerOrphans={timerOrphans}; ownedResourceOrphans={ownedOrphans}; " +
                $"heapSlope={slope:F6} bytes/tick (limit {EndToEndProfiles.MaxSoakHeapSlopeBytesPerTick:F1}); " +
                $"retainedDelta={retainedEnd - retainedStart} bytes.");
            budget = ProfileBudget.Result(
                pass,
                EndToEndProfiles.MaxSoakHeapSlopeBytesPerTick,
                0,
                reason,
                "Heap slope measures steady-state GC heap growth; any positive slope above the limit indicates retained allocation or resource accumulation.",
                ["Check timer seen-id tombstones, event idempotency caches and owned-resource indexes for unbounded growth", "Verify long-lived queues and caches evict or bound entries"]);
        }

        ScenarioMetrics metrics = new()
        {
            EntityCount = EntityCount,
            ActiveEntityCount = ActiveEntityUpdatesPerTick,
            QueryCount = queryCount,
            QueryMatchCount = queryMatches,
            ComponentUpdates = componentUpdates,
            EventCount = eventsDequeued,
            EventEnqueued = eventsEnqueued,
            EventDequeued = eventsDequeued,
            QueueBacklog = eventQueue.Count,
            QueueBacklogPeak = queueBacklogPeak,
            TimerCount = TimerCount,
            TimerScheduled = TimerCount,
            TimerDue = timerDue,
            TimerPending = timerPending,
            TimerOrphans = timerOrphans,
            ModifierCount = 1,
            AttributeEvaluationCount = attributeEvaluations,
            FieldChunkCount = 1,
            FieldDirtyChunkCount = fieldDirty,
            FieldReadCount = fieldReads,
            FieldWriteCount = fieldWrites,
            OwnedResourceActive = ownedActive,
            OwnedResourceOrphans = ownedOrphans,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "Long-run mixed soak: Soa entities, events, timers, attributes, field chunks, owned resources",
            seed,
            datasetHash,
            ticks,
            0,
            (int)Math.Min(ticks, int.MaxValue),
            latencyStats,
            stages,
            metrics,
            gc,
            budget,
            [
                "Each tick updates 16 active entities, round-trips one event through BoundedEventQueue, drains due timers, and periodically exercises queries, attributes, field chunks and owned resources.",
                "Timer pending count and owned-resource ledger are checked after the run for orphans; event queue must drain to zero.",
                "Memory slope is computed by linear regression over heap samples from the second half of the run after a full collection before and after measurement.",
                "RetainedBytesDelta includes benchmark-owned measurement buffers (stage latency recorders and slope samples) and runtime caches in addition to simulation state; the steady-state slope is the primary leak signal.",
            ],
            [
                "Default soak profile targets 1,000,000 ticks; use --ticks to run shorter smoke durations.",
                "Soak workload is intentionally lightweight per tick so 1M ticks complete in a bounded single-process run; it is not a substitute for P0/P1/P2 scenario latency budgets.",
                "GcPauseMsDelta includes the explicit full collections performed for retained-memory measurement.",
            ]);
    }

    private static void FullCollect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void Ensure(Result<Unit> result, string operation)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("Soak operation '" + operation + "' failed: " + result.Error.Message);
        }
    }

    private static T Ensure<T>(Result<T> result, string operation)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("Soak operation '" + operation + "' failed: " + result.Error.Message);
        }

        return result.Value;
    }
}
