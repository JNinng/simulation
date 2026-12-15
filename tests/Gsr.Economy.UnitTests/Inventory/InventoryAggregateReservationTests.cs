using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Xunit;

namespace Gsr.Economy.UnitTests.Inventory;

public sealed class InventoryAggregateReservationTests
{
    private static readonly FakeDefinitionProvider Provider = InventoryTestData.CreateProvider(
        InventoryTestData.WheatDefinition,
        InventoryTestData.WoodDefinition);

    [Fact]
    public void Reserve_ValidRequest_UpdatesReservedBalanceAndVersion()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        IdempotencyKey key = new("reserve-1");

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            key,
            0);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Value.IsEmpty);
        Assert.Equal(1, aggregate.Version);
        InventoryItemBalance balance = aggregate.ReadBalance(InventoryTestData.Wheat).Value;
        Assert.Equal(InventoryTestData.Amount(10), balance.OnHand);
        Assert.Equal(InventoryTestData.Amount(4), balance.Reserved);
        ItemReservation reservation = aggregate.GetReservation(result.Value).Value;
        Assert.Equal(InventoryTestData.Wheat, reservation.Item);
        Assert.Equal(InventoryTestData.Amount(4), reservation.Quantity);
        Assert.Equal(0, reservation.OwnerVersion);
        Assert.Equal(10, reservation.ExpiryTick);
        Assert.Equal(key, reservation.IdempotencyKey);
        Assert.Equal(ReservationState.Reserved, reservation.State);
    }

    [Fact]
    public void Reserve_SuccessfulOperations_IncrementVersionStrictlyAndAppendOrderedLedger()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        ReservationToken first = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        Assert.Equal(1, aggregate.Version);
        ReservationToken second = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("reserve-2"),
            1).Value;
        Assert.Equal(2, aggregate.Version);
        Result<Unit> released = aggregate.ReleaseReservation(second, new IdempotencyKey("release-2"), 2);
        Assert.True(released.IsSuccess);
        Assert.Equal(3, aggregate.Version);
        Assert.NotEqual(first, second);

        InventoryState state = aggregate.ExportState();
        Assert.Equal(3, state.Version);
        Assert.Equal(3, state.LedgerSequence);
        Assert.Equal([1L, 2L, 3L], state.Ledger.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(
            [
                InventoryLedgerOperation.ReservationCreated,
                InventoryLedgerOperation.ReservationCreated,
                InventoryLedgerOperation.ReservationReleased,
            ],
            state.Ledger.Select(entry => entry.Operation).ToArray());
        Assert.Equal(
            [new IdempotencyKey("reserve-1"), new IdempotencyKey("reserve-2"), new IdempotencyKey("release-2")],
            state.Ledger.Select(entry => entry.IdempotencyKey).ToArray());
    }

    [Fact]
    public void Reserve_FractionalQuantity_KeepsExactFixed64RawUnits()
    {
        long capacityRaw = 20L << Fixed64.FractionalBits;
        long onHandRaw = (5L << Fixed64.FractionalBits) + (1L << (Fixed64.FractionalBits - 1));
        long reserveRaw = (1L << Fixed64.FractionalBits) + (1L << (Fixed64.FractionalBits - 1));
        Result<InventoryAggregate> created = InventoryAggregate.Create(
            InventoryTestData.InventoryRef,
            new Fixed64(capacityRaw),
            Provider,
            [new InventoryItemBalance(InventoryTestData.Wheat, new Fixed64(onHandRaw), Fixed64.Zero)],
            0);
        Assert.True(created.IsSuccess);

        Result<ReservationToken> result = created.Value.Reserve(
            InventoryTestData.Wheat,
            new Fixed64(reserveRaw),
            0,
            10,
            new IdempotencyKey("reserve-fraction"),
            0);

        Assert.True(result.IsSuccess);
        InventoryItemBalance balance = created.Value.ReadBalance(InventoryTestData.Wheat).Value;
        Assert.Equal(onHandRaw, balance.OnHand.Raw);
        Assert.Equal(reserveRaw, balance.Reserved.Raw);
    }

    [Fact]
    public void Reserve_ReplaySameKeyAndRequest_ReturnsOriginalTokenWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        IdempotencyKey key = new("reserve-replay");
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            key,
            0).Value;
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> replay = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            key,
            5);

        Assert.True(replay.IsSuccess);
        Assert.Equal(token, replay.Value);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(before.Reservations.Count, aggregate.ExportState().Reservations.Count);
        Assert.Equal(before.Reserved[InventoryTestData.Wheat], aggregate.ExportState().Reserved[InventoryTestData.Wheat]);
    }

    [Fact]
    public void Reserve_SameKeyDifferentQuantity_ReturnsConcurrencyConflictWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        IdempotencyKey key = new("reserve-conflict");
        _ = aggregate.Reserve(InventoryTestData.Wheat, InventoryTestData.Amount(4), 0, 10, key, 0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(5),
            0,
            10,
            key,
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.IdempotencyConflict, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void Reserve_SameKeyDifferentStack_ReturnsConcurrencyConflictWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        IdempotencyKey key = new("reserve-stack-conflict");
        _ = aggregate.Reserve(InventoryTestData.Wheat, InventoryTestData.Amount(4), 0, 10, key, 0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wood,
            InventoryTestData.Amount(4),
            0,
            10,
            key,
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.IdempotencyConflict, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Reserve_SameKeyDifferentExpiryTick_ReturnsConcurrencyConflictWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        IdempotencyKey key = new("reserve-expiry-conflict");
        _ = aggregate.Reserve(InventoryTestData.Wheat, InventoryTestData.Amount(4), 0, 10, key, 0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            11,
            key,
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.IdempotencyConflict, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Reserve_SameKeyAfterVersionAdvanced_ReturnsOriginalTokenWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        IdempotencyKey reserveKey = new("reserve-advanced");
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            reserveKey,
            0).Value;
        Result<Unit> committed = aggregate.CommitReservation(token, new IdempotencyKey("commit-1"), 1);
        Assert.True(committed.IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> replay = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            reserveKey,
            2);

        Assert.True(replay.IsSuccess);
        Assert.Equal(token, replay.Value);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void CommitReservation_AfterReserve_DeductsOnHandAndReserved()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        IdempotencyKey commitKey = new("commit-1");

        Result<Unit> result = aggregate.CommitReservation(token, commitKey, 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, aggregate.Version);
        InventoryItemBalance balance = aggregate.ReadBalance(InventoryTestData.Wheat).Value;
        Assert.Equal(InventoryTestData.Amount(6), balance.OnHand);
        Assert.Equal(Fixed64.Zero, balance.Reserved);
        Assert.Equal(ReservationState.Committed, aggregate.GetReservation(token).Value.State);
        InventoryState state = aggregate.ExportState();
        Assert.Equal(2, state.LedgerSequence);
        LedgerEntry committed = state.Ledger[1];
        Assert.Equal(2, committed.Sequence);
        Assert.Equal(InventoryLedgerOperation.ReservationCommitted, committed.Operation);
        Assert.Equal(InventoryTestData.Wheat, committed.Item);
        Assert.Equal(InventoryTestData.Amount(4), committed.Quantity);
        Assert.Equal(commitKey, committed.IdempotencyKey);
        Assert.Equal(2, committed.Tick);
        Assert.Equal(InventoryTestData.InventoryRef, committed.Source);
        Assert.Equal(token, committed.Reservation);
    }

    [Fact]
    public void CommitReservation_SameKeyReplay_IsIdempotent()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        IdempotencyKey commitKey = new("commit-replay");
        Assert.True(aggregate.CommitReservation(token, commitKey, 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> replay = aggregate.CommitReservation(token, commitKey, 50);

        Assert.True(replay.IsSuccess);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(before.OnHand[InventoryTestData.Wheat], aggregate.ExportState().OnHand[InventoryTestData.Wheat]);
        Assert.Equal(before.Reserved[InventoryTestData.Wheat], aggregate.ExportState().Reserved[InventoryTestData.Wheat]);
    }

    [Fact]
    public void CommitReservation_DifferentKeySameCommittedToken_ReturnsConcurrencyConflict()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        Assert.True(aggregate.CommitReservation(token, new IdempotencyKey("commit-1"), 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.CommitReservation(token, new IdempotencyKey("commit-2"), 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationAlreadyCommitted, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void CommitReservation_SameKeyDifferentToken_ReturnsConcurrencyConflict()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken first = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        ReservationToken second = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            1,
            10,
            new IdempotencyKey("reserve-2"),
            0).Value;
        IdempotencyKey commitKey = new("commit-shared");
        Assert.True(aggregate.CommitReservation(first, commitKey, 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.CommitReservation(second, commitKey, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.IdempotencyConflict, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(ReservationState.Reserved, aggregate.GetReservation(second).Value.State);
        Assert.Equal(InventoryTestData.Amount(2), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void CommitReservation_UnknownToken_ReturnsNotFound()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken unknown = new(new StableId(0xDEAD, 0xBEEF));

        Result<Unit> result = aggregate.CommitReservation(unknown, new IdempotencyKey("commit-unknown"), 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationNotFound, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void CommitReservation_EmptyToken_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<Unit> result = aggregate.CommitReservation(default, new IdempotencyKey("commit-empty"), 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void CommitReservation_TokenFromAnotherInventory_ReturnsNotFound()
    {
        InventoryAggregate first = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryAggregate second = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            10,
            inventory: InventoryTestData.OtherInventoryRef);
        ReservationToken token = first.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("reserve-other"),
            0).Value;

        Result<Unit> result = second.CommitReservation(token, new IdempotencyKey("commit-other"), 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(0, second.Version);
        Assert.Empty(second.ExportState().Reservations);
    }

    [Fact]
    public void ReleaseReservation_AfterReserve_ReducesOnlyReserved()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        IdempotencyKey releaseKey = new("release-1");

        Result<Unit> result = aggregate.ReleaseReservation(token, releaseKey, 3);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, aggregate.Version);
        InventoryItemBalance balance = aggregate.ReadBalance(InventoryTestData.Wheat).Value;
        Assert.Equal(InventoryTestData.Amount(10), balance.OnHand);
        Assert.Equal(Fixed64.Zero, balance.Reserved);
        Assert.Equal(ReservationState.Released, aggregate.GetReservation(token).Value.State);
        LedgerEntry released = aggregate.ExportState().Ledger[1];
        Assert.Equal(InventoryLedgerOperation.ReservationReleased, released.Operation);
        Assert.Equal(releaseKey, released.IdempotencyKey);
        Assert.Equal(3, released.Tick);
        Assert.Equal(token, released.Reservation);
    }

    [Fact]
    public void ReleaseReservation_SameKeyReplay_IsIdempotent()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        IdempotencyKey releaseKey = new("release-replay");
        Assert.True(aggregate.ReleaseReservation(token, releaseKey, 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> replay = aggregate.ReleaseReservation(token, releaseKey, 4);

        Assert.True(replay.IsSuccess);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void ReleaseReservation_DifferentKeySameReleasedToken_ReturnsConcurrencyConflict()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        Assert.True(aggregate.ReleaseReservation(token, new IdempotencyKey("release-1"), 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.ReleaseReservation(token, new IdempotencyKey("release-2"), 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationAlreadyReleased, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void ReleaseReservation_AfterCommit_ReturnsInvalidState()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        Assert.True(aggregate.CommitReservation(token, new IdempotencyKey("commit-1"), 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.ReleaseReservation(token, new IdempotencyKey("release-1"), 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationAlreadyCommitted, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
    }

    [Fact]
    public void CommitReservation_AfterRelease_ReturnsInvalidState()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0).Value;
        Assert.True(aggregate.ReleaseReservation(token, new IdempotencyKey("release-1"), 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.CommitReservation(token, new IdempotencyKey("commit-1"), 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationAlreadyReleased, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
    }

    [Fact]
    public void Reserve_StaleExpectedVersion_ReturnsConcurrencyConflictWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            new IdempotencyKey("reserve-2"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ExpectedVersionMismatch, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(1), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Reserve_FutureExpectedVersion_ReturnsConcurrencyConflictWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("reserve-future"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
        Assert.Empty(aggregate.ExportState().Reservations);
    }

    [Fact]
    public void Reserve_MoreThanAvailable_ReturnsDomainRejectedWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 3);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("reserve-insufficient"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InsufficientAvailable, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
        Assert.Empty(aggregate.ExportState().Reservations);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Reserve_PartiallyReservedStock_RejectsRequestAboveRemainingAvailable()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 5);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("reserve-1"),
            0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            1,
            10,
            new IdempotencyKey("reserve-2"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InsufficientAvailable, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(3), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void Reserve_NonPositiveQuantity_ReturnsInvalidArgument(long quantity)
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(quantity),
            0,
            10,
            new IdempotencyKey("reserve-invalid-qty"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InvalidQuantity, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_NegativeCurrentTick_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("reserve-negative-tick"),
            -1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InvalidCurrentTick, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void Reserve_InvalidExpiryTick_ReturnsInvalidArgument(long expiresAtTick)
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            expiresAtTick,
            new IdempotencyKey("reserve-invalid-expiry"),
            5);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InvalidExpiryTick, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void CommitReservation_AfterExpiryTick_ReturnsDomainRejectedReservationExpiredWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expiring"),
            0).Value;
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.CommitReservation(token, new IdempotencyKey("commit-expired"), 6);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationExpired, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(InventoryTestData.Amount(10), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Equal(ReservationState.Reserved, aggregate.GetReservation(token).Value.State);
    }

    [Fact]
    public void CommitReservation_AtExpiryTickBoundary_Succeeds()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-boundary"),
            0).Value;

        Result<Unit> result = aggregate.CommitReservation(token, new IdempotencyKey("commit-boundary"), 5);

        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryTestData.Amount(6), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(ReservationState.Committed, aggregate.GetReservation(token).Value.State);
    }

    [Fact]
    public void CommitReservation_AfterExpireDue_ReturnsDomainRejectedReservationExpired()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expire-commit"),
            0).Value;
        Assert.True(aggregate.ExpireDue(6).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.CommitReservation(token, new IdempotencyKey("commit-after-expire"), 6);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ReservationExpired, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(ReservationState.Expired, aggregate.GetReservation(token).Value.State);
    }

    [Fact]
    public void ExpireDue_AtExpiryTick_DoesNotExpireReservation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-boundary-expire"),
            0);
        InventoryState before = aggregate.ExportState();

        Result<IReadOnlyList<ReservationToken>> result = aggregate.ExpireDue(5);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void ExpireDue_PastExpiry_ExpiresReservationAndFreesCapacityForReReserve()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            10,
            capacity: 14);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expire"),
            0).Value;

        Result<IReadOnlyList<ReservationToken>> expired = aggregate.ExpireDue(6);

        Assert.True(expired.IsSuccess);
        Assert.Equal([token], expired.Value.ToArray());
        Assert.Equal(2, aggregate.Version);
        InventoryItemBalance balance = aggregate.ReadBalance(InventoryTestData.Wheat).Value;
        Assert.Equal(InventoryTestData.Amount(10), balance.OnHand);
        Assert.Equal(Fixed64.Zero, balance.Reserved);
        Assert.Equal(ReservationState.Expired, aggregate.GetReservation(token).Value.State);
        LedgerEntry entry = aggregate.ExportState().Ledger[1];
        Assert.Equal(InventoryLedgerOperation.ReservationExpired, entry.Operation);
        Assert.Equal(new IdempotencyKey("reserve-expire"), entry.IdempotencyKey);
        Assert.Equal(6, entry.Tick);
        Assert.Equal(token, entry.Reservation);

        Result<ReservationToken> reReserved = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            2,
            10,
            new IdempotencyKey("reserve-again"),
            6);

        Assert.True(reReserved.IsSuccess);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void ExpireDue_CalledTwice_SecondCallIsNoOp()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expire-twice"),
            0);
        Assert.True(aggregate.ExpireDue(6).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<IReadOnlyList<ReservationToken>> second = aggregate.ExpireDue(7);

        Assert.True(second.IsSuccess);
        Assert.Empty(second.Value);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void ExpireDue_MultipleReservations_ExpiresByExpiryThenTokenOrder()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10, capacity: 100);
        ReservationToken late = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            20,
            new IdempotencyKey("reserve-late"),
            0).Value;
        ReservationToken early = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("reserve-early"),
            0).Value;

        Result<IReadOnlyList<ReservationToken>> expired = aggregate.ExpireDue(25);

        Assert.True(expired.IsSuccess);
        Assert.Equal([early, late], expired.Value.ToArray());
        Assert.Equal(ReservationState.Expired, aggregate.GetReservation(early).Value.State);
        Assert.Equal(ReservationState.Expired, aggregate.GetReservation(late).Value.State);
        Assert.Equal(4, aggregate.Version);
        InventoryState state = aggregate.ExportState();
        Assert.Equal(
            [InventoryLedgerOperation.ReservationExpired, InventoryLedgerOperation.ReservationExpired],
            state.Ledger.Skip(2).Select(entry => entry.Operation).ToArray());
        Assert.Equal([early, late], state.Ledger.Skip(2).Select(entry => entry.Reservation!.Value).ToArray());
    }

    [Fact]
    public void ReleaseReservation_PastExpiry_RecordsReservationExpiredAndFreesReserved()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expired-release"),
            0).Value;
        IdempotencyKey releaseKey = new("release-expired");

        Result<Unit> result = aggregate.ReleaseReservation(token, releaseKey, 6);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, aggregate.Version);
        Assert.Equal(ReservationState.Expired, aggregate.GetReservation(token).Value.State);
        Assert.Equal(InventoryTestData.Amount(10), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        LedgerEntry entry = aggregate.ExportState().Ledger[1];
        Assert.Equal(InventoryLedgerOperation.ReservationExpired, entry.Operation);
        Assert.Equal(releaseKey, entry.IdempotencyKey);
        Assert.Equal(6, entry.Tick);
    }

    [Fact]
    public void ReleaseReservation_PastExpiryReplaySameKey_IsIdempotent()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expired-replay"),
            0).Value;
        IdempotencyKey releaseKey = new("release-expired-replay");
        Assert.True(aggregate.ReleaseReservation(token, releaseKey, 6).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> replay = aggregate.ReleaseReservation(token, releaseKey, 7);

        Assert.True(replay.IsSuccess);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(ReservationState.Expired, aggregate.GetReservation(token).Value.State);
    }

    [Fact]
    public void ReleaseReservation_AfterExpireDue_IsIdempotentNoOp()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            5,
            new IdempotencyKey("reserve-expired-noop"),
            0).Value;
        Assert.True(aggregate.ExpireDue(6).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<Unit> result = aggregate.ReleaseReservation(token, new IdempotencyKey("release-after-expire"), 7);

        Assert.True(result.IsSuccess);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }
}
