# 参考实现 03 · Rule Compile / Evaluate / ActionBatch

## 1. 编译期算法

1. 验证 DefinitionId/Version/Hash/Scope。
2. 验证所有 Trigger、TargetResolver、ActionKind 已注册且版本兼容。
3. 递归遍历 ConditionNode：验证类型闭合、参数范围、依赖键、节点成本；检测 AST 结构环（对象图不允许循环）和 Definition 引用环。
4. 汇总 Condition 依赖：AttributeKey/ComponentKey/FieldKey/RelationTypeId/EventTypeId/Timer domain。
5. 对 Target Plan 估计最大扇出；若无上限则拒绝。
6. 汇总 ActionPlan 的最大命令/事件/资源安装数；必须不大于 ExecutionBudget。
7. 生成不可变 CompiledRulePlan，PlanHash 包含 Definition ContentHash、CompilerVersion、Provider schema versions。

## 2. 运行期算法

```text
OnTrigger(signal):
  candidates = TriggerIndex.FindCandidates(signal).sorted(RuleInstanceId)
  for instanceId in candidates:
    instance = Store.Get(instanceId)
    if state != Active or definition hash mismatches: continue
    if cooldown/activation cap not satisfied: continue
    if not ConditionEvaluator.Evaluate(plan.Condition, current read snapshot): continue
    targets = TargetResolver.Resolve(plan.Targets, scope, signal)
    validate World/kind/alive; sort; dedupe; cap MaxTargets
    for each ActionNode:
      resolve each ActionValueBinding to a RuleValue (Literal / TriggerField / Target / ScopeAnchor / TriggerSubject)
      validate resolved value type against IActionParameterSchemaRegistry
      provider.BuildCommands(typed provider parameters, typed resolved inputs, read-only RuleActionExecutionContext)
    actionBatch = ActionPlanner.Build(commands, owned-resource intents, budget reservation)
    CommitCoordinator.CommitActionBatch(actionBatch)
```

ActionBatch 在提交前必须包含 RuleInstanceVersion/DefinitionHash/causality/depth/budget reservation/idempotency key。Action Provider 的公共契约是 `IRuleActionProvider.BuildCommands`（详见 `Interfaces/API-RULES-ATTRIBUTES.md`）：参数 DTO 由 Provider Schema 解码，动态输入只允许 `RuleValue` 封闭联合；Provider 只能返回 typed `ICommand`，不能直接写 Store、Field、Relation 或 Attribute。TriggerField binding 的 payload schema/version/field/type 必须经 Compiler 校验，并在运行期用同一 QueryContext 解码。若任一 action 失败，Batch 全部未提交；不能先 add Modifier 后 schedule Timer 失败留下半成品。涉及多个不同 Domain 的长期流程，通过持久化 Workflow/Saga，而不是跨 Domain 假设 ACID。

## 3. ActionBatch 契约

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Execution;

public sealed record RuleActionBatch(
    StableId BatchId,
    StableId RuleInstanceId,
    string DefinitionHash,
    long ExpectedInstanceVersion,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth,
    string IdempotencyKey,
    int ReservedCommandBudget,
    IReadOnlyList<ICommand> Commands,
    IReadOnlyList<OwnedResourceIntent> ResourceIntents);

public sealed record RuleActionBatchResult(bool Committed, ErrorCode ErrorCode,
    string? Reason, IReadOnlyList<CommandResult> CommandResults,
    IReadOnlyList<OwnedResourceKey> CommittedOwnedResources);

public interface IRuleActionBatchCommitter
{
    RuleActionBatchResult Commit(RuleActionBatch batch, long tick);
}
```

## 4. 错误映射

| 情况 | 结果 |
|---|---|
| Condition false | 正常跳过，不是错误 |
| Target Resolver 返回超界 | Reject Batch，诊断 Resolver/Rule ID |
| Target 引用销毁 | 按 Target MissingPolicy 忽略/Reject，不得用 stale Handle |
| Action Schema 版本不兼容 | Faulted Rule，Batch 不提交 |
| BudgetExceeded | 整批 rollback，Rule Faulted 或隔离 |
| ExpectedInstanceVersion 冲突 | Re-evaluate at next eligible trigger，不能 last write wins |
| DomainRejected（资源不足） | 根据 Rule failure policy Stop/Retry/Ignore，明确写状态；不伪装成功 |
| CoreInvariant | World Faulted |

## 5. 必测

AST 类型错/依赖环；Target 稳定排序/上限；同一事件重复唤醒去重；多 Action 中第 2 个失败时第 1 个无残留；Rule Instance Version 冲突；因果深度超限；卸载 Definition 时清理所有 OwnedResource。
