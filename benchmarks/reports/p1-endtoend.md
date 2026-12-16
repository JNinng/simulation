# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:9a17b1a2f95dfde592f7caa6a3beb7295b009f22241da2ea15821d16babf2b65 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:39:42.7812531+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p1 --output benchmarks/reports/p1-endtoend.json --baseline benchmarks/reports/baseline-p1-endtoend.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-E2E-001 | p1 | 0x0000000000005eed | sha256:87918130283832822c4b8320ca1dbea3b8ea44a8a9b30552c47374c33888a88b | 14.455 | 15.492 | 15.492 | 15.492 | PASS | baseline established |

## BENCH-E2E-001 (Scaled Fire-to-Fertility E2E: combat -> rule -> agriculture -> season timer -> event queue -> crop quality)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p1 --output benchmarks/reports/p1-endtoend.json --baseline benchmarks/reports/baseline-p1-endtoend.json`
- DatasetHash: sha256:87918130283832822c4b8320ca1dbea3b8ea44a8a9b30552c47374c33888a88b
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=15.492 ms, P99=15.492 ms.
- Bottleneck: Illustrative scaled E2E script cycle across all worlds; hot path is repeated rule evaluation, spatial target resolution, soil transactions, and crop season settlement per world.
- Optimization suggestions: Batch seasonal crop processing across plots instead of per-world handler chains; Reuse spatial query results across repeated fire events on the same target in a tick; Parallelize independent worlds only after preserving single-writer per-world determinism
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-endtoend.json
- Latency: P50=14.455 ms, P95=15.492 ms, P99=15.492 ms, max=15.492 ms, samples=5
- GC: gen0=4, gen1=2, gen2=1, allocatedBytes=63056600, bytes/op=12611320, bytes/tick=12611320, pauseDeltaMs=9.253, slopeBytes/tick=-141640.8, retainedDeltaBytes=-5684856

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 480,
  "eventEnqueued": 0,
  "eventDequeued": 0,
  "eventBackpressureRejections": 0,
  "causalRounds": 0,
  "eventsPerSecond": 0,
  "queueBacklog": 0,
  "queueBacklogPeak": 24,
  "timerCount": 48,
  "timerScheduled": 48,
  "timerDue": 24,
  "timerPending": 24,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 0,
  "timerCoalesceEmissions": 0,
  "ruleInstanceCount": 24,
  "rulePlanCount": 24,
  "ruleWakeupCount": 96,
  "ruleConditionHit": 0,
  "ruleConditionMiss": 0,
  "ruleTargetCount": 0,
  "ruleCommandCount": 96,
  "ruleBudgetRejections": 0,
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
  "commandProposed": 216,
  "commandCommitted": 216,
  "commandRejected": 0,
  "commandConflict": 0,
  "worldCount": 24,
  "plotCount": 48,
  "damageEventCount": 96,
  "seasonEventCount": 24,
  "cropQualityCount": 48,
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
| snapshot_reset_restore | 120 | 10.218 | 11.145 | 11.145 | 11.145 | LoadSnapshot per world from fixed initial snapshot; excluded from script latency budget |
| timer_schedule | 48 | 0.031 | 0.044 | 0.044 | 0.044 | TimerService schedule of season and far timers |
| damage_combat_rule_agriculture | 480 | 11.824 | 13.521 | 13.521 | 13.521 | DeliverDamage: combat pipeline -> rule -> spatial targets -> soil commands -> commit |
| timer_pop_due | 24 | 0.016 | 0.018 | 0.018 | 0.018 | TimerService.PopDue for same-bucket season timers |
| event_queue_publish | 24 | 0.026 | 0.033 | 0.033 | 0.033 | ReserveCapacity + Publish into BoundedEventQueue |
| event_queue_dequeue | 24 | 0.005 | 0.005 | 0.005 | 0.005 | DequeueBatch causal round 0 |
| season_boundary_crop | 24 | 1.89 | 3.942 | 3.942 | 3.942 | ProcessSeasonBoundary: calendar season event -> crop processing commands -> crop quality |

### Notes

- Each world is restored from a fixed initial snapshot before every iteration; reset restore latency is reported separately and excluded from script latency.
- Damage delivery runs the real FireToFertilityScenario DeliverDamage chain; season boundaries are triggered through real TimerService timers and routed through a real BoundedEventQueue.
- Metric counts (events, plots, crops, commands, timers due, queue peak) are from the final measured script cycle.

### Limitations

- FireToFertilityScenario fixes two plots per world; scale is achieved by composing independent worlds, each with its own world identity, rule instance, plots and timers.
- Primary latency measures one complete script cycle across all worlds (all damage packets plus season boundary), not a single 16.7ms tick; comparison with P0/P1/P2 tick budgets is therefore conservative.
- The sample scenario class does not expose per-stage instrumentation; stage boundaries are measured around its public methods plus timer/queue stages.

