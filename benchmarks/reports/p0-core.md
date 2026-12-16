# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T11:39:29.3823920+00:00 |
| CommandLine | F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p0 | 0x0000000000005eed | sha256:81491edb8bafd3b09287b807e2642be65d37c023b022d81fd0cd714e0c4cf1b3 | 3.617 | 5.722 | 6.041 | 6.041 | PASS | -74.2 / -88.8 |
| BENCH-EVENT-001 | p0 | 0x0000000000005eed | sha256:3f69cf430128338de8d5a65ac2dce7b3599acd704e4f5c7650183ecba0d140f9 | 2.147 | 3.162 | 13.838 | 13.838 | PASS | +95.8 / +75.4 REGRESSION>10% |
| BENCH-TIMER-001 | p0 | 0x0000000000005eed | sha256:e9c38adccfa57c97f775371e9e12342eb46c6567f908775af0365de226e10a52 | 0.893 | 1.119 | 8.813 | 8.813 | PASS | +106.7 / +93.7 REGRESSION>10% |
| BENCH-REL-001 | p0 | 0x0000000000005eed | sha256:d47a626409b8ba198b8bda1ec43c04ff366047a972ab222843519d023b41454a | 9.416 | 11.686 | 17.669 | 17.669 | PASS | +107.0 / +118.9 REGRESSION>10% |

## BENCH-ENTITY-001 (SoaEntityStore multi-component query, structural command buffer and batch update)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:81491edb8bafd3b09287b807e2642be65d37c023b022d81fd0cd714e0c4cf1b3
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=5.722 ms, P99=6.041 ms.
- Bottleneck: Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.
- Optimization suggestions: Optimize Query with component-index intersection and pre-sorted dense storage; Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition
- Baseline comparison: P50 -74.2%, P95 -88.8%, P99 -88.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p0-core.json
- Latency: P50=3.617 ms, P95=5.722 ms, P99=6.041 ms, max=6.041 ms, samples=30
- GC: gen0=3, gen1=3, gen2=3, allocatedBytes=58972648, bytes/op=1965754.933, bytes/tick=1965754.933, pauseDeltaMs=0.806, slopeBytes/tick=214053.174, retainedDeltaBytes=11459040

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
| query | 60 | 1.589 | 1.904 | 2.03 | 2.03 | two real IEntityStore.Query calls per tick |
| batch_update | 1275000 | 1.797 | 4.009 | 4.333 | 4.333 | Set/Read on active entities |
| structural | 5760 | 0.11 | 0.135 | 0.145 | 0.145 | EntityCommandBuffer create/set/destroy + ApplyStructuralChanges |

### Notes

- All queries, updates and structural changes execute against the production SoaEntityStore.
- profile=p0; entities=100000; active=20000; measured ticks=30.

### Limitations

- P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.
- Latency is one synthetic tick combining query, active update, and structural change work.

## BENCH-EVENT-001 (BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:3f69cf430128338de8d5a65ac2dce7b3599acd704e4f5c7650183ecba0d140f9
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=3.162 ms, P99=13.838 ms.
- Bottleneck: BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.
- Optimization suggestions: Use bucketed per-tick/per-round queues to reduce SortedSet comparisons; Batch envelope creation and avoid per-event payload array allocation in the hot path
- Baseline comparison: P50 +95.8%, P95 +75.4%, P99 +70.7%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p0-core.json
- Latency: P50=2.147 ms, P95=3.162 ms, P99=13.838 ms, max=13.838 ms, samples=30
- GC: gen0=3, gen1=2, gen2=1, allocatedBytes=21690592, bytes/op=723019.733, bytes/tick=723019.733, pauseDeltaMs=1.304, slopeBytes/tick=-661532.503, retainedDeltaBytes=-52876312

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
  "eventsPerSecond": 388370.1270876513,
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
| enqueue_route | 30000 | 1.672 | 2.696 | 13.351 | 13.351 | ReserveCapacity + Publish through EventSchemaRegistry metadata |
| backpressure_probe | 30 | 0 | 0 | 0 | 0 | over-capacity reservation rejected with QueueCapacityExceeded |
| dequeue_causal_rounds | 30000 | 0.473 | 0.49 | 0.491 | 0.491 | DequeueBatch drained across 8 causal rounds |

### Notes

- Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.
- Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.

### Limitations

- Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.
- Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.

## BENCH-TIMER-001 (TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:e9c38adccfa57c97f775371e9e12342eb46c6567f908775af0365de226e10a52
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=1.119 ms, P99=8.813 ms.
- Bottleneck: TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.
- Optimization suggestions: Replace the single SortedSet with timing-wheel buckets for large pending sets; Avoid copying payload memory per timer when payloads are empty
- Baseline comparison: P50 +106.7%, P95 +93.7%, P99 +1404.2%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p0-core.json
- Latency: P50=0.893 ms, P95=1.119 ms, P99=8.813 ms, max=8.813 ms, samples=30
- GC: gen0=1, gen1=1, gen2=1, allocatedBytes=13002064, bytes/op=433402.133, bytes/tick=433402.133, pauseDeltaMs=7.449, slopeBytes/tick=97940.004, retainedDeltaBytes=-1569352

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
| schedule | 15000 | 0.614 | 0.847 | 8.512 | 8.512 | short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup |
| pop_due | 8820 | 0.279 | 0.305 | 0.305 | 0.305 | same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers |

### Notes

- Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.
- Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.
- TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.

### Limitations

- Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.
- Timer payload bytes are empty in this scenario; payload copy cost is not exercised.

## BENCH-REL-001 (RelationService edge scale, degree distribution, add/remove and dual-index consistency)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 3/30; Ticks: 30
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p0 --output benchmarks/reports/p0-core.json --baseline benchmarks/reports/baseline-p0-core.json`
- DatasetHash: sha256:d47a626409b8ba198b8bda1ec43c04ff366047a972ab222843519d023b41454a
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=11.686 ms, P99=17.669 ms.
- Bottleneck: Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.
- Optimization suggestions: Reduce fingerprint hashing allocations on repeated Add shapes; Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists
- Baseline comparison: P50 +107.0%, P95 +118.9%, P99 +146.6%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p0-core.json
- Latency: P50=9.416 ms, P95=11.686 ms, P99=17.669 ms, max=17.669 ms, samples=30
- GC: gen0=4, gen1=1, gen2=0, allocatedBytes=61612360, bytes/op=2053745.333, bytes/tick=2053745.333, pauseDeltaMs=12.527, slopeBytes/tick=73226.111, retainedDeltaBytes=-3087976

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
| add_remove | 15000 | 2.591 | 3.456 | 3.66 | 3.66 | RelationService.Add/Remove with idempotency and unique-key indexes |
| outgoing_incoming_query | 1920 | 6.474 | 8.394 | 14.213 | 14.213 | bidirectional adjacency index queries |
| index_consistency | 1 | 148.73 | 148.73 | 148.73 | 148.73 | ValidateIndexConsistency after measurement |

### Notes

- Edges are added with deterministic source/target pairs and unique idempotency keys.
- Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.
- Active edges after run: 20000.

### Limitations

- Initial edge insertion happens during setup and is excluded from tick latency.
- Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.

