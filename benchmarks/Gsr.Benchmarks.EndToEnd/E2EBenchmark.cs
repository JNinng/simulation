using System.Buffers.Binary;
using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Domains.Combat.Contracts;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Rules.Abstractions;
using Gsr.Sample.FireToFertility;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;

namespace Gsr.Benchmarks.EndToEnd;

/// <summary>BENCH-E2E-001: scaled Fire-to-Fertility chain with fixed initial snapshots, timers, event queue routing, and season/crop settlement.</summary>
public static class E2EBenchmark
{
    public const string BenchmarkId = "BENCH-E2E-001";
    public const string ShortName = "e2e";

    private const string DistributionVersion = "e2e-dataset-v1";
    private const string TimerKindValue = "gsr.bench.e2e.timer";
    private const string TimerSchemaValue = "gsr.bench.e2e.timer-payload";
    private const string SeasonEventTypeValue = "gsr.bench.e2e.season-tick";
    private const string SeasonEventSchemaValue = "gsr.bench.e2e.season-payload";
    private const long FireDamage = 10;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        EndToEndProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        WorldId[] worldIds = new WorldId[profile.WorldCount];
        ulong[] worldSeeds = new ulong[profile.WorldCount];
        ObjectRef[] sourceRefs = new ObjectRef[profile.WorldCount];
        ObjectRef[] targetRefs = new ObjectRef[profile.WorldCount];
        FireToFertilitySnapshot[] initialSnapshots = new FireToFertilitySnapshot[profile.WorldCount];
        ObjectKindId actorKind = ObjectKindId.Create("gsr.test.actor").Value;
        DeterministicFold fold = new(seed);

        for (int index = 0; index < profile.WorldCount; index++)
        {
            WorldId worldId = new(0xB006, checked((ulong)(index + 1)));
            worldIds[index] = worldId;
            ulong worldSeed = unchecked(seed ^ ((ulong)(index + 1) * 0x9E3779B97F4A7C15UL));
            worldSeeds[index] = worldSeed;
            Result<ObjectRef> source = ObjectRef.Create(worldId, actorKind, new StableId(0x2001UL, 1));
            Result<ObjectRef> target = ObjectRef.Create(worldId, actorKind, new StableId(0x2001UL, 2));
            if (!source.IsSuccess || !target.IsSuccess)
            {
                throw new InvalidOperationException("E2E benchmark actor ref creation failed.");
            }

            sourceRefs[index] = source.Value;
            targetRefs[index] = target.Value;
            FireToFertilityConfig config = new(
                worldId,
                worldSeed,
                RuleDslOverride: null,
                FireDamageAmount: Fixed64.FromInt64(FireDamage),
                SeasonTick: profile.SeasonTick);
            Result<FireToFertilityScenario> created = FireToFertilityScenario.Create(config);
            if (!created.IsSuccess)
            {
                throw new InvalidOperationException("E2E benchmark scenario creation failed: " + created.Error.Message);
            }

            initialSnapshots[index] = created.Value.SaveSnapshot();
            fold.Add(worldId.High);
            fold.Add(worldId.Low);
            fold.Add(worldSeed);
            fold.Add(sourceRefs[index].Id.Low);
            fold.Add(targetRefs[index].Id.Low);
        }

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-E2E-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.WorldCount);
        hashBuilder.AddInt32(profile.DamagePacketsPerWorld);
        hashBuilder.AddInt32(profile.TimersPerWorld);
        hashBuilder.AddInt64(profile.SeasonTick);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        TimeDomainId timerDomain = new("gsr.e2e.time");
        SchemaId timerSchema = new(TimerSchemaValue);
        EventTypeId seasonEventType = new(SeasonEventTypeValue);
        SchemaId seasonEventSchema = new(SeasonEventSchemaValue);
        EventSchemaRegistry eventSchemas = new();
        Result<Unit> eventSchemaRegistered = eventSchemas.Register(new EventTypeDescriptor(
            seasonEventType,
            1,
            seasonEventSchema,
            EventClassOrder: 0,
            Priority: 0,
            EventRequirement.Required));
        if (!eventSchemaRegistered.IsSuccess)
        {
            throw new InvalidOperationException("E2E benchmark event schema registration failed: " + eventSchemaRegistered.Error.Message);
        }

        LatencyRecorder latency = new(measure);
        LatencyRecorder resetLatency = new(measure);
        LatencyRecorder timerScheduleLatency = new(measure);
        LatencyRecorder damageLatency = new(measure);
        LatencyRecorder timerPopLatency = new(measure);
        LatencyRecorder queuePublishLatency = new(measure);
        LatencyRecorder queueDequeueLatency = new(measure);
        LatencyRecorder seasonLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        ProcessCounters measurementStart = default;
        ProcessCounters measurementEnd = default;
        bool hasStart = false;

        long finalEventCount = 0;
        long finalDamageCount = 0;
        long finalSeasonEventCount = 0;
        long finalPlotCount = 0;
        long finalCropCount = 0;
        long finalActivationCount = 0;
        long finalCommandProposed = 0;
        long finalCommandCommitted = 0;
        long finalCommandRejected = 0;
        long finalTimerDue = 0;
        long finalQueueBacklogPeak = 0;

        for (int iteration = 0; iteration < warmup + measure; iteration++)
        {
            bool measured = iteration >= warmup;

            long resetStart = BenchClock.Now;
            FireToFertilityScenario[] scenarios = new FireToFertilityScenario[profile.WorldCount];
            for (int index = 0; index < profile.WorldCount; index++)
            {
                Result<FireToFertilityScenario> restored = FireToFertilityScenario.LoadSnapshot(initialSnapshots[index]);
                if (!restored.IsSuccess)
                {
                    throw new InvalidOperationException(
                        "E2E benchmark initial snapshot restore failed: " + restored.Error.Message);
                }

                scenarios[index] = restored.Value;
            }

            double resetMs = BenchClock.ElapsedMs(resetStart);
            if (measured && !hasStart)
            {
                measurementStart = ProcessCounters.Capture();
                hasStart = true;
            }

            long scriptStart = BenchClock.Now;

            long timerScheduleStart = BenchClock.Now;
            TimerService timerService = new();
            Result<Unit> kindRegistered = timerService.RegisterTimerKind(new TimerKindDescriptor(
                new TimerKindId(TimerKindValue),
                OwnerMissingPolicy.Keep));
            if (!kindRegistered.IsSuccess)
            {
                throw new InvalidOperationException("E2E benchmark timer kind registration failed: " + kindRegistered.Error.Message);
            }

            long nextTimerId = 1;
            long nextTimerSequence = 0;
            for (int worldIndex = 0; worldIndex < profile.WorldCount; worldIndex++)
            {
                for (int timerIndex = 0; timerIndex < profile.TimersPerWorld; timerIndex++)
                {
                    byte[] timerPayload = new byte[sizeof(int)];
                    BinaryPrimitives.WriteInt32LittleEndian(timerPayload, worldIndex);
                    bool seasonTimer = timerIndex == 0;
                    long due = seasonTimer
                        ? profile.SeasonTick
                        : profile.SeasonTick + 1_000L + ((long)timerIndex * 100L);
                    TimerRecord record = new(
                        new TimerId(new StableId(0x7300UL, checked((ulong)nextTimerId++))),
                        null,
                        new TimerKindId(TimerKindValue),
                        timerDomain,
                        due,
                        null,
                        TimerRepeatPolicy.OneShot,
                        TimerCatchUpPolicy.Coalesce,
                        timerSchema,
                        1,
                        new ReadOnlyMemory<byte>(timerPayload),
                        false,
                        checked((int)nextTimerSequence++));
                    Result<TimerId> scheduled = timerService.Schedule(record);
                    if (!scheduled.IsSuccess)
                    {
                        throw new InvalidOperationException("E2E benchmark timer schedule failed: " + scheduled.Error.Message);
                    }
                }
            }

            double timerScheduleMs = BenchClock.ElapsedMs(timerScheduleStart);

            long damageStart = BenchClock.Now;
            long damageEvents = 0;
            long commandProposed = 0;
            long commandRejected = 0;
            for (int damageIndex = 0; damageIndex < profile.DamagePacketsPerWorld; damageIndex++)
            {
                long tick = damageIndex + 1;
                for (int worldIndex = 0; worldIndex < profile.WorldCount; worldIndex++)
                {
                    CausalityId causality = new(new StableId(
                        0x9001UL + (ulong)worldIndex,
                        checked((ulong)(damageIndex + 1))));
                    DamagePacket packet = new(
                        sourceRefs[worldIndex],
                        targetRefs[worldIndex],
                        [new DamageComponent(new DamageTypeId("fire"), Fixed64.FromInt64(FireDamage), Fixed64.Zero)],
                        causality,
                        AttackSource: null,
                        TransferDepth: 0);
                    Result<FireToFertilityDamageStep> step = scenarios[worldIndex].DeliverDamage(packet, tick);
                    if (!step.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            "E2E benchmark damage delivery failed: " + step.Error.Message);
                    }

                    if (!step.Value.DamageResult.Succeeded)
                    {
                        throw new InvalidOperationException(
                            "E2E benchmark damage resolution failed: " + step.Value.DamageResult.Reason);
                    }

                    damageEvents += step.Value.DamageResult.DamageEvents.Count;
                    commandProposed += step.Value.Commands.Count;
                    commandRejected += CountRejectedDiagnostics(step.Value.Diagnostics);
                }
            }

            double damageMs = BenchClock.ElapsedMs(damageStart);

            long timerPopStart = BenchClock.Now;
            IReadOnlyList<TimerRecord> dueTimers = timerService.PopDue(
                timerDomain,
                profile.SeasonTick,
                profile.WorldCount * profile.TimersPerWorld);
            double timerPopMs = BenchClock.ElapsedMs(timerPopStart);

            long queuePublishStart = BenchClock.Now;
            int queueCapacity = Math.Max(8, profile.WorldCount * 2);
            BoundedEventQueue eventQueue = new(queueCapacity, new StableId(0xE000UL, 1), eventSchemas);
            EventEnvelope[] seasonEnvelopes = new EventEnvelope[dueTimers.Count];
            for (int index = 0; index < dueTimers.Count; index++)
            {
                TimerRecord fired = dueTimers[index];
                if (fired.Payload.Length != sizeof(int))
                {
                    throw new InvalidOperationException("E2E benchmark timer payload length is invalid.");
                }

                int worldIndex = BinaryPrimitives.ReadInt32LittleEndian(fired.Payload.Span);
                byte[] payload = new byte[sizeof(int)];
                BinaryPrimitives.WriteInt32LittleEndian(payload, worldIndex);
                seasonEnvelopes[index] = new EventEnvelope(
                    new EventId(new StableId(0xE700UL, checked((ulong)(worldIndex + 1)))),
                    seasonEventType,
                    worldIds[worldIndex],
                    profile.SeasonTick,
                    timerDomain,
                    profile.SeasonTick,
                    Source: null,
                    new CausalityId(new StableId(0xC700UL, checked((ulong)(worldIndex + 1)))),
                    ParentEvent: null,
                    CausalDepth: 0,
                    Sequence: 0,
                    seasonEventSchema,
                    1,
                    payload);
            }

            Result<IEventCapacityReservation> reserve = eventQueue.ReserveCapacity(seasonEnvelopes.Length, 0);
            if (!reserve.IsSuccess)
            {
                throw new InvalidOperationException("E2E benchmark event reservation failed: " + reserve.Error.Message);
            }

            Result<Unit> publish = reserve.Value.Publish(seasonEnvelopes);
            if (!publish.IsSuccess)
            {
                throw new InvalidOperationException("E2E benchmark event publish failed: " + publish.Error.Message);
            }

            long queueBacklogPeak = eventQueue.Count;
            double queuePublishMs = BenchClock.ElapsedMs(queuePublishStart);

            long queueDequeueStart = BenchClock.Now;
            IReadOnlyList<EventEnvelope> dequeued = eventQueue.DequeueBatch(seasonEnvelopes.Length, 0);
            double queueDequeueMs = BenchClock.ElapsedMs(queueDequeueStart);
            if (dequeued.Count != dueTimers.Count || eventQueue.Count != 0)
            {
                throw new InvalidOperationException("E2E benchmark event queue drain mismatch.");
            }

            long seasonStart = BenchClock.Now;
            long seasonEvents = 0;
            for (int index = 0; index < dequeued.Count; index++)
            {
                EventEnvelope envelope = dequeued[index];
                if (envelope.Payload.Length != sizeof(int))
                {
                    throw new InvalidOperationException("E2E benchmark season event payload length is invalid.");
                }

                int worldIndex = BinaryPrimitives.ReadInt32LittleEndian(envelope.Payload.Span);
                Result<FireToFertilitySeasonStep> seasonStep = scenarios[worldIndex].ProcessSeasonBoundary(profile.SeasonTick);
                if (!seasonStep.IsSuccess)
                {
                    throw new InvalidOperationException(
                        "E2E benchmark season boundary failed: " + seasonStep.Error.Message);
                }

                seasonEvents += seasonStep.Value.SeasonEvents.Count;
                commandProposed += seasonStep.Value.Commands.Count;
                commandRejected += CountRejectedDiagnostics(seasonStep.Value.Diagnostics);
            }

            double seasonMs = BenchClock.ElapsedMs(seasonStart);
            double scriptMs = BenchClock.ElapsedMs(scriptStart);

            if (seasonEvents < 0)
            {
                throw new InvalidOperationException("Impossible season event sentinel.");
            }

            if (measured)
            {
                latency.Add(scriptMs);
                resetLatency.Add(resetMs);
                timerScheduleLatency.Add(timerScheduleMs);
                damageLatency.Add(damageMs);
                timerPopLatency.Add(timerPopMs);
                queuePublishLatency.Add(queuePublishMs);
                queueDequeueLatency.Add(queueDequeueMs);
                seasonLatency.Add(seasonMs);

                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);

                if (iteration == warmup + measure - 1)
                {
                    long eventTotal = 0;
                    long damageTotal = 0;
                    long plotTotal = 0;
                    long cropTotal = 0;
                    long activationTotal = 0;
                    for (int worldIndex = 0; worldIndex < scenarios.Length; worldIndex++)
                    {
                        FireToFertilityResult result = scenarios[worldIndex].BuildResult();
                        eventTotal += result.Events.Count;
                        damageTotal += result.DamageEvents.Count;
                        plotTotal += result.Plots.Count;
                        cropTotal += result.CropQualities.Count;
                        activationTotal += result.ActivationCount;
                    }

                    finalEventCount = eventTotal;
                    finalDamageCount = damageTotal;
                    finalSeasonEventCount = seasonEvents;
                    finalPlotCount = plotTotal;
                    finalCropCount = cropTotal;
                    finalActivationCount = activationTotal;
                    finalCommandProposed = commandProposed;
                    long accepted = commandProposed - commandRejected;
                    finalCommandCommitted = accepted < 0 ? 0 : accepted;
                    finalCommandRejected = commandRejected;
                    finalTimerDue = dueTimers.Count;
                    finalQueueBacklogPeak = queueBacklogPeak;
                }

                if (damageEvents < 0)
                {
                    throw new InvalidOperationException("Impossible damage event sentinel.");
                }
            }
        }

        measurementEnd = ProcessCounters.Capture();
        LatencyStats stats = latency.ToStats();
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
            new StageMetric { Stage = "snapshot_reset_restore", Latency = resetLatency.ToStats(), Count = (long)profile.WorldCount * measure, Notes = "LoadSnapshot per world from fixed initial snapshot; excluded from script latency budget" },
            new StageMetric { Stage = "timer_schedule", Latency = timerScheduleLatency.ToStats(), Count = (long)profile.WorldCount * profile.TimersPerWorld, Notes = "TimerService schedule of season and far timers" },
            new StageMetric { Stage = "damage_combat_rule_agriculture", Latency = damageLatency.ToStats(), Count = (long)profile.WorldCount * profile.DamagePacketsPerWorld * measure, Notes = "DeliverDamage: combat pipeline -> rule -> spatial targets -> soil commands -> commit" },
            new StageMetric { Stage = "timer_pop_due", Latency = timerPopLatency.ToStats(), Count = finalTimerDue, Notes = "TimerService.PopDue for same-bucket season timers" },
            new StageMetric { Stage = "event_queue_publish", Latency = queuePublishLatency.ToStats(), Count = finalTimerDue, Notes = "ReserveCapacity + Publish into BoundedEventQueue" },
            new StageMetric { Stage = "event_queue_dequeue", Latency = queueDequeueLatency.ToStats(), Count = finalTimerDue, Notes = "DequeueBatch causal round 0" },
            new StageMetric { Stage = "season_boundary_crop", Latency = seasonLatency.ToStats(), Count = finalTimerDue, Notes = "ProcessSeasonBoundary: calendar season event -> crop processing commands -> crop quality" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "Illustrative scaled E2E script cycle across all worlds; hot path is repeated rule evaluation, spatial target resolution, soil transactions, and crop season settlement per world.",
            ["Batch seasonal crop processing across plots instead of per-world handler chains", "Reuse spatial query results across repeated fire events on the same target in a tick", "Parallelize independent worlds only after preserving single-writer per-world determinism"]);
        ScenarioMetrics metrics = new()
        {
            WorldCount = profile.WorldCount,
            PlotCount = finalPlotCount,
            EventCount = finalEventCount,
            DamageEventCount = finalDamageCount,
            SeasonEventCount = finalSeasonEventCount,
            CropQualityCount = finalCropCount,
            RuleInstanceCount = profile.WorldCount,
            RulePlanCount = profile.WorldCount,
            RuleWakeupCount = finalActivationCount,
            RuleCommandCount = finalActivationCount,
            TimerCount = (long)profile.WorldCount * profile.TimersPerWorld,
            TimerScheduled = (long)profile.WorldCount * profile.TimersPerWorld,
            TimerDue = finalTimerDue,
            TimerPending = (long)profile.WorldCount * (profile.TimersPerWorld - 1),
            QueueBacklog = 0,
            QueueBacklogPeak = finalQueueBacklogPeak,
            CommandProposed = finalCommandProposed,
            CommandCommitted = finalCommandCommitted,
            CommandRejected = finalCommandRejected,
            CommandConflict = 0,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "Scaled Fire-to-Fertility E2E: combat -> rule -> agriculture -> season timer -> event queue -> crop quality",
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
                "Each world is restored from a fixed initial snapshot before every iteration; reset restore latency is reported separately and excluded from script latency.",
                "Damage delivery runs the real FireToFertilityScenario DeliverDamage chain; season boundaries are triggered through real TimerService timers and routed through a real BoundedEventQueue.",
                "Metric counts (events, plots, crops, commands, timers due, queue peak) are from the final measured script cycle.",
            ],
            [
                "FireToFertilityScenario fixes two plots per world; scale is achieved by composing independent worlds, each with its own world identity, rule instance, plots and timers.",
                "Primary latency measures one complete script cycle across all worlds (all damage packets plus season boundary), not a single 16.7ms tick; comparison with P0/P1/P2 tick budgets is therefore conservative.",
                "The sample scenario class does not expose per-stage instrumentation; stage boundaries are measured around its public methods plus timer/queue stages.",
            ]);
    }

    private static long CountRejectedDiagnostics(IReadOnlyList<RuleDiagnostic> diagnostics)
    {
        long count = 0;
        for (int index = 0; index < diagnostics.Count; index++)
        {
            if (string.Equals(diagnostics[index].Code, "COMMAND_REJECTED", StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }
}
