# 04 · 程序集依赖图与边界校验

## 1. 分层依赖图

```mermaid
flowchart LR
  A[Gsr.Abstractions]
  Runtime[Gsr.Runtime]
  StoreA[Gsr.Storage.Abstractions]
  StoreSoa[Gsr.Storage.Soa]
  StoreEcs[Gsr.Storage.EcsAdapter optional]
  Time[Gsr.Time]
  Sched[Gsr.Scheduling]
  Events[Gsr.Events]
  RuleA[Gsr.Rules.Abstractions]
  Rules[Gsr.Rules.Runtime]
  Attr[Gsr.Attributes]
  Rel[Gsr.Relations]
  SpatialA[Gsr.Spatial.Abstractions]
  SpatialGrid[Gsr.Spatial.Grid]
  Fields[Gsr.Fields]
  PersistA[Gsr.Persistence.Abstractions]
  Persistence[Gsr.Persistence.Json]
  DiagA[Gsr.Diagnostics.Abstractions]
  Diag[ Gsr.Diagnostics.Runtime ]
  ModA[Gsr.Mods.Abstractions]
  Mods[Gsr.Mods.Runtime]
  ModDsl[Gsr.Mods.Dsl]
  Combat[Gsr.Domains.Combat]
  Effect[Gsr.Domains.StatusEffects]
  Skill[Gsr.Domains.Skills]
  Projectile[Gsr.Domains.Projectiles]
  Economy[Gsr.Domains.Economy]
  Calendar[Gsr.Domains.CalendarWeather]
  Agri[Gsr.Domains.Agriculture]
  Org[Gsr.Domains.Organization]
  Integration[Gsr.Integrations.CombatAgriculture]
  Host[Gsr.Host.Headless]

  Runtime --> A
  Runtime --> StoreA
  Runtime --> Sched
  Runtime --> Events
  Runtime --> Time
  Runtime --> DiagA
  StoreA --> A
  StoreSoa --> StoreA
  StoreSoa --> A
  StoreEcs --> StoreA
  StoreEcs --> A
  Time --> A
  Sched --> A
  Sched --> Time
  Events --> A
  RuleA --> A
  Rules --> RuleA
  Rules --> A
  Rules --> Events
  Rules --> Time
  Rules --> Attr
  Rules --> Runtime
  Attr --> A
  Attr --> Events
  Rel --> A
  SpatialA --> A
  SpatialGrid --> SpatialA
  SpatialGrid --> A
  Fields --> A
  PersistA --> A
  Persistence --> PersistA
  Persistence --> A
  Persistence --> Runtime
  DiagA --> A
  Diag --> DiagA
  Diag --> A
  Diag --> Events
  Diag --> Sched
  ModA --> A
  ModA --> RuleA
  Mods --> ModA
  Mods --> RuleA
  Mods --> Rules
  Mods --> Runtime
  Mods --> Events
  ModDsl --> ModA
  ModDsl --> RuleA
  Combat --> A
  Combat --> Events
  Combat --> Attr
  Combat --> Time
  Combat --> SpatialA
  Effect --> A
  Effect --> Attr
  Effect --> Time
  Effect --> Events
  Skill --> A
  Skill --> Events
  Skill --> Time
  Skill --> Attr
  Projectile --> A
  Projectile --> StoreA
  Projectile --> SpatialA
  Projectile --> Time
  Projectile --> Events
  Economy --> A
  Economy --> Events
  Economy --> PersistA
  Calendar --> A
  Calendar --> Time
  Calendar --> Events
  Agri --> A
  Agri --> Fields
  Agri --> SpatialA
  Agri --> Attr
  Agri --> Events
  Agri --> Rel
  Agri --> Runtime
  Agri --> PersistA
  Org --> A
  Org --> Rel
  Org --> Attr
  Org --> RuleA
  Org --> Events
  Org --> PersistA
  Org --> Runtime
  Integration --> A
  Integration --> Combat
  Integration --> Agri
  Integration --> Calendar
  Integration --> Events
  Integration --> SpatialA
  Integration --> RuleA

  Host --> A
  Host --> Runtime
  Host --> StoreA
  Host --> StoreSoa
  Host --> Time
  Host --> Sched
  Host --> Events
  Host --> RuleA
  Host --> Rules
  Host --> Attr
  Host --> Rel
  Host --> SpatialA
  Host --> SpatialGrid
  Host --> Fields
  Host --> PersistA
  Host --> Persistence
  Host --> DiagA
  Host --> Diag
  Host --> ModA
  Host --> Mods
  Host --> ModDsl
  Host --> Combat
  Host --> Effect
  Host --> Skill
  Host --> Projectile
  Host --> Economy
  Host --> Calendar
  Host --> Agri
  Host --> Org
  Host --> Integration
```

## 2. 严格允许的项目引用

`04-Dependency-Graph.md` 中 Mermaid 图是概念层。下列规则才是可执行边界：

1. `Gsr.Abstractions` 不引用任何其他 GSR 项目。
2. `Gsr.Runtime` 可引用 Abstractions、Storage.Abstractions、Scheduling、Events、Time、Diagnostics.Abstractions；不得引用 Domain、Rules.Runtime、Mods.Runtime、Persistence.Json 的具体类。它的 CommitCoordinator 消费 Scheduling 的 IntentBuffer。
3. Scheduling、Events、Time、Storage.*、Attributes、Relations、Spatial.*、Fields 只向 Abstractions 和各自明确列出的基础端口依赖，不向 Runtime 或具体 Domain 依赖。Scheduling 额外依赖 Time，因为 API-SCHED-001 的 ProcessorContext 需要 Gsr.Time.Contracts.SimulationTick；Time 只依赖 Abstractions，因此不会形成环。IntentBuffer 的 ICommand 来自 Abstractions.Commands，因此不会形成 Scheduling→Runtime→Scheduling 环。
4. Rules.Abstractions 只依赖 Abstractions；其中 TimePoint/TimeDuration/TimeDomainId 是 Abstractions.Messages 的值类型。Rules.Runtime 可依赖 Rules.Abstractions、Events、Time、Attributes 的公开端口和 Runtime 公共入口，但不依赖 Combat/Agriculture。
5. Persistence.Abstractions 只依赖 Abstractions；Persistence.Json 可依赖 Persistence.Abstractions 和 BCL JSON；`IWorldRestorer` 放在 `Gsr.Persistence.Runtime` namespace，由 `Gsr.Persistence.Json` assembly 提供 adapter 实现；该 assembly 可引用 Gsr.Runtime，而 Gsr.Runtime 不引用 Persistence。具体 Domain 作为 `ISnapshotParticipant` 插件注册，不由 Persistence 项目引用。
6. Domain 项目可引用 Core 公共 API（含 Runtime Commands/World/Transactions）与自己确实需要的基础模块。Domain A 不得引用 Domain B；跨域流程放入 `Gsr.Integrations.*`。CalendarWeather 只发布 `SeasonStarted`；Integration Adapter 将其转换为农业的 `ProcessCropSeasonCommand`，Agriculture API 只接受稳定 Calendar/Season Key（字符串命名空间键）与序号，不引用 CalendarWeather DTO。`Gsr.Domains.Agriculture` 额外允许直接引用 `Gsr.Runtime`（API-DOMAIN-005 的 `CommandContext`/`CommandResult` 与 `ICommandHandler<T>`）和 `Gsr.Persistence.Abstractions`（实现 `ISnapshotParticipant`）；不得据此引用其他 Domain 或 CalendarWeather。`Gsr.Domains.Organization` 额外允许直接引用 `Gsr.Events`（API-DOMAIN-007 的 `IGameEvent`/`EventEnvelope`）、`Gsr.Persistence.Abstractions`（实现 `ISnapshotParticipant`）和 `Gsr.Runtime`（命令处理器 `CommandContext`/`CommandResult`/`ICommandHandler<T>`）；不得据此引用其他 Domain。
7. Mods.Runtime 可引用 Mod/Rule/Core 公开契约；不得反向成为 Core 依赖。
8. Host/Composition Root 可以引用所有被选择的项目；任何项目不得反向引用 Host。

## 3. 依赖环处理

- 构建时通过 `dotnet list <project> reference` 汇总引用并运行依赖检查。
- 目标方向使用 namespace/project 依赖规则；不可用 `InternalsVisibleTo` 绕过正常依赖。
- 某个领域需要另一个领域的字段时，提取最小只读 DTO/Query Port 到共享 Abstractions，或建立 Integration Project。不要把领域类型挪入 Core 仅为绕过环。
- 新增引用必须在任务单授权范围内；跨领域引用为架构负责人审核项。

## 4. 依赖校验脚本验收规则

CI 校验以下规则：

- 禁止 `Gsr.Abstractions -> *`。
- 禁止 `Gsr.Runtime -> Gsr.Domains.* | Gsr.Mods.* | Gsr.Rules.Runtime | Gsr.Persistence.Json`。
- 禁止 `Gsr.Domains.* -> Gsr.Domains.*`（Integration 项目除外）。
- 禁止 `*.Tests -> src project` 的反向引用。
- 禁止 `src -> tests/benchmarks/samples`。
- 不允许循环项目引用。

具体检查可用自建 `DependencyRules` 测试解析 `.csproj` XML；不要为了检查依赖再引入重型架构包。


## 5. 完整生产程序集直接依赖矩阵

下表是 Mermaid 图对应的可执行直接引用白名单。箭头方向统一为“项目 → 被引用项目”。未列出的项目引用均视为禁止；可选项目仅在启用对应功能时加入 Host 组合根。

| 项目 | 允许直接依赖 | 说明 |
|---|---|---|
| `Gsr.Abstractions` | — | 依赖根，禁止引用任何 GSR 项目 |
| `Gsr.Runtime` | Abstractions、Storage.Abstractions、Scheduling、Events、Time、Diagnostics.Abstractions | 不引用 Domain、Rules Runtime、Mods Runtime、Persistence.Json |
| `Gsr.Storage.Abstractions` | Abstractions | 存储端口 |
| `Gsr.Storage.Soa` | Storage.Abstractions、Abstractions | 首版 SoA 后端 |
| `Gsr.Storage.EcsAdapter`（可选） | Storage.Abstractions、Abstractions | 第三方 ECS 适配，不把供应商类型泄漏到公共 API |
| `Gsr.Time` | Abstractions | 时间域与 Timer 数据/到期服务 |
| `Gsr.Scheduling` | Abstractions、Time | Processor DAG、IntentBuffer 与执行计划；ProcessorContext 需要 SimulationTick，Time 不反向依赖 Scheduling |
| `Gsr.Events` | Abstractions | Event Queue/Dispatcher/Schema |
| `Gsr.Rules.Abstractions` | Abstractions | Rule DTO/AST/SPI |
| `Gsr.Rules.Runtime` | Rules.Abstractions、Abstractions、Events、Time、Attributes、Runtime | 规则索引/编译/执行；只调用公开端口 |
| `Gsr.Attributes` | Abstractions、Events | 属性定义、Modifier、计算与 Explain |
| `Gsr.Relations` | Abstractions | 关系图和索引 |
| `Gsr.Spatial.Abstractions` | Abstractions | 空间查询端口 |
| `Gsr.Spatial.Grid` | Spatial.Abstractions、Abstractions | 网格查询实现 |
| `Gsr.Fields` | Abstractions | 分块字段存储与原子写缓冲 |
| `Gsr.Persistence.Abstractions` | Abstractions | Snapshot/Migration/Participant 契约 |
| `Gsr.Persistence.Json` | Persistence.Abstractions、Abstractions、Runtime | JSON SourceGen Codec 和 WorldRestorer Adapter；依赖方向不反转 |
| `Gsr.Diagnostics.Abstractions` | Abstractions | Trace/Metrics/Explain 数据契约 |
| `Gsr.Diagnostics.Runtime` | Diagnostics.Abstractions、Abstractions、Events、Scheduling | 订阅遥测，不写权威状态 |
| `Gsr.Mods.Abstractions` | Abstractions、Rules.Abstractions | Manifest/Permission/Registry 契约 |
| `Gsr.Mods.Runtime` | Mods.Abstractions、Rules.Abstractions、Rules.Runtime、Runtime、Events | 生命周期、安全点、定义注册和权限执行 |
| `Gsr.Mods.Dsl` | Mods.Abstractions、Rules.Abstractions | DSL 解析和 AST 编译输入；不执行任意 CLR |
| `Gsr.Domains.Combat` | Abstractions、Events、Attributes、Time、Spatial.Abstractions | Combat 专用同步流水线 |
| `Gsr.Domains.StatusEffects` | Abstractions、Attributes、Time、Events | Effect 生命周期和资源安装 |
| `Gsr.Domains.Skills` | Abstractions、Events、Time、Attributes | Skill Cast 状态机；不直接引用 Combat/Economy 实现 |
| `Gsr.Domains.Projectiles` | Abstractions、Storage.Abstractions、Spatial.Abstractions、Time、Events | 运动状态与命中意图；Combat 交互经命令/Integration |
| `Gsr.Domains.Economy` | Abstractions、Events、Persistence.Abstractions | Aggregate、预留、账本、Saga DTO |
| `Gsr.Domains.CalendarWeather` | Abstractions、Time、Events | 日历和天气领域语义 |
| `Gsr.Domains.Agriculture` | Abstractions、Fields、Spatial.Abstractions、Attributes、Events、Relations、Runtime、Persistence.Abstractions | 农业不引用 CalendarWeather；接受稳定 Calendar/Season Key；Runtime 用于 Commands 契约、Persistence.Abstractions 用于 `ISnapshotParticipant` |
| `Gsr.Domains.Organization` | Abstractions、Relations、Attributes、Rules.Abstractions、Events、Persistence.Abstractions、Runtime | 组织聚合/关系/规则/事件/Snapshot 与命令处理器；Runtime 用于 Commands 契约，Persistence.Abstractions 用于 `ISnapshotParticipant`，不引用其他 Domain 实现 |
| `Gsr.Integrations.CombatAgriculture` | Abstractions、Combat、Agriculture、CalendarWeather、Events、Spatial.Abstractions、Rules.Abstractions | 当前垂直切片的显式跨域桥接；可按产品拆分 Integration |
| `Gsr.Host.Headless` | 仅已启用并经批准的所有生产项目 | Composition Root；任何生产项目不得反向引用 Host |

### 测试、样例与基准的引用规则

- `tests/Gsr.*.UnitTests` 只引用被测生产项目及必要测试 SDK；不被 `src/` 引用。
- `tests/Gsr.ContractTests` 可引用所有公开契约程序集，但不能引用私有实现来绕过 API。
- `tests/Gsr.IntegrationTests`、`tests/Gsr.DeterminismTests`、`tests/Gsr.PersistenceCompatibilityTests` 可引用 Host/Integration/被测 Domain，但不能成为生产依赖。
- `samples/*` 只引用 Host 和公开 Domain/Integration API。
- `benchmarks/*` 只引用被测生产项目或 Samples 的公开入口；生产项目不得引用测试、样例或基准项目。
