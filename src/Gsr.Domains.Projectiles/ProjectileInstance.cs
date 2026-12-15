using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Spatial.Contracts;
using Gsr.Storage.Abstractions;

namespace Gsr.Domains.Projectiles.Contracts
{
    /// <summary>Persistence-stable lifecycle state of one projectile. Values are never renumbered.</summary>
    public enum ProjectileLifecycleState : byte
    {
        Active = 1,
        Retired = 2,
        Expired = 3,
    }

    /// <summary>Stable schemas, event types, and versions used by the projectile domain.</summary>
    public static class ProjectileSchemas
    {
        public const string SpawnCommandSchemaIdValue = "gsr.projectiles.spawn";
        public const int SpawnCommandSchemaVersion = 1;
        public const string StateSchemaIdValue = "gsr.projectiles.state";
        public const int StateSchemaVersion = 1;
        public const string SnapshotSchemaIdValue = "gsr.projectiles.snapshot";
        public const int SnapshotSchemaVersion = 1;
        public const string HitEventTypeIdValue = "gsr.projectiles.hit";
        public const string ExpiredEventTypeIdValue = "gsr.projectiles.expired";
        public const string RetiredEventTypeIdValue = "gsr.projectiles.retired";

        public static SchemaId SpawnCommandSchema { get; } = new(SpawnCommandSchemaIdValue);

        public static SchemaId StateSchema { get; } = new(StateSchemaIdValue);

        public static SchemaId SnapshotSchema { get; } = new(SnapshotSchemaIdValue);
    }

    /// <summary>
    /// Projectile spawn command (API-DOMAIN-003). Replaying the same command or reusing its causality with an
    /// identical normalized request is idempotent and returns the original projectile identifier.
    /// </summary>
    public sealed record ProjectileSpawnCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        DefinitionRef Definition,
        ObjectRef Owner,
        ObjectRef? Target,
        SpatialAnchor Position,
        SpatialCoordinate Velocity,
        CausalityId Causality) : ICommand;

    /// <summary>
    /// Immutable persisted projectile view (API-DOMAIN-003). <see cref="StatePayload"/> is defensively copied and
    /// compared by content; <see cref="RngState"/> is never null and carries the full deterministic stream state.
    /// </summary>
    public sealed record ProjectileState(
        StableId ProjectileId,
        DefinitionRef Definition,
        ObjectRef Owner,
        ObjectRef? Target,
        SpatialAnchor Position,
        SpatialCoordinate Velocity,
        TimeDomainId TimeDomain,
        long LaunchTick,
        long AgeUnits,
        long RemainingLifetimeUnits,
        RngStateDto RngState,
        int StateSchemaVersion,
        ReadOnlyMemory<byte> StatePayload)
    {
        private readonly RngStateDto _rngState =
            RngState ?? throw new ArgumentNullException(nameof(RngState));
        private readonly ReadOnlyMemory<byte> _statePayload =
            ProjectileInstanceValidation.CopyPayload(StatePayload);

        /// <summary>
        /// Full deterministic RNG stream state captured for this projectile lane. It is always populated at spawn
        /// (derived from the world seed, world identity, projectile identity, and definition stream policy) even
        /// when the motion model does not draw; DrawCount remains zero until a model actually draws.
        /// </summary>
        public RngStateDto RngState
        {
            get => _rngState;
            init => _rngState = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Defensive copy of the schema-versioned projectile state payload.</summary>
        public ReadOnlyMemory<byte> StatePayload
        {
            get => _statePayload;
            init => _statePayload = ProjectileInstanceValidation.CopyPayload(value);
        }

        public bool Equals(ProjectileState? other)
        {
            return other is not null &&
                ProjectileId == other.ProjectileId &&
                Definition == other.Definition &&
                Owner == other.Owner &&
                Target == other.Target &&
                Equals(Position, other.Position) &&
                Velocity == other.Velocity &&
                TimeDomain == other.TimeDomain &&
                LaunchTick == other.LaunchTick &&
                AgeUnits == other.AgeUnits &&
                RemainingLifetimeUnits == other.RemainingLifetimeUnits &&
                Equals(RngState, other.RngState) &&
                StateSchemaVersion == other.StateSchemaVersion &&
                _statePayload.Span.SequenceEqual(other._statePayload.Span);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(ProjectileId);
            hash.Add(Definition);
            hash.Add(Owner);
            hash.Add(Target);
            hash.Add(Position);
            hash.Add(Velocity);
            hash.Add(TimeDomain);
            hash.Add(LaunchTick);
            hash.Add(AgeUnits);
            hash.Add(RemainingLifetimeUnits);
            hash.Add(RngState);
            hash.Add(StateSchemaVersion);
            hash.Add(_statePayload.Length);
            foreach (byte value in _statePayload.Span)
            {
                hash.Add(value);
            }

            return hash.ToHashCode();
        }
    }

    /// <summary>Authoritative projectile registry/service contract (API-DOMAIN-003).</summary>
    public interface IProjectileService
    {
        Result<StableId> Spawn(ProjectileSpawnCommand command);

        Result<Unit> Retire(StableId projectileId, string reason);

        Result<ProjectileState> Get(StableId projectileId);
    }

    /// <summary>
    /// Logical clock reading supplied by an injected deterministic time port. Pause and speed multiplier are
    /// explicit logical inputs forwarded by <see cref="ProjectileProcessor.Advance"/>; no wall-clock time participates.
    /// </summary>
    public readonly record struct ProjectileTimeReading(
        long Tick,
        long Units,
        bool IsPaused = false,
        int SpeedMultiplier = 1);

    /// <summary>
    /// Injected logical clock port. Implementations must never read wall-clock time and must return the current
    /// tick and elapsed units for the requested domain.
    /// </summary>
    public interface IProjectileClock
    {
        Result<ProjectileTimeReading> GetNow(TimeDomainId domain);
    }

    /// <summary>Liveness classification reported by an injected projectile target resolver.</summary>
    public enum ProjectileTargetState : byte
    {
        Alive = 1,
        Missing = 2,
    }

    /// <summary>Validated target status returned by <see cref="IProjectileTargetResolver"/>.</summary>
    public readonly record struct ProjectileTargetStatus(ObjectRef Target, ProjectileTargetState State);

    /// <summary>Deterministic request for selecting a replacement target after target loss.</summary>
    public readonly record struct ProjectileRetargetQuery(
        StableId ProjectileId,
        ObjectRef Owner,
        DefinitionRef Definition,
        SpatialAnchor Position,
        ObjectKindId TargetKind,
        long SearchRadiusQuantized,
        ObjectRef PreviousTarget,
        long Tick);

    /// <summary>
    /// Injected target validation and retarget selection port. Target liveness and replacement selection must be
    /// deterministic and must not mutate gameplay state.
    /// </summary>
    public interface IProjectileTargetResolver
    {
        Result<ProjectileTargetStatus> ValidateTarget(ObjectRef target);

        Result<ObjectRef> SelectRetargetTarget(in ProjectileRetargetQuery query);
    }

    /// <summary>Stable schema and version of <see cref="ProjectileStatePayload"/>.</summary>
    public sealed record ProjectileStatePayload(
        StableId ProjectileId,
        ProjectileLifecycleState Lifecycle,
        long Version,
        int HitCount,
        long LaunchTick,
        long AgeUnits,
        long RemainingLifetimeUnits);

    /// <summary>
    /// Deterministic fixed-layout codec for <see cref="ProjectileStatePayload"/> version 1. Layout (56 bytes,
    /// little-endian): ProjectileId High/Low (16), Lifecycle (1), reserved zero (3), HitCount int32 (4),
    /// Version int64 (8), LaunchTick int64 (8), AgeUnits int64 (8), RemainingLifetimeUnits int64 (8).
    /// </summary>
    public static class ProjectileStatePayloadCodec
    {
        public const int EncodedLength = 56;

        public static ReadOnlyMemory<byte> Encode(ProjectileStatePayload payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            if (payload.ProjectileId.IsEmpty)
            {
                throw new ArgumentException("ProjectileId is empty.", nameof(payload));
            }

            if (!ProjectileInstanceValidation.IsDefinedLifecycle(payload.Lifecycle))
            {
                throw new ArgumentException("Projectile lifecycle state is not defined.", nameof(payload));
            }

            if (payload.Version <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(payload), "Projectile version must be positive.");
            }

            if (payload.HitCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(payload), "Hit count cannot be negative.");
            }

            if (payload.LaunchTick < 0 ||
                payload.AgeUnits < 0 ||
                payload.RemainingLifetimeUnits < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(payload),
                    "Lifecycle timing units cannot be negative.");
            }

            byte[] bytes = new byte[EncodedLength];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0, sizeof(ulong)), payload.ProjectileId.High);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8, sizeof(ulong)), payload.ProjectileId.Low);
            bytes[16] = (byte)payload.Lifecycle;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20, sizeof(int)), payload.HitCount);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24, sizeof(long)), payload.Version);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(32, sizeof(long)), payload.LaunchTick);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(40, sizeof(long)), payload.AgeUnits);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(48, sizeof(long)), payload.RemainingLifetimeUnits);
            return new ReadOnlyMemory<byte>(bytes);
        }

        public static Result<ProjectileStatePayload> Decode(ReadOnlyMemory<byte> payload, int schemaVersion)
        {
            if (schemaVersion != ProjectileSchemas.StateSchemaVersion)
            {
                return Result<ProjectileStatePayload>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Projectile state payload schema version is not supported.",
                    string.Create(CultureInfo.InvariantCulture, $"SchemaVersion={schemaVersion}.")));
            }

            if (payload.Length != EncodedLength)
            {
                return Result<ProjectileStatePayload>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile state payload has an invalid length.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Length={payload.Length}; Expected={EncodedLength}.")));
            }

            ReadOnlySpan<byte> span = payload.Span;
            if (span[17] != 0 || span[18] != 0 || span[19] != 0)
            {
                return Result<ProjectileStatePayload>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile state payload reserved bytes must be zero."));
            }

            StableId projectileId = new(
                BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(0, sizeof(ulong))),
                BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(8, sizeof(ulong))));
            ProjectileLifecycleState lifecycle = (ProjectileLifecycleState)span[16];
            int hitCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, sizeof(int)));
            long version = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(24, sizeof(long)));
            long launchTick = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(32, sizeof(long)));
            long ageUnits = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(40, sizeof(long)));
            long remainingLifetimeUnits = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(48, sizeof(long)));
            if (projectileId.IsEmpty ||
                !ProjectileInstanceValidation.IsDefinedLifecycle(lifecycle) ||
                hitCount < 0 ||
                version <= 0 ||
                launchTick < 0 ||
                ageUnits < 0 ||
                remainingLifetimeUnits < 0)
            {
                return Result<ProjectileStatePayload>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile state payload contains invalid field values."));
            }

            return Result<ProjectileStatePayload>.Success(new ProjectileStatePayload(
                projectileId,
                lifecycle,
                version,
                hitCount,
                launchTick,
                ageUnits,
                remainingLifetimeUnits));
        }
    }

    /// <summary>Marker interface for committed projectile domain events.</summary>
    public interface IProjectileEvent : IGameEvent
    {
        StableId ProjectileId { get; }

        ObjectRef Owner { get; }

        DefinitionRef Definition { get; }

        long Tick { get; }

        long EventSequence { get; }

        CausalityId Causality { get; }
    }

    /// <summary>Committed fact for one projectile hitting one target within its hit radius.</summary>
    public sealed record ProjectileHit(
        StableId ProjectileId,
        ObjectRef Owner,
        DefinitionRef Definition,
        ObjectRef Target,
        SpatialAnchor Position,
        SpatialCoordinate Velocity,
        long HitOrdinal,
        bool WithinLethalRadius,
        long Tick,
        long EventSequence,
        CausalityId Causality) : IProjectileEvent
    {
        public EventTypeId TypeId => new(ProjectileSchemas.HitEventTypeIdValue);
    }

    /// <summary>Committed fact for a projectile reaching zero remaining lifetime.</summary>
    public sealed record ProjectileExpired(
        StableId ProjectileId,
        ObjectRef Owner,
        DefinitionRef Definition,
        SpatialAnchor Position,
        long Tick,
        long EventSequence,
        CausalityId Causality) : IProjectileEvent
    {
        public EventTypeId TypeId => new(ProjectileSchemas.ExpiredEventTypeIdValue);
    }

    /// <summary>Committed fact for explicit retirement, hit-limit retirement, target-lost retirement, or retarget failure.</summary>
    public sealed record ProjectileRetired(
        StableId ProjectileId,
        ObjectRef Owner,
        DefinitionRef Definition,
        string Reason,
        SpatialAnchor Position,
        long Tick,
        long EventSequence,
        CausalityId Causality) : IProjectileEvent
    {
        public EventTypeId TypeId => new(ProjectileSchemas.RetiredEventTypeIdValue);
    }

    /// <summary>
    /// Strongly typed combat intent produced when a projectile hits a target. The projectile domain never mutates
    /// health directly and never references the Combat assembly; an integration/commit coordinator consumes this
    /// intent. <see cref="DamagePayload"/> is defensively copied and compared by content.
    /// </summary>
    public sealed record ProjectileHitIntent(
        StableId ProjectileId,
        ObjectRef Owner,
        DefinitionRef Definition,
        ObjectRef Target,
        SpatialAnchor Position,
        SpatialCoordinate Velocity,
        Fixed64 BaseDamage,
        Fixed64 Penetration,
        SchemaId DamagePayloadSchema,
        int DamagePayloadSchemaVersion,
        ReadOnlyMemory<byte> DamagePayload,
        bool WithinLethalRadius,
        CausalityId Causality,
        long Tick,
        long HitOrdinal)
    {
        private readonly ReadOnlyMemory<byte> _damagePayload =
            ProjectileInstanceValidation.CopyPayload(DamagePayload);

        /// <summary>Defensive copy of the schema-versioned damage payload.</summary>
        public ReadOnlyMemory<byte> DamagePayload
        {
            get => _damagePayload;
            init => _damagePayload = ProjectileInstanceValidation.CopyPayload(value);
        }

        public bool Equals(ProjectileHitIntent? other)
        {
            return other is not null &&
                ProjectileId == other.ProjectileId &&
                Owner == other.Owner &&
                Definition == other.Definition &&
                Target == other.Target &&
                Equals(Position, other.Position) &&
                Velocity == other.Velocity &&
                BaseDamage == other.BaseDamage &&
                Penetration == other.Penetration &&
                DamagePayloadSchema == other.DamagePayloadSchema &&
                DamagePayloadSchemaVersion == other.DamagePayloadSchemaVersion &&
                WithinLethalRadius == other.WithinLethalRadius &&
                Causality == other.Causality &&
                Tick == other.Tick &&
                HitOrdinal == other.HitOrdinal &&
                _damagePayload.Span.SequenceEqual(other._damagePayload.Span);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(ProjectileId);
            hash.Add(Owner);
            hash.Add(Definition);
            hash.Add(Target);
            hash.Add(Position);
            hash.Add(Velocity);
            hash.Add(BaseDamage);
            hash.Add(Penetration);
            hash.Add(DamagePayloadSchema);
            hash.Add(DamagePayloadSchemaVersion);
            hash.Add(WithinLethalRadius);
            hash.Add(Causality);
            hash.Add(Tick);
            hash.Add(HitOrdinal);
            hash.Add(_damagePayload.Length);
            foreach (byte value in _damagePayload.Span)
            {
                hash.Add(value);
            }

            return hash.ToHashCode();
        }
    }

    /// <summary>Strongly typed batch of committed projectile events buffered since the previous drain.</summary>
    public sealed record ProjectileCommittedEvents(IReadOnlyList<IProjectileEvent> Events);

    /// <summary>Persisted record snapshot with full logical and lifecycle state.</summary>
    public sealed record ProjectileSnapshotRecord(
        ProjectileState State,
        ProjectileLifecycleState Lifecycle,
        long Version,
        long LaunchUnits,
        IReadOnlyList<ObjectRef> HitTargets,
        CausalityId Causality,
        string? RetirementReason,
        long? RetiredTick)
    {
        private readonly IReadOnlyList<ObjectRef> _hitTargets =
            ProjectileInstanceValidation.CopyObjectRefs(HitTargets);

        /// <summary>Defensive copy of the hit target set in deterministic target order.</summary>
        public IReadOnlyList<ObjectRef> HitTargets
        {
            get => _hitTargets;
            init => _hitTargets = ProjectileInstanceValidation.CopyObjectRefs(value);
        }

        public bool Equals(ProjectileSnapshotRecord? other)
        {
            return other is not null &&
                Equals(State, other.State) &&
                Lifecycle == other.Lifecycle &&
                Version == other.Version &&
                LaunchUnits == other.LaunchUnits &&
                Causality == other.Causality &&
                string.Equals(RetirementReason, other.RetirementReason, StringComparison.Ordinal) &&
                RetiredTick == other.RetiredTick &&
                ProjectileInstanceValidation.SequenceEqual(_hitTargets, other._hitTargets);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(State);
            hash.Add(Lifecycle);
            hash.Add(Version);
            hash.Add(LaunchUnits);
            hash.Add(Causality);
            hash.Add(RetirementReason, StringComparer.Ordinal);
            hash.Add(RetiredTick);
            ProjectileInstanceValidation.AddListHash(ref hash, _hitTargets);
            return hash.ToHashCode();
        }
    }

    /// <summary>Persisted spawn idempotency record binding command id and causality to one projectile.</summary>
    public sealed record ProjectileSpawnIdempotencyRecord(
        CommandId CommandId,
        CausalityId Causality,
        StableId ProjectileId,
        string RequestFingerprint);

    /// <summary>Persisted per-domain logical time watermark used for rollback rejection and duplicate detection.</summary>
    public sealed record ProjectileDomainWatermark(TimeDomainId Domain, long LastTick, long LastUnits);

    /// <summary>
    /// Explicit persisted projectile snapshot DTO. Captures definitions, all logical registry state (including
    /// RNG state, hit sets, state payloads, lifecycle, versions, idempotency records, watermarks, pending events,
    /// and next event sequence), and no runtime handles, collision proxies, delegates, tasks, locks, threads, or
    /// wall-clock values. Restoring only restores logical state; the caller must rebuild spatial and collision
    /// indexes and any high-frequency projection after restore.
    /// </summary>
    public sealed record ProjectileSnapshot(
        SchemaId Schema,
        int SchemaVersion,
        WorldId World,
        ulong WorldSeed,
        string StableIdAlgorithmId,
        int StableIdAlgorithmVersion,
        string IdDerivationId,
        int IdDerivationVersion,
        IReadOnlyList<ProjectileDefinition> Definitions,
        IReadOnlyList<ProjectileSnapshotRecord> Projectiles,
        IReadOnlyList<ProjectileSpawnIdempotencyRecord> IdempotencyRecords,
        IReadOnlyList<ProjectileDomainWatermark> Watermarks,
        IReadOnlyList<IProjectileEvent> PendingEvents,
        long NextEventSequence)
    {
        private readonly IReadOnlyList<ProjectileDefinition> _definitions =
            ProjectileInstanceValidation.CopyDefinitions(Definitions);
        private readonly IReadOnlyList<ProjectileSnapshotRecord> _projectiles =
            ProjectileInstanceValidation.CopyRecords(Projectiles);
        private readonly IReadOnlyList<ProjectileSpawnIdempotencyRecord> _idempotencyRecords =
            ProjectileInstanceValidation.CopyIdempotencyRecords(IdempotencyRecords);
        private readonly IReadOnlyList<ProjectileDomainWatermark> _watermarks =
            ProjectileInstanceValidation.CopyWatermarks(Watermarks);
        private readonly IReadOnlyList<IProjectileEvent> _pendingEvents =
            ProjectileInstanceValidation.CopyEvents(PendingEvents);

        public IReadOnlyList<ProjectileDefinition> Definitions
        {
            get => _definitions;
            init => _definitions = ProjectileInstanceValidation.CopyDefinitions(value);
        }

        public IReadOnlyList<ProjectileSnapshotRecord> Projectiles
        {
            get => _projectiles;
            init => _projectiles = ProjectileInstanceValidation.CopyRecords(value);
        }

        public IReadOnlyList<ProjectileSpawnIdempotencyRecord> IdempotencyRecords
        {
            get => _idempotencyRecords;
            init => _idempotencyRecords = ProjectileInstanceValidation.CopyIdempotencyRecords(value);
        }

        public IReadOnlyList<ProjectileDomainWatermark> Watermarks
        {
            get => _watermarks;
            init => _watermarks = ProjectileInstanceValidation.CopyWatermarks(value);
        }

        public IReadOnlyList<IProjectileEvent> PendingEvents
        {
            get => _pendingEvents;
            init => _pendingEvents = ProjectileInstanceValidation.CopyEvents(value);
        }

        public bool Equals(ProjectileSnapshot? other)
        {
            return other is not null &&
                Schema == other.Schema &&
                SchemaVersion == other.SchemaVersion &&
                World == other.World &&
                WorldSeed == other.WorldSeed &&
                string.Equals(StableIdAlgorithmId, other.StableIdAlgorithmId, StringComparison.Ordinal) &&
                StableIdAlgorithmVersion == other.StableIdAlgorithmVersion &&
                string.Equals(IdDerivationId, other.IdDerivationId, StringComparison.Ordinal) &&
                IdDerivationVersion == other.IdDerivationVersion &&
                NextEventSequence == other.NextEventSequence &&
                ProjectileInstanceValidation.SequenceEqual(_definitions, other._definitions) &&
                ProjectileInstanceValidation.SequenceEqual(_projectiles, other._projectiles) &&
                ProjectileInstanceValidation.SequenceEqual(_idempotencyRecords, other._idempotencyRecords) &&
                ProjectileInstanceValidation.SequenceEqual(_watermarks, other._watermarks) &&
                ProjectileInstanceValidation.SequenceEqual(_pendingEvents, other._pendingEvents);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(Schema);
            hash.Add(SchemaVersion);
            hash.Add(World);
            hash.Add(WorldSeed);
            hash.Add(StableIdAlgorithmId, StringComparer.Ordinal);
            hash.Add(StableIdAlgorithmVersion);
            hash.Add(IdDerivationId, StringComparer.Ordinal);
            hash.Add(IdDerivationVersion);
            hash.Add(NextEventSequence);
            ProjectileInstanceValidation.AddListHash(ref hash, _definitions);
            ProjectileInstanceValidation.AddListHash(ref hash, _projectiles);
            ProjectileInstanceValidation.AddListHash(ref hash, _idempotencyRecords);
            ProjectileInstanceValidation.AddListHash(ref hash, _watermarks);
            ProjectileInstanceValidation.AddListHash(ref hash, _pendingEvents);
            return hash.ToHashCode();
        }
    }

    /// <summary>Strong typed position component for optional IEntityStore projections.</summary>
    public readonly record struct ProjectilePositionComponent(long X, long Y, long Z) : IComponentData;

    /// <summary>Strong typed velocity component for optional IEntityStore projections.</summary>
    public readonly record struct ProjectileVelocityComponent(long X, long Y, long Z) : IComponentData;

    /// <summary>
    /// Explicit strong-typed high-frequency projection port. Logical state remains authoritative in the registry;
    /// the projection is derived, never persisted, and is rebuilt after restore.
    /// </summary>
    public interface IProjectileKinematicsProjection
    {
        Result<Unit> Upsert(ProjectileState state);

        Result<Unit> Remove(StableId projectileId);

        Result<Unit> Rebuild(IReadOnlyList<ProjectileState> activeProjectiles);
    }
}

namespace Gsr.Domains.Projectiles.Runtime
{
    using Gsr.Domains.Projectiles.Contracts;

    internal sealed class ProjectileRecord
    {
        public ProjectileRecord(
            StableId projectileId,
            DefinitionRef definition,
            ObjectRef owner,
            ObjectRef? target,
            SpatialAnchor position,
            SpatialCoordinate velocity,
            TimeDomainId timeDomain,
            long launchTick,
            long launchUnits,
            long ageUnits,
            long remainingLifetimeUnits,
            RngStateDto rngState,
            int stateSchemaVersion,
            ReadOnlyMemory<byte> statePayload,
            long version,
            ProjectileLifecycleState lifecycle,
            IReadOnlyList<ObjectRef> hitTargets,
            CausalityId causality,
            string? retirementReason,
            long? retiredTick)
        {
            ProjectileId = projectileId;
            Definition = definition;
            Owner = owner;
            Target = target;
            Position = position;
            Velocity = velocity;
            TimeDomain = timeDomain;
            LaunchTick = launchTick;
            LaunchUnits = launchUnits;
            AgeUnits = ageUnits;
            RemainingLifetimeUnits = remainingLifetimeUnits;
            RngState = rngState;
            StateSchemaVersion = stateSchemaVersion;
            StatePayload = ProjectileInstanceValidation.CopyPayload(statePayload);
            Version = version;
            Lifecycle = lifecycle;
            HitTargets = ProjectileInstanceValidation.CopySortedObjectRefs(hitTargets);
            Causality = causality;
            RetirementReason = retirementReason;
            RetiredTick = retiredTick;
        }

        public StableId ProjectileId { get; }

        public DefinitionRef Definition { get; }

        public ObjectRef Owner { get; }

        public ObjectRef? Target { get; set; }

        public SpatialAnchor Position { get; set; }

        public SpatialCoordinate Velocity { get; set; }

        public TimeDomainId TimeDomain { get; }

        public long LaunchTick { get; }

        public long LaunchUnits { get; }

        public long AgeUnits { get; set; }

        public long RemainingLifetimeUnits { get; set; }

        public RngStateDto RngState { get; set; }

        public int StateSchemaVersion { get; }

        public ReadOnlyMemory<byte> StatePayload { get; set; }

        public long Version { get; set; }

        public ProjectileLifecycleState Lifecycle { get; set; }

        public IReadOnlyList<ObjectRef> HitTargets { get; set; }

        public CausalityId Causality { get; }

        public string? RetirementReason { get; set; }

        public long? RetiredTick { get; set; }

        public ProjectileRecord Clone()
        {
            return new ProjectileRecord(
                ProjectileId,
                Definition,
                Owner,
                Target,
                Position,
                Velocity,
                TimeDomain,
                LaunchTick,
                LaunchUnits,
                AgeUnits,
                RemainingLifetimeUnits,
                RngState,
                StateSchemaVersion,
                StatePayload,
                Version,
                Lifecycle,
                HitTargets,
                Causality,
                RetirementReason,
                RetiredTick);
        }

        public ProjectileState ToState()
        {
            return new ProjectileState(
                ProjectileId,
                Definition,
                Owner,
                Target,
                Position,
                Velocity,
                TimeDomain,
                LaunchTick,
                AgeUnits,
                RemainingLifetimeUnits,
                RngState,
                StateSchemaVersion,
                StatePayload);
        }

        public ProjectileSnapshotRecord ToSnapshotRecord()
        {
            return new ProjectileSnapshotRecord(
                ToState(),
                Lifecycle,
                Version,
                LaunchUnits,
                HitTargets,
                Causality,
                RetirementReason,
                RetiredTick);
        }

        public void RefreshStatePayload()
        {
            StatePayload = ProjectileStatePayloadCodec.Encode(new ProjectileStatePayload(
                ProjectileId,
                Lifecycle,
                Version,
                HitTargets.Count,
                LaunchTick,
                AgeUnits,
                RemainingLifetimeUnits));
        }

        public bool ContainsHit(ObjectRef target)
        {
            for (int index = 0; index < HitTargets.Count; index++)
            {
                if (HitTargets[index] == target)
                {
                    return true;
                }
            }

            return false;
        }

        public void AddHit(ObjectRef target)
        {
            List<ObjectRef> updated = new(HitTargets) { target };
            updated.Sort(ProjectileInstanceValidation.CompareObjectRefs);
            HitTargets = Array.AsReadOnly(updated.ToArray());
        }
    }

    /// <summary>
    /// Thread-safe authoritative projectile registry implementing API-DOMAIN-003. Owns the complete logical state
    /// of every projectile (not only position/velocity), derives deterministic projectile identifiers and RNG
    /// stream keys from the normalized spawn request with SHA-256/StableIdDerivation, enforces idempotent spawn,
    /// validates owners/targets/worlds/frames, retires idempotently, buffers committed events, and exports/restores
    /// explicit snapshots. No runtime handles, collision proxies, delegates, tasks, threads, or wall-clock values
    /// are persisted.
    /// </summary>
    public sealed class ProjectileRegistry : IProjectileService
    {
        private readonly object _sync = new();
        private readonly WorldId _world;
        private readonly ulong _worldSeed;
        private readonly ProjectileDefinitionRegistry _definitions;
        private readonly IProjectileClock _clock;
        private readonly IRandomService _randomService;
        private readonly IProjectileKinematicsProjection? _projection;
        private Dictionary<StableId, ProjectileRecord> _records = new();
        private Dictionary<CommandId, StableId> _byCommandId = new();
        private Dictionary<CausalityId, StableId> _byCausality = new();
        private List<ProjectileSpawnIdempotencyRecord> _idempotencyRecords = new();
        private Dictionary<TimeDomainId, ProjectileDomainWatermark> _watermarks = new();
        private List<IProjectileEvent> _pendingEvents = new();
        private long _nextEventSequence = 1;

        public ProjectileRegistry(
            WorldId world,
            ulong worldSeed,
            ProjectileDefinitionRegistry definitions,
            IProjectileClock clock,
            IRandomService randomService,
            IProjectileKinematicsProjection? projection = null)
        {
            if (world.IsEmpty)
            {
                throw new ArgumentException("World identifier must not be empty.", nameof(world));
            }

            ArgumentNullException.ThrowIfNull(definitions);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(randomService);
            _world = world;
            _worldSeed = worldSeed;
            _definitions = definitions;
            _clock = clock;
            _randomService = randomService;
            _projection = projection;
        }

        /// <summary>World identity owned by this registry.</summary>
        public WorldId World => _world;

        /// <summary>Read-only definition registry used by this projectile registry.</summary>
        public ProjectileDefinitionRegistry Definitions => _definitions;

        internal object SyncRoot => _sync;

        internal ulong WorldSeed => _worldSeed;

        internal long NextEventSequence => _nextEventSequence;

        internal IProjectileClock Clock => _clock;

        internal Result<IMotionModel> ResolveMotionModel(MotionModelKindId kind) =>
            _definitions.ResolveMotionModel(kind);

        public Result<StableId> Spawn(ProjectileSpawnCommand command)
        {
            if (command is null)
            {
                return Result<StableId>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile spawn command is null."));
            }

            Result<Unit> commandResult = ValidateSpawnCommand(command);
            if (!commandResult.IsSuccess)
            {
                return Result<StableId>.Failure(commandResult.Error);
            }

            Result<ProjectileDefinition> definitionResult = _definitions.Get(command.Definition);
            if (!definitionResult.IsSuccess)
            {
                return Result<StableId>.Failure(definitionResult.Error);
            }

            ProjectileDefinition definition = definitionResult.Value;
            Result<Unit> geometryResult = ValidateSpawnGeometry(command, definition);
            if (!geometryResult.IsSuccess)
            {
                return Result<StableId>.Failure(geometryResult.Error);
            }

            Result<ProjectileDerivationResult> derivationResult = ProjectileDerivation.DeriveSpawnIdentity(command);
            if (!derivationResult.IsSuccess)
            {
                return Result<StableId>.Failure(derivationResult.Error);
            }

            ProjectileDerivationResult derivation = derivationResult.Value;
            lock (_sync)
            {
                bool hasCommand = _byCommandId.TryGetValue(command.Id, out StableId commandProjectileId);
                bool hasCausality = _byCausality.TryGetValue(command.Causality, out StableId causalityProjectileId);
                if (hasCommand || hasCausality)
                {
                    if (!hasCommand || !hasCausality || commandProjectileId != causalityProjectileId)
                    {
                        return Result<StableId>.Failure(new GsrError(
                            ErrorCode.DuplicateIdentity,
                            "Projectile spawn command or causality is already bound to a different request.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"CommandId={ProjectileInstanceValidation.FormatStableId(command.Id.Value)}; " +
                                $"Causality={ProjectileInstanceValidation.FormatStableId(command.Causality.Value)}.")));
                    }

                    ProjectileSpawnIdempotencyRecord? existingRecord = FindIdempotencyByProjectile(commandProjectileId);
                    if (existingRecord is not null &&
                        existingRecord.CommandId == command.Id &&
                        existingRecord.Causality == command.Causality &&
                        string.Equals(
                            existingRecord.RequestFingerprint,
                            derivation.RequestFingerprint,
                            StringComparison.Ordinal) &&
                        commandProjectileId == derivation.ProjectileId)
                    {
                        return Result<StableId>.Success(commandProjectileId);
                    }

                    return Result<StableId>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Projectile spawn command or causality was already used for a different spawn request.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"CommandId={ProjectileInstanceValidation.FormatStableId(command.Id.Value)}; " +
                            $"Causality={ProjectileInstanceValidation.FormatStableId(command.Causality.Value)}; " +
                            $"ExistingProjectileId={ProjectileInstanceValidation.FormatStableId(commandProjectileId)}; " +
                            $"DerivedProjectileId={ProjectileInstanceValidation.FormatStableId(derivation.ProjectileId)}.")));
                }

                if (_records.ContainsKey(derivation.ProjectileId))
                {
                    return Result<StableId>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Derived projectile identifier collided with an existing projectile.",
                        ProjectileInstanceValidation.FormatStableId(derivation.ProjectileId)));
                }

                Result<ProjectileTimeReading> clockResult = ReadClock(definition.TimeDomain);
                if (!clockResult.IsSuccess)
                {
                    return Result<StableId>.Failure(clockResult.Error);
                }

                ProjectileTimeReading now = clockResult.Value;
                RngStreamKey streamKey = ProjectileInstanceValidation.CreateRngStreamKey(
                    _world,
                    derivation.ProjectileId,
                    definition.Rng);
                Result<IRandomStream> openResult = _randomService.Open(streamKey);
                if (!openResult.IsSuccess)
                {
                    return Result<StableId>.Failure(openResult.Error);
                }

                RngStateDto initialRng = openResult.Value.Capture();
                ProjectileRecord record = new(
                    derivation.ProjectileId,
                    definition.Definition,
                    command.Owner,
                    command.Target,
                    command.Position,
                    command.Velocity,
                    definition.TimeDomain,
                    now.Tick,
                    now.Units,
                    ageUnits: 0,
                    remainingLifetimeUnits: definition.LifetimeUnits,
                    initialRng,
                    ProjectileSchemas.StateSchemaVersion,
                    ReadOnlyMemory<byte>.Empty,
                    version: 1,
                    ProjectileLifecycleState.Active,
                    Array.Empty<ObjectRef>(),
                    command.Causality,
                    retirementReason: null,
                    retiredTick: null);
                record.RefreshStatePayload();
                ProjectileState state = record.ToState();
                if (_projection is not null)
                {
                    Result<Unit> projectionResult = _projection.Upsert(state);
                    if (!projectionResult.IsSuccess)
                    {
                        return Result<StableId>.Failure(projectionResult.Error);
                    }
                }

                _records.Add(derivation.ProjectileId, record);
                _byCommandId.Add(command.Id, derivation.ProjectileId);
                _byCausality.Add(command.Causality, derivation.ProjectileId);
                _idempotencyRecords.Add(new ProjectileSpawnIdempotencyRecord(
                    command.Id,
                    command.Causality,
                    derivation.ProjectileId,
                    derivation.RequestFingerprint));
                return Result<StableId>.Success(derivation.ProjectileId);
            }
        }

        public Result<Unit> Retire(StableId projectileId, string reason)
        {
            if (projectileId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile identifier is empty."));
            }

            Result<Unit> reasonResult = ProjectileValidation.ValidateReason(reason);
            if (!reasonResult.IsSuccess)
            {
                return reasonResult;
            }

            lock (_sync)
            {
                if (!_records.TryGetValue(projectileId, out ProjectileRecord? record))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        "Projectile was not found.",
                        ProjectileInstanceValidation.FormatStableId(projectileId)));
                }

                if (record.Lifecycle != ProjectileLifecycleState.Active)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                Result<ProjectileTimeReading> clockResult = ReadClock(record.TimeDomain);
                if (!clockResult.IsSuccess)
                {
                    return Result<Unit>.Failure(clockResult.Error);
                }

                ProjectileTimeReading now = clockResult.Value;
                return CommitRetireLocked(record, reason, now.Tick);
            }
        }

        public Result<ProjectileState> Get(StableId projectileId)
        {
            if (projectileId.IsEmpty)
            {
                return Result<ProjectileState>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile identifier is empty."));
            }

            lock (_sync)
            {
                if (!_records.TryGetValue(projectileId, out ProjectileRecord? record))
                {
                    return Result<ProjectileState>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        "Projectile was not found.",
                        ProjectileInstanceValidation.FormatStableId(projectileId)));
                }

                if (record.Lifecycle != ProjectileLifecycleState.Active)
                {
                    return Result<ProjectileState>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        "Projectile is no longer active.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{ProjectileInstanceValidation.FormatStableId(projectileId)}; Lifecycle={record.Lifecycle}.")));
                }

                return Result<ProjectileState>.Success(record.ToState());
            }
        }

        /// <summary>Returns all active projectile states sorted deterministically by projectile identifier.</summary>
        public IReadOnlyList<ProjectileState> EnumerateActive()
        {
            lock (_sync)
            {
                List<ProjectileRecord> active = new();
                foreach (ProjectileRecord record in _records.Values)
                {
                    if (record.Lifecycle == ProjectileLifecycleState.Active)
                    {
                        active.Add(record);
                    }
                }

                active.Sort(static (left, right) => left.ProjectileId.CompareTo(right.ProjectileId));
                ProjectileState[] states = new ProjectileState[active.Count];
                for (int index = 0; index < active.Count; index++)
                {
                    states[index] = active[index].ToState();
                }

                return Array.AsReadOnly(states);
            }
        }

        /// <summary>Returns and clears committed projectile events buffered since the previous drain.</summary>
        public ProjectileCommittedEvents DrainCommittedEvents()
        {
            lock (_sync)
            {
                IProjectileEvent[] events = _pendingEvents.ToArray();
                _pendingEvents.Clear();
                return new ProjectileCommittedEvents(Array.AsReadOnly(events));
            }
        }

        /// <summary>
        /// Rebuilds the optional high-frequency projection from authoritative active logical state. Spatial and
        /// collision indexes are caller-owned and rebuilt separately from <see cref="EnumerateActive"/>.
        /// </summary>
        public Result<Unit> RebuildProjection()
        {
            lock (_sync)
            {
                if (_projection is null)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return _projection.Rebuild(EnumerateActive());
            }
        }

        /// <summary>
        /// Exports a deep, deterministically ordered snapshot of definitions and complete logical registry state.
        /// Pending committed events and the next event sequence are included; derived projections and spatial
        /// indexes are excluded.
        /// </summary>
        public ProjectileSnapshot ExportSnapshot()
        {
            lock (_sync)
            {
                IReadOnlyList<ProjectileDefinition> definitions = _definitions.Enumerate();
                List<ProjectileRecord> records = new(_records.Values);
                records.Sort(static (left, right) => left.ProjectileId.CompareTo(right.ProjectileId));
                ProjectileSnapshotRecord[] recordSnapshots = new ProjectileSnapshotRecord[records.Count];
                for (int index = 0; index < records.Count; index++)
                {
                    recordSnapshots[index] = records[index].ToSnapshotRecord();
                }

                List<ProjectileSpawnIdempotencyRecord> idempotency = new(_idempotencyRecords);
                idempotency.Sort(static (left, right) =>
                {
                    int comparison = left.ProjectileId.CompareTo(right.ProjectileId);
                    return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
                });

                List<ProjectileDomainWatermark> watermarks = new(_watermarks.Values);
                watermarks.Sort(static (left, right) => left.Domain.CompareTo(right.Domain));

                return new ProjectileSnapshot(
                    ProjectileSchemas.SnapshotSchema,
                    ProjectileSchemas.SnapshotSchemaVersion,
                    _world,
                    _worldSeed,
                    StableIdDerivation.AlgorithmId,
                    StableIdDerivation.AlgorithmVersion,
                    ProjectileDerivation.IdDerivationId,
                    ProjectileDerivation.IdDerivationVersion,
                    definitions,
                    Array.AsReadOnly(recordSnapshots),
                    Array.AsReadOnly(idempotency.ToArray()),
                    Array.AsReadOnly(watermarks.ToArray()),
                    Array.AsReadOnly(_pendingEvents.ToArray()),
                    _nextEventSequence);
            }
        }

        /// <summary>
        /// Validates an entire snapshot before atomically replacing registry state. Unknown schema/version,
        /// wrong world or world seed, unknown derivation algorithms, missing/mismatched definitions, duplicate or
        /// dangling records, corrupt payloads or RNG states, or invalid events are rejected without altering the
        /// current logical state. On success, persists logical state only; callers rebuild spatial/collision indexes
        /// and projections through <see cref="EnumerateActive"/> and <see cref="RebuildProjection"/>.
        /// </summary>
        public Result<Unit> RestoreSnapshot(ProjectileSnapshot? snapshot)
        {
            lock (_sync)
            {
                if (snapshot is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Projectile snapshot is null."));
                }

                if (snapshot.Schema != ProjectileSchemas.SnapshotSchema)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        "Projectile snapshot schema identifier is not supported.",
                        $"Schema='{snapshot.Schema.Value}'."));
                }

                if (snapshot.SchemaVersion != ProjectileSchemas.SnapshotSchemaVersion)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        "Projectile snapshot schema version is not supported.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"SchemaVersion={snapshot.SchemaVersion}.")));
                }

                if (!string.Equals(
                        snapshot.StableIdAlgorithmId,
                        StableIdDerivation.AlgorithmId,
                        StringComparison.Ordinal) ||
                    snapshot.StableIdAlgorithmVersion != StableIdDerivation.AlgorithmVersion ||
                    !string.Equals(
                        snapshot.IdDerivationId,
                        ProjectileDerivation.IdDerivationId,
                        StringComparison.Ordinal) ||
                    snapshot.IdDerivationVersion != ProjectileDerivation.IdDerivationVersion)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        "Projectile snapshot derivation algorithm is not supported.",
                        $"StableIdAlgorithmId='{snapshot.StableIdAlgorithmId}'; " +
                        $"StableIdAlgorithmVersion={snapshot.StableIdAlgorithmVersion}; " +
                        $"IdDerivationId='{snapshot.IdDerivationId}'; " +
                        $"IdDerivationVersion={snapshot.IdDerivationVersion}."));
                }

                if (snapshot.World != _world)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.WrongWorld,
                        "Projectile snapshot belongs to a different world.",
                        $"SnapshotWorld=({snapshot.World.High},{snapshot.World.Low}); " +
                        $"RegistryWorld=({_world.High},{_world.Low})."));
                }

                if (snapshot.WorldSeed != _worldSeed)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Projectile snapshot world seed does not match the registry world seed.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"SnapshotSeed={snapshot.WorldSeed}; RegistrySeed={_worldSeed}.")));
                }

                if (snapshot.Definitions is null ||
                    snapshot.Projectiles is null ||
                    snapshot.IdempotencyRecords is null ||
                    snapshot.Watermarks is null ||
                    snapshot.PendingEvents is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains a null collection."));
                }

                Result<Dictionary<DefinitionRef, ProjectileDefinition>> definitionsResult =
                    ValidateSnapshotDefinitions(snapshot.Definitions);
                if (!definitionsResult.IsSuccess)
                {
                    return Result<Unit>.Failure(definitionsResult.Error);
                }

                Dictionary<DefinitionRef, ProjectileDefinition> definitions = definitionsResult.Value;
                Result<Dictionary<StableId, ProjectileRecord>> recordsResult =
                    ValidateSnapshotRecords(snapshot.Projectiles, definitions, _world);
                if (!recordsResult.IsSuccess)
                {
                    return Result<Unit>.Failure(recordsResult.Error);
                }

                Dictionary<StableId, ProjectileRecord> records = recordsResult.Value;
                Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>> idempotencyResult =
                    ValidateSnapshotIdempotency(snapshot.IdempotencyRecords, records);
                if (!idempotencyResult.IsSuccess)
                {
                    return Result<Unit>.Failure(idempotencyResult.Error);
                }

                Result<Dictionary<TimeDomainId, ProjectileDomainWatermark>> watermarksResult =
                    ValidateSnapshotWatermarks(snapshot.Watermarks);
                if (!watermarksResult.IsSuccess)
                {
                    return Result<Unit>.Failure(watermarksResult.Error);
                }

                Result<List<IProjectileEvent>> eventsResult =
                    ValidateSnapshotEvents(snapshot.PendingEvents, snapshot.NextEventSequence, records, _world);
                if (!eventsResult.IsSuccess)
                {
                    return Result<Unit>.Failure(eventsResult.Error);
                }

                if (snapshot.NextEventSequence <= 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot next event sequence must be positive.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"NextEventSequence={snapshot.NextEventSequence}.")));
                }

                foreach (ProjectileRecord record in records.Values)
                {
                    if (!definitions.TryGetValue(record.Definition, out ProjectileDefinition? definition))
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.CorruptData,
                            "Projectile record references a definition missing from the snapshot.",
                            ProjectileInstanceValidation.FormatStableId(record.ProjectileId)));
                    }

                    if (!_definitions.Get(definition.Definition).IsSuccess)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.NotFound,
                            "Projectile snapshot references a definition that is not registered.",
                            ProjectileInstanceValidation.FormatStableId(record.ProjectileId)));
                    }

                    RngStreamKey key = ProjectileInstanceValidation.CreateRngStreamKey(
                        _world,
                        record.ProjectileId,
                        definition.Rng);
                    Result<IRandomStream> rngResult = _randomService.Restore(key, record.RngState);
                    if (!rngResult.IsSuccess)
                    {
                        return Result<Unit>.Failure(rngResult.Error);
                    }
                }

                Dictionary<CommandId, StableId> byCommandId = new();
                Dictionary<CausalityId, StableId> byCausality = new();
                List<ProjectileSpawnIdempotencyRecord> idempotencyRecords = new();
                foreach (ProjectileSpawnIdempotencyRecord idempotency in idempotencyResult.Value.Values)
                {
                    byCommandId.Add(idempotency.CommandId, idempotency.ProjectileId);
                    byCausality.Add(idempotency.Causality, idempotency.ProjectileId);
                    idempotencyRecords.Add(idempotency);
                }

                idempotencyRecords.Sort(static (left, right) =>
                {
                    int comparison = left.ProjectileId.CompareTo(right.ProjectileId);
                    return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
                });
                _records = records;
                _byCommandId = byCommandId;
                _byCausality = byCausality;
                _idempotencyRecords = idempotencyRecords;
                _watermarks = watermarksResult.Value;
                _pendingEvents = eventsResult.Value;
                _nextEventSequence = snapshot.NextEventSequence;
                return Result<Unit>.Success(Unit.Value);
            }
        }

        internal Result<ProjectileTimeReading> ReadClock(TimeDomainId timeDomain)
        {
            Result<ProjectileTimeReading> clockResult = _clock.GetNow(timeDomain);
            if (!clockResult.IsSuccess)
            {
                return clockResult;
            }

            ProjectileTimeReading reading = clockResult.Value;
            if (reading.Tick < 0 || reading.Units < 0)
            {
                return Result<ProjectileTimeReading>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile clock returned negative tick or units.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Tick={reading.Tick}; Units={reading.Units}.")));
            }

            return clockResult;
        }

        internal bool TryGetWatermark(TimeDomainId domain, out ProjectileDomainWatermark watermark)
        {
            return _watermarks.TryGetValue(domain, out watermark!);
        }

        internal List<ProjectileRecord> CloneActiveRecordsSorted()
        {
            List<ProjectileRecord> active = new();
            foreach (ProjectileRecord record in _records.Values)
            {
                if (record.Lifecycle == ProjectileLifecycleState.Active)
                {
                    active.Add(record.Clone());
                }
            }

            active.Sort(static (left, right) => left.ProjectileId.CompareTo(right.ProjectileId));
            return active;
        }

        internal ProjectileRecord? GetRecordClone(StableId projectileId)
        {
            return _records.TryGetValue(projectileId, out ProjectileRecord? record) ? record.Clone() : null;
        }

        internal Result<Unit> CommitRetireLocked(
            ProjectileRecord record,
            string reason,
            long tick)
        {
            if (record.Version > long.MaxValue - 2)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Projectile version overflowed Int64.",
                    ProjectileInstanceValidation.FormatStableId(record.ProjectileId)));
            }

            ProjectileRecord draft = record.Clone();
            draft.Lifecycle = ProjectileLifecycleState.Retired;
            draft.RetirementReason = reason;
            draft.RetiredTick = tick;
            draft.Version = checked(draft.Version + 1);
            draft.RefreshStatePayload();
            if (_projection is not null)
            {
                Result<Unit> projectionResult = _projection.Remove(record.ProjectileId);
                if (!projectionResult.IsSuccess)
                {
                    return projectionResult;
                }
            }

            long sequence = _nextEventSequence;
            ProjectileRetired retired = new(
                draft.ProjectileId,
                draft.Owner,
                draft.Definition,
                reason,
                draft.Position,
                tick,
                sequence,
                draft.Causality);
            _records[draft.ProjectileId] = draft;
            _pendingEvents.Add(retired);
            _nextEventSequence = sequence + 1;
            return Result<Unit>.Success(Unit.Value);
        }

        internal Result<Unit> CommitProcessedRecord(
            ProjectileRecord previous,
            ProjectileRecord draft,
            IReadOnlyList<IProjectileEvent> newEvents,
            long nextEventSequence)
        {
            if (!_records.TryGetValue(previous.ProjectileId, out ProjectileRecord? current))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Projectile disappeared before processed state could be committed.",
                    ProjectileInstanceValidation.FormatStableId(previous.ProjectileId)));
            }

            if (current.Lifecycle != ProjectileLifecycleState.Active ||
                current.Version != previous.Version ||
                current.Lifecycle != previous.Lifecycle)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    "Projectile changed before processed state could be committed.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{ProjectileInstanceValidation.FormatStableId(previous.ProjectileId)}; " +
                        $"ExpectedVersion={previous.Version}; CurrentVersion={current.Version}; " +
                        $"CurrentLifecycle={current.Lifecycle}.")));
            }

            draft.RefreshStatePayload();
            ProjectileState state = draft.ToState();
            if (_projection is not null)
            {
                Result<Unit> projectionResult = draft.Lifecycle == ProjectileLifecycleState.Active
                    ? _projection.Upsert(state)
                    : _projection.Remove(draft.ProjectileId);
                if (!projectionResult.IsSuccess)
                {
                    return projectionResult;
                }
            }

            _records[draft.ProjectileId] = draft;
            for (int index = 0; index < newEvents.Count; index++)
            {
                _pendingEvents.Add(newEvents[index]);
            }

            _nextEventSequence = nextEventSequence;
            return Result<Unit>.Success(Unit.Value);
        }

        internal void SetWatermark(TimeDomainId domain, long tick, long units)
        {
            _watermarks[domain] = new ProjectileDomainWatermark(domain, tick, units);
        }

        private Result<Unit> ValidateSpawnCommand(ProjectileSpawnCommand command)
        {
            if (command.Id.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile spawn command identifier is empty."));
            }

            if (command.Schema != ProjectileSchemas.SpawnCommandSchema)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Projectile spawn command schema identifier is not supported.",
                    $"Schema='{command.Schema.Value}'."));
            }

            if (command.SchemaVersion != ProjectileSchemas.SpawnCommandSchemaVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Projectile spawn command schema version is not supported.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"SchemaVersion={command.SchemaVersion}.")));
            }

            if (command.Causality.Value.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile spawn causality identifier is empty."));
            }

            Result<Unit> referenceResult =
                ProjectileValidation.ValidateDefinitionRef(command.Definition, "projectile spawn");
            if (!referenceResult.IsSuccess)
            {
                return referenceResult;
            }

            if (!ProjectileValidation.IsValidObjectRef(command.Owner))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile owner reference is invalid."));
            }

            if (command.Target is { } target && !ProjectileValidation.IsValidObjectRef(target))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile target reference is invalid."));
            }

            if (command.Owner.World != _world)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    "Projectile owner belongs to a different world.",
                    $"RegistryWorld=({_world.High},{_world.Low}); " +
                    $"OwnerWorld=({command.Owner.World.High},{command.Owner.World.Low})."));
            }

            if (command.Target is { } commandTarget && commandTarget.World != _world)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    "Projectile target belongs to a different world.",
                    $"RegistryWorld=({_world.High},{_world.Low}); " +
                    $"TargetWorld=({commandTarget.World.High},{commandTarget.World.Low})."));
            }

            if (command.Position is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile spawn position is null."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSpawnGeometry(
            ProjectileSpawnCommand command,
            ProjectileDefinition definition)
        {
            if (command.Position.Frame != definition.Frame.Id)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile spawn position frame does not match the definition frame.",
                    $"PositionFrame='{command.Position.Frame.Value}'; " +
                    $"DefinitionFrame='{definition.Frame.Id.Value}'."));
            }

            if (definition.Frame.Dimension == SpatialDimension.Two)
            {
                if (command.Position.Coordinate.Z != 0 || command.Velocity.Z != 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Projectile spawn position and velocity Z must be zero in a 2D spatial frame."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private ProjectileSpawnIdempotencyRecord? FindIdempotencyByProjectile(StableId projectileId)
        {
            for (int index = 0; index < _idempotencyRecords.Count; index++)
            {
                if (_idempotencyRecords[index].ProjectileId == projectileId)
                {
                    return _idempotencyRecords[index];
                }
            }

            return null;
        }

        private Result<Dictionary<DefinitionRef, ProjectileDefinition>> ValidateSnapshotDefinitions(
            IReadOnlyList<ProjectileDefinition> definitions)
        {
            Dictionary<DefinitionRef, ProjectileDefinition> byReference = new();
            for (int index = 0; index < definitions.Count; index++)
            {
                ProjectileDefinition? definition = definitions[index];
                Result<ProjectileDefinition> validationResult = ProjectileValidation.ValidateDefinition(definition);
                if (!validationResult.IsSuccess)
                {
                    return Result<Dictionary<DefinitionRef, ProjectileDefinition>>.Failure(validationResult.Error);
                }

                ProjectileDefinition candidate = validationResult.Value;
                if (!byReference.TryAdd(candidate.Definition, candidate))
                {
                    return Result<Dictionary<DefinitionRef, ProjectileDefinition>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains a duplicate definition reference.",
                        ProjectileValidation.FormatDefinitionRef(candidate.Definition)));
                }

                Result<ProjectileDefinition> registered = _definitions.Get(candidate.Definition);
                if (!registered.IsSuccess)
                {
                    return Result<Dictionary<DefinitionRef, ProjectileDefinition>>.Failure(registered.Error);
                }

                if (!registered.Value.Equals(candidate))
                {
                    return Result<Dictionary<DefinitionRef, ProjectileDefinition>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Projectile snapshot definition content does not match the registered definition.",
                        ProjectileValidation.FormatDefinitionRef(candidate.Definition)));
                }
            }

            return Result<Dictionary<DefinitionRef, ProjectileDefinition>>.Success(byReference);
        }

        private Result<Dictionary<StableId, ProjectileRecord>> ValidateSnapshotRecords(
            IReadOnlyList<ProjectileSnapshotRecord> snapshots,
            Dictionary<DefinitionRef, ProjectileDefinition> definitions,
            WorldId world)
        {
            Dictionary<StableId, ProjectileRecord> records = new();
            for (int index = 0; index < snapshots.Count; index++)
            {
                ProjectileSnapshotRecord? snapshotRecord = snapshots[index];
                if (snapshotRecord is null ||
                    snapshotRecord.State is null ||
                    snapshotRecord.HitTargets is null)
                {
                    return Result<Dictionary<StableId, ProjectileRecord>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains a null record or field.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                ProjectileState state = snapshotRecord.State;
                Result<Unit> validation = ValidateSnapshotRecord(snapshotRecord, definitions, world);
                if (!validation.IsSuccess)
                {
                    return Result<Dictionary<StableId, ProjectileRecord>>.Failure(validation.Error);
                }

                ProjectileRecord record = new(
                    state.ProjectileId,
                    state.Definition,
                    state.Owner,
                    state.Target,
                    state.Position,
                    state.Velocity,
                    state.TimeDomain,
                    state.LaunchTick,
                    snapshotRecord.LaunchUnits,
                    state.AgeUnits,
                    state.RemainingLifetimeUnits,
                    state.RngState,
                    state.StateSchemaVersion,
                    state.StatePayload,
                    snapshotRecord.Version,
                    snapshotRecord.Lifecycle,
                    snapshotRecord.HitTargets,
                    snapshotRecord.Causality,
                    snapshotRecord.RetirementReason,
                    snapshotRecord.RetiredTick);
                if (!records.TryAdd(record.ProjectileId, record))
                {
                    return Result<Dictionary<StableId, ProjectileRecord>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains duplicate projectile identifiers.",
                        ProjectileInstanceValidation.FormatStableId(record.ProjectileId)));
                }
            }

            return Result<Dictionary<StableId, ProjectileRecord>>.Success(records);
        }

        private static Result<Unit> ValidateSnapshotRecord(
            ProjectileSnapshotRecord snapshotRecord,
            Dictionary<DefinitionRef, ProjectileDefinition> definitions,
            WorldId world)
        {
            ProjectileState state = snapshotRecord.State;
            if (state.ProjectileId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record has an empty projectile identifier."));
            }

            string idText = ProjectileInstanceValidation.FormatStableId(state.ProjectileId);
            if (!ProjectileInstanceValidation.IsDefinedLifecycle(snapshotRecord.Lifecycle) ||
                snapshotRecord.Version <= 0 ||
                snapshotRecord.LaunchUnits < 0 ||
                state.LaunchTick < 0 ||
                state.AgeUnits < 0 ||
                state.RemainingLifetimeUnits < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record contains invalid lifecycle or version fields.",
                    idText));
            }

            if (snapshotRecord.Causality.Value.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record causality identifier is empty.",
                    idText));
            }

            if (!ProjectileValidation.IsValidObjectRef(state.Owner) || state.Owner.World != world)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record owner reference is invalid or belongs to another world.",
                    idText));
            }

            if (state.Target is { } target)
            {
                if (!ProjectileValidation.IsValidObjectRef(target) || target.World != world)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot record target reference is invalid or belongs to another world.",
                        idText));
                }
            }

            if (!definitions.TryGetValue(state.Definition, out ProjectileDefinition? definition))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record references a definition missing from the snapshot.",
                    idText));
            }

            if (state.Position is null || state.Position.Frame != definition.Frame.Id)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record position frame does not match its definition.",
                    idText));
            }

            if (definition.Frame.Dimension == SpatialDimension.Two &&
                (state.Position.Coordinate.Z != 0 || state.Velocity.Z != 0))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record 2D position and velocity Z must be zero.",
                    idText));
            }

            if (state.TimeDomain != definition.TimeDomain)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record time domain does not match its definition.",
                    idText));
            }

            if (state.StateSchemaVersion != ProjectileSchemas.StateSchemaVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record state schema version is not supported.",
                    idText));
            }

            RngStateDto? rngState = state.RngState;
            Result<Unit> rngValidation = ProjectileInstanceValidation.ValidateRngState(rngState, definition.Rng);
            if (!rngValidation.IsSuccess)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record RNG state is invalid.",
                    $"{idText}; {rngValidation.Error.Detail ?? rngValidation.Error.Message}"));
            }

            if (snapshotRecord.RetiredTick < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record retired tick cannot be negative.",
                    idText));
            }

            if (snapshotRecord.Lifecycle == ProjectileLifecycleState.Active)
            {
                if (snapshotRecord.RetiredTick.HasValue ||
                    snapshotRecord.RetirementReason is not null ||
                    state.RemainingLifetimeUnits <= 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Active projectile snapshot record has inconsistent retirement or lifetime fields.",
                        idText));
                }
            }
            else
            {
                if (!snapshotRecord.RetiredTick.HasValue ||
                    string.IsNullOrWhiteSpace(snapshotRecord.RetirementReason))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Inactive projectile snapshot record is missing retirement metadata.",
                        idText));
                }

                Result<Unit> reasonResult = ProjectileValidation.ValidateReason(snapshotRecord.RetirementReason);
                if (!reasonResult.IsSuccess)
                {
                    return reasonResult;
                }
            }

            if (snapshotRecord.HitTargets.Count > definition.MaxHitSetSize ||
                snapshotRecord.HitTargets.Count > definition.MaxHits)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot record hit set exceeds definition limits.",
                    idText));
            }

            HashSet<ObjectRef> uniqueHits = new();
            for (int index = 0; index < snapshotRecord.HitTargets.Count; index++)
            {
                ObjectRef hit = snapshotRecord.HitTargets[index];
                if (!ProjectileValidation.IsValidObjectRef(hit) ||
                    hit.World != world ||
                    !uniqueHits.Add(hit))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot record hit set contains an invalid or duplicate target.",
                        idText));
                }
            }

            if (snapshotRecord.Lifecycle == ProjectileLifecycleState.Active &&
                snapshotRecord.HitTargets.Count >=
                    Math.Min(definition.MaxHits, definition.MaxHitSetSize))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Active projectile snapshot record reached its hit limit without retiring.",
                    idText));
            }

            Result<ProjectileStatePayload> payloadResult = ProjectileStatePayloadCodec.Decode(
                state.StatePayload,
                state.StateSchemaVersion);
            if (!payloadResult.IsSuccess)
            {
                return Result<Unit>.Failure(payloadResult.Error);
            }

            ProjectileStatePayload payload = payloadResult.Value;
            if (payload.ProjectileId != state.ProjectileId ||
                payload.Lifecycle != snapshotRecord.Lifecycle ||
                payload.Version != snapshotRecord.Version ||
                payload.HitCount != snapshotRecord.HitTargets.Count ||
                payload.LaunchTick != state.LaunchTick ||
                payload.AgeUnits != state.AgeUnits ||
                payload.RemainingLifetimeUnits != state.RemainingLifetimeUnits)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Projectile snapshot state payload disagrees with persisted logical fields.",
                    idText));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>> ValidateSnapshotIdempotency(
            IReadOnlyList<ProjectileSpawnIdempotencyRecord> idempotencyRecords,
            Dictionary<StableId, ProjectileRecord> records)
        {
            Dictionary<StableId, ProjectileSpawnIdempotencyRecord> byProjectile = new();
            HashSet<CommandId> commands = new();
            HashSet<CausalityId> causalities = new();
            for (int index = 0; index < idempotencyRecords.Count; index++)
            {
                ProjectileSpawnIdempotencyRecord? idempotency = idempotencyRecords[index];
                if (idempotency is null ||
                    idempotency.CommandId.IsEmpty ||
                    idempotency.Causality.Value.IsEmpty ||
                    idempotency.ProjectileId.IsEmpty ||
                    !ProjectileInstanceValidation.IsSha256Hex(idempotency.RequestFingerprint))
                {
                    return Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains an invalid spawn idempotency record.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                if (!records.ContainsKey(idempotency.ProjectileId))
                {
                    return Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot idempotency record references a missing projectile.",
                        ProjectileInstanceValidation.FormatStableId(idempotency.ProjectileId)));
                }

                if (!commands.Add(idempotency.CommandId) ||
                    !causalities.Add(idempotency.Causality) ||
                    !byProjectile.TryAdd(idempotency.ProjectileId, idempotency))
                {
                    return Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains duplicate spawn idempotency keys.",
                        ProjectileInstanceValidation.FormatStableId(idempotency.ProjectileId)));
                }
            }

            foreach (StableId projectileId in records.Keys)
            {
                if (!byProjectile.ContainsKey(projectileId))
                {
                    return Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot record is missing its spawn idempotency record.",
                        ProjectileInstanceValidation.FormatStableId(projectileId)));
                }
            }

            return Result<Dictionary<StableId, ProjectileSpawnIdempotencyRecord>>.Success(byProjectile);
        }

        private static Result<Dictionary<TimeDomainId, ProjectileDomainWatermark>> ValidateSnapshotWatermarks(
            IReadOnlyList<ProjectileDomainWatermark> watermarks)
        {
            Dictionary<TimeDomainId, ProjectileDomainWatermark> result = new();
            for (int index = 0; index < watermarks.Count; index++)
            {
                ProjectileDomainWatermark? watermark = watermarks[index];
                if (watermark is null ||
                    !ProjectileValidation.IsValidDomainId(watermark.Domain) ||
                    watermark.LastTick < 0 ||
                    watermark.LastUnits < 0)
                {
                    return Result<Dictionary<TimeDomainId, ProjectileDomainWatermark>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains an invalid time watermark.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                if (!result.TryAdd(watermark.Domain, watermark))
                {
                    return Result<Dictionary<TimeDomainId, ProjectileDomainWatermark>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains duplicate time domain watermarks.",
                        $"Domain='{watermark.Domain.Value}'."));
                }
            }

            return Result<Dictionary<TimeDomainId, ProjectileDomainWatermark>>.Success(result);
        }

        private static Result<List<IProjectileEvent>> ValidateSnapshotEvents(
            IReadOnlyList<IProjectileEvent> pendingEvents,
            long nextEventSequence,
            Dictionary<StableId, ProjectileRecord> records,
            WorldId world)
        {
            List<IProjectileEvent> events = new(pendingEvents.Count);
            long previousSequence = 0;
            HashSet<long> sequences = new();
            for (int index = 0; index < pendingEvents.Count; index++)
            {
                IProjectileEvent? gameEvent = pendingEvents[index];
                if (gameEvent is null)
                {
                    return Result<List<IProjectileEvent>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot pending events contain a null entry.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                string? eventError = ProjectileInstanceValidation.ValidateProjectileEvent(gameEvent, records, world);
                if (eventError is not null)
                {
                    return Result<List<IProjectileEvent>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot contains an invalid pending event.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}; {eventError}")));
                }

                if (gameEvent.EventSequence <= previousSequence || !sequences.Add(gameEvent.EventSequence))
                {
                    return Result<List<IProjectileEvent>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot pending event sequences must be strictly increasing and unique.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Index={index}; Sequence={gameEvent.EventSequence}; Previous={previousSequence}.")));
                }

                if (gameEvent.EventSequence >= nextEventSequence)
                {
                    return Result<List<IProjectileEvent>>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Projectile snapshot pending event sequence is not below NextEventSequence.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Sequence={gameEvent.EventSequence}; NextEventSequence={nextEventSequence}.")));
                }

                previousSequence = gameEvent.EventSequence;
                events.Add(gameEvent);
            }

            return Result<List<IProjectileEvent>>.Success(events);
        }
    }

    /// <summary>Per-world deterministic stream service compatible with xoshiro256** v1/SplitMix64 derivation.</summary>
    public sealed class ProjectileRandomService : IRandomService
    {
        private static readonly UTF8Encoding StrictUtf8 = new(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true);

        private readonly object _sync = new();
        private readonly WorldId _worldId;
        private readonly ulong _worldSeed;
        private readonly Dictionary<RngStreamKey, Xoshiro256StarStarStream> _streams = new();

        public ProjectileRandomService(WorldId worldId, ulong worldSeed)
        {
            if (worldId.IsEmpty)
            {
                throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
            }

            _worldId = worldId;
            _worldSeed = worldSeed;
        }

        public Result<IRandomStream> Open(RngStreamKey key)
        {
            if (!TryValidateKey(key, out byte[] streamNameBytes, out GsrError keyError))
            {
                return Result<IRandomStream>.Failure(keyError);
            }

            lock (_sync)
            {
                if (_streams.TryGetValue(key, out Xoshiro256StarStarStream? existing))
                {
                    return Result<IRandomStream>.Success(existing);
                }

                (ulong s0, ulong s1, ulong s2, ulong s3) = DeriveState(_worldSeed, key, streamNameBytes);
                Xoshiro256StarStarStream stream = new(key, s0, s1, s2, s3, drawCount: 0);
                _streams.Add(key, stream);
                return Result<IRandomStream>.Success(stream);
            }
        }

        public Result<IRandomStream> Restore(RngStreamKey key, RngStateDto state)
        {
            if (!TryValidateKey(key, out _, out GsrError keyError))
            {
                return Result<IRandomStream>.Failure(keyError);
            }

            if (state is null)
            {
                return Result<IRandomStream>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "RNG state is null."));
            }

            if (!TryValidateState(state, out GsrError stateError))
            {
                return Result<IRandomStream>.Failure(stateError);
            }

            lock (_sync)
            {
                if (_streams.TryGetValue(key, out Xoshiro256StarStarStream? existing))
                {
                    existing.RestoreState(state);
                    return Result<IRandomStream>.Success(existing);
                }

                Xoshiro256StarStarStream stream = new(key, state.S0, state.S1, state.S2, state.S3, state.DrawCount);
                _streams.Add(key, stream);
                return Result<IRandomStream>.Success(stream);
            }
        }

        /// <summary>Derives the initial state for a stream key without creating a stream.</summary>
        public Result<RngStateDto> DeriveInitialState(RngStreamKey key)
        {
            if (!TryValidateKey(key, out byte[] streamNameBytes, out GsrError keyError))
            {
                return Result<RngStateDto>.Failure(keyError);
            }

            (ulong s0, ulong s1, ulong s2, ulong s3) = DeriveState(_worldSeed, key, streamNameBytes);
            return Result<RngStateDto>.Success(new RngStateDto(
                ProjectileRngContract.AlgorithmId,
                ProjectileRngContract.AlgorithmVersion,
                ProjectileRngContract.SeedDerivationId,
                ProjectileRngContract.SeedDerivationVersion,
                s0,
                s1,
                s2,
                s3,
                DrawCount: 0));
        }

        private bool TryValidateKey(RngStreamKey key, out byte[] streamNameBytes, out GsrError error)
        {
            streamNameBytes = [];
            if (key.WorldId.IsEmpty)
            {
                error = new GsrError(ErrorCode.InvalidArgument, "RNG stream key world identifier is empty.");
                return false;
            }

            if (key.WorldId != _worldId)
            {
                error = new GsrError(
                    ErrorCode.WrongWorld,
                    "RNG stream key belongs to a different world.",
                    $"ServiceWorld=({_worldId.High},{_worldId.Low}); " +
                    $"KeyWorld=({key.WorldId.High},{key.WorldId.Low}).");
                return false;
            }

            if (key.OwnerId.IsEmpty)
            {
                error = new GsrError(ErrorCode.InvalidArgument, "RNG stream key owner identifier is empty.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(key.StreamName))
            {
                error = new GsrError(ErrorCode.InvalidArgument, "RNG stream name is empty.");
                return false;
            }

            if (key.StreamVersion <= 0)
            {
                error = new GsrError(
                    ErrorCode.InvalidArgument,
                    "RNG stream version must be positive.",
                    string.Create(CultureInfo.InvariantCulture, $"StreamVersion={key.StreamVersion}."));
                return false;
            }

            if (!TryEncodeStreamName(key.StreamName, out streamNameBytes))
            {
                error = new GsrError(
                    ErrorCode.InvalidArgument,
                    "RNG stream name cannot be encoded as UTF-8.",
                    "The stream name contains invalid UTF-16 surrogate data.");
                return false;
            }

            error = default;
            return true;
        }

        private static bool TryValidateState(RngStateDto state, out GsrError error)
        {
            if (string.IsNullOrWhiteSpace(state.AlgorithmId))
            {
                error = new GsrError(ErrorCode.ValidationFailed, "RNG state algorithm identifier is missing.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(state.SeedDerivationId))
            {
                error = new GsrError(ErrorCode.ValidationFailed, "RNG state seed derivation identifier is missing.");
                return false;
            }

            if (!string.Equals(
                    state.AlgorithmId,
                    ProjectileRngContract.AlgorithmId,
                    StringComparison.Ordinal) ||
                state.AlgorithmVersion != ProjectileRngContract.AlgorithmVersion)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Unsupported RNG algorithm or version.",
                    $"AlgorithmId='{state.AlgorithmId}'; AlgorithmVersion={state.AlgorithmVersion}.");
                return false;
            }

            if (!string.Equals(
                    state.SeedDerivationId,
                    ProjectileRngContract.SeedDerivationId,
                    StringComparison.Ordinal) ||
                state.SeedDerivationVersion != ProjectileRngContract.SeedDerivationVersion)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Unsupported RNG seed derivation or version.",
                    $"SeedDerivationId='{state.SeedDerivationId}'; " +
                    $"SeedDerivationVersion={state.SeedDerivationVersion}.");
                return false;
            }

            if ((state.S0 | state.S1 | state.S2 | state.S3) == 0)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "xoshiro256** state cannot be all zero.");
                return false;
            }

            error = default;
            return true;
        }

        private static bool TryEncodeStreamName(string streamName, out byte[] bytes)
        {
            try
            {
                bytes = StrictUtf8.GetBytes(streamName);
                return true;
            }
            catch (EncoderFallbackException)
            {
                bytes = [];
                return false;
            }
        }

        private static (ulong S0, ulong S1, ulong S2, ulong S3) DeriveState(
            ulong worldSeed,
            RngStreamKey key,
            byte[] streamNameBytes)
        {
            const int uint64Size = sizeof(ulong);
            const int int32Size = sizeof(int);
            int totalLength = uint64Size + (uint64Size * 4) + (int32Size * 2) + streamNameBytes.Length;
            byte[] input = new byte[totalLength];
            int offset = 0;

            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, uint64Size), worldSeed);
            offset += uint64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, uint64Size), key.WorldId.High);
            offset += uint64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, uint64Size), key.WorldId.Low);
            offset += uint64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, uint64Size), key.OwnerId.High);
            offset += uint64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, uint64Size), key.OwnerId.Low);
            offset += uint64Size;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, int32Size), key.StreamVersion);
            offset += int32Size;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, int32Size), streamNameBytes.Length);
            offset += int32Size;
            streamNameBytes.CopyTo(input.AsSpan(offset));

            byte[] digest = SHA256.HashData(input);
            ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, uint64Size));
            SplitMix64 splitMix = new(seed);
            ulong s0 = splitMix.Next();
            ulong s1 = splitMix.Next();
            ulong s2 = splitMix.Next();
            ulong s3 = splitMix.Next();
            if ((s0 | s1 | s2 | s3) == 0)
            {
                s0 = 1;
            }

            return (s0, s1, s2, s3);
        }

        private sealed class SplitMix64
        {
            private ulong _state;

            public SplitMix64(ulong seed)
            {
                _state = seed;
            }

            public ulong Next()
            {
                _state = unchecked(_state + 0x9E3779B97F4A7C15UL);
                ulong z = _state;
                z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
                z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
                return z ^ (z >> 31);
            }
        }

        private sealed class Xoshiro256StarStarStream : IRandomStream
        {
            private ulong _s0;
            private ulong _s1;
            private ulong _s2;
            private ulong _s3;

            public Xoshiro256StarStarStream(
                RngStreamKey key,
                ulong s0,
                ulong s1,
                ulong s2,
                ulong s3,
                ulong drawCount)
            {
                if ((s0 | s1 | s2 | s3) == 0)
                {
                    throw new ArgumentException("xoshiro256** state cannot be all zero.", nameof(s0));
                }

                Key = key;
                _s0 = s0;
                _s1 = s1;
                _s2 = s2;
                _s3 = s3;
                DrawCount = drawCount;
            }

            public RngStreamKey Key { get; }

            public ulong DrawCount { get; private set; }

            public ulong NextUInt64()
            {
                if (DrawCount == ulong.MaxValue)
                {
                    throw new OverflowException("RNG draw count overflowed UInt64.");
                }

                ulong result = unchecked(RotateLeft(unchecked(_s1 * 5), 7) * 9);
                ulong t = _s1 << 17;
                _s2 ^= _s0;
                _s3 ^= _s1;
                _s1 ^= _s2;
                _s0 ^= _s3;
                _s2 ^= t;
                _s3 = RotateLeft(_s3, 45);
                DrawCount++;
                return result;
            }

            public int NextInt32(int exclusiveUpperBound)
            {
                if (exclusiveUpperBound <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound));
                }

                uint bound = (uint)exclusiveUpperBound;
                uint threshold = unchecked((uint)(0u - bound)) % bound;
                while (true)
                {
                    uint value = NextUInt32();
                    if (value >= threshold)
                    {
                        return (int)(value % bound);
                    }
                }
            }

            public Fixed64 NextUnitFixed64() => Fixed64.FromRaw((long)(NextUInt64() >> 32));

            public RngStateDto Capture() => new(
                ProjectileRngContract.AlgorithmId,
                ProjectileRngContract.AlgorithmVersion,
                ProjectileRngContract.SeedDerivationId,
                ProjectileRngContract.SeedDerivationVersion,
                _s0,
                _s1,
                _s2,
                _s3,
                DrawCount);

            public void RestoreState(RngStateDto state)
            {
                _s0 = state.S0;
                _s1 = state.S1;
                _s2 = state.S2;
                _s3 = state.S3;
                DrawCount = state.DrawCount;
            }

            private uint NextUInt32() => (uint)(NextUInt64() >> 32);

            private static ulong RotateLeft(ulong value, int shift)
                => (value << shift) | (value >> (64 - shift));
        }
    }

    /// <summary>
    /// Optional strong-typed SoA projection backed by an <see cref="IEntityStore"/>. The store must have
    /// <see cref="ProjectilePositionComponent"/> and <see cref="ProjectileVelocityComponent"/> registered by the
    /// caller. Runtime handles are kept only in memory, are never persisted, and are rebuilt from authoritative
    /// logical state after restore.
    /// </summary>
    public sealed class EntityStoreProjectileProjection : IProjectileKinematicsProjection
    {
        private readonly object _sync = new();
        private readonly IEntityStore _store;
        private readonly Dictionary<StableId, RuntimeHandle> _handles = new();

        public EntityStoreProjectileProjection(IEntityStore store)
        {
            ArgumentNullException.ThrowIfNull(store);
            _store = store;
        }

        public Result<Unit> Upsert(ProjectileState state)
        {
            if (state is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile state is null."));
            }

            ProjectilePositionComponent position = new(
                state.Position.Coordinate.X,
                state.Position.Coordinate.Y,
                state.Position.Coordinate.Z);
            ProjectileVelocityComponent velocity = new(
                state.Velocity.X,
                state.Velocity.Y,
                state.Velocity.Z);
            lock (_sync)
            {
                if (_handles.TryGetValue(state.ProjectileId, out RuntimeHandle handle))
                {
                    Result<Unit> positionResult = _store.Set(handle, position);
                    return positionResult.IsSuccess ? _store.Set(handle, velocity) : positionResult;
                }

                Result<RuntimeHandle> createResult = _store.CreateEntity(state.ProjectileId);
                if (!createResult.IsSuccess)
                {
                    return Result<Unit>.Failure(createResult.Error);
                }

                RuntimeHandle created = createResult.Value;
                Result<Unit> setPositionResult = _store.Set(created, position);
                if (!setPositionResult.IsSuccess)
                {
                    return RollbackCreate(created, setPositionResult.Error);
                }

                Result<Unit> setVelocityResult = _store.Set(created, velocity);
                if (!setVelocityResult.IsSuccess)
                {
                    return RollbackCreate(created, setVelocityResult.Error);
                }

                _handles.Add(state.ProjectileId, created);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        public Result<Unit> Remove(StableId projectileId)
        {
            if (projectileId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile identifier is empty."));
            }

            lock (_sync)
            {
                if (!_handles.TryGetValue(projectileId, out RuntimeHandle handle))
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                Result<Unit> destroyResult = _store.DestroyEntity(handle);
                if (!destroyResult.IsSuccess)
                {
                    return destroyResult;
                }

                _handles.Remove(projectileId);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        public Result<Unit> Rebuild(IReadOnlyList<ProjectileState> activeProjectiles)
        {
            if (activeProjectiles is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Active projectile list is null."));
            }

            List<ProjectileState> ordered = new(activeProjectiles.Count);
            for (int index = 0; index < activeProjectiles.Count; index++)
            {
                ProjectileState? state = activeProjectiles[index];
                if (state is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Active projectile list contains a null entry.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                ordered.Add(state);
            }

            ordered.Sort(static (left, right) => left.ProjectileId.CompareTo(right.ProjectileId));
            HashSet<StableId> desired = new();
            foreach (ProjectileState state in ordered)
            {
                if (!desired.Add(state.ProjectileId))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Active projectile list contains duplicate identifiers.",
                        ProjectileInstanceValidation.FormatStableId(state.ProjectileId)));
                }
            }

            List<StableId> stale = new();
            lock (_sync)
            {
                foreach (StableId existing in _handles.Keys)
                {
                    if (!desired.Contains(existing))
                    {
                        stale.Add(existing);
                    }
                }
            }

            stale.Sort(static (left, right) => left.CompareTo(right));
            for (int index = 0; index < stale.Count; index++)
            {
                Result<Unit> removeResult = Remove(stale[index]);
                if (!removeResult.IsSuccess)
                {
                    return removeResult;
                }
            }

            for (int index = 0; index < ordered.Count; index++)
            {
                Result<Unit> upsertResult = Upsert(ordered[index]);
                if (!upsertResult.IsSuccess)
                {
                    return upsertResult;
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> RollbackCreate(RuntimeHandle handle, GsrError original)
        {
            Result<Unit> destroyResult = _store.DestroyEntity(handle);
            if (destroyResult.IsSuccess)
            {
                return Result<Unit>.Failure(original);
            }

            return Result<Unit>.Failure(new GsrError(
                original.Code,
                original.Message,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{original.Detail}; Projection rollback destroy failed: " +
                    $"{destroyResult.Error.Code}:{destroyResult.Error.Message}.")));
        }
    }
}

namespace Gsr.Domains.Projectiles.Contracts
{
    using Gsr.Domains.Projectiles.Runtime;

    internal sealed record ProjectileDerivationResult(StableId ProjectileId, string RequestFingerprint);

    internal static class ProjectileDerivation
    {
        public const string IdDerivationId = "gsr.projectiles.spawn-request.sha256";
        public const int IdDerivationVersion = 1;
        public const string ProjectileIdNamespace = "gsr.projectiles.projectile";

        private static readonly byte[] DomainLabel =
            Encoding.ASCII.GetBytes("GSR-PROJECTILE-SPAWN-REQUEST");

        private static readonly UTF8Encoding StrictUtf8 = new(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true);

        public static Result<ProjectileDerivationResult> DeriveSpawnIdentity(ProjectileSpawnCommand command)
        {
            ArrayBufferWriter<byte> writer = new();
            if (!TryAppend(writer, DomainLabel) ||
                !TryAppendInt32(writer, IdDerivationVersion) ||
                !TryAppendStableId(writer, command.Id.Value) ||
                !TryAppendString(writer, command.Schema.Value) ||
                !TryAppendInt32(writer, command.SchemaVersion) ||
                !TryAppendDefinitionRef(writer, command.Definition) ||
                !TryAppendObjectRef(writer, command.Owner) ||
                !TryAppendBool(writer, command.Target.HasValue) ||
                (command.Target is { } target && !TryAppendObjectRef(writer, target)) ||
                !TryAppendAnchor(writer, command.Position) ||
                !TryAppendCoordinate(writer, command.Velocity) ||
                !TryAppendStableId(writer, command.Causality.Value))
            {
                return Result<ProjectileDerivationResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile spawn request cannot be canonically encoded."));
            }

            byte[] digest = SHA256.HashData(writer.WrittenSpan);
            StableId parent = new(
                BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong))),
                BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong))));
            if (parent.IsEmpty)
            {
                return Result<ProjectileDerivationResult>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Projectile identifier digest produced an empty parent identifier."));
            }

            Result<StableId> idResult = StableIdDerivation.Derive(parent, ProjectileIdNamespace, 0);
            if (!idResult.IsSuccess)
            {
                return Result<ProjectileDerivationResult>.Failure(idResult.Error);
            }

            return Result<ProjectileDerivationResult>.Success(new ProjectileDerivationResult(
                idResult.Value,
                Convert.ToHexStringLower(digest)));
        }

        private static bool TryAppendObjectRef(ArrayBufferWriter<byte> writer, ObjectRef reference)
        {
            return TryAppendUInt64(writer, reference.World.High) &&
                TryAppendUInt64(writer, reference.World.Low) &&
                TryAppendString(writer, reference.Kind.Value) &&
                TryAppendStableId(writer, reference.Id);
        }

        private static bool TryAppendDefinitionRef(ArrayBufferWriter<byte> writer, DefinitionRef reference)
        {
            return TryAppendString(writer, reference.Id.Namespace) &&
                TryAppendString(writer, reference.Id.Name) &&
                TryAppendInt32(writer, reference.Version.Major) &&
                TryAppendInt32(writer, reference.Version.Minor) &&
                TryAppendInt32(writer, reference.Version.Patch) &&
                TryAppendString(writer, reference.ContentHash);
        }

        private static bool TryAppendAnchor(ArrayBufferWriter<byte> writer, SpatialAnchor anchor)
        {
            return TryAppendString(writer, anchor.Frame.Value) &&
                TryAppendCoordinate(writer, anchor.Coordinate);
        }

        private static bool TryAppendCoordinate(ArrayBufferWriter<byte> writer, SpatialCoordinate coordinate)
        {
            return TryAppendInt64(writer, coordinate.X) &&
                TryAppendInt64(writer, coordinate.Y) &&
                TryAppendInt64(writer, coordinate.Z);
        }

        private static bool TryAppendStableId(ArrayBufferWriter<byte> writer, StableId id)
        {
            return TryAppendUInt64(writer, id.High) && TryAppendUInt64(writer, id.Low);
        }

        private static bool TryAppendString(ArrayBufferWriter<byte> writer, string? value)
        {
            if (value is null)
            {
                return false;
            }

            byte[] bytes;
            try
            {
                bytes = StrictUtf8.GetBytes(value);
            }
            catch (EncoderFallbackException)
            {
                return false;
            }

            return TryAppendInt32(writer, bytes.Length) && TryAppend(writer, bytes);
        }

        private static bool TryAppendBool(ArrayBufferWriter<byte> writer, bool value)
        {
            Span<byte> buffer = stackalloc byte[1];
            buffer[0] = value ? (byte)1 : (byte)0;
            return TryAppend(writer, buffer);
        }

        private static bool TryAppendInt32(ArrayBufferWriter<byte> writer, int value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
            return TryAppend(writer, buffer);
        }

        private static bool TryAppendInt64(ArrayBufferWriter<byte> writer, long value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
            return TryAppend(writer, buffer);
        }

        private static bool TryAppendUInt64(ArrayBufferWriter<byte> writer, ulong value)
        {
            Span<byte> buffer = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
            return TryAppend(writer, buffer);
        }

        private static bool TryAppend(ArrayBufferWriter<byte> writer, ReadOnlySpan<byte> bytes)
        {
            try
            {
                bytes.CopyTo(writer.GetSpan(bytes.Length));
                writer.Advance(bytes.Length);
                return true;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return false;
            }
        }
    }

    internal static class ProjectileInstanceValidation
    {
        public static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
        {
            return payload.IsEmpty
                ? ReadOnlyMemory<byte>.Empty
                : new ReadOnlyMemory<byte>(payload.ToArray());
        }

        public static bool SequenceEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
        {
            if (ReferenceEquals(left, right))
            {
                return true;
            }

            if (left is null || right is null || left.Count != right.Count)
            {
                return false;
            }

            for (int index = 0; index < left.Count; index++)
            {
                if (!EqualityComparer<T>.Default.Equals(left[index], right[index]))
                {
                    return false;
                }
            }

            return true;
        }

        public static void AddListHash<T>(ref HashCode hash, IReadOnlyList<T>? list)
        {
            if (list is null)
            {
                hash.Add(-1);
                return;
            }

            hash.Add(list.Count);
            for (int index = 0; index < list.Count; index++)
            {
                hash.Add(list[index]);
            }
        }

        public static bool IsDefinedLifecycle(ProjectileLifecycleState lifecycle)
        {
            return lifecycle is ProjectileLifecycleState.Active
                or ProjectileLifecycleState.Retired
                or ProjectileLifecycleState.Expired;
        }

        public static IReadOnlyList<ObjectRef> CopyObjectRefs(IReadOnlyList<ObjectRef>? values)
        {
            if (values is null)
            {
                return null!;
            }

            if (values.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<ObjectRef>());
            }

            ObjectRef[] copy = new ObjectRef[values.Count];
            for (int index = 0; index < copy.Length; index++)
            {
                copy[index] = values[index];
            }

            return Array.AsReadOnly(copy);
        }

        public static IReadOnlyList<ObjectRef> CopySortedObjectRefs(IReadOnlyList<ObjectRef>? values)
        {
            if (values is null)
            {
                return Array.AsReadOnly(Array.Empty<ObjectRef>());
            }

            ObjectRef[] copy = new ObjectRef[values.Count];
            for (int index = 0; index < copy.Length; index++)
            {
                copy[index] = values[index];
            }

            Array.Sort(copy, CompareObjectRefs);
            return Array.AsReadOnly(copy);
        }

        public static IReadOnlyList<ProjectileDefinition> CopyDefinitions(
            IReadOnlyList<ProjectileDefinition>? definitions)
        {
            if (definitions is null)
            {
                return null!;
            }

            if (definitions.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<ProjectileDefinition>());
            }

            ProjectileDefinition[] copy = new ProjectileDefinition[definitions.Count];
            for (int index = 0; index < copy.Length; index++)
            {
                ProjectileDefinition? definition = definitions[index];
                copy[index] = definition is null
                    ? null!
                    : ProjectileValidation.CopyDefinition(definition);
            }

            return Array.AsReadOnly(copy);
        }

        public static IReadOnlyList<ProjectileSnapshotRecord> CopyRecords(
            IReadOnlyList<ProjectileSnapshotRecord>? records)
        {
            if (records is null)
            {
                return null!;
            }

            if (records.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<ProjectileSnapshotRecord>());
            }

            return Array.AsReadOnly(records.ToArray());
        }

        public static IReadOnlyList<ProjectileSpawnIdempotencyRecord> CopyIdempotencyRecords(
            IReadOnlyList<ProjectileSpawnIdempotencyRecord>? records)
        {
            if (records is null)
            {
                return null!;
            }

            if (records.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<ProjectileSpawnIdempotencyRecord>());
            }

            return Array.AsReadOnly(records.ToArray());
        }

        public static IReadOnlyList<ProjectileDomainWatermark> CopyWatermarks(
            IReadOnlyList<ProjectileDomainWatermark>? watermarks)
        {
            if (watermarks is null)
            {
                return null!;
            }

            if (watermarks.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<ProjectileDomainWatermark>());
            }

            return Array.AsReadOnly(watermarks.ToArray());
        }

        public static IReadOnlyList<IProjectileEvent> CopyEvents(IReadOnlyList<IProjectileEvent>? events)
        {
            if (events is null)
            {
                return null!;
            }

            if (events.Count == 0)
            {
                return Array.AsReadOnly(Array.Empty<IProjectileEvent>());
            }

            return Array.AsReadOnly(events.ToArray());
        }

        public static bool IsSha256Hex(string? value)
        {
            if (value is null || value.Length != 64)
            {
                return false;
            }

            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (!(character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                {
                    return false;
                }
            }

            return true;
        }

        public static int CompareObjectRefs(ObjectRef left, ObjectRef right)
        {
            int comparison = left.Id.CompareTo(right.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.World.High.CompareTo(right.World.High);
            return comparison != 0 ? comparison : left.World.Low.CompareTo(right.World.Low);
        }

        public static RngStreamKey CreateRngStreamKey(
            WorldId world,
            StableId projectileId,
            ProjectileRngPolicy policy)
        {
            return new RngStreamKey(world, projectileId, policy.StreamName, policy.StreamVersion);
        }

        public static Result<Unit> ValidateRngState(RngStateDto? state, ProjectileRngPolicy policy)
        {
            if (state is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "RNG state is null."));
            }

            if (!string.Equals(state.AlgorithmId, policy.AlgorithmId, StringComparison.Ordinal) ||
                state.AlgorithmVersion != policy.AlgorithmVersion ||
                !string.Equals(state.SeedDerivationId, policy.SeedDerivationId, StringComparison.Ordinal) ||
                state.SeedDerivationVersion != policy.SeedDerivationVersion ||
                (state.S0 | state.S1 | state.S2 | state.S3) == 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "RNG state does not match the definition RNG policy or is invalid.",
                    $"AlgorithmId='{state.AlgorithmId}'; AlgorithmVersion={state.AlgorithmVersion}; " +
                    $"SeedDerivationId='{state.SeedDerivationId}'; " +
                    $"SeedDerivationVersion={state.SeedDerivationVersion}."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public static string? ValidateProjectileEvent(
            IProjectileEvent gameEvent,
            Dictionary<StableId, ProjectileRecord> records,
            WorldId world)
        {
            if (gameEvent.ProjectileId.IsEmpty ||
                !records.TryGetValue(gameEvent.ProjectileId, out ProjectileRecord? record))
            {
                return "Event references a missing projectile.";
            }

            if (!ProjectileValidation.IsValidObjectRef(gameEvent.Owner) ||
                gameEvent.Owner != record.Owner ||
                gameEvent.Owner.World != world ||
                gameEvent.Definition != record.Definition ||
                gameEvent.Tick < 0 ||
                gameEvent.EventSequence <= 0 ||
                gameEvent.Causality.Value.IsEmpty)
            {
                return "Event identity or metadata is invalid.";
            }

            switch (gameEvent)
            {
                case ProjectileHit hit:
                    if (hit.Position is null ||
                        hit.Position.Frame != record.Position.Frame ||
                        hit.Target == hit.Owner ||
                        hit.HitOrdinal <= 0 ||
                        !ProjectileValidation.IsValidObjectRef(hit.Target) ||
                        hit.Target.World != world)
                    {
                        return "Projectile hit event fields are invalid.";
                    }

                    return null;
                case ProjectileExpired expired:
                    if (expired.Position is null || expired.Position.Frame != record.Position.Frame)
                    {
                        return "Projectile expired event fields are invalid.";
                    }

                    return null;
                case ProjectileRetired retired:
                    if (retired.Position is null ||
                        retired.Position.Frame != record.Position.Frame ||
                        !ProjectileValidation.ValidateReason(retired.Reason).IsSuccess)
                    {
                        return "Projectile retired event fields are invalid.";
                    }

                    return null;
                default:
                    return "Unknown projectile event implementation.";
            }
        }

        public static string FormatStableId(StableId id)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{id.High:x16}:{id.Low:x16}");
        }
    }
}
