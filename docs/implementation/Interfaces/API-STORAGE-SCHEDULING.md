# API 契约 · Storage / Scheduler / Commit

API IDs：`API-STORE-001`、`API-SCHED-001..003`。实现文件需显式 using `Gsr.Abstractions.Identity`、`Gsr.Abstractions.Results`、`Gsr.Abstractions.Commands`、`Gsr.Abstractions.Numerics`。

## API-STORE-001 · Entity Store

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Storage.Abstractions;

public readonly record struct ComponentTypeId(string Value);

public interface IEntityStore
{
    ulong WorldEpoch { get; }
    Result<RuntimeHandle> CreateEntity(StableId stableId); // 返回含 WorldEpoch/Generation 的 RuntimeHandle，仅由提交器调用
    Result<Unit> DestroyEntity(RuntimeHandle entity);
    bool IsAlive(RuntimeHandle entity);
    Result<T> Read<T>(RuntimeHandle entity) where T : struct, IComponentData;
    Result<Unit> Set<T>(RuntimeHandle entity, in T value) where T : struct, IComponentData;
    Result<Unit> Remove<T>(RuntimeHandle entity) where T : struct, IComponentData;
    IReadOnlyList<RuntimeHandle> Query(QueryDescriptor descriptor); // 稳定按 StableId 排序
    Result<Unit> ApplyStructuralChanges(EntityCommandBuffer buffer);
}

public interface IComponentData { }

public sealed record QueryDescriptor(IReadOnlyList<ComponentTypeId> AllOf,
    IReadOnlyList<ComponentTypeId> NoneOf);

public sealed class EntityCommandBuffer
{
    public Result<Unit> Create(StableId stableId);
    public Result<Unit> Destroy(StableId stableId);
    public Result<Unit> Set<T>(StableId stableId, in T component) where T : struct, IComponentData;
    public Result<Unit> Remove<T>(StableId stableId) where T : struct, IComponentData;
}
```

说明：上面是适配层的逻辑接口骨架；实际实现可将查询结果迭代器改为无分配 Enumerator，但不能改变“只读查询/结构变更缓冲/稳定逻辑实体 ID”的语义。所有 Component TypeId 由 Registry 分配稳定 ID；不以 CLR hash 保存。`Set/Remove` 只能在提交权限上下文中执行。

## API-SCHED-001 · Processor Descriptor

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Time.Contracts;

namespace Gsr.Scheduling.Contracts;

public enum ProcessorPhase : byte
{
    InputFreeze = 0, TimeAdvance = 10, TimerDelivery = 20,
    DomainPreUpdate = 30, DomainResolve = 40, Commit = 50,
    CausalEvents = 60, LifecycleMaintenance = 80,
    InvariantCheck = 90
}

public enum AccessMode : byte { Read = 1, Write = 2 }
public enum ProcessorFailurePolicy : byte { FaultWorld = 1, DisableProcessor = 2, AbortTick = 3 }
public enum DeterminismClass : byte { Deterministic = 1, DeterministicWithinHost = 2, NonAuthoritative = 3 }

public readonly record struct ResourceAccessKey(string ResourceKindId, string ScopeKey, string ResourceKey);
public readonly record struct ResourceAccess(ResourceAccessKey Key, AccessMode Mode);

public sealed record ProcessorDescriptor(
    string SystemId,
    string ProcessorId,
    ProcessorPhase Phase,
    IReadOnlyList<ResourceAccess> Accesses,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    TimeDomainId TimeDomainId,
    int FrequencyTicks,
    bool CanRunInParallel,
    DeterminismClass Determinism,
    ProcessorFailurePolicy FailurePolicy,
    int MaxCommands,
    int MaxEvents);

public sealed record TickReadSnapshot(WorldId WorldId, ulong WorldEpoch, long Tick, long Generation);
public sealed record ProcessorContext(TickReadSnapshot Snapshot, SimulationTick Tick,
    IReadOnlyList<ICommand> FrozenExternalCommands);

public interface ISimulationProcessor
{
    ProcessorDescriptor Descriptor { get; }
    void Execute(in ProcessorContext context, IntentBuffer output);
}
```

`ProcessorContext` 提供 immutable `TickReadSnapshot`、Tick/TimeDomain 值、Query Port 和处理器自有 RNG 访问口；不提供 mutable World。`Execute` 必须同步返回；异步 IO 不允许作为 Processor `await`。

## API-SCHED-002 · Schedule Plan

```csharp
public sealed record ScheduleNode(string ProcessorId, IReadOnlyList<string> DependsOn);
public sealed record SchedulePlan(long DefinitionEpoch, IReadOnlyList<IReadOnlyList<ISimulationProcessor>> Levels);

public interface IScheduleBuilder
{
    Result<SchedulePlan> Build(long definitionEpoch, IReadOnlyList<ISimulationProcessor> processors);
}

public interface IProcessorExecutor
{
    void ExecuteLevel(IReadOnlyList<ISimulationProcessor> processors,
        in ProcessorContext context, IReadOnlyDictionary<string, IntentBuffer> outputs);
}
```

`Build` 检查显式偏序和 Read/Write 冲突图；同一 Level 节点不允许冲突写。若某个冲突声明 Reducer，则 Reducer 的参数序列按 ProcessorId/PartitionId/LocalSequence 稳定排序。

## API-SCHED-003 · Intent Buffer / Commit

```csharp
// CommandOrderKey 定义于 Gsr.Abstractions.Commands。

public sealed class IntentBuffer : ICommandProposalSink
{
    public IntentBuffer(string processorId, int partitionId); // 创建后仅当前 Processor/协调入口写
    public string ProcessorId { get; }
    public int PartitionId { get; }
    public int Count { get; }
    public Result<Unit> Add(ICommand command);
    public IReadOnlyList<ICommand> Freeze();
}

public sealed record CommitBatchSummary(long Tick, int AcceptedCount, int RejectedCount);
// ICommitCoordinator 定义于 Gsr.Runtime.Commands，因为它消费 Scheduling IntentBuffer。
```

`IntentBuffer` 只允许创建它的 Processor 写；Freeze 后不可修改。CommitCoordinator 先冻结所有 Buffer，再排序和验证。一个 Command 的 Result 要包含 Success/Rejected/Conflict/Error 和其 IdempotencyKey；拒绝的命令不改变领域状态，不发布 success event。已接受命令的结果只在幂等保留窗口内用于识别重放：窗口为 `CommitCoordinatorOptions.IdempotencyRetentionTicks` 个提交 tick（默认 1），窗口外再次出现的相同 CommandId/IdempotencyKey 作为新命令执行（ADR-024）。
