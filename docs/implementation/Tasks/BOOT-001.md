# BOOT-001 · 建立 Solution 与项目骨架

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

建立可恢复、可构建且依赖方向明确的 .NET Solution。

## 2. 前置依赖

无。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.sln；src 的基础项目；Directory.Build.props；Directory.Packages.props；global.json。

允许创建/修改：创建 1 个 Solution、所有 20+ 项目骨架、项目引用、基础 README；固定 TargetFramework net10.0/LangVersion 14.0/Nullable/TreatWarningsAsErrors/Deterministic。

**首版文件路径白名单（相对仓库根目录）**：

- `Gsr.sln`
- `global.json`
- `Directory.Build.props`
- `Directory.Packages.props`
- `src/**/**/*.csproj`
- `tests/**/**/*.csproj`
- `samples/**/**/*.csproj`
- `benchmarks/**/**/*.csproj`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止实现运行时业务逻辑；禁止引入 ECS/DI/Serializer NuGet；禁止 Domain 互相引用；禁止改本文档定义的项目名。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

创建 Abstractions、Runtime、Storage.Abstractions、Storage.Soa、Time、Scheduling、Events、Rules.Abstractions/Runtime、Attributes、Relations、Spatial、Fields、Persistence、Diagnostics、Mods、Domains、Integration、Host 项目；设置项目 RootNamespace/AssemblyName；测试和 sample/benchmark 空项目可一并创建；按 04-Dependency-Graph 固定引用。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：03、04、05；ADR-001/002；任务 DAG W0。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

项目引用环、TFM 不一致、重复 AssemblyName、命名冲突均为失败；报告实际 SDK 版本。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

dotnet sln list；dotnet restore；Release build；DependencyRules 测试；检查每个 csproj 中引用。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-001 可通过；Solution 能构建；无项目环；`Gsr.Abstractions` 无项目引用；`Gsr.Runtime` 未引用 Domain/Mods/Rules.Runtime/Persistence.Json。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Gsr.sln、项目文件、Directory.*、global.json、依赖检查测试、构建日志。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
