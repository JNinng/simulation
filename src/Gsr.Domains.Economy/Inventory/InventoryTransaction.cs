using System.Collections.ObjectModel;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Events.Contracts;

namespace Gsr.Domains.Economy.Contracts
{
    /// <summary>Stable schema identifiers and versions for inventory commands and events.</summary>
    public static class InventoryCommandSchemas
    {
        public static SchemaId ReserveInventory { get; } = new("gsr.economy.reserve-inventory");
        public const int ReserveInventoryVersion = 1;

        public static SchemaId CommitInventoryReservation { get; } = new("gsr.economy.commit-inventory-reservation");
        public const int CommitInventoryReservationVersion = 1;

        public static SchemaId ReleaseInventoryReservation { get; } = new("gsr.economy.release-inventory-reservation");
        public const int ReleaseInventoryReservationVersion = 1;
    }

    /// <summary>Stable schema identifiers and versions for inventory event intents.</summary>
    public static class InventoryEventSchemas
    {
        public static SchemaId InventoryChanged { get; } = new("gsr.economy.inventory-changed");
        public const int InventoryChangedVersion = 1;
    }

    /// <summary>Strongly typed command requesting a reservation on an inventory aggregate.</summary>
    public sealed record ReserveInventoryCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        ObjectRef Inventory,
        ItemStackKey Stack,
        Fixed64 Quantity,
        long ExpectedVersion,
        long ExpiresAtTick,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>Strongly typed command committing an existing reservation.</summary>
    public sealed record CommitInventoryReservationCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        ObjectRef Inventory,
        ReservationToken Token,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>Strongly typed command releasing an existing reservation.</summary>
    public sealed record ReleaseInventoryReservationCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        ObjectRef Inventory,
        ReservationToken Token,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>
    /// Immutable event intent emitted only after the owning transaction commits. It is a typed DTO and is never
    /// published statically by the economy assembly.
    /// </summary>
    public sealed record InventoryChanged(
        ObjectRef Inventory,
        long NewVersion,
        ItemStackKey Item,
        Fixed64 OnHandDelta,
        Fixed64 ReservedDelta,
        Fixed64 OnHand,
        Fixed64 Reserved,
        InventoryLedgerOperation Operation,
        ReservationToken? Reservation,
        CausalityId Causality) : IGameEvent
    {
        public EventTypeId TypeId => new("gsr.economy.inventory-changed");
    }
}

namespace Gsr.Domains.Economy.Inventory
{
    /// <summary>
    /// Registry-backed implementation of the public inventory service contract. It routes reservations to their
    /// owning aggregate by token, supplies the logical tick from <see cref="IInventoryTickSource"/>, and never reads
    /// wall-clock time.
    /// </summary>
    public sealed class InventoryService : IInventoryService
    {
        private readonly object _gate = new();
        private readonly IDefinitionProvider _definitions;
        private readonly IInventoryTickSource _tickSource;
        private readonly SortedDictionary<ObjectRef, InventoryAggregate> _inventories =
            new(ObjectRefComparer.Instance);
        private readonly Dictionary<ReservationToken, ObjectRef> _tokenOwners = new();

        public InventoryService(IDefinitionProvider definitions, IInventoryTickSource tickSource)
        {
            ArgumentNullException.ThrowIfNull(definitions);
            ArgumentNullException.ThrowIfNull(tickSource);
            _definitions = definitions;
            _tickSource = tickSource;
        }

        /// <summary>Creates and registers a new inventory aggregate.</summary>
        public Result<InventoryAggregate> CreateInventory(
            ObjectRef inventory,
            Fixed64 capacity,
            IReadOnlyList<InventoryItemBalance>? initialItems = null,
            long initialVersion = 0)
        {
            Result<InventoryAggregate> created = InventoryAggregate.Create(
                inventory,
                capacity,
                _definitions,
                initialItems,
                initialVersion);
            if (!created.IsSuccess)
            {
                return created;
            }

            Result<Unit> registered = RegisterInventory(created.Value);
            if (!registered.IsSuccess)
            {
                return Result<InventoryAggregate>.Failure(registered.Error);
            }

            return created;
        }

        /// <summary>Registers an existing aggregate and rebuilds the token ownership index.</summary>
        public Result<Unit> RegisterInventory(InventoryAggregate aggregate)
        {
            if (aggregate is null)
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Inventory aggregate is required."));
            }

            InventoryState state = aggregate.ExportState();
            lock (_gate)
            {
                if (_inventories.ContainsKey(state.Id))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Inventory is already registered."));
                }

                foreach (ReservationToken token in state.Reservations.Keys)
                {
                    if (_tokenOwners.ContainsKey(token))
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.DuplicateIdentity,
                            InventoryErrorReasons.DuplicateReservationToken,
                            "Reservation token is already owned by another registered inventory."));
                    }
                }

                _inventories[state.Id] = aggregate;
                foreach (ReservationToken token in state.Reservations.Keys)
                {
                    _tokenOwners[token] = state.Id;
                }

                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>Restores an aggregate from a persisted DTO and registers it with this service.</summary>
        public Result<InventoryAggregate> RestoreInventory(InventoryState? state)
        {
            Result<InventoryAggregate> restored = InventoryAggregate.Restore(state, _definitions);
            if (!restored.IsSuccess)
            {
                return restored;
            }

            Result<Unit> registered = RegisterInventory(restored.Value);
            if (!registered.IsSuccess)
            {
                return Result<InventoryAggregate>.Failure(registered.Error);
            }

            return restored;
        }

        public Result<InventorySnapshot> Read(ObjectRef inventory)
        {
            lock (_gate)
            {
                if (!_inventories.TryGetValue(inventory, out InventoryAggregate? aggregate))
                {
                    return Result<InventorySnapshot>.Failure(InventoryNotFound());
                }

                return Result<InventorySnapshot>.Success(aggregate.ReadSnapshot());
            }
        }

        public Result<ReservationToken> Reserve(
            ObjectRef inventory,
            ItemStackKey stack,
            Fixed64 quantity,
            long expectedVersion,
            long expiresAtTick,
            IdempotencyKey key)
        {
            lock (_gate)
            {
                if (!_inventories.TryGetValue(inventory, out InventoryAggregate? aggregate))
                {
                    return Result<ReservationToken>.Failure(InventoryNotFound());
                }

                long currentTick = _tickSource.CurrentTick;
                Result<ReservationToken> result = aggregate.Reserve(
                    stack,
                    quantity,
                    expectedVersion,
                    expiresAtTick,
                    key,
                    currentTick);
                if (!result.IsSuccess)
                {
                    return result;
                }

                _tokenOwners[result.Value] = inventory;
                return result;
            }
        }

        public Result<Unit> CommitReservation(ReservationToken token, IdempotencyKey key)
        {
            lock (_gate)
            {
                return CommitReservationCore(null, token, key);
            }
        }

        /// <summary>Commits a reservation while asserting it belongs to the specified inventory.</summary>
        public Result<Unit> CommitReservation(ObjectRef inventory, ReservationToken token, IdempotencyKey key)
        {
            lock (_gate)
            {
                return CommitReservationCore(inventory, token, key);
            }
        }

        public Result<Unit> ReleaseReservation(ReservationToken token, IdempotencyKey key)
        {
            lock (_gate)
            {
                return ReleaseReservationCore(null, token, key);
            }
        }

        /// <summary>Releases a reservation while asserting it belongs to the specified inventory.</summary>
        public Result<Unit> ReleaseReservation(ObjectRef inventory, ReservationToken token, IdempotencyKey key)
        {
            lock (_gate)
            {
                return ReleaseReservationCore(inventory, token, key);
            }
        }

        /// <summary>Expires due reservations in every registered inventory using the injected logical tick source.</summary>
        public Result<IReadOnlyList<ReservationToken>> ExpireDue()
        {
            return ExpireDue(_tickSource.CurrentTick);
        }

        /// <summary>Expires due reservations in every registered inventory at an explicit logical tick.</summary>
        public Result<IReadOnlyList<ReservationToken>> ExpireDue(long currentTick)
        {
            if (currentTick < 0)
            {
                return Result<IReadOnlyList<ReservationToken>>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            lock (_gate)
            {
                List<ReservationToken> expired = [];
                foreach (InventoryAggregate aggregate in _inventories.Values)
                {
                    Result<IReadOnlyList<ReservationToken>> result = aggregate.ExpireDue(currentTick);
                    if (!result.IsSuccess)
                    {
                        return Result<IReadOnlyList<ReservationToken>>.Failure(result.Error);
                    }

                    expired.AddRange(result.Value);
                }

                return Result<IReadOnlyList<ReservationToken>>.Success(
                    new ReadOnlyCollection<ReservationToken>(expired));
            }
        }

        /// <summary>Audits the aggregate ledger without mutating state.</summary>
        public Result<IReadOnlyList<LedgerEntry>> ReplayLedger(ObjectRef inventory)
        {
            lock (_gate)
            {
                if (!_inventories.TryGetValue(inventory, out InventoryAggregate? aggregate))
                {
                    return Result<IReadOnlyList<LedgerEntry>>.Failure(InventoryNotFound());
                }

                return aggregate.ReplayLedger();
            }
        }

        /// <summary>Exports the persistence DTO for a registered inventory.</summary>
        public Result<InventoryState> ExportState(ObjectRef inventory)
        {
            lock (_gate)
            {
                if (!_inventories.TryGetValue(inventory, out InventoryAggregate? aggregate))
                {
                    return Result<InventoryState>.Failure(InventoryNotFound());
                }

                return Result<InventoryState>.Success(aggregate.ExportState());
            }
        }

        /// <summary>Reads one reservation, enforcing inventory ownership when specified.</summary>
        public Result<ItemReservation> GetReservation(ObjectRef inventory, ReservationToken token)
        {
            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(token, nameof(token));
            if (!tokenValidation.IsSuccess)
            {
                return Result<ItemReservation>.Failure(tokenValidation.Error);
            }

            lock (_gate)
            {
                if (!_inventories.TryGetValue(inventory, out InventoryAggregate? aggregate))
                {
                    return Result<ItemReservation>.Failure(InventoryNotFound());
                }

                if (!_tokenOwners.TryGetValue(token, out ObjectRef owner))
                {
                    return Result<ItemReservation>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        InventoryErrorReasons.ReservationNotFound));
                }

                if (owner != inventory)
                {
                    return Result<ItemReservation>.Failure(OwnershipConflict());
                }

                return aggregate.GetReservation(token);
            }
        }

        private Result<Unit> CommitReservationCore(ObjectRef? expectedInventory, ReservationToken token, IdempotencyKey key)
        {
            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(token, nameof(token));
            if (!tokenValidation.IsSuccess)
            {
                return Result<Unit>.Failure(tokenValidation.Error);
            }

            Result<InventoryAggregate> ownerResult = ResolveOwner(expectedInventory, token, out _);
            if (!ownerResult.IsSuccess)
            {
                return Result<Unit>.Failure(ownerResult.Error);
            }

            long currentTick = _tickSource.CurrentTick;
            if (currentTick < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            return ownerResult.Value.CommitReservation(token, key, currentTick);
        }

        private Result<Unit> ReleaseReservationCore(ObjectRef? expectedInventory, ReservationToken token, IdempotencyKey key)
        {
            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(token, nameof(token));
            if (!tokenValidation.IsSuccess)
            {
                return Result<Unit>.Failure(tokenValidation.Error);
            }

            Result<InventoryAggregate> ownerResult = ResolveOwner(expectedInventory, token, out _);
            if (!ownerResult.IsSuccess)
            {
                return Result<Unit>.Failure(ownerResult.Error);
            }

            long currentTick = _tickSource.CurrentTick;
            if (currentTick < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            return ownerResult.Value.ReleaseReservation(token, key, currentTick);
        }

        private Result<InventoryAggregate> ResolveOwner(
            ObjectRef? expectedInventory,
            ReservationToken token,
            out ObjectRef owner)
        {
            owner = default;
            if (!_tokenOwners.TryGetValue(token, out owner))
            {
                if (expectedInventory is ObjectRef expected &&
                    !_inventories.ContainsKey(expected))
                {
                    return Result<InventoryAggregate>.Failure(InventoryNotFound());
                }

                return Result<InventoryAggregate>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    InventoryErrorReasons.ReservationNotFound,
                    "Reservation token is not known to any registered inventory."));
            }

            if (expectedInventory is ObjectRef expectedOwner && owner != expectedOwner)
            {
                return Result<InventoryAggregate>.Failure(OwnershipConflict());
            }

            if (!_inventories.TryGetValue(owner, out InventoryAggregate? aggregate))
            {
                return Result<InventoryAggregate>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Reservation token owner is not registered."));
            }

            return Result<InventoryAggregate>.Success(aggregate);
        }

        private static GsrError InventoryNotFound()
        {
            return new GsrError(ErrorCode.NotFound, InventoryErrorReasons.InventoryNotFound);
        }

        private static GsrError OwnershipConflict()
        {
            return new GsrError(
                ErrorCode.OwnershipConflict,
                "Reservation token is owned by a different inventory.");
        }

        private sealed class ObjectRefComparer : IComparer<ObjectRef>
        {
            public static ObjectRefComparer Instance { get; } = new();

            public int Compare(ObjectRef x, ObjectRef y)
            {
                int comparison = x.World.CompareTo(y.World);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = string.CompareOrdinal(x.Kind.Value, y.Kind.Value);
                return comparison != 0 ? comparison : x.Id.CompareTo(y.Id);
            }
        }
    }

    /// <summary>
    /// Domain transaction for one strongly typed inventory command. Prepare validates and derives the
    /// deterministic reservation token without changing authoritative state; Commit applies atomically only if the
    /// aggregate version is unchanged since Prepare; Rollback is idempotent. Event intents are returned only after a
    /// successful commit.
    /// </summary>
    public sealed class InventoryTransaction : IDomainTransaction
    {
        private readonly object _gate = new();
        private readonly InventoryAggregate _aggregate;
        private readonly TransactionId _id;
        private readonly CommandMetadata _metadata;
        private readonly OperationPlan _plan;
        private TransactionState _state = TransactionState.Created;
        private long _preparedBaseVersion;
        private long? _committedVersion;
        private ReservationToken? _reservationToken;
        private GsrError _failure;
        private IReadOnlyList<InventoryChanged> _eventIntents = Array.Empty<InventoryChanged>();

        public InventoryTransaction(InventoryAggregate aggregate, ReserveInventoryCommand command)
        {
            ArgumentNullException.ThrowIfNull(aggregate);
            ArgumentNullException.ThrowIfNull(command);
            _aggregate = aggregate;
            _id = new TransactionId(command.Id.Value);
            _metadata = new CommandMetadata(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.Inventory,
                InventoryCommandSchemas.ReserveInventory,
                InventoryCommandSchemas.ReserveInventoryVersion);
            _plan = new ReservePlan(new InventoryReserveInput(
                command.Stack,
                command.Quantity,
                command.ExpectedVersion,
                command.ExpiresAtTick,
                command.IdempotencyKey,
                command.Causality,
                command.Id));
        }

        public InventoryTransaction(InventoryAggregate aggregate, CommitInventoryReservationCommand command)
        {
            ArgumentNullException.ThrowIfNull(aggregate);
            ArgumentNullException.ThrowIfNull(command);
            _aggregate = aggregate;
            _id = new TransactionId(command.Id.Value);
            _metadata = new CommandMetadata(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.Inventory,
                InventoryCommandSchemas.CommitInventoryReservation,
                InventoryCommandSchemas.CommitInventoryReservationVersion);
            _plan = new CommitPlan(new InventoryCommitInput(
                command.Token,
                command.IdempotencyKey,
                command.Causality));
        }

        public InventoryTransaction(InventoryAggregate aggregate, ReleaseInventoryReservationCommand command)
        {
            ArgumentNullException.ThrowIfNull(aggregate);
            ArgumentNullException.ThrowIfNull(command);
            _aggregate = aggregate;
            _id = new TransactionId(command.Id.Value);
            _metadata = new CommandMetadata(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.Inventory,
                InventoryCommandSchemas.ReleaseInventoryReservation,
                InventoryCommandSchemas.ReleaseInventoryReservationVersion);
            _plan = new ReleasePlan(new InventoryReleaseInput(
                command.Token,
                command.IdempotencyKey,
                command.Causality));
        }

        public TransactionId Id
        {
            get
            {
                lock (_gate)
                {
                    return _id;
                }
            }
        }

        public TransactionState State
        {
            get
            {
                lock (_gate)
                {
                    return _state;
                }
            }
        }

        /// <summary>Deterministic reservation token derived during Prepare or committed by this transaction.</summary>
        public ReservationToken? ReservationToken
        {
            get
            {
                lock (_gate)
                {
                    return _reservationToken;
                }
            }
        }

        /// <summary>Event intents produced by a successful commit; always empty before commit or after failure.</summary>
        public IReadOnlyList<InventoryChanged> EventIntents
        {
            get
            {
                lock (_gate)
                {
                    return _eventIntents;
                }
            }
        }

        public Result<Unit> Prepare(in TransactionContext context)
        {
            lock (_gate)
            {
                if (_state != TransactionState.Created)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Transaction is not in the Created state."));
                }

                GsrError? contextError = ValidateContext(context, requireCommitAuthorization: false);
                if (contextError is not null)
                {
                    return AbortWith(contextError.Value);
                }

                GsrError? metadataError = ValidateMetadata();
                if (metadataError is not null)
                {
                    return AbortWith(metadataError.Value);
                }

                switch (_plan)
                {
                    case ReservePlan reservePlan:
                        {
                            Result<InventoryOperationPreview<ReservationToken>> preview =
                                _aggregate.PreviewReserve(reservePlan.Input, context.Tick);
                            if (!preview.IsSuccess)
                            {
                                return AbortWith(preview.Error);
                            }

                            _preparedBaseVersion = preview.Value.BaseVersion;
                            _reservationToken = preview.Value.Value;
                            _state = TransactionState.Prepared;
                            return Result<Unit>.Success(Unit.Value);
                        }

                    case CommitPlan commitPlan:
                        {
                            Result<InventoryOperationPreview<Unit>> preview =
                                _aggregate.PreviewCommitReservation(commitPlan.Input, context.Tick);
                            if (!preview.IsSuccess)
                            {
                                return AbortWith(preview.Error);
                            }

                            _preparedBaseVersion = preview.Value.BaseVersion;
                            _state = TransactionState.Prepared;
                            return Result<Unit>.Success(Unit.Value);
                        }

                    case ReleasePlan releasePlan:
                        {
                            Result<InventoryOperationPreview<Unit>> preview =
                                _aggregate.PreviewReleaseReservation(releasePlan.Input, context.Tick);
                            if (!preview.IsSuccess)
                            {
                                return AbortWith(preview.Error);
                            }

                            _preparedBaseVersion = preview.Value.BaseVersion;
                            _state = TransactionState.Prepared;
                            return Result<Unit>.Success(Unit.Value);
                        }

                    default:
                        return AbortWith(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Inventory transaction plan is undefined."));
                }
            }
        }

        public TransactionResult Commit(in TransactionContext context)
        {
            lock (_gate)
            {
                if (_state == TransactionState.Committed)
                {
                    return new TransactionResult(
                        _id,
                        TransactionState.Committed,
                        ErrorCode.None,
                        null,
                        _committedVersion);
                }

                if (_state != TransactionState.Prepared)
                {
                    GsrError notPrepared = _state == TransactionState.Aborted && _failure.Code != ErrorCode.None
                        ? _failure
                        : new GsrError(ErrorCode.InvalidState, "Transaction is not in the Prepared state.");
                    return new TransactionResult(_id, _state, notPrepared.Code, notPrepared.Message, null);
                }

                GsrError? contextError = ValidateContext(context, requireCommitAuthorization: true);
                if (contextError is not null)
                {
                    return FailCommit(contextError.Value);
                }

                switch (_plan)
                {
                    case ReservePlan reservePlan:
                        {
                            Result<InventoryOperationOutcome<ReservationToken>> outcome =
                                _aggregate.ApplyReserveAtBaseVersion(
                                    reservePlan.Input,
                                    _preparedBaseVersion,
                                    context.Tick);
                            if (!outcome.IsSuccess)
                            {
                                return FailCommit(outcome.Error);
                            }

                            _reservationToken = outcome.Value.Value;
                            _committedVersion = outcome.Value.NewVersion;
                            _eventIntents = outcome.Value.Events;
                            _state = TransactionState.Committed;
                            return new TransactionResult(
                                _id,
                                TransactionState.Committed,
                                ErrorCode.None,
                                null,
                                _committedVersion);
                        }

                    case CommitPlan commitPlan:
                        {
                            Result<InventoryOperationOutcome<Unit>> outcome =
                                _aggregate.ApplyCommitReservationAtBaseVersion(
                                    commitPlan.Input,
                                    _preparedBaseVersion,
                                    context.Tick);
                            if (!outcome.IsSuccess)
                            {
                                return FailCommit(outcome.Error);
                            }

                            _committedVersion = outcome.Value.NewVersion;
                            _eventIntents = outcome.Value.Events;
                            _state = TransactionState.Committed;
                            return new TransactionResult(
                                _id,
                                TransactionState.Committed,
                                ErrorCode.None,
                                null,
                                _committedVersion);
                        }

                    case ReleasePlan releasePlan:
                        {
                            Result<InventoryOperationOutcome<Unit>> outcome =
                                _aggregate.ApplyReleaseReservationAtBaseVersion(
                                    releasePlan.Input,
                                    _preparedBaseVersion,
                                    context.Tick);
                            if (!outcome.IsSuccess)
                            {
                                return FailCommit(outcome.Error);
                            }

                            _committedVersion = outcome.Value.NewVersion;
                            _eventIntents = outcome.Value.Events;
                            _state = TransactionState.Committed;
                            return new TransactionResult(
                                _id,
                                TransactionState.Committed,
                                ErrorCode.None,
                                null,
                                _committedVersion);
                        }

                    default:
                        return FailCommit(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Inventory transaction plan is undefined."));
                }
            }
        }

        public Result<Unit> Rollback(in TransactionContext context)
        {
            _ = context;
            lock (_gate)
            {
                if (_state == TransactionState.Committed)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Committed transaction cannot be rolled back."));
                }

                if (_state == TransactionState.Faulted)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        _failure.Message));
                }

                if (_state == TransactionState.Aborted)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                _state = TransactionState.Aborted;
                _failure = new GsrError(ErrorCode.InvalidState, "Transaction was rolled back.");
                _eventIntents = Array.Empty<InventoryChanged>();
                _reservationToken = null;
                return Result<Unit>.Success(Unit.Value);
            }
        }

        private Result<Unit> AbortWith(GsrError error)
        {
            _state = TransactionState.Aborted;
            _failure = error;
            _eventIntents = Array.Empty<InventoryChanged>();
            _reservationToken = null;
            return Result<Unit>.Failure(error);
        }

        private TransactionResult FailCommit(GsrError error)
        {
            _state = error.Code == ErrorCode.CoreInvariantViolation
                ? TransactionState.Faulted
                : TransactionState.Aborted;
            _failure = error;
            _eventIntents = Array.Empty<InventoryChanged>();
            _reservationToken = null;
            return new TransactionResult(_id, _state, error.Code, error.Message, null);
        }

        private GsrError? ValidateContext(in TransactionContext context, bool requireCommitAuthorization)
        {
            if (context.WorldId != _aggregate.Id.World)
            {
                return new GsrError(ErrorCode.WrongWorld, "Transaction world does not match the inventory world.");
            }

            if (context.Tick < 0)
            {
                return new GsrError(ErrorCode.InvalidArgument, "Transaction tick cannot be negative.");
            }

            if (requireCommitAuthorization && !context.IsCommitAuthorized)
            {
                return new GsrError(ErrorCode.PermissionDenied, "Transaction commit is not authorized.");
            }

            return null;
        }

        private GsrError? ValidateMetadata()
        {
            if (_metadata.CommandId.IsEmpty)
            {
                return new GsrError(ErrorCode.InvalidArgument, "Transaction command identifier is empty.");
            }

            if (_metadata.Schema != _metadata.ExpectedSchema ||
                _metadata.SchemaVersion != _metadata.ExpectedSchemaVersion)
            {
                return new GsrError(ErrorCode.SchemaMismatch, "Transaction command schema does not match its contract.");
            }

            ObjectRef aggregateId = _aggregate.Id;
            if (_metadata.Inventory != aggregateId)
            {
                return new GsrError(
                    ErrorCode.InvalidArgument,
                    "Transaction command inventory does not match the owning aggregate.");
            }

            return null;
        }

        private sealed record CommandMetadata(
            CommandId CommandId,
            SchemaId Schema,
            int SchemaVersion,
            ObjectRef Inventory,
            SchemaId ExpectedSchema,
            int ExpectedSchemaVersion);

        private abstract record OperationPlan;

        private sealed record ReservePlan(InventoryReserveInput Input) : OperationPlan;

        private sealed record CommitPlan(InventoryCommitInput Input) : OperationPlan;

        private sealed record ReleasePlan(InventoryReleaseInput Input) : OperationPlan;
    }
}
