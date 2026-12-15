# 15 · 阶段验收与发布标准

验收标准编号是任务、测试和 Traceability Matrix 的稳定追踪点。

| AC | 阶段/标准 | 可验证条件 | 证据 |
|---|---|---|---|
| AC-001 | 工程基础 | Restore/Release Build/Unit Test/Format 全通过；依赖图无环；项目引用方向守规 | CI logs + dependency report |
| AC-002 | 身份与存储 | 双 World 隔离；StableId/RuntimeHandle 规则正确；Definition Catalog 可按版本/hash 重建与解析；Entity create/destroy/structural changes 只在屏障提交 | Contract + Store tests |
| AC-003 | 执行内核 | 同输入重复运行命令/事件序列相同；阶段顺序固定；调度冲突确定性；事件因果上限生效 | Determinism smoke + scheduler/event tests |
| AC-004 | Rule/Attribute | AST 编译有类型/依赖/预算校验；触发索引驱动；ActionBatch 原子；属性计算和 Explain 符合六阶段 | Rule/Attribute contract suite |
| AC-005 | 事务/恢复 | Reservation/Commit/Release/Undo 正确；save/load/continue 等价；损坏/未知必需 schema 失败安全 | Transaction suite + persistence compatibility |
| AC-006 | World services | Relation/Spatial/Field/Calendar API 统一，索引可重建，snapshot participant 覆盖权威数据 | Domain unit/integration tests |
| AC-007 | Gameplay domains | Combat/Effect/Skill/Projectile/Economy/Agriculture/Organization 各自有命令/事件/状态机/Snapshot DTO，并可 headless 测试 | Domain contract/integration suite |
| AC-008 | Mod | Manifest DAG、权限、L0/L1 编译、safe-point activation/unload、未知数据保留 | Mod contract/chaos tests |
| AC-009 | 无头 E2E | Headless Sample 启动，跨领域案例产生预期农田肥力/作物品质并恢复一致 | E2E-FIRE-001 + sample output |
| AC-010 | 性能/稳定性 | P0 基准通过；P1/P2 有复现实测报告；long-run 无未解释内存增长/孤儿资源 | Benchmark JSON + soak report |

## 1. 每个任务通用完成门

- 指定项目可以构建，相关测试通过；整个依赖范围未退化。
- API 与指定接口文档一致；无未经批准的公开 API 变化。
- 所有错误/边界处理存在自动化测试。
- 不存在未使用 public type、TODO/FIXME 占位、NotImplementedException 假实现或空方法（明确未来扩展隔离点除外，且不得暴露为已完成能力）。
- 任务交付报告符合 `14-AI-Coding-Protocol.md`。

## 2. 发布 Gate

**Alpha Gate**：AC-001—AC-005 通过；可以无头创建 World、推进 Tick、触发 Rule、事务化写入、存档和恢复。

**Beta Gate**：AC-006—AC-009 通过；至少一组 Domain/Mod/Integration 能端到端完成，且无领域项目循环依赖。

**Release Candidate Gate**：AC-010 P0 通过；所有 P1/P2 差异、OPEN ADR、故障注入与兼容限制写入发行说明；无 P0/P1 未知数据损坏或确定性错误。

## 3. 不能用作验收的替代条件

- “代码看起来完整”不能代替 build/test。
- 单个 ECS 遍历性能不能代替端到端性能。
- Save 成功不能代替 Restore + Continue 等价。
- 单机一次运行成功不能代替重复运行/不同 worker 数一致。
- Mod 能加载不能代替权限拒绝、卸载清理和未知数据保留。
- 单独模块测试通过不能代替火焰→肥力→作物跨域 E2E。
