# Diagram 07 · Lifecycle and Owned Resource Cleanup

```mermaid
flowchart TD
  A[Rule or Effect Active] --> B[Trigger / Expire / Dispel / Disable]
  B --> C[Mark Retiring at Safe Point]
  C --> D[Freeze New Triggers / Mutations]
  D --> E[Read OwnedResource Keys]
  E --> F[Stable Sort by Resource Kind + StableId]
  F --> G[Idempotent Cleanup: Modifier / Timer / Subscription / Child Effect]
  G --> H{All cleanup succeeded?}
  H -- No --> I[Retiring + RepairRequired + Diagnostic]
  H -- Yes --> J[Remove Indexes and Instance]
```

对象注销前必须确认所有其拥有的 timer、关系边、规则和聚合引用已清理或按 Missing Reference Policy 迁移。
