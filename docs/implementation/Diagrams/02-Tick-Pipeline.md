# Diagram 02 · Tick Pipeline

```mermaid
sequenceDiagram
  participant H as Host Ingress
  participant K as Tick Coordinator
  participant T as Time & Timer
  participant S as Scheduler DAG
  participant D as Domain Processors
  participant C as Commit Coordinator
  participant E as Event Queue
  participant R as Rule Runtime
  participant L as Lifecycle
  participant P as Snapshot Barrier
  H->>K: Freeze input batch (TargetTick)
  K->>T: Advance TimeDomains
  T->>E: Enqueue due timer events
  K->>S: Build active subgraph
  S->>D: Execute independent processors on immutable snapshot
  D-->>C: IntentBuffers
  C->>C: Sort / validate / commit commands
  C->>E: Publish committed facts
  loop Causal Round 0..7
    E->>R: Dispatch immutable events
    R->>R: Trigger index / condition / target / action plan
    R-->>C: ActionBatch command intents
    C->>C: Commit or rollback ActionBatch
    C->>E: Publish follow-up events
  end
  K->>L: Expiry / cleanup / index maintenance
  K->>K: Invariant checks and TickComplete
  K->>P: Publish consistent snapshot generation
  P-->>H: TickResult / read projection
```

`Causal Round 8` 不执行，超限 ActionBatch rollback + Rule fault; 关键 Core queue capacity 错误可以让 World Faulted。
