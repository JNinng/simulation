# ATTR-001 · 实现 Attribute Schema 与数值类型

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

固定属性定义、单位、定点运算和 schema 验证。

## 2. 前置依赖

CORE-001。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

`Gsr.Attributes`。`Fixed64` 的源文件属于 `Gsr.Abstractions`，本任务只在其专属白名单文件 `src/Gsr.Abstractions/Numerics/Fixed64.cs` 内实现数值类型；不得修改 Abstractions 的其他类型或项目引用。

允许创建/修改：创建 AttributeId/Key/AttributeDefinition/StackingGroupDefinition/Attribute registry；Fixed64 使用 Gsr.Abstractions.Numerics。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Abstractions/Numerics/Fixed64.cs`

- `src/Gsr.Attributes/AttributeDefinition.cs`
- `src/Gsr.Attributes/AttributeRegistry.cs`
- `src/Gsr.Attributes/AttributeDependencyGraph.cs`
- `tests/Gsr.Attributes.UnitTests/Definitions/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止用 double/decimal 替代权威 Fixed64；禁止把任意领域字段都转成 Attribute；禁止隐式单位换算。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

实现 Q32.32 原始整数、checked add/mul/div、明确舍入模式、比较/Clamp；Attribute 定义单位/范围/默认值/依赖项/叠加组/计算策略；依赖图注册期检查环。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-DATA；ADR-008；Interfaces/API-RULES-ATTRIBUTES；R-020。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

非法单位、NaN 不存在、除零、溢出、min>max、未知依赖均拒绝；仅诊断性 double 转换不得反向写权威状态。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

Fixed64 golden vectors；边界溢出/舍入；依赖 DAG 环；Schema duplicate；单位不一致。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-ATTR-001；ADR-008 原型性能/精度报告；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Fixed64、Attribute Definition/Registry、tests 和 numeric report。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
