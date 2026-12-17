# 16 · 架构需求到实现追踪矩阵

`源章节` 指原始 GSR 架构稿章节/语义。测试编号见 `11-Testing-and-Benchmarks.md`；验收编号见 `15-Acceptance-Criteria.md`。所有关键要求已分配任务；“开放”表示实现路线已分配但产品决策未定。

| 架构需求 | 工程模块 | 核心接口 | 实施任务 | 测试用例 | 验收标准 |
|---|---|---|---|---|---|
| 领域模型优先、多数据域 | Runtime/Storage/Relations/Fields | API-CORE-003, API-STORE-001, API-REL-001, API-FIELD-001 | CORE-002, STORE-001, REL-001, FIELD-001 | TEST-CORE-001, TEST-LIFE-001 | AC-002, AC-006 |
| 稳定身份/句柄与引用失效 | Abstractions/Runtime | API-CORE-001/002 | CORE-001, CORE-002 | TEST-CORE-001 | AC-002 |
| Definition ID/Version/ContentHash 解析与重建 | Abstractions/Runtime/Mods | API-CORE-001, API-CORE-008, API-MOD-001/002 | CORE-001, DEF-001, MOD-001/002 | TEST-DEF-001, TEST-MOD-001 | AC-002, AC-008 |
| 世界生命周期与模块组合 | Runtime | API-CORE-003 | CORE-002, CORE-006 | TEST-CORE-001, TEST-SCHED-001 | AC-002, AC-003 |
| ECS 只用于高频实体，结构变化屏障提交 | Storage | API-STORE-001 | STORE-001 | Store contract suite | AC-002 |
| Command/Event/Query/Intent 职责区分 | Runtime/Events/Scheduling | API-CORE-004, API-EVT-001, API-SCHED-003 | CORE-003, CORE-004, SCHED-002 | TEST-EVT-001 | AC-003 |
| 确定性排序与因果控制 | Events/Runtime | API-EVT-001, API-CORE-004 | CORE-004, CORE-006 | TEST-EVT-001 | AC-003 |
| Tick/TimeDomain/Calendar/Timer | Time | API-TIME-001/002 | TIME-001, TIME-002, CAL-001 | TEST-SCHED-001, TEST-TIMER-001 | AC-003, AC-006 |
| DAG Scheduler/ReadSet/WriteSet | Scheduling | API-SCHED-001/002 | SCHED-001, SCHED-002 | TEST-SCHED-002 | AC-003 |
| 单写者和并行 Intent | Runtime/Scheduling | API-SCHED-003 | CORE-006, SCHED-002 | TEST-SCHED-002 | AC-003 |
| 确定性 RNG | Abstractions/Runtime | API-CORE-005 | CORE-005 | TEST-RNG-001 | AC-003, AC-005 |
| Rule Definition/Instance/AST 与强类型事件 Payload 字段读取 | Rules/Events | API-RULE-001/002/003；TriggerPayloadFieldNode、TriggerFieldActionValueBinding、RuleValue、ITriggerPayloadSchemaRegistry、IActionParameterSchemaRegistry、IRuleActionProvider | RULE-001, RULE-002, RULE-003 | TEST-RULE-001 | AC-004 |
| Trigger 多源索引/增量评估 | Rules/Events/Time | API-RULE-003 | RULE-003 | TEST-RULE-001 | AC-004 |
| Scope/Target Resolver/稳定排序 | Rules/Spatial/Relations | API-RULE-004 | RULE-004, REL-001, SPAT-001 | TEST-RULE-001 | AC-004, AC-006 |
| ActionPlan/预算/有限递归/撤销资源 | Rules | API-RULE-003 | RULE-005 | TEST-RULE-002 | AC-004 |
| Attribute schema 和阶段计算/Explain | Attributes | API-ATTR-001/002 | ATTR-001, ATTR-002 | TEST-ATTR-001 | AC-004 |
| 派生资源所有权与幂等清理 | Core Lifecycle / Rules / StatusEffects | API-CORE-007, API-DOMAIN-008 | RULE-005, EFFECT-001 | TEST-LIFE-001, TEST-RULE-002 | AC-004, AC-007 |
| Effect 与 Modifier 分离及清理 | StatusEffects/Attributes/Time | API-DOMAIN-008, API-CORE-007, API-ATTR-002, API-TIME-002 | EFFECT-001 | TEST-LIFE-001 | AC-007 |
| 资源预留/提交/回滚/账本 | Economy | API-TX-001 | ECON-001, ECON-002 | TEST-TX-001 | AC-005, AC-007 |
| 跨域 Saga/Outbox | Economy/Runtime/Persistence | API-TX-001, API-PERSIST-001 | ECON-002, PERSIST-002 | TEST-TX-001, TEST-PERSIST-001 | AC-005 |
| 快照 DTO/Schema/Migration | Persistence | API-PERSIST-001/002 | PERSIST-001..004 | TEST-PERSIST-001 | AC-005 |
| Relation Graph | Relations | API-REL-001 | REL-001 | relation contract suite | AC-006 |
| Spatial Frame/Query | Spatial | API-SPAT-001 | SPAT-001 | spatial contract suite | AC-006 |
| Field Chunked SoA | Fields | API-FIELD-001 | FIELD-001 | field contract suite | AC-006 |
| Combat Pipeline/同步 Hook/typed DamageResolved event | Combat/Events | API-DOMAIN-001；CombatEventSchemas.DamageResolved v1 | COMBAT-001 | combat pipeline tests、TEST-RULE-001 | AC-007 |
| Skill Cast State Machine | Skills | API-DOMAIN-002 | SKILL-001 | skill transition tests | AC-007 |
| Projectile persistence/RNG | Projectiles | API-DOMAIN-003 | PROJ-001 | projectile continuation tests | AC-007 |
| Calendar/Season/Weather 与农业季节命令桥接 | CalendarWeather/Integration | API-DOMAIN-004/005；SeasonStarted→ProcessCropSeasonCommand | CAL-001, AGRI-002, INTEG-001 | calendar boundary tests、E2E-FIRE-001 | AC-006, AC-009 |
| Agriculture/Soil/Crop/Threshold/Quality Calculator | Agriculture / Field / Integration（Calendar 通过桥接命令） | API-DOMAIN-004/005, API-FIELD-001, ICropQualityCalculator | AGRI-001, AGRI-002, FIELD-001, INTEG-001 | E2E-FIRE-001 | AC-006, AC-007, AC-009 |
| Inventory per-item stock and reservation | Economy | API-DOMAIN-006, API-TX-001 | ECON-001, ECON-002 | TEST-TX-001 | AC-005, AC-007 |
| Organization/Relation/Rule composition | Organization | API-DOMAIN-007, API-REL-001, API-RULE-001 | ORG-001 | organization integration tests | AC-007 |
| 组织策略/治理聚合及解散清理 | Organization | API-DOMAIN-007, API-REL-001, API-CORE-007 | ORG-001 | organization integration tests / save-load | AC-007 |
| Mod Manifest/依赖/权限/生命周期 | Mods | API-MOD-001/002 | MOD-001, MOD-002 | TEST-MOD-001 | AC-008 |
| L0/L1 DSL 安全执行 | Mods/Rules | API-MOD-001/002, API-RULE-002 | MOD-003 | TEST-MOD-001, TEST-RULE-002 | AC-008 |
| Diagnostics/Explain/Profiler | Diagnostics | API-DIAG-001 | DIAG-001 | trace contract tests | AC-003, AC-010 |
| 无头可嵌入运行 | Host | API-CORE-003 | HOST-001 | headless sample tests | AC-009 |
| P0/P1/P2 可扩容与性能测量 | Benchmarks | API-DIAG-001 | BENCH-001 | BENCH-* suite | AC-010 |

## 未直接作为首版实现的原稿设想

- GPU Gameplay：原稿明确不允许 GPU 决定权威离散状态；仅保留非权威/可回退数值任务，首版不安排 GPU Runtime 任务。
- 分布式多机事务/跨机器 lockstep：原稿非目标，留 ADR-014；首版不声称支持。
- 全功能 GUI Rule Editor、资产导入工具、渲染/动画/音频：不属于 GSR Runtime；可由外部工具消费 DSL/只读 Projection。
- 任意不可信脚本/特权动态程序集热卸载：首版关闭或受控部署；ADR-012/022。

以上内容均有明确“不在首版承诺”的依据，不构成未分配的必做任务。

## 实施状态（阶段收尾记录）

| 阶段 | Gate | 状态 | 证据 | 风险/备注 |
|---|---|---|---|---|
| S0 工程基础 | AC-001 | 已通过 | BOOT-001、BOOT-002；restore / Release build / test（27 项 ContractTests）/ format 全通过；依赖图无环且引用方向守规 | 无 |
| S1 身份和存储 | AC-002 | 已通过 | CORE-001、CORE-002、DEF-001、PERSIST-001、STORE-001、CORE-003；全仓 681 项测试通过；双 World 隔离、Handle/Epoch/Generation、Definition 版本/哈希解析与重建、Entity 结构变更原子屏障提交均有测试覆盖 | CORE-003 经调度侧最小范围扩展落地 EventEnvelope 与 IntentBuffer 契约；`ICommandHandler<in TCommand>` 因 C# CS1961 改为 `ICommandHandler<TCommand>`（保留 `in` 参数签名）；ADR-015 仍为 Proposed，未实现 schema 兼容窗口策略 |
| S2 执行基础 | AC-003 | 已通过 | TIME-001/002、SCHED-001/002、CORE-004/005/006、DIAG-001；全仓 1534 项测试通过；固定 Tick 阶段顺序、重入拒绝、Faulted 语义、确定性调度与提交归并、因果 0..7 轮上限、RNG/定时器/诊断测试及 100k Tick headless 连跑验证均已覆盖 | Scheduling→Time 依赖经契约修正加入（ProcessorContext 需要 SimulationTick）；`IEventHandler<TEvent>` 同 ICommandHandler 去除 CS1961 逆变修饰；CORE-006 的 CausalEventLoop 在提交后预留/发布事件（Prepare 阶段容量预留待后续接口补齐）；ADR-008/009 仍为 Proposed，PoC 证据已记录 |
| S3 Rule/Attribute | AC-004 | 已通过 | ATTR-001/002、RULE-001..005；全仓 2999 项测试通过；AST/绑定/schema 静态校验与 PlanHash、多源 Trigger 索引、稳定目标快照、六阶段属性计算与 Explain、ActionBatch 前校验/清理/ModFault 隔离均有测试覆盖 | RULE-003/004/005 期间将 `ITriggerIndex`/`IRuleInstanceStore`/评测契约迁回或补齐至 `Gsr.Rules.Abstractions`；ActionBatch 严格无提交依赖提交前全量校验，跨领域命令回滚仍依赖后续 Domain Transaction；`TriggerSignal` 无 CausalDepth 字段，以重载/端口补齐 |
| S4 事务和恢复 | AC-005 | 已通过 | ECON-001/002、PERSIST-002/003/004、TEST-001；全仓 3623 项测试通过；Inventory 预留/提交/释放/账本、Saga/Outbox/Inbox、JSON SourceGen Codec/原子存储、Staging 两阶段恢复、Migration/OpaqueRecord、Determinism Harness（1/2/4/8 worker、save/load continuation）与故障注入均有测试覆盖 | API-PERSIST-002 契约位于 `Gsr.Persistence.Abstractions`（契约表面测试已锁定导出集合），`IWorldRestorer` 位于 `Gsr.Persistence.Runtime`（由 `Gsr.Persistence.Json` 实现）；真实多步 Commit Undo 失败注入依赖后续通用事务协调器，已以 Inventory rollback 与 Runner CoreInvariant Faulted 覆盖；Outbox/CausalLoop 容量预留仍为提交后校验 |
| S5 世界基础领域 | AC-006 | 已通过 | REL-001、SPAT-001、FIELD-001、CAL-001；全仓 4320 项测试通过；Typed Relation 双向索引/幂等/端点策略、Spatial 2D/3D UInt128 距离与快照重建、Field 原子跨 Chunk 提交/稀疏/百万 cell smoke、Calendar 闰年/离线跨边界/Weather/Timer 绑定/快照恢复均有测试覆盖 | RelationEndpointValidator/TargetPolicy 通过端口注入（不依赖 Runtime）；ADR-017 仍 Proposed；Weather 单 zone/单日历首版实现；Field ChunkEdgeLength 上限 128 |
| S6 Gameplay 域 | AC-007 | 已通过 | COMBAT-001、EFFECT-001、SKILL-001、PROJ-001、AGRI-001/002、ORG-001（Economy 已在 S4 完成）；全仓 5265 项测试通过；伤害十阶段/Effect 叠层与资源事务/Skill 状态机与预留/Projectile 轨迹与 RNG/Crop 生长与季节品质/Plot 阈值与跨 Chunk 原子/Organization 成员关系与清理均有命令、事件、状态机与快照 DTO 测试 | Agriculture/Organization 经批准补齐 Runtime/Persistence.Abstractions（及 Organization Events）依赖并同步依赖规则与文档；部分领域快照为强类型 DTO + 桥接层（未直接实现 ISnapshotParticipant 于无 Persistence 引用项目）；Calendar→Agriculture 桥接留 INTEG-001 |
| S7 Mod 扩展 | AC-008 | 已通过 | MOD-001/002/003；全仓 5745 项测试通过；Manifest/SemVer/权限/信任、依赖回溯与拓扑、安全点校验/原子 RegistryDelta/epoch 递增/清理与 RecoveryRequired、受限 JSON DSL 解析/编译/opaque 字段/能力与预算上下文均覆盖 | ADR-012 仍 Open（仅 L0/L1，L2/L3 拒绝）；L3 无宿主放行开关；旧 epoch 视图释放由宿主在途批次决定；DSL opaque 仅根级 `x-...` 可选字段 |
| S8 Host 和跨域 | AC-009 | 已通过（Beta Gate） | HOST-001、INTEG-001；各 worktree 独立验证后分别合入 master；Headless Host 10k ticks/Snapshot 续跑/优雅取消/CLI 退出码、E2E-FIRE-001 火焰伤害→DamageResolved→L1 DSL Rule→ActionProvider→AddSoilAmendment→阈值事件→SeasonStarted→ProcessCropSeasonCommand→Crop Quality（含 golden 值/幂等/预算回滚/配置变更不改 Core/跨季 Save-Load 一致）均有测试 | HOST-001 与 INTEG-001 通过独立 worktree 并行实施、分别 cherry-pick 到 master；HOST 快照仅覆盖核心世界状态（领域 participant 由后续组合挂接）；Calendar epoch 基线 ordinal=0 不派发农业（contract ordinal>0）；BENCH-E2E-001 待 S9；本地 LF/CRLF 问题已修复集成测试 fixture 片段替换 |
| S9 性能和发布质量 | AC-010 | 已通过（RC Gate） | BENCH-001 交付基准 harness/数据集 hash/JSON+Markdown 报告与 1M tick soak；提交路径优化与有界幂等保留（ADR-024）后全仓 5901 项测试通过；P0 Entity P95=2.339ms、Rule P95=2.456ms（预算 16.7ms）均 PASS，P0 其余场景 PASS；P1 Entity 2.826ms PASS / Rule 25.797ms PASS（P99 25.797ms <75ms）；P2 Entity 10.515ms PASS / Rule 210.990ms FAIL；1M soak 无 orphan、heap slope 0.52 B/tick | P2 Rule 预算差异及瓶颈、兼容限制与故障注入结果已写入 `CHANGELOG.md` 与 `17-Delivery-Report.md`；Rule 基准预热提高到 30 轮以排除 tiered-JIT 尖峰（未改数据集/负载/预算）；有界幂等保留后 Rule P1/P2 P95 由 36.199/240.386ms 降至 25.797/210.990ms，每 tick GC 暂停由 7.0/64.7ms 降至 2.2/30.6ms，堆占用不再随 tick 增长；P2 Rule 仍未达标；按 signal 合并提交已实验并否决（2026-12-17），合并可摊销的固定开销约 6%；剩余成本已按步骤直接计时拆解，逐命令语义步骤仅约 11%，优化候选见 `18-Future-Work.md` 2.2、2.3.3 |

> 注：上表各阶段行内的 ADR 状态为阶段收尾时的当时记录。2026-12-16 项目负责人已将剩余 9 项 ADR（ADR-008/009/010/011/012/014/015/017/018）全部定版为 Accepted，详见 `02-Engineering-Decisions.md` 的“ADR 定版记录（2026-12-16）”。同日新增 ADR-024（命令幂等保留窗口），状态 Accepted，S9 行的 Rule 数字为其实施后的结果。

