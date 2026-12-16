using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Diagnostics.Contracts;
using Gsr.Diagnostics.Runtime;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Definitions;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Objects;
using Gsr.Runtime.Random;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;

namespace Gsr.Host.Headless;

/// <summary>
/// Stable CLI and operation exit codes for the headless host. Zero is success; configuration and usage errors are
/// distinct from runtime faults and persistence failures so scripts can react deterministically.
/// </summary>
public enum HeadlessExitCode : int
{
    Success = 0,
    ConfigurationError = 2,
    UsageError = 3,
    WorldFaulted = 4,
    RuntimeError = 5,
    SnapshotError = 6,
    RestoreError = 7,
    Cancelled = 130,
}

/// <summary>One requested mod package load/activation entry applied at startup.</summary>
public sealed record HeadlessModRequest(string ModId, string Version);

/// <summary>
/// Strongly typed headless host composition options. WorldId is deterministically derived from the trimmed
/// <see cref="WorldName"/> and <see cref="Seed"/> unless an explicit non-empty <see cref="WorldId"/> is supplied.
/// No option reads wall-clock time, process identity, environment variables, or nondeterministic random sources.
/// </summary>
public sealed record HeadlessHostOptions
{
    /// <summary>Stable logical world name used for deterministic identity derivation.</summary>
    public string WorldName { get; init; } = "default";

    /// <summary>Optional explicit world identity. When null, the identity is derived from name and seed.</summary>
    public WorldId? WorldId { get; init; }

    /// <summary>Deterministic world seed stored in the world and used by the world RNG service.</summary>
    public ulong Seed { get; init; } = 1;

    /// <summary>Initial world runtime epoch for a freshly created world. Must be non-zero.</summary>
    public ulong Epoch { get; init; } = 1;

    /// <summary>Maximum ticks accepted by a single <see cref="HeadlessHost.RunTicks"/> call.</summary>
    public int MaxTicks { get; init; } = 1_000_000;

    /// <summary>World causal round budget (1..8).</summary>
    public int MaxCausalRounds { get; init; } = 8;

    /// <summary>Per-tick event budget forwarded to the world runner.</summary>
    public int MaxEventsPerTick { get; init; } = 100_000;

    /// <summary>Per-tick command budget forwarded to the world runner.</summary>
    public int MaxCommandsPerTick { get; init; } = 100_000;

    /// <summary>Hard pending-event queue capacity for the world.</summary>
    public int EventQueueCapacity { get; init; } = 100_000;

    /// <summary>Root directory for atomic snapshot files.</summary>
    public string SnapshotDirectory { get; init; } = "gsr-snapshots";

    /// <summary>Runtime version written to and validated against snapshot headers.</summary>
    public string RuntimeVersion { get; init; } = "1.0.0";

    /// <summary>Content set hash written to and validated against snapshot headers.</summary>
    public string ContentSetHash { get; init; } = "sha256:gsr-headless-base";

    /// <summary>Determinism profile written to and validated against snapshot headers.</summary>
    public string DeterminismProfile { get; init; } = "gsr.local-deterministic.v1";

    /// <summary>Game time domain used for the default initial state and timer delivery.</summary>
    public TimeDomainId GameTimeDomain { get; init; } = new("gsr.time.game");

    /// <summary>Optional initial time domain states used instead of the default single 1:1 game domain.</summary>
    public IReadOnlyList<TimeDomainState>? InitialTimeDomains { get; init; }

    /// <summary>Optional additional deterministic processors registered into the schedule DAG.</summary>
    public IReadOnlyList<ISimulationProcessor>? ExtraProcessors { get; init; }

    /// <summary>Optional world modules initialized in (InitializationOrder, ModuleId ordinal) order.</summary>
    public IReadOnlyList<IWorldModule>? Modules { get; init; }

    /// <summary>Optional mod package source used when <see cref="ModRequests"/> is non-empty.</summary>
    public IModPackageSource? ModPackageSource { get; init; }

    /// <summary>Optional deterministic L0/L1 mod package load and activation requests.</summary>
    public IReadOnlyList<HeadlessModRequest>? ModRequests { get; init; }

    /// <summary>Optional deterministic snapshot IO fault injector used by diagnostics/fault-injection hosts.</summary>
    public ISnapshotIoFaultInjector? SnapshotFaultInjector { get; init; }

    /// <summary>Optional diagnostics trace sink flushed on host shutdown.</summary>
    public ITraceSink? TraceSink { get; init; }

    /// <summary>Optional metrics exporter flushed on host shutdown.</summary>
    public IMetricsExporter? MetricsExporter { get; init; }

    /// <summary>When true, graceful shutdown attempts a final snapshot while the world is still Active or Paused.</summary>
    public bool SaveOnShutdown { get; init; }

    /// <summary>Validates every option without touching the file system beyond path normalization checks.</summary>
    public Result<Unit> Validate()
    {
        string worldName = string.IsNullOrWhiteSpace(WorldName) ? string.Empty : WorldName.Trim();
        if (worldName.Length == 0)
        {
            return Failure(ErrorCode.ValidationFailed, "WorldName must not be empty.");
        }

        if (worldName.Length > 128 || !IsCanonicalWorldName(worldName))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "WorldName must be at most 128 characters using only ASCII letters, digits, '.', '_' or '-'.");
        }

        if (this.WorldId is { } explicitWorldId && explicitWorldId.IsEmpty)
        {
            return Failure(ErrorCode.ValidationFailed, "WorldId must not be empty when supplied.");
        }

        if (Epoch == 0)
        {
            return Failure(ErrorCode.ValidationFailed, "Epoch must be non-zero.");
        }

        if (MaxTicks <= 0)
        {
            return Failure(ErrorCode.ValidationFailed, "MaxTicks must be positive.");
        }

        if (MaxCausalRounds is < 1 or > 8)
        {
            return Failure(ErrorCode.ValidationFailed, "MaxCausalRounds must be between 1 and 8.");
        }

        if (MaxEventsPerTick <= 0)
        {
            return Failure(ErrorCode.ValidationFailed, "MaxEventsPerTick must be positive.");
        }

        if (MaxCommandsPerTick <= 0)
        {
            return Failure(ErrorCode.ValidationFailed, "MaxCommandsPerTick must be positive.");
        }

        if (EventQueueCapacity <= 0)
        {
            return Failure(ErrorCode.ValidationFailed, "EventQueueCapacity must be positive.");
        }

        if (string.IsNullOrWhiteSpace(SnapshotDirectory))
        {
            return Failure(ErrorCode.ValidationFailed, "SnapshotDirectory must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(RuntimeVersion))
        {
            return Failure(ErrorCode.ValidationFailed, "RuntimeVersion must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(ContentSetHash))
        {
            return Failure(ErrorCode.ValidationFailed, "ContentSetHash must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(DeterminismProfile))
        {
            return Failure(ErrorCode.ValidationFailed, "DeterminismProfile must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(GameTimeDomain.Value))
        {
            return Failure(ErrorCode.ValidationFailed, "GameTimeDomain must not be empty.");
        }

        if (InitialTimeDomains is not null)
        {
            Result<Unit> domainValidation = ValidateInitialTimeDomains(InitialTimeDomains);
            if (!domainValidation.IsSuccess)
            {
                return domainValidation;
            }
        }

        if (ExtraProcessors is not null)
        {
            for (int index = 0; index < ExtraProcessors.Count; index++)
            {
                if (ExtraProcessors[index] is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "ExtraProcessors contains a null entry.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                }
            }
        }

        if (Modules is not null)
        {
            HashSet<string> moduleIds = new(StringComparer.Ordinal);
            for (int index = 0; index < Modules.Count; index++)
            {
                IWorldModule? module = Modules[index];
                if (module is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Modules contains a null entry.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                }

                if (string.IsNullOrWhiteSpace(module.ModuleId))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "World module identifier is empty.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                }

                if (!moduleIds.Add(module.ModuleId))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        "World module identifier is duplicated.",
                        $"ModuleId='{module.ModuleId}'.");
                }
            }
        }

        if (ModRequests is not null)
        {
            if (ModRequests.Count > 0 && ModPackageSource is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "ModPackageSource is required when ModRequests contains entries.");
            }

            for (int index = 0; index < ModRequests.Count; index++)
            {
                HeadlessModRequest? request = ModRequests[index];
                if (request is null ||
                    string.IsNullOrWhiteSpace(request.ModId) ||
                    string.IsNullOrWhiteSpace(request.Version))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Mod request must contain non-empty ModId and Version.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
                }
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ValidateInitialTimeDomains(IReadOnlyList<TimeDomainState> domains)
    {
        if (domains.Count == 0)
        {
            return Failure(ErrorCode.ValidationFailed, "InitialTimeDomains must contain GameTimeDomain when supplied.");
        }

        HashSet<TimeDomainId> seenIds = new();
        bool hasGameDomain = false;
        for (int index = 0; index < domains.Count; index++)
        {
            TimeDomainState? state = domains[index];
            if (state is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "InitialTimeDomains contains a null state.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
            }

            if (string.IsNullOrWhiteSpace(state.Id.Value))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Time domain identifier is empty.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}."));
            }

            if (!seenIds.Add(state.Id))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Time domain identifier is duplicated.",
                    $"TimeDomainId='{state.Id.Value}'.");
            }

            if (state.Id == GameTimeDomain)
            {
                hasGameDomain = true;
            }

            RationalRate rate = state.Rate;
            if (rate.Numerator < 0 || rate.Denominator <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Time domain rate must have a non-negative numerator and positive denominator.",
                    $"TimeDomainId='{state.Id.Value}'.");
            }

            if (state.Remainder < 0 || state.Remainder >= rate.Denominator)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Time domain remainder must be in [0, Rate.Denominator).",
                    $"TimeDomainId='{state.Id.Value}'.");
            }

            if (state.PausePolicy is not (TimeDomainPausePolicy.Freeze or TimeDomainPausePolicy.Continue))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Time domain pause policy is not defined.",
                    $"TimeDomainId='{state.Id.Value}'.");
            }
        }

        if (!hasGameDomain)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "InitialTimeDomains must include GameTimeDomain.",
                $"GameTimeDomain='{GameTimeDomain.Value}'.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool IsCanonicalWorldName(string value)
    {
        foreach (char character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }
}

/// <summary>
/// Deterministic, non-authoritative summary of one headless host at a safe point. StateHash is a SHA-256 digest of
/// the canonical snapshot DTO bytes and excludes diagnostic elapsed time.
/// </summary>
public sealed record HeadlessHostSummary
{
    public WorldId WorldId { get; init; }

    public ulong WorldSeed { get; init; }

    public ulong WorldEpoch { get; init; }

    public WorldState State { get; init; }

    public long CompletedTick { get; init; }

    public string StateHash { get; init; } = string.Empty;

    public long CommandAcceptedCount { get; init; }

    public long CommandRejectedCount { get; init; }

    public long DiagnosticErrorCount { get; init; }

    public bool Faulted { get; init; }

    public GsrError? LastError { get; init; }

    public string RuntimeVersion { get; init; } = string.Empty;

    public string ContentSetHash { get; init; } = string.Empty;

    public string DeterminismProfile { get; init; } = string.Empty;

    public string SnapshotDirectory { get; init; } = string.Empty;

    public long SnapshotSaveCount { get; init; }

    public long SnapshotRestoreCount { get; init; }

    public long? LastSavedTick { get; init; }

    public long? LastRestoredTick { get; init; }

    public string? LastFaultReportPath { get; init; }

    public int LoadedModCount { get; init; }

    /// <summary>Stopwatch elapsed time for the last run operation; diagnostic only, never authoritative.</summary>
    public long DiagnosticElapsedMilliseconds { get; init; }
}

/// <summary>Result of one host operation with an explicit exit code and summary.</summary>
public sealed record HeadlessOperationResult(
    bool Succeeded,
    HeadlessExitCode ExitCode,
    GsrError? Error,
    HeadlessHostSummary Summary);

/// <summary>
/// Headless composition root and simulation driver. It constructs real runtime services, drives
/// <see cref="ISimulationWorld"/> tick advancement in a single logical thread, persists snapshots through
/// <see cref="SnapshotCaptureCoordinator"/> and <see cref="AtomicSnapshotStore"/>, restores through
/// <see cref="StagingWorldRestoreCoordinator"/>, and owns deterministic safe-point lifecycle operations.
/// </summary>
public sealed class HeadlessHost : IDisposable
{
    private readonly object _sync = new();
    private readonly HeadlessHostOptions _options;
    private readonly WorldId _resolvedWorldId;
    private readonly ulong _resolvedEpoch;
    private readonly string _snapshotDirectory;
    private readonly AtomicSnapshotStore _snapshotStore;
    private readonly JsonSnapshotCodec _codec;
    private readonly SnapshotCaptureCoordinator _captureCoordinator;
    private readonly MigrationRegistry _migrationRegistry;
    private readonly TraceBuffer _trace;
    private readonly MetricsAdapter _metrics;

    private IHeadlessWorldSession? _world;
    private ulong _currentWorldSeed;
    private long _lastCompletedTick;
    private string _stateHash = string.Empty;
    private long _commandAcceptedCount;
    private long _commandRejectedCount;
    private long _diagnosticErrorCount;
    private long _snapshotSaveCount;
    private long _snapshotRestoreCount;
    private long _nextSnapshotGeneration;
    private long? _lastSavedTick;
    private long? _lastRestoredTick;
    private string? _lastFaultReportPath;
    private GsrError? _lastError;
    private long _diagnosticElapsedMilliseconds;
    private int _loadedModCount;
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private GsrError? _shutdownFailure;

    private HeadlessHost(
        HeadlessHostOptions options,
        WorldId resolvedWorldId,
        ulong resolvedEpoch,
        string snapshotDirectory,
        AtomicSnapshotStore snapshotStore,
        JsonSnapshotCodec codec,
        SnapshotCaptureCoordinator captureCoordinator,
        MigrationRegistry migrationRegistry,
        TraceBuffer trace,
        MetricsAdapter metrics)
    {
        _options = options;
        _resolvedWorldId = resolvedWorldId;
        _resolvedEpoch = resolvedEpoch;
        _snapshotDirectory = snapshotDirectory;
        _snapshotStore = snapshotStore;
        _codec = codec;
        _captureCoordinator = captureCoordinator;
        _migrationRegistry = migrationRegistry;
        _trace = trace;
        _metrics = metrics;
        _currentWorldSeed = options.Seed;
    }

    /// <summary>Resolved world identity for this host (explicit or deterministically derived).</summary>
    public WorldId WorldId => _resolvedWorldId;

    /// <summary>Current or configured seed; restored worlds expose their persisted seed in the summary.</summary>
    public ulong WorldSeed => _currentWorldSeed;

    /// <summary>True after <see cref="Shutdown"/> or <see cref="Dispose"/> completed.</summary>
    public bool IsDisposed
    {
        get
        {
            lock (_sync)
            {
                return _shutdownComplete;
            }
        }
    }

    /// <summary>
    /// Validates options and constructs the host composition root without starting or loading a world.
    /// </summary>
    public static Result<HeadlessHost> Create(HeadlessHostOptions options)
    {
        if (options is null)
        {
            return Result<HeadlessHost>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "HeadlessHostOptions is null."));
        }

        Result<Unit> validation = options.Validate();
        if (!validation.IsSuccess)
        {
            return Result<HeadlessHost>.Failure(validation.Error);
        }

        Result<WorldId> worldIdResult = options.WorldId is WorldId explicitWorldId
            ? Result<WorldId>.Success(explicitWorldId)
            : HeadlessHostIdentity.DeriveWorldId(options.WorldName.Trim(), options.Seed);
        if (!worldIdResult.IsSuccess)
        {
            return Result<HeadlessHost>.Failure(worldIdResult.Error);
        }

        string snapshotDirectory;
        try
        {
            snapshotDirectory = Path.GetFullPath(options.SnapshotDirectory);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Result<HeadlessHost>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "SnapshotDirectory is not a valid path.",
                exception.GetType().Name + ": " + exception.Message));
        }

        AtomicSnapshotStore store;
        JsonSnapshotCodec codec;
        MigrationRegistry migrationRegistry;
        TraceBuffer trace;
        MetricsAdapter metrics;
        try
        {
            store = new AtomicSnapshotStore(snapshotDirectory, options.SnapshotFaultInjector);
            codec = HeadlessSnapshotCodecFactory.Create();
            migrationRegistry = new MigrationRegistry(MigrationCategory.Dto);
            Result<Unit> targetRegistered = migrationRegistry.RegisterSchema(
                HeadlessHostConstants.HostSnapshotSchema,
                HeadlessHostConstants.HostSnapshotSchemaVersion);
            if (!targetRegistered.IsSuccess)
            {
                return Result<HeadlessHost>.Failure(targetRegistered.Error);
            }

            trace = new TraceBuffer(new TraceBufferOptions { Capacity = 1024 }, options.TraceSink);
            metrics = new MetricsAdapter(new MetricsAdapterOptions(), options.MetricsExporter);
        }
        catch (Exception exception) when (
            exception is ArgumentException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return Result<HeadlessHost>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Headless host composition failed.",
                exception.GetType().Name + ": " + exception.Message));
        }

        SnapshotCaptureCoordinator captureCoordinator = new(store);
        HeadlessHost host = new(
            options,
            worldIdResult.Value,
            options.Epoch,
            snapshotDirectory,
            store,
            codec,
            captureCoordinator,
            migrationRegistry,
            trace,
            metrics);
        return Result<HeadlessHost>.Success(host);
    }

    /// <summary>
    /// Deterministically derives a 128-bit world identity from a canonical world name and seed using SHA-256.
    /// </summary>
    public static Result<WorldId> DeriveWorldId(string worldName, ulong seed)
    {
        return HeadlessHostIdentity.DeriveWorldId(worldName, seed);
    }

    /// <summary>Starts a fresh world using the configured identity, seed, epoch and initial time domains.</summary>
    public HeadlessOperationResult StartNewWorld()
    {
        lock (_sync)
        {
            if (_shutdownComplete)
            {
                return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
            }

            Result<HeadlessWorldRuntime> runtimeResult = HeadlessWorldRuntime.CreateFresh(
                _options,
                _resolvedWorldId,
                _resolvedEpoch);
            if (!runtimeResult.IsSuccess)
            {
                RecordErrorLocked(runtimeResult.Error);
                return Failure(HeadlessExitCode.ConfigurationError, runtimeResult.Error, CurrentStateLocked());
            }

            HeadlessWorldRuntime runtime = runtimeResult.Value;
            HeadlessTickWorldSession session = new(runtime);
            Result<Unit> configured = session.Configure();
            if (!configured.IsSuccess)
            {
                DisposeSessionSafely(session, configured.Error);
                RecordErrorLocked(configured.Error);
                return Failure(HeadlessExitCode.ConfigurationError, configured.Error, CurrentStateLocked());
            }

            Result<Unit> initialized = session.Initialize();
            if (!initialized.IsSuccess)
            {
                DisposeSessionSafely(session, initialized.Error);
                RecordErrorLocked(initialized.Error);
                return Failure(HeadlessExitCode.ConfigurationError, initialized.Error, CurrentStateLocked());
            }

            IHeadlessWorldSession? previous = _world;
            _world = session;
            ResetWorldCountersLocked(runtime.WorldSeed);
            _loadedModCount = runtime.LoadedModCount;
            _stateHash = ComputeStateHashLocked(runtime, session.CompletedTick);
            if (previous is not null)
            {
                DisposePreviousWorldLocked(previous);
            }

            return Success(CurrentStateLocked());
        }
    }

    /// <summary>
    /// Restores the latest snapshot for this world in a staging world and atomically swaps it in. Any failure keeps
    /// the previous active world untouched.
    /// </summary>
    public HeadlessOperationResult RestoreLatest()
    {
        lock (_sync)
        {
            if (_shutdownComplete)
            {
                return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
            }

            Result<SnapshotManifest> latest = _snapshotStore.ReadLatest(_resolvedWorldId);
            if (!latest.IsSuccess)
            {
                RecordErrorLocked(latest.Error);
                return Failure(HeadlessExitCode.RestoreError, latest.Error, CurrentStateLocked());
            }

            HeadlessRestoreSlot restoreSlot = new();
            HeadlessRestoreParticipant participant = new(_options, restoreSlot, _codec);
            HeadlessRestoreStagingFactory factory = new(_options, restoreSlot);
            HeadlessHostWorldSlot slot = new(this);
            StagingRestoreConfiguration configuration = new(
                DeterminismProfile: _options.DeterminismProfile,
                RequiredSchemas: new[] { HeadlessHostConstants.HostSnapshotSchema });
            StagingWorldRestoreCoordinator coordinator = new(
                new ISnapshotParticipant[] { participant },
                factory,
                _migrationRegistry,
                slot,
                configuration);
            RestoreOptions restoreOptions = new(
                PreserveUnknownOptionalChunks: true,
                ExpectedRuntimeVersion: _options.RuntimeVersion,
                ExpectedContentSetHash: _options.ContentSetHash,
                RequireDeterminismProfileMatch: true);
            WorldRestoreReport report = coordinator.RestoreWithReport(latest.Value, restoreOptions);
            if (!report.Succeeded)
            {
                GsrError restoreError = report.Failure?.Error ?? new GsrError(
                    ErrorCode.InternalError,
                    "Snapshot restore failed without a failure diagnostic.");
                RecordErrorLocked(restoreError);
                return Failure(HeadlessExitCode.RestoreError, restoreError, CurrentStateLocked());
            }

            IHeadlessWorldSession? session = _world;
            if (session is null || session.State != WorldState.Active || session.Runtime is null)
            {
                GsrError invariantError = new(
                    ErrorCode.CoreInvariantViolation,
                    "Restore coordinator activated a world that is not an active headless world.");
                RecordErrorLocked(invariantError);
                return Failure(HeadlessExitCode.RestoreError, invariantError, CurrentStateLocked());
            }

            ResetWorldCountersLocked(session.Runtime.WorldSeed);
            _loadedModCount = session.Runtime.LoadedModCount;
            _snapshotRestoreCount = 1;
            _lastRestoredTick = latest.Value.Header.CompletedTick;
            _lastCompletedTick = session.CompletedTick;
            _nextSnapshotGeneration = latest.Value.Header.SnapshotGeneration + 1;
            _diagnosticErrorCount += report.Diagnostics.Count;
            _stateHash = ComputeStateHashLocked(session.Runtime, session.CompletedTick);
            return Success(CurrentStateLocked());
        }
    }

    /// <summary>
    /// Captures and atomically writes the current world state at a safe point. A failed write never changes the
    /// runtime world and never overwrites the previous valid snapshot.
    /// </summary>
    public HeadlessOperationResult SaveSnapshot()
    {
        lock (_sync)
        {
            return SaveSnapshotLocked();
        }
    }

    /// <summary>
    /// Runs at most <paramref name="tickCount"/> ticks. Stops immediately on a faulted world, on a rejected tick,
    /// or on cooperative cancellation at a tick boundary.
    /// </summary>
    public HeadlessOperationResult RunTicks(int tickCount, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return RunTicksLocked(tickCount, cancellationToken);
        }
    }

    /// <summary>
    /// Asynchronous facade over the deterministic synchronous tick loop. The operation completes on the calling
    /// context and creates no background tasks; cancellation is observed at tick boundaries.
    /// </summary>
    public Task<HeadlessOperationResult> RunTicksAsync(int tickCount, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(RunTicks(tickCount, cancellationToken));
    }

    /// <summary>Pauses the active world at a safe point.</summary>
    public HeadlessOperationResult Pause()
    {
        lock (_sync)
        {
            if (_shutdownComplete)
            {
                return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
            }

            IHeadlessWorldSession? session = _world;
            if (session is null)
            {
                GsrError error = InvalidState("No world is active.");
                RecordErrorLocked(error);
                return Failure(HeadlessExitCode.RuntimeError, error, CurrentStateLocked());
            }

            Result<Unit> result = session.Pause();
            if (!result.IsSuccess)
            {
                RecordErrorLocked(result.Error);
                return Failure(HeadlessExitCode.RuntimeError, result.Error, CurrentStateLocked());
            }

            return Success(CurrentStateLocked());
        }
    }

    /// <summary>Resumes a paused world at a safe point.</summary>
    public HeadlessOperationResult Resume()
    {
        lock (_sync)
        {
            if (_shutdownComplete)
            {
                return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
            }

            IHeadlessWorldSession? session = _world;
            if (session is null)
            {
                GsrError error = InvalidState("No world is active.");
                RecordErrorLocked(error);
                return Failure(HeadlessExitCode.RuntimeError, error, CurrentStateLocked());
            }

            Result<Unit> result = session.Resume();
            if (!result.IsSuccess)
            {
                RecordErrorLocked(result.Error);
                return Failure(HeadlessExitCode.RuntimeError, result.Error, CurrentStateLocked());
            }

            return Success(CurrentStateLocked());
        }
    }

    /// <summary>
    /// Requests the active world to begin stopping at a safe point. The call is idempotent; after BeginStop the
    /// world no longer advances ticks and Shutdown releases the remaining resources.
    /// </summary>
    public HeadlessOperationResult BeginStop()
    {
        lock (_sync)
        {
            if (_shutdownComplete)
            {
                return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
            }

            IHeadlessWorldSession? session = _world;
            if (session is null)
            {
                GsrError error = InvalidState("No world is active.");
                RecordErrorLocked(error);
                return Failure(HeadlessExitCode.RuntimeError, error, CurrentStateLocked());
            }

            Result<Unit> result = session.BeginStop();
            if (!result.IsSuccess)
            {
                RecordErrorLocked(result.Error);
                return Failure(HeadlessExitCode.RuntimeError, result.Error, CurrentStateLocked());
            }

            _lastCompletedTick = session.CompletedTick;
            return Success(CurrentStateLocked());
        }
    }

    /// <summary>
    /// Graceful, idempotent shutdown: stops the tick loop boundary, optional final snapshot policy, world
    /// BeginStop/module stop, world disposal, and diagnostics flush. Failures are returned and retained.
    /// </summary>
    public HeadlessOperationResult Shutdown()
    {
        lock (_sync)
        {
            return ShutdownLocked();
        }
    }

    /// <summary>Returns a deterministic summary snapshot and current state hash without mutating the world.</summary>
    public HeadlessHostSummary GetSummary()
    {
        lock (_sync)
        {
            return BuildSummaryLocked(SummaryStateLocked());
        }
    }

    /// <summary>Gracefully shuts down an idempotent host and releases all owned resources.</summary>
    public void Dispose()
    {
        lock (_sync)
        {
            _ = ShutdownLocked();
        }
    }

    internal ISimulationWorld? CurrentWorldForRestore => _world;

    internal Result<WorldSwapResult> ActivateRestoreSwap(WorldSwapRequest request)
    {
        lock (_sync)
        {
            if (request is null)
            {
                return Result<WorldSwapResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "World swap request is null."));
            }

            if (request.StagingWorld is not IHeadlessWorldSession session)
            {
                return Result<WorldSwapResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Staging world is not a headless world session."));
            }

            if (!ReferenceEquals(_world, request.ExpectedCurrentWorld))
            {
                return Result<WorldSwapResult>.Failure(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    "Active world slot changed before the restore swap."));
            }

            IHeadlessWorldSession? previous = _world;
            _world = session;
            return Result<WorldSwapResult>.Success(new WorldSwapResult(previous, session));
        }
    }

    private HeadlessOperationResult SaveSnapshotLocked()
    {
        if (_shutdownComplete)
        {
            return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
        }

        IHeadlessWorldSession? session = _world;
        if (session is null)
        {
            GsrError error = InvalidState("No world is active; snapshot cannot be saved.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.SnapshotError, error, CurrentStateLocked());
        }

        if (session.State is not (WorldState.Active or WorldState.Paused))
        {
            GsrError error = InvalidState(
                "Snapshot can only be saved while the world is Active or Paused.",
                $"State={session.State}.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.SnapshotError, error, CurrentStateLocked());
        }

        HeadlessWorldRuntime? runtime = session.Runtime;
        if (runtime is null)
        {
            GsrError error = new(
                ErrorCode.CoreInvariantViolation,
                "World session has no runtime state to snapshot.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.SnapshotError, error, CurrentStateLocked());
        }

        long completedTick = session.CompletedTick;
        Result<string> hashResult = runtime.TryComputeStateHash(completedTick);
        if (!hashResult.IsSuccess)
        {
            RecordErrorLocked(hashResult.Error);
            return Failure(HeadlessExitCode.SnapshotError, hashResult.Error, CurrentStateLocked());
        }

        long generation = _nextSnapshotGeneration + 1;
        SnapshotContext context = new(
            _resolvedWorldId,
            completedTick,
            generation,
            _options.RuntimeVersion,
            _options.ContentSetHash);
        HeadlessCaptureParticipant participant = new(runtime);
        Result<SnapshotManifest> captured = _captureCoordinator.CaptureAndWrite(
            new ISnapshotParticipant[] { participant },
            context,
            _options.DeterminismProfile,
            new[] { HeadlessHostConstants.HostSnapshotSchema });
        if (!captured.IsSuccess)
        {
            RecordErrorLocked(captured.Error);
            return Failure(HeadlessExitCode.SnapshotError, captured.Error, CurrentStateLocked());
        }

        _nextSnapshotGeneration = generation;
        _snapshotSaveCount++;
        _lastSavedTick = completedTick;
        _stateHash = hashResult.Value;
        return Success(CurrentStateLocked());
    }

    private HeadlessOperationResult RunTicksLocked(int tickCount, CancellationToken cancellationToken)
    {
        if (_shutdownComplete)
        {
            return Failure(HeadlessExitCode.RuntimeError, InvalidState("Host is disposed."), WorldState.Disposed);
        }

        if (tickCount < 0)
        {
            GsrError error = new(ErrorCode.InvalidArgument, "Tick count must be non-negative.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.ConfigurationError, error, CurrentStateLocked());
        }

        if (tickCount > _options.MaxTicks)
        {
            GsrError error = new(
                ErrorCode.BudgetExceeded,
                "Requested tick count exceeds MaxTicks.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Requested={tickCount}; MaxTicks={_options.MaxTicks}."));
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.ConfigurationError, error, CurrentStateLocked());
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return CancelledResultLocked();
        }

        IHeadlessWorldSession? session = _world;
        if (session is null)
        {
            GsrError error = InvalidState("No world is active.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.RuntimeError, error, CurrentStateLocked());
        }

        if (session.State == WorldState.Faulted)
        {
            GsrError error = _lastError ?? new GsrError(
                ErrorCode.InvalidState,
                "World is faulted and cannot advance further ticks.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.WorldFaulted, error, CurrentStateLocked());
        }

        if (tickCount > 0 && session.State != WorldState.Active)
        {
            GsrError error = InvalidState(
                "World must be Active to advance ticks.",
                $"State={session.State}.");
            RecordErrorLocked(error);
            return Failure(HeadlessExitCode.RuntimeError, error, CurrentStateLocked());
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        int completedInCall = 0;
        for (int index = 0; index < tickCount; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                stopwatch.Stop();
                _diagnosticElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                UpdateStateHashAfterRunLocked(session);
                return CancelledResultLocked();
            }

            TickResult result;
            try
            {
                result = session.AdvanceOneTick();
            }
            catch (Exception exception)
            {
                GsrError unexpected = new(
                    ErrorCode.CoreInvariantViolation,
                    "Headless tick loop caught an unexpected exception.",
                    exception.GetType().Name + ": " + exception.Message);
                stopwatch.Stop();
                _diagnosticElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                return HandleTickFaultLocked(session, result: null, unexpected);
            }

            foreach (CommandResult commandResult in result.CommandResults)
            {
                if (commandResult.Accepted)
                {
                    _commandAcceptedCount++;
                }
                else
                {
                    _commandRejectedCount++;
                }
            }

            foreach (GsrError tickError in result.Errors)
            {
                _diagnosticErrorCount++;
                _lastError = tickError;
            }

            if (result.Status == TickStatus.Faulted)
            {
                stopwatch.Stop();
                _diagnosticElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                GsrError faultError = result.Errors.Count > 0
                    ? result.Errors[^1]
                    : new GsrError(ErrorCode.CoreInvariantViolation, "World entered Faulted state.");
                return HandleTickFaultLocked(session, result, faultError);
            }

            if (result.Status != TickStatus.Completed)
            {
                stopwatch.Stop();
                _diagnosticElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
                GsrError rejection = result.Errors.Count > 0
                    ? result.Errors[0]
                    : new GsrError(
                        ErrorCode.InvalidState,
                        "Tick was rejected and did not complete.",
                        $"AttemptedTick={result.AttemptedTick}; Status={result.Status}.");
                _lastError = rejection;
                _stateHash = ComputeStateHashLocked(session.Runtime, result.CompletedTick);
                return Failure(HeadlessExitCode.RuntimeError, rejection, CurrentStateLocked());
            }

            completedInCall++;
        }

        stopwatch.Stop();
        _diagnosticElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
        _lastCompletedTick = session.CompletedTick;
        if (completedInCall > 0)
        {
            _metrics.SetTick(session.CompletedTick);
            _metrics.Increment("gsr.host.completed_ticks", completedInCall);
        }

        UpdateStateHashAfterRunLocked(session);
        return Success(CurrentStateLocked());
    }

    private HeadlessOperationResult HandleTickFaultLocked(
        IHeadlessWorldSession session,
        TickResult? result,
        GsrError faultError)
    {
        _lastCompletedTick = session.CompletedTick;
        _diagnosticErrorCount++;
        _lastError = faultError;
        string? reportPath = null;
        Result<string> reportResult = WriteFaultDiagnosticReportLocked(session, result, faultError);
        if (reportResult.IsSuccess)
        {
            reportPath = reportResult.Value;
            _lastFaultReportPath = reportPath;
        }
        else
        {
            _diagnosticErrorCount++;
            _lastError = new GsrError(
                faultError.Code,
                faultError.Message,
                CombineDetail(faultError.Detail, "Fault diagnostics write failed: " + reportResult.Error.Message));
            faultError = _lastError.Value;
        }

        _stateHash = ComputeStateHashLocked(session.Runtime, session.CompletedTick);
        HeadlessOperationResult failure = Failure(
            HeadlessExitCode.WorldFaulted,
            faultError,
            CurrentStateLocked());
        return failure;
    }

    private Result<string> WriteFaultDiagnosticReportLocked(
        IHeadlessWorldSession session,
        TickResult? result,
        GsrError faultError)
    {
        try
        {
            string directory = Path.Combine(_snapshotDirectory, "diagnostics");
            Directory.CreateDirectory(directory);
            string attempted = result is null
                ? (session.CompletedTick == long.MaxValue ? "max" : (session.CompletedTick + 1).ToString(CultureInfo.InvariantCulture))
                : result.AttemptedTick.ToString(CultureInfo.InvariantCulture);
            string fileName = string.Create(
                CultureInfo.InvariantCulture,
                $"fault-{_resolvedWorldId.High:x16}-{_resolvedWorldId.Low:x16}-tick-{attempted}.log");
            string path = Path.Combine(directory, fileName);
            StringBuilder builder = new();
            builder.AppendLine("GSR-HEADLESS-FAULT-DIAGNOSTIC");
            builder.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"WorldId={_resolvedWorldId.High:x16}:{_resolvedWorldId.Low:x16}"));
            builder.AppendLine("WorldSeed=" + _currentWorldSeed.ToString(CultureInfo.InvariantCulture));
            builder.AppendLine("WorldEpoch=" + session.Epoch.ToString(CultureInfo.InvariantCulture));
            builder.AppendLine("State=" + session.State.ToString());
            builder.AppendLine("CompletedTick=" + session.CompletedTick.ToString(CultureInfo.InvariantCulture));
            builder.AppendLine("AttemptedTick=" + attempted);
            builder.AppendLine("LastPhase=" + (result is null ? TickPhase.Faulted.ToString() : result.LastPhase.ToString()));
            builder.AppendLine("ErrorCode=" + faultError.Code.ToString());
            builder.AppendLine("ErrorMessage=" + faultError.Message);
            if (!string.IsNullOrWhiteSpace(faultError.Detail))
            {
                builder.AppendLine("ErrorDetail=" + faultError.Detail);
            }

            if (result is not null)
            {
                foreach (GsrError error in result.Errors)
                {
                    builder.AppendLine("TickError=" + error.Code + ": " + error.Message + " " + error.Detail);
                }
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return Result<string>.Success(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to write fault diagnostic report.",
                exception.GetType().Name + ": " + exception.Message));
        }
    }

    private HeadlessOperationResult ShutdownLocked()
    {
        if (_shutdownComplete)
        {
            HeadlessHostSummary summary = BuildSummaryLocked(WorldState.Disposed);
            return _shutdownFailure is GsrError previous
                ? new HeadlessOperationResult(false, HeadlessExitCode.RuntimeError, previous, summary)
                : new HeadlessOperationResult(true, HeadlessExitCode.Success, null, summary);
        }

        if (_shutdownStarted)
        {
            return new HeadlessOperationResult(
                _shutdownFailure is null,
                _shutdownFailure is null ? HeadlessExitCode.Success : HeadlessExitCode.RuntimeError,
                _shutdownFailure,
                BuildSummaryLocked(WorldState.Disposed));
        }

        _shutdownStarted = true;
        List<GsrError> errors = new();
        IHeadlessWorldSession? session = _world;
        if (session is not null)
        {
            _lastCompletedTick = session.CompletedTick;
            if (_options.SaveOnShutdown && session.State is WorldState.Active or WorldState.Paused)
            {
                HeadlessOperationResult finalSave = SaveSnapshotLocked();
                if (!finalSave.Succeeded && finalSave.Error is GsrError saveError)
                {
                    errors.Add(saveError);
                }
            }

            try
            {
                Result<Unit> stopResult = session.BeginStop();
                if (!stopResult.IsSuccess)
                {
                    errors.Add(stopResult.Error);
                }
            }
            catch (Exception exception)
            {
                errors.Add(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "World BeginStop threw an unexpected exception during shutdown.",
                    exception.GetType().Name + ": " + exception.Message));
            }

            try
            {
                session.Dispose();
            }
            catch (Exception exception)
            {
                errors.Add(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "World Dispose threw an unexpected exception during shutdown.",
                    exception.GetType().Name + ": " + exception.Message));
            }

            _world = null;
        }

        if (_options.TraceSink is not null)
        {
            TraceFlushResult flush = _trace.Flush();
            if (!flush.Succeeded)
            {
                errors.Add(new GsrError(
                    ErrorCode.IoFailure,
                    "Trace diagnostics flush failed during shutdown.",
                    flush.Error));
            }
        }

        if (_options.MetricsExporter is not null)
        {
            MetricFlushResult flush = _metrics.Flush();
            if (!flush.Succeeded)
            {
                errors.Add(new GsrError(
                    ErrorCode.IoFailure,
                    "Metrics flush failed during shutdown.",
                    flush.Error));
            }
        }

        _shutdownComplete = true;
        if (errors.Count > 0)
        {
            GsrError combined = errors[0];
            for (int index = 1; index < errors.Count; index++)
            {
                combined = new GsrError(
                    combined.Code,
                    combined.Message,
                    CombineDetail(
                        combined.Detail,
                        $"Additional shutdown error: {errors[index].Code}: {errors[index].Message} {errors[index].Detail}"));
            }

            _shutdownFailure = combined;
            RecordErrorLocked(combined);
            return new HeadlessOperationResult(
                false,
                HeadlessExitCode.RuntimeError,
                combined,
                BuildSummaryLocked(WorldState.Disposed));
        }

        return new HeadlessOperationResult(
            true,
            HeadlessExitCode.Success,
            null,
            BuildSummaryLocked(WorldState.Disposed));
    }

    private void ResetWorldCountersLocked(ulong worldSeed)
    {
        _currentWorldSeed = worldSeed;
        _lastCompletedTick = _world?.CompletedTick ?? 0;
        _commandAcceptedCount = 0;
        _commandRejectedCount = 0;
        _diagnosticErrorCount = 0;
        _snapshotSaveCount = 0;
        _snapshotRestoreCount = 0;
        _nextSnapshotGeneration = 0;
        _lastSavedTick = null;
        _lastRestoredTick = null;
        _lastFaultReportPath = null;
        _lastError = null;
        _diagnosticElapsedMilliseconds = 0;
        _stateHash = string.Empty;
    }

    private void RecordErrorLocked(GsrError error)
    {
        _diagnosticErrorCount++;
        _lastError = error;
    }

    private string ComputeStateHashLocked(HeadlessWorldRuntime? runtime, long completedTick)
    {
        if (runtime is null)
        {
            return string.Empty;
        }

        Result<string> hashResult = runtime.TryComputeStateHash(completedTick);
        if (hashResult.IsSuccess)
        {
            return hashResult.Value;
        }

        RecordErrorLocked(hashResult.Error);
        return string.Empty;
    }

    private void UpdateStateHashAfterRunLocked(IHeadlessWorldSession session)
    {
        _lastCompletedTick = session.CompletedTick;
        _stateHash = ComputeStateHashLocked(session.Runtime, session.CompletedTick);
    }

    private void DisposePreviousWorldLocked(IHeadlessWorldSession previous)
    {
        try
        {
            previous.Dispose();
        }
        catch (Exception exception)
        {
            RecordErrorLocked(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Previous world disposal failed after starting a new world.",
                exception.GetType().Name + ": " + exception.Message));
        }
    }

    private void DisposeSessionSafely(IHeadlessWorldSession session, GsrError? primaryError)
    {
        try
        {
            session.Dispose();
        }
        catch (Exception exception)
        {
            GsrError cleanup = new(
                ErrorCode.CoreInvariantViolation,
                "Failed world session disposal threw an unexpected exception.",
                exception.GetType().Name + ": " + exception.Message);
            _ = primaryError;
            RecordErrorLocked(cleanup);
        }
    }

    private HeadlessOperationResult CancelledResultLocked()
    {
        GsrError error = new(
            ErrorCode.InvalidState,
            "Operation was cancelled by the caller.",
            "Cancellation observed at a tick boundary.");
        return new HeadlessOperationResult(
            false,
            HeadlessExitCode.Cancelled,
            error,
            BuildSummaryLocked(CurrentStateLocked()));
    }

    private HeadlessOperationResult Success(WorldState state)
    {
        return new HeadlessOperationResult(
            true,
            HeadlessExitCode.Success,
            null,
            BuildSummaryLocked(state));
    }

    private HeadlessOperationResult Failure(HeadlessExitCode exitCode, GsrError error, WorldState state)
    {
        return new HeadlessOperationResult(
            false,
            exitCode,
            error,
            BuildSummaryLocked(state));
    }

    private WorldState CurrentStateLocked()
    {
        return SummaryStateLocked();
    }

    private WorldState SummaryStateLocked()
    {
        if (_shutdownComplete)
        {
            return WorldState.Disposed;
        }

        return _world?.State ?? WorldState.Created;
    }

    private HeadlessHostSummary BuildSummaryLocked(WorldState state)
    {
        IHeadlessWorldSession? session = _world;
        long completedTick = session?.CompletedTick ?? _lastCompletedTick;
        ulong epoch = session?.Epoch ?? _resolvedEpoch;
        bool faulted = state == WorldState.Faulted;
        return new HeadlessHostSummary
        {
            WorldId = _resolvedWorldId,
            WorldSeed = _currentWorldSeed,
            WorldEpoch = epoch,
            State = state,
            CompletedTick = completedTick,
            StateHash = _stateHash,
            CommandAcceptedCount = _commandAcceptedCount,
            CommandRejectedCount = _commandRejectedCount,
            DiagnosticErrorCount = _diagnosticErrorCount,
            Faulted = faulted,
            LastError = _lastError,
            RuntimeVersion = _options.RuntimeVersion,
            ContentSetHash = _options.ContentSetHash,
            DeterminismProfile = _options.DeterminismProfile,
            SnapshotDirectory = _snapshotDirectory,
            SnapshotSaveCount = _snapshotSaveCount,
            SnapshotRestoreCount = _snapshotRestoreCount,
            LastSavedTick = _lastSavedTick,
            LastRestoredTick = _lastRestoredTick,
            LastFaultReportPath = _lastFaultReportPath,
            LoadedModCount = _loadedModCount,
            DiagnosticElapsedMilliseconds = _diagnosticElapsedMilliseconds,
        };
    }

    private static GsrError InvalidState(string message, string? detail = null)
    {
        return new GsrError(ErrorCode.InvalidState, message, detail);
    }

    private static string CombineDetail(string? detail, string addition)
    {
        return string.IsNullOrWhiteSpace(detail) ? addition : detail + " " + addition;
    }
}

internal static class HeadlessHostConstants
{
    public const string HostSnapshotParticipantId = "gsr.host.headless.state";
    public const string HostSnapshotChunkId = "chunk.host.headless.state";
    public const string HostSnapshotSchemaValue = "gsr.host.headless.snapshot";
    public const int HostSnapshotSchemaVersion = 1;
    public const string HostRngStreamName = "host.determinism";
    public const int HostRngStreamVersion = 1;
    public const int SnapshotFormatVersion = 1;
    public const string CliVersion = "1.0.0";

    public static SchemaId HostSnapshotSchema => new(HostSnapshotSchemaValue);

    public static StableId HostSystemSourceId => new(0x4753524845414401UL, 1UL);

    public static StableId HostRngOwnerId => new(0x475352484F5354UL, 1UL);

    public static Result<RngStreamKey> HostRngStreamKey(WorldId worldId)
    {
        if (worldId.IsEmpty)
        {
            return Result<RngStreamKey>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "WorldId is empty."));
        }

        return Result<RngStreamKey>.Success(new RngStreamKey(
            worldId,
            HostRngOwnerId,
            HostRngStreamName,
            HostRngStreamVersion));
    }

    public static string FormatWorldId(WorldId worldId)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{worldId.High:x16}:{worldId.Low:x16}");
    }
}

internal static class HeadlessHostIdentity
{
    private const string WorldIdDomain = "GSR-HEADLESS-WORLD-ID";
    private const int WorldIdDerivationVersion = 1;

    public static Result<WorldId> DeriveWorldId(string? worldName, ulong seed)
    {
        if (string.IsNullOrWhiteSpace(worldName))
        {
            return Result<WorldId>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "WorldName must not be empty."));
        }

        string canonical = worldName.Trim();
        if (canonical.Length > 128)
        {
            return Result<WorldId>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "WorldName must be at most 128 characters."));
        }

        foreach (char character in canonical)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return Result<WorldId>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "WorldName contains characters outside ASCII letters, digits, '.', '_' or '-'."));
            }
        }

        byte[] nameBytes = Encoding.UTF8.GetBytes(canonical);
        byte[] domainBytes = Encoding.ASCII.GetBytes(WorldIdDomain);
        byte[] input = new byte[domainBytes.Length + sizeof(int) + sizeof(int) + nameBytes.Length + sizeof(ulong)];
        int offset = 0;
        domainBytes.CopyTo(input, offset);
        offset += domainBytes.Length;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, sizeof(int)), WorldIdDerivationVersion);
        offset += sizeof(int);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, sizeof(int)), nameBytes.Length);
        offset += sizeof(int);
        nameBytes.CopyTo(input, offset);
        offset += nameBytes.Length;
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, sizeof(ulong)), seed);
        byte[] digest = SHA256.HashData(input);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong)));
        WorldId derived = new(high, low);
        if (derived.IsEmpty)
        {
            derived = new WorldId(high, 1UL);
        }

        return Result<WorldId>.Success(derived);
    }
}

internal sealed record HeadlessRestoredRngStream(RngStreamKey Key, RngStateDto State);

internal sealed record HeadlessSnapshotDto
{
    public int FormatVersion { get; init; } = HeadlessHostConstants.SnapshotFormatVersion;

    public ulong WorldIdHigh { get; init; }

    public ulong WorldIdLow { get; init; }

    public ulong WorldSeed { get; init; }

    public long CompletedTick { get; init; }

    public HeadlessTimeDomainDto[] TimeDomains { get; init; } = Array.Empty<HeadlessTimeDomainDto>();

    public HeadlessRngStreamDto[] RngStreams { get; init; } = Array.Empty<HeadlessRngStreamDto>();

    public HeadlessTimerSnapshotDto Timers { get; init; } = new();

    public HeadlessEventQueueDto EventQueue { get; init; } = new();
}

internal sealed record HeadlessTimeDomainDto
{
    public string Id { get; init; } = string.Empty;

    public long ElapsedUnits { get; init; }

    public long Remainder { get; init; }

    public long RateNumerator { get; init; }

    public long RateDenominator { get; init; }

    public bool IsPaused { get; init; }

    public byte PausePolicy { get; init; }

    public long LastAdvancedTick { get; init; }
}

internal sealed record HeadlessRngStreamDto
{
    public ulong OwnerHigh { get; init; }

    public ulong OwnerLow { get; init; }

    public string StreamName { get; init; } = string.Empty;

    public int StreamVersion { get; init; }

    public string AlgorithmId { get; init; } = string.Empty;

    public int AlgorithmVersion { get; init; }

    public string SeedDerivationId { get; init; } = string.Empty;

    public int SeedDerivationVersion { get; init; }

    public ulong S0 { get; init; }

    public ulong S1 { get; init; }

    public ulong S2 { get; init; }

    public ulong S3 { get; init; }

    public ulong DrawCount { get; init; }
}

internal sealed record HeadlessObjectRefDto
{
    public ulong WorldHigh { get; init; }

    public ulong WorldLow { get; init; }

    public string Kind { get; init; } = string.Empty;

    public ulong IdHigh { get; init; }

    public ulong IdLow { get; init; }
}

internal sealed record HeadlessStableIdDto
{
    public ulong High { get; init; }

    public ulong Low { get; init; }
}

internal sealed record HeadlessTimerKindDto
{
    public string Kind { get; init; } = string.Empty;

    public byte OwnerMissingPolicy { get; init; }
}

internal sealed record HeadlessTimerRecordDto
{
    public ulong IdHigh { get; init; }

    public ulong IdLow { get; init; }

    public HeadlessObjectRefDto? Owner { get; init; }

    public string TimerKind { get; init; } = string.Empty;

    public string Domain { get; init; } = string.Empty;

    public long DueUnits { get; init; }

    public bool HasPeriod { get; init; }

    public long PeriodUnits { get; init; }

    public byte RepeatPolicy { get; init; }

    public byte CatchUpPolicy { get; init; }

    public string Schema { get; init; } = string.Empty;

    public int SchemaVersion { get; init; }

    public string PayloadBase64 { get; init; } = string.Empty;

    public bool PauseWithOwner { get; init; }

    public int Sequence { get; init; }
}

internal sealed record HeadlessTimerSnapshotDto
{
    public HeadlessTimerRecordDto[] Timers { get; init; } = Array.Empty<HeadlessTimerRecordDto>();

    public HeadlessStableIdDto[] SeenTimerIds { get; init; } = Array.Empty<HeadlessStableIdDto>();

    public HeadlessTimerKindDto[] TimerKinds { get; init; } = Array.Empty<HeadlessTimerKindDto>();

    public HeadlessObjectRefDto[] PausedOwners { get; init; } = Array.Empty<HeadlessObjectRefDto>();

    public string[] PausedDomains { get; init; } = Array.Empty<string>();
}

internal sealed record HeadlessQueuedEventDto
{
    public ulong IdHigh { get; init; }

    public ulong IdLow { get; init; }

    public string Type { get; init; } = string.Empty;

    public ulong WorldHigh { get; init; }

    public ulong WorldLow { get; init; }

    public long SimulationTick { get; init; }

    public string TimeDomain { get; init; } = string.Empty;

    public long DomainTimestamp { get; init; }

    public HeadlessObjectRefDto? Source { get; init; }

    public ulong CausalityHigh { get; init; }

    public ulong CausalityLow { get; init; }

    public bool HasParentEvent { get; init; }

    public ulong ParentEventHigh { get; init; }

    public ulong ParentEventLow { get; init; }

    public ushort CausalDepth { get; init; }

    public uint Sequence { get; init; }

    public string Schema { get; init; } = string.Empty;

    public int SchemaVersion { get; init; }

    public string PayloadBase64 { get; init; } = string.Empty;

    public ushort CausalRound { get; init; }

    public int EventClassOrder { get; init; }

    public int Priority { get; init; }
}

internal sealed record HeadlessEventQueueDto
{
    public int Capacity { get; init; }

    public ulong SystemSourceHigh { get; init; }

    public ulong SystemSourceLow { get; init; }

    public ulong NextSequence { get; init; }

    public ushort CurrentCausalRound { get; init; }

    public HeadlessQueuedEventDto[] PendingEvents { get; init; } = Array.Empty<HeadlessQueuedEventDto>();
}

[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(HeadlessSnapshotDto))]
[JsonSerializable(typeof(HeadlessTimeDomainDto))]
[JsonSerializable(typeof(HeadlessRngStreamDto))]
[JsonSerializable(typeof(HeadlessObjectRefDto))]
[JsonSerializable(typeof(HeadlessStableIdDto))]
[JsonSerializable(typeof(HeadlessTimerKindDto))]
[JsonSerializable(typeof(HeadlessTimerRecordDto))]
[JsonSerializable(typeof(HeadlessTimerSnapshotDto))]
[JsonSerializable(typeof(HeadlessQueuedEventDto))]
[JsonSerializable(typeof(HeadlessEventQueueDto))]
internal sealed partial class HeadlessSnapshotJsonContext : JsonSerializerContext
{
}

internal static class HeadlessSnapshotCodecFactory
{
    public static JsonSnapshotCodec Create()
    {
        JsonSnapshotCodec codec = new(HeadlessSnapshotJsonContext.Default);
        codec.Register<HeadlessSnapshotDto>(
            HeadlessHostConstants.HostSnapshotSchema,
            HeadlessHostConstants.HostSnapshotSchemaVersion,
            HeadlessSnapshotJsonContext.Default);
        return codec;
    }
}

internal static class HeadlessSnapshotMapper
{
    public static HeadlessTimeDomainDto MapTimeDomain(TimeDomainState state)
    {
        return new HeadlessTimeDomainDto
        {
            Id = state.Id.Value,
            ElapsedUnits = state.ElapsedUnits,
            Remainder = state.Remainder,
            RateNumerator = state.Rate.Numerator,
            RateDenominator = state.Rate.Denominator,
            IsPaused = state.IsPaused,
            PausePolicy = (byte)state.PausePolicy,
            LastAdvancedTick = state.LastAdvancedTick,
        };
    }

    public static HeadlessRngStreamDto MapRngStream(RngStreamKey key, RngStateDto state)
    {
        return new HeadlessRngStreamDto
        {
            OwnerHigh = key.OwnerId.High,
            OwnerLow = key.OwnerId.Low,
            StreamName = key.StreamName,
            StreamVersion = key.StreamVersion,
            AlgorithmId = state.AlgorithmId,
            AlgorithmVersion = state.AlgorithmVersion,
            SeedDerivationId = state.SeedDerivationId,
            SeedDerivationVersion = state.SeedDerivationVersion,
            S0 = state.S0,
            S1 = state.S1,
            S2 = state.S2,
            S3 = state.S3,
            DrawCount = state.DrawCount,
        };
    }

    public static HeadlessTimerSnapshotDto MapTimerSnapshot(TimerSnapshot snapshot)
    {
        HeadlessTimerRecordDto[] timers = new HeadlessTimerRecordDto[snapshot.Timers.Count];
        for (int index = 0; index < snapshot.Timers.Count; index++)
        {
            TimerRecord timer = snapshot.Timers[index];
            timers[index] = new HeadlessTimerRecordDto
            {
                IdHigh = timer.Id.Value.High,
                IdLow = timer.Id.Value.Low,
                Owner = MapObjectRef(timer.Owner),
                TimerKind = timer.TimerKind.Value,
                Domain = timer.Domain.Value,
                DueUnits = timer.DueUnits,
                HasPeriod = timer.PeriodUnits.HasValue,
                PeriodUnits = timer.PeriodUnits ?? 0,
                RepeatPolicy = (byte)timer.RepeatPolicy,
                CatchUpPolicy = (byte)timer.CatchUpPolicy,
                Schema = timer.Schema.Value,
                SchemaVersion = timer.SchemaVersion,
                PayloadBase64 = EncodePayload(timer.Payload),
                PauseWithOwner = timer.PauseWithOwner,
                Sequence = timer.Sequence,
            };
        }

        HeadlessStableIdDto[] seenIds = new HeadlessStableIdDto[snapshot.SeenTimerIds.Count];
        for (int index = 0; index < snapshot.SeenTimerIds.Count; index++)
        {
            TimerId id = snapshot.SeenTimerIds[index];
            seenIds[index] = new HeadlessStableIdDto { High = id.Value.High, Low = id.Value.Low };
        }

        HeadlessTimerKindDto[] kinds = new HeadlessTimerKindDto[snapshot.TimerKinds.Count];
        for (int index = 0; index < snapshot.TimerKinds.Count; index++)
        {
            TimerKindDescriptor kind = snapshot.TimerKinds[index];
            kinds[index] = new HeadlessTimerKindDto
            {
                Kind = kind.Kind.Value,
                OwnerMissingPolicy = (byte)kind.OwnerMissingPolicy,
            };
        }

        HeadlessObjectRefDto[] pausedOwners = new HeadlessObjectRefDto[snapshot.PausedOwners.Count];
        for (int index = 0; index < snapshot.PausedOwners.Count; index++)
        {
            pausedOwners[index] = MapObjectRef(snapshot.PausedOwners[index])
                ?? throw new InvalidOperationException("Paused owner reference is unexpectedly missing.");
        }

        string[] pausedDomains = new string[snapshot.PausedDomains.Count];
        for (int index = 0; index < snapshot.PausedDomains.Count; index++)
        {
            pausedDomains[index] = snapshot.PausedDomains[index].Value;
        }

        return new HeadlessTimerSnapshotDto
        {
            Timers = timers,
            SeenTimerIds = seenIds,
            TimerKinds = kinds,
            PausedOwners = pausedOwners,
            PausedDomains = pausedDomains,
        };
    }

    public static HeadlessEventQueueDto MapEventQueueSnapshot(EventQueueSnapshot snapshot)
    {
        HeadlessQueuedEventDto[] pending = new HeadlessQueuedEventDto[snapshot.PendingEvents.Count];
        for (int index = 0; index < snapshot.PendingEvents.Count; index++)
        {
            QueuedEventSnapshot queued = snapshot.PendingEvents[index];
            pending[index] = new HeadlessQueuedEventDto
            {
                IdHigh = queued.Id.Value.High,
                IdLow = queued.Id.Value.Low,
                Type = queued.Type.Value,
                WorldHigh = queued.World.High,
                WorldLow = queued.World.Low,
                SimulationTick = queued.SimulationTick,
                TimeDomain = queued.TimeDomain.Value,
                DomainTimestamp = queued.DomainTimestamp,
                Source = MapObjectRef(queued.Source),
                CausalityHigh = queued.Causality.Value.High,
                CausalityLow = queued.Causality.Value.Low,
                HasParentEvent = queued.ParentEvent.HasValue,
                ParentEventHigh = queued.ParentEvent?.Value.High ?? 0,
                ParentEventLow = queued.ParentEvent?.Value.Low ?? 0,
                CausalDepth = queued.CausalDepth,
                Sequence = queued.Sequence,
                Schema = queued.Schema.Value,
                SchemaVersion = queued.SchemaVersion,
                PayloadBase64 = EncodePayload(queued.Payload),
                CausalRound = queued.CausalRound,
                EventClassOrder = queued.EventClassOrder,
                Priority = queued.Priority,
            };
        }

        return new HeadlessEventQueueDto
        {
            Capacity = snapshot.Capacity,
            SystemSourceHigh = snapshot.SystemSourceId.High,
            SystemSourceLow = snapshot.SystemSourceId.Low,
            NextSequence = snapshot.NextSequence,
            CurrentCausalRound = snapshot.CurrentCausalRound,
            PendingEvents = pending,
        };
    }

    public static Result<TimerSnapshot> MapTimerSnapshot(
        HeadlessTimerSnapshotDto? dto,
        WorldId expectedWorld)
    {
        if (dto is null)
        {
            return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot timer state is missing.");
        }

        if (dto.Timers is null ||
            dto.SeenTimerIds is null ||
            dto.TimerKinds is null ||
            dto.PausedOwners is null ||
            dto.PausedDomains is null)
        {
            return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot timer state contains a null collection.");
        }

        List<TimerRecord> timers = new(dto.Timers.Length);
        for (int index = 0; index < dto.Timers.Length; index++)
        {
            HeadlessTimerRecordDto? item = dto.Timers[index];
            if (item is null)
            {
                return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot timer list contains a null record.");
            }

            Result<ObjectRef?> owner = MapObjectRef(item.Owner, expectedWorld);
            if (!owner.IsSuccess)
            {
                return Result<TimerSnapshot>.Failure(owner.Error);
            }

            Result<ReadOnlyMemory<byte>> payload = DecodePayload(item.PayloadBase64);
            if (!payload.IsSuccess)
            {
                return Result<TimerSnapshot>.Failure(payload.Error);
            }

            TimerRecord timer = new(
                new TimerId(new StableId(item.IdHigh, item.IdLow)),
                owner.Value,
                new TimerKindId(item.TimerKind ?? string.Empty),
                new TimeDomainId(item.Domain ?? string.Empty),
                item.DueUnits,
                item.HasPeriod ? item.PeriodUnits : null,
                (TimerRepeatPolicy)item.RepeatPolicy,
                (TimerCatchUpPolicy)item.CatchUpPolicy,
                new SchemaId(item.Schema ?? string.Empty),
                item.SchemaVersion,
                payload.Value,
                item.PauseWithOwner,
                item.Sequence);
            timers.Add(timer);
        }

        List<TimerId> seenIds = new(dto.SeenTimerIds.Length);
        for (int index = 0; index < dto.SeenTimerIds.Length; index++)
        {
            HeadlessStableIdDto? item = dto.SeenTimerIds[index];
            if (item is null)
            {
                return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot seen timer list contains a null entry.");
            }

            seenIds.Add(new TimerId(new StableId(item.High, item.Low)));
        }

        List<TimerKindDescriptor> kinds = new(dto.TimerKinds.Length);
        for (int index = 0; index < dto.TimerKinds.Length; index++)
        {
            HeadlessTimerKindDto? item = dto.TimerKinds[index];
            if (item is null)
            {
                return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot timer kind list contains a null entry.");
            }

            kinds.Add(new TimerKindDescriptor(
                new TimerKindId(item.Kind ?? string.Empty),
                (OwnerMissingPolicy)item.OwnerMissingPolicy));
        }

        List<ObjectRef> pausedOwners = new(dto.PausedOwners.Length);
        for (int index = 0; index < dto.PausedOwners.Length; index++)
        {
            Result<ObjectRef?> owner = MapObjectRef(dto.PausedOwners[index], expectedWorld);
            if (!owner.IsSuccess)
            {
                return Result<TimerSnapshot>.Failure(owner.Error);
            }

            if (owner.Value is not ObjectRef ownerReference)
            {
                return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot paused owner reference is missing.");
            }

            pausedOwners.Add(ownerReference);
        }

        List<TimeDomainId> pausedDomains = new(dto.PausedDomains.Length);
        for (int index = 0; index < dto.PausedDomains.Length; index++)
        {
            string? domain = dto.PausedDomains[index];
            if (string.IsNullOrWhiteSpace(domain))
            {
                return Failure<TimerSnapshot>(ErrorCode.CorruptData, "Snapshot paused domain identifier is empty.");
            }

            pausedDomains.Add(new TimeDomainId(domain));
        }

        return Result<TimerSnapshot>.Success(new TimerSnapshot(
            Array.AsReadOnly(timers.ToArray()),
            Array.AsReadOnly(seenIds.ToArray()),
            Array.AsReadOnly(kinds.ToArray()),
            Array.AsReadOnly(pausedOwners.ToArray()),
            Array.AsReadOnly(pausedDomains.ToArray())));
    }

    public static Result<EventQueueSnapshot> MapEventQueueSnapshot(
        HeadlessEventQueueDto? dto,
        WorldId expectedWorld)
    {
        if (dto is null)
        {
            return Failure<EventQueueSnapshot>(ErrorCode.CorruptData, "Snapshot event queue state is missing.");
        }

        if (dto.PendingEvents is null)
        {
            return Failure<EventQueueSnapshot>(ErrorCode.CorruptData, "Snapshot event queue pending list is null.");
        }

        List<QueuedEventSnapshot> pending = new(dto.PendingEvents.Length);
        for (int index = 0; index < dto.PendingEvents.Length; index++)
        {
            HeadlessQueuedEventDto? item = dto.PendingEvents[index];
            if (item is null)
            {
                return Failure<EventQueueSnapshot>(
                    ErrorCode.CorruptData,
                    "Snapshot event queue contains a null pending event.");
            }

            WorldId eventWorld = new(item.WorldHigh, item.WorldLow);
            if (eventWorld.IsEmpty || eventWorld != expectedWorld)
            {
                return Failure<EventQueueSnapshot>(
                    ErrorCode.CorruptData,
                    "Snapshot pending event belongs to a different world.",
                    $"World={HeadlessHostConstants.FormatWorldId(eventWorld)}.");
            }

            Result<ObjectRef?> source = MapObjectRef(item.Source, expectedWorld);
            if (!source.IsSuccess)
            {
                return Result<EventQueueSnapshot>.Failure(source.Error);
            }

            Result<ReadOnlyMemory<byte>> payload = DecodePayload(item.PayloadBase64);
            if (!payload.IsSuccess)
            {
                return Result<EventQueueSnapshot>.Failure(payload.Error);
            }

            EventId? parentEvent = item.HasParentEvent
                ? new EventId(new StableId(item.ParentEventHigh, item.ParentEventLow))
                : null;
            QueuedEventSnapshot queued = new(
                new EventId(new StableId(item.IdHigh, item.IdLow)),
                new EventTypeId(item.Type ?? string.Empty),
                eventWorld,
                item.SimulationTick,
                new TimeDomainId(item.TimeDomain ?? string.Empty),
                item.DomainTimestamp,
                source.Value,
                new CausalityId(new StableId(item.CausalityHigh, item.CausalityLow)),
                parentEvent,
                item.CausalDepth,
                item.Sequence,
                new SchemaId(item.Schema ?? string.Empty),
                item.SchemaVersion,
                payload.Value,
                item.CausalRound,
                item.EventClassOrder,
                item.Priority);
            pending.Add(queued);
        }

        return Result<EventQueueSnapshot>.Success(new EventQueueSnapshot(
            dto.Capacity,
            new StableId(dto.SystemSourceHigh, dto.SystemSourceLow),
            dto.NextSequence,
            dto.CurrentCausalRound,
            Array.AsReadOnly(pending.ToArray())));
    }

    public static Result<IReadOnlyList<HeadlessRestoredRngStream>> MapRngStreams(
        HeadlessSnapshotDto dto,
        WorldId worldId)
    {
        if (dto.RngStreams is null)
        {
            return Failure<IReadOnlyList<HeadlessRestoredRngStream>>(
                ErrorCode.CorruptData,
                "Snapshot RNG stream list is null.");
        }

        List<HeadlessRestoredRngStream> streams = new(dto.RngStreams.Length);
        HashSet<RngStreamKey> seenKeys = new();
        for (int index = 0; index < dto.RngStreams.Length; index++)
        {
            HeadlessRngStreamDto? item = dto.RngStreams[index];
            if (item is null)
            {
                return Failure<IReadOnlyList<HeadlessRestoredRngStream>>(
                    ErrorCode.CorruptData,
                    "Snapshot RNG stream list contains a null entry.");
            }

            if (string.IsNullOrWhiteSpace(item.StreamName) || item.StreamVersion <= 0)
            {
                return Failure<IReadOnlyList<HeadlessRestoredRngStream>>(
                    ErrorCode.CorruptData,
                    "Snapshot RNG stream key is invalid.");
            }

            RngStreamKey key = new(
                worldId,
                new StableId(item.OwnerHigh, item.OwnerLow),
                item.StreamName,
                item.StreamVersion);
            if (!seenKeys.Add(key))
            {
                return Failure<IReadOnlyList<HeadlessRestoredRngStream>>(
                    ErrorCode.CorruptData,
                    "Snapshot RNG stream key is duplicated.");
            }

            RngStateDto state = new(
                item.AlgorithmId,
                item.AlgorithmVersion,
                item.SeedDerivationId,
                item.SeedDerivationVersion,
                item.S0,
                item.S1,
                item.S2,
                item.S3,
                item.DrawCount);
            streams.Add(new HeadlessRestoredRngStream(key, state));
        }

        return Result<IReadOnlyList<HeadlessRestoredRngStream>>.Success(
            Array.AsReadOnly(streams.ToArray()));
    }

    private static HeadlessObjectRefDto? MapObjectRef(ObjectRef? reference)
    {
        if (reference is not ObjectRef value)
        {
            return null;
        }

        return new HeadlessObjectRefDto
        {
            WorldHigh = value.World.High,
            WorldLow = value.World.Low,
            Kind = value.Kind.Value,
            IdHigh = value.Id.High,
            IdLow = value.Id.Low,
        };
    }

    private static Result<ObjectRef?> MapObjectRef(HeadlessObjectRefDto? dto, WorldId expectedWorld)
    {
        if (dto is null)
        {
            return Result<ObjectRef?>.Success(null);
        }

        if (string.IsNullOrWhiteSpace(dto.Kind))
        {
            return Failure<ObjectRef?>(ErrorCode.CorruptData, "Snapshot object reference kind is empty.");
        }

        Result<ObjectKindId> kindResult = ObjectKindId.Create(dto.Kind);
        if (!kindResult.IsSuccess)
        {
            return Failure<ObjectRef?>(ErrorCode.CorruptData, kindResult.Error.Message, kindResult.Error.Detail);
        }

        WorldId world = new(dto.WorldHigh, dto.WorldLow);
        if (world.IsEmpty || world != expectedWorld)
        {
            return Failure<ObjectRef?>(
                ErrorCode.CorruptData,
                "Snapshot object reference belongs to a different world.");
        }

        Result<ObjectRef> referenceResult = ObjectRef.Create(
            world,
            kindResult.Value,
            new StableId(dto.IdHigh, dto.IdLow));
        if (!referenceResult.IsSuccess)
        {
            return Failure<ObjectRef?>(
                ErrorCode.CorruptData,
                referenceResult.Error.Message,
                referenceResult.Error.Detail);
        }

        return Result<ObjectRef?>.Success(referenceResult.Value);
    }

    private static string EncodePayload(ReadOnlyMemory<byte> payload)
    {
        return payload.IsEmpty ? string.Empty : Convert.ToBase64String(payload.Span);
    }

    private static Result<ReadOnlyMemory<byte>> DecodePayload(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
        {
            return Result<ReadOnlyMemory<byte>>.Success(ReadOnlyMemory<byte>.Empty);
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(base64);
            return Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(bytes));
        }
        catch (FormatException exception)
        {
            return Failure<ReadOnlyMemory<byte>>(
                ErrorCode.CorruptData,
                "Snapshot payload is not valid base64.",
                exception.Message);
        }
    }

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
    {
        return Result<T>.Failure(new GsrError(code, message, detail));
    }
}

internal static class HeadlessSnapshotValidator
{
    public static Result<Unit> Validate(
        HeadlessSnapshotDto? dto,
        in SnapshotContext context,
        HeadlessHostOptions options)
    {
        if (dto is null)
        {
            return Failure(ErrorCode.CorruptData, "Snapshot payload is missing.");
        }

        if (dto.FormatVersion != HeadlessHostConstants.SnapshotFormatVersion)
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Snapshot payload format version is unsupported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FormatVersion={dto.FormatVersion}; Supported={HeadlessHostConstants.SnapshotFormatVersion}."));
        }

        WorldId dtoWorldId = new(dto.WorldIdHigh, dto.WorldIdLow);
        if (dtoWorldId.IsEmpty || dtoWorldId != context.WorldId)
        {
            return Failure(
                ErrorCode.CorruptData,
                "Snapshot payload world identity does not match the snapshot context.");
        }

        if (dto.CompletedTick != context.CompletedTick || dto.CompletedTick < 0)
        {
            return Failure(
                ErrorCode.CorruptData,
                "Snapshot payload completed tick does not match the snapshot context.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"PayloadTick={dto.CompletedTick}; ContextTick={context.CompletedTick}."));
        }

        if (dto.TimeDomains is null || dto.TimeDomains.Length == 0)
        {
            return Failure(ErrorCode.CorruptData, "Snapshot time domain state is missing or empty.");
        }

        if (dto.RngStreams is null)
        {
            return Failure(ErrorCode.CorruptData, "Snapshot RNG stream state is missing.");
        }

        HashSet<TimeDomainId> seenDomains = new();
        bool hasGameDomain = false;
        for (int index = 0; index < dto.TimeDomains.Length; index++)
        {
            HeadlessTimeDomainDto? domain = dto.TimeDomains[index];
            if (domain is null)
            {
                return Failure(ErrorCode.CorruptData, "Snapshot time domain list contains a null entry.");
            }

            if (string.IsNullOrWhiteSpace(domain.Id))
            {
                return Failure(ErrorCode.CorruptData, "Snapshot time domain identifier is empty.");
            }

            TimeDomainId id = new(domain.Id);
            if (!seenDomains.Add(id))
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot time domain identifier is duplicated.",
                    $"TimeDomainId='{domain.Id}'.");
            }

            if (id == options.GameTimeDomain)
            {
                hasGameDomain = true;
            }

            if (domain.RateNumerator < 0 || domain.RateDenominator <= 0)
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot time domain rate is invalid.",
                    $"TimeDomainId='{domain.Id}'.");
            }

            if (domain.Remainder < 0 || domain.Remainder >= domain.RateDenominator)
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot time domain remainder is outside the valid range.",
                    $"TimeDomainId='{domain.Id}'.");
            }

            if (domain.ElapsedUnits < 0)
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot time domain elapsed units are negative.",
                    $"TimeDomainId='{domain.Id}'.");
            }

            if (domain.PausePolicy is not ((byte)TimeDomainPausePolicy.Freeze or (byte)TimeDomainPausePolicy.Continue))
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot time domain pause policy is not defined.",
                    $"TimeDomainId='{domain.Id}'.");
            }

            if (domain.LastAdvancedTick < 0)
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Snapshot time domain last advanced tick is negative.",
                    $"TimeDomainId='{domain.Id}'.");
            }
        }

        if (!hasGameDomain)
        {
            return Failure(
                ErrorCode.CorruptData,
                "Snapshot time domain state does not include the configured game time domain.",
                $"GameTimeDomain='{options.GameTimeDomain.Value}'.");
        }

        Result<IReadOnlyList<HeadlessRestoredRngStream>> rngStreams = HeadlessSnapshotMapper.MapRngStreams(dto, context.WorldId);
        if (!rngStreams.IsSuccess)
        {
            return Result<Unit>.Failure(rngStreams.Error);
        }

        Result<RngStreamKey> hostKey = HeadlessHostConstants.HostRngStreamKey(context.WorldId);
        if (!hostKey.IsSuccess)
        {
            return Result<Unit>.Failure(hostKey.Error);
        }

        bool hasHostStream = false;
        for (int index = 0; index < rngStreams.Value.Count; index++)
        {
            if (rngStreams.Value[index].Key == hostKey.Value)
            {
                hasHostStream = true;
                break;
            }
        }

        if (!hasHostStream)
        {
            return Failure(ErrorCode.CorruptData, "Snapshot RNG state does not contain the host determinism stream.");
        }

        Result<TimerSnapshot> timers = HeadlessSnapshotMapper.MapTimerSnapshot(dto.Timers, context.WorldId);
        if (!timers.IsSuccess)
        {
            return Result<Unit>.Failure(timers.Error);
        }

        Result<EventQueueSnapshot> eventQueue = HeadlessSnapshotMapper.MapEventQueueSnapshot(dto.EventQueue, context.WorldId);
        if (!eventQueue.IsSuccess)
        {
            return Result<Unit>.Failure(eventQueue.Error);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }
}

internal sealed class HeadlessWorldRuntime :
    IInputIngress,
    ITimerDelivery,
    ITickSnapshotFactory,
    ILifecycleMaintenance,
    IWorldInvariantValidator,
    ISnapshotBarrier,
    IServiceProvider
{
    private readonly TimeDomainId[] _timeDomainIds;
    private readonly RngStreamKey[] _rngKeys;
    private readonly JsonSnapshotCodec _codec;
    private bool _disposed;

    private HeadlessWorldRuntime(
        HeadlessHostOptions options,
        WorldId worldId,
        ulong epoch,
        ulong worldSeed,
        long initialCompletedTick,
        WorldOptions simulationOptions,
        TimeDomainId[] timeDomainIds,
        RngStreamKey[] rngKeys,
        JsonSnapshotCodec codec,
        TimeDomainService timeService,
        TimerService timers,
        RngService rng,
        EventSchemaRegistry eventSchemas,
        EventSubscriptionIndex eventSubscriptions,
        BoundedEventQueue eventQueue,
        EventDispatcher eventDispatcher,
        CommitCoordinator commitCoordinator,
        CausalEventLoop causalEventLoop,
        SchedulePlanProcessorScheduler scheduler,
        ObjectRegistry objectRegistry,
        DefinitionRegistry definitions,
        IReadOnlyList<IWorldModule> modules,
        int loadedModCount)
    {
        Options = options;
        WorldId = worldId;
        Epoch = epoch;
        WorldSeed = worldSeed;
        InitialCompletedTick = initialCompletedTick;
        SimulationOptions = simulationOptions;
        _timeDomainIds = timeDomainIds;
        _rngKeys = rngKeys;
        _codec = codec;
        TimeService = timeService;
        Timers = timers;
        Rng = rng;
        EventSchemas = eventSchemas;
        EventSubscriptions = eventSubscriptions;
        EventQueue = eventQueue;
        EventDispatcher = eventDispatcher;
        CommitCoordinator = commitCoordinator;
        CausalEventLoop = causalEventLoop;
        Scheduler = scheduler;
        ObjectRegistry = objectRegistry;
        Definitions = definitions;
        Modules = modules;
        LoadedModCount = loadedModCount;
    }

    public HeadlessHostOptions Options { get; }

    public WorldId WorldId { get; }

    public ulong Epoch { get; }

    public ulong WorldSeed { get; }

    public long InitialCompletedTick { get; }

    public WorldOptions SimulationOptions { get; }

    public TimeDomainService TimeService { get; }

    public TimerService Timers { get; }

    public RngService Rng { get; }

    public EventSchemaRegistry EventSchemas { get; }

    public EventSubscriptionIndex EventSubscriptions { get; }

    public BoundedEventQueue EventQueue { get; }

    public EventDispatcher EventDispatcher { get; }

    public CommitCoordinator CommitCoordinator { get; }

    public CausalEventLoop CausalEventLoop { get; }

    public SchedulePlanProcessorScheduler Scheduler { get; }

    public ObjectRegistry ObjectRegistry { get; }

    public DefinitionRegistry Definitions { get; }

    public IReadOnlyList<IWorldModule> Modules { get; }

    public int LoadedModCount { get; }

    public IServiceProvider ServiceProvider => this;

    public static Result<HeadlessWorldRuntime> CreateFresh(
        HeadlessHostOptions options,
        WorldId worldId,
        ulong epoch)
    {
        IReadOnlyList<TimeDomainState> timeDomains;
        if (options.InitialTimeDomains is { } supplied)
        {
            timeDomains = supplied.ToArray();
        }
        else
        {
            timeDomains = new[]
            {
                new TimeDomainState(
                    options.GameTimeDomain,
                    0,
                    0,
                    new RationalRate(1, 1),
                    false,
                    TimeDomainPausePolicy.Freeze,
                    0),
            };
        }

        return Build(
            options,
            worldId,
            epoch,
            options.Seed,
            0,
            timeDomains,
            restoredTimers: null,
            restoredQueue: null,
            restoredRngStreams: null);
    }

    public static Result<HeadlessWorldRuntime> CreateRestored(
        HeadlessHostOptions options,
        WorldId worldId,
        ulong epoch,
        HeadlessSnapshotDto? dto)
    {
        if (dto is null)
        {
            return Failure<HeadlessWorldRuntime>(ErrorCode.CorruptData, "Restored snapshot DTO is missing.");
        }

        SnapshotContext context = new(
            worldId,
            dto.CompletedTick,
            0,
            options.RuntimeVersion,
            options.ContentSetHash);
        Result<Unit> validation = HeadlessSnapshotValidator.Validate(dto, in context, options);
        if (!validation.IsSuccess)
        {
            return Result<HeadlessWorldRuntime>.Failure(validation.Error);
        }

        List<TimeDomainState> timeDomains = new(dto.TimeDomains.Length);
        for (int index = 0; index < dto.TimeDomains.Length; index++)
        {
            HeadlessTimeDomainDto domain = dto.TimeDomains[index];
            timeDomains.Add(new TimeDomainState(
                new TimeDomainId(domain.Id),
                domain.ElapsedUnits,
                domain.Remainder,
                new RationalRate(domain.RateNumerator, domain.RateDenominator),
                domain.IsPaused,
                (TimeDomainPausePolicy)domain.PausePolicy,
                domain.LastAdvancedTick));
        }

        Result<IReadOnlyList<HeadlessRestoredRngStream>> rngStreams =
            HeadlessSnapshotMapper.MapRngStreams(dto, worldId);
        if (!rngStreams.IsSuccess)
        {
            return Result<HeadlessWorldRuntime>.Failure(rngStreams.Error);
        }

        Result<TimerSnapshot> timers = HeadlessSnapshotMapper.MapTimerSnapshot(dto.Timers, worldId);
        if (!timers.IsSuccess)
        {
            return Result<HeadlessWorldRuntime>.Failure(timers.Error);
        }

        Result<EventQueueSnapshot> eventQueue = HeadlessSnapshotMapper.MapEventQueueSnapshot(dto.EventQueue, worldId);
        if (!eventQueue.IsSuccess)
        {
            return Result<HeadlessWorldRuntime>.Failure(eventQueue.Error);
        }

        return Build(
            options,
            worldId,
            epoch,
            dto.WorldSeed,
            dto.CompletedTick,
            timeDomains,
            timers.Value,
            eventQueue.Value,
            rngStreams.Value);
    }

    public TickInput Freeze(long targetTick)
    {
        return new TickInput(
            targetTick,
            Array.Empty<ICommand>(),
            Array.Empty<CommandResult>(),
            targetTick);
    }

    public Result<int> DeliverDue(long tick, int maxTimers)
    {
        _ = tick;
        Result<TimeDomainState> domain = TimeService.GetDomain(Options.GameTimeDomain);
        if (!domain.IsSuccess)
        {
            return Result<int>.Failure(domain.Error);
        }

        TimeDomainState state = domain.Value;
        if (state.IsPaused && state.PausePolicy == TimeDomainPausePolicy.Freeze)
        {
            return Result<int>.Success(0);
        }

        IReadOnlyList<TimerRecord> due = Timers.PopDue(
            Options.GameTimeDomain,
            state.ElapsedUnits,
            maxTimers);
        return Result<int>.Success(due.Count);
    }

    public TickReadSnapshot Create(long tick)
    {
        return new TickReadSnapshot(WorldId, Epoch, tick, tick);
    }

    public Result<Unit> Run(long tick)
    {
        _ = tick;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Validate(long tick)
    {
        if (TimeService.CurrentTick.Value != tick)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Time service current tick does not match the tick being validated.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TimeTick={TimeService.CurrentTick.Value}; ExpectedTick={tick}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<long> Publish(long completedTick)
    {
        if (completedTick < 0)
        {
            return Result<long>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot barrier completed tick must be non-negative."));
        }

        if (TimeService.CurrentTick.Value != completedTick)
        {
            return Result<long>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Snapshot barrier observed an inconsistent time service tick.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TimeTick={TimeService.CurrentTick.Value}; CompletedTick={completedTick}.")));
        }

        return Result<long>.Success(completedTick);
    }

    public Result<string> TryComputeStateHash(long completedTick)
    {
        if (_disposed)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "World runtime is disposed."));
        }

        try
        {
            HeadlessSnapshotDto dto = CaptureDto(completedTick);
            byte[] payload = _codec.Encode<HeadlessSnapshotDto>(
                HeadlessHostConstants.HostSnapshotSchema,
                HeadlessHostConstants.HostSnapshotSchemaVersion,
                dto);
            byte[] digest = SHA256.HashData(payload);
            return Result<string>.Success(Convert.ToHexString(digest).ToLowerInvariant());
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or JsonException)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Failed to compute deterministic state hash.",
                exception.GetType().Name + ": " + exception.Message));
        }
    }

    public IReadOnlyList<SnapshotChunk> CaptureChunk(in SnapshotContext context)
    {
        if (_disposed)
        {
            throw new InvalidOperationException("World runtime is disposed and cannot capture a snapshot.");
        }

        if (context.WorldId != WorldId)
        {
            throw new InvalidOperationException(
                "Snapshot context world identity does not match the world runtime.");
        }

        HeadlessSnapshotDto dto = CaptureDto(context.CompletedTick);
        byte[] payload = _codec.Encode<HeadlessSnapshotDto>(
            HeadlessHostConstants.HostSnapshotSchema,
            HeadlessHostConstants.HostSnapshotSchemaVersion,
            dto);
        SnapshotChunk chunk = new(
            new SnapshotChunkId(HeadlessHostConstants.HostSnapshotChunkId),
            HeadlessHostConstants.HostSnapshotSchema,
            HeadlessHostConstants.HostSnapshotSchemaVersion,
            HeadlessHostConstants.HostSnapshotParticipantId,
            true,
            new ReadOnlyMemory<byte>(payload),
            SnapshotChecksum.ComputeChunkChecksum(payload));
        return Array.AsReadOnly(new[] { chunk });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Definitions.Dispose();
        ObjectRegistry.Dispose();
    }

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (serviceType is null)
        {
            return null;
        }

        if (serviceType == typeof(ITimeService))
        {
            return TimeService;
        }

        if (serviceType == typeof(ITimerService))
        {
            return Timers;
        }

        if (serviceType == typeof(IRandomService))
        {
            return Rng;
        }

        if (serviceType == typeof(IObjectRegistry))
        {
            return ObjectRegistry;
        }

        if (serviceType == typeof(IDefinitionRegistry))
        {
            return Definitions;
        }

        if (serviceType == typeof(IEventQueue))
        {
            return EventQueue;
        }

        if (serviceType == typeof(IEventDispatcher))
        {
            return EventDispatcher;
        }

        if (serviceType == typeof(ICommitCoordinator))
        {
            return CommitCoordinator;
        }

        if (serviceType == typeof(ICausalEventLoop))
        {
            return CausalEventLoop;
        }

        if (serviceType == typeof(IProcessorScheduler))
        {
            return Scheduler;
        }

        if (serviceType == typeof(IServiceProvider))
        {
            return this;
        }

        return null;
    }

    private static Result<HeadlessWorldRuntime> Build(
        HeadlessHostOptions options,
        WorldId worldId,
        ulong epoch,
        ulong worldSeed,
        long initialCompletedTick,
        IReadOnlyList<TimeDomainState> timeDomains,
        TimerSnapshot? restoredTimers,
        EventQueueSnapshot? restoredQueue,
        IReadOnlyList<HeadlessRestoredRngStream>? restoredRngStreams)
    {
        bool restored = restoredTimers is not null || restoredQueue is not null || restoredRngStreams is not null;
        ErrorCode dataError = restored ? ErrorCode.CorruptData : ErrorCode.ValidationFailed;

        if (worldId.IsEmpty || epoch == 0)
        {
            return Failure<HeadlessWorldRuntime>(
                dataError,
                "World identity or epoch is invalid.");
        }

        if (initialCompletedTick < 0)
        {
            return Failure<HeadlessWorldRuntime>(
                dataError,
                "Initial completed tick must be non-negative.");
        }

        if (timeDomains is null || timeDomains.Count == 0)
        {
            return Failure<HeadlessWorldRuntime>(dataError, "World time domain state is missing.");
        }

        bool hasGameDomain = false;
        for (int index = 0; index < timeDomains.Count; index++)
        {
            if (timeDomains[index] is null)
            {
                return Failure<HeadlessWorldRuntime>(dataError, "World time domain state contains a null entry.");
            }

            if (timeDomains[index].Id == options.GameTimeDomain)
            {
                hasGameDomain = true;
            }
        }

        if (!hasGameDomain)
        {
            return Failure<HeadlessWorldRuntime>(
                dataError,
                "World time domain state must include GameTimeDomain.",
                $"GameTimeDomain='{options.GameTimeDomain.Value}'.");
        }

        TimeDomainService timeService;
        try
        {
            timeService = new TimeDomainService(new SimulationTick(initialCompletedTick), timeDomains);
        }
        catch (Exception exception) when (exception is ArgumentException or ArgumentOutOfRangeException)
        {
            return Failure<HeadlessWorldRuntime>(
                dataError,
                "World time domain state is invalid.",
                exception.GetType().Name + ": " + exception.Message);
        }

        TimeDomainId[] orderedDomainIds = new TimeDomainId[timeDomains.Count];
        for (int index = 0; index < timeDomains.Count; index++)
        {
            orderedDomainIds[index] = timeDomains[index].Id;
        }

        Array.Sort(orderedDomainIds, static (left, right) => left.CompareTo(right));

        TimerService timers;
        if (restoredTimers is not null)
        {
            Result<TimerService> restoredTimerResult = TimerService.RestoreSnapshot(restoredTimers);
            if (!restoredTimerResult.IsSuccess)
            {
                return Result<HeadlessWorldRuntime>.Failure(restoredTimerResult.Error);
            }

            timers = restoredTimerResult.Value;
        }
        else
        {
            timers = new TimerService();
        }

        EventSchemaRegistry eventSchemas = new(EventRequirement.Optional);
        EventSubscriptionIndex eventSubscriptions = new();
        BoundedEventQueue eventQueue;
        if (restoredQueue is not null)
        {
            Result<BoundedEventQueue> restoredQueueResult = BoundedEventQueue.Restore(restoredQueue, eventSchemas);
            if (!restoredQueueResult.IsSuccess)
            {
                return Result<HeadlessWorldRuntime>.Failure(restoredQueueResult.Error);
            }

            eventQueue = restoredQueueResult.Value;
        }
        else
        {
            eventQueue = new BoundedEventQueue(
                options.EventQueueCapacity,
                HeadlessHostConstants.HostSystemSourceId,
                eventSchemas);
        }

        EventDispatcher eventDispatcher = new(
            eventSchemas,
            eventSubscriptions,
            eventQueue,
            new EventDispatcherOptions { MaxCommandProposalsPerRound = options.MaxCommandsPerTick });

        RngService rng = new(worldId, worldSeed);
        List<RngStreamKey> rngKeys = new();
        Result<RngStreamKey> hostKeyResult = HeadlessHostConstants.HostRngStreamKey(worldId);
        if (!hostKeyResult.IsSuccess)
        {
            return Result<HeadlessWorldRuntime>.Failure(hostKeyResult.Error);
        }

        RngStreamKey hostRngKey = hostKeyResult.Value;
        if (restoredRngStreams is not null)
        {
            bool hasHostStream = false;
            for (int index = 0; index < restoredRngStreams.Count; index++)
            {
                HeadlessRestoredRngStream stream = restoredRngStreams[index];
                Result<IRandomStream> restoredStream = rng.Restore(stream.Key, stream.State);
                if (!restoredStream.IsSuccess)
                {
                    return Result<HeadlessWorldRuntime>.Failure(restoredStream.Error);
                }

                rngKeys.Add(stream.Key);
                if (stream.Key == hostRngKey)
                {
                    hasHostStream = true;
                }
            }

            if (!hasHostStream)
            {
                return Failure<HeadlessWorldRuntime>(
                    ErrorCode.CorruptData,
                    "Restored RNG state does not contain the host determinism stream.");
            }
        }
        else
        {
            Result<IRandomStream> opened = rng.Open(hostRngKey);
            if (!opened.IsSuccess)
            {
                return Result<HeadlessWorldRuntime>.Failure(opened.Error);
            }

            rngKeys.Add(hostRngKey);
        }

        rngKeys.Sort(static (left, right) =>
        {
            int comparison = left.OwnerId.CompareTo(right.OwnerId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.StreamName, right.StreamName);
            return comparison != 0 ? comparison : left.StreamVersion.CompareTo(right.StreamVersion);
        });

        CommandHandlerRegistry commandHandlers = new();
        CommitCoordinator commitCoordinator = new(
            worldId,
            commandHandlers,
            new HeadlessCommandEnvelopeProvider(),
            idempotencyCache: null,
            versionSource: null,
            options: new CommitCoordinatorOptions
            {
                IsCommitAuthorized = true,
                MaxCommands = options.MaxCommandsPerTick,
                CommitPhaseOrdinal = 50,
                HandlerExceptionPolicy = HandlerExceptionPolicy.CoreInvariantViolation,
            });
        CausalEventLoop causalEventLoop = new(
            worldId,
            eventDispatcher,
            commitCoordinator,
            eventQueue,
            eventQueue);

        ISimulationProcessor[] processors = options.ExtraProcessors is { } extraProcessors
            ? extraProcessors.ToArray()
            : Array.Empty<ISimulationProcessor>();
        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(0, processors);
        if (!planResult.IsSuccess)
        {
            return Result<HeadlessWorldRuntime>.Failure(planResult.Error);
        }

        SchedulePlanProcessorScheduler scheduler = new(planResult.Value);
        ObjectRegistry objectRegistry = new(worldId, epoch);
        DefinitionRegistry definitions = new();
        Result<int> modResult = ApplyModRequests(options, definitions);
        if (!modResult.IsSuccess)
        {
            definitions.Dispose();
            objectRegistry.Dispose();
            return Result<HeadlessWorldRuntime>.Failure(modResult.Error);
        }

        WorldOptions simulationOptions = new(
            worldId,
            worldSeed,
            options.MaxCausalRounds,
            options.MaxEventsPerTick,
            options.MaxCommandsPerTick);
        IReadOnlyList<IWorldModule> modules = options.Modules is { } configuredModules
            ? Array.AsReadOnly(configuredModules.ToArray())
            : Array.Empty<IWorldModule>();
        JsonSnapshotCodec codec;
        try
        {
            codec = HeadlessSnapshotCodecFactory.Create();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            definitions.Dispose();
            objectRegistry.Dispose();
            return Failure<HeadlessWorldRuntime>(
                ErrorCode.InternalError,
                "Failed to create snapshot codec.",
                exception.GetType().Name + ": " + exception.Message);
        }

        HeadlessWorldRuntime runtime = new(
            options,
            worldId,
            epoch,
            worldSeed,
            initialCompletedTick,
            simulationOptions,
            orderedDomainIds,
            rngKeys.ToArray(),
            codec,
            timeService,
            timers,
            rng,
            eventSchemas,
            eventSubscriptions,
            eventQueue,
            eventDispatcher,
            commitCoordinator,
            causalEventLoop,
            scheduler,
            objectRegistry,
            definitions,
            modules,
            modResult.Value);
        return Result<HeadlessWorldRuntime>.Success(runtime);
    }

    private static Result<int> ApplyModRequests(HeadlessHostOptions options, DefinitionRegistry definitions)
    {
        IReadOnlyList<HeadlessModRequest>? requests = options.ModRequests;
        if (requests is null || requests.Count == 0)
        {
            return Result<int>.Success(0);
        }

        if (options.ModPackageSource is null)
        {
            return Failure<int>(
                ErrorCode.ValidationFailed,
                "ModPackageSource is required to load configured mod requests.");
        }

        List<HeadlessModRequest> ordered = new(requests.Count);
        for (int index = 0; index < requests.Count; index++)
        {
            HeadlessModRequest? request = requests[index];
            if (request is null ||
                string.IsNullOrWhiteSpace(request.ModId) ||
                string.IsNullOrWhiteSpace(request.Version))
            {
                return Failure<int>(
                    ErrorCode.ValidationFailed,
                    "Mod request must contain non-empty ModId and Version.");
            }

            ordered.Add(request);
        }

        ordered.Sort(static (left, right) =>
        {
            int comparison = string.CompareOrdinal(left.ModId, right.ModId);
            return comparison != 0 ? comparison : string.CompareOrdinal(left.Version, right.Version);
        });

        ModRegistry registry = new();
        ModHostCapabilityPolicy capabilityPolicy = new();
        ModLifecycleCoordinator coordinator = new(
            registry,
            new ModSemanticVersion(1, 0, 0),
            capabilityPolicy,
            safePointGate: registry.SafePointGate,
            referenceProbe: null,
            definitionRegistry: definitions,
            ownedResourceCleaner: null,
            activeReferenceCleaner: null,
            transferMigrator: null);
        int loadedCount = 0;
        for (int index = 0; index < ordered.Count; index++)
        {
            HeadlessModRequest request = ordered[index];
            Result<ModPackage> packageResult = options.ModPackageSource.Load(request.ModId, request.Version);
            if (!packageResult.IsSuccess)
            {
                return Result<int>.Failure(packageResult.Error);
            }

            Result<Unit> validateResult = coordinator.ValidateAndPlan(
                packageResult.Value,
                out ModActivationPlan? plan,
                out IReadOnlyList<ModValidationDiagnostic> diagnostics);
            if (!validateResult.IsSuccess)
            {
                return Failure<int>(
                    validateResult.Error.Code,
                    validateResult.Error.Message,
                    CombineModDiagnostics(validateResult.Error.Detail, diagnostics));
            }

            if (plan is null)
            {
                return Failure<int>(
                    ErrorCode.ValidationFailed,
                    "Mod validation succeeded without an activation plan.");
            }

            Result<Unit> registerResult = registry.Register(plan);
            if (!registerResult.IsSuccess)
            {
                return Result<int>.Failure(registerResult.Error);
            }

            Result<Unit> applyResult = coordinator.ApplyAtSafePoint(plan);
            if (!applyResult.IsSuccess)
            {
                return Result<int>.Failure(applyResult.Error);
            }

            loadedCount++;
        }

        return Result<int>.Success(loadedCount);
    }

    private HeadlessSnapshotDto CaptureDto(long completedTick)
    {
        if (_disposed)
        {
            throw new InvalidOperationException("World runtime is disposed.");
        }

        if (completedTick < 0 || TimeService.CurrentTick.Value != completedTick)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Cannot capture snapshot at tick {completedTick}; time service is at tick {TimeService.CurrentTick.Value}."));
        }

        HeadlessTimeDomainDto[] domains = new HeadlessTimeDomainDto[_timeDomainIds.Length];
        for (int index = 0; index < _timeDomainIds.Length; index++)
        {
            TimeDomainId domainId = _timeDomainIds[index];
            Result<TimeDomainState> state = TimeService.GetDomain(domainId);
            if (!state.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Failed to capture time domain '{domainId.Value}': {state.Error.Message}");
            }

            domains[index] = HeadlessSnapshotMapper.MapTimeDomain(state.Value);
        }

        HeadlessRngStreamDto[] rngStreams = new HeadlessRngStreamDto[_rngKeys.Length];
        for (int index = 0; index < _rngKeys.Length; index++)
        {
            RngStreamKey key = _rngKeys[index];
            Result<IRandomStream> stream = Rng.Open(key);
            if (!stream.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Failed to capture RNG stream '{key.StreamName}': {stream.Error.Message}");
            }

            rngStreams[index] = HeadlessSnapshotMapper.MapRngStream(key, stream.Value.Capture());
        }

        Result<TimerSnapshot> timerSnapshot = Timers.ExportSnapshot();
        if (!timerSnapshot.IsSuccess)
        {
            throw new InvalidOperationException(
                "Failed to export timer state: " + timerSnapshot.Error.Message);
        }

        Result<EventQueueSnapshot> queueSnapshot = EventQueue.ExportSnapshot(EventQueue.CurrentCausalRound);
        if (!queueSnapshot.IsSuccess)
        {
            throw new InvalidOperationException(
                "Failed to export event queue state: " + queueSnapshot.Error.Message);
        }

        return new HeadlessSnapshotDto
        {
            FormatVersion = HeadlessHostConstants.SnapshotFormatVersion,
            WorldIdHigh = WorldId.High,
            WorldIdLow = WorldId.Low,
            WorldSeed = WorldSeed,
            CompletedTick = completedTick,
            TimeDomains = domains,
            RngStreams = rngStreams,
            Timers = HeadlessSnapshotMapper.MapTimerSnapshot(timerSnapshot.Value),
            EventQueue = HeadlessSnapshotMapper.MapEventQueueSnapshot(queueSnapshot.Value),
        };
    }

    private static string CombineModDiagnostics(
        string? existingDetail,
        IReadOnlyList<ModValidationDiagnostic> diagnostics)
    {
        if (diagnostics is null || diagnostics.Count == 0)
        {
            return existingDetail ?? string.Empty;
        }

        StringBuilder builder = new();
        if (!string.IsNullOrWhiteSpace(existingDetail))
        {
            builder.Append(existingDetail);
            builder.Append(' ');
        }

        for (int index = 0; index < diagnostics.Count; index++)
        {
            ModValidationDiagnostic? diagnostic = diagnostics[index];
            if (diagnostic is null)
            {
                continue;
            }

            if (index > 0)
            {
                builder.Append("; ");
            }

            builder.Append(diagnostic.Code);
            builder.Append(": ");
            builder.Append(diagnostic.Message);
        }

        return builder.ToString();
    }

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
    {
        return Result<T>.Failure(new GsrError(code, message, detail));
    }
}

internal sealed class HeadlessCommandEnvelopeProvider : ICommandEnvelopeProvider
{
    public Result<CommandEnvelope> Resolve(ICommand command)
    {
        _ = command;
        return Result<CommandEnvelope>.Failure(new GsrError(
            ErrorCode.NotFound,
            "No command handler envelope provider is registered in the headless core profile.",
            "Headless hosts without domain command handlers reject command envelopes."));
    }
}

internal interface IHeadlessWorldSession : ISimulationWorld
{
    HeadlessWorldRuntime? Runtime { get; }
}

internal sealed class HeadlessTickWorldSession : IHeadlessWorldSession
{
    private readonly HeadlessWorldRuntime _runtime;
    private readonly TickCoordinator _coordinator;
    private bool _disposed;

    public HeadlessTickWorldSession(HeadlessWorldRuntime runtime)
    {
        _runtime = runtime;
        _coordinator = new TickCoordinator(
            runtime.SimulationOptions,
            runtime.Epoch,
            runtime,
            runtime.TimeService,
            runtime,
            runtime,
            runtime.Scheduler,
            runtime.CommitCoordinator,
            runtime.CausalEventLoop,
            runtime,
            runtime,
            runtime,
            runtime.Modules,
            runtime.ServiceProvider,
            objectRegistry: runtime.ObjectRegistry);
    }

    public HeadlessWorldRuntime? Runtime => _runtime;

    public WorldId Id => _coordinator.Id;

    public ulong Epoch => _coordinator.Epoch;

    public WorldState State => _disposed ? WorldState.Disposed : _coordinator.State;

    public long CompletedTick => _coordinator.CompletedTick;

    public Result<Unit> Configure() => _coordinator.Configure();

    public Result<Unit> Initialize() => _coordinator.Initialize();

    public Result<Unit> Pause() => _coordinator.Pause();

    public Result<Unit> Resume() => _coordinator.Resume();

    public TickResult AdvanceOneTick() => _coordinator.AdvanceOneTick();

    public Result<Unit> BeginStop() => _coordinator.BeginStop();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _coordinator.Dispose();
        }
        finally
        {
            _runtime.Dispose();
        }
    }
}

internal sealed class HeadlessRestoredWorldSession : IHeadlessWorldSession
{
    private readonly object _sync = new();
    private readonly HeadlessHostOptions _options;
    private readonly WorldId _worldId;
    private readonly ulong _epoch;
    private readonly HeadlessRestoreSlot _restoreSlot;
    private WorldState _state = WorldState.Created;
    private long _completedTick;
    private HeadlessWorldRuntime? _runtime;
    private SimulationRunner? _runner;
    private IReadOnlyList<IWorldModule> _initializedModules = Array.Empty<IWorldModule>();
    private bool _stopAttempted;
    private GsrError? _stopError;
    private bool _disposed;

    public HeadlessRestoredWorldSession(
        HeadlessHostOptions options,
        WorldId worldId,
        ulong epoch,
        HeadlessRestoreSlot restoreSlot)
    {
        _options = options;
        _worldId = worldId;
        _epoch = epoch;
        _restoreSlot = restoreSlot;
    }

    public HeadlessWorldRuntime? Runtime => _runtime;

    public WorldId Id => _worldId;

    public ulong Epoch => _epoch;

    public WorldState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public long CompletedTick
    {
        get
        {
            lock (_sync)
            {
                return _completedTick;
            }
        }
    }

    public Result<Unit> Configure()
    {
        lock (_sync)
        {
            if (_state != WorldState.Created)
            {
                return Failure(ErrorCode.InvalidState, "World can only be configured from the Created state.");
            }

            _state = WorldState.Configured;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Initialize()
    {
        lock (_sync)
        {
            if (_state != WorldState.Configured)
            {
                return Failure(ErrorCode.InvalidState, "World can only be initialized from the Configured state.");
            }

            _state = WorldState.Initializing;
            HeadlessSnapshotDto? dto = _restoreSlot.Dto;
            if (dto is null)
            {
                _state = WorldState.Faulted;
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Restored world initialization requires a restored snapshot state.");
            }

            Result<HeadlessWorldRuntime> runtimeResult = HeadlessWorldRuntime.CreateRestored(
                _options,
                _worldId,
                _epoch,
                dto);
            if (!runtimeResult.IsSuccess)
            {
                _state = WorldState.Faulted;
                return Result<Unit>.Failure(runtimeResult.Error);
            }

            HeadlessWorldRuntime runtime = runtimeResult.Value;
            Result<Unit> modulesResult = InitializeModulesLocked(runtime);
            if (!modulesResult.IsSuccess)
            {
                runtime.Dispose();
                _state = WorldState.Faulted;
                return modulesResult;
            }

            _runtime = runtime;
            _completedTick = dto.CompletedTick;
            _runner = new SimulationRunner(
                _worldId,
                runtime,
                runtime.TimeService,
                runtime,
                runtime,
                runtime.Scheduler,
                runtime.CommitCoordinator,
                runtime.CausalEventLoop,
                runtime,
                new RestoredTickCompletion(this),
                runtime,
                runtime,
                runtime.SimulationOptions.MaxEventsPerTick,
                runtime.SimulationOptions.MaxCommandsPerTick,
                checked((ushort)runtime.SimulationOptions.MaxCausalRounds));
            _state = WorldState.Active;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Pause()
    {
        lock (_sync)
        {
            if (_state != WorldState.Active)
            {
                return Failure(ErrorCode.InvalidState, "World can only be paused from the Active state.");
            }

            _state = WorldState.Paused;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Resume()
    {
        lock (_sync)
        {
            if (_state != WorldState.Paused)
            {
                return Failure(ErrorCode.InvalidState, "World can only be resumed from the Paused state.");
            }

            _state = WorldState.Active;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public TickResult AdvanceOneTick()
    {
        lock (_sync)
        {
            WorldState observedState = _state;
            long completedTick = _completedTick;
            long attemptedTick = completedTick == long.MaxValue ? long.MaxValue : completedTick + 1;
            if (observedState == WorldState.Faulted)
            {
                return new TickResult(
                    _worldId,
                    attemptedTick,
                    completedTick,
                    TickStatus.Faulted,
                    TickPhase.Faulted,
                    Array.Empty<CommandResult>(),
                    new[]
                    {
                        new GsrError(
                            ErrorCode.InvalidState,
                            "World is faulted and cannot advance further ticks."),
                    });
            }

            if (observedState != WorldState.Active)
            {
                return new TickResult(
                    _worldId,
                    attemptedTick,
                    completedTick,
                    TickStatus.Rejected,
                    TickPhase.Idle,
                    Array.Empty<CommandResult>(),
                    new[]
                    {
                        new GsrError(
                            ErrorCode.InvalidState,
                            "World is not Active and cannot advance a Tick.",
                            $"State={observedState}."),
                    });
            }

            SimulationRunner? runner = _runner;
            if (runner is null)
            {
                _state = WorldState.Faulted;
                return new TickResult(
                    _worldId,
                    attemptedTick,
                    completedTick,
                    TickStatus.Faulted,
                    TickPhase.Faulted,
                    Array.Empty<CommandResult>(),
                    new[]
                    {
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Active restored world has no simulation runner."),
                    });
            }

            TickResult result;
            try
            {
                result = runner.AdvanceOneTick(completedTick);
            }
            catch (Exception exception)
            {
                if (_state != WorldState.Disposed)
                {
                    _state = WorldState.Faulted;
                }

                return new TickResult(
                    _worldId,
                    attemptedTick,
                    completedTick,
                    TickStatus.Faulted,
                    TickPhase.Faulted,
                    Array.Empty<CommandResult>(),
                    new[]
                    {
                        new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Simulation runner threw an unexpected exception.",
                            exception.ToString()),
                    });
            }

            if (result.Status == TickStatus.Faulted &&
                _state is WorldState.Active or WorldState.Paused or WorldState.Initializing)
            {
                _state = WorldState.Faulted;
            }

            return result;
        }
    }

    public Result<Unit> BeginStop()
    {
        lock (_sync)
        {
            return StopLocked();
        }
    }

    public void Dispose()
    {
        Result<Unit> stopResult;
        HeadlessWorldRuntime? runtime;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            stopResult = StopLocked();
            _disposed = true;
            _state = WorldState.Disposed;
            runtime = _runtime;
            _runtime = null;
            _runner = null;
        }

        runtime?.Dispose();
        if (!stopResult.IsSuccess)
        {
            throw new InvalidOperationException(
                "World stop failed during Dispose: " + stopResult.Error.Message);
        }
    }

    private Result<Unit> StopLocked()
    {
        if (_state is WorldState.Disposed or WorldState.Stopping)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (_state == WorldState.Initializing)
        {
            return Failure(ErrorCode.InvalidState, "World cannot stop while initialization is in progress.");
        }

        if (_stopAttempted)
        {
            if (_stopError is GsrError previousError)
            {
                _state = WorldState.Faulted;
                return Result<Unit>.Failure(previousError);
            }

            _state = WorldState.Stopping;
            return Result<Unit>.Success(Unit.Value);
        }

        bool wasFaulted = _state == WorldState.Faulted;
        _state = WorldState.Stopping;
        _stopAttempted = true;
        IReadOnlyList<IWorldModule> modulesToStop = _initializedModules;
        _initializedModules = Array.Empty<IWorldModule>();
        Result<Unit> stopResult = StopModules(modulesToStop, wasFaulted);
        if (!stopResult.IsSuccess)
        {
            _stopError = stopResult.Error;
            _state = WorldState.Faulted;
            return stopResult;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> InitializeModulesLocked(HeadlessWorldRuntime runtime)
    {
        IReadOnlyList<IWorldModule> modules = runtime.Modules;
        if (modules.Count == 0)
        {
            _initializedModules = Array.Empty<IWorldModule>();
            return Result<Unit>.Success(Unit.Value);
        }

        List<IWorldModule> ordered = new(modules.Count);
        for (int index = 0; index < modules.Count; index++)
        {
            ordered.Add(modules[index]);
        }

        ordered.Sort(static (left, right) =>
        {
            int comparison = left.InitializationOrder.CompareTo(right.InitializationOrder);
            return comparison != 0 ? comparison : string.CompareOrdinal(left.ModuleId, right.ModuleId);
        });
        WorldInitializationContext context = new(
            runtime.SimulationOptions,
            runtime.ServiceProvider,
            runtime.ObjectRegistry);
        List<IWorldModule> initialized = new(ordered.Count);
        GsrError? failure = null;
        for (int index = 0; index < ordered.Count; index++)
        {
            IWorldModule module = ordered[index];
            Result<Unit> initializeResult;
            try
            {
                initializeResult = module.Initialize(context);
            }
            catch (Exception exception)
            {
                failure = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "World module initialization threw an unexpected exception.",
                    $"ModuleId={module.ModuleId}; {exception.GetType().Name}: {exception.Message}");
                break;
            }

            if (!initializeResult.IsSuccess)
            {
                GsrError error = initializeResult.Error;
                failure = new GsrError(
                    error.Code == ErrorCode.None ? ErrorCode.InternalError : error.Code,
                    string.IsNullOrWhiteSpace(error.Message)
                        ? "World module initialization failed."
                        : error.Message,
                    AppendDetail(error.Detail, $"ModuleId={module.ModuleId}."));
                break;
            }

            initialized.Add(module);
        }

        if (failure is GsrError initializationError)
        {
            IReadOnlyList<IWorldModule> toStop = Array.AsReadOnly(initialized.ToArray());
            Result<Unit> rollback = StopModules(toStop, isFaulted: true);
            GsrError finalError = rollback.IsSuccess
                ? initializationError
                : new GsrError(
                    initializationError.Code,
                    initializationError.Message,
                    AppendDetail(
                        initializationError.Detail,
                        "Rollback failures: " + rollback.Error.Message));
            _initializedModules = Array.Empty<IWorldModule>();
            return Result<Unit>.Failure(finalError);
        }

        _initializedModules = Array.AsReadOnly(initialized.ToArray());
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> StopModules(IReadOnlyList<IWorldModule> modules, bool isFaulted)
    {
        GsrError? firstFailure = null;
        List<string> additionalFailures = new();
        WorldShutdownContext context = new(_worldId, isFaulted);
        for (int index = modules.Count - 1; index >= 0; index--)
        {
            IWorldModule module = modules[index];
            GsrError? moduleFailure = null;
            try
            {
                Result<Unit> stopResult = module.Stop(context);
                if (!stopResult.IsSuccess)
                {
                    GsrError error = stopResult.Error;
                    moduleFailure = new GsrError(
                        error.Code == ErrorCode.None ? ErrorCode.InternalError : error.Code,
                        string.IsNullOrWhiteSpace(error.Message)
                            ? "World module stop failed."
                            : error.Message,
                        AppendDetail(error.Detail, $"ModuleId={module.ModuleId}."));
                }
            }
            catch (Exception exception)
            {
                moduleFailure = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "World module stop threw an unexpected exception.",
                    $"ModuleId={module.ModuleId}; {exception.GetType().Name}: {exception.Message}");
            }

            if (moduleFailure is GsrError failure)
            {
                if (firstFailure is null)
                {
                    firstFailure = failure;
                }
                else
                {
                    additionalFailures.Add(failure.Message + " " + failure.Detail);
                }
            }
        }

        if (firstFailure is GsrError primaryFailure && additionalFailures.Count > 0)
        {
            return Result<Unit>.Failure(new GsrError(
                primaryFailure.Code,
                primaryFailure.Message,
                AppendDetail(
                    primaryFailure.Detail,
                    "Additional stop failures: " + string.Join("; ", additionalFailures))));
        }

        return firstFailure is GsrError stopFailure
            ? Result<Unit>.Failure(stopFailure)
            : Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> MarkCompleted(long tick)
    {
        lock (_sync)
        {
            if (_state is not (WorldState.Active or WorldState.Paused))
            {
                return Failure(
                    ErrorCode.InvalidState,
                    "CompletedTick can only advance while the world is Active or Paused.",
                    $"State={_state}; Tick={tick}.");
            }

            if (_completedTick == long.MaxValue || tick != _completedTick + 1)
            {
                return Failure(
                    ErrorCode.CoreInvariantViolation,
                    "Tick completion is out of sequence.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CompletedTick={_completedTick}; RequestedTick={tick}."));
            }

            _completedTick = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }

    private static string AppendDetail(string? detail, string addition)
    {
        return string.IsNullOrWhiteSpace(detail) ? addition : detail + " " + addition;
    }

    private sealed class RestoredTickCompletion : ITickCompletion
    {
        private readonly HeadlessRestoredWorldSession _owner;

        public RestoredTickCompletion(HeadlessRestoredWorldSession owner)
        {
            _owner = owner;
        }

        public Result<Unit> MarkCompleted(long tick) => _owner.MarkCompleted(tick);
    }
}

internal sealed class HeadlessRestoreSlot
{
    public HeadlessSnapshotDto? Dto { get; private set; }

    public void Set(HeadlessSnapshotDto dto)
    {
        Dto = dto ?? throw new ArgumentNullException(nameof(dto));
    }
}

internal sealed class HeadlessCaptureParticipant : ISnapshotParticipant
{
    private readonly HeadlessWorldRuntime _runtime;

    public HeadlessCaptureParticipant(HeadlessWorldRuntime runtime)
    {
        _runtime = runtime;
    }

    public string ParticipantId => HeadlessHostConstants.HostSnapshotParticipantId;

    public int CaptureOrder => 0;

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        return _runtime.CaptureChunk(in context);
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = chunks;
        _ = identities;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Capture participant cannot restore."));
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = identities;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Capture participant cannot restore."));
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        _ = context;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Capture participant cannot restore."));
    }
}

internal sealed class HeadlessRestoreParticipant : ISnapshotParticipant
{
    private readonly HeadlessHostOptions _options;
    private readonly HeadlessRestoreSlot _slot;
    private readonly JsonSnapshotCodec _codec;

    public HeadlessRestoreParticipant(
        HeadlessHostOptions options,
        HeadlessRestoreSlot slot,
        JsonSnapshotCodec codec)
    {
        _options = options;
        _slot = slot;
        _codec = codec;
    }

    public string ParticipantId => HeadlessHostConstants.HostSnapshotParticipantId;

    public int CaptureOrder => 0;

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        _ = context;
        throw new InvalidOperationException("Restore participant is not used for capture.");
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        _ = identities;
        if (chunks is null || chunks.Count != 1)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Headless snapshot must contain exactly one participant chunk.");
        }

        SnapshotChunk chunk = chunks[0];
        if (chunk.Schema != HeadlessHostConstants.HostSnapshotSchema ||
            chunk.SchemaVersion != HeadlessHostConstants.HostSnapshotSchemaVersion)
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Headless snapshot chunk schema/version is unsupported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{chunk.Schema.Value}'; Version={chunk.SchemaVersion}."));
        }

        if (!string.Equals(chunk.OwnerModuleId, ParticipantId, StringComparison.Ordinal))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Headless snapshot chunk owner module does not match the participant.");
        }

        if (!chunk.Required)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Headless snapshot chunk must be marked required.");
        }

        if (!string.Equals(chunk.ChunkId.Value, HeadlessHostConstants.HostSnapshotChunkId, StringComparison.Ordinal))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Headless snapshot chunk identifier is unsupported.",
                $"ChunkId='{chunk.ChunkId.Value}'.");
        }

        Result<HeadlessSnapshotDto> decoded = _codec.Decode<HeadlessSnapshotDto>(
            chunk.Schema,
            chunk.SchemaVersion,
            chunk.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<Unit>.Failure(decoded.Error);
        }

        Result<Unit> validation = HeadlessSnapshotValidator.Validate(decoded.Value, in context, _options);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        _slot.Set(decoded.Value);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = identities;
        if (_slot.Dto is null)
        {
            return Failure(
                ErrorCode.InvalidState,
                "Headless snapshot state has not been restored in Phase A.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        HeadlessSnapshotDto? dto = _slot.Dto;
        if (dto is null)
        {
            return Failure(
                ErrorCode.InvalidState,
                "Headless snapshot state is missing during validation.");
        }

        return HeadlessSnapshotValidator.Validate(dto, in context, _options);
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }
}

internal sealed class HeadlessRestoreStagingFactory : IStagingWorldFactory
{
    private readonly HeadlessHostOptions _options;
    private readonly HeadlessRestoreSlot _slot;

    public HeadlessRestoreStagingFactory(HeadlessHostOptions options, HeadlessRestoreSlot slot)
    {
        _options = options;
        _slot = slot;
    }

    public Result<ISimulationWorld> CreateStaging(in StagingWorldRequest request)
    {
        if (request is null)
        {
            return Result<ISimulationWorld>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Staging world request is null."));
        }

        if (request.WorldId.IsEmpty || request.WorldEpoch == 0)
        {
            return Result<ISimulationWorld>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Staging world request identity or epoch is invalid."));
        }

        HeadlessRestoredWorldSession session = new(
            _options,
            request.WorldId,
            request.WorldEpoch,
            _slot);
        return Result<ISimulationWorld>.Success(session);
    }
}

internal sealed class HeadlessHostWorldSlot : IRestoreHostSlot
{
    private readonly HeadlessHost _host;

    public HeadlessHostWorldSlot(HeadlessHost host)
    {
        _host = host;
    }

    public ISimulationWorld? CurrentWorld => _host.CurrentWorldForRestore;

    public Result<WorldSwapResult> ActivateAndSwap(WorldSwapRequest request)
    {
        return _host.ActivateRestoreSwap(request);
    }
}

