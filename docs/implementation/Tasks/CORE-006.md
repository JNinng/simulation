# CORE-006 · 实现 Simulation Tick Coordinator 与 Headless Kernel

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

将时间、事件、DAG、Commit 和生命周期组成唯一 Tick 主流程。

## 2. 前置依赖

CORE-002、STORE-001、CORE-003、CORE-004、TIME-001、TIME-002、SCHED-001、SCHED-002、CORE-005。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Runtime、Gsr.Scheduling。

允许创建/修改：实现 SimulationRunner/World TickCoordinator/TickReadSnapshot/phase state/causal loop adapter。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Runtime/Simulation/SimulationRunner.cs`
- `src/Gsr.Runtime/Simulation/TickCoordinator.cs`
- `src/Gsr.Runtime/Simulation/TickPhase.cs`
- `tests/Gsr.Runtime.UnitTests/Simulation/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止领域逻辑塞入 Runner；禁止任意 async Tick；禁止修改接口排序/阶段定义。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 InputFreeze→TimeAdvance→TimerDelivery→DomainPreUpdate→DomainResolve→Commit→最多 8 CausalRounds→LifecycleMaintenance→InvariantCheck→TickComplete→SnapshotBarrier；Tick 不可重入；异常标记 World Faulted；CompletedTick 仅 TickComplete 推进；快照失败可诊断但不回退已提交状态。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-TIME/ORDER/SCHED/ERR；07 §1–3；Reference 01；R-013/R-017。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

任何 CoreInvariant 终止推进；输入业务拒绝不必整个 Tick 失败；未预期异常捕获到诊断且 World Faulted。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

阶段排序/重入/异常/时间域/事件因果/worker 并发/CompletedTick/快照 barrier。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-CORE-003 和 ADR-004 一致；headless fake domains 可连跑 100k Tick；AC-003。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

SimulationRunner、World TickCoordinator、phase tests、最小运行样例。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
