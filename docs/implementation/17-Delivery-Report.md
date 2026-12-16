# 17 · GSR 工程实施文档交付报告

> **交付类型**：工程实施规范 / 架构细化 / AI 编码任务包  
> **依据**：《通用 Gameplay Simulation Runtime（GSR）架构设计稿》v1.0  
> **原稿设计基准日**：2026-12-15  
> **交付状态**：文档集合已生成并通过静态交叉检查；未实施 GSR Runtime 源码。

## 1. 交付摘要

本次交付把原架构稿转化为一套可以逐个任务交给 AI 编码模型执行的工程规范。文档分层明确区分：

- **架构规定（A / ARCH）**：原稿已明确的设计不变量，不允许编码任务自行改变。
- **工程细化（B / ENG）**：为使代码可实施而锁定的项目边界、接口、字段、算法、顺序和失败策略。
- **待决策（C / OPEN）**：确实依赖平台、产品或基准数据的事项，给出候选、影响范围和推荐路径。

**交付不是代码实现。** 本包不包含已经构建的 `Gsr.sln`、可运行 Runtime 二进制或性能测试结果；参考实现是接口一致的实现骨架、主流程示例和算法约束，必须在后续仓库任务中实现并实际构建验证。

## 2. 生成文件清单

共生成 **88 个文件**，目录分布如下：

| 位置                                          | 文件数 | 内容                                                                                               |
| --------------------------------------------- | -----: | -------------------------------------------------------------------------------------------------- |
| 根目录 Markdown（`00`–`17`）                  |     18 | 总览、审查、决策、结构、契约、机制、持久化、Mod、测试、路线、任务图、AI 规范、验收、追踪与交付报告 |
| `Gameplay_Simulation_Runtime_Architecture.md` |      1 | 输入架构原稿的逐字节副本                                                                           |
| `Interfaces/`                                 |      8 | 分组核心 API 与领域端口契约                                                                        |
| `Reference-Implementations/`                  |      8 | 核心执行流程和跨领域垂直切片参考实现                                                               |
| `Tasks/`                                      |     46 | 可独立执行的原子任务单                                                                             |
| `Diagrams/`                                   |      7 | 程序集、Tick、规则、事务、恢复、跨领域和生命周期图                                                 |
| **合计**                                      | **88** |                                                                                                    |

### 2.1 根目录文档

| 文件                           | 用途                                                         |
| ------------------------------ | ------------------------------------------------------------ |
| `00-README.md`                 | 阅读顺序、文档优先级、编码边界和主索引                       |
| `01-Architecture-Review.md`    | 原稿可实施性审查、风险登记、跨领域验证和补充决策             |
| `02-Engineering-Decisions.md`  | ADR-001 至 ADR-023，包含状态、候选、优缺点和影响范围         |
| `03-Project-Structure.md`      | Solution、32 个生产程序集、目录、Namespace、构建配置         |
| `04-Dependency-Graph.md`       | 完整生产程序集依赖图、直接引用白名单和测试项目依赖规则       |
| `05-Core-Contracts.md`         | 身份、生命周期、Tick、所有权、错误、事务、序列化等不可变契约 |
| `06-Core-Interfaces.md`        | 公共 API 索引与稳定接口编号                                  |
| `07-Core-Mechanisms.md`        | Tick、Scheduler、事件、Rule、Effect、属性、事务和 RNG 主算法 |
| `08-Data-and-Lifecycle.md`     | 多数据域、创建/注册/激活/暂停/移除/销毁和引用恢复            |
| `09-Save-and-Recovery.md`      | 快照 envelope、DTO、分阶段恢复、迁移和未知数据保留           |
| `10-Mod-and-Extension.md`      | Mod manifest、依赖 DAG、权限、L0/L1、生命周期和隔离          |
| `11-Testing-and-Benchmarks.md` | 单元/集成/契约/确定性/兼容/故障注入/压力测试                 |
| `12-Implementation-Roadmap.md` | S0–S9 分阶段实施、出口 Gate、临时实现替换条件                |
| `13-Task-Dependency-Graph.md`  | 46 个任务的 DAG、前置依赖和并行波次                          |
| `14-AI-Coding-Protocol.md`     | 低能力编码模型工作协议、代码规范和提交报告要求               |
| `15-Acceptance-Criteria.md`    | AC-001 至 AC-010 的阶段/最终验收条件                         |
| `16-Traceability-Matrix.md`    | 架构需求→模块→接口→任务→测试→验收追踪                        |
| `17-Delivery-Report.md`        | 本报告：文件清单、设计结果、剩余决策和验证状态               |

### 2.2 接口文档

- `Interfaces/API-CORE.md`
- `Interfaces/API-CORE-TYPES.md`
- `Interfaces/API-STORAGE-SCHEDULING.md`
- `Interfaces/API-MESSAGING-TIME.md`
- `Interfaces/API-RULES-ATTRIBUTES.md`
- `Interfaces/API-DOMAINS-PORTS.md`
- `Interfaces/API-PERSISTENCE-MODS-DIAGNOSTICS.md`
- `Interfaces/API-DOMAIN-EXAMPLES.md`

这些文件定义接口所属程序集、类型字段、方法签名、调用者、生命周期、线程安全和错误处理；`06-Core-Interfaces.md` 是统一索引。

### 2.3 参考实现文档

- `Reference-Implementations/01-TickRunner.md`
- `Reference-Implementations/02-Event-Dispatch.md`
- `Reference-Implementations/03-Rule-Execution.md`
- `Reference-Implementations/04-Inventory-Transaction.md`
- `Reference-Implementations/05-Snapshot-Restore.md`
- `Reference-Implementations/06-Deterministic-Rng.md`
- `Reference-Implementations/07-Composition-and-Boot.md`
- `Reference-Implementations/08-Fire-to-Fertility-E2E.md`

### 2.4 原子任务文件

共 46 个任务，编号如下：

`AGRI-001`、`AGRI-002`、`ATTR-001`、`ATTR-002`、`BENCH-001`、`BOOT-001`、`BOOT-002`、`CAL-001`、`COMBAT-001`、`CORE-001`–`CORE-006`、`DEF-001`、`DIAG-001`、`ECON-001`、`ECON-002`、`EFFECT-001`、`FIELD-001`、`HOST-001`、`INTEG-001`、`MOD-001`–`MOD-003`、`ORG-001`、`PERSIST-001`–`PERSIST-004`、`PROJ-001`、`REL-001`、`RULE-001`–`RULE-005`、`SCHED-001`、`SCHED-002`、`SKILL-001`、`SPAT-001`、`STORE-001`、`TEST-001`、`TIME-001`、`TIME-002`。

每份任务单均包含任务目的、严格前置依赖、允许修改范围、禁止修改范围、实现要求、接口契约、异常处理、测试要求、验收条件、交付内容和执行上下文。任务单还为源文件指定路径白名单，防止不同模型并行修改同一公共文件。

### 2.5 图示文档

- `Diagrams/01-Assembly-Dependencies.md`
- `Diagrams/02-Tick-Pipeline.md`
- `Diagrams/03-Rule-Execution.md`
- `Diagrams/04-Transaction-and-Saga.md`
- `Diagrams/05-Snapshot-Restore.md`
- `Diagrams/06-Fire-to-Fertility-E2E.md`
- `Diagrams/07-Lifecycle-and-Ownership.md`

## 3. 已完成的核心工程设计

### 3.1 工程结构和依赖

- 固定 `Gsr.sln` 及 `src/`、`tests/`、`samples/`、`benchmarks/` 的目录组织。
- 明确 32 个生产程序集的职责与允许直接引用；测试、样例和基准只允许单向依赖生产项目。
- Core/Runtime 不引用 Domain 实现；Domain 项目不得直接引用其他 Domain 项目；跨域协调放在 Integration。
- 提供完整程序集依赖图，禁止循环引用，并将 `Gsr.Abstractions` 固定为无 GSR 项目依赖的根。

首版技术基线选定 `net10.0`、C# 14、nullable、implicit usings、warnings-as-errors 和 deterministic build；SDK 固定为 `10.0.405`。截至本报告日期，.NET 10 为受支持 LTS，支持期限至 2028-11-14；.NET 11 已发布但属于 STS，因此首版选择 LTS 稳定线。版本核验依据：[Microsoft .NET Support Policy](https://dotnet.microsoft.com/en-us/platform/support/policy)、[.NET 10 SDK 下载页](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)。

### 3.2 核心身份与对象模型

- 持久化引用采用 `ObjectRef(WorldId, ObjectKindId, StableId)`。
- `StableId` 不复用；运行时句柄包含 `Index + Generation + WorldEpoch`，不进入存档。
- Definition 身份使用命名空间化 ID、版本和内容哈希，不依赖 CLR 类型名。
- `ObjectRegistry` 负责跨 Entity/Aggregate/Relation/Field/Runtime Instance 的引用分派；存档恢复先建身份目录，再解析引用。

### 3.3 执行、时间和并发

- 固定 Tick 阶段：`InputFreeze → TimeAdvance → TimerDelivery → DomainPreUpdate → DomainResolve → Commit → CausalRound[0..7] → LifecycleMaintenance → InvariantCheck → TickComplete → SnapshotBarrier`。
- 每个 World 只有一个逻辑 `CommitCoordinator`；Worker 读取不可变快照，输出私有 Intent/CommandBuffer。
- Scheduler 以 ReadSet/WriteSet Resource Key 建 DAG；读读无冲突，写冲突按稳定 SystemId 建确定偏序；显式约束环在注册阶段失败。
- Command 和 Event 使用独立的确定性排序键；普通事件消费者只能读并生成命令，不得直接变更权威状态。
- 外部 IO 结果作为带请求 ID、输入版本与回执序号的未来 Tick 命令进入模拟。

### 3.4 事件、规则和 Action Binding

- 事件具有版本化 Schema、EventId、Causality、ParentEvent、Depth、Sequence 等 envelope 元数据。
- 事件队列容量预留必须先于权威状态提交；关键事件队列满时拒绝本批事务，不静默丢事件。
- 规则分离 Definition/Instance；Trigger 索引支持 Event、Dirty、Relation、Spatial、Timer、Explicit、Bootstrap。
- Condition AST 使用封闭类型节点；编译期验证依赖、类型、递归和预算。
- Trigger Payload 不使用无类型字典：`TriggerPayloadFieldNode` 由 Schema Registry 校验字段类型。
- Action 使用封闭 `ActionValueBinding`（Literal、TriggerField、TargetObject、ScopeAnchor、TriggerSubject）；`IActionParameterSchemaRegistry` 校验参数，`IRuleActionProvider` 只能生成领域命令，不能直接写 World。
- Rule ActionBatch 具备预算、幂等、版本校验、原子提交和 OwnedResource Ledger 清理。

### 3.5 属性、效果和领域事务

- 属性组合固定六阶段：Base、PermanentAdd、FlatAdd、AdditivePercent、Multiplicative、Override、Clamp（其中 Override/Clamp 独立仲裁）。
- Modifier 是属性贡献，不等于 Status Effect；Effect 通过所有权清单安装和移除 Modifier、Timer、Subscription 等资源。
- Effect Resource Install 是全有或全无；清理幂等；所有权资源丢失按契约诊断。
- Aggregate 资源操作使用 Reserve/Prepare/Commit/Abort/Release；expected version 冲突拒绝；长流程使用 Saga/Outbox，不假装跨域 ACID。
- Field 跨多个 Chunk 的原子写入必须通过 `CommitAtomically` 做全组预校验后提交。

### 3.6 数值、随机数和持久化

- 权威数值推荐 `Fixed64` Q32.32，但量程、溢出、吞吐和误差门槛仍须原型确认；不引入未定义的万能数值接口。
- RNG 推荐 `xoshiro256** v1 + SplitMix64` 派生；算法 ID/版本、流 owner、流名、draw count 和状态进入存档；禁止 `System.Random` 决定权威结果。
- 存档采用显式版本化 DTO、SchemaId/Version、Manifest/Chunk/Checksum；不序列化对象图、delegate、Task、线程 ID 或 RuntimeHandle。
- 恢复在 Staging World 分阶段完成：先主记录与 ID 目录，再引用、索引、句柄、Timer/Event/RNG/Workflow/Outbox，最后校验不变量并激活。
- 未知可选 Mod 数据按 OpaqueRecord 保留；未知必需定义导致 World 不激活。

### 3.7 Mod、领域组合和扩展

- 首版 Mod 限 L0 数据与 L1 声明式规则；未验证沙箱前不执行不可信进程内代码。
- Manifest 依赖 DAG、命名空间冲突、CapabilityGrant、Definition Epoch、安全点卸载和资源清理均有协议。
- Calendar 与 Agriculture 的程序集边界通过 `ADR-023` 固定：Calendar 发布 `SeasonStarted`；Integration Adapter 映射为农业的 `ProcessCropSeasonCommand(CalendarKey, SeasonKey, SeasonOrdinal)`；Agriculture 不引用 CalendarWeather。
- 火焰伤害到农田肥力再到下一季作物品质的链路已有端到端参考切片，未增加“火焰肥田”专用 Core API。

## 4. 关键参考实现覆盖

参考实现已覆盖下列关键路径：

| 参考实现              | 已细化内容                                                                                                             |
| --------------------- | ---------------------------------------------------------------------------------------------------------------------- |
| Tick Runner           | 输入冻结、Timer delivery、DAG 执行、确定性提交、因果轮次、生命周期和 SnapshotBarrier                                   |
| Event Dispatcher      | Envelope、排序、队列容量预留、Handler 产生命令、递归/预算限制                                                          |
| Rule Execution        | Trigger/Condition/Target/Action、typed payload、typed binding、ActionBatch 和预算                                      |
| Inventory Transaction | 资源预留、版本校验、提交、释放、回滚和幂等                                                                             |
| Snapshot Restore      | Staging World、身份目录、跨域引用、索引重建、迁移与激活门禁                                                            |
| Deterministic RNG     | 种子派生、xoshiro256** 状态、流隔离、快照和已知向量测试                                                                |
| Composition & Boot    | Registry、模块注册、初始化、安全点和 headless composition root                                                         |
| Fire-to-Fertility E2E | Combat typed event → Rule → Spatial → Agriculture command/transaction → Calendar Adapter → Crop Quality → Save/Restore |

参考实现的目标是把关键接口和算法统一为可编码骨架；它们不是已经构建通过的产品源码。具体仓库实现必须由相应任务实现、测试和构建。

## 5. 任务依赖与并行结构

- 任务数：**46**。
- 任务依赖图：**46 个任务节点、117 条严格依赖边**。
- 静态拓扑检查：**未发现循环依赖**。
- 所有任务文件中的前置依赖与 Mermaid DAG 完全一致；未发现未知任务编号或遗漏边。
- 并行工作波次：W0–W6。共享接口、项目文件、中央组合根和 schema registry 设单一 owner；跨任务修改必须先走契约变更。

实施顺序为 S0–S9：工程基础 → 身份/存储 → 执行基础 → Rule/Attribute → 事务/恢复 → 世界基础领域 → Gameplay 域 → Mod → Headless/E2E → 性能/Soak。

## 6. 架构风险与补充决策

### 6.1 风险登记

- `01-Architecture-Review.md` 对原稿中的 **R-001 至 R-038** 逐项给出严重级别、处理方案和关联任务。
- 补充 `R-039`：Rule 只具备 Condition Payload 读取还不够，Action 必须通过类型化参数绑定将 Trigger Payload 字段传入目标领域 Provider，才能真正支持数据驱动跨领域组合。
- `ADR-023` 补充修复 Calendar/Agriculture 的程序集耦合倾向；Agriculture 不得依赖 CalendarWeather。
- 其他主要风险集中在身份世界边界、写者归属、Scheduler 冲突确定性、事件背压、ActionBatch 原子性、RNG 版本、迁移/恢复顺序、Effect 资源清理、Mod 隔离和性能基准可复现性。

### 6.2 决策状态

**Accepted：** ADR-001–ADR-007、ADR-013、ADR-016（均为首版范围）、ADR-019–ADR-023。

**Proposed（建议基线已写入，但必须完成原型验证）：**

- ADR-008：Fixed64 Q32.32 的范围/精度/溢出/吞吐。
- ADR-009：xoshiro256** 算法向量、流隔离和长期兼容。
- ADR-010：JSON Source Generation 与备选二进制 Codec 的基准。
- ADR-015：当前版本与上一个 minor 的兼容窗口。
- ADR-017：空间 Int64 量化坐标及距离计算范围。

**Open（必须由项目负责人决策，编码模型不能自行定案）：**

- ADR-011：ECS 后端（首版 SoA，第三方 ECS Adapter PoC）。
- ADR-012：未来 L2 Mod 脚本后端（Wasm 优先评估，Lua/进程外为候选）。
- ADR-014：网络 lockstep、rollback 或 server-authoritative 复制协议；首版不承诺。
- ADR-018：多 Partition 多写者并行；首版单 World 单逻辑提交者。

## 7. 自动化交叉检查结果

本次对 Markdown 文档包执行了静态一致性检查，结果如下：

| 检查项               |               结果 |
| -------------------- | -----------------: |
| Markdown 文件        | 88（本报告新增后） |
| 相对链接断链         |                  0 |
| 未闭合代码围栏       |                  0 |
| 任务文件             |                 46 |
| 任务编号重复         |                  0 |
| 缺少任务必需章节     |                  0 |
| 未知前置任务编号     |                  0 |
| Task DAG 节点/依赖边 |           46 / 117 |
| Task DAG 环          |                  0 |
| API 编号引用未定义   |                  0 |
| 生产程序集依赖图节点 |                 32 |
| 生产程序集依赖图环   |                  0 |
| 输入原稿副本校验     |         逐字节一致 |

静态检查覆盖文件链接、任务章节、任务编号、任务依赖边集合、DAG 环、接口编号定义、项目依赖图和 Markdown code fence。它不等同于代码编译或运行时测试。

## 8. 尚未解决或尚未验证的事项

### 8.1 必须在编码阶段完成的原型/产品决策

1. Q32.32 的边界值、乘除中间精度、溢出策略、批量吞吐和序列化误差。
2. RNG 已知向量、统计质量、跨版本存档续序列和多 Worker 不变性。
3. JSON Codec 在真实快照规模下的写入/恢复时间、内存、文件体积；若不达标再替换二进制 Codec。
4. SoA 后端与第三方 ECS Adapter 的真实 100k/500k 负载和 AOT 兼容比较。
5. 首版宿主已决策为 Headless .NET（ADR-016）；目标引擎/宿主矩阵仍未定，Unity/IL2CPP、NativeAOT、裁剪及旧 TFM 未承诺兼容。
6. 多 Partition、跨平台位级确定性和网络回滚协议仍然是未来独立决策，不得在首版实现中自行引入。

### 8.2 当前文档包没有声称完成的工作

- 未生成或构建实际 `Gsr.sln`、`.csproj`、`Directory.Build.props`、`global.json` 等代码仓库文件；工程目录与项目配置是规范定义。
- 未对参考代码片段执行 `dotnet build`；尚无统一源码仓库可供构建。
- 未运行 Unit/Integration/Contract/Determinism/Persistence/Mod 测试。
- 未在目标硬件上测量 P0/P1/P2 Tick、GC、内存或存档性能；性能值仍是架构目标。
- 未实现具体 ECS 供应商后端、L2 脚本沙箱、引擎适配、UI/编辑器、资源导入、渲染/音频、GPU 权威模拟或分布式 Runtime。
- 端到端示例已定义接口、状态流、事件和测试；后续仍须由各任务实现真正的领域处理器、Schema Registry 和可运行样例。

## 9. 建议的编码启动顺序

从 `BOOT-001` 开始，随后按 `13-Task-Dependency-Graph.md` 的 W0–W6 执行。不要跳过 `CORE-001`、`DEF-001`、`CORE-003`、`CORE-004`、`SCHED-001/002` 和 `CORE-006` 的契约/提交门；不要在接口稳定之前并行实现 Domain。每个任务都必须按 `14-AI-Coding-Protocol.md` 汇报实际构建与测试命令、退出码、变更文件和未解决问题。

---

**最终状态**：工程实施规范、接口契约、关键参考实现、46 个原子任务、测试验收体系和追踪矩阵均已生成；文档静态交叉检查通过。GSR 代码本身尚未实现或验证。

## 10. 实施交付记录（2026-12-16）

本节记录本工程规范落地后的实际实现交付状态；上方各节为 2026-12-15 文档包交付时的原始记录，保留历史。

- **实现范围**：46 个原子任务全部实施；Solution 包含 32 个生产项目、26 个测试项目、2 个 sample、4 个 benchmark；基线为 .NET 10 / C# 14。
- **验证结果**：`dotnet restore`、Release build、`dotnet test`、`dotnet format --verify-no-changes` 与 `eng/verify.sh` 全通过；26 个测试程序集共 5,863 项测试通过、0 失败。
- **Gate 状态**：AC-001–AC-010 全部通过，Alpha Gate、Beta Gate、RC Gate 已关闭；阶段收尾证据见 `16-Traceability-Matrix.md` 的实施状态表。
- **阶段交付与关键场景**：
  - S0–S4：Solution/CI、身份与存储、Definition Catalog、Snapshot 契约/采集/原子存储/两阶段恢复/迁移/OpaqueRecord、命令/事件/时间/调度/RNG/Tick 内核、Diagnostics、Inventory/Saga/Outbox 与 Determinism/Chaos Harness。
  - S5–S6：Relation/Spatial/Field/CalendarWeather、Combat/StatusEffects/Skills/Projectiles/Agriculture/Crop/Organization 域模型与状态机。
  - S7–S8：Mod Manifest/安全点生命周期/L1 DSL、Headless Host 与 CLI、FireToFertility 跨域 E2E（E2E-FIRE-001）及跨季恢复等价。
  - S9：P0/P1/P2 基准、1M Tick Soak、JSON+Markdown 报告与 baseline 比较（`benchmarks/reports/`）。
- **性能结果与限制**：P0/P1 全部场景达标（P0 Rule P95 5.296ms，预算 16.7ms；P1 Rule P95 36.199ms，预算 50ms）；P2 除 Rule 外达标，P2 Rule 未达标（P95 240.386ms >100ms）。每 hit 提交路径优化后，与优化前的构建在同机同条件下对照，Rule P95 在 P1 由 53.931ms 降至 36.199ms、P2 由 341.562ms 降至 240.386ms，每 tick 分配下降 31%（P1 47.4MB→32.7MB，P2 285.0MB→197.1MB）。P0 Rule 的 P95 数值是 GC 时点位移造成的采样伪影：分配速率下降后，15 个测量 tick 内落入 1 次 gen0+gen1 回收（P50 由 1.834ms 降至 1.295ms；`--measure 120` 下 P95 3.993ms→3.298ms、max 7.708ms→6.832ms）。剩余瓶颈是 `CommitCoordinator` 默认幂等缓存不淘汰（对照实验：不保留时 P1 每 tick 约省 10ms/29%、P2 约 58ms/25%）以及每 hit 一次提交；二者均涉及语义，需另立决策，后续事项见 `18-Future-Work.md`。跨场景指标及复现命令见 `benchmarks/reports/`。1M soak 无 Timer/OwnedResource orphan，heap slope 约 0.52 B/tick。Rule 基准默认预热提高到 30 轮以消除 tiered-JIT 尖峰，未改数据集/负载/预算。
- **契约与依赖修正**：API-PERSIST-002 契约位于 `Gsr.Persistence.Abstractions`（`IWorldRestorer` 仍在 `Gsr.Persistence.Runtime`/`Gsr.Persistence.Json`）；经批准允许 `Gsr.Scheduling -> Gsr.Time`、Agriculture/Organization 所需 Core 契约依赖并同步 `04-Dependency-Graph.md` 与依赖规则测试；`ICommandHandler<T>`/`IEventHandler<T>` 因 C# CS1961 去掉类型参数 `in` 逆变修饰而保留 `in` 参数签名。
- **ADR 定版**：项目负责人于 2026-12-16 依据实现、测试与基准证据完成全部剩余 ADR 定版，`02-Engineering-Decisions.md` 状态表更新为 Accepted 并新增逐项决策记录（决策人/日期/目标平台/业务约束/候选实测/兼容影响）：ADR-008/009/010/015/017 按推荐基线定版；ADR-011 锁定自有 SoA/IEntityStore；ADR-012 锁定仅 L0/L1（L2/L3 关闭）；ADR-014 锁定首版无网络同步/回滚；ADR-018 锁定首版单 World 单逻辑提交者。后续切换需另立 ADR。
- **兼容与运行限制**：HOST-001 核心快照目前覆盖 TimeDomain/RNG/Timer/EventQueue/Tick/Seed/Identity，领域 participant 通过各自契约适配；Weather 为单 zone/单日历；Field `ChunkEdgeLength <= 128`；DSL 仅支持受限 JSON 与根级 `x-...` opaque 扩展；未知 optional chunk 原样保留、未知 required 拒绝激活。
- **变更记录**：用户可见变更与 P2 Rule 差异、兼容限制已汇总至仓库根 `CHANGELOG.md`。
