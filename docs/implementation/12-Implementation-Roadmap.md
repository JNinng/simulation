# 12 · 工程实施路线图

## 1. 排序原则

先冻结项目依赖和低层契约，再构建最小可推进 World；其次验证可复现执行/事务/规则；再做恢复和领域功能；最后接入 Mod、跨域案例、长时间压力测试。阶段按验收 Gate 关闭，不因后续内容急迫而跳过基础契约。

## 2. 阶段计划

| 阶段 | 目标 | 主要任务 | 可运行状态 | Gate |
|---|---|---|---|---|
| S0 工程基础 | Solution、项目边界、质量门禁 | BOOT-001, BOOT-002 | 空 Solution 可 restore/build/test，依赖 DAG 可检查 | AC-001 |
| S1 身份和存储 | World/Registry、ID、最小 Entity Store、Command Port | CORE-001, CORE-002, DEF-001, STORE-001, CORE-003, PERSIST-001 | 可创建 World/Entity、提交简单命令和建立 Snapshot DTO schema | AC-002 |
| S2 执行基础 | Tick/Time/Timer/Scheduler/Event/RNG/Coordinator | CORE-004, TIME-001/002, SCHED-001/002, CORE-005/006, DIAG-001 | headless World 可确定性推进，命令事件顺序可验证 | AC-003 |
| S3 Rule/Attribute | 属性定义/计算、规则 AST/编译/触发/目标/动作 | ATTR-001/002, RULE-001..005 | 事件触发 Rule，生成事务化领域命令，属性来源可解释 | AC-004 |
| S4 事务和恢复 | 领域交易、完整快照/恢复/迁移 | ECON-001/002, PERSIST-002/003/004, TEST-001 | reserve/commit/rollback；save/load 后继续运行结果一致 | AC-005 |
| S5 世界基础领域 | Relation、Spatial、Field、Calendar、Weather | REL-001, SPAT-001, FIELD-001, CAL-001 | 关系/空间/场/日历具备公开 API 和存档实现 | AC-006 |
| S6 Gameplay 域 | Combat、Effect、Skill、Projectile、Economy、Agriculture、Organization | COMBAT-001, EFFECT-001, SKILL-001, PROJ-001, AGRI-001/002, ORG-001 | 至少一个典型领域闭环可无头运行 | AC-007 |
| S7 Mod 扩展 | Manifest/依赖/安全点/DSL | MOD-001/002/003 | L0/L1 Mod 可注册、执行、禁用、卸载并保存未知数据 | AC-008 |
| S8 Host 和跨域 | 无头宿主和火焰→肥力→作物端到端 | HOST-001, INTEG-001 | CLI 无头样例可运行并 round-trip 恢复 | AC-009 |
| S9 性能和发布质量 | 压测/Soak/故障注入/性能预算 | BENCH-001 + 全部 gate | P0 基准可复现；P1/P2 差距与瓶颈有报告 | AC-010 |

## 3. 分阶段约束

- S1 可用最小 SoA Entity Store；不允许先绑定具体 ECS SDK 后泄漏其 API。
- S2 的事件、调度、命令排序必须先稳定，之后领域开发不得自行实现第二套消息总线或 Tick loop。
- S3 的 Rule Compiler 先支持最小强类型节点集合；不要求首版实现完整可视化编辑器或任意脚本。
- S4 必须早于大量 Gameplay 内容，因为领域 DTO 不应最后补造；每个新 Domain 加入时同时提供 SnapshotParticipant。
- S5 Spatial/Field 是农业/天气/弹体的依赖，应先有基础接口；可用简单网格后端作为第一实现。
- S6 领域按任务可并行，但任何跨域行为放 Integration Assembly。
- S7 首版先支持 L0/L1。未完成沙箱验证不开放 L2。
- S8 的 E2E 场景不得写入 Core 专用逻辑；其命令/事件/规则/Field 都应使用已冻结 API。
- S9 性能优化不能改变排序、确定性或事务协议；优化后重跑 determinism suite。

## 4. 临时实现与替换点

| 临时实现 | 允许用途 | 替换时机 | 替换要求 |
|---|---|---|---|
| `Gsr.Storage.Soa` 简单 sparse-set/SoA | S1/S2 可构建和验证 | ECS PoC 证实其他后端更优后 | 保留 IEntityStore/API，跑 Store Contract Suite |
| JSON SourceGen Codec | 最初存档和 fixture | 基准显示文件体积/速度不达标 | 换 codec 不改 Schema DTO/迁移契约 |
| 单级 PriorityQueue Timer | 小规模原型 | Timer benchmark 明确成为瓶颈 | 保留 ITimerService/TimerRecord 语义，内部换层级时间轮 |
| 简单 Grid Spatial Query | 垂直切片 | 真实地图需要多分辨率/索引时 | 保持 ISpatialQueryService 契约，比较 query semantics |
| 单线程 ProcessorExecutor | 首先验证逻辑正确性 | S2 逻辑契约通过后 | 同样输入多 worker output hash 一致 |
| 最小 AST interpreter | 先验证 Rule 语义 | 热路径 profiling 证实解释器成本高 | 编译成 bytecode/plan 需保留相同 AST semantics 和 budget |

这些临时实现不得改变公共 API 或存档格式。

## 5. 阶段退出流程

每阶段完成任务→CI 全绿→架构负责人审核变更范围→运行阶段验收场景→记录性能与风险→更新 Traceability Matrix 状态。阶段不通过时只修复其 Gate 关联任务；不要提前启动依赖它的下游领域任务。
