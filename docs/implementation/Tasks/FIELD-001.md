# FIELD-001 · 实现 Chunked SoA Field Store

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

提供土壤/气候等大面积数值场的分块写入和快照。

## 2. 前置依赖

STORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Fields。

允许创建/修改：实现 Field Definition/Chunk key/Field Store/WriteBatch/version/serialization DTO。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Fields/FieldSchema.cs`
- `src/Gsr.Fields/FieldChunk.cs`
- `src/Gsr.Fields/FieldWriteBuffer.cs`
- `src/Gsr.Fields/FieldStore.cs`
- `tests/Gsr.Fields.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止领域代码直接访问原始数组；禁止不同 Writer 无仲裁写同一 Chunk；禁止用 ECS Entity 表示每个 Field Cell。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

字段类型 Fixed64/Int32；Chunk edge/cell size；Sparse/Dense；Read; BeginWrite(expected version); delta/set; commit atomic;范围和溢出策略；跨 chunk 操作按 ChunkKey 稳定排序；通过 `IFieldStore.CommitAtomically` 先全量预检所有 chunk version/range/overflow，再一次性应用；任何预检失败所有 chunk 均不写；chunk version/dirty tracking。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿数据域/Field章节；05 CON-DATA；R-009。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Chunk version conflict 返回 ConcurrencyConflict；非 finite 不适用 Fixed64；越界坐标 reject；Dispose 未 commit abort。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

同块写、冲突写、跨 Chunk 原子批次成功、任一 Chunk 版本冲突导致整批无写、重复 Chunk 拒绝、边界跨块、sparse zero、snapshot roundtrip、百万 cell perf smoke。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-FIELD-001；AC-006。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Field Store、Chunk DTO、WriteBatch、tests/benchmark smoke。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
