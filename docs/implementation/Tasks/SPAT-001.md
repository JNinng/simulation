# SPAT-001 · 实现 Spatial Frame 与 Grid Query Provider

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

提供坐标系明确、可替换的只读空间候选查询。

## 2. 前置依赖

CORE-002。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Spatial.Abstractions、Gsr.Spatial.Grid。

允许创建/修改：实现 SpatialFrame/Anchor/Query/ISpatialQueryService 和首版 Grid provider。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Spatial.Abstractions/SpatialFrame.cs`
- `src/Gsr.Spatial.Abstractions/ISpatialQuery.cs`
- `src/Gsr.Spatial.Grid/GridSpatialIndex.cs`
- `tests/Gsr.Spatial.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止依赖 Unity/Unreal Vector 类型；禁止跨 Frame 直接比较；禁止在空间 query 里执行碰撞/LOS/导航。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

声明 dimension/unit/axis/quantization；半径查询稳定输出 `(DistanceSquaredQuantized, StableId)`；验证 World/Kind/Anchor frame；limit 与 missing policy；索引重建而不持久化 Runtime pointers。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 Spatial 章节；05 CON-ID/ORDER；ADR-017；R-009。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

无 Frame/不兼容单位/负 Radius/非法 MaxResults 返回 typed error；精度溢出 reject。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

2D/3D、边界距离、并列距离 StableId tie-break、跨 frame、索引更新/restore。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-SPAT-001；AC-006。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Spatial contract、Grid provider、tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
