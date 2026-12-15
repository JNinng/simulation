# SCHED-001 · 实现 Processor Descriptor 与依赖 DAG Builder

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

把 ReadSet/WriteSet/Before/After 转化为可验证调度计划。

## 2. 前置依赖

BOOT-001、CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Scheduling。

允许创建/修改：创建 contracts、ResourceAccessKey canonicalizer、DAG Builder、cycle diagnostics。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Scheduling/ProcessorDescriptor.cs`
- `src/Gsr.Scheduling/ResourceAccessKey.cs`
- `src/Gsr.Scheduling/ScheduleGraphBuilder.cs`
- `tests/Gsr.Scheduling.UnitTests/Graph/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止执行 Processor；禁止 Task completion 决定排序；禁止无约束的 dynamic graph update。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

校验 descriptor；Phase 偏序；Read/Read 可共层；写冲突按 SystemId/ProcessorId ordinal 加边；显式 Before/After；可选 Reducer 必须声明纯函数+稳定合并；拓扑分层；报告环路径和 Resource Key。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-SCHED；07 §2；Interfaces/API-STORAGE-SCHEDULING；R-010/011。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

未知依赖、同 ID、跨 Phase 反向依赖、环均拒绝建图；不自动丢弃依赖。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

冲突矩阵；多冲突 key；显式环；不稳定注册顺序；随机排列注册列表得到同 plan hash。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-SCHED-001/002 Builder；TEST-SCHED-002；AC-003。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Descriptors、SchedulePlan、Builder、cycle diagnostics、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
