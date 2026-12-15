using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Worlds;

namespace Gsr.Persistence.Json;

/// <summary>
/// Deterministic two-phase staging-world restore coordinator implementing <see cref="IWorldRestorer"/>.
/// <para>
/// Manual restore pipeline: validate manifest/header/options/participants/hooks, migrate chunk payload bytes
/// without touching any world, create an unactivated staging world, restore primary records and typed identities in
/// Phase A, resolve references/rebuild indexes and runtime state through participants and ordered hooks in Phase B,
/// validate restored participants and world invariants, then atomically swap the staging world into the host slot.
/// </para>
/// <para>
/// The active world is never mutated or disposed before a successful swap. Any failure disposes only the staging
/// world and returns a failed report whose error carries the failing phase and participant/chunk diagnostics.
/// </para>
/// </summary>
public sealed class StagingWorldRestoreCoordinator : IWorldRestorer
{
    private readonly ISnapshotParticipant[] _participants;
    private readonly SnapshotParticipantRegistry? _participantRegistry;
    private readonly IStagingWorldFactory _stagingWorldFactory;
    private readonly IRestoreMigrationCatalog _migrationCatalog;
    private readonly IRestoreHostSlot _hostSlot;
    private readonly string? _determinismProfile;
    private readonly SchemaId[] _requiredSchemas;
    private readonly IRestoreHook[] _hooks;
    private readonly IRestoreIntegrityValidator? _integrityValidator;

    public StagingWorldRestoreCoordinator(
        IReadOnlyList<ISnapshotParticipant> participants,
        IStagingWorldFactory stagingWorldFactory,
        IRestoreMigrationCatalog migrationCatalog,
        IRestoreHostSlot hostSlot,
        StagingRestoreConfiguration? configuration = null)
        : this(
            participants is null ? throw new ArgumentNullException(nameof(participants)) : participants.ToArray(),
            null,
            stagingWorldFactory,
            migrationCatalog,
            hostSlot,
            configuration)
    {
    }

    public StagingWorldRestoreCoordinator(
        SnapshotParticipantRegistry participantRegistry,
        IStagingWorldFactory stagingWorldFactory,
        IRestoreMigrationCatalog migrationCatalog,
        IRestoreHostSlot hostSlot,
        StagingRestoreConfiguration? configuration = null)
        : this(
            null,
            participantRegistry ?? throw new ArgumentNullException(nameof(participantRegistry)),
            stagingWorldFactory,
            migrationCatalog,
            hostSlot,
            configuration)
    {
    }

    private StagingWorldRestoreCoordinator(
        ISnapshotParticipant[]? participants,
        SnapshotParticipantRegistry? participantRegistry,
        IStagingWorldFactory stagingWorldFactory,
        IRestoreMigrationCatalog migrationCatalog,
        IRestoreHostSlot hostSlot,
        StagingRestoreConfiguration? configuration)
    {
        _participants = participants ?? Array.Empty<ISnapshotParticipant>();
        _participantRegistry = participantRegistry;
        _stagingWorldFactory = stagingWorldFactory ?? throw new ArgumentNullException(nameof(stagingWorldFactory));
        _migrationCatalog = migrationCatalog ?? throw new ArgumentNullException(nameof(migrationCatalog));
        _hostSlot = hostSlot ?? throw new ArgumentNullException(nameof(hostSlot));

        StagingRestoreConfiguration effectiveConfiguration = configuration ?? new StagingRestoreConfiguration();
        _determinismProfile = effectiveConfiguration.DeterminismProfile;
        _requiredSchemas = effectiveConfiguration.RequiredSchemas is null
            ? Array.Empty<SchemaId>()
            : effectiveConfiguration.RequiredSchemas.ToArray();
        _hooks = effectiveConfiguration.Hooks is null
            ? Array.Empty<IRestoreHook>()
            : effectiveConfiguration.Hooks.ToArray();
        _integrityValidator = effectiveConfiguration.IntegrityValidator;
    }

    public Result<ISimulationWorld> Restore(SnapshotManifest manifest, RestoreOptions options)
    {
        WorldRestoreReport report = RestoreWithReport(manifest, options);
        if (report.Succeeded)
        {
            return Result<ISimulationWorld>.Success(report.World!);
        }

        return Result<ISimulationWorld>.Failure(report.Failure!.Error);
    }

    /// <summary>
    /// Runs the full restore pipeline and returns the strongly typed report describing the phase outcome, preserved
    /// opaque records, allowed missing-reference/orphan findings, and any non-fatal diagnostics.
    /// </summary>
    public WorldRestoreReport RestoreWithReport(SnapshotManifest manifest, RestoreOptions options)
    {
        RestoreRun run = new(this);
        return run.Execute(manifest, options);
    }

    private static int CompareChunks(SnapshotChunk left, SnapshotChunk right)
    {
        int schemaComparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (schemaComparison != 0)
        {
            return schemaComparison;
        }

        int ownerComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (ownerComparison != 0)
        {
            return ownerComparison;
        }

        return string.CompareOrdinal(left.ChunkId.Value, right.ChunkId.Value);
    }

    private static bool IsDefinedHookStage(RestoreHookStage stage)
    {
        return stage is RestoreHookStage.RebuildIndexes or
            RestoreHookStage.RebuildRuntimeState or
            RestoreHookStage.RebuildSchedulePlan or
            RestoreHookStage.ValidateWorldInvariants;
    }

    private static bool IsDefinedMissingReferencePolicy(MissingReferencePolicy policy)
    {
        return policy is MissingReferencePolicy.Reject or
            MissingReferencePolicy.AllowWithDiagnostic or
            MissingReferencePolicy.DropReference;
    }

    private static bool IsDefinedOrphanKind(RestoreOrphanKind kind)
    {
        return kind is RestoreOrphanKind.Timer or
            RestoreOrphanKind.OwnedResource or
            RestoreOrphanKind.OwnerReference or
            RestoreOrphanKind.Workflow;
    }

    private static bool IsDefinedOrphanPolicy(RestoreOrphanPolicy policy)
    {
        return policy is RestoreOrphanPolicy.Remove or
            RestoreOrphanPolicy.TransferToWorld or
            RestoreOrphanPolicy.Keep or
            RestoreOrphanPolicy.Reject;
    }

    private static GsrError NormalizeError(GsrError error, string fallbackMessage)
    {
        ErrorCode code = error.Code == ErrorCode.None ? ErrorCode.InternalError : error.Code;
        string message = string.IsNullOrWhiteSpace(error.Message) ? fallbackMessage : error.Message;
        return new GsrError(code, message, error.Detail);
    }

    private static string AppendDetail(string? detail, string addition)
    {
        return string.IsNullOrWhiteSpace(detail) ? addition : detail + " " + addition;
    }

    private static string FormatException(Exception exception)
    {
        return exception.GetType().Name + ": " + exception.Message;
    }

    private static string FormatObjectRef(ObjectRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.World.High:x16}:{reference.World.Low:x16}/{reference.Kind.Value}/{reference.Id.High:x16}:{reference.Id.Low:x16}");
    }

    private static string FormatDefinitionRef(DefinitionRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.Id.Namespace}.{reference.Id.Name}@{reference.Version.Major}.{reference.Version.Minor}.{reference.Version.Patch}#{reference.ContentHash}");
    }

    private static string FormatMissingReference(RestoreMissingReference finding)
    {
        string target = finding.Reference is ObjectRef reference
            ? "Reference=" + FormatObjectRef(reference)
            : finding.Definition is DefinitionRef definition
                ? "Definition=" + FormatDefinitionRef(definition)
                : "Reference=<missing>";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{target}; Policy={finding.Policy}; Detail='{finding.Detail ?? string.Empty}'.");
    }

    private static string FormatOrphanFinding(RestoreOrphanFinding finding)
    {
        string owner = finding.Owner is ObjectRef ownerReference
            ? FormatObjectRef(ownerReference)
            : "<none>";
        string resource = finding.ResourceId is StableId resourceId
            ? string.Create(CultureInfo.InvariantCulture, $"{resourceId.High:x16}:{resourceId.Low:x16}")
            : "<none>";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Kind={finding.Kind}; Policy={finding.Policy}; Owner={owner}; Resource={resource}; Detail='{finding.Detail ?? string.Empty}'.");
    }

    private static IReadOnlyList<T> Freeze<T>(List<T> values)
    {
        return values.Count == 0
            ? Array.Empty<T>()
            : Array.AsReadOnly(values.ToArray());
    }

    private readonly record struct OrderedParticipant(
        int CaptureOrder,
        string ParticipantId,
        ISnapshotParticipant Participant);

    private readonly record struct OrderedHook(
        RestoreHookStage Stage,
        int Order,
        string HookId,
        IRestoreHook Hook);

    private sealed class RestoreRun
    {
        private readonly StagingWorldRestoreCoordinator _coordinator;
        private readonly List<RestoreDiagnostic> _diagnostics = new();
        private readonly List<OpaqueRecord> _opaqueRecords = new();
        private readonly List<RestoreMissingReference> _missingReferences = new();
        private readonly List<RestoreOrphanFinding> _orphanFindings = new();
        private SnapshotHeader? _header;
        private ISimulationWorld? _staging;
        private IReadOnlyList<OpaqueRecord> _opaqueRecordsSnapshot = Array.Empty<OpaqueRecord>();
        private string? _postMigrationAggregateChecksum;
        private RestorePhase _activePhase = RestorePhase.Validate;

        public RestoreRun(StagingWorldRestoreCoordinator coordinator)
        {
            _coordinator = coordinator;
        }

        public WorldRestoreReport Execute(SnapshotManifest? manifest, RestoreOptions? options)
        {
            try
            {
                return ExecuteCore(manifest, options);
            }
            catch (Exception exception)
            {
                return Fail(Failure(
                    _activePhase,
                    ErrorCode.InternalError,
                    "Snapshot restore threw an unexpected exception.",
                    FormatException(exception)));
            }
        }

        private WorldRestoreReport ExecuteCore(SnapshotManifest? manifest, RestoreOptions? options)
        {
            if (manifest is null)
            {
                return Fail(Failure(
                    RestorePhase.Validate,
                    ErrorCode.InvalidArgument,
                    "Snapshot manifest is null."));
            }

            _header = manifest.Header;
            if (options is null)
            {
                return Fail(Failure(
                    RestorePhase.Validate,
                    ErrorCode.InvalidArgument,
                    "Restore options are null."));
            }

            Result<Unit> manifestValidation = SnapshotManifestValidator.ValidateManifest(manifest);
            if (!manifestValidation.IsSuccess)
            {
                return Fail(Failure(RestorePhase.Validate, manifestValidation.Error));
            }

            SnapshotHeader header = _header!;
            SnapshotContext snapshotContext = new(
                header.WorldId,
                header.CompletedTick,
                header.SnapshotGeneration,
                header.RuntimeVersion,
                header.ContentSetHash);
            Result<Unit> contextResult = SnapshotContractValidator.ValidateContext(snapshotContext);
            if (!contextResult.IsSuccess)
            {
                return Fail(Failure(RestorePhase.Validate, contextResult.Error));
            }

            if (_coordinator._requiredSchemas.Length > 0)
            {
                Result<Unit> requiredResult = SnapshotContractValidator.ValidateChunks(
                    manifest.Chunks,
                    _coordinator._requiredSchemas);
                if (!requiredResult.IsSuccess)
                {
                    return Fail(Failure(RestorePhase.Validate, requiredResult.Error));
                }
            }

            RestoreFailure? optionsFailure = ValidateOptions(header, options);
            if (optionsFailure is not null)
            {
                return Fail(optionsFailure);
            }

            if (!TryOrderParticipants(out List<OrderedParticipant> participants, out GsrError participantError))
            {
                return Fail(Failure(RestorePhase.Validate, participantError));
            }

            if (!TryOrderHooks(out List<OrderedHook> hooks, out GsrError hookError))
            {
                return Fail(Failure(RestorePhase.Validate, hookError));
            }

            _activePhase = RestorePhase.Migrate;
            RestoreFailure? migrationFailure = TryMigrate(
                header,
                manifest,
                options,
                participants,
                out SnapshotChunk[] knownChunks,
                out Dictionary<string, IReadOnlyList<SnapshotChunk>> chunksByParticipant,
                out string postMigrationAggregateChecksum);
            if (migrationFailure is not null)
            {
                return Fail(migrationFailure);
            }

            _postMigrationAggregateChecksum = postMigrationAggregateChecksum;
            _opaqueRecordsSnapshot = Freeze(_opaqueRecords);
            IReadOnlyList<SnapshotChunk> restoredChunks = Array.AsReadOnly(knownChunks);

            _activePhase = RestorePhase.StagingCreate;
            ISimulationWorld? previousWorld;
            try
            {
                previousWorld = _coordinator._hostSlot.CurrentWorld;
            }
            catch (Exception exception)
            {
                return Fail(Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.InternalError,
                    "Host slot threw while reading the active world.",
                    FormatException(exception)));
            }

            ulong stagingEpoch;
            try
            {
                stagingEpoch = ComputeStagingEpoch(previousWorld);
            }
            catch (OverflowException exception)
            {
                return Fail(Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.ValidationFailed,
                    "World epoch cannot be advanced for the staging world.",
                    exception.Message));
            }
            catch (Exception exception)
            {
                return Fail(Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.InternalError,
                    "Host active world epoch access threw an unexpected exception.",
                    FormatException(exception)));
            }

            ISimulationWorld staging;
            RestoreFailure? stagingFailure = CreateStagingWorld(
                header,
                snapshotContext,
                stagingEpoch,
                out staging);
            if (stagingFailure is not null)
            {
                return Fail(stagingFailure);
            }

            RestoreIdentityDirectory identities = new(header.WorldId);
            RestoreFailure? stagingStateFailure;
            _activePhase = RestorePhase.PhaseA;

            foreach (OrderedParticipant participant in participants)
            {
                IReadOnlyList<SnapshotChunk> participantChunks = chunksByParticipant.TryGetValue(
                    participant.ParticipantId,
                    out IReadOnlyList<SnapshotChunk>? chunks)
                    ? chunks
                    : Array.Empty<SnapshotChunk>();
                Result<Unit> primaryResult;
                try
                {
                    primaryResult = participant.Participant.RestorePrimary(
                        in snapshotContext,
                        participantChunks,
                        identities);
                }
                catch (Exception exception)
                {
                    return Fail(Failure(
                        RestorePhase.PhaseA,
                        ErrorCode.InternalError,
                        "Snapshot participant RestorePrimary threw an unexpected exception.",
                        "ParticipantId='" + participant.ParticipantId + "'; Exception=" + FormatException(exception),
                        participant.ParticipantId));
                }

                if (!primaryResult.IsSuccess)
                {
                    GsrError error = NormalizeError(
                        primaryResult.Error,
                        "Snapshot participant RestorePrimary failed.");
                    return Fail(new RestoreFailure(RestorePhase.PhaseA, error, participant.ParticipantId, null, null));
                }

                stagingStateFailure = EnsureStagingConfigured(RestorePhase.PhaseA, participant.ParticipantId);
                if (stagingStateFailure is not null)
                {
                    return Fail(stagingStateFailure);
                }
            }

            RestoreHookContext phaseBContext = new(
                staging,
                snapshotContext,
                identities,
                restoredChunks,
                _opaqueRecordsSnapshot,
                RestorePhase.PhaseB);
            _activePhase = RestorePhase.PhaseB;

            foreach (OrderedParticipant participant in participants)
            {
                Result<Unit> referencesResult;
                try
                {
                    referencesResult = participant.Participant.RestoreReferences(in snapshotContext, identities);
                }
                catch (Exception exception)
                {
                    return Fail(Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.InternalError,
                        "Snapshot participant RestoreReferences threw an unexpected exception.",
                        "ParticipantId='" + participant.ParticipantId + "'; Exception=" + FormatException(exception),
                        participant.ParticipantId));
                }

                if (!referencesResult.IsSuccess)
                {
                    GsrError error = NormalizeError(
                        referencesResult.Error,
                        "Snapshot participant RestoreReferences failed.");
                    return Fail(new RestoreFailure(RestorePhase.PhaseB, error, participant.ParticipantId, null, null));
                }

                stagingStateFailure = EnsureStagingConfigured(RestorePhase.PhaseB, participant.ParticipantId);
                if (stagingStateFailure is not null)
                {
                    return Fail(stagingStateFailure);
                }
            }

            RestoreFailure? hookFailure = ExecuteHooks(
                phaseBContext,
                RestoreHookStage.RebuildIndexes,
                hooks);
            if (hookFailure is not null)
            {
                return Fail(hookFailure);
            }

            hookFailure = ExecuteHooks(phaseBContext, RestoreHookStage.RebuildRuntimeState, hooks);
            if (hookFailure is not null)
            {
                return Fail(hookFailure);
            }

            if (_coordinator._integrityValidator is not null)
            {
                Result<RestoreIntegrityReport> integrityResult;
                try
                {
                    integrityResult = _coordinator._integrityValidator.Validate(in phaseBContext);
                }
                catch (Exception exception)
                {
                    return Fail(Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.InternalError,
                        "Restore integrity validator threw an unexpected exception.",
                        FormatException(exception)));
                }

                if (!integrityResult.IsSuccess)
                {
                    GsrError error = NormalizeError(
                        integrityResult.Error,
                        "Restore integrity validation failed.");
                    return Fail(Failure(RestorePhase.PhaseB, error));
                }

                RestoreIntegrityReport? integrityReport = integrityResult.Value;
                if (integrityReport is null ||
                    integrityReport.MissingReferences is null ||
                    integrityReport.Orphans is null)
                {
                    return Fail(Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.InternalError,
                        "Restore integrity validator returned a null report or collection."));
                }

                RestoreFailure? integrityFailure = ApplyIntegrityReport(integrityReport);
                if (integrityFailure is not null)
                {
                    return Fail(integrityFailure);
                }

                stagingStateFailure = EnsureStagingConfigured(RestorePhase.PhaseB);
                if (stagingStateFailure is not null)
                {
                    return Fail(stagingStateFailure);
                }
            }

            hookFailure = ExecuteHooks(phaseBContext, RestoreHookStage.RebuildSchedulePlan, hooks);
            if (hookFailure is not null)
            {
                return Fail(hookFailure);
            }

            RestoreHookContext validateContext = phaseBContext with { Phase = RestorePhase.ValidateActivated };
            _activePhase = RestorePhase.ValidateActivated;
            foreach (OrderedParticipant participant in participants)
            {
                Result<Unit> validateResult;
                try
                {
                    validateResult = participant.Participant.ValidateRestored(in snapshotContext);
                }
                catch (Exception exception)
                {
                    return Fail(Failure(
                        RestorePhase.ValidateActivated,
                        ErrorCode.InternalError,
                        "Snapshot participant ValidateRestored threw an unexpected exception.",
                        "ParticipantId='" + participant.ParticipantId + "'; Exception=" + FormatException(exception),
                        participant.ParticipantId));
                }

                if (!validateResult.IsSuccess)
                {
                    GsrError error = NormalizeError(
                        validateResult.Error,
                        "Snapshot participant ValidateRestored failed.");
                    return Fail(new RestoreFailure(
                        RestorePhase.ValidateActivated,
                        error,
                        participant.ParticipantId,
                        null,
                        null));
                }

                stagingStateFailure = EnsureStagingConfigured(RestorePhase.ValidateActivated, participant.ParticipantId);
                if (stagingStateFailure is not null)
                {
                    return Fail(stagingStateFailure);
                }
            }

            hookFailure = ExecuteHooks(validateContext, RestoreHookStage.ValidateWorldInvariants, hooks);
            if (hookFailure is not null)
            {
                return Fail(hookFailure);
            }

            stagingStateFailure = EnsureStagingConfigured(RestorePhase.ValidateActivated);
            if (stagingStateFailure is not null)
            {
                return Fail(stagingStateFailure);
            }

            _activePhase = RestorePhase.Activated;
            return ActivateAndSwap(previousWorld, staging);
        }

        private RestoreFailure? ValidateOptions(SnapshotHeader header, RestoreOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.ExpectedRuntimeVersion))
            {
                return Failure(
                    RestorePhase.Validate,
                    ErrorCode.ValidationFailed,
                    "RestoreOptions.ExpectedRuntimeVersion is empty.");
            }

            if (string.IsNullOrWhiteSpace(options.ExpectedContentSetHash))
            {
                return Failure(
                    RestorePhase.Validate,
                    ErrorCode.ValidationFailed,
                    "RestoreOptions.ExpectedContentSetHash is empty.");
            }

            if (!string.Equals(header.RuntimeVersion, options.ExpectedRuntimeVersion, StringComparison.Ordinal))
            {
                return Failure(
                    RestorePhase.Validate,
                    ErrorCode.SchemaMismatch,
                    "Snapshot runtime version does not match the expected runtime version.",
                    "Snapshot='" + header.RuntimeVersion + "'; Expected='" + options.ExpectedRuntimeVersion + "'.");
            }

            if (!string.Equals(header.ContentSetHash, options.ExpectedContentSetHash, StringComparison.Ordinal))
            {
                return Failure(
                    RestorePhase.Validate,
                    ErrorCode.SchemaMismatch,
                    "Snapshot content set hash does not match the expected content set hash.",
                    "Snapshot='" + header.ContentSetHash + "'; Expected='" + options.ExpectedContentSetHash + "'.");
            }

            if (!options.RequireDeterminismProfileMatch)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(_coordinator._determinismProfile))
            {
                return Failure(
                    RestorePhase.Validate,
                    ErrorCode.ValidationFailed,
                    "Determinism profile match is required but no supported determinism profile is configured.");
            }

            if (!string.Equals(header.DeterminismProfile, _coordinator._determinismProfile, StringComparison.Ordinal))
            {
                return Failure(
                    RestorePhase.Validate,
                    ErrorCode.SchemaMismatch,
                    "Snapshot determinism profile does not match the supported determinism profile.",
                    "Snapshot='" + header.DeterminismProfile + "'; Supported='" + _coordinator._determinismProfile + "'.");
            }

            return null;
        }

        private bool TryOrderParticipants(
            out List<OrderedParticipant> ordered,
            out GsrError error)
        {
            ordered = new List<OrderedParticipant>();
            error = default;

            IReadOnlyList<ISnapshotParticipant> rawParticipants;
            if (_coordinator._participantRegistry is not null)
            {
                try
                {
                    rawParticipants = _coordinator._participantRegistry.EnumerateOrdered();
                }
                catch (Exception exception)
                {
                    error = new GsrError(
                        ErrorCode.InternalError,
                        "Snapshot participant registry threw while enumerating ordered participants.",
                        FormatException(exception));
                    return false;
                }

                if (rawParticipants is null)
                {
                    error = new GsrError(
                        ErrorCode.InternalError,
                        "Snapshot participant registry returned a null participant list.");
                    return false;
                }
            }
            else
            {
                rawParticipants = _coordinator._participants;
            }

            HashSet<string> participantIds = new(StringComparer.Ordinal);
            for (int index = 0; index < rawParticipants.Count; index++)
            {
                ISnapshotParticipant? participant = rawParticipants[index];
                if (participant is null)
                {
                    error = new GsrError(
                        ErrorCode.InvalidArgument,
                        "Snapshot participant list contains a null participant.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                    return false;
                }

                string participantId;
                int captureOrder;
                try
                {
                    participantId = participant.ParticipantId;
                    captureOrder = participant.CaptureOrder;
                }
                catch (Exception exception)
                {
                    error = new GsrError(
                        ErrorCode.InternalError,
                        "Snapshot participant metadata access threw an unexpected exception.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Index={index}; Exception={FormatException(exception)}"));
                    return false;
                }

                if (string.IsNullOrWhiteSpace(participantId))
                {
                    error = new GsrError(
                        ErrorCode.ValidationFailed,
                        "Snapshot participant identifier is empty.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                    return false;
                }

                if (captureOrder < 0)
                {
                    error = new GsrError(
                        ErrorCode.ValidationFailed,
                        "Snapshot participant capture order must be non-negative.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"ParticipantId='{participantId}'; CaptureOrder={captureOrder}."));
                    return false;
                }

                if (!participantIds.Add(participantId))
                {
                    error = new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Snapshot participant identifier is duplicated.",
                        "ParticipantId='" + participantId + "'.");
                    return false;
                }

                ordered.Add(new OrderedParticipant(captureOrder, participantId, participant));
            }

            ordered.Sort(static (left, right) =>
            {
                int orderComparison = left.CaptureOrder.CompareTo(right.CaptureOrder);
                return orderComparison != 0
                    ? orderComparison
                    : string.CompareOrdinal(left.ParticipantId, right.ParticipantId);
            });
            return true;
        }

        private bool TryOrderHooks(out List<OrderedHook> ordered, out GsrError error)
        {
            ordered = new List<OrderedHook>();
            error = default;
            HashSet<string> hookIds = new(StringComparer.Ordinal);
            for (int index = 0; index < _coordinator._hooks.Length; index++)
            {
                IRestoreHook? hook = _coordinator._hooks[index];
                if (hook is null)
                {
                    error = new GsrError(
                        ErrorCode.InvalidArgument,
                        "Restore hook list contains a null hook.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                    return false;
                }

                string hookId;
                int order;
                RestoreHookStage stage;
                try
                {
                    hookId = hook.HookId;
                    order = hook.Order;
                    stage = hook.Stage;
                }
                catch (Exception exception)
                {
                    error = new GsrError(
                        ErrorCode.InternalError,
                        "Restore hook metadata access threw an unexpected exception.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Index={index}; Exception={FormatException(exception)}"));
                    return false;
                }

                if (string.IsNullOrWhiteSpace(hookId))
                {
                    error = new GsrError(
                        ErrorCode.ValidationFailed,
                        "Restore hook identifier is empty.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                    return false;
                }

                if (order < 0)
                {
                    error = new GsrError(
                        ErrorCode.ValidationFailed,
                        "Restore hook order must be non-negative.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"HookId='{hookId}'; Order={order}."));
                    return false;
                }

                if (!IsDefinedHookStage(stage))
                {
                    error = new GsrError(
                        ErrorCode.ValidationFailed,
                        "Restore hook stage is not defined.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"HookId='{hookId}'; Stage={(byte)stage}."));
                    return false;
                }

                if (!hookIds.Add(hookId))
                {
                    error = new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Restore hook identifier is duplicated.",
                        "HookId='" + hookId + "'.");
                    return false;
                }

                ordered.Add(new OrderedHook(stage, order, hookId, hook));
            }

            ordered.Sort(static (left, right) =>
            {
                int stageComparison = ((byte)left.Stage).CompareTo((byte)right.Stage);
                if (stageComparison != 0)
                {
                    return stageComparison;
                }

                int orderComparison = left.Order.CompareTo(right.Order);
                return orderComparison != 0
                    ? orderComparison
                    : string.CompareOrdinal(left.HookId, right.HookId);
            });
            return true;
        }

        private RestoreFailure? TryMigrate(
            SnapshotHeader header,
            SnapshotManifest manifest,
            RestoreOptions options,
            List<OrderedParticipant> participants,
            out SnapshotChunk[] knownChunks,
            out Dictionary<string, IReadOnlyList<SnapshotChunk>> chunksByParticipant,
            out string postMigrationAggregateChecksum)
        {
            knownChunks = Array.Empty<SnapshotChunk>();
            chunksByParticipant = new Dictionary<string, IReadOnlyList<SnapshotChunk>>(StringComparer.Ordinal);
            postMigrationAggregateChecksum = string.Empty;

            SnapshotChunk[] originalChunks = new SnapshotChunk[manifest.Chunks.Count];
            for (int index = 0; index < manifest.Chunks.Count; index++)
            {
                originalChunks[index] = manifest.Chunks[index];
            }

            Array.Sort(originalChunks, CompareChunks);

            HashSet<string> participantIds = new(StringComparer.Ordinal);
            for (int index = 0; index < participants.Count; index++)
            {
                participantIds.Add(participants[index].ParticipantId);
            }

            List<SnapshotChunk> allNormalizedChunks = new(originalChunks.Length);
            List<SnapshotChunk> knownList = new(originalChunks.Length);
            Dictionary<string, List<SnapshotChunk>> grouped = new(StringComparer.Ordinal);

            for (int index = 0; index < originalChunks.Length; index++)
            {
                SnapshotChunk chunk = originalChunks[index];
                bool participantFound = participantIds.Contains(chunk.OwnerModuleId);

                Result<int> targetResult;
                try
                {
                    targetResult = _coordinator._migrationCatalog.ResolveTargetVersion(chunk.Schema);
                }
                catch (Exception exception)
                {
                    return Failure(
                        RestorePhase.Migrate,
                        ErrorCode.InternalError,
                        "Snapshot migration catalog threw while resolving a target schema version.",
                        FormatException(exception),
                        chunk.OwnerModuleId,
                        chunk.ChunkId,
                        chunk.Schema);
                }

                if (!targetResult.IsSuccess)
                {
                    if (targetResult.Error.Code == ErrorCode.NotFound)
                    {
                        if (chunk.Required)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.SchemaMismatch,
                                "Required snapshot chunk uses an unknown schema.",
                                "SchemaVersion=" + chunk.SchemaVersion.ToString(CultureInfo.InvariantCulture) + ".",
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        RestoreFailure? preserveFailure = PreserveUnknownOptionalChunk(
                            chunk,
                            options,
                            allNormalizedChunks);
                        if (preserveFailure is not null)
                        {
                            return preserveFailure;
                        }

                        continue;
                    }

                    GsrError targetError = NormalizeError(
                        targetResult.Error,
                        "Snapshot schema target version resolution failed.");
                    return Failure(
                        RestorePhase.Migrate,
                        targetError,
                        chunk.OwnerModuleId,
                        chunk.ChunkId,
                        chunk.Schema);
                }

                if (!participantFound)
                {
                    if (chunk.Required)
                    {
                        return Failure(
                            RestorePhase.Migrate,
                            ErrorCode.NotFound,
                            "Required snapshot chunk has no registered restore participant.",
                            "OwnerModuleId='" + chunk.OwnerModuleId + "'.",
                            chunk.OwnerModuleId,
                            chunk.ChunkId,
                            chunk.Schema);
                    }

                    RestoreFailure? preserveFailure = PreserveUnknownOptionalChunk(
                        chunk,
                        options,
                        allNormalizedChunks);
                    if (preserveFailure is not null)
                    {
                        return preserveFailure;
                    }

                    continue;
                }

                int targetVersion = targetResult.Value;
                if (targetVersion <= 0)
                {
                    return Failure(
                        RestorePhase.Migrate,
                        ErrorCode.ValidationFailed,
                        "Snapshot schema target version must be positive.",
                        "TargetVersion=" + targetVersion.ToString(CultureInfo.InvariantCulture) + ".",
                        chunk.OwnerModuleId,
                        chunk.ChunkId,
                        chunk.Schema);
                }

                if (chunk.SchemaVersion > targetVersion)
                {
                    return Failure(
                        RestorePhase.Migrate,
                        ErrorCode.SchemaMismatch,
                        "Snapshot chunk schema version is newer than the supported target version.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"SnapshotVersion={chunk.SchemaVersion}; TargetVersion={targetVersion}."),
                        chunk.OwnerModuleId,
                        chunk.ChunkId,
                        chunk.Schema);
                }

                SnapshotChunk migratedChunk;
                if (chunk.SchemaVersion < targetVersion)
                {
                    byte[] payload = chunk.Payload.ToArray();
                    int currentVersion = chunk.SchemaVersion;
                    while (currentVersion < targetVersion)
                    {
                        Result<IMigrationStep> stepResult;
                        try
                        {
                            stepResult = _coordinator._migrationCatalog.ResolveStep(chunk.Schema, currentVersion);
                        }
                        catch (Exception exception)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.InternalError,
                                "Snapshot migration catalog threw while resolving a migration step.",
                                FormatException(exception),
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        if (!stepResult.IsSuccess)
                        {
                            GsrError stepError = stepResult.Error;
                            if (stepError.Code is ErrorCode.NotFound or ErrorCode.MigrationMissing)
                            {
                                stepError = new GsrError(
                                    ErrorCode.MigrationMissing,
                                    "Snapshot schema migration step is missing.",
                                    string.Create(
                                        CultureInfo.InvariantCulture,
                                        $"Schema='{chunk.Schema.Value}'; FromVersion={currentVersion}; ToVersion={currentVersion + 1}."));
                            }
                            else
                            {
                                stepError = NormalizeError(stepError, "Snapshot migration step resolution failed.");
                            }

                            return Failure(
                                RestorePhase.Migrate,
                                stepError,
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        IMigrationStep? step = stepResult.Value;
                        if (step is null)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.MigrationMissing,
                                "Snapshot migration catalog returned a null migration step.",
                                string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"Schema='{chunk.Schema.Value}'; FromVersion={currentVersion}."),
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        SchemaId stepSchema;
                        int stepFrom;
                        int stepTo;
                        try
                        {
                            stepSchema = step.Schema;
                            stepFrom = step.FromVersion;
                            stepTo = step.ToVersion;
                        }
                        catch (Exception exception)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.InternalError,
                                "Snapshot migration step metadata access threw an unexpected exception.",
                                FormatException(exception),
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        if (stepSchema != chunk.Schema ||
                            stepFrom != currentVersion ||
                            stepTo != currentVersion + 1)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.SchemaMismatch,
                                "Snapshot migration step metadata does not match the requested schema transition.",
                                string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"RequestedSchema='{chunk.Schema.Value}'; RequestedFrom={currentVersion}; " +
                                    $"StepSchema='{stepSchema.Value}'; StepFrom={stepFrom}; StepTo={stepTo}."),
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        Result<ReadOnlyMemory<byte>> migrateResult;
                        try
                        {
                            migrateResult = step.Migrate(new ReadOnlyMemory<byte>(payload));
                        }
                        catch (Exception exception)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.InternalError,
                                "Snapshot migration step threw an unexpected exception.",
                                string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"Schema='{chunk.Schema.Value}'; FromVersion={currentVersion}; Exception={FormatException(exception)}"),
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        if (!migrateResult.IsSuccess)
                        {
                            GsrError migrateError = NormalizeError(
                                migrateResult.Error,
                                "Snapshot migration step failed.");
                            return Failure(
                                RestorePhase.Migrate,
                                migrateError,
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        if (migrateResult.Value.IsEmpty)
                        {
                            return Failure(
                                RestorePhase.Migrate,
                                ErrorCode.ValidationFailed,
                                "Snapshot migration step produced an empty payload.",
                                string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"Schema='{chunk.Schema.Value}'; FromVersion={currentVersion}; ToVersion={currentVersion + 1}."),
                                chunk.OwnerModuleId,
                                chunk.ChunkId,
                                chunk.Schema);
                        }

                        payload = migrateResult.Value.ToArray();
                        currentVersion++;
                    }

                    string migratedChecksum = SnapshotChecksum.ComputeChunkChecksum(payload);
                    migratedChunk = new SnapshotChunk(
                        chunk.ChunkId,
                        chunk.Schema,
                        targetVersion,
                        chunk.OwnerModuleId,
                        chunk.Required,
                        new ReadOnlyMemory<byte>(payload),
                        migratedChecksum);
                    if (!SnapshotChecksum.MatchesChunkChecksum(migratedChunk.Payload.Span, migratedChunk.Checksum))
                    {
                        return Failure(
                            RestorePhase.Migrate,
                            ErrorCode.CorruptData,
                            "Post-migration snapshot chunk checksum verification failed.",
                            null,
                            chunk.OwnerModuleId,
                            chunk.ChunkId,
                            chunk.Schema);
                    }
                }
                else
                {
                    byte[] frozenPayload = chunk.Payload.ToArray();
                    if (!SnapshotChecksum.MatchesChunkChecksum(frozenPayload, chunk.Checksum))
                    {
                        return Failure(
                            RestorePhase.Migrate,
                            ErrorCode.CorruptData,
                            "Snapshot chunk checksum verification failed after migration normalization.",
                            null,
                            chunk.OwnerModuleId,
                            chunk.ChunkId,
                            chunk.Schema);
                    }

                    migratedChunk = new SnapshotChunk(
                        chunk.ChunkId,
                        chunk.Schema,
                        chunk.SchemaVersion,
                        chunk.OwnerModuleId,
                        chunk.Required,
                        new ReadOnlyMemory<byte>(frozenPayload),
                        chunk.Checksum);
                }

                allNormalizedChunks.Add(migratedChunk);
                knownList.Add(migratedChunk);
                if (!grouped.TryGetValue(chunk.OwnerModuleId, out List<SnapshotChunk>? participantChunks))
                {
                    participantChunks = new List<SnapshotChunk>();
                    grouped.Add(chunk.OwnerModuleId, participantChunks);
                }

                participantChunks.Add(migratedChunk);
            }

            for (int index = 0; index < participants.Count; index++)
            {
                OrderedParticipant participant = participants[index];
                if (grouped.TryGetValue(participant.ParticipantId, out List<SnapshotChunk>? participantChunks))
                {
                    participantChunks.Sort(CompareChunks);
                    chunksByParticipant.Add(participant.ParticipantId, Array.AsReadOnly(participantChunks.ToArray()));
                }
                else
                {
                    chunksByParticipant.Add(participant.ParticipantId, Array.Empty<SnapshotChunk>());
                }
            }

            knownList.Sort(CompareChunks);
            knownChunks = knownList.ToArray();

            allNormalizedChunks.Sort(CompareChunks);
            IReadOnlyList<SnapshotChunk> normalizedReadOnly = Array.AsReadOnly(allNormalizedChunks.ToArray());
            string aggregateChecksum = SnapshotChecksum.ComputeAggregateChecksum(header, normalizedReadOnly);
            if (!SnapshotChecksum.MatchesAggregateChecksum(header, normalizedReadOnly, aggregateChecksum))
            {
                return Failure(
                    RestorePhase.Migrate,
                    ErrorCode.CorruptData,
                    "Post-migration snapshot aggregate checksum verification failed.");
            }

            postMigrationAggregateChecksum = aggregateChecksum;
            return null;
        }

        private RestoreFailure? PreserveUnknownOptionalChunk(
            SnapshotChunk chunk,
            RestoreOptions options,
            List<SnapshotChunk> allNormalizedChunks)
        {
            if (!options.PreserveUnknownOptionalChunks)
            {
                return Failure(
                    RestorePhase.Migrate,
                    ErrorCode.SchemaMismatch,
                    "Unknown optional snapshot chunk cannot be preserved because PreserveUnknownOptionalChunks is false.",
                    "OwnerModuleId='" + chunk.OwnerModuleId + "'.",
                    chunk.OwnerModuleId,
                    chunk.ChunkId,
                    chunk.Schema);
            }

            byte[] rawPayload = chunk.Payload.ToArray();
            if (!SnapshotChecksum.MatchesChunkChecksum(rawPayload, chunk.Checksum))
            {
                return Failure(
                    RestorePhase.Migrate,
                    ErrorCode.CorruptData,
                    "Preserved optional snapshot chunk checksum does not match its payload.",
                    "SchemaVersion=" + chunk.SchemaVersion.ToString(CultureInfo.InvariantCulture) + ".",
                    chunk.OwnerModuleId,
                    chunk.ChunkId,
                    chunk.Schema);
            }

            _opaqueRecords.Add(new OpaqueRecord(
                chunk.Schema,
                chunk.SchemaVersion,
                chunk.OwnerModuleId,
                null,
                false,
                new ReadOnlyMemory<byte>(rawPayload),
                chunk.Checksum));
            allNormalizedChunks.Add(new SnapshotChunk(
                chunk.ChunkId,
                chunk.Schema,
                chunk.SchemaVersion,
                chunk.OwnerModuleId,
                chunk.Required,
                new ReadOnlyMemory<byte>(rawPayload),
                chunk.Checksum));
            return null;
        }

        private static ulong ComputeStagingEpoch(ISimulationWorld? previousWorld)
        {
            if (previousWorld is null)
            {
                return 1;
            }

            ulong previousEpoch = previousWorld.Epoch;
            if (previousEpoch == ulong.MaxValue)
            {
                throw new OverflowException("World epoch cannot be incremented beyond UInt64.MaxValue.");
            }

            return previousEpoch + 1;
        }

        private RestoreFailure? CreateStagingWorld(
            SnapshotHeader header,
            SnapshotContext snapshotContext,
            ulong stagingEpoch,
            out ISimulationWorld staging)
        {
            staging = null!;
            StagingWorldRequest request = new(header.WorldId, stagingEpoch, header, snapshotContext);
            Result<ISimulationWorld> createResult;
            try
            {
                createResult = _coordinator._stagingWorldFactory.CreateStaging(in request);
            }
            catch (Exception exception)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.InternalError,
                    "Staging world factory threw an unexpected exception.",
                    FormatException(exception));
            }

            if (!createResult.IsSuccess)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    NormalizeError(createResult.Error, "Staging world creation failed."));
            }

            ISimulationWorld? createdWorld = createResult.Value;
            if (createdWorld is null)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.InternalError,
                    "Staging world factory returned a null world.");
            }

            _staging = createdWorld;
            WorldId worldId;
            ulong epoch;
            WorldState state;
            try
            {
                worldId = createdWorld.Id;
                epoch = createdWorld.Epoch;
                state = createdWorld.State;
            }
            catch (Exception exception)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.InternalError,
                    "Staging world identity or state access threw an unexpected exception.",
                    FormatException(exception));
            }

            if (worldId != header.WorldId)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.ValidationFailed,
                    "Staging world identifier does not match the snapshot world identifier.",
                    "Expected='" + FormatWorldId(header.WorldId) + "'; Actual='" + FormatWorldId(worldId) + "'.");
            }

            if (epoch == 0 || epoch != stagingEpoch)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.ValidationFailed,
                    "Staging world epoch is not the requested fresh non-zero epoch.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Expected={stagingEpoch}; Actual={epoch}."));
            }

            if (state == WorldState.Created)
            {
                Result<Unit> configureResult;
                try
                {
                    configureResult = createdWorld.Configure();
                }
                catch (Exception exception)
                {
                    return Failure(
                        RestorePhase.StagingCreate,
                        ErrorCode.InternalError,
                        "Staging world Configure threw an unexpected exception.",
                        FormatException(exception));
                }

                if (!configureResult.IsSuccess)
                {
                    return Failure(
                        RestorePhase.StagingCreate,
                        NormalizeError(configureResult.Error, "Staging world configuration failed."));
                }

                try
                {
                    state = createdWorld.State;
                }
                catch (Exception exception)
                {
                    return Failure(
                        RestorePhase.StagingCreate,
                        ErrorCode.InternalError,
                        "Staging world state access threw an unexpected exception.",
                        FormatException(exception));
                }

                if (state != WorldState.Configured)
                {
                    return Failure(
                        RestorePhase.StagingCreate,
                        ErrorCode.InvalidState,
                        "Staging world Configure did not leave the world Configured.",
                        "State=" + state.ToString() + ".");
                }
            }
            else if (state != WorldState.Configured)
            {
                return Failure(
                    RestorePhase.StagingCreate,
                    ErrorCode.InvalidState,
                    "Staging world must be Created or Configured before restore begins.",
                    "State=" + state.ToString() + ".");
            }

            staging = createdWorld;
            return null;
        }

        private static string FormatWorldId(WorldId worldId)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{worldId.High:x16}:{worldId.Low:x16}");
        }

        private RestoreFailure? ExecuteHooks(
            RestoreHookContext context,
            RestoreHookStage stage,
            List<OrderedHook> hooks)
        {
            for (int index = 0; index < hooks.Count; index++)
            {
                OrderedHook hook = hooks[index];
                if (hook.Stage != stage)
                {
                    continue;
                }

                Result<Unit> result;
                try
                {
                    result = hook.Hook.Execute(in context);
                }
                catch (Exception exception)
                {
                    return Failure(
                        context.Phase,
                        ErrorCode.InternalError,
                        "Restore hook threw an unexpected exception.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"HookId='{hook.HookId}'; Stage={stage}; Exception={FormatException(exception)}"));
                }

                if (!result.IsSuccess)
                {
                    GsrError error = NormalizeError(result.Error, "Restore hook failed.");
                    return Failure(
                        context.Phase,
                        new GsrError(
                            error.Code,
                            error.Message,
                            AppendDetail(
                                error.Detail,
                                string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"HookId='{hook.HookId}'; Stage={stage}."))));
                }

                RestoreFailure? stagingStateFailure = EnsureStagingConfigured(context.Phase);
                if (stagingStateFailure is not null)
                {
                    return stagingStateFailure;
                }
            }

            return null;
        }

        private RestoreFailure? ApplyIntegrityReport(RestoreIntegrityReport report)
        {
            for (int index = 0; index < report.MissingReferences.Count; index++)
            {
                RestoreMissingReference? finding = report.MissingReferences[index];
                if (finding is null)
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.InternalError,
                        "Restore integrity report contains a null missing reference.");
                }

                if (finding.Reference is null && finding.Definition is null)
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.ValidationFailed,
                        "Restore missing reference finding has neither an object nor a definition reference.");
                }

                if (!IsDefinedMissingReferencePolicy(finding.Policy))
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.ValidationFailed,
                        "Restore missing reference policy is not defined.",
                        "Policy=" + finding.Policy.ToString() + ".");
                }

                if (finding.Policy == MissingReferencePolicy.Reject)
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.NotFound,
                        "Restore rejected a missing reference.",
                        FormatMissingReference(finding));
                }

                _missingReferences.Add(finding);
                _diagnostics.Add(new RestoreDiagnostic(
                    RestorePhase.PhaseB,
                    ErrorCode.NotFound,
                    "Missing reference allowed by restore policy.",
                    FormatMissingReference(finding)));
            }

            for (int index = 0; index < report.Orphans.Count; index++)
            {
                RestoreOrphanFinding? finding = report.Orphans[index];
                if (finding is null)
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.InternalError,
                        "Restore integrity report contains a null orphan finding.");
                }

                if (!IsDefinedOrphanKind(finding.Kind))
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.ValidationFailed,
                        "Restore orphan kind is not defined.",
                        "Kind=" + finding.Kind.ToString() + ".");
                }

                if (!IsDefinedOrphanPolicy(finding.Policy))
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.ValidationFailed,
                        "Restore orphan policy is not defined.",
                        "Kind=" + finding.Kind.ToString() + "; Policy=" + finding.Policy.ToString() + ".");
                }

                if (finding.Policy == RestoreOrphanPolicy.Reject)
                {
                    return Failure(
                        RestorePhase.PhaseB,
                        ErrorCode.NotFound,
                        "Restore rejected an orphan " + finding.Kind.ToString() + ".",
                        FormatOrphanFinding(finding));
                }

                _orphanFindings.Add(finding);
                _diagnostics.Add(new RestoreDiagnostic(
                    RestorePhase.PhaseB,
                    ErrorCode.NotFound,
                    "Orphan " + finding.Kind.ToString() + " allowed by restore policy.",
                    FormatOrphanFinding(finding)));
            }

            return null;
        }

        private RestoreFailure? EnsureStagingConfigured(RestorePhase phase, string? participantId = null)
        {
            if (_staging is null)
            {
                return Failure(
                    phase,
                    ErrorCode.InternalError,
                    "Staging world is not available.",
                    null,
                    participantId);
            }

            WorldState state;
            try
            {
                state = _staging.State;
            }
            catch (Exception exception)
            {
                return Failure(
                    phase,
                    ErrorCode.InternalError,
                    "Staging world state access threw an unexpected exception.",
                    FormatException(exception),
                    participantId);
            }

            if (state != WorldState.Configured)
            {
                return Failure(
                    phase,
                    ErrorCode.CoreInvariantViolation,
                    "Staging world left the Configured state before activation.",
                    "State=" + state.ToString() + ".",
                    participantId);
            }

            return null;
        }

        private WorldRestoreReport ActivateAndSwap(
            ISimulationWorld? previousWorld,
            ISimulationWorld staging)
        {
            Result<Unit> initializeResult;
            try
            {
                initializeResult = staging.Initialize();
            }
            catch (Exception exception)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    ErrorCode.InternalError,
                    "Staging world Initialize threw an unexpected exception.",
                    FormatException(exception)));
            }

            if (!initializeResult.IsSuccess)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    NormalizeError(initializeResult.Error, "Staging world activation failed.")));
            }

            WorldState activeState;
            try
            {
                activeState = staging.State;
            }
            catch (Exception exception)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    ErrorCode.InternalError,
                    "Staging world state access threw an unexpected exception after Initialize.",
                    FormatException(exception)));
            }

            if (activeState != WorldState.Active)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    ErrorCode.InvalidState,
                    "Staging world Initialize did not leave the world Active.",
                    "State=" + activeState.ToString() + "."));
            }

            Result<WorldSwapResult> swapResult;
            try
            {
                swapResult = _coordinator._hostSlot.ActivateAndSwap(new WorldSwapRequest(previousWorld, staging));
            }
            catch (Exception exception)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    ErrorCode.InternalError,
                    "Host world swap threw an unexpected exception.",
                    FormatException(exception)));
            }

            if (!swapResult.IsSuccess)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    NormalizeError(swapResult.Error, "Host world swap failed.")));
            }

            WorldSwapResult? swap = swapResult.Value;
            if (swap is null)
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    ErrorCode.InternalError,
                    "Host world swap returned a null result."));
            }

            if (!ReferenceEquals(swap.ActiveWorld, staging))
            {
                return Fail(Failure(
                    RestorePhase.Activated,
                    ErrorCode.CoreInvariantViolation,
                    "Host world swap did not activate the staging world."));
            }

            ISimulationWorld? previous = swap.PreviousWorld ?? previousWorld;
            _staging = null;
            if (previous is not null && !ReferenceEquals(previous, staging))
            {
                try
                {
                    previous.Dispose();
                }
                catch (Exception exception)
                {
                    _diagnostics.Add(new RestoreDiagnostic(
                        RestorePhase.Activated,
                        ErrorCode.InternalError,
                        "Previous active world Dispose threw after atomic swap.",
                        FormatException(exception)));
                }
            }

            return new WorldRestoreReport(
                _header!.WorldId,
                RestorePhase.Activated,
                true,
                null,
                Freeze(_diagnostics),
                _opaqueRecordsSnapshot,
                Freeze(_missingReferences),
                Freeze(_orphanFindings),
                _postMigrationAggregateChecksum,
                staging);
        }

        private static RestoreFailure Failure(
            RestorePhase phase,
            ErrorCode code,
            string message,
            string? detail = null,
            string? participantId = null,
            SnapshotChunkId? chunkId = null,
            SchemaId? schema = null)
        {
            return new RestoreFailure(
                phase,
                new GsrError(code, message, detail),
                participantId,
                chunkId,
                schema);
        }

        private static RestoreFailure Failure(
            RestorePhase phase,
            GsrError error,
            string? participantId = null,
            SnapshotChunkId? chunkId = null,
            SchemaId? schema = null)
        {
            return new RestoreFailure(phase, error, participantId, chunkId, schema);
        }

        private WorldRestoreReport Fail(RestoreFailure failure)
        {
            GsrError normalized = NormalizeError(failure.Error, "Snapshot restore failed.");
            GsrError annotated = new(
                normalized.Code,
                normalized.Message,
                AppendDetail(
                    normalized.Detail,
                    FormatLocation(
                        failure.Phase,
                        failure.ParticipantId,
                        failure.ChunkId,
                        failure.Schema)));
            GsrError disposed = DisposeStagingAfterFailure(annotated, failure.Phase);
            return new WorldRestoreReport(
                _header is null ? default : _header.WorldId,
                RestorePhase.Failed,
                false,
                failure with { Error = disposed },
                Freeze(_diagnostics),
                _opaqueRecordsSnapshot,
                Freeze(_missingReferences),
                Freeze(_orphanFindings),
                _postMigrationAggregateChecksum,
                null);
        }

        private GsrError DisposeStagingAfterFailure(GsrError error, RestorePhase phase)
        {
            ISimulationWorld? staging = _staging;
            _staging = null;
            if (staging is null)
            {
                return error;
            }

            try
            {
                staging.Dispose();
            }
            catch (Exception exception)
            {
                string formatted = FormatException(exception);
                _diagnostics.Add(new RestoreDiagnostic(
                    phase,
                    ErrorCode.InternalError,
                    "Staging world Dispose threw after restore failure.",
                    formatted));
                return new GsrError(
                    error.Code,
                    error.Message,
                    AppendDetail(error.Detail, "Staging dispose failed: " + formatted));
            }

            return error;
        }

        private static string FormatLocation(
            RestorePhase phase,
            string? participantId,
            SnapshotChunkId? chunkId,
            SchemaId? schema)
        {
            List<string> parts = new() { "Phase=" + phase.ToString() };
            if (participantId is not null)
            {
                parts.Add("ParticipantId='" + participantId + "'");
            }

            if (chunkId is SnapshotChunkId id)
            {
                parts.Add("ChunkId='" + id.Value + "'");
            }

            if (schema is SchemaId schemaId)
            {
                parts.Add("Schema='" + schemaId.Value + "'");
            }

            return string.Join("; ", parts) + ".";
        }
    }
}
