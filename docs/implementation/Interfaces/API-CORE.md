# API 契约 · Core Identity / World / Registry

API IDs：`API-CORE-001` 至 `API-CORE-003`。程序集与 Namespace：`Gsr.Abstractions`、`Gsr.Runtime`。代码实现需显式 using `Gsr.Abstractions.Identity`、`Gsr.Abstractions.Results`、`Gsr.Abstractions.Commands`、`Gsr.Abstractions.Messages`。

## API-CORE-001 · Identity Types

```csharp
using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Identity;

public readonly record struct WorldId(ulong High, ulong Low)
{
    public bool IsEmpty => High == 0 && Low == 0;
}
public readonly record struct StableId(ulong High, ulong Low)
{
    public bool IsEmpty => High == 0 && Low == 0;
}

public readonly record struct ObjectKindId
{
    public string Value { get; }
    private ObjectKindId(string value) => Value = value;
    public static Result<ObjectKindId> Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Result<ObjectKindId>.Failure(new GsrError(ErrorCode.InvalidArgument, "ObjectKindId is empty."));
        string canonical = value.Trim().ToLowerInvariant();
        if (canonical.Length > 128 || canonical.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return Result<ObjectKindId>.Failure(new GsrError(ErrorCode.InvalidArgument, "ObjectKindId has invalid characters."));
        return Result<ObjectKindId>.Success(new ObjectKindId(canonical));
    }
}

public readonly record struct DefinitionId
{
    public string Namespace { get; }
    public string Name { get; }
    private DefinitionId(string ns, string name) { Namespace = ns; Name = name; }
    public static Result<DefinitionId> Create(string? ns, string? name)
    {
        if (string.IsNullOrWhiteSpace(ns) || string.IsNullOrWhiteSpace(name))
            return Result<DefinitionId>.Failure(new GsrError(ErrorCode.InvalidArgument, "Definition namespace/name is empty."));
        string canonicalNs = ns.Trim().ToLowerInvariant();
        string canonicalName = name.Trim().ToLowerInvariant();
        if (canonicalNs.Length > 128 || canonicalName.Length > 128 ||
            canonicalNs.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) ||
            canonicalName.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return Result<DefinitionId>.Failure(new GsrError(ErrorCode.InvalidArgument, "DefinitionId has invalid characters."));
        return Result<DefinitionId>.Success(new DefinitionId(canonicalNs, canonicalName));
    }
}

public readonly record struct DefinitionVersion(int Major, int Minor, int Patch)
{
    public bool IsValid => Major >= 0 && Minor >= 0 && Patch >= 0;
}

public readonly record struct ObjectRef
{
    public WorldId World { get; }
    public ObjectKindId Kind { get; }
    public StableId Id { get; }
    private ObjectRef(WorldId world, ObjectKindId kind, StableId id) { World = world; Kind = kind; Id = id; }
    public static Result<ObjectRef> Create(WorldId world, ObjectKindId kind, StableId id)
    {
        if (world.IsEmpty || id.IsEmpty || string.IsNullOrEmpty(kind.Value))
            return Result<ObjectRef>.Failure(new GsrError(ErrorCode.InvalidArgument, "ObjectRef has an empty identity part."));
        return Result<ObjectRef>.Success(new ObjectRef(world, kind, id));
    }
}

public readonly record struct RuntimeHandle
{
    public int Index { get; }
    public uint Generation { get; }
    public ulong WorldEpoch { get; }
    private RuntimeHandle(int index, uint generation, ulong worldEpoch)
    { Index = index; Generation = generation; WorldEpoch = worldEpoch; }
    public static Result<RuntimeHandle> Create(int index, uint generation, ulong worldEpoch)
    {
        if (index < 0 || generation == 0 || worldEpoch == 0)
            return Result<RuntimeHandle>.Failure(new GsrError(ErrorCode.InvalidArgument, "RuntimeHandle is invalid."));
        return Result<RuntimeHandle>.Success(new RuntimeHandle(index, generation, worldEpoch));
    }
}

public readonly record struct DefinitionRef(DefinitionId Id, DefinitionVersion Version, string ContentHash);
public readonly record struct WorldLink(WorldId SourceWorld, WorldId TargetWorld, StableId LinkId);
```

Rules：构造入口必须验证 `ObjectKindId.Value` 和 DefinitionId 字段非空且规范化；比较字符串用 Ordinal；不提供从 RuntimeHandle 到 ObjectRef 的隐式转换。DefinitionVersion 不是 SchemaVersion；Definition 内容与序列化 DTO 版本独立。

## API-CORE-002 · Object Registry

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Runtime.Objects;

public enum ObjectLifeState : byte { Alive = 1, Retiring = 2 }

public sealed record ObjectKindDescriptor(
    ObjectKindId KindId,
    string OwnerModuleId,
    bool IsRequiredForRestore);

public readonly record struct ObjectResolution(
    ObjectRef Reference,
    RuntimeHandle Handle,
    ObjectLifeState State);

public interface IObjectResolver
{
    Result<ObjectResolution> Resolve(ObjectRef reference);
    Result<ObjectResolution> Resolve(RuntimeHandle handle);
    bool Exists(ObjectRef reference);
}

public interface IObjectRegistry : IObjectResolver
{
    Result<Unit> RegisterKind(ObjectKindDescriptor descriptor);
    Result<Unit> Register(ObjectRef reference, RuntimeHandle handle);
    Result<Unit> MarkRetiring(ObjectRef reference);
    Result<Unit> Unregister(ObjectRef reference);
    IReadOnlyList<ObjectResolution> Enumerate(ObjectKindId kindId); // 稳定按 StableId 排序
}
```

`Register` 只允许在提交安全点；同一 ObjectRef 重复登记返回 DuplicateIdentity；Kind 已登记但 OwnerModuleId 不一致时返回 OwnershipConflict。`MarkRetiring` 后 `Resolve` 返回 `ObjectRetiring`，新命令不得取得写授权；已有事务结束/清理完成后才可 Unregister。RuntimeHandle 解析必须校验当前 WorldEpoch 和 Generation。

## API-CORE-003 · Simulation World

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Messages;
using Gsr.Runtime.Objects;
using Gsr.Runtime.Commands;
namespace Gsr.Runtime.Worlds;

public enum WorldState : byte
{
    Created = 0, Configured = 1, Initializing = 2, Active = 3,
    Paused = 4, Stopping = 5, Disposed = 6, Faulted = 7
}

public sealed record WorldOptions(
    WorldId WorldId,
    ulong WorldSeed,
    int MaxCausalRounds = 8,
    int MaxEventsPerTick = 100_000,
    int MaxCommandsPerTick = 100_000);

public sealed record WorldInitializationContext(
    WorldOptions Options,
    IServiceProvider Services,
    IObjectRegistry ObjectRegistry);

public sealed record WorldShutdownContext(WorldId WorldId, bool IsFaulted);

public enum TickStatus : byte { Completed = 1, Rejected = 2, Faulted = 3 }
public enum TickPhase : byte
{
    Idle = 0, InputFreeze = 1, TimeAdvance = 2, TimerDelivery = 3,
    DomainPreUpdate = 4, DomainResolve = 5, Commit = 6, CausalRounds = 7,
    LifecycleMaintenance = 8, InvariantCheck = 9, TickComplete = 10,
    SnapshotBarrier = 11, Faulted = 12
}
public sealed record TickResult(WorldId WorldId, long AttemptedTick, long CompletedTick,
    TickStatus Status, TickPhase LastPhase, IReadOnlyList<CommandResult> CommandResults,
    IReadOnlyList<GsrError> Errors);

public interface IWorldModule
{
    string ModuleId { get; }
    int InitializationOrder { get; }
    Result<Unit> Initialize(WorldInitializationContext context);
    Result<Unit> Stop(WorldShutdownContext context);
}

public interface ISimulationWorld : IDisposable
{
    WorldId Id { get; }
    ulong Epoch { get; }
    WorldState State { get; }
    long CompletedTick { get; }
    Result<Unit> Configure();
    Result<Unit> Initialize();
    Result<Unit> Pause();
    Result<Unit> Resume();
    TickResult AdvanceOneTick();
    Result<Unit> BeginStop();
}
```

`IServiceProvider` 只在组合根/Module 初始化边界出现；领域 System 不应通过 Service Locator 在热路径获取任意依赖。World 对外返回 `TickResult` 和只读 Projection，不暴露 Store 内部。`AdvanceOneTick` 只能由 Host/SimulationDriver 在 Active 状态调用；并发重入返回 `WorldBusy`。World 不支持同步嵌套 Tick。

## 公共结果类型

```csharp
namespace Gsr.Abstractions.Results;

public enum ErrorCode : ushort
{
    None = 0, InvalidArgument = 1, NotFound = 2, DuplicateIdentity = 3,
    OwnershipConflict = 4, StaleHandle = 5, WrongWorld = 6,
    ObjectRetiring = 7, InvalidState = 8, ValidationFailed = 9,
    ConcurrencyConflict = 10, DomainRejected = 11, BudgetExceeded = 12,
    QueueCapacityExceeded = 13, PermissionDenied = 14,
    SchemaMismatch = 15, MigrationMissing = 16, CorruptData = 17,
    IoFailure = 18, CoreInvariantViolation = 19, InternalError = 20
}

public readonly record struct GsrError(ErrorCode Code, string Message, string? Detail = null);
public readonly record struct Unit
{
    public static Unit Value => default;
}
public readonly struct Result<T>
{
    private readonly T? _value;
    public bool IsSuccess { get; }
    public GsrError Error { get; }
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("Result has no value.");
    private Result(bool success, T? value, GsrError error) { IsSuccess = success; _value = value; Error = error; }
    public static Result<T> Success(T value) => new(true, value, default);
    public static Result<T> Failure(GsrError error) => new(false, default, error);
}
```

预期业务拒绝返回 Failure，不以异常表达“资源不足”等正常情况。异常只表示程序错误或不能用 Result 表达的基础设施故障；World 捕获未预期异常后转 Faulted。

## API-CORE-008 · Definition Catalog / Provider

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Abstractions.Definitions;

public sealed record DefinitionRecord(
    DefinitionRef Reference, SchemaId PayloadSchema, int PayloadSchemaVersion,
    string OwnerModuleId, bool RequiredForActivation, ReadOnlyMemory<byte> Payload);

public interface IDefinitionProvider
{
    Result<DefinitionRecord> Get(DefinitionRef reference);
    Result<DefinitionRef> Resolve(DefinitionId id); // 当前 Active DefinitionRef
    IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix); // ordinal 稳定排序
}

public interface IDefinitionRegistry : IDefinitionProvider
{
    Result<Unit> Register(DefinitionRecord definition);
    Result<Unit> Retire(DefinitionRef definition);
}
```

Definition Registry 是内容定义目录，不是 World Runtime Instance Store。Definition 资产来自 Base Content/Mod Package，注册发生在 World 配置或 Mod safe point；相同 DefinitionId/Version 但 ContentHash 不同视为冲突，不得 last-write-wins。`Resolve` 返回当前 Epoch Active 版本，已绑定的 `DefinitionRef` 必须通过 `Get` 验证版本与 Hash。`Retire` 前由 Mod Lifecycle 检查 Rule/Skill/Crop 等权威实例引用与迁移/移除策略。Snapshot 保存 ContentSetHash/Mod manifest/hash 与实例 DefinitionRef，不复制定义 payload；恢复时先重建目录，缺失 required definition 则 Staging World 失败。
