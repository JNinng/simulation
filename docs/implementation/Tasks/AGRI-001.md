# AGRI-001 · 实现 Plot Aggregate 与 Soil Fertility Field

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

为农业建立地块不变量和权威土壤肥力数据。

## 2. 前置依赖

FIELD-001、CORE-002、CORE-003、SPAT-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.Agriculture。

允许创建/修改：实现 Plot Aggregate/Plot Registry/Soil Field schema/Agriculture command handlers。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.Agriculture/Plots/PlotAggregate.cs`
- `src/Gsr.Domains.Agriculture/Soil/SoilFertilityCommandHandler.cs`
- `src/Gsr.Domains.Agriculture/Snapshots/AgricultureSnapshotParticipant.cs`
- `tests/Gsr.Agriculture.UnitTests/Soil/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 Combat 修改 soil field；禁止把每个 Plot 单元格硬塞成 ECS Entity；禁止 Mod 直接改 field buffer。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

Plot 有 StableId、Owner/land state/Version/soil cell reference；Fertility 在 Field Store；AddSoilAmendmentCommand 校验量纲、ExpectedVersion、权限、幂等键、范围；跨 threshold 前后检测并发布 SoilFertilityChanged/ThresholdCrossed；批量目标采用 `IFieldStore.CommitAtomically`；多个地块跨 Chunk 的一个命令要么全量成功，要么全量不改并返回冲突/校验错误。若采用逐地块事务，必须为每个地块生成独立结果，不得声称跨地块原子。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 Agriculture + Field domain；05 CON-TX/DATA；R-009/R-027。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Plot retired/field chunk missing/version conflict/非法范围按 DomainRejected/Conflict；事件只有成功 field commit 后发布。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

肥力 delta；threshold crossing exactly once；重复 command idempotent；跨 chunk order；跨多个 Chunk 的 field commit 原子成功/失败；save/load; deleted plot.

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-DOMAIN-005；AC-007。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Plot aggregate/soil field definitions/command/event handlers/snapshot/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
