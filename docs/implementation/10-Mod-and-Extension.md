# 10 · Mod、内容注册和扩展安全

## 1. 信任级别

| Level | 内容 | 权限 | 首版状态 |
|---|---|---|---|
| L0 | 数据资产、Definition、JSON/YAML 等声明内容 | 仅注册声明类型、引用已授权动作 | 首版支持 |
| L1 | Rule DSL AST/受限条件和动作组合 | 只能使用注册 Query/Action/Target Provider；受指令/扇出预算约束 | 首版支持 |
| L2 | 沙箱脚本（如 Wasm） | Capability Grant 最小权限；指令/内存/host call 有限 | 后续候选，ADR-012 未决 |
| L3 | 可信程序集/特权领域模块 | 进程内代码完全信任；显式签名/白名单和发布审批 | 受控构建/宿主部署；不可当作不可信沙箱 |

`AssemblyLoadContext` 只解决加载上下文隔离，不是安全沙箱。不得允许未信任 Mod 加载任意 .NET Assembly。

## 2. Manifest 必要字段

```yaml
id: publisher.mod-id
version: 1.2.0
apiRange: ">=1.0 <2.0"
trustLevel: L1
entrypoints:
  definitions: content/definitions
  rules: rules/
dependencies:
  - id: gsr.base-content
    range: ">=1.0 <1.4"
capabilities:
  - query.spatial.read
  - action.agriculture.add-soil-amendment
conflicts: []
loadAfter: []
contentHash: sha256:...
migrations: []
```

Manifest 校验必须验证：唯一 namespace、SemVer range、API range、hash、依赖存在、依赖冲突、依赖图 DAG、循环路径、capability grant 和内容 schema。依赖排序为拓扑序；同层按 ModId ordinal 固定顺序。`loadAfter` 仅形成注册顺序，不影响 Rule runtime conflict order。

## 3. Registry 接口和注册流程

1. Discover package，校验来源/hash/signature policy。
2. Parse Manifest；检查 ID、版本、API 范围。
3. 解析依赖 DAG，给出缺失/冲突/环诊断。
4. 按 trustLevel 校验允许的内容/entrypoint；拒绝未经批准的脚本字节码/程序集。
5. Schema/Definition compile validation；Action/Condition/Query Kind 必须已在宿主授权注册。
6. 生成 immutable RegistryDelta；不直接修改 Active Registry。
7. 在安全点 Apply Delta，递增 DefinitionEpoch；创建/迁移相关 Rule Instances，失败则拒绝本次 Delta。
8. 激活后写 registry audit record，保存 Mod 内容哈希和版本。

## 4. 热更新、禁用、卸载

安全点定义：无当前 Rule ActionBatch、无领域事务处于 prepare/commit，当前 Scheduler batch 已结束。禁用只禁止新触发；既有 Effect/Modifier/Timer 遵循 Definition 的 DisablePolicy。卸载前：

- 检查活动 Rule/Effect/Workflow/Timer 和 Snapshot OpaqueRecord。
- 根据 RemovalPolicy 执行 RemoveOwnedState、LetExistingEffectsExpire、TransferToReplacement 或 BlockRemoval。
- 清除所有 Registry 索引/订阅/计划缓存；确认没有活动 callback。
- 持久化迁移所需数据；递增 DefinitionEpoch；原子替换 Registry。
- 卸载失败保持旧 Registry Active 或进入明确 Faulted/RecoveryRequired，不得部分替换。

## 5. Capability API

Mod 不能直接取得 World 内部服务的通用对象引用。Host 依据 CapabilityGrant 生成受限接口对象，例如 `ISpatialReadQuery`, `IAgricultureAmendmentCommand`, `IAttributeReadQuery`。每次调用必须携带 ModId/RuleInstanceId/causality/budget context，运行时进行权限和预算校验。查询是只读；命令进入 CommandBuffer/CommitCoordinator。

## 6. DSL 约束

- 不允许 reflection、filesystem/network/time/process API、任意 CLR method call、无界循环、递归规则引用。
- 每个 AST 节点登记 TypeSignature、Dependencies、Cost、DeterminismClass。
- Expression 结果必须显式类型化；禁止 object/dynamic/字典任意 payload。
- Action 节点只引用 Host 已注册 ActionDefinition，输入必须符合版本化 ParameterSchema。
- Target 计划设 MaxTargets；执行预算设 MaxInstructions、MaxCommands、MaxEvents、MaxCausalDepth、MaxMemoryBytes（可选实现时）。
- 条件脚本若无法静态推导依赖，默认视为昂贵轮询，必须明确 ScopeLimit 和 RefreshInterval。

## 7. 兼容和迁移

Mod 升级若 DefinitionId 相同但 ContentHash 变化，不能假设现有实例 State Blob 二进制兼容。必须提供 `IRuleInstanceMigrator` 或声明旧实例 Retire/Replace。没有迁移器但状态 schema 改变时阻止替换，报告受影响 RuleInstance IDs。

## 8. 需要架构负责人审核的扩展

新增领域 Action/Condition/TargetResolver/AttributeKind/EffectKind/TimerKind/SchemaId；新增 Capability；调整已有 Definition 参数 schema；引入 L2/L3；修改权限；移除/替换旧 Kind；引入跨领域集成；热更活动世界内容。普通数据资产和符合已注册 schema 的 L0/L1 内容变更可按自动校验流程。
