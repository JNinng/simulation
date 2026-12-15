# Diagram 03 · Rule Execution

```mermaid
flowchart TD
  A[Event / Dirty / Relation / Spatial / Timer / Explicit Signal] --> B[Trigger Index Lookup]
  B --> C[Stable Candidate RuleInstance Order]
  C --> D[Load Instance + Definition]
  D --> E{Active, Version, Cooldown, Budget OK?}
  E -- No --> X[Skip or Diagnostic]
  E -- Yes --> F[Typed Condition AST]
  F --> G{Condition True?}
  G -- No --> X
  G -- Yes --> H[Target Resolver]
  H --> I[Validate / Sort / Dedupe / Cap Targets]
  I --> J[Build RuleActionBatch]
  J --> K{Preflight Valid?}
  K -- No --> R[Rollback / Fault Rule]
  K -- Yes --> L[CommitCoordinator]
  L --> M{Domain Commands Commit?}
  M -- No --> R
  M -- Yes --> N[Update Instance + Owned Resources]
  N --> O[Publish Committed Events]
  O --> A
```

Condition/Target 是只读；Actions 通过类型化领域命令变更状态。循环以 CausalityId + RuleInstance + Target + TriggerKey 去重，因果深度和预算有上限。
