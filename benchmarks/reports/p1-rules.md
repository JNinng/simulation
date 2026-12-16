# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:b720ce7b117b2f8ee48a02e2803c271262117ccc334bec92de65106da08042b7 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T11:46:03.9735793+00:00 |
| CommandLine | F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p1 --output benchmarks/reports/p1-rules.json --markdown-output benchmarks/reports/p1-rules.md --baseline benchmarks/reports/baseline-p1-rules.json |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-RULE-001 | p1 | 0x0000000000005eed | sha256:0fbbc21b05e02c7b6536ea4bc20d08fe72dfac7af20b290976d70750ab599837 | 49.962 | 52.294 | 52.294 | 52.294 | FAIL | -75.3 / -89.9 |
| BENCH-ATTR-001 | p1 | 0x0000000000005eed | sha256:b7977da431129194116a31dff326bee63e748f58eca9b52558c184d18643c5e2 | 7.554 | 10.996 | 10.996 | 10.996 | PASS | -22.4 / -18.9 |

## BENCH-RULE-001 (RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 30/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p1 --output benchmarks/reports/p1-rules.json --markdown-output benchmarks/reports/p1-rules.md --baseline benchmarks/reports/baseline-p1-rules.json`
- DatasetHash: sha256:0fbbc21b05e02c7b6536ea4bc20d08fe72dfac7af20b290976d70750ab599837
- Budget: FAIL - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=52.294 ms, P99=52.294 ms.
- Bottleneck: Hot trigger buckets wake thousands of rule instances per signal; RuleEvaluator re-reads instance state, resolves targets, plans actions and commits per hot instance.
- Optimization suggestions: Cache compiled condition evaluation metadata per plan; Batch instance-store compare-and-update and avoid per-evaluation RuleActionBatch allocations; Partition hot trigger buckets by scope to bound fan-out
- Baseline comparison: P50 -75.3%, P95 -89.9%, P99 -89.9%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p1-rules.json
- Latency: P50=49.962 ms, P95=52.294 ms, P99=52.294 ms, max=52.294 ms, samples=5
- GC: gen0=14, gen1=3, gen2=0, allocatedBytes=236900416, bytes/op=47380083.2, bytes/tick=47380083.2, pauseDeltaMs=41.695, slopeBytes/tick=4427353.6, retainedDeltaBytes=14771056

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
  "ruleInstanceCount": 50000,
  "rulePlanCount": 128,
  "ruleWakeupCount": 157144,
  "ruleConditionHit": 81749,
  "ruleConditionMiss": 75395,
  "ruleTargetCount": 81749,
  "ruleCommandCount": 81749,
  "ruleBudgetRejections": 5,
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
  "commandProposed": 81749,
  "commandCommitted": 81749,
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
| compile_setup | 128 | 24.995 | 24.995 | 24.995 | 24.995 | RuleCompiler compile of all bucket definitions; setup excluded from tick latency |
| trigger_index_wakeup | 157144 | 0.277 | 0.339 | 0.339 | 0.339 | TriggerIndex.FindCandidates + RuleWakeupFactory per signal |
| evaluate_condition_actions | 157144 | 49.666 | 51.988 | 51.988 | 51.988 | RuleEvaluator condition/target/ActionPlanner/ActionBatch commit |
| budget_rollback_probe | 5 | 0.014 | 0.035 | 0.035 | 0.035 | RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands |

### Notes

- All rules are compiled by RuleCompiler and evaluated by RuleEvaluator through TriggerIndex candidate lookup.
- 10% of rule instances occupy hot buckets; 20% of signals target hot buckets to model few high fan-out triggers.
- Each measured tick also runs a RemainingInstructions=1 budget probe that must reject with zero commands.

### Limitations

- Hot bucket size grows with total instance count; at P1/P2 a single hot signal wakes thousands of instances.
- Rule actions commit through the real CommitCoordinator and RuleActionBatchCommitter; command handlers accept with zero events so event publication cost is not included.
- Compilation and instance/subscription setup are excluded from tick latency.

## BENCH-ATTR-001 (AttributeCalculator/ModifierStore modifier scale, derived DAG depth/fan-out, Explain on/off)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 30/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p1 --output benchmarks/reports/p1-rules.json --markdown-output benchmarks/reports/p1-rules.md --baseline benchmarks/reports/baseline-p1-rules.json`
- DatasetHash: sha256:b7977da431129194116a31dff326bee63e748f58eca9b52558c184d18643c5e2
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=10.996 ms, P99=10.996 ms.
- Bottleneck: AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.
- Optimization suggestions: Avoid LINQ/string allocation in explanation decisions outside diagnostics; Replace per-add dependency graph rebuild with cached dependents/index; Evaluate only dirty derived subgraphs instead of the full DAG order
- Baseline comparison: P50 -22.4%, P95 -18.9%, P99 -18.9%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p1-rules.json
- Latency: P50=7.554 ms, P95=10.996 ms, P99=10.996 ms, max=10.996 ms, samples=5
- GC: gen0=3, gen1=1, gen2=0, allocatedBytes=48822056, bytes/op=9764411.2, bytes/tick=9764411.2, pauseDeltaMs=7.791, slopeBytes/tick=-658365.6, retainedDeltaBytes=4146272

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
  "modifierCount": 100000,
  "attributeDefinitionCount": 121,
  "attributeEvaluationCount": 9680,
  "attributeDerivedDepth": 4,
  "attributeDerivedFanout": 3,
  "attributeExplainOnCount": 4840,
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
| invalidate | 160 | 2.335 | 7.417 | 7.417 | 7.417 | ModifierStore Add/Remove invalidating root attribute and transitive dependents |
| evaluate_no_explain | 4840 | 2.474 | 2.548 | 2.548 | 2.548 | AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order |
| evaluate_explain_on | 4840 | 2.177 | 3.383 | 3.383 | 3.383 | AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order |

### Notes

- AttributeRegistry validates the derived dependency DAG and returns topological evaluation order.
- Each tick mutates a root modifier to invalidate dependents, evaluates the DAG with Explain off, then invalidates again and evaluates with Explain on.
- Modifier distribution across 2000 targets and 121 attributes; on-pass contributions observed=2040.

### Limitations

- ModifierStore.Add rebuilds the dependency graph for every insertion during setup; very large modifier counts dominate setup time.
- Modifier distribution is uniform round-robin across targets and attributes.
- Explain-on is a diagnostic path; combined tick latency includes both Explain off and Explain on passes.

