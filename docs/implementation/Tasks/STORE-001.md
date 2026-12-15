# STORE-001 · 实现 Storage Abstractions 与最小 SoA Entity Store

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

给高频对象提供不暴露后端类型的实体组件访问。

## 2. 前置依赖

CORE-001、CORE-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Storage.Abstractions、Gsr.Storage.Soa。

允许创建/修改：创建 IEntityStore、IComponentData、QueryDescriptor、EntityCommandBuffer、SoA/sparse-set 最小实现。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Storage.Abstractions/IEntityStore.cs`
- `src/Gsr.Storage.Abstractions/QueryDescriptor.cs`
- `src/Gsr.Storage.Abstractions/EntityCommandBuffer.cs`
- `src/Gsr.Storage.Soa/SoaEntityStore.cs`
- `tests/Gsr.Storage.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止引用第三方 ECS；禁止 Store 自行决定 Domain 生命周期；禁止直接公开可变 Chunk/Array/Span。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 Create/Destroy/IsAlive/Read/Set/Remove/Query/ApplyStructuralChanges；组件类型注册稳定 ComponentTypeId；Entity generation 校验；结构变更仅提交时执行；Query 只读稳定输出；Store 与 ObjectRegistry 同步登记。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：03、05 CON-DATA；Interfaces/API-STORAGE-SCHEDULING；R-003/R-006。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

无效 entity/stale generation/重复 stableID/未知 component 返回 Result；结构批次失败不得部分提交；未提交 buffer Dispose/Abort。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

Create/Destroy/Set/Remove；查询组合 AllOf/NoneOf；Generation；批次原子；相同输入 query 顺序稳定；大批次 smoke。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-STORE-001；AC-002。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Store APIs、SoA 实现、component registration、Store Contract Tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
