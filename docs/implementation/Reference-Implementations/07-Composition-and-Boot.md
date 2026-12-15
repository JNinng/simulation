# 参考实现 07 · World Composition Root / Module 初始化

## 1. 模块组合规则

Host 作为 composition root 负责构造依赖图：Core Abstractions、Storage Adapter、Time、Events、Scheduler、Rules、Attributes、Persistence、Diagnostics 和选定 Domains。Runtime 不扫描程序集、不用静态全局 Registry、不在 Tick 内做 service discovery。

## 2. 初始化步骤

1. 验证 WorldOptions（ID/Seed/budgets/TimeDomain config）。
2. 注册 `ObjectKindDescriptor`、Component/Field/Relation/Attribute/Event/Action/Condition/Timer/Schema descriptors；唯一性冲突立即失败。
3. 注册各 `IWorldModule`，按 `(InitializationOrder, ModuleId ordinal)` 排序。
4. 初始化服务/Store/Registry；模块初始化失败时逆序 Stop 已初始化的模块，World 置 Faulted。
5. 根据注册的 `ISimulationProcessor` 构建 DAG；有环或未知依赖则拒绝 Active。
6. 加载 Definition/Rule packages，编译和检查引用；无必需内容缺失才进入 Configured。
7. 完成 Restore 或新建世界的 Bootstrap 命令批次；提交完成后才 Active。

## 3. 推荐 API

```csharp
public sealed class WorldModuleRegistry
{
    private readonly Dictionary<string, IWorldModule> _modules = new(StringComparer.Ordinal);

    public Result<Unit> Add(IWorldModule module)
    {
        if (string.IsNullOrWhiteSpace(module.ModuleId))
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "ModuleId is empty."));
        if (!_modules.TryAdd(module.ModuleId, module))
            return Result<Unit>.Failure(new GsrError(ErrorCode.DuplicateIdentity, "Duplicate module."));
        return Result<Unit>.Success(Unit.Value);
    }

    public IReadOnlyList<IWorldModule> GetInitializationOrder()
        => _modules.Values.OrderBy(x => x.InitializationOrder)
            .ThenBy(x => x.ModuleId, StringComparer.Ordinal).ToArray();
}
```

`Dictionary` 只作 ID 查找；输出用显式排序。若模块声明依赖其他模块，需在构建 DAG 时验证依赖存在并拓扑排序，不要只靠 `InitializationOrder` 表示强依赖。

## 4. Dispose 顺序

Ingress Stop → Runner Stop → Wait active batch barrier → Mod safe-point unload/disable as policy → Domain modules Stop reverse-topological → Snapshot final policy → Timer/Event services Stop → Store dispose → Diagnostics flush. 若 World Faulted，保留最小诊断快照和最后有效 snapshot；不要将损坏状态作为默认最终存档覆盖好档。
