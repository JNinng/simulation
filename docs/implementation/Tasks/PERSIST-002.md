# PERSIST-002 · 实现 Snapshot Capture 与 Atomic Store

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

在一致 SnapshotBarrier 上收集 DTO 并原子保存。

## 2. 前置依赖

PERSIST-001、CORE-006。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Persistence.Abstractions、Gsr.Persistence.Json。

允许创建/修改：实现 JSON SourceGen Codec/Manifest/SnapshotStore/atomic writer；仅 JSON 首版。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Persistence.Json/JsonSnapshotCodec.cs`
- `src/Gsr.Persistence.Json/SnapshotManifest.cs`
- `src/Gsr.Persistence.Json/AtomicSnapshotStore.cs`
- `tests/Gsr.Persistence.UnitTests/Capture/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止依赖 Runtime private fields；禁止覆盖上一有效存档后再校验；禁止 Snapshot IO 在 Tick 中阻塞等待。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

按 SnapshotGeneration 冻结；participant CaptureOrder+Id 排序；chunk schema/length/checksum；临时文件写入、flush、verify、原子替换；保留上一有效 snapshot；错误返回而不篡改 World。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：09 §2–3；ADR-010/020；Reference-Implementations/05；R-031/034。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

磁盘满/IO 失败/checksum mismatch 只报告 snapshot failed；不把失败标记为成功；旧档仍可读。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

Capture 多 participant order；并发 snapshot barrier；write failure injection；损坏 checksum；大 DTO roundtrip。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-005 save capture 子项；API-PERSIST-002。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

JSON source-gen contexts、SnapshotStore、AtomicWriter、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
