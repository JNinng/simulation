# Diagram 04 · Domain Transaction and Saga

```mermaid
stateDiagram-v2
  [*] --> Created
  Created --> Preparing
  Preparing --> Prepared: all validations/reservations pass
  Preparing --> Aborted: validation failure
  Prepared --> Committed: atomic authoritative state replace
  Prepared --> Aborted: commit step failed and undo succeeded
  Prepared --> Faulted: undo failed
  Committed --> [*]
  Aborted --> [*]
  Faulted --> [*]
```

```mermaid
sequenceDiagram
  participant W as Workflow/Saga
  participant A as Aggregate A
  participant B as Aggregate B
  participant O as Outbox
  W->>A: Reserve resource (idempotency key)
  A-->>W: ReservationToken A
  W->>B: Reserve resource (idempotency key)
  B-->>W: ReservationToken B
  W->>A: Prepare commit
  W->>B: Prepare commit
  W->>A: Commit (same coordinator barrier)
  W->>B: Commit (same coordinator barrier)
  W->>O: Persist Outbox after logical commit
  O-->>W: External receipt (may retry at least once)
  Note over W,O: Duplicate receipt is deduplicated by RequestId/EventId
```

单个 Aggregate transaction atomic；跨域长流程使用 Saga/补偿账本，不恢复旧对象内存快照。
