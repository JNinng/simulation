# API 契约 · Rule Runtime / Attributes

API IDs：`API-RULE-001..004`、`API-ATTR-001/002`。实现需显式 using `Gsr.Abstractions.Numerics`、`Gsr.Abstractions.Commands`、`Gsr.Abstractions.Identity`、`Gsr.Abstractions.Serialization`、`Gsr.Abstractions.Lifecycle`、`Gsr.Abstractions.Messages`、`Gsr.Time.Contracts` 和对应 Rule/Attribute Contracts。Rule 不是所有领域流程的替代品；技能、伤害、交易和作物生长仍由 Domain Processor 执行。

## API-RULE-001 · Definition / Instance 数据模型

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Messages;

namespace Gsr.Rules.Abstractions;

public enum RuleInstanceState : byte
{
    Created = 0, Installed = 1, Active = 2, Suspended = 3,
    Completed = 4, Expired = 5, Faulted = 6, Retiring = 7, Removed = 8
}
public enum RuleScopeKind : byte { World = 1, Region = 2, Organization = 3, Team = 4, Entity = 5, Aggregate = 6, Explicit = 7 }
public enum TargetBindingMode : byte { SnapshotAtTrigger = 1, ResolveAtExecution = 2 }
public enum OwnedStateRemovalPolicy : byte { RemoveOwnedState = 1, LetExistingEffectsExpire = 2, TransferToReplacement = 3, BlockRemoval = 4 }
public enum RuleLifecycleMode : byte { Once = 1, WhileConditionTrue = 2, Repeating = 3, Persistent = 4 }
public enum RuleRefreshPolicy : byte { KeepExisting = 1, RefreshDuration = 2, ReplaceExisting = 3, StackCapped = 4 }
public sealed record RuleLifecyclePolicy(RuleLifecycleMode Mode, RuleRefreshPolicy RefreshPolicy,
    int MaximumActivations, TimeDuration? Duration);
public enum RuleConflictPolicy : byte { Reject = 1, StablePriorityWinner = 2, MergeCommands = 3 }

public sealed record RuleScope(RuleScopeKind Kind, ObjectRef? Anchor, string ScopeKey);
public sealed record RuleExecutionBudget(
    int MaxInstructions, int MaxTargets, int MaxCommands,
    int MaxEvents, ushort MaxCausalDepth, int MaxActivationsPerWindow);
public sealed record RuleDefinition(
    DefinitionRef Definition, RuleScopeKind ScopePolicy,
    IReadOnlyList<TriggerPlan> Triggers, ConditionNode Condition,
    TargetQueryPlan Targets, IReadOnlyList<ActionNode> Actions,
    TargetBindingMode TargetBinding, OwnedStateRemovalPolicy RemovalPolicy,
    RuleLifecyclePolicy Lifecycle, RuleConflictPolicy ConflictPolicy,
    int Priority, string? ConflictGroup, RuleExecutionBudget Budget);

public sealed record RuleInstanceRecord(
    StableId InstanceId, DefinitionRef Definition, RuleScope Scope,
    RuleInstanceState State, long InstalledTick, TimePoint? ExpiresAt,
    long LastEvaluatedTick, TimePoint? NextDueTime,
    int StackCount, long ActivationCount, TimePoint? CooldownUntil,
    SchemaId StateSchema, int StateSchemaVersion, ReadOnlyMemory<byte> StatePayload,
    IReadOnlyList<OwnedResourceKey> OwnedResources);
```

Definition 是不可变内容；Instance 是 World 权威状态。 `RuleLifecyclePolicy.MaximumActivations` 必须 >= 0；0 表示实例生命周期内不设额外总次数上限，但 `RuleExecutionBudget.MaxActivationsPerWindow` 仍强制执行。`Once` 在一次成功激活后转 Completed；`Repeating` 每次有效 Trigger 都可尝试，受 Cooldown/最大次数/预算控制；`WhileConditionTrue` 由 Dirty/Timer 唤醒并在条件变假时清理由该规则拥有的状态。`StatePayload` 必须由 Definition 的强类型 StateSchema 编码，不能是任意 JSON bag。`OwnedResources` 是逻辑资源引用，必须幂等维护。

## API-RULE-002 · Condition AST 和 Compiler

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Results;

namespace Gsr.Rules.Abstractions;

public enum RuleValueType : byte { Boolean = 1, Int64 = 2, Fixed64 = 3, StringId = 4, ObjectRef = 5, EnumId = 6, Vector3Fixed = 7 }
public enum ConditionOp : byte { Constant = 1, And = 2, Or = 3, Not = 4, Compare = 5, HasTag = 6, ReadAttribute = 7, ReadField = 8, ReadRelationCount = 9, ReadTriggerField = 10 }
public enum ObjectBindingKind : byte { ScopeAnchor = 1, EventSource = 2, EventTarget = 3, Explicit = 4 }
public sealed record ObjectBinding(ObjectBindingKind Kind, ObjectRef? ExplicitReference = null);
public enum SpatialBindingKind : byte { ScopeAnchor = 1, EventSubject = 2, Explicit = 3 }
public sealed record SpatialBinding(SpatialBindingKind Kind, ObjectRef? ExplicitReference = null);

// Closed AST: only sealed node types in this assembly may derive from ConditionNode.
public abstract record ConditionNode
{
    public RuleValueType ResultType { get; }
    private protected ConditionNode(RuleValueType resultType) => ResultType = resultType;
}
public sealed record BooleanConstantNode(bool Value) : ConditionNode(RuleValueType.Boolean);
public sealed record Int64ConstantNode(long Value) : ConditionNode(RuleValueType.Int64);
public sealed record Fixed64ConstantNode(Fixed64 Value) : ConditionNode(RuleValueType.Fixed64);
public sealed record StringIdConstantNode(string Value) : ConditionNode(RuleValueType.StringId);
public sealed record ObjectRefConstantNode(ObjectRef Value) : ConditionNode(RuleValueType.ObjectRef);
public sealed record EnumIdConstantNode(string EnumNamespace, string Value) : ConditionNode(RuleValueType.EnumId);
public sealed record LogicalNode(ConditionOp Op, IReadOnlyList<ConditionNode> Children) : ConditionNode(RuleValueType.Boolean);
public enum ComparisonOperator : byte { Equal = 1, NotEqual = 2, LessThan = 3, LessOrEqual = 4, GreaterThan = 5, GreaterOrEqual = 6 }
public sealed record CompareNode(ConditionNode Left, ComparisonOperator Operator, ConditionNode Right) : ConditionNode(RuleValueType.Boolean);
public sealed record AttributeReadNode(ObjectBinding Binding, string AttributeId) : ConditionNode(RuleValueType.Fixed64);
public sealed record TagCheckNode(ObjectBinding Binding, string TagId) : ConditionNode(RuleValueType.Boolean);
public sealed record FieldReadNode(SpatialBinding Binding, string FieldId) : ConditionNode(RuleValueType.Fixed64);
public sealed record RelationCountNode(ObjectBinding Binding, string RelationTypeId) : ConditionNode(RuleValueType.Int64);
public sealed record TriggerPayloadFieldNode(SchemaId PayloadSchema, int PayloadSchemaVersion,
    string NamespacedFieldId, RuleValueType ExpectedType) : ConditionNode(ExpectedType);

// Closed scalar value union. Payload decoders may only return these exact variants;
// no object/dynamic/JSON token escapes the schema boundary.
public abstract record RuleValue
{
    public abstract RuleValueType Type { get; }
    private protected RuleValue() { }
}
public sealed record BooleanRuleValue(bool Value) : RuleValue { public override RuleValueType Type => RuleValueType.Boolean; }
public sealed record Int64RuleValue(long Value) : RuleValue { public override RuleValueType Type => RuleValueType.Int64; }
public sealed record Fixed64RuleValue(Fixed64 Value) : RuleValue { public override RuleValueType Type => RuleValueType.Fixed64; }
public sealed record StringIdRuleValue(string Value) : RuleValue { public override RuleValueType Type => RuleValueType.StringId; }
public sealed record ObjectRefRuleValue(ObjectRef Value) : RuleValue { public override RuleValueType Type => RuleValueType.ObjectRef; }
public sealed record EnumIdRuleValue(string EnumNamespace, string Value) : RuleValue { public override RuleValueType Type => RuleValueType.EnumId; }
public sealed record Vector3FixedRuleValue(Fixed64 X, Fixed64 Y, Fixed64 Z) : RuleValue { public override RuleValueType Type => RuleValueType.Vector3Fixed; }

public sealed record TriggerPayloadFieldDefinition(string NamespacedFieldId,
    RuleValueType ValueType, bool IsRuleQueryable);
public sealed record TriggerPayloadSchemaDefinition(SchemaId Schema, int SchemaVersion,
    IReadOnlyList<TriggerPayloadFieldDefinition> Fields);
public interface ITriggerPayloadSchemaRegistry
{
    Result<TriggerPayloadSchemaDefinition> Get(SchemaId schema, int schemaVersion);
}

public readonly record struct TriggerKindId(string Value);
public readonly record struct ActionKindId(string Value);
public readonly record struct TargetResolverId(string Value);
public enum RuleDependencyKind : byte { Attribute = 1, Field = 2, Relation = 3, Tag = 4, Spatial = 5, Event = 6, Timer = 7, Global = 8 }
public readonly record struct RuleDependencyKey(RuleDependencyKind Kind, string NamespacedKey);
public sealed record TriggerPlan(TriggerKindId Kind, SchemaId Schema, int SchemaVersion, ReadOnlyMemory<byte> Parameters);
// Parameters are provider-specific typed DTO bytes; Inputs are a closed set of typed bindings.
public sealed record ActionNode(ActionKindId Kind, SchemaId Schema, int SchemaVersion,
    ReadOnlyMemory<byte> Parameters, IReadOnlyList<ActionParameterBinding> Inputs);

public abstract record ActionValueBinding
{
    public RuleValueType ResultType { get; }
    private protected ActionValueBinding(RuleValueType resultType) => ResultType = resultType;
}
public sealed record LiteralActionValueBinding(RuleValue Value)
    : ActionValueBinding(Value.Type);
public sealed record TriggerFieldActionValueBinding(SchemaId PayloadSchema,
    int PayloadSchemaVersion, string NamespacedFieldId, RuleValueType ExpectedType)
    : ActionValueBinding(ExpectedType);
public sealed record TargetObjectActionValueBinding() : ActionValueBinding(RuleValueType.ObjectRef);
public sealed record ScopeAnchorActionValueBinding() : ActionValueBinding(RuleValueType.ObjectRef);
public sealed record TriggerSubjectActionValueBinding() : ActionValueBinding(RuleValueType.ObjectRef);
public sealed record ActionParameterBinding(string NamespacedParameterId, ActionValueBinding Value);
public sealed record ActionParameterDefinition(string NamespacedParameterId,
    RuleValueType ValueType, bool IsRequired);
public sealed record ActionParameterSchemaDefinition(ActionKindId Kind, SchemaId Schema,
    int SchemaVersion, IReadOnlyList<ActionParameterDefinition> Parameters);
public interface IActionParameterSchemaRegistry
{
    Result<ActionParameterSchemaDefinition> Get(ActionKindId kind, SchemaId schema, int schemaVersion);
}
public sealed record ResolvedActionParameter(string NamespacedParameterId, RuleValue Value);
public sealed record RuleActionExecutionContext(WorldId WorldId, long SimulationTick,
    StableId RuleInstanceId, int ActionOrdinal, RuleScope Scope, ObjectRef Target,
    TriggerSignal Signal, IRuleQueryContext Query, CausalityId Causality);
public interface IRuleActionProvider
{
    ActionKindId KindId { get; }
    SchemaId Schema { get; }
    int SchemaVersion { get; }
    Result<IReadOnlyList<ICommand>> BuildCommands(ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs, in RuleActionExecutionContext context);
}
public sealed record RuleDiagnostic(string Code, string Message, string JsonPointer, bool IsError);
public sealed record CompiledRulePlan(RuleDefinition Definition, IReadOnlySet<RuleDependencyKey> Dependencies, int EstimatedCost, string PlanHash);
public enum OwnedResourceOperation : byte { Add = 1, Remove = 2, Transfer = 3 }
public sealed record OwnedResourceIntent(OwnedResourceOperation Operation, OwnedResourceKey Key);

public interface IRuleCompiler
{
    RuleCompileResult Compile(RuleDefinition definition, RuleCompileContext context);
}
public sealed record RuleCompileContext(IReadOnlySet<TriggerKindId> RegisteredTriggers,
    IReadOnlySet<ActionKindId> RegisteredActions, IReadOnlySet<TargetResolverId> RegisteredResolvers,
    ITriggerPayloadSchemaRegistry TriggerPayloadSchemas,
    IActionParameterSchemaRegistry ActionParameterSchemas,
    int MaximumInstructionBudget, int MaximumTargetBudget);
public sealed record RuleCompileResult(CompiledRulePlan? Plan, IReadOnlyList<RuleDiagnostic> Diagnostics)
{
    public bool IsSuccess => Plan is not null && Diagnostics.All(x => !x.IsError);
}
```

ConditionNode 的基类构造函数为 `private protected`，所有节点均为 `sealed record`；节点类型集合只能通过经审核的 API 版本扩展，Mod 不得派生节点或注入委托。比较运算符固定使用 `ComparisonOperator` enum。`IRuleQueryContext` 只暴露 `RuleValue` 封闭联合等明确结果，不返回领域内部对象；命名字符串必须经过 Definition Registry 解析和验证。

`TriggerPayloadFieldNode` 与 `TriggerFieldActionValueBinding` 是跨领域规则读取事件事实的唯一通用字段协议：它必须同时声明 `PayloadSchema`、`PayloadSchemaVersion`、稳定字段 ID 和期望类型。Compiler 通过 `ITriggerPayloadSchemaRegistry` 检查字段存在、允许规则读取、Schema/Version 与所订阅 Trigger 的 payload 相符、结果类型完全一致；运行时 `ReadTriggerField` 再校验 `TriggerSignal.PayloadSchema/Version` 后解码为 `RuleValue`，并要求返回值 `RuleValue.Type == ExpectedType`。不匹配、未知字段、不可查询字段、错误编码均返回明确错误，禁止将 payload 作为无类型 Dictionary 暴露。枚举比较使用 `EnumIdConstantNode`，命名空间和值均按 Ordinal 精确比较。编译器应将每个读取字段（包括 Action input binding）登记为 `RuleDependencyKey(Event, "<schema>@<version>/<field>")`。Action 参数绑定同样在编译期检查字段 Schema/Version/ValueType；在运行期先解析为 `RuleValue`（包括校验 `RuleValue.Type`），再调用 Provider。`RuleActionExecutionContext` 包含 RuleInstanceId 与 ActionOrdinal，使 Provider 通过稳定身份工厂派生每个 Target/Action 的 CommandId 与 IdempotencyKey，不得使用 `Guid.NewGuid()` 或系统时间。


TriggerPlan/ActionNode/TargetQueryPlan 都必须是 typed DTO，并带 SchemaId/Version。ActionNode 的动态输入只能使用 `ActionValueBinding` 封闭类型：Literal、TriggerField、TargetObject、ScopeAnchor 或 TriggerSubject；每个 `NamespacedParameterId` 必须在 `IActionParameterSchemaRegistry` 中存在，绑定类型必须精确匹配，必填参数不可缺失，同一参数不可重复。TriggerField binding 与 Condition 使用同一 Payload Schema registry/解码路径。Runtime 通过 `IRuleActionProvider` 把强类型 `RuleValue` 输入转换成 `ICommand`，Provider 只可产生命令/意图，不能直接写 World；Provider 参数 DTO 由它自己的 Schema/Version 解码。`RuleDependencyKey` 属于 Rules.Abstractions，不引用 Scheduling.ResourceAccessKey，避免 Rules.Abstractions → Scheduling 的反向/循环依赖。Compiler 必须检查：节点类型、参数类型、依赖集、最大成本、引用环、目标/事件扇出和 Timer 是否可持久化。`TimePoint` 位于 Abstractions.Messages，必须携带 TimeDomainId；Rules.Abstractions 不得引用 Time Runtime。

## API-RULE-003 · Runtime Index / Evaluation

```csharp
using System;
using System.Collections.Generic;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Messages;

namespace Gsr.Rules.Abstractions;

public sealed record TriggerSubscription(TriggerPlan Plan, string StableSubscriptionKey);
public sealed record TriggerSignal(TriggerKindId Kind, long SimulationTick, TimePoint? Time, EventId? EventId, SchemaId PayloadSchema, int PayloadSchemaVersion, ReadOnlyMemory<byte> Payload, ObjectRef? Subject, CausalityId Causality);
public sealed record RuleWakeup(StableId RuleInstanceId, TriggerSignal Signal);

public interface ITriggerIndex
{
    Result<Unit> Subscribe(StableId ruleInstanceId, TriggerSubscription subscription);
    Result<Unit> Unsubscribe(StableId ruleInstanceId, string stableSubscriptionKey);
    IReadOnlyList<StableId> FindCandidates(in TriggerSignal signal); // stable order
}
public interface IRuleInstanceStore
{
    Result<RuleInstanceRecord> Get(StableId instanceId);
    Result<Unit> Add(RuleInstanceRecord instance);
    Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated);
    Result<Unit> Remove(StableId instanceId);
}
public interface IRuleQueryContext
{
    Result<bool> IsAlive(ObjectRef target);
    Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId);
    Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId);
    Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId);
    Result<bool> HasTag(ObjectRef target, string namespacedTagId);
    Result<RuleValue> ReadTriggerField(in TriggerSignal signal, SchemaId expectedSchema,
        int expectedSchemaVersion, string namespacedFieldId, RuleValueType expectedType);
}
public sealed record RuleEvaluationContext(WorldId WorldId, long SimulationTick, IRuleQueryContext Query, CausalityId Causality, int RemainingInstructions);
public interface IRuleEvaluator
{
    RuleEvaluationResult Evaluate(StableId instanceId, in RuleWakeup wakeup, in RuleEvaluationContext context);
}
public sealed record RuleEvaluationResult(bool Executable, IReadOnlyList<ICommand> Commands,
    IReadOnlyList<RuleDiagnostic> Diagnostics, ErrorCode ErrorCode);
```

`Update` 必须 compare expected version/state token，防止同实例重复并行状态变更。TriggerIndex 只产生候选列表；每次评估还必须检查当前实例 State、DefinitionHash、Scope 和 budget。

## API-RULE-004 · Target Resolution

```csharp
using System;
using System.Collections.Generic;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Messages;

namespace Gsr.Rules.Abstractions;

public sealed record TargetQueryPlan(TargetResolverId Resolver, SchemaId Schema, int SchemaVersion,
    ReadOnlyMemory<byte> Parameters, int MaxTargets, TargetBindingMode BindingMode);
public sealed record TargetSnapshot(long CapturedTick, IReadOnlyList<ObjectRef> Targets, string QueryPlanHash);
public interface ITargetResolver
{
    TargetResolverId ResolverKindId { get; }
    Result<TargetSnapshot> Resolve(in TargetQueryPlan plan, in RuleScope scope,
        in RuleWakeup wakeup, IRuleQueryContext query);
}
```

返回结果必须先验证 World/Kind/Alive，再按目标语义排序，去重，再截断到 MaxTargets；截断行为要诊断。Resolver 不允许写 World；Spatial Resolver 的量化距离相同用 StableId 打破平局。

## API-ATTR-001 · Attribute Definition

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Results;

namespace Gsr.Attributes.Contracts;

public readonly record struct AttributeId(string Value);
public readonly record struct AttributeKey(ObjectRef Target, AttributeId Attribute);
// Fixed64 定义于 Gsr.Abstractions.Numerics。
public readonly record struct AttributeValue(Fixed64 Value, string UnitId);
public enum AttributeStage : byte { Base = 0, PermanentAdd = 10, FlatAdd = 20, AdditivePercent = 30, Multiplicative = 40, Override = 50, Clamp = 60 }
public enum StackingPolicy : byte { Sum = 1, HighestMagnitude = 2, HighestValue = 3, ReplaceByPriority = 4, StackCapped = 5, DiminishingReturns = 6, Exclusive = 7 }

public sealed record StackingGroupDefinition(string GroupId, StackingPolicy Policy, int GroupOrder, int MaximumStacks);

public sealed record AttributeDefinition(
    AttributeId Id, SchemaId Schema, int SchemaVersion,
    string UnitId, Fixed64 Minimum, Fixed64 Maximum,
    AttributeValue DefaultBase, IReadOnlyList<AttributeId> DerivedDependencies,
    IReadOnlyList<StackingGroupDefinition> StackingGroups, bool EnableExplain);

public sealed record AttributeDependencyNode(AttributeId Attribute, IReadOnlyList<AttributeId> Dependencies);
public interface IAttributeSchemaRegistry
{
    Result<Unit> Register(AttributeDefinition definition);
    Result<AttributeDefinition> Get(AttributeId id);
    Result<IReadOnlyList<AttributeId>> GetEvaluationOrder(); // 全局依赖图的拓扑序；环则注册失败
}
```

所有数值单位必须显式。`Fixed64` 算术需要中间宽位溢出检查；禁止未定义的 wrap-around。具体 API 需覆盖 Add/Multiply/Divide/Clamp 和舍入模式，单元测试带 golden vectors。

## API-ATTR-002 · Modifier Store / Calculator / Explain

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;

namespace Gsr.Attributes.Contracts;

public enum ModifierOperation : byte { FlatAdd = 1, AdditivePercent = 2, Multiplicative = 3, Override = 4, MinClamp = 5, MaxClamp = 6 }
public readonly record struct ModifierId(StableId Value);
public sealed record ModifierRecord(
    ModifierId Id, AttributeKey Target, ModifierOperation Operation,
    Fixed64 Amount, string StackingGroupId, int Priority,
    ObjectRef? Source, DefinitionRef? SourceDefinition,
    TimePoint CreatedAt, TimePoint? ExpiresAt, bool IsActive, long Version);
public sealed record ModifierContribution(
    ModifierId Modifier, ObjectRef? Source, DefinitionRef? SourceDefinition,
    AttributeStage Stage, string StackingGroupId, Fixed64 RawAmount,
    Fixed64 BeforeValue, Fixed64 AfterValue, bool WasApplied, string Decision);

public interface IModifierStore
{
    Result<Unit> Add(ModifierRecord modifier);
    Result<Unit> Remove(ModifierId modifierId);
    IReadOnlyList<ModifierRecord> GetFor(AttributeKey key); // stable order
}
public interface IAttributeCalculator
{
    Result<AttributeCalculation> Calculate(AttributeKey key, bool includeExplanation);
}
public sealed record AttributeCalculation(AttributeValue Value, long AttributeVersion,
    AttributeExplanation? Explanation);
public sealed record AttributeExplanation(AttributeValue Base, IReadOnlyList<ModifierContribution> Contributions,
    AttributeValue FinalValue, IReadOnlyList<string> Decisions,
    long SourceVersion, long ComputedVersion, bool WasCacheHit);
```

Modifier 增删触发 Dirty Version 和依赖传播；计算器不拥有 Modifier 生命周期。Effect 可创建 Modifier，但由 Attribute service 负责计算，Effect 移除时调用 owned-resource remover。
