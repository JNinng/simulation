using System.Buffers.Binary;
using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;

namespace Gsr.Benchmarks.Persistence;

/// <summary>BENCH-PERSIST-001: real JSON DTO generation, codec encode/decode, atomic snapshot disk IO, staging restore, and migration.</summary>
public static class PersistenceBenchmark
{
    public const string BenchmarkId = "BENCH-PERSIST-001";
    public const string ShortName = "persist";

    private const string DistributionVersion = "persist-dataset-v1";

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        PersistenceProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        WorldId world = new(0xB005, 0xE005);
        SchemaId dtoSchema = new("gsr.bench.persist.snapshot.dto");
        SchemaId chunkSchema = new("gsr.bench.persist.snapshot.chunk");
        JsonSnapshotCodec codec = new();
        codec.Register<BenchSnapshotDto>(dtoSchema, 1, PersistenceBenchJsonContext.Default.BenchSnapshotDto);

        MigrationRegistry migrationRegistry = new(MigrationCategory.Dto);
        Result<Unit> migrationStepRegistered = migrationRegistry.Register(new BenchMigrationStep());
        if (!migrationStepRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Persistence benchmark migration step registration failed: " + migrationStepRegistered.Error.Message);
        }

        Result<Unit> chunkSchemaRegistered = migrationRegistry.RegisterSchema(chunkSchema, 1);
        if (!chunkSchemaRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Persistence benchmark chunk schema registration failed: " + chunkSchemaRegistered.Error.Message);
        }

        DeterministicFold fold = new(seed);
        for (int index = 0; index < profile.SnapshotEntities; index++)
        {
            BenchEntityStateDto entity = GenerateEntity(index, seed);
            fold.Add(entity.Id);
            fold.Add(entity.Kind);
            fold.Add(entity.X);
            fold.Add(entity.Y);
            fold.Add(entity.Health);
            fold.Add(entity.Version);
        }

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-PERSIST-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.SnapshotEntities);
        hashBuilder.AddString(dtoSchema.Value);
        hashBuilder.AddString(chunkSchema.Value);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        string tempRoot = Path.Combine(
            Path.GetTempPath(),
            "gsr-bench-persist-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        try
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }

            Directory.CreateDirectory(tempRoot);
            return RunMeasured(
                context,
                profile,
                seed,
                warmup,
                measure,
                datasetHash,
                world,
                dtoSchema,
                chunkSchema,
                codec,
                migrationRegistry,
                tempRoot);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch (IOException exception)
            {
                throw new InvalidOperationException(
                    "Failed to clean benchmark snapshot temp directory '" + tempRoot + "'.",
                    exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new InvalidOperationException(
                    "Access denied while cleaning benchmark snapshot temp directory '" + tempRoot + "'.",
                    exception);
            }
        }
    }

    private static BenchmarkScenarioReport RunMeasured(
        BenchmarkContext context,
        PersistenceProfile profile,
        ulong seed,
        int warmup,
        int measure,
        string datasetHash,
        WorldId world,
        SchemaId dtoSchema,
        SchemaId chunkSchema,
        JsonSnapshotCodec codec,
        MigrationRegistry migrationRegistry,
        string tempRoot)
    {
        RestoreOptions restoreOptions = new(
            PreserveUnknownOptionalChunks: true,
            ExpectedRuntimeVersion: context.RuntimeVersion,
            ExpectedContentSetHash: context.ContentSetHash,
            RequireDeterminismProfileMatch: true);

        LatencyRecorder latency = new(measure);
        LatencyRecorder generateLatency = new(measure);
        LatencyRecorder encodeLatency = new(measure);
        LatencyRecorder captureLatency = new(measure);
        LatencyRecorder writeLatency = new(measure);
        LatencyRecorder readLatency = new(measure);
        LatencyRecorder restoreLatency = new(measure);
        LatencyRecorder migrationLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        long lastEncodedBytes = 0;
        long lastChunkCount = 0;
        long migrationCount = 0;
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
            long iterationStart = BenchClock.Now;

            long generateStart = BenchClock.Now;
            BenchSnapshotDto dto = GenerateDto(profile.SnapshotEntities, seed, tick, context);
            double generateMs = BenchClock.ElapsedMs(generateStart);

            long encodeStart = BenchClock.Now;
            byte[] encoded = codec.Encode(dtoSchema, 1, dto);
            double encodeMs = BenchClock.ElapsedMs(encodeStart);

            long captureStart = BenchClock.Now;
            BenchSnapshotParticipant captureParticipant = new(
                codec,
                dtoSchema,
                chunkSchema,
                profile.SnapshotEntities);
            captureParticipant.SetEncodedPayload(encoded);
            SnapshotContext snapshotContext = new(
                world,
                tick,
                tick,
                context.RuntimeVersion,
                context.ContentSetHash);
            SnapshotCaptureCoordinator captureCoordinator = new();
            Result<SnapshotManifest> captureResult = captureCoordinator.Capture(
                new ISnapshotParticipant[] { captureParticipant },
                snapshotContext,
                context.DeterminismProfile,
                [chunkSchema]);
            if (!captureResult.IsSuccess)
            {
                throw new InvalidOperationException("Persistence benchmark manifest capture failed: " + captureResult.Error.Message);
            }

            SnapshotManifest manifest = captureResult.Value;
            double captureMs = BenchClock.ElapsedMs(captureStart);

            long writeStart = BenchClock.Now;
            AtomicSnapshotStore store = new(tempRoot);
            Result<Unit> writeResult = store.WriteAtomically(manifest);
            if (!writeResult.IsSuccess)
            {
                throw new InvalidOperationException("Persistence benchmark snapshot write failed: " + writeResult.Error.Message);
            }

            double writeMs = BenchClock.ElapsedMs(writeStart);

            long readStart = BenchClock.Now;
            Result<SnapshotManifest> readResult = store.ReadLatest(world);
            if (!readResult.IsSuccess)
            {
                throw new InvalidOperationException("Persistence benchmark snapshot read failed: " + readResult.Error.Message);
            }

            SnapshotManifest readManifest = readResult.Value;
            if (!string.Equals(readManifest.AggregateChecksum, manifest.AggregateChecksum, StringComparison.Ordinal) ||
                readManifest.Chunks.Count != 1 ||
                !readManifest.Chunks[0].Payload.Span.SequenceEqual(encoded))
            {
                throw new InvalidOperationException("Persistence benchmark snapshot readback checksum or payload mismatch.");
            }

            double readMs = BenchClock.ElapsedMs(readStart);

            long restoreStart = BenchClock.Now;
            BenchHostSlot hostSlot = new();
            BenchStagingWorldFactory stagingFactory = new();
            BenchSnapshotParticipant restoreParticipant = new(
                codec,
                dtoSchema,
                chunkSchema,
                profile.SnapshotEntities);
            StagingWorldRestoreCoordinator restoreCoordinator = new(
                new ISnapshotParticipant[] { restoreParticipant },
                stagingFactory,
                migrationRegistry,
                hostSlot,
                new StagingRestoreConfiguration(
                    DeterminismProfile: context.DeterminismProfile,
                    RequiredSchemas: [chunkSchema]));
            WorldRestoreReport restoreReport = restoreCoordinator.RestoreWithReport(readManifest, restoreOptions);
            if (!restoreReport.Succeeded ||
                restoreReport.Phase != RestorePhase.Activated ||
                restoreReport.World is null ||
                !string.Equals(restoreReport.PostMigrationAggregateChecksum, manifest.AggregateChecksum, StringComparison.Ordinal) ||
                !ReferenceEquals(hostSlot.CurrentWorld, restoreReport.World) ||
                restoreParticipant.RestoredDto is null ||
                restoreParticipant.RestoredDto.Entities.Length != profile.SnapshotEntities)
            {
                string failure = restoreReport.Failure is null
                    ? "unknown restore failure"
                    : restoreReport.Failure.Phase + ": " + restoreReport.Failure.Error.Message;
                throw new InvalidOperationException("Persistence benchmark staging restore failed: " + failure);
            }

            double restoreMs = BenchClock.ElapsedMs(restoreStart);
            restoreReport.World.Dispose();

            long migrationStart = BenchClock.Now;
            byte[] probeInput = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(probeInput, iteration);
            string inputChecksum = SnapshotChecksum.ComputeChunkChecksum(probeInput);
            Result<MigratedPayload> migrated = migrationRegistry.Migrate(
                BenchMigrationStep.MigrationSchema,
                1,
                new ReadOnlyMemory<byte>(probeInput),
                inputChecksum);
            if (!migrated.IsSuccess ||
                migrated.Value.OriginalVersion != 1 ||
                migrated.Value.TargetVersion != 2 ||
                migrated.Value.AppliedStepCount != 1 ||
                migrated.Value.Payload.Length != sizeof(int) ||
                BinaryPrimitives.ReadInt32LittleEndian(migrated.Value.Payload.Span) != iteration + 1)
            {
                string migrationFailure = migrated.IsSuccess
                    ? "unexpected migration result metadata"
                    : migrated.Error.Message;
                throw new InvalidOperationException("Persistence benchmark migration probe failed: " + migrationFailure);
            }

            double migrationMs = BenchClock.ElapsedMs(migrationStart);
            double totalMs = BenchClock.ElapsedMs(iterationStart);
            if (measured)
            {
                latency.Add(totalMs);
                generateLatency.Add(generateMs);
                encodeLatency.Add(encodeMs);
                captureLatency.Add(captureMs);
                writeLatency.Add(writeMs);
                readLatency.Add(readMs);
                restoreLatency.Add(restoreMs);
                migrationLatency.Add(migrationMs);
                lastEncodedBytes = encoded.Length;
                lastChunkCount = manifest.Chunks.Count;
                migrationCount++;
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
            }
        }

        measurementEnd = ProcessCounters.Capture();
        LatencyStats stats = latency.ToStats();
        LatencyStats encodeStats = encodeLatency.ToStats();
        LatencyStats writeStats = writeLatency.ToStats();
        LatencyStats readStats = readLatency.ToStats();
        LatencyStats restoreStats = restoreLatency.ToStats();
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
            new StageMetric { Stage = "dto_generate", Latency = generateLatency.ToStats(), Count = measure, Notes = "deterministic entity DTO array generation" },
            new StageMetric { Stage = "json_encode", Latency = encodeStats, Count = measure, Notes = "JsonSnapshotCodec source-generated encode" },
            new StageMetric { Stage = "manifest_capture", Latency = captureLatency.ToStats(), Count = measure, Notes = "SnapshotCaptureCoordinator participant chunk checksum/aggregate validation" },
            new StageMetric { Stage = "atomic_write", Latency = writeStats, Count = measure, Notes = "AtomicSnapshotStore temp write, flush, verify, pointer replace" },
            new StageMetric { Stage = "read_latest_verify", Latency = readStats, Count = measure, Notes = "AtomicSnapshotStore readback with aggregate and payload checksum verification" },
            new StageMetric { Stage = "staging_restore", Latency = restoreStats, Count = measure, Notes = "StagingWorldRestoreCoordinator with participant decode and two-phase validation" },
            new StageMetric { Stage = "migration_probe", Latency = migrationLatency.ToStats(), Count = migrationCount, Notes = "MigrationRegistry v1->v2 checksum-verified probe" },
        ];
        BudgetInfo budget;
        if (context.Profile == "smoke")
        {
            budget = ProfileBudget.NotRun(
                "smoke profile validates the harness and does not assert target budgets.",
                "JSON encoding and fsync dominate snapshot cycles.",
                ["Use binary/columnar codec if JSON size or write latency becomes the bottleneck"]);
        }
        else
        {
            bool pass = stats.P95Ms < profile.SnapshotBudgetMs;
            budget = ProfileBudget.Result(
                pass,
                profile.SnapshotBudgetMs,
                0,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Persistence profile budget P95 < {profile.SnapshotBudgetMs:F0} ms per full snapshot cycle; measured P95={stats.P95Ms:F3} ms " +
                    $"(write P95={writeStats.P95Ms:F3} ms, read P95={readStats.P95Ms:F3} ms, restore P95={restoreStats.P95Ms:F3} ms)."),
                "JSON entity encoding/decoding, SHA-256 chunk checksums, fsync in AtomicSnapshotStore, and staging-world swap validation dominate.",
                ["Batch entity DTO encoding with Utf8JsonWriter or a versioned binary codec", "Reuse checksum buffers and avoid defensive payload copies in capture/read paths", "Target fsync only at commit barriers when storage durability allows"]);
        }

        ScenarioMetrics metrics = new()
        {
            EntityCount = profile.SnapshotEntities,
            MigrationCount = migrationCount,
            SnapshotBytes = lastEncodedBytes,
            SnapshotChunkCount = lastChunkCount,
            SnapshotEncodeMs = encodeStats.P95Ms,
            SnapshotWriteMs = writeStats.P95Ms,
            SnapshotReadMs = readStats.P95Ms,
            SnapshotRestoreMs = restoreStats.P95Ms,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "JsonSnapshotCodec/AtomicSnapshotStore/SnapshotCaptureCoordinator/StagingWorldRestoreCoordinator and migration",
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
                "Each iteration generates a fixed-seed DTO, encodes it with source-generated JSON, captures a manifest, atomically writes to a temp directory, reads and verifies checksums, restores through the staging coordinator, and runs a v1->v2 migration probe.",
                "Temporary snapshot directory is deleted in finally; results do not rely on residual on-disk files.",
                "ScenarioMetrics SnapshotEncodeMs/SnapshotWriteMs/SnapshotReadMs/SnapshotRestoreMs store P95 values; full distributions are in PerStage.",
            ],
            [
                "The staging world is a benchmark ISimulationWorld implementation; the real coordinator, participant phases, migration catalog, host-slot swap, and snapshot codec/store are exercised.",
                "The migration probe uses a dedicated deterministic schema separate from the snapshot chunk schema.",
                "Budget threshold for Persistence is a scenario-specific target, not the P0/P1/P2 tick latency budget.",
            ]);
    }

    private static BenchSnapshotDto GenerateDto(int entityCount, ulong seed, long tick, BenchmarkContext context)
    {
        BenchEntityStateDto[] entities = new BenchEntityStateDto[entityCount];
        for (int index = 0; index < entityCount; index++)
        {
            entities[index] = GenerateEntity(index, seed);
        }

        return new BenchSnapshotDto(
            FormatVersion: 1,
            CompletedTick: tick,
            WorldSeed: seed,
            RuntimeVersion: context.RuntimeVersion,
            DeterminismProfile: context.DeterminismProfile,
            Entities: entities);
    }

    private static BenchEntityStateDto GenerateEntity(int index, ulong seed)
    {
        long seedLow = unchecked((long)(seed & 0xFFFFFUL));
        long x = ((seedLow + ((long)index * 7919L)) % 1_000_000L) - 500_000L;
        long y = (((long)((seed >> 20) & 0xFFFFFUL) + ((long)index * 104729L)) % 1_000_000L) - 500_000L;
        long health = 1_000L + (index % 500);
        long version = 1L + (index % 37);
        return new BenchEntityStateDto(
            Id: index + 1L,
            Kind: index % 8,
            X: x,
            Y: y,
            Health: health,
            Version: version);
    }
}
