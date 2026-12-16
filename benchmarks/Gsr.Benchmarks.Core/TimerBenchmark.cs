using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;

namespace Gsr.Benchmarks.Core;

/// <summary>BENCH-TIMER-001: mixed short/far timers, concentrated same-bucket expiry, CatchUp/Coalesce/Skip.</summary>
public static class TimerBenchmark
{
    public const string BenchmarkId = "BENCH-TIMER-001";
    public const string ShortName = "timer";

    private const string DistributionVersion = "timer-dataset-v2";
    private const long InitialNow = 1_000_000_000L;
    private const long TickStep = 1_000L;
    private const long FarOffset = 1_000_000_000L;
    private const long PeriodUnits = 100L;
    private const int FixedCatchUpCount = 4;
    private const int FixedCoalesceCount = 4;
    private const int FixedSkipCount = 4;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        CoreProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        TimeDomainId domain = new("gsr.bench.time");
        TimerKindId timerKind = new("gsr.bench.timer");
        SchemaId schema = new("gsr.bench.timer");
        TimerService service = new();
        Result<Unit> kindRegistered = service.RegisterTimerKind(new TimerKindDescriptor(timerKind, OwnerMissingPolicy.Remove));
        if (!kindRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Timer benchmark kind registration failed: " + kindRegistered.Error.Message);
        }

        long nextTimerId = 1;
        long nextSequence = 0;
        long totalScheduled = 0;
        DeterministicFold fold = new(seed);
        for (int index = 0; index < profile.TimerInitial; index++)
        {
            long due = InitialNow + FarOffset + ((long)index * PeriodUnits);
            TimerRecord record = new(
                new TimerId(new StableId(0x7100UL, checked((ulong)nextTimerId++))),
                null,
                timerKind,
                domain,
                due,
                null,
                TimerRepeatPolicy.OneShot,
                TimerCatchUpPolicy.Coalesce,
                schema,
                1,
                ReadOnlyMemory<byte>.Empty,
                false,
                checked((int)nextSequence++));
            Result<TimerId> scheduled = service.Schedule(record);
            if (!scheduled.IsSuccess)
            {
                throw new InvalidOperationException("Timer benchmark initial schedule failed: " + scheduled.Error.Message);
            }

            totalScheduled++;
            fold.Add(due);
            if ((index & 1023) == 0)
            {
                fold.Add(nextTimerId);
            }
        }

        ScheduleFixedRepeating(
            service,
            ref nextTimerId,
            ref nextSequence,
            ref totalScheduled,
            timerKind,
            domain,
            schema,
            TimerCatchUpPolicy.CatchUp,
            FixedCatchUpCount,
            InitialNow - (PeriodUnits * 2));
        ScheduleFixedRepeating(
            service,
            ref nextTimerId,
            ref nextSequence,
            ref totalScheduled,
            timerKind,
            domain,
            schema,
            TimerCatchUpPolicy.Coalesce,
            FixedCoalesceCount,
            InitialNow - (PeriodUnits * 10));
        ScheduleFixedRepeating(
            service,
            ref nextTimerId,
            ref nextSequence,
            ref totalScheduled,
            timerKind,
            domain,
            schema,
            TimerCatchUpPolicy.Skip,
            FixedSkipCount,
            InitialNow - (PeriodUnits * 5));

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-TIMER-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.TimerInitial);
        hashBuilder.AddInt32(profile.TimerBatchPerTick);
        hashBuilder.AddInt64(InitialNow);
        hashBuilder.AddInt64(TickStep);
        hashBuilder.AddInt64(PeriodUnits);
        hashBuilder.AddInt32(FixedCatchUpCount);
        hashBuilder.AddInt32(FixedCoalesceCount);
        hashBuilder.AddInt32(FixedSkipCount);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        LatencyRecorder latency = new(measure);
        LatencyRecorder scheduleLatency = new(measure);
        LatencyRecorder popDueLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        long activeCount = totalScheduled;
        long measuredDue = 0;
        long measuredCatchUp = 0;
        long measuredCoalesce = 0;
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

            long now = InitialNow + ((long)iteration * TickStep);
            long tickStart = BenchClock.Now;

            long scheduleStart = BenchClock.Now;
            for (int index = 0; index < profile.TimerBatchPerTick; index++)
            {
                TimerRecord record;
                if ((index & 1) == 0)
                {
                    record = CreateOneShot(nextTimerId++, nextSequence++, timerKind, domain, now, schema);
                }
                else
                {
                    long farDue = now + FarOffset + ((long)((index * 131) % 100_000) * PeriodUnits);
                    record = CreateOneShot(nextTimerId++, nextSequence++, timerKind, domain, farDue, schema);
                }

                Result<TimerId> scheduled = service.Schedule(record);
                if (!scheduled.IsSuccess)
                {
                    throw new InvalidOperationException("Timer benchmark schedule failed: " + scheduled.Error.Message);
                }

                activeCount++;
                totalScheduled++;
            }

            double scheduleMs = BenchClock.ElapsedMs(scheduleStart);

            long popStart = BenchClock.Now;
            int maxDue = profile.TimerBatchPerTick * 2;
            IReadOnlyList<TimerRecord> due = service.PopDue(domain, now, maxDue);
            if (due.Count >= maxDue)
            {
                throw new InvalidOperationException(
                    "Timer benchmark PopDue reached its maxCount cap; due workload exceeds test capacity.");
            }

            int dueCount = due.Count;
            for (int index = 0; index < due.Count; index++)
            {
                TimerRecord fired = due[index];
                if (fired.RepeatPolicy == TimerRepeatPolicy.OneShot)
                {
                    activeCount--;
                }
                else if (fired.RepeatPolicy == TimerRepeatPolicy.FixedRate)
                {
                    if (fired.CatchUpPolicy == TimerCatchUpPolicy.CatchUp)
                    {
                        measuredCatchUp++;
                    }
                    else if (fired.CatchUpPolicy == TimerCatchUpPolicy.Coalesce)
                    {
                        measuredCoalesce++;
                    }
                }
            }

            double popMs = BenchClock.ElapsedMs(popStart);
            double totalMs = BenchClock.ElapsedMs(tickStart);
            if (measured)
            {
                latency.Add(totalMs);
                scheduleLatency.Add(scheduleMs);
                popDueLatency.Add(popMs);
                measuredDue += dueCount;
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
            }
        }

        measurementEnd = ProcessCounters.Capture();
        Result<TimerSnapshot> snapshot = service.ExportSnapshot();
        if (!snapshot.IsSuccess)
        {
            throw new InvalidOperationException("Timer benchmark snapshot export failed: " + snapshot.Error.Message);
        }

        long actualPending = snapshot.Value.Timers.Count;
        long orphanCount = Math.Abs(actualPending - activeCount);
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
            new StageMetric { Stage = "schedule", Latency = scheduleLatency.ToStats(), Count = (long)profile.TimerBatchPerTick * measure, Notes = "short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup" },
            new StageMetric { Stage = "pop_due", Latency = popDueLatency.ToStats(), Count = measuredDue, Notes = "same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.",
            ["Replace the single SortedSet with timing-wheel buckets for large pending sets", "Avoid copying payload memory per timer when payloads are empty"]);
        ScenarioMetrics metrics = new()
        {
            TimerCount = totalScheduled,
            TimerScheduled = (long)profile.TimerBatchPerTick * measure,
            TimerDue = measuredDue,
            TimerPending = actualPending,
            TimerOrphans = orphanCount,
            TimerCatchUpEmissions = measuredCatchUp,
            TimerCoalesceEmissions = measuredCoalesce,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip",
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
                "Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.",
                "Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.",
                "TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.",
            ],
            [
                "Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.",
                "Timer payload bytes are empty in this scenario; payload copy cost is not exercised.",
            ]);
    }

    private static void ScheduleFixedRepeating(
        TimerService service,
        ref long nextTimerId,
        ref long nextSequence,
        ref long totalScheduled,
        TimerKindId timerKind,
        TimeDomainId domain,
        SchemaId schema,
        TimerCatchUpPolicy catchUpPolicy,
        int count,
        long dueUnits)
    {
        for (int index = 0; index < count; index++)
        {
            TimerRecord record = CreateRepeating(
                nextTimerId++,
                nextSequence++,
                timerKind,
                domain,
                dueUnits + index,
                catchUpPolicy,
                schema);
            Result<TimerId> scheduled = service.Schedule(record);
            if (!scheduled.IsSuccess)
            {
                throw new InvalidOperationException("Timer benchmark fixed repeating schedule failed: " + scheduled.Error.Message);
            }

            totalScheduled++;
        }
    }

    private static TimerRecord CreateOneShot(
        long timerId,
        long sequence,
        TimerKindId timerKind,
        TimeDomainId domain,
        long dueUnits,
        SchemaId schema)
    {
        return new TimerRecord(
            new TimerId(new StableId(0x7100UL, checked((ulong)timerId))),
            null,
            timerKind,
            domain,
            dueUnits,
            null,
            TimerRepeatPolicy.OneShot,
            TimerCatchUpPolicy.Coalesce,
            schema,
            1,
            ReadOnlyMemory<byte>.Empty,
            false,
            checked((int)sequence));
    }

    private static TimerRecord CreateRepeating(
        long timerId,
        long sequence,
        TimerKindId timerKind,
        TimeDomainId domain,
        long dueUnits,
        TimerCatchUpPolicy catchUpPolicy,
        SchemaId schema)
    {
        return new TimerRecord(
            new TimerId(new StableId(0x7100UL, checked((ulong)timerId))),
            null,
            timerKind,
            domain,
            dueUnits,
            PeriodUnits,
            TimerRepeatPolicy.FixedRate,
            catchUpPolicy,
            schema,
            1,
            ReadOnlyMemory<byte>.Empty,
            false,
            checked((int)sequence));
    }
}
