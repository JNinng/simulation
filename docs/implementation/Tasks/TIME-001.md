# TIME-001 · 实现 Tick 与有理数 TimeDomain

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

提供整数 Tick、游戏时间倍率和暂停语义。

## 2. 前置依赖

CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Time。

允许创建/修改：实现 SimulationTick/RationalRate/TimeDomainState/ITimeService/Calendar-independent accumulator。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Time/SimulationTick.cs`
- `src/Gsr.Time/RationalRate.cs`
- `src/Gsr.Time/TimeDomainService.cs`
- `tests/Gsr.Time.UnitTests/TimeDomain/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止用 float/double 累积权威时间；禁止使用 DateTime.Now；禁止替换 Tick 为帧 delta。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

Tick 单调 int64；RationalRate 约分且 denominator 正；Int128 中间乘法；保存 remainder；暂停按 TimeDomainPolicy；Rate=0 允许 freeze；GameTime 与 wall clock 分离；时间域只在 TimeAdvance 阶段推进。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-TIME；07 §1/§异步；Interfaces/API-MESSAGING-TIME；R-018。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

负 rate、0 denominator、溢出、回退 Tick 拒绝；暂停域不推进；Core Tick 仍单调。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

长时 10M Tick 无漂移；不同倍速/暂停/恢复；序列化 remainder；边界溢出。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-TIME-001；TEST-SCHED-001 子项；AC-003。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

TimeService、RationalRate、TimeDomain DTO、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
