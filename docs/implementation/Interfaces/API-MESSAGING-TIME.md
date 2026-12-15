# API 契约 · Command / Event / Time / Timer

API IDs：`API-CORE-004`、`API-EVT-001`、`API-TIME-001/002`。Command 基础类型位于 Abstractions；EventId/EventTypeId/TimeDomainId 位于 `Gsr.Abstractions.Messages`；实现需显式引用 `Gsr.Events.Contracts`、`Gsr.Time.Contracts`。

## API-CORE-004 · Command

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Scheduling.Contracts;

namespace Gsr.Runtime.Commands;

public sealed record CommandEnvelope(
    CommandId CommandId, WorldId WorldId, long TargetTick,
    string IssuerId, IdempotencyKey IdempotencyKey,
    long? ExpectedVersion, CausalityId Causality,
    SchemaId Schema, int SchemaVersion, ReadOnlyMemory<byte> Payload);

// ICommand/CommandId/CausalityId/IdempotencyKey/CommandOrderKey 定义于 Gsr.Abstractions.Commands。

public interface ICommandHandler<in TCommand> where TCommand : ICommand
{
    CommandResult Handle(in TCommand command, in CommandContext context);
}

public sealed record CommandContext(
    WorldId WorldId, long Tick, string IssuerId,
    CausalityId Causality, bool IsCommitAuthorized);

public sealed record CommandResult(
    CommandId CommandId, bool Accepted, ErrorCode ErrorCode,
    string? Reason, long? NewVersion, IReadOnlyList<EventEnvelope> Events);

public sealed record CommitBatchResult(long Tick, int AcceptedCount, int RejectedCount,
    IReadOnlyList<CommandResult> Results, IReadOnlyList<EventId> PublishedEvents);

public interface ICommitCoordinator
{
    CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers);
}
```

`ICommandHandler<T>` 只由 CommitCoordinator 在授权上下文调用。领域 Handler 可以调用本 Domain 的私有事务服务；不能调用其他领域的存储私有方法。Payload 在执行 API 中优先使用强类型 Command；Envelope bytes 只用于边界/日志/序列化。

## API-EVT-001 · Immutable Event

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Serialization;

namespace Gsr.Events.Contracts;

public sealed record EventEnvelope(
    EventId Id, EventTypeId Type, WorldId World,
    long SimulationTick, TimeDomainId TimeDomain,
    long DomainTimestamp, ObjectRef? Source,
    CausalityId Causality, EventId? ParentEvent,
    ushort CausalDepth, uint Sequence, SchemaId Schema, int SchemaVersion,
    ReadOnlyMemory<byte> Payload);

public readonly record struct EventOrderKey(
    long DueTick, int EventClassOrder, int Priority,
    ushort CausalDepth, StableId SourceStableId,
    uint Sequence, EventId EventId);

public sealed record EventHandlingContext(
    WorldId WorldId, long Tick, EventId EventId, TimeDomainId TimeDomain,
    CausalityId Causality, EventId? ParentEvent, ushort CausalDepth,
    ushort CausalRound, int RemainingCommandBudget);

public interface IEventHandler<in TEvent> where TEvent : IGameEvent
{
    Result<Unit> Handle(in TEvent gameEvent, in EventHandlingContext context,
        ICommandProposalSink output);
}
public interface IGameEvent { EventTypeId TypeId { get; } }

public interface IEventCapacityReservation : IDisposable
{
    ushort CausalRound { get; }
    IReadOnlyList<uint> ReservedSequences { get; }
    Result<Unit> Publish(IReadOnlyList<EventEnvelope> events); // exactly ReservedSequences.Count; must not fail for capacity
    Result<Unit> Release(); // rollback/uncommitted transaction path; idempotent
}
public interface IEventPublicationPort
{
    Result<IEventCapacityReservation> ReserveCapacity(int eventCount, ushort causalRound); // CommitCoordinator-only capability
}
public interface IEventQueue
{
    IReadOnlyList<EventEnvelope> DequeueBatch(int maxCount, ushort causalRound);
    int Count { get; }
}

public interface IEventDispatcher
{
    DispatchResult DispatchRound(long tick, ushort causalRound, int maxEvents);
}
```

事件 DTO 必须不可变；`ReadOnlyMemory<byte>` 只承载已 schema 版本化 Payload，调用者不可修改底层 buffer。`Source=null` 只允许定义明确的 World/System Event。Event Handler 仅能通过 `ICommandProposalSink` 提交类型化命令提案，不得到 IntentBuffer 内部或 Commit API。`Handle` 返回 `Result<Unit>`；proposal 被拒绝必须传播给当前 Handler Batch，由 Dispatcher 按事件类型的失败策略处理，禁止吞掉 Add 失败。`IEventPublicationPort` 只注入 CommitCoordinator/Domain Transaction：Prepare 阶段预留事件容量与 Sequence，Commit 阶段才 Publish；事务失败必须 Release。这样关键事件队列满会在领域状态提交前拒绝操作，避免出现“状态已变但事实事件丢失”。Handler 不持有此发布端口。

## API-TIME-001 · Time Domain

```csharp
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;

namespace Gsr.Time.Contracts;

public readonly record struct SimulationTick(long Value);
public readonly record struct RationalRate(long Numerator, long Denominator);
public enum TimeDomainPausePolicy : byte { Freeze = 1, Continue = 2 }

public sealed record TimeDomainState(
    TimeDomainId Id, long ElapsedUnits, long Remainder,
    RationalRate Rate, bool IsPaused, TimeDomainPausePolicy PausePolicy,
    long LastAdvancedTick);

public interface ITimeService
{
    SimulationTick CurrentTick { get; }
    Result<TimeDomainState> GetDomain(TimeDomainId id);
    Result<Unit> AdvanceTo(SimulationTick tick);
    Result<Unit> SetRate(TimeDomainId id, RationalRate rate);
    Result<Unit> SetPaused(TimeDomainId id, bool paused);
    long ConvertDurationToDomainUnits(TimeDomainId id, long durationUnits);
}
```

RationalRate 要求 numerator >=0, denominator >0，创建时约分；内部使用 Int128 中间运算并持久化 remainder，防止浮点累积。SimulationTick 不随某个局部 Domain Pause 回退。

## API-TIME-002 · Timer

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Time.Contracts;

public readonly record struct TimerId(StableId Value);
public readonly record struct TimerKindId(string Value);
public enum TimerRepeatPolicy : byte { OneShot = 1, FixedRate = 2, FixedDelay = 3 }
public enum TimerCatchUpPolicy : byte { CatchUp = 1, Skip = 2, Coalesce = 3 }

public sealed record TimerRecord(
    TimerId Id, ObjectRef? Owner, TimerKindId TimerKind,
    TimeDomainId Domain, long DueUnits, long? PeriodUnits,
    TimerRepeatPolicy RepeatPolicy, TimerCatchUpPolicy CatchUpPolicy,
    SchemaId Schema, int SchemaVersion, ReadOnlyMemory<byte> Payload,
    bool PauseWithOwner, int Sequence);

public interface ITimerService
{
    Result<TimerId> Schedule(TimerRecord timer);
    Result<Unit> Cancel(TimerId timerId);
    IReadOnlyList<TimerRecord> PopDue(TimeDomainId domain, long nowUnits, int maxCount);
    Result<Unit> Restore(TimerRecord timer);
}
```

Timer 不保存委托/Task。TimerKind 解析成注册 Handler 或 EventType；到期后生成事件/唤醒信号。Owner 销毁时按 TimerKind 的 OwnerMissingPolicy 清除、转移或保留为 World Timer。


`Gsr.Abstractions.Messages.TimePoint` 比较/相减前必须确认 `Domain` 相同；不同 TimeDomain 的 Units 不可直接比较。跨域转换必须调用 `ITimeService` 的显式转换函数。任何到期字段都必须携带 TimeDomain 身份，不得把裸 `long` 解释为跨系统通用的时间戳。
