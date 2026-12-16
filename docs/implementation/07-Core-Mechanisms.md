# 07 · 核心机制实现设计

本文件规定算法和流程，不允许任务自行选择替代语义。

## 1. 一次 Tick 的精确流程

### 1.1 状态和阶段

`SimulationWorld` 当前 `CompletedTick = n` 时，下一次推进处理 `TargetTick = n+1`。开始推进后冻结 Input Batch；所有入站命令必须声明 TargetTick，早于当前 tick 的命令按类型 Reject 或映射到下一个 tick（只有明确配置的输入类型允许）。

| Ordinal | 阶段 | 允许行为 | 禁止行为 |
|---:|---|---|---|
| 0 | InputFreeze | 排序/去重/验证外部命令，创建 immutable TickInput | 直接写权威状态 |
| 10 | TimeAdvance | 推进 TimeDomain 累积器和 Calendar | 使用 wall-clock 作为模拟增量 |
| 20 | TimerDelivery | 按 TimerOrderKey 出队并形成 Event/Processor Wakeup | 执行 timer delegate |
| 30 | DomainPreUpdate | 批量预测/局部数值更新，输出 Intent | Worker 直接改 World |
| 40 | DomainResolve | 领域算法/短流程形成领域命令或事务请求 | 未授权跨领域字段写 |
| 50 | Commit | 按 CommandOrderKey 校验/提交，发布已提交事实事件 | 按执行完成时间提交 |
| 60–67 | CausalRounds | 分发事件、评估触发、运行规则动作，构造下一轮命令 | 同步递归派发、无限循环 |
| 80 | LifecycleMaintenance | 清理到期对象、索引失效、资源撤销、结构变更 | 删除仍被活动事务持有的对象 |
| 90 | InvariantCheck | 核验关键索引、所有权、事务/事件一致性 | 静默修复无法解释的权威错误 |
| 100 | TickComplete | 设置 CompletedTick=n+1，提交 replay checkpoint | 在此之后改变本 Tick 输入 |
| 110 | SnapshotBarrier | 暴露一致 generation 给 Snapshot/Query | 持有可变内部引用给异步线程 |

失败策略：输入 Validation/Conflict 只拒绝对应命令；ModFault 回滚对应 ActionBatch 并隔离规则；CoreInvariant 将 World 置 Faulted。Tick 不做廉价全局回滚；必须保证每个已提交 Domain Transaction 原子且所有已提交事实具备一致事件/日志。

### 1.2 读快照与提交

`TickReadSnapshot` 是本 Tick 的不可变读取视图，带 `WorldId`, `WorldEpoch`, `Tick`, `SnapshotGeneration`。Worker 只能通过 Query Port 读它；不能拿内部 Store 的 mutable span。每个 Processor 有自己的 IntentBuffer；缓冲中命令有 ProcessorId/PartitionId/LocalSequence。协调器冻结所有 buffer 后归并、排序、预验证，再交给 Domain Handler。

### 1.3 Tick Runner 骨架

见 `Reference-Implementations/SimulationRunner.cs`。实现必须保证异常时状态阶段和诊断快照记录一致；不得在 finally 里错误推进 CompletedTick。

## 2. Scheduler DAG

### 2.1 ResourceAccessKey

Resource 需可稳定编码：`ResourceKindId + OwnerScope + Key`，如 `(Component, World, Position)`、`(FieldChunk, World, FieldId/ChunkX/ChunkY)`、`(AggregateType, SpecificObject, Inventory StableId)`。字符串比较 ordinal 或使用预注册整数 Key；不能用 Type.GetHashCode。

### 2.2 建图

1. 验证每个 Descriptor 的 SystemId、Phase、ReadSet/WriteSet、频率和 FailurePolicy。
2. 按 Before/After 约束建有向边。
3. 对每个 ResourceKey，找到读/写访问者。只存在 ReadSet 的节点互不冲突；出现任一 WriteSet 时对写访问者和读访问者建立串行偏序，除非存在显式、纯函数、固定输入排序的 Reducer。
4. 由 SystemId ordinal 为无显式顺序的冲突确定方向。
5. 拓扑排序并分层；若失败，诊断包括环节点、ResourceKey 和显式边来源。
6. 运行期间动态注册/移除系统只在安全点重建 SchedulePlan，旧 plan 在当前批次完成前保持不变。

### 2.3 并行执行

同一 DAG level 中无依赖冲突的 Processor 可并行运行；每个 Processor 写自己的 IntentBuffer。Worker 异常依据 Descriptor FailurePolicy 处理；任何 Worker 不得让共享 buffer 出现竞争写。Processor 执行结果根据 OrderKey 而非完成顺序归并。

## 3. 事件分发和因果控制

### 3.1 事件模型

EventEnvelope 含 schema-versioned payload bytes；EventTypeRegistry 为每种类型注册解析器和 `EventClassOrder`。核心订阅过滤只用稳定 EventTypeId、Namespace/Tags、Source Kind 和可判定元数据。复杂条件留给 Rule Condition。

### 3.2 Dispatch 流程

1. 将已提交 Event 放入 queue，分配 EventId/Sequence。
2. 从当前因果轮次以 EventOrderKey 弹出有界 batch。
3. 查 EventTypeId 的订阅索引，按 RuleInstanceId 稳定排序。
4. 每个 Handler 只读取 Envelope 和授权 Query Snapshot，生成 RuleWakeup/CommandIntent。
5. 结束本轮后，Command Intent 进入 CommitCoordinator；命令提交后产生新事件进入下一轮。
6. 处理完最多 8 轮；超预算的 Rule ActionBatch 必须原子回滚并诊断。核心必需事件队列满使相关提交失败，不能静默丢弃。

事件 callback 不可直接调用 `Dispatch()` 递归。延迟事件从 TimerDelivery 转进队列。Telemetry 可采样/丢弃，但必须计数；Gameplay event 不允许 silent drop。

### 3.3 幂等和消费游标

内部单 World 队列在快照点保存未消费 Event、Sequence 高水位和 CausalRound。若外部 Outbox，至少一次投递并使用 ConsumerKey + EventId 幂等；不宣称网络条件下普遍 exactly-once。

命令幂等保留窗口（ADR-024）：`CommitCoordinator` 只缓存已接受命令的结果，按 `CommandId` 优先、`IdempotencyKey` 其次匹配，命中时返回原结果或与之相等的实例；被拒绝的结果不缓存，重试会重新执行。默认缓存按提交 tick 保留：在提交 tick T 接受的结果只在提交 tick 位于 `[T − N + 1, T]` 时可匹配，N 为 `CommitCoordinatorOptions.IdempotencyRetentionTicks`（默认 1）。协调器在每次提交开始时淘汰窗口外的记录，空批次也执行淘汰；窗口外再次出现的相同标识作为新命令重新执行。信封校验要求 `TargetTick` 等于提交 tick，所以原样重复投递只要晚于其目标 tick 就以 `ValidationFailed` 拒绝，不会二次执行。注入的 `ICommandIdempotencyCache` 保持自身的保留策略，除非它同时实现 `ITickBoundedCommandIdempotencyCache`。

## 4. Rule 执行主流程

### 4.1 定义编译期

Definition 包含：RuleId/Version/ContentHash/Namespace、ScopePolicy、TriggerPlans、Condition AST、TargetPlan、ActionPlan、LifecyclePolicy、Priority/ConflictPolicy、ExecutionBudget、TargetBindingMode、OwnedStateRemovalPolicy。编译器检查：引用存在、AST 节点输入输出类型匹配、依赖集、依赖环、动作参数 schema、目标上限、事件扇出、每轮命令预算、递归引用环。

### 4.2 运行时

`Event/Dirty/Relation/Spatial/Timer/Explicit` 触发索引只唤醒候选实例。RuleInstance 用持久化 StableId 管理；实例状态迁移经 Rule Runtime 命令，不由 Handler 私自改状态。触发后依次：检查 Active/Enabled → cooldown/次数 → Condition → resolve target set → sort/stabilize/cap → evaluate ActionPlan → construct ActionBatch → CommitCoordinator。动作失败时不留下部分 Modifier、Timer、Effect 或订阅。

### 4.3 Rule ActionBatch

每批携带 RuleInstanceId、DefinitionHash、CausalityId、ParentEventId、Depth、BudgetReservation、IdempotencyKey 和类型化命令列表。提交前校验内容版本和实例状态。其拥有的衍生资源以 `OwnedResourceKey` 记录，清理幂等。

## 5. Attribute/Modifier 计算

默认顺序严格：

```text
v0 = Base + PermanentGrowth
v1 = v0 + Sum(FlatAdd)
v2 = v1 * (1 + Aggregate(AdditivePercent by stacking groups))
v3 = v2 * Product(OrderedMultiplicativeGroups)
v4 = WinningOverride ?? v3
result = Clamp(v4, EffectiveMin, EffectiveMax)
```

- AdditivePercent 组间顺序固定，由 AttributeDefinition 的 GroupOrder；组内策略 Sum/HighestMagnitude/StackCapped/DiminishingReturns 明示。
- Multiplicative 各组按 `(GroupOrder, ModifierId)` 稳定顺序。
- Override 以 `(Priority desc, SourceStableId, ModifierId)` 选一名赢家；不将 Override 相加。
- Clamp 合并 min/max 贡献；min>max 时拒绝新贡献并给诊断，除非 Definition 声明具体 AlternativeResolver。
- 派生属性依赖图注册时拓扑排序；环为定义错误。
- Modifier 变化递增 AttributeVersion 并 Dirty 下游；缓存键包含对象、AttributeId 和 SourceVersion。
- Explain 内容含各阶段中间值、Modifier 来源、被拒绝项、Clamp/Override 裁决。

数值具体类型按 ADR-008。API 不允许随便把 `double` 作为权威参数；固定点类型/量化接口要先冻结。

## 6. 资源事务与账本

库存聚合维护：`OnHand`, `Reserved`, `Capacity`, `Version`, `Reservations[token]`, `LedgerSequence`。可用量为 `OnHand - Reserved`。Reserve 不等于扣减；CommitReservation 在 token、expiry、owner、expected version 均验证通过后，在同一提交临界区减少 OnHand 与 Reserved；Release 仅减少 Reserved；重复同 IdempotencyKey 返回原结果，不重复记账。禁止负数、超容量、超卖和无账本的余额变化。

跨 Aggregate 交换分成 Saga：步骤如 Reserve Buyer Funds → Reserve Seller Stock → Prepare Delivery → Commit Transfer → Emit TradeCompleted。每步写 Workflow state、幂等键和补偿动作。中断恢复从最近已提交 Step 继续；补偿交易写账本，不回滚历史对象。

见 `Reference-Implementations/InventoryTransaction.cs`。

## 7. RNG 与确定性

随机流按 `(WorldId, OwnerStableId, StreamName, StreamVersion)` 唯一派生，避免一个全局 RNG 被调度顺序改变。执行前生成或取出其状态；并行处理器不能共享同一可变 stream。若单 Owner 的同一 Stream 可能在并行执行，使用 `RngDrawRequest` 将 Draw 请求排序后由 owner lane 统一消费，或拆分成子流。存档状态至少包括算法 ID/Version、4x UInt64、DrawCount。算法替换必须保留旧实现以读旧存档。

## 8. 异步 IO 交互

Sim Thread 不 `await` 文件、网络、云或音频。发起外部请求时写 Outbox Request（稳定 RequestId + 输入版本/快照 generation）；外部执行器异步完成后构造 `ExternalCommandEnvelope`，经 Host 的 Ingress Gate 排序到下一 Tick。结果过期时根据 Command Policy Reject/Stale/Revalidate，不可静默覆盖新状态。异步执行耗时不影响模拟随机数或 Tick 次序。

## 9. 失败与回滚矩阵

| 失败点 | 当前状态 | 处理 |
|---|---|---|
| Command validation | 未写状态 | Reject，诊断 |
| Domain Prepare | 尚未提交 | Abort/Release reservation |
| Commit step | 局部内部写入 | Undo reverse；Undo 失败 World Faulted |
| Rule action step | 本 ActionBatch 未提交 | 整批回滚；Rule Faulted/隔离 |
| Event hard capacity | 相关事务未发布 | 拒绝本批事务；队列不得丢事件 |
| Snapshot write | 运行状态正常 | 标记 snapshot failed，旧快照保留 |
| Restore validation/migration | Staging World | 丢弃 Staging；不激活、不污染运行 World |
| Core invariant | 可能数据不可信 | Fault World、诊断快照、禁止 Tick |
