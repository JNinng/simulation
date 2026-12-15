# Diagram 01 · Assembly Dependencies

```mermaid
flowchart TB
  Host[Host / Engine Adapter]
  Runtime[Gsr.Runtime]
  A[Gsr.Abstractions]
  StoreA[Storage.Abstractions]
  StoreS[Storage.Soa]
  Time[Gsr.Time]
  Events[Gsr.Events]
  Sched[Gsr.Scheduling]
  RuleA[Rules.Abstractions]
  Rules[Rules.Runtime]
  Attr[Gsr.Attributes]
  Rel[Gsr.Relations]
  Spatial[Spatial.Abstractions/Grid]
  Fields[Gsr.Fields]
  PersistA[Persistence.Abstractions]
  Persist[Persistence.Json]
  ModsA[Mods.Abstractions]
  Mods[Mods.Runtime + DSL]
  Combat[Domains.Combat]
  Agri[Domains.Agriculture]
  Calendar[Domains.CalendarWeather]
  Integration[Integrations.CombatAgriculture]
  Host --> Runtime
  Host --> StoreS
  Host --> Time
  Host --> Events
  Host --> Sched
  Host --> Rules
  Host --> Attr
  Host --> Rel
  Host --> Spatial
  Host --> Fields
  Host --> Persist
  Host --> Mods
  Host --> Combat
  Host --> Agri
  Host --> Calendar
  Host --> Integration
  Runtime --> A
  Runtime --> StoreA
  Runtime --> Time
  Runtime --> Events
  Runtime --> Sched
  StoreS --> StoreA
  StoreA --> A
  Time --> A
  Events --> A
  Sched --> A
  Rules --> RuleA
  Rules --> Events
  Rules --> Time
  Rules --> Attr
  RuleA --> A
  Attr --> A
  Rel --> A
  Spatial --> A
  Fields --> A
  Persist --> PersistA
  PersistA --> A
  Mods --> ModsA
  Mods --> RuleA
  Mods --> A
  Combat --> A
  Combat --> Runtime
  Combat --> Attr
  Combat --> Events
  Agri --> A
  Agri --> Runtime
  Agri --> Fields
  Calendar --> Time
  Calendar --> Events
  Integration --> Combat
  Integration --> Agri
  Integration --> Rules
```

Core 项目不向 Domain/Mods/具体 Persistence Codec 反向依赖；Domain 间互相协作通过 Integration Assembly。
