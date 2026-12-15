# TIME-002 · 实现逻辑 Timer Service 与到期策略

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

实现无需 Task/Delegate 的持久化定时器。

## 2. 前置依赖

TIME-001、CORE-004。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Time。

允许创建/修改：新增 TimerRecord/TimerService/TimerKind Registry；可先 PriorityQueue 后续时间轮。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Time/TimerRecord.cs`
- `src/Gsr.Time/TimerService.cs`
- `src/Gsr.Time/TimerQueue.cs`
- `tests/Gsr.Time.UnitTests/Timers/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止每 Timer 创建 Task；禁止保存 Action/Func callback；禁止 wall-clock due time。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

支持 OneShot/FixedRate/FixedDelay；CatchUp/Skip/Coalesce；Domain-bound due units；owner missing/pause policy；Schedule/Cancel/PopDue/Restore；稳定 TimerId/Sequence；到期转换 Event/Wakeup。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-TIME/MSG；07 §1；Interfaces/API-MESSAGING-TIME；R-019。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

重复 TimerId/Cancel 幂等；Owner destroyed policy；过期 timer 不重复触发；时间域暂停不误弹出。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

同 due 排序；大量 timer；catch-up policy；cancel/restore；owner missing；snapshot continuation。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-TIME-002；AC-003/005。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

TimerService、kind handlers、tests、基准 smoke。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
