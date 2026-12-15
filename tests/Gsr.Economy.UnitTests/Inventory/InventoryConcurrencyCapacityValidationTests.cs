using System.Threading;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Xunit;

namespace Gsr.Economy.UnitTests.Inventory;

public sealed class InventoryConcurrencyCapacityValidationTests
{
    private static readonly FakeDefinitionProvider Provider = InventoryTestData.CreateProvider(
        InventoryTestData.WheatDefinition,
        InventoryTestData.WoodDefinition);

    [Fact]
    public async Task Reserve_ConcurrentRequestsWithRetries_NeverOversells()
    {
        FakeTickSource tickSource = new();
        InventoryService service = new(Provider, tickSource);
        Result<InventoryAggregate> created = service.CreateInventory(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(20),
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(5), Fixed64.Zero)]);
        Assert.True(created.IsSuccess);
        using ManualResetEventSlim start = new(false);
        Task<string>[] workers = new Task<string>[10];
        for (int workerIndex = 0; workerIndex < workers.Length; workerIndex++)
        {
            int capturedIndex = workerIndex;
            workers[workerIndex] = Task.Run(() =>
            {
                start.Wait();
                return RunReserveWorker(service, InventoryTestData.InventoryRef, capturedIndex);
            });
        }

        start.Set();
        string[] outcomes = await Task.WhenAll(workers);

        Assert.Equal(5, outcomes.Count(outcome => outcome == "success"));
        Assert.Equal(5, outcomes.Count(outcome => outcome == "insufficient"));
        Assert.DoesNotContain(outcomes, outcome => outcome.StartsWith("unexpected", StringComparison.Ordinal));
        Result<InventorySnapshot> read = service.Read(InventoryTestData.InventoryRef);
        Assert.True(read.IsSuccess);
        Assert.Equal(5, read.Value.Version);
        InventoryItemBalance balance = read.Value.Items.Single(item => item.Stack == InventoryTestData.Wheat);
        Assert.Equal(InventoryTestData.Amount(5), balance.OnHand);
        Assert.Equal(InventoryTestData.Amount(5), balance.Reserved);
        Result<InventoryState> exported = service.ExportState(InventoryTestData.InventoryRef);
        Assert.True(exported.IsSuccess);
        Assert.Equal(5, exported.Value.Reservations.Count);
        Assert.Equal(5, exported.Value.Reservations.Values.Select(reservation => reservation.Token).Distinct().Count());
        Assert.Equal(5, exported.Value.Ledger.Count);
        Assert.Equal([1L, 2L, 3L, 4L, 5L], exported.Value.Ledger.Select(entry => entry.Sequence).ToArray());
        Assert.All(exported.Value.Ledger, entry => Assert.Equal(InventoryLedgerOperation.ReservationCreated, entry.Operation));
    }

    [Fact]
    public async Task Reserve_ConcurrentSameExpectedVersion_AllowsOnlyOneAndRejectsOthersAsConflict()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        using ManualResetEventSlim start = new(false);
        Task<Result<ReservationToken>> first = Task.Run(() =>
        {
            start.Wait();
            return aggregate.Reserve(
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                0,
                10,
                new IdempotencyKey("concurrent-1"),
                0);
        });
        Task<Result<ReservationToken>> second = Task.Run(() =>
        {
            start.Wait();
            return aggregate.Reserve(
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                0,
                10,
                new IdempotencyKey("concurrent-2"),
                0);
        });

        start.Set();
        Result<ReservationToken>[] results = await Task.WhenAll(first, second);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(1, results.Count(result => !result.IsSuccess && result.Error.Code == ErrorCode.ConcurrencyConflict));
        Assert.Equal(1, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(1), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        InventoryState state = aggregate.ExportState();
        Assert.Single(state.Reservations);
        Assert.Equal(1, state.LedgerSequence);
    }

    [Fact]
    public void Reserve_OnHandPlusReservedPlusNewQuantityEqualsCapacity_Succeeds()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            6,
            capacity: 10);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("capacity-boundary"),
            0);

        Assert.True(result.IsSuccess);
        Assert.Equal(InventoryTestData.Amount(6), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void Reserve_ExceedsCapacityBecauseReservedOccupiesHeadroom_ReturnsDomainRejected()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            6,
            capacity: 10);
        _ = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(4),
            0,
            10,
            new IdempotencyKey("capacity-first"),
            0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("capacity-second"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.CapacityExceeded, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(4), aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Reserve_AllItemsTotalExceedsCapacity_ReturnsDomainRejected()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateAggregate(
            Provider,
            null,
            10,
            0,
            (InventoryTestData.Wheat, 4),
            (InventoryTestData.Wood, 3));
        _ = aggregate.Reserve(
            InventoryTestData.Wood,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("capacity-wood"),
            0);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("capacity-wheat"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.CapacityExceeded, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(before.LedgerSequence, aggregate.ExportState().LedgerSequence);
    }

    [Fact]
    public void Reserve_CapacityRawOverflow_ReturnsDomainRejectedWithoutClamping()
    {
        long maximum = long.MaxValue;
        Result<InventoryAggregate> created = InventoryAggregate.Create(
            InventoryTestData.InventoryRef,
            new Fixed64(maximum),
            Provider,
            [new InventoryItemBalance(InventoryTestData.Wheat, new Fixed64(maximum), Fixed64.Zero)],
            0);
        Assert.True(created.IsSuccess);

        Result<ReservationToken> result = created.Value.Reserve(
            InventoryTestData.Wheat,
            new Fixed64(1),
            0,
            10,
            new IdempotencyKey("capacity-overflow"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.CapacityExceeded, result.Error.Message);
        Assert.Equal(maximum, created.Value.ReadBalance(InventoryTestData.Wheat).Value.OnHand.Raw);
        Assert.Equal(0, created.Value.ReadBalance(InventoryTestData.Wheat).Value.Reserved.Raw);
        Assert.Equal(0, created.Value.Version);
    }

    [Fact]
    public void Reserve_QuantityRawLongMax_ReturnsDomainRejectedWithoutClamping()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            1,
            capacity: 10);
        InventoryState before = aggregate.ExportState();

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            new Fixed64(long.MaxValue),
            0,
            10,
            new IdempotencyKey("quantity-max"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InsufficientAvailable, result.Error.Message);
        Assert.Equal(before.Version, aggregate.Version);
        Assert.Equal(InventoryTestData.Amount(1), aggregate.ReadBalance(InventoryTestData.Wheat).Value.OnHand);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
    }

    [Fact]
    public void Reserve_VersionAtLongMax_ReturnsVersionOverflowFailureWithoutMutation()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            10,
            capacity: 100,
            version: long.MaxValue);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            long.MaxValue,
            10,
            new IdempotencyKey("version-overflow"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.VersionOverflow, result.Error.Message);
        Assert.Equal(long.MaxValue, aggregate.Version);
        Assert.Equal(Fixed64.Zero, aggregate.ReadBalance(InventoryTestData.Wheat).Value.Reserved);
        Assert.Empty(aggregate.ExportState().Ledger);
    }

    [Fact]
    public void Reserve_NullStack_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<ReservationToken> result = aggregate.Reserve(
            null!,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("null-stack"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" normal")]
    [InlineData("normal ")]
    [InlineData("bad\nquality")]
    public void Reserve_InvalidQualityKey_ReturnsInvalidArgument(string qualityKey)
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ItemStackKey stack = new(InventoryTestData.WheatDefinition, qualityKey);

        Result<ReservationToken> result = aggregate.Reserve(
            stack,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("invalid-quality"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_NullQualityKey_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ItemStackKey stack = new(InventoryTestData.WheatDefinition, null!);

        Result<ReservationToken> result = aggregate.Reserve(
            stack,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("null-quality"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_EmptyDefinitionIdentity_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ItemStackKey stack = new(
            new DefinitionRef(default, new DefinitionVersion(1, 0, 0), "hash-1"),
            "normal");

        Result<ReservationToken> result = aggregate.Reserve(
            stack,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("invalid-definition-id"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_InvalidDefinitionVersion_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ItemStackKey stack = new(
            new DefinitionRef(InventoryTestData.WheatDefinition.Id, new DefinitionVersion(-1, 0, 0), "hash-1"),
            "normal");

        Result<ReservationToken> result = aggregate.Reserve(
            stack,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("invalid-definition-version"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_EmptyDefinitionContentHash_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ItemStackKey stack = new(
            new DefinitionRef(InventoryTestData.WheatDefinition.Id, InventoryTestData.WheatDefinition.Version, "   "),
            "normal");

        Result<ReservationToken> result = aggregate.Reserve(
            stack,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("invalid-definition-hash"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_UnknownItemDefinition_ReturnsValidationFailed()
    {
        FakeDefinitionProvider provider = InventoryTestData.CreateProvider(InventoryTestData.WheatDefinition);
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(provider, InventoryTestData.Wheat, 10);
        ItemStackKey unknown = InventoryTestData.Stack(InventoryTestData.WoodDefinition);

        Result<ReservationToken> result = aggregate.Reserve(
            unknown,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("unknown-definition"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ItemDefinitionMissing, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_IncompleteItemDefinition_ReturnsValidationFailed()
    {
        FakeDefinitionProvider provider = InventoryTestData.CreateProvider(InventoryTestData.WheatDefinition);
        provider.Add(new DefinitionRecord(
            InventoryTestData.WoodDefinition,
            new SchemaId("gsr.item.payload"),
            1,
            string.Empty,
            false,
            ReadOnlyMemory<byte>.Empty));
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(provider, InventoryTestData.Wheat, 10);
        ItemStackKey stack = InventoryTestData.Stack(InventoryTestData.WoodDefinition);

        Result<ReservationToken> result = aggregate.Reserve(
            stack,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("incomplete-definition"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.ItemDefinitionIncomplete, result.Error.Message);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_InvalidIdempotencyKey_ReturnsInvalidArgument()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        Result<ReservationToken> result = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("   "),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, aggregate.Version);
    }

    [Fact]
    public void Reserve_TokenDerivationSameInputsOnFreshAggregates_ReturnsSameToken()
    {
        InventoryAggregate first = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryAggregate second = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);

        ReservationToken firstToken = first.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("deterministic-key"),
            0).Value;
        ReservationToken secondToken = second.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            0,
            10,
            new IdempotencyKey("deterministic-key"),
            0).Value;

        Assert.Equal(firstToken, secondToken);
        Assert.False(firstToken.Value.IsEmpty);
    }

    [Fact]
    public void Reserve_TokenDerivationDifferentIdempotencyKey_ReturnsDifferentToken()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        ReservationToken first = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("deterministic-key-a"),
            0).Value;
        ReservationToken second = aggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            1,
            10,
            new IdempotencyKey("deterministic-key-b"),
            0).Value;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Reserve_TokenDerivationDifferentStackOrInventory_ReturnsDifferentToken()
    {
        InventoryAggregate wheatAggregate = InventoryTestData.CreateAggregate(
            Provider,
            null,
            100,
            0,
            (InventoryTestData.Wheat, 10));
        InventoryAggregate woodAggregate = InventoryTestData.CreateAggregate(
            Provider,
            null,
            100,
            0,
            (InventoryTestData.Wood, 10));
        InventoryAggregate otherInventoryAggregate = InventoryTestData.CreateStockedAggregate(
            Provider,
            InventoryTestData.Wheat,
            10,
            inventory: InventoryTestData.OtherInventoryRef);
        IdempotencyKey key = new("deterministic-key");

        ReservationToken wheatToken = wheatAggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            key,
            0).Value;
        ReservationToken woodToken = woodAggregate.Reserve(
            InventoryTestData.Wood,
            InventoryTestData.Amount(1),
            0,
            10,
            key,
            0).Value;
        ReservationToken otherInventoryToken = otherInventoryAggregate.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            key,
            0).Value;

        Assert.NotEqual(wheatToken, woodToken);
        Assert.NotEqual(wheatToken, otherInventoryToken);
        Assert.NotEqual(woodToken, otherInventoryToken);
    }

    [Fact]
    public void Create_NegativeCapacity_ReturnsValidationFailed()
    {
        Result<InventoryAggregate> result = InventoryAggregate.Create(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(-1),
            Provider);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Create_InitialStockExceedsCapacity_ReturnsValidationFailed()
    {
        Result<InventoryAggregate> result = InventoryAggregate.Create(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(5),
            Provider,
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(6), Fixed64.Zero)]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Create_InitialItemWithReservedBalance_ReturnsValidationFailed()
    {
        Result<InventoryAggregate> result = InventoryAggregate.Create(
            InventoryTestData.InventoryRef,
            InventoryTestData.Amount(10),
            Provider,
            [new InventoryItemBalance(InventoryTestData.Wheat, InventoryTestData.Amount(6), InventoryTestData.Amount(1))]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Reserve_SuspendedInventory_ReturnsInvalidState()
    {
        InventoryAggregate aggregate = InventoryTestData.CreateStockedAggregate(Provider, InventoryTestData.Wheat, 10);
        InventoryState suspended = aggregate.ExportState() with { Status = InventoryStatus.Suspended };
        Result<InventoryAggregate> restored = InventoryAggregate.Restore(suspended, Provider);
        Assert.True(restored.IsSuccess);

        Result<ReservationToken> result = restored.Value.Reserve(
            InventoryTestData.Wheat,
            InventoryTestData.Amount(1),
            0,
            10,
            new IdempotencyKey("suspended-reserve"),
            0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(InventoryErrorReasons.InventoryNotActive, result.Error.Message);
        Assert.Equal(0, restored.Value.Version);
    }

    [Fact]
    public void ItemStackKey_EqualityAndHash_AreOrdinalAndDeterministic()
    {
        ItemStackKey upper = new(InventoryTestData.WheatDefinition, "Quality");
        ItemStackKey lower = new(InventoryTestData.WheatDefinition, "quality");
        ItemStackKey same = new(InventoryTestData.WheatDefinition, "Quality");

        Assert.NotEqual(upper, lower);
        Assert.Equal(upper, same);
        Assert.Equal(upper.GetHashCode(), same.GetHashCode());
    }

    [Fact]
    public void ItemStackKeyComparer_SortsByDefinitionThenQualityOrdinal()
    {
        ItemStackKey wheatB = new(InventoryTestData.WheatDefinition, "b");
        ItemStackKey wheatA = new(InventoryTestData.WheatDefinition, "a");
        ItemStackKey wheatUpper = new(InventoryTestData.WheatDefinition, "A");
        ItemStackKey wood = InventoryTestData.Stack(InventoryTestData.WoodDefinition);
        List<ItemStackKey> items = [wood, wheatB, wheatA, wheatUpper];

        items.Sort(ItemStackKeyComparer.Instance);

        Assert.Equal([wheatUpper, wheatA, wheatB, wood], items);
    }

    private static string RunReserveWorker(InventoryService service, ObjectRef inventory, int workerIndex)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            Result<InventorySnapshot> read = service.Read(inventory);
            if (!read.IsSuccess)
            {
                return "unexpected-read:" + read.Error.Code;
            }

            Result<ReservationToken> reserve = service.Reserve(
                inventory,
                InventoryTestData.Wheat,
                InventoryTestData.Amount(1),
                read.Value.Version,
                100,
                new IdempotencyKey($"worker-{workerIndex}-attempt-{attempt}"));
            if (reserve.IsSuccess)
            {
                return "success";
            }

            if (reserve.Error.Code == ErrorCode.ConcurrencyConflict)
            {
                continue;
            }

            if (reserve.Error.Code == ErrorCode.DomainRejected &&
                reserve.Error.Message == InventoryErrorReasons.InsufficientAvailable)
            {
                return "insufficient";
            }

            return "unexpected:" + reserve.Error.Code;
        }

        return "exhausted";
    }
}
