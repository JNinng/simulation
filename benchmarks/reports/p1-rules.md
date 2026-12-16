# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:b720ce7b117b2f8ee48a02e2803c271262117ccc334bec92de65106da08042b7 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T13:10:45.9095824+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p1 --output benchmarks/reports/p1-rules.json --markdown-output benchmarks/reports/p1-rules.md --baseline benchmarks/reports/baseline-p1-rules.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-RULE-001 | p1 | 0x0000000000005eed | sha256:0fbbc21b05e02c7b6536ea4bc20d08fe72dfac7af20b290976d70750ab599837 | 32.172 | 36.199 | 36.199 | 36.199 | PASS | -84.1 / -93.0 |
| BENCH-ATTR-001 | p1 | 0x0000000000005eed | sha256:b7977da431129194116a31dff326bee63e748f58eca9b52558c184d18643c5e2 | 8.06 | 11.514 | 11.514 | 11.514 | PASS | -17.2 / -15.1 |

## BENCH-RULE-001 (RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 30/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p1 --output benchmarks/reports/p1-rules.json --markdown-output benchmarks/reports/p1-rules.md --baseline benchmarks/reports/baseline-p1-rules.json`
- DatasetHash: sha256:0fbbc21b05e02c7b6536ea4bc20d08fe72dfac7af20b290976d70750ab599837
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=36.199 ms, P99=36.199 ms.
- Bottleneck: Hot trigger buckets wake thousands of rule instances per signal; every hot instance evaluates its condition and targets, plans actions and commits its commands through a fresh IntentBuffer and CommitCoordinator batch.
- Optimization suggestions: Bound the CommitCoordinator idempotency retention so accepted command results stop accumulating in GC-heavy dictionaries; Commit rule actions once per signal instead of once per hot instance; Partition hot trigger buckets by scope to bound fan-out
- Baseline comparison: P50 -84.1%, P95 -93.0%, P99 -93.0%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-rules.json
- Latency: P50=32.172 ms, P95=36.199 ms, P99=36.199 ms, max=36.199 ms, samples=5
- GC: gen0=9, gen1=3, gen2=0, allocatedBytes=163663648, bytes/op=32732729.6, bytes/tick=32732729.6, pauseDeltaMs=35.183, slopeBytes/tick=6735648, retainedDeltaBytes=25261352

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
| compile_setup | 128 | 25.64 | 25.64 | 25.64 | 25.64 | RuleCompiler compile of all bucket definitions; setup excluded from tick latency |
| trigger_index_wakeup | 157144 | 0.338 | 0.352 | 0.352 | 0.352 | TriggerIndex.FindCandidates + RuleWakeupFactory per signal |
| evaluate_condition_actions | 157144 | 31.855 | 35.822 | 35.822 | 35.822 | RuleEvaluator condition/target/ActionPlanner/ActionBatch commit |
| budget_rollback_probe | 5 | 0.017 | 0.029 | 0.029 | 0.029 | RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands |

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
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p1 --output benchmarks/reports/p1-rules.json --markdown-output benchmarks/reports/p1-rules.md --baseline benchmarks/reports/baseline-p1-rules.json`
- DatasetHash: sha256:b7977da431129194116a31dff326bee63e748f58eca9b52558c184d18643c5e2
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=11.514 ms, P99=11.514 ms.
- Bottleneck: AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.
- Optimization suggestions: Avoid LINQ/string allocation in explanation decisions outside diagnostics; Replace per-add dependency graph rebuild with cached dependents/index; Evaluate only dirty derived subgraphs instead of the full DAG order
- Baseline comparison: P50 -17.2%, P95 -15.1%, P99 -15.1%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-rules.json
- Latency: P50=8.06 ms, P95=11.514 ms, P99=11.514 ms, max=11.514 ms, samples=5
- GC: gen0=3, gen1=1, gen2=0, allocatedBytes=49398496, bytes/op=9879699.2, bytes/tick=9879699.2, pauseDeltaMs=7.93, slopeBytes/tick=-537529.6, retainedDeltaBytes=4723040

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
| invalidate | 160 | 3.536 | 7.598 | 7.598 | 7.598 | ModifierStore Add/Remove invalidating root attribute and transitive dependents |
| evaluate_no_explain | 4840 | 2.588 | 2.77 | 2.77 | 2.77 | AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order |
| evaluate_explain_on | 4840 | 2.264 | 2.391 | 2.391 | 2.391 | AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order |

### Notes

- AttributeRegistry validates the derived dependency DAG and returns topological evaluation order.
- Each tick mutates a root modifier to invalidate dependents, evaluates the DAG with Explain off, then invalidates again and evaluates with Explain on.
- Modifier distribution across 2000 targets and 121 attributes; on-pass contributions observed=2040.

### Limitations

- ModifierStore.Add rebuilds the dependency graph for every insertion during setup; very large modifier counts dominate setup time.
- Modifier distribution is uniform round-robin across targets and attributes.
- Explain-on is a diagnostic path; combined tick latency includes both Explain off and Explain on passes.

