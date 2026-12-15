# RULE-002 · 实现 Rule Compiler 与 AST 静态验证

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

把声明式 Rule 转化为可执行不可变 Plan。

## 2. 前置依赖

RULE-001、ATTR-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Rules.Runtime。

允许创建/修改：创建 IRuleCompiler/CompiledRulePlan/Node validators/DependencyCollector/Cost estimator。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Rules.Runtime/Compilation/RuleCompiler.cs`
- `src/Gsr.Rules.Runtime/Compilation/CompiledRulePlan.cs`
- `src/Gsr.Rules.Runtime/Compilation/RuleValidator.cs`
- `tests/Gsr.Rules.UnitTests/Compilation/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止执行 Action；禁止允许任意 CLR 调用、反射或递归 Rule 引用；禁止扩展 ConditionNode 任意子类。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

检查 trigger/target/action provider schema；AST 类型闭合；比较类型兼容；依赖集合；依赖/引用环；目标和事件扇出；命令/指令预算；确定性等级；PlanHash 包含 DefinitionHash/CompilerVersion/Provider schema。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-MSG；07 §4；10 DSL；R-023。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Compile errors 必须包含稳定 Code、JSON Pointer、说明；无效定义不得进入 registry。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

类型错、未知 Action、环、过量预算、未绑定 schema、相同输入 plan hash 稳定。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-RULE-002；TEST-RULE-001；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Compiler、Validators、diagnostics、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
