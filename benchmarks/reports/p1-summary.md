# Gsr.Benchmarks.Aggregate Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T11:39:31.0575667+00:00 |
| CommandLine | F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --aggregate benchmarks/reports/p1-core.json,benchmarks/reports/p1-rules.json,benchmarks/reports/p1-persistence.json,benchmarks/reports/p1-endtoend.json --output benchmarks/reports/p1-summary.json |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p1 | 0x0000000000005eed | sha256:18e444864cb70d1022d0f09826f495f1c1951ebb381c6c9423b3cf2a19984f64 | 4.234 | 4.552 | 4.552 | 4.552 | PASS | -80.6 / -91.6 |
| BENCH-EVENT-001 | p1 | 0x0000000000005eed | sha256:c1c9abff8b93a127136b4edbfadb6db32ddad2b5738f565049d1c6fab479e634 | 2.648 | 14.487 | 14.487 | 14.487 | PASS | +87.8 / +77.8 REGRESSION>10% |
| BENCH-TIMER-001 | p1 | 0x0000000000005eed | sha256:456e75e38ad4b6ebe86aa4706edaa761c15cdd606395da5d2e53060e77dfcc9a | 2.161 | 7.473 | 7.473 | 7.473 | PASS | +0.9 / -56.3 |
| BENCH-REL-001 | p1 | 0x0000000000005eed | sha256:2b783bde464df2c4c349fe7039e637f9e9b1816be30eee5347fbe97149418ad2 | 23.513 | 32.454 | 32.454 | 32.454 | PASS | +51.0 / +57.5 REGRESSION>10% |
| BENCH-RULE-001 | p1 | 0x0000000000005eed | sha256:0fbbc21b05e02c7b6536ea4bc20d08fe72dfac7af20b290976d70750ab599837 | 49.962 | 52.294 | 52.294 | 52.294 | FAIL | -75.3 / -89.9 |
| BENCH-ATTR-001 | p1 | 0x0000000000005eed | sha256:b7977da431129194116a31dff326bee63e748f58eca9b52558c184d18643c5e2 | 7.554 | 10.996 | 10.996 | 10.996 | PASS | -22.4 / -18.9 |
| BENCH-PERSIST-001 | p1 | 0x0000000000005eed | sha256:bd34b5020eeb1dcdb937a24e4624ff311d5288a6cb09648cbe3cfab4866ed26d | 34.528 | 35.064 | 35.064 | 35.064 | PASS | baseline established |
| BENCH-FIELD-001 | p1 | 0x0000000000005eed | sha256:3e537d80fe4795c6f24c8f4562a4d55b729ed12b0e583bed9e60640669b9d79b | 0.416 | 3.644 | 3.644 | 3.644 | PASS | baseline established |
| BENCH-E2E-001 | p1 | 0x0000000000005eed | sha256:87918130283832822c4b8320ca1dbea3b8ea44a8a9b30552c47374c33888a88b | 14.455 | 15.492 | 15.492 | 15.492 | PASS | baseline established |

## BENCH-ENTITY-001 (SoaEntityStore multi-component query, structural command buffer and batch update)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json`
- DatasetHash: sha256:18e444864cb70d1022d0f09826f495f1c1951ebb381c6c9423b3cf2a19984f64
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=4.552 ms, P99=4.552 ms.
- Bottleneck: Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.
- Optimization suggestions: Optimize Query with component-index intersection and pre-sorted dense storage; Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition
- Baseline comparison: P50 -80.6%, P95 -91.6%, P99 -91.6%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p1-core.json
- Latency: P50=4.234 ms, P95=4.552 ms, P99=4.552 ms, max=4.552 ms, samples=10
- GC: gen0=0, gen1=0, gen2=0, allocatedBytes=20912408, bytes/op=2091240.8, bytes/tick=2091240.8, pauseDeltaMs=0, slopeBytes/tick=2091420.412, retainedDeltaBytes=20912112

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
| query | 20 | 1.798 | 1.874 | 1.874 | 1.874 | two real IEntityStore.Query calls per tick |
| batch_update | 531250 | 2.234 | 2.419 | 2.419 | 2.419 | Set/Read on active entities |
| structural | 3840 | 0.221 | 0.258 | 0.258 | 0.258 | EntityCommandBuffer create/set/destroy + ApplyStructuralChanges |

### Notes

- All queries, updates and structural changes execute against the production SoaEntityStore.
- profile=p1; entities=100000; active=25000; measured ticks=10.

### Limitations

- P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.
- Latency is one synthetic tick combining query, active update, and structural change work.

## BENCH-EVENT-001 (BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json`
- DatasetHash: sha256:c1c9abff8b93a127136b4edbfadb6db32ddad2b5738f565049d1c6fab479e634
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=14.486 ms, P99=14.486 ms.
- Bottleneck: BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.
- Optimization suggestions: Use bucketed per-tick/per-round queues to reduce SortedSet comparisons; Batch envelope creation and avoid per-event payload array allocation in the hot path
- Baseline comparison: P50 +87.8%, P95 +77.8%, P99 +77.8%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p1-core.json
- Latency: P50=2.648 ms, P95=14.487 ms, P99=14.487 ms, max=14.487 ms, samples=10
- GC: gen0=1, gen1=1, gen2=0, allocatedBytes=8502248, bytes/op=850224.8, bytes/tick=850224.8, pauseDeltaMs=0.612, slopeBytes/tick=-1917626.036, retainedDeltaBytes=-10520696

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
  "eventsPerSecond": 310326.10101114586,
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
| enqueue_route | 12000 | 2.095 | 13.877 | 13.877 | 13.877 | ReserveCapacity + Publish through EventSchemaRegistry metadata |
| backpressure_probe | 10 | 0 | 0 | 0 | 0 | over-capacity reservation rejected with QueueCapacityExceeded |
| dequeue_causal_rounds | 12000 | 0.556 | 0.609 | 0.609 | 0.609 | DequeueBatch drained across 8 causal rounds |

### Notes

- Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.
- Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.

### Limitations

- Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.
- Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.

## BENCH-TIMER-001 (TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json`
- DatasetHash: sha256:456e75e38ad4b6ebe86aa4706edaa761c15cdd606395da5d2e53060e77dfcc9a
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=7.473 ms, P99=7.473 ms.
- Bottleneck: TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.
- Optimization suggestions: Replace the single SortedSet with timing-wheel buckets for large pending sets; Avoid copying payload memory per timer when payloads are empty
- Baseline comparison: P50 +0.9%, P95 -56.3%, P99 -56.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p1-core.json
- Latency: P50=2.161 ms, P95=7.473 ms, P99=7.473 ms, max=7.473 ms, samples=10
- GC: gen0=0, gen1=0, gen2=0, allocatedBytes=13189288, bytes/op=1318928.8, bytes/tick=1318928.8, pauseDeltaMs=0, slopeBytes/tick=1322729.067, retainedDeltaBytes=13220672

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
| schedule | 20000 | 1.251 | 1.323 | 1.323 | 1.323 | short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup |
| pop_due | 10440 | 0.923 | 6.293 | 6.293 | 6.293 | same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers |

### Notes

- Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.
- Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.
- TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.

### Limitations

- Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.
- Timer payload bytes are empty in this scenario; payload copy cost is not exercised.

## BENCH-REL-001 (RelationService edge scale, degree distribution, add/remove and dual-index consistency)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 2/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p1 --output benchmarks/reports/p1-core.json --baseline benchmarks/reports/baseline-p1-core.json`
- DatasetHash: sha256:2b783bde464df2c4c349fe7039e637f9e9b1816be30eee5347fbe97149418ad2
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=32.454 ms, P99=32.454 ms.
- Bottleneck: Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.
- Optimization suggestions: Reduce fingerprint hashing allocations on repeated Add shapes; Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists
- Baseline comparison: P50 +51.0%, P95 +57.5%, P99 +57.5%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p1-core.json
- Latency: P50=23.513 ms, P95=32.454 ms, P99=32.454 ms, max=32.454 ms, samples=10
- GC: gen0=4, gen1=2, gen2=0, allocatedBytes=69075768, bytes/op=6907576.8, bytes/tick=6907576.8, pauseDeltaMs=18.2, slopeBytes/tick=845054.885, retainedDeltaBytes=4770640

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
| add_remove | 20000 | 3.581 | 12.269 | 12.269 | 12.269 | RelationService.Add/Remove with idempotency and unique-key indexes |
| outgoing_incoming_query | 640 | 20.035 | 23.718 | 23.718 | 23.718 | bidirectional adjacency index queries |
| index_consistency | 1 | 957.647 | 957.647 | 957.647 | 957.647 | ValidateIndexConsistency after measurement |

### Notes

- Edges are added with deterministic source/target pairs and unique idempotency keys.
- Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.
- Active edges after run: 300000.

### Limitations

- Initial edge insertion happens during setup and is excluded from tick latency.
- Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.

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

## BENCH-PERSIST-001 (JsonSnapshotCodec/AtomicSnapshotStore/SnapshotCaptureCoordinator/StagingWorldRestoreCoordinator and migration)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p1 --output benchmarks/reports/p1-persistence.json --baseline benchmarks/reports/baseline-p1-persistence.json`
- DatasetHash: sha256:bd34b5020eeb1dcdb937a24e4624ff311d5288a6cb09648cbe3cfab4866ed26d
- Budget: PASS - Persistence profile budget P95 < 1500 ms per full snapshot cycle; measured P95=35.064 ms (write P95=10.732 ms, read P95=1.822 ms, restore P95=20.669 ms).
- Bottleneck: JSON entity encoding/decoding, SHA-256 chunk checksums, fsync in AtomicSnapshotStore, and staging-world swap validation dominate.
- Optimization suggestions: Batch entity DTO encoding with Utf8JsonWriter or a versioned binary codec; Reuse checksum buffers and avoid defensive payload copies in capture/read paths; Target fsync only at commit barriers when storage durability allows
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-persistence.json
- Latency: P50=34.528 ms, P95=35.064 ms, P99=35.064 ms, max=35.064 ms, samples=5
- GC: gen0=18, gen1=18, gen2=17, allocatedBytes=166288464, bytes/op=33257692.8, bytes/tick=33257692.8, pauseDeltaMs=5.377, slopeBytes/tick=446772.8, retainedDeltaBytes=3518944

### Metrics

```json
{
  "entityCount": 10000,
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
  "migrationCount": 5,
  "snapshotBytes": 702189,
  "snapshotChunkCount": 1,
  "snapshotEncodeMs": 1.4087,
  "snapshotWriteMs": 10.7316,
  "snapshotReadMs": 1.8216,
  "snapshotRestoreMs": 20.6694,
  "ownedResourceActive": 0,
  "ownedResourceOrphans": 0
}
```

### Stages

| Stage | Count | P50 ms | P95 ms | P99 ms | Max ms | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| dto_generate | 5 | 0.15 | 0.211 | 0.211 | 0.211 | deterministic entity DTO array generation |
| json_encode | 5 | 1.334 | 1.409 | 1.409 | 1.409 | JsonSnapshotCodec source-generated encode |
| manifest_capture | 5 | 1.273 | 1.529 | 1.529 | 1.529 | SnapshotCaptureCoordinator participant chunk checksum/aggregate validation |
| atomic_write | 5 | 10.425 | 10.732 | 10.732 | 10.732 | AtomicSnapshotStore temp write, flush, verify, pointer replace |
| read_latest_verify | 5 | 1.574 | 1.822 | 1.822 | 1.822 | AtomicSnapshotStore readback with aggregate and payload checksum verification |
| staging_restore | 5 | 20.178 | 20.669 | 20.669 | 20.669 | StagingWorldRestoreCoordinator with participant decode and two-phase validation |
| migration_probe | 5 | 0.028 | 0.036 | 0.036 | 0.036 | MigrationRegistry v1->v2 checksum-verified probe |

### Notes

- Each iteration generates a fixed-seed DTO, encodes it with source-generated JSON, captures a manifest, atomically writes to a temp directory, reads and verifies checksums, restores through the staging coordinator, and runs a v1->v2 migration probe.
- Temporary snapshot directory is deleted in finally; results do not rely on residual on-disk files.
- ScenarioMetrics SnapshotEncodeMs/SnapshotWriteMs/SnapshotReadMs/SnapshotRestoreMs store P95 values; full distributions are in PerStage.

### Limitations

- The staging world is a benchmark ISimulationWorld implementation; the real coordinator, participant phases, migration catalog, host-slot swap, and snapshot codec/store are exercised.
- The migration probe uses a dedicated deterministic schema separate from the snapshot chunk schema.
- Budget threshold for Persistence is a scenario-specific target, not the P0/P1/P2 tick latency budget.

## BENCH-FIELD-001 (FieldStore chunk updates, adjacent reads, sparse/dense chunks, snapshot export/restore)

- Status: COMPLETED; Profile: p1; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p1 --output benchmarks/reports/p1-persistence.json --baseline benchmarks/reports/baseline-p1-persistence.json`
- DatasetHash: sha256:3e537d80fe4795c6f24c8f4562a4d55b729ed12b0e583bed9e60640669b9d79b
- Budget: PASS - P1 20Hz budget requires P95 < 50.0 ms and P99 < 75.0 ms; measured P95=3.644 ms, P99=3.644 ms.
- Bottleneck: FieldStore takes a single lock per write batch/read; dense chunks allocate full chunk cell arrays while sparse chunks use dictionaries.
- Optimization suggestions: Batch adjacent reads into a single chunk-level API to avoid repeated global-coordinate floor division; Pool FieldWriteBatch instances and lock once across an atomic commit batch
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p1-persistence.json
- Latency: P50=0.416 ms, P95=3.644 ms, P99=3.644 ms, max=3.644 ms, samples=5
- GC: gen0=4, gen1=4, gen2=1, allocatedBytes=50092056, bytes/op=10018411.2, bytes/tick=10018411.2, pauseDeltaMs=4.885, slopeBytes/tick=-2151296.8, retainedDeltaBytes=-653832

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
  "relationEdgeCount": 0,
  "relationQueryCount": 0,
  "relationMutationCount": 0,
  "fieldChunkCount": 512,
  "fieldCellCount": 9216,
  "fieldDirtyChunkCount": 512,
  "fieldReadCount": 1280,
  "fieldWriteCount": 3200,
  "fieldSnapshotCount": 5,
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
| chunk_update_commit | 3200 | 0.345 | 3.575 | 3.575 | 3.575 | FieldWriteBatch AddDelta + CommitAtomically barrier |
| adjacent_read | 1280 | 0.068 | 0.073 | 0.073 | 0.073 | global-coordinate reads inside and across chunk boundaries |
| snapshot_export | 5 | 1.49 | 1.62 | 1.62 | 1.62 | FieldStore.ExportSnapshot (diagnostic; excluded from tick latency budget) |
| snapshot_restore | 5 | 5.078 | 6.755 | 6.755 | 6.755 | FieldStore.Restore + ValidateConsistency (diagnostic; excluded from tick latency budget) |

### Notes

- Measured tick latency covers chunk updates + atomic commit + adjacent reads across chunk boundaries.
- Snapshot export and restore run every measured iteration, are reported in PerStage, and are excluded from the field tick latency budget.
- Initial chunks are created during setup and excluded from tick latency.

### Limitations

- Dense and sparse chunks are interleaved deterministically by chunk index; each chunk uses the production FieldStore.
- Snapshot export/restore excludes JSON serialization; persistence serialization is covered by BENCH-PERSIST-001.
- Chunk coordinates wrap across an 8x8xZ grid; checksum sentinel=0.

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

