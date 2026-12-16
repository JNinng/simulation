# GSR 工程实施规范

> 基于《通用 Gameplay Simulation Runtime（GSR）架构设计稿》v1.0（设计基准日 2026-12-15）形成。本文档集定义首版工程实现边界，不代表 GSR 代码已实现。

## 1. 目标与使用方式

本目录是可交给编码模型逐项执行的工程基线。模型必须同时遵守架构原稿、`05-Core-Contracts.md`、`06-Core-Interfaces.md` 和对应任务文件。**任务文件不能覆盖接口契约；接口契约不能覆盖原稿明确的不变量。** 冲突先停工并按 ADR 流程报告。

文档把信息分为：

- **A / 架构规定**：原稿已确定的原则；标为 `ARCH`。
- **B / 工程细化**：为可编码而固定的接口、字段、算法、时序与失败策略；标为 `ENG`。
- **C / 待决策**：受产品部署、兼容要求或基准数据影响，提供候选与推荐；标为 `OPEN`。不得由任务模型自行决定。

## 2. 阅读顺序

1. `01-Architecture-Review.md`：风险审查、覆盖范围和跨领域验证。
2. `02-Engineering-Decisions.md`：首版工程决策与待决项（ADR）。
3. `03-Project-Structure.md`、`04-Dependency-Graph.md`：程序集边界与依赖方向。
4. `05-Core-Contracts.md`、`06-Core-Interfaces.md`：不可变契约与公共 API。
5. `07-Core-Mechanisms.md`、`08-Data-and-Lifecycle.md`、`09-Save-and-Recovery.md`、`10-Mod-and-Extension.md`：核心行为规范。
6. `11-Testing-and-Benchmarks.md`、`15-Acceptance-Criteria.md`：测试和验收口径。
7. `12-Implementation-Roadmap.md`、`13-Task-Dependency-Graph.md`：实施顺序。
8. `14-AI-Coding-Protocol.md`：编码模型工作协议。
9. 执行 `Tasks/<TASK-ID>.md`；每个任务只允许改动其文件白名单。

## 3. 基线锁定

| 项目        | 首版基线                                                                                |
| ----------- | --------------------------------------------------------------------------------------- |
| Runtime     | .NET 10 LTS（SDK 10.0.405）、C# 14；启用 nullable、implicit usings、deterministic build |
| 运行模式    | headless first；CPU 为权威模拟；宿主适配可选                                            |
| 权威写入    | 每个 World 单一逻辑提交者；Worker 仅读快照并产出缓冲区                                  |
| 数据模型    | Entity / Aggregate / Relation / Field / Global / Definition / Runtime Instance 七域     |
| 身份        | `WorldId + ObjectKindId + StableId` 持久化引用；RuntimeHandle 不可存档                  |
| 时间        | 单调 Tick + 有理数 TimeDomain；墙钟与模拟时间隔离                                       |
| 事件        | 不可变事实；事件处理器只生成命令，不直接改状态                                          |
| 并发        | Processor DAG、Read/Write Set、确定性合并屏障                                           |
| Rule        | Definition / Instance 分离；Trigger 索引驱动；DSL AST 有类型与预算                      |
| Persistence | 显式 DTO、Schema ID/Version、双阶段引用恢复、迁移与未知数据保留                         |
| Mod         | L0 数据、L1 声明式规则优先；不可信代码不获得进程内任意 C# 权限                          |

## 4. 文件布局

- `Gameplay_Simulation_Runtime_Architecture.md`：本次输入的 GSR v1.0 原稿副本，确保实施包独立可读。
- `Interfaces/`：按稳定 API 编号拆分的契约源；`06-Core-Interfaces.md` 是索引。
- `Reference-Implementations/`：关键主流程的可编译级骨架。完整项目类型应按相同命名和命名空间落位。
- `Tasks/`：独立任务单。任务编号稳定，任务依赖见 DAG。
- `Diagrams/`：依赖、Tick、规则、恢复、事务、端到端 Mermaid 图。

## 5. 编码模型的硬规则

不能改变接口签名、项目引用方向、事件/命令语义、排序键、Tick 阶段、Schema 身份和序列化边界。不得将 `object` / `dynamic` 用作通用载荷。未知字段使用 `OpaqueRecord` 或类型化 envelope。新 NuGet 包须先获得批准。任务交付必须包含变更清单、实际运行的命令、测试日志摘要和未解决问题。

## 6. 文档状态与限制

本实施规范已给出首版接口、算法、任务与测试路线，但不是经过仓库编译的源码，也不代表性能数字已在目标硬件上达标。ECS 实现供应商、跨平台位级确定性、Mod 脚本后端、目标主机部署和网络回滚属于显式待决事项。性能目标是原稿提出的测试门槛候选，不是无条件保证。

## 7. 主索引

| 文档                                                 | 目的                                         |
| ---------------------------------------------------- | -------------------------------------------- |
| `01-Architecture-Review.md`                          | 38 项风险及补充决策                          |
| `02-Engineering-Decisions.md`                        | ADR 记录与开放决策                           |
| `03-Project-Structure.md` / `04-Dependency-Graph.md` | 项目结构和无环引用                           |
| `05-Core-Contracts.md` / `06-Core-Interfaces.md`     | 模块边界与核心 API                           |
| `07-Core-Mechanisms.md`                              | Tick、事件、规则、属性、事务、RNG、Scheduler |
| `08-Data-and-Lifecycle.md`                           | 身份、数据所有权、对象生命周期               |
| `09-Save-and-Recovery.md`                            | 编码、快照、迁移、恢复                       |
| `10-Mod-and-Extension.md`                            | Mod 信任级别和安全点                         |
| `11-Testing-and-Benchmarks.md`                       | 验证矩阵与负载基准                           |
| `12-Implementation-Roadmap.md`                       | 阶段实施和阶段出口                           |
| `13-Task-Dependency-Graph.md`                        | 任务依赖与并行分组                           |
| `14-AI-Coding-Protocol.md`                           | 编码模型执行规程                             |
| `15-Acceptance-Criteria.md`                          | 可机器检查的验收标准                         |
| `16-Traceability-Matrix.md`                          | 原稿需求到代码和测试的追踪                   |
| `17-Delivery-Report.md`                              | 本次文档交付范围、检查结果和未决事项         |
| `18-Future-Work.md`                                 | 1.0 之后的后续事项、待决策变更和条件触发规划   |


## 8. 调度协议

本节约束负责任务派发的调度会话；调度会话不实现业务代码，只派发 `Tasks/<TASK-ID>.md`。

1. 仓库前提：开始派发前确认仓库已完成 `git init`；每个任务单独 commit 或 PR，禁止多任务合并提交。
2. 任务选择：以 `13-Task-Dependency-Graph.md` 的严格前置任务清单做拓扑排序；全部前置任务"已验收"才可派发。任务状态以任务单头部"任务状态"字段为事实源：派发时置"执行中"，验收通过后置"已验收"，由调度会话维护。
3. 阶段推进：按 `12-Implementation-Roadmap.md` 阶段顺序推进；阶段收尾运行 `15-Acceptance-Criteria.md` 对应 Gate，未通过只修复其关联任务，不提前派发下游任务。
4. 并行约束：互不依赖的任务可并行派发；凡涉及共享资产（`Gsr.Abstractions` 公共类型、`05/06` 契约文档、`Interfaces/` 契约源、`Directory.*`、中央 DI/World composition、Schema registry）的任务同一时间只派发一个，遵循 `13` §3 共享文件串行规则。
5. 派发内容：给编码模型的指令至少包含 TASK-ID、任务文件路径、`00-README.md` 与 `14-AI-Coding-Protocol.md` 位置；完成报告按 `14` §7 模板回填。
6. 冲突处理：编码模型按 `14` §6 停工时不得绕过，由调度会话转 ADR 流程，解决后再恢复派发。

## 参考实现补充

`Reference-Implementations/08-Fire-to-Fertility-E2E.md` 将原架构要求的火焰伤害→土壤肥力→下一季作物品质案例细化为 typed event schema、Rule AST、预算、事务、幂等、阈值事件、SeasonStarted、Crop QualityCalculator 与恢复验证。
