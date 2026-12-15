# DIAG-001 · 实现 Trace、Metrics 与 Explain 输出

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

为 Tick、Event、Rule、Attribute、Transaction 建立可关联诊断。

## 2. 前置依赖

CORE-004、SCHED-001、CORE-006。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Diagnostics.Abstractions、Gsr.Diagnostics.Runtime。

允许创建/修改：实现 TraceRecord/IMetricsSink/ISimulationTrace/Meter adapter/trace correlation。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Diagnostics.Abstractions/ISimulationTrace.cs`
- `src/Gsr.Diagnostics.Abstractions/IMetricsSink.cs`
- `src/Gsr.Diagnostics.Runtime/TraceBuffer.cs`
- `src/Gsr.Diagnostics.Runtime/MetricsAdapter.cs`
- `tests/Gsr.Diagnostics.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止诊断数据参与 Gameplay 顺序/状态；禁止阻塞 sim thread 的网络日志 sink；禁止存档线程/对象 ID 等运行机细节作为权威。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

通过 CausalityId/TraceId 关联 Processor→Command→Event→Rule→Transaction；提供各阶段耗时、queue depth、budget reject、modifier explain；Sink 缓冲和异步消费；Telemetry 丢弃计数；可配置 sampling。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 Diagnostics/Performance；05 CON-ERR；11 指标矩阵。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

sink 故障不得破坏 gameplay；metrics cardinality 有上限；critical invariant 必须保留结构化诊断。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

关联 trace；sink unavailable；sampling/drop count；指标标签稳定；非权威数据不会改变 determinism hash。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-DIAG-001；AC-003/010。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Diagnostics APIs/runtime sink/metrics/tracing tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
