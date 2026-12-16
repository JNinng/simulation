# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:45:43.9025738+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p0 | 0x0000000000005eed | sha256:81491edb8bafd3b09287b807e2642be65d37c023b022d81fd0cd714e0c4cf1b3 | 16.637 | 50.869 | 51.004 | 51.004 | FAIL | +18.5 / 0.0 REGRESSION>10% |
| BENCH-EVENT-001 | p0 | 0x0000000000005eed | sha256:3f69cf430128338de8d5a65ac2dce7b3599acd704e4f5c7650183ecba0d140f9 | 1.096 | 4.919 | 8.058 | 8.058 | PASS | 0.0 / +172.8 REGRESSION>10% |
| BENCH-TIMER-001 | p0 | 0x0000000000005eed | sha256:e9c38adccfa57c97f775371e9e12342eb46c6567f908775af0365de226e10a52 | 0.455 | 0.622 | 0.665 | 0.665 | PASS | +5.2 / +7.7 |
| BENCH-REL-001 | p0 | 0x0000000000005eed | sha256:d47a626409b8ba198b8bda1ec43c04ff366047a972ab222843519d023b41454a | 4.626 | 7.614 | 7.916 | 7.916 | PASS | +1.7 / +42.6 REGRESSION>10% |

## BENCH-ENTITY-001 (SoaEntityStore multi-component query, structural command buffer and batch update)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:81491edb8bafd3b09287b807e2642be65d37c023b022d81fd0cd714e0c4cf1b3
- Budget: FAIL - P0 60Hz budget requires P95 < 16.7 ms; measured P95=50.869 ms, P99=51.004 ms.
- Bottleneck: Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.
- Optimization suggestions: Optimize Query with component-index intersection and pre-sorted dense storage; Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition
- Baseline comparison: P50 +18.5%, P95 0.0%, P99 -1.2%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-core.json
- Latency: P50=16.637 ms, P95=50.869 ms, P99=51.004 ms, max=51.004 ms, samples=30
- GC: gen0=40, gen1=22, gen2=22, allocatedBytes=680882848, bytes/op=22696094.933, bytes/tick=22696094.933, pauseDeltaMs=12.814, slopeBytes/tick=49210.013, retainedDeltaBytes=16721080

### Metrics

```json
{
  "entityCount": 100000,
  "activeEntityCount": 20000,
  "queryCount": 60,
  "queryMatchCount": 3600000,
  "structuralOps": 5760,
  "componentUpdates": 1275000,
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
| query | 60 | 12.657 | 45.041 | 45.234 | 45.234 | two real IEntityStore.Query calls per tick |
| batch_update | 1275000 | 2.203 | 7.123 | 7.259 | 7.259 | Set/Read on active entities |
| structural | 5760 | 0.088 | 0.138 | 0.453 | 0.453 | EntityCommandBuffer create/set/destroy + ApplyStructuralChanges |

### Notes

- All queries, updates and structural changes execute against the production SoaEntityStore.
- profile=p0; entities=100000; active=20000; measured ticks=30.

### Limitations

- P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.
- Latency is one synthetic tick combining query, active update, and structural change work.

## BENCH-EVENT-001 (BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:3f69cf430128338de8d5a65ac2dce7b3599acd704e4f5c7650183ecba0d140f9
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=4.919 ms, P99=8.057 ms.
- Bottleneck: BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.
- Optimization suggestions: Use bucketed per-tick/per-round queues to reduce SortedSet comparisons; Batch envelope creation and avoid per-event payload array allocation in the hot path
- Baseline comparison: P50 0.0%, P95 +172.8%, P99 -0.6%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-core.json
- Latency: P50=1.096 ms, P95=4.919 ms, P99=8.058 ms, max=8.058 ms, samples=30
- GC: gen0=1, gen1=1, gen2=0, allocatedBytes=21691312, bytes/op=723043.733, bytes/tick=723043.733, pauseDeltaMs=3.672, slopeBytes/tick=11629.088, retainedDeltaBytes=4780912

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 30000,
  "eventEnqueued": 30000,
  "eventDequeued": 30000,
  "eventBackpressureRejections": 30,
  "causalRounds": 8,
  "eventsPerSecond": 685173.9770923501,
  "queueBacklog": 0,
  "queueBacklogPeak": 1000,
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
| enqueue_route | 30000 | 0.851 | 4.665 | 7.798 | 7.798 | ReserveCapacity + Publish through EventSchemaRegistry metadata |
| backpressure_probe | 30 | 0 | 0 | 0 | 0 | over-capacity reservation rejected with QueueCapacityExceeded |
| dequeue_causal_rounds | 30000 | 0.242 | 0.255 | 0.259 | 0.259 | DequeueBatch drained across 8 causal rounds |

### Notes

- Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.
- Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.

### Limitations

- Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.
- Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.

## BENCH-TIMER-001 (TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:e9c38adccfa57c97f775371e9e12342eb46c6567f908775af0365de226e10a52
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=0.622 ms, P99=0.665 ms.
- Bottleneck: TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.
- Optimization suggestions: Replace the single SortedSet with timing-wheel buckets for large pending sets; Avoid copying payload memory per timer when payloads are empty
- Baseline comparison: P50 +5.2%, P95 +7.7%, P99 +13.6%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-core.json
- Latency: P50=0.455 ms, P95=0.622 ms, P99=0.665 ms, max=0.665 ms, samples=30
- GC: gen0=0, gen1=0, gen2=0, allocatedBytes=13002808, bytes/op=433426.933, bytes/tick=433426.933, pauseDeltaMs=0, slopeBytes/tick=435708.001, retainedDeltaBytes=13033520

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
  "timerCount": 26512,
  "timerScheduled": 15000,
  "timerDue": 8820,
  "timerPending": 18262,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 1289,
  "timerCoalesceEmissions": 132,
  "ruleInstanceCount": 0,
  "rulePlanCount": 0,
  "ruleWakeupCount": 0,
  "ruleConditionHit": 0,
  "ruleConditionMiss": 0,
  "ruleTargetCount": 0,
  "ruleCommandCount": 0,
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
| schedule | 15000 | 0.306 | 0.477 | 0.503 | 0.503 | short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup |
| pop_due | 8820 | 0.149 | 0.162 | 0.163 | 0.163 | same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers |

### Notes

- Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.
- Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.
- TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.

### Limitations

- Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.
- Timer payload bytes are empty in this scenario; payload copy cost is not exercised.

## BENCH-REL-001 (RelationService edge scale, degree distribution, add/remove and dual-index consistency)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:d47a626409b8ba198b8bda1ec43c04ff366047a972ab222843519d023b41454a
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=7.614 ms, P99=7.916 ms.
- Bottleneck: Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.
- Optimization suggestions: Reduce fingerprint hashing allocations on repeated Add shapes; Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists
- Baseline comparison: P50 +1.7%, P95 +42.6%, P99 +10.5%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-core.json
- Latency: P50=4.626 ms, P95=7.614 ms, P99=7.916 ms, max=7.916 ms, samples=30
- GC: gen0=4, gen1=2, gen2=1, allocatedBytes=61615104, bytes/op=2053836.8, bytes/tick=2053836.8, pauseDeltaMs=4.962, slopeBytes/tick=-205.259, retainedDeltaBytes=9879136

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
  "modifierCount": 0,
  "attributeDefinitionCount": 0,
  "attributeEvaluationCount": 0,
  "attributeDerivedDepth": 0,
  "attributeDerivedFanout": 0,
  "attributeExplainOnCount": 0,
  "relationEdgeCount": 20000,
  "relationQueryCount": 1920,
  "relationMutationCount": 15000,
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
| add_remove | 15000 | 1.353 | 1.38 | 2.49 | 2.49 | RelationService.Add/Remove with idempotency and unique-key indexes |
| outgoing_incoming_query | 1920 | 3.284 | 5.426 | 6.26 | 6.26 | bidirectional adjacency index queries |
| index_consistency | 1 | 97.395 | 97.395 | 97.395 | 97.395 | ValidateIndexConsistency after measurement |

### Notes

- Edges are added with deterministic source/target pairs and unique idempotency keys.
- Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.
- Active edges after run: 20000.

### Limitations

- Initial edge insertion happens during setup and is excluded from tick latency.
- Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.

