# RULE-005 · 实现 Rule ActionBatch 与 OwnedResource 清理

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

保证多动作规则执行有预算、事务和生命周期闭环。

## 2. 前置依赖

RULE-003、RULE-004、CORE-003、SCHED-002、ATTR-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Rules.Runtime。

允许创建/修改：RuleEvaluator、ActionPlanner、ActionBatchCommitter、OwnedResourceLedger；ActionPlanner 必须通过已注册的 `IRuleActionProvider` 解析 Action Parameter Schema 与 `ActionValueBinding`，只生成 `ICommand`，不得直接写 World。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Rules.Runtime/Execution/RuleEvaluator.cs`
- `src/Gsr.Rules.Runtime/Execution/ActionPlanner.cs`
- `src/Gsr.Rules.Runtime/Execution/RuleActionBatch.cs`
- `src/Gsr.Rules.Runtime/Lifecycle/OwnedResourceLedger.cs`
- `tests/Gsr.Rules.UnitTests/Execution/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 Action 直接写领域私有字段；禁止跨领域长流程假装 ACID；禁止忽略 budget failure。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

Evaluate state/cooldown/activation caps；Condition→Target→Action；ActionPlanner 按 `IActionParameterSchemaRegistry` 校验输入，按 `ActionValueBinding` 从 Literal/TriggerField/TargetObject/ScopeAnchor/TriggerSubject 解析封闭 `RuleValue`；只调用 `IRuleActionProvider.BuildCommands` 产生命令；构建 RuleActionBatch；Commit 前验证 DefinitionHash/InstanceVersion/Budget/Causality；Domain Commands 交 CommitCoordinator；Owned Modifier/Effect/Timer/Subscription 等登记；Retire 按 RemovalPolicy 稳定排序幂等清理；batch atomic。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-TX/LIFE/ERR；07 §4/§9；R-015/022/026。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Action N 失败时 N-1 不留部分状态；预算超限 rollback；ExpectedInstanceVersion conflict 需下一 trigger 重评；Core invariant fault world。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

双 Action 失败回滚；TriggerField 缺字段/类型错；TargetObject World 不匹配；Action 参数缺失/重复/类型不匹配；Provider 缺失；Owned resource 清理重复；因果超限；stack/refresh；Mod fault isolation。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

TEST-RULE-002；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

RuleEvaluator、ActionPlanner、ActionBatchCommitter、OwnedResourceLedger 和对应单元测试；包含 typed value binding 到 domain command 的最小可运行测试夹具。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
