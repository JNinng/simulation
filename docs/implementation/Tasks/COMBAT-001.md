# COMBAT-001 · 实现 Combat Damage Pipeline 与 Health Resource

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

实现领域专用伤害管线，不把同步拦截交给普通 Event。

## 2. 前置依赖

CORE-006、ATTR-002、REL-001、SPAT-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.Combat。

允许创建/修改：实现 Attack/Damage contracts、Health Resource Store、Stage Registry、DamageBreakdown、pipeline。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.Combat/Contracts/DamagePacket.cs`
- `src/Gsr.Domains.Combat/Resolution/DamagePipeline.cs`
- `src/Gsr.Domains.Combat/Resolution/DamageBreakdown.cs`
- `tests/Gsr.Combat.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止引用 Agriculture/其他 Domain 私有程序集；禁止 Event Handler 同步拦截伤害；禁止任意 Hook 写外部存储。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

固定阶段：TargetValidation→HitResolution→PreDamage→RedirectAndShare→Mitigation→ShieldAbsorbReflect→HealthCommit→LethalIntercept→DeathCommit→PublishEvents；Hook 只写 DamageResolutionContext 授权字段；转换/分摊限制 TransferDepth/Causality；健康 current value 权威归 Combat；成功提交后发 DamageResolved/Death。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 §10.1；05 CON-TX/MESG；R-038。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Hook 错/预算/转移环时整次 damage transaction 回滚；目标死亡/免疫/已 destroyed 有 DomainRejected；Death 只提交一次。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

阶段次序；抗性/穿透；护盾吸收；伤害转移循环限制；致死拦截；event/health 一致；重复命令幂等。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-DOMAIN-001；AC-007。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Combat contracts/pipeline/health store/stage tests/snapshot DTO。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
