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
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Definitions;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.PersistenceCompatibilityTests;

public sealed class BudgetAndRollbackCompatibilityTests
{
    private static readonly WorldId World = new(0x100, 0x200);
    private static readonly SchemaId BudgetSchema = new("gsr.test.budget-command");
    private static readonly TimeDomainId GameDomain = new("budget.game");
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
    public void CommitCoordinator_MaxCommandsBudget_RejectsExcessWithoutHandlerInvocationOrPartialEvents()
    {
        CommandHandlerRegistry handlers = new();
        BudgetCommandHandler handler = new();
        Result<Unit> registered = handlers.Register<BudgetCommand>(BudgetSchema, 1, handler);
        Assert.True(registered.IsSuccess, registered.Error.Message);
        CommitCoordinator coordinator = new(
            World,
            handlers,
            new BudgetEnvelopeProvider(World),
            idempotencyCache: null,
            versionSource: null,
            options: new CommitCoordinatorOptions { MaxCommands = 1 });
        IntentBuffer buffer = new("proc.budget", 0);
        BudgetCommand first = CreateBudgetCommand(1, 5, "first");
        BudgetCommand second = CreateBudgetCommand(2, 5, "second");
        Assert.True(buffer.Add(first).IsSuccess);
        Assert.True(buffer.Add(second).IsSuccess);

        CommitBatchResult batch = coordinator.Commit(5, new[] { buffer });

        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(2, batch.Results.Count);
        Assert.Equal(first.Id, batch.Results[0].CommandId);
        Assert.True(batch.Results[0].Accepted);
        Assert.Equal(second.Id, batch.Results[1].CommandId);
        Assert.False(batch.Results[1].Accepted);
        Assert.Equal(ErrorCode.BudgetExceeded, batch.Results[1].ErrorCode);
        Assert.Contains("budget", batch.Results[1].Reason!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(batch.Results[1].Events);
        Assert.Single(handler.Executed);
        Assert.Equal(first.Id, handler.Executed[0].Id);
        Assert.Equal(1, handler.StateCounter);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void SimulationRunner_PerTickCommandBudgetExceeded_FaultsWithoutCompletionOrHandlerCalls()
    {
        const ulong Epoch = 5;
        BudgetCommandHandler handler = new();
        CommandHandlerRegistry handlers = new();
        Assert.True(handlers.Register<BudgetCommand>(BudgetSchema, 1, handler).IsSuccess);
        CommitCoordinator commits = new(World, handlers, new BudgetEnvelopeProvider(World));
        Result<SchedulePlan> plan = new ScheduleGraphBuilder().Build(0, Array.Empty<ISimulationProcessor>());
        Assert.True(plan.IsSuccess, plan.Error.Message);
        SchedulePlanProcessorScheduler scheduler = new(plan.Value);
        TimeDomainService time = new(
            new SimulationTick(0),
            new[]
            {
                new TimeDomainState(
                    GameDomain,
                    0,
                    0,
                    new RationalRate(1, 1),
                    false,
                    TimeDomainPausePolicy.Freeze,
                    0),
            });
        BudgetInputIngress ingress = new(
            new ICommand[]
            {
                CreateBudgetCommand(11, 1, "one"),
                CreateBudgetCommand(12, 1, "two"),
            });
        TrackingTickCompletion completion = new();
        SimulationRunner runner = new(
            World,
            ingress,
            time,
            new BudgetTimerDelivery(),
            new BudgetSnapshotFactory(World, Epoch),
            scheduler,
            commits,
            new BudgetCausalLoop(),
            new BudgetLifecycleMaintenance(),
            completion,
            new BudgetInvariantValidator(),
            new BudgetSnapshotBarrier(),
            maxEventsPerTick: 100,
            maxCommandsPerTick: 1,
            maxCausalRounds: 8);

        TickResult result = runner.AdvanceOneTick(0);

        Assert.Equal(TickStatus.Faulted, result.Status);
        Assert.Equal(TickPhase.Faulted, result.LastPhase);
        Assert.Equal(1, result.AttemptedTick);
        Assert.Equal(0, result.CompletedTick);
        Assert.Contains(
            result.Errors,
            error => error.Code == ErrorCode.BudgetExceeded &&
                error.Message.Contains("Command budget exceeded before commit", StringComparison.Ordinal));
        Assert.Equal(0, completion.Calls);
        Assert.Empty(handler.Executed);
        Assert.Equal(0, handler.StateCounter);
    }

    [Fact]
    public void InventoryTransaction_RollbackAndCommitFailure_ExportedPersistenceStateStaysRestorable()
    {
        using DefinitionRegistry provider = CreateProvider();
        InventoryAggregate aggregate = CreateStockedAggregate(provider, onHand: 10);
        InventoryState before = aggregate.ExportState();
        InventoryTransaction rolledBack = new(
            aggregate,
            CreateReserveCommand(21, 4, 0, 20, "rollback-boundary"));
        Assert.True(rolledBack.Prepare(Context(tick: 0, authorized: false)).IsSuccess);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
        Assert.True(rolledBack.Rollback(Context(tick: 0, authorized: true)).IsSuccess);
        Assert.True(rolledBack.Rollback(Context(tick: 1, authorized: true)).IsSuccess);
        Assert.Equal(TransactionState.Aborted, rolledBack.State);
        AssertInventoryStatesEqual(before, aggregate.ExportState());
        Result<InventoryAggregate> restoredBefore = InventoryAggregate.Restore(before, provider);
        Assert.True(restoredBefore.IsSuccess, restoredBefore.Error.Message);
        AssertInventoryStatesEqual(before, restoredBefore.Value.ExportState());

        InventoryTransaction conflicting = new(
            aggregate,
            CreateReserveCommand(22, 3, 0, 20, "conflict-boundary"));
        Assert.True(conflicting.Prepare(Context(tick: 2, authorized: false)).IsSuccess);
        Result<ReservationToken> intervening = aggregate.Reserve(
            Wheat,
            Fixed64.FromInt64(1),
            expectedVersion: 0,
            expiresAtTick: 20,
            new IdempotencyKey("intervening-boundary"),
            currentTick: 3);
        Assert.True(intervening.IsSuccess, intervening.Error.Message);
        InventoryState committedAfterIntervening = aggregate.ExportState();
        TransactionResult commitResult = conflicting.Commit(Context(tick: 3, authorized: true));

        Assert.Equal(TransactionState.Aborted, commitResult.State);
        Assert.Equal(ErrorCode.ConcurrencyConflict, commitResult.ErrorCode);
        Assert.Empty(conflicting.EventIntents);
        Assert.True(conflicting.Rollback(Context(tick: 3, authorized: true)).IsSuccess);
        Assert.True(conflicting.Rollback(Context(tick: 4, authorized: true)).IsSuccess);
        AssertInventoryStatesEqual(committedAfterIntervening, aggregate.ExportState());
        Result<InventoryAggregate> restoredAfter = InventoryAggregate.Restore(committedAfterIntervening, provider);
        Assert.True(restoredAfter.IsSuccess, restoredAfter.Error.Message);
        AssertInventoryStatesEqual(committedAfterIntervening, restoredAfter.Value.ExportState());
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
            Fixed64.FromInt64(100),
            provider,
            new[]
            {
                new InventoryItemBalance(Wheat, Fixed64.FromInt64(onHand), Fixed64.Zero),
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
            Fixed64.FromInt64(quantity),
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
            "compat-test-issuer",
            authorized);
    }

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

    private static BudgetCommand CreateBudgetCommand(ulong idLow, long targetTick, string label)
    {
        return new BudgetCommand(
            new CommandId(new StableId(0xB0, idLow)),
            BudgetSchema,
            1,
            targetTick,
            label);
    }

    private sealed record BudgetCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        long TargetTick,
        string Label) : ICommand;

    private sealed class BudgetEnvelopeProvider : ICommandEnvelopeProvider
    {
        private readonly WorldId _worldId;

        public BudgetEnvelopeProvider(WorldId worldId)
        {
            _worldId = worldId;
        }

        public Result<CommandEnvelope> Resolve(ICommand command)
        {
            if (command is not BudgetCommand budgetCommand)
            {
                return Result<CommandEnvelope>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Unexpected command type."));
            }

            return Result<CommandEnvelope>.Success(new CommandEnvelope(
                budgetCommand.Id,
                _worldId,
                budgetCommand.TargetTick,
                "budget.issuer",
                new IdempotencyKey(
                    "idem.budget." + budgetCommand.Id.Value.Low.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                null,
                new CausalityId(new StableId(0xCC, budgetCommand.Id.Value.Low)),
                budgetCommand.Schema,
                budgetCommand.SchemaVersion,
                ReadOnlyMemory<byte>.Empty));
        }
    }

    private sealed class BudgetCommandHandler : ICommandHandler<BudgetCommand>
    {
        public List<BudgetCommand> Executed { get; } = new();

        public int StateCounter { get; private set; }

        public CommandResult Handle(in BudgetCommand command, in CommandContext context)
        {
            _ = context;
            Executed.Add(command);
            StateCounter++;
            return new CommandResult(
                command.Id,
                true,
                ErrorCode.None,
                null,
                StateCounter,
                Array.Empty<EventEnvelope>());
        }
    }

    private sealed class BudgetInputIngress : IInputIngress
    {
        private readonly IReadOnlyList<ICommand> _commands;

        public BudgetInputIngress(IReadOnlyList<ICommand> commands)
        {
            _commands = commands;
        }

        public TickInput Freeze(long targetTick)
        {
            return new TickInput(
                targetTick,
                Array.AsReadOnly(_commands.ToArray()),
                Array.Empty<CommandResult>(),
                targetTick);
        }
    }

    private sealed class BudgetSnapshotFactory : ITickSnapshotFactory
    {
        private readonly WorldId _worldId;
        private readonly ulong _epoch;

        public BudgetSnapshotFactory(WorldId worldId, ulong epoch)
        {
            _worldId = worldId;
            _epoch = epoch;
        }

        public TickReadSnapshot Create(long tick)
        {
            return new TickReadSnapshot(_worldId, _epoch, tick, tick);
        }
    }

    private sealed class BudgetTimerDelivery : ITimerDelivery
    {
        public Result<int> DeliverDue(long tick, int maxTimers)
        {
            _ = tick;
            _ = maxTimers;
            return Result<int>.Success(0);
        }
    }

    private sealed class BudgetLifecycleMaintenance : ILifecycleMaintenance
    {
        public Result<Unit> Run(long tick)
        {
            _ = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class BudgetInvariantValidator : IWorldInvariantValidator
    {
        public Result<Unit> Validate(long tick)
        {
            _ = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class BudgetSnapshotBarrier : ISnapshotBarrier
    {
        public Result<long> Publish(long completedTick)
        {
            return Result<long>.Success(completedTick);
        }
    }

    private sealed class TrackingTickCompletion : ITickCompletion
    {
        public int Calls { get; private set; }

        public Result<Unit> MarkCompleted(long tick)
        {
            _ = tick;
            Calls++;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private sealed class BudgetCausalLoop : ICausalEventLoop
    {
        public CausalLoopResult Run(
            long tick,
            ushort maxRounds,
            int maxEvents,
            int maxCommands,
            IReadOnlyList<EventEnvelope> initialEvents)
        {
            _ = tick;
            _ = maxRounds;
            _ = maxEvents;
            _ = maxCommands;
            _ = initialEvents;
            return new CausalLoopResult(
                false,
                null,
                Array.Empty<CommandResult>(),
                Array.Empty<GsrError>(),
                0,
                0,
                0);
        }
    }
}
