# ATTR-002 · 实现 Modifier Store、属性计算与 Explain

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

按固定六阶段计算属性，并维护增量 Dirty。

## 2. 前置依赖

ATTR-001、CORE-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Attributes。

允许创建/修改：实现 ModifierRecord/Store/Calculator/DependencyGraph/Dirty propagation/Explain DTO。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Attributes/ModifierRecord.cs`
- `src/Gsr.Attributes/ModifierStore.cs`
- `src/Gsr.Attributes/AttributeCalculator.cs`
- `src/Gsr.Attributes/AttributeExplanation.cs`
- `tests/Gsr.Attributes.UnitTests/Calculation/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止 Effect 直接缓存最终属性值；禁止加载顺序参与结果；禁止修改 Attr Definition schema。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

执行 Base+PermanentAdd→FlatAdd→AdditivePercent by Group→Multiplicative stable order→WinningOverride→Clamp；支持已批准 stacking policy；Override priority+StableId；min>max reject incoming contribution；Version/Dirty propagation；Explain 记录各阶段贡献。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：07 §5；08 cache；Interfaces/API-RULES-ATTRIBUTES；R-020/021。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

重复 ModifierId/移除不存在按幂等策略；冲突仲裁可解释；计算异常不缓存错误结果。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

加载顺序置换结果相同；Modifier 增删只 dirty 下游；循环依赖拒绝；Override/Clamp/Explain golden。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-ATTR-002；TEST-ATTR-001；AC-004。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Modifier Store/Calculator/Explain/dirty tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
