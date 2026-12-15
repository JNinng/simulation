# SCHED-002 · 实现 IntentBuffer 与确定性提交归并

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

让 Worker 只生产提案，由单写者提交命令。

## 2. 前置依赖

SCHED-001、CORE-003。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Scheduling、Gsr.Runtime.Commands。

允许创建/修改：创建 IntentBuffer、freeze、CommandOrderKey comparator、CommitCoordinator adapter。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Scheduling/IntentBuffer.cs`
- `src/Gsr.Runtime/Commands/CommitCoordinator.cs`
- `src/Gsr.Scheduling/CommandOrderKeyComparer.cs`
- `tests/Gsr.Scheduling.UnitTests/IntentBuffer/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 Processor 修改 World；禁止共享 buffer 多线程写；禁止 command 依完成顺序提交。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

每 Processor/Partition buffer 单写；LocalSequence 单调；Freeze 之后 immutable；合并后按固定 key 排序；提交前做预算和 schema/permission/version 校验；领域事务结果和事件列表返回；拒绝命令不发布 success Event。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-ORDER/TX；07 §1/§2；Interfaces/API-STORAGE-SCHEDULING。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

buffer 重复 Freeze/Freeze 后写入拒绝；同一 CommandId 幂等；部分批失败按 per-command atomicity 结果返回。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

worker 完成乱序但提交序列一致；冲突/幂等；budget；batch freeze；一个命令失败不污染无关命令。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-SCHED-003；AC-003。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

IntentBuffer、CommitCoordinator、ordering tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
