using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Xunit;

namespace Gsr.Runtime.UnitTests.Simulation;

public sealed class SimulationRunnerFailureTests
{
    [Fact]
    public void AdvanceOneTick_IngressTargetTickMismatch_FaultsAndStopsFurtherTicks()
    {
        SimulationRunnerHarness harness = new();
        harness.Ingress.FreezeHandler = _ => SimulationTestData.EmptyInput(99);
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.CoreInvariantViolation, error.Code);
        Assert.Contains("target tick mismatch", error.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Time.AdvanceRequests);
        Assert.Empty(harness.Completion.Ticks);

        TickResult second = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, second.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(second.Errors).Code);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Empty(harness.Time.AdvanceRequests);
    }

    [Fact]
    public void AdvanceOneTick_TimeAdvanceFails_FaultsWithoutCallingTimersOrAdvancingCompletedTick()
    {
        SimulationRunnerHarness harness = new();
        harness.Time.AdvanceHandler = _ => Result<Unit>.Failure(
            new GsrError(ErrorCode.BudgetExceeded, "time accumulator overflow."));
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(ErrorCode.BudgetExceeded, Assert.Single(result.Errors).Code);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Empty(harness.Timers.Calls);
        Assert.Empty(harness.Snapshots.Ticks);
        Assert.Empty(harness.Completion.Ticks);
        Assert.Equal(
            new[] { TickPhase.InputFreeze, TickPhase.TimeAdvance, TickPhase.Faulted },
            harness.Observer.PhaseSequence());
    }

    [Fact]
    public void AdvanceOneTick_TimerDeliveryExceedsEventBudget_FaultsWithBudgetExceeded()
    {
        SimulationRunnerHarness harness = new();
        harness.Timers.Handler = (_, _) => Result<int>.Success(3);
        SimulationRunner runner = harness.CreateRunner(maxEventsPerTick: 2);

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.BudgetExceeded, error.Code);
        Assert.Contains("event budget", error.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Completion.Ticks);
        Assert.Equal(
            new[]
            {
                TickPhase.InputFreeze,
                TickPhase.TimeAdvance,
                TickPhase.TimerDelivery,
                TickPhase.Faulted,
            },
            harness.Observer.PhaseSequence());
    }

    [Fact]
    public void AdvanceOneTick_SnapshotFactoryReturnsWrongTick_FaultsWithCoreInvariant()
    {
        SimulationRunnerHarness harness = new();
        harness.Snapshots.CreateHandler = _ => new TickReadSnapshot(
            SimulationTestData.WorldId,
            SimulationTestData.Epoch,
            55,
            55);
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.CoreInvariantViolation, error.Code);
        Assert.Contains("snapshot identity", error.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Scheduler.Calls);
        Assert.Empty(harness.Completion.Ticks);
    }

    [Fact]
    public void AdvanceOneTick_ProcessorThrows_FaultsAndStopsRemainingPhasesAndTicks()
    {
        List<string> executionLog = new();
        RecordingProcessor throwingProcessor = new(
            "system.a",
            "proc.throwing",
            ProcessorPhase.DomainPreUpdate,
            executionLog,
            (_, _) => throw new InvalidOperationException("processor boom"));
        RecordingProcessor resolveProcessor = new(
            "system.b",
            "proc.resolve",
            ProcessorPhase.DomainResolve,
            executionLog);
        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(
            0,
            new ISimulationProcessor[] { throwingProcessor, resolveProcessor });
        Assert.True(planResult.IsSuccess);
        SimulationRunnerHarness harness = new();
        SimulationRunner runner = harness.CreateRunner(
            schedulerOverride: new SchedulePlanProcessorScheduler(planResult.Value));

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.CoreInvariantViolation, error.Code);
        Assert.Contains("proc.throwing", error.Detail, StringComparison.Ordinal);
        Assert.Contains("processor boom", error.Detail, StringComparison.Ordinal);
        Assert.Equal(new[] { "proc.throwing" }, executionLog.ToArray());
        Assert.Empty(harness.Completion.Ticks);
        Assert.Equal(
            new[]
            {
                TickPhase.InputFreeze,
                TickPhase.TimeAdvance,
                TickPhase.TimerDelivery,
                TickPhase.DomainPreUpdate,
                TickPhase.Faulted,
            },
            harness.Observer.PhaseSequence());

        TickResult second = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, second.Status);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { "proc.throwing" }, executionLog.ToArray());
    }

    [Fact]
    public void AdvanceOneTick_DomainResolveFails_FaultsBeforeCommitAndCompletion()
    {
        SimulationRunnerHarness harness = new();
        harness.Scheduler.Handler = (phase, _, _) =>
            phase == ProcessorPhase.DomainResolve
                ? Result<Unit>.Failure(new GsrError(ErrorCode.CoreInvariantViolation, "resolve invariant failed."))
                : Result<Unit>.Success(Unit.Value);
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(ErrorCode.CoreInvariantViolation, Assert.Single(result.Errors).Code);
        Assert.Empty(harness.Commits.Ticks);
        Assert.Empty(harness.Lifecycle.Ticks);
        Assert.Empty(harness.Invariants.Ticks);
        Assert.Empty(harness.Completion.Ticks);
        Assert.Equal(
            new[]
            {
                TickPhase.InputFreeze,
                TickPhase.TimeAdvance,
                TickPhase.TimerDelivery,
                TickPhase.DomainPreUpdate,
                TickPhase.DomainResolve,
                TickPhase.Faulted,
            },
            harness.Observer.PhaseSequence());
    }

    [Fact]
    public void AdvanceOneTick_TimeAdvanceThenCoreInvariant_FaultsWorldAndKeepsAdvancedTime()
    {
        SimulationRunnerHarness harness = new();
        harness.Invariants.Handler = _ => Result<Unit>.Failure(
            new GsrError(ErrorCode.CoreInvariantViolation, "deterministic ordering assertion failed."));
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.CoreInvariantViolation, error.Code);
        Assert.Equal("deterministic ordering assertion failed.", error.Message);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Equal(1, harness.Time.CurrentTick.Value);
        Assert.Empty(harness.Completion.Ticks);

        TickResult second = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, second.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(second.Errors).Code);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Equal(1, harness.Time.CurrentTick.Value);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
    }

    [Fact]
    public void AdvanceOneTick_LifecycleMaintenanceFails_FaultsBeforeInvariantCheckAndCompletion()
    {
        SimulationRunnerHarness harness = new();
        harness.Lifecycle.Handler = _ => Result<Unit>.Failure(
            new GsrError(ErrorCode.InternalError, "maintenance failed."));
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(ErrorCode.InternalError, Assert.Single(result.Errors).Code);
        Assert.Equal(new[] { 1L }, harness.Lifecycle.Ticks);
        Assert.Empty(harness.Invariants.Ticks);
        Assert.Empty(harness.Completion.Ticks);
    }

    [Fact]
    public void AdvanceOneTick_CausalLoopWorldFatalFailure_FaultsAndPreservesNonFatalDiagnostics()
    {
        SimulationRunnerHarness harness = new();
        GsrError diagnostic = new(ErrorCode.DomainRejected, "optional handler failed.");
        GsrError fatal = new(ErrorCode.QueueCapacityExceeded, "event queue full.");
        harness.Causal.Handler = _ => new CausalLoopResult(
            true,
            fatal,
            Array.Empty<CommandResult>(),
            new[] { diagnostic },
            0,
            0,
            0);
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(diagnostic, result.Errors[0]);
        Assert.Equal(fatal, result.Errors[1]);
        Assert.Empty(harness.Lifecycle.Ticks);
        Assert.Empty(harness.Invariants.Ticks);
        Assert.Empty(harness.Completion.Ticks);
    }

    [Fact]
    public void AdvanceOneTick_CommitThrowsUnexpectedException_FaultsAsCoreInvariantViolation()
    {
        SimulationRunnerHarness harness = new();
        harness.Commits.Handler = (_, _) => throw new InvalidOperationException("commit boom");
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.CoreInvariantViolation, error.Code);
        Assert.Contains("Unexpected exception", error.Message, StringComparison.Ordinal);
        Assert.Contains("commit boom", error.Detail, StringComparison.Ordinal);
        Assert.Empty(harness.Completion.Ticks);
        Assert.Equal(
            new[]
            {
                TickPhase.InputFreeze,
                TickPhase.TimeAdvance,
                TickPhase.TimerDelivery,
                TickPhase.DomainPreUpdate,
                TickPhase.DomainResolve,
                TickPhase.Commit,
                TickPhase.Faulted,
            },
            harness.Observer.PhaseSequence());
    }

    [Fact]
    public void AdvanceOneTick_CommandBudgetExceeded_FaultsBeforeCommit()
    {
        SimulationRunnerHarness harness = new();
        harness.Scheduler.Handler = (phase, context, outputs) =>
        {
            if (phase == ProcessorPhase.DomainPreUpdate)
            {
                IntentBuffer buffer = new("proc.budget", 0);
                Result<Unit> first = buffer.Add(SimulationTestData.Command(1, context.Tick.Value, "one"));
                Result<Unit> second = buffer.Add(SimulationTestData.Command(2, context.Tick.Value, "two"));
                if (!first.IsSuccess || !second.IsSuccess)
                {
                    return Result<Unit>.Failure(new GsrError(ErrorCode.InternalError, "test buffer add failed."));
                }

                outputs.Add(buffer);
            }

            return Result<Unit>.Success(Unit.Value);
        };
        SimulationRunner runner = harness.CreateRunner(maxCommandsPerTick: 1);

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.BudgetExceeded, error.Code);
        Assert.Contains("Command budget exceeded", error.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Commits.Ticks);
        Assert.Empty(harness.Completion.Ticks);
    }

    [Fact]
    public void AdvanceOneTick_ProcessorExceedsCommandBudget_FaultsWithBudgetExceeded()
    {
        RecordingProcessor processor = new(
            "system.budget",
            "proc.overbudget",
            ProcessorPhase.DomainPreUpdate,
            new List<string>(),
            (context, output) =>
            {
                _ = output.Add(SimulationTestData.Command(1, context.Tick.Value, "one"));
                _ = output.Add(SimulationTestData.Command(2, context.Tick.Value, "two"));
            },
            maxCommands: 1);
        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(
            0,
            new ISimulationProcessor[] { processor });
        Assert.True(planResult.IsSuccess);
        SimulationRunnerHarness harness = new();
        SimulationRunner runner = harness.CreateRunner(
            schedulerOverride: new SchedulePlanProcessorScheduler(planResult.Value));

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(0, result.CompletedTick);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.BudgetExceeded, error.Code);
        Assert.Contains("proc.overbudget", error.Detail, StringComparison.Ordinal);
        Assert.Empty(harness.Commits.Ticks);
        Assert.Empty(harness.Completion.Ticks);
    }

    [Fact]
    public void AdvanceOneTick_SnapshotBarrierThrows_FaultsAfterCompletedTickAdvance()
    {
        SimulationRunnerHarness harness = new();
        harness.Barrier.Handler = _ => throw new InvalidOperationException("snapshot boom");
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(1, result.CompletedTick);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.CoreInvariantViolation, error.Code);
        Assert.Contains("snapshot boom", error.Detail, StringComparison.Ordinal);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);

        TickResult second = runner.AdvanceOneTick(1);

        Assert.Equal(TickStatus.Faulted, second.Status);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
    }
}
