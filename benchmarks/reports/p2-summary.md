# Gsr.Benchmarks.Aggregate Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:42:53.7758682+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --aggregate benchmarks/reports/p2-core.json,benchmarks/reports/p2-rules.json,benchmarks/reports/p2-persistence.json,benchmarks/reports/p2-endtoend.json --output benchmarks/reports/p2-summary.json |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p2 | 0x0000000000005eed | sha256:e74cb54570108dabe0571760628e8ea05d53566dac22c4d92cda6e0810edd946 | 62.144 | 222.579 | 222.579 | 222.579 | FAIL | +3.2 / +9.3 |
| BENCH-EVENT-001 | p2 | 0x0000000000005eed | sha256:3783bfd63cca100420cdefc48a8cfa604c4aeb6e68e63542c2d0262455b5fb8a | 14.974 | 21.409 | 21.409 | 21.409 | PASS | +2.5 / +0.5 |
| BENCH-TIMER-001 | p2 | 0x0000000000005eed | sha256:6e97e77c0bcec3077d33f55e9fd9f1929544fc39fa54115d1588d917fec163c6 | 10.344 | 18.667 | 18.667 | 18.667 | PASS | -65.8 / -42.7 |
| BENCH-REL-001 | p2 | 0x0000000000005eed | sha256:481226c5e88264ae02a4b1246d50d457b10b71a0585d35aa5cb4b100fcb57e0d | 32.609 | 34.596 | 34.596 | 34.596 | PASS | +8.6 / -0.4 |
| BENCH-RULE-001 | p2 | 0x0000000000005eed | sha256:173d92c52c2c403b00cc5af9d45ebcb8850b335cb2e31db8dfd422903ff999a7 | 1116.329 | 1165.145 | 1165.145 | 1165.145 | FAIL | baseline established |
| BENCH-ATTR-001 | p2 | 0x0000000000005eed | sha256:2b74f818649b392d4af3352eb6484db98aa455f86d7a4e26b847585cde41878b | 2.62 | 3.652 | 3.652 | 3.652 | PASS | baseline established |
| BENCH-PERSIST-001 | p2 | 0x0000000000005eed | sha256:0406aa33158d1f90d461ce1882aeff260eff09c2e3494ba409d65df3e100a8fd | 150.543 | 152.261 | 152.261 | 152.261 | PASS | baseline established |
| BENCH-FIELD-001 | p2 | 0x0000000000005eed | sha256:d909085c72098d6b6070a7b01c86dae2a8b29ab8d3d27a3e84417aaf6c32b19a | 1.437 | 1.447 | 1.447 | 1.447 | PASS | baseline established |
| BENCH-E2E-001 | p2 | 0x0000000000005eed | sha256:53bbc835a4faf0bb87aa030d1aaaddd93bf1de586dbda108f5a8f4b5fca947fa | 74.149 | 95.067 | 95.067 | 95.067 | PASS | baseline established |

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

## BENCH-PERSIST-001 (JsonSnapshotCodec/AtomicSnapshotStore/SnapshotCaptureCoordinator/StagingWorldRestoreCoordinator and migration)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p2 --output benchmarks/reports/p2-persistence.json --baseline benchmarks/reports/baseline-p2-persistence.json`
- DatasetHash: sha256:0406aa33158d1f90d461ce1882aeff260eff09c2e3494ba409d65df3e100a8fd
- Budget: PASS - Persistence profile budget P95 < 6000 ms per full snapshot cycle; measured P95=152.261 ms (write P95=28.954 ms, read P95=9.408 ms, restore P95=107.780 ms).
- Bottleneck: JSON entity encoding/decoding, SHA-256 chunk checksums, fsync in AtomicSnapshotStore, and staging-world swap validation dominate.
- Optimization suggestions: Batch entity DTO encoding with Utf8JsonWriter or a versioned binary codec; Reuse checksum buffers and avoid defensive payload copies in capture/read paths; Target fsync only at commit barriers when storage durability allows
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-persistence.json
- Latency: P50=150.543 ms, P95=152.261 ms, P99=152.261 ms, max=152.261 ms, samples=3
- GC: gen0=11, gen1=11, gen2=8, allocatedBytes=502829544, bytes/op=167609848, bytes/tick=167609848, pauseDeltaMs=17.517, slopeBytes/tick=58332828, retainedDeltaBytes=83019856

### Metrics

```json
{
  "entityCount": 50000,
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
  "migrationCount": 3,
  "snapshotBytes": 3554668,
  "snapshotChunkCount": 1,
  "snapshotEncodeMs": 7.0666,
  "snapshotWriteMs": 28.9536,
  "snapshotReadMs": 9.4083,
  "snapshotRestoreMs": 107.7802,
  "ownedResourceActive": 0,
  "ownedResourceOrphans": 0
}
```

### Stages

| Stage | Count | P50 ms | P95 ms | P99 ms | Max ms | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| dto_generate | 3 | 0.445 | 0.446 | 0.446 | 0.446 | deterministic entity DTO array generation |
| json_encode | 3 | 6.915 | 7.067 | 7.067 | 7.067 | JsonSnapshotCodec source-generated encode |
| manifest_capture | 3 | 6.266 | 7.363 | 7.363 | 7.363 | SnapshotCaptureCoordinator participant chunk checksum/aggregate validation |
| atomic_write | 3 | 25.833 | 28.954 | 28.954 | 28.954 | AtomicSnapshotStore temp write, flush, verify, pointer replace |
| read_latest_verify | 3 | 7.275 | 9.408 | 9.408 | 9.408 | AtomicSnapshotStore readback with aggregate and payload checksum verification |
| staging_restore | 3 | 104.162 | 107.78 | 107.78 | 107.78 | StagingWorldRestoreCoordinator with participant decode and two-phase validation |
| migration_probe | 3 | 0.036 | 0.038 | 0.038 | 0.038 | MigrationRegistry v1->v2 checksum-verified probe |

### Notes

- Each iteration generates a fixed-seed DTO, encodes it with source-generated JSON, captures a manifest, atomically writes to a temp directory, reads and verifies checksums, restores through the staging coordinator, and runs a v1->v2 migration probe.
- Temporary snapshot directory is deleted in finally; results do not rely on residual on-disk files.
- ScenarioMetrics SnapshotEncodeMs/SnapshotWriteMs/SnapshotReadMs/SnapshotRestoreMs store P95 values; full distributions are in PerStage.

### Limitations

- The staging world is a benchmark ISimulationWorld implementation; the real coordinator, participant phases, migration catalog, host-slot swap, and snapshot codec/store are exercised.
- The migration probe uses a dedicated deterministic schema separate from the snapshot chunk schema.
- Budget threshold for Persistence is a scenario-specific target, not the P0/P1/P2 tick latency budget.

## BENCH-FIELD-001 (FieldStore chunk updates, adjacent reads, sparse/dense chunks, snapshot export/restore)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p2 --output benchmarks/reports/p2-persistence.json --baseline benchmarks/reports/baseline-p2-persistence.json`
- DatasetHash: sha256:d909085c72098d6b6070a7b01c86dae2a8b29ab8d3d27a3e84417aaf6c32b19a
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=1.447 ms, P99=1.447 ms, max=1.447 ms.
- Bottleneck: FieldStore takes a single lock per write batch/read; dense chunks allocate full chunk cell arrays while sparse chunks use dictionaries.
- Optimization suggestions: Batch adjacent reads into a single chunk-level API to avoid repeated global-coordinate floor division; Pool FieldWriteBatch instances and lock once across an atomic commit batch
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-persistence.json
- Latency: P50=1.437 ms, P95=1.447 ms, P99=1.447 ms, max=1.447 ms, samples=3
- GC: gen0=9, gen1=9, gen2=2, allocatedBytes=120399904, bytes/op=40133301.333, bytes/tick=40133301.333, pauseDeltaMs=7.736, slopeBytes/tick=207532, retainedDeltaBytes=34290152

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
  "fieldChunkCount": 2048,
  "fieldCellCount": 36864,
  "fieldDirtyChunkCount": 2048,
  "fieldReadCount": 3072,
  "fieldWriteCount": 7680,
  "fieldSnapshotCount": 3,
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
| chunk_update_commit | 7680 | 1.151 | 1.158 | 1.158 | 1.158 | FieldWriteBatch AddDelta + CommitAtomically barrier |
| adjacent_read | 3072 | 0.281 | 0.304 | 0.304 | 0.304 | global-coordinate reads inside and across chunk boundaries |
| snapshot_export | 3 | 6.456 | 7.532 | 7.532 | 7.532 | FieldStore.ExportSnapshot (diagnostic; excluded from tick latency budget) |
| snapshot_restore | 3 | 24.881 | 26.61 | 26.61 | 26.61 | FieldStore.Restore + ValidateConsistency (diagnostic; excluded from tick latency budget) |

### Notes

- Measured tick latency covers chunk updates + atomic commit + adjacent reads across chunk boundaries.
- Snapshot export and restore run every measured iteration, are reported in PerStage, and are excluded from the field tick latency budget.
- Initial chunks are created during setup and excluded from tick latency.

### Limitations

- Dense and sparse chunks are interleaved deterministically by chunk index; each chunk uses the production FieldStore.
- Snapshot export/restore excludes JSON serialization; persistence serialization is covered by BENCH-PERSIST-001.
- Chunk coordinates wrap across an 8x8xZ grid; checksum sentinel=0.

## BENCH-E2E-001 (Scaled Fire-to-Fertility E2E: combat -> rule -> agriculture -> season timer -> event queue -> crop quality)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile p2 --output benchmarks/reports/p2-endtoend.json --baseline benchmarks/reports/baseline-p2-endtoend.json`
- DatasetHash: sha256:53bbc835a4faf0bb87aa030d1aaaddd93bf1de586dbda108f5a8f4b5fca947fa
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=95.067 ms, P99=95.067 ms, max=95.067 ms.
- Bottleneck: Illustrative scaled E2E script cycle across all worlds; hot path is repeated rule evaluation, spatial target resolution, soil transactions, and crop season settlement per world.
- Optimization suggestions: Batch seasonal crop processing across plots instead of per-world handler chains; Reuse spatial query results across repeated fire events on the same target in a tick; Parallelize independent worlds only after preserving single-writer per-world determinism
- Baseline: established at F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-endtoend.json
- Latency: P50=74.149 ms, P95=95.067 ms, P99=95.067 ms, max=95.067 ms, samples=3
- GC: gen0=9, gen1=2, gen2=1, allocatedBytes=149912616, bytes/op=49970872, bytes/tick=49970872, pauseDeltaMs=21.308, slopeBytes/tick=-712028, retainedDeltaBytes=-523128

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
| snapshot_reset_restore | 192 | 29.128 | 40.11 | 40.11 | 40.11 | LoadSnapshot per world from fixed initial snapshot; excluded from script latency budget |
| timer_schedule | 128 | 0.081 | 0.114 | 0.114 | 0.114 | TimerService schedule of season and far timers |
| damage_combat_rule_agriculture | 1536 | 69.187 | 85.472 | 85.472 | 85.472 | DeliverDamage: combat pipeline -> rule -> spatial targets -> soil commands -> commit |
| timer_pop_due | 64 | 0.031 | 0.042 | 0.042 | 0.042 | TimerService.PopDue for same-bucket season timers |
| event_queue_publish | 64 | 0.074 | 0.097 | 0.097 | 0.097 | ReserveCapacity + Publish into BoundedEventQueue |
| event_queue_dequeue | 64 | 0.015 | 0.019 | 0.019 | 0.019 | DequeueBatch causal round 0 |
| season_boundary_crop | 64 | 4.769 | 9.322 | 9.322 | 9.322 | ProcessSeasonBoundary: calendar season event -> crop processing commands -> crop quality |

### Notes

- Each world is restored from a fixed initial snapshot before every iteration; reset restore latency is reported separately and excluded from script latency.
- Damage delivery runs the real FireToFertilityScenario DeliverDamage chain; season boundaries are triggered through real TimerService timers and routed through a real BoundedEventQueue.
- Metric counts (events, plots, crops, commands, timers due, queue peak) are from the final measured script cycle.

### Limitations

- FireToFertilityScenario fixes two plots per world; scale is achieved by composing independent worlds, each with its own world identity, rule instance, plots and timers.
- Primary latency measures one complete script cycle across all worlds (all damage packets plus season boundary), not a single 16.7ms tick; comparison with P0/P1/P2 tick budgets is therefore conservative.
- The sample scenario class does not expose per-stage instrumentation; stage boundaries are measured around its public methods plus timer/queue stages.

