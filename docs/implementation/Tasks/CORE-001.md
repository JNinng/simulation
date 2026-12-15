# CORE-001 · 实现统一身份与稳定 ID 类型

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

建立所有模块共用且唯一的身份与引用模型。

## 2. 前置依赖

BOOT-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Abstractions。

允许创建/修改：创建 Identity/Result/Rng-independent common primitives；可新增 `StableIdDerivation` 内部 helper。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Abstractions/Identity/WorldId.cs`
- `src/Gsr.Abstractions/Identity/StableId.cs`
- `src/Gsr.Abstractions/Identity/ObjectRef.cs`
- `src/Gsr.Abstractions/Identity/RuntimeHandle.cs`
- `src/Gsr.Abstractions/Serialization/SchemaId.cs`
- `src/Gsr.Abstractions/Messages/MessageIds.cs`
- `src/Gsr.Abstractions/Lifecycle/OwnedResourceKey.cs`
- `src/Gsr.Abstractions/Results/Result.cs`
- `tests/Gsr.Abstractions.UnitTests/Identity/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止在 Domain 项目重新定义 EntityId/StableId/ObjectRef；禁止使用 string 代替强类型 ID；禁止加入 RuntimeHandle 持久化属性。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 WorldId/StableId/ObjectKindId/DefinitionId/DefinitionVersion/ObjectRef/RuntimeHandle/DefinitionRef/WorldLink/OwnedResourceKey，以及 EventId/EventTypeId/TimeDomainId/CausalityId、SchemaId；验证 Value 字段；Ordinal 比较；稳定字节编码；确定性 ID 派生算法版本；Result/ErrorCode/Unit。RuntimeHandle 必须包含 WorldEpoch。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-ID/CON-ERR；Interfaces/API-CORE；ADR-001；R-001—003。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

空/非法 namespace、WrongWorld、StaleHandle、ID 派生输入编码错误要有明确结果；已存在身份不可复用。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

golden bytes/derive vector；双 World 相同 StableId 不相同 ObjectRef；Ordinal culture invariance；Handle Generation/Epoch 失效。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-CORE-001/Result 与 05 一致；AC-002 的身份子项通过。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

强类型 ID、稳定比较器、Derivation tests、API snapshot。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
