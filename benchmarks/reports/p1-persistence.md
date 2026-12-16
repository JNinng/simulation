# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:007195e96aa1cb225efe74e04543d229e38c091260e7dbdc6960f3193077c1b3 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:39:36.1812890+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p1 --output benchmarks/reports/p1-persistence.json --baseline benchmarks/reports/baseline-p1-persistence.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-PERSIST-001 | p1 | 0x0000000000005eed | sha256:bd34b5020eeb1dcdb937a24e4624ff311d5288a6cb09648cbe3cfab4866ed26d | 34.528 | 35.064 | 35.064 | 35.064 | PASS | baseline established |
| BENCH-FIELD-001 | p1 | 0x0000000000005eed | sha256:3e537d80fe4795c6f24c8f4562a4d55b729ed12b0e583bed9e60640669b9d79b | 0.416 | 3.644 | 3.644 | 3.644 | PASS | baseline established |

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

