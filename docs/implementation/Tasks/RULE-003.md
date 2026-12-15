# RULE-003 · 实现 Rule Instance Store 与多源 Trigger Index

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

按 Event/Dirty/Relation/Spatial/Timer/Explicit 信号只唤醒候选规则。

## 2. 前置依赖

RULE-002、CORE-004、TIME-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Rules.Runtime。

允许创建/修改：创建 RuleInstanceStore/TriggerIndex/Subscription keys/RuleWakeup/Instance lifecycle commands。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Rules.Runtime/Instances/RuleInstanceStore.cs`
- `src/Gsr.Rules.Runtime/Triggers/TriggerIndex.cs`
- `src/Gsr.Rules.Runtime/Triggers/RuleWakeup.cs`
- `tests/Gsr.Rules.UnitTests/Triggers/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止每 Tick 扫描所有规则/Entity；禁止 handler 直接修改 Instance 状态；禁止将 runtime delegate 存档。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

按 EventTypeId、DependencyKey、RelationTypeId、SpatialPlanId、TimeDomain+DueTick、ExplicitTrigger 索引；FindCandidates 稳定排序去重；实例状态 Version compare-and-update；Timer/Subscription OwnedResourceKey；Pause/Resume/Revoke 清理/重建索引。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-LIFE/TIME；07 §4；R-024/025。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

过期 Definition/不存在 Owner/重复 trigger/旧版本更新都可诊断；索引更新失败使相应实例不可激活。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

不同 trigger 路由命中；dirty key 只唤醒依赖实例；重复事件去重；暂停/恢复；snapshot restore index rebuild。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-RULE-003；TEST-RULE-001；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

RuleInstanceStore、TriggerIndex、Lifecycle tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
