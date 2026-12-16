# BENCH-001 · 建立 P0/P1/P2 端到端性能和 Soak 基准

**任务状态**：已验收（P0/P1 全部达标；P2 Rule 差异与瓶颈见 `CHANGELOG.md` 和 `benchmarks/reports/`，后续事项见 `18-Future-Work.md`）。

## 1. 任务目的

量化目标规模下 Scheduler/Rule/Event/Field/Persist 的真实瓶颈。

## 2. 前置依赖

TEST-001、INTEG-001、DIAG-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

benchmarks/Gsr.Benchmarks.*。

允许创建/修改：实现固定 seed dataset generator、BenchmarkDotNet 或 approved harness、JSON reports、long run scenario。

**首版文件路径白名单（相对仓库根目录）**：

- `benchmarks/Gsr.Benchmarks.Core/*`
- `benchmarks/Gsr.Benchmarks.Rules/*`
- `benchmarks/Gsr.Benchmarks.Persistence/*`
- `benchmarks/Gsr.Benchmarks.EndToEnd/*`
- `benchmarks/reports/*`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止用单纯 ECS foreach 代表整体性能；禁止无硬件/版本/seed 元数据的结果；禁止为 benchmark 改行为协议。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 P0/P1/P2 规模和时钟预算；真实混合规则、事件、Timer、Modifier、关系边、Field Chunk、存档/恢复；记录 P50/P95/P99/max、GC、allocation、queue backlog、memory slope；每基准固定 dataset hash；比较 baseline。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：11 §6–9；原稿性能目标；R-037。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

测试机不足时报告 NOT RUN 与限制，不伪造目标达成；结果不满足预算须出瓶颈报告和可重现数据。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

按固定 dataset hash 运行 Entity/Rule/Event/Timer/Attribute/Relation/Field/Persistence/E2E/LongRun 场景并保存机器信息。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

P0 ≤ 16.7ms 60Hz P95；P1 ≤50ms 20Hz P95/P99<75；P2 ≤100ms 5–10Hz P95；长局无未解释内存增长；snapshot/restore 统计。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

AC-010；基准 JSON + HTML/Markdown 报告；优化建议按 profile。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
