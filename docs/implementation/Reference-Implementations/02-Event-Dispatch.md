# 参考实现 02 · Event Queue / Bounded Causal Dispatch

## 1. 事件分发协议

Event 只在命令/事务成功提交后发布。Handler 的唯一输出是 `IntentBuffer`/typed command proposal；不能访问 CommitCoordinator。任何产生的新事件进入下一因果轮次，禁止 callback 中递归调用 Dispatcher。

## 2. 核心流程

```text
Prepare transaction
  └─ Validate EventType + payload schema + World/Tick
     └─ ReserveCapacity(eventCount, causalRound) from IEventPublicationPort
        └─ Queue lease reserves slots + deterministic Sequence values
Commit transaction
  └─ Publish exact event batch with the lease (capacity cannot fail)
Rollback transaction
  └─ Release lease; no event becomes visible

DispatchRound(tick, round)
  ├─ Dequeue up to MaxEvents ordered by EventOrderKey
  ├─ For each event: lookup subscriptions by EventTypeId
  ├─ Sort subscriber RuleInstanceIds ordinal/stable ID
  ├─ Invoke handler with immutable event + read-only query snapshot
  ├─ Collect typed commands to local buffers
  ├─ Freeze + Commit buffers
  └─ Committed follow-up events are eligible in round+1

round >= MaxRounds => reject/rollback current ActionBatch and isolate offender
```

## 3. Reference code: stable bounded queue

```csharp
using System;
using System.Collections.Generic;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;

namespace Gsr.Events.Runtime;

public sealed class BoundedEventQueue : IEventQueue, IEventPublicationPort
{
    private readonly int _capacity;
    private readonly StableId _systemSourceId;
    private readonly SortedSet<QueuedEvent> _events;
    private readonly HashSet<EventId> _pendingIds = new();
    private ulong _nextSequence;
    private int _reservedSlots;
    private readonly object _gate = new();

    public BoundedEventQueue(int capacity, StableId systemSourceId)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (systemSourceId.IsEmpty) throw new ArgumentException("System source ID must be non-empty.", nameof(systemSourceId));
        _capacity = capacity;
        _systemSourceId = systemSourceId;
        _events = new SortedSet<QueuedEvent>(new QueuedEventComparer(_systemSourceId));
    }

    public int Count
    {
        get { lock (_gate) return _events.Count; }
    }

    // Called only by the single logical CommitCoordinator, in deterministic commit order.
    public Result<IEventCapacityReservation> ReserveCapacity(int eventCount, ushort causalRound)
    {
        if (eventCount < 0)
            return Result<IEventCapacityReservation>.Failure(new GsrError(ErrorCode.InvalidArgument, "Event count cannot be negative."));
        lock (_gate)
        {
            if ((long)_events.Count + _reservedSlots + eventCount > _capacity)
                return Result<IEventCapacityReservation>.Failure(new GsrError(ErrorCode.QueueCapacityExceeded,
                    "Gameplay event queue hard capacity reached."));
            if (_nextSequence + (ulong)eventCount > (ulong)uint.MaxValue + 1UL)
                return Result<IEventCapacityReservation>.Failure(new GsrError(ErrorCode.BudgetExceeded,
                    "Event sequence exhausted for the current queue epoch."));

            var sequences = new uint[eventCount];
            for (int i = 0; i < eventCount; i++) sequences[i] = checked((uint)_nextSequence++);
            _reservedSlots += eventCount;
            return Result<IEventCapacityReservation>.Success(new QueueReservation(this, sequences, causalRound));
        }
    }

    private Result<Unit> Publish(QueueReservation lease, IReadOnlyList<EventEnvelope> envelopes)
    {
        lock (_gate)
        {
            if (!lease.IsActive || !ReferenceEquals(lease.Owner, this))
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidState, "Event capacity lease is not active."));
            if (envelopes.Count != lease.ReservedSequences.Count)
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Published event count differs from reserved count."));

            var batchIds = new HashSet<EventId>();
            var batch = new List<QueuedEvent>(envelopes.Count);
            foreach (var envelope in envelopes)
            {
                if (_pendingIds.Contains(envelope.Id) || !batchIds.Add(envelope.Id))
                    return Result<Unit>.Failure(new GsrError(ErrorCode.DuplicateIdentity, "Duplicate EventId in pending queue or batch."));
                uint sequence = lease.ReservedSequences[batch.Count];
                var withSequence = envelope with { Sequence = sequence };
                batch.Add(new QueuedEvent(withSequence, lease.CausalRound, EventClassOrder: 0, Priority: 0, QueueSequence: sequence));
            }

            // Validate all order keys before mutating the live SortedSet.
            var batchSet = new SortedSet<QueuedEvent>(_events.Comparer);
            foreach (var item in batch)
            {
                if (_events.Contains(item) || !batchSet.Add(item))
                    return Result<Unit>.Failure(new GsrError(ErrorCode.CoreInvariantViolation, "Event order key collision."));
            }
            foreach (var item in batch)
            {
                _events.Add(item);
                _pendingIds.Add(item.Envelope.Id);
            }
            _reservedSlots -= lease.ReservedSequences.Count;
            lease.MarkCompleted();
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private Result<Unit> Release(QueueReservation lease)
    {
        lock (_gate)
        {
            if (!lease.IsActive) return Result<Unit>.Success(Unit.Value);
            if (!ReferenceEquals(lease.Owner, this))
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Event capacity lease belongs to another queue."));
            _reservedSlots -= lease.ReservedSequences.Count;
            lease.MarkCompleted();
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public IReadOnlyList<EventEnvelope> DequeueBatch(int maxCount, ushort causalRound)
    {
        if (maxCount <= 0) return Array.Empty<EventEnvelope>();
        lock (_gate)
        {
            var result = new List<EventEnvelope>(Math.Min(maxCount, _events.Count));
            while (result.Count < maxCount && _events.Count > 0)
            {
                var first = _events.Min!;
                if (first.CausalRound > causalRound) break; // future round waits until prior round is closed
                _events.Remove(first);
                _pendingIds.Remove(first.Envelope.Id);
                result.Add(first.Envelope);
            }
            return result;
        }
    }

    private sealed record QueuedEvent(EventEnvelope Envelope, ushort CausalRound,
        int EventClassOrder, int Priority, uint QueueSequence);

    private sealed class QueueReservation : IEventCapacityReservation
    {
        private bool _active = true;
        public BoundedEventQueue Owner { get; }
        public ushort CausalRound { get; }
        public IReadOnlyList<uint> ReservedSequences { get; }
        public bool IsActive => _active;
        public QueueReservation(BoundedEventQueue owner, IReadOnlyList<uint> sequences, ushort causalRound)
        { Owner = owner; ReservedSequences = sequences; CausalRound = causalRound; }
        public Result<Unit> Publish(IReadOnlyList<EventEnvelope> events) => Owner.Publish(this, events);
        public Result<Unit> Release() => Owner.Release(this);
        public void MarkCompleted() => _active = false;
        public void Dispose() { _ = Release(); }
    }

    private sealed class QueuedEventComparer : IComparer<QueuedEvent>
    {
        private readonly StableId _systemSourceId;
        public QueuedEventComparer(StableId systemSourceId) => _systemSourceId = systemSourceId;
        public int Compare(QueuedEvent? x, QueuedEvent? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            int c = x.Envelope.SimulationTick.CompareTo(y.Envelope.SimulationTick);
            if (c != 0) return c;
            c = x.CausalRound.CompareTo(y.CausalRound);
            if (c != 0) return c;
            c = x.EventClassOrder.CompareTo(y.EventClassOrder);
            if (c != 0) return c;
            c = y.Priority.CompareTo(x.Priority); // higher priority first
            if (c != 0) return c;
            c = x.Envelope.CausalDepth.CompareTo(y.Envelope.CausalDepth);
            if (c != 0) return c;
            StableId xs = x.Envelope.Source?.Id ?? _systemSourceId;
            StableId ys = y.Envelope.Source?.Id ?? _systemSourceId;
            c = xs.High.CompareTo(ys.High);
            if (c != 0) return c;
            c = xs.Low.CompareTo(ys.Low);
            if (c != 0) return c;
            c = x.QueueSequence.CompareTo(y.QueueSequence);
            if (c != 0) return c;
            c = x.Envelope.Id.Value.High.CompareTo(y.Envelope.Id.Value.High);
            return c != 0 ? c : x.Envelope.Id.Value.Low.CompareTo(y.Envelope.Id.Value.Low);
        }
    }
}
```

此代码表示队列在获得容量 lease 后的内部入队路径，不是对外 Enqueue API，也不是性能最终实现。容量 lease 由 Prepare 阶段申请并持有到 Publish/Release；实际实现需要原子地验证整个 event batch 后再插入，不能逐个插入后中途失败。示例集合只对 Pending 队列去重，并在出队时释放内存；生产实现须另以持久化 Consumer Inbox/高水位或命令 IdempotencyKey 防止已处理事实的重复副作用，不能无限保留所有历史 EventId。若队列用 Heap/ArrayRing 替代，必须保持相同 OrderKey 语义、去重和硬容量行为。实际 `EventId` 类型需固定 `.Value` 访问契约。

## 4. 关键边界

- EventId/Sequence 分配必须由单逻辑队列写者执行。
- `HashSet` 只做 membership，不能用于输出顺序。
- `Source=null` 时使用队列构造时注入的非空 System StableId，而不是默认 ID 与其他事件混淆。
- 若需要跨轮次的 DueTick，排序键应先 DueTick 再 EventClassOrder；不能将已到期未来 Event 插到过去。
- 超限的业务事件不能被静默丢弃；相关事务须在 enqueue 前预留容量或 enqueue 失败时回滚。
- 诊断/遥测可以采样，但 Gameplay Event 与 EventOutbox 必须有可靠保存协议。

## 5. 测试

固定排序向量、重复 EventId、容量边界、批量 Dequeue、同源同 tick tie-break、并行 Handler 输出归并、causal round 0..7/8 过限和 Snapshot 恢复未消费队列。
