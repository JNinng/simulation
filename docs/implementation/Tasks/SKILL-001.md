# SKILL-001 · 实现 Skill Cast 状态机和资源消耗

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

把主动技能施放保留为领域流程并确保消耗与状态同步。

## 2. 前置依赖

COMBAT-001、EFFECT-001、ECON-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.Skills。

允许创建/修改：实现 SkillDefinition/CastInstance/ISkillCastService/transition handlers。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.Skills/SkillDefinition.cs`
- `src/Gsr.Domains.Skills/CastInstance.cs`
- `src/Gsr.Domains.Skills/SkillCastStateMachine.cs`
- `tests/Gsr.Skills.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止所有技能都用通用 Rule 执行；禁止未经 Reservation 提前消耗；禁止修改 Combat DamageStage 顺序。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

Requested→Validating→Windup/Channeling→Released→Recovery→Completed；可转 Interrupted/Cancelled/Failed；Target Snapshot policy；资源预留/提交/释放；Timer drives completion；每次状态转移在事务提交后产生事件；StatePayload 版本化。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 §10.2；05 CON-LIFE/TX；R-027。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

Cancel/Interrupt 阶段不同策略；Owner destroyed；资源不足；timer 过期；重复 Release 不重复消耗。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

全部合法/非法状态转移；资源扣除原子；打断时释放预留；save/load mid-windup continuation；重复命令。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-007。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Skill contracts/state machine/Timer handlers/Snapshot DTO/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
