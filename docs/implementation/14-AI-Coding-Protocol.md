# 14 · AI 编码模型执行规范

本规范是所有编码模型的强制规则。每项任务只能实现任务文件明确授权的内容。

## 1. 开始任务前

1. 阅读 `00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、指定接口文档、所执行任务文件及其前置任务的相关实现/测试。
2. 检查仓库当前分支、git status、项目结构、接口是否已存在；不能假设任务需要的代码尚未实现。
3. 执行基线 build/test，记录原有失败；不得把已有失败算成自己的通过结果。
4. 阅读前置任务交付说明和 ADR 状态。OPEN 项不能自作主张拍板。
5. 列出计划修改文件与任务白名单比对；任何超出范围先停工报告。

## 2. 编码过程中

- 不修改核心工程契约、稳定 API 签名、公共枚举数值、SchemaId/Version、命令/事件排序键和依赖方向，除非任务明确创建单独批准的 ADR/接口任务。
- 不复制已有概念，不另造第二个 EventBus/Timer/World/EntityId/Rule Engine。
- 不用 `object`、`dynamic`、`Dictionary<string, object>`、JsonNode 或未经类型约束的字符串键替代明确领域类型。`ReadOnlyMemory<byte>` 只用于 schema-versioned opaque payload，不是一般业务模型。
- 不加入未经批准第三方依赖、源生成器、反射扫描、运行时动态加载或 native binary。
- 不改与任务无关的模块、格式、依赖或测试；不删除/Skip/降低断言来解决失败。
- 所有集合排序规则必须显式。不得依赖 Dictionary/HashSet 的枚举顺序、ThreadId、Task 完成顺序或 DateTime.Now 参与权威计算。
- 业务拒绝使用 Result/DomainError；异常用于未预期故障。禁止 catch 后忽略、空 catch、空实现或无条件 return Success。
- 公开数据使用明确可空性、单位、版本、所有权与生命周期注释；不把可变内部集合暴露出去。
- 线程不安全的可变对象不得跨 Processor/Worker 共享；异步 IO 不得回写正在运行的 Tick。
- 为每个成功路径增加失败路径测试；为每个持久化类型增加 schema/version fixture。

## 3. 命名、格式与代码组织

- Namespace/类型使用 PascalCase；接口 `I` 前缀；私有字段 `_camelCase`；参数/局部变量 camelCase；常量 PascalCase 或项目现有规则，不混用。
- ID 类型必须具有语义后缀/前缀，如 `RuleInstanceId`、`TimerId`；不得以 string 互相替代。
- enum 成员语义明确；已发版持久化 enum 使用显式稳定整数值且不复用。
- 对外公共接口只放在项目 `.Abstractions`/Contracts namespace；内部实现放 `.Runtime`。
- 每个文件一个主要 public type，除强相关小型 record struct 组外。
- 禁止静态全局可变 World/Service Locator；依赖通过构造函数/组合根注入。
- 代码格式通过 `dotnet format`；禁止以 pragma/warning suppression 躲避真实问题。

## 4. 测试规范

- 测试名采用 `Method_State_Expected`；测试 Arrange/Act/Assert 清晰。
- 时间、随机、ID、外部 IO 使用显式可注入源，测试不得依赖 wall-clock 和随机 nondeterminism。
- 对排序/序列化/RNG/迁移增加 golden fixture；更新 fixture 必须解释原因并审核。
- 测试应验证公开结果/状态变化，不依赖私人字段；允许专门 Contract Tests 检查内部 invariants。
- 所有异步方法测试完成/失败/取消；不能遗留后台 Task。
- 性能基准不能作为普通单元测试运行；但不得以 benchmark 替代 correctness tests。

## 5. 运行命令与真实结果

任务完成必须实际运行适用命令并在报告中写出完整命令、退出码和简要结果：

```bash
dotnet restore Gsr.sln
dotnet build Gsr.sln -c Release --no-restore
dotnet test tests/<relevant-project>/<relevant-project>.csproj -c Release
dotnet format Gsr.sln --verify-no-changes
```

若环境无法执行某命令，明确写 `NOT RUN` 和原因；绝不声称已通过。任务包含性能项目时，运行基准 smoke 或明确说明需在目标机器执行。

## 6. 发生冲突时

发现架构稿与实现冲突、接口缺字段、两个项目争同一权威数据、持久化不能恢复、无环依赖无法满足、确定性顺序不完整时：暂停受影响文件，提交最小复现/冲突说明，列出候选与影响，等待 ADR/接口任务。不得为了编译自行更改架构。

## 7. 完成报告模板

每个任务报告必须包含：

- Task ID / Commit hash / 分支。
- 阅读过的文档和前置任务。
- 实际新增/修改/删除文件完整清单。
- 实现摘要，对照任务每条要求。
- 公共接口是否有变化（正常应为无）。
- 运行的命令、退出码、测试数/失败数；未运行项标明。
- 关键边界/异常/并发/存档测试结果。
- 依赖和性能影响。
- ADR/架构问题/未解决事项。
- 明确声明是否超出任务范围（应为否）；如有，解释批准依据。
