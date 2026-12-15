using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Inventory;
using Gsr.Domains.Economy.Outbox;
using Gsr.Domains.Economy.Trade;
using Gsr.Economy.UnitTests.Inventory;
using Xunit;

namespace Gsr.Economy.UnitTests.Trade;

internal sealed class TradeTickSource : IInventoryTickSource, ILogicalTickSource
{
    public long CurrentTick { get; set; }
}

internal sealed class FaultingInventoryService : IInventoryService
{
    private readonly IInventoryService _inner;

    public FaultingInventoryService(IInventoryService inner)
    {
        _inner = inner;
    }

    private int _failRead;
    private int _failReserve;
    private int _failCommit;
    private int _failCommitAfterApply;
    private int _failRelease;

    public int FailReadCount
    {
        get => _failRead;
        set => _failRead = value;
    }

    public int FailReserveCount
    {
        get => _failReserve;
        set => _failReserve = value;
    }

    public int FailReserveOnCall { get; set; }

    public int FailCommitCount
    {
        get => _failCommit;
        set => _failCommit = value;
    }

    public int FailCommitOnCall { get; set; }

    public int FailCommitAfterApplyCount
    {
        get => _failCommitAfterApply;
        set => _failCommitAfterApply = value;
    }

    public int FailReleaseCount
    {
        get => _failRelease;
        set => _failRelease = value;
    }

    public ErrorCode FailureCode { get; set; } = ErrorCode.IoFailure;

    public string FailureMessage { get; set; } = "Injected inventory failure";

    public int ReadCalls { get; private set; }

    public int ReserveCalls { get; private set; }

    public int CommitCalls { get; private set; }

    public int ReleaseCalls { get; private set; }

    public Result<InventorySnapshot> Read(ObjectRef inventory)
    {
        ReadCalls++;
        if (ConsumeFailure(ref _failRead))
        {
            return Result<InventorySnapshot>.Failure(Failure());
        }

        return _inner.Read(inventory);
    }

    public Result<ReservationToken> Reserve(
        ObjectRef inventory,
        ItemStackKey stack,
        Fixed64 quantity,
        long expectedVersion,
        long expiresAtTick,
        IdempotencyKey key)
    {
        ReserveCalls++;
        if (FailReserveOnCall == ReserveCalls)
        {
            FailReserveOnCall = 0;
            return Result<ReservationToken>.Failure(Failure());
        }

        if (ConsumeFailure(ref _failReserve))
        {
            return Result<ReservationToken>.Failure(Failure());
        }

        return _inner.Reserve(inventory, stack, quantity, expectedVersion, expiresAtTick, key);
    }

    public Result<Unit> CommitReservation(ReservationToken token, IdempotencyKey key)
    {
        CommitCalls++;
        if (FailCommitOnCall == CommitCalls)
        {
            FailCommitOnCall = 0;
            return Result<Unit>.Failure(Failure());
        }

        if (ConsumeFailure(ref _failCommit))
        {
            return Result<Unit>.Failure(Failure());
        }

        Result<Unit> result = _inner.CommitReservation(token, key);
        if (result.IsSuccess && ConsumeFailure(ref _failCommitAfterApply))
        {
            return Result<Unit>.Failure(Failure());
        }

        return result;
    }

    public Result<Unit> ReleaseReservation(ReservationToken token, IdempotencyKey key)
    {
        ReleaseCalls++;
        if (ConsumeFailure(ref _failRelease))
        {
            return Result<Unit>.Failure(Failure());
        }

        return _inner.ReleaseReservation(token, key);
    }

    private bool ConsumeFailure(ref int remaining)
    {
        if (remaining == 0)
        {
            return false;
        }

        remaining--;
        return true;
    }

    private GsrError Failure()
    {
        return new GsrError(FailureCode, FailureMessage);
    }
}

internal sealed class FaultingCompensationLedger : ITradeCompensationLedger
{
    private readonly ITradeCompensationLedger _inner;

    public FaultingCompensationLedger(ITradeCompensationLedger inner)
    {
        _inner = inner;
    }

    public int FailAppendCount { get; set; }

    public TradeCompensationKind? FailAppendKind { get; set; }

    public ErrorCode FailureCode { get; set; } = ErrorCode.IoFailure;

    public string FailureMessage { get; set; } = "Injected compensation ledger failure";

    public int AppendCalls { get; private set; }

    public long SequenceHighWater => _inner.SequenceHighWater;

    public Result<TradeCompensationLedgerEntry> Append(TradeCompensationLedgerAppend? append)
    {
        AppendCalls++;
        if (append is not null &&
            FailAppendCount > 0 &&
            (FailAppendKind is null || FailAppendKind == append.Kind))
        {
            FailAppendCount--;
            return Result<TradeCompensationLedgerEntry>.Failure(new GsrError(FailureCode, FailureMessage));
        }

        return _inner.Append(append);
    }

    public Result<TradeCompensationLedgerSnapshot> Export()
    {
        return _inner.Export();
    }
}

internal sealed class FakeSagaStepExecutor : ISagaStepExecutor
{
    private readonly List<string> _callLog;

    public FakeSagaStepExecutor(string label, List<string> callLog)
    {
        Label = label;
        _callLog = callLog;
    }

    public string Label { get; }

    public int FailPrepareCount { get; set; }

    public int FailReserveCount { get; set; }

    public int FailCommitCount { get; set; }

    public int FailReleaseCount { get; set; }

    public ErrorCode FailureCode { get; set; } = ErrorCode.DomainRejected;

    public string FailureMessage { get; set; } = "Injected step failure";

    public ReservationToken? Reservation { get; set; } = new(new StableId(0x55, 1));

    public bool AwaitingReceipt { get; set; }

    public ReadOnlyMemory<byte> CommitOutputPayload { get; set; } = new byte[] { 0xC0, 0x01 };

    public IReadOnlyList<SagaOutboxIntent> CommitOutboxIntents { get; set; } = Array.Empty<SagaOutboxIntent>();

    public IReadOnlyList<SagaOutboxIntent> ReleaseOutboxIntents { get; set; } = Array.Empty<SagaOutboxIntent>();

    public long? ReleaseLedgerSequence { get; set; }

    public int PrepareCalls { get; private set; }

    public int ReserveCalls { get; private set; }

    public int CommitCalls { get; private set; }

    public int ReleaseCalls { get; private set; }

    public SagaStepContext? LastPrepareContext { get; private set; }

    public SagaStepContext? LastReserveContext { get; private set; }

    public SagaStepContext? LastCommitContext { get; private set; }

    public SagaStepContext? LastReleaseContext { get; private set; }

    public Result<Unit> Prepare(in SagaStepContext context)
    {
        PrepareCalls++;
        LastPrepareContext = context;
        _callLog.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{Label}:prepare:{context.StepId.Value}:{context.Attempt}"));
        if (FailPrepareCount > 0)
        {
            FailPrepareCount--;
            return Result<Unit>.Failure(new GsrError(FailureCode, FailureMessage));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<SagaStepReserveResult> Reserve(in SagaStepContext context)
    {
        ReserveCalls++;
        LastReserveContext = context;
        _callLog.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{Label}:reserve:{context.StepId.Value}:{context.Attempt}"));
        if (FailReserveCount > 0)
        {
            FailReserveCount--;
            return Result<SagaStepReserveResult>.Failure(new GsrError(FailureCode, FailureMessage));
        }

        return Result<SagaStepReserveResult>.Success(new SagaStepReserveResult(Reservation));
    }

    public Result<SagaStepCommitResult> Commit(in SagaStepContext context)
    {
        CommitCalls++;
        LastCommitContext = context;
        _callLog.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{Label}:commit:{context.StepId.Value}:{context.Attempt}"));
        if (FailCommitCount > 0)
        {
            FailCommitCount--;
            return Result<SagaStepCommitResult>.Failure(new GsrError(FailureCode, FailureMessage));
        }

        return Result<SagaStepCommitResult>.Success(new SagaStepCommitResult(
            CommitOutputPayload,
            AwaitingReceipt,
            CommitOutboxIntents));
    }

    public Result<SagaStepReleaseResult> Release(in SagaStepContext context)
    {
        ReleaseCalls++;
        LastReleaseContext = context;
        _callLog.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{Label}:release:{context.StepId.Value}:{context.Attempt}"));
        if (FailReleaseCount > 0)
        {
            FailReleaseCount--;
            return Result<SagaStepReleaseResult>.Failure(new GsrError(FailureCode, FailureMessage));
        }

        return Result<SagaStepReleaseResult>.Success(new SagaStepReleaseResult(
            ReleaseLedgerSequence,
            ReleaseOutboxIntents));
    }
}

internal sealed class FakeCompensationExecutor : ISagaCompensationExecutor
{
    private readonly List<string> _callLog;

    public FakeCompensationExecutor(string label, List<string> callLog)
    {
        Label = label;
        _callLog = callLog;
    }

    public string Label { get; }

    public int FailCompensateCount { get; set; }

    public ErrorCode FailureCode { get; set; } = ErrorCode.IoFailure;

    public string FailureMessage { get; set; } = "Injected compensation failure";

    public long? CompensationLedgerSequence { get; set; }

    public IReadOnlyList<SagaOutboxIntent> CompensationOutboxIntents { get; set; } = Array.Empty<SagaOutboxIntent>();

    public ReadOnlyMemory<byte> CompensationOutputPayload { get; set; } = ReadOnlyMemory<byte>.Empty;

    public int CompensateCalls { get; private set; }

    public SagaCompensationContext? LastContext { get; private set; }

    public Result<SagaStepCompensationResult> Compensate(in SagaCompensationContext context)
    {
        CompensateCalls++;
        LastContext = context;
        _callLog.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{Label}:compensate:{context.StepId.Value}:{context.CompensationAttempt}"));
        if (FailCompensateCount > 0)
        {
            FailCompensateCount--;
            return Result<SagaStepCompensationResult>.Failure(new GsrError(FailureCode, FailureMessage));
        }

        return Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
            CompensationOutputPayload,
            CompensationLedgerSequence,
            CompensationOutboxIntents));
    }
}

internal static class SagaTestData
{
    public static readonly WorldId DefaultWorld = new(0x111, 0x222);

    public static WorkflowId WorkflowId(ulong id = 1)
    {
        return new WorkflowId(new StableId(0x9001, id));
    }

    public static SagaOutboxIntent Intent(
        string eventType = "gsr.test.event",
        string schema = "gsr.test.event",
        int version = 1,
        byte[]? payload = null,
        string owner = "gsr.test",
        string target = "gsr.test.target")
    {
        return new SagaOutboxIntent(
            new EventTypeId(eventType),
            new SchemaId(schema),
            version,
            new OutboxOwner(owner),
            new OutboxTarget(target),
            payload ?? new byte[] { 1, 2, 3 });
    }

    public static WorkflowStepDefinition Step(
        string stepId,
        string kind,
        string key,
        SagaFailurePolicy? policy = null,
        byte[]? input = null)
    {
        return new WorkflowStepDefinition(
            new WorkflowStepId("gsr.test.step." + stepId),
            new StepKindId("gsr.test.kind." + kind),
            "Step " + stepId,
            new IdempotencyKey(key),
            new SchemaId("gsr.test.input"),
            1,
            input ?? new byte[] { 0x10, 0x20 },
            new SchemaId("gsr.test.output"),
            1,
            new CompensationActionId("gsr.test.compensate." + stepId),
            policy);
    }

    public static WorkflowPlan Plan(
        WorkflowId id,
        SagaWorkflowPolicy? policy,
        params WorkflowStepDefinition[] steps)
    {
        return new WorkflowPlan(
            id,
            DefaultWorld,
            new SchemaId("gsr.test.workflow"),
            1,
            policy ?? new SagaWorkflowPolicy(SagaFailurePolicy.Compensate, SagaFailureAction.Compensate),
            steps);
    }

    public static ExternalReceipt Receipt(
        string receiptId,
        bool accepted = true,
        byte[]? payload = null,
        GsrError? error = null)
    {
        return new ExternalReceipt(
            new ExternalReceiptId(receiptId),
            accepted,
            new SchemaId("gsr.test.receipt"),
            1,
            payload ?? new byte[] { 0x5A },
            error);
    }

    public static void SetFailures(
        FakeSagaStepExecutor executor,
        int prepare = 0,
        int reserve = 0,
        int commit = 0,
        int release = 0)
    {
        executor.FailPrepareCount = prepare;
        executor.FailReserveCount = reserve;
        executor.FailCommitCount = commit;
        executor.FailReleaseCount = release;
    }

    public static string PayloadHex(ReadOnlyMemory<byte> payload)
    {
        return Convert.ToHexString(payload.Span);
    }

    public static void AssertStepEquivalent(WorkflowStepRecord expected, WorkflowStepRecord actual)
    {
        Assert.Equal(expected.StepId, actual.StepId);
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.IdempotencyKey, actual.IdempotencyKey);
        Assert.Equal(expected.InputSchema, actual.InputSchema);
        Assert.Equal(expected.InputSchemaVersion, actual.InputSchemaVersion);
        Assert.Equal(expected.Definition.InputPayload.ToArray(), actual.Definition.InputPayload.ToArray());
        Assert.Equal(expected.OutputSchema, actual.OutputSchema);
        Assert.Equal(expected.OutputSchemaVersion, actual.OutputSchemaVersion);
        Assert.Equal(expected.CompensationActionId, actual.CompensationActionId);
        Assert.Equal(expected.FailurePolicy, actual.FailurePolicy);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.Attempts, actual.Attempts);
        Assert.Equal(expected.CompensationAttempts, actual.CompensationAttempts);
        Assert.Equal(expected.Reservation, actual.Reservation);
        Assert.Equal(expected.RequestOutboxId, actual.RequestOutboxId);
        Assert.Equal(expected.ExternalReceipt?.ReceiptId, actual.ExternalReceipt?.ReceiptId);
        Assert.Equal(expected.ExternalReceipt?.Accepted, actual.ExternalReceipt?.Accepted);
        Assert.Equal(expected.ExternalReceipt?.Schema, actual.ExternalReceipt?.Schema);
        Assert.Equal(expected.ExternalReceipt?.SchemaVersion, actual.ExternalReceipt?.SchemaVersion);
        Assert.Equal(
            expected.ExternalReceipt?.Payload.ToArray() ?? [],
            actual.ExternalReceipt?.Payload.ToArray() ?? []);
        Assert.Equal(expected.ExternalReceipt?.Error, actual.ExternalReceipt?.Error);
        Assert.Equal(expected.OutputPayload.ToArray(), actual.OutputPayload.ToArray());
        Assert.Equal(expected.CompensationPayload.ToArray(), actual.CompensationPayload.ToArray());
        Assert.Equal(expected.OutboxIds.ToArray(), actual.OutboxIds.ToArray());
        Assert.Equal(expected.InboxKeys.ToArray(), actual.InboxKeys.ToArray());
        Assert.Equal(expected.LedgerSequence, actual.LedgerSequence);
        Assert.Equal(expected.FailurePhase, actual.FailurePhase);
        Assert.Equal(expected.LastError, actual.LastError);
        Assert.Equal(expected.CompensationError, actual.CompensationError);
        Assert.Equal(expected.PendingRollbackAction, actual.PendingRollbackAction);
        Assert.Equal(expected.UpdatedTick, actual.UpdatedTick);
    }

    public static void AssertWorkflowEquivalent(WorkflowSnapshot expected, WorkflowSnapshot actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.WorldId, actual.WorldId);
        Assert.Equal(expected.DefinitionSchema, actual.DefinitionSchema);
        Assert.Equal(expected.DefinitionSchemaVersion, actual.DefinitionSchemaVersion);
        Assert.Equal(expected.Policy, actual.Policy);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.CreatedTick, actual.CreatedTick);
        Assert.Equal(expected.UpdatedTick, actual.UpdatedTick);
        Assert.Equal(expected.CompensationLedgerSequence, actual.CompensationLedgerSequence);
        Assert.Equal(expected.RollbackMode, actual.RollbackMode);
        Assert.Equal(expected.FailureError, actual.FailureError);
        Assert.Equal(expected.LastError, actual.LastError);
        Assert.Equal(expected.Steps.Count, actual.Steps.Count);
        for (int index = 0; index < expected.Steps.Count; index++)
        {
            AssertStepEquivalent(expected.Steps[index], actual.Steps[index]);
        }
    }

    public static void AssertOutboxStoreEquivalent(OutboxStoreSnapshot expected, OutboxStoreSnapshot actual)
    {
        Assert.Equal(expected.Policy, actual.Policy);
        Assert.Equal(expected.OutboxSequenceHighWater, actual.OutboxSequenceHighWater);
        Assert.Equal(expected.InboxSequenceHighWater, actual.InboxSequenceHighWater);
        Assert.Equal(expected.OutboxEntries.Count, actual.OutboxEntries.Count);
        for (int index = 0; index < expected.OutboxEntries.Count; index++)
        {
            OutboxEntry left = expected.OutboxEntries[index];
            OutboxEntry right = actual.OutboxEntries[index];
            Assert.Equal(left.OutboxId, right.OutboxId);
            Assert.Equal(left.WorkflowId, right.WorkflowId);
            Assert.Equal(left.StepId, right.StepId);
            Assert.Equal(left.IdempotencyKey, right.IdempotencyKey);
            Assert.Equal(left.EventType, right.EventType);
            Assert.Equal(left.Schema, right.Schema);
            Assert.Equal(left.SchemaVersion, right.SchemaVersion);
            Assert.Equal(left.Owner, right.Owner);
            Assert.Equal(left.Target, right.Target);
            Assert.Equal(left.Payload.ToArray(), right.Payload.ToArray());
            Assert.Equal(left.Status, right.Status);
            Assert.Equal(left.Sequence, right.Sequence);
            Assert.Equal(left.Attempts, right.Attempts);
            Assert.Equal(left.CreatedTick, right.CreatedTick);
            Assert.Equal(left.NextAttemptTick, right.NextAttemptTick);
            Assert.Equal(left.ExpiresAtTick, right.ExpiresAtTick);
            Assert.Equal(left.LastAttemptTick, right.LastAttemptTick);
            Assert.Equal(left.AckedTick, right.AckedTick);
            Assert.Equal(left.ReceiptId, right.ReceiptId);
            Assert.Equal(left.LastError, right.LastError);
        }

        Assert.Equal(expected.InboxRecords.Count, actual.InboxRecords.Count);
        for (int index = 0; index < expected.InboxRecords.Count; index++)
        {
            InboxRecord left = expected.InboxRecords[index];
            InboxRecord right = actual.InboxRecords[index];
            Assert.Equal(left.Sequence, right.Sequence);
            Assert.Equal(left.Consumer, right.Consumer);
            Assert.Equal(left.Message, right.Message);
            Assert.Equal(left.IdempotencyKey, right.IdempotencyKey);
            Assert.Equal(left.ResultSchema, right.ResultSchema);
            Assert.Equal(left.ResultSchemaVersion, right.ResultSchemaVersion);
            Assert.Equal(left.ResultPayload.ToArray(), right.ResultPayload.ToArray());
            Assert.Equal(left.ConsumedTick, right.ConsumedTick);
        }
    }

    public static void AssertLedgerEquivalent(
        TradeCompensationLedgerSnapshot expected,
        TradeCompensationLedgerSnapshot actual)
    {
        Assert.Equal(expected.SequenceHighWater, actual.SequenceHighWater);
        Assert.Equal(expected.Entries.Count, actual.Entries.Count);
        for (int index = 0; index < expected.Entries.Count; index++)
        {
            Assert.Equal(expected.Entries[index], actual.Entries[index]);
        }
    }
}

internal sealed class TradeEnvironment
{
    private TradeEnvironment(
        FakeDefinitionProvider provider,
        TradeTickSource tickSource,
        InventoryService realInventories,
        FaultingInventoryService inventories,
        OutboxStore outbox,
        SagaCoordinator coordinator,
        FaultingCompensationLedger ledger,
        TradeWorkflow workflow)
    {
        Provider = provider;
        TickSource = tickSource;
        RealInventories = realInventories;
        Inventories = inventories;
        Outbox = outbox;
        Coordinator = coordinator;
        Ledger = ledger;
        Workflow = workflow;
    }

    public FakeDefinitionProvider Provider { get; }

    public TradeTickSource TickSource { get; }

    public InventoryService RealInventories { get; }

    public FaultingInventoryService Inventories { get; }

    public OutboxStore Outbox { get; }

    public SagaCoordinator Coordinator { get; }

    public FaultingCompensationLedger Ledger { get; }

    public TradeWorkflow Workflow { get; }

    public ObjectRef BuyerInventoryRef => InventoryTestData.InventoryRef;

    public ObjectRef SellerInventoryRef => InventoryTestData.OtherInventoryRef;

    public ItemStackKey BuyerStack => InventoryTestData.Wheat;

    public ItemStackKey SellerStack => InventoryTestData.Wood;

    public static TradeEnvironment Create(OutboxRetryPolicy? outboxPolicy = null)
    {
        FakeDefinitionProvider provider = InventoryTestData.CreateProvider(
            InventoryTestData.WheatDefinition,
            InventoryTestData.WoodDefinition);
        TradeTickSource tickSource = new();
        InventoryService realInventories = new(provider, tickSource);
        CreateInitialInventory(
            realInventories,
            InventoryTestData.InventoryRef,
            InventoryTestData.Wheat,
            10);
        CreateInitialInventory(
            realInventories,
            InventoryTestData.OtherInventoryRef,
            InventoryTestData.Wood,
            10);
        return Build(provider, tickSource, realInventories, OutboxRetryPolicyOrDefault(outboxPolicy));
    }

    public static TradeEnvironment Restore(
        WorkflowSnapshot workflowSnapshot,
        OutboxStoreSnapshot outboxSnapshot,
        TradeCompensationLedgerSnapshot ledgerSnapshot,
        IReadOnlyList<InventoryState> inventoryStates,
        long tick)
    {
        FakeDefinitionProvider provider = InventoryTestData.CreateProvider(
            InventoryTestData.WheatDefinition,
            InventoryTestData.WoodDefinition);
        TradeTickSource tickSource = new() { CurrentTick = tick };
        InventoryService realInventories = new(provider, tickSource);
        foreach (InventoryState state in inventoryStates)
        {
            Result<InventoryAggregate> restored = realInventories.RestoreInventory(state);
            if (!restored.IsSuccess)
            {
                throw new InvalidOperationException(restored.Error.Message);
            }
        }

        Result<OutboxStore> restoredOutbox = OutboxStore.Restore(outboxSnapshot, tickSource);
        if (!restoredOutbox.IsSuccess)
        {
            throw new InvalidOperationException(restoredOutbox.Error.Message);
        }

        Result<TradeCompensationLedger> restoredLedger = TradeCompensationLedger.Restore(ledgerSnapshot);
        if (!restoredLedger.IsSuccess)
        {
            throw new InvalidOperationException(restoredLedger.Error.Message);
        }

        FaultingInventoryService inventories = new(realInventories);
        SagaCoordinator coordinator = new(restoredOutbox.Value, tickSource);
        Result<Unit> workflowRestored = coordinator.RestoreSnapshot(workflowSnapshot);
        if (!workflowRestored.IsSuccess)
        {
            throw new InvalidOperationException(workflowRestored.Error.Message);
        }

        FaultingCompensationLedger ledger = new(restoredLedger.Value);
        Result<TradeWorkflow> workflow = TradeWorkflow.Create(coordinator, inventories, ledger);
        if (!workflow.IsSuccess)
        {
            throw new InvalidOperationException(workflow.Error.Message);
        }

        return new TradeEnvironment(
            provider,
            tickSource,
            realInventories,
            inventories,
            restoredOutbox.Value,
            coordinator,
            ledger,
            workflow.Value);
    }

    public TradeRequest Request(
        string tradeKey = "trade-1",
        long buyerQuantity = 3,
        long sellerQuantity = 4,
        long expiryTick = 50,
        long buyerExpectedVersion = 0,
        long sellerExpectedVersion = 0)
    {
        IdempotencyKey key = new(tradeKey);
        Result<WorkflowId> workflowId = TradeWorkflowIdentity.Derive(
            InventoryTestData.World,
            BuyerInventoryRef,
            SellerInventoryRef,
            key);
        if (!workflowId.IsSuccess)
        {
            throw new InvalidOperationException(workflowId.Error.Message);
        }

        return new TradeRequest(
            workflowId.Value,
            BuyerInventoryRef,
            SellerInventoryRef,
            BuyerStack,
            InventoryTestData.Amount(buyerQuantity),
            buyerExpectedVersion,
            SellerStack,
            InventoryTestData.Amount(sellerQuantity),
            sellerExpectedVersion,
            expiryTick,
            key);
    }

    public InventoryState BuyerState()
    {
        Result<InventoryState> state = RealInventories.ExportState(BuyerInventoryRef);
        if (!state.IsSuccess)
        {
            throw new InvalidOperationException(state.Error.Message);
        }

        return state.Value;
    }

    public InventoryState SellerState()
    {
        Result<InventoryState> state = RealInventories.ExportState(SellerInventoryRef);
        if (!state.IsSuccess)
        {
            throw new InvalidOperationException(state.Error.Message);
        }

        return state.Value;
    }

    public IReadOnlyList<InventoryState> InventoryStates()
    {
        return new ReadOnlyCollection<InventoryState>([BuyerState(), SellerState()]);
    }

    public TradeCompensationLedgerSnapshot LedgerSnapshot()
    {
        Result<TradeCompensationLedgerSnapshot> exported = Ledger.Export();
        if (!exported.IsSuccess)
        {
            throw new InvalidOperationException(exported.Error.Message);
        }

        return exported.Value;
    }

    public OutboxStoreSnapshot OutboxSnapshot()
    {
        Result<OutboxStoreSnapshot> exported = Outbox.ExportSnapshot();
        if (!exported.IsSuccess)
        {
            throw new InvalidOperationException(exported.Error.Message);
        }

        return exported.Value;
    }

    public WorkflowSnapshot Snapshot(WorkflowId workflowId)
    {
        Result<WorkflowSnapshot> snapshot = Coordinator.ReadSnapshot(workflowId);
        if (!snapshot.IsSuccess)
        {
            throw new InvalidOperationException(snapshot.Error.Message);
        }

        return snapshot.Value;
    }

    private static TradeEnvironment Build(
        FakeDefinitionProvider provider,
        TradeTickSource tickSource,
        InventoryService realInventories,
        OutboxRetryPolicy outboxPolicy)
    {
        FaultingInventoryService inventories = new(realInventories);
        OutboxStore outbox = new(tickSource, outboxPolicy);
        SagaCoordinator coordinator = new(outbox, tickSource);
        FaultingCompensationLedger ledger = new(new TradeCompensationLedger());
        Result<TradeWorkflow> workflow = TradeWorkflow.Create(coordinator, inventories, ledger);
        if (!workflow.IsSuccess)
        {
            throw new InvalidOperationException(workflow.Error.Message);
        }

        return new TradeEnvironment(
            provider,
            tickSource,
            realInventories,
            inventories,
            outbox,
            coordinator,
            ledger,
            workflow.Value);
    }

    private static void CreateInitialInventory(
        InventoryService service,
        ObjectRef inventory,
        ItemStackKey stack,
        long onHand)
    {
        Result<InventoryAggregate> created = service.CreateInventory(
            inventory,
            InventoryTestData.Amount(100),
            [new InventoryItemBalance(stack, InventoryTestData.Amount(onHand), Fixed64.Zero)]);
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException(created.Error.Message);
        }
    }

    private static OutboxRetryPolicy OutboxRetryPolicyOrDefault(OutboxRetryPolicy? policy)
    {
        return policy ?? new OutboxRetryPolicy(3, 5, 100);
    }
}

public sealed class TradeFixturesTests
{
    [Fact]
    public void PersistenceSchemas_Values_AreStable()
    {
        Assert.Equal("gsr.economy.saga-workflow-snapshot", SagaPersistenceSchemas.WorkflowSnapshot.Value);
        Assert.Equal(1, SagaPersistenceSchemas.WorkflowSnapshotVersion);
        Assert.Equal("gsr.economy.saga-workflow-step", SagaPersistenceSchemas.WorkflowStepRecord.Value);
        Assert.Equal(1, SagaPersistenceSchemas.WorkflowStepRecordVersion);

        Assert.Equal("gsr.economy.outbox-store-snapshot", OutboxPersistenceSchemas.OutboxStoreSnapshot.Value);
        Assert.Equal(1, OutboxPersistenceSchemas.OutboxStoreSnapshotVersion);
        Assert.Equal("gsr.economy.outbox-record", OutboxPersistenceSchemas.OutboxRecord.Value);
        Assert.Equal(1, OutboxPersistenceSchemas.OutboxRecordVersion);
        Assert.Equal("gsr.economy.inbox-record", OutboxPersistenceSchemas.InboxRecord.Value);
        Assert.Equal(1, OutboxPersistenceSchemas.InboxRecordVersion);

        Assert.Equal("gsr.economy.trade-workflow", TradeWorkflowSchemas.Definition.Value);
        Assert.Equal(1, TradeWorkflowSchemas.DefinitionVersion);
        Assert.Equal("gsr.economy.trade.step-input", TradeWorkflowSchemas.StepInput.Value);
        Assert.Equal(1, TradeWorkflowSchemas.StepInputVersion);
        Assert.Equal("gsr.economy.trade-delivery-requested", TradeWorkflowSchemas.DeliveryRequested.Value);
        Assert.Equal(1, TradeWorkflowSchemas.DeliveryRequestedVersion);
        Assert.Equal("gsr.economy.trade-delivery-cancelled", TradeWorkflowSchemas.DeliveryCancelled.Value);
        Assert.Equal(1, TradeWorkflowSchemas.DeliveryCancelledVersion);
        Assert.Equal("gsr.economy.trade-completed", TradeWorkflowSchemas.TradeCompleted.Value);
        Assert.Equal(1, TradeWorkflowSchemas.TradeCompletedVersion);
        Assert.Equal("gsr.economy.trade-compensation-recorded", TradeWorkflowSchemas.CompensationRecorded.Value);
        Assert.Equal(1, TradeWorkflowSchemas.CompensationRecordedVersion);
        Assert.Equal("gsr.economy.trade-compensation-ledger", TradeWorkflowSchemas.CompensationLedgerSnapshot.Value);
        Assert.Equal(1, TradeWorkflowSchemas.CompensationLedgerSnapshotVersion);
    }

    [Fact]
    public void TradePayloads_EncodeDeliveryRequested_MatchesGoldenFixtureAndRoundTrips()
    {
        ObjectRef buyer = ObjectRef.Create(
            new WorldId(0x3333333333333333, 0x4444444444444444),
            ObjectKindId.Create("gsr.inventory").Value,
            new StableId(0x5555555555555555, 0x6666666666666666)).Value;
        ObjectRef seller = ObjectRef.Create(
            new WorldId(0x3333333333333333, 0x4444444444444444),
            ObjectKindId.Create("gsr.inventory").Value,
            new StableId(0x7777777777777777, 0x8888888888888888)).Value;
        TradeRequest request = new(
            new WorkflowId(new StableId(0x1111111111111111, 0x2222222222222222)),
            buyer,
            seller,
            new ItemStackKey(
                new DefinitionRef(
                    DefinitionId.Create("gsr.items", "wheat").Value,
                    new DefinitionVersion(1, 2, 3),
                    "hash-wheat"),
                "normal"),
            Fixed64.FromInt64(2),
            0,
            new ItemStackKey(
                new DefinitionRef(
                    DefinitionId.Create("gsr.items", "wood").Value,
                    new DefinitionVersion(1, 0, 1),
                    "hash-wood"),
                "fine"),
            Fixed64.FromInt64(3),
            0,
            50,
            new IdempotencyKey("trade-1"));

        Result<byte[]> encoded = TradePayloads.EncodeDeliveryRequested(request);

        Assert.True(encoded.IsSuccess);
        Assert.Equal(GoldenTradeRequestHex(), Convert.ToHexString(encoded.Value));
        Assert.Equal(encoded.Value, TradePayloads.EncodeTradeRequest(request).Value);
        Result<TradeRequest> decoded = TradePayloads.DecodeTradeRequest(encoded.Value);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(request.WorkflowId, decoded.Value.WorkflowId);
        Assert.Equal(request.BuyerInventory, decoded.Value.BuyerInventory);
        Assert.Equal(request.SellerInventory, decoded.Value.SellerInventory);
        Assert.Equal(request.BuyerStack, decoded.Value.BuyerStack);
        Assert.Equal(request.BuyerQuantity, decoded.Value.BuyerQuantity);
        Assert.Equal(request.BuyerExpectedVersion, decoded.Value.BuyerExpectedVersion);
        Assert.Equal(request.SellerStack, decoded.Value.SellerStack);
        Assert.Equal(request.SellerQuantity, decoded.Value.SellerQuantity);
        Assert.Equal(request.SellerExpectedVersion, decoded.Value.SellerExpectedVersion);
        Assert.Equal(request.ReservationExpiryTick, decoded.Value.ReservationExpiryTick);
        Assert.Equal(request.TradeKey, decoded.Value.TradeKey);
    }

    [Fact]
    public void TradePayloads_DecodeTradeRequestWithTrailingBytes_ReturnsValidationFailure()
    {
        TradeEnvironment environment = TradeEnvironment.Create();
        TradeRequest request = environment.Request();
        byte[] payload = TradePayloads.EncodeTradeRequest(request).Value;
        byte[] corrupted = [.. payload, 0xFF];

        Result<TradeRequest> decoded = TradePayloads.DecodeTradeRequest(corrupted);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, decoded.Error.Code);
    }

    [Fact]
    public void TradePayloads_CompensationRecorded_RoundTripsTypedFields()
    {
        TradeCompensationRecordedPayload payload = new(
            SagaTestData.WorkflowId(),
            TradeStepIds.BuyerReserve,
            TradeCompensationActions.ReleaseBuyerReservation,
            InventoryTestData.InventoryRef,
            new ReservationToken(new StableId(0x10, 0x20)),
            InventoryTestData.Wheat,
            InventoryTestData.Amount(3),
            TradeCompensationKind.ReleaseReservation,
            7);

        Result<byte[]> encoded = TradePayloads.EncodeCompensationRecorded(payload);

        Assert.True(encoded.IsSuccess);
        Result<TradeCompensationRecordedPayload> decoded = TradePayloads.DecodeCompensationRecorded(encoded.Value);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void TradeWorkflowIdentity_Derive_SameInputsProduceSameIdAndDifferentKeyDiffers()
    {
        Result<WorkflowId> first = TradeWorkflowIdentity.Derive(
            InventoryTestData.World,
            InventoryTestData.InventoryRef,
            InventoryTestData.OtherInventoryRef,
            new IdempotencyKey("trade-key"));
        Result<WorkflowId> second = TradeWorkflowIdentity.Derive(
            InventoryTestData.World,
            InventoryTestData.InventoryRef,
            InventoryTestData.OtherInventoryRef,
            new IdempotencyKey("trade-key"));
        Result<WorkflowId> different = TradeWorkflowIdentity.Derive(
            InventoryTestData.World,
            InventoryTestData.InventoryRef,
            InventoryTestData.OtherInventoryRef,
            new IdempotencyKey("trade-key-2"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(different.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.NotEqual(first.Value, different.Value);
        Assert.False(first.Value.IsEmpty);
    }

    [Fact]
    public void TradeWorkflowIdentity_Derive_EmptyWorld_ReturnsInvalidArgument()
    {
        Result<WorkflowId> result = TradeWorkflowIdentity.Derive(
            default,
            InventoryTestData.InventoryRef,
            InventoryTestData.OtherInventoryRef,
            new IdempotencyKey("trade-key"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void SagaIdempotency_Derive_LongKeysUseStableDeterministicHash()
    {
        IdempotencyKey longKey = new(new string('a', 256));

        Result<IdempotencyKey> first = SagaIdempotency.Derive(longKey, "commit");
        Result<IdempotencyKey> second = SagaIdempotency.Derive(longKey, "commit");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.StartsWith("gsr.derived.", first.Value.Value, StringComparison.Ordinal);
        Assert.True(first.Value.Value.Length <= 256);
    }

    private static string GoldenTradeRequestHex()
    {
        List<byte> bytes = [];
        AppendStableId(bytes, new StableId(0x1111111111111111, 0x2222222222222222));
        AppendObjectRef(bytes, new WorldId(0x3333333333333333, 0x4444444444444444), "gsr.inventory", new StableId(0x5555555555555555, 0x6666666666666666));
        AppendObjectRef(bytes, new WorldId(0x3333333333333333, 0x4444444444444444), "gsr.inventory", new StableId(0x7777777777777777, 0x8888888888888888));
        AppendStack(bytes, "gsr.items", "wheat", 1, 2, 3, "hash-wheat", "normal");
        AppendInt64(bytes, 2L << Fixed64.FractionalBits);
        AppendInt64(bytes, 0);
        AppendStack(bytes, "gsr.items", "wood", 1, 0, 1, "hash-wood", "fine");
        AppendInt64(bytes, 3L << Fixed64.FractionalBits);
        AppendInt64(bytes, 0);
        AppendInt64(bytes, 50);
        AppendString(bytes, "trade-1");
        return Convert.ToHexString(bytes.ToArray());
    }

    private static void AppendStack(
        List<byte> bytes,
        string ns,
        string name,
        int major,
        int minor,
        int patch,
        string hash,
        string quality)
    {
        AppendString(bytes, ns);
        AppendString(bytes, name);
        AppendInt32(bytes, major);
        AppendInt32(bytes, minor);
        AppendInt32(bytes, patch);
        AppendString(bytes, hash);
        AppendString(bytes, quality);
    }

    private static void AppendObjectRef(List<byte> bytes, WorldId world, string kind, StableId id)
    {
        AppendStableId(bytes, new StableId(world.High, world.Low));
        AppendString(bytes, kind);
        AppendStableId(bytes, id);
    }

    private static void AppendStableId(List<byte> bytes, StableId id)
    {
        AppendUInt64(bytes, id.High);
        AppendUInt64(bytes, id.Low);
    }

    private static void AppendString(List<byte> bytes, string value)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(value);
        AppendInt32(bytes, encoded.Length);
        bytes.AddRange(encoded);
    }

    private static void AppendInt32(List<byte> bytes, int value)
    {
        byte[] buffer = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        bytes.AddRange(buffer);
    }

    private static void AppendUInt64(List<byte> bytes, ulong value)
    {
        byte[] buffer = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        bytes.AddRange(buffer);
    }

    private static void AppendInt64(List<byte> bytes, long value)
    {
        byte[] buffer = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        bytes.AddRange(buffer);
    }
}
