# AGRI-002 · 实现 Crop Growth 与季节品质计算

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

依据作物 Definition、土壤肥力和已提交的 ProcessCropSeasonCommand 推进作物阶段；保持 Agriculture 与 CalendarWeather 程序集解耦。

## 2. 前置依赖

AGRI-001、ATTR-001、CORE-005。本任务不得引用 CalendarWeather 程序集。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.Agriculture。

允许创建/修改：实现 CropDefinition/CropInstance/GrowthProcessor/QualityCalculator/season transition。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.Agriculture/Crops/CropDefinition.cs`
- `src/Gsr.Domains.Agriculture/Crops/CropGrowthProcessor.cs`
- `src/Gsr.Domains.Agriculture/Crops/CropQualityCalculator.cs`
- `tests/Gsr.Agriculture.UnitTests/Crops/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止依赖墙钟；禁止在 Rule Runtime 硬编码作物方程；禁止重复处理同一季节。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

作物 Definition 版本化；保存阶段/播种tick/CalendarKey/已处理 SeasonKey + SeasonOrdinal/品质/RNG stream/state schema；ProcessCropSeasonCommand 只处理受影响 crop scope；QualityCalculator 纯函数输入为定义+权威状态+固定 RNG/算法版本；结果范围、精度和来源可解释。Calendar 聚合事件到农业命令的桥接由独立 INTEG-001 负责；本任务不得创建或引用该 Adapter。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿农业/季节机制；05 CON-RNG/PERSIST；R-032。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

缺定义/地块丢失/季节事件重复/非法品质结果有明确 reject/fault policy；同季重复 event 幂等。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

相同状态质量相同；肥力 threshold 改变下一季结果；同季双事件只执行一次；save/load continuation；边界品质。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-007/009；E2E-FIRE-001 的农业端。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Crop definition/instance/processor/calculator/snapshot/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
