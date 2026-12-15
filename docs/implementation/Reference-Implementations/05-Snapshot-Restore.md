# 参考实现 05 · Snapshot Capture 与 Staging World Restore

## 1. 数据协议

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;

// SnapshotHeader, SnapshotChunk, SnapshotManifest, OpaqueRecord and participant
// contracts are defined in Interfaces/API-PERSISTENCE-MODS-DIAGNOSTICS.md.
```

Payloads 必须按 ChunkHeaders 同索引配对；实际文件编码需写入每个 chunk ID，不得依赖 List position 作为唯一身份。

## 2. Capture 算法

```text
CaptureAtSnapshotBarrier(World):
  require World.State in {Active, Paused}
  generation = FreezeSnapshotGeneration(World.CompletedTick)
  context = SnapshotContext(World.Id, CompletedTick, generation, versions)
  participants = registry.OrderBy(CaptureOrder, ParticipantId ordinal)
  chunks = []
  for p in participants:
      pChunks = p.Capture(context)
      validate pChunks `(SchemaId, OwnerModuleId, ChunkId)` uniqueness, supported version, Required flag, checksum, payload immutability
      chunks += pChunks
  sort chunks by (SchemaId, OwnerModuleId, ChunkId)
  calculate per-chunk checksum and aggregate checksum
  write temp target; flush; verify checksums
  atomic replace latest pointer; retain previous valid snapshot
  unfreeze World generation
```

任何异常/IO 失败只标记 Snapshot Failed；Active World 不变。若 SnapshotParticipant 未提交一致 generation，应拒绝本次 snapshot，而不是混合多个 Tick。

## 3. Restore 算法

```text
Restore(package):
  Validate package header and checksums
  Validate runtime/content/mod compatibility
  Apply schema migrations on byte payloads to current schema
  staging = WorldFactory.CreateStaging(package.WorldId, new WorldEpoch)
  Register all required Kind/Schema/System/Domain descriptors
  Phase A: restore world/time/global config and primary owner records
          build typed identity directory; do not enable processors/events/timers
  Phase B: resolve ObjectRefs/DefinitionRefs
          rebuild relation/spatial/field/attribute/rule indexes
          rebuild runtime handles from stable IDs
          restore timer queue, event queue, event cursor, RNG state, workflows/outbox
  Validate all required owners and owned-resource links
  Build SchedulePlan against restored DefinitionEpoch
  Run invariants and determinism hash
  staging.MarkActive()
  Host.AtomicSwap(oldWorld, staging)
  oldWorld.Dispose()
```

失败时仅释放 Staging World；Active World 不得被修改。若 restore 目标是当前没有运行 World 的进程，仍需将未验证的 staging 保持不可访问，直到所有检查通过。

## 4. `OpaqueRecord`

`OpaqueRecord` is defined in `Gsr.Persistence.Contracts` and uses the shared `SchemaId` type.

未知 Optional chunk 仅保存/透传，不参与执行。未知 Required chunk、缺必需 Definition 或 migration 不存在则恢复失败。Mod unload 不等于数据删除。

## 5. Schema Migration

Migration Registry Key `(SchemaId, FromVersion)` 唯一；`ToVersion=FromVersion+1`。执行前保留原 Payload hash。迁移步骤纯数据转换：不得读取 World/Time、调用外部服务、生成随机数或写文件。每次 migration 有 fixture：旧输入→规范新输出；重复迁移相同输入得到相同 bytes。

## 6. 重要验证

- Save/Load/Save 逻辑 DTO equality。
- Restore → N Tick 与 uninterrupted N Tick 相同。
- 任意 Phase A/B 注入失败，Active World 不变。
- 缺 Kind、ObjectRef、Definition、Schema、Migration 的每种失败策略正确。
- 未知 optional bytes 保存后 hash 不变。
