using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;

namespace Gsr.Events.Contracts;

/// <summary>
/// Immutable committed fact. <see cref="Payload"/> carries only schema-versioned opaque bytes and must not be
/// mutated by callers.
/// </summary>
public sealed record EventEnvelope(
    EventId Id,
    EventTypeId Type,
    WorldId World,
    long SimulationTick,
    TimeDomainId TimeDomain,
    long DomainTimestamp,
    ObjectRef? Source,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth,
    uint Sequence,
    SchemaId Schema,
    int SchemaVersion,
    ReadOnlyMemory<byte> Payload);
