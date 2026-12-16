# Gsr.Benchmarks.Aggregate Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T13:11:17.5502216+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --aggregate benchmarks/reports/p2-core.json,benchmarks/reports/p2-rules.json,benchmarks/reports/p2-persistence.json,benchmarks/reports/p2-endtoend.json --output benchmarks/reports/p2-summary.json |
| ExitCode | 1 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p2 | 0x0000000000005eed | sha256:e74cb54570108dabe0571760628e8ea05d53566dac22c4d92cda6e0810edd946 | 8.629 | 10.515 | 10.515 | 10.515 | PASS | -86.1 / -95.3 |
| BENCH-EVENT-001 | p2 | 0x0000000000005eed | sha256:3783bfd63cca100420cdefc48a8cfa604c4aeb6e68e63542c2d0262455b5fb8a | 15.374 | 21.906 | 21.906 | 21.906 | PASS | +2.7 / +2.3 |
| BENCH-TIMER-001 | p2 | 0x0000000000005eed | sha256:6e97e77c0bcec3077d33f55e9fd9f1929544fc39fa54115d1588d917fec163c6 | 9.204 | 16.02 | 16.02 | 16.02 | PASS | -11.0 / -14.2 |
| BENCH-REL-001 | p2 | 0x0000000000005eed | sha256:481226c5e88264ae02a4b1246d50d457b10b71a0585d35aa5cb4b100fcb57e0d | 32.964 | 63.606 | 63.606 | 63.606 | PASS | +1.1 / +83.9 REGRESSION>10% |
| BENCH-RULE-001 | p2 | 0x0000000000005eed | sha256:173d92c52c2c403b00cc5af9d45ebcb8850b335cb2e31db8dfd422903ff999a7 | 230.129 | 240.386 | 240.386 | 240.386 | FAIL | -79.4 / -79.4 |
| BENCH-ATTR-001 | p2 | 0x0000000000005eed | sha256:2b74f818649b392d4af3352eb6484db98aa455f86d7a4e26b847585cde41878b | 2.864 | 4.654 | 4.654 | 4.654 | PASS | +9.3 / +27.4 REGRESSION>10% |
| BENCH-PERSIST-001 | p2 | 0x0000000000005eed | sha256:0406aa33158d1f90d461ce1882aeff260eff09c2e3494ba409d65df3e100a8fd | 150.543 | 152.261 | 152.261 | 152.261 | PASS | baseline established |
| BENCH-FIELD-001 | p2 | 0x0000000000005eed | sha256:d909085c72098d6b6070a7b01c86dae2a8b29ab8d3d27a3e84417aaf6c32b19a | 1.437 | 1.447 | 1.447 | 1.447 | PASS | baseline established |
| BENCH-E2E-001 | p2 | 0x0000000000005eed | sha256:53bbc835a4faf0bb87aa030d1aaaddd93bf1de586dbda108f5a8f4b5fca947fa | 47.4 | 55.758 | 55.758 | 55.758 | PASS | -36.1 / -41.3 |

## BENCH-ENTITY-001 (SoaEntityStore multi-component query, structural command buffer and batch update)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json`
- DatasetHash: sha256:e74cb54570108dabe0571760628e8ea05d53566dac22c4d92cda6e0810edd946
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=10.515 ms, P99=10.515 ms, max=10.515 ms.
- Bottleneck: Query sorts all alive matches by StableId and scans entity slots linearly; per-entity Set/Read takes a write/read lock.
- Optimization suggestions: Optimize Query with component-index intersection and pre-sorted dense storage; Batch component updates in contiguous dense-arrays instead of per-entity lock acquisition
- Baseline comparison: P50 -86.1%, P95 -95.3%, P99 -95.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=8.629 ms, P95=10.515 ms, P99=10.515 ms, max=10.515 ms, samples=5
- GC: gen0=0, gen1=0, gen2=0, allocatedBytes=44927184, bytes/op=8985436.8, bytes/tick=8985436.8, pauseDeltaMs=0, slopeBytes/tick=8985142.4, retainedDeltaBytes=44926848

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
| query | 10 | 5.753 | 6.105 | 6.105 | 6.105 | two real IEntityStore.Query calls per tick |
| batch_update | 531250 | 2.533 | 2.569 | 2.569 | 2.569 | Set/Read on active entities |
| structural | 3840 | 0.301 | 2.821 | 2.821 | 2.821 | EntityCommandBuffer create/set/destroy + ApplyStructuralChanges |

### Notes

- All queries, updates and structural changes execute against the production SoaEntityStore.
- profile=p2; entities=500000; active=50000; measured ticks=5.

### Limitations

- P2 500k entities uses the same single-threaded Query sort path; no parallel worker stage is included.
- Latency is one synthetic tick combining query, active update, and structural change work.

## BENCH-EVENT-001 (BoundedEventQueue enqueue/routing/causal rounds/DequeueBatch/hard backpressure)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json`
- DatasetHash: sha256:3783bfd63cca100420cdefc48a8cfa604c4aeb6e68e63542c2d0262455b5fb8a
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=21.906 ms, P99=21.906 ms, max=21.906 ms.
- Bottleneck: BoundedEventQueue uses a SortedSet ordered by the full deterministic key, so enqueue/dequeue is O(log n) with comparer tuple cost.
- Optimization suggestions: Use bucketed per-tick/per-round queues to reduce SortedSet comparisons; Batch envelope creation and avoid per-event payload array allocation in the hot path
- Baseline comparison: P50 +2.7%, P95 +2.3%, P99 +2.3%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=15.374 ms, P95=21.906 ms, P99=21.906 ms, max=21.906 ms, samples=5
- GC: gen0=2, gen1=1, gen2=0, allocatedBytes=35873704, bytes/op=7174740.8, bytes/tick=7174740.8, pauseDeltaMs=1.937, slopeBytes/tick=-1628311.2, retainedDeltaBytes=1554768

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
  "eventsPerSecond": 608661.2495815454,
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
| enqueue_route | 50000 | 11.509 | 16.477 | 16.477 | 16.477 | ReserveCapacity + Publish through EventSchemaRegistry metadata |
| backpressure_probe | 5 | 0 | 0 | 0 | 0 | over-capacity reservation rejected with QueueCapacityExceeded |
| dequeue_causal_rounds | 50000 | 3.906 | 5.428 | 5.428 | 5.428 | DequeueBatch drained across 8 causal rounds |

### Notes

- Each measured iteration reserves and publishes one batch across 8 causal rounds then drains all events.
- Backpressure is verified by a real over-capacity ReserveCapacity probe on every measured tick.

### Limitations

- Event envelopes carry deterministic opaque payload bytes; no event handler dispatch is included in this scenario.
- Hard capacity is set to batch size plus 64 slots; queue backlog is zero at the end of each tick.

## BENCH-TIMER-001 (TimerService mixed short/far timers, same-bucket expiry, CatchUp/Coalesce/Skip)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json`
- DatasetHash: sha256:6e97e77c0bcec3077d33f55e9fd9f1929544fc39fa54115d1588d917fec163c6
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=16.020 ms, P99=16.020 ms, max=16.020 ms.
- Bottleneck: TimerQueue keeps one SortedSet per domain ordered by (Due, Sequence, TimerId); CatchUp can emit multiple overdue occurrences per timer.
- Optimization suggestions: Replace the single SortedSet with timing-wheel buckets for large pending sets; Avoid copying payload memory per timer when payloads are empty
- Baseline comparison: P50 -11.0%, P95 -14.2%, P99 -14.2%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=9.204 ms, P95=16.02 ms, P99=16.02 ms, max=16.02 ms, samples=5
- GC: gen0=2, gen1=1, gen2=0, allocatedBytes=32451944, bytes/op=6490388.8, bytes/tick=6490388.8, pauseDeltaMs=17.666, slopeBytes/tick=-802194.4, retainedDeltaBytes=3704688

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
| schedule | 50000 | 3.735 | 14.023 | 14.023 | 14.023 | short/far one-shot scheduling per tick; fixed repeating timers scheduled in setup |
| pop_due | 25220 | 2.081 | 9.325 | 9.325 | 9.325 | same-bucket short expiry plus fixed CatchUp/Coalesce/Skip timers |

### Notes

- Initial far-future timers and fixed CatchUp/Coalesce/Skip repeating timers are scheduled during setup and remain active throughout the measured run.
- Each measured tick schedules short same-bucket and far one-shot timers and drains every due timer through TimerService.PopDue without hitting the maxCount cap.
- TickStep=1000 vs PeriodUnits=100 deliberately makes fixed CatchUp timers overdue so multiple occurrences are emitted per tick.

### Limitations

- Pending timer count is verified from TimerService.ExportSnapshot after measurement; orphan count compares snapshot active count against scheduled/expired accounting.
- Timer payload bytes are empty in this scenario; payload copy cost is not exercised.

## BENCH-REL-001 (RelationService edge scale, degree distribution, add/remove and dual-index consistency)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 1/5; Ticks: 5
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --profile p2 --output benchmarks/reports/p2-core.json --baseline benchmarks/reports/baseline-p2-core.json`
- DatasetHash: sha256:481226c5e88264ae02a4b1246d50d457b10b71a0585d35aa5cb4b100fcb57e0d
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=63.606 ms, P99=63.606 ms, max=63.606 ms.
- Bottleneck: Every relation Add/Remove recomputes an idempotency fingerprint and updates both adjacency indexes under one lock.
- Optimization suggestions: Reduce fingerprint hashing allocations on repeated Add shapes; Use dense numeric adjacency buckets instead of sorted per-endpoint edge-id lists
- Baseline comparison: P50 +1.1%, P95 +83.9%, P99 +83.9%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-core.json
- Latency: P50=32.964 ms, P95=63.606 ms, P99=63.606 ms, max=63.606 ms, samples=5
- GC: gen0=5, gen1=2, gen2=1, allocatedBytes=70677968, bytes/op=14135593.6, bytes/tick=14135593.6, pauseDeltaMs=9.113, slopeBytes/tick=3798025.6, retainedDeltaBytes=8768360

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
| add_remove | 25000 | 7.319 | 22.054 | 22.054 | 22.054 | RelationService.Add/Remove with idempotency and unique-key indexes |
| outgoing_incoming_query | 320 | 25.547 | 41.552 | 41.552 | 41.552 | bidirectional adjacency index queries |
| index_consistency | 1 | 2056.735 | 2056.735 | 2056.735 | 2056.735 | ValidateIndexConsistency after measurement |

### Notes

- Edges are added with deterministic source/target pairs and unique idempotency keys.
- Each measured tick removes initial edges and adds new edges, then queries outgoing and incoming indexes.
- Active edges after run: 1000000.

### Limitations

- Initial edge insertion happens during setup and is excluded from tick latency.
- Queries target deterministic node indices; node degree distribution is not skewed beyond deterministic uniform sampling.

## BENCH-RULE-001 (RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 30/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p2 --output benchmarks/reports/p2-rules.json --markdown-output benchmarks/reports/p2-rules.md --baseline benchmarks/reports/baseline-p2-rules.json`
- DatasetHash: sha256:173d92c52c2c403b00cc5af9d45ebcb8850b335cb2e31db8dfd422903ff999a7
- Budget: FAIL - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=240.386 ms, P99=240.386 ms, max=240.386 ms.
- Bottleneck: Hot trigger buckets wake thousands of rule instances per signal; every hot instance evaluates its condition and targets, plans actions and commits its commands through a fresh IntentBuffer and CommitCoordinator batch.
- Optimization suggestions: Bound the CommitCoordinator idempotency retention so accepted command results stop accumulating in GC-heavy dictionaries; Commit rule actions once per signal instead of once per hot instance; Partition hot trigger buckets by scope to bound fan-out
- Baseline comparison: P50 -79.4%, P95 -79.4%, P99 -79.4%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-rules.json
- Latency: P50=230.129 ms, P95=240.386 ms, P99=240.386 ms, max=240.386 ms, samples=3
- GC: gen0=34, gen1=17, gen2=0, allocatedBytes=591218960, bytes/op=197072986.667, bytes/tick=197072986.667, pauseDeltaMs=194.084, slopeBytes/tick=24448164, retainedDeltaBytes=83079608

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
  "ruleWakeupCount": 565713,
  "ruleConditionHit": 294287,
  "ruleConditionMiss": 271426,
  "ruleTargetCount": 294287,
  "ruleCommandCount": 294287,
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
  "commandProposed": 294287,
  "commandCommitted": 294287,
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
| compile_setup | 128 | 24.911 | 24.911 | 24.911 | 24.911 | RuleCompiler compile of all bucket definitions; setup excluded from tick latency |
| trigger_index_wakeup | 565713 | 12.991 | 16.573 | 16.573 | 16.573 | TriggerIndex.FindCandidates + RuleWakeupFactory per signal |
| evaluate_condition_actions | 565713 | 213.527 | 238.503 | 238.503 | 238.503 | RuleEvaluator condition/target/ActionPlanner/ActionBatch commit |
| budget_rollback_probe | 3 | 0.015 | 0.031 | 0.031 | 0.031 | RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands |

### Notes

- All rules are compiled by RuleCompiler and evaluated by RuleEvaluator through TriggerIndex candidate lookup.
- 10% of rule instances occupy hot buckets; 20% of signals target hot buckets to model few high fan-out triggers.
- Each measured tick also runs a RemainingInstructions=1 budget probe that must reject with zero commands.

### Limitations

- Hot bucket size grows with total instance count; at P1/P2 a single hot signal wakes thousands of instances.
- Rule actions commit through the real CommitCoordinator and RuleActionBatchCommitter; command handlers accept with zero events so event publication cost is not included.
- Compilation and instance/subscription setup are excluded from tick latency.

## BENCH-ATTR-001 (AttributeCalculator/ModifierStore modifier scale, derived DAG depth/fan-out, Explain on/off)

- Status: COMPLETED; Profile: p2; Warmup/Measure: 30/3; Ticks: 3
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p2 --output benchmarks/reports/p2-rules.json --markdown-output benchmarks/reports/p2-rules.md --baseline benchmarks/reports/baseline-p2-rules.json`
- DatasetHash: sha256:2b74f818649b392d4af3352eb6484db98aa455f86d7a4e26b847585cde41878b
- Budget: PASS - P2 5-10Hz budget requires P95 < 100.0 ms; measured P95=4.654 ms, P99=4.654 ms, max=4.654 ms.
- Bottleneck: AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.
- Optimization suggestions: Avoid LINQ/string allocation in explanation decisions outside diagnostics; Replace per-add dependency graph rebuild with cached dependents/index; Evaluate only dirty derived subgraphs instead of the full DAG order
- Baseline comparison: P50 +9.3%, P95 +27.4%, P99 +27.4%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p2-rules.json
- Latency: P50=2.864 ms, P95=4.654 ms, P99=4.654 ms, max=4.654 ms, samples=3
- GC: gen0=1, gen1=0, gen2=0, allocatedBytes=9113128, bytes/op=3037709.333, bytes/tick=3037709.333, pauseDeltaMs=1.222, slopeBytes/tick=3046976, retainedDeltaBytes=-5618424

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
| invalidate | 48 | 0.607 | 0.756 | 0.756 | 0.756 | ModifierStore Add/Remove invalidating root attribute and transitive dependents |
| evaluate_no_explain | 756 | 1.209 | 2.643 | 2.643 | 2.643 | AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order |
| evaluate_explain_on | 756 | 1.068 | 1.254 | 1.254 | 1.254 | AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order |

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

