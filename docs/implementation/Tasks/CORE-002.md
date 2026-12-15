# CORE-002 · 实现 World Object Registry 与引用解析

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

统一跨数据域对象 Kind 注册、StableId 目录和生命周期可见性。

## 2. 前置依赖

CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Runtime。

允许创建/修改：新增 Objects/ObjectRegistry、Kind Descriptor、Resolver tests。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Runtime/Objects/ObjectRegistry.cs`
- `src/Gsr.Runtime/Objects/ObjectKindDescriptor.cs`
- `src/Gsr.Runtime/Objects/ObjectResolver.cs`
- `tests/Gsr.Runtime.UnitTests/Objects/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止拥有实体/聚合内部存储；禁止跨 World fallback；禁止把对象基类强加给所有领域对象。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 RegisterKind/Register/Resolve/MarkRetiring/Unregister/Exists/Enumerate；KindId 唯一并绑定 OwnerModuleId；登记/注销安全点调用；Handle 解析校验 WorldEpoch/Generation；枚举稳定排序；对象进入 Retiring 后拒绝新命令；删除后 tombstone/不可复用。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-ID/CON-LIFE；Interfaces/API-CORE；ADR-001；R-004。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

重复 Kind/Ref 返回 DuplicateIdentity；Owner 不一致 OwnershipConflict；StaleHandle/WrongWorld/ObjectRetiring 有区分；清理未完成不得 Unregister。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

重复注册、跨 World、Generation 过期、Retiring 阻止解析、枚举顺序、并发查询/安全点写入。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-CORE-002 全覆盖；AC-002。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

ObjectRegistry、typed Kind adapters、tests、生命周期说明。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
