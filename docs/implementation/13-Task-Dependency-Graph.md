# 13 · 原子任务依赖图

总计 **46 个原子任务**。任务文件在 `Tasks/<TASK-ID>.md`；每个任务必须单独开 PR 或形成隔离 commit，核心接口文件共享写入应串行完成。

## 1. 依赖图（Mermaid）

```mermaid
flowchart TD
 BOOT1[BOOT-001] --> BOOT2[BOOT-002]
 BOOT1 --> CORE1[CORE-001]
 BOOT1 --> DEF1[DEF-001]
 CORE1 --> DEF1
 CORE1 --> CORE2[CORE-002]
 CORE1 --> STORE1[STORE-001]
 CORE2 --> STORE1
 CORE1 --> CMD[CORE-003]
 CORE2 --> CMD
 CORE1 --> EVT[CORE-004]
 CMD --> EVT
 CORE1 --> TIME1[TIME-001]
 TIME1 --> TIME2[TIME-002]
 EVT --> TIME2
 BOOT1 --> SCH1[SCHED-001]
 CORE1 --> SCH1
 SCH1 --> SCH2[SCHED-002]
 CMD --> SCH2
 CORE1 --> RNG[CORE-005]
 CORE2 --> RUNNER[CORE-006]
 STORE1 --> RUNNER
 CMD --> RUNNER
 EVT --> RUNNER
 TIME1 --> RUNNER
 TIME2 --> RUNNER
 SCH1 --> RUNNER
 SCH2 --> RUNNER
 RNG --> RUNNER
 CORE1 --> P1[PERSIST-001]
 CORE1 --> ATTR1[ATTR-001]
 ATTR1 --> ATTR2[ATTR-002]
 CORE2 --> ATTR2
 CORE1 --> RULE1[RULE-001]
 RULE1 --> RULE2[RULE-002]
 ATTR1 --> RULE2
 RULE2 --> RULE3[RULE-003]
 EVT --> RULE3
 TIME2 --> RULE3
 RULE2 --> RULE4[RULE-004]
 CORE2 --> RULE4
 RULE3 --> RULE5[RULE-005]
 CMD --> RULE5
 RULE4 --> RULE5
 ATTR2 --> RULE5
 SCH2 --> RULE5
 P1 --> P2[PERSIST-002]
 P1 --> ECON2
 RUNNER --> P2
 P2 --> P3[PERSIST-003]
 CORE2 --> P3
 STORE1 --> P3
 TIME2 --> P3
 RNG --> P3
 P3 --> P4[PERSIST-004]
 CORE2 --> REL[REL-001]
 CMD --> REL
 CORE2 --> SPAT[SPAT-001]
 STORE1 --> FIELD[FIELD-001]
 RUNNER --> COMBAT[COMBAT-001]
 ATTR2 --> COMBAT
 REL --> COMBAT
 SPAT --> COMBAT
 ATTR2 --> EFFECT[EFFECT-001]
 TIME2 --> EFFECT
 EVT --> EFFECT
 COMBAT --> SKILL[SKILL-001]
 EFFECT --> SKILL
 ECON1[ECON-001] --> SKILL
 STORE1 --> PROJ[PROJ-001]
 SPAT --> PROJ
 COMBAT --> PROJ
 TIME2 --> PROJ
 RNG --> PROJ
 CMD --> ECON1
 CORE2 --> ECON1
 ECON1 --> ECON2[ECON-002]
 CMD --> ECON2
 EVT --> ECON2
 TIME1 --> CAL[CAL-001]
 TIME2 --> CAL
 EVT --> CAL
 FIELD --> AGRI1[AGRI-001]
 CORE2 --> AGRI1
 CMD --> AGRI1
 SPAT --> AGRI1
 AGRI1 --> AGRI2[AGRI-002]
 ATTR1 --> AGRI2
 RNG --> AGRI2
 ATTR1 --> AGRI2
 REL --> ORG[ORG-001]
 ATTR2 --> ORG
 RULE5 --> ORG
 BOOT1 --> MOD1[MOD-001]
 CORE1 --> MOD1
 MOD1 --> MOD2[MOD-002]
 RULE3 --> MOD2
 RUNNER --> MOD2
 MOD2 --> MOD3[MOD-003]
 RULE2 --> MOD3
 RULE5 --> MOD3
 EVT --> DIAG[DIAG-001]
 SCH1 --> DIAG
 RUNNER --> DIAG
 RNG --> TEST[TEST-001]
 SCH2 --> TEST
 P3 --> TEST
 RUNNER --> TEST
 RUNNER --> HOST[HOST-001]
 P2 --> HOST
 DIAG --> HOST
 COMBAT --> E2E[INTEG-001]
 AGRI2 --> E2E
 RULE5 --> E2E
 CAL --> E2E
 MOD3 --> E2E
 TEST --> BENCH[BENCH-001]
 E2E --> BENCH
 DIAG --> BENCH
```

## 2. 任务依赖清单

| 任务 | 严格前置任务 | 并行/注意 |
|---|---|---|
| BOOT-001 | — | 全仓共享配置 owner；最先完成 |
| BOOT-002 | BOOT-001 | CI/格式可与 CORE-001 并行，不改运行时源码 |
| CORE-001 | BOOT-001 | 身份契约审核；其他任务依赖它 |
| DEF-001 | BOOT-001, CORE-001 | Definition 目录；Mod/Rule/Domain 共用，只由此任务 owner 修改 |
| CORE-002 | CORE-001 | 对象目录 API owner |
| STORE-001 | CORE-001, CORE-002 | 存储项目单独 owner |
| CORE-003 | CORE-001, CORE-002 | 命令契约冻结后可与 TIME-001/ATTR-001 并行 |
| CORE-004 | CORE-001, CORE-003 | 事件队列与 Handler 合约 |
| TIME-001 | CORE-001 | 可与命令实现并行 |
| TIME-002 | TIME-001, CORE-004 | Timer payload 与 event contract 联合审核 |
| SCHED-001 | BOOT-001, CORE-001 | DAG builder 单独 owner |
| SCHED-002 | SCHED-001, CORE-003 | Commit coordinator shared contract 审核 |
| CORE-005 | CORE-001 | RNG vectors 固定后可并行 |
| CORE-006 | CORE-002, STORE-001, CORE-003, CORE-004, TIME-001, TIME-002, SCHED-001, SCHED-002, CORE-005 | 核心集成 gate；串行审核 |
| ATTR-001 | CORE-001 | 可与 Rule-001 并行 |
| ATTR-002 | ATTR-001, CORE-002 | 属性存储/解释实现 |
| RULE-001 | CORE-001 | 规则 DTO/AST 契约 owner |
| RULE-002 | RULE-001, ATTR-001 | Compiler 可并行 ATTR-002，但共享 AST 只读 |
| RULE-003 | RULE-002, CORE-004, TIME-002 | Trigger indexes |
| RULE-004 | RULE-002, CORE-002 | Resolver 可与 RULE-003 并行 |
| RULE-005 | RULE-003, RULE-004, CORE-003, SCHED-002, ATTR-002 | Action batch 集成；架构审核 |
| PERSIST-001 | CORE-001 | Snapshot contracts |
| PERSIST-002 | PERSIST-001, CORE-006 | Capture 需稳定 SnapshotBarrier |
| PERSIST-003 | PERSIST-002, CORE-002, STORE-001, TIME-002, CORE-005 | Restore staging 串行；架构审核 |
| PERSIST-004 | PERSIST-003 | Migration/opaque compatibility |
| REL-001 | CORE-002, CORE-003 | 可与 Spatial/Fields 并行 |
| SPAT-001 | CORE-002 | 空间查询后端，可与 REL 并行 |
| FIELD-001 | STORE-001 | Chunk store 与农业无交叉写源 |
| COMBAT-001 | CORE-006, ATTR-002, REL-001, SPAT-001 | 伤害管线固定阶段 |
| EFFECT-001 | ATTR-002, TIME-002, CORE-004 | 可与 Combat 同时开发，集成时串行 |
| SKILL-001 | COMBAT-001, EFFECT-001, ECON-001 | 状态机，不修改 Combat pipeline |
| PROJ-001 | STORE-001, SPAT-001, COMBAT-001, TIME-002, CORE-005 | Projectile Domain 独立 |
| ECON-001 | CORE-003, CORE-002 | Aggregate/reservation |
| ECON-002 | ECON-001, CORE-003, CORE-004, PERSIST-001 | Saga ledger |
| CAL-001 | TIME-001, TIME-002, CORE-004 | 日历与天气可分内部子任务但不新增 API |
| AGRI-001 | FIELD-001, CORE-002, CORE-003, SPAT-001 | Plot Aggregate + Soil field |
| AGRI-002 | AGRI-001, ATTR-001, CORE-005 | 作物品质计算；通过 ProcessCropSeasonCommand 保持无 CalendarWeather 项目引用 |
| ORG-001 | REL-001, ATTR-002, RULE-005 | 组织和成长 |
| MOD-001 | BOOT-001, CORE-001 | Manifest resolver |
| MOD-002 | MOD-001, RULE-003, CORE-006 | 安全点管理；审核卸载流程 |
| MOD-003 | MOD-002, RULE-002, RULE-005 | L1 DSL action binding |
| DIAG-001 | CORE-004, SCHED-001, CORE-006 | 只读 Trace/Metrics |
| TEST-001 | CORE-005, SCHED-002, CORE-006, PERSIST-003 | determinism harness |
| HOST-001 | CORE-006, PERSIST-002, DIAG-001 | 最小无头 host |
| INTEG-001 | COMBAT-001, AGRI-002, RULE-005, CAL-001, MOD-003 | 端到端审核，不能改 Core |
| BENCH-001 | TEST-001, INTEG-001, DIAG-001 | 最后建完整基准矩阵 |

## 3. 并行工作波次

波次是粗分组：同一波次内可能存在前置关系（如 W3 的 RULE-003、EFFECT-001、CAL-001 依赖同波次的 CORE-004、TIME-002），不得整波并行；派发顺序以 §2 的严格前置任务清单为准。

- W0：BOOT-001 → BOOT-002；其余不得创建项目或更改 Directory.Build.props。
- W1：CORE-001；完成后并行 CORE-002、DEF-001、TIME-001、SCHED-001、CORE-005、ATTR-001、RULE-001、PERSIST-001、MOD-001。
- W2：STORE-001、CORE-003、REL-001、SPAT-001、FIELD-001、ATTR-002、RULE-002、ECON-001。
- W3：CORE-004、TIME-002、SCHED-002、RULE-003、RULE-004、EFFECT-001、CAL-001。
- W4：CORE-006 后串行集成；RULE-005/PERSIST-002/Combat 等按依赖可分支并行，但共享 Contracts 文件不得并行修改。
- W5：Persistence restore、Mod lifecycle、领域组合、Host、E2E。
- W6：Determinism + Benchmarks + Soak。

**共享文件串行规则**：`Gsr.Abstractions` 公共 types、`05-Core-Contracts.md`、interfaces index、中央 DI/World composition、Schema registry、`Directory.*` 只能有一个任务 owner。跨任务改动必须提出单独契约 PR，不得借当前任务顺手修改。
