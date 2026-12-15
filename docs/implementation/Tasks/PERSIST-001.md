# PERSIST-001 · 实现 Snapshot Schema/Participant Contracts

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

统一各数据域显式 Snapshot DTO 的注册协议。

## 2. 前置依赖

CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Persistence.Abstractions。

允许创建/修改：消费 CORE-001 提供的 SchemaId；创建 SchemaVersion 约束、SnapshotContext/Chunk types/ISnapshotParticipant/Migration interfaces。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Persistence.Abstractions/ISnapshotParticipant.cs`
- `src/Gsr.Persistence.Abstractions/SnapshotChunk.cs`
- `src/Gsr.Persistence.Abstractions/IRestoreIdentityDirectory.cs`
- `tests/Gsr.Persistence.UnitTests/Contracts/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止实现具体 Json codec；禁止反射遍历运行时对象图；禁止序列化 RuntimeHandle。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

定义 participant identity/order/capture/restore primary/references/validate；SchemaId 全局唯一；chunk 所有者、Required flag、checksum；Restore identity directory 使用强类型 token/union，禁止 object；明确 Runtime-only exclusions。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-PERSIST；09 §1–2；Interfaces/API-PERSISTENCE；R-005。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Schema duplicate、version negative、required chunk missing、participant identity conflict 必须 fail。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

Snapshot DTO schema contract tests；RuntimeHandle exclusion；required chunk checks；registration determinism。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-PERSIST-001/002 contracts；AC-005 基础 Gate。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Persistence abstractions、schemas registry、contract tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
