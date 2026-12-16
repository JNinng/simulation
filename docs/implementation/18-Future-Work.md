# 18 · 后续规划

本文档记录 1.0 交付之后尚未完成的工作：需要先做决策的语义变更、范围明确但尚未实施的生产化补强，以及仅在条件成立时启动的事项。实施状态见 `16-Traceability-Matrix.md`，已定版决策见 `02-Engineering-Decisions.md`，使用者可见的变更与已知限制见仓库根 `CHANGELOG.md`。

## 1. 使用方式

- 基线为 1.0.0（2026-12-16）：46 个任务全部实施，AC-001–AC-010 与 Alpha/Beta/RC Gate 已关闭，26 个测试程序集共 5,863 项测试通过。
- 每项记录现状、目标与验收、前置决策。**需决策**表示事项会改变命令、幂等或排序语义，必须由项目负责人定案并另立 ADR 之后才能派发任务，编码任务不得自行实施。
- 建议顺序：先 2.3.1 再 2.3.2；第 3 节各项可独立立项、互不依赖；第 4 节按触发条件启动。
- 事项完成后更新本文与 `16-Traceability-Matrix.md` 的实施状态表，使用者可见的变更写入 `CHANGELOG.md`。

## 2. P2 Rule 性能预算

### 2.1 现状

`BENCH-RULE-001` 的负载是热触发桶、命中/未命中混合与预算回滚探针。每个测量 tick 的规模与结果如下，报告见 `benchmarks/reports/`：

| 档位 | 规则实例 | 每 tick 唤醒 | 每 tick 命中并提交 | Rule P95 | 预算 | 结果 |
|---|---:|---:|---:|---:|---|---|
| P0 | 1,000 | 约 680 | 约 370 | 5.296 ms | P95 < 16.7 ms | 达标 |
| P1 | 50,000 | 约 31,400 | 约 16,400 | 36.199 ms | P95 < 50 ms，P99 < 75 ms | 达标 |
| P2 | 150,000 | 约 188,600 | 约 98,100 | 240.386 ms | P95 < 100 ms | 未达标 |

- P0/P1/P2 的其余场景（Entity、Event、Timer、Relation、Attribute、Persistence、Field、E2E）均达标，P2 仅 Rule 未达标。
- 提交路径优化保持提交顺序、拒绝原因、幂等与结果语义不变。同机同条件对照下，Rule P95 在 P1 由 53.931 ms 降至 36.199 ms，在 P2 由 341.562 ms 降至 240.386 ms；每 tick 分配下降 31%（P1 47.4 MB→32.7 MB，P2 285.0 MB→197.1 MB）。

### 2.2 未达标原因

剩余成本由两个结构性因素决定，都不属于保持语义不变的局部优化：

1. **幂等缓存永不淘汰**。`CommitCoordinator` 默认的 `InMemoryCommandIdempotencyCache` 把每个已接受命令的结果同时记入 `CommandId` 与 `IdempotencyKey` 两张字典且不移除，World 存活期间持续增长，幂等查询与 GC 扫描成本随之上升。对照实验换用不保留结果的缓存后，P1 Rule 每 tick 约少 10 ms（29%），P2 约 58 ms（25%）。
2. **每 hit 一次提交**。`IRuleEvaluator.Evaluate` 以单个实例为单位，`RuleActionBatchCommitter.Commit` 为每个命中的实例新建 `IntentBuffer` 并调用一次 `CommitCoordinator.Commit`。每次命中都要完整经过规划动作、构建并校验 ActionBatch、信封校验、处理器解析、幂等查询、版本检查、分发、记录结果和写回实例版本。

P2 规模下的量化：

| 指标 | 数值 |
|---|---|
| 预算折算 | 100 ms ÷ 约 18.9 万次唤醒 ≈ 0.53 µs/唤醒；当前 P50 230.129 ms ≈ 1.2 µs/唤醒 |
| 唤醒阶段（`trigger_index_wakeup`） | 约 13 ms/tick |
| 求值与提交阶段（`evaluate_condition_actions`） | 约 214 ms/tick（P50），约 2.2 µs/命中 |
| 其中幂等缓存代价 | 约 58 ms/tick（25%） |
| 分配与 GC | 约 197 MB/tick（约 2 KB/命中），GC 停顿约 65 ms/tick，堆占用每 tick 增长约 24 MB |
| 达标要求 | 求值与提交阶段不超过约 87 ms（100 ms 减去唤醒阶段），即降低约 59%；消除幂等缓存代价后仍需降低约 44% |

提交路径优化已经去除了中间集合与重复解析，求值与提交阶段剩余的工作量是上述每个命令必须完成的语义步骤及其结果对象。再降低约一半无法靠去除个别分配或锁竞争获得，只能通过减少“每次命中都完整提交一次”的次数，即把每次提交的固定工作量改为按 signal 摊销。继续做常数级优化收益有限，P2 Rule 达标需要落实 2.3 的两项语义变更。

### 2.3 事项

#### 2.3.1 有界幂等保留（需决策）

- **现状**：见 2.2 第 1 项。`ICommandIdempotencyCache` 已可替换，但默认实现没有上限；幂等记录不随快照保存，恢复后的 World 从空缓存开始。
- **目标**：已接受命令的结果只在有界范围内保留，使幂等查询成本与堆占用不随 World 生命周期增长。
- **待决策**：
  - 保留策略：按 tick 窗口、按容量（提交顺序先出），或只保留失败与未决结果。推荐 tick 窗口，它与逻辑时间一致、确定性且可按序淘汰。
  - 超出保留范围后重复命令的语义：作为新命令重新执行（语义简单，但晚到的重复投递会产生二次副作用），或拒绝（避免二次副作用，但依赖重复投递落在窗口内的假设）。
  - 是否需要跨保存/恢复的幂等保证；需要时随 CommandJournal/InputLog 扩展口（ADR-014）一并设计。
- **验收**：P1/P2 Rule 基准在数据集、负载与预算不变的前提下接近对照实验水平；高命令量长局的堆占用不随 tick 线性增长；确定性、故障注入与持久化兼容套件通过。

#### 2.3.2 按 signal 合并规则提交（需决策）

- **现状**：见 2.2 第 2 项。调用方对同一 signal 的每个候选实例依次调用 `IRuleEvaluator.Evaluate`，每次调用内完成“求值→提交→写回实例版本”，因此后一个实例求值时能看到前一个实例命令提交后的状态。
- **目标**：同一 signal 唤醒的实例合并为一次 `CommitCoordinator.Commit`（该接口已支持合并多个 `IntentBuffer` 并按 `CommandOrderKey` 排序），把每次提交的固定工作量按 signal 摊销。这是 P2 Rule 达到 100 ms 预算的必要条件。
- **语义影响**：合并后同一 signal 内的实例基于同一前置状态求值。条件或目标依赖同批其他实例输出的规则，结果会与现状不同；同一实例在一个批次内被多次唤醒时，后续批次会因 `ExpectedInstanceVersion` 冲突被拒绝，而不是基于更新后的状态重新求值；预算拒绝与派生资源账本的先后关系也随提交点后移而变化。
- **前置**：另立 ADR 明确求值与提交的次序、批内排序、版本冲突处理和 ActionBatch 原子性；在 `Gsr.Rules.Abstractions` 增加按批求值的契约并同步 `05-Core-Contracts.md`、`06-Core-Interfaces.md`、`07-Core-Mechanisms.md`；调用方（sample 与基准驱动循环）改用按批求值。
- **验收**：P2 Rule P95 < 100 ms；确定性套件 1/2/4/8 worker 输出一致；跨季 Save-Load 续跑结果不变；E2E-FIRE-001 的 golden 值不变，或随 ADR 有意更新。

## 3. 生产化补强

以下事项范围明确、不改变既有契约，可直接立项为任务。

| 事项 | 现状 | 目标 |
|---|---|---|
| 领域快照接入 Host 组合根 | HOST-001 的快照只覆盖核心世界状态（TimeDomain、RNG、Timer、EventQueue、Tick、Seed、Identity）；领域聚合与 Field、Relation、Crop、Combat、Rule 等状态经各自的契约或适配器桥接，未全部接入 Host 组合根 | 补齐各领域 `SnapshotParticipant` 的 Capture/Restore 编排，提供完整的 World save/load/restore E2E |
| 领域命令处理器与 Timer→Event 映射接入 Host 组合根 | 当前为可注入端口或示例级接入 | 在 Host 组合根完成注册与映射，Headless World 可运行完整的领域闭环 |
| 仓库根 README 与快速启动 | 仅有 `samples/Gsr.Sample.HeadlessWorld/README.md` 等局部说明 | 覆盖构建、运行 sample 与 CLI、存档目录、退出码和基准运行方式 |

## 4. 条件触发事项

以下事项在条件成立时另立 ADR 与任务，当前不派发。

| 触发条件 | 事项 | 承接 |
|---|---|---|
| 目标引擎或平台确定 | 宿主 Adapter 与兼容 PoC，再决定是否多目标 TFM | ADR-016 |
| 需要跨平台位级一致 | 全矩阵实测后评估候选 B（CrossPlatformBitwise） | ADR-013 |
| 出现 L2 Mod 脚本需求 | 优先评估 Wasm/WASI 并通过安全审计 | ADR-012（当前仅 L0/L1） |
| 出现网络同步或回滚需求 | 网络协议 ADR 与 Integration | ADR-014（首版无网络同步） |
| Profiling 证明单逻辑提交者成为瓶颈 | 单进程多 Partition PoC（固定 partition id、跨区有序 mailbox、固定交换屏障、单一快照 generation） | ADR-018 |

ADR-008、ADR-010、ADR-011、ADR-017 中“变更需另立 ADR”的条件（数值语义、二进制 codec、第三方 ECS 后端、大地图空间量化）以 `02-Engineering-Decisions.md` 的状态表为准。
