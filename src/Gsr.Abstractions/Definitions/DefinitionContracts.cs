using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Abstractions.Definitions;

/// <summary>
/// Immutable, versioned content definition record. <see cref="Payload"/> is a schema-versioned opaque payload,
/// not world runtime state. Registries copy the payload bytes and never retain a caller-owned mutable buffer.
/// </summary>
public sealed record DefinitionRecord(
    DefinitionRef Reference,
    SchemaId PayloadSchema,
    int PayloadSchemaVersion,
    string OwnerModuleId,
    bool RequiredForActivation,
    ReadOnlyMemory<byte> Payload);

/// <summary>
/// Read-only definition catalog lookups. Implementations must return immutable snapshots and reject invalid
/// references explicitly.
/// </summary>
public interface IDefinitionProvider
{
    /// <summary>Returns the exact definition matching id, version, and content hash.</summary>
    Result<DefinitionRecord> Get(DefinitionRef reference);

    /// <summary>Returns the current active definition reference for the identifier.</summary>
    Result<DefinitionRef> Resolve(DefinitionId id);

    /// <summary>Returns matching definition references sorted with ordinal, culture-independent ordering.</summary>
    IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix);
}

/// <summary>
/// Safe-point definition catalog writes. Register and Retire are configuration/safe-point operations, never
/// hot-path mutations during a tick.
/// </summary>
public interface IDefinitionRegistry : IDefinitionProvider
{
    /// <summary>Registers an immutable definition record; identical re-registration is idempotent.</summary>
    Result<Unit> Register(DefinitionRecord definition);

    /// <summary>Retires a definition only when no live authoritative references remain.</summary>
    Result<Unit> Retire(DefinitionRef definition);
}

/// <summary>
/// Typed identity of one live consumer of a definition (for example <c>gsr.rule-instance</c> plus its
/// <see cref="StableId"/>). Used for deterministic retirement diagnostics.
/// </summary>
public readonly record struct DefinitionReferenceDiagnostic(
    ObjectKindId ReferenceKind,
    StableId ReferenceId);

/// <summary>
/// Read-only safety port consulted by <see cref="IDefinitionRegistry.Retire"/> before removing a definition.
/// Implementations inspect authoritative runtime instances (rules, skills, crops, and similar consumers) and
/// return every live reference pinned to the exact <see cref="DefinitionRef"/>. An empty result permits retirement.
/// </summary>
public interface IDefinitionReferenceChecker
{
    Result<IReadOnlyList<DefinitionReferenceDiagnostic>> FindLiveReferences(DefinitionRef definition);
}
