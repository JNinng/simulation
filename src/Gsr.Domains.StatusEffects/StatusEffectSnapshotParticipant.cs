using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.StatusEffects.Contracts;

namespace Gsr.Domains.StatusEffects.Contracts
{

    /// <summary>Schema identity and version for persisted status effect service snapshots.</summary>
    public static class StatusEffectSnapshotSchema
    {
        public const string ServiceSchemaIdValue = "gsr.status-effects.service.snapshot";
        public const int ServiceSchemaVersion = 1;

        public static SchemaId ServiceSchema { get; } = new(ServiceSchemaIdValue);
    }

    /// <summary>Persisted idempotency ledger entry retaining the request fingerprint fields and the immutable result
    /// returned by the original successful application.</summary>
    public sealed record StatusEffectIdempotencySnapshot(
        string IdempotencyKey,
        DefinitionRef Definition,
        ObjectRef Source,
        ObjectRef Target,
        ReadOnlyMemory<byte> Payload,
        CausalityId Causality,
        StatusEffectInstance Result);

    /// <summary>Persisted monotonic time watermark for one time domain.</summary>
    public sealed record StatusEffectTimeWatermark(
        TimeDomainId Domain,
        long Units);

    /// <summary>
    /// Strongly typed persisted snapshot DTO for <c>StatusEffectService</c>. Contains registered definitions,
    /// all instances with their full persisted fields (including RepairRequired remaining owned resources and Removed
    /// tombstones), removed tombstone identifiers, idempotency records, next deterministic instance ordinal, and time
    /// watermarks. Contains no runtime handlers, delegates, tasks, locks, wall-clock values, or runtime handles.
    /// </summary>
    public sealed record StatusEffectSnapshot(
        SchemaId Schema,
        int SchemaVersion,
        ulong NextInstanceOrdinal,
        IReadOnlyList<StatusEffectDefinition> Definitions,
        IReadOnlyList<StatusEffectInstance> Instances,
        IReadOnlyList<EffectInstanceId> RemovedTombstones,
        IReadOnlyList<StatusEffectIdempotencySnapshot> IdempotencyRecords,
        IReadOnlyList<StatusEffectTimeWatermark> TimeWatermarks);
}

namespace Gsr.Domains.StatusEffects.Runtime
{
    /// <summary>
    /// Thin typed bridge exposing service snapshot capture/restore without referencing Persistence.Abstractions.
    /// Persistence integration adapters (for example a PERSIST-003 ISnapshotParticipant bridge in a referencing
    /// composition project) can encode this DTO into a schema-versioned chunk and delegate capture/restore here.
    /// </summary>
    public sealed class StatusEffectSnapshotParticipant
    {
        public const string ParticipantIdValue = "gsr.status-effects.service";
        public const int CaptureOrderValue = 400;

        private readonly StatusEffectService _service;

        public StatusEffectSnapshotParticipant(StatusEffectService service)
        {
            ArgumentNullException.ThrowIfNull(service);
            _service = service;
        }

        public string ParticipantId => ParticipantIdValue;

        public int CaptureOrder => CaptureOrderValue;

        public StatusEffectSnapshot Capture() => _service.ExportSnapshot();

        public Result<Unit> Restore(StatusEffectSnapshot? snapshot) => _service.RestoreSnapshot(snapshot);
    }
}
