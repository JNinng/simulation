# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:42:50.5134274+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json --update-baseline |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p1 | 0x0000000000005eed | sha256:18e444864cb70d1022d0f09826f495f1c1951ebb381c6c9423b3cf2a19984f64 | 21.788 | 53.976 | 53.976 | 53.976 | FAIL | -3.2 / +0.7 |
| BENCH-EVENT-001 | p1 | 0x0000000000005eed | sha256:c1c9abff8b93a127136b4edbfadb6db32ddad2b5738f565049d1c6fab479e634 | 1.41 | 8.147 | 8.147 | 8.147 | PASS | -1.1 / -3.5 |
| BENCH-TIMER-001 | p1 | 0x0000000000005eed | sha256:456e75e38ad4b6ebe86aa4706edaa761c15cdd606395da5d2e53060e77dfcc9a | 2.142 | 17.086 | 17.086 | 17.086 | PASS | -72.3 / -40.5 |
| BENCH-REL-001 | p1 | 0x0000000000005eed | sha256:2b783bde464df2c4c349fe7039e637f9e9b1816be30eee5347fbe97149418ad2 | 15.574 | 20.609 | 20.609 | 20.609 | PASS | +3.3 / +7.2 |

## BENCH-ENTITY-001 (SoaEntityStore multi-component query, structural command buffer and batch update)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json --update-baseline`
- DatasetHash: sha256:18e444864cb70d1022d0f09826f495f1c1951ebb381c6c9423b3cf2a19984f64
- Budget: FAIL - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=53.975 ms, P99=53.975 ms.
- Bottleneck: Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.
- Optimization suggestions: Optimize Query with component-index intersection and pre-sorted dense storage; Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition
- Baseline comparison: P50 -3.2%, P95 +0.7%, P99 +0.7%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-core.json
- Latency: P50=21.788 ms, P95=53.976 ms, P99=53.976 ms, max=53.976 ms, samples=10
- GC: gen0=13, gen1=7, gen2=7, allocatedBytes=229891784, bytes/op=22989178.4, bytes/tick=22989178.4, pauseDeltaMs=3.972, slopeBytes/tick=605443.733, retainedDeltaBytes=-12692880

### Metrics

```json
{
  "entityCount": 100000,
  "activeEntityCount": 25000,
  "queryCount": 20,
  "queryMatchCount": 1250000,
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
| query | 20 | 13.452 | 46.142 | 46.142 | 46.142 | two real IEntityStore.Query calls per tick |
| batch_update | 531250 | 7.706 | 8.298 | 8.298 | 8.298 | Set/Read on active entities |
| structural | 3840 | 0.164 | 0.2 | 0.2 | 0.2 | EntityCommandBuffer create/set/destroy + ApplyStructuralChanges |

### Notes

- All queries, updates and structural changes execute against the production SoaEntityStore.
- profile=p1; entities=100000; active=25000; measured ticks=10.

### Limitations

- P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.
- Latency is one synthetic tick combining query, active update, and structural change work.

## BENCH-EVENT-001 (BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json --update-baseline`
- DatasetHash: sha256:c1c9abff8b93a127136b4edbfadb6db32ddad2b5738f565049d1c6fab479e634
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=8.147 ms, P99=8.147 ms.
- Bottleneck: BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.
- Optimization suggestions: Use bucketed per-tick/per-round queues to reduce SortedSet comparisons; Batch envelope creation and avoid per-event payload array allocation in the hot path
- Baseline comparison: P50 -1.1%, P95 -3.5%, P99 -3.5%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-core.json
- Latency: P50=1.41 ms, P95=8.147 ms, P99=8.147 ms, max=8.147 ms, samples=10
- GC: gen0=1, gen1=0, gen2=0, allocatedBytes=8502512, bytes/op=850251.2, bytes/tick=850251.2, pauseDeltaMs=0.578, slopeBytes/tick=-329230.109, retainedDeltaBytes=-3658304

### Metrics

```json
{
  "entityCount": 0,
  "activeEntityCount": 0,
  "queryCount": 0,
  "queryMatchCount": 0,
  "structuralOps": 0,
  "componentUpdates": 0,
  "eventCount": 12000,
  "eventEnqueued": 12000,
  "eventDequeued": 12000,
  "eventBackpressureRejections": 10,
  "causalRounds": 8,
  "eventsPerSecond": 563668.7318862703,
  "queueBacklog": 0,
  "queueBacklogPeak": 1200,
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
| enqueue_route | 12000 | 1.099 | 7.82 | 7.82 | 7.82 | ReserveCapacity + Publish through EventSchemaRegistry metadata |
| backpressure_probe | 10 | 0 | 0 | 0 | 0 | over-capacity reservation rejected with QueueCapacityExceeded |
| dequeue_causal_rounds | 12000 | 0.303 | 0.327 | 0.327 | 0.327 | DequeueBatch drained across 8 causal rounds |

### Notes

- Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.
- Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.

### Limitations

- Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.
- Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.

## BENCH-TIMER-001 (TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json --update-baseline`
- DatasetHash: sha256:456e75e38ad4b6ebe86aa4706edaa761c15cdd606395da5d2e53060e77dfcc9a
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=17.086 ms, P99=17.086 ms.
- Bottleneck: TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.
- Optimization suggestions: Replace the single SortedSet with timing-wheel buckets for large pending sets; Avoid copying payload memory per timer when payloads are empty
- Baseline comparison: P50 -72.3%, P95 -40.5%, P99 -40.5%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-core.json; DatasetHash differs from baseline; latency comparison may not be equivalent.
- Latency: P50=2.142 ms, P95=17.086 ms, P99=17.086 ms, max=17.086 ms, samples=10
- GC: gen0=2, gen1=2, gen2=1, allocatedBytes=13931328, bytes/op=1393132.8, bytes/tick=1393132.8, pauseDeltaMs=11.726, slopeBytes/tick=-894817.842, retainedDeltaBytes=-10551896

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
  "timerCount": 324012,
  "timerScheduled": 20000,
  "timerDue": 10440,
  "timerPending": 312012,
  "timerOrphans": 0,
  "timerCatchUpEmissions": 449,
  "timerCoalesceEmissions": 48,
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
| schedule | 20000 | 1.432 | 9.653 | 9.653 | 9.653 | short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup |
| pop_due | 10440 | 0.676 | 15.646 | 15.646 | 15.646 | same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers |

### Notes

- Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.
- Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.
- TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.

### Limitations

- Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.
- Timer payload bytes are empty in this scenario; payload copy cost is not exercised.

## BENCH-REL-001 (RelationService edge scale, degree distribution, add/remove and dual-index consistency)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json --update-baseline`
- DatasetHash: sha256:2b783bde464df2c4c349fe7039e637f9e9b1816be30eee5347fbe97149418ad2
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=20.609 ms, P99=20.609 ms.
- Bottleneck: Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.
- Optimization suggestions: Reduce fingerprint hashing allocations on repeated Add shapes; Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists
- Baseline comparison: P50 +3.3%, P95 +7.2%, P99 +7.2%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-core.json
- Latency: P50=15.574 ms, P95=20.609 ms, P99=20.609 ms, max=20.609 ms, samples=10
- GC: gen0=4, gen1=1, gen2=0, allocatedBytes=69076032, bytes/op=6907603.2, bytes/tick=6907603.2, pauseDeltaMs=6.554, slopeBytes/tick=433138.521, retainedDeltaBytes=4359096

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
  "relationEdgeCount": 300000,
  "relationQueryCount": 640,
  "relationMutationCount": 20000,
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
| add_remove | 20000 | 2.744 | 3.901 | 3.901 | 3.901 | RelationService.Add/Remove with idempotency and unique-key indexes |
| outgoing_incoming_query | 640 | 12.72 | 17.864 | 17.864 | 17.864 | bidirectional adjacency index queries |
| index_consistency | 1 | 589.349 | 589.349 | 589.349 | 589.349 | ValidateIndexConsistency after measurement |

### Notes

- Edges are added with deterministic source/target pairs and unique idempotency keys.
- Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.
- Active edges after run: 300000.

### Limitations

- Initial edge insertion happens during setup and is excluded from tick latency.
- Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.

