# 09 · 存档、恢复、Schema 与迁移协议

## 1. 存档边界

Snapshot 由一致的 `CompletedTick` 和 `SnapshotGeneration` 标识。只能在 SnapshotBarrier 采集；采集数据必须是不可变 DTO/冻结 buffer。持久化内容包含所有会影响未来结果的权威状态：World 配置/Seed/Tick、TimeDomain、Calendar、实体/聚合/关系/Field/global data、Rule/Effect/Workflow/Projectile/Cast 实例、Timer、未消费 Event、事件游标、RNG 流状态、Mod manifest/version/content hash、外部 Outbox/Inbox 去重记录，以及需要恢复的确定性输入日志/检查点。

不要存：RuntimeHandle、线程 ID、对象地址、委托、闭包、Task、锁、Worker、缓存、索引、ECS archetype/chunk 内存布局、调度 plan 指针、query plan cache。

## 2. Snapshot 文件协议

外层 Snapshot 包：

```text
GSR-SNAPSHOT
├── Header: Magic, FormatVersion, WorldId, CompletedTick, SnapshotGeneration
├── Manifest: RuntimeVersion, ContentSetHash, ModManifestHash, DeterminismProfile, RNG algorithms
├── ChunkTable: [ChunkId, SchemaId, SchemaVersion, OwnerKind, PayloadLength, Checksum]
├── PayloadChunks: explicit participant DTO bytes
└── Footer: AggregateChecksum, CreatedUtc (diagnostic only)
```

`CreatedUtc` 只用于诊断，不参与 Gameplay 重放顺序。每个 SnapshotParticipant 使用唯一 SchemaId（稳定字符串或 Guid 常量）和 `CurrentSchemaVersion`。字段命名变化不得自动认为 schema 不变；迁移显式更新 DTO。

## 3. Capture 协议

1. Coordinator 到 SnapshotBarrier，冻结 World SnapshotGeneration。
2. 每个 `ISnapshotParticipant` 以确定顺序提供 DTO chunk（按 SchemaId/ParticipantId 排序）。
3. 校验 chunk version、payload length、required chunks、对象引用合法性和 checksum。
4. 将冻结 DTO 序列化到临时目标；压缩/IO 可异步执行，但输入 buffer 不可变。
5. flush + checksum 验证成功后原子替换当前快照指针/文件；保留上一有效版本。
6. 任何写入失败只更新诊断状态，不回滚或暂停正常模拟；是否因快照策略触发 World 停止由 Host 配置，但不假报成功。

## 4. Restore 双阶段协议

恢复必须在 Staging World 中执行，绝不就地修改正在运行的 World。

### Phase A：骨架与主键

- 读取并校验 Header/Manifest/ChunkTable/checksum。
- 校验 Runtime/Content/Mod 兼容；执行 schema migration 到目标 DTO 版本。
- 创建空 Staging World，注册确定的 Domain/System/Kind/Schema descriptors。
- 恢复 World/Time/Global config 和无引用对象。
- 各 Participant 先恢复对象主记录，建立 StableId → ObjectKind/Owner Store 的 ID Directory；此时不得激活事件订阅/Timer/规则执行。

### Phase B：引用和运行索引

- 解析所有 ObjectRef/DefinitionRef；必需引用丢失则失败，允许缺失的引用按明确 MissingReferencePolicy 处理。
- 恢复 Relation Edge 并重建 adjacency indexes；恢复 Spatial/Field 索引、Rule Trigger indexes、Attribute dependency cache、Entity RuntimeHandles。
- 恢复 Timer/Event queue 和消费游标；恢复 RNG streams；恢复 workflow/outbox 幂等状态。
- 验证每个 Timer/OwnedResource/Rule/Effect/Workflow 的 Owner 存在或有明确 orphan policy。
- 重建 SchedulePlan 和 Query plan；执行 World invariants。
- 仅当全部步骤成功，Staging World 原子置 Active 并由 Host 交换 World reference。失败则 Dispose Staging；旧 World 不受影响。

## 5. Migration

`IMigrationStep` 明确 FromSchemaVersion → ToSchemaVersion；必须是一对一可测试步骤，纯数据转换，不访问运行时 World、不产生外部副作用。每个 schema 迁移链必须无环且连续；缺步骤拒绝加载。迁移前原 chunk 可保留用于诊断/备份。迁移后验证新 DTO invariants。

- 向后兼容：新增可选字段有默认值并升级版本；重命名字段写显式 mapping；类型/单位更改写 conversion；拆分/合并需要确定性映射。
- 删除字段需说明废弃字段的忽略/opaque 保留策略；不允许直接丢未知数据。
- Content Definition 升级与 Schema 升级是两件事；旧 Definition 若不可用，需内容迁移或拒绝激活依赖规则/技能。

## 6. 未知字段和 Mod 数据

`OpaqueRecord(SchemaId, Version, OwnerRef?, RawBytes, Checksum, RequiredFlag)` 保存不理解但允许透传的 payload。未知 optional chunk 在加载后保留，保存时原样写回；未知 required chunk 或缺少必需行为 Definition 时拒绝激活。卸载 Mod 不得自动删除它的数据；删除数据必须有显式、用户授权的迁移/清理工具。

## 7. 崩溃与损坏处理

- 写临时文件→flush→验证→原子替换；保留上一份有效快照和 journal tail。
- 读取 checksum 失败时隔离损坏文件，不部分加载。
- 若快照损坏但 journal 能从前一 snapshot 恢复，执行显式 recovery replay；否则报告恢复失败，让用户选择回退备份。
- Journal 记录已提交命令/外部输入/必要 RNG checkpoints，不能记录不可重放的任意 Task callback。
- 同一命令的重复回放在幂等保留窗口内（默认当前提交 tick）由 CommandId/IdempotencyKey 去重。保留窗口不进入快照，恢复后的 World 从空窗口开始；早于恢复点 tick 的回放由 TargetTick 校验拒绝（ADR-024）。

## 8. 持久化验收

1. Round-trip：save→load→save 的逻辑 DTO 差异为空（忽略明确非权威诊断字段和 codec byte-order metadata）。
2. 恢复后的下一段 N Tick 与不中断运行的 N Tick 结果一致。
3. 丢失必需引用、未知必需 schema、checksum 错、迁移缺失均失败且不激活 staging world。
4. 未知 optional Mod chunk load-save 原样保留。
5. 旧 schema fixture 从每个支持版本迁移到当前版本；迁移重复执行结果稳定。
