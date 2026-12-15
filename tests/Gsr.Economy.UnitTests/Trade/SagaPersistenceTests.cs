using System.Runtime.InteropServices;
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

public sealed class SagaPersistenceTests
{
    private static readonly SagaWorkflowPolicy CompensatePolicy = new(
        SagaFailurePolicy.Compensate,
        SagaFailureAction.Compensate);

    [Fact]
    public void ExportRestore_AfterEachStep_ContinuesEquivalentToUninterruptedRun()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        WorkflowStepDefinition[] definitions =
        [
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b"),
            SagaHarness.Def("s3", "c"),
        ];

        SagaHarness reference = new();
        reference.Tick.CurrentTick = 10;
        ConfigureSimpleSteps(reference);
        Assert.True(reference.Start(id, null, definitions).IsSuccess);
        for (int expectedVersion = 1; expectedVersion <= 3; expectedVersion++)
        {
            Assert.True(reference.Coordinator.Advance(id, expectedVersion).IsSuccess);
        }

        WorkflowSnapshot expectedSnapshot = reference.Snapshot();
        OutboxStoreSnapshot expectedOutbox = reference.Outbox.ExportSnapshot().Value;

        SagaHarness current = new();
        current.Tick.CurrentTick = 10;
        ConfigureSimpleSteps(current);
        Assert.True(current.Start(id, null, definitions).IsSuccess);
        for (int step = 0; step < definitions.Length; step++)
        {
            WorkflowSnapshot exportedWorkflow = current.Snapshot();
            OutboxStoreSnapshot exportedOutbox = current.Outbox.ExportSnapshot().Value;
            SagaHarness restored = SagaHarness.Restore(
                exportedWorkflow,
                exportedOutbox,
                10,
                ConfigureSimpleSteps);
            SagaTestData.AssertWorkflowEquivalent(exportedWorkflow, restored.Snapshot());
            SagaTestData.AssertOutboxStoreEquivalent(exportedOutbox, restored.Outbox.ExportSnapshot().Value);
            Result<WorkflowSnapshot> advanced = restored.Coordinator.Advance(id, exportedWorkflow.Version);
            Assert.True(advanced.IsSuccess);
            current = restored;
        }

        SagaTestData.AssertWorkflowEquivalent(expectedSnapshot, current.Snapshot());
        SagaTestData.AssertOutboxStoreEquivalent(expectedOutbox, current.Outbox.ExportSnapshot().Value);
    }

    [Fact]
    public void ExportRestore_MidAwaitingReceipt_AcceptsReceiptAndCompletesEquivalentToUninterrupted()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        WorkflowStepDefinition[] definitions =
        [
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b"),
            SagaHarness.Def("s3", "c"),
        ];
        ExternalReceipt receipt = SagaTestData.Receipt("receipt-1", payload: new byte[] { 0x77 });

        SagaHarness reference = new();
        reference.Tick.CurrentTick = 10;
        ConfigureReceiptSteps(reference);
        Assert.True(reference.Start(id, null, definitions).IsSuccess);
        Assert.True(reference.Coordinator.Advance(id, 1).IsSuccess);
        Assert.True(reference.Coordinator.Advance(id, 2).IsSuccess);
        reference.Tick.CurrentTick = 20;
        Assert.True(reference.Coordinator.RecordReceipt(id, Step2Id, 3, receipt).IsSuccess);
        Assert.True(reference.Coordinator.Advance(id, 4).IsSuccess);

        SagaHarness interrupted = new();
        interrupted.Tick.CurrentTick = 10;
        ConfigureReceiptSteps(interrupted);
        Assert.True(interrupted.Start(id, null, definitions).IsSuccess);
        Assert.True(interrupted.Coordinator.Advance(id, 1).IsSuccess);
        Assert.True(interrupted.Coordinator.Advance(id, 2).IsSuccess);
        WorkflowSnapshot waitingSnapshot = interrupted.Snapshot();
        Assert.Equal(WorkflowState.AwaitingReceipt, waitingSnapshot.State);
        OutboxStoreSnapshot waitingOutbox = interrupted.Outbox.ExportSnapshot().Value;

        SagaHarness restored = SagaHarness.Restore(waitingSnapshot, waitingOutbox, 20, ConfigureReceiptSteps);
        SagaTestData.AssertWorkflowEquivalent(waitingSnapshot, restored.Snapshot());
        Assert.True(restored.Coordinator.RecordReceipt(id, Step2Id, 3, receipt).IsSuccess);
        Result<WorkflowSnapshot> duplicate = restored.Coordinator.RecordReceipt(id, Step2Id, 4, receipt);
        Assert.True(duplicate.IsSuccess);
        Assert.Equal(4, duplicate.Value.Version);
        Assert.True(restored.Coordinator.Advance(id, 4).IsSuccess);

        SagaTestData.AssertWorkflowEquivalent(reference.Snapshot(), restored.Snapshot());
        SagaTestData.AssertOutboxStoreEquivalent(
            reference.Outbox.ExportSnapshot().Value,
            restored.Outbox.ExportSnapshot().Value);
    }

    [Fact]
    public void ExportRestore_ManualIntervention_RetryCompensationCompletesEquivalentToUninterrupted()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        WorkflowStepDefinition[] definitions =
        [
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b"),
            SagaHarness.Def("s3", "c"),
        ];

        SagaHarness reference = new();
        reference.Tick.CurrentTick = 5;
        ConfigureManualInterventionScenario(reference);
        Assert.True(reference.Start(id, CompensatePolicy, definitions).IsSuccess);
        Assert.True(reference.Coordinator.Advance(id, 1).IsSuccess);
        Assert.True(reference.Coordinator.Advance(id, 2).IsSuccess);
        Result<WorkflowSnapshot> referenceFailed = reference.Coordinator.Advance(id, 3);
        Assert.False(referenceFailed.IsSuccess);
        Assert.Equal(WorkflowState.ManualIntervention, reference.Snapshot().State);
        Result<WorkflowSnapshot> referenceRetried = reference.Coordinator.RetryCompensation(id, 4);
        Assert.True(referenceRetried.IsSuccess);
        Assert.Equal(WorkflowState.Compensated, reference.Snapshot().State);

        SagaHarness interrupted = new();
        interrupted.Tick.CurrentTick = 5;
        ConfigureManualInterventionScenario(interrupted);
        Assert.True(interrupted.Start(id, CompensatePolicy, definitions).IsSuccess);
        Assert.True(interrupted.Coordinator.Advance(id, 1).IsSuccess);
        Assert.True(interrupted.Coordinator.Advance(id, 2).IsSuccess);
        Result<WorkflowSnapshot> interruptedFailed = interrupted.Coordinator.Advance(id, 3);
        Assert.False(interruptedFailed.IsSuccess);
        WorkflowSnapshot manualSnapshot = interrupted.Snapshot();
        Assert.Equal(WorkflowState.ManualIntervention, manualSnapshot.State);
        OutboxStoreSnapshot manualOutbox = interrupted.Outbox.ExportSnapshot().Value;

        SagaHarness restored = SagaHarness.Restore(
            manualSnapshot,
            manualOutbox,
            5,
            ConfigureManualInterventionScenarioWithoutInitialFaults);
        SagaTestData.AssertWorkflowEquivalent(manualSnapshot, restored.Snapshot());
        Result<WorkflowSnapshot> retried = restored.Coordinator.RetryCompensation(id, manualSnapshot.Version);

        Assert.True(retried.IsSuccess);
        SagaTestData.AssertWorkflowEquivalent(reference.Snapshot(), restored.Snapshot());
        SagaTestData.AssertOutboxStoreEquivalent(
            reference.Outbox.ExportSnapshot().Value,
            restored.Outbox.ExportSnapshot().Value);
    }

    [Fact]
    public void RestoreSnapshot_PreparedState_ResumesFromReserveWithoutRepeatingPrepare()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        WorkflowStepDefinition definition = SagaHarness.Def("s1", "a");
        SagaHarness source = new();
        ConfigureSimpleSteps(source);
        Assert.True(source.Start(id, null, definition).IsSuccess);
        WorkflowSnapshot created = source.Snapshot();
        WorkflowStepRecord preparedStep = created.Steps[0] with
        {
            State = WorkflowStepState.Prepared,
            Attempts = 1,
        };
        WorkflowSnapshot prepared = created with
        {
            State = WorkflowState.InProgress,
            Version = 2,
            Steps = [preparedStep],
        };
        FakeSagaStepExecutor? restoredExecutor = null;

        SagaHarness restored = SagaHarness.Restore(
            prepared,
            source.Outbox.ExportSnapshot().Value,
            0,
            harness => restoredExecutor = harness.AddStep("a"));

        Result<WorkflowSnapshot> result = restored.Coordinator.Advance(id, 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(WorkflowState.Completed, result.Value.State);
        Assert.Equal(3, result.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, result.Value.Steps[0].State);
        Assert.NotNull(restoredExecutor);
        Assert.Equal(0, restoredExecutor!.PrepareCalls);
        Assert.Equal(1, restoredExecutor.ReserveCalls);
        Assert.Equal(1, restoredExecutor.CommitCalls);
    }

    [Fact]
    public void RestoreSnapshot_ReservedState_ResumesFromCommitWithPersistedReservation()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        WorkflowStepDefinition definition = SagaHarness.Def("s1", "a");
        ReservationToken token = new(new StableId(0x77, 0x88));
        SagaHarness source = new();
        ConfigureSimpleSteps(source);
        Assert.True(source.Start(id, null, definition).IsSuccess);
        WorkflowSnapshot created = source.Snapshot();
        WorkflowStepRecord reservedStep = created.Steps[0] with
        {
            State = WorkflowStepState.Reserved,
            Attempts = 1,
            Reservation = token,
        };
        WorkflowSnapshot reserved = created with
        {
            State = WorkflowState.InProgress,
            Version = 2,
            Steps = [reservedStep],
        };
        FakeSagaStepExecutor? restoredExecutor = null;

        SagaHarness restored = SagaHarness.Restore(
            reserved,
            source.Outbox.ExportSnapshot().Value,
            0,
            harness => restoredExecutor = harness.AddStep("a"));

        Result<WorkflowSnapshot> result = restored.Coordinator.Advance(id, 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(WorkflowState.Completed, result.Value.State);
        Assert.Equal(WorkflowStepState.Committed, result.Value.Steps[0].State);
        Assert.NotNull(restoredExecutor);
        Assert.Equal(0, restoredExecutor!.PrepareCalls);
        Assert.Equal(0, restoredExecutor.ReserveCalls);
        Assert.Equal(1, restoredExecutor.CommitCalls);
        Assert.Equal(token, restoredExecutor.LastCommitContext!.Reservation);
    }

    [Fact]
    public void RestoreSnapshot_PayloadsAndCollections_AreCopiedDefensively()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        byte[] input = [0x11, 0x22];
        WorkflowStepDefinition definition = SagaTestData.Step("s1", "a", "key-s1", input: input);
        SagaHarness harness = new();
        ConfigureSimpleSteps(harness);
        Assert.True(harness.Start(id, null, definition).IsSuccess);

        input[0] = 0x99;

        Assert.Equal(new byte[] { 0x11, 0x22 }, harness.Snapshot().Steps[0].Definition.InputPayload.ToArray());
        WorkflowSnapshot exported = harness.Snapshot();
        Assert.True(MemoryMarshal.TryGetArray(exported.Steps[0].Definition.InputPayload, out ArraySegment<byte> segment));
        segment.Array![segment.Offset] = 0x88;
        Assert.Equal(new byte[] { 0x11, 0x22 }, harness.Snapshot().Steps[0].Definition.InputPayload.ToArray());

        SagaHarness restored = new();
        Assert.True(restored.Coordinator.RestoreSnapshot(exported).IsSuccess);
        segment.Array[segment.Offset] = 0x77;
        Assert.Equal(new byte[] { 0x88, 0x22 }, restored.Snapshot().Steps[0].Definition.InputPayload.ToArray());
    }

    [Fact]
    public void RestoreSnapshot_InvalidSnapshots_ReturnExplicitValidationFailures()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        SagaHarness source = new();
        ConfigureSimpleSteps(source);
        Assert.True(source.Start(id, null, SagaHarness.Def("s1", "a")).IsSuccess);
        WorkflowSnapshot valid = source.Snapshot();

        SagaHarness target = new();
        Result<Unit> nullResult = target.Coordinator.RestoreSnapshot(null);
        WorkflowStepRecord duplicateStep = valid.Steps[0] with
        {
            Definition = valid.Steps[0].Definition with { IdempotencyKey = new IdempotencyKey("other-key") },
        };
        Result<Unit> duplicateResult = target.Coordinator.RestoreSnapshot(valid with
        {
            Steps = [valid.Steps[0], duplicateStep],
        });
        Result<Unit> versionResult = target.Coordinator.RestoreSnapshot(valid with { Version = 0 });
        Result<Unit> compensationResult = target.Coordinator.RestoreSnapshot(valid with
        {
            Steps = [valid.Steps[0] with
            {
                State = WorkflowStepState.CompensationPending,
                PendingRollbackAction = null,
            }],
        });

        Assert.False(nullResult.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullResult.Error.Code);
        Assert.False(duplicateResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, duplicateResult.Error.Code);
        Assert.False(versionResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, versionResult.Error.Code);
        Assert.False(compensationResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, compensationResult.Error.Code);
        Assert.False(target.Coordinator.ReadSnapshot(id).IsSuccess);

        Result<Unit> existing = target.Coordinator.RestoreSnapshot(valid);
        Assert.True(existing.IsSuccess);
        Result<Unit> duplicateId = target.Coordinator.RestoreSnapshot(valid);
        Assert.False(duplicateId.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicateId.Error.Code);
        Result<Unit> sourceDuplicate = source.Coordinator.RestoreSnapshot(valid);
        Assert.False(sourceDuplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, sourceDuplicate.Error.Code);
    }

    [Fact]
    public void LinkInboxConsumption_PersistsAssociationAndDuplicateIsIdempotent()
    {
        WorkflowId id = SagaTestData.WorkflowId();
        SagaHarness harness = new();
        ConfigureSimpleSteps(harness);
        Assert.True(harness.Start(
            id,
            null,
            SagaHarness.Def("s1", "a"),
            SagaHarness.Def("s2", "b")).IsSuccess);
        InboxDedupeKey key = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(1, 2))),
            new IdempotencyKey("consume-key"));

        Result<WorkflowSnapshot> linked = harness.Coordinator.LinkInboxConsumption(
            id,
            new WorkflowStepId("gsr.test.step.s1"),
            1,
            key);

        Assert.True(linked.IsSuccess);
        Assert.Equal(2, linked.Value.Version);
        Assert.Equal([key], linked.Value.Steps[0].InboxKeys.ToArray());
        Result<WorkflowSnapshot> repeated = harness.Coordinator.LinkInboxConsumption(
            id,
            new WorkflowStepId("gsr.test.step.s1"),
            2,
            key);
        Assert.True(repeated.IsSuccess);
        Assert.Equal(2, repeated.Value.Version);
        Assert.Single(repeated.Value.Steps[0].InboxKeys);
        Result<WorkflowSnapshot> otherStep = harness.Coordinator.LinkInboxConsumption(
            id,
            new WorkflowStepId("gsr.test.step.s2"),
            2,
            key);
        Assert.False(otherStep.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, otherStep.Error.Code);

        WorkflowSnapshot exported = harness.Snapshot();
        SagaHarness restored = SagaHarness.Restore(
            exported,
            harness.Outbox.ExportSnapshot().Value,
            0,
            ConfigureSimpleSteps);
        SagaTestData.AssertWorkflowEquivalent(exported, restored.Snapshot());
        Assert.Equal([key], restored.Snapshot().Steps[0].InboxKeys.ToArray());
    }

    private static readonly WorkflowStepId Step2Id = new("gsr.test.step.s2");

    private static void ConfigureSimpleSteps(SagaHarness harness)
    {
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.a", payload: new byte[] { 0x0A })];
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        stepB.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.b", payload: new byte[] { 0x0B })];
        FakeSagaStepExecutor stepC = harness.AddStep("c");
        stepC.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.c", payload: new byte[] { 0x0C })];
    }

    private static void ConfigureReceiptSteps(SagaHarness harness)
    {
        FakeSagaStepExecutor stepA = harness.AddStep("a");
        stepA.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.a", payload: new byte[] { 0x0A })];
        FakeSagaStepExecutor stepB = harness.AddStep("b");
        stepB.AwaitingReceipt = true;
        stepB.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.delivery-request", payload: new byte[] { 0xD1 })];
        FakeSagaStepExecutor stepC = harness.AddStep("c");
        stepC.CommitOutboxIntents = [SagaTestData.Intent("gsr.test.c", payload: new byte[] { 0x0C })];
    }

    private static void ConfigureManualInterventionScenario(SagaHarness harness)
    {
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
    }

    private static void ConfigureManualInterventionScenarioWithoutInitialFaults(SagaHarness harness)
    {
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
        compC.CompensationLedgerSequence = 31;
        compC.CompensationOutboxIntents = [SagaTestData.Intent("gsr.test.comp-c")];
    }
}
