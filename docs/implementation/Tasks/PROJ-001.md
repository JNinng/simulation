# PROJ-001 · 实现 Projectile Registry 与批量更新

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

把投射物逻辑生命周期与高频运动存储解耦。

## 2. 前置依赖

STORE-001、SPAT-001、COMBAT-001、TIME-002、CORE-005。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Domains.Projectiles。

允许创建/修改：实现 ProjectileDefinition/Instance/Registry/processor/SoA adapter/Snapshot participant。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Domains.Projectiles/ProjectileDefinition.cs`
- `src/Gsr.Domains.Projectiles/ProjectileInstance.cs`
- `src/Gsr.Domains.Projectiles/ProjectileProcessor.cs`
- `tests/Gsr.Projectiles.UnitTests/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止只存 Position component 而丢失逻辑状态；禁止持久化碰撞代理句柄；禁止 Projectile 自行修改 Health。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

支持直线/抛物线/追踪模型扩展口；字段位置/速度/年龄/目标/剩余寿命/Owner/Definition/随机流；批量 Processor 输出 Intent；Spatial 提供候选；命中后发 Combat Intent；加载先恢复逻辑状态再重建索引/碰撞代理。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：原稿 §10.3；05 CON-PERSIST/RNG；R-032。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

目标失效按 definition policy 继续/销毁/重选；寿命到期清理幂等；重复命中目标受 hit set 上限约束。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

save/load in flight trajectory continuation；目标销毁；穿透命中集合；RNG continuation；高数量批处理。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

API-DOMAIN-003；AC-007。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Projectile DTO/registry/processor/spatial adapter/snapshot/tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
