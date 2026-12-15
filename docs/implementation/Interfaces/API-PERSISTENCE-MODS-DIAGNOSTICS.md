# API 契约 · Persistence / Mod / Diagnostics

API IDs：`API-PERSIST-001/002`、`API-MOD-001/002`、`API-DIAG-001`。实现需显式引用 Identity/Results/Messages、Persistence.Contracts 和具体 Owner Runtime。

## API-PERSIST-001 · Snapshot Participant

```csharp
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Persistence.Contracts;
public readonly record struct SnapshotChunkId(string Value);
public sealed record SnapshotContext(WorldId WorldId, long CompletedTick,
    long SnapshotGeneration, string RuntimeVersion, string ContentSetHash);
public sealed record SnapshotChunk(SnapshotChunkId ChunkId, SchemaId Schema,
    int SchemaVersion, string OwnerModuleId, bool Required,
    ReadOnlyMemory<byte> Payload, string Checksum);

public interface ISnapshotParticipant
{
    string ParticipantId { get; }
    int CaptureOrder { get; }
    IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context);
    Result<Unit> RestorePrimary(in SnapshotContext context, IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities);
    Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities);
    Result<Unit> ValidateRestored(in SnapshotContext context);
}

public readonly record struct RestoreStoreId(string Value);
public readonly record struct RestoreLocator(ObjectKindId Kind, RestoreStoreId Store, StableId OwnerRecordId);
public interface IRestoreIdentityDirectory
{
    Result<Unit> Add(ObjectRef reference, RestoreLocator locator);
    Result<RestoreLocator> Find(ObjectRef reference);
    bool Contains(ObjectRef reference);
}
```

RestoreLocator 是逻辑索引位置，不是对象引用或 runtime pointer。每个 Participant 必须注册并校验其 StoreId；不允许以 object/dynamic 保存临时恢复 token。

Capture 只能在 SnapshotBarrier 调用；参与者返回的 DTO bytes 必须在返回后保持不可变。RestorePrimary 阶段不得启用 Timer/Rule/Processor；RestoreReferences 全部完成后才 Validate/Activate。

## API-PERSIST-002 · Store / Codec / Migration

```csharp
using System;
using System.Collections.Generic;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Persistence.Contracts;

public sealed record SnapshotHeader(int FormatVersion, WorldId WorldId,
    long CompletedTick, long SnapshotGeneration, string RuntimeVersion,
    string ContentSetHash, string DeterminismProfile);
public sealed record SnapshotManifest(SnapshotHeader Header,
    IReadOnlyList<SnapshotChunk> Chunks, string AggregateChecksum);
public interface ISnapshotStore
{
    Result<Unit> WriteAtomically(SnapshotManifest manifest);
    Result<SnapshotManifest> ReadLatest(WorldId worldId);
}
public interface ISnapshotCodec
{
    byte[] Encode<TDto>(SchemaId schema, int version, TDto dto);
    Result<TDto> Decode<TDto>(SchemaId schema, int version, ReadOnlyMemory<byte> payload);
}
public interface IMigrationStep
{
    SchemaId Schema { get; }
    int FromVersion { get; }
    int ToVersion { get; }
    Result<ReadOnlyMemory<byte>> Migrate(ReadOnlyMemory<byte> input);
}

public sealed record RestoreOptions(bool PreserveUnknownOptionalChunks,
    string ExpectedRuntimeVersion, string ExpectedContentSetHash, bool RequireDeterminismProfileMatch);

public sealed record OpaqueRecord(SchemaId Schema, int SchemaVersion, string OwnerModuleId,
    ObjectRef? Owner, bool Required, ReadOnlyMemory<byte> RawPayload, string Checksum);
```

`IWorldRestorer` 属于 `Gsr.Persistence.Runtime`（由 `Gsr.Persistence.Json` 实现），因为它返回 `ISimulationWorld` 并依赖 Runtime；`Gsr.Persistence.Abstractions` 不引用 Runtime。

```csharp
using Gsr.Abstractions.Results;
using Gsr.Runtime.Worlds;
using Gsr.Persistence.Contracts;

namespace Gsr.Persistence.Runtime;
public interface IWorldRestorer
{
    Result<ISimulationWorld> Restore(SnapshotManifest manifest, RestoreOptions options);
}
```

Migration 只改 schema payload，不接触 Active World，不调用外部服务。`ToVersion` 必须恰好 `FromVersion + 1`，除非 Migration registry 明确支持显式一步跨版映射；首版只允许 +1。

## API-MOD-001 · Manifest / Capability

```csharp
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Identity;

namespace Gsr.Mods.Contracts;

public enum ModTrustLevel : byte { L0Data = 0, L1Rules = 1, L2Sandbox = 2, L3TrustedAssembly = 3 }
public sealed record ModDependency(string ModId, string VersionRange, bool Optional);
public sealed record CapabilityGrant(string CapabilityId, bool Granted, string GrantedBy);
public sealed record ModManifest(string ModId, string Version, string ApiRange,
    ModTrustLevel TrustLevel, IReadOnlyList<ModDependency> Dependencies,
    IReadOnlyList<string> RequestedCapabilities, string ContentHash,
    IReadOnlyList<SchemaId> OwnedSchemas);
public enum ModContentKind : byte { Definition = 1, Rule = 2, DataAsset = 3 }
public sealed record ModContentRecord(ModContentKind Kind, string NamespacedContentId,
    SchemaId Schema, int SchemaVersion, ReadOnlyMemory<byte> Payload, bool RequiredForActivation);
public sealed record ModPackage(ModManifest Manifest, IReadOnlyList<ModContentRecord> Contents,
    IReadOnlyList<string> RelativeFilePaths);
public sealed record ModValidationDiagnostic(string Code, string Message, string? RelatedModId);

public interface IModPackageSource
{
    Result<ModPackage> Load(string modId, string version);
}
```

`ModPackage` 需由具体 package container 强类型持有 Manifest、Definition DTO、Rule DTO 和文件表；不允许把 `Assembly` 或脚本执行器塞到 L0/L1 Package API。

## API-MOD-002 · Registry / Lifecycle

```csharp
using Gsr.Abstractions.Results;

namespace Gsr.Mods.Contracts;

public enum ModRuntimeState : byte { Discovered = 0, Validated = 1, Registered = 2, Active = 3, Disabled = 4, Retiring = 5, Unloaded = 6, Faulted = 7 }
public sealed record ModActivationPlan(string ModId, string ContentHash,
    long ExpectedDefinitionEpoch, IReadOnlyList<string> DependencyOrder,
    IReadOnlyList<CapabilityGrant> Grants);

public interface IModRegistry
{
    long DefinitionEpoch { get; }
    Result<Unit> Register(ModActivationPlan plan);
    Result<Unit> Disable(string modId);
    Result<Unit> Enable(string modId);
    Result<Unit> Retire(string modId);
}
public interface IModLifecycleCoordinator
{
    Result<Unit> ValidateAndPlan(ModPackage package, out ModActivationPlan? plan,
        out IReadOnlyList<ModValidationDiagnostic> diagnostics);
    Result<Unit> ApplyAtSafePoint(ModActivationPlan plan);
    Result<Unit> UnloadAtSafePoint(string modId);
}
```

注册计划不可部分应用。若失败，Active Registry/DefinitionEpoch 保持原值。Mod 的所有 Query/Action Provider 通过 capability context 执行，禁止绕开注册 API。

## API-DIAG-001 · Trace / Metrics

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;

namespace Gsr.Diagnostics.Contracts;

public enum DiagnosticSeverity : byte { Trace = 0, Info = 1, Warning = 2, Error = 3, Critical = 4 }
public readonly record struct TraceId(StableId Value);
public sealed record TraceRecord(TraceId TraceId, long Tick, string Category,
    string Operation, string OwnerId, CausalityId? Causality,
    string? ParentOperation, long DurationTicks, DiagnosticSeverity Severity,
    IReadOnlyDictionary<string, string> Tags);
public sealed record MetricSample(string Name, long Tick, double Value,
    IReadOnlyDictionary<string, string> Dimensions);

public interface ISimulationTrace
{
    void Record(in TraceRecord record);
}
public interface IMetricsSink
{
    void Record(in MetricSample sample);
    void Increment(string counterName, long amount = 1);
}
```

Diagnostics 是非权威遥测：可以采样、丢弃和异步消费，但必须记录 drop count。Tags 不参与 Gameplay、规则条件或确定性排序；权威 Explain 数据由各系统显式产生，不能从随机日志推断。
