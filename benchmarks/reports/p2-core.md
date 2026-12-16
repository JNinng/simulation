# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:42:53.7758682+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json --update-baseline |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p2 | 0x0000000000005eed | sha256:e74cb54570108dabe0571760628e8ea05d53566dac22c4d92cda6e0810edd946 | 62.144 | 222.579 | 222.579 | 222.579 | FAIL | +3.2 / +9.3 |
| BENCH-EVENT-001 | p2 | 0x0000000000005eed | sha256:3783bfd63cca100420cdefc48a8cfa604c4aeb6e68e63542c2d0262455b5fb8a | 14.974 | 21.409 | 21.409 | 21.409 | PASS | +2.5 / +0.5 |
| BENCH-TIMER-001 | p2 | 0x0000000000005eed | sha256:6e97e77c0bcec3077d33f55e9fd9f1929544fc39fa54115d1588d917fec163c6 | 10.344 | 18.667 | 18.667 | 18.667 | PASS | -65.8 / -42.7 |
| BENCH-REL-001 | p2 | 0x0000000000005eed | sha256:481226c5e88264ae02a4b1246d50d457b10b71a0585d35aa5cb4b100fcb57e0d | 32.609 | 34.596 | 34.596 | 34.596 | PASS | +8.6 / -0.4 |

## BENCH-ENTITY-001 (SoaEntityStore multi-component query, structural command buffer and batch update)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json --update-baseline`
- DatasetHash: sha256:e74cb54570108dabe0571760628e8ea05d53566dac22c4d92cda6e0810edd946
- Budget: FAIL - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=222.579 ms, P99=222.579 ms, max=222.579 ms.
- Bottleneck: Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.
- Optimization suggestions: Optimize Query with component-index intersection and pre-sorted dense storage; Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition
- Baseline comparison: P50 +3.2%, P95 +9.3%, P99 +9.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=62.144 ms, P95=222.579 ms, P99=222.579 ms, max=222.579 ms, samples=5
- GC: gen0=16, gen1=2, gen2=2, allocatedBytes=481755536, bytes/op=96351107.2, bytes/tick=96351107.2, pauseDeltaMs=1.36, slopeBytes/tick=-11266843.2, retainedDeltaBytes=42573040

### Metrics

```json
{
  "entityCount": 500000,
  "activeEntityCount": 50000,
  "queryCount": 10,
  "queryMatchCount": 2750000,
  "structuralOps": 3840,
  "componentUpdates": 531250,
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
| query | 10 | 57.923 | 215.361 | 215.361 | 215.361 | two real IEntityStore.Query calls per tick |
| batch_update | 531250 | 4.072 | 5.961 | 5.961 | 5.961 | Set/Read on active entities |
| structural | 3840 | 0.282 | 1.253 | 1.253 | 1.253 | EntityCommandBuffer create/set/destroy + ApplyStructuralChanges |

### Notes

- All queries, updates and structural changes execute against the production SoaEntityStore.
- profile=p2; entities=500000; active=50000; measured ticks=5.

### Limitations

- P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.
- Latency is one synthetic tick combining query, active update, and structural change work.

## BENCH-EVENT-001 (BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json --update-baseline`
- DatasetHash: sha256:3783bfd63cca100420cdefc48a8cfa604c4aeb6e68e63542c2d0262455b5fb8a
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=21.409 ms, P99=21.409 ms, max=21.409 ms.
- Bottleneck: BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.
- Optimization suggestions: Use bucketed per-tick/per-round queues to reduce SortedSet comparisons; Batch envelope creation and avoid per-event payload array allocation in the hot path
- Baseline comparison: P50 +2.5%, P95 +0.5%, P99 +0.5%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=14.974 ms, P95=21.409 ms, P99=21.409 ms, max=21.409 ms, samples=5
- GC: gen0=2, gen1=0, gen2=0, allocatedBytes=35873848, bytes/op=7174769.6, bytes/tick=7174769.6, pauseDeltaMs=2.588, slopeBytes/tick=-66004, retainedDeltaBytes=6577512

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 50000,
  "eventEnqueued": 50000,
  "eventDequeued": 50000,
  "eventBackpressureRejections": 5,
  "causalRounds": 8,
  "eventsPerSecond": 619567.1703747762,
  "queueBacklog": 0,
  "queueBacklogPeak": 10000,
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
| enqueue_route | 50000 | 11.038 | 15.991 | 15.991 | 15.991 | ReserveCapacity + Publish through EventSchemaRegistry metadata |
| backpressure_probe | 5 | 0 | 0.002 | 0.002 | 0.002 | over-capacity reservation rejected with QueueCapacityExceeded |
| dequeue_causal_rounds | 50000 | 3.942 | 5.417 | 5.417 | 5.417 | DequeueBatch drained across 8 causal rounds |

### Notes

- Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.
- Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.

### Limitations

- Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.
- Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.

## BENCH-TIMER-001 (TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json --update-baseline`
- DatasetHash: sha256:6e97e77c0bcec3077d33f55e9fd9f1929544fc39fa54115d1588d917fec163c6
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=18.667 ms, P99=18.667 ms, max=18.667 ms.
- Bottleneck: TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.
- Optimization suggestions: Replace the single SortedSet with timing-wheel buckets for large pending sets; Avoid copying payload memory per timer when payloads are empty
- Baseline comparison: P50 -65.8%, P95 -42.7%, P99 -42.7%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json; DatasetHash differs from baseline; latency comparison may not be equivalent.
- Latency: P50=10.344 ms, P95=18.667 ms, P99=18.667 ms, max=18.667 ms, samples=5
- GC: gen0=2, gen1=1, gen2=0, allocatedBytes=32452088, bytes/op=6490417.6, bytes/tick=6490417.6, pauseDeltaMs=19.375, slopeBytes/tick=-49947.2, retainedDeltaBytes=6496216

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
  "timerCount": 1060012,
  "timerScheduled": 50000,
  "timerDue": 25220,
  "timerPending": 1030012,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 209,
  "timerCoalesceEmissions": 24,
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
| schedule | 50000 | 3.566 | 16.618 | 16.618 | 16.618 | short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup |
| pop_due | 25220 | 2.049 | 9.023 | 9.023 | 9.023 | same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers |

### Notes

- Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.
- Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.
- TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.

### Limitations

- Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.
- Timer payload bytes are empty in this scenario; payload copy cost is not exercised.

## BENCH-REL-001 (RelationService edge scale, degree distribution, add/remove and dual-index consistency)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json --update-baseline`
- DatasetHash: sha256:481226c5e88264ae02a4b1246d50d457b10b71a0585d35aa5cb4b100fcb57e0d
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=34.596 ms, P99=34.596 ms, max=34.596 ms.
- Bottleneck: Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.
- Optimization suggestions: Reduce fingerprint hashing allocations on repeated Add shapes; Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists
- Baseline comparison: P50 +8.6%, P95 -0.4%, P99 -0.4%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=32.609 ms, P95=34.596 ms, P99=34.596 ms, max=34.596 ms, samples=5
- GC: gen0=5, gen1=2, gen2=0, allocatedBytes=70677024, bytes/op=14135404.8, bytes/tick=14135404.8, pauseDeltaMs=15.472, slopeBytes/tick=-1797122.4, retainedDeltaBytes=-8900400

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
  "relationEdgeCount": 1000000,
  "relationQueryCount": 320,
  "relationMutationCount": 25000,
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
| add_remove | 25000 | 8.438 | 11.968 | 11.968 | 11.968 | RelationService.Add/Remove with idempotency and unique-key indexes |
| outgoing_incoming_query | 320 | 23.113 | 27.924 | 27.924 | 27.924 | bidirectional adjacency index queries |
| index_consistency | 1 | 2025.935 | 2025.935 | 2025.935 | 2025.935 | ValidateIndexConsistency after measurement |

### Notes

- Edges are added with deterministic source/target pairs and unique idempotency keys.
- Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.
- Active edges after run: 1000000.

### Limitations

- Initial edge insertion happens during setup and is excluded from tick latency.
- Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.

