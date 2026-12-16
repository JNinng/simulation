# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:007195e96aa1cb225efe74e04543d229e38c091260e7dbdc6960f3193077c1b3 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:40:36.6255919+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p2 --output benchmarks/reports/p2-persistence.json --baseline benchmarks/reports/baseline-p2-persistence.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-PERSIST-001 | p2 | 0x0000000000005eed | sha256:0406aa33158d1f90d461ce1882aeff260eff09c2e3494ba409d65df3e100a8fd | 150.543 | 152.261 | 152.261 | 152.261 | PASS | baseline established |
| BENCH-FIELD-001 | p2 | 0x0000000000005eed | sha256:d909085c72098d6b6070a7b01c86dae2a8b29ab8d3d27a3e84417aaf6c32b19a | 1.437 | 1.447 | 1.447 | 1.447 | PASS | baseline established |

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

