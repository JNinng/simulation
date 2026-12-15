# 06 · 核心接口总索引

公共 API 以这些编号为稳定标识。完整类型/签名在 `Interfaces/` 对应文件。接口尽量小且语义单一；不要抽象出万能 `IPlugin`、`ICapability`、`IRepository<T>` 或 `object` payload。

| API ID | 接口/类型 | 程序集 / Namespace | 权威责任 | 扩展性 / 持久化 |
|---|---|---|---|---|
| API-CORE-001 | `WorldId`,`StableId`,`ObjectKindId`,`DefinitionId`,`ObjectRef`,`RuntimeHandle` | Abstractions.Identity | 统一身份 | 类型固定；StableId/ObjectRef 持久化，Handle 不持久化 |
| API-CORE-002 | `IObjectRegistry`,`IObjectResolver`,`ObjectKindDescriptor` | Runtime.Objects | 各领域对象目录/解析 | Kind Descriptor 可注册；目录索引重建 |
| API-CORE-003 | `SimulationWorld`,`WorldState`,`WorldOptions`,`IWorldModule` | Runtime.Worlds | World 生命周期与服务组合 | Module 扩展；服务实例不直接序列化 |
| API-STORE-001 | `IEntityStore`,`IComponentPool<T>`,`EntityCommandBuffer` | Storage.Abstractions | 高频 Entity/组件访问 | Store Adapter 可替换；组件 DTO 持久化 |
| API-CORE-004 | `ICommand`,`CommandEnvelope`,`ICommandHandler<T>`,`ICommitCoordinator`,`CommandOrderKey` | Abstractions.Commands + Runtime.Commands | 命令校验/提交 | 领域命令扩展；命令日志可持久化 |
| API-EVT-001 | `EventEnvelope`,`EventHandlingContext`,`IEventQueue`,`IEventDispatcher`,`IEventHandler<T>` | Events | 不可变事实分发 | EventType 注册；Payload schema 持久化 |
| API-TIME-001 | `SimulationTick`,`RationalRate`,`TimeDomainState`,`ITimeService`; shared `TimePoint/TimeDuration/TimeDomainId` | Time + Abstractions.Messages | 时间权威 | TimeDomain 定义可扩展；状态持久化 |
| API-TIME-002 | `TimerRecord`,`ITimerService`,`TimerPolicy` | Time | 到期任务管理 | TimerKind 可注册；逻辑字段持久化 |
| API-SCHED-001 | `ProcessorDescriptor`,`ResourceAccessKey`,`ProcessorPhase`,`ISimulationProcessor` | Scheduling | 描述系统依赖/读写集 | Processor 可注册；Descriptor 配置可重建 |
| API-SCHED-002 | `IScheduleBuilder`,`SchedulePlan`,`IProcessorExecutor` | Scheduling | DAG 建立/执行 | 插件式 Processor；运行计划缓存重建 |
| API-SCHED-003 | `IntentBuffer`,`CommandOrderKey` | Abstractions.Commands + Scheduling | Worker 意图缓冲和确定性合并 | Reducer 有类型注册；未提交缓冲仅在屏障快照点保留 |
| API-CORE-005 | `RngStreamKey`,`IRandomStream`,`RngStateDto`,`IRandomService` | Abstractions.Random | 可复现、按 Owner 隔离的随机流 | 算法版本/状态持久化；Stream runtime handle 重建 |
| API-CORE-006 | `Fixed64` numeric primitive | Abstractions.Numerics | 共享整数/定点数值语义 | 原始值可持久化；舍入规则固定 |
| API-CORE-007 | `OwnedResourceKey` | Abstractions.Lifecycle | Rule/Effect/Workflow 派生资源的稳定所有权键 | 键持久化；实际资源由各 Domain SnapshotParticipant 保存 |
| API-CORE-008 | `DefinitionRecord`,`IDefinitionProvider`,`IDefinitionRegistry` | Abstractions.Definitions / Runtime.Definitions | 版本化内容定义目录与解析 | 定义由内容包重建；Snapshot 保存 ContentSetHash 与 DefinitionRef，不重复保存资产 payload |
| API-RULE-001 | `RuleDefinition`,`RuleInstanceRecord`,`RuleScope`,`TargetBindingMode` | Rules.Abstractions | 规则资产/实例模型 | Definition 扩展；实例状态持久化 |
| API-RULE-002 | `ConditionNode`/`ActionValueBinding` 受限 AST/绑定、`RuleCompiler`、`ITriggerPayloadSchemaRegistry`、`IActionParameterSchemaRegistry`、`IRuleActionProvider` | Rules.Abstractions / Rules.Runtime 实现 | 类型/依赖/成本验证 | Node Kind 可在注册阶段扩展；AST DTO 持久化 |
| API-RULE-003 | `ITriggerIndex`,`IRuleInstanceStore`,`IRuleEvaluator` | Rules.Abstractions 契约 / Rules.Runtime 实现 | 唤醒、实例状态与执行 | Trigger adapter 可扩展；索引重建 |
| API-RULE-004 | `ITargetResolver`,`TargetQueryPlan`,`TargetSnapshot` | Rules.Abstractions/Runtime | 目标集合解析/排序 | Resolver 可注册；持久化选择策略，快照是否持久化由规则语义决定 |
| API-ATTR-001 | `AttributeDefinition`,`AttributeValue`,`AttributeKey`,`NumericPolicy` | Attributes | 属性 Schema/数值类型 | Schema 可扩展；定义版本化 |
| API-ATTR-002 | `ModifierRecord`,`IModifierStore`,`IAttributeCalculator`,`AttributeExplanation` | Attributes | Modifier/计算/解释 | Calculator 注册；Modifier 持久化，缓存重建 |
| API-REL-001 | `RelationEdge`,`RelationKey`,`IRelationService` | Relations | 关系唯一写入和索引 | RelationType 注册；边与权威属性持久化 |
| API-SPAT-001 | `SpatialFrame`,`SpatialAnchor`,`ISpatialQueryService` | Spatial.Abstractions | 坐标系和只读查询 | 后端可替换；Frame/权威坐标持久化 |
| API-FIELD-001 | `FieldDefinition`,`FieldChunkKey`,`IFieldStore`,`FieldWriteBatch` | Fields | 大面积数值域 | Field Kind 注册；chunk 数据持久化 |
| API-TX-001 | `IDomainTransaction`,`TransactionResult`,`IReservationService` | Abstractions.Transactions | 原子准备/提交/撤销 | 领域事务专属实现；待决流程持久化 |
| API-PERSIST-001 | `ISnapshotParticipant`,`SnapshotContext`,`SnapshotChunk`,`SchemaId` | Persistence.Abstractions | 领域显式 Snapshot DTO | 每领域参与；DTO 版本持久化 |
| API-PERSIST-002 | `ISnapshotStore`,`ISnapshotCodec`,`IWorldRestorer`,`IMigrationStep` | Persistence.Abstractions | 保存/加载/迁移 | Codec 可替换；快照与迁移链持久化 |
| API-MOD-001 | `ModManifest`,`ModDependency`,`CapabilityGrant`,`IModPackageSource` | Mods.Abstractions | Mod 元数据/授权 | L0/L1 优先；Manifest 持久化 |
| API-MOD-002 | `IModRegistry`,`IModLifecycleCoordinator` | Mods.Runtime | 注册/激活/卸载安全点 | 注册 API 有权限；注册结果重建 |
| API-DOMAIN-007 | `OrganizationSnapshot`,`IOrganizationService` | Domains.Organization | 组织政策/治理状态；成员边由 Relation Service 唯一拥有 | 聚合 DTO 持久化；成员关系索引重建 |
| API-DOMAIN-008 | `StatusEffectDefinition`,`StatusEffectInstance`,`IStatusEffectService` | Domains.StatusEffects | 效果实例/叠层/驱散/到期/Owned Resource 清理 | 定义与实例状态持久化；handler/缓存重建 |
| API-DIAG-001 | `TraceRecord`,`DiagnosticEvent`,`IMetricsSink`,`ISimulationTrace` | Diagnostics.Abstractions | 只读审计和指标 | Sink 可替换；诊断存档策略可配置 |

## 参考文件

- 身份、World、对象目录：`Interfaces/API-CORE.md`
- 共享数值/消息类型与使用命名空间：`Interfaces/API-CORE-TYPES.md`
- 存储与调度：`Interfaces/API-STORAGE-SCHEDULING.md`
- 命令、事件、时间：`Interfaces/API-MESSAGING-TIME.md`
- Rule、Attribute：`Interfaces/API-RULES-ATTRIBUTES.md`
- 事务、关系、空间和 Field：`Interfaces/API-DOMAINS-PORTS.md`
- Persistence、Mod、Diagnostics：`Interfaces/API-PERSISTENCE-MODS-DIAGNOSTICS.md`
- 领域示例契约：`Interfaces/API-DOMAIN-EXAMPLES.md`（Combat/Skill/Projectile/Calendar/Agriculture/Inventory/Organization/Status Effects）
- 跨领域端到端参考实现：`Reference-Implementations/08-Fire-to-Fertility-E2E.md`
