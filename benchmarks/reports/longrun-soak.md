# Gsr.Benchmarks Report

| Field | Value |
| --- | --- |
| ToolVersion | gsr-benchmarks-1.0.0 |
| RuntimeVersion | gsr-benchmarks-1.0.0 |
| ContentSetHash | sha256:9a17b1a2f95dfde592f7caa6a3beb7295b009f22241da2ea15821d16babf2b65 |
| DeterminismProfile | gsr.local-deterministic.v1 |
| TimestampUtc (diagnostic) | 2026-12-16T00:43:47.1921446+00:00 |
| CommandLine | F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile soak --output benchmarks/reports/longrun-soak.json --baseline benchmarks/reports/baseline-longrun-soak.json --update-baseline |
| ExitCode | 0 |
| Machine | OS=Microsoft Windows 10.0.18363; Arch=X64/X64; CPU=28 (Intel64 Family 6 Model 183 Stepping 1, GenuineIntel); Runtime=.NET 10.0.16; GC=Workstation; AvailableMemoryBytes=34112933888 |

## Scenario Summary

| Benchmark | Profile | Seed | DatasetHash | P50 ms | P95 ms | P99 ms | Max ms | Budget | Baseline P50/P95 delta % |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| BENCH-LONGRUN-001 | soak | 0x0000000000005eed | sha256:840b4d18e5f5051f464a7150948e0682e126dff084bff9e9437a6a49e32a850a | 0.001 | 0.006 | 0.021 | 12.714 | PASS | 0.0 / -1.7 |

## BENCH-LONGRUN-001 (Long-run mixed soak: Soa entities, events, timers, attributes, field chunks, owned resources)

- Status: COMPLETED; Profile: soak; Warmup/Measure: 0/1000000; Ticks: 1000000
- Reproduce: `F:\App\project\CSharp\simulation\benchmarks\Gsr.Benchmarks.EndToEnd\bin\Release\net10.0\Gsr.Benchmarks.EndToEnd.dll --profile soak --output benchmarks/reports/longrun-soak.json --baseline benchmarks/reports/baseline-longrun-soak.json --update-baseline`
- DatasetHash: sha256:840b4d18e5f5051f464a7150948e0682e126dff084bff9e9437a6a49e32a850a
- Budget: PASS - Soak checks: ticks=1000000; queueDrained=True; timerPending=4/4; timerOrphans=0; ownedResourceOrphans=0; heapSlope=0.728878 bytes/tick (limit 64.0); retainedDelta=335672 bytes.
- Bottleneck: Heap slope measures steady-state GC heap growth; any positive slope above the limit indicates retained allocation or resource accumulation.
- Optimization suggestions: Check timer seen-id tombstones, event idempotency caches and owned-resource indexes for unbounded growth; Verify long-lived queues and caches evict or bound entries
- Baseline comparison: P50 0.0%, P95 -1.7%, P99 -4.0%; >10% threshold exceeded=false; baseline=F:\App\project\CSharp\simulation\benchmarks\reports\baseline-longrun-soak.json
- Latency: P50=0.001 ms, P95=0.006 ms, P99=0.021 ms, max=12.714 ms, samples=1000000
- GC: gen0=116, gen1=2, gen2=2, allocatedBytes=1974190384, bytes/op=1974.19, bytes/tick=1974.19, pauseDeltaMs=7.38, slopeBytes/tick=0.729, retainedDeltaBytes=335672

### Metrics

```json
{
  "entityCount": 512,
  "activeEntityCount": 16,
  "queryCount": 10000,
  "queryMatchCount": 5120000,
  "structuralOps": 0,
  "componentUpdates": 32000000,
  "eventCount": 1000000,
  "eventEnqueued": 1000000,
  "eventDequeued": 1000000,
  "eventBackpressureRejections": 0,
  "causalRounds": 0,
  "eventsPerSecond": 0,
  "queueBacklog": 0,
  "queueBacklogPeak": 1,
  "timerCount": 4,
  "timerScheduled": 4,
  "timerDue": 131003,
  "timerPending": 4,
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
  "modifierCount": 1,
  "attributeDefinitionCount": 0,
  "attributeEvaluationCount": 10000,
  "attributeDerivedDepth": 0,
  "attributeDerivedFanout": 0,
  "attributeExplainOnCount": 0,
  "relationEdgeCount": 0,
  "relationQueryCount": 0,
  "relationMutationCount": 0,
  "fieldChunkCount": 1,
  "fieldCellCount": 0,
  "fieldDirtyChunkCount": 1,
  "fieldReadCount": 2000,
  "fieldWriteCount": 2000,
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
| tick_total | 1000000 | 0.001 | 0.006 | 0.021 | 12.714 | full mixed soak tick loop |
| entity_query | 10000 | 0.019 | 0.131 | 0.158 | 4.327 | every 100 ticks |
| attribute_eval | 10000 | 0.005 | 0.022 | 0.028 | 8.209 | every 100 ticks |
| field_update | 2000 | 0.002 | 0.007 | 0.011 | 7.669 | every 500 ticks |
| owned_resource_churn | 2000 | 0 | 0.004 | 0.005 | 2.896 | add+remove every 1000 ticks |

### Notes

- Each tick updates 16 active entities, round-trips one event through BoundedEventQueue, drains due timers, and periodically exercises queries, attributes, field chunks and owned resources.
- Timer pending count and owned-resource ledger are checked after the run for orphans; event queue must drain to zero.
- Memory slope is computed by linear regression over heap samples from the second half of the run after a full collection before and after measurement.
- RetainedBytesDelta includes benchmark-owned measurement buffers (stage latency recorders and slope samples) and runtime caches in addition to simulation state; the steady-state slope is the primary leak signal.

### Limitations

- Default soak profile targets 1,000,000 ticks; use --ticks to run shorter smoke durations.
- Soak workload is intentionally lightweight per tick so 1M ticks complete in a bounded single-process run; it is not a substitute for P0/P1/P2 scenario latency budgets.
- GcPauseMsDelta includes the explicit full collections performed for retained-memory measurement.

