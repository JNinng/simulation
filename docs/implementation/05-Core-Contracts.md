# 05 · 核心工程契约（不可随意改变）

本文件是编码任务的最高优先级工程契约。任何与本文冲突的实现必须停止并报告。契约 API 的详细签名见 `06-Core-Interfaces.md` 与 `Interfaces/`。

## 1. 身份与引用契约 `CON-ID`

- World 身份：128-bit `WorldId`；一个 SimulationHost 可托管多个 World。
- 对象身份：`ObjectRef(WorldId, ObjectKindId, StableId)`；StableId 在一个逻辑对象生命周期内不变，注销后永不复用。
- 定义身份：`DefinitionId(Namespace, Name)`，不得使用 CLR Type.FullName/程序集版本作为内容身份。
- 运行时句柄：`RuntimeHandle(Index, Generation, WorldEpoch)`，只当前运行期有效，不序列化、不跨 World 传递。
- 解析必须验证 WorldId、KindId、对象存活状态和 Generation；缺失/已销毁返回明确 `NotFound` 或 `StaleHandle`，不得返回 null 后继续。
- 跨 World 对象链接使用单独 `WorldLink`，不得放宽 `ObjectRef`。
- DefinitionRef 额外携带定义版本/ContentHash，避免热替换后指向不匹配内容。

## 2. 生命周期契约 `CON-LIFE`

World：`Created → Configured → Initializing → Active ↔ Paused → Stopping → Disposed`；故障时进入 `Faulted`，不可继续 Tick，只允许导出诊断/恢复快照。

System：`Discovered → Validated → Registered → Initialized → Enabled ↔ Disabled → Stopping → Disposed`。System 被禁用后不再进入调度图；注销需确保没有正在执行的 Worker 批次。

Rule Definition：`Discovered → Validated → Registered → ActiveDefinition → Deprecated → Removed`。Rule Instance：`Created → Installed → Active ↔ Suspended → Completed|Expired|Faulted → Retiring → Removed`。

Effect：`Created → Active ↔ Suspended → Retiring → Removed`；无法完成资源清理进入 `RepairRequired` 并保留未完成 OwnedResource 清单。移除必须幂等地清理由其拥有的 Modifier/Timer/Subscription/领域资源，不能先删实例再丢失清理引用。

Mod：`Discovered → ManifestValidated → DependenciesResolved → Registered → Activated → Disabled|Retiring → Unloaded`。卸载/升级只在安全点；不能在事件回调栈或处理中的 ActionBatch 中卸载。

## 3. 时间和执行契约 `CON-TIME`

- `SimulationTick` 是严格单调 `Int64`；无浮点累积。
- 每次 Tick 只有一份冻结输入批次和一份读快照 generation。
- 标准阶段严格为：`InputFreeze(0) → TimeAdvance(10) → TimerDelivery(20) → DomainPreUpdate(30) → DomainResolve(40) → Commit(50) → CausalRounds(60+n) → LifecycleMaintenance(80) → InvariantCheck(90) → TickComplete(100) → SnapshotBarrier(110)`。
- 每阶段只执行在依赖 DAG 中就绪的 Processor；阶段偏序不能被 Processor 自行重定义。
- 同阶段确定性顺序由 SystemId、ProcessorId、PartitionId 及 CommandOrderKey 约束；Task 完成时间不参与排序。
- 同 Tick 因果事件最多 8 轮（0..7）；第 9 轮意图不提交，回滚其 ActionBatch，Fault 规则；关键 Core 事件预算用尽则 World Faulted。
- 外部异步 IO 不能在 Tick 内 await；完成结果必须包装为下一可接受 Tick 的 `ExternalCommandEnvelope`，带 RequestId、InputVersion、ReceiptSequence、IdempotencyKey。
- GameTime、CalendarTime、DomainTime 与 WallClock 分离。暂停只影响明示绑定的 TimeDomain。

## 4. 数据所有权契约 `CON-DATA`

- 每份权威状态必须声明唯一 Owner Module 与 Write Port。
- 只读查询返回 immutable value/DTO、ReadOnlyMemory 或受版本保护的只读视图；不得暴露可变数组/对象。
- ECS 结构变更经 CommandBuffer；Aggregate 变更经其 Domain CommandHandler/Transaction；Relation 变更经 RelationService；Field 变更经 Chunk WriteBatch。多 Chunk 单一领域操作必须先全量校验再原子提交；Rule Instance 由 Rule Runtime 管理。
- 任何派生缓存必须声明其源版本、失效事件/Dirty Key 和重建方法；缓存不参与权威持久化。
- `ExpectedVersion` 冲突返回 `ConcurrencyConflict`，禁止 last-write-wins 默默覆盖权威状态。
- Event 发布只发生于相关命令/事务成功提交之后。

## 5. 命令/事件契约 `CON-MSG`

Command：请求变更；包含 CommandId、WorldId、TargetTick、Issuer、IdempotencyKey、ExpectedVersion、Causality、Payload SchemaId 和 SchemaVersion。Handler 校验权限、参数、引用、预算和领域不变量。

Event：提交后的事实；包含 EventId、EventTypeId、WorldId、SimulationTick、TimeDomain、DomainTimestamp、Source ObjectRef、CausalityId、ParentEventId、CausalDepth、Sequence、SchemaId、SchemaVersion、Payload bytes。事件不可变，普通订阅者只能 Query + Emit Command。关键事件容量必须在事务 Prepare 阶段经 IEventPublicationPort 预留；Commit 才 Publish，Rollback 时 Release，禁止状态提交后才发现队列满。

Query：只读并且不产生 Gameplay 副作用。Intent：Worker 产生的变更提案，不具备提交权。

## 6. 确定性排序契约 `CON-ORDER`

CommandOrderKey：`(TargetTick, CommitPhaseOrdinal, ProcessorId, PartitionId, LocalSequence, CommandId)`。

EventOrderKey：`(DueTick, EventClassOrder, PriorityDescending, CausalDepth, SourceStableId, Sequence, EventId)`。

目标列表排序默认 StableId ordinal；空间最近 N 个按 `(DistanceQuantized, StableId)`；关系边按 `(RelationTypeId, SourceStableId, TargetStableId, EdgeId)`。禁止依赖 Dictionary 顺序、ThreadId、随机 HashCode、墙钟或线程完成先后。

## 7. Scheduler 契约 `CON-SCHED`

每个 Processor 声明 SystemId/ProcessorId、阶段、ReadSet、WriteSet、Before/After、TimeDomain/Frequency、并行能力、DeterminismClass、FailurePolicy、预算。Read/Read 可并行，任何 Write 冲突默认串行。声明的 CommutativeReducer 必须是纯函数且有可重复的输入排序。DAG 先验证再运行；任何环均为注册失败。

## 8. 事务契约 `CON-TX`

单个 DomainTransaction：Prepare 期间只构建校验结果/预留 token，不更改最终权威值；Commit 由协调器执行；提交中失败则 Undo 逆序；Undo 失败则 World Faulted。事务发布的事件/outbox 要么随提交一起被记录，要么不发布。资源 Reservation 需有 owner、数量、expiry tick、expected version、token 和幂等键；Release 必须幂等。

长时跨域业务流程不假装 ACID，使用 Saga/Workflow：每步有持久化状态、幂等命令和显式补偿操作。补偿不是恢复旧对象快照。

## 9. RNG 契约 `CON-RNG`

每个 World 有 Seed；每个 StableId Owner、StreamName、StreamVersion 有独立流。随机流记录 PRNG AlgorithmId/Version、SeedDerivationId/Version、State Words、DrawCount。逻辑随机调用顺序固定；并行任务不得共享可变 RNG 实例。任何影响未来结果的 RNG 状态必须参与存档。

## 10. 存档契约 `CON-PERSIST`

- Stable SchemaId 与 SchemaVersion；不能以类名作为 schema identity。
- 每个持久化数据提供显式 DTO/Codec；不得反射遍历任意对象图。
- SnapshotBarrier 捕获同一 CompletedTick/generation；快照写失败不改变运行时 World。
- 恢复使用 Staging World：先构造对象和 ID 目录，再解析引用/恢复索引和计划，再验证并原子激活。
- 缺必需定义、校验和失败或迁移失败时，不激活目标 World；旧 World 保持可用。
- 未知可选字段/Mod chunk 使用 OpaqueRecord 原样保留；未知必需行为定义使载入拒绝激活。
- RuntimeHandle、Delegate、Task、Lock、ThreadId、Cache、索引指针不存档。

## 11. Mod 契约 `CON-MOD`

Mod 命名空间唯一；Manifest 依赖图无环；版本范围和冲突显式解析。Mod 注册只能经授权 Registry API。L0 数据与 L1 DSL 首版开放；L2 不可信脚本未批准后端前关闭；可信程序集必须明确签名/信任并视为进程内代码。权限 grant 由宿主批准，Mod 不可自增权限。热更、禁用、卸载仅在安全点执行，资源清理与未知数据保留有明确策略。

## 12. 错误级别契约 `CON-ERR`

| 类别 | 示例 | 处理 |
|---|---|---|
| Validation | 非法定义、缺字段、越权 | 拒绝注册/命令；World 不受影响 |
| Conflict | ExpectedVersion 过期、唯一键冲突 | 当前命令不提交；调用方可重试/重算 |
| DomainRejected | 资源不足、目标不合法、免疫 | 正常业务拒绝结果；可产诊断，不视为崩溃 |
| ModFault | DSL 预算超限、动作异常 | 回滚 ActionBatch；Faulted/隔离对应 Rule/Mod |
| RecoverableInfra | 快照 IO 失败、可重试外部 IO | 保留当前 World；记录诊断并允许重试 |
| CoreInvariant | Undo 失败、对象目录损坏、确定性排序断言失败 | World Faulted；停止 Tick、保留诊断 Snapshot |

错误以 `GsrError`/`Result<T>` 返回预期失败；异常只表示未预期编程/基础设施故障，不以异常控制正常业务流程。
