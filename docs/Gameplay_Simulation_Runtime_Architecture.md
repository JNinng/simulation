# 通用 Gameplay Simulation Runtime（GSR）架构设计稿

> **文档状态**：架构评审稿 / 原型实施基线  
> **版本**：1.0  
> **设计基准日期**：2026-12-15  
> **目标技术环境**：C# / .NET，CPU 权威模拟，无头运行优先，图形引擎适配可选  
> **适用对象**：引擎与 Gameplay 架构师、模拟系统工程师、工具链团队、Mod SDK 团队

---

## 0. 执行摘要

本设计将 Gameplay Simulation Runtime（以下简称 GSR）定义为一个**确定性优先、领域边界明确、可组合规则驱动、逻辑状态可恢复**的模拟内核。它不是 ECS 引擎，也不是 RTS 单位模拟器，更不是将所有玩法映射成同一种 `Capability`、`Rule` 或 `Effect` 的通用对象系统。

核心架构结论如下：

1. **领域模型先于存储模型。** 实体组件、聚合对象、关系图、区域场、全局资源和工作流实例采用不同存储；ECS 只负责适合其数据布局的高频对象。
2. **领域语义独立，执行基础设施有限统一。** 战斗伤害管线、技能施放状态机、库存事务、农作物生长、导航、天气演化各自保留契约。它们共享身份、时间、事件、命令、调度、查询、持久化、诊断和权限设施。
3. **Gameplay 规则是一等对象，但不是万能对象。** 声明式规则拥有定义、作用域、条件、触发、目标计划、动作序列和实例状态；领域系统仍可提供类型化的流程、同步结算钩子与事务 API。
4. **事件表达已发生的事实，命令表达希望发生的变更。** 普通事件订阅者不得直接写世界；必须产生经过校验、具备确定顺序的命令。需要同步拦截的流程（例如伤害结算）使用领域专属管线，而不是依赖普通异步事件。
5. **单写者 + 依赖 DAG + 命令缓冲** 是首版的并发模型。读任务可并行，冲突写入在屏障处确定性合并；跨分区交互通过消息/归并，不允许任意线程并发改写权威状态。
6. **规则和状态分离持久化。** 存档记录稳定 ID、定义引用与内容哈希、实例逻辑状态、时间戳、队列、事务工作流、RNG 流状态和 Mod 扩展数据；缓存、索引与运行时句柄重建。
7. **低权限 Mod 优先使用声明式规则。** 热路径将 AST 编译成受限字节码/执行计划；高频或强不变量机制由领域插件实现；不可信代码不得在进程内获得任意 C# 权限。
8. **CPU 负责权威 Gameplay。** GPU 只承担可批量、无副作用、可回退的数值任务；不能决定库存提交、事件顺序、规则仲裁或其他权威离散状态。

最关键的跨领域验证是：火焰伤害事件可被 Mod 规则转换为附近地块的土壤肥力增量；肥力越过阈值产生农业领域事件；下一个生长/季节结算据此影响作物品质。该流程只使用已存在的事件、目标解析、规则表达式、领域命令、领域事务、定时/季节系统和存档机制，**不需要为此案例修改 Core，也不需要增加“火焰肥田”专用接口**。

本稿区分三种结论：

- **推荐基线**：架构确定后首版按此实现。
- **需要原型验证**：设计方向确定，但性能或集成方案须通过垂直切片与基准验证。
- **待决策**：存在合理备选项，首版不应提前锁定。

---

# 1. 项目定位、目标与非目标

## 1.1 定位

GSR 是供游戏、模拟产品及 Mod 使用的**可嵌入式 Gameplay 世界运行时**。它向宿主提供：

- 世界创建、销毁、推进、暂停、加速、分区和快照能力。
- 稳定身份、领域对象生命周期、关系和空间索引设施。
- 规则定义注册、规则实例管理、条件索引、触发、组合、仲裁和诊断。
- 事件、命令、调度、时间域、定时器和确定性 RNG。
- 领域模块扩展点，以及声明式、脚本、编译型 Mod 的分级加载体系。
- 世界状态快照、增量存档、恢复、迁移和未知数据保留。
- 无头模拟、引擎适配、回放、测试和性能分析接口。

GSR 本身不负责渲染、动画、音频、UI 表现、资产导入、玩家输入设备适配或网络传输协议；但会提供可被这些层消费的只读状态投影和命令入口。

## 1.2 目标

| 目标 | 具体要求 |
|---|---|
| 跨类型 | 同一世界可同时包含角色、组织、地块、天气场、市场、生产线、任务与长期事件。 |
| 可组合 | Mod 可用规则、事件、属性修饰、领域命令和自定义数据构建未预先设计的玩法。 |
| 可扩展 | 能增加新的领域对象、定义类型、动作、查询、调度节点和算法实现。 |
| 可恢复 | 任意会影响未来结果的权威状态都能保存、重建或明确拒绝存档。 |
| 可诊断 | 能解释“为什么触发/未触发”“数值来源”“谁改变了状态”“冲突如何裁决”。 |
| 可扩容 | 以 100k 实体为常规压力目标，500k 为高规模目标；同时测试规则、事件、效果和关系成本。 |
| 可测试 | 同一输入与相同内容版本可进行确定性回放、快照对比和组合测试。 |
| 引擎无关 | Core 不依赖 Unity、Unreal、Godot 或具体渲染/物理引擎。 |

## 1.3 非目标

1. 不提供“所有游戏都能直接使用”的完整战斗、农业、经济或社交规则内容包。
2. 不保证任意 Mod、任意脚本都能在所有硬件和执行后端上保持位级确定性。
3. 不在首版实现通用分布式事务、跨机器 lockstep、全功能 GPU Gameplay 或无约束热卸载。
4. 不把所有领域对象强制转换成 Entity，不将所有领域行为抽象成统一 `IPlugin` / `ICapability`。
5. 不承诺在不做负载约束的情况下，500k 对象 + 无上限规则 + 高频事件仍满足固定帧预算。

## 1.4 设计不变量

以下不变量属于架构约束，而非实现建议：

- 权威世界状态只能由模拟协调器授权的提交点修改。
- 同一个稳定对象在一个世界内只有一个权威所有者/写入域。
- 事件不可被普通消费者静默修改；命令必须经过领域校验。
- 规则顺序、冲突裁决、随机数流和并发归并必须可复现。
- 定义、实例状态、缓存和运行时句柄必须区分。
- 持久化格式不得依赖 ECS 内存布局、对象地址、线程 ID、Task 对象或委托指针。
- 任何跨领域写入必须通过被授权的领域命令/事务契约，不允许任意跨模块写内部字段。
- Mod 升级、禁用和卸载必须经过安全点，不允许在正在执行的规则链中热替换定义。

---

# 2. 核心架构：领域模型优先的分层系统

## 2.1 总体结构

```mermaid
flowchart TB
    Host[宿主 / 引擎适配层\nUnity / Unreal / Godot / Server / CLI] --> API[Simulation Facade\n世界生命周期 / 命令入口 / 只读查询]
    API --> Kernel[Simulation Kernel\nTick / 时间域 / 调度 DAG / 提交屏障]
    Kernel --> Infra[Core Infrastructure\nIdentity / Event / Command / RNG / Timer / Query / Snapshot]
    Kernel --> Rules[Gameplay Rule Runtime\n定义注册 / 索引 / 组合 / 执行预算 / 实例状态]
    Kernel --> Domains[领域模块集合]
    Domains --> Combat[Combat / Skill / Projectile]
    Domains --> Space[Spatial / Navigation / Collision]
    Domains --> Economy[Inventory / Trade / Production]
    Domains --> World[Environment / Weather / Calendar]
    Domains --> Land[Agriculture / Ecology]
    Domains --> Social[Organization / Relation Graph]
    Infra --> Store[多形态存储层\nECS / SoA / Aggregate / Graph / Field / Global]
    Rules --> Store
    Domains --> Store
    Mods[Mod Runtime & Registry\nData / DSL / Script / Assembly / Privileged] --> Rules
    Mods --> Domains
    Mods --> Infra
    Store --> Persist[Persistence & Migration\nSnapshot / Journal / Schema / Recovery]
    Rules --> Persist
    Domains --> Persist
    Kernel --> Diagnostics[Diagnostics / Replay / Profiler / Rule Explain]
    Persist --> Diagnostics
    Host --> Diagnostics
```

## 2.2 分层职责与依赖方向

| 层 | 职责 | 可以依赖 | 禁止依赖 |
|---|---|---|---|
| Host / Adapter | 引擎生命周期、输入、渲染投影、物理后端桥接、服务宿主 | Facade、只读投影、适配契约 | Core 内部存储实现、规则运行时私有状态 |
| Simulation Facade | 对外稳定 API、命令入口、世界会话管理 | Kernel、查询 API | 具体 ECS 库或某个游戏领域实现细节 |
| Kernel | Tick 编排、时间域、调度图、屏障、确定性提交 | Core Infrastructure、领域注册描述 | 任意领域内部字段 |
| Core Infrastructure | ID、事件、命令、RNG、定时器、查询计划、快照协议 | 纯数据与基础库 | Combat/Agriculture 等具体领域语义 |
| Rule Runtime | 声明式规则校验、索引、执行、预算、实例生命周期 | Core、领域动作/条件注册契约 | 具体游戏内容与硬编码天赋 |
| Domain Modules | 战斗、经济、空间、天气、农业、组织等专业模型 | Core、受控领域集成端口 | 彼此内部私有数据；禁止形成循环程序集依赖 |
| Mod Runtime | 清单、权限、依赖、DSL/脚本/程序集载入、迁移 | Core SPI、各领域公开扩展协议 | 未授权底层存储、宿主任意服务 |
| Persistence | 快照、日志、编码、迁移、恢复 | 持久化端口、各领域 Snapshot DTO | 对象图反射式序列化、ECS 内存快照 |
| Diagnostics | 追踪、解释、回放、指标、审计 | 只读遥测、调试端口 | 任意改变权威状态 |

**依赖规则：** Core 不引用任何可选领域程序集。领域模块引用 Core 抽象；领域间默认通过事件、查询端口、命令端口和显式的领域集成包交互。若两个领域需要高频强耦合协作，应建立一个明确的 Integration Module（例如 Combat-Ecology Integration），而不是在两个核心领域中互相引用。

## 2.3 核心基础设施与领域语义的分界

| 可以统一的基础设施 | 必须保留独立语义的领域模型 |
|---|---|
| 稳定 ID / 引用解析 / 对象版本 | 技能施放与冷却状态机、投射物运动模型 |
| 命令、事件信封、因果 ID、队列 | 伤害结算阶段、资源预留/提交、作物生长方程 |
| 时间域、时间戳、定时器队列 | 季节和日历规则、战斗脱离判定、市场周期 |
| 调度 DAG、读写集声明、执行预算 | 寻路、碰撞、战斗、经济、农业各自算法 |
| 规则定义元数据、条件表达式、触发路由 | Buff 叠层、订单履约、联盟关系、火焰传播语义 |
| 持久化 envelope、Schema ID、迁移管线 | 各领域的 Snapshot DTO、领域不变量与迁移逻辑 |
| 诊断 Trace / SourceRef / Metrics | 伤害解释、属性来源解释、生产成本解释 |

不建立一个要求各领域实现的万能 `ICapability`。跨领域复用的是基础设施或具体的小型协议（如 `IStableIdentified`、读写集声明、命令描述），不是领域对象的业务语义。

## 2.4 世界由多个数据域构成

一个 `SimulationWorld` 包含多个逻辑数据域：

- **Entity Domain**：适合高频批量访问的对象，如移动单位、弹体、动态可交互物。
- **Aggregate Domain**：具有封装不变量和事务边界的对象，如库存、市场账户、生产订单、组织、建筑经营状态。
- **Relation Domain**：有类型的关系边与索引，如友好/敌对、归属、邻接、协作、交易关系。
- **Field Domain**：大面积网格/连续场，如温度、湿度、肥力、污染、风场、水深。通常采用 Chunked SoA / 稀疏网格 / 多分辨率数据。
- **Global Resource Domain**：世界时钟、当前季节、世界经济参数、全局任务板、天气区域注册表等非实体状态。
- **Definition Domain**：只读定义（技能、物品、作物、规则模板、天气类型、伤害类型）。
- **Runtime Instance Domain**：规则实例、技能施放、持续效果、订单、投射物、延迟流程等具有自身生命周期的状态。

不同数据域都提供稳定逻辑引用和快照边界，但不要求使用相同的底层容器。

---

# 3. 领域模型、身份与生命周期

## 3.1 身份模型

需要区分三个标识：

1. **StableId**：持久化稳定 ID，跨保存/加载和版本升级保持不变。推荐 128-bit（UUIDv7 可用于外部生成，但确定性创建应使用带命名空间的确定性派生 ID）。
2. **RuntimeHandle**：运行时快速句柄，通常是索引 + generation 或 ECS Entity；只在当前世界实例有效，不可存档。
3. **DefinitionId**：内容定义 ID，采用命名空间（`publisher.mod.definition`）和语义版本/Schema Version；不能用 CLR 类型名作为存档身份。

```csharp
public readonly record struct StableId(ulong High, ulong Low);
public readonly record struct RuntimeHandle(int Index, uint Generation);
public readonly record struct DefinitionId(string Namespace, string Name);
public readonly record struct ObjectRef(DefinitionId Kind, StableId Id);
```

实体 ID 与非实体领域对象都可以持有 `StableId`，但它们不必共享一个运行时基类。引用解析由 `ObjectRegistry` 依据 `Kind` 分派到相应存储。

**失效规则：** RuntimeHandle 失效时必须通过 generation 检查防止 ABA；StableId 对象销毁后不可复用。持久化引用使用 `ObjectRef`，加载时先建 ID 目录，再解析跨对象引用。

## 3.2 生命周期分类

| 类别 | 示例 | 创建/销毁边界 | 持久化策略 |
|---|---|---|---|
| 短时实体 | 箭矢、火球、临时残影 | 领域系统创建/命中/超时 | 保存所有影响未来结果的飞行和碰撞状态 |
| 长生命周期实体 | 角色、建筑、资源节点 | 游戏命令、建造或死亡流程 | 保存 StableId 与权威组件 |
| 领域聚合 | 库存、市场账户、地块经营体 | 工厂/领域命令创建，领域事务关闭 | 保存聚合状态与版本，不存对象引用 |
| 关系边 | 联盟、敌对、邻接、共享 | 关系命令添加/移除 | 保存边 ID、端点、关系类型与属性 |
| 区域/场 | 气候区域、土壤格、温度场 | 地图生成/分区重构 | 保存权威场数据或版本化压缩快照 |
| 规则实例 | 天赋激活、区域法令、Mod 规则 | 规则部署器按作用域实例化 | 保存定义引用 + 运行状态，不保存执行委托 |
| 领域流程实例 | 技能蓄力、生产订单、交易清算 | 流程状态机启动/完成 | 保存状态机阶段与待决状态 |
| 全局状态 | 世界时间、季节、全局政策 | World 生命周期 | World Snapshot 中独立保存 |

## 3.3 领域聚合与事务边界

对具有不变量的数据采用 Aggregate，而不是公开字段任意修改。例如 `InventoryAggregate` 负责容量、预留、可用量、提交和回滚；`MarketAccount` 负责余额、托管和账本；`PlotAggregate` 负责地块的开垦、播种、轮作约束。

领域聚合必须声明：

- 它拥有的数据字段与稳定 ID。
- 哪些命令可以改变它。
- 事务边界和版本（optimistic concurrency version）。
- 哪些事件由成功提交后产生。
- 保存 DTO 与 Schema Version。
- 删除时需清理哪些引用、定时任务和规则实例。

短时高频数值不应被迫通过大量小 Aggregate 对象操作；例如 50 万个位置/速度可用 SoA 查询批量更新。聚合封装与数据导向性能并不矛盾：可将 API 边界封装在领域服务层，底层存储仍用数组或列式布局。

---

# 4. ECS 与非 ECS 的职责边界

## 4.1 ECS 适用范围

ECS 适合：

- 组件结构稳定、访问模式同质、数量多、需要批量查询的对象。
- 高频系统可通过 archetype / chunk / SoA 扫描的移动、位置、生命状态、碰撞代理、投射物运动数据。
- 不需要独立事务生命周期的轻量模拟对象。

不适合强行放入 ECS 的内容：

- 具有多资源原子提交的库存/市场事务。
- 需要强封装与工作流状态的生产订单、交易合同、任务链。
- 复杂关系图与组织治理状态。
- 多尺度天气/土壤场和稀疏区域状态。
- 全局时间、世界政策、规则定义、Mod Registry。
- 定义资产和静态内容。

这些对象可以引用 ECS Entity，但不应仅为了统一而变成 Entity。

## 4.2 推荐存储映射

| 数据类型 | 推荐存储 | 选择依据 | 典型查询 |
|---|---|---|---|
| 高频实体组件 | ECS Archetype / SoA | 数据局部性、批量访问、结构过滤 | `Position + Velocity` 批处理 |
| 大规模数值字段 | Chunked SoA / tiled arrays | 连续内存、SIMD、局部更新、压缩 | 区域气候/土壤扩散 |
| 聚合对象 | 按类型分区的对象表 + 私有状态 DTO | 封装不变量、版本控制 | Inventory by StableId |
| 关系图 | Typed Edge Tables + adjacency indexes | 一对多/多对多、反向索引、图遍历 | Team members / allies |
| 全局资源 | World Resource Registry | 明确单例/作用域 | 当前日历、规则参数 |
| 规则实例 | Rule Instance Store + 多索引 | 按定义、作用域、触发器、时间检索 | due timers / trigger subscribers |
| 事件与延迟任务 | 环形队列 / 优先级队列 / 时间轮 | 高吞吐、确定顺序、到期调度 | dueAt tick |

## 4.3 结构变更与存储访问

- ECS 结构变化（增加/移除组件、销毁实体）通过 CommandBuffer 在屏障处提交。
- 领域聚合通过命令/事务 API 修改，不公开底层 Dictionary/数组。
- Field Domain 通过分块写入缓冲区提交，按块分配写权限。
- 关系图变更由 Relation Service 校验并更新正向/反向索引，禁止调用方自行维护两份关系。
- Rule Runtime 维护独立状态表和索引；规则实例不默认挂到 ECS Entity 上。

**决策：** 首版不自研完整 ECS。通过 `IEntityStore` 适配层封装选定实现；若 ECS 对扩展存储、确定性、序列化边界或 AOT 有不可接受限制，再以独立 SoA 实现高频子集。第三方 ECS 只是存储后端，不是架构公共 API。

---

# 5. Gameplay 规则内核

## 5.1 先区分规则的不同语义

GSR 不把所有 Gameplay 逻辑都表示成一种 Rule。至少保留以下几类运行机制：

| 机制 | 适用语义 | 示例 | 是否使用通用声明式 Rule |
|---|---|---|---|
| 事件响应规则 | 已发生事件触发条件与动作 | 击杀后成长、进入燃烧区获得状态 | 是 |
| 条件状态规则 | 条件成立期间持续生效 | 低血量增伤、晴天全队加成 | 是，条件索引/增量求值 |
| 时间规则 | 周期、延迟、到期 | 每秒恢复、作物每季生长 | 部分；由 Timer + Rule/Domain Processor 组合 |
| 属性修饰规则 | 为属性计算提供可追踪贡献 | 天赋、装备、环境、Buff | Modifier Store，不等同一般 Effect |
| 领域流程 | 多阶段、事务与失败分支 | 施法蓄力、订单履约、交易 | 领域状态机/工作流，不强行做成 Rule |
| 同步结算扩展 | 必须在单次领域结算中拦截/变换 | 伤害减免、护盾吸收、免死 | 专用领域 Pipeline Hook |
| 算法替换 | 计算策略变更 | 寻路算法、市场定价、天气求解器 | 算法协议，不是 Rule |
| 物理/数值演化 | 高频确定性更新 | 移动、扩散、作物连续生长 | Domain System / 批处理内核 |

Rule Runtime 管理“何时评估、在哪里生效、触发后执行哪些已注册动作”，而非接管所有领域算法。

## 5.2 声明式规则模型

声明式 Rule Definition 是版本化、不可变的内容定义。它包含：

- `Id`、`Version`、`ContentHash`、作者/Mod Namespace。
- 作用域策略：World、Region、Organization、Team、Entity、Aggregate 或显式绑定。
- Trigger Plan：事件、属性变更、关系变更、时间、周期、显式命令或条件状态变化。
- Guard/Condition AST：纯表达式，具备明确类型和依赖声明。
- Target Plan：目标绑定、过滤、关系/空间查询、上限和稳定排序。
- Action Plan：领域动作列表/组合图，不直接嵌入任意运行时委托。
- Lifecycle Policy：一次性、持续、叠层、可暂停、可重复、到期策略。
- Priority / Conflict Policy：必要时声明特定冲突组和仲裁策略。
- Cost Budget：单次指令预算、目标数量上限、事件扇出上限。

示意定义（仅展示数据形态，不代表所有规则都使用相同动作）：

```yaml
id: example.team.low-health-aid
version: 2
scope: team
trigger:
  on: combat.damage_resolved
condition:
  all:
    - target.team == scope.team
    - target.health_ratio < 0.35
targets:
  relation: scope.team.members
  where: member.is_alive == true
actions:
  - domain: attributes
    op: add_modifier
    attribute: defense
    value: 0.04
    stacking_group: team.low_health_aid
lifecycle:
  mode: while_condition_true
  refresh: update_existing
budget:
  max_targets: 64
  max_emitted_commands: 128
```

该声明式模型只覆盖适合数据驱动的行为；领域动作必须由对应领域注册，Core 不硬编码 `defense`、`team` 或 `combat.damage_resolved`。

## 5.3 Rule Definition 与 Rule Instance

两者绝不能混为一谈。

**Rule Definition**：内容资产，描述规则结构和语义版本；通常只读，可被多个实例引用。存档不必复制完整定义，但必须保存 ID、版本/哈希及可恢复来源信息。

**Rule Instance**：某个作用域下的运行时激活体，保存：

- 实例 StableId、DefinitionId、DefinitionVersion/Hash。
- Scope Anchor（对象引用或世界作用域）。
- 状态：Installed、Active、Suspended、Completed、Expired、Faulted、Retiring。
- 激活时间、到期时间、上次评估时间、下次执行时间。
- 叠层计数、触发次数、冷却结束时间、一次性标记。
- 规则自有的强类型/版本化 State Blob（仅存真正影响未来结果的状态）。
- 关联的 Modifier IDs、Effect IDs、Timer IDs、Subscription IDs 或其他派生资源的逻辑键。
- 最近执行版本、错误计数、禁用原因（诊断字段可不参与 Gameplay）。

运行时委托、闭包、查询对象、索引指针、线程任务和 RuntimeHandle 全部重建。

## 5.4 条件与触发机制

触发不等于条件。Trigger 决定“何时有机会评估”，Condition 决定“是否允许执行”。一个条件可由多种触发来源唤醒。

支持的触发类型：

1. **Event Trigger**：订阅已注册事件类型；按领域、事件标签、源类型过滤。
2. **State Dirty Trigger**：属性/组件/聚合字段变化后，只唤醒依赖该字段的条件。
3. **Relation Trigger**：成员、联盟、敌对、邻接等关系边变化后，更新关系范围或聚合计数。
4. **Spatial Trigger**：进入/离开区域、邻域变化、范围内目标变化；由空间索引提供候选集。
5. **Timer Trigger**：一次性延迟、固定周期、日历/季节边界、到期回调。
6. **Explicit Trigger**：命令或领域流程直接请求评估。
7. **Bootstrap Trigger**：规则首次部署时对当前作用域做一次初始状态计算；这是少数允许初次全量扫描的场景。

**索引策略：**

- 按 `EventTypeId` 索引事件订阅者。
- 按 `PropertyKey/ComponentKey` 索引依赖条件。
- 按 `RelationType` 索引关系依赖和聚合观察者。
- 按 `SpatialQueryPlan` 索引局部候选查询。
- 按 `DueTimeDomain + DueTick` 索引定时器。
- 对团队人数、范围内友军数、残血人数等高频聚合条件维护增量计数/直方图，不在每次事件中重新遍历全队。
- 对复杂但低频规则使用批次刷新；规则声明必须指定容许的最大陈旧窗口。

每个 Condition AST 必须暴露依赖集。无法静态分析的脚本条件视为“高成本轮询条件”，默认禁止逐实体逐 Tick 使用，必须配刷新周期、作用域上限和预算。

## 5.5 规则作用域与目标解析

作用域不是“把 Rule 挂在某个 Entity 上”这么简单。

- `ScopeAnchor`：规则的所有权/管理主体，例如一个 Team、Region、World、Organization 或 Entity。
- `ScopeMembership`：哪些对象当前受到作用域管理，可动态变化，由领域关系或空间索引维护。
- `TargetPlan`：每次触发时如何从作用域、事件上下文、关系图或空间查询获得目标。
- `TargetSnapshot`：触发时锁定的目标集合，还是执行时重新解析，必须由定义指定。

例如“友方越多，全队攻防越高”需要 Team Scope 与成员关系索引；“相邻友军分担伤害”需要 Combat Pipeline 在被击中时查询邻接关系；“附近地块肥力提高”需要 Spatial + Agriculture 目标解析。三者共享查询计划基础设施，但目标语义不统一。

目标顺序必须确定：按稳定 ID、领域优先级或定义声明的排序键稳定排序；若只取最近 N 个，距离相同时以 StableId 打破平局。

## 5.6 规则组合

组合表达式以有向无环图（DAG）或受限树表示，支持：

- All / Any / Not：条件逻辑组合。
- Sequence：有序动作或状态流程。
- Parallel Intent：多个独立动作产生意图，最终由事务/仲裁合并；不是无序并发修改。
- Gate：开关、阈值、冷却、次数限制。
- Once / Repeat / WhileTrue：生命周期策略。
- Stack / Refresh / Replace / Ignore：实例叠层策略。
- Chain：事件/动作产生后续事件或命令，但受因果深度与预算限制。

禁止在 DSL 中允许无界递归规则引用。定义编译时检查引用环；需要循环行为时通过明确的定时/状态机迭代表示，并设置最大次数/终止条件。

## 5.7 优先级与冲突仲裁

“优先级”不能作为所有冲突的万能解决方法。不同数据语义采用不同策略：

| 冲突对象 | 推荐仲裁方式 |
|---|---|
| 属性数值贡献 | 明确运算阶段 + stacking group + 叠加策略；不做最后写入胜出 |
| Exclusive 状态（如控制类别） | 冲突组 + 优先级 + 稳定 ID tie-break；或领域规则拒绝冲突 |
| 资源库存 | 事务预留/扣减，保证原子性和守恒，不用事件顺序凑结果 |
| 伤害拦截 | Combat Pipeline 定义固定阶段和可插拔阶段顺序 |
| 同一目标多条命令 | Domain Command Handler 校验版本、策略归并或按确定序列串行提交 |
| 关系边重复创建 | 领域唯一键/幂等 ID，重复命令返回既有结果或明确冲突 |
| 规则激活/移除 | 生命周期命令在安全点排序提交；实例状态机校验合法迁移 |

推荐的通用优先级键为 `(DomainStage, ExplicitPriority, DefinitionNamespaceOrder, StableRuleInstanceId)`。Load Order 只影响依赖解析与显式覆盖，不得悄悄成为运行时最后写入规则。

## 5.8 规则循环、递归与执行预算

所有因果链携带 `CausalityId`、`ParentEventId`、`Depth` 和 `BudgetToken`。规则引擎实施：

- 单一因果链最大深度。
- 单 Tick 最大事件数与动作数。
- 单规则单实体同一因果链重复触发去重键。
- 每规则每时间窗口触发上限。
- 目标扇出上限。
- 每 Mod CPU/指令预算、内存和分配预算。
- 对同一事件/规则/目标的重复环检测（包含状态版本或触发 epoch）。

超过预算时：当前动作事务回滚；该规则实例标记 Faulted 或被隔离；产生诊断事件；是否继续当前 Tick 由故障等级决定。不能只记录日志然后让部分动作留下半成品。

## 5.9 规则生命周期

**定义生命周期：** Discovered → Validated → Registered → ActiveDefinition → Deprecated → Removed。  
**实例生命周期：** Created → Installed → Active ↔ Suspended → Completed/Expired/Faulted → Retiring → Removed。

移除规则时必须清理或迁移：订阅、定时器、属性修饰器、效果实例、待执行动作、目标缓存和自定义状态。清理策略由定义声明：`RemoveOwnedState`、`LetExistingEffectsExpire`、`TransferToReplacement` 或 `BlockRemoval`。不能默认只删规则实例而留下孤儿 Buff 和 Timer。

## 5.10 暂停、恢复与撤销

- Pause：冻结规则触发/定时器，保留实例状态；是否冻结已创建的效果由效果定义决定。
- Resume：重建订阅和时间索引；过期时间以 TimeDomain 语义重算。
- Disable：停止新触发，可选让既有子效果自然结束。
- Revoke：执行规则清理策略，移除其拥有的派生资源。
- Rollback：只用于事务尚未提交或具备补偿语义的领域动作；已提交的经济交易不能靠恢复旧内存对象“撤销”，应执行账本冲正/补偿交易。

---

# 6. 属性、修饰器与效果系统

## 6.1 属性系统的适用范围

Attribute System 只处理具有统一数值语义、可组合贡献和来源追踪需求的属性，例如攻击力、防御力、移动速度、最大生命、技能冷却倍率、土壤肥力系数、作物品质系数。它不替代所有领域字段：库存数量、交易状态、作物阶段、地块所有权、技能状态等仍由各自领域负责。

## 6.2 属性数据模型

属性定义是版本化 Schema，至少包含：

- `AttributeId`、数值类型（整数/定点/浮点/枚举/布尔中的受限子集）、单位、合法范围。
- 基础值来源（静态、等级成长、世界生成、外部聚合）。
- 运算阶段与精度策略。
- 依赖属性列表、派生表达式或领域计算器引用。
- 允许的 Modifier Operation 集合。
- 缓存策略与 dirty propagation 策略。
- 解释追踪开关/采样等级。

一个属性实例由 Base Value、Permanent Growth、Active Modifier Set 和 Derived Dependencies 组成。Modifier 作为独立、可追溯记录，包含 `ModifierId`、目标对象、属性、来源对象/规则/装备/效果、操作、数值、优先级、叠加组、条件激活状态、创建/到期时间和定义版本。

## 6.3 推荐的数值组合语义

首版采用显式阶段，禁止由 Mod 注册顺序隐式决定运算结果：

1. `Base`：领域基础值。
2. `PermanentAdd`：永久成长和永久属性点。
3. `FlatAdd`：固定值修饰器求和。
4. `AdditivePercent`：同一叠加组按定义聚合后求和，再作用于前值。
5. `Multiplicative`：乘法修饰器按稳定顺序分组相乘；每一组可声明 `Stack / Highest / Lowest / DiminishingReturns` 等策略。
6. `Override`：覆盖值中只选择仲裁获胜者，或由领域定义允许分层覆盖；不可把所有覆盖值随意相加。
7. `Clamp`：合并上下限后应用最终限制。若 `min > max`，由冲突策略决定拒绝新修饰、按优先级裁决或采用领域默认安全值，并输出诊断。

示例：

```text
v0 = base + permanentGrowth
v1 = v0 + sum(flatAdd)
v2 = v1 * (1 + aggregate(additivePercent))
v3 = v2 * product(orderedMultipliers)
v4 = winningOverride ?? v3
result = clamp(v4, effectiveMin, effectiveMax)
```

此公式是框架默认组合协议，不代表每种领域属性都必须采用百分比乘算。属性定义可以注册领域专属 Calculator，但必须声明纯度、依赖、确定性和解释追踪策略；默认规则不能偷偷改变阶段。

### 叠加组策略

- `Sum`：贡献相加。
- `HighestMagnitude` / `HighestValue`：只取最大贡献。
- `ReplaceByPriority`：优先级最高者胜出，稳定 ID 打破平局。
- `RefreshSameSource`：同一来源刷新，不叠层。
- `StackCapped`：叠层但设上限。
- `DiminishingReturns`：通过版本化、确定性函数计算递减贡献。
- `Exclusive`：同组只能存在一个，冲突时拒绝或替换。

不同 Mod 若希望叠加方式不同，应使用不同 `StackingGroup` 并显式提供冲突组策略；不能依赖 Mod 装载顺序。

## 6.4 派生属性与依赖图

派生属性可以依赖基础属性和其他派生属性。注册时建立 `AttributeDependencyGraph`，执行拓扑排序并检查环。发现循环依赖必须在内容验证阶段失败，不允许运行时递归计算到栈溢出。

属性变化时只标记其下游依赖为 Dirty；读取 Dirty 属性时按拓扑顺序重算或在提交屏障批量重算。常用场景可在属性批处理任务中预先更新，避免每次随机读取都触发深层计算。

## 6.5 来源追踪与 Explain

每次计算可返回 `AttributeExplanation`：

- 最终值、单位和精度。
- Base 与成长来源。
- 每个 Modifier 的 SourceRef、运算阶段、原始值、激活条件、叠加组、对中间值的贡献。
- 依赖属性的来源节点。
- Override/Clamp 的获胜者与落选原因。
- 最后计算版本、Dirty 原因和缓存命中情况。

为控制内存，默认在开发/诊断模式保存完整计算 DAG；发行模式可仅保留最近变化源与可重建的贡献记录。若某个数值决定关键 Gameplay（例如伤害结算），可以按采样策略记录精确 Trace。

## 6.6 效果系统与 Modifier 的边界

“效果”是领域语义，不等同“属性修饰器”。

- Buff/Debuff、控制、护盾、免疫、持续伤害、反射等由 Status Effect Domain 管理。
- Modifier 是属性系统的数值贡献记录。
- Effect 可创建/移除 Modifier，也可安装状态标签、定时器、触发订阅、领域状态或特定抵抗项。
- Effect 不能仅仅等同一组 Modifier；例如隐身、控制、免疫、死亡触发并非数值属性。

`StatusEffectDefinition` 可定义叠层策略、持续时长、刷新策略、驱散标签、免疫标签、来源、施加条件和领域动作；`StatusEffectInstance` 保存层数、到期时间、计时进度、来源、专属状态和安装资源引用。

状态效果移除时调用资源清理器，清除其拥有的修饰器、定时器与订阅。清理过程必须幂等，避免重复移除造成负数引用计数或资源泄漏。

## 6.7 验收标准

- 同一组修饰器在不同加载顺序下结果相同。
- 每个最终值可解释到 Base 与具体来源。
- Modifier 增删只使依赖节点 Dirty，不全量重算无关属性。
- 依赖环、冲突覆盖和非法范围在定义验证阶段给出可定位错误。
- 保存/加载后的属性值与来源 ID 一致，缓存可重建。

---

# 7. 事件、命令与因果链

## 7.1 事件与命令的职责

- **Event（事件）**：不可变事实，表示某件事已经发生，例如 `DamageResolved`、`CropHarvested`、`AllianceChanged`。事件由成功提交的领域操作产生。
- **Command（命令）**：请求状态改变，例如 `ApplyDamage`、`AddFertility`、`ReserveResource`。命令必须经过权限、参数、版本和领域不变量校验。
- **Query（查询）**：只读请求，不产生 Gameplay 副作用。
- **Intent（意图）**：并行系统或规则生成的待提交变更提案，最终由领域命令处理器归并/裁决。

普通事件处理器只可读取事件及授权查询，并向 CommandBuffer 提交命令；不允许在回调中直接修改 ECS 组件、库存聚合、关系图或属性存储。

## 7.2 同步与异步的真实边界

GSR 中“异步事件”不等于在模拟线程中启动任意 Task。

1. **同步领域 Hook**：领域流程内的强语义扩展点，执行时有明确顺序和返回值，例如伤害预处理、护盾吸收、伤害转化。它是 Combat Domain 的同步流水线，不是普通事件订阅。
2. **Tick 内确定性事件队列**：在模拟线程/调度阶段按稳定序列分发，订阅者生成命令；必要时在当前 Tick 的受限因果轮次处理。
3. **延迟事件**：由 Timer Service 在指定 TimeDomain 到期后转成事件进入确定性队列。
4. **外部异步 IO**：网络、文件、云服务等在模拟外执行；结果作为带 request ID、输入版本、回执序号的外部命令在未来 Tick 入口提交。
5. **非权威遥测事件**：日志/UI/统计可异步消费，不能回写 Gameplay 权威状态。

## 7.3 事件 Envelope

```csharp
public readonly record struct EventEnvelope(
    EventId Id,
    EventTypeId Type,
    long SimulationTick,
    TimeDomainId TimeDomain,
    long DomainTimestamp,
    StableId Source,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth,
    uint Sequence,
    ReadOnlyMemory<byte> Payload);
```

Payload 使用版本化事件 Schema，不保存对象指针。常用字段尽量强类型映射；未知事件 payload 可在存档中保留为 opaque bytes。

## 7.4 顺序与重复消费

排序键建议为：

`(DueTick, EventClassOrder, ExplicitPriority, CausalDepth, SourceStableId, Sequence, EventId)`。

具体业务阶段可以规定更细粒度顺序，但必须有可测试的确定性排序键。禁止依赖 Dictionary 枚举顺序、线程完成顺序、委托注册时的偶然次序或墙上时钟。

内部 Tick 内事件以本地队列的已提交序列消费；存档快照在屏障点记录尚未消费事件及消费游标。跨进程/外部消费者采用至少一次投递 + 幂等 ConsumerKey/Outbox，而不是宣称网络环境下普遍“恰好一次”。

## 7.5 事件嵌套与循环

事件处理可产生新命令；命令提交后产生新事件。为避免递归栈：

- 禁止在事件回调中直接同步递归派发新事件。
- 新事件进入下一因果轮次或下一 Tick 队列。
- 允许明确声明 `SameTickCausalRound` 的领域链，但要受深度、数量和执行预算限制。
- 对同一 `CausalityId + RuleInstanceId + TargetId + TriggerKey` 做重复激活检测。
- 事件过期策略由事件类型定义：过期后丢弃、转换为补偿事件、或标记需领域重算；不能统一自动丢弃。

## 7.6 队列容量与背压

事件队列有分级容量策略：

- Gameplay 关键事件：队列到达硬上限时拒绝本批提交并令事务失败，不能静默丢弃。
- 可重建派生通知：可合并（例如同一对象同一属性多次 dirty 合并为一次）。
- 遥测/调试通知：可以采样或丢弃，并记录丢弃计数。
- 外部 Outbox：持久化并重试，按策略限速。

队列容量、每 Tick 消费上限和队列滞后均需指标化；背压不可通过无限增加内存解决。

---

# 8. 时间域、日历与调度

## 8.1 多种时间概念分层

| 时间概念 | 含义 | 主用途 | 可否暂停/变速 |
|---|---|---|---|
| Wall Clock | 真实世界时钟 | 日志、外部超时、监控 | 不由世界控制 |
| Simulation Tick | 单调递增步编号 | 确定顺序、回放、固定步推进 | 游戏暂停时可停止推进 |
| Simulation Delta | 一步的逻辑间隔 | 数值系统固定步长 | 不直接使用渲染帧 delta |
| Game Time | 游戏世界内经过的时间 | 持续时间、冷却、周期 | 可缩放或暂停 |
| Calendar Time | 年/月/日/时/季节等离散日期 | 农业、节庆、政策、生态 | 由游戏日历定义 |
| Domain Time | 子时间域，例如战斗时间、区域时间、离线生产时间 | 局部暂停/加速 | 各域独立配置 |
| Timer Due Time | 到期逻辑时刻/ Tick | 延迟事件、周期任务 | 绑定某个 TimeDomain |

**推荐：** Simulation Tick 始终严格单调递增；Game Time 由可配置的固定步进和有理数时间倍率推进；Calendar Time 由 Calendar Service 从 Game Time 映射。不要使用浮点秒数累计长期日历。

## 8.2 暂停、倍速与离线模拟

- 世界暂停：停止权威 Tick 和绑定 Gameplay 的时间域；墙钟与后台 IO 仍可继续。
- 2x/10x：改变 Game Time 对 Simulation Tick 的推进比例，不改变单次物理/数值积分的 dt；通过累计器决定每个 Simulation Tick 推进多少逻辑时间或调度额外逻辑步。
- 局部暂停：例如剧情暂停角色动作，但世界天气继续；必须由各 DomainTime 明确指定暂停策略。
- 离线模拟：可将确定性、可解析积分的系统按区间批量推进；发生离散事件的系统必须计算事件边界或按时间片执行，不能简单跳过所有中间触发。
- 降频/LOD：仅用于声明允许近似的系统；必须在模块契约中声明误差预算、最大更新间隔和状态补偿方法。

## 8.3 Timer Service

Timer 记录：TimerId、OwnerRef、TimerKind、TimeDomainId、DueTick/DomainTime、Period、Repeat Policy、Payload/DefinitionRef、Sequence、Pause Policy 和 Persistence Policy。

数据结构采用分层时间轮（近端高频定时器）+ 最小堆/有序桶（远端定时器）的混合策略；具体层数与桶大小通过基准确定。定时器只存逻辑描述，不存回调委托。

常见策略：

- OneShot：一次性。
- FixedRate：按固定逻辑时刻重复（错过周期需按 CatchUp/Skip/Coalesce 策略处理）。
- FixedDelay：上一次执行完成后再延迟。
- CalendarBoundary：到日/季节/年边界。
- ConditionPolling：低频兜底轮询，必须声明频率与作用域。

## 8.4 Scheduler：依赖图而非单一巨型 Tick 顺序

所有 Processor 注册：

- `SystemId`、所属领域、执行阶段标签。
- ReadSet / WriteSet（资源类型、组件、Field Chunk、聚合类型、关系索引、事件类型）。
- Before / After 约束与强依赖。
- 执行频率/TimeDomain、唤醒来源和成本等级。
- 是否确定性、是否可并行、是否支持 GPU、是否可降频。
- 失败策略、事务范围和持久化责任。

Scheduler 建立依赖 DAG，检查环后拓扑排序；独立节点并行，写冲突节点分批或在屏障处归并。强顺序应只施加在确有语义依赖的节点之间，不建立覆盖所有游戏领域的僵硬阶段表。

推荐的标准屏障标签包括：InputIngest、TimeAdvance、DomainPreUpdate、DomainResolve、CausalEvents、Commit、SnapshotBarrier。每个领域可注册内部子图并声明与标准屏障的偏序关系。

## 8.5 调度算法与性能

- 高优先级实时任务（战斗/移动）与低频长周期任务（季节/经济月结）分层。
- 大量定时器以时间桶批量弹出，避免每个 Timer 创建一个 Task。
- 规则条件只由事件/Dirty/Timer 唤醒，不做全规则逐 Tick 扫描。
- 对周期性字段模拟，支持区域批处理、向量化和解析积分。
- 调度图按内容版本缓存，运行期间动态改图必须在安全点重建。

---

# 9. 一次模拟推进的执行模型

## 9.1 核心模型：权威单写者，任务并行读写缓冲

首版将每个 World 或 World Partition 的权威提交控制在一个模拟协调器中。多线程 Worker 可以读取只读快照并生成 Intent/CommandBuffer；领域事务处理器在确定性屏障提交写入。

这样可以避免多线程对 C# 对象图、关系图和经济聚合直接竞争，同时保留大规模数据并行。若后续采用分区并行，每个 Partition 有一个逻辑写者，跨分区消息在固定交换屏障处理。

## 9.2 Tick 推进步骤

```mermaid
sequenceDiagram
    participant Host as Host / Input
    participant K as Simulation Kernel
    participant S as Scheduler DAG
    participant D as Domain Processors
    participant R as Rule Runtime
    participant Q as Event & Timer Queues
    participant C as Commit Coordinator
    participant P as Snapshot / Persistence

    Host->>K: Submit ordered external commands
    K->>K: Freeze input batch; validate tick & sequence
    K->>Q: Pop due timers -> enqueue logical events
    K->>S: Build active nodes from dirty/event/time sources
    S->>D: Run independent processors in parallel
    D-->>C: Return intents / transaction requests
    C->>C: Validate and commit domain transactions
    C->>Q: Publish immutable committed events
    Q->>R: Dispatch bounded causal event batch
    R-->>C: Produce domain commands / modifiers / schedules
    C->>C: Commit rule effects and structural changes
    C->>Q: Publish follow-up events (bounded rounds)
    K->>K: Advance timers, lifecycle cleanup, invariant checks
    K->>P: Expose consistent snapshot barrier
    P-->>K: Snapshot/journal checkpoint accepted
    K-->>Host: Tick result + read-only projection
```

### 具体顺序

1. **输入冻结**：收集上一屏障之后到达的外部命令，按玩家/服务器序号与稳定排序键冻结输入批次；拒绝或延迟过期命令。
2. **预验证**：检查世界版本、对象引用、权限、命令 schema、幂等 ID。
3. **时间推进**：为每个 TimeDomain 计算当前逻辑时间，取出到期 Timer，并转换成事件或待运行处理任务。
4. **激活计划**：根据事件、Dirty Keys、空间/关系索引变化和调度频率确定本 Tick 需要执行的 DAG 子图。
5. **并行计算**：可并行 Processor 读取一致的 tick 输入快照，输出 Intent，不直接写权威数据。
6. **领域结算**：强不变量的领域操作进入各自事务处理器，例如伤害、库存、关系变更、施法状态转移。
7. **提交屏障**：以声明的冲突策略提交命令，更新权威状态，生成不可变事件。
8. **规则分发**：按因果轮次处理事件订阅，评估 Guard/Target，输出新的领域命令、Modifier、Effect 或 Timer 变更。
9. **有限级联**：允许有限轮同 Tick 因果事件；超预算回滚对应批次并隔离故障规则。不能让无限链路阻塞 Tick。
10. **生命周期维护**：处理过期实例、引用失效、索引更新、资源清理和结构变更。
11. **提交完成**：检查关键不变量和未处理关键命令；增加 SimulationTick。
12. **快照屏障**：暴露一个一致性版本给存档/回放/外部只读查询。

### 哪些可以并行

- 无读写冲突的 ECS/SoA 批量计算。
- 不同 Field Chunk 的局部演化。
- 不相关 Partition 的独立处理。
- 纯表达式/查询计划计算。
- 存档压缩、日志 IO、遥测消费（使用已冻结快照）。

### 哪些必须串行或确定性归并

- 单个库存/账户聚合的资源提交。
- 同一目标的伤害管线和死亡状态转移。
- 关系图边变更与关联索引维护。
- 属性 Modifier 集合变更与 Dirty Version 更新。
- 同一 RuleInstance 状态更新。
- 对同一时间线的事件序号和命令仲裁。

## 9.3 事务与异常边界

不要承诺每个 Tick 都能廉价全局回滚。首版保证：

- 单个领域事务原子提交或不提交。
- 规则动作组按显式 Transaction Group 执行，失败可回滚未提交意图。
- 多领域跨模块动作默认使用 Outbox/Workflow/Saga，或由同一模拟提交协调器建立短时本地事务；不得假设所有领域永远能单步原子化。
- Tick 发生不可恢复的 Core 错误时停止世界并保留诊断快照；普通 Mod 错误在执行批次事务回滚后隔离。
- 外部副作用（网络、音频、持久化外部服务）必须在 Gameplay 提交后通过 Outbox 触发，不得在事务未完成时直接发生。

---

# 10. 战斗、技能与投射物领域

这些是**可选的领域基础模块**。Core 提供事件、命令、时间、属性、状态效果和调度设施，不内置具体武器、元素、伤害曲线或天赋。

## 10.1 Combat Domain

### 定位与职责

负责攻击意图、目标合法性、命中判定、伤害包构造、伤害阶段结算、生命变化、死亡转移和战斗状态。它不负责渲染攻击动画，也不负责普适导航。

### 数据模型

- `AttackIntent`：来源、攻击模式、候选目标/方向、武器/技能引用、创建 Tick、随机流引用。
- `AttackProfile`：射程、命中模型、伤害模板、目标类别、遮挡策略、标签。
- `DamagePacket`：来源、目标、各类型伤害分量、穿透、暴击标记、因果 ID、攻击上下文。
- `Health/CombatResource`：生命、护盾/能量等领域资源（可使用属性系统提供最大值，但当前值由 Combat Resource Store 管理）。
- `CombatState`：进入/退出战斗的判定上下文、最近威胁、战斗计时器。
- `DeathTransition`：致死判定、免死检查、死亡提交、复活/尸体/掉落后续。

### 伤害管线

```mermaid
flowchart TD
    A[Attack Intent] --> B[Target & Range Validation]
    B --> C[LOS / Hit / Dodge / Block]
    C -->|Miss| M[AttackMissed Event]
    C -->|Hit| D[Build DamagePacket]
    D --> E[Pre-Damage Domain Hooks]
    E --> F[Redirect / Share / Convert]
    F --> G[Mitigation: Armor / Resistance / Penetration]
    G --> H[Shield / Absorb / Reflect]
    H --> I[Health Resource Commit]
    I --> J[Lethal Interceptors: Immunity / Cheat Death]
    J --> K[Death or Alive State Commit]
    K --> L[DamageResolved / Death / Kill Events]
```

**阶段顺序是 Combat Domain 的公开契约。** Mod 可按权限注册到明确阶段，并声明优先级、目标适用范围、冲突组、最大递归与执行预算。同步拦截器只能修改当前 `DamageResolutionContext` 的可写字段，不能任意修改外部库存或地图状态。

### 对多种伤害响应的处理

- 格挡/闪避在命中阶段处理。
- 护甲、抗性和穿透在减伤阶段处理。
- 护盾、吸收、反伤、伤害转化在资源结算阶段处理。
- 伤害分摊/转移在目标结算前生成子 DamagePacket，但共享 CausalityId 并设最大转移次数。
- 免死/死亡触发在致死拦截阶段处理，死亡状态只提交一次。
- 治疗溢出转护盾是 Heal Pipeline 的独立策略，不在伤害流程里暗中回调。

Damage Packet 可包含多种类型分量；转换机制必须定义转换后保留/消耗的原分量，防止循环转换。伤害结算输出完整 `DamageBreakdown`，用于日志、Mod 条件和战斗回放。

### 输入、输出与生命周期

输入为 AttackIntent、领域状态快照、目标选择、Combat Profile；输出为 DamageResolution、资源提交、事件和生命周期状态。攻击意图可以被取消或过期；伤害包不能在提交后被修改。

### 依赖与扩展

依赖 Core 时间/事件/命令/属性、可选 Spatial/Collision、StatusEffect Domain。扩展方式为 Damage Stage Hook、Damage Type Definition、命中策略、资源策略、事件规则。新增伤害类型应通过 ID/定义与伤害计算策略注册，不要求改动 Core。

### 持久化与失败

保存正在执行的攻击意图（若它会影响未来）、冷却/战斗时间、当前生命资源和未完成领域流程；瞬时 DamageResolution 只需在回放/日志系统保留必要审计信息。阶段 Hook 失败时回滚该次伤害事务；不可让角色已经扣血但事件未生成。

## 10.2 Skill Domain

技能定义与技能施放实例分开：

- `SkillDefinition`：主动/被动/持续类型、目标模式、施法条件、消耗、冷却、前摇/后摇/蓄力规则、打断标签、动作计划。
- `SkillRuntimeState`：持有者、等级、冷却到期、充能、次数、专属状态。
- `CastInstance`：CastId、持有者、目标快照/目标策略、施法阶段、已消耗资源、蓄力进度、可取消原因、随机流状态、后续 Projectile/Effect 引用。

施法是独立状态机：Requested → Validating → Windup/Channeling → Released → Recovery → Completed；也可转入 Interrupted/Cancelled/Failed。每次状态转移产生领域事件，并通过事务确保资源扣除与施法状态同步。

被动技能通常由 Rule/Modifier/订阅机制表达；主动技能使用 Skill Domain 的 Cast 流程；持续技能由技能状态机 + 定时器/效果组成，不将三个类别硬塞成一个执行路径。

## 10.3 Projectile Domain

投射物是领域对象，不只是一个位置组件。飞行体可以使用 ECS/SoA 存储位置、速度、年龄等高频运动值；其逻辑上下文由 Projectile Registry 管理。

`ProjectileDefinition` 可声明：运动模型（直线、抛物线、追踪、自定义）、碰撞半径、生命期、转向限制、目标保持策略、遮挡策略、命中动作、穿透/弹跳策略。

`ProjectileInstance` 持久化字段包括：ProjectileId、定义版本、OwnerRef、SourceActionRef、Position/Velocity/Orientation、LaunchTime、Age、TargetRef、HomingState、RemainingLifetime、CollisionState、已命中目标集合（有限上限/压缩策略）、随机数流状态和领域自定义状态。

飞行过程按 Projectile Processor 批量更新；Collision/Spatial 提供命中候选；命中后产生 Combat Intent/Effect Command。投射物运动中可能遇到天气、地形和区域效果，可通过 Spatial Query/Environment Query 获取数据；是否转向、减速、燃烧或偏移由定义/Mod 决定。

**加载恢复：** 先恢复位置/速度/目标与随机流，再重建碰撞代理和空间索引；如果目标引用已失效，按定义选择继续沿当前方向飞行、失效销毁或寻找新目标。不能让存档中的 RuntimeHandle 指向错误目标。

## 10.4 Status Effect Domain

管理 Buff、Debuff、DoT、HoT、护盾、控制、免疫、反弹、标记、驱散和叠层。每类效果可使用不同参数结构和结算器；不存在一个带十几个布尔字段的万能 Effect。

通用部分仅包括：定义引用、实例 ID、来源、目标、激活/到期时间、叠层策略、清理资源清单、事件因果键和持久化 envelope。领域语义由 Effect Kind 的专用 handler 执行。

支持的基础策略：Stack、RefreshDuration、ReplaceWeakest、ReplaceOldest、Ignore、MergePayload；驱散按标签/等级/来源类型选择；免疫在应用阶段检查；反弹和转移必须跟踪因果深度避免反弹环。

## 10.5 天赋与技能成长

天赋不需要独立塞入 Core。游戏/Mod 可将天赋表示为：

- 内容定义 + 规则实例（触发/条件/动作）。
- Attribute Modifier 或 Status Effect Definition。
- 技能/施法定义的扩展参数。
- 成长状态聚合（等级、经验、永久计数）。
- 特定领域的同步 hook（例如致死免死、伤害分摊）。

“连续命中同一目标递增伤害”通常由 Rule Instance 保存计数与目标 ID，并安装 Modifier/伤害动作；“免死一次”更适合 Combat Domain 的 Lethal Interceptor + 有状态规则实例；“治疗溢出转护盾”由 Heal Pipeline 专用阶段；“脱离视野首击暴击”由 Visibility/Combat 条件与一次性 Rule 状态协作。这样复杂玩法可以由机制组合完成，而高频结算仍在类型化领域管线中执行。

---

# 11. 空间、导航、碰撞与环境领域

## 11.1 空间模型不预设二维

Spatial Domain 使用明确的 `SpatialFrame` 描述维度、坐标系、单位、原点、轴向和量化精度。逻辑 API 不直接依赖 `System.Numerics.Vector2` 作为唯一类型；可提供 2D/3D 专用数据布局，并允许 Mod 注册更高维或非欧式空间适配，但首版只承诺 2D/3D 欧式空间。

坐标、区域、邻接关系和空间索引彼此独立：

- **Position**：对象在某个 SpatialFrame 中的位置/姿态。
- **Region**：具有边界和语义的区域聚合，例如领地、气候区、安全区、战场。
- **Grid/Tile**：离散格子数据，用于农业、地图建造、策略游戏。
- **Continuous Space**：连续坐标，用于单位移动、投射物、物理代理。
- **Adjacency Graph**：邻接/通行/区域连接关系，不必与物理距离完全一致。

一个世界可以同时包含连续空间、地块网格和区域拓扑；三者通过映射/投影建立关系，而不是把所有位置都强制转成 Tile 坐标。

## 11.2 Navigation、Collision、Visibility 独立

| 子领域 | 职责 | 输入/输出 | 扩展策略 |
|---|---|---|---|
| Navigation | 路径请求、导航数据、路径结果、代价与可达性 | Request → Path/Failure | A*/Dijkstra/Flow Field/层级寻路算法替换 |
| Local Avoidance | 动态邻近障碍与局部避让 | 移动意图 + 邻域 → 修正速度/方向 | ORCA/RVO/游戏自定义模型 |
| Collision | Broadphase、Narrowphase、接触生成 | Collision Proxy → Contact | 2D/3D 后端，碰撞过滤与查询 |
| Line of Sight | 遮挡/视线/射线判定 | Origin + Target + World Snapshot → Visibility | 栅格射线、BVH、物理后端或领域规则 |
| Range Query | 距离、范围、锥形/区域查询 | Query Plan → 稳定候选集 | Spatial Index、Grid、BVH |
| Region Membership | 区域进入/离开、归属 | Object movement → Region events | 多边形/体积/拓扑区域 |

碰撞不自动决定 Gameplay 伤害；它只产生接触/命中候选，领域规则再决定响应。Navigation 不负责战斗攻击距离；Attack Profile 使用 Spatial Query/LOS 进行判断。

## 11.3 地形与环境

Terrain/Environment 可提供高度、坡度、材质、通行系数、遮挡、温度、水分、风、雨、污染、燃烧状态等。不同变量使用不同精度和更新机制。

- 静态地形使用只读分块数据与空间索引。
- 可变环境场使用 Field Domain（Chunked SoA），按区域/格点更新。
- 区域天气状态属于 Weather Aggregate/Region State，不必为每个格子创建实体。
- 火焰、水流、烟雾、生态传播使用独立传播 Processor，按邻域图或物理近似执行。
- `EnvironmentQuery` 返回只读采样值，注明版本和采样时间；调用方不得假设所有场数据都在每 Tick 刷新。

## 11.4 持久化与验收

保存地图静态数据版本、动态场块、区域状态和算法状态中影响未来演化的部分；BVH、导航缓存、碰撞宽相位结构可重建。验收包括 2D/3D API 不互相污染、跨网格连续坐标转换可复现、遮挡查询结果确定、场块并行更新无写冲突、恢复后邻接和空间索引一致。

---

# 12. 经济、资源、生产与农业领域

## 12.1 经济领域拆分

经济不是一个万能 `ResourceComponent`。首版至少区分：

- Resource Catalog：资源类型、单位、精度、可堆叠性、保质期和分类标签。
- Inventory Aggregate：持有量、容量、预留量、容器关系。
- Ledger / Account：货币或可结算资产的借贷与账本。
- Reservation：对未来资源的逻辑锁定，带过期时间与所有者。
- Transaction：多资源、多账户的原子提交请求。
- Trade Order / Contract：交易意图、报价、托管、履约阶段。
- Production Process：输入输出配方、工作站、工人/能源、进度与产物质量。
- Market Model：价格计算、供需统计、税费和手续费规则。

所有资源数量采用明确的单位与数值精度。离散物品优先使用整数计数；可分割液体/能量使用定点数；货币采用最小货币单位整数，不在权威账本中用二进制浮点做金额累加。

## 12.2 资源事务与防复制/丢失

核心 API 概念：

1. **Reserve**：验证可用量，建立带 ReservationId 的预留；预留不等于消费。
2. **Commit**：原子执行扣减、转移、入账或转换；使用幂等 TransactionId。
3. **Release**：取消预留并释放占用。
4. **Compensate**：已提交交易无法物理回滚时，生成可审计的反向账务/补偿操作。
5. **Expire**：预留到期，进入可恢复/自动释放流程。

单个模拟 World 内使用版本检查 + 事务协调器；对同一 Aggregate 串行提交或用 CAS 版本拒绝冲突。多个库存参与的交易先建立预留，再在一个协调事务中确认；任何一项失败则释放所有未提交预留。跨分区/跨服务器的资源转移不首版支持分布式 2PC，采用明确的 Saga/托管账户，且每一步幂等。

```mermaid
sequenceDiagram
    participant A as Producer / Buyer
    participant T as Transaction Coordinator
    participant I1 as Inventory A
    participant I2 as Inventory B / Account
    participant L as Ledger

    A->>T: Begin Transaction(txId)
    T->>I1: Reserve(input resources, txId)
    I1-->>T: Reservation R1
    T->>I2: Reserve capacity / funds (txId)
    I2-->>T: Reservation R2
    T->>T: Validate versions + invariants
    alt All reservations valid
        T->>I1: Commit consume/transfer
        T->>I2: Commit receive/credit
        T->>L: Append balanced ledger entries
        T-->>A: Committed(txId)
    else Any step fails
        T->>I1: Release R1
        T->>I2: Release R2
        T-->>A: Rejected(txId, reason)
    end
```

**核心不变量：** 同一 TransactionId 只能提交一次；资源总量守恒（除非明确的生产/损耗/生成命令）；钱账借贷平衡；预留不能超过可用余额；交易成功事件只能在完整提交后生成。

## 12.3 生产链与多实体协作

Production Process 保存 RecipeId、输入预留、参与者、设备、能源、进度、阶段、质量种子、输出预留和完成状态。多人共同生产时，Contribution Ledger 记录贡献来源/分配规则，订单提交时一次性结算。订单状态是权威数据，工作线程只负责纯计算产率或调度，不可直接扣库存。

## 12.4 农业领域模型

Agriculture Domain 不是“每块地一个单位组件”这么简单。推荐模型：

- `PlotAggregate`：地块身份、面积/边界、所有权/租赁、开垦状态、管理策略、地块级累计状态。
- `SoilCell/SoilChunk`：肥力、水分、pH、养分、盐分、污染等高频/连续变量，按 Field Domain 分块。
- `CropInstance`：作物定义、地块/格子引用、品种、种子质量、生长阶段、播种时间、累计生长度、健康、病虫害、品质形成状态。
- `SeedLot`：种子品种、遗传/品质参数、批次、数量。
- `FarmOperation`：播种、施肥、灌溉、除草、收获、轮作等操作命令。
- `HarvestBatch`：产量、品质、来源地块、收获日期、成本来源。
- `EcologyState`：地块/区域长期生态指标与轮作历史。

作物生长建议由 `CropGrowthProcessor` 基于积温/日照/水分/养分等模型批量推进；具体生长曲线归游戏/Mod，不写入 Core。天气和季节由 Environment/Calendar 提供版本化采样；农业系统声明读取哪些变量及其刷新频率。

## 12.5 季节、天气和农田之间的交互

- Calendar 到季节边界时发布 `SeasonChanged`。
- Weather Domain 发布 `WeatherStateChanged`、`RainfallAccumulated` 等事件，或提供按时段的气象场数据。
- Agriculture 根据事件和场数据调整土壤水分、作物生长和灾害影响。
- Fertility、Moisture、CropQuality 等使用属性/字段计算，但农业状态机仍由 Agriculture 管理。
- 轮作/闲置土地等长期规则由 Plot Aggregate 和 Rule Instance 的历史数据表达。

长期地力变化不能只依赖当前肥力值；要保存轮作历史、闲置季数、投入产出记录和规则累积状态，避免加载后无法重建未来结果。

## 12.6 资源分配、市场和社交分成

资源分配由专门 Allocation Policy/Market Strategy 实现；Rule 可在报价、税费、分配资格和分红比例上提供声明式修饰，但最终执行必须落到库存/账户事务。邻居丰收分成等社交机制需要关系图定位邻居、农业事件触发、经济事务分配，不能在事件回调中直接加库存。

## 12.7 验收标准

- 多库存并发交易不会生成/丢失资源；同一命令重复提交结果幂等。
- 事务中任何一步失败都不留下半扣款/半入库。
- 存档能恢复预留、未完成订单、生产进度、作物阶段和季节时间。
- 土地经营规则在关系/天气/季节变化后增量更新，不对所有地块每个 Tick 扫描。
- 领域方程可由游戏/Mod 替换，不要求改 Core。

---

# 13. 组织、关系图与跨实体协同

## 13.1 关系不是组件字段集合

组织和社交关系采用 Typed Relation Graph。Edge 至少包含：

- EdgeId、RelationTypeId、From ObjectRef、To ObjectRef。
- 有向/无向语义、创建时间、更新时间、状态。
- 关系强度、等级、来源、到期时间和领域扩展字段。
- 唯一约束/冲突组，例如同一对象对同一对象只允许一条 `Alliance`。

关系服务维护正向邻接、反向邻接、按类型索引、按端点索引和可选聚合索引。关系端点删除时必须触发关系清理策略，不能留下悬空外键。多关系并存（友好、交易、亲属、雇佣）必须使用独立 RelationType，不能把各种关系压成单个枚举字段。

## 13.2 组织与成员关系

Team、Faction、Guild、Household、Company 等可以是不同领域 Aggregate。成员关系是一种有向或带角色的边，支持加入/离开、职位、权限、共享资产份额和有效时间。团队规则以组织聚合为 ScopeAnchor，由成员边变化触发 ScopeMembership 索引更新。

## 13.3 协同计算

- 队伍人数、残血数等简单聚合使用增量计数器。
- 相邻协同使用 Spatial/Adjacency 查询，必要时建立局部 Pair Index。
- 伤害分摊需在 Combat Pipeline 中按确定顺序选择分担对象，再通过 DamagePacket 子事务结算。
- 团队共享治疗/生命是资源分配策略，需明确比例、顺序、舍入和失败行为。
- 击杀经验/资源均分属于 Economic/Progression Domain，使用一笔分配事务，不能分别异步发放造成中途退出的不一致。

关系图查询必须有深度/节点上限，避免 Mod 写出无界的“敌人的敌人的朋友”遍历。高频协同查询应通过索引或聚合数据物化，不可每次伤害时扫描全世界。

## 13.4 持久化

保存边 ID、端点 StableId、关系类型、权威属性和到期时间；加载时先恢复端点注册表，再恢复边并重建索引。关系边删除和端点删除都要产生确定事件，供 Rule Runtime 清理引用。

---

## 13.5 状态机与长期工作流

状态机是跨领域可复用的建模工具，但不应强迫每个领域都把业务逻辑改造成通用状态机。建议提供可选 State Machine/Workflow Infrastructure：

- `StateMachineDefinition`：状态、转移、守卫、进入/退出动作、超时和可恢复版本。
- `StateMachineInstance`：当前状态 ID、状态进入时间、持久化变量、待决转移、关联 Timer 与活动上下文。
- Transition Engine：仅响应显式事件/命令/Timer 或条件变更，不逐 Tick 扫描所有状态机。
- Workflow：在 State Machine 上增加事务步骤、补偿步骤、外部请求和幂等执行 ID，适用于交易、建造、任务和长期生产。

技能施放、生产订单、交易合同和任务链可以使用同一状态机基础设施，但各领域仍定义自己的状态 ID、转移合法性、领域事务和失败语义。状态机定义升级必须提供旧状态到新状态的迁移映射；未知状态不得自动映射成默认状态。

---

# 14. Mod 扩展体系：按权限、执行形态和影响范围分级

## 14.1 Mod 权限模型不是简单内容/能力分类

每个 Mod Manifest 应声明多维权限：

- **扩展面**：可新增内容定义、声明式规则、脚本逻辑、领域类型、系统 Processor、算法实现或底层存储后端。
- **访问面**：可读哪些数据、哪些查询、哪些领域事件、哪些属性和关系。
- **修改面**：可产生哪些命令、安装哪些 Modifier/Effect、改变哪些定义。
- **替换面**：可否覆盖定义、替换策略、替换算法、替换系统节点。
- **作用范围**：单对象、组织、区域、全世界、所有世界、启动时注册。
- **执行权限**：声明式、沙箱脚本、受信任程序集、宿主特权代码。
- **资源预算**：CPU 指令数、目标扇出、内存、事件数、Timer 数量、持久化字节。

权限应采用最小授权。能表达“攻击命中后对目标添加一个效果”的 Mod 不应因此获得读取全世界 ECS 内存的权限。

## 14.2 扩展层级矩阵

| 层级 | 能力范围 / API 契约 | 性能成本 | 权限边界 | 生命周期 / 依赖 | 持久化责任 | 失败隔离 / 替换 |
|---|---|---|---|---|---|---|
| L0 内容扩展 | 新增物品、技能、作物、伤害类型、规则定义、配方、地块类型等纯数据 | 最低；加载时校验/索引 | 只能注册声明数据，不能任意读写运行时 | 依赖定义 Schema；加载前注册，世界启动激活 | 定义包与版本由 Mod 管理；实例状态由领域管理 | 验证失败拒绝加载；运行时不可任意改 Schema |
| L1 声明式规则扩展 | Trigger/Condition/Target/Action Plan、Modifier、Effect 模板 | 中低；编译成计划/字节码，事件/Dirty 驱动 | 只能调用获批 Query 和 Domain Action | 依赖事件/属性/动作 ID；热加载需安全点 | RuleInstance state blob + 定义版本 | 指令预算、扇出预算；定义可替换，运行实例需迁移 |
| L2 脚本逻辑扩展 | 复杂条件、定制计算、策略胶水、有限自定义状态 | 中高；解释/JIT/宿主调用成本 | 沙箱 host function 白名单；无任意文件/网络/内存访问 | 依赖 Script ABI、Domain API 版本；脚本模块可按安全点更新 | Script state schema + deterministic state | 指令燃料/超时/内存限额；脚本可隔离停用；版本迁移 |
| L3 领域机制扩展 | 新领域对象类型、专用状态机、命令处理器、效果种类、专用查询 | 取决于实现；可编译优化 | 只能经授权领域端口；声明读写集 | 依赖 Core SPI + 领域扩展 API；需初始化/销毁钩子 | 自定义 Snapshot DTO、Codec、Migration | 强验证；通常仅受信任代码；可替换须版本/状态迁移 |
| L4 算法替换 | 寻路、市场定价、天气求解、资源分配、导航成本策略 | 可接近原生；热路径调用 | 算法输入快照/输出值，不直接改世界 | 依赖算法接口 ABI 与数据版本；按安全点切换 | 算法内部状态若影响未来结果则提供 Snapshot；否则纯函数 | 可回退默认实现；A/B/Shadow 比对；不可中途切换半次执行 |
| L5 系统级扩展 | 注册 Scheduler Processor、阶段约束、批处理更新、GPU Kernel | 高风险但可高性能 | 明确 ReadSet/WriteSet、Threading Contract、分区范围 | 依赖 Scheduler SPI、领域 Schema；启动或安全点注册 | 系统状态和版本化快照自行声明 | 受信任代码；异常回滚/停止世界；热卸载有限 |
| L6 特权数据/宿主扩展 | 自定义存储、序列化后端、原生库、引擎/平台集成、内存布局访问 | 最低开销/最高风险 | 完整受信任权限，需签名/白名单/开发者显式启用 | 强依赖宿主与运行时版本；通常重启加载 | 自定义存储格式和迁移必须负责 | 不提供安全隔离承诺；崩溃可能影响进程；不支持任意热替换 |

所有层级均要提供：`ModId`、SemVer、Core API compatibility range、定义依赖、可选依赖、冲突声明、能力清单、文件哈希、签名/来源元数据和迁移版本。

## 14.3 数据驱动、脚本与编译型 Mod 的选择

### 数据驱动 Mod

优先覆盖常见内容与规则组合：天赋数值、事件触发、条件、目标过滤、修饰器、状态效果、冷却、定时任务、资源转移、土地收益等。声明式规则在加载时校验 AST、类型、依赖和预算，然后编译为 bytecode/plan。不可将每个表达式解释器调用散落在每个实体的热循环中。

### 脚本 Mod

适用于组合逻辑复杂、但频率不高或可批量化的逻辑。必须提供确定性受限 API、指令预算、可控内存、版本化 State Schema 和无 IO 默认策略。

- 可选脚本运行时：Lua、Wasm 或自建受限 DSL VM；首版不锁定。
- 对不可信代码，Wasm 沙箱更适合明确的宿主函数白名单与资源限额；但边界调用和序列化成本必须基准验证。
- 脚本不得在每个实体每个 Tick 中频繁通过跨语言宿主调用读取字段；应批量传入只读数据或让宿主执行声明式动作。
- 脚本逻辑若参与权威模拟，所有时间、随机数、查询和命令都必须经宿主接口；禁止直接读墙钟或系统 RNG。

### 编译型 Mod

适用于高频领域机制、复杂数据结构、算法替换和专业模拟。程序集 Mod 必须被视为受信任代码。`AssemblyLoadContext` 可用于依赖版本隔离和协作式卸载，但**不提供安全沙箱**；不能用它执行来源不可信的代码。

### Native AOT 的取舍

若宿主选择 Native AOT，动态程序集加载与运行时代码生成存在平台限制；因此需保留声明式/脚本 Mod 路径或改用进程外扩展。Native AOT 不能与“任意 C# Mod 动态加载”同时作为默认承诺。应将 `DynamicModHost` 和 `AotHost` 作为不同发布配置验证，而不是在同一宿主里假设二者没有冲突。

## 14.4 Mod Manifest 与依赖解析

```yaml
id: studio.example.ecology-pack
version: 1.4.0
api:
  core: ">=1.0.0 <2.0.0"
  domains:
    agriculture: ">=1.2.0 <2.0.0"
dependencies:
  required:
    - id: base.agriculture
      range: ">=2.0.0"
  optional:
    - id: base.weather
      range: ">=1.0.0"
conflicts:
  - id: studio.example.old-climate-overhaul
capabilities:
  - rules.declare
  - query.agriculture.plot.read
  - command.agriculture.soil.modify
  - event.environment.damage.resolved.subscribe
budgets:
  max_rule_instances: 250000
  max_targets_per_activation: 512
  max_commands_per_tick: 10000
  script_fuel_per_call: 50000
save:
  schema: studio.example.ecology-pack.save.v3
  migration_from: [v1, v2]
```

加载流程：解析清单 → 版本约束求解 → 冲突检测 → 能力授权 → Schema/Codec 注册 → 定义加载 → 规则编译/算法预检 → 依赖拓扑排序 → 注册阶段执行 → 世界激活。存在循环依赖时要求 Mod 明确拆分声明依赖与运行时服务依赖；无法拓扑排序则拒绝组合。

## 14.5 覆盖、替换与冲突

- 内容定义默认唯一命名空间，不允许不同 Mod 静默覆盖同 ID。
- 显式 Override 必须声明目标 ID、兼容版本范围、替换优先级与回退定义。
- 多 Mod 修改同一属性优先走 Modifier 叠加组，不覆盖对方数值。
- 多 Mod 需要同一领域扩展点时使用 Hook Registry 的阶段/优先级/冲突组。
- 同一个 Algorithm Slot 同时只能有一个默认赢家；其他实现可处于 Shadow Test 或备选状态。
- Mod 互斥关系在加载时解决；运行时不能临时抢夺同一资源而不经过安全点。

## 14.6 动态领域类型与 Schema 注册

允许 Mod 注册新的 Definition Kind、Instance Kind、Command Type、Event Type、Codec、Migration 和 Domain Query Provider。类型标识必须是稳定字符串/数值注册 ID，不得用 CLR AssemblyQualifiedName 作为存档格式。

运行中添加类型需要经过 Schema Epoch 屏障：暂停相关写入、验证依赖、注册 Codec/Query/Processor、更新 World Schema Manifest，再激活实例。对已有大规模 ECS Archetype 直接修改结构可能触发昂贵迁移；首版建议新增独立数据表或组件类型，在下一安全点创建，不支持对现有存档结构静默注入字段。

## 14.7 动态卸载和清理

卸载步骤：停止新触发 → 等待正在执行的批次结束 → 处理待执行命令/事件 → 根据卸载策略移除/迁移规则实例、效果、Modifier、Timer、关系扩展和领域对象 → 保存/保留未知数据 → 注销查询与处理器 → 释放脚本/程序集资源。

若 Mod 的领域对象仍被其他 Mod 引用，卸载必须失败、进入隔离状态或转为 MissingMod Placeholder；不能直接删除造成数据损坏。

---

# 15. 持久化、快照、恢复与长期演化

## 15.1 持久化是领域契约，不是对象图序列化

每个数据域必须明确：权威状态是什么、派生状态是什么、缓存如何重建、运行时句柄如何重建、未知数据如何保留。存档格式只包含稳定逻辑标识和版本化 DTO，不包含：

- ECS 内部 archetype/chunk 内存布局。
- C# 对象引用、指针、RuntimeHandle、委托、闭包、线程任务或锁。
- 依赖当前进程随机顺序的 Dictionary/HashSet 序列化内容。
- 只为性能存在且可以重建的索引/缓存。

## 15.2 权威数据、派生数据与缓存分类

| 状态类型 | 示例 | 保存策略 |
|---|---|---|
| 权威状态 | 实体持久组件、聚合余额、地块肥力、组织关系、技能冷却、作物阶段 | 必须保存 |
| 未来结果相关状态 | RNG 流、连续命中计数、免死已用标志、蓄力进度、订单阶段、Timer 到期时间 | 必须保存 |
| 可重建派生状态 | 空间索引、关系反向索引、Rule Trigger Index、属性缓存、导航缓存 | 重建；可选择保存校验摘要 |
| 诊断状态 | Trace、最近错误、性能历史 | 可选，独立诊断存档 |
| 外部运行时状态 | 未完成 HTTP Task、文件句柄、音频实例 | 不保存对象；保存请求描述/恢复策略 |
| 临时执行状态 | 已提交批次中的栈局部变量、Worker 临时缓冲 | 不保存；快照只能发生在提交屏障 |

每个领域模块必须在 `Snapshot Contract` 中逐字段分类。任何可能改变未来 Gameplay 结果的字段不得误标为缓存。

## 15.3 Snapshot Envelope

每个世界存档由 Manifest、Schema Catalog、World Snapshot、Domain Chunks、Rule State、Scheduler State、Event/Timer Queue、RNG State、Mod State、Migration Journal 和完整性校验组成。

Manifest 至少保存：

- SaveFormatVersion、EngineNeutralRuntimeVersion、SimulationSchemaEpoch。
- WorldId、SaveId、SnapshotTick、各 TimeDomain 时间值。
- Game Content Build ID / Hash。
- 完整 Mod 列表、版本、内容哈希、依赖与权限清单。
- Domain Module 清单及版本。
- RNG 算法版本和流注册表版本。
- 存档分块索引、编码器 ID、压缩算法 ID、校验和。
- 最后一次完整快照和增量日志位置。

## 15.4 规则实例状态保存

每个 RuleInstance 的持久化结构：

```csharp
public sealed record RuleInstanceSnapshot(
    StableId InstanceId,
    DefinitionId DefinitionId,
    int DefinitionVersion,
    string DefinitionContentHash,
    ObjectRef? ScopeAnchor,
    RuleInstanceLifecycle Lifecycle,
    long ActivatedAtTick,
    TimePoint? ExpiresAt,
    TimePoint? NextDueAt,
    long LastEvaluatedVersion,
    int StackCount,
    long TriggerCount,
    ReadOnlyMemory<byte> StatePayload,
    string StateSchemaId,
    IReadOnlyList<StableId> OwnedLogicalResources);
```

`OwnedLogicalResources` 只保存可被重新关联的逻辑 ID，不保存运行时 Subscription Handle 或委托。加载时根据 Rule Definition 与状态 Payload 重建订阅、Modifier、Timer 等资源。对于“规则已触发但效果仍存在”的玩法，效果实例应独立持久化，不能只保存规则激活标志。

## 15.5 事件队列与 Timer 持久化

快照屏障必须记录：

- 未消费关键 Event Envelope（包括事件 ID、序列、因果链、payload schema）。
- 当前消费位置/批次编号。
- 仍有效的 Timer 逻辑描述、到期 TimeDomain、周期策略和 owner。
- Outbox 已生成但未确认的外部消息及幂等 ID。

是否保存所有历史事件由回放/审计配置决定；恢复未来模拟只需要保存待处理事件与影响未来结果的检查点/消费位置，不必保存永远不会再被消费的全部历史事件。

## 15.6 RNG 与确定性恢复

不用 `System.Random` 的进程默认种子或全局共享 RNG 作为 Gameplay 权威随机源。推荐可版本化的独立 RNG Stream：

- World Stream、Partition Stream、Entity/Rule Stream 或领域子流。
- 每条流保存算法版本、状态字和调用计数。
- Stream 派生采用 StableId + Namespace + World Seed 的稳定哈希。
- 并行任务使用独立子流；禁止多个 Worker 竞争同一个 RNG 对象。
- 在关键随机结算时可以记录 Draw Index/结果摘要用于回放诊断。

跨平台位级确定性需进一步约束浮点、三角函数、SIMD 和 GPU 结果。若网络 lockstep 是产品硬需求，应使用定点数/量化数值并锁定确定性数学库；仅有“逻辑顺序相同”不意味着不同 CPU/GPU 浮点结果完全相同。

## 15.7 资源事务和生产工作流恢复

存档只允许在事务一致性边界捕获。未提交的临时命令缓冲不应被当成权威状态保存；如果某个跨 Tick 工作流已经建立资源预留，则必须保存其 ReservationId、资源版本、到期时刻、事务状态与恢复策略。

- `Pending`：可恢复续执行，先校验关联聚合版本。
- `Reserved`：恢复后继续提交或释放；由领域规则决定。
- `Committed`：保存已提交账本/交易 ID，不重复执行。
- `Compensating`：保存补偿步骤进度，确保幂等。
- `Expired/Rejected`：保留审计或清理记录。

## 15.8 异步请求恢复

异步请求必须使用 `ExternalRequestDescriptor`：RequestId、Provider/Operation、输入摘要、请求时间、期望提交策略、幂等键、当前状态。Task 本身不能保存。

恢复策略可选择：

- Reissue：幂等地重新发出请求。
- AwaitExternal：等待外部系统恢复并回传结果。
- Drop：丢弃并生成补偿/失败事件。
- Reconcile：重新读取外部权威状态后校正本地工作流。

外部结果必须在输入队列按确定序号进入模拟，不能回调线程直接改权威状态。

## 15.9 加载事务与原子性

加载分阶段进行：

1. **Preflight**：校验文件格式、校验和、Mod/Domain 依赖、Codec 与 Migration 可用性；不修改当前活动世界。
2. **Create Staging World**：在隔离的临时 World 中创建存储和 ID Registry。
3. **Restore Primary Records**：恢复 ECS/聚合/Field/Global 权威状态，但先不激活系统。
4. **Restore Relations & References**：建立跨域引用、关系边、规则作用域和领域对象引用。
5. **Migrate Definitions/Instances**：执行规则状态、Mod 数据和领域 Schema 的纯/受控迁移。
6. **Rebuild Derived Structures**：重建索引、缓存、Scheduler Plan、订阅和 Timer Index。
7. **Validate Invariants**：检查孤儿引用、资源总量、账本平衡、关系完整性、属性依赖无环、规则定义可解析。
8. **Resume Due Work**：将到期 Timer/事件放入受控恢复队列，明确是否在恢复的第一个 Tick 处理。
9. **Atomic Swap**：成功后替换当前 World；任一步失败，销毁 Staging World，原世界不受影响。

**禁止原地半加载。** 对大型世界可采用分区懒加载，但每个分区必须达到自己的完整可用状态后才对权威模拟开放。

## 15.10 Mod 缺失、未知数据与版本迁移

- 存档所需 Mod 缺失且其数据影响 Gameplay 时，默认拒绝正常启动并指出依赖；可提供只读检查或显式降级模式。
- Unknown Definition/State 应作为带命名空间、Schema ID、版本、原始 Payload 的 Opaque Record 保留，不能静默丢弃。
- MissingMod Placeholder 只用于展示/保留引用，不允许执行未知规则或猜测行为。
- 定义升级与实例迁移分开：Definition 更新可保持旧实例版本兼容，也可通过 Migration 将实例状态升级到新 Schema。
- 迁移函数应版本化、可重复测试、尽量纯函数；需要世界上下文的迁移必须标记执行阶段与读写权限。
- Migration 先在副本上运行并校验，再写入新存档；保留旧存档备份和 Migration Journal。
- 跨版本世界演化是游戏内容政策，不可由框架猜测。框架提供 Migration API 与兼容检测。

## 15.11 保存一致性与增量快照

首版使用“提交屏障 + 不可变 Snapshot View + 后台压缩/写盘”。快照捕获只在一致性版本上进行；IO 后台可并行，但不得读取会继续变化的可变对象。

可采用完整快照 + 增量日志：周期性完整快照作为恢复锚点，增量日志记录权威事务/状态变更。日志必须有序号、校验和与幂等提交 ID。压缩、截断和快照轮换通过原子文件替换/目录事务保证可恢复。

编码格式：

- 开发调试与 Mod 可读性：JSON/CBOR 类文本或结构化格式。
- 高吞吐生产存档：可评估 MessagePack/Protobuf/自定义列式块编码。
- 无论使用什么编码器，都通过显式 DTO + Schema ID + Version，不反射序列化运行时对象图。
- 使用 source-generated codec 可降低反射和启动开销；必须验证 AOT、第三方库版本与安全配置。

---

# 16. CPU/GPU、并发、性能与规模目标

## 16.1 规模目标必须按负载模型定义

“10 万实体”不足以代表真实 Gameplay 成本。压测必须同时定义：实体数量、活跃比例、规则实例数、效果实例数、事件率、Timer 数、关系边数、空间密度、跨域命令数、存档大小和 Mod 复杂度。

建议采用三个等级：

| 等级 | 规模轮廓 | 目标用途 |
|---|---|---|
| P0 基线 | 100k 对象，80% 为低频/静态，20k 高频 ECS，低规则事件密度 | 验证内核调度和数据布局不会被基础设施开销压垮 |
| P1 典型混合 | 100k 对象，10k-20k 活跃实体，50k RuleInstance，100k Effect/Modifier，100k-300k Timer，关系边 200k-500k，事件 10k-30k/s | 常规产品压力基线 |
| P2 高规模 | 500k 对象，50k 活跃实体，100k-250k RuleInstance，500k Effect/Modifier，1M Timer，关系边 1M+，事件峰值 50k-100k/s | 验证分区、降频、批量处理和队列背压 |

上述数量是压测场景参数，不是无条件性能承诺。实际吞吐取决于每次规则执行成本、目标扇出、条件复杂度和领域事务冲突率。

## 16.2 规则执行成本模型

Rule Runtime 的主要成本由以下乘积决定，而不只是规则定义数量：

`Cost ≈ TriggerRate × CandidateInstances × GuardCost × TargetFanOut × ActionCost × ConflictCost`

必须追踪：

- 定义数、实例数、每种 Trigger 的订阅数。
- 平均/最大候选规则数、条件命中率、Guard 指令数。
- 每次激活目标数、动作数、命令数。
- 每 Tick Dirty Key 数、条件重算数。
- 规则链因果深度、重复触发率、预算中止率。
- Modifier 活跃数量、属性重算次数与缓存命中率。
- Timer 到期峰值、事件队列滞后和队列高水位。

**不可接受的实现：** 对每个 Tick 扫描全部 Rule Definition × 全部 Entity；每个实体挂大量堆对象和闭包；每个持续效果独立创建 Task/Timer；每个事件都跨脚本边界逐字段访问宿主 API。

## 16.3 优化路径

1. 静态规则编译：AST → 类型化 bytecode/执行计划；常见条件进行常量折叠、属性引用预绑定和查询计划预编译。
2. 依赖索引：Event/Dirty/Timer/Relation/Spatial 分开索引，按来源唤醒。
3. 批量执行：将同一 Rule Definition 的实例按数据布局分组执行，避免每个实例虚调用。
4. 事件合并：只对语义允许合并的 Dirty/统计型事件做 coalescing；不能合并伤害、交易等关键事件。
5. 聚合缓存：队伍人数、邻域作物数、区域温度均值使用增量统计/区域汇总。
6. 内存管理：Struct-of-Arrays、对象池/数组池、批次缓冲、无分配迭代器；避免长期运行中临时 LINQ、闭包和装箱。
7. 热冷数据拆分：常更新字段与低频元数据分开存储。
8. 分区：按区域/逻辑集群分区，但跨分区规则明确消息和一致性边界。
9. LOD：远离玩家或对玩法不敏感的数据可降频，需保存积分/补偿状态。
10. 诊断采样：完整解释 DAG 不应始终对全世界开启；生产模式按采样/事件级别记录。

## 16.4 多线程模型

推荐“单写者分区 + Worker 只读快照/写缓冲”：

- 每个 Partition 有稳定 ID 与逻辑拥有者；Worker 运行不相交的读写集任务。
- Worker 输出 CommandBuffer/Intent Buffer，不持有权威领域对象可变引用。
- 同一 Aggregate 的写操作归属一个事务执行器。
- 跨分区影响通过 Message/Intent 在交换屏障提交，消息排序稳定。
- Scheduler 按 ReadSet/WriteSet 和 Partition Scope 生成并行批次。
- 多线程不代表完全没有锁；锁只用于入口队列、资源注册和宿主接口，不在每个 Entity 循环里竞争全局锁。

## 16.5 GPU 的职责边界

GPU 是可选计算后端，不是权威规则后端。

适合 GPU：天气/湿度/污染/火焰等大块数值场的 stencil/扩散；大批量路径代价场；统计归约；纯函数式、无随机状态副作用的批量计算。

不适合 GPU：任意 Mod 脚本；大量不规则对象图遍历；资源事务；规则事件分发；战斗优先级仲裁；跨对象关系频繁变更；需要精确可复现的离散随机流程。

GPU Kernel 必须声明：输入版本、输出缓冲、数值精度、最大批次、完成屏障和 CPU fallback。结果在指定提交屏障写回，并标记计算版本。若 GPU 计算结果可能跨硬件不同，不能把它直接用于要求跨平台 lockstep 的权威决策；应使用容差验证、固定实现或 CPU 确定性版本。

## 16.6 高密度区域与跨实体依赖

高密度区域中空间候选数量可能从近似常数退化为 O(N)。需支持：空间分层网格/BVH、区域上限、局部 Pair Cache、聚合规则、事件合并和最大目标扇出。对“周围有多少友军”这种高频条件，应维护聚合计数，而不是每次查询把半个世界拉出来。

## 16.7 长期稳定性

运行小时/天级的压力测试应监控：

- Managed Heap、LOH、GC Gen2 次数、Pinned Object、Native Memory。
- Timer/Subscription/RuleInstance 数量趋势。
- 过期 Effect/Relation/Reservation 是否持续增长。
- 未完成 Outbox 和事件队列滞后。
- 索引一致性、RuntimeHandle generation 溢出保护。
- 分区负载倾斜和调度 DAG 重建频率。
- Mod Disable/Unload 后资源是否释放。

---

# 17. 技术栈建议与第三方组件评估

> 本节将“官方已核实事实”与“本项目架构判断”分开。库的选择必须由可复现基准、许可证审查、AOT/引擎适配和维护状态决定，不能只引用项目方性能数字。

## 17.1 .NET 与 C# 基线

截至 2026-12-15，Microsoft 官方支持策略显示 .NET 10 为 LTS，.NET 11 为 STS；两者都处于支持期，官方列出的支持终止窗口均在 2028 年 11 月。C# 14 对应 .NET 10，C# 15 对应 .NET 11。生产基线推荐 **.NET 10 LTS + C# 14**，在 CI 中加入 .NET 11 测试轨道，但不因最新版本而自动将 STS 作为唯一生产基线。参考：[.NET Support Policy](https://dotnet.microsoft.com/en-us/platform/support/policy)、[C# language versioning](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/language-versioning)。

建议：

- `Gsr.Abstractions`：面向稳定公共契约，尽量减少运行时依赖。
- `Gsr.Runtime`：.NET 10 主实现，允许无头服务/工具。
- `Gsr.EngineAdapter.*`：各引擎单独适配，不允许引擎 SDK 依赖进入 Core。
- `Gsr.ModHost.Dynamic`：可动态加载受信任程序集的宿主配置。
- `Gsr.ModHost.Aot`：可选 Native AOT 发布配置，限定动态扩展能力。

引擎若不能运行 net10 程序集，可选择经验证的兼容目标框架或进程外模拟服务。不要仅为“兼容所有引擎”而把 Core API 降到最低公共分母；应对目标引擎运行时版本做单独 PoC。

## 17.2 Native AOT 与动态 Mod 的冲突

Microsoft 文档明确列出 Native AOT 的限制，包括不支持动态程序集加载（如 `Assembly.LoadFile`）和运行时代码生成。由此得到的架构结论是：支持 Native AOT 的发行形态应优先使用数据/DSL/Wasm 或预先链接的扩展；允许任意 C# 程序集动态载入的形态应使用常规 CoreCLR 宿主，二者是不同部署能力组合。参考：[Native AOT deployment overview](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)。

## 17.3 ECS 组件评估

**候选而非锁定：** Friflo.Engine.ECS、Arch、DefaultEcs、Flecs.NET、或自建 SoA。Friflo 项目公开信息包含 .NET 10、Unity/Godot 等支持说明、关系、命令缓冲、查询生成和 MIT 许可；这些是候选评估信息，不代表它已经满足本框架的持久化、确定性和长期 API 需求。参考：[Friflo.Engine.ECS](https://github.com/friflo/Friflo.Engine.ECS)。

ECS 选型必须通过以下 PoC：

- 100k/500k Position+Velocity 批量更新。
- 高比例动态增删组件的结构变更。
- 多线程查询和 CommandBuffer 提交顺序。
- 自定义 allocator、AOT、Unity/目标引擎可用性。
- 稳定 ID 与 RuntimeHandle generation。
- 自定义快照 DTO，而非依赖库内置的整库 JSON 序列化。
- 复杂跨实体引用与关系查询。
- Memory allocation/GC 和长运行稳定性。

如第三方 ECS 的内存布局、结构变更、确定性或调试能力与需求冲突，可以只在移动/弹体等局部使用 ECS，其他数据域使用专用 SoA。

## 17.4 序列化与 Schema

推荐先定义项目自己的 `IStateCodec<T>`、`ISnapshotParticipant` 和 `IMigrationStep`，再比较编码器。候选包括：

- `System.Text.Json`：调试性好、生态内置；source generation 可减少反射启动成本、内存使用并改善 AOT 适配。参考：[System.Text.Json source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation-modes)。
- MessagePack-CSharp：适合二进制高吞吐场景，需要审计版本演进与安全配置；截至本稿日期项目发布记录出现 4.x 维护路线变化，版本锁定前应核对发布说明与兼容策略。参考：[MessagePack-CSharp releases](https://github.com/MessagePack-CSharp/MessagePack-CSharp/releases)、[security policy](https://github.com/MessagePack-CSharp/MessagePack-CSharp/security)。
- Protobuf：适合需要显式字段编号和跨语言 schema 的部署；对 Mod 自定义类型要管理 schema 注册与兼容规则。

**推荐基线：** 开发期 JSON/source-gen codec；性能数据证明需要时为高频/大体量数据增加二进制块 codec。无论编码器如何选，逻辑数据模型与存档 Schema 必须独立。

## 17.5 脚本运行时

Wasm 是受限脚本的重要候选。Wasmtime 提供 .NET embedding；其 API 可配置 fuel 消耗以限制无限循环，但燃料策略、宿主调用阻塞、内存和栈限制仍需具体配置与安全评估。参考：[Wasmtime language integration](https://docs.wasmtime.dev/lang.html)、[Wasmtime .NET Store API](https://bytecodealliance.github.io/wasmtime-dotnet/api/Wasmtime.Store.html)。

首版推荐：

1. 先实现纯声明式 AST 与受限 bytecode VM。
2. 再将 Wasm 作为可选 L2 扩展运行时进行 PoC。
3. 对于可信高性能领域 Mod，允许编译型 .NET 扩展。
4. 不将任意脚本解释器调用放入最内层实体批处理循环。

## 17.6 插件装载与生命周期工具

.NET `AssemblyLoadContext` 支持加载可收集程序集上下文并启动协作式卸载；微软明确说明卸载不是安全隔离，卸载完成依赖引用释放和 GC。官方 API 资料也明确写明 AssemblyLoadContext 不提供安全功能。因此：可信程序集版本隔离可用它，不可信 Mod 必须放进受限运行时或进程隔离。参考：[Assembly unloadability](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability)、[AssemblyLoadContext](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.loader.assemblyloadcontext)。

## 17.7 工具链

- BenchmarkDotNet：纯微基准与分配/GC/CPU 对比；不能替代端到端世界压测。参考：[BenchmarkDotNet Getting Started](https://github.com/dotnet/BenchmarkDotNet/blob/master/docs/articles/guides/getting-started.md)。
- OpenTelemetry：指标、日志、Trace 的通用导出接口；用于跨进程宿主、存档和 Mod Host 可观测性。参考：[OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/)。
- Generic Host：可用于无头服务的生命周期、配置和关闭管理，但不是模拟内核的一部分。参考：[.NET Generic Host](https://learn.microsoft.com/en-us/dotnet/core/extensions/generic-host)。

## 17.8 待验证技术决策

| 决策 | 备选 | 验证方法 | 决策期限 |
|---|---|---|---|
| ECS 后端 | Friflo / Arch / 自建 SoA / 混合 | 100k/500k + 动态结构 + AOT PoC | 阶段 1 结束 |
| DSL 执行方式 | AST 解释 / bytecode / SourceGen 专用执行器 | 规则基准 + Mod 规模测试 | 阶段 2 结束 |
| 脚本运行时 | Wasm / Lua / 不提供通用脚本首版 | 安全边界、燃料、跨语言开销 | 阶段 3 前 |
| 存档编码器 | JSON SourceGen / MessagePack / Protobuf | 存档尺寸、吞吐、迁移、AOT、未知字段 | 阶段 2 结束 |
| GPU | CPU-only / Compute backend | 数值场规模、同步成本、确定性误差 | 阶段 4 |
| 跨平台确定性等级 | 同机回放 / 同平台 / 跨架构 lockstep | 固定数据集多机回放哈希 | 产品需求冻结前 |

---

# 18. 核心 API 与契约示例

以下为证明架构可落地的最小契约示例。它们不是要求所有领域实现统一接口；领域 API 应保持专用，Core 只定义必要生命周期和调度边界。

## 18.1 模块注册契约

```csharp
public interface ISimulationModule
{
    ModuleDescriptor Describe();
    void Register(ModuleRegistrationContext context);
    void OnWorldCreated(WorldContext world);
    void OnWorldRestored(WorldContext world, RestoreContext restore);
    void OnWorldStopping(WorldContext world);
}

public sealed class ModuleRegistrationContext
{
    public DefinitionRegistry Definitions { get; }
    public EventTypeRegistry EventTypes { get; }
    public CommandRegistry Commands { get; }
    public RuleExtensionRegistry RuleExtensions { get; }
    public SchedulerRegistry Scheduler { get; }
    public SnapshotRegistry Snapshots { get; }
    public DomainPortRegistry DomainPorts { get; }
}
```

`ISimulationModule` 是模块装配生命周期，不是万能玩法接口。Combat Module 仍注册 `IDamageStageHandler`；Agriculture Module 仍注册 `ICropGrowthModel`；Navigation Module 仍注册 `IPathfinder`。

## 18.2 调度 Processor 契约

```csharp
public sealed record ProcessorDescriptor(
    SystemId Id,
    string Domain,
    ReadSet Reads,
    WriteSet Writes,
    IReadOnlyList<SystemId> Before,
    IReadOnlyList<SystemId> After,
    TimeDomainId TimeDomain,
    ProcessorFrequency Frequency,
    DeterminismLevel Determinism,
    ParallelismMode Parallelism,
    FailurePolicy FailurePolicy);

public interface ISimulationProcessor
{
    ProcessorDescriptor Describe();
    void Execute(in ProcessorContext context, CommandBuffer output);
}
```

Execute 读的是 Context 提供的只读查询视图；它不能从外部 ServiceLocator 拿到可变世界引用。写入通过 CommandBuffer/Intent 交回协调器。

## 18.3 事件、命令、查询契约

```csharp
public interface IEventHandler<in TEvent>
{
    void Handle(in TEvent evt, in EventContext context, CommandBuffer output);
}

public interface IDomainCommandHandler<TCommand, TResult>
{
    CommandResult<TResult> Execute(
        in TCommand command,
        in DomainTransactionContext context);
}

public interface IReadOnlyQuery<out TResult> { }
```

事件处理器不可返回“直接修改世界”的对象。`CommandBuffer` 中每项命令有稳定 CommandId、调用源、因果 ID、权限上下文和幂等键。

## 18.4 Rule Extension 契约

```csharp
public interface IRuleConditionEvaluator<TPayload>
{
    ConditionDescriptor Describe(); // 依赖字段、类型、纯度、成本
    bool Evaluate(in ConditionContext context, in TPayload payload);
}

public interface IRuleActionHandler<TAction>
{
    ActionDescriptor Describe(); // 可写域、预算、事务语义、事件输出
    ActionResult Execute(
        in RuleExecutionContext context,
        in TAction action,
        CommandBuffer output);
}
```

声明式 DSL 只引用 `ConditionTypeId` / `ActionTypeId` 和序列化 Payload；注册器负责把 ID 解析到受信任执行器。高权限脚本不得绕过这些 Action Handler 直接访问存储层。

## 18.5 领域专用契约示例

```csharp
// Combat: 只参加指定伤害阶段，不代表所有领域通用处理器
public interface IDamageStageHandler
{
    DamageStageDescriptor Describe();
    void Resolve(ref DamageResolutionContext context);
}

// Navigation: 专门的算法替换点
public interface IPathfinder
{
    PathResult FindPath(in PathRequest request, in NavigationSnapshot snapshot);
}

// Agriculture: 专门的作物模型
public interface ICropGrowthModel
{
    CropGrowthResult Evaluate(in CropGrowthInput input);
}

// Economy: 领域事务，不以通用 Effect 代替
public interface IInventoryTransactionHandler
{
    TransactionResult Execute(in InventoryTransaction request, InventoryTransactionContext context);
}
```

这些例子展示“扩展协议按领域设计”。算法实现是纯计算接口；事务处理器负责权威变更；同步伤害处理器负责领域结算。不能用一个 `IPlugin.Execute(object)` 取代它们。

## 18.6 Snapshot 与 Migration 契约

```csharp
public interface ISnapshotParticipant
{
    SnapshotDescriptor DescribeSnapshot();
    void Capture(in SnapshotContext context, SnapshotWriter writer);
    void Restore(in RestoreContext context, SnapshotReader reader);
    void ValidateRestoredState(in RestoreValidationContext context);
}

public interface IMigrationStep
{
    MigrationDescriptor Describe();
    MigrationResult Apply(
        in MigrationContext context,
        ReadOnlyMemory<byte> oldPayload,
        SnapshotWriter newPayload);
}
```

Snapshot Writer 只写逻辑 DTO；Migration 不允许修改活动 World。必须声明输入/输出 Schema、来源版本、是否需要领域查询和失败策略。

---

# 19. 关键流程图与时序

## 19.1 世界启动

```mermaid
flowchart TD
    A[Host 创建 Runtime] --> B[加载 Core 与 Domain Modules]
    B --> C[加载 Mod Manifest]
    C --> D[求解依赖 / 权限 / 冲突]
    D --> E[注册 Schema / Codec / Event / Command]
    E --> F[注册 Rule Action / Condition / Processor]
    F --> G[加载定义并编译规则计划]
    G --> H[创建 World Stores 与 Registries]
    H --> I[生成初始对象 / 领域聚合 / 场数据]
    I --> J[构建关系 / 空间 / 属性依赖索引]
    J --> K[建立 Scheduler DAG 并验证环]
    K --> L[激活 World，开放命令入口]
```

关键检查：所有 TypeId 唯一；所有强依赖可解析；规则引用无非法环；读写集冲突合法；存档 Codec 已注册；权限未超出宿主策略。

## 19.2 Mod 加载与注册

```mermaid
sequenceDiagram
    participant M as Mod Package
    participant R as Mod Registry
    participant V as Validator / Resolver
    participant H as Host Capability Gate
    participant D as Domain Registries
    participant W as World

    M->>R: Manifest + Package Hash
    R->>V: Resolve dependencies, conflicts, API ranges
    V->>H: Request capability grants
    H-->>V: Granted / Denied
    V->>D: Register schemas, codecs, events, commands
    D-->>V: Registration diagnostics
    V->>D: Compile definitions and Rule Plans
    D-->>R: Validated registration package
    R->>W: Queue activation at safe point
    W-->>R: Activated; instances may be created
```

## 19.3 规则注册与激活

```mermaid
flowchart TD
    A[Rule Definition] --> B[Schema & Type Validation]
    B --> C[Resolve Trigger / Condition / Target / Action IDs]
    C --> D[Build Dependency & Cost Plan]
    D --> E{Cycles / Permission / Budget valid?}
    E -->|No| X[Reject + diagnostics]
    E -->|Yes| F[Register immutable Definition]
    F --> G[Instantiate for Scope Anchor]
    G --> H[Create RuleInstance State]
    H --> I[Install event / dirty / timer subscriptions]
    I --> J[Initial evaluation if required]
    J --> K[Active]
```

## 19.4 规则触发与效果结算

```mermaid
sequenceDiagram
    participant E as Domain Event
    participant I as Trigger Index
    participant R as Rule Runtime
    participant T as Target Resolver
    participant A as Action Handlers
    participant C as Domain Committer

    E->>I: EventType + Source + Causality
    I-->>R: Candidate RuleInstances
    R->>R: Deduplicate + check lifecycle + evaluate guard
    R->>T: Resolve targets from scope/event snapshot
    T-->>R: Stable ordered target set
    R->>A: Execute action plan with budget
    A-->>C: Domain commands / modifier changes / timers
    C->>C: Validate + commit atomic domain operations
    C-->>E: Publish resulting committed events
```

## 19.5 远程投射物创建、飞行与命中

```mermaid
sequenceDiagram
    participant S as Skill Domain
    participant P as Projectile Domain
    participant Sch as Scheduler
    participant Sp as Spatial / Collision
    participant C as Combat Domain
    participant Ev as Event Queue

    S->>S: Cast validates, consumes resources, releases
    S->>P: Spawn Projectile(definition, source, target/aim)
    P->>P: Create instance + RNG stream + saveable motion state
    loop Flight updates
        Sch->>P: Batch integrate active projectiles
        P->>Sp: Broadphase / collision candidate query
        Sp-->>P: Candidate contacts (stable order)
        alt No hit
            P->>P: Update trajectory / environment influence / lifetime
        else Hit
            P->>C: Create AttackIntent / Damage request
            C->>C: Resolve hit and damage pipeline
            C->>Ev: DamageResolved / ProjectileHit event
            P->>P: Consume / pierce / bounce / expire
        end
    end
```

## 19.6 多规则同时修改属性

```mermaid
flowchart TD
    A[Equipment Rule] --> M[Modifier Store]
    B[Buff Rule] --> M
    C[Weather Rule] --> M
    D[Team Synergy Rule] --> M
    M --> X[Group by Attribute + StackingGroup]
    X --> S[Apply ordered stages]
    S --> O[Resolve Exclusive Overrides]
    O --> L[Merge Clamp Bounds]
    L --> V[Cache Final Value + Explain DAG]
```

同一最终属性是贡献集合的纯计算结果；Mod 规则不要直接写 `AttackPower = x`，除非使用有显式仲裁的 Override 贡献。

## 19.7 跨实体协同规则

```mermaid
sequenceDiagram
    participant Rel as Relation / Spatial Index
    participant Ev as Damage / Member Event
    participant R as Rule Runtime
    participant Agg as Team Aggregate Cache
    participant C as Combat / Economy Committer

    Rel->>Agg: Member / adjacency change -> update counters
    Ev->>R: Damage or SkillCast event
    R->>Agg: Read team size / low-health count / neighbors
    Agg-->>R: Versioned aggregate snapshot
    R->>C: Generate share / reduce cooldown / split reward commands
    C->>C: Validate target versions and commit domain transaction
```

## 19.8 存档

```mermaid
flowchart TD
    A[Save Request] --> B[Request safe Snapshot Barrier]
    B --> C[Freeze consistent world revision]
    C --> D[Capture domain DTOs + queues + RNG + Mod state]
    D --> E[Write chunk manifest and checksums]
    E --> F[Background encode / compress / write temp files]
    F --> G[Flush + verify archive]
    G --> H[Atomic replace / commit save index]
    H --> I[Publish SaveCompleted]
```

若捕获超出允许暂停时间，先生成 copy-on-write/MVCC 快照视图，再后台读取；不得在对象正在变化时边写边序列化。

## 19.9 读档

```mermaid
flowchart TD
    A[Open Save] --> B[Preflight versions / Mods / checksums]
    B --> C[Create Staging World]
    C --> D[Restore primary records]
    D --> E[Restore relations and stable references]
    E --> F[Run migrations on staging copy]
    F --> G[Rebuild caches / indexes / subscriptions / scheduler]
    G --> H[Validate invariants and unknown records]
    H --> I{All valid?}
    I -->|No| X[Abort staging; keep current world]
    I -->|Yes| J[Queue due work for resume]
    J --> K[Atomic world swap]
```

## 19.10 Mod 升级和状态迁移

```mermaid
sequenceDiagram
    participant H as Host
    participant Old as Old Mod / State
    participant Mig as Migration Runner
    participant New as New Mod / Schema
    participant W as Staging World

    H->>H: Freeze at safe point; capture backup
    H->>New: Validate package/hash/API/dependencies
    New-->>H: New schema + migration graph
    H->>Old: Export old definition refs and opaque states
    Old-->>Mig: Old schema payloads
    Mig->>Mig: Apply ordered deterministic migrations
    Mig->>New: Validate new state DTOs
    New-->>W: Register new definitions/actions/handlers
    Mig-->>W: Migrated instance states
    W->>W: Rebuild indexes and validate references
    alt All checks pass
        W-->>H: Commit version switch and world activation
    else Failure
        W-->>H: Abort and restore previous package/world snapshot
    end
```

---

# 20. 压力测试玩法映射：从案例抽取底层机制

以下表格用于检验表达能力，不意味着这些案例写入 Core。实现应由内容、规则、领域动作、属性修饰、领域 Hook 和状态数据组合完成。

## 20.1 天赋案例的机制归类

| 案例组 / 代表天赋 | 所需底层机制 | 推荐表达方式 | 专用接口是否必要 |
|---|---|---|---|
| 团队人数增益：众志成城、一夫当关 | Team Scope、成员关系索引、计数器、条件属性 Modifier | 成员变化事件更新计数，条件 Rule 安装/移除团队 Modifier | 否；Team Relation + Attribute Modifier |
| 友方生命共享/治疗共享：同气连枝 | 资源分配策略、Damage/Heal Pipeline、事务原子性 | Combat/Heal Hook + 明确比例与分配策略 | 需要 Combat/Heal 领域扩展点，不需要专用天赋接口 |
| 残血减伤、相邻分担：风雨同舟、唇齿相依 | 低血量聚合索引、邻接查询、伤害分摊 | Relation/Spatial 索引 + Damage Stage Handler/Rule | 领域 Hook 必要，案例专用 API 不必要 |
| 技能后冷却缩短：一呼百应 | SkillCast 事件、目标队伍解析、冷却修饰 | 事件 Rule + Skill Domain Cooldown Command | 否 |
| 击杀均分：分甘共味 | Kill Event、奖励分配、关系作用域、经济事务 | Progression/Economy Distribution Policy | 领域分配策略即可 |
| 连续命中递增：势如破竹 | 按目标的 Rule State、命中事件计数、Modifier | RuleInstance State 保存目标/层数，伤害动作读取 | 否 |
| 蓄力爆发：雷霆万钧 | Cast/Charge 状态机、释放事件、一次性标记 | Skill Domain + 释放时动作/Modifier | Skill 流程专用状态机 |
| 低血量增攻但禁疗：破釜沉舟 | 条件属性 Modifier + Heal Pipeline 阻断标签 | Rule 安装 Modifier；Heal Stage 读取状态标签 | Heal 专用语义 |
| 低血量暴击：背水一战 | 派生属性、条件 Modifier、命中公式 | Attribute/Combat Profile | 否 |
| 战前先手：先发制人 | 战斗阶段、次数计数、战前标记 | Combat State + Rule State | Combat 领域状态 |
| 战斗中逐步恢复：生生不息、旷日持久 | TimeDomain、周期 Timer、条件倍率、持续状态 | Timer + Effect/Modifier + Rule | 否 |
| 伤害转换为毒/灼烧：绵延不绝 | Damage Conversion、Status Effect 应用 | Combat Damage Pipeline + Effect Domain | 领域转换阶段 |
| 单次伤害上限：固若金汤 | 伤害阶段 Clamp | Combat Pipeline 限伤 Handler | Combat Hook |
| 免死一次：九死一生 | Lethal Interceptor、次数状态、资源恢复事务 | Combat 致死拦截 + RuleInstance State | Combat Hook |
| 脱战回复满血转盾：枯木逢春 | Combat State、Heal Pipeline、Shield Effect | Combat脱战事件 + Effect/Heal Domain | 否 |
| 移速/攻速：风驰电掣 | 属性 Modifier + 移动/攻击系统读取 | Attribute Modifier | 否 |
| 脱离视野首次暴击：神出鬼没 | Visibility 状态变化、一次性触发、命中 Modifier | Visibility Event + Rule State + Combat | 否 |
| 无前摇与命中定身：雷厉风行 | Skill Cast Profile Override、命中后控制效果 | Skill Domain + Status Effect | Skill Hook |
| 削能量/怒气：釜底抽薪 | Combat Hit Event、Resource Command | Rule Action + Resource Domain | 否 |
| 停留越久越强：步步为营 | Position/Velocity 条件、Timer、属性 Modifier | 静止状态聚合 + Timer Rule | 否 |
| 控制后免疫：见招拆招 | 控制类别标签、Effect 结束事件、免疫效果 | Status Effect Domain + Rule | 否 |
| 未施法叠层、满级额外效果：厚积薄发、登峰造极 | Skill State、Charge/Stack、Progression、条件规则 | Skill/Progression State + Rule | 否 |
| 击杀永久成长：集腋成裘 | Kill Event、持久成长聚合、Modifier | Progression Transaction | 否 |
| 多目标不衰减、低血量真实伤害：横扫千军、斩草除根 | Hit Context 目标数、Combat Damage Type/Stage | Combat Profile/Rule + Damage Pipeline | 领域伤害扩展点 |
| 死亡爆炸、反弹、转移：玉石俱焚、反客为主、李代桃僵 | Death Event、控制反射、异常转移、因果链保护 | Status/Combat Hook + Effect Rule | 领域 Hook 需要，天赋接口不需要 |
| 治疗溢出转盾：妙手回春 | Heal Pipeline、Overheal Breakdown、Shield Command | Heal Stage Handler | Heal Hook |
| 全队清负面/刷新冷却：万象更新 | Team Scope、Effect Dispel Query、Skill Cooldown Reset | Rule Action 批量领域命令，事务/预算控制 | 否 |
| 生命比例互换：颠倒乾坤 | 多目标资源事务、比例快照、原子提交 | Health Resource Transfer/Swap Transaction | Combat/Resource 领域事务 |
| 击杀连锁：星火燎原 | Death Event、区域目标解析、链式 Damage、事件预算 | Rule + Spatial Query + Damage 命令 | 否，但必须有因果预算 |

## 20.2 土地经营与社交农业玩法

| 案例 | 底层机制 | 推荐表达 |
|---|---|---|
| 寸土必争 | 等级成长、可开垦面积约束、闲置地块 Timer/季节计数 | Progression State + Plot Aggregate + Seasonal Rule |
| 休养生息 | 闲置季数、轮作历史、下一季品质/产量 Modifier | Plot 历史状态 + SeasonChanged Trigger |
| 开疆拓土 | 开垦事件、全田一次性叠加 | Farm Scope + PlotCreated Event + 农场级 Modifier |
| 安土重迁 | 居住时间、村庄关系、解锁定义/价格策略 | Residence Aggregate + Calendar Timer + Market Policy |
| 守望相助 | 邻居关系、丰收事件、分成事务 | Relation Graph + Harvested Event + Economy Transaction |
| 互通有无 | 交易关系/邻里条件、手续费策略、种子交易 | Trade Policy + Relation Query + Inventory Transaction |
| 众擎易举 | 多人照料贡献、进度/产量分配、反刷贡献策略 | FarmOperation Contribution Ledger + Production Policy |
| 五谷丰登 | 全田作物组合统计、跨作物规则条件 | Farm Scope 聚合计数 + Rule/Attribute Modifier |
| 岁稔年丰 | 连续丰收年数、世界/农场长期成长 | Calendar Event + Persistent Farm State |
| 因地制宜 | 地形/土壤适宜性查询、全局布局优化 | Algorithm Slot（Crop Planner）+ Agriculture Query |
| 返璞归真 | 经济路线/政策状态、加工与售卖禁止、品质修饰 | Farm Policy Aggregate + Command Gate + Crop Quality Modifier |

## 20.3 双天赋组合压力测试

组合玩法本质上是多个独立 Mod 对共同领域事件/状态/命令契约的协作。不能让 Mod A 直接调用 Mod B 的私有类。组合测试应验证两者共享事件、状态标签、目标解析和动作契约。

| 组合 | 连接点 | 需验证的边界 |
|---|---|---|
| 火烧连营 + 草船借箭 | Damage/Status 施加燃烧 → Environment/Combat 区域燃烧状态；受火伤转弹药资源 | 火焰传播预算、区域效果和投射物伤害不会无限连锁 |
| 金蝉脱壳 + 请君入瓮 | Lethal Interceptor 创建假身/隐身状态 → Decoy Entity/Threat Target Resolver | 假身生命周期、仇恨目标引用失效、存档恢复 |
| 空城计 + 草木皆兵 | 伪装状态标签 → Visibility/Detection 识破事件 → Fear/AI Control | 识破条件、队伍/敌我关系变化和控制免疫仲裁 |
| 围魏救赵 + 釜底抽薪 | 后排攻击事件 → 前排减伤 Modifier；围困关系 → 能量流失 Timer | 围困关系增删与 Timer 清理，防止规则泄漏 |
| 借刀杀人 + 反间之计 | Damage Sharing Target Resolver → 共享伤害双方建立临时敌对关系 | 最近敌人选择排序、伤害分摊与关系改变先后顺序 |
| 投石问路 + 声东击西 | Projectile/Impact 探测 → Visibility Reveal + 标记点；从标记点发起 AttackIntent | 标记点过期、空间查询与目标察觉状态 |
| 水滴石穿 + 积水成渊 | 同目标累计命中 → Armor Modifier 递减；护甲到零事件 → 范围伤害池 | 属性依赖刷新、阈值跨越只触发一次、减甲不回滚 |
| 落井下石 + 雪上加霜 | Control Effect Active → damage/延长；ControlExpired → 冻伤 Effect | 控制类别、延时刷新和到期事件只发布一次 |
| 风和日丽 + 未雨绸缪 | Weather State=Clear → Team Modifier/Safe Region；晴天累积水势 → 暴雨触发 Shield | 天气状态持续时间、条件累积计数与异常天气切换 |
| 调虎离山 + 关门打狗 | Target 离开据点区域 → 属性降低；距离据点条件 → 增伤/复活路径封锁 | 区域成员索引、边界抖动去重、复活路径持久化 |
| 精耕细作 + 广种薄收 | 单块地连续种植历史 → 地块品质；多地开垦数量 → 农场产量策略 | 地块历史和 Farm Scope 计数同时更新 |
| 择地而耕 + 因地制宜 | 勘察命令产生 Soil Survey Data → 适宜性目标查询 → 作物品质/抗性 Modifier | 隐藏信息的权限、查询缓存和地图布局算法版本 |
| 良种沃土 + 风调雨顺 | 播种/施肥 → 长期土壤肥力；天气/肥力条件 → 自动灌溉/保墒规则 | 长期土壤状态、天气事件积累和农业事务一致性 |

## 20.4 跨领域综合压力测试：火焰伤害转肥力，再影响下一季作物品质

该测试是架构最重要的组合验证之一。预期不修改 Core、不在 Combat 中引用 Agriculture，也不创建专用“火焰肥田系统”。

### 所需既有机制

- Combat：`DamageResolved` 事件包含伤害类型、实际结算量、来源、目标位置/区域引用、时间戳与 CausalityId。
- Spatial：基于位置/范围解析附近 Plot/SoilCell 候选，并稳定排序。
- Rule Runtime：事件订阅、条件表达式、作用域、目标计划、动作序列与状态累积。
- Agriculture：公开 `AddSoilAmendment` / `AdjustFertility` 领域命令；维护肥力、土壤属性和阈值变化事件。
- Calendar/Agriculture：下一季开始时读取持久的地块土壤状态，进入 CropGrowth/Quality 计算。
- Persistence：保存规则实例累计状态（若规则自带）、肥力状态、季节进度、作物阶段、待处理事件和 Mod 版本。

### 执行流程

```mermaid
sequenceDiagram
    participant Combat as Combat Domain
    participant Ev as Event Queue
    participant Rule as Mod Rule Runtime
    participant Spatial as Spatial Query
    participant Agri as Agriculture Domain
    participant Cal as Calendar / Crop Growth
    participant Save as Persistence

    Combat->>Ev: DamageResolved(type=Fire, actualAmount, location, causality)
    Ev->>Rule: Dispatch event to ecology Mod rule
    Rule->>Rule: Check Fire tag, region policy, rate limit
    Rule->>Spatial: Resolve plots within radius using event snapshot
    Spatial-->>Rule: Stable ordered Plot refs
    Rule->>Agri: AddSoilAmendment(plot, nutrientDelta, source=fireDamage)
    Agri->>Agri: Commit fertility/nutrient transaction
    Agri-->>Ev: SoilFertilityChanged / SoilThresholdCrossed
    Ev->>Rule: Optional follow-up condition/record event
    Cal->>Agri: Season boundary / crop growth quality query
    Agri->>Agri: Evaluate crop quality from saved fertility history
    Agri-->>Ev: CropQualityResolved / CropGrowthStageChanged
    Save->>Save: Persist fields, crop states, rule state, calendar and queues
```

### 不变量与注意事项

1. 不能将全部火焰伤害都等同肥料；由 Mod 定义伤害分量与肥力增量映射、范围、上限和损耗。
2. 只有已提交的 `DamageResolved` 可触发肥力变化，避免命中被免疫/护盾完全阻止时仍产生肥力。
3. 伤害事件可能来自区域 DoT、投射物或连锁爆炸；应按因果 ID 去重或限制每次火灾对同一地块的最大贡献。
4. 多个伤害事件同时作用同一地块时由 Agriculture 事务聚合；不能由规则回调并发写字段。
5. 肥力达到阈值时由 Agriculture 发布阈值事件；规则可以响应，但品质计算仍由 Crop Growth Model 决定。
6. 若规则在下一季开始前被卸载，是否保留已提交的肥力属于状态所有权策略；默认已提交土壤状态保留，不随规则卸载自动回滚。
7. 该案例的 Mod 依赖 Combat Event Schema、Spatial Query、Agriculture Command Schema；缺少 Agriculture 时应加载失败或禁用该 Mod 功能，而非静默忽略。

**结论：** 现有模型足以表达该组合。唯一需要在实际垂直切片中验证的是 `DamageResolved` 事件是否包含满足通用空间目标解析的稳定位置/区域上下文，以及 Agriculture 是否提供合适的土壤变更命令。若当前领域契约缺少字段/命令，应扩展相应领域公开契约，而不是修改 Core 或新增该玩法专属 API。

---

# 21. 可选领域模块清单与模块契约模板

## 21.1 首版模块分级

| 模块 | 定位 | 首版级别 | 关键输入 | 关键输出 | 生命周期/持久化 | 失败行为 |
|---|---|---|---|---|---|---|
| Identity & Registry | StableId、引用、注册表 | 必须 | World/Schema | ObjectRef resolve | 世界生命周期；保存稳定 ID | 引用无法解析时验证失败/占位 |
| Command/Event | 命令与事实事件 | 必须 | 外部输入、领域提交 | 有序命令/事件队列 | 队列在屏障快照保存 | 关键队列溢出回滚批次 |
| Time/Timer | Tick、TimeDomain、定时器 | 必须 | 固定步/日历配置 | 到期任务/时间戳 | 保存时间域与 Timer | 无效域/重复 Timer 诊断并拒绝 |
| Scheduler | Processor DAG、读写集 | 必须 | Processor 描述 | 执行计划 | 定义可重建；模块状态按需保存 | DAG 环或读写声明违规时拒绝启动/停止该模块 |
| Rule Runtime | DSL 规则执行与索引 | 必须 | Definition、事件、Dirty、Timer | 动作命令/Modifier/Effect/Timer | Definition Hash + RuleInstance Snapshot | 规则预算超限回滚批次并隔离 |
| Attribute | 数值贡献与追踪 | 首版必须子集 | Base、Modifier、依赖变更 | 派生值/Explain | 保存基础和 Modifier；缓存重建 | 依赖环拒绝定义 |
| Persistence | 快照/迁移/恢复 | 必须 | Snapshot Participants | Archive/Restored World | 所有权威状态 | Staging 失败不切换活动世界 |
| Diagnostics | 指标、Trace、回放、解释 | 必须基础子集 | 事件/系统/规则 Trace | 指标和诊断视图 | 可选诊断档 | 遥测失败不能影响 Gameplay |
| ECS Adapter / SoA | 高频对象数据布局 | 必须基础能力 | 高频组件和批处理系统 | 查询/结构命令 | 保存逻辑 DTO | 结构 API 违规则断言/回滚 |
| Relation Graph | 社交/组织边 | 可选基础模块，建议早期实现 | 关系命令 | 邻接/端点查询、关系事件 | 保存边和端点 | 悬空引用验证失败 |
| Spatial | 坐标/区域/范围查询 | 可选基础模块，建议早期实现 | Position/Region/Query | 候选对象、空间事件 | 保存权威位置/区域；索引重建 | 无效坐标/维度不匹配拒绝 |
| Navigation | 寻路/导航成本 | 可选领域 | PathRequest/Navigation Snapshot | Path/Failure | 缓存重建；请求状态按需保存 | 算法失败回退或返回路径失败 |
| Collision | Broad/Narrowphase | 可选领域 | Collision Proxy | Contact/Hit Candidate | 碰撞代理可重建 | 后端错误切换 CPU/禁用对应碰撞 |
| Combat | 攻击/伤害/生命/死亡 | 可选领域，垂直切片需要 | AttackIntent/DamagePacket | 资源提交/战斗事件 | 战斗状态、生命资源、待决意图 | 结算失败事务回滚 |
| Skill/Projectile | 施法/投射物 | 可选领域，早期验证 | Cast Request/Projectile State | Cast/Hit/Expired Event | Cast、Cooldown、飞行状态 | 目标失效按定义降级 |
| Status Effects | Buff/控制/护盾等 | 可选领域 | Apply/Remove Effect | 状态实例/Modifier/事件 | Effect Instance Snapshot | 清理幂等、失败隔离实例 |
| Economy | 库存/账户/交易/生产 | 可选领域 | Reservation/Transaction/Order | Ledger/Inventory/Production Events | 聚合、预留、订单状态 | 原子拒绝/补偿工作流 |
| Calendar/Weather | 日历、天气、环境变化 | 可选领域 | TimeDomain/区域状态 | Season/Weather Events | 日历、天气状态/数值场 | 计算失败保留上一权威状态并告警 |
| Agriculture/Ecology | 土地、土壤、作物、生态 | 可选领域 | 地块操作、季节、天气、场采样 | 生长/收获/肥力事件 | 土壤场、作物、轮作历史 | 领域事务回滚，作物状态不半更新 |
| Organization/Progression | 阵营、队伍、成长 | 可选领域 | 成员、经验、政策命令 | 关系/成长事件 | Aggregate/Relation | 关系/经验账本一致性检查 |
| AI/Quest/Behavior | 决策、任务和行为树 | 游戏/Mod 或后续领域包 | 世界投影与可用命令 | Intent/Command | 决策记忆按玩法持久化 | AI 错误不能破坏模拟权威状态 |

## 21.2 每个模块必须提交的契约卡

模块进入主干前，必须附带一页契约卡，至少填写：

1. **职责**：它负责什么、不负责什么。
2. **权威数据**：数据结构、ID、所有者、写入入口。
3. **输入**：命令、事件、查询、时间域、外部数据。
4. **输出**：命令/事件/查询结果、只读投影。
5. **生命周期**：创建、激活、暂停、完成、销毁。
6. **调度**：Processor、读写集、屏障、频率、依赖。
7. **并发**：串行聚合、可并行批次、跨分区规则。
8. **扩展**：数据定义、声明式扩展、领域 Hook、算法槽位及权限。
9. **持久化**：权威字段、派生缓存、Snapshot Schema、Migration。
10. **失败行为**：事务回滚、回退、隔离、致命错误。
11. **指标**：对象量、更新频率、事件率、分配、内存、P95/P99。
12. **验收**：单元、集成、保存恢复、Mod 兼容和性能测试。

---

# 22. 诊断、调试与开发者工具

## 22.1 必须提供的工具能力

- **World Inspector**：按 StableId 查询实体/聚合/关系/场数据；区分权威字段、派生值和缓存。
- **Rule Registry Browser**：查定义版本、作用域、激活实例、订阅者数、预算与错误。
- **Why Did It Fire?**：提供触发事件、候选规则、Guard 每个子表达式结果、目标集合、动作输出、提交结果和因果链。
- **Why Did It Not Fire?**：从 Event/Dirty Key 反查索引，显示不在候选列表、条件失败、暂停、冷却、预算超限或权限拒绝原因。
- **Attribute Explain**：最终值拆解为基础值、成长、每个 Modifier、叠加组、覆盖、Clamp 和依赖链。
- **Event Causality Explorer**：可视化 ParentEvent、RuleInstance、CommandId、Damage/Transaction ID 的因果图。
- **Scheduler Profiler**：每 Processor 时间、读写集、执行频率、实体/字段数量、分区耗时与阻塞屏障。
- **Queue/Timer Monitor**：队列长度、高水位、到期峰值、滞后、过期/清理计数。
- **Save Inspector**：Manifest、Mod 依赖、Schema、未知数据、迁移历史和引用完整性。
- **Deterministic Replay**：输入命令日志 + 内容哈希 + RNG 状态，回放并比较状态哈希。
- **Mod Sandbox Console**：查看能力授权、剩余预算、异常隔离与资源占用。

## 22.2 Trace 语义

每次关键动作生成 Trace Span：Tick → Processor → Event → RuleInstance → Target → Action → Domain Transaction → Commit Event。Trace ID 贯穿跨领域命令，能够回答“一个技能造成伤害，如何影响土壤，最后改变下一季品质”。

Trace 数据不是权威存档默认部分；可使用采样、用户触发的短时间捕获或关键事务强制记录。日志文本不能替代结构化因果链。

## 22.3 编辑器与 SDK

建议配套：

- Rule Graph Editor：规则 DAG/条件依赖/目标查询/动作计划的静态校验。
- Domain Schema Browser：可用事件、命令、属性、关系类型、时间域、动作/条件目录。
- Mod Capability Manifest Editor：权限与预算声明。
- Mod Compatibility Analyzer：API 范围、定义冲突、未知依赖、Schema Migration 覆盖。
- Save Compatibility Test Tool：针对真实存档执行读档、升级迁移和未知数据保留。
- Rule Fuzzer：自动生成事件/状态变化测试条件索引和因果预算。

SDK 文档必须给出稳定公共契约、示例 Mod、版本策略、权限表、性能成本标注和弃用流程。

---

# 23. 安全、故障隔离与兼容策略

## 23.1 Mod 信任分级

| 信任级 | 代码来源 | 推荐运行方式 | 出错范围 |
|---|---|---|---|
| 可信内容 | 官方/发行商签名数据包 | L0/L1 DSL | 定义/规则实例范围 |
| 社区声明式 | 外部数据包 | 校验后的 DSL | 单个规则/Mod |
| 社区脚本 | 沙箱脚本 | WASM/受限 VM + Host API | 单个脚本执行实例/Mod |
| 可信编译型 | 白名单/签名/开发者启用程序集 | CoreCLR + 能力接口 | 通常只能进程内隔离，不承诺防恶意 |
| 特权宿主 | 引擎/平台/原生集成 | 宿主内高权限模块 | 可影响整个进程，需人工审计 |

不能用签名等同安全；签名只说明来源/完整性，不能证明代码没有逻辑漏洞。AssemblyLoadContext 也不能替代安全沙箱。

## 23.2 异常策略

- **规则/脚本异常**：当前动作事务回滚；记录 RuleInstance、事件、指令位置、输入摘要；达到阈值后隔离该实例或 Mod。
- **领域 Processor 异常**：如果 Processor 有独立批次事务，则回滚该批次；若破坏世界不变量，停止 World 并保存诊断快照。
- **数据 Schema 错误**：加载前拒绝，不允许带着部分未解析 Schema 运行。
- **存档迁移错误**：Staging World 失败，不影响活动世界/旧存档。
- **遥测/编辑器异常**：断开调试会话，不影响 Gameplay。
- **外部 IO 错误**：进入重试/补偿流程，不能直接回调修改权威状态。

## 23.3 命令与数据访问权限

命令处理器检查 Capability Token：`Subject ModId`、允许的 CommandType、Target Scope、World、时间有效期和资源预算。查询按字段/领域授权；敏感隐藏信息（例如未侦察地块的土壤适宜性）不能仅靠 Mod 约定隐藏，查询层必须实施数据权限。

## 23.4 内容兼容

- Public API 有语义版本和弃用周期。
- Definition ID 和 Schema ID 长期稳定，不因 CLR 重命名改变。
- Mod Manifest 记录依赖版本与内容哈希。
- 规则动作/事件 Schema 有向后兼容策略。
- 重大语义变化必须升级 API/Schema 并提供迁移或明确阻断加载。
- 未知 Mod 数据保留；未知代码不执行。
- 覆盖冲突在加载时明确报错，不依赖装载顺序。

---

# 24. 主动风险清单与架构验收

表中每项都必须进入架构评审/测试跟踪，而不是仅记录在风险文档。

| # | 问题与产生原因 | 潜在后果 | 解决方案 | 架构层 | 验收方法 |
|---:|---|---|---|---|---|
| 1 | 多领域规则相互依赖或引用成环；模块直接互相调用 | 初始化失败、死循环、版本锁死 | 领域事件/命令集成；依赖 DAG 校验；循环行为改用有界状态机 | Kernel / Rule / Domain | 故意构造领域依赖环，启动必须拒绝并定位环路径 |
| 2 | 多系统并发修改同一状态 | 数据竞争、丢失更新、不可复现 | 单写者、Read/Write Set、Intent Buffer、屏障归并 | Scheduler / Store | 多线程随机调度多次运行，状态哈希一致 |
| 3 | 事件递归、规则链无限触发 | Tick 卡死、队列耗尽 | CausalityId、深度/数量预算、去重、下一轮分发 | Event / Rule | 生成循环规则，确认在预算内确定性终止/隔离 |
| 4 | 多规则修改同属性或同状态缺少裁决 | 加载顺序改变数值、规则互相覆盖 | Modifier 分阶段语义；领域冲突组策略 | Attribute / Domain | 随机化 Mod 加载顺序，最终结果不变 |
| 5 | 属性依赖有环、计算顺序不明确 | 错误数值、递归开销 | 依赖 DAG、阶段固定、环检测、缓存脏传播 | Attribute | 注册循环派生属性必须在加载期失败 |
| 6 | 关系端点被删除但边未清理 | 孤儿引用、错误协同效果 | Relation Service 端点索引和删除事务 | Relation | 删除组织/实体后全量引用检查为零孤儿 |
| 7 | 条件无索引，规则每 Tick 全扫 | O(R×E) 失控 | 依赖声明、事件/Dirty/Timer 索引、聚合缓存 | Rule Runtime | 增加静态规则数量时，无触发对象的成本近似不增长 |
| 8 | 大量独立 Timer/持续效果 | Task/对象爆炸、GC 压力 | 时间轮+堆、批量到期、效果分组 | Time / Effect | 1M Timer 创建/到期压测，队列内存有界 |
| 9 | Mod 依赖/冲突不明确 | 组合不可复现、加载顺序偶然 | Manifest 求解、显式覆盖/互斥、稳定排序 | Mod Registry | 构造依赖环/版本冲突必须给出明确诊断 |
| 10 | Mod 升级改变定义语义但未迁移实例 | 存档恢复异常、规则状态丢失 | Definition Hash、Instance Schema、迁移图 | Mod / Persistence | 旧版本真实存档迁移往返测试 |
| 11 | Mod 动态新增领域类型 | 类型 ID/Codec 不存在或 Schema 与运行时不同步 | Schema Epoch、安全点注册、稳定命名空间 ID | Mod / Registry | 世界运行中注册新类型，验证屏障前不可见、屏障后完整可用 |
| 12 | 删除规则但遗留 Modifier/Timer/Effect | 资源泄漏、幽灵效果 | Owned Resource Registry、幂等清理策略 | Rule / Effect / Timer | 重复卸载/删除 10k 规则后相关资源计数回到基线 |
| 13 | 暂停/加速/离线模拟混用墙钟和游戏时间 | 计时漂移、冷却/季节错误 | TimeDomain、固定步、有理数倍率、离线策略 | Time | 1x/10x/暂停/离线分段推进结果按定义一致 |
| 14 | GPU 结果直接写权威 Gameplay 状态 | 硬件差异、同步竞态 | GPU 纯计算、版本化输入输出、CPU fallback、确定性配置 | Compute Backend | 不同后端误差测试；关键离散结果 CPU/GPU 一致性验证 |
| 15 | Async Task 直接回调修改世界 | 乱序、重入和不可回放 | 外部结果作为入口命令，request ID 幂等 | Host / Command | 乱序返回外部结果时按序号/版本策略稳定处理 |
| 16 | 资源跨库存交易无原子性 | 复制、丢失、重复扣费 | Reserve/Commit/Release、Ledger、补偿工作流 | Economy | 故障注入每个提交步骤，检查守恒与账本平衡 |
| 17 | 全局 RNG 被并发调用 | 随机结果随线程调度变化 | 子流派生、流状态持久化、固定顺序 | RNG / Scheduler | 不同 Worker 数量/顺序重复回放哈希一致 |
| 18 | 长期运行中订阅/引用/Timer 泄漏 | 内存持续增长、旧 Mod 仍执行 | Owner 资源清单、生命周期检查、定期审计 | Lifecycle / Diagnostics | 24h 压测后对象计数稳定，卸载后无强引用 |
| 19 | 规则没有可解释执行链 | 开发者无法定位 Mod 冲突 | Rule Trace、Why Fire/Not Fire、因果图 | Diagnostics | 给定错误结果能追踪到确切 Rule/Action/Commit |
| 20 | 缺少规则组合测试 | 单规则通过，组合后失效 | 组合矩阵、属性/事件/事务性质测试 | QA | 每个发布包运行组合测试集，报告覆盖率 |
| 21 | 规则数量/叠层增长失控 | 内存和 CPU 超线性增长 | Mod 配额、批量执行、实例合并、聚合状态 | Rule / Mod | 逐步扩大规则实例数并绘制 P95/内存曲线 |
| 22 | Mod 错误污染核心状态 | 单个 Mod 使整个世界损坏 | 事务回滚、脚本燃料限制、特权审计、隔离 | Mod Runtime | 注入异常/超预算，确认只影响一个可界定批次 |
| 23 | 未知规则/数据被丢弃 | 含 Mod 存档不可逆损坏 | Opaque Record 保留、MissingMod Placeholder | Persistence | 缺失 Mod 加载后再安装，原始 payload/hash 保持 |
| 24 | 游戏版本升级改变世界语义 | 旧世界不再能解释 | 世界版本迁移、内容 hash、迁移日志、用户确认 | Persistence / Game | N-2 版本连续升级，迁移可回滚并记录差异 |
| 25 | 规则调试信息反过来成为性能瓶颈 | 热路径分配和巨大 Trace | 结构化采样、短时捕获、零分配热路径 | Diagnostics | 诊断开/关基准对比，常规模式开销有上限 |
| 26 | 快照跨领域时间点不一致 | 一半交易已保存、一半未保存 | 全局提交屏障或 MVCC Snapshot View | Persistence / Kernel | 保存并发写入压测，所有快照通过领域不变量验证 |
| 27 | 运行时句柄被持久化或复用 | 加载后引用错对象 | StableId/RuntimeHandle 分离、generation 检查 | Identity / Persistence | 重建不同内存布局后引用仍能正确解析 |
| 28 | 规则动作的副作用超出声明权限 | 数据泄漏、不可预测写入 | Capability Gate、Read/Write Set 验证、命令权限 | Mod / Domain | 尝试越权 query/command 必须拒绝并审计 |
| 29 | 动态热替换在处理中的规则链生效 | 同一因果链使用两个定义版本 | Safe Point + Definition Epoch + in-flight drain | Rule / Mod | 在高负载时升级 Mod，单个 Tick 只使用一个版本 |
| 30 | 高密度区域查询退化为全世界扫描 | 复杂规则使帧时间爆炸 | 空间分层索引、最大扇出、聚合统计 | Spatial / Rule | 逐渐增加局部密度，成本和队列仍可控 |
| 31 | 长时间数值累积溢出/精度漂移 | 金钱、产量、时间和属性异常 | 单位/数值范围 Schema、定点或有界浮点、饱和检查 | Domain / Numeric | 长运行/极值/随机输入性质测试 |
| 32 | 命令入口受到恶意/意外洪泛 | 队列占满、延迟飙升 | 每来源配额、优先级、幂等去重和背压 | Host / Command | 10 倍突发流量压测，关键命令仍有明确策略 |
| 33 | 分区负载倾斜 | 一个热点区域拖慢整个 World | 动态负载度量、区域拆分、聚合跨区通信 | Scheduler / Partition | 热点迁移测试，观测最慢分区与尾延迟 |
| 34 | Mod 自定义状态没有 Schema | 版本升级无法解释状态 | 强制 StateSchemaId/Version 与 Migration | Mod / Persistence | 缺少迁移的升级必须阻止或按策略保留 opaque state |
| 35 | 网络外部效果与本地提交顺序不同 | UI/交易状态与世界状态不一致 | Outbox/Inbox、幂等回执和重放 | Host / Persistence | 重复/乱序回执测试 |
| 36 | 调度 DAG 在运行时频繁重建 | 大量分配和锁竞争 | 内容版本缓存、批次安全点更新 | Scheduler | 频繁 Mod 变更测试，重建时间可观测且有上限 |
| 37 | 业务把“事件通知”当成“事务成功” | 订阅者提前结算奖励 | 只发布已提交事实；命令/事件命名与阶段明确 | Event / Domain | 故障注入未提交事务，不能发出成功事件 |
| 38 | 领域模块把大量内部字段暴露给脚本 | API 锁死、兼容性差 | 只开放稳定查询和命令 DTO，内部存储私有 | Domain SDK | API diff 工具检查未授权公开字段 |

---

# 25. 工程实施阶段与垂直切片

## 25.1 实施优先级

### 阶段 0：契约和风险 PoC（2-4 周的团队计划参考，不是交付承诺）

产出：领域边界 ADR、目标引擎运行时矩阵、ECS/SoA PoC、序列化/迁移 PoC、DSL 执行成本初测、确定性测试框架。此阶段不开发完整游戏领域。

验收：证明 100k 结构化数据可批量遍历；证明一个带 RuleInstance State 的规则可保存恢复；证明一个跨领域事件动作不需要 Core 引用具体领域。

### 阶段 1：最小模拟内核

**必须实现：** StableId/Registry、命令入口、事件信封/队列、SimulationTick/TimeDomain、Timer Service、Scheduler DAG、Processor Read/Write Set、事务/命令缓冲、基本 RNG Stream、快照屏障、JSON DTO 编码和回放基线。

**可选：** 只读调试 UI、简单关系图、2D 空间索引。

**暂不做：** GPU、分布式事务、完整脚本平台、复杂碰撞、全面 Attribute Explain。

验收：可运行无头世界；输入序列和 RNG 可回放；事件队列有界；保存/读档原子性通过基础测试。

### 阶段 2：规则与属性内核

**必须实现：** Definition/Instance 分离、DSL Schema、Event/Dirty/Timer Trigger Index、Guard、Target Plan、Action Handler、Modifier Store、属性依赖 DAG、叠加/优先级策略、Rule State Snapshot、生命周期清理。

**可选：** Rule Graph Editor、脚本沙箱 PoC、复杂 Explain UI。

**暂不做：** 全功能天赋编辑器、任意脚本热替换、跨平台 lockstep。

验收：能使用数据 Mod 实现大部分压力天赋，规则数量增长不引入全量扫描。

### 阶段 3：基础领域垂直切片

**优先实现：** Combat、Skill、Projectile、Status Effect、Spatial/LOS、Relation Graph、Economy Transaction 中的最小子集；随后增加 Calendar/Weather/Agriculture 最小模型。

**可选：** Navigation、Collision 复杂形态、市场动态定价、完整生态传播。

验收：10 个垂直切片全部有自动化验证；重点确保伤害、资源和农田状态可保存恢复。

### 阶段 4：Mod SDK、隔离与兼容性

实现 Manifest/依赖/冲突/权限、L0/L1 声明式 Mod、Rule Bytecode、State Schema、迁移 SDK、Mod 诊断；随后评估 Wasm、可信 C# 程序集和算法替换。

验收：两个无共同开发者的 Mod 能通过公开 API 组合；任意预算超限或越权访问都能隔离。

### 阶段 5：规模化和可选加速

进行 100k/500k 混合负载基准、时间轮、分区、冷热数据拆分、内存优化、GPU 数值场 PoC、快照增量和长时间运行测试。

验收：性能预算达到团队确定的 P0/P1/P2 SLA；24h 测试无单调泄漏；恢复结果符合确定性等级。

## 25.2 首版明确不做

- 完整 RTS 寻路/建造/战争规则。
- 全套 RPG 技能/天赋内容。
- 完整市场模拟和社会学模型。
- 任意 Mod C# 在线热编译与安全沙箱。
- 任意实体组件结构热重排。
- GPU 权威战斗/事件处理。
- 跨机器一致性事务和任意世界无缝迁移。

## 25.3 完全交给游戏或 Mod 的内容

具体武器、技能、伤害类型、天赋名称与数值、装备成长曲线、作物种类、农业生长公式、市场定价曲线、国家制度、外交条约、生态平衡方程、任务内容、AI 决策策略和特定世界演化事件。

---

# 26. 垂直切片验证计划

每个垂直切片必须同时验证领域表达、事件顺序、状态恢复、诊断和边界，不以“演示画面看起来正确”作为唯一验收标准。

| # | 原型 | 实现范围 | 重点验证 | 通过标准 |
|---:|---|---|---|---|
| 1 | 简单近战单位 | Entity + Position/Health + AttackIntent + LOS/Range + Damage Pipeline + Death Event | ECS 不是战斗系统；Damage Pipeline 阶段；一次性死亡 | 随机攻击序列可回放；伤害分解可解释；死亡只提交一次 |
| 2 | 远程弓箭单位 | Skill/Cast + Projectile SoA + 直线/抛物线运动 + 碰撞候选 + 命中 | 投射物运动模型独立；目标移动；碰撞与 Combat 分层 | 飞行中保存/恢复后命中结果在目标确定性等级内一致 |
| 3 | 条件/触发/持续天赋 | Rule Definition/Instance + Event Trigger + Health Guard + Timer + Modifier/Effect | 规则索引、持续效果生命周期、暂停/过期 | 条件变化时增量触发；不全量扫描；解释触发原因 |
| 4 | 两个天赋组合 | Mod A 发出事件/状态，Mod B 订阅并添加效果或领域命令 | Mod 间不直接调用私有类；组合与冲突策略 | 任意 Mod 加载顺序结果一致；单方卸载有明确清理/保留策略 |
| 5 | 跨实体团队协同 | Team Relation Graph + 成员计数器 + 邻接查询 + Damage Share/Reward Split | 关系增量更新、多人资源原子分配 | 成员加入/离开后计数一致；并发击杀不会重复发奖 |
| 6 | 土地/作物/季节/天气 | Plot Aggregate + Soil Field + Crop State + Calendar + Weather Region + Harvest | 多数据域共存；长期状态；周期更新 | 1000 季节推进无漂移；保存恢复后作物/肥力/季节一致 |
| 7 | Mod 新增领域机制 | Mod 定义新领域对象、命令、事件、Codec、Rule Action | 动态 Schema、权限、快照、自定义状态 | 无 Core 改动；公开 API 可注册、执行、保存、迁移 |
| 8 | Mod 替换算法 | 替换 Navigation PathFinder 或 Market Pricing Strategy | Algorithm Slot、版本/回滚、只读输入 | 可运行 Shadow Test；替换失败回退默认实现；结果可比较 |
| 9 | 复杂规则保存恢复 | 多规则/效果/蓄力/Timer/事件队列/投射物同时运行后存档 | Rule State、队列、RNG、异步恢复、Mod 版本迁移 | 存档前后关键状态哈希一致；未知数据保留；迁移原子性通过 |
| 10 | 大量规则与实体性能 | 100k 与 500k 混合对象、规则实例、效果、关系、Timer、事件 | Rule 触发成本、队列、内存、热点区域和 GC | P0/P1/P2 指标达到项目定标；无全量扫描/无无界内存增长 |

## 26.1 每个切片的交付物

- 可重复的场景生成种子和输入命令日志。
- 自动化测试与状态哈希基线。
- Snapshot/Restore 测试档。
- 性能报告（硬件、运行时、构建模式、参数、P50/P95/P99、分配、内存）。
- Rule/Domain Trace 示例。
- 已知限制、失败注入结果和后续 ADR。

---

# 27. 性能基准与验收矩阵

## 27.1 参考运行环境

正式验收前锁定一套 CI 性能机器和一套开发者高性能机器。建议起点：16 物理核心级 CPU、64 GB RAM、NVMe SSD、Release 构建、无调试器、固定电源策略；记录 CPU 型号、内存频率、OS、.NET Patch、GC 模式和环境变量。若要比较跨平台，Windows/Linux 分开建基线，不能把不同硬件的结果直接合并。

## 27.2 必测参数矩阵

| 维度 | 测试档位 |
|---|---|
| 实体数 | 10k / 100k / 250k / 500k |
| 高频活跃对象 | 1k / 10k / 50k / 100k |
| Rule Definition | 100 / 1k / 10k |
| Rule Instance | 1k / 50k / 100k / 250k |
| Effect/Modifier | 10k / 100k / 500k |
| Event Rate | 1k / 10k / 30k / 100k events/s 突发和稳态 |
| Timer 数 | 10k / 100k / 300k / 1M |
| Relation Edges | 10k / 200k / 500k / 1M+ |
| 跨实体引用 | 每对象 0 / 2 / 8 / 32 平均引用，另测热点 Hub |
| Target Fanout | 1 / 8 / 64 / 512 / 5000 |
| 规则执行频率 | Event-driven / 每 10 Tick / 每 Tick（用于负向基准） |
| 存档 | 10 MB / 100 MB / 1 GB / 5 GB；完整与增量 |
| 长运行 | 1h / 8h / 24h / 72h |

## 27.3 核心指标

- Tick 总时间：P50/P95/P99/最大值。
- 每 Processor 时间/分配/处理对象数/活跃批次。
- 每事件处理耗时、队列滞后、队列高水位、事件扇出。
- Rule 候选数、Guard 评估次数、Action 执行次数、预算消耗。
- 属性计算次数、Dirty 数量、缓存命中率、Explain Trace 成本。
- Timer 插入/取消/到期吞吐与到期峰值。
- 关系图/空间索引查询 P95/P99。
- 事务成功率、冲突重试率、资源回滚/补偿次数。
- CPU 利用率、Worker 利用率、分区倾斜、线程等待。
- Managed/Native Memory、GC 次数、分配速率、LOH 增长。
- 快照屏障停顿、快照捕获耗时、编码/写盘吞吐、恢复时间、增量日志长度。
- 24h/72h 内存和实例计数斜率。

## 27.4 暂定性能验收目标

以下为**原型阶段的目标假设**，必须在阶段 0 根据指定硬件和负载重新标定，不是对所有玩法的通用 SLA：

| 场景 | 目标 |
|---|---|
| P0：100k 对象、20k 高频、低事件负载 | 60Hz 固定步下 P95 Tick < 16.7 ms；热循环无按实体分配 |
| P1：100k 混合负载、50k RuleInstance、100k Effect/Modifier、300k Timer、10k-30k events/s | 20Hz 模拟目标下 P95 < 50 ms，P99 < 75 ms；队列稳态无增长 |
| P2：500k 对象、100k 高频/规则实例规模、百万级 Timer/关系边 | 5-10Hz 慢速模拟目标下 P95 < 100 ms；需允许降频/分区，不能承诺 60Hz |
| 保存捕获 | 权威屏障停顿 P95 < 10 ms（采用 Copy-on-Write/MVCC 后）；完整编码写盘异步 |
| 恢复 | 按存档大小测量吞吐并设定部署 SLA；无半加载状态，失败不破坏旧世界 |
| 长期稳定性 | 24h 后非业务增长对象数回到稳定区间；无持续增加的 Timer/Subscription/GC Root |

如果实际 Gameplay 需要大量跨实体规则、高频碰撞或复杂同步 Hook，必须先调低实体量、增加分区或降低模拟频率，而不是通过修改测试口径声称达到基准。

## 27.5 基准分层

- 微基准：ECS 查询、SoA 批处理、Condition VM、Modifier 组合、Timer 轮询、关系邻接查询、Snapshot Codec，使用 BenchmarkDotNet。
- 模块基准：Combat 100k damage pipeline、Agriculture 区域生长、Economy 多库存事务、Rule 事件分发。
- 端到端基准：运行真实世界场景，包含输入、事件、规则、事务、存档和恢复。
- 压力/故障基准：事件洪峰、Timer 集中到期、Mod 抛异常、事务失败、存档中断、磁盘耗尽、跨区关系热点。

---

# 28. 自动化测试策略

## 28.1 测试层级

1. **单元测试**：Attribute 运算、Condition Evaluator、Timer due calculation、Damage Stage、Inventory 事务、Relation 索引。
2. **契约测试**：所有 Domain Module 的命令/事件/快照/读写集契约符合约定；第三方 ECS Adapter 通过同一套 Store Contract Test。
3. **规则组合测试**：多 Mod 共享事件和属性，冲突优先级、叠层、作用域变化、卸载清理。
4. **事件顺序测试**：同一输入不同 Worker 数、不同容器插入顺序和并发时序，输出事件序列一致。
5. **属性计算测试**：随机 Modifier 集合、叠加组、覆盖、上下限、依赖 DAG；与参考解释器对比。
6. **并发测试**：同一库存多线程扣减、同一 Team 成员变化、跨分区目标查询、Scheduler 读写冲突。
7. **随机生成/性质测试**：随机世界、规则图、关系图、资源事务；验证无孤儿引用、无负库存、账本平衡、规则执行预算有界。
8. **长时间运行测试**：推进数百万 Tick，反复创建销毁效果/实体/规则/关系/Timer，检查内存与索引。
9. **存档往返测试**：保存→加载→继续模拟，与不间断世界在相同 Determinism Profile 下对比哈希。
10. **版本迁移测试**：N-1、N-2、旧 Mod Schema、定义改名/删除/替换、未知 Mod 数据保留。
11. **Mod 兼容测试**：依赖/冲突/覆盖/权限/越权/预算/脚本异常/程序集卸载。
12. **性能回归测试**：核心基准和端到端基准对比历史基线，避免平均值掩盖 P99 退化。

## 28.2 关键性质测试

- 资源：初始库存 + 生产 - 消耗 - 损耗 = 最终库存（计入预留/在途）。
- 关系：每条边两个端点有效；双向关系索引互相一致。
- 属性：同一 Modifier 集合以任意插入顺序计算结果一致。
- 规则：重复消费同一 EventId 不重复提交有幂等要求的动作。
- Timer：取消后不会再次执行；恢复后不会重复执行已提交一次性 Timer。
- 生命周期：移除 RuleInstance/Effect 后，不存在未声明的 Owned Resource。
- 确定性：相同初始快照、内容 Hash、输入序列与 RNG 状态产生相同输出哈希。
- 快照：任何已接受的 Snapshot 均通过恢复不变量验证。

## 28.3 故障注入

在每个事务步骤、每个保存阶段、Mod 注册/迁移步骤、事件队列写入和外部 Outbox 发送中注入失败；确认系统要么完整提交，要么回滚/补偿并留下可恢复状态。不能只在“正常流程”测试架构。

---

# 29. 关键架构取舍与待决 ADR

## 29.1 已作出的推荐取舍

| 冲突 | 备选方案 | 推荐方案 | 理由与代价 |
|---|---|---|---|
| 通用性 vs 领域语义 | 全部统一 Rule/Effect/Capability | 统一执行基础设施，领域流程保留专用契约 | 更复杂的模块组合，但避免抽象失真与热路径虚调用 |
| ECS 统一 vs 合理数据布局 | 所有对象 ECS 化 / 全部自研 | 混合 ECS、SoA、Aggregate、Graph、Field | 需维护多种存储适配，但性能/语义匹配更好 |
| 直接事件回调写状态 vs 命令提交 | 任意写入 / 所有事件纯通知 | 普通事件只读，写入命令化；同步管线另设 | 多一个提交屏障，换取可回放和一致性 |
| 每 Tick 全扫 vs 增量索引 | 全量扫描简单 / 复杂索引 | Event/Dirty/Timer/Relation/Spatial 索引 | 索引维护复杂，但规则规模可扩展 |
| Tick 全局回滚 vs 领域事务 | 全 Tick 事务 / 完全无回滚 | 领域事务原子 + Tick 安全点 + Outbox/Saga | 不承诺昂贵全世界回滚，仍覆盖核心不变量 |
| 动态 C# Mod vs 安全性 | 进程内任意代码 / 全部禁止代码 Mod | 分级：DSL、Wasm、可信程序集、特权扩展 | 能兼顾生态与热路径，仍需管理信任级 |
| GPU 速度 vs 确定性 | 全 Gameplay GPU / 只用 CPU | GPU 仅纯数值批处理 | 无法承诺所有硬件权威离散行为一致 |
| 存档对象图 vs 逻辑状态 | 反射序列化对象 / DTO+Schema | 逻辑 DTO、Schema、迁移、未知保留 | 开发成本较高，但能长期演化 |
| 强一致性跨分区 vs 吞吐 | 任意跨区原子事务 / 异步工作流 | 单区事务强一致，跨区采用 Saga/显式补偿 | 复杂跨区流程需更严谨业务设计 |

## 29.2 待决策列表

1. 是否需要首版就提供跨平台确定性（包含 ARM/x64、不同 OS）？这会影响数值类型、数学库、GPU 和脚本 API。
2. 是否目标引擎必须进程内运行 net10？若 Unity/其他目标运行时不满足，应选择兼容目标或进程外模拟服务。
3. 是否需要主机权威多人联机、锁步回滚或服务器迁移？当前单写者设计可扩展，但不是已完成的网络模拟协议。
4. Mod 是否允许社区上传未签名脚本？若允许，需确定 Wasm/进程沙箱和资源限额。
5. 是否支持世界运行时添加新的组件 Schema？推荐只允许安全点注册新类型，不允许直接改已有类型布局。
6. 存档是否要求跨游戏大版本无损？若要求，必须建立 N-2/N-3 迁移政策和长期兼容测试仓库。
7. 经济是否存在跨服务器共享库存？若存在，需独立分布式交易/账本设计。
8. 属性数值是否要求跨平台 bitwise 一致？如果是，浮点/MathF/SIMD/GPU 的自由度将显著降低。
9. 是否需要玩家可视化编辑规则？这会影响 DSL AST 稳定性、错误定位和表达式编辑器投入。
10. 第一版脚本语言选择为何？需基准比较 DSL Bytecode、Wasm 和 Lua，而不是预先锁定。

---

# 30. 三轮架构审查记录与结论

## 第一轮：领域模型审查

**检查点：** 是否把所有对象当 Entity、是否把所有玩法当 Capability、是否把效果和属性混淆、是否覆盖区域/市场/土地/组织等非单位对象。

**修正结果：** 明确 Entity、Aggregate、Relation、Field、Global Resource、Definition、Runtime Instance 七种数据域；战斗/农业/经济/关系/空间各自拥有不同生命周期和数据模型；状态机作为可选基础设施，不替代领域工作流。

**结论：** 满足混合世界建模要求；Core 不含具体天赋和农业内容。

## 第二轮：工程实现审查

**检查点：** 规则是否每 Tick 全扫；事件是否可无限递归；多线程是否直接写对象；优先级是否含糊；领域模块是否循环引用；脚本是否进入热路径。

**修正结果：** 采用 Trigger/Dirty/Timer/Relation/Spatial 多索引、依赖 DAG、单写者 + Intent Buffer、因果预算、领域阶段 Hook、属性阶段固定、Mod 权限/执行预算和安全点替换。同步领域结算与普通事件分离。

**结论：** 具有可实现的执行边界；性能仍需通过 100k/500k 真实混合负载验证，不能从简单 ECS 遍历推断。

## 第三轮：持久化与长期演化审查

**检查点：** RuleDefinition/Instance 是否分离；投射物/蓄力/效果/Timer/Event Queue/RNG/事务是否存档；未知 Mod 数据是否丢失；迁移是否半完成；引用失效是否清理。

**修正结果：** 引入 Snapshot Participant、稳定逻辑引用、状态 Schema、Opaque Record、Migration Journal、Staging World 原子切换、Outbox/ExternalRequestDescriptor、Owned Resource 清理和 RNG 独立流。

**结论：** 形成保存、恢复、迁移、Mod 缺失和失败回滚闭环；仍需真实旧版本存档验证和长期运行测试。

---

# 31. 最终架构结论

GSR 的通用性不来自一个巨大的抽象基类，而来自**多个领域语义清晰的模型，在一组稳定、确定、可持久化的基础设施上协作**：

- 身份与注册表保证跨 ECS/非 ECS 的引用稳定。
- Scheduler/Command/Transaction 保证状态按明确顺序改变。
- Event/Trigger/Rule 保证玩法响应和组合可扩展。
- Attribute/Effect/Domain Pipeline 保证数值变化和领域响应有明确定义。
- TimeDomain/Timer/Calendar 保证即时、持续、周期和长期模拟互不混淆。
- Relation/Spatial/Field 保证跨对象、跨区域和连续环境交互可索引。
- Mod Registry/DSL/Script/Assembly 权限分层保证可扩展同时控制风险。
- Snapshot/Schema/Migration/Unknown Payload 保证复杂模拟能够长期保存和升级。

真正的扩展能力，是允许 Mod 在既有公共契约上增加新的定义、规则、领域对象、状态机、算法和集成，而不必修改 Core；同时，Core 也不假装理解每个领域的全部业务语义。

**首版实施建议：先完成 Stable Identity、Command/Event、Time/Scheduler、Rule Definition/Instance、Attribute Modifier、Snapshot/Migration 六个闭环，再用战斗与农业两个相差较大的领域进行垂直切片。** 如果这两个领域可以用同一套基础设施共存，且数据布局、事务和存档仍保持领域合理，框架才真正具备通用 Gameplay Runtime 的基础。

---

# 附录 A：术语表

| 术语 | 定义 |
|---|---|
| Simulation Tick | 模拟内核推进序号，单调递增 |
| TimeDomain | 游戏内独立时间线，可配置倍率/暂停策略 |
| StableId | 跨保存/加载稳定的逻辑身份 |
| RuntimeHandle | 当前进程/World 有效的临时快速句柄 |
| Definition | 不可变、版本化的内容/规则/算法定义 |
| Instance | 某个作用域下的可变运行状态 |
| Event | 已提交的事实通知 |
| Command | 经校验的状态变更请求 |
| Intent | 并行计算产生的待提交变更提案 |
| Domain Aggregate | 管理不变量和事务边界的领域对象 |
| Modifier | 对数值属性计算提供可追溯贡献的记录 |
| Status Effect | 有生命周期的 Gameplay 状态实例，例如 Buff、控制或护盾 |
| Rule Plan | Rule Definition 编译后的运行计划 |
| Trigger Index | 根据事件/Dirty/Timer 等快速定位候选规则的索引 |
| CausalityId | 串联事件、规则、命令和事务的因果链 ID |
| Snapshot Barrier | 模拟世界一致性快照边界 |
| Opaque Record | 未知 Schema/Mod 数据的原样保留记录 |
| Outbox | 已提交但尚未完成外部投递的消息记录 |
| Schema Epoch | 一组类型/Codec/Processor 注册版本生效的安全点 |

# 附录 B：推荐仓库与程序集布局

```text
src/
  Gsr.Abstractions/
    Identity/ Commands/ Events/ Time/ Queries/ Persistence/
  Gsr.Runtime/
    Kernel/ Scheduler/ Determinism/ Commanding/ Eventing/ Timers/
  Gsr.Rules/
    Definitions/ Compiler/ Indexing/ Execution/ State/ Explain/
  Gsr.Attributes/
    Definitions/ Modifiers/ DependencyGraph/ Explain/
  Gsr.Storage.EcsAdapter/
  Gsr.Storage.SoA/
  Gsr.Relations/
  Gsr.Spatial/
  Gsr.Domains.Combat/
  Gsr.Domains.Skills/
  Gsr.Domains.Projectiles/
  Gsr.Domains.StatusEffects/
  Gsr.Domains.Economy/
  Gsr.Domains.CalendarWeather/
  Gsr.Domains.Agriculture/
  Gsr.Domains.Organization/
  Gsr.Mods.Abstractions/
  Gsr.Mods.Dsl/
  Gsr.Mods.Wasm/                # 可选
  Gsr.Mods.TrustedAssemblies/   # 可选
  Gsr.Persistence/
  Gsr.Diagnostics/
  Gsr.Host.Generic/
  Gsr.Host.EngineAdapters/

mods/
  examples/
    combat.talents/
    team.synergy/
    agriculture.ecology/
    cross-domain.fire-soil/

tests/
  ContractTests/
  UnitTests/
  DeterminismTests/
  RuleCompositionTests/
  SaveMigrationTests/
  ModCompatibilityTests/
  StressBenchmarks/
  LongRunningTests/
```

程序集依赖由 `Gsr.Abstractions` 向外展开；`Gsr.Runtime` 不引用任何可选领域；领域之间只通过明确集成包互相引用。Mod 不得引用 Gsr Runtime 内部程序集中的非公共类型。

# 附录 C：参考资料与技术核实链接

以下链接用于核对本稿技术基线。具体库版本、许可证和 API 应在实施时再次锁定，不能把本稿日期的版本状态视为未来永久不变。

1. Microsoft — [.NET Support Policy](https://dotnet.microsoft.com/en-us/platform/support/policy)（版本支持与 LTS/STS 状态）。
2. Microsoft Learn — [C# language versioning](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/language-versioning)（C# 14/15 与目标框架对应关系）。
3. Microsoft Learn — [Native AOT deployment overview](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/)（动态加载和运行时代码生成限制）。
4. Microsoft Learn — [Assembly unloadability](https://learn.microsoft.com/en-us/dotnet/standard/assembly/unloadability) 与 [AssemblyLoadContext](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.loader.assemblyloadcontext)（协作卸载与非安全边界）。
5. Microsoft Learn — [System.Text.Json source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation-modes)（source generation 适用性）。
6. Friflo — [Friflo.Engine.ECS](https://github.com/friflo/Friflo.Engine.ECS)（ECS 候选，项目声明的特性与许可需在选型时核验）。
7. MessagePack-CSharp — [Releases](https://github.com/MessagePack-CSharp/MessagePack-CSharp/releases) 与 [Security Policy](https://github.com/MessagePack-CSharp/MessagePack-CSharp/security)（编码器候选和版本支持策略）。
8. Bytecode Alliance — [Wasmtime .NET embedding overview](https://docs.wasmtime.dev/lang.html) 与 [Wasmtime .NET Store API](https://bytecodealliance.github.io/wasmtime-dotnet/api/Wasmtime.Store.html)（Wasm 脚本候选与 fuel 限制）。
9. .NET — [BenchmarkDotNet Getting Started](https://github.com/dotnet/BenchmarkDotNet/blob/master/docs/articles/guides/getting-started.md)（微基准工具）。
10. OpenTelemetry — [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/)（指标、日志和 Trace）。
11. Microsoft Learn — [.NET Generic Host](https://learn.microsoft.com/en-us/dotnet/core/extensions/generic-host)（无头宿主生命周期管理）。

---

**文档结束**
