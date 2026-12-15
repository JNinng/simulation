# PERSIST-004 · 实现 Schema Migration 与 OpaqueRecord 保留

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

保证旧存档升级和未知 Mod 扩展数据不丢失。

## 2. 前置依赖

PERSIST-003。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Persistence.Json、Gsr.Persistence.Abstractions。

允许创建/修改：实现 MigrationRegistry/OpaqueRecord/chunk passthrough/fixture harness。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Persistence.Abstractions/IMigrationStep.cs`
- `src/Gsr.Persistence.Json/MigrationRegistry.cs`
- `src/Gsr.Persistence.Json/OpaqueRecordStore.cs`
- `tests/Gsr.PersistenceCompatibilityTests/Migrations/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止未知 required chunk 静默忽略；禁止 migration 访问 World/IO/RNG；禁止丢失未知 optional payload。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

Migration Key=(SchemaId,FromVersion) 唯一；首版按 +1 连续迁移；迁移纯函数 bytes→bytes；每步校验；未知 optional 原样保留/保存；未知 required 阻止激活；Definition migration 与 DTO migration 分开。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：09 §5–6；ADR-015/021；R-033。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

缺迁移、迁移环/分支、checksum 改变、required unknown 都明确报错；迁移失败不替换 Active World。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

每 schema historical fixture；migration determinism；opaque byte roundtrip；bad migration; missing required.

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-005 兼容子项；TEST-PERSIST-001；AC-008 未知 Mod data 子项。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Migration registry、OpaqueRecord codec、fixture files、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
