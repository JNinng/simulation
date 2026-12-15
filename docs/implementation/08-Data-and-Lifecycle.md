# 08 · 数据域、身份所有权和生命周期

## 1. 七类数据域映射

| 数据域 | 代表对象 | 存储形态 | Owner | 变更入口 | Snapshot |
|---|---|---|---|---|---|
| Entity | 移动单位、弹体、高频代理 | ECS/Archetype/SoA | Store Adapter + Domain System | EntityCommandBuffer | 组件白名单 DTO |
| Aggregate | 库存、账户、订单、Plot 状态 | 封装对象表/私有 DTO | 具体 Domain | 强类型 Command/Transaction | Aggregate DTO + Version |
| Relation | 联盟、敌对、归属、邻接 | Typed Edge Table + adjacency | RelationService | Add/Remove/Change Relation Command | 边/属性/Edge ID |
| Field | 土壤、温湿度、污染、风场 | Chunked SoA / sparse tiled | Field Domain | Chunk WriteBatch | Chunk DTO/压缩 bytes |
| Global Resource | 日历、天气目录、全局政策 | World Resource Registry | Resource Owner System | Global Domain Command | 专用 Global DTO |
| Definition | 技能/物品/规则/天气/作物模板 | 不可变 Registry | Content/Mod Registry | 注册安全点 | 通常由内容包重载；存档记录版本/hash |
| Runtime Instance | Rule、Effect、Cast、Order、Projectile | 类型化 Instance Store | 对应 Runtime Domain | 状态机/命令 | DTO 逻辑状态，不保存 delegate/cache |

## 2. 身份结构和生成

```csharp
public readonly record struct WorldId(ulong High, ulong Low);
public readonly record struct StableId(ulong High, ulong Low);
public readonly record struct ObjectKindId(string Value);
public readonly record struct DefinitionId(string Namespace, string Name);
public readonly record struct ObjectRef(WorldId World, ObjectKindId Kind, StableId Id);
public readonly record struct RuntimeHandle(int Index, uint Generation, ulong WorldEpoch);
```

- Host ingress 可接受 UUIDv7/其他非确定 ID；一旦进入逻辑历史，ID 固定。
- 模拟内生成对象必须用 versioned deterministic derivation（parent StableId + creation namespace + deterministic ordinal），并在存档中固定算法版本。
- 同一对象创建命令重放时使用同一 IdempotencyKey/Derived StableId，避免重复实体。
- RuntimeHandle 只由 Store Adapter 发放；销毁使 Generation 递增；World 重建使 WorldEpoch 改变。
- ObjectRegistry 的 Kind 注册是一次性唯一映射；对象登记要先确认 Owner Store 接受创建，再登记目录；删除先标记 Retiring/不再允许新解析，清理关联资源后从目录注销。

## 3. 所有权和变更路径

**任何权威数据必须有一条写路径。** `IObjectResolver` 仅解析引用，不给任意领域写权限。所有查询应返回快照或不可变 DTO。Domain Aggregate 内部字段 private；测试可通过命令接口驱动，而不是 InternalsVisibleTo 随意改字段。

| 操作 | 正确入口 | 不允许 |
|---|---|---|
| Create/Destroy Entity | Entity CommandBuffer | 外部直接操作 ECS World |
| Add/Remove component | Structural Command | 在 Worker 中改变 Archetype |
| Inventory reserve/commit | Inventory Transaction | Rule 直接减少 OnHand 字段 |
| Relation edge mutation | RelationService Command | 两个 Domain 各自维护邻接表 |
| Soil Field update | FieldWriteBatch/Agri Command | Mod 直接拿 Span 改原始数组 |
| Modifier add/remove | Attribute Modifier Service | Effect 自己缓存最终属性值 |
| Rule Instance lifecycle | RuleRuntime command | 事件 Handler 改状态枚举 |
| Timer schedule/cancel | ITimerService 命令 | 持久化 Action delegate |

## 4. 生命周期状态机与清理

### 4.1 Entity

`ReservedId → CreatedPending → Alive → Retiring → Destroyed`。Pending 只存在于缓冲；只有 Commit 成功后才可解析 Alive。Destroy 提交后 RuntimeHandle 失效；StableId 永不复用。领域清理策略可将引用变成 Missing Reference、移除边、触发死亡/销毁事件或拒绝销毁（有硬依赖时）。

### 4.2 Aggregate

通过 Domain Factory 创建；Version 从 1 开始，每次成功变更严格递增。删除只能走状态机 `Active → Closing → Closed`；必须先关闭 Reservations/Orders/Timers/Rules 或明确迁移。Aggregate 不公开可变集合。

### 4.3 Effect 和 Rule-Owned Resource

OwnedResourceKey 形态：`(OwnerKind, OwnerStableId, ResourceKind, ResourceStableId)`；所有 add/remove 幂等。Rule/Effect Retire 前读取拥有清单，按资源类别稳定排序清理；一项失败时标记 Retiring/RepairRequired，不能静默删除 Owner 让资源成为孤儿。Effect 定义声明 Expire/Dispel/Revoke 时哪些资源清除，哪些自然结束。

### 4.4 System 生命周期

注册验证后初始化；初始化失败回滚此前创建的模块资源并禁止该 System 进入 Schedule。Disable 在安全点停止新唤醒，等待当前批次结束，取消规则/Timer 由配置决定。Dispose 幂等；World Dispose 顺序为停止 ingress→停 Tick→停系统→关闭领域流程/flush Snapshot policy→释放 Worker 和 Store。

## 5. 生命周期引用矩阵

| 对象 | 创建者 | 销毁者 | 失效引用处理 | 必须存档字段 |
|---|---|---|---|---|
| World | Host/WorldFactory | Host | 全部 ObjectRef 对此 World 无法解析 | WorldId/epoch-independent config/tick/time |
| Entity | Domain Command/Factory | 所属 Domain/生命周期系统 | Generation 失效，StableId tombstone | StableId、组件权威状态 |
| Aggregate | Domain Factory | Domain Handler | 业务拒绝/显式 tombstone | ID、状态、Version |
| Relation Edge | Relation Command | RelationService | 更新所有边索引 | EdgeId、端点、类型、属性 |
| Rule Instance | Rule Runtime | Rule Runtime | 清理 OwnedResource | 定义引用、Scope、逻辑状态/计时 |
| Effect Instance | Effect Domain | Effect Domain | 清理 modifier/timer/subscription | 来源/目标/层数/剩余时长/自有状态 |
| Timer | Timer Service | Timer Service/Owner | Owner missing 时按 TimerKind policy 处理 | ID、DueTime、OwnerRef、payload、policy |
| Mod Definition | Mod Registry | Mod Lifecycle Coordinator | 活跃引用迁移或阻止卸载 | Namespace/version/hash/migration state |

## 6. 缓存和派生数据

缓存必须具备：唯一 CacheKey、源数据 Version、Dirty 原因、失效通知、惰性/批量重算规则、重建方法。缓存不属于权威状态时不存档；若缓存决定后续近似积分，必须将其真实逻辑状态升格为权威字段并持久化。不得把“缓存”当作绕过持久化的借口。
