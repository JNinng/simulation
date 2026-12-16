# 02 · 工程决策记录（ADR）

状态：`Accepted` 已采纳；`Proposed` 推荐但需原型验证；`Open` 必须由项目负责人决策。除非任务明确授权，不得修改 Accepted ADR。

| ADR | 决策主题 | 状态 | 结论摘要 |
|---|---|---|---|
| ADR-001 | World/Object 身份 | Accepted | WorldId+KindId+StableId；RuntimeHandle 加 WorldEpoch |
| ADR-002 | 权威写入和提交点 | Accepted | 每 World 单逻辑提交者；Worker 只读快照、写本地缓冲 |
| ADR-003 | 命令/事件顺序 | Accepted | 固定 OrderKey；禁止依赖线程完成顺序 |
| ADR-004 | Tick 与因果轮次 | Accepted | 固定主阶段；同 Tick 最多 8 个因果轮次，超限批次回滚 |
| ADR-005 | Scheduler 并行 DAG | Accepted | Read/Write Resource Key 冲突建图；冲突按稳定 SystemId 串行偏序 |
| ADR-006 | 事务边界 | Accepted | Domain Transaction 原子；跨长流程 Saga/Outbox |
| ADR-007 | Rule AST 与目标 | Accepted | 强类型受限 AST；默认 Target Snapshot；预算编译检查 |
| ADR-008 | Gameplay 数值类型 | Accepted | 首版权威数值采用 Q32.32 Fixed64；空间/Field 可独立量化；变更需新 ADR |
| ADR-009 | 确定性 RNG | Accepted | xoshiro256** v1 + SplitMix64 派生；AlgorithmId/version/状态落档 |
| ADR-010 | 存档编码 | Accepted | 首版 JSON Source Generator；若真实规模不达标另立 ADR 引入版本化二进制 codec |
| ADR-011 | ECS 后端 | Accepted | 首版自有 IEntityStore/SoA；切换第三方 ECS 需另立 ADR 通过基准/授权/AOT 门禁 |
| ADR-012 | Mod 脚本执行后端 | Accepted | 首版仅 L0 数据 + L1 声明式 DSL；L2/L3 关闭，未来 L2 另立 ADR 优先评估 Wasm |
| ADR-013 | 确定性等级 | Accepted | 首版承诺 LocalDeterministic；CrossPlatformBitwise 未承诺，需另立 ADR |
| ADR-014 | 网络同步/回滚 | Accepted | 首版不承诺 lockstep 或 rollback netcode；保留 InputLog/CommandJournal 扩展口 |
| ADR-015 | Schema 兼容窗口 | Accepted | 首版当前版本 + 上一个 minor 连续 +1 迁移；跨 major 由显式迁移包承接 |
| ADR-016 | .NET 宿主部署模式 | Accepted | 首版 `net10.0` + Headless .NET Host；Unity/NativeAOT/裁剪/AOT 适配另行决策 |
| ADR-017 | 空间数值/量化 | Accepted | SpatialFrame + Int64 量化坐标；距离平方 UInt128；double 仅非权威投影 |
| ADR-018 | 分区并行 | Accepted | 首版单 World 单逻辑提交者；后续瓶颈成立先做单进程多 Partition PoC 并另立 ADR |
| ADR-019 | 属性缓存策略 | Accepted | Dirty Propagation + Version；读取 dirty 值可惰性拓扑重算或屏障批量重算 |
| ADR-020 | Snapshot 原子写入 | Accepted | 临时文件/对象存储键、校验后原子替换；保留最近有效快照 |
| ADR-021 | 未知扩展数据 | Accepted | OpaqueRecord 原样保留；不能解析的必需定义则拒绝激活该 World |
| ADR-022 | 权限模型 | Accepted | Mod API 显式 CapabilityGrant；不可信 Mod 不得访问宿主任意服务 |
| ADR-023 | Calendar 与 Agriculture 解耦 | Accepted | Agriculture 不引用 CalendarWeather；由 Integration Adapter 将 SeasonStarted 映射为 ProcessCropSeasonCommand |
| ADR-024 | 命令幂等保留窗口 | Accepted | 已接受命令的结果按 tick 窗口保留（默认 1）；窗口外同键作为新命令执行；不跨保存/恢复 |

## ADR-001 · World/Object 身份

**背景**：原稿的 `ObjectRef(Kind,Id)` 未体现世界边界。不同 World 可能产生相同 StableId；热重建 RuntimeHandle 也可能重用索引。

**决策**：

```csharp
public readonly record struct WorldId(ulong High, ulong Low);
public readonly record struct ObjectKindId(string Value);
public readonly record struct StableId(ulong High, ulong Low);
public readonly record struct ObjectRef(WorldId World, ObjectKindId Kind, StableId Id);
public readonly record struct RuntimeHandle(int Index, uint Generation, ulong WorldEpoch);
```

`StableId` 在对象注销后永不复用。RuntimeHandle 只在 WorldEpoch 一致的运行时有效。跨 World 的对象关联只能使用明确的 `WorldLink`，默认的 ObjectRef 解析拒绝跨世界。

## ADR-002 · 权威状态写入

World 只有一个逻辑 `CommitCoordinator`；它可由固定线程驱动，但逻辑正确性不依赖线程亲和。Worker 输入为 immutable `TickReadSnapshot`，输出为线程私有 `IntentBuffer`。禁止传出可变组件引用或 Aggregate 引用。所有命令必须在协调器中排序、验证和提交。

## ADR-003 · 确定性排序

命令排序键：

`(Tick, CommitPhaseOrdinal, ProcessorId, PartitionId, LocalSequence, CommandId)`。

事件排序键：

`(DueTick, EventClassOrder, PriorityDescending, CausalDepth, SourceStableId, Sequence, EventId)`。

所有 tuple 字段均为显式类型；比较采用 ordinal 字符串/数字语义。稳定 ID 最后打破平局。CommandId 用于幂等；LocalSequence 在每个 Processor/Partition 单写缓冲区中从 0 递增。

## ADR-004 · Tick 和因果轮次

阶段顺序：`InputFreeze → TimeAdvance → TimerDelivery → DomainPreUpdate → DomainResolve → Commit → CausalRound[0..7] → LifecycleMaintenance → InvariantCheck → TickComplete → SnapshotBarrier`。Tick 开始编号为 0；一次推进结束后 `CompletedTick` 增 1；输入接受目标 Tick 明确为下一个未开始 Tick。当前阶段内产生的普通事件进入下一个因果轮次，不在调用栈递归派发。

## ADR-005 · Scheduler 冲突构图

Processor Descriptor 声明 `ReadSet`、`WriteSet`。对同一 ResourceAccessKey：读-读不冲突；任一写冲突。对原有显式 Before/After 约束建立边。对无序写冲突 Processor，按 `SystemId` ordinal 排序并添加方向边。若冲突有明确 commutative merge policy，可使用专门 Reducer，不能只声明“可并行”。最终拓扑排序；环报告参与节点和原因。

## ADR-006 · 事务

单一领域事务有 `Created → Preparing → Prepared → Committed`，或 `Aborted`；准备失败不会写权威状态。Commit 在同一 CommitCoordinator 内执行；操作包含 Undo/Compensation 数据。若 Commit 子步骤失败，按逆序 Undo。Undo 失败使 World 进入 `Faulted`，保留诊断快照，禁止继续推进。外部副作用只发 Outbox，在逻辑提交之后执行。

## ADR-007 · Rule AST

Condition AST 仅允许已登记类型节点（Boolean/Integer/Fixed/Enum/ObjectRef/Tag/Vector 等）；禁止任意 C# 表达式、反射、递归引用和无界枚举。每个节点提供输入类型、输出类型、依赖键、静态成本。定义编译时校验 Action/Target/Trigger 引用、依赖环、扇出与预算。默认触发时捕获 TargetSnapshot；需要执行时重新解析必须明示。

## ADR-008 · 数值类型（Proposed）

候选 A `Q32.32`：确定性强、运算可控，但乘除需要宽位中间值，量程有限；候选 B `double`：性能与易用性较好，但跨平台细节与回放位级一致性较弱；候选 C 分属性混用：灵活但增加互操作成本。推荐首版权威 Gameplay 使用 Q32.32；Spatial/大范围 Field 可单独声明量化；只读分析允许 double。原型须测试乘除溢出、SIMD 吞吐、序列化和误差。首版公共契约直接使用独立 `Fixed64` 类型；不引入未定义的 `IFixedNumber`/万能数值接口，也不把 `decimal` 或 `double` 暗含为权威 API 契约。ADR 定版前，Fixed64 的 Q32.32 量程、溢出策略、SIMD/批量吞吐和序列化误差仍须通过原型验证。

## ADR-009 · RNG（Proposed）

推荐 xoshiro256** v1；初始状态由 SplitMix64 以 World Seed + Owner StableId + StreamName + StreamVersion 派生，保证状态不全零。状态 DTO 为四个 UInt64 和 UInt64 DrawCount。禁止 System.Random 参与权威状态。PoC 需测试已知向量、统计基本质量、恢复后序列一致、不同 Stream 相互隔离。若选择替代算法，AlgorithmId 与 Version 必须随存档保存，并提供历史实现以兼容旧档。

## ADR-010 · 序列化编码

首版 DTO 使用 System.Text.Json Source Generation（禁止以 CLR 类型名作为 Schema ID）；保存包外层有 manifest、chunk table、checksum。JSON 方便审查与迁移；若吞吐/体积不达标，二进制 codec 仍必须保持相同 Schema DTO 协议，编码替换不改变领域 API。

## OPEN 决策审批要求

OPEN 项必须由技术负责人记录：决策人、目标平台、业务约束、候选实测、兼容影响、决定日期和 ADR 状态。未决的项目不得被编码模型偷偷选定。任务执行只采用推荐基线，不实现 OPEN 候选的多个分支。

## ADR-011 · ECS / Entity Store 后端（Open）

**问题与影响范围**：实体布局直接影响 100k/500k 负载、组件查询、结构变更、确定性排序、AOT 和存档边界；但任何第三方 ECS 类型泄漏到公共 API 都会锁死后端。

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. 首版自有 SoA/Sparse Set | 无第三方依赖；数据布局和序列化边界可控；易做 deterministic contract | 自行承担 archetype/查询/结构变更/内存优化；中长期维护成本 | Storage.Soa、性能、开发成本 |
| B. Friflo/Arch 等现成 ECS Adapter | 快速获得查询和 archetype 能力；少写底层代码 | API/版本/许可证/AOT 行为需核验；扩展与调试约束；供应商性能模型影响集成 | Adapter、包升级、跨平台/AOT |
| C. 混合：公开 IEntityStore，内部按领域/规模选择 SoA 或 ECS | 允许逐块替换和垂直优化 | 双实现测试矩阵更大；必须防止后端语义差异 | Storage、CI、基准复杂度 |

**推荐**：首版用最小自有 SoA/Sparse Set 满足 Contract Suite；并行建立 B 的 PoC，但未通过基准、授权和 AOT 门禁不切换。最终无论选项如何，`IEntityStore`、实体结构变化屏障和显式 Snapshot DTO 不变。**任务影响**：STORE-001、BENCH-001；不阻塞其他模块按 API 开发。

## ADR-012 · Mod 脚本后端（Open）

**问题与影响范围**：执行器决定不可信 Mod 是否能接触文件、网络、反射、宿主进程和权威状态，也影响平台支持、性能、调试和热重载。

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. 只开放 L0/L1 声明式规则 | 权限面最小；最容易静态验证、预算和跨平台确定性 | 灵活度低，复杂行为需要宿主注册 Action/Processor | Mods/Rules；首版功能边界 |
| B. Wasm/WASI 沙箱 | 有明确线性内存/导入能力边界；便于指令预算和多平台执行 | Runtime、WASI 能力、GC/字符串桥接、调试和 Determinism 仍需验证 | 新 Runtime、工具链、安全测试 |
| C. Lua/自定义 VM 嵌入 | 生态或脚本体验好；宿主集成灵活 | VM 安全、GC、指令计量、浮点与平台行为需自行定义 | Mod Runtime、测试和维护 |
| D. 进程外脚本服务 | OS 进程隔离强 | IPC 延迟、异步结果进入未来 Tick、部署复杂 | Host、Command ingress、版本协议 |
| E. 可信 .NET Assembly | 原生性能和 API 能力完整 | 进程内任意代码，不能视作不可信沙箱；卸载/依赖冲突复杂 | L3 宿主信任流程 |

**推荐**：首版只实现 A；L2 候选优先评估 B，未通过安全审计前禁用。C/D 只有在产品脚本体验或隔离需求足以支撑专用运维成本时再评估。E 必须被视为宿主信任的进程内代码。**任务影响**：MOD-001/002/003；首版不阻塞 L0/L1。

## ADR-013 · 确定性等级

| 候选 | 定义 | 优点 | 代价/影响 |
|---|---|---|---|
| A. LocalDeterministic | 同一 OS/架构/Runtime build/内容/输入/seed/RNG 状态内，重复运行与 worker 数变化逻辑一致 | 可验证范围清晰；适合回放、存档续跑和测试 | 不承诺 CPU/OS/Runtime 之间位级一致；浮点或库算法必须列入 DeterminismProfile |
| B. CrossPlatformBitwise | 指定支持矩阵内跨 CPU/OS/Runtime 产生完全相同状态 hash | 强 replay/lockstep 能力 | 需要全面定点化、固定算法/序列化、禁止平台差异 API；成本高，第三方算法也需严格审核 |
| C. SemanticDeterministic | 关键离散决策相同，数值结果允许明确误差 | 某些物理/数值后端更容易接入 | 难以定义跨领域可接受误差；不适合通用权威存档等价 |

**推荐**：首版承诺 A；所有测试固定 `DeterminismProfile` 并记录运行环境。B 作为单独产品能力，只有目标平台、数值库和第三方依赖全矩阵实测后才对外承诺。C 只允许被明确标注为近似、非权威或可回退的子系统使用。**任务影响**：CORE-005、TEST-001、BENCH-001、Persistence metadata。

**决策**（2026-12-15，决策人：项目负责人 JNinng）：首版采用候选 A，跨平台位级一致不作为首版目标。目标平台：Headless .NET 10 宿主（ADR-016）；业务约束：回放、存档续跑和测试要求同一环境内结果一致；候选实测：无，由 determinism suite 验证；兼容影响：不承诺跨 CPU/OS/Runtime 位级一致，测试继续固定 `DeterminismProfile` 并记录运行环境。候选 B 需要时另立 ADR。

## ADR-014 · 网络同步与回滚（Open）

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. 无网络同步协议；只保留有序 ExternalCommand/InputLog | 首版范围最小；可独立开发无头模拟和本地回放 | 不适合跨机 lockstep/预测回滚 | Host ingress、command journal |
| B. Lockstep 输入同步 | 网络权威状态简单；输入日志可重放 | 延迟受慢客户端影响；必须强跨平台确定性和一致内容版本 | 网络层、ADR-013 B |
| C. Rollback/重新模拟 | 支持预测和延迟隐藏 | 需要频繁快照/增量、输入确认、外部副作用隔离、时间/任务回滚语义 | Persistence、Outbox、所有领域 |
| D. Server authoritative + snapshot replication | 玩法容错和跨平台更现实 | 需要复制模型/冲突规则；并非确定性 lockstep | 网络协议与 Host Adapter |

**推荐**：首版采用 A，不声称支持 lockstep 或 rollback netcode；保留 InputLog、CommandJournal、SnapshotGeneration、Outbox 的版本化扩展点。网络同步作为独立 ADR 和 Integration，不得将其提前塞进 Core。**任务影响**：HOST-001、PERSIST-002/003、未来网络项目；不阻塞首版。

## ADR-015 · Schema 兼容窗口（Proposed）

| 候选 | 兼容策略 | 优点 | 缺点/风险 |
|---|---|---|---|
| A. 当前版本 + 上一个 minor | 连续 `n→n+1` migration；更早版本由显式离线升级包转接 | 测试矩阵可控，能覆盖正常滚动升级 | 很老档需用户/工具链先升级 |
| B. 所有历史版本直接支持 | 用户体验最好 | migration 链长期维护，fixture 和测试数量持续增长 | 维护成本与组合风险高 |
| C. 只支持最新版本 | 实现最简单 | 旧档迁移/恢复体验差，容易丢历史数据 | 不适合长期运营模拟游戏 |

**推荐**：A。当前 + 上一个 minor 必须被自动化兼容测试覆盖；跨 major 提供显式 Migration Package，先备份原档、在 Staging World 升级、验证后原子替换。**任务影响**：PERSIST-004、发布流程；在 schema 迁移框架实现前可按此基线编码。

## ADR-016 · .NET 宿主、裁剪与 AOT

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. `net10.0` 单 TFM，先支持 Headless .NET Host | BCL/语言能力完整；可优先落实无头 Runtime 和 Source Generator | Unity/旧引擎/旧平台不能直接托管；AOT 兼容未经证明 | Core、Codec、Host |
| B. `netstandard2.1` 基线 | 宿主覆盖更广 | 语言/BCL 可用功能受限；Int128/现代 SourceGen 等实现需要适配或替代 | Abstractions、数值实现、Codec |
| C. `net10.0` + 后续多目标 TFM | 先建立现代实现，之后按宿主矩阵加目标 | 可能出现条件编译和不同实现路径；必须保持 Contract Tests 一致 | 所有程序集和 CI |
| D. 特定引擎版本专用 Runtime Fork | 可以针对引擎约束优化 | 分叉维护成本高，容易与主线契约漂移 | Engine Adapter、发布矩阵 |

**推荐**：首版 `net10.0` + Headless，SDK 固定 `10.0.405`；在目标游戏引擎/平台明确后先做 Adapter/兼容 PoC，再决定是否多目标。选 .NET 10 是因为它是仍在支持期的 LTS（截至 2026-12-15 支持至 2028-11-14）；.NET 11 虽为当前最新 STS，但首版不追逐 STS。SDK 10.0.405 于 2026-12-08 发布并提供 C# 14.0。序列化使用 Source Generation，避免依赖运行时反射扫描；`NativeAOT`、trim、Unity IL2CPP 均在矩阵通过前不对外承诺。官方核验：[.NET 支持策略](https://dotnet.microsoft.com/en-us/platform/support/policy)、[.NET 10 下载与 SDK 版本](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)。**任务影响**：BOOT-001、Persistence、Host；首版不涉及引擎适配，目标引擎确定后另立 ADR。

**决策**（2026-12-15，决策人：项目负责人 JNinng）：首版采用候选 A，只支持 Headless .NET Host，单 TFM `net10.0`，SDK 固定 `10.0.405`。目标平台：Headless .NET 10 宿主，首版没有游戏引擎目标；业务约束：headless first，宿主适配可选；候选实测：无，首版不涉及引擎适配；兼容影响：不承诺 Unity/IL2CPP、NativeAOT、裁剪及旧 TFM 兼容。目标引擎/平台确定后另立 ADR，先做 Adapter/兼容 PoC 再决定是否多目标。

## ADR-017 · Spatial 数值与量化（Proposed）

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. `SpatialFrame` + 整数量化坐标（Int64） | 量纲/精度显式；距离平方可用 Int128/UInt128；稳定排序 | 需明确 frame scale、坐标范围和转换策略 | Spatial、Projectile、Field、地图导入 |
| B. 全局 Q32.32 坐标 | 与 Attribute/Gameplay 数值统一 | 大世界范围与精度存在折衷；平方距离仍需更宽中间值 | Spatial API、寻路/碰撞 |
| C. `double` 坐标 | 使用方便；生态和物理工具成熟 | 跨平台位级确定性弱；量化边界和 tie-break 容易不明确 | Spatial、Collision、Replay |

**推荐**：A。每个 `SpatialFrame` 声明单位、轴向、原点、量化 scale；逻辑坐标使用 Int64，差值 Int128，距离平方 UInt128。可视化/非权威投影才转 double。PoC 必须验证大地图边界、半径过滤和最近 N 排序。**任务影响**：SPAT-001、PROJ-001、AGRI-001、BENCH-001。

## ADR-018 · Partition 并行（Open）

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. 全 World 单逻辑写者（首版） | 最易证明事务/关系/事件/规则确定性；调试和存档简单 | 高规模时提交点可能成为瓶颈 | Runtime、Scheduler、CommitCoordinator |
| B. 单进程多 Partition，每区一个逻辑写者 | 利用 CPU 核心；大地图可分区局部更新 | 跨区事务、边界查询、事件传递、快照一致性复杂 | Partition Scheduler、Mailbox、Field/Spatial、Persistence |
| C. 多进程/多机分区 | 横向扩容 | 网络分区、共识/消息重复、时钟和补偿语义显著增加 | 分布式运行时及专用协议 |

**推荐**：首版 A；后续若 profiling 证明瓶颈，先做 B 的单进程 PoC：固定 partition id、跨区有序 mailbox、固定交换屏障和单一快照 generation。C 不属于当前架构承诺。**任务影响**：SCHED/Runtime 的未来扩展、SPAT/FIELD、PERSIST；不允许编码任务自行引入多写者。


## ADR-023 · Calendar 与 Agriculture 程序集隔离（Accepted）

**背景**：端到端季节结算需要让 Calendar 的季节边界事实唤醒 Agriculture，但架构规定 Domain Module 不得直接形成互相引用。若 Agriculture 的公开命令参数直接使用 `CalendarId`、`SeasonId` 或 Calendar DTO，将迫使 Agriculture 引用 `Gsr.Domains.CalendarWeather`，破坏程序集无环边界。

**决策**：Calendar 在提交季节边界后只发布版本化 `SeasonStarted` 事实。`Gsr.Integrations.CombatAgriculture`（或后续拆分出的 `Gsr.Integrations.CalendarAgriculture`）提供 `SeasonStartedAgricultureHandler`，将事件字段映射为农业公开的 `ProcessCropSeasonCommand(CalendarKey, SeasonKey, SeasonOrdinal)`。农业侧只接受稳定、命名空间化的键与序号，不引用 Calendar 类型。重复事件通过 `EventId + CalendarKey + SeasonOrdinal` 派生的幂等键去重。

**影响**：`Gsr.Domains.Agriculture` 不引用 `Gsr.Domains.CalendarWeather`；`AGRI-002` 不依赖 `CAL-001`，只负责消费农业命令；`INTEG-001` 依赖 `CAL-001` 并负责桥接及跨域测试。此契约不可由编码任务改变。

## ADR-024 · 命令幂等保留窗口（Accepted）

**背景**：`CommitCoordinator` 默认把每个已接受命令的结果记入按 `CommandId` 和 `IdempotencyKey` 索引的两张内存字典，且永不淘汰。World 存活期间记录数随已接受命令线性增长；`BENCH-RULE-001` 在 P1/P2 下每 tick 分别提交约 1.64 万和 9.81 万条命令，对照实验表明该缓存占 P1 tick 约 29%、P2 tick 约 25%，并造成无界堆增长。

信封校验要求 `CommandEnvelope.TargetTick` 等于提交 tick：偏早判 stale，偏晚判 future，且该校验先于幂等查询。原样重复投递只要晚于其目标 tick 就被拒绝，不会到达缓存；跨 tick 的缓存命中只可能来自“同一 `CommandId` 或 `IdempotencyKey`、但更换了 TargetTick”的重新提交。

| 候选 | 优点 | 缺点/风险 | 影响范围 |
|---|---|---|---|
| A. 按 tick 窗口保留 | 与逻辑时间一致；淘汰只取决于提交 tick 和命令提交顺序，确定性成立；宽度为 1 时对原样重复投递无损 | 内存上界取决于单 tick 的已接受命令量 | CommitCoordinator、Rule 提交路径、Host 配置 |
| B. 按容量先入先出 | 内存上界与单 tick 命令量无关 | 单 tick 命令量超过上限时，同一 tick 内靠后的重复命令已被淘汰，无法去重 | 同上 |
| C. 只保留失败与未决结果 | 已接受命令不占内存 | 已接受命令重放会再次执行；失败结果被缓存后不能重试，与现有“拒绝不缓存、可重试”相反 | 同上 |

**决策**（2026-12-16，决策人：项目负责人 JNinng）：

1. 采用候选 A。在提交 tick T 被接受的命令，其结果只在提交 tick 落在 `[T − N + 1, T]` 内时可匹配，N 为 `CommitCoordinatorOptions.IdempotencyRetentionTicks`，默认 1，即只保留当前提交 tick 的结果。
2. 窗口之外再次出现相同 `CommandId` 或 `IdempotencyKey` 的命令，作为新命令重新执行。原样重复投递晚到仍被 TargetTick 校验以 `ValidationFailed` 拒绝，不产生二次副作用；会再次执行的只有更换 TargetTick 的重新提交。
3. 不提供跨保存/恢复的幂等保证：幂等记录不进入快照，恢复后的 World 从空窗口开始。跨恢复的去重随 ADR-014 的 CommandJournal/InputLog 扩展口另行设计。
4. 调用方注入的 `ICommandIdempotencyCache` 保持自身的保留策略，协调器不淘汰其中记录，除非它同时实现 `ITickBoundedCommandIdempotencyCache`。需要更长去重期的调用方加大窗口宽度或注入自定义缓存。

**影响**：`IdempotencyKey`“相等键不执行两次”的承诺限定在保留窗口内。提交顺序、拒绝原因、结果结构、快照 schema 与 `ICommitCoordinator` 签名不变；新增 `CommitCoordinatorOptions.IdempotencyRetentionTicks`、`TickWindowCommandIdempotencyCache` 与 `ITickBoundedCommandIdempotencyCache`。规则动作的幂等键由 `(RuleInstanceId, ActivationCount)` 派生，每次激活唯一，规则提交路径的行为不变，只减少缓存开销。**任务影响**：CORE-003 的幂等部分与 `BENCH-RULE-001`；验收为 P1/P2 Rule 基准接近不保留缓存的对照水平，且高命令量长局的堆占用不随 tick 线性增长。

## ADR 定版记录（2026-12-16）

以下 9 项 ADR 由项目负责人在实施完成后依据已交付实现、测试与基准证据定版。此前 `Proposed`/`Open` 状态为 2026-12-15 文档基线；现统一更新为 `Accepted`。每项记录决策人、决定日期、目标平台、业务约束、候选实测与兼容影响；未列出的后续条件性 ADR（如目标引擎/跨平台位级一致）仍按原文在条件成立时另立。

- **ADR-008 · 数值类型（Proposed → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10（`net10.0`，SDK 10.0.405）。
  - 业务约束：权威 Gameplay 数值必须确定性、无浮点累积；只读分析/投影可用 double。
  - 候选实测：Fixed64 Q32.32 舍入/溢出/极值/除零黄金向量单测通过（`tests/Gsr.Attributes.UnitTests/Definitions/Fixed64GoldenVectorTests.cs`、`tests/Gsr.DeterminismTests/Rng/Fixed64Tests.cs`），全仓 5833 项测试通过。
  - 兼容影响：公共契约固定使用 `Fixed64`；后续改变量程/舍入/序列化语义必须新 ADR 与迁移；空间/Field 保持独立量化声明。
- **ADR-009 · 确定性 RNG（Proposed → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：同输入/seed/状态回放一致、恢复续跑精确、Stream 按 Owner 隔离、无 `System.Random`。
  - 候选实测：CORE-005 已知向量、种子派生向量、统计基本质量（100k 采样 chi-square 约 3.19 / 8.19）、Capture→Restore 1M 抽一致、Stream/World 隔离测试全部通过（`tests/Gsr.DeterminismTests/Rng/*Tests.cs`）。
  - 兼容影响：保留 `AlgorithmId/Version`、`SeedDerivationId/Version`、四 `UInt64` 与 `DrawCount` 落档；替代算法必须保留旧版本实现并拒绝未知版本恢复。
- **ADR-010 · 存档编码（Proposed → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：显式 DTO/SchemaId/Version，不反射对象图，可审查与迁移，确定性编码。
  - 候选实测：JsonSnapshotCodec SourceGen、SnapshotCaptureCoordinator、AtomicSnapshotStore、StagingWorldRestoreCoordinator、MigrationRegistry 测试通过；P0/P1/P2 Persistence/Field 基准报告通过（`benchmarks/reports/p*-summary.md`）。
  - 兼容影响：首版保持 JSON SourceGen 编码与同一 Schema DTO 协议；若后续真实快照规模吞吐/体积不达标，另立 ADR 引入版本化二进制 codec，不改变领域 DTO API。
- **ADR-011 · ECS 后端（Open → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：公共 API 不泄漏供应商类型；结构变更屏障、确定性与 Snapshot 边界稳定；首版不引入第三方 ECS 依赖。
  - 候选实测：自有 `IEntityStore`/`SoaEntityStore` 通过 Storage Contract 测试；优化后 `BENCH-ENTITY-001` P0/P1/P2 P95 为 5.722/4.552/16.358ms，均达标。
  - 兼容影响：锁定首版自有 SoA；未来若需第三方 ECS Adapter，必须另立 ADR 并完成基准、许可证与 AOT 门禁 PoC。
- **ADR-012 · Mod 脚本执行后端（Open → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：不可信 Mod 不得获得进程内任意 C#/文件/网络权限；规则必须可静态校验与预算控制。
  - 候选实测：MOD-001/002/003 的 Manifest/信任级别拒绝、安全点生命周期、L0/L1 受限 JSON DSL、攻击样例拒绝、能力/预算上下文与测试通过。
  - 兼容影响：首版仅 L0/L1（L2/L3 明确拒绝）；未来开放 L2 需另立 ADR，优先评估 Wasm/WASI 并通过安全审计，不承诺 Lua/进程外方案。
- **ADR-014 · 网络同步/回滚（Open → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10 单机无头。
  - 业务约束：首版不承诺 lockstep 或 rollback netcode，避免把网络协议提前引入 Core。
  - 候选实测：HOST-001/PERSIST-002/003/TEST-001 本地快照续跑、确定性重放与故障注入测试通过；无网络同步实现。
  - 兼容影响：保留 InputLog/CommandJournal/SnapshotGeneration/Outbox 扩展点；网络同步作为未来独立 ADR 与 Integration，不得提前塞入 Core。
- **ADR-015 · Schema 兼容窗口（Proposed → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：旧档可审计升级、未知数据不丢失、兼容测试有限且可重复。
  - 候选实测：PERSIST-004 连续 +1 migration、缺步骤/分支/环拒绝、OpaqueRecord 原样保留、未知 required 阻止激活与历史 fixture 测试通过；MigrationRegistry 已用于 PERSIST-003 恢复链路。
  - 兼容影响：当前版本 + 上一个 minor 由自动化兼容测试覆盖；跨 major 需显式 Migration Package 与 Staging 升级；Schema 变更必须提供 +1 迁移步骤与 fixture。
- **ADR-017 · 空间数值与量化（Proposed → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：跨 frame 不直接比较、量化距离与排序确定性、距离平方不得溢出。
  - 候选实测：SPAT-001 2D/3D、边界半径、UInt128 距离、StableId tie-break、跨 frame 拒绝、快照重建测试与 PROJ/AGRI/BENCH 基准通过。
  - 兼容影响：`SpatialFrame` + Int64 量化坐标为权威坐标；double 仅非权威投影；大地图规模/导航基准若改变需另立 ADR。
- **ADR-018 · 分区并行（Open → Accepted）**
  - 决策人/日期：项目负责人 JNinng / 2026-12-16；目标平台：Headless .NET 10。
  - 业务约束：首版单 World 单逻辑提交者，保证确定性提交与事务简化，不允许编码任务自行引入多写者。
  - 候选实测：CORE-006/SCHED/DETERMINISM Harness 1/2/4/8 worker 一致、P0 基准全部通过；P1/P2 Rule 剩余提交路径瓶颈已在报告中记录。
  - 兼容影响：如后续 profiling 证明单提交者成为瓶颈，先另立 ADR 做单进程多 Partition PoC（固定 partition id、跨区有序 mailbox、固定交换屏障、单一快照 generation）；多进程/多机不在当前承诺。
