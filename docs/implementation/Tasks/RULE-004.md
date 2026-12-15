# RULE-004 · 实现 Target Resolver 注册与稳定目标快照

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

为 Rule 提供领域可扩展的只读目标解析。

## 2. 前置依赖

RULE-002、CORE-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Rules.Runtime、Gsr.Rules.Abstractions。

允许创建/修改：创建 ITargetResolver registry/TargetQueryPlan/TargetSnapshot/Builtin self/scope resolver。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Rules.Runtime/Targets/TargetResolverRegistry.cs`
- `src/Gsr.Rules.Runtime/Targets/TargetQueryPlan.cs`
- `src/Gsr.Rules.Runtime/Targets/TargetSnapshot.cs`
- `tests/Gsr.Rules.UnitTests/Targets/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 Resolver 修改状态；禁止用运行时 Handle 作为目标持久化身份；禁止未排序返回集合。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

TargetResolver 验证 World/Kind/Alive；按 Resolver 语义排序；去重；按 MaxTargets 截断并诊断；TargetBindingMode 控制 trigger snapshot/execution resolve；Spatial/Relation provider 留在其领域适配项目。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-ID/ORDER；07 §4；Interfaces/API-RULES-ATTRIBUTES；R-024。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

目标失效按 MissingPolicy；跨 World 或 kind mismatch reject；超过扇出 budget 不截断后静默继续。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

StableId tie-break；snapshot 与 re-resolve 差异；MaxTargets；destroyed ref；错 World。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-RULE-004；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Resolver registry、builtin resolver、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
