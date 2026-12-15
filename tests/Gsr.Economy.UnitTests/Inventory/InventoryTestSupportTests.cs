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

namespace Gsr.Economy.UnitTests.Inventory;

internal sealed class FakeDefinitionProvider : IDefinitionProvider
{
    private readonly List<DefinitionRecord> _records = [];

    public void Register(DefinitionRef reference)
    {
        Add(new DefinitionRecord(
            reference,
            new SchemaId("gsr.item.payload"),
            1,
            "gsr.items",
            false,
            ReadOnlyMemory<byte>.Empty));
    }

    public void Add(DefinitionRecord record)
    {
        _records.Add(record);
    }

    public Result<DefinitionRecord> Get(DefinitionRef reference)
    {
        foreach (DefinitionRecord record in _records)
        {
            if (record.Reference == reference)
            {
                return Result<DefinitionRecord>.Success(record);
            }
        }

        return Result<DefinitionRecord>.Failure(new GsrError(
            ErrorCode.NotFound,
            $"Definition not found: {reference.Id.Namespace}/{reference.Id.Name}"));
    }

    public Result<DefinitionRef> Resolve(DefinitionId id)
    {
        List<DefinitionRef> matches = [];
        foreach (DefinitionRecord record in _records)
        {
            if (record.Reference.Id == id)
            {
                matches.Add(record.Reference);
            }
        }

        if (matches.Count == 0)
        {
            return Result<DefinitionRef>.Failure(new GsrError(ErrorCode.NotFound, "Definition not found."));
        }

        matches.Sort(CompareDefinitions);
        return Result<DefinitionRef>.Success(matches[^1]);
    }

    public IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix)
    {
        List<DefinitionRef> references = [];
        foreach (DefinitionRecord record in _records)
        {
            if (record.Reference.Id.Namespace.StartsWith(namespacedPrefix, StringComparison.Ordinal))
            {
                references.Add(record.Reference);
            }
        }

        references.Sort(CompareDefinitions);
        return references;
    }

    private static int CompareDefinitions(DefinitionRef left, DefinitionRef right)
    {
        int comparison = left.Id.CompareTo(right.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Version.CompareTo(right.Version);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.ContentHash, right.ContentHash);
    }
}

internal sealed class FakeTickSource : IInventoryTickSource
{
    public long CurrentTick { get; set; }
}

internal static class InventoryTestData
{
    public static readonly WorldId World = new(0x100, 0x200);
    public static readonly WorldId OtherWorld = new(0x300, 0x400);
    public static readonly ObjectKindId InventoryKind = ObjectKindId.Create("gsr.inventory").Value;
    public static readonly ObjectRef InventoryRef = CreateInventoryRef(1);
    public static readonly ObjectRef OtherInventoryRef = CreateInventoryRef(2);
    public static readonly DefinitionRef WheatDefinition = CreateDefinition("wheat", "hash-wheat");
    public static readonly DefinitionRef WoodDefinition = CreateDefinition("wood", "hash-wood");
    public static readonly ItemStackKey Wheat = Stack(WheatDefinition);
    public static readonly ItemStackKey Wood = Stack(WoodDefinition);

    public static ObjectRef CreateInventoryRef(
        ulong id,
        WorldId? world = null,
        string kind = "gsr.inventory")
    {
        return ObjectRef.Create(
            world ?? World,
            ObjectKindId.Create(kind).Value,
            new StableId(0x00A1, id)).Value;
    }

    public static DefinitionRef CreateDefinition(
        string name,
        string contentHash = "hash-1",
        int major = 1,
        int minor = 0,
        int patch = 0,
        string definitionNamespace = "gsr.items")
    {
        return new DefinitionRef(
            DefinitionId.Create(definitionNamespace, name).Value,
            new DefinitionVersion(major, minor, patch),
            contentHash);
    }

    public static ItemStackKey Stack(DefinitionRef definition, string qualityKey = "normal")
    {
        return new ItemStackKey(definition, qualityKey);
    }

    public static Fixed64 Amount(long value)
    {
        return Fixed64.FromInt64(value);
    }

    public static Fixed64 Raw(long raw)
    {
        return Fixed64.FromRaw(raw);
    }

    public static FakeDefinitionProvider CreateProvider(params DefinitionRef[] definitions)
    {
        FakeDefinitionProvider provider = new();
        foreach (DefinitionRef definition in definitions)
        {
            provider.Register(definition);
        }

        return provider;
    }

    public static InventoryAggregate CreateAggregate(
        FakeDefinitionProvider provider,
        ObjectRef? inventory = null,
        long capacity = 100,
        long version = 0,
        params (ItemStackKey Stack, long OnHand)[] initialItems)
    {
        List<InventoryItemBalance> balances = [];
        foreach ((ItemStackKey stack, long onHand) in initialItems)
        {
            balances.Add(new InventoryItemBalance(stack, Amount(onHand), Fixed64.Zero));
        }

        Result<InventoryAggregate> created = InventoryAggregate.Create(
            inventory ?? InventoryRef,
            Amount(capacity),
            provider,
            balances.Count == 0 ? null : balances,
            version);
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException(created.Error.Message);
        }

        return created.Value;
    }

    public static InventoryAggregate CreateStockedAggregate(
        FakeDefinitionProvider provider,
        ItemStackKey stack,
        long onHand,
        long capacity = 100,
        ObjectRef? inventory = null,
        long version = 0)
    {
        return CreateAggregate(provider, inventory, capacity, version, (stack, onHand));
    }

    public static CommandId CommandId(ulong value = 1)
    {
        return new CommandId(new StableId(0xC0, value));
    }

    public static CausalityId Causality(ulong value = 1)
    {
        return new CausalityId(new StableId(0xCA, value));
    }

    public static TransactionContext Context(
        long tick = 0,
        bool authorized = true,
        WorldId? world = null,
        string issuerId = "test-issuer")
    {
        return new TransactionContext(world ?? World, tick, Causality(), issuerId, authorized);
    }

    public static ReserveInventoryCommand ReserveCommand(
        ObjectRef inventory,
        ItemStackKey stack,
        Fixed64 quantity,
        long expectedVersion,
        long expiresAtTick,
        IdempotencyKey key,
        ulong commandId = 1)
    {
        return new ReserveInventoryCommand(
            CommandId(commandId),
            InventoryCommandSchemas.ReserveInventory,
            InventoryCommandSchemas.ReserveInventoryVersion,
            inventory,
            stack,
            quantity,
            expectedVersion,
            expiresAtTick,
            key,
            Causality(commandId));
    }

    public static CommitInventoryReservationCommand CommitCommand(
        ObjectRef inventory,
        ReservationToken token,
        IdempotencyKey key,
        ulong commandId = 1)
    {
        return new CommitInventoryReservationCommand(
            CommandId(commandId),
            InventoryCommandSchemas.CommitInventoryReservation,
            InventoryCommandSchemas.CommitInventoryReservationVersion,
            inventory,
            token,
            key,
            Causality(commandId));
    }

    public static ReleaseInventoryReservationCommand ReleaseCommand(
        ObjectRef inventory,
        ReservationToken token,
        IdempotencyKey key,
        ulong commandId = 1)
    {
        return new ReleaseInventoryReservationCommand(
            CommandId(commandId),
            InventoryCommandSchemas.ReleaseInventoryReservation,
            InventoryCommandSchemas.ReleaseInventoryReservationVersion,
            inventory,
            token,
            key,
            Causality(commandId));
    }
}
