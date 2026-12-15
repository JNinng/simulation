# TEST-001 · 实现 Determinism/Chaos 测试 Harness

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

可重复地验证并行调度、RNG、恢复和失败原子性。

## 2. 前置依赖

CORE-005、SCHED-002、CORE-006、PERSIST-003。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.DeterminismTests、Gsr.IntegrationTests。

允许创建/修改：实现固定输入记录、Snapshot fixture、StateHasher、Tick comparison、fault injection hooks。

**首版文件路径白名单（相对仓库根目录）**：

- `tests/Gsr.DeterminismTests/StateHasher.cs`
- `tests/Gsr.DeterminismTests/TickReplayHarness.cs`
- `tests/Gsr.IntegrationTests/FaultInjection/*Tests.cs`
- `tests/Gsr.PersistenceCompatibilityTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止用 wall clock/random seed 产生测试输入；禁止忽略不一致；禁止更改生产逻辑以迁就 fixture。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

固定 Runtime/Content/Mod hash/World Seed/command stream/worker count；每 Tick hash 权威状态/command/event order/RNG；支持 1/2/4/8 workers；save/load continuation；Domain commit failure/Undo/queue/snapshot faults。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：11 §4–5；05 CON-ORDER/RNG/PERSIST；R-030—034。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

不一致输出最早 Divergence Tick + differing schema/ObjectRef；无法复现时测试不能标 Pass。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

同输入重复；并行度变化；restore continuation；transaction rollback；unknown data roundtrip；budget fail.

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-003/005；Determinism Suite CI Gate。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Harness/StateHasher/fixtures/fault injectors/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
