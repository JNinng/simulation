using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;

namespace Gsr.Abstractions.Commands;

/// <summary>
/// Stable identifier of a proposed command. Idempotent commit uses it together with
/// <see cref="IdempotencyKey"/> to identify replays.
/// </summary>
public readonly record struct CommandId(StableId Value) : IComparable<CommandId>
{
    public bool IsEmpty => Value.IsEmpty;

    public int CompareTo(CommandId other) => Value.CompareTo(other.Value);
}

/// <summary>
/// Stable idempotency key supplied by the command producer. Within the commit coordinator's idempotency
/// retention window, equal keys must not execute a command twice; outside it the command is executed as new.
/// </summary>
public readonly record struct IdempotencyKey(string Value) : IComparable<IdempotencyKey>
{
    public int CompareTo(IdempotencyKey other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>
/// Typed command proposal accepted by <see cref="ICommandProposalSink"/> and handled by the commit phase.
/// Only immutable identity, schema identity, and schema version are common to every command; domain fields live
/// on the concrete implementation.
/// </summary>
public interface ICommand
{
    CommandId Id { get; }

    SchemaId Schema { get; }

    int SchemaVersion { get; }
}
