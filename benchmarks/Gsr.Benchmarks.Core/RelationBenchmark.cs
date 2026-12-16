using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Relations.Contracts;

namespace Gsr.Benchmarks.Core;

/// <summary>BENCH-REL-001: relation edge scale, degree distribution, add/remove and bidirectional index checks.</summary>
public static class RelationBenchmark
{
    public const string BenchmarkId = "BENCH-REL-001";
    public const string ShortName = "relation";

    private const string DistributionVersion = "relation-dataset-v1";
    private const int QueryNodesPerTick = 32;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        CoreProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        WorldId world = new(0xB002, 0xE002);
        ObjectKindId nodeKind = ObjectKindId.Create("bench.relation.node").Value;
        SchemaId attributesSchema = new("gsr.bench.relation.attrs");
        Result<RelationTypeId> typeIdResult = RelationTypeId.Create("bench.rel.owns");
        if (!typeIdResult.IsSuccess)
        {
            throw new InvalidOperationException("Relation benchmark type id creation failed: " + typeIdResult.Error.Message);
        }

        RelationTypeId typeId = typeIdResult.Value;
        RelationTypeRegistry registry = new();
        Result<Unit> registered = registry.Register(new RelationTypeDescriptor(
            typeId,
            RelationMultiplicity.ManyToMany,
            RelationUniqueKeyKind.None,
            RelationEndpointKindRule.Any,
            RelationEndpointKindRule.Any,
            attributesSchema,
            1,
            RelationEndpointDeletePolicy.Cascade,
            AllowSelfEdge: true));
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException("Relation benchmark descriptor registration failed: " + registered.Error.Message);
        }

        RelationService service = new(registry);
        ObjectRef[] nodes = new ObjectRef[profile.RelationNodes];
        for (int index = 0; index < nodes.Length; index++)
        {
            Result<ObjectRef> node = ObjectRef.Create(world, nodeKind, new StableId(0xA100UL, checked((ulong)(index + 1))));
            if (!node.IsSuccess)
            {
                throw new InvalidOperationException("Relation benchmark node creation failed: " + node.Error.Message);
            }

            nodes[index] = node.Value;
        }

        DeterministicRandom random = new(seed ^ 0xAE1A7103UL);
        DeterministicFold fold = new(seed);
        RelationEdgeId[] initialEdgeIds = new RelationEdgeId[profile.RelationInitialEdges];
        for (int index = 0; index < initialEdgeIds.Length; index++)
        {
            int sourceIndex = random.NextInt32(nodes.Length);
            int targetIndex = random.NextInt32(nodes.Length);
            RelationEdge edge = new(
                new RelationEdgeId(new StableId(0x9200UL, checked((ulong)(index + 1)))),
                typeId,
                nodes[sourceIndex],
                nodes[targetIndex],
                1,
                attributesSchema,
                1,
                ReadOnlyMemory<byte>.Empty);
            Result<RelationEdgeId> added = service.Add(
                edge,
                new IdempotencyKey("bench-rel-init-" + index.ToString(CultureInfo.InvariantCulture)));
            if (!added.IsSuccess)
            {
                throw new InvalidOperationException("Relation benchmark initial edge add failed: " + added.Error.Message);
            }

            initialEdgeIds[index] = added.Value;
            fold.Add(sourceIndex);
            fold.Add(targetIndex);
        }

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-RELATION-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.RelationNodes);
        hashBuilder.AddInt32(profile.RelationInitialEdges);
        hashBuilder.AddInt32(profile.RelationBatchPerTick);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        LatencyRecorder latency = new(measure);
        LatencyRecorder mutationLatency = new(measure);
        LatencyRecorder queryLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        long activeEdges = initialEdgeIds.Length;
        long removedCursor = 0;
        long nextEdgeSequence = initialEdgeIds.Length;
        long measuredQueries = 0;
        long measuredMutations = 0;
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
            int halfBatch = profile.RelationBatchPerTick / 2;
            int removeCount = Math.Min(halfBatch, initialEdgeIds.Length - (int)removedCursor);
            if (removeCount < 0)
            {
                removeCount = 0;
            }

            long mutationStart = BenchClock.Now;
            for (int index = 0; index < removeCount; index++)
            {
                RelationEdgeId edgeId = initialEdgeIds[removedCursor++];
                Result<Unit> removed = service.Remove(edgeId, 1);
                if (!removed.IsSuccess)
                {
                    throw new InvalidOperationException("Relation benchmark edge remove failed: " + removed.Error.Message);
                }

                activeEdges--;
                if (measured)
                {
                    measuredMutations++;
                }
            }

            for (int index = 0; index < halfBatch; index++)
            {
                long sequence = ++nextEdgeSequence;
                int sourceIndex = (int)(sequence % nodes.Length);
                int targetIndex = (int)(((ulong)sequence * 31UL + (ulong)iteration) % (ulong)nodes.Length);
                RelationEdge edge = new(
                    new RelationEdgeId(new StableId(0x9300UL, checked((ulong)sequence))),
                    typeId,
                    nodes[sourceIndex],
                    nodes[targetIndex],
                    1,
                    attributesSchema,
                    1,
                    ReadOnlyMemory<byte>.Empty);
                Result<RelationEdgeId> added = service.Add(
                    edge,
                    new IdempotencyKey("bench-rel-add-" + sequence.ToString(CultureInfo.InvariantCulture)));
                if (!added.IsSuccess)
                {
                    throw new InvalidOperationException("Relation benchmark edge add failed: " + added.Error.Message);
                }

                activeEdges++;
                if (measured)
                {
                    measuredMutations++;
                }
            }

            double mutationMs = BenchClock.ElapsedMs(mutationStart);

            long queryStart = BenchClock.Now;
            long queryHits = 0;
            for (int index = 0; index < QueryNodesPerTick; index++)
            {
                int nodeIndex = (int)(((ulong)iteration * 7UL + (ulong)index) % (ulong)nodes.Length);
                queryHits += service.QueryOutgoing(nodes[nodeIndex], typeId).Count;
                queryHits += service.QueryIncoming(nodes[nodeIndex], typeId).Count;
                if (measured)
                {
                    measuredQueries += 2;
                }
            }

            double queryMs = BenchClock.ElapsedMs(queryStart);
            double totalMs = BenchClock.ElapsedMs(tickStart);
            if (measured)
            {
                latency.Add(totalMs);
                mutationLatency.Add(mutationMs);
                queryLatency.Add(queryMs);
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
                if (queryHits == long.MinValue)
                {
                    throw new InvalidOperationException("Impossible relation query sentinel.");
                }
            }
        }

        measurementEnd = ProcessCounters.Capture();
        long verifyStartTimestamp = BenchClock.Now;
        Result<Unit> consistency = service.ValidateIndexConsistency();
        if (!consistency.IsSuccess)
        {
            throw new InvalidOperationException("Relation benchmark index consistency failed: " + consistency.Error.Message);
        }

        double verifyMs = BenchClock.ElapsedMs(verifyStartTimestamp);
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

        LatencyRecorder verifyLatency = new(1);
        verifyLatency.Add(verifyMs);
        StageMetric[] stages =
        [
            new StageMetric { Stage = "add_remove", Latency = mutationLatency.ToStats(), Count = measuredMutations, Notes = "RelationService.Add/Remove with idempotency and unique-key indexes" },
            new StageMetric { Stage = "outgoing_incoming_query", Latency = queryLatency.ToStats(), Count = measuredQueries, Notes = "bidirectional adjacency index queries" },
            new StageMetric { Stage = "index_consistency", Latency = verifyLatency.ToStats(), Count = 1, Notes = "ValidateIndexConsistency after measurement" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.",
            ["Reduce fingerprint hashing allocations on repeated Add shapes", "Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists"]);
        ScenarioMetrics metrics = new()
        {
            RelationEdgeCount = initialEdgeIds.Length,
            RelationQueryCount = measuredQueries,
            RelationMutationCount = measuredMutations,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "RelationService edge scale, degree distribution, add/remove and dual-index consistency",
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
                "Edges are added with deterministic source/target pairs and unique idempotency keys.",
                "Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.",
                string.Create(CultureInfo.InvariantCulture, $"Active edges after run: {activeEdges}."),
            ],
            [
                "Initial edge insertion happens during setup and is excluded from tick latency.",
                "Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.",
            ]);
    }
}
