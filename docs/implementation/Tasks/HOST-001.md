# HOST-001 · 实现 Headless Host 与 CLI 示例

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

提供无需图形引擎的可启动/推进/存档/恢复宿主。

## 2. 前置依赖

CORE-006、PERSIST-002、DIAG-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Host.Headless、samples/Gsr.Sample.HeadlessWorld。

允许创建/修改：实现 composition root/host options/CLI commands/sample processors/console diagnostics。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Host.Headless/Program.cs`
- `src/Gsr.Host.Headless/HeadlessHost.cs`
- `samples/Gsr.Sample.HeadlessWorld/Program.cs`
- `samples/Gsr.Sample.HeadlessWorld/README.md`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 Core 引用 Host；禁止渲染依赖；禁止在 CLI 中直接改领域内部状态。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

启动新 World 或 Restore snapshot；装载领域和 Mod package；执行 N Tick；支持 pause/resume/save/load；输出 Tick/错误/性能摘要；shutdown 安全顺序；支持 deterministic seed 命令参数。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：00/03；05 CON-LIFE/PERSIST；Reference-Implementations/07；R-038。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

启动配置错误明确退出码；World Faulted 停止 loop 并保存诊断；Save failed 不覆盖旧档。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

无头运行 10k ticks；snapshot/reload/continue；Ctrl-C graceful stop；错误退出；CI runner 无 GPU/Display。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-009 Headless 子项。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Headless Host/CLI/sample config/tests/README runbook。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
