using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Xunit;

namespace Gsr.Economy.UnitTests.Inventory;

public sealed class InventorySnapshotRestoreTests
{
    private static readonly FakeDefinitionProvider Provider = InventoryTestData.CreateProvider(
        InventoryTestData.WheatDefinition,
        InventoryTestData.WoodDefinition);

    [Fact]
    public void ReadSnapshot_ItemsSortedStableAndReadOnly()
    {
        ItemStackKey wheatNormal = InventoryTestData.Stack(InventoryTestData.WheatDefinition, "normal");
        ItemStackKey wheatFine = InventoryTestData.Stack(InventoryTestData.WheatDefinition, "fine");
        ItemStackKey woodNormal = InventoryTestData.Stack(InventoryTestData.WoodDefinition, "normal");
        InventoryAggregate aggregate = InventoryTestData.CreateAggregate(
            Provider,
            null,
            100,
            0,
            (woodNormal, 2),
            (wheatNormal, 5),
            (wheatFine, 1));

        InventorySnapshot snapshot = aggregate.ReadSnapshot();

        Assert.Equal(0, snapshot.Version);
        Assert.Equal(InventoryTestData.InventoryRef, snapshot.Inventory);
        Assert.Equal(InventoryTestData.Amount(100), snapshot.Capacity);
        Assert.Equal([wheatFine, wheatNormal, woodNormal], snapshot.Items.Select(item => item.Stack).ToArray());
        Assert.Equal(
            [
                InventoryTestData.Amount(1),
                InventoryTestData.Amount(5),
                InventoryTestData.Amount(2),
            ],
            snapshot.Items.Select(item => item.OnHand).ToArray());
        Assert.All(snapshot.Items, item => Assert.Equal(Fixed64.Zero, item.Reserved));
        IList<InventoryItemBalance> mutableView = Assert.IsAssignableFrom<IList<InventoryItemBalance>>(snapshot.Items);
        Assert.Throws<NotSupportedException>(() => mutableView.Add(
            new InventoryItemBalance(woodNormal, Fixed64.Zero, Fixed64.Zero)));
    }

    [Fact]
    public void ReadSnapshot_AfterMutation_PreviousSnapshotRemainsUnchanged()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventorySnapshot before = aggregate.ReadSnapshot();

        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("snapshot-isolation"),
            0);
        InventorySnapshot after = aggregate.ReadSnapshot();

        Assert.Equal(0, before.Version);
        Assert.Equal(Fixed64.Zero, before.Items.Single().Reserved);
        Assert.Equal(1, after.Version);
        Assert.Equal(InventoryTestData.Amount(4), after.Items.Single().Reserved);
        Assert.NotSame(before.Items, after.Items);
    }

    [Fact]
    public void ExportState_ReadOnlyCollections_RejectMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("export-readonly"),
            0).Value;
        Assert.True(aggregate.CommitReservation(token, new IdempotencyKey("export-commit"), 1).IsSuccess);

        InventoryState state = aggregate.ExportState();

        IDictionary<ItemStackKey, Fixed64> onHand = Assert.IsAssignableFrom<IDictionary<ItemStackKey, Fixed64>>(state.OnHand);
        IDictionary<ItemStackKey, Fixed64> reserved = Assert.IsAssignableFrom<IDictionary<ItemStackKey, Fixed64>>(state.Reserved);
        IDictionary<ReservationToken, ItemReservation> reservations =
            Assert.IsAssignableFrom<IDictionary<ReservationToken, ItemReservation>>(state.Reservations);
        IList<LedgerEntry> ledger = Assert.IsAssignableFrom<IList<LedgerEntry>>(state.Ledger);
        IList<InventoryIdempotencyRecord> idempotency =
            Assert.IsAssignableFrom<IList<InventoryIdempotencyRecord>>(state.Idempotency!);
        Assert.Throws<NotSupportedException>(() => onHand[InventoryTestData.Wheat] = InventoryTestData.Amount(99));
        Assert.Throws<NotSupportedException>(() => reserved[InventoryTestData.Wheat] = InventoryTestData.Amount(99));
        Assert.Throws<NotSupportedException>(() => reservations.Remove(token));
        Assert.Throws<NotSupportedException>(() => ledger.Add(state.Ledger[0]));
        Assert.Throws<NotSupportedException>(() => idempotency.Clear());
    }

    [Fact]
    public void ExportState_AfterMixedOperations_ContainsExactPersistedFields()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken committedToken = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("export-reserve-1"),
            0).Value;
        Assert.True(aggregate.CommitReservation(committedToken, new IdempotencyKey("export-commit-1"), 2).IsSuccess);
        ReservationToken activeToken = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            2,
            10,
            new IdempotencyKey("export-reserve-2"),
            0).Value;

        InventoryState state = aggregate.ExportState();

        Assert.Equal(InventoryTestData.InventoryRef, state.Id);
        Assert.Equal(3, state.Version);
        Assert.Equal(InventoryTestData.Amount(100), state.Capacity);
        Assert.Equal(InventoryTestData.Amount(6), state.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(InventoryTestData.Amount(3), state.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(2, state.Reservations.Count);
        Assert.Equal(ReservationState.Committed, state.Reservations[committedToken].State);
        Assert.Equal(ReservationState.Reserved, state.Reservations[activeToken].State);
        Assert.Equal(3, state.LedgerSequence);
        Assert.Equal(3, state.Ledger.Count);
        Assert.Equal(InventoryStatus.Active, state.Status);
        Assert.NotNull(state.Idempotency);
        Assert.Equal(3, state.Idempotency!.Count);
        Assert.Equal(
            [
                new IdempotencyKey("export-commit-1"),
                new IdempotencyKey("export-reserve-1"),
                new IdempotencyKey("export-reserve-2"),
            ],
            state.Idempotency.Select(record => record.Key).ToArray());
    }

    [Fact]
    public void Restore_RoundTrip_PreservesBalancesReservationsLedgerAndIdempotency()
    {
        InventoryAggregate original = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken committed = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("round-reserve-1"),
            0).Value;
        Assert.True(original.CommitReservation(committed, new IdempotencyKey("round-commit-1"), 1).IsSuccess);
        ReservationToken active = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            2,
            20,
            new IdempotencyKey("round-reserve-2"),
            2).Value;
        ReservationToken released = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            3,
            5,
            new IdempotencyKey("round-reserve-3"),
            3).Value;
        Assert.True(original.ReleaseReservation(released, new IdempotencyKey("round-release-3"), 4).IsSuccess);
        ReservationToken expired = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            5,
            5,
            new IdempotencyKey("round-reserve-4"),
            5).Value;
        Assert.True(original.ExpireDue(6).IsSuccess);
        InventoryState exported = original.ExportState();

        Result<InventoryAggregate> restoredResult = InventoryAggregate.Restore(exported, Provider);

        Assert.True(restoredResult.IsSuccess);
        InventoryState restored = restoredResult.Value.ExportState();
        Assert.Equal(exported.Id, restored.Id);
        Assert.Equal(exported.Version, restored.Version);
        Assert.Equal(exported.Capacity, restored.Capacity);
        Assert.Equal(exported.Status, restored.Status);
        Assert.Equal(exported.LedgerSequence, restored.LedgerSequence);
        Assert.Equal(exported.Ledger.ToArray(), restored.Ledger.ToArray());
        Assert.Equal(exported.OnHand.Count, restored.OnHand.Count);
        Assert.Equal(exported.OnHand[InventoryTestData.Wheat], restored.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(exported.Reserved[InventoryTestData.Wheat], restored.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(exported.Reservations.Count, restored.Reservations.Count);
        Assert.Equal(exported.Reservations[active], restored.Reservations[active]);
        Assert.Equal(ReservationState.Reserved, restored.Reservations[active].State);
        Assert.Equal(exported.Reservations[committed], restored.Reservations[committed]);
        Assert.Equal(exported.Reservations[released], restored.Reservations[released]);
        Assert.Equal(exported.Reservations[expired], restored.Reservations[expired]);
        Assert.Equal(exported.Idempotency!.ToArray(), restored.Idempotency!.ToArray());
        InventorySnapshot originalSnapshot = original.ReadSnapshot();
        InventorySnapshot restoredSnapshot = restoredResult.Value.ReadSnapshot();
        Assert.Equal(originalSnapshot.Inventory, restoredSnapshot.Inventory);
        Assert.Equal(originalSnapshot.Version, restoredSnapshot.Version);
        Assert.Equal(originalSnapshot.Capacity, restoredSnapshot.Capacity);
        Assert.Equal(originalSnapshot.Items.ToArray(), restoredSnapshot.Items.ToArray());
    }

    [Fact]
    public void Restore_UnfinishedReservation_ContinuesCommitIdenticallyToUninterruptedRun()
    {
        InventoryAggregate continuous = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = continuous.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("continue-reserve"),
            0).Value;
        InventoryState snapshotState = continuous.ExportState();
        Result<InventoryAggregate> restoredResult = InventoryAggregate.Restore(snapshotState, Provider);
        Assert.True(restoredResult.IsSuccess);
        InventoryAggregate restored = restoredResult.Value;

        Result<Unit> continuousCommit = continuous.CommitReservation(token, new IdempotencyKey("continue-commit"), 2);
        Result<Unit> restoredCommit = restored.CommitReservation(token, new IdempotencyKey("continue-commit"), 2);

        Assert.True(continuousCommit.IsSuccess);
        Assert.True(restoredCommit.IsSuccess);
        AssertInventoryStatesEqual(continuous.ExportState(), restored.ExportState());
        Assert.True(restored.CommitReservation(token, new IdempotencyKey("continue-commit"), 3).IsSuccess);
        Assert.True(restored.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("continue-reserve"),
            0).IsSuccess);
        AssertInventoryStatesEqual(continuous.ExportState(), restored.ExportState());
    }

    [Fact]
    public void Restore_UnfinishedReservation_ContinuesReleaseIdenticallyToUninterruptedRun()
    {
        InventoryAggregate continuous = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = continuous.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("continue-release-reserve"),
            0).Value;
        Result<InventoryAggregate> restoredResult = InventoryAggregate.Restore(continuous.ExportState(), Provider);
        Assert.True(restoredResult.IsSuccess);
        InventoryAggregate restored = restoredResult.Value;

        Result<Unit> continuousRelease = continuous.ReleaseReservation(
            token,
            new IdempotencyKey("continue-release"),
            2);
        Result<Unit> restoredRelease = restored.ReleaseReservation(
            token,
            new IdempotencyKey("continue-release"),
            2);

        Assert.True(continuousRelease.IsSuccess);
        Assert.True(restoredRelease.IsSuccess);
        AssertInventoryStatesEqual(continuous.ExportState(), restored.ExportState());
        Assert.True(restored.ReleaseReservation(token, new IdempotencyKey("continue-release"), 3).IsSuccess);
        AssertInventoryStatesEqual(continuous.ExportState(), restored.ExportState());
    }

    [Fact]
    public void Restore_StateWithoutIdempotencyList_RebuildsIndexFromLedger()
    {
        InventoryAggregate original = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken committed = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            new IdempotencyKey("rebuild-reserve-1"),
            0).Value;
        Assert.True(original.CommitReservation(committed, new IdempotencyKey("rebuild-commit-1"), 1).IsSuccess);
        ReservationToken released = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            2,
            10,
            new IdempotencyKey("rebuild-reserve-2"),
            0).Value;
        Assert.True(original.ReleaseReservation(released, new IdempotencyKey("rebuild-release-2"), 3).IsSuccess);
        InventoryState withoutIndex = original.ExportState() with { Idempotency = null };

        Result<InventoryAggregate> restoredResult = InventoryAggregate.Restore(withoutIndex, Provider);
        Assert.True(restoredResult.IsSuccess);
        InventoryAggregate restored = restoredResult.Value;
        InventoryState beforeReplay = restored.ExportState();

        Result<ReservationToken> reserveReplay = restored.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            new IdempotencyKey("rebuild-reserve-1"),
            0);
        Result<Unit> commitReplay = restored.CommitReservation(committed, new IdempotencyKey("rebuild-commit-1"), 1);
        Result<Unit> releaseReplay = restored.ReleaseReservation(released, new IdempotencyKey("rebuild-release-2"), 3);

        Assert.True(reserveReplay.IsSuccess);
        Assert.Equal(committed, reserveReplay.Value);
        Assert.True(commitReplay.IsSuccess);
        Assert.True(releaseReplay.IsSuccess);
        Assert.Equal(beforeReplay.Version, restored.Version);
        Assert.Equal(beforeReplay.LedgerSequence, restored.ExportState().LedgerSequence);
    }

    [Fact]
    public void Restore_ReservedBalanceDoesNotMatchActiveReservations_ReturnsValidationFailed()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("restore-mismatch"),
            0);
        InventoryState state = aggregate.ExportState();
        Dictionary<ItemStackKey, Fixed64> emptyReserved = [];

        InventoryState corrupted = state with { Reserved = emptyReserved };

        Result<InventoryAggregate> result = InventoryAggregate.Restore(corrupted, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_ReservedExceedsOnHand_ReturnsValidationFailed()
    {
        InventoryState state = new(
            InventoryTestData.InventoryRef,
            1,
            InventoryTestData.Amount(10),
            new Dictionary<ItemStackKey, Fixed64> { [InventoryTestData.Wheat] = InventoryTestData.Amount(1) },
            new Dictionary<ItemStackKey, Fixed64> { [InventoryTestData.Wheat] = InventoryTestData.Amount(2) },
            new Dictionary<ReservationToken, ItemReservation>(),
            0,
            []);

        Result<InventoryAggregate> result = InventoryAggregate.Restore(state, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_NegativeBalance_ReturnsValidationFailed()
    {
        InventoryState state = new(
            InventoryTestData.InventoryRef,
            0,
            InventoryTestData.Amount(10),
            new Dictionary<ItemStackKey, Fixed64> { [InventoryTestData.Wheat] = InventoryTestData.Amount(-1) },
            new Dictionary<ItemStackKey, Fixed64> { [InventoryTestData.Wheat] = Fixed64.Zero },
            new Dictionary<ReservationToken, ItemReservation>(),
            0,
            []);

        Result<InventoryAggregate> result = InventoryAggregate.Restore(state, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_TotalBalanceExceedsCapacity_ReturnsValidationFailed()
    {
        InventoryState state = new(
            InventoryTestData.InventoryRef,
            0,
            InventoryTestData.Amount(5),
            new Dictionary<ItemStackKey, Fixed64> { [InventoryTestData.Wheat] = InventoryTestData.Amount(6) },
            new Dictionary<ItemStackKey, Fixed64> { [InventoryTestData.Wheat] = Fixed64.Zero },
            new Dictionary<ReservationToken, ItemReservation>(),
            0,
            []);

        Result<InventoryAggregate> result = InventoryAggregate.Restore(state, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_UndefinedStatus_ReturnsValidationFailed()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryState corrupted = aggregate.ExportState() with { Status = (InventoryStatus)0 };

        Result<InventoryAggregate> result = InventoryAggregate.Restore(corrupted, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_NegativeVersion_ReturnsValidationFailed()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryState corrupted = aggregate.ExportState() with { Version = -1 };

        Result<InventoryAggregate> result = InventoryAggregate.Restore(corrupted, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_MismatchedLedgerSequence_ReturnsValidationFailed()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("restore-ledger-seq"),
            0);
        InventoryState corrupted = aggregate.ExportState() with { LedgerSequence = 99 };

        Result<InventoryAggregate> result = InventoryAggregate.Restore(corrupted, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_DuplicateIdempotencyKey_ReturnsValidationFailed()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("restore-duplicate-key"),
            0);
        InventoryState state = aggregate.ExportState();
        List<InventoryIdempotencyRecord> duplicated = [state.Idempotency![0], state.Idempotency[0]];
        InventoryState corrupted = state with { Idempotency = duplicated };

        Result<InventoryAggregate> result = InventoryAggregate.Restore(corrupted, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Restore_InvalidReservationItem_ReturnsValidationFailed()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("restore-unknown-item"),
            0).Value;
        InventoryState state = aggregate.ExportState();
        ItemReservation corruptedReservation = state.Reservations[token] with { Item = InventoryTestData.Wood };
        Dictionary<ReservationToken, ItemReservation> reservations = new(state.Reservations)
        {
            [token] = corruptedReservation,
        };
        InventoryState corrupted = state with { Reservations = reservations };

        Result<InventoryAggregate> result = InventoryAggregate.Restore(corrupted, Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Ledger_FailedOperations_DoNotAppendOrChangeVersion()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 3);
        Result<ReservationToken> insufficient = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("ledger-fail-insufficient"),
            0);
        Result<ReservationToken> stale = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("ledger-fail-stale"),
            0);
        Result<ReservationToken> invalidQuantity = aggregate.Reserve(
            InventoryTestData.Wheat,
            Fixed64.Zero,
            0,
            10,
            new IdempotencyKey("ledger-fail-quantity"),
            0);
        Result<Unit> unknownCommit = aggregate.CommitReservation(
            new ReservationToken(new StableId(0xDEAD, 0xCAFE)),
            new IdempotencyKey("ledger-fail-commit"),
            0);

        Assert.False(insufficient.IsSuccess);
        Assert.False(stale.IsSuccess);
        Assert.False(invalidQuantity.IsSuccess);
        Assert.False(unknownCommit.IsSuccess);
        Assert.Equal(0, aggregate.Version);
        InventoryState state = aggregate.ExportState();
        Assert.Empty(state.Ledger);
        Assert.Equal(0, state.LedgerSequence);

        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            5,
            new IdempotencyKey("ledger-success-reserve"),
            0).Value;
        InventoryState afterSuccess = aggregate.ExportState();
        Result<Unit> expiredCommit = aggregate.CommitReservation(
            token,
            new IdempotencyKey("ledger-fail-expired"),
            6);

        Assert.False(expiredCommit.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, expiredCommit.Error.Code);
        Assert.Equal(afterSuccess.Version, aggregate.Version);
        Assert.Equal(afterSuccess.LedgerSequence, aggregate.ExportState().LedgerSequence);
        Assert.Single(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Ledger_ReplayAudit_DoesNotMutateStateOrCommitAgain()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("replay-reserve"),
            0).Value;
        Assert.True(aggregate.CommitReservation(token, new IdempotencyKey("replay-commit"), 1).IsSuccess);
        InventoryState before = aggregate.ExportState();

        Result<IReadOnlyList<LedgerEntry>> firstReplay = aggregate.ReplayLedger();
        Result<IReadOnlyList<LedgerEntry>> secondReplay = aggregate.ReplayLedger();

        Assert.True(firstReplay.IsSuccess);
        Assert.True(secondReplay.IsSuccess);
        Assert.Equal(firstReplay.Value.ToArray(), secondReplay.Value.ToArray());
        Assert.Equal(before.Ledger.ToArray(), firstReplay.Value.ToArray());
        Assert.Equal([1L, 2L], firstReplay.Value.Select(entry => entry.Sequence).ToArray());
        Assert.Equal(
            [InventoryLedgerOperation.ReservationCreated, InventoryLedgerOperation.ReservationCommitted],
            firstReplay.Value.Select(entry => entry.Operation).ToArray());
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.OnHand[InventoryTestData.Wheat], aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(before.Reserved[InventoryTestData.Wheat], aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
        IList<LedgerEntry> mutableReplay = Assert.IsAssignableFrom<IList<LedgerEntry>>(firstReplay.Value);
        Assert.Throws<NotSupportedException>(() => mutableReplay.RemoveAt(0));
    }

    [Fact]
    public void Restore_StateMutations_AreIsolatedFromOriginalAggregate()
    {
        InventoryAggregate original = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken token = original.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(2),
            0,
            10,
            new IdempotencyKey("isolate-reserve"),
            0).Value;
        Result<InventoryAggregate> restoredResult = InventoryAggregate.Restore(original.ExportState(), Provider);
        Assert.True(restoredResult.IsSuccess);
        InventoryState originalBefore = original.ExportState();

        Assert.True(restoredResult.Value.CommitReservation(token, new IdempotencyKey("isolate-commit"), 1).IsSuccess);
        InventoryState originalAfter = original.ExportState();

        Assert.Equal(originalBefore.Version, originalAfter.Version);
        Assert.Equal(originalBefore.OnHand[InventoryTestData.Wheat], originalAfter.OnHand[InventoryTestData.Wheat]);
        Assert.Equal(originalBefore.Reserved[InventoryTestData.Wheat], originalAfter.Reserved[InventoryTestData.Wheat]);
        Assert.Equal(originalBefore.LedgerSequence, originalAfter.LedgerSequence);
        Assert.Equal(2, restoredResult.Value.ExportState().Version);
    }

    private static void AssertInventoryStatesEqual(InventoryState expected, InventoryState actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Capacity, actual.Capacity);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.LedgerSequence, actual.LedgerSequence);
        Assert.Equal(expected.Ledger.ToArray(), actual.Ledger.ToArray());
        Assert.Equal(expected.OnHand.Count, actual.OnHand.Count);
        foreach (KeyValuePair<ItemStackKey, Fixed64> entry in expected.OnHand)
        {
            Assert.Equal(entry.Value, actual.OnHand[entry.Key]);
        }

        Assert.Equal(expected.Reserved.Count, actual.Reserved.Count);
        foreach (KeyValuePair<ItemStackKey, Fixed64> entry in expected.Reserved)
        {
            Assert.Equal(entry.Value, actual.Reserved[entry.Key]);
        }

        Assert.Equal(expected.Reservations.Count, actual.Reservations.Count);
        foreach (KeyValuePair<ReservationToken, ItemReservation> entry in expected.Reservations)
        {
            Assert.Equal(entry.Value, actual.Reservations[entry.Key]);
        }

        if (expected.Idempotency is null)
        {
            Assert.Null(actual.Idempotency);
        }
        else
        {
            Assert.NotNull(actual.Idempotency);
            Assert.Equal(expected.Idempotency.ToArray(), actual.Idempotency!.ToArray());
        }
    }
}
