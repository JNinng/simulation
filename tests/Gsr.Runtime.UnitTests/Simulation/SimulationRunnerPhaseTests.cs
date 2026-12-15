using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Runtime.UnitTests.Simulation;

public sealed class SimulationRunnerPhaseTests
{
    private static readonly TickPhase[] FullPhaseSequence =
    {
        TickPhase.InputFreeze,
        TickPhase.TimeAdvance,
        TickPhase.TimerDelivery,
        TickPhase.DomainPreUpdate,
        TickPhase.DomainResolve,
        TickPhase.Commit,
        TickPhase.CausalRounds,
        TickPhase.LifecycleMaintenance,
        TickPhase.InvariantCheck,
        TickPhase.TickComplete,
        TickPhase.SnapshotBarrier,
    };

    [Fact]
    public void AdvanceOneTick_FullSuccess_ExecutesAllPhasesInFixedOrderAndCallsPortsOnce()
    {
        SimulationRunnerHarness harness = new();
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Completed, result.Status);
        Assert.Equal(SimulationTestData.WorldId, result.WorldId);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(1, result.CompletedTick);
        Assert.Equal(TickPhase.SnapshotBarrier, result.LastPhase);
        Assert.Empty(result.CommandResults);
        Assert.Empty(result.Errors);
        Assert.Equal(FullPhaseSequence, harness.Observer.PhaseSequence());
        Assert.Equal(Enumerable.Repeat(1L, FullPhaseSequence.Length).ToArray(), harness.Observer.PhaseTicks());
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Equal(new[] { (1L, 100_000) }, harness.Timers.Calls);
        Assert.Equal(new[] { 1L }, harness.Snapshots.Ticks);
        Assert.Equal(
            new[] { ProcessorPhase.DomainPreUpdate, ProcessorPhase.DomainResolve },
            harness.Scheduler.Calls.Select(call => call.Phase).ToArray());
        Assert.All(harness.Scheduler.Calls, call =>
        {
            Assert.Equal(1, call.Tick);
            Assert.Equal(SimulationTestData.WorldId, call.Snapshot.WorldId);
            Assert.Equal(SimulationTestData.Epoch, call.Snapshot.WorldEpoch);
            Assert.Equal(1, call.Snapshot.Tick);
        });
        Assert.Equal(new[] { 1L }, harness.Commits.Ticks);
        Assert.Equal(new[] { 1L }, harness.Lifecycle.Ticks);
        Assert.Equal(new[] { 1L }, harness.Invariants.Ticks);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
        Assert.Equal(new[] { 1L }, harness.Barrier.Ticks);
        CausalCall causalCall = Assert.Single(harness.Causal.Calls);
        Assert.Equal(1, causalCall.Tick);
        Assert.Equal((ushort)8, causalCall.MaxRounds);
        Assert.Equal(100_000, causalCall.MaxEvents);
        Assert.Equal(100_000, causalCall.MaxCommands);
        Assert.Empty(causalCall.InitialEvents);
    }

    [Fact]
    public void AdvanceOneTick_TwoSequentialTicks_UsesMonotonicTargetsAndCompletesEachOnce()
    {
        SimulationRunnerHarness harness = new();
        SimulationRunner runner = harness.CreateRunner();

        TickResult first = runner.AdvanceOneTick(0);
        TickResult second = runner.AdvanceOneTick(1);

        Assert.Equal(TickStatus.Completed, first.Status);
        Assert.Equal(1, first.AttemptedTick);
        Assert.Equal(1, first.CompletedTick);
        Assert.Equal(TickStatus.Completed, second.Status);
        Assert.Equal(2, second.AttemptedTick);
        Assert.Equal(2, second.CompletedTick);
        Assert.Equal(new[] { 1L, 2L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L, 2L }, harness.Time.AdvanceRequests);
        Assert.Equal(new[] { 1L, 2L }, harness.Completion.Ticks);
        Assert.Equal(new[] { 1L, 2L }, harness.Barrier.Ticks);
        Assert.Equal(FullPhaseSequence, harness.Observer.PhaseSequence().Take(FullPhaseSequence.Length).ToArray());
        Assert.Equal(FullPhaseSequence, harness.Observer.PhaseSequence().Skip(FullPhaseSequence.Length).ToArray());
        Assert.Equal(Enumerable.Repeat(2L, FullPhaseSequence.Length).ToArray(), harness.Observer.PhaseTicks().Skip(FullPhaseSequence.Length).ToArray());
    }

    [Fact]
    public void AdvanceOneTick_TickCompletionFails_ReturnsFaultedWithoutAdvancingCompletedTick()
    {
        SimulationRunnerHarness harness = new();
        harness.Completion.Handler = _ => Result<Unit>.Failure(
            new GsrError(ErrorCode.InternalError, "completion hook failed."));
        SimulationRunner runner = harness.CreateRunner();

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(0, result.CompletedTick);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.InternalError, error.Code);
        Assert.Equal("completion hook failed.", error.Message);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
        Assert.Empty(harness.Barrier.Ticks);
        Assert.Equal(
            FullPhaseSequence.Take(FullPhaseSequence.Length - 1)
                .Append(TickPhase.Faulted)
                .ToArray(),
            harness.Observer.PhaseSequence());

        TickResult afterFault = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, afterFault.Status);
        Assert.Equal(0, afterFault.CompletedTick);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(afterFault.Errors).Code);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
        Assert.Equal(FullPhaseSequence.Length, harness.Observer.Phases.Count);
    }

    [Fact]
    public void AdvanceOneTick_NestedCallFromIngress_ReturnsRejectedWorldBusyWithoutStartingSecondTick()
    {
        SimulationRunnerHarness harness = new();
        SimulationRunner? runner = null;
        TickResult? nestedResult = null;
        harness.Ingress.FreezeHandler = targetTick =>
        {
            nestedResult = runner!.AdvanceOneTick(0);
            return SimulationTestData.EmptyInput(targetTick);
        };
        runner = harness.CreateRunner();

        TickResult outerResult = runner.AdvanceOneTick(0);

        Assert.NotNull(nestedResult);
        Assert.Equal(TickStatus.Rejected, nestedResult.Status);
        Assert.Equal(1, nestedResult.AttemptedTick);
        Assert.Equal(0, nestedResult.CompletedTick);
        Assert.Equal(TickPhase.InputFreeze, nestedResult.LastPhase);
        GsrError nestedError = Assert.Single(nestedResult.Errors);
        Assert.Equal(ErrorCode.InvalidState, nestedError.Code);
        Assert.Contains("WorldBusy", nestedError.Message, StringComparison.Ordinal);
        Assert.Equal(TickStatus.Completed, outerResult.Status);
        Assert.Equal(1, outerResult.CompletedTick);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
        Assert.Equal(FullPhaseSequence, harness.Observer.PhaseSequence());
    }

    [Fact]
    public void AdvanceOneTick_ConcurrentCallDuringActiveTick_ReturnsRejectedAndDoesNotAdvanceTwice()
    {
        SimulationRunnerHarness harness = new();
        using ManualResetEventSlim ingressEntered = new(false);
        using ManualResetEventSlim releaseIngress = new(false);
        using ManualResetEventSlim concurrentFinished = new(false);
        SimulationRunner? runner = null;
        harness.Ingress.FreezeHandler = targetTick =>
        {
            ingressEntered.Set();
            releaseIngress.Wait();
            return SimulationTestData.EmptyInput(targetTick);
        };
        runner = harness.CreateRunner();
        TickResult? outerResult = null;
        TickResult? concurrentResult = null;
        Thread first = new(() => outerResult = runner.AdvanceOneTick(0));
        first.Start();
        Assert.True(ingressEntered.Wait(TimeSpan.FromSeconds(10)));
        Thread second = new(() =>
        {
            concurrentResult = runner!.AdvanceOneTick(0);
            concurrentFinished.Set();
        });
        second.Start();
        Assert.True(concurrentFinished.Wait(TimeSpan.FromSeconds(10)));
        releaseIngress.Set();
        Assert.True(first.Join(TimeSpan.FromSeconds(10)));
        Assert.True(second.Join(TimeSpan.FromSeconds(10)));

        Assert.NotNull(concurrentResult);
        Assert.Equal(TickStatus.Rejected, concurrentResult.Status);
        Assert.Equal(ErrorCode.InvalidState, Assert.Single(concurrentResult.Errors).Code);
        Assert.Contains("WorldBusy", concurrentResult.Errors[0].Message, StringComparison.Ordinal);
        Assert.NotNull(outerResult);
        Assert.Equal(TickStatus.Completed, outerResult.Status);
        Assert.Equal(1, outerResult.CompletedTick);
        Assert.Equal(new[] { 1L }, harness.Ingress.TargetTicks);
        Assert.Equal(new[] { 1L }, harness.Time.AdvanceRequests);
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
        Assert.Equal(FullPhaseSequence, harness.Observer.PhaseSequence());
    }

    [Fact]
    public void AdvanceOneTick_ProcessorPlan_ExecutesPhasesDeterministicallyAndCommitsByOrderKey()
    {
        (CommitCoordinator coordinator, TestCommandHandler handler) = CreateCommitCoordinator(
            SimulationTestData.WorldId,
            (command, _) => SimulationTestData.Accepted(command.Id));
        List<string> executionLog = new();
        List<ISimulationProcessor> processors = new()
        {
            new RecordingProcessor(
                "system.b",
                "proc.update.b",
                ProcessorPhase.DomainPreUpdate,
                executionLog,
                (context, output) => { _ = output.Add(SimulationTestData.Command(20, context.Tick.Value, "update.b")); }),
            new RecordingProcessor(
                "system.a",
                "proc.update.a",
                ProcessorPhase.DomainPreUpdate,
                executionLog,
                (context, output) => { _ = output.Add(SimulationTestData.Command(10, context.Tick.Value, "update.a")); }),
            new RecordingProcessor(
                "system.c",
                "proc.resolve",
                ProcessorPhase.DomainResolve,
                executionLog,
                (context, output) => { _ = output.Add(SimulationTestData.Command(30, context.Tick.Value, "resolve")); }),
        };
        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(0, processors);
        Assert.True(planResult.IsSuccess);
        SchedulePlanProcessorScheduler scheduler = new(planResult.Value);
        SimulationRunnerHarness harness = new();
        SimulationRunner runner = harness.CreateRunner(
            schedulerOverride: scheduler,
            commitsOverride: coordinator);

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Completed, result.Status);
        Assert.Equal(new[] { "proc.update.a", "proc.update.b", "proc.resolve" }, executionLog.ToArray());
        Assert.Equal(new[] { "resolve", "update.a", "update.b" }, handler.Executed.Select(command => command.Label).ToArray());
        Assert.Equal(
            new[] { SimulationTestData.CommandId(30), SimulationTestData.CommandId(10), SimulationTestData.CommandId(20) },
            result.CommandResults.Select(commandResult => commandResult.CommandId).ToArray());
        Assert.All(result.CommandResults, commandResult => Assert.True(commandResult.Accepted));

        List<string> reversedLog = new();
        List<ISimulationProcessor> reversedProcessors = new()
        {
            new RecordingProcessor(
                "system.c",
                "proc.resolve",
                ProcessorPhase.DomainResolve,
                reversedLog,
                (context, output) => { _ = output.Add(SimulationTestData.Command(30, context.Tick.Value, "resolve")); }),
            new RecordingProcessor(
                "system.a",
                "proc.update.a",
                ProcessorPhase.DomainPreUpdate,
                reversedLog,
                (context, output) => { _ = output.Add(SimulationTestData.Command(10, context.Tick.Value, "update.a")); }),
            new RecordingProcessor(
                "system.b",
                "proc.update.b",
                ProcessorPhase.DomainPreUpdate,
                reversedLog,
                (context, output) => { _ = output.Add(SimulationTestData.Command(20, context.Tick.Value, "update.b")); }),
        };
        Result<SchedulePlan> reversedPlan = new ScheduleGraphBuilder().Build(0, reversedProcessors);
        Assert.True(reversedPlan.IsSuccess);
        (CommitCoordinator reversedCoordinator, TestCommandHandler reversedHandler) = CreateCommitCoordinator(
            SimulationTestData.WorldId,
            (command, _) => SimulationTestData.Accepted(command.Id));
        SimulationRunnerHarness secondHarness = new();
        TickResult secondResult = secondHarness
            .CreateRunner(
                schedulerOverride: new SchedulePlanProcessorScheduler(reversedPlan.Value),
                commitsOverride: reversedCoordinator)
            .AdvanceOneTick(0);

        Assert.Equal(executionLog, reversedLog);
        Assert.Equal(
            handler.Executed.Select(command => command.Label).ToArray(),
            reversedHandler.Executed.Select(command => command.Label).ToArray());
        Assert.Equal(
            result.CommandResults.Select(commandResult => commandResult.CommandId).ToArray(),
            secondResult.CommandResults.Select(commandResult => commandResult.CommandId).ToArray());
    }

    [Fact]
    public void AdvanceOneTick_InputRejectedAndProcessedCommands_CompletesWithDeterministicMergedResults()
    {
        (CommitCoordinator coordinator, TestCommandHandler handler) = CreateCommitCoordinator(
            SimulationTestData.WorldId,
            (command, _) => SimulationTestData.Accepted(command.Id));
        SimulationRunnerHarness harness = new();
        harness.Ingress.FreezeHandler = targetTick => new TickInput(
            targetTick,
            new ICommand[]
            {
                SimulationTestData.Command(1, targetTick, "input.a"),
                SimulationTestData.Command(2, targetTick, "input.b"),
            },
            new[]
            {
                SimulationTestData.Rejected(
                    SimulationTestData.CommandId(3),
                    ErrorCode.DomainRejected,
                    "ingress rejected"),
            },
            5);
        harness.Scheduler.Handler = (phase, context, outputs) =>
        {
            if (phase == ProcessorPhase.DomainPreUpdate)
            {
                IntentBuffer buffer = new("proc.alpha", 0);
                Result<Unit> add = buffer.Add(SimulationTestData.Command(4, context.Tick.Value, "intent.alpha"));
                if (!add.IsSuccess)
                {
                    return add;
                }

                outputs.Add(buffer);
            }

            return Result<Unit>.Success(Unit.Value);
        };
        SimulationRunner runner = harness.CreateRunner(commitsOverride: coordinator);

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Completed, result.Status);
        Assert.Equal(1, result.CompletedTick);
        Assert.Empty(result.Errors);
        Assert.Equal(new[] { "input.a", "input.b", "intent.alpha" }, handler.Executed.Select(command => command.Label).ToArray());
        Assert.Equal(
            new[]
            {
                SimulationTestData.CommandId(3),
                SimulationTestData.CommandId(1),
                SimulationTestData.CommandId(2),
                SimulationTestData.CommandId(4),
            },
            result.CommandResults.Select(commandResult => commandResult.CommandId).ToArray());
        Assert.False(result.CommandResults[0].Accepted);
        Assert.Equal(ErrorCode.DomainRejected, result.CommandResults[0].ErrorCode);
        Assert.All(result.CommandResults.Skip(1), commandResult => Assert.True(commandResult.Accepted));
        Assert.Empty(Assert.Single(harness.Causal.Calls).InitialEvents);
    }

    [Fact]
    public void AdvanceOneTick_SnapshotBarrierFails_ReturnsCompletedWithDiagnosticAndKeepsCommittedState()
    {
        int committedCommands = 0;
        (CommitCoordinator coordinator, _) = CreateCommitCoordinator(
            SimulationTestData.WorldId,
            (command, _) =>
            {
                committedCommands++;
                return SimulationTestData.Accepted(command.Id);
            });
        SimulationRunnerHarness harness = new();
        harness.Ingress.FreezeHandler = targetTick => new TickInput(
            targetTick,
            new ICommand[] { SimulationTestData.Command((ulong)targetTick, targetTick) },
            Array.Empty<CommandResult>(),
            0);
        harness.Barrier.Handler = _ => Result<long>.Failure(
            new GsrError(ErrorCode.IoFailure, "snapshot write failed."));
        SimulationRunner runner = harness.CreateRunner(commitsOverride: coordinator);

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Completed, result.Status);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(1, result.CompletedTick);
        Assert.Equal(TickPhase.SnapshotBarrier, result.LastPhase);
        GsrError error = Assert.Single(result.Errors);
        Assert.Equal(ErrorCode.IoFailure, error.Code);
        Assert.Equal("snapshot write failed.", error.Message);
        Assert.Equal(FullPhaseSequence, harness.Observer.PhaseSequence());
        Assert.Equal(new[] { 1L }, harness.Completion.Ticks);
        Assert.Equal(1, committedCommands);

        TickResult second = runner.AdvanceOneTick(1);

        Assert.Equal(TickStatus.Completed, second.Status);
        Assert.Equal(2, second.CompletedTick);
        Assert.Equal(new[] { 1L, 2L }, harness.Barrier.Ticks);
        Assert.Equal(2, committedCommands);
    }

    private static (CommitCoordinator Coordinator, TestCommandHandler Handler) CreateCommitCoordinator(
        WorldId worldId,
        Func<TestCommand, CommandContext, CommandResult> handle)
    {
        TestCommandHandler handler = new(handle);
        CommandHandlerRegistry registry = new();
        Result<Unit> registration = registry.Register<TestCommand>(
            SimulationTestData.CommandSchema,
            1,
            handler);
        Assert.True(registration.IsSuccess, registration.Error.Message);
        CommitCoordinator coordinator = new(
            worldId,
            registry,
            new TestEnvelopeProvider(worldId));
        return (coordinator, handler);
    }
}
