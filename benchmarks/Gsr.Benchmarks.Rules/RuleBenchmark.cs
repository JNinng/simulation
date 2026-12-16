using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Targets;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Runtime.Commands;

namespace Gsr.Benchmarks.Rules;

/// <summary>BENCH-RULE-001: real rule compile, trigger index fan-out, condition hit/miss, target resolution, action batch and budget rollback.</summary>
public static class RuleBenchmark
{
    public const string BenchmarkId = "BENCH-RULE-001";
    public const string ShortName = "rule";

    private const string DistributionVersion = "rule-dataset-v1";
    private const string ScopeKey = "gsr.bench.rule.scope";
    private const string CommandSchemaIdValue = "gsr.bench.rule.command";
    private const long ThresholdRaw = 5L << 32;
    private const long HitAmountRaw = 10L << 32;
    private const long MissAmountRaw = 1L << 32;
    private const int TargetPoolSize = 256;

    public static BenchmarkScenarioReport Run(
        BenchmarkContext context,
        RulesProfile profile,
        ulong seed,
        int warmup,
        int measure)
    {
        WorldId world = new(0xB003, 0xE003);
        ObjectKindId entityKind = ObjectKindId.Create("gsr.bench.rule.entity").Value;
        ObjectRef[] targetPool = new ObjectRef[TargetPoolSize];
        for (int index = 0; index < targetPool.Length; index++)
        {
            Result<ObjectRef> target = ObjectRef.Create(world, entityKind, new StableId(0x2000UL, checked((ulong)(index + 1))));
            if (!target.IsSuccess)
            {
                throw new InvalidOperationException("Rule benchmark target creation failed: " + target.Error.Message);
            }

            targetPool[index] = target.Value;
        }

        ActionKindId actionKind = new("gsr.bench.action");
        SchemaId actionSchema = new("gsr.bench.action.schema");
        SchemaId commandSchema = new(CommandSchemaIdValue);
        TriggerPayloadSchemaRegistry triggerSchemas = new();
        ActionParameterSchemaRegistry actionSchemas = new();
        Result<Unit> actionSchemaRegistered = actionSchemas.Register(new ActionParameterSchemaDefinition(
            actionKind,
            actionSchema,
            1,
            [
                new ActionParameterDefinition(BenchRuleActionProvider.ParameterAmountId, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(BenchRuleActionProvider.ParameterTargetId, RuleValueType.ObjectRef, true),
            ]));
        if (!actionSchemaRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Rule benchmark action schema registration failed: " + actionSchemaRegistered.Error.Message);
        }

        RuleActionProviderRegistry providers = new();
        BenchRuleActionProvider actionProvider = new(commandSchema);
        Result<Unit> providerRegistered = providers.Register(actionProvider);
        if (!providerRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Rule benchmark provider registration failed: " + providerRegistered.Error.Message);
        }

        TargetResolverRegistry targetResolvers = new(new TargetResolverOptions
        {
            MaximumTargetBudget = 64,
            MissingPolicy = TargetMissingPolicy.Reject,
            RegisteredKinds = new HashSet<ObjectKindId> { entityKind },
        });
        Result<Unit> resolverRegistered = targetResolvers.Register(new TriggerSubjectTargetResolver());
        if (!resolverRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Rule benchmark resolver registration failed: " + resolverRegistered.Error.Message);
        }

        HashSet<TriggerKindId> registeredTriggers = [new TriggerKindId(RuleTriggerKinds.EventType)];
        HashSet<ActionKindId> registeredActions = [actionKind];
        HashSet<TargetResolverId> registeredResolvers = [new TargetResolverId(TargetResolverKinds.TriggerSubject)];

        RulePlanRegistry plans = new();
        RuleInstanceStore instances = new();
        TriggerIndex triggerIndex = new(instances);
        RuleCompiler compiler = new();
        DeterministicFold fold = new(seed);
        SchemaId[] bucketSchemas = new SchemaId[profile.BucketCount];
        TriggerPlan[] bucketTriggerPlans = new TriggerPlan[profile.BucketCount];
        RuleDefinition[] bucketDefinitions = new RuleDefinition[profile.BucketCount];

        long compileStart = BenchClock.Now;
        for (int bucket = 0; bucket < profile.BucketCount; bucket++)
        {
            SchemaId payloadSchema = new("gsr.bench.trigger.b" + bucket.ToString(CultureInfo.InvariantCulture));
            bucketSchemas[bucket] = payloadSchema;
            Result<Unit> schemaRegistered = triggerSchemas.Register(new TriggerPayloadSchemaDefinition(
                payloadSchema,
                1,
                [new TriggerPayloadFieldDefinition(BenchRuleQueryContext.AmountFieldId, RuleValueType.Fixed64, true)]));
            if (!schemaRegistered.IsSuccess)
            {
                throw new InvalidOperationException("Rule benchmark trigger schema registration failed: " + schemaRegistered.Error.Message);
            }

            TriggerPlan triggerPlan = RuleTriggerPlans.Event(payloadSchema, 1);
            bucketTriggerPlans[bucket] = triggerPlan;
            RuleDefinition definition = BuildDefinition(bucket, payloadSchema, triggerPlan, actionKind, actionSchema);
            bucketDefinitions[bucket] = definition;
            RuleCompileContext compileContext = new(
                registeredTriggers,
                registeredActions,
                registeredResolvers,
                triggerSchemas,
                actionSchemas,
                MaximumInstructionBudget: 1024,
                MaximumTargetBudget: 64);
            RuleCompileResult compiled = compiler.Compile(definition, compileContext);
            if (!compiled.IsSuccess || compiled.Plan is null)
            {
                string diagnostics = compiled.Diagnostics.Count == 0
                    ? "no diagnostics"
                    : compiled.Diagnostics[0].Code + ": " + compiled.Diagnostics[0].Message;
                throw new InvalidOperationException("Rule benchmark compile failed for bucket " + bucket + ": " + diagnostics);
            }

            Result<Unit> planRegistered = plans.Register(compiled.Plan);
            if (!planRegistered.IsSuccess)
            {
                throw new InvalidOperationException("Rule benchmark plan registration failed: " + planRegistered.Error.Message);
            }

            fold.Add(compiled.Plan.EstimatedCost);
        }

        double compileMs = BenchClock.ElapsedMs(compileStart);

        RuleScope scope = new(RuleScopeKind.World, null, ScopeKey);
        byte[] instanceStatePayload = [1];
        long hotInstances = 0;
        long coldInstances = 0;
        int coldBuckets = profile.BucketCount - profile.HotBucketCount;
        for (int index = 0; index < profile.RuleInstances; index++)
        {
            int bucket;
            if (index % 10 == 0)
            {
                bucket = (int)(((ulong)(index / 10)) % (ulong)profile.HotBucketCount);
                hotInstances++;
            }
            else
            {
                bucket = profile.HotBucketCount + (int)(((ulong)index * 2654435761UL) % (ulong)coldBuckets);
                coldInstances++;
            }

            StableId instanceId = new(0x1000UL, checked((ulong)(index + 1)));
            RuleInstanceRecord instance = new(
                instanceId,
                bucketDefinitions[bucket].Definition,
                scope,
                RuleInstanceState.Active,
                InstalledTick: 0,
                ExpiresAt: null,
                LastEvaluatedTick: 0,
                NextDueTime: null,
                StackCount: 0,
                ActivationCount: 0,
                CooldownUntil: null,
                new SchemaId("gsr.bench.rule.state"),
                1,
                instanceStatePayload,
                Array.Empty<OwnedResourceKey>());
            Result<Unit> added = instances.Add(instance);
            if (!added.IsSuccess)
            {
                throw new InvalidOperationException("Rule benchmark instance add failed: " + added.Error.Message);
            }

            Result<Unit> subscribed = triggerIndex.Subscribe(
                instanceId,
                new TriggerSubscription(bucketTriggerPlans[bucket], "sub-0"));
            if (!subscribed.IsSuccess)
            {
                throw new InvalidOperationException("Rule benchmark trigger subscribe failed: " + subscribed.Error.Message);
            }

            fold.Add(bucket);
        }

        using DatasetHashBuilder hashBuilder = new();
        hashBuilder.AddString("GSR-BENCH-RULE-DATASET");
        hashBuilder.AddString(DistributionVersion);
        hashBuilder.AddUInt64(seed);
        hashBuilder.AddInt32(profile.RuleInstances);
        hashBuilder.AddInt32(profile.BucketCount);
        hashBuilder.AddInt32(profile.HotBucketCount);
        hashBuilder.AddInt32(profile.SignalsPerTick);
        hashBuilder.AddInt64(hotInstances);
        hashBuilder.AddInt64(coldInstances);
        fold.AppendTo(hashBuilder);
        string datasetHash = hashBuilder.Finish();

        CommandHandlerRegistry handlers = new();
        BenchRuleCommandHandler commandHandler = new();
        Result<Unit> handlerRegistered = handlers.Register<BenchRuleCommand>(commandSchema, 1, commandHandler);
        if (!handlerRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Rule benchmark command handler registration failed: " + handlerRegistered.Error.Message);
        }

        CommitCoordinator coordinator = new(world, handlers, new BenchRuleEnvelopeProvider(world));
        RuleActionBatchCommitter committer = new(coordinator, "gsr.bench.rules", 0);
        OwnedResourceLedger ledger = new();
        RuleEvaluator evaluator = new(
            instances,
            plans,
            triggerSchemas,
            actionSchemas,
            providers,
            targetResolvers,
            ledger,
            committer);
        BenchRuleQueryContext queryContext = new(targetPool);

        LatencyRecorder latency = new(measure);
        LatencyRecorder triggerLatency = new(measure);
        LatencyRecorder evaluationLatency = new(measure);
        LatencyRecorder probeLatency = new(measure);
        MemorySlopeTracker memorySlope = new();
        long measuredWakeups = 0;
        long measuredHits = 0;
        long measuredMisses = 0;
        long measuredCommands = 0;
        long measuredTargets = 0;
        long measuredBudgetRejections = 0;
        long measuredAcceptedBefore = 0;
        long measuredAcceptedAfter = 0;
        long totalProposedCommands = 0;
        long nextEventSequence = 1;
        ProcessCounters measurementStart = default;
        ProcessCounters measurementEnd = default;
        bool hasStart = false;

        for (int iteration = 0; iteration < warmup + measure; iteration++)
        {
            bool measured = iteration >= warmup;
            if (measured && !hasStart)
            {
                measurementStart = ProcessCounters.Capture();
                measuredAcceptedBefore = commandHandler.AcceptedCount;
                hasStart = true;
            }

            long tick = iteration + 1;
            long tickStart = BenchClock.Now;
            double triggerMsTotal = 0;
            double evaluationMsTotal = 0;
            double probeMsTotal = 0;
            long tickWakeups = 0;
            long tickHits = 0;
            long tickMisses = 0;
            long tickCommands = 0;
            long tickTargets = 0;
            long tickBudgetRejections = 0;

            for (int signalIndex = 0; signalIndex < profile.SignalsPerTick; signalIndex++)
            {
                int bucket;
                if (signalIndex % 5 == 0)
                {
                    bucket = (int)(((ulong)(signalIndex / 5) + (ulong)tick) % (ulong)profile.HotBucketCount);
                }
                else
                {
                    bucket = profile.HotBucketCount + (int)((
                        ((ulong)(signalIndex + 1) * 37UL) + ((ulong)tick * 13UL)) % (ulong)coldBuckets);
                }

                bool hitAmount = ((signalIndex + tick) & 1) == 0;
                long amountRaw = hitAmount ? HitAmountRaw : MissAmountRaw;
                byte[] payload = new byte[sizeof(long)];
                BinaryPrimitives.WriteInt64LittleEndian(payload, amountRaw);
                ObjectRef subject = targetPool[bucket % targetPool.Length];
                TriggerSignal signal = new(
                    new TriggerKindId(RuleTriggerKinds.EventType),
                    tick,
                    new TimePoint(new TimeDomainId("gsr.tick"), tick),
                    new EventId(new StableId(0xE500UL, unchecked((ulong)nextEventSequence++))),
                    bucketSchemas[bucket],
                    1,
                    payload,
                    subject,
                    new CausalityId(new StableId(0xC100UL, 1)));

                long triggerStart = BenchClock.Now;
                IReadOnlyList<StableId> candidates = triggerIndex.FindCandidates(in signal);
                Result<IReadOnlyList<RuleWakeup>> wakeupResult = RuleWakeupFactory.Create(candidates, signal);
                if (!wakeupResult.IsSuccess)
                {
                    throw new InvalidOperationException("Rule benchmark wakeup creation failed: " + wakeupResult.Error.Message);
                }

                double triggerMs = BenchClock.ElapsedMs(triggerStart);
                triggerMsTotal += triggerMs;
                IReadOnlyList<RuleWakeup> wakeups = wakeupResult.Value;
                tickWakeups += wakeups.Count;

                RuleEvaluationContext evaluationContext = new(
                    world,
                    tick,
                    queryContext,
                    signal.Causality,
                    RemainingInstructions: 4096);
                long evaluationStart = BenchClock.Now;
                for (int wakeupIndex = 0; wakeupIndex < wakeups.Count; wakeupIndex++)
                {
                    RuleWakeup wakeup = wakeups[wakeupIndex];
                    RuleEvaluationResult result = evaluator.Evaluate(wakeup.RuleInstanceId, in wakeup, in evaluationContext);
                    if (result.Executable)
                    {
                        int commandCount = result.Commands.Count;
                        tickHits++;
                        tickCommands += commandCount;
                        tickTargets++;
                        totalProposedCommands += commandCount;
                    }
                    else if (result.ErrorCode == ErrorCode.None)
                    {
                        tickMisses++;
                    }
                    else if (result.ErrorCode == ErrorCode.BudgetExceeded)
                    {
                        tickBudgetRejections++;
                    }
                    else
                    {
                        string diagnostic = result.Diagnostics.Count > 0
                            ? result.Diagnostics[0].Code + ": " + result.Diagnostics[0].Message
                            : "no diagnostics";
                        throw new InvalidOperationException(
                            "Rule benchmark evaluation failed unexpectedly with " + result.ErrorCode + ": " + diagnostic);
                    }
                }

                evaluationMsTotal += BenchClock.ElapsedMs(evaluationStart);
            }

            {
                long probeStart = BenchClock.Now;
                StableId probeInstanceId = new(0x1100UL, checked((ulong)(0x1000000L + tick)));
                RuleInstanceRecord probeRecord = new(
                    probeInstanceId,
                    bucketDefinitions[0].Definition,
                    scope,
                    RuleInstanceState.Active,
                    InstalledTick: 0,
                    ExpiresAt: null,
                    LastEvaluatedTick: 0,
                    NextDueTime: null,
                    StackCount: 0,
                    ActivationCount: 0,
                    CooldownUntil: null,
                    new SchemaId("gsr.bench.rule.state"),
                    1,
                    instanceStatePayload,
                    Array.Empty<OwnedResourceKey>());
                Result<Unit> probeAdded = instances.Add(probeRecord);
                if (!probeAdded.IsSuccess)
                {
                    throw new InvalidOperationException("Rule benchmark budget probe instance add failed: " + probeAdded.Error.Message);
                }

                byte[] probePayload = new byte[sizeof(long)];
                BinaryPrimitives.WriteInt64LittleEndian(probePayload, HitAmountRaw);
                TriggerSignal probeSignal = new(
                    new TriggerKindId(RuleTriggerKinds.EventType),
                    tick,
                    new TimePoint(new TimeDomainId("gsr.tick"), tick),
                    new EventId(new StableId(0xE600UL, unchecked((ulong)tick))),
                    bucketSchemas[0],
                    1,
                    probePayload,
                    targetPool[0],
                    new CausalityId(new StableId(0xC100UL, 1)));
                RuleWakeup probeWakeup = new(probeInstanceId, probeSignal);
                RuleEvaluationContext probeContext = new(
                    world,
                    tick,
                    queryContext,
                    probeSignal.Causality,
                    RemainingInstructions: 1);
                RuleEvaluationResult probeResult = evaluator.Evaluate(probeInstanceId, in probeWakeup, in probeContext);
                if (probeResult.ErrorCode != ErrorCode.BudgetExceeded || probeResult.Commands.Count != 0)
                {
                    throw new InvalidOperationException(
                        "Rule budget probe did not roll back with BudgetExceeded; ErrorCode=" + probeResult.ErrorCode +
                        ", Commands=" + probeResult.Commands.Count + ".");
                }

                Result<RuleInstanceRecord> probeState = instances.Get(probeInstanceId);
                if (!probeState.IsSuccess || probeState.Value.State != RuleInstanceState.Faulted)
                {
                    throw new InvalidOperationException(
                        "Rule budget probe did not isolate the faulted rule instance as expected.");
                }

                Result<Unit> probeRemoved = instances.Remove(probeInstanceId);
                if (!probeRemoved.IsSuccess)
                {
                    throw new InvalidOperationException("Rule benchmark budget probe instance remove failed: " + probeRemoved.Error.Message);
                }

                tickBudgetRejections++;
                probeMsTotal += BenchClock.ElapsedMs(probeStart);
            }

            double totalMs = BenchClock.ElapsedMs(tickStart);
            if (measured)
            {
                latency.Add(totalMs);
                triggerLatency.Add(triggerMsTotal);
                evaluationLatency.Add(evaluationMsTotal);
                probeLatency.Add(probeMsTotal);
                measuredWakeups += tickWakeups;
                measuredHits += tickHits;
                measuredMisses += tickMisses;
                measuredCommands += tickCommands;
                measuredTargets += tickTargets;
                measuredBudgetRejections += tickBudgetRejections;
                ProcessCounters sample = ProcessCounters.Capture();
                memorySlope.Add(iteration, sample.HeapBytes);
            }
        }

        measurementEnd = ProcessCounters.Capture();
        measuredAcceptedAfter = commandHandler.AcceptedCount;
        long expectedAccepted = totalProposedCommands;
        if (measuredAcceptedAfter < expectedAccepted)
        {
            throw new InvalidOperationException(
                "Rule benchmark accepted command count " + measuredAcceptedAfter +
                " is below proposed count " + expectedAccepted + ".");
        }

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

        LatencyRecorder compileLatency = new(1);
        compileLatency.Add(compileMs);
        StageMetric[] stages =
        [
            new StageMetric { Stage = "compile_setup", Latency = compileLatency.ToStats(), Count = profile.BucketCount, Notes = "RuleCompiler compile of all bucket definitions; setup excluded from tick latency" },
            new StageMetric { Stage = "trigger_index_wakeup", Latency = triggerLatency.ToStats(), Count = measuredWakeups, Notes = "TriggerIndex.FindCandidates + RuleWakeupFactory per signal" },
            new StageMetric { Stage = "evaluate_condition_actions", Latency = evaluationLatency.ToStats(), Count = measuredWakeups, Notes = "RuleEvaluator condition/target/ActionPlanner/ActionBatch commit" },
            new StageMetric { Stage = "budget_rollback_probe", Latency = probeLatency.ToStats(), Count = measuredBudgetRejections, Notes = "RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands" },
        ];
        BudgetInfo budget = ProfileBudget.EvaluateLatency(
            context.Profile,
            stats,
            "Hot trigger buckets wake thousands of rule instances per signal; every hot instance evaluates its condition and targets, plans actions and commits its commands through a fresh IntentBuffer and CommitCoordinator batch.",
            ["Bound the CommitCoordinator idempotency retention so accepted command results stop accumulating in GC-heavy dictionaries", "Commit rule actions once per signal instead of once per hot instance", "Partition hot trigger buckets by scope to bound fan-out"]);
        long measuredAccepted = measuredAcceptedAfter - measuredAcceptedBefore;
        ScenarioMetrics metrics = new()
        {
            RuleInstanceCount = profile.RuleInstances,
            RulePlanCount = profile.BucketCount,
            RuleWakeupCount = measuredWakeups,
            RuleConditionHit = measuredHits,
            RuleConditionMiss = measuredMisses,
            RuleTargetCount = measuredTargets,
            RuleCommandCount = measuredCommands,
            RuleBudgetRejections = measuredBudgetRejections,
            CommandProposed = measuredCommands,
            CommandCommitted = measuredAccepted,
            CommandRejected = 0,
            CommandConflict = 0,
        };

        return BenchEnvironment.BuildReport(
            context,
            BenchmarkId,
            "RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback",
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
                "All rules are compiled by RuleCompiler and evaluated by RuleEvaluator through TriggerIndex candidate lookup.",
                "10% of rule instances occupy hot buckets; 20% of signals target hot buckets to model few high fan-out triggers.",
                "Each measured tick also runs a RemainingInstructions=1 budget probe that must reject with zero commands.",
            ],
            [
                "Hot bucket size grows with total instance count; at P1/P2 a single hot signal wakes thousands of instances.",
                "Rule actions commit through the real CommitCoordinator and RuleActionBatchCommitter; command handlers accept with zero events so event publication cost is not included.",
                "Compilation and instance/subscription setup are excluded from tick latency.",
            ]);
    }

    private static RuleDefinition BuildDefinition(
        int bucket,
        SchemaId payloadSchema,
        TriggerPlan triggerPlan,
        ActionKindId actionKind,
        SchemaId actionSchema)
    {
        Result<DefinitionId> definitionId = DefinitionId.Create("gsr.bench", "rule-bucket-" + bucket.ToString(CultureInfo.InvariantCulture));
        if (!definitionId.IsSuccess)
        {
            throw new InvalidOperationException("Rule benchmark definition id failed: " + definitionId.Error.Message);
        }

        string contentHash = "sha256:" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes("bench-rule-" + bucket.ToString(CultureInfo.InvariantCulture))))
            .ToLowerInvariant();
        DefinitionRef definitionRef = new(definitionId.Value, new DefinitionVersion(1, 0, 0), contentHash);
        ConditionNode condition = new CompareNode(
            new TriggerPayloadFieldNode(payloadSchema, 1, BenchRuleQueryContext.AmountFieldId, RuleValueType.Fixed64),
            ComparisonOperator.GreaterThan,
            new Fixed64ConstantNode(new Fixed64(ThresholdRaw)));
        TargetQueryPlan targets = new(
            new TargetResolverId(TargetResolverKinds.TriggerSubject),
            new SchemaId("gsr.bench.targets"),
            1,
            ReadOnlyMemory<byte>.Empty,
            MaxTargets: 1,
            TargetBindingMode.SnapshotAtTrigger);
        ActionNode action = new(
            actionKind,
            actionSchema,
            1,
            new byte[] { 1 },
            [
                new ActionParameterBinding(
                    BenchRuleActionProvider.ParameterAmountId,
                    new LiteralActionValueBinding(new Fixed64RuleValue(new Fixed64(HitAmountRaw)))),
                new ActionParameterBinding(
                    BenchRuleActionProvider.ParameterTargetId,
                    new TargetObjectActionValueBinding()),
            ]);
        return new RuleDefinition(
            definitionRef,
            RuleScopeKind.World,
            [triggerPlan],
            condition,
            targets,
            [action],
            TargetBindingMode.SnapshotAtTrigger,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            new RuleLifecyclePolicy(RuleLifecycleMode.Repeating, RuleRefreshPolicy.KeepExisting, 0, null),
            RuleConflictPolicy.StablePriorityWinner,
            Priority: 10,
            ConflictGroup: "gsr.bench.group",
            new RuleExecutionBudget(
                MaxInstructions: 256,
                MaxTargets: 4,
                MaxCommands: 2,
                MaxEvents: 4,
                MaxCausalDepth: 4,
                MaxActivationsPerWindow: 1_000_000_000));
    }
}
