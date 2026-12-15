using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Outbox;
using Gsr.Domains.Economy.Trade;
using Xunit;

namespace Gsr.Economy.UnitTests.Trade;

internal sealed class SagaHarness
{
    public SagaHarness()
    {
        Tick = new TradeTickSource();
        Outbox = new OutboxStore(Tick, new OutboxRetryPolicy(3, 5, 100));
        Coordinator = new SagaCoordinator(Outbox, Tick);
    }

    private SagaHarness(TradeTickSource tick, OutboxStore outbox, SagaCoordinator coordinator)
    {
        Tick = tick;
        Outbox = outbox;
        Coordinator = coordinator;
    }

    public static SagaHarness Restore(
        WorkflowSnapshot workflowSnapshot,
        OutboxStoreSnapshot outboxSnapshot,
        long tick,
        Action<SagaHarness>? configure = null)
    {
        TradeTickSource tickSource = new() { CurrentTick = tick };
        Result<OutboxStore> restoredOutbox = OutboxStore.Restore(outboxSnapshot, tickSource);
        if (!restoredOutbox.IsSuccess)
        {
            throw new InvalidOperationException(restoredOutbox.Error.Message);
        }

        SagaCoordinator coordinator = new(restoredOutbox.Value, tickSource);
        Result<Unit> restoredWorkflow = coordinator.RestoreSnapshot(workflowSnapshot);
        if (!restoredWorkflow.IsSuccess)
        {
            throw new InvalidOperationException(restoredWorkflow.Error.Message);
        }

        SagaHarness harness = new(tickSource, restoredOutbox.Value, coordinator);
        configure?.Invoke(harness);
        return harness;
    }

    public TradeTickSource Tick { get; }

    public OutboxStore Outbox { get; }

    public SagaCoordinator Coordinator { get; }

    public List<string> Calls { get; } = [];

    public FakeSagaStepExecutor AddStep(string kind)
    {
        FakeSagaStepExecutor executor = new(kind, Calls);
        Result<Unit> registered = Coordinator.RegisterStepExecutor(
            new StepKindId("gsr.test.kind." + kind),
            executor);
        Assert.True(registered.IsSuccess);
        return executor;
    }

    public FakeCompensationExecutor AddComp(string kind)
    {
        FakeCompensationExecutor executor = new(kind, Calls);
        Result<Unit> registered = Coordinator.RegisterCompensationExecutor(
            new StepKindId("gsr.test.kind." + kind),
            executor);
        Assert.True(registered.IsSuccess);
        return executor;
    }

    public static WorkflowStepDefinition Def(string stepId, string kind, SagaFailurePolicy? policy = null)
    {
        return SagaTestData.Step(stepId, kind, "key-" + stepId, policy);
    }

    public Result<WorkflowSnapshot> Start(
        WorkflowId workflowId,
        SagaWorkflowPolicy? policy,
        params WorkflowStepDefinition[] steps)
    {
        return Coordinator.Start(SagaTestData.Plan(workflowId, policy, steps), 0);
    }
}

public sealed class SagaCoordinatorTests
{
    private static readonly SagaWorkflowPolicy CompensatePolicy = new(
        SagaFailurePolicy.Compensate,
        SagaFailureAction.Compensate);

    [Fact]
    public void Start_ValidPlan_CreatesWorkflowInCreatedStateAtVersionOne()
    {
        SagaHarness harness = new();
        harness.Tick.CurrentTick = 7;
        WorkflowId id = SagaTestData.WorkflowId();

        Result<WorkflowSnapshot> result = harness.Start(id, null, SagaHarness.Def("s1", "a"), SagaHarness.Def("s2", "b"));

        Assert.True(result.IsSuccess);
        WorkflowSnapshot snapshot = result.Value;
        Assert.Equal(id, snapshot.Id);
        Assert.Equal(WorkflowState.Created, snapshot.State);
        Assert.Equal(1, snapshot.Version);
        Assert.Equal(7, snapshot.CreatedTick);
        Assert.Equal(7, snapshot.UpdatedTick);
        Assert.Equal(0, snapshot.CompensationLedgerSequence);
        Assert.Equal(2, snapshot.Steps.Count);
        Assert.All(snapshot.Steps, step =>
        {
            Assert.Equal(WorkflowStepState.Pending, step.State);
            Assert.Equal(0, step.Attempts);
            Assert.Equal(0, step.CompensationAttempts);
        });
        Assert.Equal(new byte[] { 0x10, 0x20 }, snapshot.Steps[0].Definition.InputPayload.ToArray());
    }

    [Fact]
    public void Start_DuplicateWorkflowId_ReturnsDuplicateIdentityFailureAndKeepsOriginal()
    {
        SagaHarness harness = new();
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);

        Result<WorkflowSnapshot> second = harness.Start(id, null, SagaHarness.Def("s2", "b"));

        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, second.Error.Code);
        WorkflowSnapshot stored = harness.Coordinator.ReadSnapshot(id).Value;
        Assert.Equal("gsr.test.step.s1", stored.Steps[0].StepId.Value);
    }

    [Fact]
    public void Start_NonZeroExpectedVersion_ReturnsConcurrencyConflictFailure()
    {
        SagaHarness harness = new();

        Result<WorkflowSnapshot> result = harness.Coordinator.Start(
            SagaTestData.Plan(SagaTestData.WorkflowId(), null, SagaHarness.Def("s1", "a")),
            1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.False(harness.Coordinator.ReadSnapshot(SagaTestData.WorkflowId()).IsSuccess);
    }

    [Fact]
    public void Start_PlanWithDuplicateIdempotencyKey_ReturnsDuplicateIdentityFailure()
    {
        SagaHarness harness = new();
        WorkflowStepDefinition first = SagaTestData.Step("s1", "a", "shared");
        WorkflowStepDefinition second = SagaTestData.Step("s2", "b", "shared");

        Result<WorkflowSnapshot> result = harness.Start(SagaTestData.WorkflowId(), null, first, second);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Start_PlanWithoutSteps_ReturnsInvalidArgumentFailure()
    {
        SagaHarness harness = new();

        Result<WorkflowSnapshot> result = harness.Coordinator.Start(
            SagaTestData.Plan(SagaTestData.WorkflowId(), null),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RunToCompletion_ThreeStepPlan_ExecutesPrepareReserveCommitInOrderAndEmitsOutboxAfterCommit()
    {
        SagaHarness harness = new();
        harness.Tick.CurrentTick = 10;
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        FakeSagaStepExecutor stepC = harness.AddStep("c");
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.a", payload: new byte[] { 0x0A })];
        stepB.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.b", payload: new byte[] { 0x0B })];
        stepC.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.c", payload: new byte[] { 0x0C })];
        WorkflowId id = SagaTestData.WorkflowId();

        Result<WorkflowSnapshot> started = harness.Start(
            id,
            null,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b"),
            SagaHarness.Def("s3", "c"));
        Assert.True(started.IsSuccess);
        Assert.Empty(harness.Outbox.Enumerate().Value);

        Result<WorkflowSnapshot> advanced = harness.Coordinator.RunToCompletion(id, 1);

        Assert.True(advanced.IsSuccess);
        WorkflowSnapshot snapshot = advanced.Value;
        Assert.Equal(WorkflowState.Completed, snapshot.State);
        Assert.Equal(4, snapshot.Version);
        Assert.Equal(10, snapshot.UpdatedTick);
        Assert.Equal([WorkflowStepState.Committed, WorkflowStepState.Committed, WorkflowStepState.Committed],
            snapshot.Steps.Select(step => step.State).ToArray());
        Assert.Equal(
            [
                "a:prepare:gsr.test.step.s1:1",
                "a:reserve:gsr.test.step.s1:1",
                "a:commit:gsr.test.step.s1:1",
                "b:prepare:gsr.test.step.s2:1",
                "b:reserve:gsr.test.step.s2:1",
                "b:commit:gsr.test.step.s2:1",
                "c:prepare:gsr.test.step.s3:1",
                "c:reserve:gsr.test.step.s3:1",
                "c:commit:gsr.test.step.s3:1",
            ],
            harness.Calls.ToArray());
        Assert.All(snapshot.Steps, step => Assert.Equal(new byte[] { 0xC0, 0x01 }, step.OutputPayload.ToArray()));
        IReadOnlyList<OutboxEntry> outboxEntries = harness.Outbox.Enumerate().Value;
        Assert.Equal(3, outboxEntries.Count);
        Assert.Equal([1L, 2L, 3L], outboxEntries.Select(entry => entry.Sequence).ToArray());
        Assert.Equal([0, 0, 0], outboxEntries.Select(entry => entry.Attempts).ToArray());
        Assert.Equal(
            [OutboxStatus.Pending, OutboxStatus.Pending, OutboxStatus.Pending],
            outboxEntries.Select(entry => entry.Status).ToArray());
        Assert.Equal([1, 1, 1], snapshot.Steps.Select(step => step.OutboxIds.Count).ToArray());
        for (int index = 0; index < snapshot.Steps.Count; index++)
        {
            Assert.Equal(outboxEntries[index].OutboxId, snapshot.Steps[index].OutboxIds[0]);
        }

        Assert.Equal(3, harness.Outbox.OutboxSequenceHighWater);
    }

    [Fact]
    public void Advance_PrepareFailureWithCompensatePolicy_ReturnsFailureAndSkipsLaterSteps()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeCompensationExecutor compA = harness.AddComp("a");
        SagaTestData.SetFailures(stepA, prepare: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a"), SagaHarness.Def("s2", "b")).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.Advance(id, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal("Injected step failure", result.Error.Message);
        WorkflowSnapshot snapshot = harness.Snapshot();
        Assert.Equal(WorkflowState.Failed, snapshot.State);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal(WorkflowStepState.Failed, snapshot.Steps[0].State);
        Assert.Equal(SagaStepPhase.Prepare, snapshot.Steps[0].FailurePhase);
        Assert.Equal(snapshot.FailureError, snapshot.Steps[0].LastError);
        Assert.Equal(WorkflowStepState.Skipped, snapshot.Steps[1].State);
        Assert.Equal(0, compA.CompensateCalls);
        Assert.Empty(harness.Outbox.Enumerate().Value);
    }

    [Fact]
    public void Advance_CommitFailureWithCompensatePolicy_CompensatesFailedStepAndOutboxEmpty()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.commit-should-not-exist")];
        FakeCompensationExecutor compA = harness.AddComp("a");
        compA.CompensationLedgerSequence = 5;
        compA.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp", payload: new byte[] { 0x99 })];
        SagaTestData.SetFailures(stepA, commit: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.Advance(id, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        WorkflowSnapshot snapshot = harness.Snapshot();
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(2, snapshot.Version);
        Assert.Equal(5, snapshot.CompensationLedgerSequence);
        Assert.Equal(WorkflowStepState.Compensated, snapshot.Steps[0].State);
        Assert.Equal(SagaStepPhase.Commit, snapshot.Steps[0].FailurePhase);
        Assert.Equal("Injected step failure", snapshot.Steps[0].LastError!.Value.Message);
        Assert.Equal(1, snapshot.Steps[0].CompensationAttempts);
        Assert.Equal(1, compA.CompensateCalls);
        IReadOnlyList<OutboxEntry> outbox = harness.Outbox.Enumerate().Value;
        Assert.Single(outbox);
        Assert.Equal(new EventTypeId("gsr.test.comp"), outbox[0].EventType);
        Assert.Equal(outbox[0].OutboxId, snapshot.Steps[0].OutboxIds[0]);
    }

    [Fact]
    public void Advance_ReserveFailureWithReleasePolicy_ReleasesPriorReservedStepAndMarksFailed()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeCompensationExecutor compA = harness.AddComp("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        stepA.ReleaseLedgerSequence = 9;
        stepA.ReleaseOutboxIntents = [SagaTestData.Intent("gsr.test.release", payload: new byte[] { 0x44 })];
        SagaTestData.SetFailures(stepB, reserve: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(
            id,
            null,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b", SagaFailurePolicy.Release)).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.Advance(id, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        WorkflowSnapshot snapshot = harness.Snapshot();
        Assert.Equal(WorkflowState.Failed, snapshot.State);
        Assert.Equal(3, snapshot.Version);
        Assert.Equal(9, snapshot.CompensationLedgerSequence);
        Assert.Equal(WorkflowStepState.Released, snapshot.Steps[0].State);
        Assert.Equal(9, snapshot.Steps[0].LedgerSequence);
        Assert.Equal(WorkflowStepState.Failed, snapshot.Steps[1].State);
        Assert.Equal(SagaStepPhase.Reserve, snapshot.Steps[1].FailurePhase);
        Assert.Equal(0, compA.CompensateCalls);
        Assert.Equal(1, stepA.ReleaseCalls);
        Assert.Equal(new byte[] { 0x10, 0x20 }, stepA.LastReleaseContext!.InputPayload.ToArray());
        IReadOnlyList<OutboxEntry> outbox = harness.Outbox.Enumerate().Value;
        Assert.Single(outbox);
        Assert.Equal(new EventTypeId("gsr.test.release"), outbox[0].EventType);
        Assert.Equal(outbox[0].OutboxId, snapshot.Steps[0].OutboxIds[0]);
    }

    [Fact]
    public void Advance_CommitFailureOnSecondStep_CompensatesInReverseOrderWithLedgerSequences()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        stepA.Reservation = new ReservationToken(new StableId(0x55, 1));
        stepB.Reservation = new ReservationToken(new StableId(0x55, 2));
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.a-commit")];
        stepB.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.b-commit")];
        FakeCompensationExecutor compA = harness.AddComp("a");
        FakeCompensationExecutor compB = harness.AddComp("b");
        compA.CompensationLedgerSequence = 11;
        compA.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp-a", payload: new byte[] { 0xAA })];
        compB.CompensationLedgerSequence = 10;
        compB.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp-b", payload: new byte[] { 0xBB })];
        SagaTestData.SetFailures(stepB, commit: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a"), SagaHarness.Def("s2", "b")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.Advance(id, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        WorkflowSnapshot snapshot = harness.Snapshot();
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(3, snapshot.Version);
        Assert.Equal(11, snapshot.CompensationLedgerSequence);
        Assert.Equal([WorkflowStepState.Compensated, WorkflowStepState.Compensated],
            snapshot.Steps.Select(step => step.State).ToArray());
        Assert.Equal([11L, 10L], snapshot.Steps.Select(step => step.LedgerSequence!.Value).ToArray());
        Assert.Equal([1, 1], snapshot.Steps.Select(step => step.CompensationAttempts).ToArray());
        Assert.Equal(1, compA.CompensateCalls);
        Assert.Equal(1, compB.CompensateCalls);
        Assert.Equal(
            [
                "a:prepare:gsr.test.step.s1:1",
                "a:reserve:gsr.test.step.s1:1",
                "a:commit:gsr.test.step.s1:1",
                "b:prepare:gsr.test.step.s2:1",
                "b:reserve:gsr.test.step.s2:1",
                "b:commit:gsr.test.step.s2:1",
                "b:compensate:gsr.test.step.s2:1",
                "a:compensate:gsr.test.step.s1:1",
            ],
            harness.Calls.ToArray());
        IReadOnlyList<OutboxEntry> outbox = harness.Outbox.Enumerate().Value;
        Assert.Equal(
            [
                new EventTypeId("gsr.test.a-commit"),
                new EventTypeId("gsr.test.comp-b"),
                new EventTypeId("gsr.test.comp-a"),
            ],
            outbox.Select(entry => entry.EventType).ToArray());
        Assert.Equal([1L, 2L, 3L], outbox.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(snapshot.FailureError, snapshot.Steps[1].LastError);
        Assert.Null(snapshot.Steps[0].LastError);
    }

    [Fact]
    public void Advance_AwaitRetryFailure_KeepsStepRetryableAndResumesFromFailedPhase()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        SagaTestData.SetFailures(stepA, reserve: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        SagaFailurePolicy retryPolicy = new(SagaFailureAction.AwaitRetry, 3);
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a", retryPolicy)).IsSuccess);

        Result<WorkflowSnapshot> first = harness.Coordinator.Advance(id, 1);

        Assert.False(first.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, first.Error.Code);
        WorkflowSnapshot waiting = harness.Snapshot();
        Assert.Equal(WorkflowState.AwaitingRetry, waiting.State);
        Assert.Equal(2, waiting.Version);
        Assert.Equal(WorkflowStepState.Failed, waiting.Steps[0].State);
        Assert.Equal(SagaStepPhase.Reserve, waiting.Steps[0].FailurePhase);
        Assert.Equal(1, waiting.Steps[0].Attempts);
        Assert.Empty(harness.Outbox.Enumerate().Value);

        Result<WorkflowSnapshot> retry = harness.Coordinator.Advance(id, 2);

        Assert.True(retry.IsSuccess);
        Assert.Equal(WorkflowState.Completed, retry.Value.State);
        Assert.Equal(3, retry.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, retry.Value.Steps[0].State);
        Assert.Equal(2, retry.Value.Steps[0].Attempts);
        Assert.Equal(1, stepA.PrepareCalls);
        Assert.Equal(2, stepA.ReserveCalls);
        Assert.Equal(1, stepA.CommitCalls);
        Assert.Equal(
            [
                "a:prepare:gsr.test.step.s1:1",
                "a:reserve:gsr.test.step.s1:1",
                "a:reserve:gsr.test.step.s1:2",
                "a:commit:gsr.test.step.s1:2",
            ],
            harness.Calls.ToArray());
    }

    [Fact]
    public void Advance_AwaitRetryExhausted_AppliesExhaustedRetryCompensation()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeCompensationExecutor compA = harness.AddComp("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        FakeCompensationExecutor compB = harness.AddComp("b");
        SagaTestData.SetFailures(stepB, reserve: 2);
        WorkflowId id = SagaTestData.WorkflowId();
        SagaFailurePolicy retryPolicy = new(SagaFailureAction.AwaitRetry, 2);
        Assert.True(harness.Start(
            id,
            CompensatePolicy,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b", retryPolicy)).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> firstFailure = harness.Coordinator.Advance(id, 2);
        Assert.False(firstFailure.IsSuccess);
        Assert.Equal(WorkflowState.AwaitingRetry, harness.Snapshot().State);

        Result<WorkflowSnapshot> exhausted = harness.Coordinator.Advance(id, 3);

        Assert.False(exhausted.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, exhausted.Error.Code);
        WorkflowSnapshot snapshot = harness.Snapshot();
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(4, snapshot.Version);
        Assert.Equal(WorkflowStepState.Compensated, snapshot.Steps[0].State);
        Assert.Equal(WorkflowStepState.Failed, snapshot.Steps[1].State);
        Assert.Equal(SagaStepPhase.Reserve, snapshot.Steps[1].FailurePhase);
        Assert.Equal(2, snapshot.Steps[1].Attempts);
        Assert.Equal(1, compA.CompensateCalls);
        Assert.Equal(0, compB.CompensateCalls);
        Assert.Equal(2, stepB.ReserveCalls);
    }

    [Fact]
    public void Advance_CompensationFailure_MarksManualInterventionAndRetryCompensationResumes()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        FakeSagaStepExecutor stepC = harness.AddStep("c");
        stepA.Reservation = new ReservationToken(new StableId(0x55, 1));
        stepB.Reservation = new ReservationToken(new StableId(0x55, 2));
        stepC.Reservation = new ReservationToken(new StableId(0x55, 3));
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.a-commit")];
        FakeCompensationExecutor compA = harness.AddComp("a");
        FakeCompensationExecutor compB = harness.AddComp("b");
        FakeCompensationExecutor compC = harness.AddComp("c");
        compA.CompensationLedgerSequence = 33;
        compA.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp-a")];
        compB.CompensationLedgerSequence = 32;
        compB.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp-b")];
        compB.FailCompensateCount = 1;
        compC.CompensationLedgerSequence = 31;
        compC.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp-c")];
        SagaTestData.SetFailures(stepC, commit: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(
            id,
            CompensatePolicy,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b"),
            SagaHarness.Def("s3", "c")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 2).IsSuccess);

        Result<WorkflowSnapshot> failed = harness.Coordinator.Advance(id, 3);

        Assert.False(failed.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, failed.Error.Code);
        Assert.Equal("Injected compensation failure", failed.Error.Message);
        WorkflowSnapshot manual = harness.Snapshot();
        Assert.Equal(WorkflowState.ManualIntervention, manual.State);
        Assert.Equal(4, manual.Version);
        Assert.Equal(SagaFailureAction.Compensate, manual.RollbackMode);
        Assert.Equal(new GsrError(ErrorCode.DomainRejected, "Injected step failure"), manual.FailureError);
        Assert.Equal(new GsrError(ErrorCode.IoFailure, "Injected compensation failure"), manual.LastError);
        Assert.Equal(31, manual.CompensationLedgerSequence);
        Assert.Equal(
            [
                WorkflowStepState.CompensationPending,
                WorkflowStepState.CompensationFailed,
                WorkflowStepState.Compensated,
            ],
            manual.Steps.Select(step => step.State).ToArray());
        Assert.Equal(1, manual.Steps[1].CompensationAttempts);
        Assert.Equal(new GsrError(ErrorCode.IoFailure, "Injected compensation failure"), manual.Steps[1].CompensationError);
        Assert.Equal(SagaFailureAction.Compensate, manual.Steps[1].PendingRollbackAction);
        Assert.Equal(1, manual.Steps[2].CompensationAttempts);
        Assert.Equal(1, compC.CompensateCalls);
        Assert.Equal(1, compB.CompensateCalls);
        Assert.Equal(0, compA.CompensateCalls);
        Assert.Equal(
            [new EventTypeId("gsr.test.a-commit"), new EventTypeId("gsr.test.comp-c")],
            harness.Outbox.Enumerate().Value.Select(entry => entry.EventType).ToArray());

        Result<WorkflowSnapshot> retried = harness.Coordinator.RetryCompensation(id, 4);

        Assert.True(retried.IsSuccess);
        WorkflowSnapshot completed = retried.Value;
        Assert.Equal(WorkflowState.Compensated, completed.State);
        Assert.Equal(5, completed.Version);
        Assert.Equal(33, completed.CompensationLedgerSequence);
        Assert.All(completed.Steps, step =>
        {
            Assert.Equal(WorkflowStepState.Compensated, step.State);
            Assert.Null(step.PendingRollbackAction);
            Assert.Null(step.CompensationError);
        });
        Assert.Equal([1, 2, 1], completed.Steps.Select(step => step.CompensationAttempts).ToArray());
        Assert.Equal(1, compC.CompensateCalls);
        Assert.Equal(2, compB.CompensateCalls);
        Assert.Equal(1, compA.CompensateCalls);
        Assert.Equal(
            [
                "c:compensate:gsr.test.step.s3:1",
                "b:compensate:gsr.test.step.s2:1",
                "b:compensate:gsr.test.step.s2:2",
                "a:compensate:gsr.test.step.s1:1",
            ],
            harness.Calls.Where(call => call.Contains(":compensate:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(
            [
                new EventTypeId("gsr.test.a-commit"),
                new EventTypeId("gsr.test.comp-c"),
                new EventTypeId("gsr.test.comp-b"),
                new EventTypeId("gsr.test.comp-a"),
            ],
            harness.Outbox.Enumerate().Value.Select(entry => entry.EventType).ToArray());
        Assert.Equal([1L, 2L, 3L, 4L],
            harness.Outbox.Enumerate().Value.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(completed.FailureError, completed.LastError);
    }

    [Fact]
    public void Advance_CommitFailure_DoesNotEnqueueCommitOutboxIntent()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        stepA.Reservation = null;
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.commit-should-not-exist")];
        _ = harness.AddComp("a");
        SagaTestData.SetFailures(stepA, commit: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.Advance(id, 1);

        Assert.False(result.IsSuccess);
        Assert.Empty(harness.Outbox.Enumerate().Value);
        Assert.Equal(WorkflowState.Compensated, harness.Snapshot().State);
    }

    [Fact]
    public void RecordReceipt_Accepted_CommitsStepAcksOutboxAndDuplicateIsIdempotent()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        FakeSagaStepExecutor stepC = harness.AddStep("c");
        stepB.AwaitingReceipt = true;
        stepB.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.delivery-request", payload: new byte[] { 0xD1 })];
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(
            id,
            null,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b"),
            SagaHarness.Def("s3", "c")).IsSuccess);
        harness.Tick.CurrentTick = 1;
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);
        harness.Tick.CurrentTick = 2;
        Result<WorkflowSnapshot> waiting = harness.Coordinator.Advance(id, 2);
        Assert.True(waiting.IsSuccess);
        Assert.Equal(WorkflowState.AwaitingReceipt, waiting.Value.State);
        Assert.Equal(WorkflowStepState.AwaitingReceipt, waiting.Value.Steps[1].State);
        OutboxEntry requestEntry = Assert.Single(harness.Outbox.Enumerate().Value);
        Assert.Equal(OutboxStatus.Pending, requestEntry.Status);
        Assert.Equal(requestEntry.OutboxId, waiting.Value.Steps[1].RequestOutboxId);
        Assert.Equal(requestEntry.OutboxId, waiting.Value.Steps[1].OutboxIds[0]);

        harness.Tick.CurrentTick = 20;
        ExternalReceipt receipt = SagaTestData.Receipt("receipt-1");
        Result<WorkflowSnapshot> accepted = harness.Coordinator.RecordReceipt(
            id,
            waiting.Value.Steps[1].StepId,
            3,
            receipt);

        Assert.True(accepted.IsSuccess);
        WorkflowSnapshot afterAccept = accepted.Value;
        Assert.Equal(WorkflowState.InProgress, afterAccept.State);
        Assert.Equal(4, afterAccept.Version);
        Assert.Equal(WorkflowStepState.Committed, afterAccept.Steps[1].State);
        Assert.Equal(receipt.ReceiptId, afterAccept.Steps[1].ExternalReceipt!.ReceiptId);
        OutboxEntry acked = harness.Outbox.Get(requestEntry.OutboxId).Value;
        Assert.Equal(OutboxStatus.Acked, acked.Status);
        Assert.Equal(20, acked.AckedTick);
        Assert.Equal(receipt.ReceiptId, acked.ReceiptId);

        harness.Tick.CurrentTick = 30;
        Result<WorkflowSnapshot> duplicate = harness.Coordinator.RecordReceipt(
            id,
            waiting.Value.Steps[1].StepId,
            4,
            receipt);

        Assert.True(duplicate.IsSuccess);
        Assert.Equal(afterAccept.Version, duplicate.Value.Version);
        SagaTestData.AssertWorkflowEquivalent(afterAccept, duplicate.Value);
        OutboxEntry stillAcked = harness.Outbox.Get(requestEntry.OutboxId).Value;
        Assert.Equal(20, stillAcked.AckedTick);
        Assert.Equal(1, stepB.PrepareCalls);
        Assert.Equal(1, stepB.ReserveCalls);
        Assert.Equal(1, stepB.CommitCalls);
        Assert.Single(harness.Outbox.Enumerate().Value);

        harness.Tick.CurrentTick = 31;
        Result<WorkflowSnapshot> conflict = harness.Coordinator.RecordReceipt(
            id,
            waiting.Value.Steps[1].StepId,
            4,
            SagaTestData.Receipt("receipt-2"));

        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, conflict.Error.Code);

        Result<WorkflowSnapshot> completed = harness.Coordinator.Advance(id, 4);

        Assert.True(completed.IsSuccess);
        Assert.Equal(WorkflowState.Completed, completed.Value.State);
        Assert.Equal(5, completed.Value.Version);
        Assert.Equal(1, stepC.CommitCalls);
        Assert.Equal(1, stepA.CommitCalls);
    }

    [Fact]
    public void RecordReceipt_RejectedWithCompensatePolicy_RollsBackAndDuplicateDoesNotRepeatEffects()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        stepB.AwaitingReceipt = true;
        stepB.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.delivery-request", payload: new byte[] { 0xD1 })];
        FakeCompensationExecutor compA = harness.AddComp("a");
        FakeCompensationExecutor compB = harness.AddComp("b");
        compA.CompensationLedgerSequence = 41;
        compB.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.delivery-cancel", payload: new byte[] { 0xC1 })];
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a"), SagaHarness.Def("s2", "b")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 2).IsSuccess);
        GsrError rejection = new(ErrorCode.DomainRejected, "delivery rejected");
        ExternalReceipt receipt = SagaTestData.Receipt("receipt-rejected", accepted: false, error: rejection);

        Result<WorkflowSnapshot> result = harness.Coordinator.RecordReceipt(id, TradeStepIdsForTest.Step2, 3, receipt);

        Assert.False(result.IsSuccess);
        Assert.Equal(rejection, result.Error);
        WorkflowSnapshot snapshot = harness.Snapshot();
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(4, snapshot.Version);
        Assert.Equal(41, snapshot.CompensationLedgerSequence);
        Assert.Equal([WorkflowStepState.Compensated, WorkflowStepState.Compensated],
            snapshot.Steps.Select(step => step.State).ToArray());
        Assert.Equal(receipt.ReceiptId, snapshot.Steps[1].ExternalReceipt!.ReceiptId);
        Assert.False(snapshot.Steps[1].ExternalReceipt!.Accepted);
        Assert.Equal(rejection, snapshot.Steps[1].LastError);
        Assert.Equal(1, compA.CompensateCalls);
        Assert.Equal(1, compB.CompensateCalls);
        IReadOnlyList<OutboxEntry> outbox = harness.Outbox.Enumerate().Value;
        Assert.Equal(
            [new EventTypeId("gsr.test.delivery-request"), new EventTypeId("gsr.test.delivery-cancel")],
            outbox.Select(entry => entry.EventType).ToArray());
        Assert.Equal([1L, 2L], outbox.Select(entry => entry.Sequence).ToArray());

        Result<WorkflowSnapshot> duplicate = harness.Coordinator.RecordReceipt(id, TradeStepIdsForTest.Step2, 4, receipt);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(rejection, duplicate.Error);
        Assert.Equal(4, harness.Snapshot().Version);
        Assert.Equal(1, compA.CompensateCalls);
        Assert.Equal(1, compB.CompensateCalls);
        Assert.Equal(2, harness.Outbox.Enumerate().Value.Count);
    }

    [Fact]
    public void RecordReceipt_OnStepNotAwaitingReceipt_ReturnsInvalidStateFailure()
    {
        SagaHarness harness = new();
        _ = harness.AddStep("a");
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.RecordReceipt(
            id,
            TradeStepIdsForTest.Step1,
            2,
            SagaTestData.Receipt("receipt-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(2, harness.Snapshot().Version);
    }

    [Fact]
    public void Advance_StaleExpectedVersion_ReturnsConcurrencyConflictWithoutMutation()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a"), SagaHarness.Def("s2", "b")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);
        int prepareCalls = stepA.PrepareCalls;

        Result<WorkflowSnapshot> stale = harness.Coordinator.Advance(id, 1);

        Assert.False(stale.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, stale.Error.Code);
        Assert.Equal(2, harness.Snapshot().Version);
        Assert.Equal(prepareCalls, stepA.PrepareCalls);
    }

    [Fact]
    public async Task Advance_ConcurrentSameExpectedVersion_OnlyOneSucceedsAndExecutesStepOnce()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a"), SagaHarness.Def("s2", "b")).IsSuccess);
        using ManualResetEventSlim start = new(false);
        Task<Result<WorkflowSnapshot>> first = Task.Run(() =>
        {
            start.Wait();
            return harness.Coordinator.Advance(id, 1);
        });
        Task<Result<WorkflowSnapshot>> second = Task.Run(() =>
        {
            start.Wait();
            return harness.Coordinator.Advance(id, 1);
        });

        start.Set();
        Result<WorkflowSnapshot>[] results = await Task.WhenAll(first, second);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(1, results.Count(result => !result.IsSuccess && result.Error.Code == ErrorCode.ConcurrencyConflict));
        Assert.Equal(1, stepA.CommitCalls);
        Assert.Equal(2, harness.Snapshot().Version);
        Assert.Equal(WorkflowStepState.Committed, harness.Snapshot().Steps[0].State);
    }

    [Fact]
    public void Advance_CompletedWorkflow_ReturnsSameSnapshotWithoutAdditionalEffects()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.event")];
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);
        WorkflowSnapshot before = harness.Snapshot();
        int outboxCount = harness.Outbox.Enumerate().Value.Count;
        int commitCalls = stepA.CommitCalls;

        Result<WorkflowSnapshot> repeated = harness.Coordinator.Advance(id, before.Version);

        Assert.True(repeated.IsSuccess);
        SagaTestData.AssertWorkflowEquivalent(before, repeated.Value);
        Assert.Equal(commitCalls, stepA.CommitCalls);
        Assert.Equal(outboxCount, harness.Outbox.Enumerate().Value.Count);
    }

    [Fact]
    public void Advance_FailureOnOneWorkflow_DoesNotMutateUnrelatedWorkflow()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        _ = harness.AddComp("a");
        _ = harness.AddComp("b");
        SagaTestData.SetFailures(stepA, prepare: 1);
        WorkflowId firstId = SagaTestData.WorkflowId(1);
        WorkflowId secondId = SagaTestData.WorkflowId(2);
        Assert.True(harness.Start(firstId, null, SagaHarness.Def("s1", "a")).IsSuccess);
        Assert.True(harness.Start(secondId, null, SagaHarness.Def("s2", "b")).IsSuccess);

        Result<WorkflowSnapshot> failed = harness.Coordinator.Advance(firstId, 1);

        Assert.False(failed.IsSuccess);
        WorkflowSnapshot failedSnapshot = harness.Coordinator.ReadSnapshot(firstId).Value;
        WorkflowSnapshot unrelated = harness.Coordinator.ReadSnapshot(secondId).Value;
        Assert.Equal(WorkflowState.Failed, failedSnapshot.State);
        Assert.Equal(2, failedSnapshot.Version);
        Assert.Equal(WorkflowState.Created, unrelated.State);
        Assert.Equal(1, unrelated.Version);
        Assert.Equal(WorkflowStepState.Pending, unrelated.Steps[0].State);
        Assert.Equal(0, stepB.PrepareCalls);
        Assert.Empty(harness.Outbox.Enumerate().Value);

        Result<WorkflowSnapshot> second = harness.Coordinator.Advance(secondId, 1);

        Assert.True(second.IsSuccess);
        Assert.Equal(WorkflowState.Completed, second.Value.State);
        Assert.Equal(2, second.Value.Version);
        Assert.Equal(1, stepB.CommitCalls);
    }

    [Fact]
    public async Task Start_ConcurrentSameWorkflowId_OnlyOneSucceeds()
    {
        SagaHarness harness = new();
        WorkflowId id = SagaTestData.WorkflowId();
        WorkflowPlan plan = SagaTestData.Plan(id, null, SagaHarness.Def("s1", "a"));
        using ManualResetEventSlim start = new(false);
        Task<Result<WorkflowSnapshot>> first = Task.Run(() =>
        {
            start.Wait();
            return harness.Coordinator.Start(plan, 0);
        });
        Task<Result<WorkflowSnapshot>> second = Task.Run(() =>
        {
            start.Wait();
            return harness.Coordinator.Start(plan, 0);
        });

        start.Set();
        Result<WorkflowSnapshot>[] results = await Task.WhenAll(first, second);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(1, results.Count(result => !result.IsSuccess && result.Error.Code == ErrorCode.DuplicateIdentity));
        Assert.Equal(1, harness.Coordinator.ReadSnapshot(id).Value.Version);
    }

    [Fact]
    public void Advance_ReleaseFailure_MarksManualInterventionAndRetryFinishesWithFailedWorkflow()
    {
        SagaHarness harness = new();
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        stepA.FailReleaseCount = 1;
        stepA.FailureCode = ErrorCode.IoFailure;
        stepA.FailureMessage = "Injected release failure";
        SagaTestData.SetFailures(stepB, reserve: 1);
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(
            id,
            null,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b", SagaFailurePolicy.Release)).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> failed = harness.Coordinator.Advance(id, 2);

        Assert.False(failed.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, failed.Error.Code);
        Assert.Equal("Injected release failure", failed.Error.Message);
        WorkflowSnapshot manual = harness.Snapshot();
        Assert.Equal(WorkflowState.ManualIntervention, manual.State);
        Assert.Equal(3, manual.Version);
        Assert.Equal(new GsrError(ErrorCode.DomainRejected, "Injected step failure"), manual.FailureError);
        Assert.Equal(new GsrError(ErrorCode.IoFailure, "Injected release failure"), manual.LastError);
        Assert.Equal(WorkflowStepState.CompensationFailed, manual.Steps[0].State);
        Assert.Equal(SagaFailureAction.Release, manual.Steps[0].PendingRollbackAction);
        Assert.Equal(1, manual.Steps[0].CompensationAttempts);
        Assert.Equal(WorkflowStepState.Failed, manual.Steps[1].State);

        Result<WorkflowSnapshot> retried = harness.Coordinator.RetryCompensation(id, 3);

        Assert.True(retried.IsSuccess);
        WorkflowSnapshot finished = retried.Value;
        Assert.Equal(WorkflowState.Failed, finished.State);
        Assert.Equal(4, finished.Version);
        Assert.Equal(WorkflowStepState.Released, finished.Steps[0].State);
        Assert.Equal(WorkflowStepState.Failed, finished.Steps[1].State);
        Assert.Equal(2, finished.Steps[0].CompensationAttempts);
        Assert.Equal(0, finished.CompensationLedgerSequence);
        Assert.Empty(harness.Outbox.Enumerate().Value);
    }

    [Fact]
    public void RetryCompensation_OnCompletedWorkflow_ReturnsInvalidStateFailure()
    {
        SagaHarness harness = new();
        _ = harness.AddStep("a");
        WorkflowId id = SagaTestData.WorkflowId();
        Assert.True(harness.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);
        Assert.True(harness.Coordinator.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> result = harness.Coordinator.RetryCompensation(id, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    private static class TradeStepIdsForTest
    {
        public static readonly WorkflowStepId Step1 = new("gsr.test.step.s1");

        public static readonly WorkflowStepId Step2 = new("gsr.test.step.s2");
    }
}

internal static class SagaHarnessExtensions
{
    public static WorkflowSnapshot Snapshot(this SagaHarness harness)
    {
        Result<WorkflowSnapshot> snapshot = harness.Coordinator.ReadSnapshot(SagaTestData.WorkflowId());
        if (!snapshot.IsSuccess)
        {
            throw new InvalidOperationException(snapshot.Error.Message);
        }

        return snapshot.Value;
    }
}
