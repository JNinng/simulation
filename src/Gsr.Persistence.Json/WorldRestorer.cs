using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;

namespace Gsr.Persistence.Runtime
{
    /// <summary>
    /// Restores a complete simulation world from a validated snapshot manifest without mutating the currently active
    /// world. Implementations build a staging world, restore it in two phases, validate it, and only then activate it
    /// through the host swap boundary.
    /// </summary>
    public interface IWorldRestorer
    {
        Result<ISimulationWorld> Restore(SnapshotManifest manifest, RestoreOptions options);
    }

    /// <summary>Creation request for a fresh staging world bound to the snapshot identity.</summary>
    public sealed record StagingWorldRequest(
        WorldId WorldId,
        ulong WorldEpoch,
        SnapshotHeader Header,
        SnapshotContext SnapshotContext);

    /// <summary>
    /// Strongly typed staging-world factory port. Implementations must return an unactivated world
    /// (<see cref="WorldState.Created"/> or <see cref="WorldState.Configured"/>) and must not touch the active world.
    /// </summary>
    public interface IStagingWorldFactory
    {
        Result<ISimulationWorld> CreateStaging(in StagingWorldRequest request);
    }

    /// <summary>
    /// Atomic host swap request. <see cref="ExpectedCurrentWorld"/> is the active world observed before restore; the
    /// host must fail with a concurrency conflict if the slot no longer holds it.
    /// </summary>
    public sealed record WorldSwapRequest(
        ISimulationWorld? ExpectedCurrentWorld,
        ISimulationWorld StagingWorld);

    /// <summary>Result of an atomic host swap. The previous world is returned without being disposed.</summary>
    public sealed record WorldSwapResult(
        ISimulationWorld? PreviousWorld,
        ISimulationWorld ActiveWorld);

    /// <summary>
    /// Host-owned active-world slot. <see cref="ActivateAndSwap"/> must atomically replace the slot contents and must
    /// never dispose the previous world; disposal happens only after a successful swap. A failed swap preserves the
    /// previous world.
    /// </summary>
    public interface IRestoreHostSlot
    {
        ISimulationWorld? CurrentWorld { get; }

        Result<WorldSwapResult> ActivateAndSwap(WorldSwapRequest request);
    }

    /// <summary>Supported target schema version for one snapshot schema.</summary>
    public sealed record RestoreSchemaTarget(SchemaId Schema, int TargetVersion);

    /// <summary>
    /// Migration resolution port used before staging creation. Implementations resolve the current target version of
    /// a known schema and the exact single-step migration for a <c>(Schema, FromVersion)</c> key. No world, IO, or RNG
    /// access is permitted from migration steps.
    /// </summary>
    public interface IRestoreMigrationCatalog
    {
        Result<int> ResolveTargetVersion(SchemaId schema);

        Result<IMigrationStep> ResolveStep(SchemaId schema, int fromVersion);
    }

    /// <summary>Deterministic execution stages for injected restore hooks.</summary>
    public enum RestoreHookStage : byte
    {
        RebuildIndexes = 1,
        RebuildRuntimeState = 2,
        RebuildSchedulePlan = 3,
        ValidateWorldInvariants = 4,
    }

    /// <summary>
    /// Context supplied to restore hooks and the integrity validator. <see cref="Chunks"/> contains migrated chunks in
    /// canonical order; preserved unknown optional data is exposed through <see cref="OpaqueRecords"/>.
    /// </summary>
    public sealed record RestoreHookContext(
        ISimulationWorld StagingWorld,
        SnapshotContext SnapshotContext,
        IRestoreIdentityDirectory Identities,
        IReadOnlyList<SnapshotChunk> Chunks,
        IReadOnlyList<OpaqueRecord> OpaqueRecords,
        RestorePhase Phase);

    /// <summary>
    /// Strongly typed host/domain hook invoked during Phase B or final invariant validation. Hooks are ordered by
    /// <c>(Stage, Order, HookId ordinal)</c>. A hook failure aborts restore and disposes the staging world.
    /// </summary>
    public interface IRestoreHook
    {
        string HookId { get; }

        int Order { get; }

        RestoreHookStage Stage { get; }

        Result<Unit> Execute(in RestoreHookContext context);
    }

    /// <summary>
    /// Strongly typed Phase B integrity validator for missing references and orphan timers/owned resources/owners.
    /// Findings with rejecting policies fail restore; all other findings are reported as diagnostics.
    /// </summary>
    public interface IRestoreIntegrityValidator
    {
        Result<RestoreIntegrityReport> Validate(in RestoreHookContext context);
    }

    /// <summary>Coordinator configuration supplied once at composition time.</summary>
    public sealed record StagingRestoreConfiguration(
        string? DeterminismProfile = null,
        IReadOnlyList<SchemaId>? RequiredSchemas = null,
        IReadOnlyList<IRestoreHook>? Hooks = null,
        IRestoreIntegrityValidator? IntegrityValidator = null);
}

namespace Gsr.Persistence.Json
{
    /// <summary>
    /// Immutable in-memory migration catalog for restore tests and composition. Targets and migration steps are
    /// validated at construction: each schema has one target version, and every step advances exactly one schema
    /// version with a unique <c>(Schema, FromVersion)</c> key. This is a minimal restore-time catalog; the full
    /// schema migration registry belongs to PERSIST-004.
    /// </summary>
    public sealed class RestoreSchemaMigrationCatalog : IRestoreMigrationCatalog
    {
        private readonly Dictionary<SchemaId, int> _targets;
        private readonly Dictionary<(SchemaId Schema, int FromVersion), IMigrationStep> _steps;

        public RestoreSchemaMigrationCatalog(
            IEnumerable<RestoreSchemaTarget> targets,
            IEnumerable<IMigrationStep>? steps = null)
        {
            ArgumentNullException.ThrowIfNull(targets);

            _targets = new Dictionary<SchemaId, int>();
            foreach (RestoreSchemaTarget target in targets)
            {
                if (target is null)
                {
                    throw new ArgumentException("Restore schema target is null.", nameof(targets));
                }

                if (string.IsNullOrWhiteSpace(target.Schema.Value))
                {
                    throw new ArgumentException("Restore schema target identifier is empty.", nameof(targets));
                }

                if (target.TargetVersion <= 0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(targets),
                        "Restore schema target version must be positive.");
                }

                if (!_targets.TryAdd(target.Schema, target.TargetVersion))
                {
                    throw new ArgumentException(
                        "Restore schema target is registered more than once for schema '" +
                        target.Schema.Value + "'.",
                        nameof(targets));
                }
            }

            _steps = new Dictionary<(SchemaId Schema, int FromVersion), IMigrationStep>();
            if (steps is null)
            {
                return;
            }

            foreach (IMigrationStep? step in steps)
            {
                if (step is null)
                {
                    throw new ArgumentException("Restore migration step is null.", nameof(steps));
                }

                SchemaId schema = step.Schema;
                int fromVersion = step.FromVersion;
                int toVersion = step.ToVersion;
                if (string.IsNullOrWhiteSpace(schema.Value))
                {
                    throw new ArgumentException("Restore migration step schema identifier is empty.", nameof(steps));
                }

                if (fromVersion <= 0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(steps),
                        "Restore migration step source version must be positive.");
                }

                if (toVersion != fromVersion + 1)
                {
                    throw new ArgumentException(
                        "Restore migration step must advance exactly one schema version.",
                        nameof(steps));
                }

                if (!_steps.TryAdd((schema, fromVersion), step))
                {
                    throw new ArgumentException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Restore migration step is registered more than once for schema '{schema.Value}' from version {fromVersion}."),
                        nameof(steps));
                }
            }
        }

        public Result<int> ResolveTargetVersion(SchemaId schema)
        {
            if (string.IsNullOrWhiteSpace(schema.Value))
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Snapshot schema identifier is empty."));
            }

            if (_targets.TryGetValue(schema, out int targetVersion))
            {
                return Result<int>.Success(targetVersion);
            }

            return Result<int>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Snapshot schema is not registered for restore.",
                "Schema='" + schema.Value + "'."));
        }

        public Result<IMigrationStep> ResolveStep(SchemaId schema, int fromVersion)
        {
            if (string.IsNullOrWhiteSpace(schema.Value))
            {
                return Result<IMigrationStep>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Snapshot schema identifier is empty."));
            }

            if (fromVersion <= 0)
            {
                return Result<IMigrationStep>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Snapshot schema migration source version must be positive.",
                    "Schema='" + schema.Value + "'."));
            }

            if (_steps.TryGetValue((schema, fromVersion), out IMigrationStep? step))
            {
                return Result<IMigrationStep>.Success(step);
            }

            return Result<IMigrationStep>.Failure(new GsrError(
                ErrorCode.MigrationMissing,
                "Snapshot schema migration step is missing.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}; ToVersion={fromVersion + 1}.")));
        }
    }
}
