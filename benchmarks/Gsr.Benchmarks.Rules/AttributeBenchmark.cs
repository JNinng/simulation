using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Benchmarks.Harness;

namespace Gsr.Benchmarks.Rules;

/// <summary>BENCH-ATTR-001: real AttributeCalculator/ModifierStore with derived DAG depth/fan-out and Explain on/off.</summary>
public static class AttributeBenchmark
{
    public const string BenchmarkId = "BENCH-ATTR-001";
    public const string ShortName = "attr";

    private const string DistributionVersion = "attribute-dataset-v1";
    private const string UnitId = "gsr.unit.point";
    private const long RawOne = 1L << 32;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        RulesProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        AttributeRegistry registry = new();
        List<AttributeId> orderedAttributes = new();
        DeterministicFold fold = new(seed);
        int[] levelCounts = new int[profile.AttributeDerivedDepth + 1];
        int totalCount = 0;
        for (int level = 0; level <= profile.AttributeDerivedDepth; level++)
        {
            int count = level == 0 ? 1 : checked((int)Math.Pow(profile.AttributeDerivedFanout, level));
            levelCounts[level] = count;
            totalCount += count;
        }

        List<AttributeId>[] levelAttributes = new List<AttributeId>[profile.AttributeDerivedDepth + 1];
        for (int level = 0; level <= profile.AttributeDerivedDepth; level++)
        {
            levelAttributes[level] = new List<AttributeId>(levelCounts[level]);
            for (int index = 0; index < levelCounts[level]; index++)
            {
                string value = string.Create(
                    CultureInfo.InvariantCulture,
                    $"attr.l{level}.{index:D5}");
                AttributeId attributeId = new(value);
                levelAttributes[level].Add(attributeId);
                IReadOnlyList<AttributeId> dependencies;
                if (level == 0)
                {
                    dependencies = Array.Empty<AttributeId>();
                }
                else
                {
                    int parentIndex = index / profile.AttributeDerivedFanout;
                    dependencies = [levelAttributes[level - 1][parentIndex]];
                }

                AttributeDefinition definition = new(
                    attributeId,
                    new SchemaId("gsr.bench.attr.schema." + value),
                    1,
                    UnitId,
                    Fixed64.Zero,
                    Fixed64.FromInt64(1_000_000),
                    new AttributeValue(Fixed64.FromInt64(10), UnitId),
                    dependencies,
                    [
                        new StackingGroupDefinition("flat", StackingPolicy.Sum, 0, 16),
                        new StackingGroupDefinition("pct", StackingPolicy.Sum, 10, 16),
                        new StackingGroupDefinition("mult", StackingPolicy.Sum, 20, 16),
                    ],
                    EnableExplain: true);
                Result<Unit> registered = registry.Register(definition);
                if (!registered.IsSuccess)
                {
                    throw new InvalidOperationException(
                        "Attribute benchmark definition registration failed: " + registered.Error.Message);
                }

                orderedAttributes.Add(attributeId);
                fold.Add(level);
                fold.Add(index);
                fold.Add(parentIndexSafe(level, index, profile.AttributeDerivedFanout));
            }
        }

        Result<IReadOnlyList<AttributeId>> evaluationOrderResult = registry.GetEvaluationOrder();
        if (!evaluationOrderResult.IsSuccess)
        {
            throw new InvalidOperationException(
                "Attribute benchmark evaluation order failed: " + evaluationOrderResult.Error.Message);
        }

        AttributeId[] evaluationOrder = evaluationOrderResult.Value.ToArray();
        AttributeId rootAttribute = levelAttributes[0][0];
        ObjectKindId targetKind = ObjectKindId.Create("gsr.bench.attr.entity").Value;
        WorldId world = new(0xB004, 0xE004);
        ObjectRef[] targets = new ObjectRef[profile.AttributeTargets];
        for (int index = 0; index < targets.Length; index++)
        {
            Result<ObjectRef> target = ObjectRef.Create(world, targetKind, new StableId(0x3000UL, checked((ulong)(index + 1))));
            if (!target.IsSuccess)
            {
                throw new InvalidOperationException("Attribute benchmark target creation failed: " + target.Error.Message);
            }

            targets[index] = target.Value;
            fold.Add(index);
        }

        ModifierStore modifierStore = new(registry);
        TimePoint created = new(new TimeDomainId("gsr.tick"), 0);
        for (int index = 0; index < profile.AttributeModifierCount; index++)
        {
            int targetIndex = index % targets.Length;
            int attributeIndex = (index / targets.Length) % orderedAttributes.Count;
            AttributeKey key = new(targets[targetIndex], orderedAttributes[attributeIndex]);
            ModifierOperation operation;
            string group;
            Fixed64 amount;
            int operationSlot = index % 3;
            if (operationSlot == 0)
            {
                operation = ModifierOperation.FlatAdd;
                group = "flat";
                amount = Fixed64.FromInt64(1 + (index % 5));
            }
            else if (operationSlot == 1)
            {
                operation = ModifierOperation.AdditivePercent;
                group = "pct";
                amount = new Fixed64(RawOne / 16);
            }
            else
            {
                operation = ModifierOperation.Multiplicative;
                group = "mult";
                amount = new Fixed64(RawOne + (RawOne / 32));
            }

            ModifierRecord modifier = new(
                new ModifierId(new StableId(0x6100UL, checked((ulong)(index + 1)))),
                key,
                operation,
                amount,
                group,
                Priority: index % 5,
                Source: null,
                SourceDefinition: null,
                CreatedAt: created,
                ExpiresAt: null,
                IsActive: true,
                Version: 1);
            Result<Unit> added = modifierStore.Add(modifier);
            if (!added.IsSuccess)
            {
                throw new InvalidOperationException("Attribute benchmark modifier add failed: " + added.Error.Message);
            }

            fold.Add(targetIndex);
            fold.Add(attributeIndex);
            fold.Add(operationSlot);
        }

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-ATTRIBUTE-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(totalCount);
        hashBuilder.AddInt32(profile.AttributeDerivedDepth);
        hashBuilder.AddInt32(profile.AttributeDerivedFanout);
        hashBuilder.AddInt32(profile.AttributeTargets);
        hashBuilder.AddInt32(profile.AttributeModifierCount);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        AttributeCalculator calculator = new(registry, modifierStore);
        LatencyRecorder latency = new(measure);
        LatencyRecorder invalidateLatency = new(measure);
        LatencyRecorder explainOffLatency = new(measure);
        LatencyRecorder explainOnLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        long measuredCalculations = 0;
        long measuredExplainOn = 0;
        long nextTempModifier = 1;
        long contributionTotal = 0;
        ProcessCounters measurementStart = default;
        ProcessCounters measurementEnd = default;
        bool hasStart = false;
        int hotTargets = Math.Min(profile.AttributeEvalTargetsPerTick, targets.Length);

        for (int iteration = 0; iteration < warmup + measure; iteration++)
        {
            bool measured = iteration >= warmup;
            if (measured && !hasStart)
            {
                measurementStart = ProcessCounters.Capture();
                hasStart = true;
            }

            long tickStart = BenchClock.Now;
            double invalidateMsTotal = 0;
            double offMsTotal = 0;
            double onMsTotal = 0;
            for (int hotIndex = 0; hotIndex < hotTargets; hotIndex++)
            {
                int targetIndex = (int)(((ulong)iteration * (ulong)hotTargets + (ulong)hotIndex) % (ulong)targets.Length);
                AttributeKey rootKey = new(targets[targetIndex], rootAttribute);

                long invalidateStart = BenchClock.Now;
                ModifierRecord temporary = new(
                    new ModifierId(new StableId(0x6200UL, checked((ulong)nextTempModifier++))),
                    rootKey,
                    ModifierOperation.FlatAdd,
                    Fixed64.One,
                    "flat",
                    Priority: 0,
                    Source: null,
                    SourceDefinition: null,
                    CreatedAt: created,
                    ExpiresAt: null,
                    IsActive: true,
                    Version: 1);
                Result<Unit> addResult = modifierStore.Add(temporary);
                if (!addResult.IsSuccess)
                {
                    throw new InvalidOperationException("Attribute benchmark temporary add failed: " + addResult.Error.Message);
                }

                invalidateMsTotal += BenchClock.ElapsedMs(invalidateStart);

                long offStart = BenchClock.Now;
                for (int attributeIndex = 0; attributeIndex < evaluationOrder.Length; attributeIndex++)
                {
                    AttributeKey key = new(targets[targetIndex], evaluationOrder[attributeIndex]);
                    Result<AttributeCalculation> calculation = calculator.Calculate(key, includeExplanation: false);
                    if (!calculation.IsSuccess || calculation.Value.Explanation is not null)
                    {
                        throw new InvalidOperationException(
                            "Attribute benchmark explain-off calculation failed: " +
                            (calculation.IsSuccess ? "unexpected explanation" : calculation.Error.Message));
                    }

                    if (measured)
                    {
                        measuredCalculations++;
                    }
                }

                offMsTotal += BenchClock.ElapsedMs(offStart);

                long removeStart = BenchClock.Now;
                Result<Unit> removeResult = modifierStore.Remove(temporary.Id);
                if (!removeResult.IsSuccess)
                {
                    throw new InvalidOperationException("Attribute benchmark temporary remove failed: " + removeResult.Error.Message);
                }

                ModifierRecord secondTemporary = new(
                    new ModifierId(new StableId(0x6200UL, checked((ulong)nextTempModifier++))),
                    rootKey,
                    ModifierOperation.FlatAdd,
                    Fixed64.One,
                    "flat",
                    Priority: 0,
                    Source: null,
                    SourceDefinition: null,
                    CreatedAt: created,
                    ExpiresAt: null,
                    IsActive: true,
                    Version: 1);
                Result<Unit> secondAdd = modifierStore.Add(secondTemporary);
                if (!secondAdd.IsSuccess)
                {
                    throw new InvalidOperationException("Attribute benchmark temporary add failed: " + secondAdd.Error.Message);
                }

                invalidateMsTotal += BenchClock.ElapsedMs(removeStart);

                long onStart = BenchClock.Now;
                for (int attributeIndex = 0; attributeIndex < evaluationOrder.Length; attributeIndex++)
                {
                    AttributeKey key = new(targets[targetIndex], evaluationOrder[attributeIndex]);
                    Result<AttributeCalculation> calculation = calculator.Calculate(key, includeExplanation: true);
                    if (!calculation.IsSuccess || calculation.Value.Explanation is null)
                    {
                        throw new InvalidOperationException(
                            "Attribute benchmark explain-on calculation failed: " +
                            (calculation.IsSuccess ? "missing explanation" : calculation.Error.Message));
                    }

                    if (measured)
                    {
                        measuredCalculations++;
                        measuredExplainOn++;
                        contributionTotal += calculation.Value.Explanation.Contributions.Count;
                    }
                }

                onMsTotal += BenchClock.ElapsedMs(onStart);

                long secondRemoveStart = BenchClock.Now;
                Result<Unit> secondRemove = modifierStore.Remove(secondTemporary.Id);
                if (!secondRemove.IsSuccess)
                {
                    throw new InvalidOperationException("Attribute benchmark temporary remove failed: " + secondRemove.Error.Message);
                }

                invalidateMsTotal += BenchClock.ElapsedMs(secondRemoveStart);
            }

            double totalMs = BenchClock.ElapsedMs(tickStart);
            if (measured)
            {
                latency.Add(totalMs);
                invalidateLatency.Add(invalidateMsTotal);
                explainOffLatency.Add(offMsTotal);
                explainOnLatency.Add(onMsTotal);
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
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
            new StageMetric { Stage = "invalidate", Latency = invalidateLatency.ToStats(), Count = (long)hotTargets * measure * 4, Notes = "ModifierStore Add/Remove invalidating root attribute and transitive dependents" },
            new StageMetric { Stage = "evaluate_no_explain", Latency = explainOffLatency.ToStats(), Count = measuredCalculations - measuredExplainOn, Notes = "AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order" },
            new StageMetric { Stage = "evaluate_explain_on", Latency = explainOnLatency.ToStats(), Count = measuredExplainOn, Notes = "AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.",
            ["Avoid LINQ/string allocation in explanation decisions outside diagnostics", "Replace per-add dependency graph rebuild with cached dependents/index", "Evaluate only dirty derived subgraphs instead of the full DAG order"]);
        ScenarioMetrics metrics = new()
        {
            ModifierCount = profile.AttributeModifierCount,
            AttributeDefinitionCount = totalCount,
            AttributeEvaluationCount = measuredCalculations,
            AttributeDerivedDepth = profile.AttributeDerivedDepth,
            AttributeDerivedFanout = profile.AttributeDerivedFanout,
            AttributeExplainOnCount = measuredExplainOn,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "AttributeCalculator/ModifierStore modifier scale, derived DAG depth/fan-out, Explain on/off",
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
                "AttributeRegistry validates the derived dependency DAG and returns topological evaluation order.",
                "Each tick mutates a root modifier to invalidate dependents, evaluates the DAG with Explain off, then invalidates again and evaluates with Explain on.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Modifier distribution across {profile.AttributeTargets} targets and {totalCount} attributes; on-pass contributions observed={contributionTotal}."),
            ],
            [
                "ModifierStore.Add rebuilds the dependency graph for every insertion during setup; very large modifier counts dominate setup time.",
                "Modifier distribution is uniform round-robin across targets and attributes.",
                "Explain-on is a diagnostic path; combined tick latency includes both Explain off and Explain on passes.",
            ]);
    }

    private static int parentIndexSafe(int level, int index, int fanout)
    {
        return level == 0 ? 0 : index / fanout;
    }
}
