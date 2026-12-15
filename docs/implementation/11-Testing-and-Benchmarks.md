# 11 · 自动化测试、确定性验证和性能基准

## 1. 测试分层

| 层次 | 目标 | 项目 | Gate |
|---|---|---|---|
| Build/Format | 所有项目构建、格式和 nullable | 全 Solution | 每次提交 |
| Unit | 单类型/算法边界 | 各 `*.UnitTests` | 每个 PR |
| Contract | 公共接口/排序/序列化/依赖契约固定 | ContractTests | 每个 PR |
| Integration | 模块组合和提交事务 | IntegrationTests | 每个 PR |
| Determinism | 相同输入重复运行、并行度变化、save/load continuation | DeterminismTests | 每个 PR + nightly |
| Persistence Compatibility | 每个历史 Schema fixture 和 opaque payload | PersistenceCompatibilityTests | 每个 PR |
| Chaos/Soak | 事务失败、IO 错误、长局和资源泄漏 | nightly/manual release |
| Benchmark | P0/P1/P2 真实组合负载 | Gsr.Benchmarks.* | 每个 release candidate |

## 2. 基础验证命令

首版仓库建立后 CI 至少执行：

```bash
dotnet restore Gsr.sln
dotnet build Gsr.sln -c Release --no-restore
dotnet test Gsr.sln -c Release --no-build --logger "trx;LogFileName=test-results.trx"
dotnet format Gsr.sln --verify-no-changes
```

依赖检查、API Snapshot 检查、Schema fixture 检查作为独立 CI job；不允许在测试失败时自动删除或 Skip 测试。

## 3. 核心机制必须覆盖的测试

| ID | 机制 | 必测案例 |
|---|---|---|
| TEST-DEF-001 | Definition Catalog | 同 Id/Version 不同 Hash 冲突；active resolve；ordinal enumerate；Retire 被 live refs 阻止；content set rebuild |
| TEST-CORE-001 | 身份和生命周期 | 双 World 同 StableId 不混淆；generation stale；destroy 后不可解析；Epoch reset |
| TEST-SCHED-001 | Tick/阶段 | 阶段 ordinal 固定；CompletedTick 只在 TickComplete 增加；失败不误增 |
| TEST-SCHED-002 | DAG | Read/Read 并行；Write 冲突串行；显式环报告；随机 worker completion 不改变 command order |
| TEST-EVT-001 | Event | OrderKey 稳定；回调不能同步递归；因果最多 8 轮；关键队列满时提交失败无事件丢失 |
| TEST-RULE-001 | Rule | AST type mismatch/unknown action/recursive definition reject；trigger index 仅唤醒候选；target sort stable；typed TriggerPayloadField Schema/Version/Field/ValueType 检查；未知字段和不可查询字段拒绝 |
| TEST-RULE-002 | Rule Budget | max target/command/depth 超限回滚整个 ActionBatch；规则 Faulted 无部分资源 |
| TEST-ATTR-001 | Attribute | 各阶段计算；加载顺序无关；Override/Clamp 冲突；依赖环拒绝；Explain 来源一致 |
| TEST-TX-001 | Transaction | reserve/release/commit 幂等；并发 expected version conflict；commit step fail reverse undo；undo fail World Faulted |
| TEST-RNG-001 | RNG | 已知向量；相同 seed/state continuation；不同 owner/stream 隔离；restore 后精确续序列 |
| TEST-LIFE-001 | Effect | 移除幂等；modifier/timer/subscription 无 orphan；owner 销毁的 policy |
| TEST-PERSIST-001 | Snapshot | save/load/save logic-equivalent；tick continuation；corrupt checksum；missing required ref；unknown optional round trip |
| TEST-MOD-001 | Mod | manifest DAG/order/capability deny；安全点卸载；坏 Mod 不破坏 Core/其他 Mod |
| TEST-TIMER-001 | Timer | due order、CatchUp/Skip/Coalesce、pause/resume、owner missing、restore continuation |
| E2E-FIRE-001 | 跨领域 | fire DamageResolved（按 DamageComponent 发事件）→typed TriggerPayloadField（damage.type / amount-applied）→Rule→Spatial→Soil Amendment→Threshold Event→SeasonStarted→Crop Quality；保存恢复等价 |
| BENCH-E2E-001 | 端到端基准 | 同一场景扩大目标/事件/定时器/地块规模并采集 P95/GC/内存 |

## 4. Determinism Test Harness

Harness 每次运行固定：Runtime version、ContentSetHash、Mod versions/hashes、World Seed、Initial Snapshot、ExternalCommand stream、DeterminismProfile、Processor config。测试用例输出：

- 每 Tick state hash（按 schema + StableId 稳定序列化）。
- Command/Event IDs 与 OrderKey 序列。
- RNG stream states/draw counts。
- Rule/Processor trace 的逻辑序列（不含 wall time）。
- Snapshot checkpoint hashes。

同样输入运行多次，比较每 Tick hash。再使用 1/2/4/8 Worker 配置运行，逻辑结果必须一致；允许性能和非权威 trace 时间字段不同。Save at Tick k → Load → Continue N Tick，应与 uninterrupted N Tick 一致。

## 5. 故障注入

至少支持注入：Domain Prepare 失败、Commit 第 N 步失败、Undo 失败、Event Queue 达硬上限、Worker 抛异常、Snapshot 中途断流/写入失败、Chunk Checksum 错、Migration 缺失、Mod unload 中途失败、对象引用丢失、ExternalCommand 迟到/重复。断言权威状态符合提交协议，World 状态符合错误级别。

## 6. 性能目标与 P0/P1/P2

性能目标来自原架构稿，属于目标配置，不是已测量结果。必须在记录硬件/OS/.NET build/runtime/GC/线程数/seed/数据分布时复测。

| 配置 | 规模 | 频率 | 预算 |
|---|---|---|---|
| P0 Prototype | 100k Entities，20k 高频活跃实体；代表性规则/事件/字段 | 60 Hz | Tick P95 <16.7 ms；P99 同时报告 |
| P1 Production candidate | 100k Entities；50k Rule Instances；100k Effect/Modifier；300k Timers；10–30k events/s；200–500k relation edges | 20 Hz | Tick P95 <50 ms，P99 <75 ms |
| P2 High scale | 500k Entities；50k 高频活跃；100–250k Rule Instances；500k Effect/Modifier；1M Timers；1M+ edges；峰值 50–100k events/s | 5–10 Hz | Tick P95 <100 ms；P99、最大值、队列延迟另报 |

## 7. 基准场景

1. `BENCH-ENTITY-001`：多组件查询、生命周期结构变化、SoA batch update。
2. `BENCH-RULE-001`：不同触发分布（少数高扇出/多数低扇出）、条件依赖命中/不命中、TargetResolver。
3. `BENCH-EVENT-001`：事件入队/索引路由/因果轮次/硬背压。
4. `BENCH-TIMER-001`：短/远期 Timer 混合、同桶集中到期、CatchUp/Coalesce。
5. `BENCH-ATTR-001`：Modifier 数量、Derived DAG 深度/扇出、Explain on/off。
6. `BENCH-REL-001`：边规模、度分布、增加/删除、双索引检查。
7. `BENCH-FIELD-001`：Chunk 更新、邻接读、稀疏/稠密、压缩和 Snapshot。
8. `BENCH-PERSIST-001`：存档 DTO 生成、编码、写入/恢复时间、大小、分配。
9. `BENCH-E2E-001`：火焰→肥力→下一季作物的完整事件/规则/空间/命令/事务链。
10. `BENCH-LONGRUN-001`：至少 1M Tick 或等效长时运行，检查 retained memory、GC pause、队列滞留、Timer/OwnedResource orphan。

## 8. 必须采集的指标

Tick P50/P95/P99/max、各阶段耗时、Processor 耗时/激活率、事件入队/出队/滞后/背压、Timer 到期量、Rule wakeup 与 condition miss、TargetCount、Command commit/reject/conflict、交易 reservation age、field chunk dirty ratio、Snapshot size/write/restore latency、Allocation bytes/Tick、Gen0/1/2、LOH、retained object count、内存增长斜率、Worker utilization。禁止只测 ECS 遍历代替整套模拟。

## 9. 性能回归门槛

- P0 为每日构建可执行 smoke benchmark；P1 nightly；P2 release/manual。
- 与 baseline 比较中位数和 P95；超出 10%（或项目批准阈值）需出 trace 和原因，不可仅更新 baseline 掩盖退化。
- 每个 benchmark 固定随机种子和数据集 hash；生成机器可读 JSON 报告。
- 优化前先定位 profile；不允许为了单一 benchmark 破坏确定性/所有权契约。
