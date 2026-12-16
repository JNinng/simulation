# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:b720ce7b117b2f8ee48a02e2803c271262117ccc334bec92de65106da08042b7 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:40:08.9762098+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p2 --output benchmarks/reports/p2-rules.json --baseline benchmarks/reports/baseline-p2-rules.json |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-RULE-001 | p2 | 0x0000000000005eed | sha256:173d92c52c2c403b00cc5af9d45ebcb8850b335cb2e31db8dfd422903ff999a7 | 1116.329 | 1165.145 | 1165.145 | 1165.145 | FAIL | baseline established |
| BENCH-ATTR-001 | p2 | 0x0000000000005eed | sha256:2b74f818649b392d4af3352eb6484db98aa455f86d7a4e26b847585cde41878b | 2.62 | 3.652 | 3.652 | 3.652 | PASS | baseline established |

## BENCH-RULE-001 (RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p2 --output benchmarks/reports/p2-rules.json --baseline benchmarks/reports/baseline-p2-rules.json`
- DatasetHash: sha256:173d92c52c2c403b00cc5af9d45ebcb8850b335cb2e31db8dfd422903ff999a7
- Budget: FAIL - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=1165.145 ms, P99=1165.145 ms, max=1165.145 ms.
- Bottleneck: Hot trigger buckets wake thousands of rule instances per signal; RuleEvaluator re-reads instance state, resolves targets, plans actions and commits per hot instance.
- Optimization suggestions: Cache compiled condition evaluation metadata per plan; Batch instance-store compare-and-update and avoid per-evaluation RuleActionBatch allocations; Partition hot trigger buckets by scope to bound fan-out
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-rules.json
- Latency: P50=1116.329 ms, P95=1165.145 ms, P99=1165.145 ms, max=1165.145 ms, samples=3
- GC: gen0=331, gen1=74, gen2=1, allocatedBytes=5781053944, bytes/op=1927017981.333, bytes/tick=1927017981.333, pauseDeltaMs=524.942, slopeBytes/tick=46282144, retainedDeltaBytes=164735264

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
  "ruleInstanceCount": 150000,
  "rulePlanCount": 128,
  "ruleWakeupCount": 565714,
  "ruleConditionHit": 294283,
  "ruleConditionMiss": 271431,
  "ruleTargetCount": 294283,
  "ruleCommandCount": 294283,
  "ruleBudgetRejections": 3,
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
  "commandProposed": 294283,
  "commandCommitted": 294283,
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
| compile_setup | 128 | 25.414 | 25.414 | 25.414 | 25.414 | RuleCompiler compile of all bucket definitions; setup excluded from tick latency |
| trigger_index_wakeup | 565714 | 15.559 | 17.677 | 17.677 | 17.677 | TriggerIndex.FindCandidates + RuleWakeupFactory per signal |
| evaluate_condition_actions | 565714 | 1100.728 | 1147.435 | 1147.435 | 1147.435 | RuleEvaluator condition/target/ActionPlanner/ActionBatch commit |
| budget_rollback_probe | 3 | 0.015 | 0.302 | 0.302 | 0.302 | RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands |

### Notes

- All rules are compiled by RuleCompiler and evaluated by RuleEvaluator through TriggerIndex candidate lookup.
- 10% of rule instances occupy hot buckets; 20% of signals target hot buckets to model few high fan-out triggers.
- Each measured tick also runs a RemainingInstructions=1 budget probe that must reject with zero commands.

### Limitations

- Hot bucket size grows with total instance count; at P1/P2 a single hot signal wakes thousands of instances.
- Rule actions commit through the real CommitCoordinator and RuleActionBatchCommitter; command handlers accept with zero events so event publication cost is not included.
- Compilation and instance/subscription setup are excluded from tick latency.

## BENCH-ATTR-001 (AttributeCalculator/ModifierStore modifier scale, derived DAG depth/fan-out, Explain on/off)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p2 --output benchmarks/reports/p2-rules.json --baseline benchmarks/reports/baseline-p2-rules.json`
- DatasetHash: sha256:2b74f818649b392d4af3352eb6484db98aa455f86d7a4e26b847585cde41878b
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=3.652 ms, P99=3.652 ms, max=3.652 ms.
- Bottleneck: AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.
- Optimization suggestions: Avoid LINQ/string allocation in explanation decisions outside diagnostics; Replace per-add dependency graph rebuild with cached dependents/index; Evaluate only dirty derived subgraphs instead of the full DAG order
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-rules.json
- Latency: P50=2.62 ms, P95=3.652 ms, P99=3.652 ms, max=3.652 ms, samples=3
- GC: gen0=1, gen1=0, gen2=0, allocatedBytes=9501176, bytes/op=3167058.667, bytes/tick=3167058.667, pauseDeltaMs=0.929, slopeBytes/tick=-4568860, retainedDeltaBytes=-5967264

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
  "modifierCount": 500000,
  "attributeDefinitionCount": 63,
  "attributeEvaluationCount": 1512,
  "attributeDerivedDepth": 5,
  "attributeDerivedFanout": 2,
  "attributeExplainOnCount": 756,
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
| invalidate | 48 | 0.588 | 0.591 | 0.591 | 0.591 | ModifierStore Add/Remove invalidating root attribute and transitive dependents |
| evaluate_no_explain | 756 | 1.045 | 1.102 | 1.102 | 1.102 | AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order |
| evaluate_explain_on | 756 | 0.989 | 1.958 | 1.958 | 1.958 | AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order |

### Notes

- AttributeRegistry validates the derived dependency DAG and returns topological evaluation order.
- Each tick mutates a root modifier to invalidate dependents, evaluates the DAG with Explain off, then invalidates again and evaluates with Explain on.
- Modifier distribution across 5000 targets and 63 attributes; on-pass contributions observed=1212.

### Limitations

- ModifierStore.Add rebuilds the dependency graph for every insertion during setup; very large modifier counts dominate setup time.
- Modifier distribution is uniform round-robin across targets and attributes.
- Explain-on is a diagnostic path; combined tick latency includes both Explain off and Explain on passes.

