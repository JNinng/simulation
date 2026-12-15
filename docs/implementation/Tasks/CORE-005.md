# CORE-005 · 实现按 Owner/Stream 隔离的 RNG

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

提供可持久化、回放一致的逻辑随机流。

## 2. 前置依赖

CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Abstractions.Random、Gsr.Runtime。

允许创建/修改：实现 RngStateDto、IRandomStream/Service、SplitMix64 seed derivation、xoshiro256** v1。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Abstractions/Random/RngStateDto.cs`
- `src/Gsr.Abstractions/Random/IRandomStream.cs`
- `src/Gsr.Runtime/Random/RngService.cs`
- `tests/Gsr.DeterminismTests/Rng/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 System.Random/Random.Shared；禁止 ThreadLocal RNG；禁止共享 mutable stream 无序并发。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

算法 ID/version；稳定输入编码/Hash；四 UInt64 状态+DrawCount；NextUInt64/NextInt/定点采样；Restore 校验算法版本；每个 Owner+StreamName 独立；并行同流需请求归并。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-RNG；ADR-009；Reference-Implementations/06；R-029。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

全零状态拒绝；不支持算法版本拒绝恢复；DrawCount 溢出；派生 ID/hash 输入字段缺失。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

golden vectors；恢复后序列相同；stream isolation；不同 worker 顺序无差异；rejection sampling 边界。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-CORE-005；ADR-009 PoC 报告；AC-003/005。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

RNG types/algorithm/tests/seed format specification。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
