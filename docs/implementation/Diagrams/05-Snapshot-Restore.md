# Diagram 05 · Snapshot and Restore

```mermaid
flowchart TD
  A[SnapshotBarrier] --> B[Freeze CompletedTick + Generation]
  B --> C[Capture Participants in Stable Order]
  C --> D[Validate Schema / Required Chunks / Checksums]
  D --> E[Write Temporary Snapshot]
  E --> F{Flush and Verify?}
  F -- No --> G[Keep Previous Valid Snapshot]
  F -- Yes --> H[Atomic Replace Latest Pointer]
```

```mermaid
flowchart TD
  A[Read Package] --> B[Header / Chunk / Aggregate Checksum]
  B --> C[Content + Runtime Compatibility]
  C --> D[Apply Schema Migrations]
  D --> E[Create Staging World]
  E --> F[Phase A: Restore Primary Records + ID Directory]
  F --> G[Phase B: Resolve ObjectRefs / Definitions]
  G --> H[Rebuild indexes / timers / queues / RNG / workflows]
  H --> I[Validate Owned Resources + Invariants]
  I --> J{All successful?}
  J -- No --> K[Dispose Staging; Active World unchanged]
  J -- Yes --> L[Atomic Activate / Host Swap]
```

恢复过程中不得启用 Timer/Event/Processor，直到引用和索引全部通过验证。
