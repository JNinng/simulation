# EFFECT-001 · 实现 Status Effect Instance 与 Owned Modifier 生命周期

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

管理领域效果状态以及它们安装的 Modifier/Timer/订阅资源。

## 2. 前置依赖

ATTR-002、TIME-002、CORE-004。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.StatusEffects。

允许创建/修改：实现 StatusEffectDefinition/Instance/EffectKind Handler/Stacking/Dispel/Cleanup。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.StatusEffects/StatusEffectDefinition.cs`
- `src/Gsr.Domains.StatusEffects/StatusEffectInstance.cs`
- `src/Gsr.Domains.StatusEffects/StatusEffectService.cs`
- `src/Gsr.Domains.StatusEffects/StatusEffectInstallTransaction.cs`
- `src/Gsr.Domains.StatusEffects/StatusEffectInstallTransaction.cs`
- `src/Gsr.Domains.StatusEffects/StatusEffectHandlerRegistry.cs`
- `src/Gsr.Domains.StatusEffects/StatusEffectSnapshotParticipant.cs`
- `tests/Gsr.StatusEffects.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止把所有 Effect 变成一组 Modifier；禁止保留 delegate timer；禁止绕过 Attribute/Timer 服务。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

支持 Stack/RefreshDuration/ReplaceWeakest/ReplaceOldest/Ignore/MergePayload；严格实现 `API-DOMAIN-008`；Expiry 使用 TimePoint/TimeDomain；定义 source/target/tags/immunity/expiry；Effect 安装 `OwnedResourceKey` 资源清单；创建/刷新/驱散/过期状态机；清理幂等；持久化剩余时长/层数/专属 DTO；事件只在提交后发。资源安装必须使用 `IEffectResourceInstallTransaction`：Stage 不改权威状态，Prepare 预验证，Effect Instance 与 Modifier/Timer/Subscription participant 由同一 CommitCoordinator 事务提交；Prepare 失败时全部 Rollback。资源安装必须使用 `IEffectResourceInstallTransaction`：Stage 不改权威状态，Prepare 预验证，Effect Instance 与 Modifier/Timer/Subscription participant 由同一 CommitCoordinator 事务提交；Prepare 失败时全部 Rollback。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 §6.6/§10.4；05 CON-LIFE；R-022。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

目标免疫/来源失效/驱散/重复清理/owned resource missing 有明确策略；清理中失败标记 RepairRequired 不静默丢失。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

StackPolicy golden；Refresh expiry；Modifier/timer remove；double dispel；save/load active effect continuation；多资源 Stage 后第二个 participant Prepare 失败时无资源/实例残留；重复 Rollback 幂等；资源提交错误时 World Faulted 且保留诊断。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-007；TEST-LIFE-001。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Effect Domain contracts/runtime/snapshot/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
