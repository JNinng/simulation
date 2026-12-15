# RULE-001 · 定义 Rule Definition、Instance 与强类型 AST DTO

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

固定规则内容和运行时实例的数据模型。

## 2. 前置依赖

CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Rules.Abstractions。

允许创建/修改：创建 Rule Definition/Instance/Trigger/Target/Action/Condition AST types、SchemaIds。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Rules.Abstractions/Definitions/RuleDefinition.cs`
- `src/Gsr.Rules.Abstractions/Instances/RuleInstance.cs`
- `src/Gsr.Rules.Abstractions/Ast/ConditionNode.cs`
- `src/Gsr.Rules.Abstractions/Ast/ActionNode.cs`
- `src/Gsr.Rules.Abstractions/RuleSupportingTypes.cs`
- `tests/Gsr.Rules.UnitTests/Contracts/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止实现具体 evaluator/compiler；禁止 object/dynamic Payload；禁止在 Core 里加入 Domain Action。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

Definition 至少包含 ID/version/hash/namespace/scope/trigger/condition/target/actions/lifecycle/priority/conflict/budget/target binding/removal policy；Instance 保存 ID/DefinitionRef/Scope/State/timestamps/stacks/cooldown/versioned state payload/OwnedResources；AST 节点是封闭可枚举类型；Trigger/Action/Target Plan 使用 SchemaId+SchemaVersion；Rule Dependency key 不得引用 Scheduling 类型；ExpiresAt/NextDueTime/CooldownUntil 使用带 TimeDomain 的 TimePoint。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-MSG/LIFE；07 §4；Interfaces/API-RULES-ATTRIBUTES；R-023/R-025。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

类型未知/非法 State transition/缺 Definition Version 返回诊断；StatePayload 必须带 SchemaVersion。必须包含封闭 `RuleValue` 联合、`TriggerPayloadFieldNode`、`ITriggerPayloadSchemaRegistry`、`IRuleQueryContext.ReadTriggerField`、封闭 `ActionValueBinding` 子类型、`ActionParameterBinding` 和 Action parameter schema DTO；Compiler 只允许读取已登记且 `IsRuleQueryable` 的事件字段，字段 Schema/Version/类型与订阅信号不匹配时拒绝编译/评估。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

DTO round trip；状态机允许/禁止转移；AST 节点类型闭合；Schema compatibility fixtures；事件字段存在/不存在、字段类型不匹配、payload schema/version mismatch、不可查询字段、`RuleValue` 变体解码和 EnumId 比较；Action 输入参数重复/缺失/类型错拒绝。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-RULE-001；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Rule DTO/Enums/Schema docs/tests（包括封闭 ActionValueBinding 与 ActionParameterBinding DTO）。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
