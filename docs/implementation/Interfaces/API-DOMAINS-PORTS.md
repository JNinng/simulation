# API 契约 · Transactions / Relations / Spatial / Fields

API IDs：`API-TX-001`、`API-REL-001`、`API-SPAT-001`、`API-FIELD-001`。Fixed64 来自 `Gsr.Abstractions.Numerics`；实现必须显式 using `Gsr.Abstractions.Identity`、`Gsr.Abstractions.Results`、`Gsr.Abstractions.Commands`、`Gsr.Abstractions.Numerics`、`Gsr.Abstractions.Messages` 和 `Gsr.Time.Contracts`。

## API-TX-001 · Domain Transaction

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;

namespace Gsr.Abstractions.Transactions;

public readonly record struct TransactionId(StableId Value);
public readonly record struct ReservationToken(StableId Value);
public enum TransactionState : byte { Created = 0, Preparing = 1, Prepared = 2, Committed = 3, Aborted = 4, Faulted = 5 }

public sealed record TransactionResult(TransactionId Id, TransactionState State,
    ErrorCode ErrorCode, string? Reason, long? NewVersion);

public interface IDomainTransaction
{
    TransactionId Id { get; }
    TransactionState State { get; }
    Result<Unit> Prepare(in TransactionContext context);
    TransactionResult Commit(in TransactionContext context);
    Result<Unit> Rollback(in TransactionContext context);
}
public sealed record TransactionContext(WorldId WorldId, long Tick, CausalityId Causality,
    string IssuerId, bool IsCommitAuthorized);

public interface IReservationService
{
    Result<ReservationToken> Reserve(ObjectRef owner, string resourceKindId,
        Fixed64 amount, long expectedVersion, long expiryTick, IdempotencyKey key);
    Result<Unit> Commit(ReservationToken token, IdempotencyKey key);
    Result<Unit> Release(ReservationToken token, IdempotencyKey key);
}
```

Reservation Token 由 Domain Owner 生成；持久化记录必须有 `ReservationToken`、Owning `ObjectRef`、资源/ItemStackKey、Amount、Expiry Tick、Owner Version、Reservation State 和 `IdempotencyKey`。只有 owning Aggregate 可验证/提交 token；token 本身不是写权限凭证。

## API-REL-001 · Typed Relation Graph

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Serialization;

namespace Gsr.Relations.Contracts;

public readonly record struct RelationTypeId(string Value);
public readonly record struct RelationEdgeId(StableId Value);
public sealed record RelationEdge(RelationEdgeId Id, RelationTypeId Type,
    ObjectRef Source, ObjectRef Target, long Version, SchemaId AttributesSchema,
    int AttributesSchemaVersion, ReadOnlyMemory<byte> Attributes);
public enum RelationMultiplicity : byte { ManyToMany = 1, OneToMany = 2, OneToOne = 3 }

public interface IRelationService
{
    Result<RelationEdgeId> Add(RelationEdge edge, IdempotencyKey key);
    Result<Unit> Remove(RelationEdgeId edgeId, long expectedVersion);
    Result<Unit> Update(RelationEdge edge, long expectedVersion);
    IReadOnlyList<RelationEdge> QueryOutgoing(ObjectRef source, RelationTypeId type);
    IReadOnlyList<RelationEdge> QueryIncoming(ObjectRef target, RelationTypeId type);
}
```

`Attributes` 必须由 RelationType schema 描述，不能作为任意业务字典。服务保证 endpoint 存在/关系规则合法/唯一键；正反邻接索引在同一事务内一致更新。Query 稳定排序。

## API-SPAT-001 · Spatial Frame / Query

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Spatial.Contracts;

public enum SpatialDimension : byte { Two = 2, Three = 3 }
public readonly record struct SpatialFrameId(string Value);
public readonly record struct SpatialCoordinate(long X, long Y, long Z);
public sealed record SpatialFrame(SpatialFrameId Id, SpatialDimension Dimension,
    string UnitId, string AxisConvention, long QuantizationScale);
public sealed record SpatialAnchor(SpatialFrameId Frame, SpatialCoordinate Coordinate);
public sealed record SpatialQuery(SpatialFrameId Frame, SpatialCoordinate Center,
    long RadiusQuantized, ObjectKindId TargetKind, int MaxResults);
public sealed record SpatialCandidate(ObjectRef Target, UInt128 DistanceSquaredQuantized);

public interface ISpatialQueryService
{
    Result<IReadOnlyList<SpatialCandidate>> QueryRadius(in SpatialQuery query);
    Result<SpatialAnchor> GetAnchor(ObjectRef target);
}
```

Frame 不相同或单位不可转换时返回错误，不允许直接比较坐标。距离排序按 `(DistanceSquaredQuantized, StableId)`。平方距离必须用 `UInt128` 聚合，坐标差先在 `Int128` 中计算后转为无符号绝对值再平方；不得把 64-bit 平方结果写入 `long` 造成溢出。Radius 必须非负，Frame 的量纲/尺度必须匹配。空间索引只做候选集；Line of Sight/Collision/导航是独立领域契约，不在 Spatial 查询中暗含。

## API-FIELD-001 · Field Store

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Numerics;

namespace Gsr.Fields.Contracts;

public readonly record struct FieldId(string Value);
public readonly record struct FieldChunkKey(FieldId Field, int ChunkX, int ChunkY, int ChunkZ);
public enum FieldNumericKind : byte { Int32 = 1, Fixed64 = 2 }
public sealed record FieldDefinition(FieldId Id, string UnitId, FieldNumericKind NumericKind,
    int CellSizeQuantized, int ChunkEdgeLength, bool IsSparse, Fixed64 Minimum, Fixed64 Maximum);

public interface IFieldStore
{
    Result<Fixed64> Read(FieldId field, int x, int y, int z);
    Result<FieldWriteBatch> BeginWrite(FieldChunkKey chunk, long expectedVersion, string writerId);
    Result<Unit> Commit(FieldWriteBatch batch); // 单 Chunk 便捷入口
    Result<Unit> CommitAtomically(IReadOnlyList<FieldWriteBatch> batches); // 多 Chunk 全有或全无
    long GetChunkVersion(FieldChunkKey chunk);
}

public sealed class FieldWriteBatch : IDisposable
{
    public FieldChunkKey Chunk { get; }
    public long ExpectedVersion { get; }
    public string WriterId { get; }
    public Result<Unit> AddDelta(int localX, int localY, int localZ, Fixed64 delta);
    public Result<Unit> SetValue(int localX, int localY, int localZ, Fixed64 value);
    public void Dispose(); // 未提交即 Abort
}
```

FieldWriteBatch 只拥有指定 Chunk 的写缓冲；不能直接暴露底层 Span。跨 Chunk 领域操作必须调用 `CommitAtomically`：先校验所有批次属于同一 World/Writer transaction、Chunk 不重复、每个 ExpectedVersion 与当前版本相符、所有 cell/range/overflow 均有效；然后按 `FieldChunkKey` 稳定排序，在一个 Field Commit 屏障内应用全部批次并递增版本。任意预检失败时所有批次均不应用；提交阶段不得再执行可失败的业务校验。`Commit(batch)` 等价于单元素原子批次。实现需定义溢出、范围 clamp/reject 和 sparse zero-cell 清理策略。农业跨地块/跨 Chunk 一次规则动作若要求整组原子性，必须用此接口；若按独立地块提交，则每个地块产生独立结果事件，不得假称全组原子。
