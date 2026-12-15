# ECON-002 · 实现跨 Aggregate 交易 Saga 与 Outbox

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

构建可恢复的长时交易工作流而非假设全局 ACID。

## 2. 前置依赖

ECON-001、CORE-003、CORE-004、PERSIST-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.Economy。

允许创建/修改：实现 TradeWorkflow/WorkflowStep/Outbox/Inbox dedupe/Saga compensation。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.Economy/Trade/TradeWorkflow.cs`
- `src/Gsr.Domains.Economy/Trade/SagaCoordinator.cs`
- `src/Gsr.Domains.Economy/Outbox/OutboxStore.cs`
- `tests/Gsr.Economy.UnitTests/Trade/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止回滚已完成外部副作用到内存旧快照；禁止多 Aggregate 无锁读写；禁止保存 delegate。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

每步骤稳定 ID、状态、IdempotencyKey、输入/输出 schema、补偿动作 ID；Prepare/Reserve/Commit/Compensate；Outbox 只在逻辑提交后处理；恢复时继续未完成步骤；至少一次投递幂等消费。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-TX/PERSIST；07 §6/§8；R-028。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

步骤失败按 Saga policy release/compensate/await retry；补偿失败标记 ManualIntervention；外部回执重复不重复提交。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

每步故障注入；重复回执；中途存档恢复；补偿账本一致；outbox resend。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-005/007；TEST-TX-001。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Saga engine/domain workflows/outbox dto/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
