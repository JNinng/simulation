using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Transactions;

/// <summary>Stable identifier of one domain transaction.</summary>
public readonly record struct TransactionId(StableId Value);

/// <summary>
/// Deterministic token identifying a resource reservation owned by a domain aggregate. The token is not itself a
/// write capability; only the owning aggregate may validate, commit, release, or expire it.
/// </summary>
public readonly record struct ReservationToken(StableId Value);

/// <summary>Lifecycle state of a domain transaction.</summary>
public enum TransactionState : byte
{
    Created = 0,
    Preparing = 1,
    Prepared = 2,
    Committed = 3,
    Aborted = 4,
    Faulted = 5,
}

/// <summary>Outcome of a domain transaction commit attempt.</summary>
public sealed record TransactionResult(
    TransactionId Id,
    TransactionState State,
    ErrorCode ErrorCode,
    string? Reason,
    long? NewVersion);

/// <summary>
/// Domain transaction protocol. Prepare validates and reserves tokens without changing final authoritative values;
/// Commit applies atomically under the single logical commit coordinator; Rollback is idempotent.
/// </summary>
public interface IDomainTransaction
{
    /// <summary>Stable transaction identifier.</summary>
    TransactionId Id { get; }

    /// <summary>Current transaction lifecycle state.</summary>
    TransactionState State { get; }

    /// <summary>Validates and prepares the transaction without publishing final authoritative state.</summary>
    Result<Unit> Prepare(in TransactionContext context);

    /// <summary>Commits the prepared transaction atomically, or fails without partially applied state.</summary>
    TransactionResult Commit(in TransactionContext context);

    /// <summary>Rolls back an uncommitted transaction; repeated rollback is idempotent.</summary>
    Result<Unit> Rollback(in TransactionContext context);
}

/// <summary>Coordinator-supplied execution context for a domain transaction.</summary>
public sealed record TransactionContext(
    WorldId WorldId,
    long Tick,
    CausalityId Causality,
    string IssuerId,
    bool IsCommitAuthorized);

/// <summary>Generic reservation port implemented by resource-owning domains.</summary>
public interface IReservationService
{
    /// <summary>Reserves an amount of a resource kind for the owning object using optimistic concurrency.</summary>
    Result<ReservationToken> Reserve(
        ObjectRef owner,
        string resourceKindId,
        Fixed64 amount,
        long expectedVersion,
        long expiryTick,
        IdempotencyKey key);

    /// <summary>Commits a reservation; repeated calls with the same idempotency key are idempotent.</summary>
    Result<Unit> Commit(ReservationToken token, IdempotencyKey key);

    /// <summary>Releases a reservation; repeated calls with the same idempotency key are idempotent.</summary>
    Result<Unit> Release(ReservationToken token, IdempotencyKey key);
}
