# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:9a17b1a2f95dfde592f7caa6a3beb7295b009f22241da2ea15821d16babf2b65 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:45:47.8237550+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p0 --output benchmarks/reports/p0-endtoend.json --baseline benchmarks/reports/baseline-p0-endtoend.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-E2E-001 | p0 | 0x0000000000005eed | sha256:14d02d54368c7f6df9d727f27ef3ccf022b1dc8fe9c9ce25a82f432067d016eb | 2.771 | 3.568 | 3.568 | 3.568 | PASS | -5.9 / -1.2 |

## BENCH-E2E-001 (Scaled Fire-to-Fertility E2E: combat -> rule -> agriculture -> season timer -> event queue -> crop quality)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 1/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p0 --output benchmarks/reports/p0-endtoend.json --baseline benchmarks/reports/baseline-p0-endtoend.json`
- DatasetHash: sha256:14d02d54368c7f6df9d727f27ef3ccf022b1dc8fe9c9ce25a82f432067d016eb
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=3.568 ms, P99=3.568 ms.
- Bottleneck: Illustrative scaled E2E script cycle across all worlds; hot path is repeated rule evaluation, spatial target resolution, soil transactions, and crop season settlement per world.
- Optimization suggestions: Batch seasonal crop processing across plots instead of per-world handler chains; Reuse spatial query results across repeated fire events on the same target in a tick; Parallelize independent worlds only after preserving single-writer per-world determinism
- Baseline comparison: P50 -5.9%, P95 -1.2%, P99 -1.2%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-endtoend.json
- Latency: P50=2.771 ms, P95=3.568 ms, P99=3.568 ms, max=3.568 ms, samples=10
- GC: gen0=2, gen1=1, gen2=0, allocatedBytes=32700928, bytes/op=3270092.8, bytes/tick=3270092.8, pauseDeltaMs=1.885, slopeBytes/tick=-479616.824, retainedDeltaBytes=-1061696

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 112,
  "eventEnqueued": 0,
  "eventDequeued": 0,
  "eventBackpressureRejections": 0,
  "causalRounds": 0,
  "eventsPerSecond": 0,
  "queueBacklog": 0,
  "queueBacklogPeak": 8,
  "timerCount": 16,
  "timerScheduled": 16,
  "timerDue": 8,
  "timerPending": 8,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 0,
  "timerCoalesceEmissions": 0,
  "ruleInstanceCount": 8,
  "rulePlanCount": 8,
  "ruleWakeupCount": 16,
  "ruleConditionHit": 0,
  "ruleConditionMiss": 0,
  "ruleTargetCount": 0,
  "ruleCommandCount": 16,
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
  "commandProposed": 40,
  "commandCommitted": 40,
  "commandRejected": 0,
  "commandConflict": 0,
  "worldCount": 8,
  "plotCount": 16,
  "damageEventCount": 16,
  "seasonEventCount": 8,
  "cropQualityCount": 16,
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
| snapshot_reset_restore | 80 | 3.584 | 5.026 | 5.026 | 5.026 | LoadSnapshot per world from fixed initial snapshot; excluded from script latency budget |
| timer_schedule | 16 | 0.016 | 0.029 | 0.029 | 0.029 | TimerService schedule of season and far timers |
| damage_combat_rule_agriculture | 160 | 2.086 | 2.895 | 2.895 | 2.895 | DeliverDamage: combat pipeline -> rule -> spatial targets -> soil commands -> commit |
| timer_pop_due | 8 | 0.007 | 0.009 | 0.009 | 0.009 | TimerService.PopDue for same-bucket season timers |
| event_queue_publish | 8 | 0.011 | 0.017 | 0.017 | 0.017 | ReserveCapacity + Publish into BoundedEventQueue |
| event_queue_dequeue | 8 | 0.002 | 0.002 | 0.002 | 0.002 | DequeueBatch causal round 0 |
| season_boundary_crop | 8 | 0.647 | 0.81 | 0.81 | 0.81 | ProcessSeasonBoundary: calendar season event -> crop processing commands -> crop quality |

### Notes

- Each world is restored from a fixed initial snapshot before every iteration; reset restore latency is reported separately and excluded from script latency.
- Damage delivery runs the real FireToFertilityScenario DeliverDamage chain; season boundaries are triggered through real TimerService timers and routed through a real BoundedEventQueue.
- Metric counts (events, plots, crops, commands, timers due, queue peak) are from the final measured script cycle.

### Limitations

- FireToFertilityScenario fixes two plots per world; scale is achieved by composing independent worlds, each with its own world identity, rule instance, plots and timers.
- Primary latency measures one complete script cycle across all worlds (all damage packets plus season boundary), not a single 16.7ms tick; comparison with P0/P1/P2 tick budgets is therefore conservative.
- The sample scenario class does not expose per-stage instrumentation; stage boundaries are measured around its public methods plus timer/queue stages.

