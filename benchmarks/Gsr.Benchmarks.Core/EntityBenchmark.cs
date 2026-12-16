using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Benchmarks.Harness;
using Gsr.Storage.Abstractions;
using Gsr.Storage.Soa;

namespace Gsr.Benchmarks.Core;

internal readonly record struct BenchPosition(long X, long Y) : IComponentData;

internal readonly record struct BenchVelocity(long Dx, long Dy) : IComponentData;

internal readonly record struct BenchHealth(long Value) : IComponentData;

internal readonly record struct BenchActiveTag(long Flag) : IComponentData;

/// <summary>BENCH-ENTITY-001: multi-component queries, structural changes and SoA batch updates.</summary>
public static class EntityBenchmark
{
    public const string BenchmarkId = "BENCH-ENTITY-001";
    public const string ShortName = "entity";

    private const string DistributionVersion = "entity-dataset-v1";

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        CoreProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-ENTITY-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.EntityTotal);
        hashBuilder.AddInt32(profile.EntityActive);
        hashBuilder.AddInt32(profile.EntityStructuralPerTick);
        DeterministicFold fold = new(seed);

        ulong worldEpoch = 1;
        using SoaEntityStore store = new(worldEpoch);
        EnsureSuccess(store.RegisterComponent<BenchPosition>(new ComponentTypeId("bench.position")));
        EnsureSuccess(store.RegisterComponent<BenchVelocity>(new ComponentTypeId("bench.velocity")));
        EnsureSuccess(store.RegisterComponent<BenchHealth>(new ComponentTypeId("bench.health")));
        EnsureSuccess(store.RegisterComponent<BenchActiveTag>(new ComponentTypeId("bench.active")));

        DeterministicRandom random = new(seed ^ 0xE17717UL);
        RuntimeHandle[] activeHandles = new RuntimeHandle[profile.EntityActive];
        int activeIndex = 0;
        for (int index = 0; index < profile.EntityTotal; index++)
        {
            StableId stableId = new(1UL, checked((ulong)(index + 1)));
            RuntimeHandle handle = EnsureSuccess(store.CreateEntity(stableId));
            long x = random.NextInt64(-1_000_000, 1_000_000);
            long y = random.NextInt64(-1_000_000, 1_000_000);
            long dx = random.NextInt64(-100, 100);
            long dy = random.NextInt64(-100, 100);
            EnsureSuccess(store.Set(handle, new BenchPosition(x, y)));
            EnsureSuccess(store.Set(handle, new BenchVelocity(dx, dy)));
            fold.Add(x);
            fold.Add(y);
            fold.Add(dx);
            fold.Add(dy);
            if (index < profile.EntityActive)
            {
                long health = random.NextInt64(1, 10_000);
                activeHandles[activeIndex++] = handle;
                EnsureSuccess(store.Set(handle, new BenchHealth(health)));
                EnsureSuccess(store.Set(handle, new BenchActiveTag(1)));
                fold.Add(health);
            }
        }

        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        QueryDescriptor activeQuery = new(
            [new ComponentTypeId("bench.position"), new ComponentTypeId("bench.velocity"), new ComponentTypeId("bench.active")],
            [new ComponentTypeId("bench.dead")]);
        QueryDescriptor transformQuery = new(
            [new ComponentTypeId("bench.position"), new ComponentTypeId("bench.velocity")],
            [new ComponentTypeId("bench.dead")]);

        LatencyRecorder latency = new(measure);
        LatencyRecorder queryLatency = new(measure);
        LatencyRecorder updateLatency = new(measure);
        LatencyRecorder structuralLatency = new(measure);
        MemorySlopeTracker memorySlope = new();

        long queryCount = 0;
        long queryMatchCount = 0;
        long structuralOps = 0;
        long componentUpdates = 0;
        long nextTempId = 1;
        StableId[] previousTemps = [];
        ProcessCounters measurementStart = default;
        bool hasStart = false;

        for (int iteration = 0; iteration < warmup + measure; iteration++)
        {
            bool measured = iteration >= warmup;
            if (measured && !hasStart)
            {
                measurementStart = ProcessCounters.Capture();
                hasStart = true;
            }

            long tickStart = BenchClock.Now;

            long stageStart = BenchClock.Now;
            IReadOnlyList<RuntimeHandle> activeMatches = store.Query(activeQuery);
            IReadOnlyList<RuntimeHandle> transformMatches = store.Query(transformQuery);
            double queryMs = BenchClock.ElapsedMs(stageStart);

            int matches = activeMatches.Count + transformMatches.Count;

            long updateStart = BenchClock.Now;
            long checksum = 0;
            for (int index = 0; index < activeHandles.Length; index++)
            {
                RuntimeHandle handle = activeHandles[index];
                long nx = (long)(iteration & 31) + index;
                long ny = (long)(iteration & 15) + (index & 15);
                EnsureSuccess(store.Set(handle, new BenchPosition(nx, ny)));
                EnsureSuccess(store.Set(handle, new BenchVelocity(nx & 7, ny & 7)));
                if ((index & 7) == 0)
                {
                    Result<BenchHealth> health = store.Read<BenchHealth>(handle);
                    if (!health.IsSuccess)
                    {
                        throw new InvalidOperationException("Active entity Health component read failed: " + health.Error.Message);
                    }

                    checksum += health.Value.Value;
                }
            }

            double updateMs = BenchClock.ElapsedMs(updateStart);

            long structuralStart = BenchClock.Now;
            using EntityCommandBuffer buffer = new();
            for (int index = 0; index < previousTemps.Length; index++)
            {
                EnsureSuccess(buffer.Destroy(previousTemps[index]));
            }

            StableId[] currentTemps = new StableId[profile.EntityStructuralPerTick];
            for (int index = 0; index < currentTemps.Length; index++)
            {
                StableId tempId = new(0x9000UL, checked((ulong)(nextTempId++)));
                currentTemps[index] = tempId;
                EnsureSuccess(buffer.Create(tempId));
                EnsureSuccess(buffer.Set(tempId, new BenchPosition(iteration, index)));
            }

            EnsureSuccess(store.ApplyStructuralChanges(buffer));
            double structuralMs = BenchClock.ElapsedMs(structuralStart);
            int opsThisTick = previousTemps.Length + (profile.EntityStructuralPerTick * 2);
            previousTemps = currentTemps;

            double totalMs = BenchClock.ElapsedMs(tickStart);
            if (measured)
            {
                latency.Add(totalMs);
                queryLatency.Add(queryMs);
                updateLatency.Add(updateMs);
                structuralLatency.Add(structuralMs);
                queryCount += 2;
                queryMatchCount += matches;
                componentUpdates += (profile.EntityActive * 2) + (profile.EntityActive / 8);
                structuralOps += opsThisTick;
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
            }

            if (checksum == long.MinValue)
            {
                throw new InvalidOperationException("Impossible checksum sentinel.");
            }
        }

        ProcessCounters measurementEnd = ProcessCounters.Capture();
        LatencyStats latencyStats = latency.ToStats();
        StageMetric[] stages =
        [
            new StageMetric { Stage = "query", Latency = queryLatency.ToStats(), Count = queryCount, Notes = "two real IEntityStore.Query calls per tick" },
            new StageMetric { Stage = "batch_update", Latency = updateLatency.ToStats(), Count = componentUpdates, Notes = "Set/Read on active entities" },
            new StageMetric { Stage = "structural", Latency = structuralLatency.ToStats(), Count = structuralOps, Notes = "EntityCommandBuffer create/set/destroy + ApplyStructuralChanges" },
        ];
        GcMetrics gc = BuildGc(measurementStart, measurementEnd, measure, memorySlope);
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            latencyStats,
            "Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.",
            ["Optimize Query with component-index intersection and pre-sorted dense storage", "Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition"]);
        ScenarioMetrics metrics = new()
        {
            EntityCount = profile.EntityTotal,
            ActiveEntityCount = profile.EntityActive,
            QueryCount = queryCount,
            QueryMatchCount = queryMatchCount,
            StructuralOps = structuralOps,
            ComponentUpdates = componentUpdates,
            TimerCount = 0,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "SoaEntityStore multi-component query, structural command buffer and batch update",
            seed,
            datasetHash,
            measure,
            warmup,
            measure,
            latencyStats,
            stages,
            metrics,
            gc,
            budget,
            [
                "All queries, updates and structural changes execute against the production SoaEntityStore.",
                tickCountNote(profile, measure),
            ],
            [
                "P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.",
                "Latency is one synthetic tick combining query, active update, and structural change work.",
            ]);
    }

    private static string tickCountNote(CoreProfile profile, int measure)
    {
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"profile={profile.Name}; entities={profile.EntityTotal}; active={profile.EntityActive}; measured ticks={measure}.");
    }

    private static GcMetrics BuildGc(
        ProcessCounters start,
        ProcessCounters end,
        int measure,
        MemorySlopeTracker memorySlope)
    {
        long allocated = end.AllocatedBytes - start.AllocatedBytes;
        return new GcMetrics
        {
            Gen0Collections = end.Gen0 - start.Gen0,
            Gen1Collections = end.Gen1 - start.Gen1,
            Gen2Collections = end.Gen2 - start.Gen2,
            AllocatedBytesTotal = allocated,
            AllocatedBytesPerOp = measure > 0 ? (double)allocated / measure : 0,
            AllocatedBytesPerTick = measure > 0 ? (double)allocated / measure : 0,
            HeapBytesBefore = start.HeapBytes,
            HeapBytesAfter = end.HeapBytes,
            WorkingSetBytesBefore = start.WorkingSetBytes,
            WorkingSetBytesAfter = end.WorkingSetBytes,
            RetainedBytesDelta = end.HeapBytes - start.HeapBytes,
            MemorySlopeBytesPerTick = memorySlope.ComputeBytesPerTick(),
            GcPauseMsDelta = end.GcPauseMs - start.GcPauseMs,
            MemorySampleCount = memorySlope.SampleCount,
        };
    }

    private static void EnsureSuccess(Result<Unit> result)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("Entity benchmark setup/operation failed: " + result.Error.Message);
        }
    }

    private static T EnsureSuccess<T>(Result<T> result)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("Entity benchmark setup/operation failed: " + result.Error.Message);
        }

        return result.Value;
    }
}
