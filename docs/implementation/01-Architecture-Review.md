# 01 · 架构实施风险与补充决策

## 1. 审查范围与总判定

审查依据是原稿全文：项目目标/非目标、设计不变量、七类数据域、多形态存储、Rule Runtime、属性/Modifier/Effect、事件命令、时间域与调度、Tick 主流程、Combat/Skill/Projectile、Spatial/Environment、Economy、Calendar/Agriculture、Relation/Organization、Mod、Persistence、诊断、性能、垂直切片、38 项风险、阶段计划与验收建议。

**判定：架构方向可实施；原稿不应直接作为弱模型的编码上下文。** 缺口主要在跨模块协议和可测试细节，而不是根本性不可行。采取本规范后可按阶段构建；有数项依赖原型和产品条件的事项明确保留为 OPEN。

## 2. 保留的架构不变量（ARCH）

1. 领域模型先于存储模型；ECS 仅服务于适合批量布局的 Entity。
2. Core 不依赖具体 Gameplay 领域；领域之间默认通过事件、查询、命令或显式 Integration Assembly 互通。
3. 权威状态只能在 Coordinator 授权的提交点改变；每个对象只有一个权威写域。
4. Event 是提交后的不可变事实；Command 是变更请求；Query 无副作用；Intent 是待裁决提案。
5. 普通事件订阅者不得直接改世界；同步伤害拦截等需要领域专用 Pipeline Hook。
6. 相同输入、内容和 RNG 状态必须得到相同的逻辑顺序；不能依赖字典枚举、线程完成次序、墙钟或委托注册偶然次序。
7. Rule Definition 与 Rule Instance 分离；规则是重要玩法机制，但不是所有玩法机制。
8. Effect 不等于 Modifier；领域流程、领域算法和同步结算保留领域语义。
9. 快照不依赖对象地址、ECS 布局、委托指针、Task、线程 ID 或运行时句柄。
10. Mod 更新、禁用、卸载和定义替换必须在安全点发生。

## 3. 风险审查及工程处理

风险编号 `R-001` 至 `R-038` 用于后续任务引用。风险等级：P0 阻塞接口冻结；P1 首版必须处理；P2 通过 ADR/原型确认。

| ID | 风险/缺口 | 等级 | 工程决策 / 处理 | 影响 |
|---|---|---:|---|---|
| R-001 | ObjectRef 未包含 World 身份，跨 World 引用可能误解析 | P0 | `ObjectRef=(WorldId,ObjectKindId,StableId)`；跨 World 引用必须显式 `WorldLink` | CORE-001/002、持久化 |
| R-002 | StableId 生成策略不统一 | P0 | 外部 ID 与确定性派生 ID 分开；派生算法版本化 | CORE-001、回放 |
| R-003 | RuntimeHandle 仅描述 Index/Generation，未防止 World 重建后 ABA | P0 | 加 `WorldEpoch`；解析时校验 WorldId/Epoch/Generation | STORE-001 |
| R-004 | ObjectRegistry 注册顺序、重复 Kind 和注销行为不明确 | P0 | ObjectKind 注册唯一；注销先阻断新解析，再清理引用、任务与索引 | CORE-002 |
| R-005 | 七数据域缺统一快照参与协议 | P0 | `ISnapshotParticipant` 仅在 Snapshot/Restore 边界注册，不强迫统一存储 | PERSIST-001 |
| R-006 | ECS 结构变更何时提交不明确 | P0 | 结构操作缓冲至 Commit Barrier；读取视图在 Tick 内固定 | STORE-001/CORE-006 |
| R-007 | Aggregate 并发版本冲突没有结果协议 | P0 | 每聚合单调 `Version`; 命令带 ExpectedVersion；Conflict 是可恢复结果 | ECON-001/002 |
| R-008 | Relation 图双索引一致性职责不清 | P1 | RelationService 是唯一写者；正反索引作为同事务派生数据 | REL-001 |
| R-009 | Field Chunk 写入冲突与边界相邻更新不清 | P1 | Chunk ownership + delta buffer；跨 Chunk 邻接写通过归并消息 | FIELD-001 |
| R-010 | ReadSet/WriteSet 冲突如何生成并行批次未定义 | P0 | `ResourceAccessKey` 冲突图；同层冲突按稳定 SystemId 增边后拓扑排序 | SCHED-001 |
| R-011 | DAG 显式偏序和资源冲突可能产生环 | P0 | 注册期建图检查；报出环路径；不运行有环 Schedule | SCHED-001 |
| R-012 | Processor 完成顺序可能影响结果 | P0 | 输出由 CommandOrderKey 排序；禁止以 Task 完成顺序做仲裁 | SCHED-002 |
| R-013 | Tick 内阶段和 Tick 编号递增点不够精确 | P0 | 固定阶段：Input→Time→Domain→Commit→CausalRounds→Maintenance→Complete→Snapshot | CORE-006 |
| R-014 | 事件顺序字段不完整 | P0 | 固定 EventOrderKey；Sequence 由逻辑事件队列分配 | CORE-004 |
| R-015 | 事件递归/预算溢出时部分结果可能残留 | P0 | 因果轮次按 ActionBatch 事务提交；超限回滚该批次并隔离 Rule | RULE-005 |
| R-016 | Event Payload Schema 与未知事件处理不清 | P1 | EventTypeId + SchemaVersion + bytes envelope；未知只保留/诊断，不执行 | CORE-004/PERSIST |
| R-017 | 外部 IO 与模拟异步交互可能不确定 | P0 | IO 在模拟外；结果以 RequestId+ReceiptSequence 命令进入未来 Tick | CORE-006 |
| R-018 | 游戏时间倍速和浮点累积导致长局漂移 | P1 | Rational rate + Int128 remainder；Tick 固定步 | TIME-001 |
| R-019 | Timer 的到期、追赶、暂停语义不完整 | P1 | DueTime Domain-bound；CatchUp/Skip/Coalesce 明确；无回调委托 | TIME-002 |
| R-020 | Attribute 运算顺序、精度和缓存失效边界 | P0 | 固定六阶段；依赖 DAG；首版数值类型见 ADR-008 | ATTR-001/002 |
| R-021 | Override、Clamp 冲突没有确定性裁决 | P1 | Override 用优先级+StableId；min/max 冲突拒绝新 Modifier 并诊断 | ATTR-002 |
| R-022 | Effect 清理可能留下 Timer/Modifier/Subscription 孤儿 | P0 | Effect 持有 OwnedResourceKey 列表；撤销幂等 | EFFECT-001、RULE-005 |
| R-023 | Rule AST/类型检查和执行预算未达可编码级别 | P0 | 有类型 AST、静态依赖集、上限、无任意递归 | RULE-001/002 |
| R-024 | Rule Target Snapshot vs Execution re-resolve 不明确 | P1 | RuleDefinition 显式 TargetBindingMode；默认触发时快照 | RULE-004 |
| R-025 | Rule Definition 热替换与实例状态迁移不清 | P1 | DefinitionEpoch；安全点 ReplacePlan；迁移器纯函数/版本化 | MOD-002/RULE-003 |
| R-026 | Rule 运行时故障级别和隔离粒度不明 | P1 | Rule ActionBatch 回滚；实例 Faulted；连续故障按 Mod 策略隔离 | RULE-005 |
| R-027 | Resource reserve/commit/release 原子流程不完整 | P0 | ReservationToken；租约 tick；prepare/commit/release 状态机 | ECON-001 |
| R-028 | 跨 Aggregate 交易误承诺全局 ACID | P0 | 同一 CommitCoordinator 的同步短事务可原子；跨长流程用 Saga/Outbox | ECON-002 |
| R-029 | RNG 算法、流派生、保存字节布局未锁定 | P0 | RNG AlgorithmId+Version+4xUInt64+DrawCount；算法 ADR-009 | CORE-005 |
| R-030 | 确定性边界容易被浮点/平台差异破坏 | P1 | 显式 DeterminismProfile；跨平台位级声明 OPEN；非权威 GPU | TEST-001 |
| R-031 | 快照一致性和写入异步压缩的边界不清 | P0 | SnapshotBarrier 冻结 generation；压缩在不可变 buffer 副本上做 | PERSIST-002 |
| R-032 | 加载时跨域引用、索引与定时器恢复顺序不清 | P0 | Staging World 两遍恢复：对象/主键→引用/索引→激活 | PERSIST-003 |
| R-033 | Schema 演进与未知 Mod 数据丢失风险 | P0 | SchemaId+Version；迁移链；OpaqueRecord 原样保留 | PERSIST-004 |
| R-034 | 存档写失败或损坏的恢复策略未明确 | P1 | 原子临时文件+校验+替换；保留上一有效快照；校验失败不激活 | PERSIST-002 |
| R-035 | Mod 信任、沙箱、程序集隔离容易误判 | P0 | L0/L1 默认；L2 沙箱方案待定；ALC 不视为安全沙箱 | MOD-001/003 |
| R-036 | Mod 依赖环、ID 冲突和卸载引用清理不明 | P1 | Manifest DAG、命名空间唯一、卸载前引用与派生资源检查 | MOD-001/002 |
| R-037 | 大规模性能目标无完整可复现实验组合 | P1 | P0/P1/P2 场景固定 seed、数据分布、运行时和统计口径 | BENCH-001 |
| R-038 | 领域间存在隐式互相引用倾向 | P0 | 域间引用只通过 Integration Assembly；禁止领域程序集环 | BOOT-001/审查 |

## 4. 可实施性检查清单

| 检查项 | 结论 | 实施承载 |
|---|---|---|
| 核心概念有工程载体 | 通过，补充 ObjectKind、Definition Catalog、ResourceAccessKey、SnapshotParticipant | Interfaces/ |
| 模块有输入/输出/依赖边界 | 通过，按项目层和领域端口拆分（Definition Provider 由 Core 暴露） | 03/04/06 |
| 创建、销毁、恢复生命周期 | 通过，统一状态机和安全点 | 08/09 |
| 跨模块调用无隐式依赖 | 通过，Domain Integration Assembly | 03/04 |
| 权威状态单一所有者 | 通过，提交协调器 + 聚合私有写 API | 05/07 |
| 未来结果相关状态可持久化 | 通过，Snapshot DTO/Timer/Queue/RNG/Workflow | 09 |
| 规则/事件/效果/属性/资源闭环 | 通过，命令事务后生成事件；规则生成后续命令 | 07 |
| 异步与确定性兼容 | 通过，IO 返回未来 Tick 外部命令 | 05/07 |
| 模块独立测试 | 通过，端口注入 + headless TestHarness | 11 |
| 无头运行 | 通过，Runtime 不依赖图形引擎 | 03 |
| 低能力模型分阶段实现 | 通过，46 个有边界任务 | Tasks/ |

## 5. 跨领域垂直验证：火焰伤害→土壤肥力→作物品质

### 5.1 不允许的实现

- 不在 Core 加 `FireFertilizesSoil()`。
- 不让 Combat 引用 Agriculture 内部 `Plot` 类。
- 不让事件 Handler 直接写 Field Chunk。
- 不让 Mod 通过反射改领域字段。
- 不使用每 Tick 扫描所有地图地块的通用规则。

### 5.2 正确对象与数据流

1. Combat Domain 完成伤害事务，输出不可变 `DamageResolved`，包含 Source/Target ObjectRef、DamageTypeId、ResolvedAmount、WorldPosition/SpatialAnchor、CausalityId。
2. Rule Trigger Index 根据 EventTypeId 唤醒已注册 RuleInstance；条件检查 DamageTypeId=`fire` 和伤害阈值。
3. Spatial TargetResolver 按规则指定半径、地形过滤、上限及 StableId 排序获得地块 `ObjectRef` 快照。
4. 规则 Action 生成农业公开命令 `AddSoilAmendmentCommand`，字段包括 PlotRef、Amount、SourceRef、ExpectedVersion、IdempotencyKey、CausalityId。
5. Agriculture CommandHandler 验证 PlotRef、地块版本、肥力范围、来源和幂等键；在 Field/Aggregate 对应事务中提交 delta。
6. 若肥力从 `< threshold` 跨越到 `>= threshold`，Agriculture 在同一提交结果中发布 `SoilFertilityThresholdCrossed`；事件不反向修改状态。
7. Calendar/Season Processor 到季节边界发 `SeasonStarted`；Crop Processor 读取权威土壤肥力和作物定义，按确定性 QualityCalculator 计算品质。
8. Crop Quality 状态和本季已处理时间/版本持久化；事件队列、Timer、RuleInstance、RNG 和 Field Chunk 通过 SnapshotParticipant 保存。

### 5.3 事务与存档要求

`AddSoilAmendment` 是 Agriculture 原子事务；规则动作组若包含多个地块则每个地块命令独立成功/失败，并以明确批次语义报告部分结果；若定义要求全体原子，则由农业批量事务处理器接管，不能由 Rule Runtime 假装跨事务原子。肥力变化是已提交事实，卸载 Mod 不撤销该事实。若跨季流程尚未处理，`SeasonStarted`/工作流游标必须存档。

### 5.4 验收输出

在相同 Snapshot + 内容版本 + 输入命令 + RNG Seed 下，两次运行的土壤值、跨阈值事件数、作物品质、EventId/Command 顺序必须相同；目标地块数量、事件扇出和命令数受预算限制。测试用例 `E2E-FIRE-001`。

## 6. 38 项风险的处理状态

- **已在规范中决策**：R-001—R-007、R-010—R-018、R-020、R-022—R-023、R-027—R-029、R-031—R-033、R-035、R-038。
- **明确首版策略但需基准验证**：R-008—R-009、R-019、R-021、R-024—R-026、R-030、R-034、R-036—R-037。
- **仍需产品/基准决策**：确定性跨架构位级承诺、网络回滚模型、Mod 脚本后端、ECS 供应商、快照最终编码器等，详见 `02-Engineering-Decisions.md`。


## 补充发现：规则读取事件字段的类型边界（R-039）

原始规则 AST 具有 Attribute/Field/Relation 读取，但跨领域案例还必须检查不可变事件 payload（例如 `DamageResolved.DamageType/AmountApplied`）。若只提供 `TriggerSignal.Payload` bytes 而无字段 Schema/类型读取协议，弱模型会在 Mod 层引入 `Dictionary<string, object>` 或把 Combat 类型泄漏到 Rules。此缺口已通过 `TriggerPayloadFieldNode`、封闭 `RuleValue`、`ITriggerPayloadSchemaRegistry` 与 `IRuleQueryContext.ReadTriggerField` 修复；编译期和运行期双重校验 SchemaId/Version/FieldId/ValueType。相关任务 RULE-001/002，测试 TEST-RULE-001，端到端 E2E-FIRE-001。

## 补充决策：Calendar 与 Agriculture 的程序集隔离（ADR-023）

跨领域示例需要把 `SeasonStarted` 传给作物系统，但若 Agriculture 直接引用 CalendarWeather 会违反“领域模块不互相引用”的依赖规则。已固定以 Integration Adapter 将 `SeasonStarted` 映射为农业公开的 `ProcessCropSeasonCommand(CalendarKey, SeasonKey, SeasonOrdinal)`；农业 DTO 使用稳定名称键，不引用 Calendar 类型。`AGRI-002` 不再依赖 `CAL-001`；`INTEG-001` 负责桥接和端到端测试。
