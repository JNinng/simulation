using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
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

namespace Gsr.Domains.Economy.Contracts
{
    /// <summary>Stable schema identifiers and versions for the trade workflow, step payloads, and events.</summary>
    public static class TradeWorkflowSchemas
    {
        public static SchemaId Definition { get; } = new("gsr.economy.trade-workflow");
        public const int DefinitionVersion = 1;

        public static SchemaId StepInput { get; } = new("gsr.economy.trade.step-input");
        public const int StepInputVersion = 1;

        public static SchemaId ReserveResult { get; } = new("gsr.economy.trade.reserve-result");
        public const int ReserveResultVersion = 1;

        public static SchemaId DeliveryResult { get; } = new("gsr.economy.trade.delivery-result");
        public const int DeliveryResultVersion = 1;

        public static SchemaId CommitResult { get; } = new("gsr.economy.trade.commit-result");
        public const int CommitResultVersion = 1;

        public static SchemaId CompletedResult { get; } = new("gsr.economy.trade.completed-result");
        public const int CompletedResultVersion = 1;

        public static SchemaId DeliveryRequested { get; } = new("gsr.economy.trade-delivery-requested");
        public const int DeliveryRequestedVersion = 1;

        public static SchemaId DeliveryCancelled { get; } = new("gsr.economy.trade-delivery-cancelled");
        public const int DeliveryCancelledVersion = 1;

        public static SchemaId TradeCompleted { get; } = new("gsr.economy.trade-completed");
        public const int TradeCompletedVersion = 1;

        public static SchemaId CompensationRecorded { get; } = new("gsr.economy.trade-compensation-recorded");
        public const int CompensationRecordedVersion = 1;

        public static SchemaId DeliveryReceipt { get; } = new("gsr.economy.trade-delivery-receipt");
        public const int DeliveryReceiptVersion = 1;

        public static SchemaId CompensationLedgerSnapshot { get; } = new("gsr.economy.trade-compensation-ledger");
        public const int CompensationLedgerSnapshotVersion = 1;

        public static SchemaId CompensationLedgerEntry { get; } = new("gsr.economy.trade-compensation-ledger-entry");
        public const int CompensationLedgerEntryVersion = 1;
    }

    /// <summary>Stable step kind identifiers for the trade workflow.</summary>
    public static class TradeStepKinds
    {
        public static StepKindId ReserveInventory { get; } = new("gsr.economy.trade.kind.reserve-inventory");

        public static StepKindId ExternalDelivery { get; } = new("gsr.economy.trade.kind.external-delivery");

        public static StepKindId CommitInventory { get; } = new("gsr.economy.trade.kind.commit-inventory");

        public static StepKindId EmitTradeCompleted { get; } = new("gsr.economy.trade.kind.emit-trade-completed");
    }

    /// <summary>Stable step identifiers for the trade workflow.</summary>
    public static class TradeStepIds
    {
        public static WorkflowStepId BuyerReserve { get; } = new("gsr.economy.trade.step.buyer-reserve");

        public static WorkflowStepId SellerReserve { get; } = new("gsr.economy.trade.step.seller-reserve");

        public static WorkflowStepId Delivery { get; } = new("gsr.economy.trade.step.delivery");

        public static WorkflowStepId CommitBuyer { get; } = new("gsr.economy.trade.step.commit-buyer");

        public static WorkflowStepId CommitSeller { get; } = new("gsr.economy.trade.step.commit-seller");

        public static WorkflowStepId TradeCompleted { get; } = new("gsr.economy.trade.step.trade-completed");
    }

    /// <summary>Stable explicit compensation action identifiers for the trade workflow.</summary>
    public static class TradeCompensationActions
    {
        public static CompensationActionId ReleaseBuyerReservation { get; } =
            new("gsr.economy.trade.compensate.release-buyer-reservation");

        public static CompensationActionId ReleaseSellerReservation { get; } =
            new("gsr.economy.trade.compensate.release-seller-reservation");

        public static CompensationActionId CancelDelivery { get; } =
            new("gsr.economy.trade.compensate.cancel-delivery");

        public static CompensationActionId ReverseBuyerCommit { get; } =
            new("gsr.economy.trade.compensate.reverse-buyer-commit");

        public static CompensationActionId ReverseSellerCommit { get; } =
            new("gsr.economy.trade.compensate.reverse-seller-commit");

        public static CompensationActionId RetractTradeCompleted { get; } =
            new("gsr.economy.trade.compensate.retract-trade-completed");
    }

    /// <summary>Stable outbox event type identifiers emitted by the trade workflow.</summary>
    public static class TradeEventTypes
    {
        public static EventTypeId DeliveryRequested { get; } = new("gsr.economy.trade-delivery-requested");

        public static EventTypeId DeliveryCancelled { get; } = new("gsr.economy.trade-delivery-cancelled");

        public static EventTypeId TradeCompleted { get; } = new("gsr.economy.trade-completed");

        public static EventTypeId CompensationRecorded { get; } = new("gsr.economy.trade-compensation-recorded");
    }

    /// <summary>Stable outbox owner and target identifiers used by trade workflow outbox intents.</summary>
    public static class TradeOutboxRouting
    {
        public static OutboxOwner Economy { get; } = new("gsr.economy");

        public static OutboxTarget Delivery { get; } = new("gsr.economy.delivery");

        public static OutboxTarget Trade { get; } = new("gsr.economy.trade");
    }

    /// <summary>Side of a trade step: buyer or seller aggregate.</summary>
    public enum TradeSide : byte
    {
        Buyer = 1,
        Seller = 2,
    }

    /// <summary>Kind of inventory compensation ledger entry.</summary>
    public enum TradeCompensationKind : byte
    {
        ReleaseReservation = 1,
        ReverseCommit = 2,
    }

    /// <summary>Typed trade request executed by <see cref="Trade.TradeWorkflow"/> across two inventory aggregates.</summary>
    public sealed record TradeRequest(
        WorkflowId WorkflowId,
        ObjectRef BuyerInventory,
        ObjectRef SellerInventory,
        ItemStackKey BuyerStack,
        Fixed64 BuyerQuantity,
        long BuyerExpectedVersion,
        ItemStackKey SellerStack,
        Fixed64 SellerQuantity,
        long SellerExpectedVersion,
        long ReservationExpiryTick,
        IdempotencyKey TradeKey);

    /// <summary>Typed payload emitted when an external delivery is cancelled during compensation.</summary>
    public sealed record TradeDeliveryCancelledPayload(
        WorkflowId WorkflowId,
        WorkflowStepId StepId,
        OutboxId RequestOutboxId);

    /// <summary>Typed payload emitted when an inventory compensation ledger entry is recorded.</summary>
    public sealed record TradeCompensationRecordedPayload(
        WorkflowId WorkflowId,
        WorkflowStepId StepId,
        CompensationActionId ActionId,
        ObjectRef Inventory,
        ReservationToken Reservation,
        ItemStackKey Item,
        Fixed64 Quantity,
        TradeCompensationKind Kind,
        long LedgerSequence);

    /// <summary>Request to append an idempotent reverse/compensation ledger entry.</summary>
    public sealed record TradeCompensationLedgerAppend(
        WorkflowId WorkflowId,
        WorkflowStepId StepId,
        CompensationActionId ActionId,
        IdempotencyKey IdempotencyKey,
        ObjectRef Inventory,
        ReservationToken Reservation,
        ItemStackKey Item,
        Fixed64 Quantity,
        TradeCompensationKind Kind,
        long Tick);

    /// <summary>Persisted compensation ledger entry with a contiguous strictly increasing sequence.</summary>
    public sealed record TradeCompensationLedgerEntry(
        long Sequence,
        WorkflowId WorkflowId,
        WorkflowStepId StepId,
        CompensationActionId ActionId,
        IdempotencyKey IdempotencyKey,
        ObjectRef Inventory,
        ReservationToken Reservation,
        ItemStackKey Item,
        Fixed64 Quantity,
        TradeCompensationKind Kind,
        long Tick);

    /// <summary>Explicit export/restore DTO for the trade compensation ledger.</summary>
    public sealed record TradeCompensationLedgerSnapshot(
        long SequenceHighWater,
        IReadOnlyList<TradeCompensationLedgerEntry> Entries);

    /// <summary>
    /// Port for the reverse/compensation ledger. Compensation entries are appended idempotently by
    /// <see cref="IdempotencyKey"/> and never restore historical inventory snapshots.
    /// </summary>
    public interface ITradeCompensationLedger
    {
        long SequenceHighWater { get; }

        Result<TradeCompensationLedgerEntry> Append(TradeCompensationLedgerAppend? append);

        Result<TradeCompensationLedgerSnapshot> Export();
    }

    /// <summary>Deterministic payload codec for trade inputs and outbox events.</summary>
    public static class TradePayloads
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        public static Result<byte[]> EncodeTradeRequest(TradeRequest? request)
        {
            Result<Unit> validation = TradeWorkflowValidation.ValidateRequest(request);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            TradeRequest value = request!;
            try
            {
                TradeBinaryWriter writer = new();
                writer.WriteStableId(value.WorkflowId.Value);
                writer.WriteObjectRef(value.BuyerInventory);
                writer.WriteObjectRef(value.SellerInventory);
                writer.WriteItemStackKey(value.BuyerStack);
                writer.WriteFixed64(value.BuyerQuantity);
                writer.WriteInt64(value.BuyerExpectedVersion);
                writer.WriteItemStackKey(value.SellerStack);
                writer.WriteFixed64(value.SellerQuantity);
                writer.WriteInt64(value.SellerExpectedVersion);
                writer.WriteInt64(value.ReservationExpiryTick);
                writer.WriteString(value.TradeKey.Value);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (EncoderFallbackException)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trade request payload contains a string that cannot be encoded as UTF-8."));
            }
        }

        public static Result<TradeRequest> DecodeTradeRequest(ReadOnlyMemory<byte> payload)
        {
            TradeBinaryReader reader = new(payload);
            if (!reader.TryReadStableId(out StableId workflowStable) ||
                !reader.TryReadObjectRef(out ObjectRef buyerInventory) ||
                !reader.TryReadObjectRef(out ObjectRef sellerInventory) ||
                !reader.TryReadItemStackKey(out ItemStackKey buyerStack) ||
                !reader.TryReadFixed64(out Fixed64 buyerQuantity) ||
                !reader.TryReadInt64(out long buyerExpectedVersion) ||
                !reader.TryReadItemStackKey(out ItemStackKey sellerStack) ||
                !reader.TryReadFixed64(out Fixed64 sellerQuantity) ||
                !reader.TryReadInt64(out long sellerExpectedVersion) ||
                !reader.TryReadInt64(out long reservationExpiryTick) ||
                !reader.TryReadString(out string tradeKey) ||
                !reader.IsAtEnd)
            {
                return Result<TradeRequest>.Failure(MalformedPayload());
            }

            TradeRequest request = new(
                new WorkflowId(workflowStable),
                buyerInventory,
                sellerInventory,
                buyerStack,
                buyerQuantity,
                buyerExpectedVersion,
                sellerStack,
                sellerQuantity,
                sellerExpectedVersion,
                reservationExpiryTick,
                new IdempotencyKey(tradeKey));
            Result<Unit> validation = TradeWorkflowValidation.ValidateRequest(request);
            return validation.IsSuccess
                ? Result<TradeRequest>.Success(request)
                : Result<TradeRequest>.Failure(validation.Error);
        }

        public static Result<byte[]> EncodeDeliveryRequested(TradeRequest? request)
        {
            return EncodeTradeRequest(request);
        }

        public static Result<byte[]> EncodeTradeCompleted(TradeRequest? request)
        {
            return EncodeTradeRequest(request);
        }

        public static Result<byte[]> EncodeDeliveryCancelled(TradeDeliveryCancelledPayload? payload)
        {
            Result<Unit> validation = ValidateCancelledPayload(payload);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            TradeDeliveryCancelledPayload value = payload!;
            try
            {
                TradeBinaryWriter writer = new();
                writer.WriteStableId(value.WorkflowId.Value);
                writer.WriteString(value.StepId.Value);
                writer.WriteStableId(value.RequestOutboxId.Value);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (EncoderFallbackException)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Delivery-cancelled payload contains a string that cannot be encoded as UTF-8."));
            }
        }

        public static Result<TradeDeliveryCancelledPayload> DecodeDeliveryCancelled(ReadOnlyMemory<byte> payload)
        {
            TradeBinaryReader reader = new(payload);
            if (!reader.TryReadStableId(out StableId workflowStable) ||
                !reader.TryReadString(out string stepId) ||
                !reader.TryReadStableId(out StableId outboxStable) ||
                !reader.IsAtEnd)
            {
                return Result<TradeDeliveryCancelledPayload>.Failure(MalformedPayload());
            }

            TradeDeliveryCancelledPayload value = new(
                new WorkflowId(workflowStable),
                new WorkflowStepId(stepId),
                new OutboxId(outboxStable));
            Result<Unit> validation = ValidateCancelledPayload(value);
            return validation.IsSuccess
                ? Result<TradeDeliveryCancelledPayload>.Success(value)
                : Result<TradeDeliveryCancelledPayload>.Failure(validation.Error);
        }

        public static Result<byte[]> EncodeCompensationRecorded(TradeCompensationRecordedPayload? payload)
        {
            Result<Unit> validation = ValidateCompensationPayload(payload);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            TradeCompensationRecordedPayload value = payload!;
            try
            {
                TradeBinaryWriter writer = new();
                writer.WriteStableId(value.WorkflowId.Value);
                writer.WriteString(value.StepId.Value);
                writer.WriteString(value.ActionId.Value);
                writer.WriteObjectRef(value.Inventory);
                writer.WriteStableId(value.Reservation.Value);
                writer.WriteItemStackKey(value.Item);
                writer.WriteFixed64(value.Quantity);
                writer.WriteByte((byte)value.Kind);
                writer.WriteInt64(value.LedgerSequence);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (EncoderFallbackException)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Compensation payload contains a string that cannot be encoded as UTF-8."));
            }
        }

        public static Result<TradeCompensationRecordedPayload> DecodeCompensationRecorded(ReadOnlyMemory<byte> payload)
        {
            TradeBinaryReader reader = new(payload);
            if (!reader.TryReadStableId(out StableId workflowStable) ||
                !reader.TryReadString(out string stepId) ||
                !reader.TryReadString(out string actionId) ||
                !reader.TryReadObjectRef(out ObjectRef inventory) ||
                !reader.TryReadStableId(out StableId reservationStable) ||
                !reader.TryReadItemStackKey(out ItemStackKey item) ||
                !reader.TryReadFixed64(out Fixed64 quantity) ||
                !reader.TryReadByte(out byte kindByte) ||
                !reader.TryReadInt64(out long ledgerSequence) ||
                !reader.IsAtEnd)
            {
                return Result<TradeCompensationRecordedPayload>.Failure(MalformedPayload());
            }

            TradeCompensationRecordedPayload value = new(
                new WorkflowId(workflowStable),
                new WorkflowStepId(stepId),
                new CompensationActionId(actionId),
                inventory,
                new ReservationToken(reservationStable),
                item,
                quantity,
                (TradeCompensationKind)kindByte,
                ledgerSequence);
            Result<Unit> validation = ValidateCompensationPayload(value);
            return validation.IsSuccess
                ? Result<TradeCompensationRecordedPayload>.Success(value)
                : Result<TradeCompensationRecordedPayload>.Failure(validation.Error);
        }

        private static Result<Unit> ValidateCancelledPayload(TradeDeliveryCancelledPayload? payload)
        {
            if (payload is null)
            {
                return SagaContractValidation.InvalidArgument("Delivery-cancelled payload is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(payload.WorkflowId, nameof(payload.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateStepId(payload.StepId, nameof(payload.StepId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return SagaContractValidation.ValidateOutboxId(payload.RequestOutboxId, nameof(payload.RequestOutboxId));
        }

        private static Result<Unit> ValidateCompensationPayload(TradeCompensationRecordedPayload? payload)
        {
            if (payload is null)
            {
                return SagaContractValidation.InvalidArgument("Compensation-recorded payload is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(payload.WorkflowId, nameof(payload.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateStepId(payload.StepId, nameof(payload.StepId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(payload.ActionId.Value, 128, nameof(payload.ActionId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateObjectRef(payload.Inventory, nameof(payload.Inventory));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateToken(payload.Reservation, nameof(payload.Reservation));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = InventoryContractValidation.ValidateStack(payload.Item, nameof(payload.Item));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (payload.Quantity.Raw <= 0)
            {
                return SagaContractValidation.InvalidArgument("Compensation quantity must be positive.");
            }

            if (payload.Kind is not (TradeCompensationKind.ReleaseReservation or TradeCompensationKind.ReverseCommit))
            {
                return SagaContractValidation.InvalidArgument("Compensation kind is undefined.");
            }

            return payload.LedgerSequence <= 0
                ? SagaContractValidation.InvalidArgument("Compensation ledger sequence must be positive.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static GsrError MalformedPayload()
        {
            return new GsrError(ErrorCode.ValidationFailed, "Trade payload is malformed or has trailing bytes.");
        }

        private sealed class TradeBinaryWriter
        {
            private readonly List<byte> _buffer = [];

            public void WriteByte(byte value)
            {
                _buffer.Add(value);
            }

            public void WriteInt32(int value)
            {
                Span<byte> scratch = stackalloc byte[sizeof(int)];
                BinaryPrimitives.WriteInt32LittleEndian(scratch, value);
                for (int index = 0; index < scratch.Length; index++)
                {
                    _buffer.Add(scratch[index]);
                }
            }

            public void WriteInt64(long value)
            {
                Span<byte> scratch = stackalloc byte[sizeof(long)];
                BinaryPrimitives.WriteInt64LittleEndian(scratch, value);
                for (int index = 0; index < scratch.Length; index++)
                {
                    _buffer.Add(scratch[index]);
                }
            }

            public void WriteUInt64(ulong value)
            {
                Span<byte> scratch = stackalloc byte[sizeof(ulong)];
                BinaryPrimitives.WriteUInt64LittleEndian(scratch, value);
                for (int index = 0; index < scratch.Length; index++)
                {
                    _buffer.Add(scratch[index]);
                }
            }

            public void WriteString(string value)
            {
                byte[] bytes = StrictUtf8.GetBytes(value);
                WriteInt32(bytes.Length);
                _buffer.AddRange(bytes);
            }

            public void WriteStableId(StableId value)
            {
                WriteUInt64(value.High);
                WriteUInt64(value.Low);
            }

            public void WriteFixed64(Fixed64 value)
            {
                WriteInt64(value.Raw);
            }

            public void WriteObjectRef(ObjectRef value)
            {
                WriteStableId(new StableId(value.World.High, value.World.Low));
                WriteString(value.Kind.Value);
                WriteStableId(value.Id);
            }

            public void WriteDefinitionRef(DefinitionRef value)
            {
                WriteString(value.Id.Namespace);
                WriteString(value.Id.Name);
                WriteInt32(value.Version.Major);
                WriteInt32(value.Version.Minor);
                WriteInt32(value.Version.Patch);
                WriteString(value.ContentHash);
            }

            public void WriteItemStackKey(ItemStackKey value)
            {
                WriteDefinitionRef(value.ItemDefinition);
                WriteString(value.QualityKey);
            }

            public byte[] ToArray()
            {
                return _buffer.ToArray();
            }
        }

        private sealed class TradeBinaryReader
        {
            private static readonly UTF8Encoding StrictUtf8 = new(false, true);
            private readonly ReadOnlyMemory<byte> _data;
            private int _offset;

            public TradeBinaryReader(ReadOnlyMemory<byte> data)
            {
                _data = data;
            }

            public bool IsAtEnd => _offset == _data.Length;

            public bool TryReadByte(out byte value)
            {
                if (_data.Length - _offset < 1)
                {
                    value = 0;
                    return false;
                }

                value = _data.Span[_offset];
                _offset += 1;
                return true;
            }

            public bool TryReadInt32(out int value)
            {
                if (_data.Length - _offset < sizeof(int))
                {
                    value = 0;
                    return false;
                }

                value = BinaryPrimitives.ReadInt32LittleEndian(_data.Span.Slice(_offset, sizeof(int)));
                _offset += sizeof(int);
                return true;
            }

            public bool TryReadInt64(out long value)
            {
                if (_data.Length - _offset < sizeof(long))
                {
                    value = 0;
                    return false;
                }

                value = BinaryPrimitives.ReadInt64LittleEndian(_data.Span.Slice(_offset, sizeof(long)));
                _offset += sizeof(long);
                return true;
            }

            public bool TryReadUInt64(out ulong value)
            {
                if (_data.Length - _offset < sizeof(ulong))
                {
                    value = 0;
                    return false;
                }

                value = BinaryPrimitives.ReadUInt64LittleEndian(_data.Span.Slice(_offset, sizeof(ulong)));
                _offset += sizeof(ulong);
                return true;
            }

            public bool TryReadString(out string value)
            {
                value = string.Empty;
                if (!TryReadInt32(out int length) || length < 0 || _data.Length - _offset < length)
                {
                    return false;
                }

                try
                {
                    value = StrictUtf8.GetString(_data.Span.Slice(_offset, length));
                    _offset += length;
                    return true;
                }
                catch (DecoderFallbackException)
                {
                    return false;
                }
            }

            public bool TryReadStableId(out StableId value)
            {
                if (!TryReadUInt64(out ulong high) || !TryReadUInt64(out ulong low))
                {
                    value = default;
                    return false;
                }

                value = new StableId(high, low);
                return true;
            }

            public bool TryReadFixed64(out Fixed64 value)
            {
                if (!TryReadInt64(out long raw))
                {
                    value = default;
                    return false;
                }

                value = new Fixed64(raw);
                return true;
            }

            public bool TryReadObjectRef(out ObjectRef value)
            {
                value = default;
                if (!TryReadStableId(out StableId world) ||
                    !TryReadString(out string kind) ||
                    !TryReadStableId(out StableId id))
                {
                    return false;
                }

                Result<ObjectKindId> kindResult = ObjectKindId.Create(kind);
                if (!kindResult.IsSuccess)
                {
                    return false;
                }

                Result<ObjectRef> refResult = ObjectRef.Create(
                    new WorldId(world.High, world.Low),
                    kindResult.Value,
                    id);
                if (!refResult.IsSuccess)
                {
                    return false;
                }

                value = refResult.Value;
                return true;
            }

            public bool TryReadDefinitionRef(out DefinitionRef value)
            {
                value = default;
                if (!TryReadString(out string definitionNamespace) ||
                    !TryReadString(out string name) ||
                    !TryReadInt32(out int major) ||
                    !TryReadInt32(out int minor) ||
                    !TryReadInt32(out int patch) ||
                    !TryReadString(out string contentHash))
                {
                    return false;
                }

                Result<DefinitionId> idResult = DefinitionId.Create(definitionNamespace, name);
                DefinitionVersion version = new(major, minor, patch);
                if (!idResult.IsSuccess || !version.IsValid)
                {
                    return false;
                }

                value = new DefinitionRef(idResult.Value, version, contentHash);
                return true;
            }

            public bool TryReadItemStackKey(out ItemStackKey value)
            {
                value = null!;
                if (!TryReadDefinitionRef(out DefinitionRef definition) ||
                    !TryReadString(out string qualityKey))
                {
                    return false;
                }

                value = new ItemStackKey(definition, qualityKey);
                return true;
            }
        }
    }

    internal static class TradeWorkflowValidation
    {
        internal static Result<Unit> ValidateRequest(TradeRequest? request)
        {
            if (request is null)
            {
                return SagaContractValidation.InvalidArgument("Trade request is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(
                request.WorkflowId,
                nameof(request.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateObjectRef(request.BuyerInventory, nameof(request.BuyerInventory));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateObjectRef(request.SellerInventory, nameof(request.SellerInventory));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (request.BuyerInventory.World != request.SellerInventory.World)
            {
                return SagaContractValidation.InvalidArgument("Buyer and seller inventories must belong to the same world.");
            }

            validation = InventoryContractValidation.ValidateStack(request.BuyerStack, nameof(request.BuyerStack));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = InventoryContractValidation.ValidateStack(request.SellerStack, nameof(request.SellerStack));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (request.BuyerQuantity.Raw <= 0 || request.SellerQuantity.Raw <= 0)
            {
                return SagaContractValidation.InvalidArgument("Trade quantities must be positive.");
            }

            if (request.BuyerExpectedVersion < 0 ||
                request.SellerExpectedVersion < 0 ||
                request.ReservationExpiryTick < 0)
            {
                return SagaContractValidation.InvalidArgument(
                    "Trade expected versions and expiry tick must be non-negative.");
            }

            return SagaContractValidation.ValidateIdempotencyKey(request.TradeKey, nameof(request.TradeKey));
        }
    }
}

namespace Gsr.Domains.Economy.Trade
{
    /// <summary>Deterministic workflow id derivation for trade requests.</summary>
    public static class TradeWorkflowIdentity
    {
        private const ulong DerivationOrdinal = 1;
        private static readonly byte[] DomainLabel = Encoding.ASCII.GetBytes("GSR-ECON-TRADE-WF");
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        /// <summary>Derives a stable workflow id from world, buyer/seller inventories, and the trade idempotency key.</summary>
        public static Result<WorkflowId> Derive(
            WorldId world,
            ObjectRef buyerInventory,
            ObjectRef sellerInventory,
            IdempotencyKey tradeKey)
        {
            if (world.IsEmpty)
            {
                return Result<WorkflowId>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trade workflow world identifier is empty."));
            }

            Result<Unit> buyerValidation = SagaContractValidation.ValidateObjectRef(
                buyerInventory,
                nameof(buyerInventory));
            if (!buyerValidation.IsSuccess)
            {
                return Result<WorkflowId>.Failure(buyerValidation.Error);
            }

            Result<Unit> sellerValidation = SagaContractValidation.ValidateObjectRef(
                sellerInventory,
                nameof(sellerInventory));
            if (!sellerValidation.IsSuccess)
            {
                return Result<WorkflowId>.Failure(sellerValidation.Error);
            }

            Result<Unit> keyValidation = SagaContractValidation.ValidateIdempotencyKey(tradeKey, nameof(tradeKey));
            if (!keyValidation.IsSuccess)
            {
                return Result<WorkflowId>.Failure(keyValidation.Error);
            }

            if (buyerInventory.World != world || sellerInventory.World != world)
            {
                return Result<WorkflowId>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trade workflow inventory worlds must match the derived world."));
            }

            try
            {
                List<byte> buffer = [];
                buffer.AddRange(DomainLabel);
                AppendInt32(buffer, StableIdDerivation.AlgorithmVersion);
                AppendUInt64(buffer, world.High);
                AppendUInt64(buffer, world.Low);
                AppendObjectRef(buffer, buyerInventory);
                AppendObjectRef(buffer, sellerInventory);
                AppendString(buffer, tradeKey.Value);
                byte[] digest = SHA256.HashData(buffer.ToArray());
                StableId parent = new(
                    BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong))),
                    BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong))));
                if (parent.IsEmpty)
                {
                    return Result<WorkflowId>.Failure(new GsrError(
                        ErrorCode.InternalError,
                        "Trade workflow identity derivation produced an empty parent identifier."));
                }

                return WorkflowId.Derive(parent, "gsr.economy.trade.workflow", DerivationOrdinal);
            }
            catch (EncoderFallbackException)
            {
                return Result<WorkflowId>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trade workflow identity input contains invalid UTF-8 text."));
            }
        }

        private static void AppendObjectRef(List<byte> buffer, ObjectRef value)
        {
            AppendUInt64(buffer, value.World.High);
            AppendUInt64(buffer, value.World.Low);
            AppendString(buffer, value.Kind.Value);
            AppendUInt64(buffer, value.Id.High);
            AppendUInt64(buffer, value.Id.Low);
        }

        private static void AppendString(List<byte> buffer, string value)
        {
            byte[] bytes = StrictUtf8.GetBytes(value);
            AppendInt32(buffer, bytes.Length);
            buffer.AddRange(bytes);
        }

        private static void AppendInt32(List<byte> buffer, int value)
        {
            Span<byte> scratch = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(scratch, value);
            for (int index = 0; index < scratch.Length; index++)
            {
                buffer.Add(scratch[index]);
            }
        }

        private static void AppendUInt64(List<byte> buffer, ulong value)
        {
            Span<byte> scratch = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(scratch, value);
            for (int index = 0; index < scratch.Length; index++)
            {
                buffer.Add(scratch[index]);
            }
        }
    }

    /// <summary>
    /// Thread-safe append-only compensation ledger. Entries are idempotent by idempotency key: a repeated append
    /// with identical business fields returns the original entry without consuming a new sequence.
    /// </summary>
    public sealed class TradeCompensationLedger : ITradeCompensationLedger
    {
        private readonly object _gate = new();
        private readonly List<TradeCompensationLedgerEntry> _entries = [];
        private readonly Dictionary<IdempotencyKey, TradeCompensationLedgerEntry> _byKey = new();

        public TradeCompensationLedger()
        {
        }

        private TradeCompensationLedger(IEnumerable<TradeCompensationLedgerEntry> entries)
        {
            foreach (TradeCompensationLedgerEntry entry in entries)
            {
                _entries.Add(entry);
                _byKey.Add(entry.IdempotencyKey, entry);
            }
        }

        public long SequenceHighWater
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        public Result<TradeCompensationLedgerEntry> Append(TradeCompensationLedgerAppend? append)
        {
            Result<Unit> validation = ValidateAppend(append);
            if (!validation.IsSuccess)
            {
                return Result<TradeCompensationLedgerEntry>.Failure(validation.Error);
            }

            TradeCompensationLedgerAppend value = append!;
            lock (_gate)
            {
                if (_byKey.TryGetValue(value.IdempotencyKey, out TradeCompensationLedgerEntry? existing))
                {
                    if (MatchesAppend(existing, value))
                    {
                        return Result<TradeCompensationLedgerEntry>.Success(existing);
                    }

                    return Result<TradeCompensationLedgerEntry>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        "Compensation ledger idempotency key was reused with different content."));
                }

                if (_entries.Count == int.MaxValue)
                {
                    return Result<TradeCompensationLedgerEntry>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Compensation ledger sequence overflow."));
                }

                long sequence = _entries.Count + 1L;
                TradeCompensationLedgerEntry entry = new(
                    sequence,
                    value.WorkflowId,
                    value.StepId,
                    value.ActionId,
                    value.IdempotencyKey,
                    value.Inventory,
                    value.Reservation,
                    value.Item,
                    value.Quantity,
                    value.Kind,
                    value.Tick);
                _entries.Add(entry);
                _byKey.Add(entry.IdempotencyKey, entry);
                return Result<TradeCompensationLedgerEntry>.Success(entry);
            }
        }

        public Result<TradeCompensationLedgerSnapshot> Export()
        {
            lock (_gate)
            {
                TradeCompensationLedgerEntry[] entries = _entries.ToArray();
                return Result<TradeCompensationLedgerSnapshot>.Success(new TradeCompensationLedgerSnapshot(
                    entries.LongLength,
                    new ReadOnlyCollection<TradeCompensationLedgerEntry>(entries)));
            }
        }

        /// <summary>Restores a ledger snapshot after validating contiguous sequences and unique idempotency keys.</summary>
        public static Result<TradeCompensationLedger> Restore(TradeCompensationLedgerSnapshot? snapshot)
        {
            if (snapshot is null)
            {
                return Result<TradeCompensationLedger>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Compensation ledger snapshot is null."));
            }

            if (snapshot.Entries is null || snapshot.SequenceHighWater < 0)
            {
                return Result<TradeCompensationLedger>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Compensation ledger snapshot is missing entries or has a negative sequence."));
            }

            if (snapshot.SequenceHighWater != snapshot.Entries.Count)
            {
                return Result<TradeCompensationLedger>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Compensation ledger sequence high-water does not match entry count."));
            }

            List<TradeCompensationLedgerEntry> entries = new(snapshot.Entries.Count);
            HashSet<IdempotencyKey> keys = [];
            for (int index = 0; index < snapshot.Entries.Count; index++)
            {
                TradeCompensationLedgerEntry? entry = snapshot.Entries[index];
                Result<Unit> validation = ValidateEntry(entry, index + 1L);
                if (!validation.IsSuccess)
                {
                    return Result<TradeCompensationLedger>.Failure(validation.Error);
                }

                TradeCompensationLedgerEntry value = entry!;
                if (!keys.Add(value.IdempotencyKey))
                {
                    return Result<TradeCompensationLedger>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Compensation ledger snapshot contains a duplicate idempotency key."));
                }

                entries.Add(value);
            }

            return Result<TradeCompensationLedger>.Success(new TradeCompensationLedger(entries));
        }

        private static Result<Unit> ValidateAppend(TradeCompensationLedgerAppend? append)
        {
            if (append is null)
            {
                return SagaContractValidation.InvalidArgument("Compensation ledger append is null.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(append.WorkflowId, nameof(append.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateStepId(append.StepId, nameof(append.StepId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(append.ActionId.Value, 128, nameof(append.ActionId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateIdempotencyKey(append.IdempotencyKey, nameof(append.IdempotencyKey));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return ValidateBusinessFields(
                append.Inventory,
                append.Reservation,
                append.Item,
                append.Quantity,
                append.Kind,
                append.Tick);
        }

        private static Result<Unit> ValidateEntry(TradeCompensationLedgerEntry? entry, long expectedSequence)
        {
            if (entry is null)
            {
                return SagaContractValidation.ValidationFailed("Compensation ledger entry is null.");
            }

            if (entry.Sequence != expectedSequence)
            {
                return SagaContractValidation.ValidationFailed(
                    "Compensation ledger sequence is not contiguous and strictly increasing.");
            }

            Result<Unit> validation = SagaContractValidation.ValidateWorkflowId(entry.WorkflowId, nameof(entry.WorkflowId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateStepId(entry.StepId, nameof(entry.StepId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateText(entry.ActionId.Value, 128, nameof(entry.ActionId));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateIdempotencyKey(entry.IdempotencyKey, nameof(entry.IdempotencyKey));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return ValidateBusinessFields(
                entry.Inventory,
                entry.Reservation,
                entry.Item,
                entry.Quantity,
                entry.Kind,
                entry.Tick);
        }

        private static Result<Unit> ValidateBusinessFields(
            ObjectRef inventory,
            ReservationToken reservation,
            ItemStackKey? item,
            Fixed64 quantity,
            TradeCompensationKind kind,
            long tick)
        {
            Result<Unit> validation = SagaContractValidation.ValidateObjectRef(inventory, nameof(inventory));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = SagaContractValidation.ValidateToken(reservation, nameof(reservation));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            validation = InventoryContractValidation.ValidateStack(item, nameof(item));
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (quantity.Raw <= 0)
            {
                return SagaContractValidation.InvalidArgument("Compensation ledger quantity must be positive.");
            }

            if (kind is not (TradeCompensationKind.ReleaseReservation or TradeCompensationKind.ReverseCommit))
            {
                return SagaContractValidation.InvalidArgument("Compensation ledger kind is undefined.");
            }

            return tick < 0
                ? SagaContractValidation.InvalidArgument("Compensation ledger tick cannot be negative.")
                : Result<Unit>.Success(Unit.Value);
        }

        private static bool MatchesAppend(
            TradeCompensationLedgerEntry existing,
            TradeCompensationLedgerAppend append)
        {
            return existing.WorkflowId == append.WorkflowId &&
                existing.StepId == append.StepId &&
                existing.ActionId == append.ActionId &&
                existing.Inventory == append.Inventory &&
                existing.Reservation == append.Reservation &&
                existing.Item == append.Item &&
                existing.Quantity == append.Quantity &&
                existing.Kind == append.Kind;
        }
    }

    internal sealed record TradeCompensationOutcome(
        long LedgerSequence,
        IReadOnlyList<SagaOutboxIntent> OutboxIntents);

    internal static class TradeCompensationSupport
    {
        internal static Result<TradeCompensationOutcome> ReleaseReservation(
            IInventoryService inventories,
            ITradeCompensationLedger ledger,
            WorkflowId workflowId,
            WorkflowStepId stepId,
            CompensationActionId actionId,
            ObjectRef inventory,
            ItemStackKey item,
            Fixed64 quantity,
            ReservationToken reservation,
            IdempotencyKey inventoryReleaseKey,
            IdempotencyKey ledgerKey,
            long tick)
        {
            Result<Unit> released = inventories.ReleaseReservation(reservation, inventoryReleaseKey);
            if (!released.IsSuccess)
            {
                return Result<TradeCompensationOutcome>.Failure(released.Error);
            }

            return RecordCompensation(
                ledger,
                workflowId,
                stepId,
                actionId,
                inventory,
                reservation,
                item,
                quantity,
                TradeCompensationKind.ReleaseReservation,
                ledgerKey,
                tick);
        }

        internal static Result<TradeCompensationOutcome> RecordReverseCommit(
            ITradeCompensationLedger ledger,
            WorkflowId workflowId,
            WorkflowStepId stepId,
            CompensationActionId actionId,
            ObjectRef inventory,
            ItemStackKey item,
            Fixed64 quantity,
            ReservationToken reservation,
            IdempotencyKey ledgerKey,
            long tick)
        {
            return RecordCompensation(
                ledger,
                workflowId,
                stepId,
                actionId,
                inventory,
                reservation,
                item,
                quantity,
                TradeCompensationKind.ReverseCommit,
                ledgerKey,
                tick);
        }

        internal static Result<TradeCompensationOutcome> RecordReleaseCompensation(
            ITradeCompensationLedger ledger,
            WorkflowId workflowId,
            WorkflowStepId stepId,
            CompensationActionId actionId,
            ObjectRef inventory,
            ItemStackKey item,
            Fixed64 quantity,
            ReservationToken reservation,
            IdempotencyKey ledgerKey,
            long tick)
        {
            return RecordCompensation(
                ledger,
                workflowId,
                stepId,
                actionId,
                inventory,
                reservation,
                item,
                quantity,
                TradeCompensationKind.ReleaseReservation,
                ledgerKey,
                tick);
        }

        private static Result<TradeCompensationOutcome> RecordCompensation(
            ITradeCompensationLedger ledger,
            WorkflowId workflowId,
            WorkflowStepId stepId,
            CompensationActionId actionId,
            ObjectRef inventory,
            ReservationToken reservation,
            ItemStackKey item,
            Fixed64 quantity,
            TradeCompensationKind kind,
            IdempotencyKey ledgerKey,
            long tick)
        {
            Result<TradeCompensationLedgerEntry> appended = ledger.Append(new TradeCompensationLedgerAppend(
                workflowId,
                stepId,
                actionId,
                ledgerKey,
                inventory,
                reservation,
                item,
                quantity,
                kind,
                tick));
            if (!appended.IsSuccess)
            {
                return Result<TradeCompensationOutcome>.Failure(appended.Error);
            }

            TradeCompensationRecordedPayload payload = new(
                workflowId,
                stepId,
                actionId,
                inventory,
                reservation,
                item,
                quantity,
                kind,
                appended.Value.Sequence);
            Result<byte[]> encoded = TradePayloads.EncodeCompensationRecorded(payload);
            if (!encoded.IsSuccess)
            {
                return Result<TradeCompensationOutcome>.Failure(encoded.Error);
            }

            SagaOutboxIntent intent = new(
                TradeEventTypes.CompensationRecorded,
                TradeWorkflowSchemas.CompensationRecorded,
                TradeWorkflowSchemas.CompensationRecordedVersion,
                TradeOutboxRouting.Economy,
                TradeOutboxRouting.Trade,
                encoded.Value);
            return Result<TradeCompensationOutcome>.Success(new TradeCompensationOutcome(
                appended.Value.Sequence,
                Array.AsReadOnly(new[] { intent })));
        }
    }

    /// <summary>
    /// Concrete cross-aggregate trade workflow: reserve buyer asset, reserve seller stock, request external delivery
    /// via outbox, commit both inventory reservations, then emit TradeCompleted outbox. Runtime executors are
    /// registered by step kind with the supplied saga coordinator; financial/stock effects never roll back historical
    /// inventory snapshots and compensation is recorded as reverse ledger entries plus compensation outbox events.
    /// </summary>
    public sealed class TradeWorkflow
    {
        private readonly SagaCoordinator _coordinator;

        private TradeWorkflow(SagaCoordinator coordinator)
        {
            _coordinator = coordinator;
        }

        public static Result<TradeWorkflow> Create(
            SagaCoordinator? coordinator,
            IInventoryService? inventories,
            ITradeCompensationLedger? compensationLedger)
        {
            if (coordinator is null)
            {
                return Result<TradeWorkflow>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Saga coordinator is required."));
            }

            if (inventories is null)
            {
                return Result<TradeWorkflow>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Inventory service is required."));
            }

            if (compensationLedger is null)
            {
                return Result<TradeWorkflow>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Compensation ledger is required."));
            }

            Result<Unit> registered = RegisterExecutors(coordinator, inventories, compensationLedger);
            if (!registered.IsSuccess)
            {
                return Result<TradeWorkflow>.Failure(registered.Error);
            }

            return Result<TradeWorkflow>.Success(new TradeWorkflow(coordinator));
        }

        /// <summary>Builds the deterministic six-step workflow plan for a validated trade request.</summary>
        public Result<WorkflowPlan> BuildPlan(TradeRequest? request)
        {
            Result<Unit> validation = TradeWorkflowValidation.ValidateRequest(request);
            if (!validation.IsSuccess)
            {
                return Result<WorkflowPlan>.Failure(validation.Error);
            }

            TradeRequest value = request!;
            Result<byte[]> encodedInput = TradePayloads.EncodeTradeRequest(value);
            if (!encodedInput.IsSuccess)
            {
                return Result<WorkflowPlan>.Failure(encodedInput.Error);
            }

            Result<IdempotencyKey> buyerReserveKey = SagaIdempotency.Derive(value.TradeKey, "buyer-reserve");
            Result<IdempotencyKey> sellerReserveKey = SagaIdempotency.Derive(value.TradeKey, "seller-reserve");
            Result<IdempotencyKey> deliveryKey = SagaIdempotency.Derive(value.TradeKey, "delivery");
            Result<IdempotencyKey> commitBuyerKey = SagaIdempotency.Derive(value.TradeKey, "commit-buyer");
            Result<IdempotencyKey> commitSellerKey = SagaIdempotency.Derive(value.TradeKey, "commit-seller");
            Result<IdempotencyKey> completedKey = SagaIdempotency.Derive(value.TradeKey, "trade-completed");
            if (!buyerReserveKey.IsSuccess ||
                !sellerReserveKey.IsSuccess ||
                !deliveryKey.IsSuccess ||
                !commitBuyerKey.IsSuccess ||
                !commitSellerKey.IsSuccess ||
                !completedKey.IsSuccess)
            {
                GsrError error = !buyerReserveKey.IsSuccess ? buyerReserveKey.Error
                    : !sellerReserveKey.IsSuccess ? sellerReserveKey.Error
                    : !deliveryKey.IsSuccess ? deliveryKey.Error
                    : !commitBuyerKey.IsSuccess ? commitBuyerKey.Error
                    : !commitSellerKey.IsSuccess ? commitSellerKey.Error
                    : completedKey.Error;
                return Result<WorkflowPlan>.Failure(error);
            }

            ReadOnlyMemory<byte> inputPayload = encodedInput.Value;
            List<WorkflowStepDefinition> steps =
            [
                new WorkflowStepDefinition(
                    TradeStepIds.BuyerReserve,
                    TradeStepKinds.ReserveInventory,
                    "Buyer inventory reserve",
                    buyerReserveKey.Value,
                    TradeWorkflowSchemas.StepInput,
                    TradeWorkflowSchemas.StepInputVersion,
                    inputPayload,
                    TradeWorkflowSchemas.ReserveResult,
                    TradeWorkflowSchemas.ReserveResultVersion,
                    TradeCompensationActions.ReleaseBuyerReservation,
                    SagaFailurePolicy.Release),
                new WorkflowStepDefinition(
                    TradeStepIds.SellerReserve,
                    TradeStepKinds.ReserveInventory,
                    "Seller inventory reserve",
                    sellerReserveKey.Value,
                    TradeWorkflowSchemas.StepInput,
                    TradeWorkflowSchemas.StepInputVersion,
                    inputPayload,
                    TradeWorkflowSchemas.ReserveResult,
                    TradeWorkflowSchemas.ReserveResultVersion,
                    TradeCompensationActions.ReleaseSellerReservation,
                    SagaFailurePolicy.Release),
                new WorkflowStepDefinition(
                    TradeStepIds.Delivery,
                    TradeStepKinds.ExternalDelivery,
                    "External delivery request",
                    deliveryKey.Value,
                    TradeWorkflowSchemas.StepInput,
                    TradeWorkflowSchemas.StepInputVersion,
                    inputPayload,
                    TradeWorkflowSchemas.DeliveryResult,
                    TradeWorkflowSchemas.DeliveryResultVersion,
                    TradeCompensationActions.CancelDelivery,
                    SagaFailurePolicy.Compensate),
                new WorkflowStepDefinition(
                    TradeStepIds.CommitBuyer,
                    TradeStepKinds.CommitInventory,
                    "Commit buyer reservation",
                    commitBuyerKey.Value,
                    TradeWorkflowSchemas.StepInput,
                    TradeWorkflowSchemas.StepInputVersion,
                    inputPayload,
                    TradeWorkflowSchemas.CommitResult,
                    TradeWorkflowSchemas.CommitResultVersion,
                    TradeCompensationActions.ReverseBuyerCommit,
                    SagaFailurePolicy.Compensate),
                new WorkflowStepDefinition(
                    TradeStepIds.CommitSeller,
                    TradeStepKinds.CommitInventory,
                    "Commit seller reservation",
                    commitSellerKey.Value,
                    TradeWorkflowSchemas.StepInput,
                    TradeWorkflowSchemas.StepInputVersion,
                    inputPayload,
                    TradeWorkflowSchemas.CommitResult,
                    TradeWorkflowSchemas.CommitResultVersion,
                    TradeCompensationActions.ReverseSellerCommit,
                    SagaFailurePolicy.Compensate),
                new WorkflowStepDefinition(
                    TradeStepIds.TradeCompleted,
                    TradeStepKinds.EmitTradeCompleted,
                    "Emit TradeCompleted outbox",
                    completedKey.Value,
                    TradeWorkflowSchemas.StepInput,
                    TradeWorkflowSchemas.StepInputVersion,
                    inputPayload,
                    TradeWorkflowSchemas.CompletedResult,
                    TradeWorkflowSchemas.CompletedResultVersion,
                    TradeCompensationActions.RetractTradeCompleted,
                    SagaFailurePolicy.Compensate),
            ];

            WorkflowPlan plan = new(
                value.WorkflowId,
                value.BuyerInventory.World,
                TradeWorkflowSchemas.Definition,
                TradeWorkflowSchemas.DefinitionVersion,
                new SagaWorkflowPolicy(SagaFailurePolicy.Compensate, SagaFailureAction.Compensate),
                new ReadOnlyCollection<WorkflowStepDefinition>(steps));
            return Result<WorkflowPlan>.Success(plan);
        }

        /// <summary>Starts a trade workflow instance; expected version must be zero for a new workflow.</summary>
        public Result<WorkflowSnapshot> Start(TradeRequest? request, long expectedVersion = 0)
        {
            Result<WorkflowPlan> plan = BuildPlan(request);
            return plan.IsSuccess
                ? _coordinator.Start(plan.Value, expectedVersion)
                : Result<WorkflowSnapshot>.Failure(plan.Error);
        }

        /// <summary>Advances the trade workflow by one step attempt.</summary>
        public Result<WorkflowSnapshot> Advance(WorkflowId workflowId, long expectedVersion)
        {
            return _coordinator.Advance(workflowId, expectedVersion);
        }

        /// <summary>Drives the trade workflow until it completes, awaits a receipt, or fails.</summary>
        public Result<WorkflowSnapshot> RunToCompletion(WorkflowId workflowId, long expectedVersion)
        {
            return _coordinator.RunToCompletion(workflowId, expectedVersion);
        }

        /// <summary>Applies an external delivery receipt to the delivery step idempotently.</summary>
        public Result<WorkflowSnapshot> ApplyDeliveryReceipt(
            WorkflowId workflowId,
            long expectedVersion,
            ExternalReceipt? receipt)
        {
            return _coordinator.RecordReceipt(workflowId, TradeStepIds.Delivery, expectedVersion, receipt);
        }

        /// <summary>Retries pending compensation actions after a compensation failure.</summary>
        public Result<WorkflowSnapshot> RetryCompensation(WorkflowId workflowId, long expectedVersion)
        {
            return _coordinator.RetryCompensation(workflowId, expectedVersion);
        }

        /// <summary>Reads an immutable trade workflow snapshot.</summary>
        public Result<WorkflowSnapshot> ReadSnapshot(WorkflowId workflowId)
        {
            return _coordinator.ReadSnapshot(workflowId);
        }

        private static Result<Unit> RegisterExecutors(
            SagaCoordinator coordinator,
            IInventoryService inventories,
            ITradeCompensationLedger ledger)
        {
            Result<Unit> registered = coordinator.RegisterStepExecutor(
                TradeStepKinds.ReserveInventory,
                new TradeReserveStepExecutor(inventories, ledger));
            if (!registered.IsSuccess)
            {
                return registered;
            }

            registered = coordinator.RegisterCompensationExecutor(
                TradeStepKinds.ReserveInventory,
                new TradeReserveCompensationExecutor(inventories, ledger));
            if (!registered.IsSuccess)
            {
                return registered;
            }

            registered = coordinator.RegisterStepExecutor(
                TradeStepKinds.ExternalDelivery,
                new TradeDeliveryStepExecutor());
            if (!registered.IsSuccess)
            {
                return registered;
            }

            registered = coordinator.RegisterCompensationExecutor(
                TradeStepKinds.ExternalDelivery,
                new TradeDeliveryCompensationExecutor());
            if (!registered.IsSuccess)
            {
                return registered;
            }

            registered = coordinator.RegisterStepExecutor(
                TradeStepKinds.CommitInventory,
                new TradeCommitStepExecutor(inventories));
            if (!registered.IsSuccess)
            {
                return registered;
            }

            registered = coordinator.RegisterCompensationExecutor(
                TradeStepKinds.CommitInventory,
                new TradeCommitCompensationExecutor(inventories, ledger));
            if (!registered.IsSuccess)
            {
                return registered;
            }

            registered = coordinator.RegisterStepExecutor(
                TradeStepKinds.EmitTradeCompleted,
                new TradeCompletedStepExecutor());
            if (!registered.IsSuccess)
            {
                return registered;
            }

            return coordinator.RegisterCompensationExecutor(
                TradeStepKinds.EmitTradeCompleted,
                new TradeCompletedCompensationExecutor());
        }

        private static Result<TradeRequest> DecodeRequest(ReadOnlyMemory<byte> inputPayload)
        {
            return TradePayloads.DecodeTradeRequest(inputPayload);
        }

        private static bool TryGetReserveSide(WorkflowStepId stepId, out TradeSide side)
        {
            if (stepId == TradeStepIds.BuyerReserve)
            {
                side = TradeSide.Buyer;
                return true;
            }

            if (stepId == TradeStepIds.SellerReserve)
            {
                side = TradeSide.Seller;
                return true;
            }

            side = default;
            return false;
        }

        private static bool TryGetCommitSide(WorkflowStepId stepId, out TradeSide side)
        {
            if (stepId == TradeStepIds.CommitBuyer)
            {
                side = TradeSide.Buyer;
                return true;
            }

            if (stepId == TradeStepIds.CommitSeller)
            {
                side = TradeSide.Seller;
                return true;
            }

            side = default;
            return false;
        }

        private static WorkflowStepId ReserveStepId(TradeSide side)
        {
            return side == TradeSide.Buyer ? TradeStepIds.BuyerReserve : TradeStepIds.SellerReserve;
        }

        private static WorkflowStepId CommitStepId(TradeSide side)
        {
            return side == TradeSide.Buyer ? TradeStepIds.CommitBuyer : TradeStepIds.CommitSeller;
        }

        private static ObjectRef InventoryFor(TradeRequest request, TradeSide side)
        {
            return side == TradeSide.Buyer ? request.BuyerInventory : request.SellerInventory;
        }

        private static ItemStackKey StackFor(TradeRequest request, TradeSide side)
        {
            return side == TradeSide.Buyer ? request.BuyerStack : request.SellerStack;
        }

        private static Fixed64 QuantityFor(TradeRequest request, TradeSide side)
        {
            return side == TradeSide.Buyer ? request.BuyerQuantity : request.SellerQuantity;
        }

        private static long ExpectedVersionFor(TradeRequest request, TradeSide side)
        {
            return side == TradeSide.Buyer ? request.BuyerExpectedVersion : request.SellerExpectedVersion;
        }

        private static WorkflowStepRecord? FindStep(IReadOnlyList<WorkflowStepRecord> steps, WorkflowStepId stepId)
        {
            for (int index = 0; index < steps.Count; index++)
            {
                if (steps[index].StepId == stepId)
                {
                    return steps[index];
                }
            }

            return null;
        }

        private static CompensationActionId ReserveCompensationAction(TradeSide side)
        {
            return side == TradeSide.Buyer
                ? TradeCompensationActions.ReleaseBuyerReservation
                : TradeCompensationActions.ReleaseSellerReservation;
        }

        private sealed class TradeReserveStepExecutor : ISagaStepExecutor
        {
            private readonly IInventoryService _inventories;
            private readonly ITradeCompensationLedger _ledger;

            public TradeReserveStepExecutor(IInventoryService inventories, ITradeCompensationLedger ledger)
            {
                _inventories = inventories;
                _ledger = ledger;
            }

            public Result<Unit> Prepare(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<Unit>.Failure(decoded.Error);
                }

                if (!TryGetReserveSide(context.StepId, out TradeSide side))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Step id is not a reserve step."));
                }

                ObjectRef inventory = InventoryFor(decoded.Value, side);
                ItemStackKey stack = StackFor(decoded.Value, side);
                Fixed64 quantity = QuantityFor(decoded.Value, side);
                long expectedVersion = ExpectedVersionFor(decoded.Value, side);
                Result<InventorySnapshot> snapshot = _inventories.Read(inventory);
                if (!snapshot.IsSuccess)
                {
                    return Result<Unit>.Failure(snapshot.Error);
                }

                if (snapshot.Value.Version != expectedVersion)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        InventoryErrorReasons.ExpectedVersionMismatch));
                }

                Fixed64 onHand = Fixed64.Zero;
                Fixed64 reserved = Fixed64.Zero;
                foreach (InventoryItemBalance balance in snapshot.Value.Items)
                {
                    if (balance.Stack == stack)
                    {
                        onHand = balance.OnHand;
                        reserved = balance.Reserved;
                        break;
                    }
                }

                long available = onHand.Raw - reserved.Raw;
                if (available < quantity.Raw)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DomainRejected,
                        InventoryErrorReasons.InsufficientAvailable));
                }

                return Result<Unit>.Success(Unit.Value);
            }

            public Result<SagaStepReserveResult> Reserve(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<SagaStepReserveResult>.Failure(decoded.Error);
                }

                if (!TryGetReserveSide(context.StepId, out TradeSide side))
                {
                    return Result<SagaStepReserveResult>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Step id is not a reserve step."));
                }

                Result<IdempotencyKey> reserveKey = SagaIdempotency.Derive(context.IdempotencyKey, "reserve");
                if (!reserveKey.IsSuccess)
                {
                    return Result<SagaStepReserveResult>.Failure(reserveKey.Error);
                }

                TradeRequest request = decoded.Value;
                Result<ReservationToken> reserved = _inventories.Reserve(
                    InventoryFor(request, side),
                    StackFor(request, side),
                    QuantityFor(request, side),
                    ExpectedVersionFor(request, side),
                    request.ReservationExpiryTick,
                    reserveKey.Value);
                return reserved.IsSuccess
                    ? Result<SagaStepReserveResult>.Success(new SagaStepReserveResult(reserved.Value))
                    : Result<SagaStepReserveResult>.Failure(reserved.Error);
            }

            public Result<SagaStepCommitResult> Commit(in SagaStepContext context)
            {
                if (context.Reservation is not ReservationToken token)
                {
                    return Result<SagaStepCommitResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Reserve step commit requires a reservation token."));
                }

                return Result<SagaStepCommitResult>.Success(new SagaStepCommitResult(
                    StableIdDerivation.Encode(token.Value),
                    false,
                    Array.Empty<SagaOutboxIntent>()));
            }

            public Result<SagaStepReleaseResult> Release(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<SagaStepReleaseResult>.Failure(decoded.Error);
                }

                if (!TryGetReserveSide(context.StepId, out TradeSide side))
                {
                    return Result<SagaStepReleaseResult>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Step id is not a reserve step."));
                }

                if (context.Reservation is not ReservationToken token)
                {
                    return Result<SagaStepReleaseResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Reserve step release requires a reservation token."));
                }

                Result<IdempotencyKey> releaseKey = SagaIdempotency.Derive(context.IdempotencyKey, "release");
                Result<IdempotencyKey> ledgerKey = SagaIdempotency.Derive(context.IdempotencyKey, "release-ledger");
                if (!releaseKey.IsSuccess || !ledgerKey.IsSuccess)
                {
                    return Result<SagaStepReleaseResult>.Failure(
                        !releaseKey.IsSuccess ? releaseKey.Error : ledgerKey.Error);
                }

                TradeRequest request = decoded.Value;
                Result<TradeCompensationOutcome> outcome = TradeCompensationSupport.ReleaseReservation(
                    _inventories,
                    _ledger,
                    context.WorkflowId,
                    context.StepId,
                    context.CompensationActionId,
                    InventoryFor(request, side),
                    StackFor(request, side),
                    QuantityFor(request, side),
                    token,
                    releaseKey.Value,
                    ledgerKey.Value,
                    context.Tick);
                return outcome.IsSuccess
                    ? Result<SagaStepReleaseResult>.Success(new SagaStepReleaseResult(
                        outcome.Value.LedgerSequence,
                        outcome.Value.OutboxIntents))
                    : Result<SagaStepReleaseResult>.Failure(outcome.Error);
            }
        }

        private sealed class TradeReserveCompensationExecutor : ISagaCompensationExecutor
        {
            private readonly IInventoryService _inventories;
            private readonly ITradeCompensationLedger _ledger;

            public TradeReserveCompensationExecutor(IInventoryService inventories, ITradeCompensationLedger ledger)
            {
                _inventories = inventories;
                _ledger = ledger;
            }

            public Result<SagaStepCompensationResult> Compensate(in SagaCompensationContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<SagaStepCompensationResult>.Failure(decoded.Error);
                }

                if (!TryGetReserveSide(context.StepId, out TradeSide side))
                {
                    return Result<SagaStepCompensationResult>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Step id is not a reserve step."));
                }

                WorkflowStepRecord? commitStep = FindStep(context.Steps, CommitStepId(side));
                if (commitStep is not null &&
                    commitStep.State is WorkflowStepState.Committed or WorkflowStepState.Compensated)
                {
                    return Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                        ReadOnlyMemory<byte>.Empty,
                        null,
                        Array.Empty<SagaOutboxIntent>()));
                }

                if (context.Reservation is not ReservationToken token)
                {
                    return Result<SagaStepCompensationResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Reserve compensation requires a reservation token."));
                }

                Result<IdempotencyKey> releaseKey = SagaIdempotency.Derive(context.IdempotencyKey, "compensate-release");
                if (!releaseKey.IsSuccess)
                {
                    return Result<SagaStepCompensationResult>.Failure(releaseKey.Error);
                }

                TradeRequest request = decoded.Value;
                ObjectRef inventory = InventoryFor(request, side);
                ItemStackKey stack = StackFor(request, side);
                Fixed64 quantity = QuantityFor(request, side);
                Result<TradeCompensationOutcome> released = TradeCompensationSupport.ReleaseReservation(
                    _inventories,
                    _ledger,
                    context.WorkflowId,
                    context.StepId,
                    context.CompensationActionId,
                    inventory,
                    stack,
                    quantity,
                    token,
                    releaseKey.Value,
                    context.CompensationIdempotencyKey,
                    context.Tick);
                if (!released.IsSuccess &&
                    string.Equals(
                        released.Error.Message,
                        InventoryErrorReasons.ReservationAlreadyCommitted,
                        StringComparison.Ordinal))
                {
                    Result<TradeCompensationOutcome> reversed = TradeCompensationSupport.RecordReverseCommit(
                        _ledger,
                        context.WorkflowId,
                        context.StepId,
                        context.CompensationActionId,
                        inventory,
                        stack,
                        quantity,
                        token,
                        context.CompensationIdempotencyKey,
                        context.Tick);
                    return reversed.IsSuccess
                        ? Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                            ReadOnlyMemory<byte>.Empty,
                            reversed.Value.LedgerSequence,
                            reversed.Value.OutboxIntents))
                        : Result<SagaStepCompensationResult>.Failure(reversed.Error);
                }

                return released.IsSuccess
                    ? Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                        ReadOnlyMemory<byte>.Empty,
                        released.Value.LedgerSequence,
                        released.Value.OutboxIntents))
                    : Result<SagaStepCompensationResult>.Failure(released.Error);
            }
        }

        private sealed class TradeDeliveryStepExecutor : ISagaStepExecutor
        {
            public Result<Unit> Prepare(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                return decoded.IsSuccess
                    ? Result<Unit>.Success(Unit.Value)
                    : Result<Unit>.Failure(decoded.Error);
            }

            public Result<SagaStepReserveResult> Reserve(in SagaStepContext context)
            {
                _ = context;
                return Result<SagaStepReserveResult>.Success(new SagaStepReserveResult(null));
            }

            public Result<SagaStepCommitResult> Commit(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(decoded.Error);
                }

                Result<byte[]> payload = TradePayloads.EncodeDeliveryRequested(decoded.Value);
                if (!payload.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(payload.Error);
                }

                SagaOutboxIntent intent = new(
                    TradeEventTypes.DeliveryRequested,
                    TradeWorkflowSchemas.DeliveryRequested,
                    TradeWorkflowSchemas.DeliveryRequestedVersion,
                    TradeOutboxRouting.Economy,
                    TradeOutboxRouting.Delivery,
                    new ReadOnlyMemory<byte>(payload.Value.ToArray()));
                return Result<SagaStepCommitResult>.Success(new SagaStepCommitResult(
                    new ReadOnlyMemory<byte>(payload.Value.ToArray()),
                    true,
                    Array.AsReadOnly(new[] { intent })));
            }

            public Result<SagaStepReleaseResult> Release(in SagaStepContext context)
            {
                _ = context;
                return Result<SagaStepReleaseResult>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "External delivery step requires compensation rather than release."));
            }
        }

        private sealed class TradeDeliveryCompensationExecutor : ISagaCompensationExecutor
        {
            public Result<SagaStepCompensationResult> Compensate(in SagaCompensationContext context)
            {
                if (context.RequestOutboxId is not OutboxId requestOutboxId)
                {
                    return Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                        ReadOnlyMemory<byte>.Empty,
                        null,
                        Array.Empty<SagaOutboxIntent>()));
                }

                TradeDeliveryCancelledPayload payload = new(
                    context.WorkflowId,
                    context.StepId,
                    requestOutboxId);
                Result<byte[]> encoded = TradePayloads.EncodeDeliveryCancelled(payload);
                if (!encoded.IsSuccess)
                {
                    return Result<SagaStepCompensationResult>.Failure(encoded.Error);
                }

                SagaOutboxIntent intent = new(
                    TradeEventTypes.DeliveryCancelled,
                    TradeWorkflowSchemas.DeliveryCancelled,
                    TradeWorkflowSchemas.DeliveryCancelledVersion,
                    TradeOutboxRouting.Economy,
                    TradeOutboxRouting.Delivery,
                    encoded.Value);
                return Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                    ReadOnlyMemory<byte>.Empty,
                    null,
                    Array.AsReadOnly(new[] { intent })));
            }
        }

        private sealed class TradeCommitStepExecutor : ISagaStepExecutor
        {
            private readonly IInventoryService _inventories;

            public TradeCommitStepExecutor(IInventoryService inventories)
            {
                _inventories = inventories;
            }

            public Result<Unit> Prepare(in SagaStepContext context)
            {
                Result<ReservationLookup> lookup = ResolveReservation(context);
                return lookup.IsSuccess
                    ? Result<Unit>.Success(Unit.Value)
                    : Result<Unit>.Failure(lookup.Error);
            }

            public Result<SagaStepReserveResult> Reserve(in SagaStepContext context)
            {
                _ = context;
                return Result<SagaStepReserveResult>.Success(new SagaStepReserveResult(null));
            }

            public Result<SagaStepCommitResult> Commit(in SagaStepContext context)
            {
                Result<ReservationLookup> lookup = ResolveReservation(context);
                if (!lookup.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(lookup.Error);
                }

                Result<IdempotencyKey> commitKey = SagaIdempotency.Derive(context.IdempotencyKey, "commit");
                if (!commitKey.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(commitKey.Error);
                }

                Result<Unit> committed = _inventories.CommitReservation(lookup.Value.Token, commitKey.Value);
                if (!committed.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(committed.Error);
                }

                return Result<SagaStepCommitResult>.Success(new SagaStepCommitResult(
                    StableIdDerivation.Encode(lookup.Value.Token.Value),
                    false,
                    Array.Empty<SagaOutboxIntent>()));
            }

            public Result<SagaStepReleaseResult> Release(in SagaStepContext context)
            {
                _ = context;
                return Result<SagaStepReleaseResult>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Commit step requires compensation rather than release."));
            }

            private static Result<ReservationLookup> ResolveReservation(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<ReservationLookup>.Failure(decoded.Error);
                }

                if (!TryGetCommitSide(context.StepId, out TradeSide side))
                {
                    return Result<ReservationLookup>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Step id is not a commit step."));
                }

                WorkflowStepRecord? reserveStep = FindStep(context.Steps, ReserveStepId(side));
                if (reserveStep is null || reserveStep.Reservation is not ReservationToken token)
                {
                    return Result<ReservationLookup>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Commit step requires a prior reserved step."));
                }

                if (reserveStep.State != WorkflowStepState.Committed)
                {
                    return Result<ReservationLookup>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Reserve step is not committed."));
                }

                return Result<ReservationLookup>.Success(new ReservationLookup(token));
            }

            private readonly record struct ReservationLookup(ReservationToken Token);
        }

        private sealed class TradeCommitCompensationExecutor : ISagaCompensationExecutor
        {
            private readonly IInventoryService _inventories;
            private readonly ITradeCompensationLedger _ledger;

            public TradeCommitCompensationExecutor(IInventoryService inventories, ITradeCompensationLedger ledger)
            {
                _inventories = inventories;
                _ledger = ledger;
            }

            public Result<SagaStepCompensationResult> Compensate(in SagaCompensationContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<SagaStepCompensationResult>.Failure(decoded.Error);
                }

                if (!TryGetCommitSide(context.StepId, out TradeSide side))
                {
                    return Result<SagaStepCompensationResult>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Step id is not a commit step."));
                }

                WorkflowStepRecord? reserveStep = FindStep(context.Steps, ReserveStepId(side));
                if (reserveStep is null || reserveStep.Reservation is not ReservationToken token)
                {
                    return Result<SagaStepCompensationResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Commit compensation requires the prior reservation token."));
                }

                WorkflowStepRecord? currentStep = FindStep(context.Steps, context.StepId);
                bool failedOwnCommit = currentStep is not null &&
                    currentStep.FailurePhase == SagaStepPhase.Commit &&
                    currentStep.LastError is not null;
                TradeRequest request = decoded.Value;
                ObjectRef inventory = InventoryFor(request, side);
                ItemStackKey stack = StackFor(request, side);
                Fixed64 quantity = QuantityFor(request, side);

                if (failedOwnCommit)
                {
                    Result<IdempotencyKey> releaseKey = SagaIdempotency.Derive(
                        context.IdempotencyKey,
                        "compensate-release");
                    if (!releaseKey.IsSuccess)
                    {
                        return Result<SagaStepCompensationResult>.Failure(releaseKey.Error);
                    }

                    Result<Unit> released = _inventories.ReleaseReservation(token, releaseKey.Value);
                    if (released.IsSuccess)
                    {
                        Result<TradeCompensationOutcome> recorded = TradeCompensationSupport.RecordReleaseCompensation(
                            _ledger,
                            context.WorkflowId,
                            context.StepId,
                            context.CompensationActionId,
                            inventory,
                            stack,
                            quantity,
                            token,
                            context.CompensationIdempotencyKey,
                            context.Tick);
                        return ToCompensationResult(recorded);
                    }

                    if (!string.Equals(
                        released.Error.Message,
                        InventoryErrorReasons.ReservationAlreadyCommitted,
                        StringComparison.Ordinal))
                    {
                        return Result<SagaStepCompensationResult>.Failure(released.Error);
                    }
                }

                Result<TradeCompensationOutcome> reversed = TradeCompensationSupport.RecordReverseCommit(
                    _ledger,
                    context.WorkflowId,
                    context.StepId,
                    context.CompensationActionId,
                    inventory,
                    stack,
                    quantity,
                    token,
                    context.CompensationIdempotencyKey,
                    context.Tick);
                return ToCompensationResult(reversed);
            }

            private static Result<SagaStepCompensationResult> ToCompensationResult(
                Result<TradeCompensationOutcome> outcome)
            {
                return outcome.IsSuccess
                    ? Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                        ReadOnlyMemory<byte>.Empty,
                        outcome.Value.LedgerSequence,
                        outcome.Value.OutboxIntents))
                    : Result<SagaStepCompensationResult>.Failure(outcome.Error);
            }
        }

        private sealed class TradeCompletedStepExecutor : ISagaStepExecutor
        {
            public Result<Unit> Prepare(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<Unit>.Failure(decoded.Error);
                }

                WorkflowStepRecord? buyerCommit = FindStep(context.Steps, TradeStepIds.CommitBuyer);
                WorkflowStepRecord? sellerCommit = FindStep(context.Steps, TradeStepIds.CommitSeller);
                if (buyerCommit is null ||
                    sellerCommit is null ||
                    buyerCommit.State != WorkflowStepState.Committed ||
                    sellerCommit.State != WorkflowStepState.Committed)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Trade completion requires both commit steps to be committed."));
                }

                return Result<Unit>.Success(Unit.Value);
            }

            public Result<SagaStepReserveResult> Reserve(in SagaStepContext context)
            {
                _ = context;
                return Result<SagaStepReserveResult>.Success(new SagaStepReserveResult(null));
            }

            public Result<SagaStepCommitResult> Commit(in SagaStepContext context)
            {
                Result<TradeRequest> decoded = DecodeRequest(context.InputPayload);
                if (!decoded.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(decoded.Error);
                }

                Result<byte[]> payload = TradePayloads.EncodeTradeCompleted(decoded.Value);
                if (!payload.IsSuccess)
                {
                    return Result<SagaStepCommitResult>.Failure(payload.Error);
                }

                SagaOutboxIntent intent = new(
                    TradeEventTypes.TradeCompleted,
                    TradeWorkflowSchemas.TradeCompleted,
                    TradeWorkflowSchemas.TradeCompletedVersion,
                    TradeOutboxRouting.Economy,
                    TradeOutboxRouting.Trade,
                    new ReadOnlyMemory<byte>(payload.Value.ToArray()));
                return Result<SagaStepCommitResult>.Success(new SagaStepCommitResult(
                    new ReadOnlyMemory<byte>(payload.Value.ToArray()),
                    false,
                    Array.AsReadOnly(new[] { intent })));
            }

            public Result<SagaStepReleaseResult> Release(in SagaStepContext context)
            {
                _ = context;
                return Result<SagaStepReleaseResult>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Trade completion step requires compensation rather than release."));
            }
        }

        private sealed class TradeCompletedCompensationExecutor : ISagaCompensationExecutor
        {
            public Result<SagaStepCompensationResult> Compensate(in SagaCompensationContext context)
            {
                _ = context;
                // Completion is the terminal step and only emits its outbox intent after its own logical commit
                // succeeds; a failed completion step therefore owns no persisted external side effect to reverse.
                return Result<SagaStepCompensationResult>.Success(new SagaStepCompensationResult(
                    ReadOnlyMemory<byte>.Empty,
                    null,
                    Array.Empty<SagaOutboxIntent>()));
            }
        }
    }
}
