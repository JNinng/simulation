# Gsr.Benchmarks.Aggregate Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:3adc8ea17f56a23a0301b7109a230ce6a8f8842903bd7210f1caa6a132ebed19 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T11:39:29.3823920+00:00 |
| CommandLine | F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Core\bin\Release\net10.0\Gsr.Benchmarks.Core.dll --aggregate benchmarks/reports/p0-core.json,benchmarks/reports/p0-rules.json,benchmarks/reports/p0-persistence.json,benchmarks/reports/p0-endtoend.json --output benchmarks/reports/p0-summary.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-ENTITY-001 | p0 | 0x0000000000005eed | sha256:81491edb8bafd3b09287b807e2642be65d37c023b022d81fd0cd714e0c4cf1b3 | 3.617 | 5.722 | 6.041 | 6.041 | PASS | -74.2 / -88.8 |
| BENCH-EVENT-001 | p0 | 0x0000000000005eed | sha256:3f69cf430128338de8d5a65ac2dce7b3599acd704e4f5c7650183ecba0d140f9 | 2.147 | 3.162 | 13.838 | 13.838 | PASS | +95.8 / +75.4 REGRESSION>10% |
| BENCH-TIMER-001 | p0 | 0x0000000000005eed | sha256:e9c38adccfa57c97f775371e9e12342eb46c6567f908775af0365de226e10a52 | 0.893 | 1.119 | 8.813 | 8.813 | PASS | +106.7 / +93.7 REGRESSION>10% |
| BENCH-REL-001 | p0 | 0x0000000000005eed | sha256:d47a626409b8ba198b8bda1ec43c04ff366047a972ab222843519d023b41454a | 9.416 | 11.686 | 17.669 | 17.669 | PASS | +107.0 / +118.9 REGRESSION>10% |
| BENCH-RULE-001 | p0 | 0x0000000000005eed | sha256:87b7380096fd83cf418c6b3ef5e895af056558e6659c9d87e839cfeea3d4cdf7 | 1.764 | 1.865 | 1.865 | 1.865 | PASS | -85.1 / -91.9 |
| BENCH-ATTR-001 | p0 | 0x0000000000005eed | sha256:9121315387ddc576a759ca1eae61c63d10ee878d3688f07a556fddc6baed6a79 | 2.665 | 7.999 | 7.999 | 7.999 | PASS | -22.1 / +15.6 REGRESSION>10% |
| BENCH-PERSIST-001 | p0 | 0x0000000000005eed | sha256:69b4e5d7d44e4d7ae5c1dfa68ece79b02501d8f465f6a4397ce49810bfde9188 | 12.013 | 13.068 | 13.068 | 13.068 | PASS | -1.5 / -0.9 |
| BENCH-FIELD-001 | p0 | 0x0000000000005eed | sha256:1731b536156e7e3e67d6b5c1b5eceda56c169616a739e58b1e22e32a5fbc068c | 0.052 | 0.062 | 0.062 | 0.062 | PASS | -9.3 / -17.4 |
| BENCH-E2E-001 | p0 | 0x0000000000005eed | sha256:14d02d54368c7f6df9d727f27ef3ccf022b1dc8fe9c9ce25a82f432067d016eb | 2.771 | 3.568 | 3.568 | 3.568 | PASS | -5.9 / -1.2 |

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

## BENCH-RULE-001 (RuleCompiler/RuleEvaluator/TriggerIndex/ActionPlanner/ActionBatch/RuleInstanceStore with fan-out, hit/miss and budget rollback)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 30/15; Ticks: 15
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p0 --output benchmarks/reports/p0-rules.json --markdown-output benchmarks/reports/p0-rules.md --baseline benchmarks/reports/baseline-p0-rules.json`
- DatasetHash: sha256:87b7380096fd83cf418c6b3ef5e895af056558e6659c9d87e839cfeea3d4cdf7
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=1.865 ms, P99=1.865 ms.
- Bottleneck: Hot trigger buckets wake thousands of rule instances per signal; RuleEvaluator re-reads instance state, resolves targets, plans actions and commits per hot instance.
- Optimization suggestions: Cache compiled condition evaluation metadata per plan; Batch instance-store compare-and-update and avoid per-evaluation RuleActionBatch allocations; Partition hot trigger buckets by scope to bound fan-out
- Baseline comparison: P50 -85.1%, P95 -91.9%, P99 -91.9%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p0-rules.json
- Latency: P50=1.764 ms, P95=1.865 ms, P99=1.865 ms, max=1.865 ms, samples=15
- GC: gen0=0, gen1=0, gen2=0, allocatedBytes=16051096, bytes/op=1070073.067, bytes/tick=1070073.067, pauseDeltaMs=0, slopeBytes/tick=1072828.571, retainedDeltaBytes=16101800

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
  "ruleInstanceCount": 1000,
  "rulePlanCount": 32,
  "ruleWakeupCount": 10199,
  "ruleConditionHit": 5499,
  "ruleConditionMiss": 4700,
  "ruleTargetCount": 5499,
  "ruleCommandCount": 5499,
  "ruleBudgetRejections": 15,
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
  "commandProposed": 5499,
  "commandCommitted": 5499,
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
| compile_setup | 32 | 23.158 | 23.158 | 23.158 | 23.158 | RuleCompiler compile of all bucket definitions; setup excluded from tick latency |
| trigger_index_wakeup | 10199 | 0.017 | 0.022 | 0.022 | 0.022 | TriggerIndex.FindCandidates + RuleWakeupFactory per signal |
| evaluate_condition_actions | 10199 | 1.739 | 1.838 | 1.838 | 1.838 | RuleEvaluator condition/target/ActionPlanner/ActionBatch commit |
| budget_rollback_probe | 15 | 0.006 | 0.01 | 0.01 | 0.01 | RemainingInstructions=1 probe must fail with BudgetExceeded and zero commands |

### Notes

- All rules are compiled by RuleCompiler and evaluated by RuleEvaluator through TriggerIndex candidate lookup.
- 10% of rule instances occupy hot buckets; 20% of signals target hot buckets to model few high fan-out triggers.
- Each measured tick also runs a RemainingInstructions=1 budget probe that must reject with zero commands.

### Limitations

- Hot bucket size grows with total instance count; at P1/P2 a single hot signal wakes thousands of instances.
- Rule actions commit through the real CommitCoordinator and RuleActionBatchCommitter; command handlers accept with zero events so event publication cost is not included.
- Compilation and instance/subscription setup are excluded from tick latency.

## BENCH-ATTR-001 (AttributeCalculator/ModifierStore modifier scale, derived DAG depth/fan-out, Explain on/off)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 30/15; Ticks: 15
- Reproduce: `F:\App\project\CSharp\simulation-perf-001\benchmarks\Gsr.Benchmarks.Rules\bin\Release\net10.0\Gsr.Benchmarks.Rules.dll --profile p0 --output benchmarks/reports/p0-rules.json --markdown-output benchmarks/reports/p0-rules.md --baseline benchmarks/reports/baseline-p0-rules.json`
- DatasetHash: sha256:9121315387ddc576a759ca1eae61c63d10ee878d3688f07a556fddc6baed6a79
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=7.998 ms, P99=7.998 ms.
- Bottleneck: AttributeCalculator sorts modifier snapshots per key and Explain on allocates contribution/decision strings for every modifier and stage.
- Optimization suggestions: Avoid LINQ/string allocation in explanation decisions outside diagnostics; Replace per-add dependency graph rebuild with cached dependents/index; Evaluate only dirty derived subgraphs instead of the full DAG order
- Baseline comparison: P50 -22.1%, P95 +15.6%, P99 +15.6%; >10% threshold exceeded=true; baseline=F:\App\project\CSharp\simulation-perf-001\benchmarks\reports\baseline-p0-rules.json
- Latency: P50=2.665 ms, P95=7.999 ms, P99=7.999 ms, max=7.999 ms, samples=15
- GC: gen0=1, gen1=1, gen2=0, allocatedBytes=22234856, bytes/op=1482323.733, bytes/tick=1482323.733, pauseDeltaMs=4.976, slopeBytes/tick=55060.314, retainedDeltaBytes=7456264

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
  "modifierCount": 5000,
  "attributeDefinitionCount": 15,
  "attributeEvaluationCount": 3600,
  "attributeDerivedDepth": 3,
  "attributeDerivedFanout": 2,
  "attributeExplainOnCount": 1800,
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
| invalidate | 480 | 1.049 | 1.153 | 1.153 | 1.153 | ModifierStore Add/Remove invalidating root attribute and transitive dependents |
| evaluate_no_explain | 1800 | 0.824 | 5.952 | 5.952 | 5.952 | AttributeCalculator.Calculate(includeExplanation=false) across derived DAG order |
| evaluate_explain_on | 1800 | 0.79 | 0.899 | 0.899 | 0.899 | AttributeCalculator.Calculate(includeExplanation=true) across derived DAG order |

### Notes

- AttributeRegistry validates the derived dependency DAG and returns topological evaluation order.
- Each tick mutates a root modifier to invalidate dependents, evaluates the DAG with Explain off, then invalidates again and evaluates with Explain on.
- Modifier distribution across 200 targets and 15 attributes; on-pass contributions observed=3120.

### Limitations

- ModifierStore.Add rebuilds the dependency graph for every insertion during setup; very large modifier counts dominate setup time.
- Modifier distribution is uniform round-robin across targets and attributes.
- Explain-on is a diagnostic path; combined tick latency includes both Explain off and Explain on passes.

## BENCH-PERSIST-001 (JsonSnapshotCodec/AtomicSnapshotStore/SnapshotCaptureCoordinator/StagingWorldRestoreCoordinator and migration)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 1/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p0 --output benchmarks/reports/p0-persistence.json --baseline benchmarks/reports/baseline-p0-persistence.json`
- DatasetHash: sha256:69b4e5d7d44e4d7ae5c1dfa68ece79b02501d8f465f6a4397ce49810bfde9188
- Budget: PASS - Persistence profile budget P95 < 250 ms per full snapshot cycle; measured P95=13.068 ms (write P95=7.625 ms, read P95=0.737 ms, restore P95=4.132 ms).
- Bottleneck: JSON entity encoding/decoding, SHA-256 chunk checksums, fsync in AtomicSnapshotStore, and staging-world swap validation dominate.
- Optimization suggestions: Batch entity DTO encoding with Utf8JsonWriter or a versioned binary codec; Reuse checksum buffers and avoid defensive payload copies in capture/read paths; Target fsync only at commit barriers when storage durability allows
- Baseline comparison: P50 -1.5%, P95 -0.9%, P99 -0.9%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-persistence.json
- Latency: P50=12.013 ms, P95=13.068 ms, P99=13.068 ms, max=13.068 ms, samples=10
- GC: gen0=16, gen1=16, gen2=16, allocatedBytes=66539304, bytes/op=6653930.4, bytes/tick=6653930.4, pauseDeltaMs=3.227, slopeBytes/tick=42499.976, retainedDeltaBytes=-2530224

### Metrics

```json
{
  "entityCount": 2000,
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
  "migrationCount": 10,
  "snapshotBytes": 139683,
  "snapshotChunkCount": 1,
  "snapshotEncodeMs": 0.9899,
  "snapshotWriteMs": 7.6248,
  "snapshotReadMs": 0.7368,
  "snapshotRestoreMs": 4.1317,
  "ownedResourceActive": 0,
  "ownedResourceOrphans": 0
}
```

### Stages

| Stage | Count | P50 ms | P95 ms | P99 ms | Max ms | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| dto_generate | 10 | 0.032 | 0.415 | 0.415 | 0.415 | deterministic entity DTO array generation |
| json_encode | 10 | 0.287 | 0.99 | 0.99 | 0.99 | JsonSnapshotCodec source-generated encode |
| manifest_capture | 10 | 0.214 | 0.598 | 0.598 | 0.598 | SnapshotCaptureCoordinator participant chunk checksum/aggregate validation |
| atomic_write | 10 | 6.925 | 7.625 | 7.625 | 7.625 | AtomicSnapshotStore temp write, flush, verify, pointer replace |
| read_latest_verify | 10 | 0.425 | 0.737 | 0.737 | 0.737 | AtomicSnapshotStore readback with aggregate and payload checksum verification |
| staging_restore | 10 | 3.967 | 4.132 | 4.132 | 4.132 | StagingWorldRestoreCoordinator with participant decode and two-phase validation |
| migration_probe | 10 | 0.016 | 0.021 | 0.021 | 0.021 | MigrationRegistry v1->v2 checksum-verified probe |

### Notes

- Each iteration generates a fixed-seed DTO, encodes it with source-generated JSON, captures a manifest, atomically writes to a temp directory, reads and verifies checksums, restores through the staging coordinator, and runs a v1->v2 migration probe.
- Temporary snapshot directory is deleted in finally; results do not rely on residual on-disk files.
- ScenarioMetrics SnapshotEncodeMs/SnapshotWriteMs/SnapshotReadMs/SnapshotRestoreMs store P95 values; full distributions are in PerStage.

### Limitations

- The staging world is a benchmark ISimulationWorld implementation; the real coordinator, participant phases, migration catalog, host-slot swap, and snapshot codec/store are exercised.
- The migration probe uses a dedicated deterministic schema separate from the snapshot chunk schema.
- Budget threshold for Persistence is a scenario-specific target, not the P0/P1/P2 tick latency budget.

## BENCH-FIELD-001 (FieldStore chunk updates, adjacent reads, sparse/dense chunks, snapshot export/restore)

- Status: COMPLETED; Profile: p0; Warmup/Measure: 1/10; Ticks: 10
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p0 --output benchmarks/reports/p0-persistence.json --baseline benchmarks/reports/baseline-p0-persistence.json`
- DatasetHash: sha256:1731b536156e7e3e67d6b5c1b5eceda56c169616a739e58b1e22e32a5fbc068c
- Budget: PASS - P0 60Hz budget requires P95 < 16.7 ms; measured P95=0.062 ms, P99=0.062 ms.
- Bottleneck: FieldStore takes a single lock per write batch/read; dense chunks allocate full chunk cell arrays while sparse chunks use dictionaries.
- Optimization suggestions: Batch adjacent reads into a single chunk-level API to avoid repeated global-coordinate floor division; Pool FieldWriteBatch instances and lock once across an atomic commit batch
- Baseline comparison: P50 -9.3%, P95 -17.4%, P99 -17.4%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-p0-persistence.json
- Latency: P50=0.052 ms, P95=0.062 ms, P99=0.062 ms, max=0.062 ms, samples=10
- GC: gen0=1, gen1=1, gen2=0, allocatedBytes=12529648, bytes/op=1252964.8, bytes/tick=1252964.8, pauseDeltaMs=0.994, slopeBytes/tick=317744.824, retainedDeltaBytes=6111848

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
  "fieldChunkCount": 64,
  "fieldCellCount": 1152,
  "fieldDirtyChunkCount": 64,
  "fieldReadCount": 320,
  "fieldWriteCount": 800,
  "fieldSnapshotCount": 10,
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
| chunk_update_commit | 800 | 0.042 | 0.052 | 0.052 | 0.052 | FieldWriteBatch AddDelta + CommitAtomically barrier |
| adjacent_read | 320 | 0.01 | 0.011 | 0.011 | 0.011 | global-coordinate reads inside and across chunk boundaries |
| snapshot_export | 10 | 0.188 | 0.237 | 0.237 | 0.237 | FieldStore.ExportSnapshot (diagnostic; excluded from tick latency budget) |
| snapshot_restore | 10 | 0.658 | 10.123 | 10.123 | 10.123 | FieldStore.Restore + ValidateConsistency (diagnostic; excluded from tick latency budget) |

### Notes

- Measured tick latency covers chunk updates + atomic commit + adjacent reads across chunk boundaries.
- Snapshot export and restore run every measured iteration, are reported in PerStage, and are excluded from the field tick latency budget.
- Initial chunks are created during setup and excluded from tick latency.

### Limitations

- Dense and sparse chunks are interleaved deterministically by chunk index; each chunk uses the production FieldStore.
- Snapshot export/restore excludes JSON serialization; persistence serialization is covered by BENCH-PERSIST-001.
- Chunk coordinates wrap across an 8x8xZ grid; checksum sentinel=0.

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

