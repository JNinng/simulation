# INTEG-001 · 完成火焰伤害→肥力→下一季作物品质 E2E

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

用现有事件、规则、空间、农业事务和日历验证跨领域组合能力。

## 2. 前置依赖

COMBAT-001、AGRI-002、RULE-005、CAL-001、MOD-003。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Integrations.CombatAgriculture、samples/Gsr.Sample.FireToFertility。

允许创建/修改：实现 integration Action Provider、SeasonStarted→ProcessCropSeasonCommand Adapter、Rule Content/Sample Scenario/End-to-End tests。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Integrations.CombatAgriculture/FireToFertilityActionProvider.cs`
- `src/Gsr.Integrations.CombatAgriculture/SeasonStartedAgricultureHandler.cs`
- `samples/Gsr.Sample.FireToFertility/Scenario.cs`
- `samples/Gsr.Sample.FireToFertility/fire-to-fertility.json`
- `tests/Gsr.IntegrationTests/FireToFertility/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止修改 Core/Combat/Agriculture API 增加案例专用方法；禁止事件 handler 直接改 field；禁止每 Tick 全图扫描。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

DamageResolved 提供 damage type/amount/source/anchor；Rule Trigger/Condition 判断 fire；Spatial Resolver 选择 bounded plots；Action 生成 AddSoilAmendmentCommand；Agriculture transaction 写 field/aggregate 并检测 threshold；Calendar 发布 SeasonStarted；Integration Adapter 转为 ProcessCropSeasonCommand；Agriculture Crop QualityCalculator 处理下一季；Mod L1 定义规则；所有关联状态 Snapshot。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：01 §5；05 CON-MSG/TX/PERSIST；原稿执行摘要跨域场景。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

目标/地块消失按 policy；资源/版本冲突不产生错误事件；规则 budget/capacity rollback；重复 damage/event/season 不重复肥力或品质处理。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

E2E-FIRE-001；相同初始快照重复结果相同；save-load 跨季续跑相同；改变 Mod/Rule 配置能改变结果而不改 Core。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-009；AC-010 的 BENCH-E2E-001。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Integration Provider/Mod fixture/sample/trace/test snapshot。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
