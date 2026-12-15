# 参考实现 08 · Fire → Soil Fertility → Next-Season Crop Quality

## 1. 目的与不变量

本切片验证 Core 不需要知道火焰、农田或作物语义。它只组合既有的 Trigger、typed event payload field、Target Resolver、Domain Command、Agriculture Transaction、Calendar Event、Crop Processor、RNG（本例不使用随机数）和 Snapshot。

固定不变量：

1. `Combat` 只发布已提交的 `DamageResolved`，不引用 Agriculture。
2. Rule 只能读取事件事实并产生 `AddSoilAmendmentCommand`，不得直接写 Field/Aggregate。
3. `Spatial` 负责按固定 SpatialFrame 查找地块，返回稳定排序并受 `MaxTargets` 限制。
4. `Agriculture` 唯一拥有土壤肥力、阈值和作物品质状态。
5. `SeasonStarted` 是 Calendar 已提交的事实；作物每个 `(CropId, SeasonOrdinal)` 最多处理一次。
6. 保存/恢复包含规则实例、Timer/Event 队列、地块/作物权威状态、幂等账本和 Mod/Definition content hash。

## 2. Typed Combat 事件

API：`API-DOMAIN-001`（`Interfaces/API-DOMAIN-EXAMPLES.md`）。每个实际提交的伤害分量产生一条事件：

```csharp
public sealed record DamageResolved(
    ObjectRef Source,
    ObjectRef Target,
    DamageTypeId DamageType,
    Fixed64 AmountApplied,
    Fixed64 HealthDelta,
    ushort ComponentOrdinal,
    long TargetVersion,
    CausalityId Causality) : IGameEvent;
```

Payload schema：`gsr.combat.damage-resolved@1`（代码标识 `CombatEventSchemas.DamageResolved`）。事件 payload schema registry 登记：

| Field ID | RuleValueType | 规则可读 |
|---|---|---|
| `gsr.combat.damage.source` | ObjectRef | 是 |
| `gsr.combat.damage.target` | ObjectRef | 是 |
| `gsr.combat.damage.type` | EnumId | 是 |
| `gsr.combat.damage.amount-applied` | Fixed64 | 是 |
| `gsr.combat.damage.health-delta` | Fixed64 | 是 |
| `gsr.combat.damage.component-ordinal` | Int64 | 是 |

`damage.type` 解码为 `EnumIdRuleValue("gsr.damage-type", "fire")` 等；`damage.amount-applied` 是该伤害分量经过吸收/减免后实际提交的正数。多类型 DamagePacket 按 ComponentOrdinal 稳定发布多条事件，以避免规则 VM 需要解释可变长度的无类型数组。Combat Event Adapter 将 `DamageResolved.Target` 设置为 `TriggerSignal.Subject`，供 `SpatialBindingKind.EventSubject` 取得空间锚点。

## 3. Rule Definition（示例内容）

以下 YAML 是内容格式示例，不是 CLR 对象序列化格式。Mod pipeline 将其解码为 `RuleDefinition`，并经过 Schema/Definition/预算验证：

```yaml
id: sample.fire-fertilizes-soil
version: 1.0.0
scope:
  kind: world
trigger:
  kind: gsr.events.event-type
  eventType: gsr.combat.damage-resolved
  payloadSchema: gsr.combat.damage-resolved
  payloadSchemaVersion: 1
condition:
  all:
    - op: compare
      left:
        op: read_trigger_field
        schema: gsr.combat.damage-resolved
        schemaVersion: 1
        field: gsr.combat.damage.type
        resultType: EnumId
      comparison: equal
      right:
        op: enum_constant
        enumNamespace: gsr.damage-type
        value: fire
    - op: compare
      left:
        op: read_trigger_field
        schema: gsr.combat.damage-resolved
        schemaVersion: 1
        field: gsr.combat.damage.amount-applied
        resultType: Fixed64
      comparison: greater_than
      right:
        op: fixed64_constant
        raw: 0
targets:
  resolver: gsr.spatial.plots-within-radius-of-event-subject
  maxTargets: 12
  radiusQuantized: 3000
  targetKind: gsr.agriculture.plot
  binding: snapshot_at_trigger
actions:
  - kind: gsr.agriculture.add-soil-amendment
    schema: gsr.agriculture.add-soil-amendment
    schemaVersion: 1
    amountPerAppliedDamage: 0.025
    maximumPerPlot: 2.0
    inputs:
      gsr.agriculture.input.damage-amount:
        from: trigger_field
        schema: gsr.combat.damage-resolved
        schemaVersion: 1
        field: gsr.combat.damage.amount-applied
        resultType: Fixed64
      gsr.agriculture.input.damage-source:
        from: trigger_field
        schema: gsr.combat.damage-resolved
        schemaVersion: 1
        field: gsr.combat.damage.source
        resultType: ObjectRef
    gsr.agriculture.input.plot:
        from: target_object
        resultType: ObjectRef
lifecycle:
  mode: repeating
  maximumActivations: 0
budget:
  maxInstructions: 96
  maxTargets: 12
  maxCommands: 12
  maxEvents: 24
  maxCausalDepth: 4
  maxActivationsPerWindow: 32
```

> 以上规则每个 DamageResolved TriggerSignal 独立触发一次；RuleInstance 使用 `Repeating` 生命周期，每个 DamageResolved 事件可独立触发，`MaxActivationsPerWindow` 继续限制速率。条件必须由 typed AST 节点表示，不保留此 YAML 文本作为热路径执行对象。

### Action Provider / 动态输入协议

ActionNode 的 Provider 参数 payload（本例 `amountPerAppliedDamage`、`maximumPerPlot`）是 `gsr.agriculture.add-soil-amendment@1` 的强类型 DTO；动态输入 `gsr.agriculture.input.damage-amount` 与 `gsr.agriculture.input.damage-source` 是 `TriggerFieldActionValueBinding`，`gsr.agriculture.input.plot` 是 `TargetObjectActionValueBinding`。编译器校验 Action Parameter Schema；运行期 Action Planner 使用 `IRuleQueryContext.ReadTriggerField` 将两者分别解码为 `Fixed64RuleValue` / `ObjectRefRuleValue` 后才调用 Provider。目标地块通过 `TargetObjectActionValueBinding` 绑定，不从触发事件自行拼接目标 ID。

```csharp
using System;
using System.Collections.Generic;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Domains.Agriculture.Contracts;

public sealed record AddSoilAmendmentParameters(
    Fixed64 AmountPerAppliedDamage, Fixed64 MaximumPerPlot);

public interface IAddSoilAmendmentParametersCodec
{
    Result<AddSoilAmendmentParameters> Decode(ReadOnlyMemory<byte> payload, int schemaVersion);
}

public interface IStableIntegrationCommandIdentityFactory
{
    (CommandId CommandId, IdempotencyKey IdempotencyKey) Create(
        WorldId world, EventId triggerEvent, StableId ruleInstance,
        int actionOrdinal, ObjectRef target);
}

public sealed class FireToFertilityActionProvider : IRuleActionProvider
{
    private static readonly SchemaId CommandSchema = new("gsr.agriculture.add-soil-amendment");
    private readonly IAddSoilAmendmentParametersCodec _codec;
    private readonly IAgricultureCommandService _agriculture;
    private readonly IStableIntegrationCommandIdentityFactory _identityFactory;

    public ActionKindId KindId => new("gsr.agriculture.add-soil-amendment");
    public SchemaId Schema => CommandSchema;
    public int SchemaVersion => 1;

    public FireToFertilityActionProvider(IAddSoilAmendmentParametersCodec codec,
        IAgricultureCommandService agriculture,
        IStableIntegrationCommandIdentityFactory identityFactory)
    {
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _agriculture = agriculture ?? throw new ArgumentNullException(nameof(agriculture));
        _identityFactory = identityFactory ?? throw new ArgumentNullException(nameof(identityFactory));
    }

    public Result<IReadOnlyList<ICommand>> BuildCommands(ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        in RuleActionExecutionContext context)
    {
        Result<AddSoilAmendmentParameters> decoded = _codec.Decode(parameters, SchemaVersion);
        if (!decoded.IsSuccess) return Result<IReadOnlyList<ICommand>>.Failure(decoded.Error);
        if (!TryGetFixed64(inputs, "gsr.agriculture.input.damage-amount", out Fixed64 damageAmount) ||
            !TryGetObjectRef(inputs, "gsr.agriculture.input.damage-source", out ObjectRef source) ||
            !TryGetObjectRef(inputs, "gsr.agriculture.input.plot", out ObjectRef plot) ||
            plot != context.Target || context.Signal.EventId is not EventId triggerEvent)
            return Result<IReadOnlyList<ICommand>>.Failure(
                new GsrError(ErrorCode.SchemaMismatch, "Missing or invalid damage amount/source/EventId input."));

        Result<long> plotVersion = _agriculture.ReadPlotVersion(context.Target);
        if (!plotVersion.IsSuccess)
            return Result<IReadOnlyList<ICommand>>.Failure(plotVersion.Error);

        try
        {
            Fixed64 scaled = FixedMath.Multiply(damageAmount,
                decoded.Value.AmountPerAppliedDamage, FixedRoundingMode.ToEven);
            Fixed64 bounded = FixedMath.Clamp(scaled, Fixed64.Zero,
                decoded.Value.MaximumPerPlot);
            var identity = _identityFactory.Create(context.WorldId, triggerEvent,
                context.RuleInstanceId, context.ActionOrdinal, context.Target);
            var command = new AddSoilAmendmentCommand(
                identity.CommandId, CommandSchema, SchemaVersion, context.Target,
                bounded, source, plotVersion.Value,
                identity.IdempotencyKey, context.Causality);
            return Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { command });
        }
        catch (OverflowException)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(
                new GsrError(ErrorCode.ValidationFailed, "Soil amendment amount overflowed Fixed64."));
        }
    }

    private static bool TryGetObjectRef(IReadOnlyList<ResolvedActionParameter> inputs,
        string parameterId, out ObjectRef value)
    {
        foreach (ResolvedActionParameter input in inputs)
        {
            if (StringComparer.Ordinal.Equals(input.NamespacedParameterId, parameterId) &&
                input.Value is ObjectRefRuleValue objectRef)
            {
                value = objectRef.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryGetFixed64(IReadOnlyList<ResolvedActionParameter> inputs,
        string parameterId, out Fixed64 value)
    {
        foreach (ResolvedActionParameter input in inputs)
        {
            if (StringComparer.Ordinal.Equals(input.NamespacedParameterId, parameterId) &&
                input.Value is Fixed64RuleValue fixedValue)
            {
                value = fixedValue.Value;
                return true;
            }
        }
        value = Fixed64.Zero;
        return false;
    }
}
```

上述 provider 只读取经过编译器检查的 `Fixed64RuleValue`，通过 `IAgricultureCommandService` 查询当前 Plot 版本，再调用包含 Trigger EventId、RuleInstanceId、ActionOrdinal 和目标 ObjectRef 的稳定身份工厂派生幂等命令身份。它不直接写 Field/Aggregate；命令的领域校验与提交仍属于 Agriculture。`IAddSoilAmendmentParametersCodec` 必须绑定 SchemaId/Version 并以 `Result<T>` 返回解码失败。

## 4. 编译器必须执行的校验

- Trigger type 已注册，事件类型与 payload schema 绑定一致。
- `ITriggerPayloadSchemaRegistry.Get(gsr.combat.damage-resolved, 1)` 存在。
- 每个 `TriggerPayloadFieldNode` 字段存在且 `IsRuleQueryable=true`。
- AST 节点的 ExpectedType 与 payload field schema `ValueType` 完全相同。
- Enum namespace/value 可解析；ObjectRef 比较只允许同一 World。
- 目标 resolver / action provider / action schema 已注册。
- Target/Command/Event/Instruction/CausalDepth 上限均有界；预算不可由 Mod runtime 扩大。
- Action Parameter Schema 中所有必填输入存在且唯一；Binding 的 ResultType 与 Parameter ValueType 相同；TriggerField binding 的字段 schema 与 Trigger payload schema 一致。
- `DefinitionRef` 的 ContentHash、CompilerVersion、Action/Resolver/Parameter schema versions 进入 CompiledRulePlan.PlanHash。

编译失败不注册规则定义，也不创建 RuleInstance。

## 5. 单次因果链执行

```text
Combat.Resolve(DamagePacket)
  └─ Combat transaction Prepare
      ├─ Damage stages + hooks
      ├─ reserve event queue capacity for all DamageResolved events
      └─ validate target/resource versions
  └─ Commit health + combat state
  └─ Publish immutable DamageResolved batch
      └─ Event adapter builds TriggerSignal (Subject = Target)
          └─ TriggerIndex.FindCandidates(signal), sorted by RuleInstanceId
              └─ RuleEvaluator
                  ├─ decode TriggerPayloadFieldNode via schema registry
                  ├─ condition: type == fire && amountApplied > 0
                  └─ SpatialResolver.Resolve(EventSubject, radius, kind=Plot)
                      └─ stable order: (distanceSquaredQuantized, Plot.StableId)
                          └─ ActionPlanner resolves amount/source TriggerField bindings to Fixed64RuleValue/ObjectRefRuleValue
                      └─ FireToFertilityActionProvider creates typed AddSoilAmendmentCommand(s)
                              └─ CommitCoordinator executes ActionBatch
                                  └─ Agriculture.Prepare
                                      ├─ validate Plot is alive and same World
                                      ├─ validate ExpectedVersion and command idempotency
                                      ├─ compute bounded fertility delta
                                      ├─ prepare all touched FieldChunk writes
                                      └─ reserve SoilFertilityChanged / Threshold events
                                  └─ Agriculture.CommitAtomically(Field chunks + Plot version)
                                  └─ publish SoilFertilityChanged and optional ThresholdCrossed
```

动作使用的实际肥力增量（由 typed Action input 绑定读取事件中的 `AmountApplied`）：

`delta = min(AmountApplied * AmountPerAppliedDamage, MaximumPerPlot)`。

所有计算使用 `Fixed64` checked arithmetic；若中间运算溢出，农业事务 Prepare 失败，Field/Plot/事件均不提交。相同 `DamageResolved.EventId + RuleInstanceId + Plot.ObjectRef` 派生幂等键，重复投递不能重复施肥。跨 Chunk 目标集合要求全组原子时，必须使用 `IFieldStore.CommitAtomically`；若业务允许每块独立提交，则命令分批且每批有独立结果，不得宣称整批原子。

## 6. 阈值与季节品质结算

农业在肥力提交前读取旧值和新值。只有 `previous < threshold && current >= threshold` 时产生对应 `SoilFertilityThresholdCrossed`。事件仅供规则/诊断消费，不启动作物结算；季节边界由 Calendar 负责。

Calendar 在确定性 `CalendarBoundary` 到期后提交 `SeasonStarted(CalendarId, SeasonId, SeasonOrdinal, StartGameTime)`。Integration 层的 `SeasonStartedAgricultureHandler` 将 Calendar DTO 映射为 `ProcessCropSeasonCommand(CalendarKey, SeasonKey, SeasonOrdinal)`；Agriculture 不引用 CalendarWeather 程序集。农业 Crop Processor 查询本季待处理 Crop，读取 Plot 当前 Fertility 和 Crop Definition 的 `BaseQuality/FertilitySensitivity`，调用已登记的纯函数 `ICropQualityCalculator`。参考夹具公式（只属于 sample，不是 Core 公共规则）：

```text
fertilityBonus = clamp((soilFertility - 1.0) * fertilitySensitivity, -0.10, +0.20)
quality = clamp(baseQuality + fertilityBonus, 0.0, 1.0)
```

`CommitCropQuality` 使用 `ExpectedCropVersion`、`CalendarKey + SeasonOrdinal` 幂等键提交 `Quality` 和 `LastProcessedSeasonKey/Ordinal`。同一季节事件重复消费不会重复处理；若肥力在 SeasonStarted 之后变化，影响下一次由定义声明的结算季，不回写已提交季节结果。

### Calendar → Agriculture Adapter（只在 Integration 程序集）

```csharp
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.Agriculture.Contracts;

public interface ISeasonCommandIdentityFactory
{
    (CommandId CommandId, IdempotencyKey IdempotencyKey) Create(
        WorldId world, EventId eventId, string calendarKey, long seasonOrdinal);
}

public sealed class SeasonStartedAgricultureHandler : IEventHandler<SeasonStarted>
{
    private readonly ISeasonCommandIdentityFactory _identityFactory;

    public SeasonStartedAgricultureHandler(ISeasonCommandIdentityFactory identityFactory)
        => _identityFactory = identityFactory;

    public Result<Unit> Handle(in SeasonStarted gameEvent,
        in EventHandlingContext context, ICommandProposalSink output)
    {
        string calendarKey = gameEvent.Calendar.Value;
        string seasonKey = gameEvent.Season.Value;
        var identity = _identityFactory.Create(context.WorldId, context.EventId,
            calendarKey, gameEvent.SeasonOrdinal);
        var command = new ProcessCropSeasonCommand(identity.CommandId,
            AgricultureCommandSchemas.ProcessCropSeason,
            AgricultureCommandSchemas.ProcessCropSeasonVersion,
            calendarKey, seasonKey, gameEvent.SeasonOrdinal,
            identity.IdempotencyKey, context.Causality);
        return output.Add(command);
    }
}
```

此适配器只能存在于 `Gsr.Integrations.CombatAgriculture`，不能放入 Agriculture 项目。Command identity 由 EventId + CalendarKey + SeasonOrdinal 稳定派生；相同 SeasonStarted 重投不会再次处理作物。

## 7. 存档/恢复与内容升级

必须保存：World tick/time domains、Combat 后续逻辑实例（若存在）、未消费 EventEnvelope/sequence、RuleInstance + versioned StatePayload/OwnedResources、Field/Plot state、CropInstance、SeasonOrdinal、Timer、Idempotency ledger、ContentSetHash、Mod manifest/hash 和相关 opaque extensions。

恢复顺序遵守 `09-Save-and-Recovery.md`：先恢复主记录和 StableId 目录；再解析 ObjectRef、重建 Spatial/Relation/Rule/Timer 索引；校验 Definition/Action/Resolver schema；最后验证队列游标和幂等账本，再激活 World。引用/定义缺失时遵循 Required/Optional policy；不得将无法解析的 DamageResolved payload 静默解释为其他 schema。

## 8. 必测场景

1. 火焰伤害实际量大于零，范围内 2 个 Plot，各获得确定增量。
2. 同一位置目标有 fire + physical 两条分量事件，只 fire 触发规则。
3. 火焰伤害被完全吸收（无 DamageResolved 正伤害事件），不施肥。
4. 事件重复投递，幂等账本阻止重复施肥。
5. 半径边界等距 Plot 按 StableId 稳定排序，超过 MaxTargets 诊断截断。
6. Plot 销毁/ExpectedVersion 冲突/Field Chunk 版本冲突/事件容量不足，保证无半提交。
7. 肥力跨阈值发且只发一次阈值事件。
8. 不跨阈值不发 ThresholdCrossed。
9. 季节事件重复投递不会重复更新 Crop；季节编号递增则更新一次。
10. 保存后恢复，在下一季续跑与不中断运行的 StateHash 相同。
11. 修改 Mod `AmountPerAppliedDamage` 后结果改变；Core/Combat/Agriculture 公共 API 不因案例增加专用接口。

关联：`API-DOMAIN-001/004/005`（通过 Integration Adapter 解耦）、`API-RULE-001..004`、`API-SPAT-001`、`API-FIELD-001`、`API-PERSIST-001/002`；任务 `INTEG-001`；测试 `E2E-FIRE-001`；验收 `AC-009`。
