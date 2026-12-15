# 03 · Solution、程序集与目录结构

## 1. Solution 布局

```text
Gsr.sln
├── Directory.Build.props
├── Directory.Packages.props
├── global.json
├── src/
│   ├── Gsr.Abstractions/
│   ├── Gsr.Runtime/
│   ├── Gsr.Storage.Abstractions/
│   ├── Gsr.Storage.Soa/
│   ├── Gsr.Storage.EcsAdapter/             # 可选；仅 adapter
│   ├── Gsr.Time/
│   ├── Gsr.Scheduling/
│   ├── Gsr.Events/
│   ├── Gsr.Rules.Abstractions/
│   ├── Gsr.Rules.Runtime/
│   ├── Gsr.Attributes/
│   ├── Gsr.Relations/
│   ├── Gsr.Spatial.Abstractions/
│   ├── Gsr.Spatial.Grid/
│   ├── Gsr.Fields/
│   ├── Gsr.Persistence.Abstractions/
│   ├── Gsr.Persistence.Json/
│   ├── Gsr.Diagnostics.Abstractions/
│   ├── Gsr.Diagnostics.Runtime/
│   ├── Gsr.Mods.Abstractions/
│   ├── Gsr.Mods.Runtime/
│   ├── Gsr.Mods.Dsl/
│   ├── Gsr.Domains.Combat/
│   ├── Gsr.Domains.StatusEffects/
│   ├── Gsr.Domains.Skills/
│   ├── Gsr.Domains.Projectiles/
│   ├── Gsr.Domains.Economy/
│   ├── Gsr.Domains.CalendarWeather/
│   ├── Gsr.Domains.Agriculture/
│   ├── Gsr.Domains.Organization/
│   ├── Gsr.Integrations.CombatAgriculture/
│   └── Gsr.Host.Headless/
├── tests/
│   ├── Gsr.*.UnitTests/
│   ├── Gsr.IntegrationTests/
│   ├── Gsr.ContractTests/
│   ├── Gsr.DeterminismTests/
│   └── Gsr.PersistenceCompatibilityTests/
├── samples/
│   ├── Gsr.Sample.HeadlessWorld/
│   └── Gsr.Sample.FireToFertility/
├── benchmarks/
│   ├── Gsr.Benchmarks.Core/
│   ├── Gsr.Benchmarks.Rules/
│   ├── Gsr.Benchmarks.Persistence/
│   └── Gsr.Benchmarks.EndToEnd/
└── docs/                                    # 本目录可复制到 docs/Implementation/
```

## 2. Assembly 责任

| 项目 | 职责 | 不得包含 |
|---|---|---|
| Gsr.Abstractions | ID、引用、结果类型、统一错误、接口共享小类型 | World 具体协调逻辑、领域类型 |
| Gsr.Runtime | World、对象注册、Definition Registry、模拟会话、生命周期和组合入口 | 具体 ECS 供应商、领域实现 |
| Storage.Abstractions | IEntityStore/组件访问/结构变更端口 | Combat/Agriculture 语义 |
| Storage.Soa | 首版最小 SoA Entity Store | Rule/Domain 业务逻辑 |
| Storage.EcsAdapter | 可选第三方 ECS 适配 | 公共 API 直接暴露第三方类型 |
| Time | Tick、TimeDomain、Timer 数据结构与到期交付 | 游戏日历、季节规则和领域周期语义（归 CalendarWeather Domain） |
| Scheduling | Processor 描述、DAG、执行计划、缓冲提交协议 | 领域规则实现 |
| Events | Event Schema、Queue、Dispatcher、Causality Budget | 领域事件业务处理逻辑 |
| Rules.Abstractions | Rule DTO/AST/扩展端口 | 运行时索引实现、DSL parser |
| Rules.Runtime | Definition 编译/实例状态/触发索引/目标计划执行 | Combat 专用伤害语义 |
| Attributes | Attribute Schema/Modifier/Calculation/Explain | 健康当前值、库存数量等领域状态 |
| Relations | Typed Relation Edge Store/索引 | Organization 内部策略 |
| Spatial.* | 坐标系、空间查询端口、网格实现 | 领域业务效果 |
| Fields | Chunk SoA Field 管理、写缓冲、版本/快照 | Soil 专用方程 |
| Persistence.* | Snapshot envelope、Codec、Migration、恢复协调；`Gsr.Persistence.Json` 提供 `Gsr.Persistence.Runtime` adapter namespace | 反射遍历所有对象图 |
| Diagnostics.* | Trace、Metrics、Explain 数据模型与实现 | 权威状态写接口 |
| Mods.* | Manifest、依赖、授权、Registry、DSL 执行 | 不受限进程内脚本权限 |
| Domains.* | 对应领域模型、命令、事务、事件和 Snapshot DTO | 其他 Domain 的内部实现引用 |
| Integrations.* | 明确的跨域组合 | Core 通用接口扩张 |
| Host.Headless | DI/组合根、CLI 和无头驱动 | Core 对宿主 UI 的依赖 |

## 3. Namespace 规范

根命名空间固定为 `Gsr`；程序集与根命名空间一致。层次示例：

- `Gsr.Abstractions.Identity`
- `Gsr.Abstractions.Results`
- `Gsr.Runtime.Worlds`
- `Gsr.Runtime.Commands`
- `Gsr.Scheduling.Contracts`
- `Gsr.Scheduling.Runtime`
- `Gsr.Rules.Abstractions.Definitions`
- `Gsr.Rules.Runtime.Execution`
- `Gsr.Domains.Combat.Contracts`
- `Gsr.Domains.Combat.Runtime`
- `Gsr.Integrations.CombatAgriculture`

不要把多个 Domain 放入 `Gsr.Gameplay` 之类的模糊 Namespace。每个项目的 `AssemblyName` 和 `RootNamespace` 与项目名一致。

## 4. 依赖与包管理

- 所有项目引用集中在 `Directory.Build.props` 和 `Directory.Packages.props` 管理；PackageVersion 不散落。
- Core 项目默认不引入第三方包；测试框架和 BenchmarkDotNet 仅用于测试/基准项目。
- 公开接口只允许 BCL 类型和 GSR 自己的契约类型；不能暴露第三方 ECS、DI 或 serializer 类型。
- Domain 项目依赖 Abstractions/Runtime 公共 API/必要 Infrastructure API；Domain 间引用仅限 Integration Assembly。
- Host 是组合根，可以引用所有已启用领域与适配器。

## 5. 构建配置

`Directory.Build.props` 至少设置：

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <LangVersion>14.0</LangVersion>
  <Nullable>enable</Nullable>
  <ImplicitUsings>enable</ImplicitUsings>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  <Deterministic>true</Deterministic>
  <ContinuousIntegrationBuild Condition="'$(CI)' == 'true'">true</ContinuousIntegrationBuild>
  <AnalysisLevel>latest</AnalysisLevel>
  <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
</PropertyGroup>
```

`global.json` 首版固定为 SDK `10.0.405`（.NET 10.0 SDK，2026-12-08 发布，包含 C# 14.0）；patch/feature-band 升级由 CI 变更审核，不允许开发机静默 roll-forward。推荐启用 `dotnet format --verify-no-changes`。如果外部消费者需要更低 TFM，应在独立兼容分支评估，不得自行多目标化。

## 6. 可选模块

可选：Storage.EcsAdapter、Spatial.Grid 的替代实现、Mod Wasm runtime、各 Gameplay Domain、Engine Adapter。基础无头 World 最小组合只需要 Abstractions、Runtime、Storage.Abstractions、Storage.Soa、Time、Scheduling、Events、Persistence.Abstractions、Persistence.Json、Diagnostics.Abstractions、Host.Headless。
