using System.Collections.ObjectModel;
using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;

namespace Gsr.Domains.Economy.Contracts
{
    /// <summary>Stable identifier of one outbox record derived deterministically from workflow, step, and phase.</summary>
    public readonly record struct OutboxId(StableId Value) : IComparable<OutboxId>
    {
        public bool IsEmpty => Value.IsEmpty;

        public int CompareTo(OutboxId other) => Value.CompareTo(other.Value);
    }

    /// <summary>Stable owner module identifier recorded on an outbox record.</summary>
    public readonly record struct OutboxOwner(string Value) : IComparable<OutboxOwner>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(OutboxOwner other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Stable target channel identifier recorded on an outbox record.</summary>
    public readonly record struct OutboxTarget(string Value) : IComparable<OutboxTarget>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(OutboxTarget other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Delivery lifecycle state of an outbox record.</summary>
    public enum OutboxStatus : byte
    {
        Pending = 1,
        Dispatched = 2,
        Acked = 3,
        Failed = 4,
        Expired = 5,
    }

    /// <summary>
    /// Deterministic retry and expiry policy for an <see cref="Outbox.OutboxStore"/>. Ticks are logical and always
    /// supplied by the injected tick source, never by wall-clock time.
    /// </summary>
    public sealed record OutboxRetryPolicy(int MaxAttempts, long RetryDelayTicks, long ExpirationTicks)
    {
        public static OutboxRetryPolicy Default { get; } = new(3, 5, 100);
    }

    /// <summary>
    /// Immutable outbox record exported to callers and snapshots. <see cref="Payload"/> is a defensive copy of the
    /// schema-versioned opaque bytes.
    /// </summary>
    public sealed record OutboxEntry(
        OutboxId OutboxId,
        WorkflowId WorkflowId,
        WorkflowStepId StepId,
        IdempotencyKey IdempotencyKey,
        EventTypeId EventType,
        SchemaId Schema,
        int SchemaVersion,
        OutboxOwner Owner,
        OutboxTarget Target,
        ReadOnlyMemory<byte> Payload,
        OutboxStatus Status,
        long Sequence,
        int Attempts,
        long CreatedTick,
        long NextAttemptTick,
        long ExpiresAtTick,
        long? LastAttemptTick,
        long? AckedTick,
        ExternalReceiptId? ReceiptId,
        GsrError? LastError);

    /// <summary>Request to enqueue one immutable outbox record. Duplicate requests are idempotent by id and key.</summary>
    public sealed record OutboxEnqueueRequest(
        OutboxId OutboxId,
        WorkflowId WorkflowId,
        WorkflowStepId StepId,
        IdempotencyKey IdempotencyKey,
        EventTypeId EventType,
        SchemaId Schema,
        int SchemaVersion,
        OutboxOwner Owner,
        OutboxTarget Target,
        ReadOnlyMemory<byte> Payload);

    /// <summary>Stable inbox consumer identifier scoped per application component.</summary>
    public readonly record struct ConsumerKey(string Value) : IComparable<ConsumerKey>
    {
        public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

        public int CompareTo(ConsumerKey other) => string.CompareOrdinal(Value, other.Value);
    }

    /// <summary>Kind of externally delivered message deduplicated by the inbox.</summary>
    public enum InboxMessageKind : byte
    {
        Event = 1,
        Command = 2,
    }

    /// <summary>Typed message identity for inbox deduplication: an event id or a command id.</summary>
    public readonly record struct InboxMessageKey(InboxMessageKind Kind, StableId Id)
    {
        public static InboxMessageKey FromEvent(EventId id) => new(InboxMessageKind.Event, id.Value);

        public static InboxMessageKey FromCommand(CommandId id) => new(InboxMessageKind.Command, id.Value);
    }

    /// <summary>Consumer-scoped inbox deduplication identity combining message identity and idempotency key.</summary>
    public readonly record struct InboxDedupeKey(
        ConsumerKey Consumer,
        InboxMessageKey Message,
        IdempotencyKey IdempotencyKey);

    /// <summary>Persisted inbox consumption record. Duplicate consumption returns this original record.</summary>
    public sealed record InboxRecord(
        long Sequence,
        ConsumerKey Consumer,
        InboxMessageKey Message,
        IdempotencyKey IdempotencyKey,
        SchemaId ResultSchema,
        int ResultSchemaVersion,
        ReadOnlyMemory<byte> ResultPayload,
        long ConsumedTick);

    /// <summary>Request to atomically record an idempotent inbox consumption result.</summary>
    public sealed record InboxConsumeRequest(
        ConsumerKey Consumer,
        InboxMessageKey Message,
        IdempotencyKey IdempotencyKey,
        SchemaId ResultSchema,
        int ResultSchemaVersion,
        ReadOnlyMemory<byte> ResultPayload);

    /// <summary>Outcome of one inbox consumption attempt.</summary>
    public sealed record InboxConsumeResult(bool IsDuplicate, InboxRecord Record);

    /// <summary>Stable diagnostic reasons used by outbox/inbox operations.</summary>
    public static class OutboxErrorReasons
    {
        public const string Expired = "OutboxExpired";
        public const string MaxAttemptsExceeded = "OutboxMaxAttemptsExceeded";
        public const string DuplicateOutboxId = "DuplicateOutboxId";
        public const string DuplicateIdempotencyKey = "DuplicateOutboxIdempotencyKey";
        public const string IdempotencyKeyMismatch = "OutboxIdempotencyKeyMismatch";
        public const string AlreadyExpired = "OutboxAlreadyExpired";
        public const string AlreadyAcknowledged = "OutboxAlreadyAcknowledged";
        public const string AcknowledgedWithDifferentReceipt = "OutboxAcknowledgedWithDifferentReceipt";
        public const string MessageAlreadyConsumed = "InboxMessageAlreadyConsumed";
        public const string InboxIdempotencyKeyReused = "InboxIdempotencyKeyReused";
    }

    /// <summary>Stable schema identifiers and versions for persisted outbox and inbox DTOs.</summary>
    public static class OutboxPersistenceSchemas
    {
        public static SchemaId OutboxStoreSnapshot { get; } = new("gsr.economy.outbox-store-snapshot");
        public const int OutboxStoreSnapshotVersion = 1;

        public static SchemaId OutboxRecord { get; } = new("gsr.economy.outbox-record");
        public const int OutboxRecordVersion = 1;

        public static SchemaId InboxRecord { get; } = new("gsr.economy.inbox-record");
        public const int InboxRecordVersion = 1;
    }

    /// <summary>Explicit export/restore DTO for outbox entries, inbox dedupe records, and sequence high-water marks.</summary>
    public sealed record OutboxStoreSnapshot(
        OutboxRetryPolicy Policy,
        long OutboxSequenceHighWater,
        IReadOnlyList<OutboxEntry> OutboxEntries,
        long InboxSequenceHighWater,
        IReadOnlyList<InboxRecord> InboxRecords);

    internal static class SagaContractValidation
    {
        internal static Result<Unit> ValidateText(string? value, int maxLength, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return InvalidArgument($"'{name}' is empty.");
            }

            if (value.Length > maxLength ||
                !string.Equals(value, value.Trim(), StringComparison.Ordinal) ||
                ContainsControlCharacter(value))
            {
                return InvalidArgument($"'{name}' is invalid.");
            }

            if (!InventoryContractValidation.TryEncodeUtf8(value, out _))
            {
                return InvalidArgument($"'{name}' cannot be encoded as UTF-8.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateIdempotencyKey(IdempotencyKey key, string name)
        {
            return InventoryContractValidation.ValidateIdempotencyKey(key, name);
        }

        internal static Result<Unit> ValidateObjectRef(ObjectRef value, string name)
        {
            return InventoryContractValidation.ValidateObjectRef(value, name);
        }

        internal static Result<Unit> ValidateToken(ReservationToken token, string name)
        {
            return InventoryContractValidation.ValidateToken(token, name);
        }

        internal static Result<Unit> ValidateOutboxId(OutboxId id, string name)
        {
            return id.IsEmpty
                ? InvalidArgument($"OutboxId '{name}' is empty.")
                : Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateWorkflowId(WorkflowId id, string name)
        {
            return id.IsEmpty
                ? InvalidArgument($"WorkflowId '{name}' is empty.")
                : Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateStepId(WorkflowStepId id, string name)
        {
            return ValidateText(id.Value, 128, name);
        }

        internal static Result<Unit> ValidateSchema(SchemaId schema, int version, string name)
        {
            if (string.IsNullOrWhiteSpace(schema.Value))
            {
                return InvalidArgument($"SchemaId '{name}' is empty.");
            }

            Result<Unit> schemaValidation = ValidateText(schema.Value, 256, name);
            if (!schemaValidation.IsSuccess)
            {
                return schemaValidation;
            }

            return version <= 0
                ? InvalidArgument($"SchemaVersion '{name}' must be positive.")
                : Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateConsumer(ConsumerKey consumer, string name)
        {
            return ValidateText(consumer.Value, 128, name);
        }

        internal static Result<Unit> ValidateMessageKey(InboxMessageKey message, string name)
        {
            if (message.Kind is not (InboxMessageKind.Event or InboxMessageKind.Command))
            {
                return InvalidArgument($"InboxMessageKey '{name}' has an undefined kind.");
            }

            return message.Id.IsEmpty
                ? InvalidArgument($"InboxMessageKey '{name}' has an empty identifier.")
                : Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateInboxDedupeKey(InboxDedupeKey key, string name)
        {
            Result<Unit> consumerValidation = ValidateConsumer(key.Consumer, name + ".Consumer");
            if (!consumerValidation.IsSuccess)
            {
                return consumerValidation;
            }

            Result<Unit> messageValidation = ValidateMessageKey(key.Message, name + ".Message");
            if (!messageValidation.IsSuccess)
            {
                return messageValidation;
            }

            return ValidateIdempotencyKey(key.IdempotencyKey, name + ".IdempotencyKey");
        }

        internal static Result<Unit> ValidateReceiptId(ExternalReceiptId id, string name)
        {
            return ValidateText(id.Value, 128, name);
        }

        internal static Result<Unit> ValidateError(GsrError? error, string name)
        {
            if (error is GsrError value && (value.Code == ErrorCode.None || string.IsNullOrWhiteSpace(value.Message)))
            {
                return InvalidArgument($"'{name}' is not a valid error value.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static bool ContainsControlCharacter(string value)
        {
            foreach (char character in value)
            {
                if (char.IsControl(character))
                {
                    return true;
                }
            }

            return false;
        }

        internal static Result<Unit> InvalidArgument(string message)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, message));
        }

        internal static Result<Unit> ValidationFailed(string message)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
        }
    }
}

namespace Gsr.Domains.Economy.Outbox
{
    /// <summary>
    /// Thread-safe, single-writer outbox and inbox dedupe store. All ticks come from the injected logical tick source;
    /// payloads are copied on ingress and egress. Delivery is at-least-once: unacknowledged entries are returned again
    /// with the same <see cref="OutboxId"/> and idempotency key until acknowledged, expired, or attempts are exhausted.
    /// </summary>
    public sealed class OutboxStore
    {
        private readonly object _gate = new();
        private readonly ILogicalTickSource _tickSource;
        private readonly OutboxRetryPolicy _policy;
        private readonly SortedDictionary<long, StoredOutbox> _outboxBySequence = new();
        private readonly Dictionary<OutboxId, long> _outboxSequenceById = new();
        private readonly Dictionary<IdempotencyKey, long> _outboxSequenceByKey = new();
        private readonly SortedDictionary<long, StoredInbox> _inboxBySequence = new();
        private readonly Dictionary<InboxMessageLookup, long> _inboxSequenceByMessage = new();
        private readonly Dictionary<InboxKeyLookup, long> _inboxSequenceByKey = new();
        private long _outboxHighWater;
        private long _inboxHighWater;

        /// <summary>Creates an empty store using the supplied tick source and retry policy.</summary>
        public OutboxStore(ILogicalTickSource tickSource, OutboxRetryPolicy? policy = null)
            : this(tickSource, ValidateConstructorPolicy(policy ?? OutboxRetryPolicy.Default), 0, 0)
        {
        }

        private OutboxStore(
            ILogicalTickSource tickSource,
            OutboxRetryPolicy policy,
            long outboxHighWater,
            long inboxHighWater)
        {
            ArgumentNullException.ThrowIfNull(tickSource);
            ArgumentNullException.ThrowIfNull(policy);
            _tickSource = tickSource;
            _policy = policy;
            _outboxHighWater = outboxHighWater;
            _inboxHighWater = inboxHighWater;
        }

        /// <summary>Retry and expiry policy governing delivery attempts.</summary>
        public OutboxRetryPolicy Policy => _policy;

        /// <summary>Last assigned outbox sequence number (zero when empty).</summary>
        public long OutboxSequenceHighWater
        {
            get
            {
                lock (_gate)
                {
                    return _outboxHighWater;
                }
            }
        }

        /// <summary>Last assigned inbox sequence number (zero when empty).</summary>
        public long InboxSequenceHighWater
        {
            get
            {
                lock (_gate)
                {
                    return _inboxHighWater;
                }
            }
        }

        /// <summary>
        /// Enqueues an outbox record. A repeated request with the same outbox id, idempotency key, and immutable
        /// content returns the original record without allocating a new sequence.
        /// </summary>
        public Result<OutboxEntry> Enqueue(OutboxEnqueueRequest? request)
        {
            if (request is null)
            {
                return Failure<OutboxEntry>(InvalidArgument("Outbox enqueue request is null."));
            }

            Result<Unit> validation = ValidateEnqueueRequest(request);
            if (!validation.IsSuccess)
            {
                return Failure<OutboxEntry>(validation.Error);
            }

            long tick = _tickSource.CurrentTick;
            if (tick < 0)
            {
                return Failure<OutboxEntry>(InvalidArgument("Outbox logical tick cannot be negative."));
            }

            byte[] payloadCopy = request.Payload.ToArray();
            lock (_gate)
            {
                if (_outboxSequenceById.TryGetValue(request.OutboxId, out long existingSequence))
                {
                    StoredOutbox existing = _outboxBySequence[existingSequence];
                    if (MatchesEnqueueContent(existing, request, payloadCopy))
                    {
                        return Result<OutboxEntry>.Success(ToDto(existing));
                    }

                    return Failure<OutboxEntry>(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        OutboxErrorReasons.DuplicateOutboxId,
                        "Outbox id already exists with different content."));
                }

                if (_outboxSequenceByKey.TryGetValue(request.IdempotencyKey, out long keySequence))
                {
                    StoredOutbox existing = _outboxBySequence[keySequence];
                    if (existing.OutboxId == request.OutboxId &&
                        MatchesEnqueueContent(existing, request, payloadCopy))
                    {
                        return Result<OutboxEntry>.Success(ToDto(existing));
                    }

                    return Failure<OutboxEntry>(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        OutboxErrorReasons.DuplicateIdempotencyKey,
                        "Outbox idempotency key is already used by another record."));
                }

                if (_outboxHighWater == long.MaxValue)
                {
                    return Failure<OutboxEntry>(ValidationFailed("Outbox sequence overflow."));
                }

                long sequence = _outboxHighWater + 1;
                StoredOutbox stored = new(
                    request.OutboxId,
                    request.WorkflowId,
                    request.StepId,
                    request.IdempotencyKey,
                    request.EventType,
                    request.Schema,
                    request.SchemaVersion,
                    request.Owner,
                    request.Target,
                    payloadCopy,
                    OutboxStatus.Pending,
                    sequence,
                    0,
                    tick,
                    tick,
                    SaturatingAdd(tick, _policy.ExpirationTicks),
                    null,
                    null,
                    null,
                    null);
                _outboxBySequence.Add(sequence, stored);
                _outboxSequenceById.Add(stored.OutboxId, sequence);
                _outboxSequenceByKey.Add(stored.IdempotencyKey, sequence);
                _outboxHighWater = sequence;
                return Result<OutboxEntry>.Success(ToDto(stored));
            }
        }

        /// <summary>
        /// Selects due unacknowledged outbox records in ascending sequence order, marks them dispatched, and increments
        /// each attempt count. Expired records and records that exhausted attempts are transitioned deterministically
        /// and are never returned again.
        /// </summary>
        public Result<IReadOnlyList<OutboxEntry>> FetchDeliverable(int maxCount)
        {
            if (maxCount <= 0)
            {
                return Failure<IReadOnlyList<OutboxEntry>>(InvalidArgument("Fetch max count must be positive."));
            }

            long tick = _tickSource.CurrentTick;
            if (tick < 0)
            {
                return Failure<IReadOnlyList<OutboxEntry>>(InvalidArgument("Outbox logical tick cannot be negative."));
            }

            lock (_gate)
            {
                List<StoredOutbox> selected = [];
                long[] sequences = [.. _outboxBySequence.Keys];
                foreach (long sequence in sequences)
                {
                    StoredOutbox stored = _outboxBySequence[sequence];
                    if (stored.Status is OutboxStatus.Acked or OutboxStatus.Expired)
                    {
                        continue;
                    }

                    if (tick >= stored.ExpiresAtTick)
                    {
                        _outboxBySequence[sequence] = stored with
                        {
                            Status = OutboxStatus.Expired,
                            LastError = new GsrError(ErrorCode.DomainRejected, OutboxErrorReasons.Expired),
                            NextAttemptTick = stored.ExpiresAtTick,
                        };
                        continue;
                    }

                    GsrError maxAttemptsError = new(ErrorCode.DomainRejected, OutboxErrorReasons.MaxAttemptsExceeded);
                    if (stored.Attempts >= _policy.MaxAttempts)
                    {
                        if (stored.Status != OutboxStatus.Failed || !Equals(stored.LastError, maxAttemptsError))
                        {
                            _outboxBySequence[sequence] = stored with
                            {
                                Status = OutboxStatus.Failed,
                                LastError = maxAttemptsError,
                                NextAttemptTick = long.MaxValue,
                            };
                        }

                        continue;
                    }

                    if (stored.NextAttemptTick > tick)
                    {
                        continue;
                    }

                    if (selected.Count >= maxCount)
                    {
                        continue;
                    }

                    StoredOutbox dispatched = stored with
                    {
                        Status = OutboxStatus.Dispatched,
                        Attempts = stored.Attempts + 1,
                        LastAttemptTick = tick,
                        NextAttemptTick = SaturatingAdd(tick, _policy.RetryDelayTicks),
                        LastError = null,
                    };
                    _outboxBySequence[sequence] = dispatched;
                    selected.Add(dispatched);
                }

                List<OutboxEntry> result = new(selected.Count);
                foreach (StoredOutbox stored in selected)
                {
                    result.Add(ToDto(stored));
                }

                return Result<IReadOnlyList<OutboxEntry>>.Success(new ReadOnlyCollection<OutboxEntry>(result));
            }
        }

        /// <summary>Records a failed delivery attempt. Repeated identical failures are idempotent.</summary>
        public Result<OutboxEntry> MarkDeliveryFailed(OutboxId outboxId, IdempotencyKey key, GsrError error)
        {
            Result<Unit> idValidation = SagaContractValidation.ValidateOutboxId(outboxId, nameof(outboxId));
            if (!idValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(idValidation.Error);
            }

            Result<Unit> keyValidation = SagaContractValidation.ValidateIdempotencyKey(key, nameof(key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(keyValidation.Error);
            }

            Result<Unit> errorValidation = ValidateRequiredError(error);
            if (!errorValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(errorValidation.Error);
            }

            long tick = _tickSource.CurrentTick;
            if (tick < 0)
            {
                return Failure<OutboxEntry>(InvalidArgument("Outbox logical tick cannot be negative."));
            }

            lock (_gate)
            {
                if (!_outboxSequenceById.TryGetValue(outboxId, out long sequence))
                {
                    return Failure<OutboxEntry>(new GsrError(ErrorCode.NotFound, "Outbox record was not found."));
                }

                StoredOutbox stored = _outboxBySequence[sequence];
                if (stored.IdempotencyKey != key)
                {
                    return Failure<OutboxEntry>(IdempotencyKeyMismatch());
                }

                if (stored.Status == OutboxStatus.Acked)
                {
                    return Failure<OutboxEntry>(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        OutboxErrorReasons.AlreadyAcknowledged));
                }

                if (stored.Status == OutboxStatus.Expired)
                {
                    return Failure<OutboxEntry>(new GsrError(
                        ErrorCode.InvalidState,
                        OutboxErrorReasons.AlreadyExpired));
                }

                if (stored.Status == OutboxStatus.Failed && Equals(stored.LastError, error))
                {
                    return Result<OutboxEntry>.Success(ToDto(stored));
                }

                StoredOutbox failed = stored with
                {
                    Status = OutboxStatus.Failed,
                    LastError = error,
                    NextAttemptTick = SaturatingAdd(tick, _policy.RetryDelayTicks),
                };
                _outboxBySequence[sequence] = failed;
                return Result<OutboxEntry>.Success(ToDto(failed));
            }
        }

        /// <summary>Acknowledges an outbox record by id and idempotency key. Duplicate acks return the original ack.</summary>
        public Result<OutboxEntry> Acknowledge(OutboxId outboxId, IdempotencyKey key, ExternalReceiptId? receiptId)
        {
            Result<Unit> idValidation = SagaContractValidation.ValidateOutboxId(outboxId, nameof(outboxId));
            if (!idValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(idValidation.Error);
            }

            Result<Unit> keyValidation = SagaContractValidation.ValidateIdempotencyKey(key, nameof(key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(keyValidation.Error);
            }

            long tick = _tickSource.CurrentTick;
            if (tick < 0)
            {
                return Failure<OutboxEntry>(InvalidArgument("Outbox logical tick cannot be negative."));
            }

            lock (_gate)
            {
                return AcknowledgeLocked(outboxId, key, receiptId, tick);
            }
        }

        /// <summary>Acknowledges an outbox record by idempotency key. Duplicate acks return the original ack.</summary>
        public Result<OutboxEntry> AcknowledgeByKey(IdempotencyKey key, ExternalReceiptId? receiptId)
        {
            Result<Unit> keyValidation = SagaContractValidation.ValidateIdempotencyKey(key, nameof(key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(keyValidation.Error);
            }

            long tick = _tickSource.CurrentTick;
            if (tick < 0)
            {
                return Failure<OutboxEntry>(InvalidArgument("Outbox logical tick cannot be negative."));
            }

            lock (_gate)
            {
                if (!_outboxSequenceByKey.TryGetValue(key, out long sequence))
                {
                    return Failure<OutboxEntry>(new GsrError(ErrorCode.NotFound, "Outbox idempotency key was not found."));
                }

                StoredOutbox stored = _outboxBySequence[sequence];
                return AcknowledgeLocked(stored.OutboxId, key, receiptId, tick);
            }
        }

        /// <summary>Reads one immutable outbox entry by id.</summary>
        public Result<OutboxEntry> Get(OutboxId outboxId)
        {
            Result<Unit> idValidation = SagaContractValidation.ValidateOutboxId(outboxId, nameof(outboxId));
            if (!idValidation.IsSuccess)
            {
                return Failure<OutboxEntry>(idValidation.Error);
            }

            lock (_gate)
            {
                if (!_outboxSequenceById.TryGetValue(outboxId, out long sequence))
                {
                    return Failure<OutboxEntry>(new GsrError(ErrorCode.NotFound, "Outbox record was not found."));
                }

                return Result<OutboxEntry>.Success(ToDto(_outboxBySequence[sequence]));
            }
        }

        /// <summary>Enumerates all outbox entries in ascending sequence order.</summary>
        public Result<IReadOnlyList<OutboxEntry>> Enumerate()
        {
            lock (_gate)
            {
                List<OutboxEntry> entries = new(_outboxBySequence.Count);
                foreach (StoredOutbox stored in _outboxBySequence.Values)
                {
                    entries.Add(ToDto(stored));
                }

                return Result<IReadOnlyList<OutboxEntry>>.Success(new ReadOnlyCollection<OutboxEntry>(entries));
            }
        }

        /// <summary>Atomically records the result of consuming a message. Duplicate consumption returns the original.</summary>
        public Result<InboxConsumeResult> Consume(InboxConsumeRequest? request)
        {
            if (request is null)
            {
                return Failure<InboxConsumeResult>(InvalidArgument("Inbox consume request is null."));
            }

            Result<Unit> validation = ValidateConsumeRequest(request);
            if (!validation.IsSuccess)
            {
                return Failure<InboxConsumeResult>(validation.Error);
            }

            long tick = _tickSource.CurrentTick;
            if (tick < 0)
            {
                return Failure<InboxConsumeResult>(InvalidArgument("Inbox logical tick cannot be negative."));
            }

            byte[] payloadCopy = request.ResultPayload.ToArray();
            lock (_gate)
            {
                InboxMessageLookup messageLookup = new(request.Consumer, request.Message.Kind, request.Message.Id);
                InboxKeyLookup keyLookup = new(request.Consumer, request.IdempotencyKey);
                if (_inboxSequenceByMessage.TryGetValue(messageLookup, out long messageSequence))
                {
                    StoredInbox existing = _inboxBySequence[messageSequence];
                    if (existing.IdempotencyKey == request.IdempotencyKey)
                    {
                        return Result<InboxConsumeResult>.Success(new InboxConsumeResult(true, ToDto(existing)));
                    }

                    return Failure<InboxConsumeResult>(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        OutboxErrorReasons.MessageAlreadyConsumed,
                        "Inbox message was already consumed with a different idempotency key."));
                }

                if (_inboxSequenceByKey.TryGetValue(keyLookup, out long keySequence))
                {
                    StoredInbox existing = _inboxBySequence[keySequence];
                    return Failure<InboxConsumeResult>(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        OutboxErrorReasons.InboxIdempotencyKeyReused,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Inbox idempotency key was already used for sequence {existing.Sequence}.")));
                }

                if (_inboxHighWater == long.MaxValue)
                {
                    return Failure<InboxConsumeResult>(ValidationFailed("Inbox sequence overflow."));
                }

                long sequence = _inboxHighWater + 1;
                StoredInbox stored = new(
                    sequence,
                    request.Consumer,
                    request.Message,
                    request.IdempotencyKey,
                    request.ResultSchema,
                    request.ResultSchemaVersion,
                    payloadCopy,
                    tick);
                _inboxBySequence.Add(sequence, stored);
                _inboxSequenceByMessage.Add(messageLookup, sequence);
                _inboxSequenceByKey.Add(keyLookup, sequence);
                _inboxHighWater = sequence;
                return Result<InboxConsumeResult>.Success(new InboxConsumeResult(false, ToDto(stored)));
            }
        }

        /// <summary>Reads an existing inbox dedupe record by consumer, message, and idempotency key.</summary>
        public Result<InboxRecord> GetConsumption(ConsumerKey consumer, InboxMessageKey message, IdempotencyKey key)
        {
            Result<Unit> keyValidation = SagaContractValidation.ValidateInboxDedupeKey(
                new InboxDedupeKey(consumer, message, key),
                nameof(consumer));
            if (!keyValidation.IsSuccess)
            {
                return Failure<InboxRecord>(keyValidation.Error);
            }

            lock (_gate)
            {
                InboxMessageLookup messageLookup = new(consumer, message.Kind, message.Id);
                if (_inboxSequenceByMessage.TryGetValue(messageLookup, out long sequence))
                {
                    StoredInbox stored = _inboxBySequence[sequence];
                    if (stored.IdempotencyKey == key)
                    {
                        return Result<InboxRecord>.Success(ToDto(stored));
                    }
                }

                return Failure<InboxRecord>(new GsrError(ErrorCode.NotFound, "Inbox consumption record was not found."));
            }
        }

        /// <summary>Exports an immutable snapshot containing outbox entries, inbox records, and high-water marks.</summary>
        public Result<OutboxStoreSnapshot> ExportSnapshot()
        {
            lock (_gate)
            {
                List<OutboxEntry> outboxEntries = new(_outboxBySequence.Count);
                foreach (StoredOutbox stored in _outboxBySequence.Values)
                {
                    outboxEntries.Add(ToDto(stored));
                }

                List<InboxRecord> inboxRecords = new(_inboxBySequence.Count);
                foreach (StoredInbox stored in _inboxBySequence.Values)
                {
                    inboxRecords.Add(ToDto(stored));
                }

                OutboxStoreSnapshot snapshot = new(
                    _policy,
                    _outboxHighWater,
                    new ReadOnlyCollection<OutboxEntry>(outboxEntries),
                    _inboxHighWater,
                    new ReadOnlyCollection<InboxRecord>(inboxRecords));
                return Result<OutboxStoreSnapshot>.Success(snapshot);
            }
        }

        /// <summary>
        /// Restores a store from a persisted snapshot after validating sequence contiguity, uniqueness, and field
        /// invariants. Invalid snapshots fail explicitly and never produce a partially restored store.
        /// </summary>
        public static Result<OutboxStore> Restore(OutboxStoreSnapshot? snapshot, ILogicalTickSource tickSource)
        {
            if (tickSource is null)
            {
                return Failure<OutboxStore>(InvalidArgument("Outbox tick source is required."));
            }

            if (snapshot is null)
            {
                return Failure<OutboxStore>(InvalidArgument("Outbox snapshot is null."));
            }

            Result<Unit> policyValidation = ValidatePolicy(snapshot.Policy);
            if (!policyValidation.IsSuccess)
            {
                return Failure<OutboxStore>(policyValidation.Error);
            }

            if (snapshot.OutboxSequenceHighWater < 0 || snapshot.InboxSequenceHighWater < 0)
            {
                return Failure<OutboxStore>(ValidationFailed("Outbox/inbox sequence high-water cannot be negative."));
            }

            if (snapshot.OutboxEntries is null || snapshot.InboxRecords is null)
            {
                return Failure<OutboxStore>(ValidationFailed("Outbox/inbox snapshot collections are missing."));
            }

            if (snapshot.OutboxEntries.Count != snapshot.OutboxSequenceHighWater)
            {
                return Failure<OutboxStore>(ValidationFailed("Outbox sequence high-water does not match entry count."));
            }

            if (snapshot.InboxRecords.Count != snapshot.InboxSequenceHighWater)
            {
                return Failure<OutboxStore>(ValidationFailed("Inbox sequence high-water does not match record count."));
            }

            OutboxStore store = new(
                tickSource,
                snapshot.Policy,
                snapshot.OutboxSequenceHighWater,
                snapshot.InboxSequenceHighWater);
            for (int index = 0; index < snapshot.OutboxEntries.Count; index++)
            {
                OutboxEntry? entry = snapshot.OutboxEntries[index];
                Result<Unit> entryValidation = ValidateSnapshotOutboxEntry(entry, index + 1L);
                if (!entryValidation.IsSuccess)
                {
                    return Failure<OutboxStore>(entryValidation.Error);
                }

                OutboxEntry value = entry!;
                if (store._outboxSequenceById.ContainsKey(value.OutboxId) ||
                    store._outboxSequenceByKey.ContainsKey(value.IdempotencyKey))
                {
                    return Failure<OutboxStore>(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Outbox snapshot contains a duplicate id or idempotency key."));
                }

                StoredOutbox stored = new(
                    value.OutboxId,
                    value.WorkflowId,
                    value.StepId,
                    value.IdempotencyKey,
                    value.EventType,
                    value.Schema,
                    value.SchemaVersion,
                    value.Owner,
                    value.Target,
                    value.Payload.ToArray(),
                    value.Status,
                    value.Sequence,
                    value.Attempts,
                    value.CreatedTick,
                    value.NextAttemptTick,
                    value.ExpiresAtTick,
                    value.LastAttemptTick,
                    value.AckedTick,
                    value.ReceiptId,
                    value.LastError);
                long sequence = value.Sequence;
                store._outboxBySequence.Add(sequence, stored);
                store._outboxSequenceById.Add(stored.OutboxId, sequence);
                store._outboxSequenceByKey.Add(stored.IdempotencyKey, sequence);
            }

            for (int index = 0; index < snapshot.InboxRecords.Count; index++)
            {
                InboxRecord? record = snapshot.InboxRecords[index];
                Result<Unit> recordValidation = ValidateSnapshotInboxRecord(record, index + 1L);
                if (!recordValidation.IsSuccess)
                {
                    return Failure<OutboxStore>(recordValidation.Error);
                }

                InboxRecord value = record!;
                InboxMessageLookup messageLookup = new(value.Consumer, value.Message.Kind, value.Message.Id);
                InboxKeyLookup keyLookup = new(value.Consumer, value.IdempotencyKey);
                if (store._inboxSequenceByMessage.ContainsKey(messageLookup) ||
                    store._inboxSequenceByKey.ContainsKey(keyLookup))
                {
                    return Failure<OutboxStore>(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Inbox snapshot contains a duplicate consumer message or idempotency key."));
                }

                StoredInbox stored = new(
                    value.Sequence,
                    value.Consumer,
                    value.Message,
                    value.IdempotencyKey,
                    value.ResultSchema,
                    value.ResultSchemaVersion,
                    value.ResultPayload.ToArray(),
                    value.ConsumedTick);
                long sequence = value.Sequence;
                store._inboxBySequence.Add(sequence, stored);
                store._inboxSequenceByMessage.Add(messageLookup, sequence);
                store._inboxSequenceByKey.Add(keyLookup, sequence);
            }

            return Result<OutboxStore>.Success(store);
        }

        private static OutboxRetryPolicy ValidateConstructorPolicy(OutboxRetryPolicy policy)
        {
            Result<Unit> validation = ValidatePolicy(policy);
            if (!validation.IsSuccess)
            {
                throw new ArgumentException(validation.Error.Message, nameof(policy));
            }

            return policy;
        }

        private Result<OutboxEntry> AcknowledgeLocked(
            OutboxId outboxId,
            IdempotencyKey key,
            ExternalReceiptId? receiptId,
            long tick)
        {
            if (!_outboxSequenceById.TryGetValue(outboxId, out long sequence))
            {
                return Failure<OutboxEntry>(new GsrError(ErrorCode.NotFound, "Outbox record was not found."));
            }

            StoredOutbox stored = _outboxBySequence[sequence];
            if (stored.IdempotencyKey != key)
            {
                return Failure<OutboxEntry>(IdempotencyKeyMismatch());
            }

            if (stored.Status == OutboxStatus.Expired)
            {
                return Failure<OutboxEntry>(new GsrError(
                    ErrorCode.InvalidState,
                    OutboxErrorReasons.AlreadyExpired));
            }

            if (stored.Status == OutboxStatus.Acked)
            {
                if (Equals(stored.ReceiptId, receiptId) || receiptId is null || stored.ReceiptId is null)
                {
                    return Result<OutboxEntry>.Success(ToDto(stored));
                }

                return Failure<OutboxEntry>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    OutboxErrorReasons.AcknowledgedWithDifferentReceipt));
            }

            StoredOutbox acknowledged = stored with
            {
                Status = OutboxStatus.Acked,
                AckedTick = tick,
                ReceiptId = receiptId ?? stored.ReceiptId,
                LastError = null,
            };
            _outboxBySequence[sequence] = acknowledged;
            return Result<OutboxEntry>.Success(ToDto(acknowledged));
        }

        private static Result<Unit> ValidateEnqueueRequest(OutboxEnqueueRequest request)
        {
            Result<Unit> validation = SagaContractValidation.ValidateOutboxId(request.OutboxId, nameof(request.OutboxId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateWorkflowId(request.WorkflowId, nameof(request.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateStepId(request.StepId, nameof(request.StepId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateIdempotencyKey(request.IdempotencyKey, nameof(request.IdempotencyKey));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(request.EventType.Value, 256, nameof(request.EventType));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(request.Schema, request.SchemaVersion, nameof(request.Schema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(request.Owner.Value, 128, nameof(request.Owner));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(request.Target.Value, 256, nameof(request.Target));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return request.Payload.IsEmpty
                ? SagaContractValidation.InvalidArgument("Outbox payload is empty.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateConsumeRequest(InboxConsumeRequest request)
        {
            Result<Unit> validation = SagaContractValidation.ValidateInboxDedupeKey(
                new InboxDedupeKey(request.Consumer, request.Message, request.IdempotencyKey),
                nameof(request));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return SagaContractValidation.ValidateSchema(request.ResultSchema, request.ResultSchemaVersion, nameof(request.ResultSchema));
        }

        private static Result<Unit> ValidatePolicy(OutboxRetryPolicy? policy)
        {
            if (policy is null)
            {
                return SagaContractValidation.InvalidArgument("Outbox retry policy is null.");
            }

            if (policy.MaxAttempts <= 0)
            {
                return SagaContractValidation.ValidationFailed("Outbox max attempts must be positive.");
            }

            if (policy.RetryDelayTicks < 0)
            {
                return SagaContractValidation.ValidationFailed("Outbox retry delay cannot be negative.");
            }

            return policy.ExpirationTicks <= 0
                ? SagaContractValidation.ValidationFailed("Outbox expiration ticks must be positive.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSnapshotOutboxEntry(OutboxEntry? entry, long expectedSequence)
        {
            if (entry is null)
            {
                return SagaContractValidation.ValidationFailed("Outbox snapshot entry is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateOutboxId(entry.OutboxId, nameof(entry.OutboxId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateWorkflowId(entry.WorkflowId, nameof(entry.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateStepId(entry.StepId, nameof(entry.StepId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateIdempotencyKey(entry.IdempotencyKey, nameof(entry.IdempotencyKey));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(entry.EventType.Value, 256, nameof(entry.EventType));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(entry.Schema, entry.SchemaVersion, nameof(entry.Schema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(entry.Owner.Value, 128, nameof(entry.Owner));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(entry.Target.Value, 256, nameof(entry.Target));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (entry.Payload.IsEmpty)
            {
                return SagaContractValidation.ValidationFailed("Outbox snapshot payload is empty.");
            }

            if (entry.Sequence != expectedSequence)
            {
                return SagaContractValidation.ValidationFailed("Outbox snapshot sequence is not contiguous.");
            }

            if (entry.Status is not (OutboxStatus.Pending or OutboxStatus.Dispatched or OutboxStatus.Acked or OutboxStatus.Failed or OutboxStatus.Expired))
            {
                return SagaContractValidation.ValidationFailed("Outbox snapshot status is undefined.");
            }

            if (entry.Attempts < 0 ||
                entry.CreatedTick < 0 ||
                entry.NextAttemptTick < 0 ||
                entry.ExpiresAtTick < entry.CreatedTick ||
                entry.LastAttemptTick is < 0 ||
                entry.AckedTick is < 0)
            {
                return SagaContractValidation.ValidationFailed("Outbox snapshot timing or attempt fields are invalid.");
            }

            validation = SagaContractValidation.ValidateError(entry.LastError, nameof(entry.LastError));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (entry.ReceiptId is ExternalReceiptId receiptId)
            {
                validation = SagaContractValidation.ValidateReceiptId(receiptId, nameof(entry.ReceiptId));
                if (!validation.IsSuccess)
                {
                    return validation;
                }
            }

            if (entry.Status == OutboxStatus.Acked && entry.AckedTick is null)
            {
                return SagaContractValidation.ValidationFailed("Acked outbox snapshot entry is missing its ack tick.");
            }

            if (entry.Status == OutboxStatus.Expired && entry.LastError is null)
            {
                return SagaContractValidation.ValidationFailed("Expired outbox snapshot entry is missing its error.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSnapshotInboxRecord(InboxRecord? record, long expectedSequence)
        {
            if (record is null)
            {
                return SagaContractValidation.ValidationFailed("Inbox snapshot record is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateInboxDedupeKey(
                new InboxDedupeKey(record.Consumer, record.Message, record.IdempotencyKey),
                nameof(record));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateSchema(
                record.ResultSchema,
                record.ResultSchemaVersion,
                nameof(record.ResultSchema));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (record.ConsumedTick < 0 || record.Sequence != expectedSequence)
            {
                return SagaContractValidation.ValidationFailed("Inbox snapshot record sequence or tick is invalid.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateRequiredError(GsrError? error)
        {
            if (error is not GsrError value || value.Code == ErrorCode.None || string.IsNullOrWhiteSpace(value.Message))
            {
                return SagaContractValidation.InvalidArgument("Outbox delivery error must be explicit.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static bool MatchesEnqueueContent(
            StoredOutbox existing,
            OutboxEnqueueRequest request,
            byte[] payload)
        {
            return existing.OutboxId == request.OutboxId &&
                existing.WorkflowId == request.WorkflowId &&
                existing.StepId == request.StepId &&
                existing.IdempotencyKey == request.IdempotencyKey &&
                existing.EventType == request.EventType &&
                existing.Schema == request.Schema &&
                existing.SchemaVersion == request.SchemaVersion &&
                existing.Owner == request.Owner &&
                existing.Target == request.Target &&
                existing.Payload.AsSpan().SequenceEqual(payload);
        }

        private static OutboxEntry ToDto(StoredOutbox stored)
        {
            return new OutboxEntry(
                stored.OutboxId,
                stored.WorkflowId,
                stored.StepId,
                stored.IdempotencyKey,
                stored.EventType,
                stored.Schema,
                stored.SchemaVersion,
                stored.Owner,
                stored.Target,
                new ReadOnlyMemory<byte>(stored.Payload.ToArray()),
                stored.Status,
                stored.Sequence,
                stored.Attempts,
                stored.CreatedTick,
                stored.NextAttemptTick,
                stored.ExpiresAtTick,
                stored.LastAttemptTick,
                stored.AckedTick,
                stored.ReceiptId,
                stored.LastError);
        }

        private static InboxRecord ToDto(StoredInbox stored)
        {
            return new InboxRecord(
                stored.Sequence,
                stored.Consumer,
                stored.Message,
                stored.IdempotencyKey,
                stored.ResultSchema,
                stored.ResultSchemaVersion,
                new ReadOnlyMemory<byte>(stored.ResultPayload.ToArray()),
                stored.ConsumedTick);
        }

        private static long SaturatingAdd(long left, long right)
        {
            Int128 sum = (Int128)left + right;
            return sum > long.MaxValue ? long.MaxValue : (long)sum;
        }

        private static GsrError IdempotencyKeyMismatch()
        {
            return new GsrError(ErrorCode.ConcurrencyConflict, OutboxErrorReasons.IdempotencyKeyMismatch);
        }

        private static GsrError InvalidArgument(string message)
        {
            return new GsrError(ErrorCode.InvalidArgument, message);
        }

        private static GsrError ValidationFailed(string message)
        {
            return new GsrError(ErrorCode.ValidationFailed, message);
        }

        private static Result<T> Failure<T>(GsrError error)
        {
            return Result<T>.Failure(error);
        }

        private sealed record StoredOutbox(
            OutboxId OutboxId,
            WorkflowId WorkflowId,
            WorkflowStepId StepId,
            IdempotencyKey IdempotencyKey,
            EventTypeId EventType,
            SchemaId Schema,
            int SchemaVersion,
            OutboxOwner Owner,
            OutboxTarget Target,
            byte[] Payload,
            OutboxStatus Status,
            long Sequence,
            int Attempts,
            long CreatedTick,
            long NextAttemptTick,
            long ExpiresAtTick,
            long? LastAttemptTick,
            long? AckedTick,
            ExternalReceiptId? ReceiptId,
            GsrError? LastError);

        private sealed record StoredInbox(
            long Sequence,
            ConsumerKey Consumer,
            InboxMessageKey Message,
            IdempotencyKey IdempotencyKey,
            SchemaId ResultSchema,
            int ResultSchemaVersion,
            byte[] ResultPayload,
            long ConsumedTick);

        private readonly record struct InboxMessageLookup(
            ConsumerKey Consumer,
            InboxMessageKind Kind,
            StableId Id);

        private readonly record struct InboxKeyLookup(
            ConsumerKey Consumer,
            IdempotencyKey Key);
    }
}
