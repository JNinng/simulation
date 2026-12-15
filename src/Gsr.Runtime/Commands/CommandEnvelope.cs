using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Scheduling.Contracts;

namespace Gsr.Runtime.Commands;

/// <summary>
/// Transport and audit metadata for one command proposal. Typed command payload lives in the domain command
/// implementation; <see cref="Payload"/> bytes are for boundary/log/serialization use only.
/// </summary>
public sealed record CommandEnvelope(
    CommandId CommandId,
    WorldId WorldId,
    long TargetTick,
    string IssuerId,
    IdempotencyKey IdempotencyKey,
    long? ExpectedVersion,
    CausalityId Causality,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload);

/// <summary>
/// Resolves the commit metadata envelope belonging to a typed command proposal. Implementations bind envelopes
/// received at the boundary to the same command identity before the commit phase.
/// </summary>
public interface ICommandEnvelopeProvider
{
    Result<CommandEnvelope> Resolve(ICommand command);
}

/// <summary>
/// Execution context passed to a command handler. Handlers are invoked only with
/// <see cref="IsCommitAuthorized"/> set, and may re-check World, tick, permission, and expected version.
/// </summary>
public sealed record CommandContext(
    WorldId WorldId,
    long Tick,
    string IssuerId,
    CausalityId Causality,
    bool IsCommitAuthorized);

/// <summary>
/// Outcome of one command. Rejected results never carry success events; accepted results may carry the immutable
/// events produced by the commit.
/// </summary>
public sealed record CommandResult(
    CommandId CommandId,
    bool Accepted,
    ErrorCode ErrorCode,
    string? Reason,
    long? NewVersion,
    IReadOnlyList<EventEnvelope> Events);

/// <summary>
/// Per-batch commit summary ordered by <see cref="CommandOrderKey"/>. Without an event queue wired, only
/// <see cref="EventId"/> values from newly accepted results are aggregated here; nothing is falsely reported
/// as enqueued.
/// </summary>
public sealed record CommitBatchResult(
    long Tick,
    int AcceptedCount,
    int RejectedCount,
    IReadOnlyList<CommandResult> Results,
    IReadOnlyList<EventId> PublishedEvents);

/// <summary>
/// Single logical commit authority for one World.
/// </summary>
public interface ICommitCoordinator
{
    CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers);
}
