using System.Collections.ObjectModel;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;

namespace Gsr.Domains.Economy.Contracts
{
    /// <summary>Lifecycle state of an inventory reservation.</summary>
    public enum ReservationState : byte
    {
        Reserved = 1,
        Committed = 2,
        Released = 3,
        Expired = 4,
    }

    /// <summary>Auditable inventory ledger operation kind.</summary>
    public enum InventoryLedgerOperation : byte
    {
        ReservationCreated = 1,
        ReservationCommitted = 2,
        ReservationReleased = 3,
        ReservationExpired = 4,
    }

    /// <summary>Idempotent inventory command kind remembered by the aggregate.</summary>
    public enum InventoryIdempotencyOperation : byte
    {
        Reserve = 1,
        CommitReservation = 2,
        ReleaseReservation = 3,
    }

    /// <summary>Lifecycle state of an inventory aggregate.</summary>
    public enum InventoryStatus : byte
    {
        Active = 1,
        Suspended = 2,
        Closed = 3,
    }

    /// <summary>
    /// Persisted reservation record. Ownership is established by the containing <see cref="InventoryState.Id"/>;
    /// <see cref="OwnerVersion"/> is the expected inventory version supplied when the reservation was created.
    /// </summary>
    public sealed record ItemReservation(
        ReservationToken Token,
        ItemStackKey Item,
        Fixed64 Quantity,
        long OwnerVersion,
        long ExpiryTick,
        IdempotencyKey IdempotencyKey,
        ReservationState State);

    /// <summary>
    /// Immutable ledger entry. <see cref="IdempotencyKey"/> is the idempotency key of the command that caused the
    /// entry (for automatic expiry it is the originating reservation creation key). <see cref="Reservation"/> is the
    /// owning reservation token when available.
    /// </summary>
    public sealed record LedgerEntry(
        long Sequence,
        InventoryLedgerOperation Operation,
        ItemStackKey Item,
        Fixed64 Quantity,
        IdempotencyKey IdempotencyKey,
        long Tick,
        ObjectRef Source,
        ReservationToken? Reservation = null);

    /// <summary>
    /// Persisted idempotency record used to rebuild the aggregate idempotency index exactly after restore.
    /// </summary>
    public sealed record InventoryIdempotencyRecord(
        IdempotencyKey Key,
        InventoryIdempotencyOperation Operation,
        ReservationToken? Token,
        ItemStackKey? Item,
        Fixed64 Quantity,
        long ExpectedVersion,
        long ExpiresAtTick,
        long ResultVersion);

    /// <summary>
    /// Explicit snapshot DTO for one inventory aggregate. Dictionaries and lists are exposed read-only and sealed
    /// copies are taken on restore; reservations retain token, item, owner version, expiry, state, and idempotency key.
    /// </summary>
    public sealed record InventoryState(
        ObjectRef Id,
        long Version,
        Fixed64 Capacity,
        IReadOnlyDictionary<ItemStackKey, Fixed64> OnHand,
        IReadOnlyDictionary<ItemStackKey, Fixed64> Reserved,
        IReadOnlyDictionary<ReservationToken, ItemReservation> Reservations,
        long LedgerSequence,
        IReadOnlyList<LedgerEntry> Ledger,
        InventoryStatus Status = InventoryStatus.Active,
        IReadOnlyList<InventoryIdempotencyRecord>? Idempotency = null);
}

namespace Gsr.Domains.Economy.Resources
{
    /// <summary>
    /// Immutable, sequence-validated append-only inventory ledger. Entries are never mutated or exposed as a mutable
    /// collection; replay only audits the existing entries and never commits reservations again.
    /// </summary>
    public sealed class ReservationLedger
    {
        private readonly LedgerEntry[] _entries;
        private readonly ReadOnlyCollection<LedgerEntry> _readOnlyEntries;

        private ReservationLedger(long sequence, LedgerEntry[] entries)
        {
            Sequence = sequence;
            _entries = entries;
            _readOnlyEntries = Array.AsReadOnly(entries);
        }

        /// <summary>Empty ledger with sequence zero.</summary>
        public static ReservationLedger Empty { get; } = new(0, []);

        /// <summary>Last assigned sequence number (zero for an empty ledger).</summary>
        public long Sequence { get; }

        /// <summary>Read-only view over immutable entries in ascending sequence order.</summary>
        public IReadOnlyList<LedgerEntry> Entries => _readOnlyEntries;

        /// <summary>Builds a ledger from persisted entries, enforcing contiguous strictly increasing sequences.</summary>
        internal static Result<ReservationLedger> Restore(long ledgerSequence, IReadOnlyList<LedgerEntry>? entries)
        {
            if (entries is null)
            {
                return Failure("Inventory ledger entries are missing.");
            }

            if (ledgerSequence < 0)
            {
                return Failure("Inventory ledger sequence cannot be negative.");
            }

            if (entries.Count == 0)
            {
                return ledgerSequence == 0
                    ? Result<ReservationLedger>.Success(Empty)
                    : Failure("Inventory ledger sequence does not match the empty ledger.");
            }

            if (ledgerSequence != entries.Count)
            {
                return Failure("Inventory ledger sequence does not match the entry count.");
            }

            LedgerEntry[] copied = new LedgerEntry[entries.Count];
            for (int index = 0; index < entries.Count; index++)
            {
                LedgerEntry? entry = entries[index];
                if (entry is null)
                {
                    return Failure("Inventory ledger contains a null entry.");
                }

                long expectedSequence = index + 1L;
                if (entry.Sequence != expectedSequence)
                {
                    return Failure("Inventory ledger sequence is not contiguous and strictly increasing.");
                }

                Result<Unit> validation = ValidateEntry(entry);
                if (!validation.IsSuccess)
                {
                    return Result<ReservationLedger>.Failure(validation.Error);
                }

                copied[index] = entry;
            }

            return Result<ReservationLedger>.Success(new ReservationLedger(ledgerSequence, copied));
        }

        /// <summary>Audits the ledger without changing aggregate state or re-applying any operation.</summary>
        public Result<IReadOnlyList<LedgerEntry>> Replay()
        {
            Result<Unit> validation = Validate();
            if (!validation.IsSuccess)
            {
                return Result<IReadOnlyList<LedgerEntry>>.Failure(validation.Error);
            }

            return Result<IReadOnlyList<LedgerEntry>>.Success(_readOnlyEntries);
        }

        /// <summary>Validates ledger invariants without mutating state.</summary>
        public Result<Unit> Validate()
        {
            if (Sequence < 0 || Sequence != _entries.Length)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Inventory ledger sequence invariants are broken."));
            }

            long expectedSequence = 1;
            foreach (LedgerEntry entry in _entries)
            {
                if (entry.Sequence != expectedSequence)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Inventory ledger sequence is not contiguous and strictly increasing."));
                }

                Result<Unit> validation = ValidateEntry(entry);
                if (!validation.IsSuccess)
                {
                    return validation;
                }

                expectedSequence++;
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal Result<ReservationLedger> Append(
            InventoryLedgerOperation operation,
            ItemStackKey item,
            Fixed64 quantity,
            IdempotencyKey idempotencyKey,
            long tick,
            ObjectRef source,
            ReservationToken? reservation,
            out LedgerEntry entry)
        {
            entry = null!;
            if (Sequence == long.MaxValue)
            {
                return Failure("Inventory ledger sequence overflow.");
            }

            Result<Unit> itemValidation = InventoryContractValidation.ValidateStack(item, nameof(item));
            if (!itemValidation.IsSuccess)
            {
                return Result<ReservationLedger>.Failure(itemValidation.Error);
            }

            Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(idempotencyKey, nameof(idempotencyKey));
            if (!keyValidation.IsSuccess)
            {
                return Result<ReservationLedger>.Failure(keyValidation.Error);
            }

            Result<Unit> sourceValidation = InventoryContractValidation.ValidateObjectRef(source, nameof(source));
            if (!sourceValidation.IsSuccess)
            {
                return Result<ReservationLedger>.Failure(sourceValidation.Error);
            }

            if (quantity.Raw <= 0)
            {
                return Failure("Inventory ledger quantity must be positive.");
            }

            if (tick < 0)
            {
                return Failure("Inventory ledger tick cannot be negative.");
            }

            if (!IsDefinedOperation(operation))
            {
                return Failure("Inventory ledger operation is undefined.");
            }

            if (reservation is ReservationToken token && token.Value.IsEmpty)
            {
                return Failure("Inventory ledger reservation token cannot be empty.");
            }

            long nextSequence = Sequence + 1;
            LedgerEntry appended = new(
                nextSequence,
                operation,
                item,
                quantity,
                idempotencyKey,
                tick,
                source,
                reservation);
            LedgerEntry[] nextEntries = new LedgerEntry[_entries.Length + 1];
            Array.Copy(_entries, nextEntries, _entries.Length);
            nextEntries[^1] = appended;
            entry = appended;
            return Result<ReservationLedger>.Success(new ReservationLedger(nextSequence, nextEntries));
        }

        internal static Result<Unit> ValidateEntry(LedgerEntry? entry)
        {
            if (entry is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory ledger entry is null."));
            }

            Result<Unit> operationValidation = ValidateOperation(entry.Operation);
            if (!operationValidation.IsSuccess)
            {
                return operationValidation;
            }

            Result<Unit> itemValidation = InventoryContractValidation.ValidateStack(entry.Item, nameof(entry.Item));
            if (!itemValidation.IsSuccess)
            {
                return itemValidation;
            }

            Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(entry.IdempotencyKey, nameof(entry.IdempotencyKey));
            if (!keyValidation.IsSuccess)
            {
                return keyValidation;
            }

            Result<Unit> sourceValidation = InventoryContractValidation.ValidateObjectRef(entry.Source, nameof(entry.Source));
            if (!sourceValidation.IsSuccess)
            {
                return sourceValidation;
            }

            if (entry.Sequence <= 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory ledger entry sequence must be positive."));
            }

            if (entry.Quantity.Raw <= 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory ledger entry quantity must be positive."));
            }

            if (entry.Tick < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory ledger entry tick cannot be negative."));
            }

            if (entry.Reservation is ReservationToken token && token.Value.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory ledger entry reservation token cannot be empty."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateOperation(InventoryLedgerOperation operation)
        {
            return IsDefinedOperation(operation)
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory ledger operation is undefined."));
        }

        private static bool IsDefinedOperation(InventoryLedgerOperation operation)
        {
            return operation is InventoryLedgerOperation.ReservationCreated
                or InventoryLedgerOperation.ReservationCommitted
                or InventoryLedgerOperation.ReservationReleased
                or InventoryLedgerOperation.ReservationExpired;
        }

        private static Result<ReservationLedger> Failure(string message)
        {
            return Result<ReservationLedger>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
        }
    }
}
