using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Xunit;

namespace Gsr.Economy.UnitTests.Inventory;

public sealed class InventoryTransactionServiceTests
{
    private static readonly FakeDefinitionProvider Provider = InventoryTestData.CreateProvider(
        InventoryTestData.WheatDefinition,
        InventoryTestData.WoodDefinition);

    [Fact]
    public void Transaction_ReservePrepare_DoesNotMutateAggregateAndDerivesToken()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReserveInventoryCommand command = InventoryTestData.ReserveCommand(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("tx-prepare"),
            commandId: 11);
        InventoryTransaction transaction = new(aggregate, command);

        Result<Unit> prepared = transaction.Prepare(InventoryTestData.Context(tick: 0, authorized: false));

        Assert.True(prepared.IsSuccess);
        Assert.Equal(TransactionState.Prepared, transaction.State);
        Assert.Equal(new TransactionId(command.Id.Value), transaction.Id);
        Assert.NotNull(transaction.ReservationToken);
        Assert.False(transaction.ReservationToken!.Value.Value.IsEmpty);
        Assert.Empty(transaction.EventIntents);
        Assert.Equal(0, aggregate.Version);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Transaction_ReservePrepare_DifferentCommandIdDerivesDifferentToken()
    {
        InventoryAggregate firstAggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryAggregate secondAggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction first = new(
            firstAggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(2),
                0,
                10,
                new IdempotencyKey("tx-token-key"),
                commandId: 31));
        InventoryTransaction second = new(
            secondAggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(2),
                0,
                10,
                new IdempotencyKey("tx-token-key"),
                commandId: 32));

        Assert.True(first.Prepare(InventoryTestData.Context()).IsSuccess);
        Assert.True(second.Prepare(InventoryTestData.Context()).IsSuccess);

        Assert.NotNull(first.ReservationToken);
        Assert.NotNull(second.ReservationToken);
        Assert.NotEqual(first.ReservationToken!.Value, second.ReservationToken!.Value);
    }

    [Fact]
    public void Transaction_ReservePrepareCommit_AppliesOnceAndReturnsEventIntentAfterCommit()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        CausalityId causality = InventoryTestData.Causality(42);
        ReserveInventoryCommand command = new(
            InventoryTestData.CommandId(12),
            InventoryCommandSchemas.ReserveInventory,
            InventoryCommandSchemas.ReserveInventoryVersion,
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("tx-commit-reserve"),
            causality);
        InventoryTransaction transaction = new(aggregate, command);
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 0)).IsSuccess);

        TransactionResult result = transaction.Commit(InventoryTestData.Context(tick: 1, authorized: true));

        Assert.Equal(TransactionState.Committed, result.State);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.Equal(1, result.NewVersion);
        Assert.Equal(TransactionState.Committed, transaction.State);
        Assert.Equal(1, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        InventoryChanged changed = Assert.Single(transaction.EventIntents);
        Assert.Equal(InventoryTestData.InventoryRef, changed.Inventory);
        Assert.Equal(1, changed.NewVersion);
        Assert.Equal(InventoryTestData.Wheat, changed.Item);
        Assert.Equal(Fixed64.Zero, changed.OnHandDelta);
        Assert.Equal(InventoryTestData.Amount(4), changed.ReservedDelta);
        Assert.Equal(InventoryTestData.Amount(10), changed.OnHand);
        Assert.Equal(InventoryTestData.Amount(4), changed.Reserved);
        Assert.Equal(InventoryLedgerOperation.ReservationCreated, changed.Operation);
        Assert.Equal(transaction.ReservationToken, changed.Reservation);
        Assert.Equal(causality, changed.Causality);
        Assert.Equal("gsr.economy.inventory-changed", changed.TypeId.Value);
    }

    [Fact]
    public void Transaction_ReserveCommit_RepeatedCommit_IsIdempotent()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(4),
                0,
                10,
                new IdempotencyKey("tx-repeat-commit"),
                commandId: 13));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 0)).IsSuccess);
        TransactionResult first = transaction.Commit(InventoryTestData.Context(tick: 1));
        InventoryState afterFirst = aggregate.ExportState();

        TransactionResult second = transaction.Commit(InventoryTestData.Context(tick: 2));

        Assert.Equal(TransactionState.Committed, first.State);
        Assert.Equal(TransactionState.Committed, second.State);
        Assert.Equal(ErrorCode.None, second.ErrorCode);
        Assert.Equal(first.NewVersion, second.NewVersion);
        Assert.Equal(afterFirst.Version, aggregate.Version);
        Assert.Equal(afterFirst.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Transaction_CommitReservationPrepareCommit_DeductsAndReturnsEventIntent()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("tx-commit-source"),
            0).Value;
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.CommitCommand(
                InventoryTestData.InventoryRef,
                token,
                new IdempotencyKey("tx-commit-op"),
                commandId: 14));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 1)).IsSuccess);

        TransactionResult result = transaction.Commit(InventoryTestData.Context(tick: 1));

        Assert.Equal(TransactionState.Committed, result.State);
        Assert.Equal(2, result.NewVersion);
        Assert.Equal(InventoryTestData.Amount(6), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        InventoryChanged changed = Assert.Single(transaction.EventIntents);
        Assert.Equal(InventoryLedgerOperation.ReservationCommitted, changed.Operation);
        Assert.Equal(new Fixed64(-InventoryTestData.Amount(4).Raw), changed.OnHandDelta);
        Assert.Equal(new Fixed64(-InventoryTestData.Amount(4).Raw), changed.ReservedDelta);
        Assert.Equal(InventoryTestData.Amount(6), changed.OnHand);
        Assert.Equal(Fixed64.Zero, changed.Reserved);
        Assert.Equal(token, changed.Reservation);
        Assert.Equal(2, changed.NewVersion);
    }

    [Fact]
    public void Transaction_ReleaseReservationPrepareCommit_ReleasesAndReturnsEventIntent()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("tx-release-source"),
            0).Value;
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReleaseCommand(
                InventoryTestData.InventoryRef,
                token,
                new IdempotencyKey("tx-release-op"),
                commandId: 15));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 1)).IsSuccess);

        TransactionResult result = transaction.Commit(InventoryTestData.Context(tick: 1));

        Assert.Equal(TransactionState.Committed, result.State);
        Assert.Equal(2, result.NewVersion);
        Assert.Equal(InventoryTestData.Amount(10), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        InventoryChanged changed = Assert.Single(transaction.EventIntents);
        Assert.Equal(InventoryLedgerOperation.ReservationReleased, changed.Operation);
        Assert.Equal(Fixed64.Zero, changed.OnHandDelta);
        Assert.Equal(new Fixed64(-InventoryTestData.Amount(4).Raw), changed.ReservedDelta);
        Assert.Equal(token, changed.Reservation);
    }

    [Fact]
    public void Transaction_Prepare_InvalidSchema_ReturnsSchemaMismatchAndAborts()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReserveInventoryCommand command = new(
            InventoryTestData.CommandId(16),
            new SchemaId("gsr.economy.wrong-schema"),
            InventoryCommandSchemas.ReserveInventoryVersion,
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("tx-schema-mismatch"),
            InventoryTestData.Causality());
        InventoryTransaction transaction = new(aggregate, command);

        Result<Unit> prepared = transaction.Prepare(InventoryTestData.Context());

        Assert.False(prepared.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, prepared.Error.Code);
        Assert.Equal(TransactionState.Aborted, transaction.State);
        Assert.Equal(0, aggregate.Version);
        TransactionResult commit = transaction.Commit(InventoryTestData.Context());
        Assert.Equal(TransactionState.Aborted, commit.State);
        Assert.Equal(ErrorCode.SchemaMismatch, commit.ErrorCode);
        Assert.True(transaction.Rollback(InventoryTestData.Context()).IsSuccess);
    }

    [Fact]
    public void Transaction_Prepare_StaleExpectedVersion_ReturnsConcurrencyConflictAndAborts()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                5,
                10,
                new IdempotencyKey("tx-stale-version"),
                commandId: 17));

        Result<Unit> prepared = transaction.Prepare(InventoryTestData.Context());

        Assert.False(prepared.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, prepared.Error.Code);
        Assert.Equal(TransactionState.Aborted, transaction.State);
        Assert.Equal(0, aggregate.Version);
        TransactionResult commit = transaction.Commit(InventoryTestData.Context());
        Assert.Equal(TransactionState.Aborted, commit.State);
        Assert.Equal(ErrorCode.ConcurrencyConflict, commit.ErrorCode);
        Assert.Null(commit.NewVersion);
    }

    [Fact]
    public void Transaction_Prepare_CommandInventoryMismatch_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.OtherInventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                0,
                10,
                new IdempotencyKey("tx-wrong-inventory"),
                commandId: 18));

        Result<Unit> prepared = transaction.Prepare(InventoryTestData.Context());

        Assert.False(prepared.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, prepared.Error.Code);
        Assert.Equal(TransactionState.Aborted, transaction.State);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Transaction_Prepare_EmptyCommandId_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReserveInventoryCommand command = InventoryTestData.ReserveCommand(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("tx-empty-command-id"),
            commandId: 19) with
        {
            Id = new CommandId(default),
        };
        InventoryTransaction transaction = new(aggregate, command);

        Result<Unit> prepared = transaction.Prepare(InventoryTestData.Context());

        Assert.False(prepared.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, prepared.Error.Code);
        Assert.Equal(TransactionState.Aborted, transaction.State);
    }

    [Fact]
    public void Transaction_Commit_VersionChangedAfterPrepare_ReturnsConcurrencyConflictAndNoPartialState()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(2),
                0,
                10,
                new IdempotencyKey("tx-loser"),
                commandId: 20));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 0)).IsSuccess);
        Assert.NotNull(transaction.ReservationToken);
        Result<ReservationToken> winner = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("direct-winner"),
            0);
        Assert.True(winner.IsSuccess);
        InventoryState beforeCommit = aggregate.ExportState();

        TransactionResult result = transaction.Commit(InventoryTestData.Context(tick: 1));

        Assert.Equal(TransactionState.Aborted, result.State);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.ErrorCode);
        Assert.Equal(InventoryErrorReasons.ExpectedVersionMismatch, result.Reason);
        Assert.Null(result.NewVersion);
        Assert.Null(transaction.ReservationToken);
        Assert.Empty(transaction.EventIntents);
        Assert.Equal(beforeCommit.Version, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(1), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Single(aggregate.ExportState().Reservations);
        Assert.Equal(beforeCommit.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Transaction_Commit_Unauthorized_ReturnsPermissionDeniedWithoutApplying()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(2),
                0,
                10,
                new IdempotencyKey("tx-unauthorized"),
                commandId: 21));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 0)).IsSuccess);

        TransactionResult result = transaction.Commit(InventoryTestData.Context(tick: 1, authorized: false));

        Assert.Equal(TransactionState.Aborted, result.State);
        Assert.Equal(ErrorCode.PermissionDenied, result.ErrorCode);
        Assert.Null(result.NewVersion);
        Assert.Empty(transaction.EventIntents);
        Assert.Equal(0, aggregate.Version);
        Assert.Empty(aggregate.ExportState().Reservations);
    }

    [Fact]
    public void Transaction_Commit_WrongWorld_ReturnsWrongWorldWithoutApplying()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(2),
                0,
                10,
                new IdempotencyKey("tx-wrong-world"),
                commandId: 22));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 0)).IsSuccess);

        TransactionResult result = transaction.Commit(
            InventoryTestData.Context(tick: 1, authorized: true, world: InventoryTestData.OtherWorld));

        Assert.Equal(TransactionState.Aborted, result.State);
        Assert.Equal(ErrorCode.WrongWorld, result.ErrorCode);
        Assert.Equal(0, aggregate.Version);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Transaction_Commit_ExpiredBetweenPrepareAndCommit_ReturnsDomainRejectedAndKeepsReservation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("tx-expiring-reserve"),
            0).Value;
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.CommitCommand(
                InventoryTestData.InventoryRef,
                token,
                new IdempotencyKey("tx-expiring-commit"),
                commandId: 23));
        Assert.True(transaction.Prepare(InventoryTestData.Context(tick: 5)).IsSuccess);
        InventoryState beforeCommit = aggregate.ExportState();

        TransactionResult result = transaction.Commit(InventoryTestData.Context(tick: 6));

        Assert.Equal(TransactionState.Aborted, result.State);
        Assert.Equal(ErrorCode.DomainRejected, result.ErrorCode);
        Assert.Equal(InventoryErrorReasons.ReservationExpired, result.Reason);
        Assert.Null(result.NewVersion);
        Assert.Empty(transaction.EventIntents);
        Assert.Equal(beforeCommit.Version, aggregate.Version);
        Assert.Equal(beforeCommit.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(ReservationState.Reserved, aggregate.GetReservation(token).Value.State);
        Assert.Equal(InventoryTestData.Amount(10), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void Transaction_Rollback_CreatedAndPrepared_IsIdempotentAndDoesNotMutateAggregate()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction created = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                0,
                10,
                new IdempotencyKey("tx-rollback-created"),
                commandId: 24));

        Assert.True(created.Rollback(InventoryTestData.Context()).IsSuccess);
        Assert.Equal(TransactionState.Aborted, created.State);
        Assert.True(created.Rollback(InventoryTestData.Context()).IsSuccess);
        Assert.False(created.Prepare(InventoryTestData.Context()).IsSuccess);
        Assert.Equal(TransactionState.Aborted, created.Commit(InventoryTestData.Context()).State);

        InventoryTransaction prepared = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                0,
                10,
                new IdempotencyKey("tx-rollback-prepared"),
                commandId: 25));
        Assert.True(prepared.Prepare(InventoryTestData.Context()).IsSuccess);
        Assert.True(prepared.Rollback(InventoryTestData.Context()).IsSuccess);
        Assert.Equal(TransactionState.Aborted, prepared.State);
        Assert.True(prepared.Rollback(InventoryTestData.Context()).IsSuccess);
        Assert.Null(prepared.ReservationToken);
        Assert.Empty(prepared.EventIntents);
        Assert.Equal(0, aggregate.Version);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Transaction_Rollback_AfterCommit_ReturnsInvalidState()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryTransaction transaction = new(
            aggregate,
            InventoryTestData.ReserveCommand(
                InventoryTestData.InventoryRef,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                0,
                10,
                new IdempotencyKey("tx-rollback-committed"),
                commandId: 26));
        Assert.True(transaction.Prepare(InventoryTestData.Context()).IsSuccess);
        Assert.Equal(TransactionState.Committed, transaction.Commit(InventoryTestData.Context()).State);

        Result<Unit> rollback = transaction.Rollback(InventoryTestData.Context());

        Assert.False(rollback.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, rollback.Error.Code);
        Assert.Equal(TransactionState.Committed, transaction.State);
        Assert.Equal(1, aggregate.Version);
    }

    [Fact]
    public void Service_ReserveCommitRelease_RecordsTicksFromInjectedSource()
    {
        FakeTickSource tickSource = new() { CurrentTick = 7 };
        InventoryService service = new(Provider, tickSource);
        Result<InventoryAggregate> created = service.CreateInventory(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]);
        Assert.True(created.IsSuccess);

        Result<ReservationToken> reserved = service.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            20,
            new IdempotencyKey("service-reserve"));
        Assert.True(reserved.IsSuccess);
        Assert.Equal(1, service.Read(InventoryTestData.InventoryRef).Value.Version);
        tickSource.CurrentTick = 8;
        Result<Unit> committed = service.CommitReservation(
            reserved.Value,
            new IdempotencyKey("service-commit"));
        Assert.True(committed.IsSuccess);
        InventorySnapshot snapshot = service.Read(InventoryTestData.InventoryRef).Value;
        Assert.Equal(InventoryTestData.Amount(6), snapshot.Items.Single().OnHand);
        Assert.Equal(Fixed64.Zero, snapshot.Items.Single().Reserved);
        tickSource.CurrentTick = 9;
        Result<ReservationToken> second = service.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            2,
            20,
            new IdempotencyKey("service-reserve-2"));
        Assert.True(second.IsSuccess);
        Result<Unit> released = service.ReleaseReservation(
            second.Value,
            new IdempotencyKey("service-release"));
        Assert.True(released.IsSuccess);
        InventoryState state = service.ExportState(InventoryTestData.InventoryRef).Value;
        Assert.Equal([7L, 8L, 9L, 9L], state.Ledger.Select(entry => entry.Tick).ToArray());
        Assert.Equal(
            [
                InventoryLedgerOperation.ReservationCreated,
                InventoryLedgerOperation.ReservationCommitted,
                InventoryLedgerOperation.ReservationCreated,
                InventoryLedgerOperation.ReservationReleased,
            ],
            state.Ledger.Select(entry => entry.Operation).ToArray());
    }

    [Fact]
    public void Service_ReadAndReserve_UnknownInventory_ReturnNotFound()
    {
        InventoryService service = new(Provider, new FakeTickSource());

        Result<InventorySnapshot> read = service.Read(InventoryTestData.InventoryRef);
        Result<ReservationToken> reserve = service.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("service-missing"));

        Assert.False(read.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, read.Error.Code);
        Assert.Equal(InventoryErrorReasons.InventoryNotFound, read.Error.Message);
        Assert.False(reserve.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, reserve.Error.Code);
    }

    [Fact]
    public void Service_CommitAndRelease_UnknownToken_ReturnNotFound()
    {
        InventoryService service = new(Provider, new FakeTickSource());
        Result<InventoryAggregate> created = service.CreateInventory(InventoryTestData.InventoryRef, InventoryTestData.Amount(100));
        Assert.True(created.IsSuccess);
        ReservationToken unknown = new(new StableId(0xDEAD, 0xBEEF));

        Result<Unit> commit = service.CommitReservation(unknown, new IdempotencyKey("service-unknown-commit"));
        Result<Unit> release = service.ReleaseReservation(unknown, new IdempotencyKey("service-unknown-release"));

        Assert.False(commit.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, commit.Error.Code);
        Assert.False(release.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, release.Error.Code);
    }

    [Fact]
    public void Service_CommitReservation_WithWrongExpectedInventory_ReturnsOwnershipConflict()
    {
        InventoryService service = new(Provider, new FakeTickSource());
        Assert.True(service.CreateInventory(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]).IsSuccess);
        Assert.True(service.CreateInventory(
            InventoryTestData.OtherInventoryRef,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]).IsSuccess);
        ReservationToken token = service.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            20,
            new IdempotencyKey("service-owner-reserve")).Value;

        Result<Unit> wrongOwner = service.CommitReservation(
            InventoryTestData.OtherInventoryRef,
            token,
            new IdempotencyKey("service-owner-commit"));
        Result<Unit> rightOwner = service.CommitReservation(
            InventoryTestData.InventoryRef,
            token,
            new IdempotencyKey("service-owner-commit"));

        Assert.False(wrongOwner.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, wrongOwner.Error.Code);
        Assert.True(rightOwner.IsSuccess);
        Assert.Equal(InventoryTestData.Amount(6), service.Read(InventoryTestData.InventoryRef).Value.Items.Single().OnHand);
        Assert.Equal(InventoryTestData.Amount(10), service.Read(InventoryTestData.OtherInventoryRef).Value.Items.Single().OnHand);
    }

    [Fact]
    public void Service_ReleaseReservation_WithWrongExpectedInventory_ReturnsOwnershipConflict()
    {
        InventoryService service = new(Provider, new FakeTickSource());
        Assert.True(service.CreateInventory(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]).IsSuccess);
        Assert.True(service.CreateInventory(
            InventoryTestData.OtherInventoryRef,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]).IsSuccess);
        ReservationToken token = service.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            20,
            new IdempotencyKey("service-release-owner-reserve")).Value;

        Result<Unit> wrongOwner = service.ReleaseReservation(
            InventoryTestData.OtherInventoryRef,
            token,
            new IdempotencyKey("service-release-owner-release"));

        Assert.False(wrongOwner.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, wrongOwner.Error.Code);
        Assert.Equal(ReservationState.Reserved, service.GetReservation(InventoryTestData.InventoryRef, token).Value.State);
        Assert.Equal(InventoryTestData.Amount(4), service.Read(InventoryTestData.InventoryRef).Value.Items.Single().Reserved);
    }

    [Fact]
    public void Service_ExpireDue_UsesInjectedTickSourceAndFreesReserved()
    {
        FakeTickSource tickSource = new() { CurrentTick = 0 };
        InventoryService service = new(Provider, tickSource);
        Assert.True(service.CreateInventory(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(14),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]).IsSuccess);
        ReservationToken token = service.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("service-expire-reserve")).Value;
        tickSource.CurrentTick = 6;

        Result<IReadOnlyList<ReservationToken>> expired = service.ExpireDue();

        Assert.True(expired.IsSuccess);
        Assert.Equal([token], expired.Value.ToArray());
        InventorySnapshot snapshot = service.Read(InventoryTestData.InventoryRef).Value;
        Assert.Equal(InventoryTestData.Amount(10), snapshot.Items.Single().OnHand);
        Assert.Equal(Fixed64.Zero, snapshot.Items.Single().Reserved);
        Result<IReadOnlyList<ReservationToken>> second = service.ExpireDue();
        Assert.True(second.IsSuccess);
        Assert.Empty(second.Value);
    }

    [Fact]
    public void Service_RestoreInventory_RoutesReservationsByTokenAndContinuesCommit()
    {
        FakeTickSource tickSource = new();
        InventoryService original = new(Provider, tickSource);
        Assert.True(original.CreateInventory(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(10), Fixed64.Zero)]).IsSuccess);
        ReservationToken token = original.Reserve(
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("service-restore-reserve")).Value;
        InventoryState exported = original.ExportState(InventoryTestData.InventoryRef).Value;

        InventoryService restoredService = new(Provider, tickSource);
        Result<InventoryAggregate> restored = restoredService.RestoreInventory(exported);
        Assert.True(restored.IsSuccess);
        Assert.Equal(exported.Version, restoredService.Read(InventoryTestData.InventoryRef).Value.Version);
        Result<Unit> committed = restoredService.CommitReservation(
            token,
            new IdempotencyKey("service-restore-commit"));

        Assert.True(committed.IsSuccess);
        InventoryState after = restoredService.ExportState(InventoryTestData.InventoryRef).Value;
        Assert.Equal(2, after.Version);
        Assert.Equal(InventoryTestData.Amount(6), after.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(Fixed64.Zero, after.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(2, after.LedgerSequence);
    }

    [Fact]
    public void TransactionContracts_EnumValuesAndWrappers_MatchApiTxContract()
    {
        StableId stableId = new(0x1122, 0x3344);
        TransactionId transactionId = new(stableId);
        ReservationToken reservationToken = new(stableId);
        TransactionResult result = new(transactionId, TransactionState.Prepared, ErrorCode.None, null, 3);

        Assert.Equal(stableId, transactionId.Value);
        Assert.Equal(stableId, reservationToken.Value);
        Assert.Equal(transactionId, result.Id);
        Assert.Equal(TransactionState.Prepared, result.State);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.Equal(3, result.NewVersion);
        Assert.Equal(0, (byte)TransactionState.Created);
        Assert.Equal(1, (byte)TransactionState.Preparing);
        Assert.Equal(2, (byte)TransactionState.Prepared);
        Assert.Equal(3, (byte)TransactionState.Committed);
        Assert.Equal(4, (byte)TransactionState.Aborted);
        Assert.Equal(5, (byte)TransactionState.Faulted);
        Assert.Equal("gsr.economy.inventory-changed", InventoryEventSchemas.InventoryChanged.Value);
        Assert.Equal(1, InventoryEventSchemas.InventoryChangedVersion);
    }
}
