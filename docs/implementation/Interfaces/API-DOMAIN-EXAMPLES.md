# API 契约 · Domain 示例端口

这些示例显示领域 API 应如何组织；它们不是要求 Core 引入各领域语义。程序集：`Gsr.Domains.*`，跨域组合放 `Gsr.Integrations.*`。

## API-DOMAIN-001 · Combat Damage Pipeline

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;

namespace Gsr.Domains.Combat.Contracts;

public readonly record struct DamageTypeId(string Value);
public static class CombatEventSchemas
{
    public static SchemaId DamageResolved { get; } = new("gsr.combat.damage-resolved");
    public const int DamageResolvedVersion = 1;
}
// One event per committed damage component. Mixed damage therefore remains queryable
// with a static payload schema; ComponentOrdinal is stable within the damage transaction.
public sealed record DamageResolved(ObjectRef Source, ObjectRef Target, DamageTypeId DamageType,
    Fixed64 AmountApplied, Fixed64 HealthDelta, ushort ComponentOrdinal,
    long TargetVersion, CausalityId Causality) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.combat.damage-resolved");
}
public sealed record DamageComponent(DamageTypeId Type, Fixed64 RawAmount, Fixed64 Penetration);
public sealed record DamagePacket(ObjectRef Source, ObjectRef Target,
    IReadOnlyList<DamageComponent> Components, CausalityId Causality,
    ObjectRef? AttackSource, int TransferDepth);
public sealed record DamageBreakdown(ObjectRef Target, Fixed64 TotalBeforeMitigation,
    Fixed64 TotalAfterMitigation, Fixed64 HealthDelta,
    IReadOnlyList<DamageStageResult> Stages);
public sealed class DamageComponentsBuffer
{
    public IReadOnlyList<DamageComponent> Items { get; }
    public Result<Unit> Replace(DamageTypeId type, Fixed64 amount);
    public Result<Unit> Add(DamageComponent component);
}
public sealed record DamageResolutionContext(DamagePacket Packet,
    DamageComponentsBuffer Components, int StageIndex, int MaxTransferDepth);
public enum DamageStage : byte { TargetValidation = 0, HitResolution = 10, PreDamage = 20, RedirectAndShare = 30, Mitigation = 40, ShieldAbsorbReflect = 50, HealthResourceCommit = 60, LethalIntercept = 70, DeathCommit = 80, PublishEvents = 90 }
public sealed record DamageStageResult(DamageStage Stage, Fixed64 Before, Fixed64 After, string Decision);
public sealed record CombatReadContext(long Tick, CausalityId Causality);
public sealed record DamageResult(bool Succeeded, DamageBreakdown? Breakdown, ErrorCode ErrorCode, string? Reason);

public interface IDamageStageHook
{
    string HookId { get; }
    DamageStage Stage { get; }
    int Priority { get; }
    Result<Unit> Apply(DamageResolutionContext context);
}
public interface ICombatService
{
    DamageResult Resolve(DamagePacket packet, in CombatReadContext context);
}
```

DamageStage 固定：TargetValidation、HitResolution、PreDamage、RedirectAndShare、Mitigation、ShieldAbsorbReflect、HealthResourceCommit、LethalIntercept、DeathCommit、PublishEvents。Hook 只能改当前 stage 授权字段；不允许写 Agriculture/Inventory。失败回滚本伤害事务。

`DamageResolved` 是已提交事实：每个实际提交的 DamageComponent 发一条事件（包含零实际伤害的组件由 Combat 定义统一为不发事件），事件队列使用稳定 `ComponentOrdinal`。事件序列化使用 `CombatEventSchemas.DamageResolved` v1。对应 `TriggerPayloadSchemaDefinition` 必须在 Rule compiler 使用的 `ITriggerPayloadSchemaRegistry` 中注册字段表。规则可读取字段 `gsr.combat.damage.source`（ObjectRef）、`gsr.combat.damage.target`（ObjectRef）、`gsr.combat.damage.type`（EnumId，namespace=`gsr.damage-type`）、`gsr.combat.damage.amount-applied`（Fixed64）、`gsr.combat.damage.health-delta`（Fixed64）和 `gsr.combat.damage.component-ordinal`（Int64）。Event adapter 将 `Target` 同时设置为 `TriggerSignal.Subject`，供 `SpatialBindingKind.EventSubject` 使用；事件 payload 是唯一权威字段来源，Subject 仅是目标解析快捷入口。


## API-DOMAIN-002 · Skill Cast State Machine

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Transactions;
using Gsr.Time.Contracts;

namespace Gsr.Domains.Skills.Contracts;

public enum CastState : byte { Requested = 0, Validating = 1, Windup = 2, Channeling = 3, Released = 4, Recovery = 5, Completed = 6, Interrupted = 7, Cancelled = 8, Failed = 9 }
public sealed record CastRequest(ObjectRef Caster, DefinitionRef Skill, IReadOnlyList<ObjectRef> Targets, CausalityId Causality);
public sealed record CastInstance(StableId CastId, ObjectRef Caster,
    DefinitionRef Skill, IReadOnlyList<ObjectRef> TargetSnapshot,
    CastState State, long StartedTick, long StateSinceTick,
    TimePoint? CompletionDue, IReadOnlyList<ReservationToken> ResourceReservations,
    int StateSchemaVersion, ReadOnlyMemory<byte> StatePayload);
public interface ISkillCastService
{
    Result<StableId> RequestCast(CastRequest request);
    Result<Unit> Interrupt(StableId castId, string reason);
    Result<Unit> Cancel(StableId castId, string reason);
    Result<CastInstance> GetCast(StableId castId);
}
```

资源扣除、Cast 状态转移与 Release Event 必须在一个领域事务中一致；资源 Reservation Token 未 commit 时不得产生已释放技能事件。

## API-DOMAIN-003 · Projectile

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Messages;
using Gsr.Spatial.Contracts;

namespace Gsr.Domains.Projectiles.Contracts;

public sealed record ProjectileSpawnCommand(CommandId Id, SchemaId Schema, int SchemaVersion,
    DefinitionRef Definition, ObjectRef Owner, ObjectRef? Target, SpatialAnchor Position,
    SpatialCoordinate Velocity, CausalityId Causality) : ICommand;
public sealed record ProjectileState(StableId ProjectileId, DefinitionRef Definition,
    ObjectRef Owner, ObjectRef? Target, SpatialAnchor Position,
    SpatialCoordinate Velocity, TimeDomainId TimeDomain, long LaunchTick, long AgeUnits,
    long RemainingLifetimeUnits, RngStateDto RngState,
    int StateSchemaVersion, ReadOnlyMemory<byte> StatePayload);
public interface IProjectileService
{
    Result<StableId> Spawn(ProjectileSpawnCommand command);
    Result<Unit> Retire(StableId projectileId, string reason);
    Result<ProjectileState> Get(StableId projectileId);
}
```

高频位置/速度可存 SoA，逻辑状态由 Projectile Registry 持有；Snapshot 要合并输出逻辑对象，不保存 RuntimeHandle/碰撞代理指针。

## API-DOMAIN-004 · Calendar/Weather

```csharp
using Gsr.Abstractions.Results;
using Gsr.Time.Contracts;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Events.Contracts;

namespace Gsr.Domains.CalendarWeather.Contracts;

public readonly record struct CalendarId(string Value);
public readonly record struct SeasonId(string Value);
public sealed record CalendarDate(long Year, int DayOfYear, int TickOfDay);
public sealed record CalendarDefinition(CalendarId Id, int DaysPerYear, IReadOnlyList<(SeasonId Season, int StartDay)> Seasons, int TicksPerDay);
public sealed record SeasonBoundary(CalendarId Calendar, SeasonId Season, long StartGameTime);
public sealed record SeasonStarted(CalendarId Calendar, SeasonId Season, long SeasonOrdinal,
    long StartGameTime) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.calendar.season-started");
}
public interface ICalendarService
{
    CalendarDate GetDate(CalendarId calendar);
    Result<Unit> RegisterCalendar(CalendarDefinition definition);
    IReadOnlyList<SeasonBoundary> GetUpcomingBoundaries(CalendarId calendar, int maxCount);
}
```

Calendar 从 GameTime/固定逻辑单位映射，不以 wall clock 计算；跨季事件以 Timer/CalendarBoundary 产生并具有稳定序号。Season boundary commit 后发布 `SeasonStarted`，同一 `(CalendarId, SeasonOrdinal)` 幂等，重复恢复不会重复结算。

## API-DOMAIN-005 · Agriculture

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;

namespace Gsr.Domains.Agriculture.Contracts;

public sealed record AddSoilAmendmentCommand(CommandId Id, SchemaId Schema, int SchemaVersion,
    ObjectRef Plot, Fixed64 Amount, ObjectRef? Source, long ExpectedVersion,
    IdempotencyKey IdempotencyKey, CausalityId Causality) : ICommand;
public sealed record SoilFertilityChanged(ObjectRef Plot, Fixed64 Previous,
    Fixed64 Current, long NewVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.agriculture.soil-fertility-changed");
}
public sealed record SoilFertilityThresholdCrossed(ObjectRef Plot, string ThresholdId,
    Fixed64 Previous, Fixed64 Current, long NewVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.agriculture.soil-fertility-threshold-crossed");
}
public static class AgricultureCommandSchemas
{
    public static SchemaId ProcessCropSeason { get; } = new("gsr.agriculture.process-crop-season");
    public const int ProcessCropSeasonVersion = 1;
}
public sealed record ProcessCropSeasonCommand(CommandId Id, SchemaId Schema, int SchemaVersion,
    string CalendarKey, string SeasonKey, long SeasonOrdinal,
    IdempotencyKey IdempotencyKey, CausalityId Causality) : ICommand;
public sealed record CropQualityInput(ObjectRef Plot, StableId CropId,
    DefinitionRef CropDefinition, string CalendarKey, string SeasonKey, long SeasonOrdinal,
    Fixed64 BaseQuality, Fixed64 SoilFertility, Fixed64 FertilitySensitivity,
    long PlotVersion, long CropVersion);
public sealed record CropQualityResult(Fixed64 Quality, string CalculatorId,
    int CalculatorVersion, string ExplanationCode);
public interface ICropQualityCalculator
{
    string CalculatorId { get; }
    int CalculatorVersion { get; }
    Result<CropQualityResult> Calculate(in CropQualityInput input); // pure, deterministic
}
public sealed record CropInstance(StableId CropId, ObjectRef Plot,
    DefinitionRef CropDefinition, string GrowthStageId, string CalendarKey,
    string LastProcessedSeasonKey, long LastProcessedSeasonOrdinal,
    Fixed64 Quality, long Version);
public interface IAgricultureCommandService
{
    CommandResult AddSoilAmendment(in AddSoilAmendmentCommand command, in CommandContext context);
    Result<CropInstance> GetCrop(StableId cropId);
    Result<Fixed64> ReadSoilFertility(ObjectRef plot);
    Result<long> ReadPlotVersion(ObjectRef plot);
    CommandResult ProcessCropSeason(in ProcessCropSeasonCommand command, in CommandContext context);
    Result<Unit> CommitCropQuality(StableId cropId, long expectedCropVersion,
        CropQualityResult result, string calendarKey, string processedSeasonKey,
        long seasonOrdinal, IdempotencyKey key);
}
```

农业模块拥有土壤肥力/地块状态/作物阶段与品质权威数据。Rule 只能发送 AddSoilAmendmentCommand；Calendar 只产生 Season Event；Crop Processor 使用注册的确定性 `ICropQualityCalculator`，并通过 `CommitCropQuality` 的 ExpectedVersion + IdempotencyKey 防止重复季节处理。阈值穿越事件仅在一次成功提交内从未越阈到越阈时发出；事件不负责修改地块。

## API-DOMAIN-006 · Inventory

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Transactions;

namespace Gsr.Domains.Economy.Contracts;

public sealed record ItemStackKey(DefinitionRef ItemDefinition, string QualityKey);
public sealed record InventoryItemBalance(ItemStackKey Stack, Fixed64 OnHand, Fixed64 Reserved);
public sealed record InventorySnapshot(ObjectRef Inventory, long Version,
    Fixed64 Capacity, IReadOnlyList<InventoryItemBalance> Items);
public interface IInventoryService
{
    Result<InventorySnapshot> Read(ObjectRef inventory);
    Result<ReservationToken> Reserve(ObjectRef inventory, ItemStackKey stack,
        Fixed64 quantity, long expectedVersion, long expiresAtTick, IdempotencyKey key);
    Result<Unit> CommitReservation(ReservationToken token, IdempotencyKey key);
    Result<Unit> ReleaseReservation(ReservationToken token, IdempotencyKey key);
}
```

数量单位须匹配 Item Definition；不可只用 Inventory 的当前总量代表每种 Item 的库存。真实实现需要 `ItemStackKey` 与资源品类索引，以上 API 只是表达事务入口。


## API-DOMAIN-007 · Organization Aggregate 与 Relation/Rule 连接

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Messages;
using Gsr.Relations.Contracts;
using Gsr.Events.Contracts;

namespace Gsr.Domains.Organization.Contracts;

public enum OrganizationState : byte { Active = 1, Closing = 2, Dissolved = 3, Archived = 4 }
public sealed record OrganizationPolicy(DefinitionRef Definition, RelationTypeId MembershipRelation,
    bool AllowSelfJoin, int MaximumMembers, SchemaId StateSchema, int StateSchemaVersion);
public sealed record OrganizationSnapshot(ObjectRef Organization, DefinitionRef Policy,
    OrganizationState State, long Version, int StateSchemaVersion, ReadOnlyMemory<byte> StatePayload);
public sealed record CreateOrganizationCommand(CommandId Id, SchemaId Schema, int SchemaVersion,
    ObjectRef Organization, DefinitionRef Policy, ObjectRef Founder, IdempotencyKey IdempotencyKey, CausalityId Causality) : ICommand;
public sealed record SetOrganizationPolicyCommand(CommandId Id, SchemaId Schema, int SchemaVersion,
    ObjectRef Organization, DefinitionRef Policy, long ExpectedVersion, IdempotencyKey IdempotencyKey, CausalityId Causality) : ICommand;
public sealed record DissolveOrganizationCommand(CommandId Id, SchemaId Schema, int SchemaVersion,
    ObjectRef Organization, long ExpectedVersion, IdempotencyKey IdempotencyKey, CausalityId Causality) : ICommand;
public sealed record OrganizationMemberAdded(ObjectRef Organization, ObjectRef Member, long RelationVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.organization.member-added");
}
public sealed record OrganizationMemberRemoved(ObjectRef Organization, ObjectRef Member, long RelationVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.organization.member-removed");
}

public interface IOrganizationService
{
    Result<OrganizationSnapshot> Get(ObjectRef organization);
    Result<Unit> Create(in CreateOrganizationCommand command);
    Result<Unit> SetPolicy(in SetOrganizationPolicyCommand command);
    Result<Unit> Dissolve(in DissolveOrganizationCommand command);
}
```

Organization Aggregate owns policy/governance/versioned private state; membership edges belong exclusively to `IRelationService` using `MembershipRelation`. It must not duplicate forward/reverse membership tables. Organization is a valid `RuleScopeKind.Organization` anchor. Member added/removed events publish only after the relation transaction and aggregate version update succeed. Dissolution first changes state to Closing, rejects new membership commands, then applies explicit policy to member edges/rule instances/modifiers before Archived/Dissolved.

## API-DOMAIN-008 · Status Effect Lifecycle

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Commands;
using Gsr.Time.Contracts;
using Gsr.Attributes.Contracts;

namespace Gsr.Domains.StatusEffects.Contracts;

public readonly record struct EffectInstanceId(StableId Value);
public enum EffectStackPolicy : byte { Stack = 1, RefreshDuration = 2, ReplaceWeakest = 3, ReplaceOldest = 4, Ignore = 5, MergePayload = 6 }
public enum EffectInstanceState : byte { Active = 1, Retiring = 2, RepairRequired = 3, Removed = 4 }
public sealed record StatusEffectDefinition(DefinitionRef Definition, string EffectKindId,
    TimeDuration? Duration, EffectStackPolicy StackPolicy,
    int MaximumStacks, IReadOnlyList<string> DispelTags, IReadOnlyList<string> ImmunityTags,
    SchemaId PayloadSchema, int PayloadSchemaVersion);
public sealed record StatusEffectInstance(EffectInstanceId Id, DefinitionRef Definition,
    ObjectRef Source, ObjectRef Target, TimePoint AppliedAt, TimePoint? ExpiresAt,
    EffectInstanceState State, int StackCount, SchemaId StateSchema, int StateSchemaVersion,
    ReadOnlyMemory<byte> StatePayload, IReadOnlyList<OwnedResourceKey> OwnedResources, long Version);
public sealed record ApplyStatusEffectRequest(DefinitionRef Definition, ObjectRef Source,
    ObjectRef Target, ReadOnlyMemory<byte> Payload, CausalityId Causality, IdempotencyKey IdempotencyKey);
public interface IEffectResourceInstallTransaction : IDisposable
{
    Result<OwnedResourceKey> StageModifier(ModifierRecord modifier);
    Result<OwnedResourceKey> StageTimer(TimerRecord timer);
    Result<OwnedResourceKey> StageSubscription(EffectTriggerSubscription subscription);
    Result<IReadOnlyList<OwnedResourceKey>> Prepare();
    Result<Unit> Commit();
    Result<Unit> Rollback();
}
public interface IEffectResourceInstaller
{
    Result<IEffectResourceInstallTransaction> Begin(StableId ownerInstanceId, IdempotencyKey idempotencyKey);
}
public interface IEffectResourceCleanup
{
    Result<Unit> Remove(OwnedResourceKey key); // 按 ResourceKindId 分派至 owning service，必须幂等
}
public sealed record EffectTriggerSubscription(string TriggerKindId, SchemaId Schema,
    int SchemaVersion, ReadOnlyMemory<byte> Payload);
public sealed record EffectApplyContext(StatusEffectInstance Instance, TimePoint Now,
    CausalityId Causality, IEffectResourceInstallTransaction Resources);
public sealed record EffectRemoveContext(StatusEffectInstance Instance, TimePoint Now,
    string Reason, IEffectResourceCleanup Resources);
public sealed record EffectInstallResult(ReadOnlyMemory<byte> StatePayload, int StateSchemaVersion);

public interface IStatusEffectHandler
{
    string EffectKindId { get; }
    Result<EffectInstallResult> Apply(in EffectApplyContext context);
    Result<Unit> Remove(in EffectRemoveContext context);
}
public interface IStatusEffectService
{
    Result<StatusEffectInstance> Apply(in ApplyStatusEffectRequest request);
    Result<Unit> Remove(EffectInstanceId effectId, string reason);
    Result<int> Dispel(ObjectRef target, IReadOnlyList<string> matchingTags, int maximumCount);
    Result<int> ExpireDue(TimeDomainId domain, long nowUnits, int maximumCount);
    Result<StatusEffectInstance> Get(EffectInstanceId effectId);
}
```

Effect 是独立领域实例，不等同 Modifier 列表。Handler 只能通过注入的 `IEffectResourceInstallTransaction` 安装资源；`Stage*` 只生成暂存意图，`Prepare` 校验所有 owner 端口并返回将登记的 `OwnedResourceKey`，此时不改变权威状态。Effect Service 将实例 DTO 更新与所有资源 participant enlist 到同一 CommitCoordinator 事务；只有全部 Prepare 成功后才统一 Commit。任一 Prepare 失败必须 Rollback 所有暂存意图；Commit 过程中出现不可恢复 participant 错误则 World Faulted，保留事务诊断。安装器返回的 `OwnedResourceKey` 必须被 Effect Service 记录进实例清单。清理只能通过 `IEffectResourceCleanup` 分派给资源的 owning service，不能直接操作其他模块内部存储。移除顺序固定为 Active→Retiring→逐项幂等清理→Removed；任一清理失败保留 RepairRequired 和未完成清单，不能先删实例再丢失资源引用。重复 Remove/Dispel 必须幂等。`Apply` 必须在同一 Effect transaction 中完成免疫检查、叠层策略、实例状态与资源安装；成功后才发布事件。
