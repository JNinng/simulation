# 参考实现 04 · Inventory Reservation / Commit / Release

此实现体现 Aggregate 内事务语义；真实领域状态由 Inventory Aggregate 私有拥有。所有方法只在 CommitCoordinator 授权的提交线程执行。

## 1. 状态模型

```csharp
public enum ReservationState : byte { Reserved = 1, Committed = 2, Released = 3, Expired = 4 }
public sealed record ItemStackKey(DefinitionRef ItemDefinition, string QualityKey);
public sealed record ItemReservation(ReservationToken Token, ItemStackKey Item,
    Fixed64 Quantity, long OwnerVersion, long ExpiryTick,
    IdempotencyKey IdempotencyKey, ReservationState State);
public enum InventoryLedgerOperation : byte { ReservationCreated = 1, ReservationCommitted = 2, ReservationReleased = 3, ReservationExpired = 4 }
public sealed record LedgerEntry(long Sequence, InventoryLedgerOperation Operation,
    ItemStackKey Item, Fixed64 Quantity, IdempotencyKey IdempotencyKey,
    long Tick, ObjectRef Source);
public sealed record InventoryState(ObjectRef Id, long Version,
    Fixed64 Capacity, IReadOnlyDictionary<ItemStackKey, Fixed64> OnHand,
    IReadOnlyDictionary<ItemStackKey, Fixed64> Reserved,
    IReadOnlyDictionary<ReservationToken, ItemReservation> Reservations,
    long LedgerSequence, IReadOnlyList<LedgerEntry> Ledger);
```

- Available(item) = OnHand(item) - Reserved(item)。
- 容量检查使用全部 Item 的总量，Reserved 已占用容量；一个资源在 Reserve 后不能再被另一笔交易预留。
- 每次成功变更 Version++；`ExpectedVersion` 不匹配时返回 Conflict。
- 每个 IdempotencyKey 唯一；相同请求再次到达，返回原结果，不再次扣减/写账。

## 2. 操作步骤

### Reserve

1. 查 `IdempotencyKey`；存在则返回原 ReservationToken/原结果。
2. 校验 item Definition 存在、Quantity > 0、aggregate active、ExpectedVersion 相符。
3. 校验 Available >= Quantity，且 OnHand+Reserved+Quantity 不超 Capacity。
4. 创建 Reservation Token（确定性由 CommandId/IdempotencyKey 派生）；Reserved += Quantity；写 Ledger `InventoryLedgerOperation.ReservationCreated`；Version++。
5. 返回 token 和新版本。注意 OnHand 不变。

### CommitReservation

1. 查幂等账；重复 commit 返回成功原结果。
2. 验证 token 属于该 Inventory、状态 Reserved、Tick <= ExpiryTick、token.OwnerVersion/预留条目有效。
3. `OnHand -= Quantity`、`Reserved -= Quantity`，Reservation=Committed；写 Ledger `InventoryLedgerOperation.ReservationCommitted`；Version++。
4. 在相同 Domain Transaction 中登记 `InventoryChanged` 事件，事务提交后才发布。

### Release/Expire

Reserved += 0；`Reserved -= Quantity`，OnHand 不变；状态变 Released/Expired，写对应的 `InventoryLedgerOperation.ReservationReleased/ReservationExpired`。重复调用幂等。

## 3. 失败/边界

- 资源不足：DomainRejected，不创建 Reservation，不写 Ledger。
- 过期：`ReservationExpired`，不扣 OnHand；Release 只做一次。
- 版本冲突：ConcurrencyConflict，调用方重新读取/决定重试；不可覆盖。
- Commit 中途失败：使用事务 Undo 逆序恢复 `OnHand/Reserved/State/LedgerSequence/Ledger`，或者在 prepare 时先构建 immutable next state 然后原子替换；不要逐字段对外暴露部分状态。
- Ledger 必须可重放审计但不能通过 replay 重复 commit；Sequence 严格单调。
- 资源单位不匹配/负数/溢出都拒绝；不允许 clamp 掩盖经济错误。

## 4. 伪代码（规范性）

```text
Reserve(request):
  existing = idempotencyIndex.Find(request.key)
  if existing: return existing.result
  require aggregate.State == Active
  require request.quantity > 0
  require request.expectedVersion == aggregate.Version
  require Available(request.item) >= request.quantity
  require TotalOnHandAndReserved + request.quantity <= Capacity
  token = DeriveToken(request.CommandId, request.key)
  next = CopyOnWrite(aggregate.State)
  next.Reserved[item] += quantity
  next.Reservations[token] = Reserved(...)
  next.Ledger.Append(ReservationCreated)
  next.Version++
  AtomicReplace(next)

Commit(token, key):
  existing = idempotencyIndex.Find(key); if existing return existing
  reservation = Require(token, Reserved, not expired)
  next = CopyOnWrite(current)
  next.OnHand[item] -= quantity
  next.Reserved[item] -= quantity
  next.Reservations[token].State = Committed
  next.Ledger.Append(ReservationCommitted)
  next.Version++
  AtomicReplace(next)
  Publish InventoryChanged only after replacement is accepted
```

## 5. 跨 Aggregate Saga

例如市场交易：BuyerWallet Reserve → SellerInventory Reserve → Delivery Workflow Prepare → BuyerWallet Commit + SellerInventory Commit（同一协调器短事务时可原子）→ Outbox TradeCompleted。若任一前置步骤失败，按 Saga 状态执行明确 Release/Compensation。若已经向外部服务产生不可逆副作用，补偿以账本反向条目表示，不恢复历史内存快照。

## 6. 测试

超卖双并发、幂等重复请求、ExpectedVersion 过期、Reservation 到期、重复 Release、重复 Commit、容量边界、扣减失败回滚、Ledger sequence 无重复、保存/恢复未完成 Reservation 后可正确 Commit/Release。
