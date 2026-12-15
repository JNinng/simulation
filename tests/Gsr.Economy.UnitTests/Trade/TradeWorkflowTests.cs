using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Gsr.Domains.Economy.Outbox;
using Gsr.Domains.Economy.Trade;
using Gsr.Economy.UnitTests.Inventory;
using Xunit;

namespace Gsr.Economy.UnitTests.Trade;

public sealed class TradeWorkflowTests
{
    [Fact]
    public void BuildPlan_ValidTradeRequest_ProducesStableSixStepPlanWithSchemasAndPolicies()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();

        Result<WorkflowPlan> result = environment.Workflow.BuildPlan(request);

        Assert.True(result.IsSuccess);
        WorkflowPlan plan = result.Value;
        Assert.Equal(request.WorkflowId, plan.Id);
        Assert.Equal(InventoryTestData.World, plan.WorldId);
        Assert.Equal(TradeWorkflowSchemas.Definition, plan.DefinitionSchema);
        Assert.Equal(TradeWorkflowSchemas.DefinitionVersion, plan.DefinitionSchemaVersion);
        Assert.Equal(SagaFailureAction.Compensate, plan.Policy.DefaultStepPolicy.Action);
        Assert.Equal(SagaFailureAction.Compensate, plan.Policy.ExhaustedRetryAction);
        Assert.Equal(
            [
                TradeStepIds.BuyerReserve,
                TradeStepIds.SellerReserve,
                TradeStepIds.Delivery,
                TradeStepIds.CommitBuyer,
                TradeStepIds.CommitSeller,
                TradeStepIds.TradeCompleted,
            ],
            plan.Steps.Select(step => step.StepId).ToArray());
        Assert.Equal(
            [
                TradeStepKinds.ReserveInventory,
                TradeStepKinds.ReserveInventory,
                TradeStepKinds.ExternalDelivery,
                TradeStepKinds.CommitInventory,
                TradeStepKinds.CommitInventory,
                TradeStepKinds.EmitTradeCompleted,
            ],
            plan.Steps.Select(step => step.Kind).ToArray());
        Assert.Equal(
            [
                TradeCompensationActions.ReleaseBuyerReservation,
                TradeCompensationActions.ReleaseSellerReservation,
                TradeCompensationActions.CancelDelivery,
                TradeCompensationActions.ReverseBuyerCommit,
                TradeCompensationActions.ReverseSellerCommit,
                TradeCompensationActions.RetractTradeCompleted,
            ],
            plan.Steps.Select(step => step.CompensationActionId).ToArray());
        Assert.Equal(
            [
                SagaFailureAction.Release,
                SagaFailureAction.Release,
                SagaFailureAction.Compensate,
                SagaFailureAction.Compensate,
                SagaFailureAction.Compensate,
                SagaFailureAction.Compensate,
            ],
            plan.Steps.Select(step => step.FailurePolicy!.Action).ToArray());
        string[] suffixes = ["buyer-reserve", "seller-reserve", "delivery", "commit-buyer", "commit-seller", "trade-completed"];
        for (int index = 0; index < plan.Steps.Count; index++)
        {
            WorkflowStepDefinition step = plan.Steps[index];
            Assert.Equal(
                SagaIdempotency.Derive(request.TradeKey, suffixes[index]).Value,
                step.IdempotencyKey);
            Assert.Equal(TradeWorkflowSchemas.StepInput, step.InputSchema);
            Assert.Equal(TradeWorkflowSchemas.StepInputVersion, step.InputSchemaVersion);
            Assert.Equal(TradePayloads.EncodeTradeRequest(request).Value, step.InputPayload.ToArray());
        }

        Assert.Equal(TradeWorkflowSchemas.ReserveResult, plan.Steps[0].OutputSchema);
        Assert.Equal(TradeWorkflowSchemas.DeliveryResult, plan.Steps[2].OutputSchema);
        Assert.Equal(TradeWorkflowSchemas.CommitResult, plan.Steps[3].OutputSchema);
        Assert.Equal(TradeWorkflowSchemas.CompletedResult, plan.Steps[5].OutputSchema);

        Result<WorkflowPlan> repeated = environment.Workflow.BuildPlan(request);
        Assert.True(repeated.IsSuccess);
        Assert.Equal(
            plan.Steps.Select(step => step.IdempotencyKey).ToArray(),
            repeated.Value.Steps.Select(step => step.IdempotencyKey).ToArray());
        Assert.Equal(
            plan.Steps[0].InputPayload.ToArray(),
            repeated.Value.Steps[0].InputPayload.ToArray());
    }

    [Fact]
    public void BuildPlan_NullRequest_ReturnsInvalidArgumentFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();

        Result<WorkflowPlan> result = environment.Workflow.BuildPlan(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void BuildPlan_ZeroQuantity_ReturnsInvalidArgumentFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request(buyerQuantity: 0);

        Result<WorkflowPlan> result = environment.Workflow.BuildPlan(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void BuildPlan_MismatchedInventoryWorlds_ReturnsInvalidArgumentFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest valid = environment.Request();
        ObjectRef otherWorldSeller = InventoryTestData.CreateInventoryRef(2, InventoryTestData.OtherWorld);
        TradeRequest request = valid with { SellerInventory = otherWorldSeller };

        Result<WorkflowPlan> result = environment.Workflow.BuildPlan(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Create_DuplicateExecutorRegistration_ReturnsDuplicateIdentityFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();

        Result<TradeWorkflow> duplicate = TradeWorkflow.Create(
            environment.Coordinator,
            environment.Inventories,
            environment.Ledger);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void Start_NonZeroExpectedVersion_ReturnsConcurrencyConflictFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();

        Result<WorkflowSnapshot> result = environment.Workflow.Start(environment.Request(), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
    }

    [Fact]
    public void Start_SameRequestTwice_SecondReturnsDuplicateIdentityFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        WorkflowSnapshot before = environment.Snapshot(request.WorkflowId);

        Result<WorkflowSnapshot> second = environment.Workflow.Start(request);

        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, second.Error.Code);
        SagaTestData.AssertWorkflowEquivalent(before, environment.Snapshot(request.WorkflowId));
    }

    [Fact]
    public void RunToCompletion_FullTrade_CommitsBothReservationsAndEmitsTradeCompletedAfterCommit()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        environment.TickSource.CurrentTick = 10;
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);

        Result<WorkflowSnapshot> afterBuyerReserve = environment.Workflow.Advance(id, 1);
        Assert.True(afterBuyerReserve.IsSuccess);
        Assert.Equal(WorkflowState.InProgress, afterBuyerReserve.Value.State);
        Assert.Equal(2, afterBuyerReserve.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, afterBuyerReserve.Value.Steps[0].State);
        Assert.Equal(InventoryTestData.Amount(10), environment.BuyerState().OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(3), environment.BuyerState().Reserved[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), environment.SellerState().Reserved[InventoryTestData.Wood]);
        Assert.Empty(environment.Outbox.Enumerate().Value);

        Result<WorkflowSnapshot> afterSellerReserve = environment.Workflow.Advance(id, 2);
        Assert.True(afterSellerReserve.IsSuccess);
        Assert.Equal(3, afterSellerReserve.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, afterSellerReserve.Value.Steps[1].State);
        Assert.Equal(InventoryTestData.Amount(4), environment.SellerState().Reserved[InventoryTestData.Wood]);
        InventoryState buyerAfterReserve = environment.BuyerState();
        Assert.Equal(1, buyerAfterReserve.LedgerSequence);
        Assert.Equal(InventoryLedgerOperation.ReservationCreated, buyerAfterReserve.Ledger[0].Operation);
        Assert.Equal(
            SagaIdempotency.Derive(afterBuyerReserve.Value.Steps[0].IdempotencyKey, "reserve").Value,
            buyerAfterReserve.Ledger[0].IdempotencyKey);
        Assert.Empty(environment.Outbox.Enumerate().Value);

        Result<WorkflowSnapshot> afterDeliveryRequest = environment.Workflow.Advance(id, 3);
        Assert.True(afterDeliveryRequest.IsSuccess);
        Assert.Equal(WorkflowState.AwaitingReceipt, afterDeliveryRequest.Value.State);
        Assert.Equal(4, afterDeliveryRequest.Value.Version);
        Assert.Equal(WorkflowStepState.AwaitingReceipt, afterDeliveryRequest.Value.Steps[2].State);
        OutboxEntry deliveryEntry = Assert.Single(environment.Outbox.Enumerate().Value);
        Assert.Equal(TradeEventTypes.DeliveryRequested, deliveryEntry.EventType);
        Assert.Equal(TradeWorkflowSchemas.DeliveryRequested, deliveryEntry.Schema);
        Assert.Equal(TradeWorkflowSchemas.DeliveryRequestedVersion, deliveryEntry.SchemaVersion);
        Assert.Equal(TradeOutboxRouting.Economy, deliveryEntry.Owner);
        Assert.Equal(TradeOutboxRouting.Delivery, deliveryEntry.Target);
        Assert.Equal(OutboxStatus.Pending, deliveryEntry.Status);
        Assert.Equal(afterDeliveryRequest.Value.Steps[2].RequestOutboxId, deliveryEntry.OutboxId);
        Result<TradeRequest> decodedDelivery = TradePayloads.DecodeTradeRequest(deliveryEntry.Payload);
        Assert.True(decodedDelivery.IsSuccess);
        Assert.Equal(request, decodedDelivery.Value);

        environment.TickSource.CurrentTick = 20;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("delivery-receipt-1"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x42 });
        Result<WorkflowSnapshot> afterReceipt = environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt);
        Assert.True(afterReceipt.IsSuccess);
        Assert.Equal(WorkflowState.InProgress, afterReceipt.Value.State);
        Assert.Equal(5, afterReceipt.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, afterReceipt.Value.Steps[2].State);
        Assert.Equal(OutboxStatus.Acked, environment.Outbox.Get(deliveryEntry.OutboxId).Value.Status);
        Assert.Equal(20, environment.Outbox.Get(deliveryEntry.OutboxId).Value.AckedTick);
        Assert.Equal(receipt.ReceiptId, environment.Outbox.Get(deliveryEntry.OutboxId).Value.ReceiptId);

        Result<WorkflowSnapshot> afterCommitBuyer = environment.Workflow.Advance(id, 5);
        Assert.True(afterCommitBuyer.IsSuccess);
        Assert.Equal(6, afterCommitBuyer.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, afterCommitBuyer.Value.Steps[3].State);
        InventoryState buyerAfterCommit = environment.BuyerState();
        Assert.Equal(InventoryTestData.Amount(7), buyerAfterCommit.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), buyerAfterCommit.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(2, buyerAfterCommit.Version);
        Assert.Equal([InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationCommitted],
            buyerAfterCommit.Ledger.Select(entry => entry.Operation).ToArray());
        Assert.Equal(InventoryTestData.Amount(4), environment.SellerState().Reserved[InventoryTestData.Wood]);
        Assert.Single(environment.Outbox.Enumerate().Value);
        Assert.DoesNotContain(
            environment.Outbox.Enumerate().Value,
            entry => entry.EventType == TradeEventTypes.TradeCompleted);

        Result<WorkflowSnapshot> afterCommitSeller = environment.Workflow.Advance(id, 6);
        Assert.True(afterCommitSeller.IsSuccess);
        Assert.Equal(7, afterCommitSeller.Value.Version);
        Assert.Equal(WorkflowStepState.Committed, afterCommitSeller.Value.Steps[4].State);
        InventoryState sellerAfterCommit = environment.SellerState();
        Assert.Equal(InventoryTestData.Amount(6), sellerAfterCommit.OnHand[InventoryTestData.Wood]);
        Assert.Equal(InventoryTestData.Amount(0), sellerAfterCommit.Reserved[InventoryTestData.Wood]);
        Assert.Equal(2, sellerAfterCommit.Version);
        Assert.Single(environment.Outbox.Enumerate().Value);

        Result<WorkflowSnapshot> completed = environment.Workflow.Advance(id, 7);
        Assert.True(completed.IsSuccess);
        Assert.Equal(WorkflowState.Completed, completed.Value.State);
        Assert.Equal(8, completed.Value.Version);
        Assert.All(completed.Value.Steps, step => Assert.Equal(WorkflowStepState.Committed, step.State));
        IReadOnlyList<OutboxEntry> outbox = environment.Outbox.Enumerate().Value;
        Assert.Equal(2, outbox.Count);
        Assert.Equal([1L, 2L], outbox.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(
            [TradeEventTypes.DeliveryRequested, TradeEventTypes.TradeCompleted],
            outbox.Select(entry => entry.EventType).ToArray());
        OutboxEntry completedEntry = outbox[1];
        Assert.Equal(OutboxStatus.Pending, completedEntry.Status);
        Assert.Equal(TradeWorkflowSchemas.TradeCompleted, completedEntry.Schema);
        Assert.Equal(TradeWorkflowSchemas.TradeCompletedVersion, completedEntry.SchemaVersion);
        Assert.Equal(TradeOutboxRouting.Trade, completedEntry.Target);
        Assert.Equal(completed.Value.Steps[5].OutboxIds[0], completedEntry.OutboxId);
        Result<TradeRequest> decodedCompleted = TradePayloads.DecodeTradeRequest(completedEntry.Payload);
        Assert.True(decodedCompleted.IsSuccess);
        Assert.Equal(request, decodedCompleted.Value);
        Assert.Equal(0, environment.Ledger.SequenceHighWater);
        Assert.Equal(0, completed.Value.CompensationLedgerSequence);

        Result<WorkflowSnapshot> repeated = environment.Workflow.Advance(id, 8);
        Assert.True(repeated.IsSuccess);
        Assert.Equal(8, repeated.Value.Version);
        Assert.Equal(2, environment.Outbox.Enumerate().Value.Count);
    }

    [Fact]
    public void ApplyDeliveryReceipt_Accepted_DuplicateIsIdempotentAndStaleVersionConflicts()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        environment.TickSource.CurrentTick = 20;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-dup"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x01 });
        Result<WorkflowSnapshot> accepted = environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt);
        Assert.True(accepted.IsSuccess);
        OutboxEntry acked = Assert.Single(environment.Outbox.Enumerate().Value);
        environment.TickSource.CurrentTick = 35;

        Result<WorkflowSnapshot> duplicate = environment.Workflow.ApplyDeliveryReceipt(id, 5, receipt);

        Assert.True(duplicate.IsSuccess);
        Assert.Equal(5, duplicate.Value.Version);
        SagaTestData.AssertWorkflowEquivalent(accepted.Value, duplicate.Value);
        OutboxEntry stillAcked = environment.Outbox.Get(acked.OutboxId).Value;
        Assert.Equal(20, stillAcked.AckedTick);
        Assert.Equal(receipt.ReceiptId, stillAcked.ReceiptId);
        Result<WorkflowSnapshot> stale = environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt);
        Assert.False(stale.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, stale.Error.Code);
    }

    [Fact]
    public void Advance_SellerReserveFailsWithReleasePolicy_ReleasesBuyerReservationAndRecordsCompensation()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        environment.Inventories.FailReserveOnCall = 2;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);

        Result<WorkflowSnapshot> result = environment.Workflow.Advance(id, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Equal("Injected inventory failure", result.Error.Message);
        WorkflowSnapshot snapshot = environment.Snapshot(id);
        Assert.Equal(WorkflowState.Failed, snapshot.State);
        Assert.Equal(3, snapshot.Version);
        Assert.Equal(WorkflowStepState.Released, snapshot.Steps[0].State);
        Assert.Equal(WorkflowStepState.Failed, snapshot.Steps[1].State);
        Assert.Equal(SagaStepPhase.Reserve, snapshot.Steps[1].FailurePhase);
        Assert.Equal(WorkflowStepState.Skipped, snapshot.Steps[2].State);
        InventoryState buyer = environment.BuyerState();
        Assert.Equal(InventoryTestData.Amount(10), buyer.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), buyer.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(2, buyer.Version);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            buyer.Ledger.Select(entry => entry.Operation).ToArray());
        InventoryState seller = environment.SellerState();
        Assert.Equal(InventoryTestData.Amount(0), seller.Reserved[InventoryTestData.Wood]);
        Assert.Equal(0, seller.Version);
        Assert.Equal(0, seller.LedgerSequence);
        Assert.Empty(seller.Ledger);
        Assert.Equal(1, snapshot.CompensationLedgerSequence);
        TradeCompensationLedgerSnapshot ledger = environment.LedgerSnapshot();
        Assert.Equal(1, ledger.SequenceHighWater);
        TradeCompensationLedgerEntry entry = Assert.Single(ledger.Entries);
        Assert.Equal(TradeCompensationKind.ReleaseReservation, entry.Kind);
        Assert.Equal(TradeCompensationActions.ReleaseBuyerReservation, entry.ActionId);
        Assert.Equal(InventoryTestData.InventoryRef, entry.Inventory);
        Assert.Equal(InventoryTestData.Wheat, entry.Item);
        Assert.Equal(InventoryTestData.Amount(3), entry.Quantity);
        Assert.Equal(snapshot.Steps[0].Reservation, entry.Reservation);
        OutboxEntry outboxEntry = Assert.Single(environment.Outbox.Enumerate().Value);
        Assert.Equal(TradeEventTypes.CompensationRecorded, outboxEntry.EventType);
        Assert.Equal(TradeWorkflowSchemas.CompensationRecorded, outboxEntry.Schema);
        Result<TradeCompensationRecordedPayload> decoded = TradePayloads.DecodeCompensationRecorded(outboxEntry.Payload);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(TradeCompensationKind.ReleaseReservation, decoded.Value.Kind);
        Assert.Equal(entry.Sequence, decoded.Value.LedgerSequence);
        Assert.Equal(outboxEntry.OutboxId, snapshot.Steps[0].OutboxIds[0]);
    }

    [Fact]
    public void ApplyDeliveryReceipt_Rejected_CompensatesReservationsAndCancelsDeliveryIdempotently()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        environment.TickSource.CurrentTick = 20;
        GsrError rejection = new(ErrorCode.DomainRejected, "delivery rejected");
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-reject"),
            false,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0xFF },
            rejection);

        Result<WorkflowSnapshot> result = environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt);

        Assert.False(result.IsSuccess);
        Assert.Equal(rejection, result.Error);
        WorkflowSnapshot snapshot = environment.Snapshot(id);
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(5, snapshot.Version);
        Assert.Equal(2, snapshot.CompensationLedgerSequence);
        Assert.Equal(
            [
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Skipped,
                WorkflowStepState.Skipped,
                WorkflowStepState.Skipped,
            ],
            snapshot.Steps.Select(step => step.State).ToArray());
        Assert.Equal(receipt.ReceiptId, snapshot.Steps[2].ExternalReceipt!.ReceiptId);
        Assert.False(snapshot.Steps[2].ExternalReceipt!.Accepted);
        Assert.Equal(rejection, snapshot.Steps[2].LastError);
        Assert.Equal(rejection, snapshot.FailureError);
        InventoryState buyer = environment.BuyerState();
        Assert.Equal(InventoryTestData.Amount(10), buyer.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), buyer.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            buyer.Ledger.Select(entry => entry.Operation).ToArray());
        InventoryState seller = environment.SellerState();
        Assert.Equal(InventoryTestData.Amount(0), seller.Reserved[InventoryTestData.Wood]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            seller.Ledger.Select(entry => entry.Operation).ToArray());
        TradeCompensationLedgerSnapshot ledger = environment.LedgerSnapshot();
        Assert.Equal([1L, 2L], ledger.Entries.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(
            [TradeCompensationActions.ReleaseSellerReservation, TradeCompensationActions.ReleaseBuyerReservation],
            ledger.Entries.Select(entry => entry.ActionId).ToArray());
        Assert.Equal(
            [InventoryTestData.Amount(4), InventoryTestData.Amount(3)],
            ledger.Entries.Select(entry => entry.Quantity).ToArray());
        IReadOnlyList<OutboxEntry> outbox = environment.Outbox.Enumerate().Value;
        Assert.Equal(
            [
                TradeEventTypes.DeliveryRequested,
                TradeEventTypes.DeliveryCancelled,
                TradeEventTypes.CompensationRecorded,
                TradeEventTypes.CompensationRecorded,
            ],
            outbox.Select(entry => entry.EventType).ToArray());
        Assert.Equal([1L, 2L, 3L, 4L], outbox.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(OutboxStatus.Pending, outbox[0].Status);
        Assert.Equal(OutboxStatus.Pending, outbox[1].Status);
        Result<TradeDeliveryCancelledPayload> cancelled = TradePayloads.DecodeDeliveryCancelled(outbox[1].Payload);
        Assert.True(cancelled.IsSuccess);
        Assert.Equal(id, cancelled.Value.WorkflowId);
        Assert.Equal(TradeStepIds.Delivery, cancelled.Value.StepId);
        Assert.Equal(snapshot.Steps[2].RequestOutboxId, cancelled.Value.RequestOutboxId);

        Result<WorkflowSnapshot> duplicate = environment.Workflow.ApplyDeliveryReceipt(id, 5, receipt);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(rejection, duplicate.Error);
        Assert.Equal(5, environment.Snapshot(id).Version);
        Assert.Equal(2, environment.Ledger.SequenceHighWater);
        Assert.Equal(4, environment.Outbox.Enumerate().Value.Count);
    }

    [Fact]
    public void Advance_CommitBuyerFails_CompensatesSellerReservationAndCancelsDelivery()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        environment.TickSource.CurrentTick = 20;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-1"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x01 });
        Assert.True(environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        environment.Inventories.FailCommitOnCall = 1;

        Result<WorkflowSnapshot> result = environment.Workflow.Advance(id, 5);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        WorkflowSnapshot snapshot = environment.Snapshot(id);
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(6, snapshot.Version);
        Assert.Equal(
            [
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Skipped,
                WorkflowStepState.Skipped,
            ],
            snapshot.Steps.Select(step => step.State).ToArray());
        Assert.Equal(SagaStepPhase.Commit, snapshot.Steps[3].FailurePhase);
        Assert.Equal("Injected inventory failure", snapshot.Steps[3].LastError!.Value.Message);
        Assert.Equal(2, snapshot.CompensationLedgerSequence);
        InventoryState buyer = environment.BuyerState();
        Assert.Equal(InventoryTestData.Amount(10), buyer.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), buyer.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            buyer.Ledger.Select(entry => entry.Operation).ToArray());
        InventoryState seller = environment.SellerState();
        Assert.Equal(InventoryTestData.Amount(10), seller.OnHand[InventoryTestData.Wood]);
        Assert.Equal(InventoryTestData.Amount(0), seller.Reserved[InventoryTestData.Wood]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            seller.Ledger.Select(entry => entry.Operation).ToArray());
        TradeCompensationLedgerSnapshot ledger = environment.LedgerSnapshot();
        Assert.Equal(
            [TradeCompensationActions.ReverseBuyerCommit, TradeCompensationActions.ReleaseSellerReservation],
            ledger.Entries.Select(entry => entry.ActionId).ToArray());
        Assert.Equal(
            [TradeCompensationKind.ReleaseReservation, TradeCompensationKind.ReleaseReservation],
            ledger.Entries.Select(entry => entry.Kind).ToArray());
        IReadOnlyList<OutboxEntry> outbox = environment.Outbox.Enumerate().Value;
        Assert.Equal(
            [
                TradeEventTypes.DeliveryRequested,
                TradeEventTypes.CompensationRecorded,
                TradeEventTypes.DeliveryCancelled,
                TradeEventTypes.CompensationRecorded,
            ],
            outbox.Select(entry => entry.EventType).ToArray());
        Assert.Equal(OutboxStatus.Acked, outbox[0].Status);
        Assert.Equal(OutboxStatus.Pending, outbox[1].Status);
        Assert.Equal(OutboxStatus.Pending, outbox[2].Status);
        Assert.Equal(OutboxStatus.Pending, outbox[3].Status);
    }

    [Fact]
    public void Advance_CommitSellerFailsAfterBuyerCommit_WritesReverseLedgerWithoutRestoringInventorySnapshot()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        environment.TickSource.CurrentTick = 20;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-1"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x01 });
        Assert.True(environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 5).IsSuccess);
        InventoryState buyerAfterCommit = environment.BuyerState();
        Assert.Equal(InventoryTestData.Amount(7), buyerAfterCommit.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(2, buyerAfterCommit.Version);
        environment.Inventories.FailCommitOnCall = 2;

        Result<WorkflowSnapshot> result = environment.Workflow.Advance(id, 6);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        WorkflowSnapshot snapshot = environment.Snapshot(id);
        Assert.Equal(WorkflowState.Compensated, snapshot.State);
        Assert.Equal(7, snapshot.Version);
        Assert.Equal(2, snapshot.CompensationLedgerSequence);
        Assert.Equal(
            [
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Skipped,
            ],
            snapshot.Steps.Select(step => step.State).ToArray());
        Assert.Equal(SagaStepPhase.Commit, snapshot.Steps[4].FailurePhase);
        Assert.Equal("Injected inventory failure", snapshot.Steps[4].LastError!.Value.Message);
        Assert.Equal(2, snapshot.Steps[3].LedgerSequence);
        Assert.Equal(1, snapshot.Steps[4].LedgerSequence);
        InventoryState buyer = environment.BuyerState();
        Assert.Equal(InventoryTestData.Amount(7), buyer.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), buyer.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(buyerAfterCommit.Version, buyer.Version);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationCommitted],
            buyer.Ledger.Select(entry => entry.Operation).ToArray());
        Assert.Equal(buyerAfterCommit.Ledger.Count, buyer.Ledger.Count);
        InventoryState seller = environment.SellerState();
        Assert.Equal(InventoryTestData.Amount(10), seller.OnHand[InventoryTestData.Wood]);
        Assert.Equal(InventoryTestData.Amount(0), seller.Reserved[InventoryTestData.Wood]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            seller.Ledger.Select(entry => entry.Operation).ToArray());
        TradeCompensationLedgerSnapshot ledger = environment.LedgerSnapshot();
        Assert.Equal(2, ledger.SequenceHighWater);
        Assert.Equal(TradeCompensationKind.ReleaseReservation, ledger.Entries[0].Kind);
        Assert.Equal(TradeCompensationActions.ReverseSellerCommit, ledger.Entries[0].ActionId);
        Assert.Equal(InventoryTestData.OtherInventoryRef, ledger.Entries[0].Inventory);
        Assert.Equal(InventoryTestData.Wood, ledger.Entries[0].Item);
        Assert.Equal(InventoryTestData.Amount(4), ledger.Entries[0].Quantity);
        Assert.Equal(TradeCompensationKind.ReverseCommit, ledger.Entries[1].Kind);
        Assert.Equal(TradeCompensationActions.ReverseBuyerCommit, ledger.Entries[1].ActionId);
        Assert.Equal(InventoryTestData.InventoryRef, ledger.Entries[1].Inventory);
        Assert.Equal(InventoryTestData.Wheat, ledger.Entries[1].Item);
        Assert.Equal(InventoryTestData.Amount(3), ledger.Entries[1].Quantity);
        IReadOnlyList<OutboxEntry> outbox = environment.Outbox.Enumerate().Value;
        Assert.Equal(
            [
                TradeEventTypes.DeliveryRequested,
                TradeEventTypes.CompensationRecorded,
                TradeEventTypes.CompensationRecorded,
                TradeEventTypes.DeliveryCancelled,
            ],
            outbox.Select(entry => entry.EventType).ToArray());
        Result<TradeCompensationRecordedPayload> reversePayload = TradePayloads.DecodeCompensationRecorded(outbox[2].Payload);
        Assert.True(reversePayload.IsSuccess);
        Assert.Equal(TradeCompensationKind.ReverseCommit, reversePayload.Value.Kind);
        Assert.Equal(ledger.Entries[1].Sequence, reversePayload.Value.LedgerSequence);
        Assert.Equal(TradeCompensationActions.ReverseBuyerCommit, reversePayload.Value.ActionId);
        Assert.Equal(InventoryTestData.Amount(3), reversePayload.Value.Quantity);
    }

    [Fact]
    public void Advance_CompensationLedgerFailure_EntersManualInterventionAndRetryCompensationCompletes()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        WorkflowId id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        environment.TickSource.CurrentTick = 20;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-1"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x01 });
        Assert.True(environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 5).IsSuccess);
        environment.Inventories.FailCommitOnCall = 2;
        environment.Ledger.FailAppendKind = TradeCompensationKind.ReverseCommit;
        environment.Ledger.FailAppendCount = 1;

        Result<WorkflowSnapshot> failed = environment.Workflow.Advance(id, 6);

        Assert.False(failed.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, failed.Error.Code);
        Assert.Equal("Injected compensation ledger failure", failed.Error.Message);
        WorkflowSnapshot manual = environment.Snapshot(id);
        Assert.Equal(WorkflowState.ManualIntervention, manual.State);
        Assert.Equal(7, manual.Version);
        Assert.Equal(SagaFailureAction.Compensate, manual.RollbackMode);
        Assert.Equal(new GsrError(ErrorCode.IoFailure, "Injected inventory failure"), manual.FailureError);
        Assert.Equal(new GsrError(ErrorCode.IoFailure, "Injected compensation ledger failure"), manual.LastError);
        Assert.Equal(1, manual.CompensationLedgerSequence);
        Assert.Equal(
            [
                WorkflowStepState.CompensationPending,
                WorkflowStepState.CompensationPending,
                WorkflowStepState.CompensationPending,
                WorkflowStepState.CompensationFailed,
                WorkflowStepState.Compensated,
                WorkflowStepState.Skipped,
            ],
            manual.Steps.Select(step => step.State).ToArray());
        Assert.Equal(1, manual.Steps[3].CompensationAttempts);
        Assert.Equal(new GsrError(ErrorCode.IoFailure, "Injected compensation ledger failure"), manual.Steps[3].CompensationError);
        Assert.Equal(SagaFailureAction.Compensate, manual.Steps[3].PendingRollbackAction);
        Assert.Equal(1, manual.Steps[4].CompensationAttempts);
        Assert.Equal(1, environment.Ledger.SequenceHighWater);
        Assert.Equal(
            [TradeEventTypes.DeliveryRequested, TradeEventTypes.CompensationRecorded],
            environment.Outbox.Enumerate().Value.Select(entry => entry.EventType).ToArray());
        Assert.Equal(InventoryTestData.Amount(7), environment.BuyerState().OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(0), environment.SellerState().Reserved[InventoryTestData.Wood]);

        environment.Ledger.FailAppendKind = null;
        environment.Ledger.FailAppendCount = 0;
        Result<WorkflowSnapshot> retried = environment.Workflow.RetryCompensation(id, 7);

        Assert.True(retried.IsSuccess);
        WorkflowSnapshot final = environment.Snapshot(id);
        Assert.Equal(WorkflowState.Compensated, final.State);
        Assert.Equal(8, final.Version);
        Assert.Equal(2, final.CompensationLedgerSequence);
        Assert.Equal(
            [
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Compensated,
                WorkflowStepState.Skipped,
            ],
            final.Steps.Select(step => step.State).ToArray());
        Assert.Equal(2, final.Steps[3].CompensationAttempts);
        Assert.Equal([1, 1, 1, 2, 1, 0], final.Steps.Select(step => step.CompensationAttempts).ToArray());
        TradeCompensationLedgerSnapshot ledger = environment.LedgerSnapshot();
        Assert.Equal(2, ledger.SequenceHighWater);
        Assert.Equal(TradeCompensationKind.ReleaseReservation, ledger.Entries[0].Kind);
        Assert.Equal(TradeCompensationKind.ReverseCommit, ledger.Entries[1].Kind);
        Assert.Equal(TradeCompensationActions.ReverseBuyerCommit, ledger.Entries[1].ActionId);
        Assert.Equal(InventoryTestData.Amount(3), ledger.Entries[1].Quantity);
        IReadOnlyList<OutboxEntry> outbox = environment.Outbox.Enumerate().Value;
        Assert.Equal(
            [
                TradeEventTypes.DeliveryRequested,
                TradeEventTypes.CompensationRecorded,
                TradeEventTypes.CompensationRecorded,
                TradeEventTypes.DeliveryCancelled,
            ],
            outbox.Select(entry => entry.EventType).ToArray());
        Assert.Equal([1L, 2L, 3L, 4L], outbox.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(OutboxStatus.Acked, outbox[0].Status);
        Assert.Equal(InventoryTestData.Amount(7), environment.BuyerState().OnHand[InventoryTestData.Wheat]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationCommitted],
            environment.BuyerState().Ledger.Select(entry => entry.Operation).ToArray());
        Assert.Equal(InventoryTestData.Amount(10), environment.SellerState().OnHand[InventoryTestData.Wood]);
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationReleased],
            environment.SellerState().Ledger.Select(entry => entry.Operation).ToArray());
        Assert.Equal(final.FailureError, final.LastError);
    }

    [Fact]
    public void SaveAndRestore_MidWorkflow_ContinuesEquivalentToUninterruptedTradeWithOutboxAndInboxState()
    {
        TradeRequest request = TradeEnvironment.Create().Request();
        WorkflowId id = request.WorkflowId;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-restore"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x55 });

        TradeEnvironment reference = TradeEnvironment.Create();
        reference.TickSource.CurrentTick = 10;
        Assert.True(reference.Workflow.Start(request).IsSuccess);
        Assert.True(reference.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(reference.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(reference.Workflow.Advance(id, 3).IsSuccess);
        reference.TickSource.CurrentTick = 20;
        Assert.True(reference.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        InboxConsumeRequest inboxRequest = CreateInboxRequest(request);
        InboxConsumeResult referenceInbox = reference.Outbox.Consume(inboxRequest).Value;
        Assert.True(reference.Workflow.Advance(id, 5).IsSuccess);
        Assert.True(reference.Workflow.Advance(id, 6).IsSuccess);
        Assert.True(reference.Workflow.Advance(id, 7).IsSuccess);

        TradeEnvironment current = TradeEnvironment.Create();
        current.TickSource.CurrentTick = 10;
        Assert.True(current.Workflow.Start(request).IsSuccess);
        current = RoundTrip(current, id);
        Assert.True(current.Workflow.Advance(id, 1).IsSuccess);
        current = RoundTrip(current, id);
        Assert.True(current.Workflow.Advance(id, 2).IsSuccess);
        current = RoundTrip(current, id);
        Assert.True(current.Workflow.Advance(id, 3).IsSuccess);
        current = RoundTrip(current, id);
        current.TickSource.CurrentTick = 20;
        Assert.True(current.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        InboxConsumeResult currentInbox = current.Outbox.Consume(inboxRequest).Value;
        Assert.Equal(referenceInbox.Record.Sequence, currentInbox.Record.Sequence);
        Assert.Equal(
            referenceInbox.Record.ResultPayload.ToArray(),
            currentInbox.Record.ResultPayload.ToArray());
        current = RoundTrip(current, id);
        Result<InboxConsumeResult> duplicateInbox = current.Outbox.Consume(inboxRequest);
        Assert.True(duplicateInbox.IsSuccess);
        Assert.True(duplicateInbox.Value.IsDuplicate);
        Assert.Equal(referenceInbox.Record.Sequence, duplicateInbox.Value.Record.Sequence);
        Assert.True(current.Workflow.Advance(id, 5).IsSuccess);
        current = RoundTrip(current, id);
        Assert.True(current.Workflow.Advance(id, 6).IsSuccess);
        current = RoundTrip(current, id);
        Assert.True(current.Workflow.Advance(id, 7).IsSuccess);
        current = RoundTrip(current, id);
        Result<InboxConsumeResult> finalDuplicateInbox = current.Outbox.Consume(inboxRequest);
        Assert.True(finalDuplicateInbox.IsSuccess);
        Assert.True(finalDuplicateInbox.Value.IsDuplicate);
        Assert.Equal(1, current.Outbox.InboxSequenceHighWater);

        SagaTestData.AssertWorkflowEquivalent(reference.Snapshot(id), current.Snapshot(id));
        SagaTestData.AssertOutboxStoreEquivalent(
            reference.OutboxSnapshot(),
            current.OutboxSnapshot());
        SagaTestData.AssertLedgerEquivalent(reference.LedgerSnapshot(), current.LedgerSnapshot());
        AssertInventoryStateEquivalent(reference.BuyerState(), current.BuyerState());
        AssertInventoryStateEquivalent(reference.SellerState(), current.SellerState());
        Assert.Equal(WorkflowState.Completed, current.Snapshot(id).State);
        Assert.Equal(reference.Snapshot(id).Version, current.Snapshot(id).Version);
    }

    [Fact]
    public void RunNormalTrade_RepeatedFromScratch_ProducesDeterministicSnapshotsAndOutbox()
    {
        TradeEnvironment first = CreateAndRunNormalTrade(out TradeRequest request, out WorkflowId id);
        TradeEnvironment second = CreateAndRunNormalTrade(out _, out _);

        SagaTestData.AssertWorkflowEquivalent(first.Snapshot(id), second.Snapshot(id));
        SagaTestData.AssertOutboxStoreEquivalent(first.OutboxSnapshot(), second.OutboxSnapshot());
        SagaTestData.AssertLedgerEquivalent(first.LedgerSnapshot(), second.LedgerSnapshot());
        AssertInventoryStateEquivalent(first.BuyerState(), second.BuyerState());
        AssertInventoryStateEquivalent(first.SellerState(), second.SellerState());
        Assert.Equal(request.WorkflowId, id);
        Assert.Equal(
            first.OutboxSnapshot().OutboxEntries.Select(entry => entry.OutboxId).ToArray(),
            second.OutboxSnapshot().OutboxEntries.Select(entry => entry.OutboxId).ToArray());
        Assert.Equal(
            first.OutboxSnapshot().OutboxEntries.Select(entry => TradePayloads_DecodeSafe(entry.Payload)).ToArray(),
            second.OutboxSnapshot().OutboxEntries.Select(entry => TradePayloads_DecodeSafe(entry.Payload)).ToArray());
    }

    [Fact]
    public void SaveAndRestore_TradeManualIntervention_RetryCompensationMatchesUninterrupted()
    {
        TradeEnvironment reference = RunTradeToManualIntervention(out TradeRequest request, out WorkflowId id);
        WorkflowSnapshot manualSnapshot = reference.Snapshot(id);
        Assert.Equal(WorkflowState.ManualIntervention, manualSnapshot.State);
        OutboxStoreSnapshot manualOutbox = reference.OutboxSnapshot();
        TradeCompensationLedgerSnapshot manualLedger = reference.LedgerSnapshot();
        IReadOnlyList<InventoryState> manualInventories = reference.InventoryStates();
        long tick = reference.TickSource.CurrentTick;

        reference.Ledger.FailAppendKind = null;
        reference.Ledger.FailAppendCount = 0;
        Result<WorkflowSnapshot> expectedRetry = reference.Workflow.RetryCompensation(id, manualSnapshot.Version);
        Assert.True(expectedRetry.IsSuccess);
        Assert.Equal(WorkflowState.Compensated, reference.Snapshot(id).State);

        TradeEnvironment restored = TradeEnvironment.Restore(
            manualSnapshot,
            manualOutbox,
            manualLedger,
            manualInventories,
            tick);
        SagaTestData.AssertWorkflowEquivalent(manualSnapshot, restored.Snapshot(id));
        Result<WorkflowSnapshot> retried = restored.Workflow.RetryCompensation(id, manualSnapshot.Version);

        Assert.True(retried.IsSuccess);
        SagaTestData.AssertWorkflowEquivalent(reference.Snapshot(id), restored.Snapshot(id));
        SagaTestData.AssertOutboxStoreEquivalent(reference.OutboxSnapshot(), restored.OutboxSnapshot());
        SagaTestData.AssertLedgerEquivalent(reference.LedgerSnapshot(), restored.LedgerSnapshot());
        AssertInventoryStateEquivalent(reference.BuyerState(), restored.BuyerState());
        AssertInventoryStateEquivalent(reference.SellerState(), restored.SellerState());
        Assert.Equal(WorkflowState.Compensated, restored.Snapshot(id).State);
        Assert.Equal(reference.Snapshot(id).Version, restored.Snapshot(id).Version);
        Assert.Equal(2, restored.Ledger.SequenceHighWater);
    }

    private static TradeEnvironment RunTradeToManualIntervention(out TradeRequest request, out WorkflowId id)
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        environment.TickSource.CurrentTick = 20;
        request = environment.Request();
        id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-manual"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x01 });
        Assert.True(environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 5).IsSuccess);
        environment.Inventories.FailCommitOnCall = 2;
        environment.Ledger.FailAppendKind = TradeCompensationKind.ReverseCommit;
        environment.Ledger.FailAppendCount = 1;
        Result<WorkflowSnapshot> failed = environment.Workflow.Advance(id, 6);
        Assert.False(failed.IsSuccess);
        Assert.Equal(WorkflowState.ManualIntervention, environment.Snapshot(id).State);
        return environment;
    }

    private static TradeEnvironment CreateAndRunNormalTrade(out TradeRequest request, out WorkflowId id)
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        environment.TickSource.CurrentTick = 10;
        request = environment.Request();
        id = request.WorkflowId;
        Assert.True(environment.Workflow.Start(request).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 1).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 2).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 3).IsSuccess);
        environment.TickSource.CurrentTick = 20;
        ExternalReceipt receipt = new(
            new ExternalReceiptId("receipt-deterministic"),
            true,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0x21 });
        Assert.True(environment.Workflow.ApplyDeliveryReceipt(id, 4, receipt).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 5).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 6).IsSuccess);
        Assert.True(environment.Workflow.Advance(id, 7).IsSuccess);
        return environment;
    }

    private static TradeEnvironment RoundTrip(TradeEnvironment environment, WorkflowId id)
    {
        WorkflowSnapshot workflow = environment.Snapshot(id);
        OutboxStoreSnapshot outbox = environment.OutboxSnapshot();
        TradeCompensationLedgerSnapshot ledger = environment.LedgerSnapshot();
        IReadOnlyList<InventoryState> inventories = environment.InventoryStates();
        TradeEnvironment restored = TradeEnvironment.Restore(
            workflow,
            outbox,
            ledger,
            inventories,
            environment.TickSource.CurrentTick);
        SagaTestData.AssertWorkflowEquivalent(workflow, restored.Snapshot(id));
        SagaTestData.AssertOutboxStoreEquivalent(outbox, restored.OutboxSnapshot());
        SagaTestData.AssertLedgerEquivalent(ledger, restored.LedgerSnapshot());
        AssertInventoryStateEquivalent(environment.BuyerState(), restored.BuyerState());
        AssertInventoryStateEquivalent(environment.SellerState(), restored.SellerState());
        return restored;
    }

    private static InboxConsumeRequest CreateInboxRequest(TradeRequest request)
    {
        byte[] idBytes = StableIdDerivation.Encode(request.WorkflowId.Value);
        StableId messageId = new(
            System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(idBytes.AsSpan(0, 8)),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(idBytes.AsSpan(8, 8)));
        return new InboxConsumeRequest(
            new ConsumerKey("gsr.economy.trade-delivery-consumer"),
            InboxMessageKey.FromEvent(new EventId(messageId)),
            SagaIdempotency.Derive(request.TradeKey, "delivery-inbox").Value,
            TradeWorkflowSchemas.DeliveryReceipt,
            TradeWorkflowSchemas.DeliveryReceiptVersion,
            new byte[] { 0xA1, 0xB2 });
    }

    private static void AssertInventoryStateEquivalent(InventoryState expected, InventoryState actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Capacity, actual.Capacity);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.LedgerSequence, actual.LedgerSequence);
        Assert.Equal(expected.OnHand.Count, actual.OnHand.Count);
        List<ItemStackKey> expectedKeys = [.. expected.OnHand.Keys];
        expectedKeys.Sort(ItemStackKeyComparer.Instance);
        List<ItemStackKey> actualKeys = [.. actual.OnHand.Keys];
        actualKeys.Sort(ItemStackKeyComparer.Instance);
        Assert.Equal(expectedKeys, actualKeys);
        foreach (ItemStackKey key in expectedKeys)
        {
            Assert.Equal(expected.OnHand[key], actual.OnHand[key]);
            Assert.Equal(expected.Reserved[key], actual.Reserved[key]);
        }

        Assert.Equal(expected.Reservations.Count, actual.Reservations.Count);
        foreach (KeyValuePair<ReservationToken, ItemReservation> entry in expected.Reservations)
        {
            Assert.True(actual.Reservations.TryGetValue(entry.Key, out ItemReservation? right));
            Assert.Equal(entry.Value, right);
        }

        Assert.Equal(expected.Ledger.Count, actual.Ledger.Count);
        for (int index = 0; index < expected.Ledger.Count; index++)
        {
            Assert.Equal(expected.Ledger[index], actual.Ledger[index]);
        }

        IReadOnlyList<InventoryIdempotencyRecord> expectedIdempotency = expected.Idempotency ?? [];
        IReadOnlyList<InventoryIdempotencyRecord> actualIdempotency = actual.Idempotency ?? [];
        Assert.Equal(expectedIdempotency.Count, actualIdempotency.Count);
        foreach (InventoryIdempotencyRecord record in expectedIdempotency)
        {
            Assert.Contains(record, actualIdempotency);
        }
    }

    private static string TradePayloads_DecodeSafe(ReadOnlyMemory<byte> payload)
    {
        return Convert.ToHexString(payload.Span);
    }
}
