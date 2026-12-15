using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Economy.Contracts;
using Gsr.Domains.Economy.Resources;

namespace Gsr.Domains.Economy.Contracts
{
    /// <summary>
    /// Typed item stack identity: a pinned item definition plus an ordinal quality key. Equality is exact ordinal
    /// equality for all string fields (no culture-sensitive or case-insensitive matching). Ordering is defined by
    /// <see cref="ItemStackKeyComparer"/>: definition namespace, name, version, content hash, then quality key.
    /// </summary>
    public sealed record ItemStackKey(DefinitionRef ItemDefinition, string QualityKey) : IComparable<ItemStackKey>
    {
        public int CompareTo(ItemStackKey? other)
        {
            return other is null ? 1 : ItemStackKeyComparer.Instance.Compare(this, other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = HashString(unchecked((int)2166136261), ItemDefinition.Id.Namespace);
                hash = HashString(hash, ItemDefinition.Id.Name);
                hash = HashInt(hash, ItemDefinition.Version.Major);
                hash = HashInt(hash, ItemDefinition.Version.Minor);
                hash = HashInt(hash, ItemDefinition.Version.Patch);
                hash = HashString(hash, ItemDefinition.ContentHash);
                hash = HashString(hash, QualityKey);
                return hash;
            }
        }

        private static int HashString(int hash, string? value)
        {
            if (value is null)
            {
                return HashInt(hash, -1);
            }

            foreach (char character in value)
            {
                hash = (hash ^ character) * 16777619;
            }

            return HashInt(hash, value.Length);
        }

        private static int HashInt(int hash, int value)
        {
            return (hash ^ value) * 16777619;
        }
    }

    /// <summary>Stable ordinal comparer for <see cref="ItemStackKey"/>.</summary>
    public sealed class ItemStackKeyComparer : IComparer<ItemStackKey>
    {
        public static ItemStackKeyComparer Instance { get; } = new();

        private ItemStackKeyComparer()
        {
        }

        public int Compare(ItemStackKey? x, ItemStackKey? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int comparison = string.CompareOrdinal(x.ItemDefinition.Id.Namespace, y.ItemDefinition.Id.Namespace);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(x.ItemDefinition.Id.Name, y.ItemDefinition.Id.Name);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.ItemDefinition.Version.Major.CompareTo(y.ItemDefinition.Version.Major);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.ItemDefinition.Version.Minor.CompareTo(y.ItemDefinition.Version.Minor);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.ItemDefinition.Version.Patch.CompareTo(y.ItemDefinition.Version.Patch);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(x.ItemDefinition.ContentHash, y.ItemDefinition.ContentHash);
            return comparison != 0 ? comparison : string.CompareOrdinal(x.QualityKey, y.QualityKey);
        }
    }

    /// <summary>Immutable per-item balance exposed by <see cref="InventorySnapshot"/>.</summary>
    public sealed record InventoryItemBalance(ItemStackKey Stack, Fixed64 OnHand, Fixed64 Reserved);

    /// <summary>Immutable read snapshot of an inventory aggregate. Items are sorted by <see cref="ItemStackKey"/>.</summary>
    public sealed record InventorySnapshot(
        ObjectRef Inventory,
        long Version,
        Fixed64 Capacity,
        IReadOnlyList<InventoryItemBalance> Items);

    /// <summary>Public inventory service contract (API-DOMAIN-006).</summary>
    public interface IInventoryService
    {
        Result<InventorySnapshot> Read(ObjectRef inventory);

        Result<ReservationToken> Reserve(
            ObjectRef inventory,
            ItemStackKey stack,
            Fixed64 quantity,
            long expectedVersion,
            long expiresAtTick,
            IdempotencyKey key);

        Result<Unit> CommitReservation(ReservationToken token, IdempotencyKey key);

        Result<Unit> ReleaseReservation(ReservationToken token, IdempotencyKey key);
    }

    /// <summary>
    /// Logical tick port injected into the inventory service. Implementations must never read wall-clock time;
    /// tests and the simulation host supply the authoritative monotonic tick.
    /// </summary>
    public interface IInventoryTickSource
    {
        long CurrentTick { get; }
    }

    /// <summary>Stable diagnostic reason identifiers used in <see cref="GsrError.Message"/>.</summary>
    public static class InventoryErrorReasons
    {
        public const string ReservationExpired = "ReservationExpired";
        public const string InsufficientAvailable = "InsufficientAvailable";
        public const string CapacityExceeded = "CapacityExceeded";
        public const string ExpectedVersionMismatch = "ExpectedVersionMismatch";
        public const string IdempotencyConflict = "IdempotencyConflict";
        public const string ReservationNotFound = "ReservationNotFound";
        public const string ReservationAlreadyCommitted = "ReservationAlreadyCommitted";
        public const string ReservationAlreadyReleased = "ReservationAlreadyReleased";
        public const string ReservationAlreadyExpired = "ReservationAlreadyExpired";
        public const string InventoryNotActive = "InventoryNotActive";
        public const string InventoryNotFound = "InventoryNotFound";
        public const string InvalidQuantity = "InvalidQuantity";
        public const string InvalidExpiryTick = "InvalidExpiryTick";
        public const string InvalidCurrentTick = "InvalidCurrentTick";
        public const string QuantityOverflow = "QuantityOverflow";
        public const string VersionOverflow = "VersionOverflow";
        public const string ItemDefinitionMissing = "ItemDefinitionMissing";
        public const string ItemDefinitionIncomplete = "ItemDefinitionIncomplete";
        public const string DuplicateReservationToken = "DuplicateReservationToken";
    }

    internal static class InventoryContractValidation
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        internal static Result<Unit> ValidateStack(ItemStackKey? stack, string name)
        {
            if (stack is null)
            {
                return Invalid($"ItemStackKey '{name}' is null.");
            }

            Result<Unit> definitionValidation = ValidateDefinitionRef(stack.ItemDefinition, name);
            if (!definitionValidation.IsSuccess)
            {
                return definitionValidation;
            }

            string? qualityKey = stack.QualityKey;
            if (string.IsNullOrWhiteSpace(qualityKey))
            {
                return Invalid("ItemStackKey quality key is empty.");
            }

            if (qualityKey.Length > 128 ||
                !string.Equals(qualityKey, qualityKey.Trim(), StringComparison.Ordinal) ||
                ContainsControlCharacter(qualityKey))
            {
                return Invalid("ItemStackKey quality key is invalid.");
            }

            if (!TryEncodeUtf8(qualityKey, out _))
            {
                return Invalid("ItemStackKey quality key cannot be encoded as UTF-8.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateDefinitionRef(DefinitionRef definition, string name)
        {
            if (string.IsNullOrWhiteSpace(definition.Id.Namespace) ||
                string.IsNullOrWhiteSpace(definition.Id.Name) ||
                !definition.Version.IsValid ||
                string.IsNullOrWhiteSpace(definition.ContentHash) ||
                definition.ContentHash.Length > 512)
            {
                return Invalid($"DefinitionRef '{name}' is incomplete or invalid.");
            }

            if (!TryEncodeUtf8(definition.Id.Namespace, out _) ||
                !TryEncodeUtf8(definition.Id.Name, out _) ||
                !TryEncodeUtf8(definition.ContentHash, out _))
            {
                return Invalid($"DefinitionRef '{name}' cannot be encoded as UTF-8.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateIdempotencyKey(IdempotencyKey key, string name)
        {
            string? value = key.Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                return Invalid($"IdempotencyKey '{name}' is empty.");
            }

            if (value.Length > 256 ||
                !string.Equals(value, value.Trim(), StringComparison.Ordinal) ||
                ContainsControlCharacter(value))
            {
                return Invalid($"IdempotencyKey '{name}' is invalid.");
            }

            if (!TryEncodeUtf8(value, out _))
            {
                return Invalid($"IdempotencyKey '{name}' cannot be encoded as UTF-8.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateObjectRef(ObjectRef value, string name)
        {
            if (value.World.IsEmpty || value.Id.IsEmpty || string.IsNullOrWhiteSpace(value.Kind.Value))
            {
                return Invalid($"ObjectRef '{name}' is incomplete.");
            }

            if (!TryEncodeUtf8(value.Kind.Value, out _))
            {
                return Invalid($"ObjectRef '{name}' kind cannot be encoded as UTF-8.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateToken(ReservationToken token, string name)
        {
            return token.Value.IsEmpty
                ? Invalid($"ReservationToken '{name}' is empty.")
                : Result<Unit>.Success(Unit.Value);
        }

        internal static bool TryEncodeUtf8(string value, out byte[] bytes)
        {
            try
            {
                bytes = StrictUtf8.GetBytes(value);
                return true;
            }
            catch (EncoderFallbackException)
            {
                bytes = [];
                return false;
            }
        }

        internal static bool TryAddNonNegativeRaw(long left, long right, out long result)
        {
            if (left < 0 || right < 0)
            {
                result = 0;
                return false;
            }

            Int128 sum = (Int128)left + right;
            if (sum > long.MaxValue)
            {
                result = 0;
                return false;
            }

            result = (long)sum;
            return true;
        }

        internal static bool IsDefinedReservationState(ReservationState state)
        {
            return state is ReservationState.Reserved
                or ReservationState.Committed
                or ReservationState.Released
                or ReservationState.Expired;
        }

        internal static bool IsDefinedStatus(InventoryStatus status)
        {
            return status is InventoryStatus.Active
                or InventoryStatus.Suspended
                or InventoryStatus.Closed;
        }

        internal static bool IsDefinedIdempotencyOperation(InventoryIdempotencyOperation operation)
        {
            return operation is InventoryIdempotencyOperation.Reserve
                or InventoryIdempotencyOperation.CommitReservation
                or InventoryIdempotencyOperation.ReleaseReservation;
        }

        private static bool ContainsControlCharacter(string value)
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

        private static Result<Unit> Invalid(string message)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, message));
        }
    }
}

namespace Gsr.Domains.Economy.Inventory
{
    internal readonly record struct InventoryReserveInput(
        ItemStackKey Stack,
        Fixed64 Quantity,
        long ExpectedVersion,
        long ExpiresAtTick,
        IdempotencyKey Key,
        CausalityId Causality,
        CommandId? CommandId = null);

    internal readonly record struct InventoryCommitInput(
        ReservationToken Token,
        IdempotencyKey Key,
        CausalityId Causality);

    internal readonly record struct InventoryReleaseInput(
        ReservationToken Token,
        IdempotencyKey Key,
        CausalityId Causality);

    internal sealed record InventoryOperationPreview<T>(T Value, long BaseVersion, bool IsReplay);

    internal sealed record InventoryOperationOutcome<T>(
        T Value,
        long NewVersion,
        IReadOnlyList<Contracts.InventoryChanged> Events,
        bool IsReplay);

    /// <summary>
    /// Inventory aggregate owning authoritative per-item OnHand/Reserved balances, capacity, reservations,
    /// idempotency index, and append-only ledger. All mutations are validated under a single lock and published via
    /// copy-on-write state replacement so failures never expose partial state.
    /// </summary>
    public sealed class InventoryAggregate
    {
        private const string ReservationTokenNamespace = "gsr.economy.reservation";
        private const ulong ReservationTokenOrdinal = 1;
        private static readonly byte[] ReservationTokenDomainLabel = Encoding.ASCII.GetBytes("GSR-ECON-RESV-TKN");

        private readonly object _gate = new();
        private readonly IDefinitionProvider _definitions;
        private AggregateState _state;

        /// <summary>Creates an empty active aggregate with the supplied capacity and initial version.</summary>
        public InventoryAggregate(
            ObjectRef inventory,
            Fixed64 capacity,
            IDefinitionProvider definitions,
            long initialVersion = 0)
            : this(CreateStateOrThrow(inventory, capacity, definitions, null, initialVersion), definitions)
        {
        }

        private InventoryAggregate(AggregateState state, IDefinitionProvider definitions)
        {
            _state = state;
            _definitions = definitions;
        }

        /// <summary>Inventory identity managed by this aggregate.</summary>
        public ObjectRef Id
        {
            get
            {
                lock (_gate)
                {
                    return _state.Id;
                }
            }
        }

        /// <summary>Current monotonically increasing aggregate version.</summary>
        public long Version
        {
            get
            {
                lock (_gate)
                {
                    return _state.Version;
                }
            }
        }

        /// <summary>Total aggregate capacity.</summary>
        public Fixed64 Capacity
        {
            get
            {
                lock (_gate)
                {
                    return _state.Capacity;
                }
            }
        }

        /// <summary>Current lifecycle status.</summary>
        public InventoryStatus Status
        {
            get
            {
                lock (_gate)
                {
                    return _state.Status;
                }
            }
        }

        /// <summary>Creates an aggregate with optional initial un-reserved stock, validating every item definition.</summary>
        public static Result<InventoryAggregate> Create(
            ObjectRef inventory,
            Fixed64 capacity,
            IDefinitionProvider definitions,
            IReadOnlyList<InventoryItemBalance>? initialItems = null,
            long initialVersion = 0)
        {
            if (definitions is null)
            {
                return Result<InventoryAggregate>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Definition provider is required."));
            }

            Result<AggregateState> state = BuildInitialState(inventory, capacity, definitions, initialItems, initialVersion);
            if (!state.IsSuccess)
            {
                return Result<InventoryAggregate>.Failure(state.Error);
            }

            return Result<InventoryAggregate>.Success(new InventoryAggregate(state.Value, definitions));
        }

        /// <summary>
        /// Restores an aggregate from an explicit persisted DTO, validating balances, capacity, reservation sums,
        /// ledger sequence, status, and idempotency index consistency before activation.
        /// </summary>
        public static Result<InventoryAggregate> Restore(InventoryState? state, IDefinitionProvider definitions)
        {
            if (definitions is null)
            {
                return Result<InventoryAggregate>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Definition provider is required."));
            }

            Result<AggregateState> built = BuildStateFromDto(state);
            if (!built.IsSuccess)
            {
                return Result<InventoryAggregate>.Failure(built.Error);
            }

            return Result<InventoryAggregate>.Success(new InventoryAggregate(built.Value, definitions));
        }

        /// <summary>Returns an immutable read snapshot sorted by item stack key.</summary>
        public InventorySnapshot ReadSnapshot()
        {
            lock (_gate)
            {
                return BuildSnapshot(_state);
            }
        }

        /// <summary>Exports an immutable persistence DTO with read-only copies of every collection.</summary>
        public InventoryState ExportState()
        {
            lock (_gate)
            {
                return BuildInventoryState(_state);
            }
        }

        /// <summary>Reads one item balance, returning zero balances for a stack not tracked yet.</summary>
        public Result<InventoryItemBalance> ReadBalance(ItemStackKey stack)
        {
            Result<Unit> stackValidation = InventoryContractValidation.ValidateStack(stack, nameof(stack));
            if (!stackValidation.IsSuccess)
            {
                return Result<InventoryItemBalance>.Failure(stackValidation.Error);
            }

            lock (_gate)
            {
                if (_state.Items.TryGetValue(stack, out Balance balance))
                {
                    return Result<InventoryItemBalance>.Success(new InventoryItemBalance(stack, balance.OnHand, balance.Reserved));
                }

                return Result<InventoryItemBalance>.Success(new InventoryItemBalance(stack, Fixed64.Zero, Fixed64.Zero));
            }
        }

        /// <summary>Reads one reservation record by token.</summary>
        public Result<ItemReservation> GetReservation(ReservationToken token)
        {
            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(token, nameof(token));
            if (!tokenValidation.IsSuccess)
            {
                return Result<ItemReservation>.Failure(tokenValidation.Error);
            }

            lock (_gate)
            {
                if (_state.Reservations.TryGetValue(token, out ItemReservation? reservation))
                {
                    return Result<ItemReservation>.Success(reservation);
                }

                return Result<ItemReservation>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    InventoryErrorReasons.ReservationNotFound));
            }
        }

        /// <summary>Reserves available stock, incrementing Reserved and aggregate version.</summary>
        public Result<ReservationToken> Reserve(
            ItemStackKey stack,
            Fixed64 quantity,
            long expectedVersion,
            long expiresAtTick,
            IdempotencyKey key,
            long currentTick,
            CausalityId causality = default,
            CommandId? commandId = null)
        {
            lock (_gate)
            {
                Result<BuiltMutation<ReservationToken>> built = BuildReserve(
                    _state,
                    new InventoryReserveInput(stack, quantity, expectedVersion, expiresAtTick, key, causality, commandId),
                    currentTick);
                if (!built.IsSuccess)
                {
                    return Result<ReservationToken>.Failure(built.Error);
                }

                BuiltMutation<ReservationToken> mutation = built.Value;
                if (mutation.NextState is not null)
                {
                    _state = mutation.NextState;
                }

                return Result<ReservationToken>.Success(mutation.Value);
            }
        }

        /// <summary>Commits a reserved quantity, reducing OnHand and Reserved atomically.</summary>
        public Result<Unit> CommitReservation(ReservationToken token, IdempotencyKey key, long currentTick, CausalityId causality = default)
        {
            lock (_gate)
            {
                Result<BuiltMutation<Unit>> built = BuildCommit(
                    _state,
                    new InventoryCommitInput(token, key, causality),
                    currentTick);
                if (!built.IsSuccess)
                {
                    return Result<Unit>.Failure(built.Error);
                }

                ApplyBuilt(built.Value);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>Releases a reserved quantity, reducing only Reserved and incrementing version.</summary>
        public Result<Unit> ReleaseReservation(ReservationToken token, IdempotencyKey key, long currentTick, CausalityId causality = default)
        {
            lock (_gate)
            {
                Result<BuiltMutation<Unit>> built = BuildRelease(
                    _state,
                    new InventoryReleaseInput(token, key, causality),
                    currentTick);
                if (!built.IsSuccess)
                {
                    return Result<Unit>.Failure(built.Error);
                }

                ApplyBuilt(built.Value);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>
        /// Expires every active reservation whose expiry tick is strictly less than <paramref name="currentTick"/> in
        /// deterministic (expiry, token) order. Repeated calls are idempotent and write no duplicate ledger entries.
        /// </summary>
        public Result<IReadOnlyList<ReservationToken>> ExpireDue(long currentTick)
        {
            lock (_gate)
            {
                return ExpireDueLocked(currentTick);
            }
        }

        /// <summary>Audits and returns the immutable ledger entries without committing anything again.</summary>
        public Result<IReadOnlyList<LedgerEntry>> ReplayLedger()
        {
            lock (_gate)
            {
                return _state.Ledger.Replay();
            }
        }

        internal Result<InventoryOperationPreview<ReservationToken>> PreviewReserve(InventoryReserveInput input, long currentTick)
        {
            lock (_gate)
            {
                Result<BuiltMutation<ReservationToken>> built = BuildReserve(_state, input, currentTick);
                if (!built.IsSuccess)
                {
                    return Result<InventoryOperationPreview<ReservationToken>>.Failure(built.Error);
                }

                BuiltMutation<ReservationToken> mutation = built.Value;
                return Result<InventoryOperationPreview<ReservationToken>>.Success(
                    new InventoryOperationPreview<ReservationToken>(mutation.Value, _state.Version, mutation.IsReplay));
            }
        }

        internal Result<InventoryOperationPreview<Unit>> PreviewCommitReservation(InventoryCommitInput input, long currentTick)
        {
            lock (_gate)
            {
                Result<BuiltMutation<Unit>> built = BuildCommit(_state, input, currentTick);
                if (!built.IsSuccess)
                {
                    return Result<InventoryOperationPreview<Unit>>.Failure(built.Error);
                }

                return Result<InventoryOperationPreview<Unit>>.Success(
                    new InventoryOperationPreview<Unit>(Unit.Value, _state.Version, built.Value.IsReplay));
            }
        }

        internal Result<InventoryOperationPreview<Unit>> PreviewReleaseReservation(InventoryReleaseInput input, long currentTick)
        {
            lock (_gate)
            {
                Result<BuiltMutation<Unit>> built = BuildRelease(_state, input, currentTick);
                if (!built.IsSuccess)
                {
                    return Result<InventoryOperationPreview<Unit>>.Failure(built.Error);
                }

                return Result<InventoryOperationPreview<Unit>>.Success(
                    new InventoryOperationPreview<Unit>(Unit.Value, _state.Version, built.Value.IsReplay));
            }
        }

        internal Result<InventoryOperationOutcome<ReservationToken>> ApplyReserveAtBaseVersion(
            InventoryReserveInput input,
            long expectedBaseVersion,
            long currentTick)
        {
            lock (_gate)
            {
                if (_state.Version != expectedBaseVersion)
                {
                    return Result<InventoryOperationOutcome<ReservationToken>>.Failure(ExpectedVersionConflict());
                }

                Result<BuiltMutation<ReservationToken>> built = BuildReserve(_state, input, currentTick);
                if (!built.IsSuccess)
                {
                    return Result<InventoryOperationOutcome<ReservationToken>>.Failure(built.Error);
                }

                BuiltMutation<ReservationToken> mutation = built.Value;
                ApplyBuilt(mutation);
                return Result<InventoryOperationOutcome<ReservationToken>>.Success(
                    new InventoryOperationOutcome<ReservationToken>(
                        mutation.Value,
                        mutation.NewVersion,
                        mutation.Events,
                        mutation.IsReplay));
            }
        }

        internal Result<InventoryOperationOutcome<Unit>> ApplyCommitReservationAtBaseVersion(
            InventoryCommitInput input,
            long expectedBaseVersion,
            long currentTick)
        {
            lock (_gate)
            {
                if (_state.Version != expectedBaseVersion)
                {
                    return Result<InventoryOperationOutcome<Unit>>.Failure(ExpectedVersionConflict());
                }

                Result<BuiltMutation<Unit>> built = BuildCommit(_state, input, currentTick);
                if (!built.IsSuccess)
                {
                    return Result<InventoryOperationOutcome<Unit>>.Failure(built.Error);
                }

                BuiltMutation<Unit> mutation = built.Value;
                ApplyBuilt(mutation);
                return Result<InventoryOperationOutcome<Unit>>.Success(
                    new InventoryOperationOutcome<Unit>(Unit.Value, mutation.NewVersion, mutation.Events, mutation.IsReplay));
            }
        }

        internal Result<InventoryOperationOutcome<Unit>> ApplyReleaseReservationAtBaseVersion(
            InventoryReleaseInput input,
            long expectedBaseVersion,
            long currentTick)
        {
            lock (_gate)
            {
                if (_state.Version != expectedBaseVersion)
                {
                    return Result<InventoryOperationOutcome<Unit>>.Failure(ExpectedVersionConflict());
                }

                Result<BuiltMutation<Unit>> built = BuildRelease(_state, input, currentTick);
                if (!built.IsSuccess)
                {
                    return Result<InventoryOperationOutcome<Unit>>.Failure(built.Error);
                }

                BuiltMutation<Unit> mutation = built.Value;
                ApplyBuilt(mutation);
                return Result<InventoryOperationOutcome<Unit>>.Success(
                    new InventoryOperationOutcome<Unit>(Unit.Value, mutation.NewVersion, mutation.Events, mutation.IsReplay));
            }
        }

        private void ApplyBuilt<T>(BuiltMutation<T> mutation)
        {
            // Copy-on-write state replacement: validate the complete next state, then publish it atomically.
            if (mutation.NextState is null)
            {
                return;
            }

            mutation.NextState.ThrowIfInvalid();
            _state = mutation.NextState;
        }

        private Result<BuiltMutation<ReservationToken>> BuildReserve(AggregateState state, InventoryReserveInput input, long currentTick)
        {
            Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(input.Key, nameof(input.Key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<ReservationToken>(keyValidation.Error);
            }

            if (state.Idempotency.TryGetValue(input.Key, out InventoryIdempotencyRecord? existing))
            {
                if (existing.Operation == InventoryIdempotencyOperation.Reserve &&
                    existing.Token is ReservationToken existingToken &&
                    existing.Item == input.Stack &&
                    existing.Quantity == input.Quantity &&
                    existing.ExpectedVersion == input.ExpectedVersion &&
                    existing.ExpiresAtTick == input.ExpiresAtTick)
                {
                    return Result<BuiltMutation<ReservationToken>>.Success(
                        new BuiltMutation<ReservationToken>(
                            existingToken,
                            null,
                            state.Version,
                            Array.Empty<Contracts.InventoryChanged>(),
                            true));
                }

                return Failure<ReservationToken>(IdempotencyConflict(
                    "Idempotency key was already used by a different reserve request."));
            }

            if (currentTick < 0)
            {
                return Failure<ReservationToken>(InvalidArgument(
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            if (state.Status != InventoryStatus.Active)
            {
                return Failure<ReservationToken>(InvalidState(
                    InventoryErrorReasons.InventoryNotActive,
                    "Inventory aggregate is not active."));
            }

            Result<Unit> stackValidation = InventoryContractValidation.ValidateStack(input.Stack, nameof(input.Stack));
            if (!stackValidation.IsSuccess)
            {
                return Failure<ReservationToken>(stackValidation.Error);
            }

            if (input.Quantity.Raw <= 0)
            {
                return Failure<ReservationToken>(InvalidArgument(
                    InventoryErrorReasons.InvalidQuantity,
                    "Reservation quantity must be positive."));
            }

            if (input.ExpectedVersion < 0)
            {
                return Failure<ReservationToken>(InvalidArgument(
                    InventoryErrorReasons.ExpectedVersionMismatch,
                    "Expected version cannot be negative."));
            }

            if (input.ExpectedVersion != state.Version)
            {
                return Failure<ReservationToken>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    InventoryErrorReasons.ExpectedVersionMismatch,
                    $"Expected version {input.ExpectedVersion} does not match current version {state.Version}."));
            }

            if (input.ExpiresAtTick < 0 || input.ExpiresAtTick < currentTick)
            {
                return Failure<ReservationToken>(InvalidArgument(
                    InventoryErrorReasons.InvalidExpiryTick,
                    "Expiry tick must be non-negative and not earlier than the current tick."));
            }

            Result<Unit> definitionValidation = ValidateItemDefinition(input.Stack.ItemDefinition);
            if (!definitionValidation.IsSuccess)
            {
                return Failure<ReservationToken>(definitionValidation.Error);
            }

            Result<ReservationToken> tokenResult = DeriveReservationToken(
                state.Id,
                input.Stack,
                input.Key,
                input.CommandId);
            if (!tokenResult.IsSuccess)
            {
                return Failure<ReservationToken>(tokenResult.Error);
            }

            ReservationToken token = tokenResult.Value;
            if (state.Reservations.ContainsKey(token))
            {
                return Failure<ReservationToken>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    InventoryErrorReasons.DuplicateReservationToken,
                    "Derived reservation token already exists in the inventory."));
            }

            Balance balance = state.Items.TryGetValue(input.Stack, out Balance existingBalance)
                ? existingBalance
                : new Balance(Fixed64.Zero, Fixed64.Zero);
            Result<Unit> balanceInvariant = ValidateBalanceInvariant(balance);
            if (!balanceInvariant.IsSuccess)
            {
                return Failure<ReservationToken>(balanceInvariant.Error);
            }

            long availableRaw = balance.OnHand.Raw - balance.Reserved.Raw;
            if (availableRaw < input.Quantity.Raw)
            {
                return Failure<ReservationToken>(new GsrError(
                    ErrorCode.DomainRejected,
                    InventoryErrorReasons.InsufficientAvailable,
                    "Available stock is less than the requested reservation quantity."));
            }

            if (!IsWithinCapacity(state, input.Quantity))
            {
                return Failure<ReservationToken>(new GsrError(
                    ErrorCode.DomainRejected,
                    InventoryErrorReasons.CapacityExceeded,
                    "Capacity would be exceeded by the requested reservation."));
            }

            if (!InventoryContractValidation.TryAddNonNegativeRaw(
                    balance.Reserved.Raw,
                    input.Quantity.Raw,
                    out long newReservedRaw))
            {
                return Failure<ReservationToken>(new GsrError(
                    ErrorCode.DomainRejected,
                    InventoryErrorReasons.QuantityOverflow,
                    "Reserved quantity overflow."));
            }

            if (!TryNextVersion(state.Version, out long newVersion))
            {
                return Failure<ReservationToken>(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.VersionOverflow,
                    "Inventory version overflow."));
            }

            Result<ReservationLedger> ledgerResult = state.Ledger.Append(
                InventoryLedgerOperation.ReservationCreated,
                input.Stack,
                input.Quantity,
                input.Key,
                currentTick,
                state.Id,
                token,
                out _);
            if (!ledgerResult.IsSuccess)
            {
                return Failure<ReservationToken>(ledgerResult.Error);
            }

            SortedDictionary<ItemStackKey, Balance> nextItems = new(state.Items, ItemStackKeyComparer.Instance);
            nextItems[input.Stack] = new Balance(balance.OnHand, new Fixed64(newReservedRaw));

            SortedDictionary<ReservationToken, ItemReservation> nextReservations =
                new(state.Reservations, ReservationTokenComparer.Instance);
            nextReservations[token] = new ItemReservation(
                token,
                input.Stack,
                input.Quantity,
                input.ExpectedVersion,
                input.ExpiresAtTick,
                input.Key,
                ReservationState.Reserved);

            SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord> nextIdempotency = new(state.Idempotency);
            nextIdempotency[input.Key] = new InventoryIdempotencyRecord(
                input.Key,
                InventoryIdempotencyOperation.Reserve,
                token,
                input.Stack,
                input.Quantity,
                input.ExpectedVersion,
                input.ExpiresAtTick,
                newVersion);

            AggregateState nextState = new(
                state.Id,
                state.Capacity,
                state.Status,
                newVersion,
                nextItems,
                nextReservations,
                nextIdempotency,
                ledgerResult.Value);

            Contracts.InventoryChanged changed = new(
                state.Id,
                newVersion,
                input.Stack,
                Fixed64.Zero,
                input.Quantity,
                balance.OnHand,
                new Fixed64(newReservedRaw),
                InventoryLedgerOperation.ReservationCreated,
                token,
                input.Causality);

            return Result<BuiltMutation<ReservationToken>>.Success(
                new BuiltMutation<ReservationToken>(
                    token,
                    nextState,
                    newVersion,
                    SingleEvent(changed),
                    false));
        }

        private static Result<BuiltMutation<Unit>> BuildCommit(AggregateState state, InventoryCommitInput input, long currentTick)
        {
            Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(input.Key, nameof(input.Key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<Unit>(keyValidation.Error);
            }

            if (state.Idempotency.TryGetValue(input.Key, out InventoryIdempotencyRecord? existing))
            {
                if (existing.Operation == InventoryIdempotencyOperation.CommitReservation &&
                    existing.Token is ReservationToken existingToken &&
                    existingToken == input.Token)
                {
                    return Result<BuiltMutation<Unit>>.Success(
                        new BuiltMutation<Unit>(Unit.Value, null, state.Version, Array.Empty<Contracts.InventoryChanged>(), true));
                }

                return Failure<Unit>(IdempotencyConflict(
                    "Idempotency key was already used by a different commit request."));
            }

            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(input.Token, nameof(input.Token));
            if (!tokenValidation.IsSuccess)
            {
                return Failure<Unit>(tokenValidation.Error);
            }

            if (currentTick < 0)
            {
                return Failure<Unit>(InvalidArgument(
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            if (state.Status != InventoryStatus.Active)
            {
                return Failure<Unit>(InvalidState(
                    InventoryErrorReasons.InventoryNotActive,
                    "Inventory aggregate is not active."));
            }

            if (!state.Reservations.TryGetValue(input.Token, out ItemReservation? reservation))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.NotFound,
                    InventoryErrorReasons.ReservationNotFound,
                    "Reservation token does not belong to this inventory."));
            }

            if (!InventoryContractValidation.IsDefinedReservationState(reservation.State))
            {
                return Failure<Unit>(CoreInvariant("Reservation state is undefined."));
            }

            if (reservation.State == ReservationState.Committed)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    InventoryErrorReasons.ReservationAlreadyCommitted,
                    "Reservation was already committed with a different idempotency key."));
            }

            if (reservation.State == ReservationState.Released)
            {
                return Failure<Unit>(InvalidState(
                    InventoryErrorReasons.ReservationAlreadyReleased,
                    "Reservation was already released."));
            }

            if (reservation.State == ReservationState.Expired || currentTick > reservation.ExpiryTick)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.DomainRejected,
                    InventoryErrorReasons.ReservationExpired,
                    "Reservation is expired and cannot be committed."));
            }

            if (reservation.OwnerVersion > state.Version)
            {
                return Failure<Unit>(CoreInvariant("Reservation owner version exceeds current inventory version."));
            }

            Result<Unit> reservationValidation = ValidateReservationFields(reservation);
            if (!reservationValidation.IsSuccess)
            {
                return Failure<Unit>(CoreInvariant(reservationValidation.Error.Message));
            }

            if (!state.Items.TryGetValue(reservation.Item, out Balance balance))
            {
                return Failure<Unit>(CoreInvariant("Reservation item balance is missing."));
            }

            Result<Unit> balanceInvariant = ValidateBalanceInvariant(balance);
            if (!balanceInvariant.IsSuccess)
            {
                return Failure<Unit>(balanceInvariant.Error);
            }

            if (balance.OnHand.Raw < reservation.Quantity.Raw ||
                balance.Reserved.Raw < reservation.Quantity.Raw)
            {
                return Failure<Unit>(CoreInvariant("Reservation quantity exceeds stored or reserved balance."));
            }

            long newOnHandRaw = balance.OnHand.Raw - reservation.Quantity.Raw;
            long newReservedRaw = balance.Reserved.Raw - reservation.Quantity.Raw;
            if (!TryNextVersion(state.Version, out long newVersion))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.VersionOverflow,
                    "Inventory version overflow."));
            }

            Result<ReservationLedger> ledgerResult = state.Ledger.Append(
                InventoryLedgerOperation.ReservationCommitted,
                reservation.Item,
                reservation.Quantity,
                input.Key,
                currentTick,
                state.Id,
                reservation.Token,
                out _);
            if (!ledgerResult.IsSuccess)
            {
                return Failure<Unit>(ledgerResult.Error);
            }

            SortedDictionary<ItemStackKey, Balance> nextItems = new(state.Items, ItemStackKeyComparer.Instance);
            nextItems[reservation.Item] = new Balance(new Fixed64(newOnHandRaw), new Fixed64(newReservedRaw));

            SortedDictionary<ReservationToken, ItemReservation> nextReservations =
                new(state.Reservations, ReservationTokenComparer.Instance);
            nextReservations[reservation.Token] = reservation with { State = ReservationState.Committed };

            SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord> nextIdempotency = new(state.Idempotency);
            nextIdempotency[input.Key] = new InventoryIdempotencyRecord(
                input.Key,
                InventoryIdempotencyOperation.CommitReservation,
                reservation.Token,
                reservation.Item,
                reservation.Quantity,
                reservation.OwnerVersion,
                reservation.ExpiryTick,
                newVersion);

            AggregateState nextState = new(
                state.Id,
                state.Capacity,
                state.Status,
                newVersion,
                nextItems,
                nextReservations,
                nextIdempotency,
                ledgerResult.Value);

            Contracts.InventoryChanged changed = new(
                state.Id,
                newVersion,
                reservation.Item,
                new Fixed64(-reservation.Quantity.Raw),
                new Fixed64(-reservation.Quantity.Raw),
                new Fixed64(newOnHandRaw),
                new Fixed64(newReservedRaw),
                InventoryLedgerOperation.ReservationCommitted,
                reservation.Token,
                input.Causality);

            return Result<BuiltMutation<Unit>>.Success(
                new BuiltMutation<Unit>(Unit.Value, nextState, newVersion, SingleEvent(changed), false));
        }

        private static Result<BuiltMutation<Unit>> BuildRelease(AggregateState state, InventoryReleaseInput input, long currentTick)
        {
            Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(input.Key, nameof(input.Key));
            if (!keyValidation.IsSuccess)
            {
                return Failure<Unit>(keyValidation.Error);
            }

            if (state.Idempotency.TryGetValue(input.Key, out InventoryIdempotencyRecord? existing))
            {
                if (existing.Operation == InventoryIdempotencyOperation.ReleaseReservation &&
                    existing.Token is ReservationToken existingToken &&
                    existingToken == input.Token)
                {
                    return Result<BuiltMutation<Unit>>.Success(
                        new BuiltMutation<Unit>(Unit.Value, null, state.Version, Array.Empty<Contracts.InventoryChanged>(), true));
                }

                return Failure<Unit>(IdempotencyConflict(
                    "Idempotency key was already used by a different release request."));
            }

            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(input.Token, nameof(input.Token));
            if (!tokenValidation.IsSuccess)
            {
                return Failure<Unit>(tokenValidation.Error);
            }

            if (currentTick < 0)
            {
                return Failure<Unit>(InvalidArgument(
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            if (state.Status != InventoryStatus.Active)
            {
                return Failure<Unit>(InvalidState(
                    InventoryErrorReasons.InventoryNotActive,
                    "Inventory aggregate is not active."));
            }

            if (!state.Reservations.TryGetValue(input.Token, out ItemReservation? reservation))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.NotFound,
                    InventoryErrorReasons.ReservationNotFound,
                    "Reservation token does not belong to this inventory."));
            }

            if (!InventoryContractValidation.IsDefinedReservationState(reservation.State))
            {
                return Failure<Unit>(CoreInvariant("Reservation state is undefined."));
            }

            if (reservation.State == ReservationState.Committed)
            {
                return Failure<Unit>(InvalidState(
                    InventoryErrorReasons.ReservationAlreadyCommitted,
                    "Reservation was already committed."));
            }

            if (reservation.State == ReservationState.Released)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    InventoryErrorReasons.ReservationAlreadyReleased,
                    "Reservation was already released with a different idempotency key."));
            }

            if (reservation.State == ReservationState.Expired)
            {
                // Expiry already released the reserved quantity exactly once; release is an idempotent no-op.
                return Result<BuiltMutation<Unit>>.Success(
                    new BuiltMutation<Unit>(Unit.Value, null, state.Version, Array.Empty<Contracts.InventoryChanged>(), true));
            }

            if (reservation.OwnerVersion > state.Version)
            {
                return Failure<Unit>(CoreInvariant("Reservation owner version exceeds current inventory version."));
            }

            Result<Unit> reservationValidation = ValidateReservationFields(reservation);
            if (!reservationValidation.IsSuccess)
            {
                return Failure<Unit>(CoreInvariant(reservationValidation.Error.Message));
            }

            if (!state.Items.TryGetValue(reservation.Item, out Balance balance))
            {
                return Failure<Unit>(CoreInvariant("Reservation item balance is missing."));
            }

            Result<Unit> balanceInvariant = ValidateBalanceInvariant(balance);
            if (!balanceInvariant.IsSuccess)
            {
                return Failure<Unit>(balanceInvariant.Error);
            }

            if (balance.Reserved.Raw < reservation.Quantity.Raw)
            {
                return Failure<Unit>(CoreInvariant("Reservation quantity exceeds reserved balance."));
            }

            bool expired = currentTick > reservation.ExpiryTick;
            ReservationState nextReservationState = expired ? ReservationState.Expired : ReservationState.Released;
            InventoryLedgerOperation ledgerOperation = expired
                ? InventoryLedgerOperation.ReservationExpired
                : InventoryLedgerOperation.ReservationReleased;
            long newReservedRaw = balance.Reserved.Raw - reservation.Quantity.Raw;
            if (!TryNextVersion(state.Version, out long newVersion))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.VersionOverflow,
                    "Inventory version overflow."));
            }

            Result<ReservationLedger> ledgerResult = state.Ledger.Append(
                ledgerOperation,
                reservation.Item,
                reservation.Quantity,
                input.Key,
                currentTick,
                state.Id,
                reservation.Token,
                out _);
            if (!ledgerResult.IsSuccess)
            {
                return Failure<Unit>(ledgerResult.Error);
            }

            SortedDictionary<ItemStackKey, Balance> nextItems = new(state.Items, ItemStackKeyComparer.Instance);
            nextItems[reservation.Item] = new Balance(balance.OnHand, new Fixed64(newReservedRaw));

            SortedDictionary<ReservationToken, ItemReservation> nextReservations =
                new(state.Reservations, ReservationTokenComparer.Instance);
            nextReservations[reservation.Token] = reservation with { State = nextReservationState };

            SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord> nextIdempotency = new(state.Idempotency);
            nextIdempotency[input.Key] = new InventoryIdempotencyRecord(
                input.Key,
                InventoryIdempotencyOperation.ReleaseReservation,
                reservation.Token,
                reservation.Item,
                reservation.Quantity,
                reservation.OwnerVersion,
                reservation.ExpiryTick,
                newVersion);

            AggregateState nextState = new(
                state.Id,
                state.Capacity,
                state.Status,
                newVersion,
                nextItems,
                nextReservations,
                nextIdempotency,
                ledgerResult.Value);

            Contracts.InventoryChanged changed = new(
                state.Id,
                newVersion,
                reservation.Item,
                Fixed64.Zero,
                new Fixed64(-reservation.Quantity.Raw),
                balance.OnHand,
                new Fixed64(newReservedRaw),
                ledgerOperation,
                reservation.Token,
                input.Causality);

            return Result<BuiltMutation<Unit>>.Success(
                new BuiltMutation<Unit>(Unit.Value, nextState, newVersion, SingleEvent(changed), false));
        }

        private Result<IReadOnlyList<ReservationToken>> ExpireDueLocked(long currentTick)
        {
            if (currentTick < 0)
            {
                return Result<IReadOnlyList<ReservationToken>>.Failure(InvalidArgument(
                    InventoryErrorReasons.InvalidCurrentTick,
                    "Current tick cannot be negative."));
            }

            if (_state.Status != InventoryStatus.Active)
            {
                return Result<IReadOnlyList<ReservationToken>>.Failure(InvalidState(
                    InventoryErrorReasons.InventoryNotActive,
                    "Inventory aggregate is not active."));
            }

            List<ItemReservation> due = [];
            foreach (ItemReservation reservation in _state.Reservations.Values)
            {
                if (reservation.State == ReservationState.Reserved && currentTick > reservation.ExpiryTick)
                {
                    due.Add(reservation);
                }
            }

            due.Sort(DueReservationComparer.Instance);
            if (due.Count == 0)
            {
                return Result<IReadOnlyList<ReservationToken>>.Success(Array.Empty<ReservationToken>());
            }

            SortedDictionary<ItemStackKey, Balance> nextItems = new(_state.Items, ItemStackKeyComparer.Instance);
            SortedDictionary<ReservationToken, ItemReservation> nextReservations =
                new(_state.Reservations, ReservationTokenComparer.Instance);
            ReservationLedger nextLedger = _state.Ledger;
            long nextVersion = _state.Version;
            List<ReservationToken> expiredTokens = new(due.Count);

            foreach (ItemReservation reservation in due)
            {
                if (!nextItems.TryGetValue(reservation.Item, out Balance balance))
                {
                    return Result<IReadOnlyList<ReservationToken>>.Failure(CoreInvariant(
                        "Reservation item balance is missing during expiry."));
                }

                Result<Unit> balanceInvariant = ValidateBalanceInvariant(balance);
                if (!balanceInvariant.IsSuccess)
                {
                    return Result<IReadOnlyList<ReservationToken>>.Failure(balanceInvariant.Error);
                }

                if (balance.Reserved.Raw < reservation.Quantity.Raw)
                {
                    return Result<IReadOnlyList<ReservationToken>>.Failure(CoreInvariant(
                        "Reservation quantity exceeds reserved balance during expiry."));
                }

                if (!TryNextVersion(nextVersion, out long newVersion))
                {
                    return Result<IReadOnlyList<ReservationToken>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        InventoryErrorReasons.VersionOverflow,
                        "Inventory version overflow."));
                }

                Result<ReservationLedger> ledgerResult = nextLedger.Append(
                    InventoryLedgerOperation.ReservationExpired,
                    reservation.Item,
                    reservation.Quantity,
                    reservation.IdempotencyKey,
                    currentTick,
                    _state.Id,
                    reservation.Token,
                    out _);
                if (!ledgerResult.IsSuccess)
                {
                    return Result<IReadOnlyList<ReservationToken>>.Failure(ledgerResult.Error);
                }

                long newReservedRaw = balance.Reserved.Raw - reservation.Quantity.Raw;
                nextItems[reservation.Item] = new Balance(balance.OnHand, new Fixed64(newReservedRaw));
                nextReservations[reservation.Token] = reservation with { State = ReservationState.Expired };
                nextLedger = ledgerResult.Value;
                nextVersion = newVersion;
                expiredTokens.Add(reservation.Token);
            }

            AggregateState nextState = new(
                _state.Id,
                _state.Capacity,
                _state.Status,
                nextVersion,
                nextItems,
                nextReservations,
                _state.Idempotency,
                nextLedger);
            nextState.ThrowIfInvalid();
            _state = nextState;

            return Result<IReadOnlyList<ReservationToken>>.Success(
                new ReadOnlyCollection<ReservationToken>(expiredTokens));
        }

        private Result<Unit> ValidateItemDefinition(DefinitionRef reference)
        {
            Result<DefinitionRecord> lookup = _definitions.Get(reference);
            if (!lookup.IsSuccess)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.ItemDefinitionMissing,
                    lookup.Error.Message));
            }

            DefinitionRecord? record = lookup.Value;
            if (record is null ||
                record.Reference != reference ||
                string.IsNullOrWhiteSpace(record.OwnerModuleId) ||
                string.IsNullOrWhiteSpace(record.PayloadSchema.Value) ||
                record.PayloadSchemaVersion < 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.ItemDefinitionIncomplete,
                    "Resolved item definition is incomplete or does not match the requested reference."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<ReservationToken> DeriveReservationToken(
            ObjectRef inventory,
            ItemStackKey stack,
            IdempotencyKey idempotencyKey,
            CommandId? commandId)
        {
            List<byte> buffer = [];
            buffer.AddRange(ReservationTokenDomainLabel);
            AppendInt32(buffer, StableIdDerivation.AlgorithmVersion);
            AppendUInt64(buffer, inventory.World.High);
            AppendUInt64(buffer, inventory.World.Low);
            if (!AppendLengthPrefixedUtf8(buffer, inventory.Kind.Value) ||
                !AppendLengthPrefixedUtf8(buffer, stack.ItemDefinition.Id.Namespace) ||
                !AppendLengthPrefixedUtf8(buffer, stack.ItemDefinition.Id.Name))
            {
                return Result<ReservationToken>.Failure(InvalidArgument(
                    "Reservation token derivation input is invalid.",
                    "One of the identity strings cannot be encoded as UTF-8."));
            }

            AppendUInt64(buffer, inventory.Id.High);
            AppendUInt64(buffer, inventory.Id.Low);
            AppendInt32(buffer, stack.ItemDefinition.Version.Major);
            AppendInt32(buffer, stack.ItemDefinition.Version.Minor);
            AppendInt32(buffer, stack.ItemDefinition.Version.Patch);
            if (!AppendLengthPrefixedUtf8(buffer, stack.ItemDefinition.ContentHash) ||
                !AppendLengthPrefixedUtf8(buffer, stack.QualityKey) ||
                !AppendLengthPrefixedUtf8(buffer, idempotencyKey.Value))
            {
                return Result<ReservationToken>.Failure(InvalidArgument(
                    "Reservation token derivation input is invalid.",
                    "One of the stack identity strings cannot be encoded as UTF-8."));
            }

            if (commandId is CommandId command)
            {
                buffer.Add(1);
                AppendUInt64(buffer, command.Value.High);
                AppendUInt64(buffer, command.Value.Low);
            }
            else
            {
                buffer.Add(0);
            }

            byte[] digest = SHA256.HashData(buffer.ToArray());
            StableId parent = new(
                BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong))),
                BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong))));
            if (parent.IsEmpty)
            {
                return Result<ReservationToken>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Reservation token derivation produced an empty parent identifier."));
            }

            Result<StableId> derived = StableIdDerivation.Derive(parent, ReservationTokenNamespace, ReservationTokenOrdinal);
            if (!derived.IsSuccess)
            {
                return Result<ReservationToken>.Failure(derived.Error);
            }

            if (derived.Value.IsEmpty)
            {
                return Result<ReservationToken>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Reservation token derivation produced an empty token."));
            }

            return Result<ReservationToken>.Success(new ReservationToken(derived.Value));
        }

        private static bool AppendLengthPrefixedUtf8(List<byte> buffer, string value)
        {
            if (!InventoryContractValidation.TryEncodeUtf8(value, out byte[] bytes))
            {
                return false;
            }

            AppendInt32(buffer, bytes.Length);
            buffer.AddRange(bytes);
            return true;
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

        private static bool IsWithinCapacity(AggregateState state, Fixed64 additionalQuantity)
        {
            Int128 total = additionalQuantity.Raw;
            foreach (Balance balance in state.Items.Values)
            {
                total += balance.OnHand.Raw;
                total += balance.Reserved.Raw;
            }

            return total <= (Int128)state.Capacity.Raw;
        }

        private static Result<Unit> ValidateBalanceInvariant(Balance balance)
        {
            if (balance.OnHand.Raw < 0 || balance.Reserved.Raw < 0 || balance.Reserved.Raw > balance.OnHand.Raw)
            {
                return Result<Unit>.Failure(CoreInvariant("Inventory balance invariant is broken."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateReservationFields(ItemReservation reservation)
        {
            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(reservation.Token, nameof(reservation.Token));
            if (!tokenValidation.IsSuccess)
            {
                return tokenValidation;
            }

            Result<Unit> stackValidation = InventoryContractValidation.ValidateStack(reservation.Item, nameof(reservation.Item));
            if (!stackValidation.IsSuccess)
            {
                return stackValidation;
            }

            Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(
                reservation.IdempotencyKey,
                nameof(reservation.IdempotencyKey));
            if (!keyValidation.IsSuccess)
            {
                return keyValidation;
            }

            if (reservation.Quantity.Raw <= 0 ||
                reservation.ExpiryTick < 0 ||
                reservation.OwnerVersion < 0 ||
                !InventoryContractValidation.IsDefinedReservationState(reservation.State))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Inventory reservation fields are invalid."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static bool TryNextVersion(long currentVersion, out long nextVersion)
        {
            if (currentVersion == long.MaxValue)
            {
                nextVersion = 0;
                return false;
            }

            nextVersion = currentVersion + 1;
            return true;
        }

        private static IReadOnlyList<Contracts.InventoryChanged> SingleEvent(Contracts.InventoryChanged changed)
        {
            return Array.AsReadOnly(new[] { changed });
        }

        private static InventorySnapshot BuildSnapshot(AggregateState state)
        {
            List<InventoryItemBalance> items = new(state.Items.Count);
            foreach (KeyValuePair<ItemStackKey, Balance> entry in state.Items)
            {
                items.Add(new InventoryItemBalance(entry.Key, entry.Value.OnHand, entry.Value.Reserved));
            }

            return new InventorySnapshot(
                state.Id,
                state.Version,
                state.Capacity,
                new ReadOnlyCollection<InventoryItemBalance>(items));
        }

        private static InventoryState BuildInventoryState(AggregateState state)
        {
            SortedDictionary<ItemStackKey, Fixed64> onHand = new(ItemStackKeyComparer.Instance);
            SortedDictionary<ItemStackKey, Fixed64> reserved = new(ItemStackKeyComparer.Instance);
            foreach (KeyValuePair<ItemStackKey, Balance> entry in state.Items)
            {
                onHand[entry.Key] = entry.Value.OnHand;
                reserved[entry.Key] = entry.Value.Reserved;
            }

            SortedDictionary<ReservationToken, ItemReservation> reservations =
                new(state.Reservations, ReservationTokenComparer.Instance);
            List<InventoryIdempotencyRecord> idempotency = new(state.Idempotency.Values);

            return new InventoryState(
                state.Id,
                state.Version,
                state.Capacity,
                new ReadOnlyDictionary<ItemStackKey, Fixed64>(onHand),
                new ReadOnlyDictionary<ItemStackKey, Fixed64>(reserved),
                new ReadOnlyDictionary<ReservationToken, ItemReservation>(reservations),
                state.Ledger.Sequence,
                state.Ledger.Entries,
                state.Status,
                new ReadOnlyCollection<InventoryIdempotencyRecord>(idempotency));
        }

        private static AggregateState CreateStateOrThrow(
            ObjectRef inventory,
            Fixed64 capacity,
            IDefinitionProvider definitions,
            IReadOnlyList<InventoryItemBalance>? initialItems,
            long initialVersion)
        {
            Result<AggregateState> result = BuildInitialState(inventory, capacity, definitions, initialItems, initialVersion);
            if (!result.IsSuccess)
            {
                throw new ArgumentException(result.Error.Message, nameof(inventory));
            }

            return result.Value;
        }

        private static Result<AggregateState> BuildInitialState(
            ObjectRef inventory,
            Fixed64 capacity,
            IDefinitionProvider? definitions,
            IReadOnlyList<InventoryItemBalance>? initialItems,
            long initialVersion)
        {
            if (definitions is null)
            {
                return StateFailure("Definition provider is required.");
            }

            Result<Unit> refValidation = InventoryContractValidation.ValidateObjectRef(inventory, nameof(inventory));
            if (!refValidation.IsSuccess)
            {
                return Result<AggregateState>.Failure(refValidation.Error);
            }

            if (capacity.Raw < 0)
            {
                return StateFailure("Inventory capacity cannot be negative.");
            }

            if (initialVersion < 0)
            {
                return StateFailure("Initial inventory version cannot be negative.");
            }

            SortedDictionary<ItemStackKey, Balance> items = new(ItemStackKeyComparer.Instance);
            Int128 total = 0;
            if (initialItems is not null)
            {
                foreach (InventoryItemBalance? balance in initialItems)
                {
                    if (balance is null)
                    {
                        return StateFailure("Initial inventory balance cannot be null.");
                    }

                    Result<Unit> stackValidation = InventoryContractValidation.ValidateStack(balance.Stack, nameof(initialItems));
                    if (!stackValidation.IsSuccess)
                    {
                        return Result<AggregateState>.Failure(stackValidation.Error);
                    }

                    if (balance.OnHand.Raw < 0 || balance.Reserved.Raw != 0)
                    {
                        return StateFailure("Initial inventory balances must be non-negative and unreserved.");
                    }

                    if (items.ContainsKey(balance.Stack))
                    {
                        return StateFailure("Initial inventory contains a duplicate item stack.");
                    }

                    Result<Unit> definitionValidation = ValidateItemDefinition(
                        definitions,
                        balance.Stack.ItemDefinition);
                    if (!definitionValidation.IsSuccess)
                    {
                        return Result<AggregateState>.Failure(definitionValidation.Error);
                    }

                    items[balance.Stack] = new Balance(balance.OnHand, Fixed64.Zero);
                    total += balance.OnHand.Raw;
                    if (total > (Int128)capacity.Raw)
                    {
                        return StateFailure("Initial inventory exceeds capacity.");
                    }
                }
            }

            return Result<AggregateState>.Success(new AggregateState(
                inventory,
                capacity,
                InventoryStatus.Active,
                initialVersion,
                items,
                new SortedDictionary<ReservationToken, ItemReservation>(ReservationTokenComparer.Instance),
                new SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>(),
                ReservationLedger.Empty));
        }

        private static Result<Unit> ValidateItemDefinition(IDefinitionProvider definitions, DefinitionRef reference)
        {
            Result<DefinitionRecord> lookup = definitions.Get(reference);
            if (!lookup.IsSuccess)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.ItemDefinitionMissing,
                    lookup.Error.Message));
            }

            DefinitionRecord? record = lookup.Value;
            if (record is null ||
                record.Reference != reference ||
                string.IsNullOrWhiteSpace(record.OwnerModuleId) ||
                string.IsNullOrWhiteSpace(record.PayloadSchema.Value) ||
                record.PayloadSchemaVersion < 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    InventoryErrorReasons.ItemDefinitionIncomplete,
                    "Resolved item definition is incomplete or does not match the requested reference."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<AggregateState> BuildStateFromDto(InventoryState? state)
        {
            if (state is null)
            {
                return StateFailure("Inventory state DTO is null.");
            }

            Result<Unit> refValidation = InventoryContractValidation.ValidateObjectRef(state.Id, nameof(state.Id));
            if (!refValidation.IsSuccess)
            {
                return StateFailure(refValidation.Error.Message);
            }

            if (state.Version < 0)
            {
                return StateFailure("Inventory version cannot be negative.");
            }

            if (state.Capacity.Raw < 0)
            {
                return StateFailure("Inventory capacity cannot be negative.");
            }

            if (!InventoryContractValidation.IsDefinedStatus(state.Status))
            {
                return StateFailure("Inventory status is undefined.");
            }

            if (state.OnHand is null || state.Reserved is null || state.Reservations is null)
            {
                return StateFailure("Inventory state collections are required.");
            }

            SortedSet<ItemStackKey> stackKeys = new(ItemStackKeyComparer.Instance);
            foreach (ItemStackKey key in state.OnHand.Keys)
            {
                if (key is null)
                {
                    return StateFailure("Inventory OnHand contains a null item stack key.");
                }

                Result<Unit> stackValidation = InventoryContractValidation.ValidateStack(key, nameof(state.OnHand));
                if (!stackValidation.IsSuccess)
                {
                    return StateFailure(stackValidation.Error.Message);
                }

                stackKeys.Add(key);
            }

            foreach (ItemStackKey key in state.Reserved.Keys)
            {
                if (key is null)
                {
                    return StateFailure("Inventory Reserved contains a null item stack key.");
                }

                Result<Unit> stackValidation = InventoryContractValidation.ValidateStack(key, nameof(state.Reserved));
                if (!stackValidation.IsSuccess)
                {
                    return StateFailure(stackValidation.Error.Message);
                }

                stackKeys.Add(key);
            }

            SortedDictionary<ItemStackKey, Balance> items = new(ItemStackKeyComparer.Instance);
            Int128 capacityUsage = 0;
            foreach (ItemStackKey key in stackKeys)
            {
                Fixed64 onHand = state.OnHand.TryGetValue(key, out Fixed64 onHandValue) ? onHandValue : Fixed64.Zero;
                Fixed64 reserved = state.Reserved.TryGetValue(key, out Fixed64 reservedValue) ? reservedValue : Fixed64.Zero;
                if (onHand.Raw < 0 || reserved.Raw < 0 || reserved.Raw > onHand.Raw)
                {
                    return StateFailure("Inventory balance contains a negative value or Reserved exceeds OnHand.");
                }

                items[key] = new Balance(onHand, reserved);
                capacityUsage += onHand.Raw;
                capacityUsage += reserved.Raw;
                if (capacityUsage > (Int128)state.Capacity.Raw)
                {
                    return StateFailure("Inventory balances exceed capacity.");
                }
            }

            SortedDictionary<ReservationToken, ItemReservation> reservations =
                new(ReservationTokenComparer.Instance);
            SortedSet<IdempotencyKey> reservationCreationKeys = [];
            foreach (KeyValuePair<ReservationToken, ItemReservation> entry in state.Reservations)
            {
                if (entry.Key.Value.IsEmpty)
                {
                    return StateFailure("Inventory reservation token is empty.");
                }

                ItemReservation? reservation = entry.Value;
                if (reservation is null)
                {
                    return StateFailure("Inventory reservation entry is null.");
                }

                if (reservation.Token != entry.Key)
                {
                    return StateFailure("Inventory reservation token does not match its dictionary key.");
                }

                Result<Unit> reservationValidation = ValidateReservationFields(reservation);
                if (!reservationValidation.IsSuccess)
                {
                    return StateFailure(reservationValidation.Error.Message);
                }

                if (reservation.OwnerVersion > state.Version)
                {
                    return StateFailure("Inventory reservation owner version exceeds inventory version.");
                }

                if (!items.ContainsKey(reservation.Item))
                {
                    return StateFailure("Inventory reservation references an unknown item stack.");
                }

                if (!reservationCreationKeys.Add(reservation.IdempotencyKey))
                {
                    return StateFailure("Inventory reservations contain a duplicate creation idempotency key.");
                }

                reservations[entry.Key] = reservation;
            }

            SortedDictionary<ItemStackKey, long> activeReservedSums = new(ItemStackKeyComparer.Instance);
            foreach (ItemReservation reservation in reservations.Values)
            {
                if (reservation.State != ReservationState.Reserved)
                {
                    continue;
                }

                long current = activeReservedSums.TryGetValue(reservation.Item, out long sum) ? sum : 0;
                if (!InventoryContractValidation.TryAddNonNegativeRaw(current, reservation.Quantity.Raw, out long next))
                {
                    return StateFailure("Inventory reserved reservation sum overflow.");
                }

                activeReservedSums[reservation.Item] = next;
            }

            foreach (KeyValuePair<ItemStackKey, Balance> entry in items)
            {
                long expectedReserved = activeReservedSums.TryGetValue(entry.Key, out long sum) ? sum : 0;
                if (entry.Value.Reserved.Raw != expectedReserved)
                {
                    return StateFailure("Inventory Reserved balance does not match active reservations.");
                }
            }

            Result<ReservationLedger> ledgerResult = ReservationLedger.Restore(state.LedgerSequence, state.Ledger);
            if (!ledgerResult.IsSuccess)
            {
                return StateFailure(ledgerResult.Error.Message);
            }

            Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>> idempotencyResult =
                BuildIdempotencyIndex(state, reservations, ledgerResult.Value);
            if (!idempotencyResult.IsSuccess)
            {
                return StateFailure(idempotencyResult.Error.Message);
            }

            return Result<AggregateState>.Success(new AggregateState(
                state.Id,
                state.Capacity,
                state.Status,
                state.Version,
                items,
                reservations,
                idempotencyResult.Value,
                ledgerResult.Value));
        }

        private static Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>> BuildIdempotencyIndex(
            InventoryState state,
            SortedDictionary<ReservationToken, ItemReservation> reservations,
            ReservationLedger ledger)
        {
            SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord> index = new();
            if (state.Idempotency is not null)
            {
                foreach (InventoryIdempotencyRecord? record in state.Idempotency)
                {
                    if (record is null)
                    {
                        return IdempotencyFailure("Inventory idempotency record is null.");
                    }

                    Result<Unit> keyValidation = InventoryContractValidation.ValidateIdempotencyKey(
                        record.Key,
                        nameof(record.Key));
                    if (!keyValidation.IsSuccess)
                    {
                        return Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>>.Failure(
                            keyValidation.Error);
                    }

                    if (index.ContainsKey(record.Key))
                    {
                        return IdempotencyFailure("Inventory idempotency index contains a duplicate key.");
                    }

                    Result<Unit> recordValidation = ValidateIdempotencyRecord(record, reservations, state.Version);
                    if (!recordValidation.IsSuccess)
                    {
                        return Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>>.Failure(
                            recordValidation.Error);
                    }

                    index[record.Key] = record;
                }

                return Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>>.Success(index);
            }

            foreach (LedgerEntry entry in ledger.Entries)
            {
                switch (entry.Operation)
                {
                    case InventoryLedgerOperation.ReservationCreated:
                        {
                            ItemReservation? reservation = FindReservation(entry, reservations);
                            if (reservation is not null && !index.ContainsKey(entry.IdempotencyKey))
                            {
                                long resultVersion = reservation.OwnerVersion == long.MaxValue
                                    ? reservation.OwnerVersion
                                    : reservation.OwnerVersion + 1;
                                index[entry.IdempotencyKey] = new InventoryIdempotencyRecord(
                                    entry.IdempotencyKey,
                                    InventoryIdempotencyOperation.Reserve,
                                    reservation.Token,
                                    reservation.Item,
                                    reservation.Quantity,
                                    reservation.OwnerVersion,
                                    reservation.ExpiryTick,
                                    resultVersion);
                            }

                            break;
                        }

                    case InventoryLedgerOperation.ReservationCommitted:
                        {
                            if (entry.Reservation is ReservationToken token &&
                                reservations.TryGetValue(token, out ItemReservation? reservation) &&
                                !index.ContainsKey(entry.IdempotencyKey))
                            {
                                index[entry.IdempotencyKey] = new InventoryIdempotencyRecord(
                                    entry.IdempotencyKey,
                                    InventoryIdempotencyOperation.CommitReservation,
                                    reservation.Token,
                                    reservation.Item,
                                    reservation.Quantity,
                                    reservation.OwnerVersion,
                                    reservation.ExpiryTick,
                                    reservation.OwnerVersion);
                            }

                            break;
                        }

                    case InventoryLedgerOperation.ReservationReleased:
                        {
                            if (entry.Reservation is ReservationToken token &&
                                reservations.TryGetValue(token, out ItemReservation? reservation) &&
                                !index.ContainsKey(entry.IdempotencyKey))
                            {
                                index[entry.IdempotencyKey] = new InventoryIdempotencyRecord(
                                    entry.IdempotencyKey,
                                    InventoryIdempotencyOperation.ReleaseReservation,
                                    reservation.Token,
                                    reservation.Item,
                                    reservation.Quantity,
                                    reservation.OwnerVersion,
                                    reservation.ExpiryTick,
                                    reservation.OwnerVersion);
                            }

                            break;
                        }

                    default:
                        break;
                }
            }

            return Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>>.Success(index);
        }

        private static Result<Unit> ValidateIdempotencyRecord(
            InventoryIdempotencyRecord record,
            SortedDictionary<ReservationToken, ItemReservation> reservations,
            long inventoryVersion)
        {
            if (!InventoryContractValidation.IsDefinedIdempotencyOperation(record.Operation))
            {
                return IdempotencyFailureUnit("Inventory idempotency record operation is undefined.");
            }

            if (record.ResultVersion < 0)
            {
                return IdempotencyFailureUnit("Inventory idempotency record result version cannot be negative.");
            }

            if (record.ExpectedVersion < 0 || record.ExpiresAtTick < 0)
            {
                return IdempotencyFailureUnit("Inventory idempotency record versions and expiry must be non-negative.");
            }

            if (record.Token is not ReservationToken token)
            {
                return IdempotencyFailureUnit("Inventory idempotency record token is required.");
            }

            Result<Unit> tokenValidation = InventoryContractValidation.ValidateToken(token, nameof(record.Token));
            if (!tokenValidation.IsSuccess)
            {
                return tokenValidation;
            }

            if (!reservations.TryGetValue(token, out ItemReservation? reservation))
            {
                return IdempotencyFailureUnit("Inventory idempotency record references an unknown reservation token.");
            }

            if (record.Operation == InventoryIdempotencyOperation.Reserve)
            {
                if (record.Item is null || record.Quantity.Raw <= 0)
                {
                    return IdempotencyFailureUnit("Inventory reserve idempotency record is incomplete.");
                }

                if (reservation.IdempotencyKey != record.Key ||
                    reservation.Item != record.Item ||
                    reservation.Quantity != record.Quantity ||
                    reservation.OwnerVersion != record.ExpectedVersion ||
                    reservation.ExpiryTick != record.ExpiresAtTick ||
                    reservation.OwnerVersion > inventoryVersion)
                {
                    return IdempotencyFailureUnit("Inventory reserve idempotency record does not match its reservation.");
                }
            }
            else if (record.Operation == InventoryIdempotencyOperation.CommitReservation)
            {
                if (reservation.State != ReservationState.Committed)
                {
                    return IdempotencyFailureUnit("Inventory commit idempotency record does not match reservation state.");
                }

                if (record.Item is not null && record.Item != reservation.Item)
                {
                    return IdempotencyFailureUnit("Inventory commit idempotency record item does not match its reservation.");
                }

                if (record.Quantity.Raw > 0 && record.Quantity != reservation.Quantity)
                {
                    return IdempotencyFailureUnit("Inventory commit idempotency record quantity does not match its reservation.");
                }
            }
            else
            {
                if (reservation.State is not (ReservationState.Released or ReservationState.Expired))
                {
                    return IdempotencyFailureUnit("Inventory release idempotency record does not match reservation state.");
                }

                if (record.Item is not null && record.Item != reservation.Item)
                {
                    return IdempotencyFailureUnit("Inventory release idempotency record item does not match its reservation.");
                }

                if (record.Quantity.Raw > 0 && record.Quantity != reservation.Quantity)
                {
                    return IdempotencyFailureUnit("Inventory release idempotency record quantity does not match its reservation.");
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static ItemReservation? FindReservation(
            LedgerEntry entry,
            SortedDictionary<ReservationToken, ItemReservation> reservations)
        {
            if (entry.Reservation is ReservationToken token)
            {
                return reservations.TryGetValue(token, out ItemReservation? reservation) ? reservation : null;
            }

            ItemReservation? match = null;
            foreach (ItemReservation reservation in reservations.Values)
            {
                if (reservation.IdempotencyKey == entry.IdempotencyKey &&
                    reservation.Item == entry.Item &&
                    reservation.Quantity == entry.Quantity)
                {
                    if (match is not null)
                    {
                        return null;
                    }

                    match = reservation;
                }
            }

            return match;
        }

        private static GsrError ExpectedVersionConflict()
        {
            return new GsrError(
                ErrorCode.ConcurrencyConflict,
                InventoryErrorReasons.ExpectedVersionMismatch,
                "Inventory version changed after transaction prepare.");
        }

        private static GsrError IdempotencyConflict(string detail)
        {
            return new GsrError(ErrorCode.ConcurrencyConflict, InventoryErrorReasons.IdempotencyConflict, detail);
        }

        private static GsrError InvalidArgument(string message, string detail)
        {
            return new GsrError(ErrorCode.InvalidArgument, message, detail);
        }

        private static GsrError InvalidState(string message, string detail)
        {
            return new GsrError(ErrorCode.InvalidState, message, detail);
        }

        private static GsrError CoreInvariant(string message)
        {
            return new GsrError(ErrorCode.CoreInvariantViolation, message);
        }

        private static Result<BuiltMutation<T>> Failure<T>(GsrError error)
        {
            return Result<BuiltMutation<T>>.Failure(error);
        }

        private static Result<AggregateState> StateFailure(string message)
        {
            return Result<AggregateState>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
        }

        private static Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>> IdempotencyFailure(string message)
        {
            return Result<SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                message));
        }

        private static Result<Unit> IdempotencyFailureUnit(string message)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
        }

        private sealed class ReservationTokenComparer : IComparer<ReservationToken>
        {
            public static ReservationTokenComparer Instance { get; } = new();

            public int Compare(ReservationToken x, ReservationToken y)
            {
                return x.Value.CompareTo(y.Value);
            }
        }

        private sealed class DueReservationComparer : IComparer<ItemReservation>
        {
            public static DueReservationComparer Instance { get; } = new();

            public int Compare(ItemReservation? x, ItemReservation? y)
            {
                if (ReferenceEquals(x, y))
                {
                    return 0;
                }

                if (x is null)
                {
                    return -1;
                }

                if (y is null)
                {
                    return 1;
                }

                int expiryComparison = x.ExpiryTick.CompareTo(y.ExpiryTick);
                return expiryComparison != 0 ? expiryComparison : x.Token.Value.CompareTo(y.Token.Value);
            }
        }

        private readonly record struct Balance(Fixed64 OnHand, Fixed64 Reserved);

        private sealed record BuiltMutation<T>(
            T Value,
            AggregateState? NextState,
            long NewVersion,
            IReadOnlyList<Contracts.InventoryChanged> Events,
            bool IsReplay);

        private sealed class AggregateState
        {
            public AggregateState(
                ObjectRef id,
                Fixed64 capacity,
                InventoryStatus status,
                long version,
                SortedDictionary<ItemStackKey, Balance> items,
                SortedDictionary<ReservationToken, ItemReservation> reservations,
                SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord> idempotency,
                ReservationLedger ledger)
            {
                Id = id;
                Capacity = capacity;
                Status = status;
                Version = version;
                Items = items;
                Reservations = reservations;
                Idempotency = idempotency;
                Ledger = ledger;
            }

            public ObjectRef Id { get; }

            public Fixed64 Capacity { get; }

            public InventoryStatus Status { get; }

            public long Version { get; }

            public SortedDictionary<ItemStackKey, Balance> Items { get; }

            public SortedDictionary<ReservationToken, ItemReservation> Reservations { get; }

            public SortedDictionary<IdempotencyKey, InventoryIdempotencyRecord> Idempotency { get; }

            public ReservationLedger Ledger { get; }

            public void ThrowIfInvalid()
            {
                if (Version < 0 ||
                    Capacity.Raw < 0 ||
                    !InventoryContractValidation.IsDefinedStatus(Status))
                {
                    throw new InvalidOperationException("Inventory state invariants are broken.");
                }

                Int128 total = 0;
                foreach (KeyValuePair<ItemStackKey, Balance> entry in Items)
                {
                    if (entry.Value.OnHand.Raw < 0 ||
                        entry.Value.Reserved.Raw < 0 ||
                        entry.Value.Reserved.Raw > entry.Value.OnHand.Raw)
                    {
                        throw new InvalidOperationException("Inventory balance invariant is broken.");
                    }

                    total += entry.Value.OnHand.Raw;
                    total += entry.Value.Reserved.Raw;
                }

                if (total > (Int128)Capacity.Raw)
                {
                    throw new InvalidOperationException("Inventory capacity invariant is broken.");
                }
            }
        }
    }
}
