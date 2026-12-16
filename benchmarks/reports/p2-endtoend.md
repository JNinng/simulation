# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:9a17b1a2f95dfde592f7caa6a3beb7295b009f22241da2ea15821d16babf2b65 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T13:11:25.2347712+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p2 --output benchmarks/reports/p2-endtoend.json --baseline benchmarks/reports/baseline-p2-endtoend.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-E2E-001 | p2 | 0x0000000000005eed | sha256:53bbc835a4faf0bb87aa030d1aaaddd93bf1de586dbda108f5a8f4b5fca947fa | 47.4 | 55.758 | 55.758 | 55.758 | PASS | -36.1 / -41.3 |

## BENCH-E2E-001 (Scaled Fire-to-Fertility E2E: combat -> rule -> agriculture -> season timer -> event queue -> crop quality)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p2 --output benchmarks/reports/p2-endtoend.json --baseline benchmarks/reports/baseline-p2-endtoend.json`
- DatasetHash: sha256:53bbc835a4faf0bb87aa030d1aaaddd93bf1de586dbda108f5a8f4b5fca947fa
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=55.758 ms, P99=55.758 ms, max=55.758 ms.
- Bottleneck: Illustrative scaled E2E script cycle across all worlds; hot path is repeated rule evaluation, spatial target resolution, soil transactions, and crop season settlement per world.
- Optimization suggestions: Batch seasonal crop processing across plots instead of per-world handler chains; Reuse spatial query results across repeated fire events on the same target in a tick; Parallelize independent worlds only after preserving single-writer per-world determinism
- Baseline comparison: P50 -36.1%, P95 -41.3%, P99 -41.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-endtoend.json
- Latency: P50=47.4 ms, P95=55.758 ms, P99=55.758 ms, max=55.758 ms, samples=3
- GC: gen0=7, gen1=2, gen2=1, allocatedBytes=121764392, bytes/op=40588130.667, bytes/tick=40588130.667, pauseDeltaMs=20.258, slopeBytes/tick=6251424, retainedDeltaBytes=5125144

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 2048,
  "eventEnqueued": 0,
  "eventDequeued": 0,
  "eventBackpressureRejections": 0,
  "causalRounds": 0,
  "eventsPerSecond": 0,
  "queueBacklog": 0,
  "queueBacklogPeak": 64,
  "timerCount": 128,
  "timerScheduled": 128,
  "timerDue": 64,
  "timerPending": 64,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 0,
  "timerCoalesceEmissions": 0,
  "ruleInstanceCount": 64,
  "rulePlanCount": 64,
  "ruleWakeupCount": 512,
  "ruleConditionHit": 0,
  "ruleConditionMiss": 0,
  "ruleTargetCount": 0,
  "ruleCommandCount": 512,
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
  "commandProposed": 1088,
  "commandCommitted": 1088,
  "commandRejected": 0,
  "commandConflict": 0,
  "worldCount": 64,
  "plotCount": 128,
  "damageEventCount": 512,
  "seasonEventCount": 64,
  "cropQualityCount": 128,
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
| snapshot_reset_restore | 192 | 29.503 | 31.234 | 31.234 | 31.234 | LoadSnapshot per world from fixed initial snapshot; excluded from script latency budget |
| timer_schedule | 128 | 0.07 | 0.078 | 0.078 | 0.078 | TimerService schedule of season and far timers |
| damage_combat_rule_agriculture | 1536 | 42.567 | 49.365 | 49.365 | 49.365 | DeliverDamage: combat pipeline -> rule -> spatial targets -> soil commands -> commit |
| timer_pop_due | 64 | 0.033 | 0.072 | 0.072 | 0.072 | TimerService.PopDue for same-bucket season timers |
| event_queue_publish | 64 | 0.077 | 0.115 | 0.115 | 0.115 | ReserveCapacity + Publish into BoundedEventQueue |
| event_queue_dequeue | 64 | 0.015 | 0.023 | 0.023 | 0.023 | DequeueBatch causal round 0 |
| season_boundary_crop | 64 | 4.628 | 6.113 | 6.113 | 6.113 | ProcessSeasonBoundary: calendar season event -> crop processing commands -> crop quality |

### Notes

- Each world is restored from a fixed initial snapshot before every iteration; reset restore latency is reported separately and excluded from script latency.
- Damage delivery runs the real FireToFertilityScenario DeliverDamage chain; season boundaries are triggered through real TimerService timers and routed through a real BoundedEventQueue.
- Metric counts (events, plots, crops, commands, timers due, queue peak) are from the final measured script cycle.

### Limitations

- FireToFertilityScenario fixes two plots per world; scale is achieved by composing independent worlds, each with its own world identity, rule instance, plots and timers.
- Primary latency measures one complete script cycle across all worlds (all damage packets plus season boundary), not a single 16.7ms tick; comparison with P0/P1/P2 tick budgets is therefore conservative.
- The sample scenario class does not expose per-stage instrumentation; stage boundaries are measured around its public methods plus timer/queue stages.

