# PERSIST-003 · 实现 Staging World 两阶段恢复

**任务状态**：未开始 / 执行中 / 待审核 / 已验收（由项目看板维护）。

## 1. 任务目的

保证存档加载失败不会污染当前 World。

## 2. 前置依赖

PERSIST-002、CORE-002、STORE-001、TIME-002、CORE-005。

依赖未全部验收前不得开始实现；可做阅读和设计核对，但不提交代码。

## 3. 允许修改范围

Gsr.Persistence.Json、Gsr.Runtime。

允许创建/修改：实现 IWorldRestorer/StagingWorldRestoreCoordinator/identity resolution phases/index rebuild hooks。

**首版文件路径白名单（相对仓库根目录）**：

- `src/Gsr.Persistence.Json/WorldRestorer.cs`
- `src/Gsr.Persistence.Json/StagingWorldRestoreCoordinator.cs`
- `src/Gsr.Persistence.Json/RestorePhase.cs`
- `tests/Gsr.Persistence.UnitTests/Restore/*Tests.cs`

白名单之外的任何文件（包括公共接口、项目引用和共享配置）均不得顺手修改。确需扩展时先提交范围变更请求。

## 4. 禁止修改范围

禁止就地修改 Active World；禁止在 Phase A 激活 processors/timers/events；禁止 Restore 失败后留下半活 World。

除白名单之外的文件不得修改。需要扩大范围时先提交范围变更请求。

## 5. 实现要求

验证 header/content/hash；先迁移 bytes；创建 Staging World；Phase A 主记录/目录；Phase B references/index/timers/events/RNG/workflow；重建 RuntimeHandles/SchedulePlan；invariants；仅成功后 Host atomic swap；失败 dispose staging。

## 6. 接口与契约约束

必须遵守 `05-Core-Contracts.md`、`06-Core-Interfaces.md` 和相关 `Interfaces/` 文件；具体上下文：05 CON-PERSIST/ID；09 §4；Reference-Implementations/05；R-032。
不得重新设计已有类型；不得使用 object/dynamic 规避类型定义。

## 7. 异常和失败处理

缺 required ref/Definition/Kind/Schema 或 Migration 时不激活；允许丢失引用按 MissingReferencePolicy；Core invariant failure 保留诊断。

所有失败必须可诊断，不能 catch-and-ignore；业务拒绝使用 Result/DomainError；核心不变量损坏按 CON-ERR 处理。

## 8. 测试要求

Phase A/B failure injection；目标旧 World 不变；restore continuation determinism；orphan timers/resources。

测试必须自动化，不接受仅手工点验。测试命名遵循 `Method_State_Expected`。

## 9. 验收条件

AC-005；TEST-PERSIST-001；接口 PERSIST-002。

另需满足任务通用完成门：构建通过、相关测试通过、格式无差异、无未经批准公共 API 变化。

## 10. 交付内容

Restorer、staging World factory、two phase tests。

## 11. 编码模型执行上下文

先读：`00-README.md`、`05-Core-Contracts.md`、`06-Core-Interfaces.md`、本任务引用的根文档/接口文档/参考实现。再读所有前置任务的交付说明和相关源文件。执行规范见 `14-AI-Coding-Protocol.md`。

**完成报告**必须包含文件变更清单、实际执行的命令/退出码、测试结果、未解决问题和是否超出白名单。未运行的测试标注 `NOT RUN`；禁止声称完成未执行的验证。
