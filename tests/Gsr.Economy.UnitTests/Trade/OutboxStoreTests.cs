using System.Runtime.InteropServices;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Outbox;
using Xunit;

namespace Gsr.Economy.UnitTests.Trade;

internal sealed class OutboxTestContext
{
    public OutboxTestContext(OutboxRetryPolicy? policy = null, long tick = 0)
    {
        Tick = new TradeTickSource { CurrentTick = tick };
        Policy = policy ?? new OutboxRetryPolicy(3, 5, 100);
        Store = new OutboxStore(Tick, Policy);
    }

    public TradeTickSource Tick { get; }

    public OutboxRetryPolicy Policy { get; }

    public OutboxStore Store { get; }
}

public sealed class OutboxStoreTests
{
    [Fact]
    public void OutboxStore_InvalidRetryPolicy_ThrowsArgumentException()
    {
        TradeTickSource tickSource = new();

        ArgumentException exception = Assert.Throws<ArgumentException>(() =>
            new OutboxStore(tickSource, new OutboxRetryPolicy(0, 1, 1)));

        Assert.Contains("max attempts", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Enqueue_ValidRequest_CreatesPendingRecordWithLogicalTickFields()
    {
        OutboxTestContext context = new(tick: 42);
        OutboxEnqueueRequest request = CreateRequest(1, "outbox-key-1", new byte[] { 1, 2, 3 });

        Result<OutboxEntry> result = context.Store.Enqueue(request);

        Assert.True(result.IsSuccess);
        OutboxEntry entry = result.Value;
        Assert.Equal(request.OutboxId, entry.OutboxId);
        Assert.Equal(request.WorkflowId, entry.WorkflowId);
        Assert.Equal(request.StepId, entry.StepId);
        Assert.Equal(request.IdempotencyKey, entry.IdempotencyKey);
        Assert.Equal(request.EventType, entry.EventType);
        Assert.Equal(request.Schema, entry.Schema);
        Assert.Equal(request.SchemaVersion, entry.SchemaVersion);
        Assert.Equal(request.Owner, entry.Owner);
        Assert.Equal(request.Target, entry.Target);
        Assert.Equal(new byte[] { 1, 2, 3 }, entry.Payload.ToArray());
        Assert.Equal(OutboxStatus.Pending, entry.Status);
        Assert.Equal(1, entry.Sequence);
        Assert.Equal(0, entry.Attempts);
        Assert.Equal(42, entry.CreatedTick);
        Assert.Equal(42, entry.NextAttemptTick);
        Assert.Equal(142, entry.ExpiresAtTick);
        Assert.Null(entry.LastAttemptTick);
        Assert.Null(entry.AckedTick);
        Assert.Null(entry.ReceiptId);
        Assert.Null(entry.LastError);
        Assert.Equal(1, context.Store.OutboxSequenceHighWater);
    }

    [Fact]
    public void Enqueue_SameRequestRepeated_ReturnsOriginalEntryWithoutNewSequence()
    {
        OutboxTestContext context = new();
        OutboxEnqueueRequest request = CreateRequest(1, "outbox-key-1", new byte[] { 1, 2, 3 });
        OutboxEntry first = context.Store.Enqueue(request).Value;
        context.Tick.CurrentTick = 9;

        Result<OutboxEntry> second = context.Store.Enqueue(request);

        Assert.True(second.IsSuccess);
        Assert.Equal(first.Sequence, second.Value.Sequence);
        Assert.Equal(first.CreatedTick, second.Value.CreatedTick);
        Assert.Equal(1, context.Store.OutboxSequenceHighWater);
        Assert.Single(context.Store.Enumerate().Value);
    }

    [Fact]
    public void Enqueue_SameIdDifferentPayload_ReturnsDuplicateIdentityFailure()
    {
        OutboxTestContext context = new();
        Assert.True(context.Store.Enqueue(CreateRequest(1, "outbox-key-1", new byte[] { 1, 2, 3 })).IsSuccess);

        Result<OutboxEntry> result = context.Store.Enqueue(CreateRequest(1, "outbox-key-1", new byte[] { 4, 5, 6 }));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(OutboxErrorReasons.DuplicateOutboxId, result.Error.Message);
        Assert.Equal(1, context.Store.OutboxSequenceHighWater);
    }

    [Fact]
    public void Enqueue_SameIdempotencyKeyDifferentOutboxId_ReturnsDuplicateIdentityFailure()
    {
        OutboxTestContext context = new();
        Assert.True(context.Store.Enqueue(CreateRequest(1, "shared-key", new byte[] { 1, 2, 3 })).IsSuccess);

        Result<OutboxEntry> result = context.Store.Enqueue(CreateRequest(2, "shared-key", new byte[] { 1, 2, 3 }));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(OutboxErrorReasons.DuplicateIdempotencyKey, result.Error.Message);
        Assert.Equal(1, context.Store.OutboxSequenceHighWater);
    }

    [Fact]
    public void Enqueue_EmptyPayload_ReturnsInvalidArgumentFailure()
    {
        OutboxTestContext context = new();

        Result<OutboxEntry> result = context.Store.Enqueue(CreateRequest(1, "outbox-key-1", []));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, context.Store.OutboxSequenceHighWater);
    }

    [Fact]
    public void Enqueue_InputPayloadArrayMutatedLater_DoesNotChangeStoredPayload()
    {
        OutboxTestContext context = new();
        byte[] payload = [1, 2, 3];
        OutboxEnqueueRequest request = CreateRequest(1, "outbox-key-1", payload);
        OutboxEntry enqueued = context.Store.Enqueue(request).Value;

        payload[0] = 99;

        Assert.Equal(new byte[] { 1, 2, 3 }, enqueued.Payload.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3 }, context.Store.Get(request.OutboxId).Value.Payload.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3 }, context.Store.Enumerate().Value[0].Payload.ToArray());
    }

    [Fact]
    public void Get_ExportedPayloadArrayMutated_DoesNotChangeStoredPayload()
    {
        OutboxTestContext context = new();
        OutboxEnqueueRequest request = CreateRequest(1, "outbox-key-1", new byte[] { 1, 2, 3 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);

        OutboxEntry exported = context.Store.Get(request.OutboxId).Value;
        Assert.True(MemoryMarshal.TryGetArray(exported.Payload, out ArraySegment<byte> segment));
        segment.Array![segment.Offset] = 77;

        Assert.Equal(new byte[] { 1, 2, 3 }, context.Store.Get(request.OutboxId).Value.Payload.ToArray());
    }

    [Fact]
    public void FetchDeliverable_DueEntries_ReturnsSameIdAndKeyWithIncrementedAttemptsInSequenceOrder()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(3, 5, 100));
        OutboxEnqueueRequest first = CreateRequest(3, "key-3", new byte[] { 3 });
        OutboxEnqueueRequest second = CreateRequest(1, "key-1", new byte[] { 1 });
        OutboxEnqueueRequest third = CreateRequest(2, "key-2", new byte[] { 2 });
        Assert.True(context.Store.Enqueue(first).IsSuccess);
        Assert.True(context.Store.Enqueue(second).IsSuccess);
        Assert.True(context.Store.Enqueue(third).IsSuccess);

        IReadOnlyList<OutboxEntry> batchOne = context.Store.FetchDeliverable(2).Value;

        Assert.Equal([1L, 2L], batchOne.Select(entry => entry.Sequence).ToArray());
        Assert.Equal([first.OutboxId, second.OutboxId], batchOne.Select(entry => entry.OutboxId).ToArray());
        Assert.Equal([first.IdempotencyKey, second.IdempotencyKey], batchOne.Select(entry => entry.IdempotencyKey).ToArray());
        Assert.All(batchOne, entry =>
        {
            Assert.Equal(OutboxStatus.Dispatched, entry.Status);
            Assert.Equal(1, entry.Attempts);
            Assert.Equal(0, entry.LastAttemptTick);
            Assert.Equal(5, entry.NextAttemptTick);
        });
        IReadOnlyList<OutboxEntry> secondBatch = context.Store.FetchDeliverable(2).Value;
        Assert.Single(secondBatch);
        Assert.Equal(third.OutboxId, secondBatch[0].OutboxId);
        Assert.Equal(1, secondBatch[0].Attempts);

        context.Tick.CurrentTick = 5;
        IReadOnlyList<OutboxEntry> resend = context.Store.FetchDeliverable(2).Value;
        Assert.Equal([first.OutboxId, second.OutboxId], resend.Select(entry => entry.OutboxId).ToArray());
        Assert.Equal([first.IdempotencyKey, second.IdempotencyKey], resend.Select(entry => entry.IdempotencyKey).ToArray());
        Assert.All(resend, entry =>
        {
            Assert.Equal(2, entry.Attempts);
            Assert.Equal(5, entry.LastAttemptTick);
            Assert.Equal(10, entry.NextAttemptTick);
        });

        context.Tick.CurrentTick = 10;
        IReadOnlyList<OutboxEntry> finalBatch = context.Store.FetchDeliverable(5).Value;
        Assert.Equal([1L, 2L, 3L], finalBatch.Select(entry => entry.Sequence).ToArray());
        Assert.Equal([3, 3, 2], finalBatch.Select(entry => entry.Attempts).ToArray());
    }

    [Fact]
    public void FetchDeliverable_AcknowledgedEntry_IsNotReturnedAgain()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(3, 0, 100));
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);
        Assert.True(context.Store.FetchDeliverable(1).IsSuccess);
        Assert.True(context.Store.Acknowledge(
            request.OutboxId,
            request.IdempotencyKey,
            new ExternalReceiptId("receipt-1")).IsSuccess);

        context.Tick.CurrentTick = 100;

        Assert.Empty(context.Store.FetchDeliverable(1).Value);
    }

    [Fact]
    public void Acknowledge_RepeatedSameReceipt_KeepsOriginalAckTickAndReceipt()
    {
        OutboxTestContext context = new(tick: 3);
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);
        Assert.True(context.Store.FetchDeliverable(1).IsSuccess);
        OutboxEntry first = context.Store.Acknowledge(
            request.OutboxId,
            request.IdempotencyKey,
            new ExternalReceiptId("receipt-1")).Value;
        context.Tick.CurrentTick = 9;

        Result<OutboxEntry> repeated = context.Store.Acknowledge(
            request.OutboxId,
            request.IdempotencyKey,
            new ExternalReceiptId("receipt-1"));

        Assert.True(repeated.IsSuccess);
        Assert.Equal(OutboxStatus.Acked, repeated.Value.Status);
        Assert.Equal(3, repeated.Value.AckedTick);
        Assert.Equal(new ExternalReceiptId("receipt-1"), repeated.Value.ReceiptId);
        Assert.Equal(first.AckedTick, repeated.Value.AckedTick);
        Assert.Equal(first.Sequence, repeated.Value.Sequence);
    }

    [Fact]
    public void Acknowledge_DifferentReceiptAfterAck_ReturnsConcurrencyConflictFailure()
    {
        OutboxTestContext context = new();
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);
        Assert.True(context.Store.Acknowledge(
            request.OutboxId,
            request.IdempotencyKey,
            new ExternalReceiptId("receipt-1")).IsSuccess);

        Result<OutboxEntry> conflict = context.Store.Acknowledge(
            request.OutboxId,
            request.IdempotencyKey,
            new ExternalReceiptId("receipt-2"));

        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, conflict.Error.Code);
        Assert.Equal(OutboxErrorReasons.AcknowledgedWithDifferentReceipt, conflict.Error.Message);
        Assert.Equal(new ExternalReceiptId("receipt-1"), context.Store.Get(request.OutboxId).Value.ReceiptId);
    }

    [Fact]
    public void Acknowledge_WrongIdempotencyKey_ReturnsConcurrencyConflictFailure()
    {
        OutboxTestContext context = new();
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);

        Result<OutboxEntry> result = context.Store.Acknowledge(
            request.OutboxId,
            new IdempotencyKey("wrong-key"),
            new ExternalReceiptId("receipt-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(OutboxErrorReasons.IdempotencyKeyMismatch, result.Error.Message);
        Assert.Equal(OutboxStatus.Pending, context.Store.Get(request.OutboxId).Value.Status);
    }

    [Fact]
    public void AcknowledgeByKey_ValidKey_AcknowledgesMatchingEntry()
    {
        OutboxTestContext context = new(tick: 4);
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);

        Result<OutboxEntry> result = context.Store.AcknowledgeByKey(
            request.IdempotencyKey,
            new ExternalReceiptId("receipt-by-key"));

        Assert.True(result.IsSuccess);
        Assert.Equal(OutboxStatus.Acked, result.Value.Status);
        Assert.Equal(request.OutboxId, result.Value.OutboxId);
        Assert.Equal(4, result.Value.AckedTick);
        Assert.Equal(new ExternalReceiptId("receipt-by-key"), result.Value.ReceiptId);
    }

    [Fact]
    public void MarkDeliveryFailed_DelayedRetry_IsNotReturnedUntilDueTick()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(3, 5, 100), tick: 0);
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);
        Assert.True(context.Store.FetchDeliverable(1).IsSuccess);
        GsrError error = new(ErrorCode.IoFailure, "network down");

        Result<OutboxEntry> failed = context.Store.MarkDeliveryFailed(
            request.OutboxId,
            request.IdempotencyKey,
            error);

        Assert.True(failed.IsSuccess);
        Assert.Equal(OutboxStatus.Failed, failed.Value.Status);
        Assert.Equal(error, failed.Value.LastError);
        Assert.Equal(5, failed.Value.NextAttemptTick);
        Assert.Empty(context.Store.FetchDeliverable(1).Value);

        context.Tick.CurrentTick = 5;
        IReadOnlyList<OutboxEntry> resent = context.Store.FetchDeliverable(1).Value;

        Assert.Single(resent);
        Assert.Equal(request.OutboxId, resent[0].OutboxId);
        Assert.Equal(request.IdempotencyKey, resent[0].IdempotencyKey);
        Assert.Equal(2, resent[0].Attempts);
        Assert.Equal(OutboxStatus.Dispatched, resent[0].Status);
        Assert.Null(resent[0].LastError);
    }

    [Fact]
    public void FetchDeliverable_ExpiredEntry_MarksExpiredAndNeverReturnsIt()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(3, 5, 10), tick: 0);
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);
        context.Tick.CurrentTick = 10;

        Result<IReadOnlyList<OutboxEntry>> fetched = context.Store.FetchDeliverable(1);

        Assert.True(fetched.IsSuccess);
        Assert.Empty(fetched.Value);
        OutboxEntry expired = context.Store.Get(request.OutboxId).Value;
        Assert.Equal(OutboxStatus.Expired, expired.Status);
        Assert.Equal(OutboxErrorReasons.Expired, expired.LastError!.Value.Message);
        Result<OutboxEntry> ack = context.Store.Acknowledge(
            request.OutboxId,
            request.IdempotencyKey,
            new ExternalReceiptId("late-receipt"));
        Assert.False(ack.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, ack.Error.Code);
        Assert.Equal(OutboxErrorReasons.AlreadyExpired, ack.Error.Message);
    }

    [Fact]
    public void FetchDeliverable_MaxAttemptsExhausted_MarksFailedAndNeverReturnsIt()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(2, 0, 100), tick: 0);
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        Assert.True(context.Store.Enqueue(request).IsSuccess);
        Assert.True(context.Store.FetchDeliverable(1).IsSuccess);
        Assert.True(context.Store.FetchDeliverable(1).IsSuccess);

        Result<IReadOnlyList<OutboxEntry>> fetched = context.Store.FetchDeliverable(1);

        Assert.True(fetched.IsSuccess);
        Assert.Empty(fetched.Value);
        OutboxEntry exhausted = context.Store.Get(request.OutboxId).Value;
        Assert.Equal(OutboxStatus.Failed, exhausted.Status);
        Assert.Equal(2, exhausted.Attempts);
        Assert.Equal(OutboxErrorReasons.MaxAttemptsExceeded, exhausted.LastError!.Value.Message);
    }

    [Fact]
    public void FetchDeliverable_NonPositiveMaxCount_ReturnsInvalidArgumentFailure()
    {
        OutboxTestContext context = new();

        Result<IReadOnlyList<OutboxEntry>> result = context.Store.FetchDeliverable(0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Enumerate_MultipleEntries_ReturnsAscendingSequenceOrder()
    {
        OutboxTestContext context = new();
        Assert.True(context.Store.Enqueue(CreateRequest(3, "key-3", new byte[] { 3 })).IsSuccess);
        Assert.True(context.Store.Enqueue(CreateRequest(1, "key-1", new byte[] { 1 })).IsSuccess);
        Assert.True(context.Store.Enqueue(CreateRequest(2, "key-2", new byte[] { 2 })).IsSuccess);

        IReadOnlyList<OutboxEntry> entries = context.Store.Enumerate().Value;

        Assert.Equal([1L, 2L, 3L], entries.Select(entry => entry.Sequence).ToArray());
        Assert.Equal([3UL, 1UL, 2UL], entries.Select(entry => (ulong)entry.OutboxId.Value.Low).ToArray());
    }

    [Fact]
    public void Consume_NewMessage_RecordsSequenceAndReturnsOriginal()
    {
        OutboxTestContext context = new(tick: 5);
        InboxConsumeRequest request = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(1, 2))),
            new IdempotencyKey("consume-key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 9, 8 });

        Result<InboxConsumeResult> result = context.Store.Consume(request);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsDuplicate);
        InboxRecord record = result.Value.Record;
        Assert.Equal(1, record.Sequence);
        Assert.Equal(request.Consumer, record.Consumer);
        Assert.Equal(request.Message, record.Message);
        Assert.Equal(request.IdempotencyKey, record.IdempotencyKey);
        Assert.Equal(request.ResultSchema, record.ResultSchema);
        Assert.Equal(request.ResultSchemaVersion, record.ResultSchemaVersion);
        Assert.Equal(new byte[] { 9, 8 }, record.ResultPayload.ToArray());
        Assert.Equal(5, record.ConsumedTick);
        Assert.Equal(1, context.Store.InboxSequenceHighWater);
    }

    [Fact]
    public void Consume_DuplicateSameMessageAndKey_ReturnsOriginalResultWithoutNewSequence()
    {
        OutboxTestContext context = new(tick: 5);
        InboxConsumeRequest first = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromCommand(new CommandId(new StableId(3, 4))),
            new IdempotencyKey("consume-key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 9, 8 });
        InboxRecord original = context.Store.Consume(first).Value.Record;
        context.Tick.CurrentTick = 9;
        InboxConsumeRequest duplicate = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromCommand(new CommandId(new StableId(3, 4))),
            new IdempotencyKey("consume-key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 7, 7 });

        Result<InboxConsumeResult> result = context.Store.Consume(duplicate);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsDuplicate);
        Assert.Equal(original.Sequence, result.Value.Record.Sequence);
        Assert.Equal(original.ConsumedTick, result.Value.Record.ConsumedTick);
        Assert.Equal(new byte[] { 9, 8 }, result.Value.Record.ResultPayload.ToArray());
        Assert.Equal(1, context.Store.InboxSequenceHighWater);
    }

    [Fact]
    public void Consume_SameMessageDifferentKey_ReturnsConcurrencyConflictFailure()
    {
        OutboxTestContext context = new();
        InboxMessageKey message = InboxMessageKey.FromEvent(new EventId(new StableId(1, 2)));
        Assert.True(context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-a"),
            message,
            new IdempotencyKey("key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 1 })).IsSuccess);

        Result<InboxConsumeResult> result = context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-a"),
            message,
            new IdempotencyKey("key-2"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 2 }));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(OutboxErrorReasons.MessageAlreadyConsumed, result.Error.Message);
        Assert.Equal(1, context.Store.InboxSequenceHighWater);
    }

    [Fact]
    public void Consume_SameKeyDifferentMessage_ReturnsConcurrencyConflictFailure()
    {
        OutboxTestContext context = new();
        Assert.True(context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(1, 2))),
            new IdempotencyKey("key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 1 })).IsSuccess);

        Result<InboxConsumeResult> result = context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(3, 4))),
            new IdempotencyKey("key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 2 }));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(OutboxErrorReasons.InboxIdempotencyKeyReused, result.Error.Message);
        Assert.Equal(1, context.Store.InboxSequenceHighWater);
    }

    [Fact]
    public void Consume_DifferentConsumersSameMessageAndKey_AreIndependent()
    {
        OutboxTestContext context = new();
        InboxMessageKey message = InboxMessageKey.FromEvent(new EventId(new StableId(1, 2)));
        IdempotencyKey key = new("shared-key");

        Result<InboxConsumeResult> first = context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-a"),
            message,
            key,
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 1 }));
        Result<InboxConsumeResult> second = context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-b"),
            message,
            key,
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 2 }));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(1, first.Value.Record.Sequence);
        Assert.Equal(2, second.Value.Record.Sequence);
        Assert.Equal(2, context.Store.InboxSequenceHighWater);
    }

    [Fact]
    public void Consume_PayloadArrayMutatedAfterConsume_DoesNotChangeStoredResult()
    {
        OutboxTestContext context = new();
        byte[] payload = [5, 6, 7];
        InboxConsumeRequest request = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(1, 2))),
            new IdempotencyKey("key-1"),
            new SchemaId("gsr.test.result"),
            1,
            payload);
        InboxRecord record = context.Store.Consume(request).Value.Record;

        payload[0] = 99;

        Assert.Equal(new byte[] { 5, 6, 7 }, record.ResultPayload.ToArray());
        Result<InboxRecord> stored = context.Store.GetConsumption(
            request.Consumer,
            request.Message,
            request.IdempotencyKey);
        Assert.Equal(new byte[] { 5, 6, 7 }, stored.Value.ResultPayload.ToArray());
    }

    [Fact]
    public void ExportSnapshot_ThenRestore_PreservesOutboxAndInboxStateAndContinuesSequences()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(3, 5, 100), tick: 0);
        OutboxEnqueueRequest acked = CreateRequest(1, "key-1", new byte[] { 1 });
        OutboxEnqueueRequest pending = CreateRequest(2, "key-2", new byte[] { 2 });
        OutboxEnqueueRequest failed = CreateRequest(3, "key-3", new byte[] { 3 });
        Assert.True(context.Store.Enqueue(acked).IsSuccess);
        Assert.True(context.Store.Enqueue(pending).IsSuccess);
        Assert.True(context.Store.Enqueue(failed).IsSuccess);
        Assert.True(context.Store.FetchDeliverable(2).IsSuccess);
        Assert.True(context.Store.Acknowledge(
            acked.OutboxId,
            acked.IdempotencyKey,
            new ExternalReceiptId("receipt-1")).IsSuccess);
        Assert.True(context.Store.MarkDeliveryFailed(
            pending.OutboxId,
            pending.IdempotencyKey,
            new GsrError(ErrorCode.IoFailure, "transient")).IsSuccess);
        InboxConsumeRequest consume = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(9, 9))),
            new IdempotencyKey("consume-key"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 4, 5 });
        Assert.True(context.Store.Consume(consume).IsSuccess);
        OutboxStoreSnapshot snapshot = context.Store.ExportSnapshot().Value;

        TradeTickSource restoredTick = new() { CurrentTick = context.Tick.CurrentTick };
        Result<OutboxStore> restoredResult = OutboxStore.Restore(snapshot, restoredTick);

        Assert.True(restoredResult.IsSuccess);
        OutboxStore restored = restoredResult.Value;
        SagaTestData.AssertOutboxStoreEquivalent(snapshot, restored.ExportSnapshot().Value);
        context.Tick.CurrentTick = 5;
        restoredTick.CurrentTick = 5;
        IReadOnlyList<OutboxEntry> resent = restored.FetchDeliverable(5).Value;
        Assert.Equal([2L, 3L], resent.Select(entry => entry.Sequence).ToArray());
        Result<InboxConsumeResult> duplicate = restored.Consume(consume);
        Assert.True(duplicate.IsSuccess);
        Assert.True(duplicate.Value.IsDuplicate);
        Assert.Equal(1, duplicate.Value.Record.Sequence);
        InboxConsumeRequest newConsume = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(10, 10))),
            new IdempotencyKey("consume-key-2"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 6 });
        Assert.True(restored.Consume(newConsume).IsSuccess);
        Assert.Equal(2, restored.InboxSequenceHighWater);
        OutboxEnqueueRequest nextOutbox = CreateRequest(4, "key-4", new byte[] { 4 });
        OutboxEntry enqueuedNext = restored.Enqueue(nextOutbox).Value;
        Assert.Equal(4, enqueuedNext.Sequence);
        Assert.Equal(4, restored.OutboxSequenceHighWater);
    }

    [Fact]
    public void Restore_SequenceGapSnapshot_ReturnsValidationFailure()
    {
        OutboxTestContext context = new();
        Assert.True(context.Store.Enqueue(CreateRequest(1, "key-1", new byte[] { 1 })).IsSuccess);
        Assert.True(context.Store.Enqueue(CreateRequest(2, "key-2", new byte[] { 2 })).IsSuccess);
        OutboxStoreSnapshot snapshot = context.Store.ExportSnapshot().Value;
        OutboxStoreSnapshot corrupted = snapshot with
        {
            OutboxEntries = [snapshot.OutboxEntries[0]],
        };

        Result<OutboxStore> restored = OutboxStore.Restore(corrupted, context.Tick);

        Assert.False(restored.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, restored.Error.Code);
    }

    [Fact]
    public void Restore_DuplicateInboxMessageSnapshot_ReturnsValidationFailure()
    {
        OutboxTestContext context = new();
        Assert.True(context.Store.Consume(new InboxConsumeRequest(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(1, 2))),
            new IdempotencyKey("key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 1 })).IsSuccess);
        OutboxStoreSnapshot snapshot = context.Store.ExportSnapshot().Value;
        InboxRecord first = snapshot.InboxRecords[0];
        InboxRecord duplicate = first with { Sequence = 2, IdempotencyKey = new IdempotencyKey("key-2") };
        OutboxStoreSnapshot corrupted = snapshot with
        {
            InboxSequenceHighWater = 2,
            InboxRecords = [first, duplicate],
        };

        Result<OutboxStore> restored = OutboxStore.Restore(corrupted, context.Tick);

        Assert.False(restored.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, restored.Error.Code);
    }

    [Fact]
    public async Task Enqueue_ConcurrentSameRequest_CreatesSingleEntryAndSequence()
    {
        OutboxTestContext context = new();
        OutboxEnqueueRequest request = CreateRequest(1, "key-1", new byte[] { 1 });
        using ManualResetEventSlim start = new(false);
        Task<Result<OutboxEntry>>[] tasks = new Task<Result<OutboxEntry>>[8];
        for (int index = 0; index < tasks.Length; index++)
        {
            tasks[index] = Task.Run(() =>
            {
                start.Wait();
                return context.Store.Enqueue(request);
            });
        }

        start.Set();
        Result<OutboxEntry>[] results = await Task.WhenAll(tasks);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.All(results, result => Assert.Equal(1, result.Value.Sequence));
        Assert.Equal(1, context.Store.OutboxSequenceHighWater);
        Assert.Single(context.Store.Enumerate().Value);
    }

    [Fact]
    public async Task Consume_ConcurrentSameMessage_ProducesSingleRecord()
    {
        OutboxTestContext context = new();
        InboxConsumeRequest request = new(
            new ConsumerKey("consumer-a"),
            InboxMessageKey.FromEvent(new EventId(new StableId(1, 2))),
            new IdempotencyKey("key-1"),
            new SchemaId("gsr.test.result"),
            1,
            new byte[] { 1 });
        using ManualResetEventSlim start = new(false);
        Task<Result<InboxConsumeResult>>[] tasks = new Task<Result<InboxConsumeResult>>[8];
        for (int index = 0; index < tasks.Length; index++)
        {
            tasks[index] = Task.Run(() =>
            {
                start.Wait();
                return context.Store.Consume(request);
            });
        }

        start.Set();
        Result<InboxConsumeResult>[] results = await Task.WhenAll(tasks);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.All(results, result => Assert.Equal(1, result.Value.Record.Sequence));
        Assert.Equal(1, results.Count(result => !result.Value.IsDuplicate));
        Assert.Equal(1, context.Store.InboxSequenceHighWater);
    }

    [Fact]
    public async Task FetchDeliverable_ConcurrentCalls_DoNotReturnEntryTwiceBeforeRetryDue()
    {
        OutboxTestContext context = new(new OutboxRetryPolicy(3, 5, 100), tick: 0);
        Assert.True(context.Store.Enqueue(CreateRequest(1, "key-1", new byte[] { 1 })).IsSuccess);
        using ManualResetEventSlim start = new(false);
        Task<Result<IReadOnlyList<OutboxEntry>>> first = Task.Run(() =>
        {
            start.Wait();
            return context.Store.FetchDeliverable(1);
        });
        Task<Result<IReadOnlyList<OutboxEntry>>> second = Task.Run(() =>
        {
            start.Wait();
            return context.Store.FetchDeliverable(1);
        });

        start.Set();
        Result<IReadOnlyList<OutboxEntry>>[] results = await Task.WhenAll(first, second);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(1, results.Sum(result => result.Value.Count));
        Assert.Equal(1, context.Store.Get(new OutboxId(new StableId(0xAB, 1))).Value.Attempts);
    }

    private static OutboxEnqueueRequest CreateRequest(ulong id, string key, byte[] payload)
    {
        return new OutboxEnqueueRequest(
            new OutboxId(new StableId(0xAB, id)),
            new WorkflowId(new StableId(0xAC, 1)),
            new WorkflowStepId("gsr.test.step"),
            new IdempotencyKey(key),
            new EventTypeId("gsr.test.event"),
            new SchemaId("gsr.test.payload"),
            1,
            new OutboxOwner("gsr.test"),
            new OutboxTarget("gsr.test.target"),
            payload);
    }
}
