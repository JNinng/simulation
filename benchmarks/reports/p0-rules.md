# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:b720ce7b117b2f8ee48a02e2803c271262117ccc334bec92de65106da08042b7 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T13:10:45.1946162+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p0 --output benchmarks/reports/p0-rules.json --markdown-output benchmarks/reports/p0-rules.md --baseline benchmarks/reports/baseline-p0-rules.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-RULE-001 | p0 | 0x0000000000005eed | sha256:87b7380096fd83cf418c6b3ef5e895af056558e6659c9d87e839cfeea3d4cdf7 | 1.295 | 5.296 | 5.296 | 5.296 | PASS | -89.1 / -77.1 |
| BENCH-ATTR-001 | p0 | 0x0000000000005eed | sha256:9121315387ddc576a759ca1eae61c63d10ee878d3688f07a556fddc6baed6a79 | 3.696 | 5.378 | 5.378 | 5.378 | PASS | +8.0 / -22.3 |

## BENCH-RULE-001 (RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 30/15; Ticks: 15
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p0 --output benchmarks/reports/p0-rules.json --markdown-output benchmarks/reports/p0-rules.md --baseline benchmarks/reports/baseline-p0-rules.json`
- DatasetHash: sha256:87b7380096fd83cf418c6b3ef5e895af056558e6659c9d87e839cfeea3d4cdf7
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=5.296 ms, P99=5.296 ms.
- Bottleneck: Hot trigger buckets wake thousands of rule instances per signal; every hot instance evaluates its condition and targets, plans actions and commits its commands through a fresh IntentBuffer and CommitCoordinator batch.
- Optimization suggestions: Bound the CommitCoordinator idempotency retention so accepted command results stop accumulating in GC-heavy dictionaries; Commit rule actions once per signal instead of once per hot instance; Partition hot trigger buckets by scope to bound fan-out
- Baseline comparison: P50 -89.1%, P95 -77.1%, P99 -77.1%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-rules.json
- Latency: P50=1.295 ms, P95=5.296 ms, P99=5.296 ms, max=5.296 ms, samples=15
- GC: gen0=1, gen1=1, gen2=0, allocatedBytes=11137808, bytes/op=742520.533, bytes/tick=742520.533, pauseDeltaMs=3.944, slopeBytes/tick=-514171.4, retainedDeltaBytes=-4852832

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 0,
  "eventEnqueued": 0,
  "eventDequeued": 0,
  "eventBackpressureRejections": 0,
  "causalRounds": 0,
  "eventsPerSecond": 0,
  "queueBacklog": 0,
  "queueBacklogPeak": 0,
  "timerCount": 0,
  "timerScheduled": 0,
  "timerDue": 0,
  "timerPending": 0,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 0,
  "timerCoalesceEmissions": 0,
  "ruleInstanceCount": 1000,
  "rulePlanCount": 32,
  "ruleWakeupCount": 10199,
  "ruleConditionHit": 5499,
  "ruleConditionMiss": 4700,
  "ruleTargetCount": 5499,
  "ruleCommandCount": 5499,
  "ruleBudgetRejections": 15,
  "modifierCount": 0,
  "attributeDefinitionCount": 0,
  "attributeEvaluationCount": 0,
  "attributeDerivedDepth": 0,
  "attributeDerivedFanout": 0,
  "attributeExplainOnCount": 0,
  "relationEdgeCount": 0,
  "relationQueryCount": 0,
  "relationMutationCount": 0,
  "fieldChunkCount": 0,
  "fieldCellCount": 0,
  "fieldDirtyChunkCount": 0,
  "fieldReadCount": 0,
  "fieldWriteCount": 0,
  "fieldSnapshotCount": 0,
  "commandProposed": 5499,
  "commandCommitted": 5499,
  "commandRejected": 0,
  "commandConflict": 0,
  "worldCount": 0,
  "plotCount": 0,
  "damageEventCount": 0,
  "seasonEventCount": 0,
  "cropQualityCount": 0,
  "migrationCount": 0,
  "snapshotBytes": 0,
  "snapshotChunkCount": 0,
  "snapshotEncodeMs": 0,
  "snapshotWriteMs": 0,
  "snapshotReadMs": 0,
  "snapshotRestoreMs": 0,
  "ownedResourceActive": 0,
  "ownedResourceOrphans": 0
}
```

### Stages

| Stage | Count | P50 ms | P95 ms | P99 ms | Max ms | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| compile_setup | 32 | 23.217 | 23.217 | 23.217 | 23.217 | RuleCompiler compile of all bucket definitions; setup excluded from tick latency |
| trigger_index_wakeup | 10199 | 0.018 | 0.024 | 0.024 | 0.024 | TriggerIndex.FindCandidates + RuleWakeupFactory per signal |
| evaluate_condition_actions | 10199 | 1.271 | 5.265 | 5.265 | 5.265 | RuleEvaluator condition/target/ActionPlanner/ActionBatch commit |
| budget_rollback_probe | 15 | 0.007 | 0.012 | 0.012 | 0.012 | RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands |

### Notes

- All rules are compiled by RuleCompiler and evaluated by RuleEvaluator through TriggerIndex candidate lookup.
- 10% of rule instances occupy hot buckets; 20% of signals target hot buckets to model few high fan-out triggers.
- Each measured tick also runs a RemainingInstructions=1 budget probe that must reject with zero commands.

### Limitations

- Hot bucket size grows with total instance count; at P1/P2 a single hot signal wakes thousands of instances.
- Rule actions commit through the real CommitCoordinator and RuleActionBatchCommitter; command handlers accept with zero events so event publication cost is not included.
- Compilation and instance/subscription setup are excluded from tick latency.

## BENCH-ATTR-001 (AttributeCalculator/ModifierStore modifier scale, derived DAG depth/fan-out, Explain on/off)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 30/15; Ticks: 15
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p0 --output benchmarks/reports/p0-rules.json --markdown-output benchmarks/reports/p0-rules.md --baseline benchmarks/reports/baseline-p0-rules.json`
- DatasetHash: sha256:9121315387ddc576a759ca1eae61c63d10ee878d3688f07a556fddc6baed6a79
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=5.378 ms, P99=5.378 ms.
- Bottleneck: AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.
- Optimization suggestions: Avoid LINQ/string allocation in explanation decisions outside diagnostics; Replace per-add dependency graph rebuild with cached dependents/index; Evaluate only dirty derived subgraphs instead of the full DAG order
- Baseline comparison: P50 +8.0%, P95 -22.3%, P99 -22.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-rules.json
- Latency: P50=3.696 ms, P95=5.378 ms, P99=5.378 ms, max=5.378 ms, samples=15
- GC: gen0=1, gen1=0, gen2=0, allocatedBytes=22234856, bytes/op=1482323.733, bytes/tick=1482323.733, pauseDeltaMs=1.688, slopeBytes/tick=165782.543, retainedDeltaBytes=7504544

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 0,
  "eventEnqueued": 0,
  "eventDequeued": 0,
  "eventBackpressureRejections": 0,
  "causalRounds": 0,
  "eventsPerSecond": 0,
  "queueBacklog": 0,
  "queueBacklogPeak": 0,
  "timerCount": 0,
  "timerScheduled": 0,
  "timerDue": 0,
  "timerPending": 0,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 0,
  "timerCoalesceEmissions": 0,
  "ruleInstanceCount": 0,
  "rulePlanCount": 0,
  "ruleWakeupCount": 0,
  "ruleConditionHit": 0,
  "ruleConditionMiss": 0,
  "ruleTargetCount": 0,
  "ruleCommandCount": 0,
  "ruleBudgetRejections": 0,
  "modifierCount": 5000,
  "attributeDefinitionCount": 15,
  "attributeEvaluationCount": 3600,
  "attributeDerivedDepth": 3,
  "attributeDerivedFanout": 2,
  "attributeExplainOnCount": 1800,
  "relationEdgeCount": 0,
  "relationQueryCount": 0,
  "relationMutationCount": 0,
  "fieldChunkCount": 0,
  "fieldCellCount": 0,
  "fieldDirtyChunkCount": 0,
  "fieldReadCount": 0,
  "fieldWriteCount": 0,
  "fieldSnapshotCount": 0,
  "commandProposed": 0,
  "commandCommitted": 0,
  "commandRejected": 0,
  "commandConflict": 0,
  "worldCount": 0,
  "plotCount": 0,
  "damageEventCount": 0,
  "seasonEventCount": 0,
  "cropQualityCount": 0,
  "migrationCount": 0,
  "snapshotBytes": 0,
  "snapshotChunkCount": 0,
  "snapshotEncodeMs": 0,
  "snapshotWriteMs": 0,
  "snapshotReadMs": 0,
  "snapshotRestoreMs": 0,
  "ownedResourceActive": 0,
  "ownedResourceOrphans": 0
}
```

### Stages

| Stage | Count | P50 ms | P95 ms | P99 ms | Max ms | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| invalidate | 480 | 1.434 | 1.52 | 1.52 | 1.52 | ModifierStore Add/Remove invalidating root attribute and transitive dependents |
| evaluate_no_explain | 1800 | 1.131 | 1.229 | 1.229 | 1.229 | AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order |
| evaluate_explain_on | 1800 | 1.104 | 2.816 | 2.816 | 2.816 | AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order |

### Notes

- AttributeRegistry validates the derived dependency DAG and returns topological evaluation order.
- Each tick mutates a root modifier to invalidate dependents, evaluates the DAG with Explain off, then invalidates again and evaluates with Explain on.
- Modifier distribution across 200 targets and 15 attributes; on-pass contributions observed=3120.

### Limitations

- ModifierStore.Add rebuilds the dependency graph for every insertion during setup; very large modifier counts dominate setup time.
- Modifier distribution is uniform round-robin across targets and attributes.
- Explain-on is a diagnostic path; combined tick latency includes both Explain off and Explain on passes.

