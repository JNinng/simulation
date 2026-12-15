# CORE-003 · 实现强类型 Command Contract 与 Handler Registry

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

确立一切权威状态变更的命令入口。

## 2. 前置依赖

CORE-001、CORE-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Runtime.Commands、Gsr.Abstractions。

允许创建/修改：创建 ICommand/CommandEnvelope/CommandContext/CommandResult/handler registry/ordering types。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Abstractions/Commands/ICommand.cs`
- `src/Gsr.Abstractions/Commands/CommandOrderKey.cs`
- `src/Gsr.Abstractions/Commands/ICommandProposalSink.cs`

- `src/Gsr.Runtime/Commands/CommandEnvelope.cs`
- `src/Gsr.Runtime/Commands/CommandHandlerRegistry.cs`
- `src/Gsr.Runtime/Commands/CommitCoordinator.cs`
- `tests/Gsr.Runtime.UnitTests/Commands/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止实现事件分发和 Tick loop；禁止事件直接写入状态；禁止 object/dynamic payload。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

命令必须有 CommandId、WorldId、TargetTick、IssuerId、IdempotencyKey、ExpectedVersion、Causality、SchemaId/Version；handler 注册唯一；验证 World/TargetTick/permission/expected version；确定 CommandOrderKey；幂等结果缓存有持久化抽象。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-MSG/ORDER；Interfaces/API-MESSAGING-TIME；ADR-003；R-012。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

未知命令 schema、重复 ID、迟到命令、过期版本、越权均返回 typed failure；handler 异常归 CoreFault 或 ModFault policy。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

排序 golden tests；幂等重复；WrongWorld；stale tick；ExpectedVersion Conflict；handler 注册冲突。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-CORE-004 和 CON-MSG/ORDER 一致；AC-003 基础子项。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Command Contracts、Registry、OrderKey comparer、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
