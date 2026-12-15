# 参考实现 01 · Tick Runner 与 Coordinator 主流程

对应：API-CORE-003、API-SCHED-001/002/003、API-TIME-001/002、API-EVT-001。以下是接近可编译的协调器骨架；具体服务构造通过 World Composition Root 注入。

## 类型

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Messages;
using Gsr.Time.Contracts;
using Gsr.Scheduling.Contracts;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Worlds;

namespace Gsr.Runtime.Execution;

public sealed record TickInput(long TargetTick, IReadOnlyList<ICommand> Commands,
    IReadOnlyList<CommandResult> RejectedCommands, long InputWatermark);

public interface IInputIngress
{
    // Returns immutable commands in deterministic source-sequence order. It validates envelope WorldId,
    // TargetTick, schema, permission and ingress watermark before the runner sees the batch.
    TickInput Freeze(long targetTick);
}
public interface ITickSnapshotFactory
{
    TickReadSnapshot Create(long tick);
}
public interface ITimerDelivery
{
    Result<int> DeliverDue(long tick, int maxTimers);
}
public interface ILifecycleMaintenance
{
    Result<Unit> Run(long tick);
}
public interface ITickCompletion
{
    // Advances the World authoritative CompletedTick exactly once after invariant validation.
    Result<Unit> MarkCompleted(long tick);
}
public interface IWorldInvariantValidator
{
    Result<Unit> Validate(long tick);
}
public interface ISnapshotBarrier
{
    Result<long> Publish(long completedTick);
}
public interface IProcessorScheduler
{
    SchedulePlan ActivePlan { get; }
    void ExecutePhase(ProcessorPhase phase, in ProcessorContext context,
        IList<IntentBuffer> outputs);
}
public sealed record CausalLoopResult(bool WorldFatalFailure, GsrError? FatalError,
    IReadOnlyList<CommandResult> CommandResults, IReadOnlyList<GsrError> NonFatalDiagnostics,
    int EventsDispatched, int CommandsCommitted);

public interface ICausalEventLoop
{
    CausalLoopResult Run(long tick, ushort maxRounds, int maxEvents, int maxCommands);
}

public sealed class SimulationRunner
{
    private readonly WorldId _worldId;
    private readonly IInputIngress _ingress;
    private readonly ITimeService _time;
    private readonly ITimerDelivery _timers;
    private readonly ITickSnapshotFactory _snapshots;
    private readonly IProcessorScheduler _scheduler;
    private readonly ICommitCoordinator _commits;
    private readonly ICausalEventLoop _causal;
    private readonly ILifecycleMaintenance _lifecycle;
    private readonly ITickCompletion _completion;
    private readonly IWorldInvariantValidator _invariants;
    private readonly ISnapshotBarrier _snapshotBarrier;
    private readonly int _maxEventsPerTick;
    private readonly int _maxCommandsPerTick;
    private readonly ushort _maxCausalRounds;
    private TickPhase _phase = TickPhase.Idle;
    private int _isRunning;

    public SimulationRunner(
        WorldId worldId, IInputIngress ingress, ITimeService time, ITimerDelivery timers,
        ITickSnapshotFactory snapshots, IProcessorScheduler scheduler,
        ICommitCoordinator commits, ICausalEventLoop causal,
        ILifecycleMaintenance lifecycle, ITickCompletion completion, IWorldInvariantValidator invariants,
        ISnapshotBarrier snapshotBarrier, int maxEventsPerTick,
        int maxCommandsPerTick, ushort maxCausalRounds)
    {
        if (maxCausalRounds is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(maxCausalRounds));
        if (maxEventsPerTick <= 0) throw new ArgumentOutOfRangeException(nameof(maxEventsPerTick));
        if (maxCommandsPerTick <= 0) throw new ArgumentOutOfRangeException(nameof(maxCommandsPerTick));
        _worldId = worldId; _ingress = ingress; _time = time; _timers = timers; _snapshots = snapshots;
        _scheduler = scheduler; _commits = commits; _causal = causal;
        _lifecycle = lifecycle; _completion = completion; _invariants = invariants; _snapshotBarrier = snapshotBarrier;
        _maxEventsPerTick = maxEventsPerTick; _maxCommandsPerTick = maxCommandsPerTick;
        _maxCausalRounds = maxCausalRounds;
    }

    public TickResult AdvanceOneTick(long completedTick)
    {
        long attemptedTick = completedTick == long.MaxValue ? long.MaxValue : completedTick + 1;
        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
            return new TickResult(_worldId, attemptedTick, completedTick, TickStatus.Rejected,
                _phase, Array.Empty<CommandResult>(),
                new[] { new GsrError(ErrorCode.InvalidState, "World is already executing a Tick.") });
        var commandResults = new List<CommandResult>();
        var errors = new List<GsrError>();
        try
        {
            long targetTick = checked(completedTick + 1);
            _phase = TickPhase.InputFreeze;
            TickInput input = _ingress.Freeze(targetTick);
            if (input.TargetTick != targetTick)
                return Failure(completedTick, new GsrError(ErrorCode.CoreInvariantViolation, "Ingress target tick mismatch."), commandResults);
            commandResults.AddRange(input.RejectedCommands);

            _phase = TickPhase.TimeAdvance;
            var timeResult = _time.AdvanceTo(new SimulationTick(targetTick));
            if (!timeResult.IsSuccess) return Failure(completedTick, timeResult.Error, commandResults);

            _phase = TickPhase.TimerDelivery;
            var timerResult = _timers.DeliverDue(targetTick, _maxEventsPerTick);
            if (!timerResult.IsSuccess) return Failure(completedTick, timerResult.Error, commandResults);

            // InputIngress freezes and prevalidates transport/World/Tick/permission metadata; rejected ingress commands are returned as CommandResult values in RejectedCommands, never silently dropped.
            // The typed commands are committed in the same deterministic Commit phase as system intents.
            var buffers = new List<IntentBuffer>();
            var inputBuffer = new IntentBuffer("host.input", 0);
            foreach (ICommand command in input.Commands)
            {
                var add = inputBuffer.Add(command);
                if (!add.IsSuccess) return Failure(completedTick, add.Error, commandResults);
            }
            if (inputBuffer.Count > 0) buffers.Add(inputBuffer);

            var readSnapshot = _snapshots.Create(targetTick);
            var processorContext = new ProcessorContext(readSnapshot, new SimulationTick(targetTick), input.Commands);

            _phase = TickPhase.DomainPreUpdate;
            _scheduler.ExecutePhase(ProcessorPhase.DomainPreUpdate, processorContext, buffers);
            _phase = TickPhase.DomainResolve;
            _scheduler.ExecutePhase(ProcessorPhase.DomainResolve, processorContext, buffers);

            _phase = TickPhase.Commit;
            int pendingCommandCount = buffers.Sum(buffer => buffer.Count);
            if (pendingCommandCount > _maxCommandsPerTick)
                return Failure(completedTick, ErrorCode.BudgetExceeded, "Command budget exceeded before commit.", commandResults);
            var firstCommit = _commits.Commit(targetTick, buffers);
            commandResults.AddRange(firstCommit.Results);

            _phase = TickPhase.CausalRounds;
            var causalResult = _causal.Run(targetTick, _maxCausalRounds,
                _maxEventsPerTick, _maxCommandsPerTick - firstCommit.AcceptedCount);
            commandResults.AddRange(causalResult.CommandResults);
            errors.AddRange(causalResult.NonFatalDiagnostics); // Mod/Rule ActionBatch faults are isolated and do not fault World.
            if (causalResult.WorldFatalFailure)
                return Failure(completedTick, causalResult.FatalError ?? new GsrError(ErrorCode.InternalError, "Causal loop failed without a fatal error."), commandResults);

            _phase = TickPhase.LifecycleMaintenance;
            var maintenance = _lifecycle.Run(targetTick);
            if (!maintenance.IsSuccess) return Failure(completedTick, maintenance.Error, commandResults);

            _phase = TickPhase.InvariantCheck;
            var invariant = _invariants.Validate(targetTick);
            if (!invariant.IsSuccess) return Failure(completedTick, invariant.Error, commandResults);

            _phase = TickPhase.TickComplete;
            var completion = _completion.MarkCompleted(targetTick);
            if (!completion.IsSuccess) return Failure(completedTick, completion.Error, commandResults);

            _phase = TickPhase.SnapshotBarrier;
            var generation = _snapshotBarrier.Publish(targetTick);
            if (!generation.IsSuccess) errors.Add(generation.Error); // 快照失败不改变已完成 Tick

            _phase = TickPhase.Idle;
            return new TickResult(_worldId, targetTick, targetTick, TickStatus.Completed,
                TickPhase.SnapshotBarrier, commandResults, errors);
        }
        catch (OverflowException ex)
        {
            _phase = TickPhase.Faulted;
            errors.Add(new GsrError(ErrorCode.CoreInvariantViolation, "Simulation Tick counter overflow.", ex.Message));
            return new TickResult(_worldId, attemptedTick, completedTick, TickStatus.Faulted, _phase,
                commandResults, errors);
        }
        catch (Exception ex)
        {
            _phase = TickPhase.Faulted;
            errors.Add(new GsrError(ErrorCode.CoreInvariantViolation,
                "Unexpected exception in Tick runner.", ex.ToString()));
            return new TickResult(_worldId, attemptedTick, completedTick, TickStatus.Faulted,
                _phase, commandResults, errors);
        }
        finally { Volatile.Write(ref _isRunning, 0); }
    }

    private TickResult Failure(long completedTick, ErrorCode code, string message,
        IReadOnlyList<CommandResult>? priorResults = null)
        => Failure(completedTick, new GsrError(code, message), priorResults);
    private TickResult Failure(long completedTick, GsrError error,
        IReadOnlyList<CommandResult>? priorResults = null)
    {
        _phase = TickPhase.Faulted;
        long attemptedTick = completedTick == long.MaxValue ? long.MaxValue : completedTick + 1;
        return new TickResult(_worldId, attemptedTick, completedTick,
            TickStatus.Faulted, _phase, priorResults ?? Array.Empty<CommandResult>(), new[] { error });
    }
}
```

> 工程注意：`IInputIngress.Freeze` 必须返回按外部 Issuer/Sequence/CommandId 固定排序的类型化命令；Runner 将其放入 `host.input` IntentBuffer，并把只读输入批次提供给 ProcessorContext，所有输入和系统命令在统一 Commit 屏障校验/提交。`ISnapshotBarrier.Publish` 失败属于可恢复的 Snapshot IO 错误，Tick 仍可完成；但 SnapshotBarrier 的一致 generation 必须已冻结。上面骨架中 `_time.AdvanceTo` 在 Tick 早期更新 TimeDomain，因此 Tick 失败后不能简单回退；首版要求 CoreInvariant/非可恢复错误使 World Faulted 并从上一 Snapshot 恢复，而不是继续推进。实现应在 `TickResult` 中区分可继续的命令拒绝与 World Faulted。`CompletedTick` 由 `ITickCompletion` 在 TickComplete 阶段、SnapshotBarrier 之前原子更新；不得由 Host 根据返回值猜测。

## 必须有的测试

- 重入 Tick 返回 InvalidState；不开始第二轮。
- 任何阶段失败不错误推进 CompletedTick；World 进入契约规定的 Faulted 或可恢复状态。
- Processor 结果随机完成顺序，CommandOrderKey 归并后相同。
- Snapshot 写失败不改已提交权威状态；错误留在 TickResult/诊断中。
- TimeAdvance 后发生 CoreInvariant 时 World 被 Faulted，禁止继续 Tick。
