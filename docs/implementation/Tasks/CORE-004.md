# CORE-004 · 实现事件 Envelope、队列与订阅分发

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

实现只发布已提交事实、且有确定顺序的事件设施。

## 2. 前置依赖

CORE-001、CORE-003。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Events。

允许创建/修改：创建 EventEnvelope/EventQueue/TypeRegistry/SubscriptionIndex/Dispatcher。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Events/EventEnvelope.cs`
- `src/Gsr.Events/EventQueue.cs`
- `src/Gsr.Events/EventDispatcher.cs`
- `src/Gsr.Events/EventSchemaRegistry.cs`
- `tests/Gsr.Events.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止直接修改 Domain 状态；禁止事件 callback 递归 Dispatch；禁止 silent drop Gameplay Event。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 EventTypeId/SchemaVersion/Source/Causality/Parent/Depth/Sequence；EventOrderKey；硬容量；按 TypeId 路由；订阅者 stable sort；Handler 只能输出 Intent；因果事件进入下一轮。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-MSG/ORDER；07 §3；Reference-Implementations/02；R-014—016。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

队列满：关键事件使提交失败；重复 EventId 拒绝；Unknown optional payload 仅透传；handler fault 按等级隔离；超深 causal chain 回滚 action batch。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

排序/去重/容量/回调不能直接提交/因果轮次/未消费队列恢复 DTO。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-EVT-001；TEST-EVT-001 通过；AC-003。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Event contracts、Queue、Dispatcher、Event schema registry、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
