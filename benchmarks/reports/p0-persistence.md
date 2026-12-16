# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:007195e96aa1cb225efe74e04543d229e38c091260e7dbdc6960f3193077c1b3 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:45:47.0886319+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.Persistence\bin\Release\net10.0\Gsr.Benchmarks.Persistence.dll --profile p0 --output benchmarks/reports/p0-persistence.json --baseline benchmarks/reports/baseline-p0-persistence.json |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-PERSIST-001 | p0 | 0x0000000000005eed | sha256:69b4e5d7d44e4d7ae5c1dfa68ece79b02501d8f465f6a4397ce49810bfde9188 | 12.013 | 13.068 | 13.068 | 13.068 | PASS | -1.5 / -0.9 |
| BENCH-FIELD-001 | p0 | 0x0000000000005eed | sha256:1731b536156e7e3e67d6b5c1b5eceda56c169616a739e58b1e22e32a5fbc068c | 0.052 | 0.062 | 0.062 | 0.062 | PASS | -9.3 / -17.4 |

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

