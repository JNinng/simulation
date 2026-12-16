using System.Globalization;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Benchmarks.Harness;
using Gsr.Fields.Contracts;

namespace Gsr.Benchmarks.Persistence;

/// <summary>BENCH-FIELD-001: chunk updates, adjacent reads, sparse/dense chunks, and snapshot export/restore.</summary>
public static class FieldBenchmark
{
    public const string BenchmarkId = "BENCH-FIELD-001";
    public const string ShortName = "field";

    private const string DistributionVersion = "field-dataset-v1";
    private const int DenseCellsPerChunk = 32;
    private const int SparseCellsPerChunk = 4;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        PersistenceProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        FieldStore store = new();
        Result<FieldId> denseId = FieldId.Create("bench.field.dense");
        Result<FieldId> sparseId = FieldId.Create("bench.field.sparse");
        if (!denseId.IsSuccess || !sparseId.IsSuccess)
        {
            throw new InvalidOperationException("Field benchmark field identifier creation failed.");
        }

        Result<Unit> denseRegistered = store.RegisterField(new FieldDefinition(
            denseId.Value,
            "gsr.unit.point",
            FieldNumericKind.Fixed64,
            CellSizeQuantized: 1_000,
            ChunkEdgeLength: profile.FieldEdgeLength,
            IsSparse: false,
            Minimum: Fixed64.Zero,
            Maximum: Fixed64.FromInt64(100_000)));
        Result<Unit> sparseRegistered = store.RegisterField(new FieldDefinition(
            sparseId.Value,
            "gsr.unit.point",
            FieldNumericKind.Fixed64,
            CellSizeQuantized: 1_000,
            ChunkEdgeLength: profile.FieldEdgeLength,
            IsSparse: true,
            Minimum: Fixed64.Zero,
            Maximum: Fixed64.FromInt64(100_000)));
        if (!denseRegistered.IsSuccess || !sparseRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Field benchmark field registration failed.");
        }

        ChunkSpec[] chunks = new ChunkSpec[profile.FieldChunks];
        DeterministicFold fold = new(seed);
        List<FieldWriteBatch> setupBatches = new(profile.FieldChunks);
        long initialCellCount = 0;
        try
        {
            for (int index = 0; index < profile.FieldChunks; index++)
            {
                bool dense = (index & 1) == 0;
                FieldId field = dense ? denseId.Value : sparseId.Value;
                int chunkX = index % 8;
                int chunkY = (index / 8) % 8;
                int chunkZ = index / 64;
                FieldChunkKey key = new(field, chunkX, chunkY, chunkZ);
                chunks[index] = new ChunkSpec(key, field, dense);
                Result<FieldWriteBatch> begin = store.BeginWrite(key, 0, "bench.field.setup");
                if (!begin.IsSuccess)
                {
                    throw new InvalidOperationException("Field benchmark setup begin-write failed: " + begin.Error.Message);
                }

                FieldWriteBatch batch = begin.Value;
                setupBatches.Add(batch);
                int cells = dense ? DenseCellsPerChunk : SparseCellsPerChunk;
                for (int cell = 0; cell < cells; cell++)
                {
                    int x = cell % profile.FieldEdgeLength;
                    int y = (cell / profile.FieldEdgeLength) % profile.FieldEdgeLength;
                    int z = (cell / (profile.FieldEdgeLength * profile.FieldEdgeLength)) % profile.FieldEdgeLength;
                    Fixed64 value = Fixed64.FromInt64(1 + ((index + cell) % 50));
                    Result<Unit> set = batch.SetValue(x, y, z, value);
                    if (!set.IsSuccess)
                    {
                        throw new InvalidOperationException("Field benchmark setup set failed: " + set.Error.Message);
                    }

                    initialCellCount++;
                    fold.Add(index);
                    fold.Add(cell);
                    fold.Add(value.Raw);
                }
            }

            Result<Unit> setupCommit = store.CommitAtomically(setupBatches);
            if (!setupCommit.IsSuccess)
            {
                throw new InvalidOperationException("Field benchmark setup commit failed: " + setupCommit.Error.Message);
            }
        }
        finally
        {
            for (int index = 0; index < setupBatches.Count; index++)
            {
                setupBatches[index].Dispose();
            }
        }

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-FIELD-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.FieldChunks);
        hashBuilder.AddInt32(profile.FieldEdgeLength);
        hashBuilder.AddInt32(DenseCellsPerChunk);
        hashBuilder.AddInt32(SparseCellsPerChunk);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        int chunksPerTick = Math.Max(1, profile.FieldChunks / 8);
        LatencyRecorder latency = new(measure);
        LatencyRecorder updateLatency = new(measure);
        LatencyRecorder readLatency = new(measure);
        LatencyRecorder exportLatency = new(measure);
        LatencyRecorder restoreLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        long measuredWrites = 0;
        long measuredReads = 0;
        long measuredSnapshots = 0;
        long checksum = 0;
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

            long tickStart = BenchClock.Now;
            int offset = (iteration * chunksPerTick) % profile.FieldChunks;
            List<FieldWriteBatch> batches = new(chunksPerTick);
            ChunkSpec[] touched = new ChunkSpec[chunksPerTick];
            try
            {
                long updateStart = BenchClock.Now;
                for (int index = 0; index < chunksPerTick; index++)
                {
                    ChunkSpec spec = chunks[(offset + index) % profile.FieldChunks];
                    touched[index] = spec;
                    long expectedVersion = store.GetChunkVersion(spec.Key);
                    Result<FieldWriteBatch> begin = store.BeginWrite(spec.Key, expectedVersion, "bench.field");
                    if (!begin.IsSuccess)
                    {
                        throw new InvalidOperationException("Field benchmark begin-write failed: " + begin.Error.Message);
                    }

                    FieldWriteBatch batch = begin.Value;
                    batches.Add(batch);
                    int cells = spec.IsDense ? DenseCellsPerChunk / 2 : SparseCellsPerChunk;
                    for (int cell = 0; cell < cells; cell++)
                    {
                        int x = cell % profile.FieldEdgeLength;
                        int y = (cell / profile.FieldEdgeLength) % profile.FieldEdgeLength;
                        long deltaRaw = 1 + ((iteration + cell + index) % 7);
                        Fixed64 delta = new(deltaRaw << 16);
                        Result<Unit> add = batch.AddDelta(x, y, 0, delta);
                        if (!add.IsSuccess)
                        {
                            throw new InvalidOperationException("Field benchmark add-delta failed: " + add.Error.Message);
                        }

                        if (measured)
                        {
                            measuredWrites++;
                        }
                    }
                }

                Result<Unit> commit = store.CommitAtomically(batches);
                if (!commit.IsSuccess)
                {
                    throw new InvalidOperationException("Field benchmark atomic commit failed: " + commit.Error.Message);
                }

                double updateMs = BenchClock.ElapsedMs(updateStart);

                long readStart = BenchClock.Now;
                for (int index = 0; index < touched.Length; index++)
                {
                    ChunkSpec spec = touched[index];
                    int baseX = spec.Key.ChunkX * profile.FieldEdgeLength;
                    int baseY = spec.Key.ChunkY * profile.FieldEdgeLength;
                    int baseZ = spec.Key.ChunkZ * profile.FieldEdgeLength;
                    Result<Fixed64> inside = store.Read(spec.Field, baseX, baseY, baseZ);
                    Result<Fixed64> left = store.Read(spec.Field, baseX - 1, baseY, baseZ);
                    Result<Fixed64> right = store.Read(spec.Field, baseX + profile.FieldEdgeLength, baseY + profile.FieldEdgeLength - 1, baseZ);
                    Result<Fixed64> below = store.Read(spec.Field, baseX + profile.FieldEdgeLength - 1, baseY - 1, baseZ);
                    if (!inside.IsSuccess || !left.IsSuccess || !right.IsSuccess || !below.IsSuccess)
                    {
                        throw new InvalidOperationException("Field benchmark adjacent read failed.");
                    }

                    checksum += inside.Value.Raw + left.Value.Raw + right.Value.Raw + below.Value.Raw;
                    if (measured)
                    {
                        measuredReads += 4;
                    }
                }

                double readMs = BenchClock.ElapsedMs(readStart);
                double totalMs = BenchClock.ElapsedMs(tickStart);

                long exportStart = BenchClock.Now;
                FieldStoreSnapshot snapshot = store.ExportSnapshot();
                double exportMs = BenchClock.ElapsedMs(exportStart);

                long restoreStart = BenchClock.Now;
                Result<FieldStore> restored = FieldStore.Restore(snapshot);
                if (!restored.IsSuccess)
                {
                    throw new InvalidOperationException("Field benchmark restore failed: " + restored.Error.Message);
                }

                Result<Unit> consistency = restored.Value.ValidateConsistency();
                if (!consistency.IsSuccess)
                {
                    throw new InvalidOperationException("Field benchmark restored consistency failed: " + consistency.Error.Message);
                }

                double restoreMs = BenchClock.ElapsedMs(restoreStart);

                if (measured)
                {
                    latency.Add(totalMs);
                    updateLatency.Add(updateMs);
                    readLatency.Add(readMs);
                    exportLatency.Add(exportMs);
                    restoreLatency.Add(restoreMs);
                    measuredSnapshots++;
                    ProcessCounters sample = ProcessCounters.Capture();
                    memorySlope.Add(iteration, sample.HeapBytes);
                }
            }
            finally
            {
                for (int index = 0; index < batches.Count; index++)
                {
                    batches[index].Dispose();
                }
            }
        }

        measurementEnd = ProcessCounters.Capture();
        LatencyStats stats = latency.ToStats();
        long dirtyChunks = store.GetDirtyChunks().Count;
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
            new StageMetric { Stage = "chunk_update_commit", Latency = updateLatency.ToStats(), Count = measuredWrites, Notes = "FieldWriteBatch AddDelta + CommitAtomically barrier" },
            new StageMetric { Stage = "adjacent_read", Latency = readLatency.ToStats(), Count = measuredReads, Notes = "global-coordinate reads inside and across chunk boundaries" },
            new StageMetric { Stage = "snapshot_export", Latency = exportLatency.ToStats(), Count = measuredSnapshots, Notes = "FieldStore.ExportSnapshot (diagnostic; excluded from tick latency budget)" },
            new StageMetric { Stage = "snapshot_restore", Latency = restoreLatency.ToStats(), Count = measuredSnapshots, Notes = "FieldStore.Restore + ValidateConsistency (diagnostic; excluded from tick latency budget)" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "FieldStore takes a single lock per write batch/read; dense chunks allocate full chunk cell arrays while sparse chunks use dictionaries.",
            ["Batch adjacent reads into a single chunk-level API to avoid repeated global-coordinate floor division", "Pool FieldWriteBatch instances and lock once across an atomic commit batch"]);
        ScenarioMetrics metrics = new()
        {
            FieldChunkCount = profile.FieldChunks,
            FieldCellCount = initialCellCount,
            FieldDirtyChunkCount = dirtyChunks,
            FieldReadCount = measuredReads,
            FieldWriteCount = measuredWrites,
            FieldSnapshotCount = measuredSnapshots,
            SnapshotBytes = 0,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "FieldStore chunk updates, adjacent reads, sparse/dense chunks, snapshot export/restore",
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
                "Measured tick latency covers chunk updates + atomic commit + adjacent reads across chunk boundaries.",
                "Snapshot export and restore run every measured iteration, are reported in PerStage, and are excluded from the field tick latency budget.",
                "Initial chunks are created during setup and excluded from tick latency.",
            ],
            [
                "Dense and sparse chunks are interleaved deterministically by chunk index; each chunk uses the production FieldStore.",
                "Snapshot export/restore excludes JSON serialization; persistence serialization is covered by BENCH-PERSIST-001.",
                string.Create(CultureInfo.InvariantCulture, $"Chunk coordinates wrap across an 8x8xZ grid; checksum sentinel={checksum & 1}."),
            ]);
    }

    private readonly record struct ChunkSpec(FieldChunkKey Key, FieldId Field, bool IsDense);
}
