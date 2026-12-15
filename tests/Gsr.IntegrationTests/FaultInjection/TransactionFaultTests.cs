using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.IntegrationTests.FaultInjection;

public sealed class TransactionFaultTests
{
    private static readonly WorldId World = new(0x100, 0x200);
    private static readonly ObjectKindId InventoryKind = ObjectKindId.Create("gsr.inventory").Value;
    private static readonly ObjectRef InventoryRef = ObjectRef.Create(
        World,
        InventoryKind,
        new StableId(0xA1, 1)).Value;
    private static readonly DefinitionRef WheatDefinition = new(
        DefinitionId.Create("gsr.items", "wheat").Value,
        new DefinitionVersion(1, 0, 0),
        "hash-wheat");
    private static readonly ItemStackKey Wheat = new(WheatDefinition, "normal");

    [Fact]
    public void DomainPrepareInsufficientAvailable_AbortsTransactionWithoutMutatingAggregate()
    {
        using DefinitionRegistry provider = CreateProvider();
        InventoryAggregate aggregate = CreateStockedAggregate(provider, onHand: 5);
        InventoryState before = aggregate.ExportState();
        ReserveInventoryCommand command = CreateReserveCommand(
            commandLow: 11,
            quantity: 6,
            expectedVersion: 0,
            expiresAtTick: 20,
            idempotencyKey: "tx-insufficient");
        InventoryTransaction transaction = new(aggregate, command);

        Result<Unit> prepared = transaction.Prepare(Context(tick: 0, authorized: false));

        Assert.False(prepared.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, prepared.Error.Code);
        Assert.Equal(InventoryErrorReasons.InsufficientAvailable, prepared.Error.Message);
        Assert.Equal(TransactionState.Aborted, transaction.State);
        Assert.Null(transaction.ReservationToken);
        Assert.Empty(transaction.EventIntents);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
        Result<Unit> firstRollback = transaction.Rollback(Context(tick: 0, authorized: true));
        Result<Unit> secondRollback = transaction.Rollback(Context(tick: 1, authorized: true));
        Assert.True(firstRollback.IsSuccess, firstRollback.Error.Message);
        Assert.True(secondRollback.IsSuccess, secondRollback.Error.Message);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
    }

    [Fact]
    public void RollbackPreparedReservation_IsIdempotentAndLeavesNoPartialState()
    {
        using DefinitionRegistry provider = CreateProvider();
        InventoryAggregate aggregate = CreateStockedAggregate(provider, onHand: 10);
        InventoryState before = aggregate.ExportState();
        InventoryTransaction transaction = new(
            aggregate,
            CreateReserveCommand(
                commandLow: 12,
                quantity: 4,
                expectedVersion: 0,
                expiresAtTick: 20,
                idempotencyKey: "tx-rollback"));
        Result<Unit> prepared = transaction.Prepare(Context(tick: 0, authorized: false));
        Assert.True(prepared.IsSuccess, prepared.Error.Message);
        Assert.Equal(TransactionState.Prepared, transaction.State);
        AssertInventoryStatesEqual(before, aggregate.ExportState());

        Result<Unit> firstRollback = transaction.Rollback(Context(tick: 1, authorized: true));
        Result<Unit> secondRollback = transaction.Rollback(Context(tick: 2, authorized: true));

        Assert.True(firstRollback.IsSuccess, firstRollback.Error.Message);
        Assert.True(secondRollback.IsSuccess, secondRollback.Error.Message);
        Assert.Equal(TransactionState.Aborted, transaction.State);
        Assert.Null(transaction.ReservationToken);
        Assert.Empty(transaction.EventIntents);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
    }

    [Fact]
    public void CommitStepVersionConflict_FailsAtomicallyAndExportedStateMatchesCommittedState()
    {
        using DefinitionRegistry provider = CreateProvider();
        InventoryAggregate aggregate = CreateStockedAggregate(provider, onHand: 10);
        InventoryTransaction transaction = new(
            aggregate,
            CreateReserveCommand(
                commandLow: 13,
                quantity: 4,
                expectedVersion: 0,
                expiresAtTick: 20,
                idempotencyKey: "tx-conflict"));
        Assert.True(transaction.Prepare(Context(tick: 0, authorized: false)).IsSuccess);
        Result<ReservationToken> intervening = aggregate.Reserve(
            Wheat,
            Amount(1),
            expectedVersion: 0,
            expiresAtTick: 20,
            new IdempotencyKey("intervening-reserve"),
            currentTick: 2);
        Assert.True(intervening.IsSuccess, intervening.Error.Message);
        InventoryState afterIntervening = aggregate.ExportState();
        Assert.Equal(1, afterIntervening.Version);
        Assert.Single(afterIntervening.Ledger);

        TransactionResult commitResult = transaction.Commit(Context(tick: 2, authorized: true));

        Assert.Equal(TransactionState.Aborted, commitResult.State);
        Assert.Equal(ErrorCode.ConcurrencyConflict, commitResult.ErrorCode);
        Assert.Equal(InventoryErrorReasons.ExpectedVersionMismatch, commitResult.Reason);
        Assert.Null(commitResult.NewVersion);
        Assert.Equal(TransactionState.Aborted, transaction.State);
        Assert.Empty(transaction.EventIntents);
        Assert.Null(transaction.ReservationToken);
        AssertInventoryStatesEqual(afterIntervening, aggregate.ExportState());
        Assert.Equal(Amount(10), aggregate.ReadBalance(Wheat).Value.OnHand);
        Assert.Equal(Amount(1), aggregate.ReadBalance(Wheat).Value.Reserved);
        Result<Unit> firstRollback = transaction.Rollback(Context(tick: 2, authorized: true));
        Result<Unit> secondRollback = transaction.Rollback(Context(tick: 3, authorized: true));
        Assert.True(firstRollback.IsSuccess, firstRollback.Error.Message);
        Assert.True(secondRollback.IsSuccess, secondRollback.Error.Message);
        AssertInventoryStatesEqual(afterIntervening, aggregate.ExportState());

        Result<InventoryAggregate> restored = InventoryAggregate.Restore(afterIntervening, provider);
        Assert.True(restored.IsSuccess, restored.Error.Message);
        AssertInventoryStatesEqual(restored.Value.ExportState(), aggregate.ExportState());
    }

    [Fact]
    public void CommitWithUnauthorizedContext_FailsWithoutMutatingStateAndRollbackRemainsIdempotent()
    {
        using DefinitionRegistry provider = CreateProvider();
        InventoryAggregate aggregate = CreateStockedAggregate(provider, onHand: 10);
        InventoryState before = aggregate.ExportState();
        InventoryTransaction transaction = new(
            aggregate,
            CreateReserveCommand(
                commandLow: 14,
                quantity: 2,
                expectedVersion: 0,
                expiresAtTick: 20,
                idempotencyKey: "tx-unauthorized"));
        Assert.True(transaction.Prepare(Context(tick: 0, authorized: false)).IsSuccess);

        TransactionResult commitResult = transaction.Commit(Context(tick: 1, authorized: false));

        Assert.Equal(TransactionState.Aborted, commitResult.State);
        Assert.Equal(ErrorCode.PermissionDenied, commitResult.ErrorCode);
        Assert.Empty(transaction.EventIntents);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
        Assert.True(transaction.Rollback(Context(tick: 1, authorized: true)).IsSuccess);
        Assert.True(transaction.Rollback(Context(tick: 1, authorized: true)).IsSuccess);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
    }

    private static DefinitionRegistry CreateProvider()
    {
        DefinitionRegistry registry = new();
        Result<Unit> registered = registry.Register(new DefinitionRecord(
            WheatDefinition,
            new SchemaId("gsr.item.payload"),
            1,
            "gsr.items",
            false,
            new ReadOnlyMemory<byte>(new byte[] { 1 })));
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException("Failed to register test item definition: " + registered.Error.Message);
        }

        return registry;
    }

    private static InventoryAggregate CreateStockedAggregate(IDefinitionProvider provider, long onHand)
    {
        Result<InventoryAggregate> created = InventoryAggregate.Create(
            InventoryRef,
            Amount(100),
            provider,
            new[]
            {
                new InventoryItemBalance(Wheat, Amount(onHand), Fixed64.Zero),
            });
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException("Failed to create test inventory aggregate: " + created.Error.Message);
        }

        return created.Value;
    }

    private static ReserveInventoryCommand CreateReserveCommand(
        ulong commandLow,
        long quantity,
        long expectedVersion,
        long expiresAtTick,
        string idempotencyKey)
    {
        return new ReserveInventoryCommand(
            new CommandId(new StableId(0xC0, commandLow)),
            InventoryCommandSchemas.ReserveInventory,
            InventoryCommandSchemas.ReserveInventoryVersion,
            InventoryRef,
            Wheat,
            Amount(quantity),
            expectedVersion,
            expiresAtTick,
            new IdempotencyKey(idempotencyKey),
            new CausalityId(new StableId(0xCA, commandLow)));
    }

    private static TransactionContext Context(long tick, bool authorized)
    {
        return new TransactionContext(
            World,
            tick,
            new CausalityId(new StableId(0xCA, checked((ulong)tick + 1))),
            "integration-test-issuer",
            authorized);
    }

    private static Fixed64 Amount(long value) => Fixed64.FromInt64(value);

    private static void AssertInventoryStatesEqual(InventoryState expected, InventoryState actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Capacity, actual.Capacity);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.LedgerSequence, actual.LedgerSequence);
        Assert.Equal(expected.OnHand.Count, actual.OnHand.Count);
        foreach (KeyValuePair<ItemStackKey, Fixed64> entry in expected.OnHand)
        {
            Assert.True(actual.OnHand.TryGetValue(entry.Key, out Fixed64 value));
            Assert.Equal(entry.Value, value);
        }

        Assert.Equal(expected.Reserved.Count, actual.Reserved.Count);
        foreach (KeyValuePair<ItemStackKey, Fixed64> entry in expected.Reserved)
        {
            Assert.True(actual.Reserved.TryGetValue(entry.Key, out Fixed64 value));
            Assert.Equal(entry.Value, value);
        }

        Assert.Equal(expected.Reservations.Count, actual.Reservations.Count);
        foreach (KeyValuePair<ReservationToken, ItemReservation> entry in expected.Reservations)
        {
            Assert.True(actual.Reservations.TryGetValue(entry.Key, out ItemReservation? reservation));
            Assert.Equal(entry.Value, reservation);
        }

        Assert.Equal(expected.Ledger.ToArray(), actual.Ledger.ToArray());
    }
}
