using System.Globalization;
using System.Security.Cryptography;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Lifecycle;

namespace Gsr.Mods.Contracts
{
    /// <summary>Coarse classification of the runtime safe-point context.</summary>
    public enum SafePointState : byte
    {
        Open = 0,
        TickExecuting = 1,
        ActionBatchActive = 2,
        DomainTransactionActive = 3,
        CallbackActive = 4,
        BatchBarrierPending = 5,
    }

    /// <summary>
    /// Strongly typed runtime activity snapshot captured from the host execution probe. A safe point is open only
    /// when no tick, ActionBatch, domain transaction, in-flight batch epoch, or callback is active.
    /// </summary>
    public sealed record SafePointContext(
        bool IsTickExecuting,
        bool HasActiveActionBatch,
        bool HasActiveDomainTransaction,
        int ActiveBatchCount,
        long? InFlightDefinitionsEpoch,
        bool IsInCallback)
    {
        public static SafePointContext Idle(long? inFlightDefinitionsEpoch = null)
            => new(false, false, false, 0, inFlightDefinitionsEpoch, false);

        public bool IsValid =>
            ActiveBatchCount >= 0 &&
            (InFlightDefinitionsEpoch is null || InFlightDefinitionsEpoch >= 0);

        public SafePointState State
        {
            get
            {
                if (!IsValid)
                {
                    return SafePointState.BatchBarrierPending;
                }

                if (IsInCallback)
                {
                    return SafePointState.CallbackActive;
                }

                if (IsTickExecuting)
                {
                    return SafePointState.TickExecuting;
                }

                if (HasActiveDomainTransaction)
                {
                    return SafePointState.DomainTransactionActive;
                }

                if (HasActiveActionBatch || ActiveBatchCount > 0)
                {
                    return SafePointState.ActionBatchActive;
                }

                return InFlightDefinitionsEpoch is not null
                    ? SafePointState.BatchBarrierPending
                    : SafePointState.Open;
            }
        }

        public bool IsSafePoint => IsValid && State == SafePointState.Open;

        public string Describe()
        {
            string inFlight = InFlightDefinitionsEpoch is { } epoch
                ? epoch.ToString(CultureInfo.InvariantCulture)
                : "none";
            return FormattableString.Invariant(
                $"State={State}; TickExecuting={IsTickExecuting}; ActiveActionBatch={HasActiveActionBatch}; ActiveDomainTransaction={HasActiveDomainTransaction}; ActiveBatchCount={ActiveBatchCount}; InFlightDefinitionsEpoch={inFlight}; InCallback={IsInCallback}.");
        }
    }

    /// <summary>Token returned by a successful safe-point entry; passed back to exit the gate.</summary>
    public readonly record struct SafePointLease(int LeaseId, string Operation);

    /// <summary>Host execution probe that reports tick, ActionBatch, domain transaction, and callback activity.</summary>
    public interface IExecutionActivityProbe
    {
        SafePointContext Capture();
    }

    /// <summary>Default probe for hosts without active execution yet; always reports an open safe point.</summary>
    public sealed class IdleExecutionActivityProbe : IExecutionActivityProbe
    {
        public static IdleExecutionActivityProbe Instance { get; } = new();

        private IdleExecutionActivityProbe()
        {
        }

        public SafePointContext Capture() => SafePointContext.Idle();
    }

    /// <summary>
    /// Strongly typed safe-point and scheduling batch barrier port. Implementations reject entry while runtime
    /// activity is in progress, from callbacks, or on nested/reentrant entry.
    /// </summary>
    public interface ISafePointGate
    {
        SafePointContext CaptureContext();

        Result<SafePointLease> TryEnterSafePoint(string operation);

        Result<SafePointLease> WaitForBatchBarrier(string operation);

        void ExitSafePoint(SafePointLease lease);
    }

    /// <summary>
    /// Default in-process safe-point gate backed by an injected execution activity probe. Concurrent callers from
    /// different flows are permitted to enter (mutating owners serialize themselves); synchronous reentrant entry
    /// on the same async flow is rejected as callback/reentry. Hosts may replace this gate to block on a scheduler
    /// batch barrier in <see cref="WaitForBatchBarrier"/>.
    /// </summary>
    public sealed class ExecutionSafePointGate : ISafePointGate
    {
        private readonly IExecutionActivityProbe _probe;
        private readonly object _sync = new();
        private readonly HashSet<int> _activeLeaseIds = new();
        private readonly AsyncLocal<int> _depth = new();
        private int _nextLeaseId;

        public ExecutionSafePointGate(IExecutionActivityProbe probe)
        {
            _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        }

        public SafePointContext CaptureContext()
        {
            SafePointContext context = _probe.Capture();
            return _depth.Value > 0 && !context.IsInCallback
                ? context with { IsInCallback = true }
                : context;
        }

        public Result<SafePointLease> TryEnterSafePoint(string operation)
        {
            string effectiveOperation = string.IsNullOrWhiteSpace(operation) ? "ModLifecycle" : operation;
            if (_depth.Value > 0)
            {
                return GateFailure(
                    ErrorCode.InvalidState,
                    "Safe point reentry is not allowed from an active safe point or callback.",
                    ModLifecycleDiagnosticCodes.CallbackReentry);
            }

            SafePointContext context = _probe.Capture();
            if (!context.IsValid)
            {
                return GateFailure(
                    ErrorCode.InternalError,
                    "Execution activity probe returned an invalid safe point context.",
                    ModLifecycleDiagnosticCodes.InvalidSafePointContext,
                    context.Describe());
            }

            if (context.IsInCallback)
            {
                return GateFailure(
                    ErrorCode.InvalidState,
                    "Cannot enter safe point from an active callback.",
                    ModLifecycleDiagnosticCodes.CallbackReentry,
                    context.Describe());
            }

            if (!context.IsSafePoint)
            {
                return GateFailure(
                    ErrorCode.ConcurrencyConflict,
                    "Safe point is not available: runtime activity is in progress.",
                    ModLifecycleDiagnosticCodes.SafePointBusy,
                    context.Describe());
            }

            int leaseId;
            lock (_sync)
            {
                _nextLeaseId++;
                leaseId = _nextLeaseId;
                _activeLeaseIds.Add(leaseId);
            }

            _depth.Value++;
            return Result<SafePointLease>.Success(new SafePointLease(leaseId, effectiveOperation));
        }

        public Result<SafePointLease> WaitForBatchBarrier(string operation)
        {
            SafePointContext context = _probe.Capture();
            if (!context.IsSafePoint)
            {
                return GateFailure(
                    ErrorCode.ConcurrencyConflict,
                    "Batch barrier has not completed; safe point is still unavailable.",
                    ModLifecycleDiagnosticCodes.SafePointBusy,
                    context.Describe());
            }

            return TryEnterSafePoint(operation);
        }

        public void ExitSafePoint(SafePointLease lease)
        {
            bool removed;
            lock (_sync)
            {
                removed = _activeLeaseIds.Remove(lease.LeaseId);
            }

            if (removed && _depth.Value > 0)
            {
                _depth.Value--;
            }
        }

        private static Result<SafePointLease> GateFailure(
            ErrorCode code,
            string message,
            string diagnosticCode,
            string? context = null)
        {
            string detail = context is null
                ? FormattableString.Invariant($"Code: {diagnosticCode}.")
                : FormattableString.Invariant($"Code: {diagnosticCode}; {context}");
            return Result<SafePointLease>.Failure(new GsrError(code, message, detail));
        }
    }

    /// <summary>Kind of an active reference owned by or pinned to a mod.</summary>
    public enum ModActiveReferenceKind : byte
    {
        Rule = 1,
        Effect = 2,
        Timer = 3,
        Workflow = 4,
    }

    /// <summary>Strongly typed active runtime reference pinned to a mod.</summary>
    public sealed record ModActiveReference(ModActiveReferenceKind Kind, StableId InstanceId);

    /// <summary>
    /// Immutable deterministically sorted summary of active references pinned to a mod. Input lists are
    /// defensively copied, sorted ordinal, and deduplicated.
    /// </summary>
    public sealed record ModReferenceSummary(
        IReadOnlyList<StableId> RuleInstances,
        IReadOnlyList<StableId> Effects,
        IReadOnlyList<StableId> Timers,
        IReadOnlyList<StableId> Workflows,
        IReadOnlyList<OwnedResourceKey> OwnedResources)
    {
        private static readonly IComparer<StableId> StableIdComparer =
            Comparer<StableId>.Create(static (left, right) => left.CompareTo(right));

        private static readonly IComparer<OwnedResourceKey> OwnedResourceComparer =
            Comparer<OwnedResourceKey>.Create(CompareOwnedResource);

        private readonly IReadOnlyList<StableId>? _ruleInstances =
            ModLifecycleCopy.SortedDistinct(RuleInstances, StableIdComparer);

        private readonly IReadOnlyList<StableId>? _effects =
            ModLifecycleCopy.SortedDistinct(Effects, StableIdComparer);

        private readonly IReadOnlyList<StableId>? _timers =
            ModLifecycleCopy.SortedDistinct(Timers, StableIdComparer);

        private readonly IReadOnlyList<StableId>? _workflows =
            ModLifecycleCopy.SortedDistinct(Workflows, StableIdComparer);

        private readonly IReadOnlyList<OwnedResourceKey>? _ownedResources =
            ModLifecycleCopy.SortedDistinct(OwnedResources, OwnedResourceComparer);

        public static ModReferenceSummary Empty { get; } = new(
            Array.AsReadOnly(Array.Empty<StableId>()),
            Array.AsReadOnly(Array.Empty<StableId>()),
            Array.AsReadOnly(Array.Empty<StableId>()),
            Array.AsReadOnly(Array.Empty<StableId>()),
            Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));

        public IReadOnlyList<StableId> RuleInstances
        {
            get => _ruleInstances!;
            init => _ruleInstances = ModLifecycleCopy.SortedDistinct(value, StableIdComparer);
        }

        public IReadOnlyList<StableId> Effects
        {
            get => _effects!;
            init => _effects = ModLifecycleCopy.SortedDistinct(value, StableIdComparer);
        }

        public IReadOnlyList<StableId> Timers
        {
            get => _timers!;
            init => _timers = ModLifecycleCopy.SortedDistinct(value, StableIdComparer);
        }

        public IReadOnlyList<StableId> Workflows
        {
            get => _workflows!;
            init => _workflows = ModLifecycleCopy.SortedDistinct(value, StableIdComparer);
        }

        public IReadOnlyList<OwnedResourceKey> OwnedResources
        {
            get => _ownedResources!;
            init => _ownedResources = ModLifecycleCopy.SortedDistinct(value, OwnedResourceComparer);
        }

        public int ReferenceCount =>
            RuleInstances.Count + Effects.Count + Timers.Count + Workflows.Count + OwnedResources.Count;

        public bool HasActiveReferences => ReferenceCount > 0;

        public IReadOnlyList<ModActiveReference> GetActiveReferences()
        {
            List<ModActiveReference> references = new(
                RuleInstances.Count + Effects.Count + Timers.Count + Workflows.Count);
            for (int index = 0; index < RuleInstances.Count; index++)
            {
                references.Add(new ModActiveReference(ModActiveReferenceKind.Rule, RuleInstances[index]));
            }

            for (int index = 0; index < Effects.Count; index++)
            {
                references.Add(new ModActiveReference(ModActiveReferenceKind.Effect, Effects[index]));
            }

            for (int index = 0; index < Timers.Count; index++)
            {
                references.Add(new ModActiveReference(ModActiveReferenceKind.Timer, Timers[index]));
            }

            for (int index = 0; index < Workflows.Count; index++)
            {
                references.Add(new ModActiveReference(ModActiveReferenceKind.Workflow, Workflows[index]));
            }

            references.Sort(static (left, right) =>
            {
                int comparison = ((byte)left.Kind).CompareTo((byte)right.Kind);
                return comparison != 0 ? comparison : left.InstanceId.CompareTo(right.InstanceId);
            });
            return Array.AsReadOnly(references.ToArray());
        }

        private static int CompareOwnedResource(OwnedResourceKey left, OwnedResourceKey right)
        {
            int comparison = string.CompareOrdinal(left.ResourceKindId, right.ResourceKindId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.OwnerInstanceId.CompareTo(right.OwnerInstanceId);
            return comparison != 0 ? comparison : left.ResourceId.CompareTo(right.ResourceId);
        }
    }

    /// <summary>Strongly typed reference probe report with the declared removal policy and preserved optional data keys.</summary>
    public sealed record ModReferenceReport(
        ModReferenceSummary References,
        OwnedStateRemovalPolicy RemovalPolicy,
        string? ReplacementModId,
        IReadOnlyList<string> PreservedOptionalDataKeys)
    {
        private readonly IReadOnlyList<string>? _preservedOptionalDataKeys =
            ModLifecycleCopy.SortedDistinct(PreservedOptionalDataKeys, StringComparer.Ordinal);

        public IReadOnlyList<string> PreservedOptionalDataKeys
        {
            get => _preservedOptionalDataKeys!;
            init => _preservedOptionalDataKeys = ModLifecycleCopy.SortedDistinct(value, StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Strongly typed host port returning active references pinned to a mod and its removal policy. Implementations
    /// must not mutate runtime state. When no probe is injected unload is refused rather than assuming no
    /// references exist.
    /// </summary>
    public interface IModReferenceProbe
    {
        Result<ModReferenceReport> Inspect(string modId);
    }

    /// <summary>Strongly typed port removing one active rule/effect/timer/workflow reference during mod removal.</summary>
    public interface IModActiveReferenceCleaner
    {
        Result<Unit> Remove(ModActiveReference reference);
    }

    /// <summary>Immutable description of ownership and definition-reference transfer to a replacement mod.</summary>
    public sealed record TransferPlan(
        string ModId,
        string ReplacementModId,
        ModReferenceSummary References,
        IReadOnlyList<ModDefinitionEntry> Definitions)
    {
        private readonly IReadOnlyList<ModDefinitionEntry>? _definitions =
            ModLifecycleCopy.ReadOnlyList(Definitions);

        public IReadOnlyList<ModDefinitionEntry> Definitions
        {
            get => _definitions!;
            init => _definitions = ModLifecycleCopy.ReadOnlyList(value);
        }
    }

    /// <summary>
    /// Strongly typed transfer port for <see cref="OwnedStateRemovalPolicy.TransferToReplacement"/>. Failure must
    /// leave the original ownership intact; <see cref="Rollback"/> compensates a successful transfer when a later
    /// unload step fails.
    /// </summary>
    public interface IModTransferMigrator
    {
        Result<Unit> Transfer(TransferPlan plan);

        Result<Unit> Rollback(TransferPlan plan);
    }

    /// <summary>Recovery tracking state for a failed unload that may be retried.</summary>
    public enum ModRecoveryState : byte
    {
        None = 0,
        RecoveryRequired = 1,
        Completed = 2,
    }

    /// <summary>Structured diagnostics, attempt statistics, and remaining reference/resource lists for unload recovery.</summary>
    public sealed record ModRecoveryRecord(
        string ModId,
        ModRecoveryState State,
        OwnedStateRemovalPolicy Policy,
        int AttemptCount,
        IReadOnlyList<ModActiveReference> RemainingReferences,
        IReadOnlyList<OwnedResourceKey> RemainingResources,
        IReadOnlyList<string> PreservedOptionalDataKeys,
        IReadOnlyList<ModValidationDiagnostic> Diagnostics)
    {
        private readonly IReadOnlyList<ModActiveReference>? _remainingReferences =
            ModLifecycleCopy.ReadOnlyList(RemainingReferences);

        private readonly IReadOnlyList<OwnedResourceKey>? _remainingResources =
            ModLifecycleCopy.ReadOnlyList(RemainingResources);

        private readonly IReadOnlyList<string>? _preservedOptionalDataKeys =
            ModLifecycleCopy.ReadOnlyList(PreservedOptionalDataKeys);

        private readonly IReadOnlyList<ModValidationDiagnostic>? _diagnostics =
            ModLifecycleCopy.ReadOnlyList(Diagnostics);

        public IReadOnlyList<ModActiveReference> RemainingReferences
        {
            get => _remainingReferences!;
            init => _remainingReferences = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<OwnedResourceKey> RemainingResources
        {
            get => _remainingResources!;
            init => _remainingResources = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<string> PreservedOptionalDataKeys
        {
            get => _preservedOptionalDataKeys!;
            init => _preservedOptionalDataKeys = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<ModValidationDiagnostic> Diagnostics
        {
            get => _diagnostics!;
            init => _diagnostics = ModLifecycleCopy.ReadOnlyList(value);
        }
    }

    /// <summary>Immutable report of one successful mod unload including policy results and preserved optional data.</summary>
    public sealed record ModUnloadReport(
        string ModId,
        ModRuntimeState PreviousState,
        ModRuntimeState FinalState,
        OwnedStateRemovalPolicy Policy,
        IReadOnlyList<ModActiveReference> RemovedReferences,
        IReadOnlyList<OwnedResourceKey> CleanedResources,
        IReadOnlyList<ModActiveReference> RemainingReferences,
        IReadOnlyList<OwnedResourceKey> RemainingResources,
        IReadOnlyList<DefinitionRef> RetiredDefinitions,
        IReadOnlyList<string> PreservedOptionalDataKeys,
        long DefinitionEpoch,
        int AttemptCount)
    {
        private readonly IReadOnlyList<ModActiveReference>? _removedReferences =
            ModLifecycleCopy.ReadOnlyList(RemovedReferences);

        private readonly IReadOnlyList<OwnedResourceKey>? _cleanedResources =
            ModLifecycleCopy.ReadOnlyList(CleanedResources);

        private readonly IReadOnlyList<ModActiveReference>? _remainingReferences =
            ModLifecycleCopy.ReadOnlyList(RemainingReferences);

        private readonly IReadOnlyList<OwnedResourceKey>? _remainingResources =
            ModLifecycleCopy.ReadOnlyList(RemainingResources);

        private readonly IReadOnlyList<DefinitionRef>? _retiredDefinitions =
            ModLifecycleCopy.ReadOnlyList(RetiredDefinitions);

        private readonly IReadOnlyList<string>? _preservedOptionalDataKeys =
            ModLifecycleCopy.ReadOnlyList(PreservedOptionalDataKeys);

        public IReadOnlyList<ModActiveReference> RemovedReferences
        {
            get => _removedReferences!;
            init => _removedReferences = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<OwnedResourceKey> CleanedResources
        {
            get => _cleanedResources!;
            init => _cleanedResources = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<ModActiveReference> RemainingReferences
        {
            get => _remainingReferences!;
            init => _remainingReferences = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<OwnedResourceKey> RemainingResources
        {
            get => _remainingResources!;
            init => _remainingResources = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<DefinitionRef> RetiredDefinitions
        {
            get => _retiredDefinitions!;
            init => _retiredDefinitions = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<string> PreservedOptionalDataKeys
        {
            get => _preservedOptionalDataKeys!;
            init => _preservedOptionalDataKeys = ModLifecycleCopy.ReadOnlyList(value);
        }
    }
}

namespace Gsr.Mods.Runtime
{
    using Gsr.Mods.Contracts;

    /// <summary>
    /// Thread-safe mod lifecycle coordinator. Validation is pure and never executes package content; activation and
    /// unload require an open safe point, validate plan/epoch/dependencies/grants, inspect active references,
    /// execute deterministic removal/transfer policy steps, retire or register definitions through the injected
    /// catalog port with rollback on failure, and atomically swap the immutable registry state. Failures preserve
    /// the active registry and definition epoch and record recovery information when retry is possible.
    /// </summary>
    public sealed class ModLifecycleCoordinator : IModLifecycleCoordinator
    {
        private readonly object _sync = new();
        private readonly ModRegistry _registry;
        private readonly ModSemanticVersion _hostApiVersion;
        private readonly ModHostCapabilityPolicy _capabilityPolicy;
        private readonly ISafePointGate _safePointGate;
        private readonly IModReferenceProbe? _referenceProbe;
        private readonly IDefinitionRegistry? _definitionRegistry;
        private readonly IOwnedResourceCleaner? _ownedResourceCleaner;
        private readonly IModActiveReferenceCleaner? _activeReferenceCleaner;
        private readonly IModTransferMigrator? _transferMigrator;
        private readonly Dictionary<PlanKey, ValidatedPackageMetadata> _validatedPlans = new();
        private readonly Dictionary<string, ValidatedPackageMetadata> _latestValidated = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ModRecoveryRecord> _recoveryRecords = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ModUnloadReport> _unloadReports = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _unloadAttempts = new(StringComparer.Ordinal);
        private bool _mutationActive;

        public ModLifecycleCoordinator(
            ModRegistry registry,
            ModSemanticVersion hostApiVersion,
            ModHostCapabilityPolicy capabilityPolicy,
            ISafePointGate? safePointGate = null,
            IModReferenceProbe? referenceProbe = null,
            IDefinitionRegistry? definitionRegistry = null,
            IOwnedResourceCleaner? ownedResourceCleaner = null,
            IModActiveReferenceCleaner? activeReferenceCleaner = null,
            IModTransferMigrator? transferMigrator = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _capabilityPolicy = capabilityPolicy ?? throw new ArgumentNullException(nameof(capabilityPolicy));
            _hostApiVersion = hostApiVersion;
            _safePointGate = safePointGate ?? registry.SafePointGate;
            _referenceProbe = referenceProbe;
            _definitionRegistry = definitionRegistry;
            _ownedResourceCleaner = ownedResourceCleaner;
            _activeReferenceCleaner = activeReferenceCleaner;
            _transferMigrator = transferMigrator;
        }

        public ModRegistry Registry => _registry;

        public Result<Unit> ValidateAndPlan(
            ModPackage package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics)
        {
            if (package is null)
            {
                plan = null;
                diagnostics = Array.AsReadOnly(new[]
                {
                    new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidPackage,
                        "Mod package is null.",
                        null),
                });
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Mod package validation failed.",
                    FormattableString.Invariant($"Code: {ModDiagnosticCodes.InvalidPackage}.")));
            }

            ModValidationResult validation = ModPackageValidator.ValidatePackage(
                package,
                _hostApiVersion,
                _capabilityPolicy);
            List<ModValidationDiagnostic> found = new(validation.Diagnostics);
            ModManifest? manifest = package.Manifest;

            if (found.Count > 0 || manifest is null)
            {
                if (found.Count == 0)
                {
                    found.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidManifest,
                        "Mod package manifest is null.",
                        null));
                }

                return ValidationFailure(found, out plan, out diagnostics);
            }

            ModRegistryState registryState = _registry.GetState();
            Dictionary<string, ModSemanticVersion> knownVersions = new(StringComparer.Ordinal);
            lock (_sync)
            {
                foreach (KeyValuePair<string, ValidatedPackageMetadata> item in _latestValidated)
                {
                    knownVersions[item.Key] = item.Value.Version;
                }
            }

            List<string> dependencyOrder = new();
            ValidateDependenciesAndOrder(
                manifest,
                registryState,
                knownVersions,
                found,
                dependencyOrder);
            if (found.Count > 0)
            {
                return ValidationFailure(found, out plan, out diagnostics);
            }

            Result<ModSemanticVersion> versionResult = ModSemanticVersion.Parse(manifest.Version);
            if (!versionResult.IsSuccess)
            {
                found.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidVersion,
                    FormattableString.Invariant(
                        $"Mod '{manifest.ModId}' has invalid version '{manifest.Version}'."),
                    manifest.ModId));
                return ValidationFailure(found, out plan, out diagnostics);
            }

            Result<IReadOnlyList<DefinitionRecord>> definitionsResult = CreateDefinitionRecords(package);
            if (!definitionsResult.IsSuccess)
            {
                found.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidContent,
                    definitionsResult.Error.Message,
                    manifest.ModId));
                return ValidationFailure(found, out plan, out diagnostics);
            }

            if (!ModContentHash.TryNormalize(manifest.ContentHash, out string normalizedHash))
            {
                found.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.InvalidContentHash,
                    FormattableString.Invariant(
                        $"Mod '{manifest.ModId}' content hash '{manifest.ContentHash}' is not canonical."),
                    manifest.ModId));
                return ValidationFailure(found, out plan, out diagnostics);
            }

            List<CapabilityGrant> grants = new(validation.CapabilityGrants);
            grants.Sort(static (left, right) => string.CompareOrdinal(left.CapabilityId, right.CapabilityId));
            IReadOnlyList<DefinitionRecord> definitions = definitionsResult.Value;
            List<ModDefinitionEntry> definitionEntries = new(definitions.Count);
            for (int index = 0; index < definitions.Count; index++)
            {
                definitionEntries.Add(new ModDefinitionEntry(definitions[index].Reference, manifest.ModId));
            }

            ValidatedPackageMetadata metadata = new(
                manifest.ModId,
                manifest.Version,
                versionResult.Value,
                normalizedHash,
                Array.AsReadOnly(grants.ToArray()),
                definitions,
                Array.AsReadOnly(definitionEntries.ToArray()));
            lock (_sync)
            {
                _validatedPlans[new PlanKey(manifest.ModId, normalizedHash)] = metadata;
                _latestValidated[manifest.ModId] = metadata;
            }

            plan = new ModActivationPlan(
                manifest.ModId,
                normalizedHash,
                registryState.DefinitionEpoch,
                dependencyOrder,
                Array.AsReadOnly(grants.ToArray()));
            diagnostics = Array.AsReadOnly(Array.Empty<ModValidationDiagnostic>());
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> ApplyAtSafePoint(ModActivationPlan plan)
        {
            Result<SafePointLease> lease = _safePointGate.TryEnterSafePoint("ModLifecycleCoordinator.ApplyAtSafePoint");
            if (!lease.IsSuccess)
            {
                return Result<Unit>.Failure(lease.Error);
            }

            try
            {
                lock (_sync)
                {
                    if (_mutationActive)
                    {
                        return ReentryFailure();
                    }

                    _mutationActive = true;
                    try
                    {
                        return ApplyCore(plan);
                    }
                    finally
                    {
                        _mutationActive = false;
                    }
                }
            }
            finally
            {
                _safePointGate.ExitSafePoint(lease.Value);
            }
        }

        public Result<Unit> UnloadAtSafePoint(string modId)
        {
            Result<SafePointLease> lease = _safePointGate.TryEnterSafePoint("ModLifecycleCoordinator.UnloadAtSafePoint");
            if (!lease.IsSuccess)
            {
                return Result<Unit>.Failure(lease.Error);
            }

            try
            {
                lock (_sync)
                {
                    if (_mutationActive)
                    {
                        return ReentryFailure();
                    }

                    _mutationActive = true;
                    try
                    {
                        return UnloadCore(modId);
                    }
                    finally
                    {
                        _mutationActive = false;
                    }
                }
            }
            finally
            {
                _safePointGate.ExitSafePoint(lease.Value);
            }
        }

        public Result<Unit> WaitForBatchBarrier()
        {
            Result<SafePointLease> lease = _safePointGate.WaitForBatchBarrier("ModLifecycleCoordinator.WaitForBatchBarrier");
            if (!lease.IsSuccess)
            {
                return Result<Unit>.Failure(lease.Error);
            }

            _safePointGate.ExitSafePoint(lease.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<ModRecoveryRecord> GetRecoveryRecord(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<ModRecoveryRecord>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            lock (_sync)
            {
                if (_recoveryRecords.TryGetValue(modId, out ModRecoveryRecord? record))
                {
                    return Result<ModRecoveryRecord>.Success(record);
                }
            }

            return Result<ModRecoveryRecord>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No mod recovery record exists for the identifier.",
                FormattableString.Invariant($"ModId: '{modId}'.")));
        }

        public Result<ModUnloadReport> GetUnloadReport(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<ModUnloadReport>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            lock (_sync)
            {
                if (_unloadReports.TryGetValue(modId, out ModUnloadReport? report))
                {
                    return Result<ModUnloadReport>.Success(report);
                }
            }

            return Result<ModUnloadReport>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No mod unload report exists for the identifier.",
                FormattableString.Invariant($"ModId: '{modId}'.")));
        }

        private Result<Unit> ApplyCore(ModActivationPlan plan)
        {
            Result<string> planValidation = ModActivationPlanValidator.ValidateAndNormalize(plan);
            if (!planValidation.IsSuccess)
            {
                return Result<Unit>.Failure(planValidation.Error);
            }

            string normalizedHash = planValidation.Value;
            ModRegistryState state = _registry.GetState();
            if (plan.ExpectedDefinitionEpoch != state.DefinitionEpoch)
            {
                return Failure(
                    ErrorCode.ConcurrencyConflict,
                    "Mod activation plan expected definition epoch does not match the current registry epoch.",
                    ModLifecycleDiagnosticCodes.DefinitionEpochMismatch,
                    FormattableString.Invariant(
                        $"Expected: {plan.ExpectedDefinitionEpoch}; Current: {state.DefinitionEpoch}."));
            }

            if (!state.TryFindEntry(plan.ModId, out ModRegistryEntry? entry))
            {
                return Failure(
                    ErrorCode.NotFound,
                    "Mod is not registered.",
                    ModLifecycleDiagnosticCodes.ModNotFound,
                    FormattableString.Invariant($"ModId: '{plan.ModId}'."));
            }

            if (!string.Equals(entry!.ContentHash, normalizedHash, StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Mod activation plan content hash does not match the registered mod entry.",
                    ModDiagnosticCodes.ContentHashMismatch,
                    FormattableString.Invariant(
                        $"ModId: '{plan.ModId}'; RegisteredHash: '{entry.ContentHash}'; PlanHash: '{normalizedHash}'."));
            }

            if (entry.State != ModRuntimeState.Registered)
            {
                return Failure(
                    ErrorCode.InvalidState,
                    "Mod must be registered before activation.",
                    ModLifecycleDiagnosticCodes.InvalidModState,
                    FormattableString.Invariant($"ModId: '{plan.ModId}'; State: {entry.State}."));
            }

            if (!ModLifecycleCopy.ListEquals(entry.DependencyOrder, plan.DependencyOrder))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Mod activation plan dependency order does not match the registered entry.",
                    ModLifecycleDiagnosticCodes.InvalidPlan,
                    FormattableString.Invariant($"ModId: '{plan.ModId}'."));
            }

            for (int index = 0; index < plan.DependencyOrder.Count; index++)
            {
                string dependencyId = plan.DependencyOrder[index];
                if (!state.TryFindEntry(dependencyId, out ModRegistryEntry? dependency))
                {
                    return Failure(
                        ErrorCode.InvalidState,
                        "Mod dependency is not active.",
                        ModLifecycleDiagnosticCodes.DependencyNotActive,
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; Dependency: '{dependencyId}'; DependencyState: NotFound."));
                }

                if (dependency!.State != ModRuntimeState.Active)
                {
                    return Failure(
                        ErrorCode.InvalidState,
                        "Mod dependency is not active.",
                        ModLifecycleDiagnosticCodes.DependencyNotActive,
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; Dependency: '{dependencyId}'; DependencyState: {dependency.State}."));
                }
            }

            ValidatedPackageMetadata? metadata;
            lock (_sync)
            {
                _validatedPlans.TryGetValue(new PlanKey(plan.ModId, normalizedHash), out metadata);
            }

            Result<Unit> grantsValidation = ValidatePlanGrants(plan, metadata);
            if (!grantsValidation.IsSuccess)
            {
                return grantsValidation;
            }

            IReadOnlyList<DefinitionRecord> definitions = metadata?.Definitions
                ?? Array.AsReadOnly(Array.Empty<DefinitionRecord>());
            IReadOnlyList<ModDefinitionEntry> definitionEntries = metadata?.DefinitionEntries
                ?? Array.AsReadOnly(Array.Empty<ModDefinitionEntry>());

            ModRegistryEntry activeEntry = new(
                entry.ModId,
                entry.ContentHash,
                ModRuntimeState.Active,
                entry.DependencyOrder,
                entry.Grants);
            RegistryDeltaBuilder builder = new();
            builder.UpsertMod(activeEntry);
            for (int index = 0; index < definitionEntries.Count; index++)
            {
                builder.AddDefinition(definitionEntries[index]);
            }

            Result<RegistryDelta> deltaResult = builder.Build(state);
            if (!deltaResult.IsSuccess)
            {
                return Result<Unit>.Failure(deltaResult.Error);
            }

            if (definitions.Count > 0 && _definitionRegistry is null)
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    "Definition registry port is required to register mod definitions.",
                    ModLifecycleDiagnosticCodes.DefinitionRegistryMissing,
                    FormattableString.Invariant(
                        $"ModId: '{plan.ModId}'; DefinitionCount: {definitions.Count}."));
            }

            List<DefinitionRecord> newlyRegistered = new();
            List<DefinitionRecord> toRegister = new();
            if (definitions.Count > 0)
            {
                Result<Unit> preflight = PreflightDefinitions(definitions, toRegister);
                if (!preflight.IsSuccess)
                {
                    return preflight;
                }

                for (int index = 0; index < toRegister.Count; index++)
                {
                    DefinitionRecord definition = toRegister[index];
                    Result<Unit> registration = InvokeDefinitionRegister(definition);
                    if (!registration.IsSuccess)
                    {
                        Result<Unit> rollback = RetireRegisteredDefinitions(newlyRegistered);
                        return CombineFailure(
                            registration.Error,
                            "Mod definition registration failed.",
                            ModLifecycleDiagnosticCodes.DefinitionRegistrationFailed,
                            rollback);
                    }

                    newlyRegistered.Add(definition);
                }
            }

            Result<Unit> commit = _registry.ApplyDeltaFromCoordinator(deltaResult.Value);
            if (!commit.IsSuccess)
            {
                Result<Unit> rollback = RetireRegisteredDefinitions(newlyRegistered);
                return CombineFailure(
                    commit.Error,
                    "Registry delta apply failed.",
                    ModLifecycleDiagnosticCodes.DeltaApplyFailed,
                    rollback);
            }

            lock (_sync)
            {
                _recoveryRecords.Remove(plan.ModId);
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> UnloadCore(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            ModRegistryState state = _registry.GetState();
            if (!state.TryFindEntry(modId, out ModRegistryEntry? entry))
            {
                return Failure(
                    ErrorCode.NotFound,
                    "Mod is not registered.",
                    ModLifecycleDiagnosticCodes.ModNotFound,
                    FormattableString.Invariant($"ModId: '{modId}'."));
            }

            if (entry!.State == ModRuntimeState.Unloaded)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (entry.State is not (ModRuntimeState.Active
                or ModRuntimeState.Disabled
                or ModRuntimeState.Registered
                or ModRuntimeState.Retiring
                or ModRuntimeState.Faulted))
            {
                return Failure(
                    ErrorCode.InvalidState,
                    "Mod state cannot be unloaded.",
                    ModLifecycleDiagnosticCodes.InvalidModState,
                    FormattableString.Invariant($"ModId: '{modId}'; State: {entry.State}."));
            }

            List<string> dependents = new();
            for (int index = 0; index < state.Entries.Count; index++)
            {
                ModRegistryEntry candidate = state.Entries[index];
                if (string.Equals(candidate.ModId, modId, StringComparison.Ordinal) ||
                    candidate.State == ModRuntimeState.Unloaded)
                {
                    continue;
                }

                if (candidate.DependencyOrder.Contains(modId, StringComparer.Ordinal))
                {
                    dependents.Add(candidate.ModId);
                }
            }

            if (dependents.Count > 0)
            {
                dependents.Sort(StringComparer.Ordinal);
                return Failure(
                    ErrorCode.DomainRejected,
                    "Other mods still depend on the mod being unloaded.",
                    ModLifecycleDiagnosticCodes.DependentModsRemain,
                    FormattableString.Invariant($"ModId: '{modId}'; Dependents: '{string.Join(",", dependents)}'."));
            }

            if (_referenceProbe is null)
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    "No mod reference probe is configured; active references cannot be inspected.",
                    ModLifecycleDiagnosticCodes.ReferenceProbeNotConfigured,
                    FormattableString.Invariant($"ModId: '{modId}'."));
            }

            Result<ModReferenceReport> probe = InvokeProbe(modId);
            if (!probe.IsSuccess)
            {
                return CombineFailure(
                    probe.Error,
                    "Mod reference inspection failed.",
                    ModLifecycleDiagnosticCodes.ReferenceProbeFailed,
                    Result<Unit>.Success(Unit.Value));
            }

            ModReferenceReport? report = probe.Value;
            if (report is null)
            {
                return Failure(
                    ErrorCode.InternalError,
                    "Mod reference probe returned a null report.",
                    ModLifecycleDiagnosticCodes.ReferenceProbeFailed,
                    FormattableString.Invariant($"ModId: '{modId}'."));
            }

            ModReferenceSummary summary = report.References ?? ModReferenceSummary.Empty;
            Result<Unit> reportValidation = ValidateReferenceReport(state, modId, report);
            if (!reportValidation.IsSuccess)
            {
                return reportValidation;
            }

            OwnedStateRemovalPolicy policy = report.RemovalPolicy;
            IReadOnlyList<string> preservedOptionalData = report.PreservedOptionalDataKeys;
            List<ModDefinitionEntry> ownedDefinitions = new();
            for (int index = 0; index < state.Definitions.Count; index++)
            {
                if (string.Equals(
                    state.Definitions[index].OwnerModId,
                    modId,
                    StringComparison.Ordinal))
                {
                    ownedDefinitions.Add(state.Definitions[index]);
                }
            }

            int attempt;
            lock (_sync)
            {
                _unloadAttempts.TryGetValue(modId, out int previousAttempt);
                attempt = previousAttempt + 1;
                _unloadAttempts[modId] = attempt;
            }

            List<ModActiveReference> removedReferences = new();
            List<OwnedResourceKey> cleanedResources = new();
            List<ModActiveReference> remainingReferences = new();
            List<OwnedResourceKey> remainingResources = new();
            List<DefinitionRecord> retiredDefinitions = new();
            TransferPlan? transferPlan = null;
            bool transferCompleted = false;

            if (policy == OwnedStateRemovalPolicy.BlockRemoval && summary.HasActiveReferences)
            {
                string detail = SummarizeReferences(summary);
                IReadOnlyList<ModActiveReference> activeReferences = summary.GetActiveReferences();
                IReadOnlyList<OwnedResourceKey> resources = summary.OwnedResources;
                RecordRecoveryFailure(
                    modId,
                    policy,
                    attempt,
                    activeReferences,
                    resources,
                    preservedOptionalData,
                    ModLifecycleDiagnosticCodes.ActiveReferencesBlockRemoval,
                    "Active mod references block removal.",
                    detail);
                return Failure(
                    ErrorCode.DomainRejected,
                    "Active mod references block removal.",
                    ModLifecycleDiagnosticCodes.ActiveReferencesBlockRemoval,
                    detail);
            }

            if (policy == OwnedStateRemovalPolicy.RemoveOwnedState)
            {
                IReadOnlyList<ModActiveReference> activeReferences = summary.GetActiveReferences();
                if (activeReferences.Count > 0 && _activeReferenceCleaner is null)
                {
                    string detail = SummarizeReferences(summary);
                    RecordRecoveryFailure(
                        modId,
                        policy,
                        attempt,
                        activeReferences,
                        summary.OwnedResources,
                        preservedOptionalData,
                        ModLifecycleDiagnosticCodes.ActiveReferenceCleanerMissing,
                        "No active reference cleaner is configured.",
                        detail);
                    return Failure(
                        ErrorCode.DomainRejected,
                        "No active reference cleaner is configured.",
                        ModLifecycleDiagnosticCodes.ActiveReferenceCleanerMissing,
                        detail);
                }

                for (int index = 0; index < activeReferences.Count; index++)
                {
                    ModActiveReference reference = activeReferences[index];
                    Result<Unit> removed = InvokeActiveReferenceRemove(reference);
                    if (!removed.IsSuccess)
                    {
                        List<ModActiveReference> remaining = new();
                        for (int remainingIndex = index; remainingIndex < activeReferences.Count; remainingIndex++)
                        {
                            remaining.Add(activeReferences[remainingIndex]);
                        }

                        string detail = SummarizeReferences(summary);
                        RecordRecoveryFailure(
                            modId,
                            policy,
                            attempt,
                            remaining,
                            summary.OwnedResources,
                            preservedOptionalData,
                            ModLifecycleDiagnosticCodes.ActiveReferenceCleanupFailed,
                            "Active reference cleanup failed.",
                            detail);
                        return CombineFailure(
                            removed.Error,
                            "Active reference cleanup failed.",
                            ModLifecycleDiagnosticCodes.ActiveReferenceCleanupFailed,
                            Result<Unit>.Success(Unit.Value),
                            detail);
                    }

                    removedReferences.Add(reference);
                }

                IReadOnlyList<OwnedResourceKey> ownedResources = summary.OwnedResources;
                if (ownedResources.Count > 0 && _ownedResourceCleaner is null)
                {
                    string detail = SummarizeReferences(summary);
                    RecordRecoveryFailure(
                        modId,
                        policy,
                        attempt,
                        Array.AsReadOnly(Array.Empty<ModActiveReference>()),
                        ownedResources,
                        preservedOptionalData,
                        ModLifecycleDiagnosticCodes.OwnedResourceCleanerMissing,
                        "No owned resource cleaner is configured.",
                        detail);
                    return Failure(
                        ErrorCode.DomainRejected,
                        "No owned resource cleaner is configured.",
                        ModLifecycleDiagnosticCodes.OwnedResourceCleanerMissing,
                        detail);
                }

                for (int index = 0; index < ownedResources.Count; index++)
                {
                    OwnedResourceKey key = ownedResources[index];
                    Result<Unit> cleanup = InvokeOwnedResourceCleanup(key);
                    if (!cleanup.IsSuccess)
                    {
                        List<OwnedResourceKey> remaining = new();
                        for (int remainingIndex = index; remainingIndex < ownedResources.Count; remainingIndex++)
                        {
                            remaining.Add(ownedResources[remainingIndex]);
                        }

                        string detail = SummarizeReferences(summary);
                        RecordRecoveryFailure(
                            modId,
                            policy,
                            attempt,
                            Array.AsReadOnly(Array.Empty<ModActiveReference>()),
                            Array.AsReadOnly(remaining.ToArray()),
                            preservedOptionalData,
                            ModLifecycleDiagnosticCodes.OwnedResourceCleanupFailed,
                            "Owned resource cleanup failed.",
                            detail);
                        return CombineFailure(
                            cleanup.Error,
                            "Owned resource cleanup failed.",
                            ModLifecycleDiagnosticCodes.OwnedResourceCleanupFailed,
                            Result<Unit>.Success(Unit.Value),
                            detail);
                    }

                    cleanedResources.Add(key);
                }
            }
            else if (policy == OwnedStateRemovalPolicy.LetExistingEffectsExpire)
            {
                remainingReferences.AddRange(summary.GetActiveReferences());
                remainingResources.AddRange(summary.OwnedResources);
            }
            else if (policy == OwnedStateRemovalPolicy.TransferToReplacement)
            {
                if (_transferMigrator is null)
                {
                    string detail = SummarizeReferences(summary);
                    RecordRecoveryFailure(
                        modId,
                        policy,
                        attempt,
                        summary.GetActiveReferences(),
                        summary.OwnedResources,
                        preservedOptionalData,
                        ModLifecycleDiagnosticCodes.TransferMigratorMissing,
                        "No transfer migrator is configured.",
                        detail);
                    return Failure(
                        ErrorCode.DomainRejected,
                        "No transfer migrator is configured.",
                        ModLifecycleDiagnosticCodes.TransferMigratorMissing,
                        detail);
                }

                transferPlan = new TransferPlan(
                    modId,
                    report.ReplacementModId!,
                    summary,
                    Array.AsReadOnly(ownedDefinitions.ToArray()));
                Result<Unit> transfer = InvokeTransfer(transferPlan);
                if (!transfer.IsSuccess)
                {
                    string detail = SummarizeReferences(summary);
                    RecordRecoveryFailure(
                        modId,
                        policy,
                        attempt,
                        summary.GetActiveReferences(),
                        summary.OwnedResources,
                        preservedOptionalData,
                        ModLifecycleDiagnosticCodes.TransferFailed,
                        "Mod ownership transfer failed.",
                        detail);
                    return CombineFailure(
                        transfer.Error,
                        "Mod ownership transfer failed.",
                        ModLifecycleDiagnosticCodes.TransferFailed,
                        Result<Unit>.Success(Unit.Value),
                        detail);
                }

                transferCompleted = true;
            }

            if (ownedDefinitions.Count > 0 && _definitionRegistry is null)
            {
                Result<Unit> rollbackTransfer = RollbackTransferIfNeeded(transferPlan, transferCompleted);
                string detail = FormattableString.Invariant(
                    $"ModId: '{modId}'; DefinitionCount: {ownedDefinitions.Count}.");
                RecordRecoveryFailure(
                    modId,
                    policy,
                    attempt,
                    policy == OwnedStateRemovalPolicy.RemoveOwnedState
                        ? Array.AsReadOnly(Array.Empty<ModActiveReference>())
                        : summary.GetActiveReferences(),
                    policy == OwnedStateRemovalPolicy.RemoveOwnedState
                        ? Array.AsReadOnly(Array.Empty<OwnedResourceKey>())
                        : summary.OwnedResources,
                    preservedOptionalData,
                    ModLifecycleDiagnosticCodes.DefinitionRegistryMissing,
                    "Definition registry port is required to retire mod definitions.",
                    detail);
                return CombineFailure(
                    new GsrError(
                        ErrorCode.DomainRejected,
                        "Definition registry port is required to retire mod definitions."),
                    "Mod definition retirement failed.",
                    ModLifecycleDiagnosticCodes.DefinitionRegistryMissing,
                    rollbackTransfer,
                    detail);
            }

            Result<Unit> retirement = RetireOwnedDefinitions(ownedDefinitions, retiredDefinitions);
            if (!retirement.IsSuccess)
            {
                Result<Unit> rollbackTransfer = RollbackTransferIfNeeded(transferPlan, transferCompleted);
                IReadOnlyList<ModActiveReference> failureReferences = policy == OwnedStateRemovalPolicy.RemoveOwnedState
                    ? Array.AsReadOnly(Array.Empty<ModActiveReference>())
                    : summary.GetActiveReferences();
                IReadOnlyList<OwnedResourceKey> failureResources = policy == OwnedStateRemovalPolicy.RemoveOwnedState
                    ? Array.AsReadOnly(Array.Empty<OwnedResourceKey>())
                    : summary.OwnedResources;
                string detail = SummarizeReferences(summary);
                RecordRecoveryFailure(
                    modId,
                    policy,
                    attempt,
                    failureReferences,
                    failureResources,
                    preservedOptionalData,
                    ModLifecycleDiagnosticCodes.DefinitionRetirementFailed,
                    "Mod definition retirement failed.",
                    detail);
                return CombineFailure(
                    retirement.Error,
                    "Mod definition retirement failed.",
                    ModLifecycleDiagnosticCodes.DefinitionRetirementFailed,
                    rollbackTransfer,
                    detail);
            }

            ModRegistryEntry unloadedEntry = new(
                entry.ModId,
                entry.ContentHash,
                ModRuntimeState.Unloaded,
                entry.DependencyOrder,
                entry.Grants);
            RegistryDeltaBuilder builder = new();
            builder.UpsertMod(unloadedEntry);
            for (int index = 0; index < ownedDefinitions.Count; index++)
            {
                builder.RemoveDefinition(ownedDefinitions[index].Reference);
            }

            Result<RegistryDelta> deltaResult = builder.Build(state);
            if (!deltaResult.IsSuccess)
            {
                Result<Unit> rollbackDefinitions = ReRegisterDefinitions(retiredDefinitions);
                Result<Unit> rollbackTransfer = RollbackTransferIfNeeded(transferPlan, transferCompleted);
                RecordRecoveryFailure(
                    modId,
                    policy,
                    attempt,
                    summary.GetActiveReferences(),
                    summary.OwnedResources,
                    preservedOptionalData,
                    ModLifecycleDiagnosticCodes.DeltaApplyFailed,
                    "Registry delta build failed during unload.",
                    deltaResult.Error.Message);
                return CombineFailure(
                    deltaResult.Error,
                    "Registry delta build failed during unload.",
                    ModLifecycleDiagnosticCodes.DeltaApplyFailed,
                    CombineRollback(rollbackDefinitions, rollbackTransfer));
            }

            Result<Unit> commit = _registry.ApplyDeltaFromCoordinator(deltaResult.Value);
            if (!commit.IsSuccess)
            {
                Result<Unit> rollbackDefinitions = ReRegisterDefinitions(retiredDefinitions);
                Result<Unit> rollbackTransfer = RollbackTransferIfNeeded(transferPlan, transferCompleted);
                RecordRecoveryFailure(
                    modId,
                    policy,
                    attempt,
                    summary.GetActiveReferences(),
                    summary.OwnedResources,
                    preservedOptionalData,
                    ModLifecycleDiagnosticCodes.DeltaApplyFailed,
                    "Registry delta apply failed during unload.",
                    commit.Error.Message);
                return CombineFailure(
                    commit.Error,
                    "Registry delta apply failed during unload.",
                    ModLifecycleDiagnosticCodes.DeltaApplyFailed,
                    CombineRollback(rollbackDefinitions, rollbackTransfer));
            }

            List<DefinitionRef> retiredReferences = new(retiredDefinitions.Count);
            for (int index = 0; index < retiredDefinitions.Count; index++)
            {
                retiredReferences.Add(retiredDefinitions[index].Reference);
            }

            ModUnloadReport unloadReport = new(
                modId,
                entry.State,
                ModRuntimeState.Unloaded,
                policy,
                Array.AsReadOnly(removedReferences.ToArray()),
                Array.AsReadOnly(cleanedResources.ToArray()),
                Array.AsReadOnly(remainingReferences.ToArray()),
                Array.AsReadOnly(remainingResources.ToArray()),
                Array.AsReadOnly(retiredReferences.ToArray()),
                preservedOptionalData,
                deltaResult.Value.TargetDefinitionEpoch,
                attempt);
            lock (_sync)
            {
                bool hadRecovery = _recoveryRecords.ContainsKey(modId);
                _unloadReports[modId] = unloadReport;
                _recoveryRecords.Remove(modId);
                if (hadRecovery)
                {
                    _recoveryRecords[modId] = new ModRecoveryRecord(
                        modId,
                        ModRecoveryState.Completed,
                        policy,
                        attempt,
                        Array.AsReadOnly(Array.Empty<ModActiveReference>()),
                        Array.AsReadOnly(Array.Empty<OwnedResourceKey>()),
                        preservedOptionalData,
                        Array.AsReadOnly(Array.Empty<ModValidationDiagnostic>()));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> ValidatePlanGrants(ModActivationPlan plan, ValidatedPackageMetadata? metadata)
        {
            if (plan.Grants is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Mod activation plan capability grants are null.",
                    ModLifecycleDiagnosticCodes.InvalidGrant,
                    FormattableString.Invariant($"ModId: '{plan.ModId}'."));
            }

            HashSet<string> seen = new(StringComparer.Ordinal);
            List<CapabilityGrant> grants = new(plan.Grants.Count);
            for (int index = 0; index < plan.Grants.Count; index++)
            {
                CapabilityGrant? grant = plan.Grants[index];
                if (grant is null || !ModLifecycleIdentifiers.IsCanonicalCapability(grant.CapabilityId))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Mod activation plan contains an invalid capability grant.",
                        ModLifecycleDiagnosticCodes.InvalidGrant,
                        FormattableString.Invariant($"ModId: '{plan.ModId}'; Index: {index}."));
                }

                if (!seen.Add(grant.CapabilityId))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Mod activation plan contains a duplicate capability grant.",
                        ModLifecycleDiagnosticCodes.InvalidGrant,
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; CapabilityId: '{grant.CapabilityId}'."));
                }

                if (!grant.Granted)
                {
                    return Failure(
                        ErrorCode.PermissionDenied,
                        "Mod capability is not granted by the host.",
                        ModDiagnosticCodes.CapabilityDenied,
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; CapabilityId: '{grant.CapabilityId}'."));
                }

                if (string.IsNullOrWhiteSpace(grant.GrantedBy) ||
                    string.Equals(grant.GrantedBy, plan.ModId, StringComparison.Ordinal) ||
                    !string.Equals(grant.GrantedBy, _capabilityPolicy.HostAuthorityId, StringComparison.Ordinal))
                {
                    return Failure(
                        ErrorCode.PermissionDenied,
                        "Capability grant authority is not the trusted host authority.",
                        ModDiagnosticCodes.UntrustedGrantAuthority,
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; CapabilityId: '{grant.CapabilityId}'; GrantedBy: '{grant.GrantedBy ?? "<null>"}'; HostAuthority: '{_capabilityPolicy.HostAuthorityId}'."));
                }

                Result<Unit> policyValidation = ValidateGrantAgainstPolicy(plan.ModId, grant.CapabilityId);
                if (!policyValidation.IsSuccess)
                {
                    return policyValidation;
                }

                grants.Add(grant);
            }

            if (metadata is not null)
            {
                List<CapabilityGrant> expected = new(metadata.Grants);
                expected.Sort(static (left, right) => string.CompareOrdinal(left.CapabilityId, right.CapabilityId));
                grants.Sort(static (left, right) => string.CompareOrdinal(left.CapabilityId, right.CapabilityId));
                if (!ModLifecycleCopy.ListEquals(expected, grants))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Mod activation plan capability grants do not match the validated package grants.",
                        ModLifecycleDiagnosticCodes.InvalidGrant,
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; ExpectedCount: {expected.Count}; ActualCount: {grants.Count}."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> ValidateGrantAgainstPolicy(string modId, string capabilityId)
        {
            bool known = false;
            for (int index = 0; index < _capabilityPolicy.KnownCapabilities.Count; index++)
            {
                if (string.Equals(
                    _capabilityPolicy.KnownCapabilities[index],
                    capabilityId,
                    StringComparison.Ordinal))
                {
                    known = true;
                    break;
                }
            }

            bool hasAnyGrant = false;
            bool hasUntrusted = false;
            bool hasGrantedTrue = false;
            bool hasGrantedFalse = false;
            for (int index = 0; index < _capabilityPolicy.Grants.Count; index++)
            {
                CapabilityGrant? grant = _capabilityPolicy.Grants[index];
                if (grant is null ||
                    !string.Equals(grant.CapabilityId, capabilityId, StringComparison.Ordinal))
                {
                    continue;
                }

                hasAnyGrant = true;
                bool trustedAuthority = string.Equals(
                    grant.GrantedBy,
                    _capabilityPolicy.HostAuthorityId,
                    StringComparison.Ordinal);
                if (!trustedAuthority)
                {
                    hasUntrusted = true;
                    continue;
                }

                if (grant.Granted)
                {
                    hasGrantedTrue = true;
                }
                else
                {
                    hasGrantedFalse = true;
                }
            }

            bool isKnown = known || hasAnyGrant;
            if (!isKnown)
            {
                return Failure(
                    ErrorCode.PermissionDenied,
                    "Requested capability is not known to the host.",
                    ModDiagnosticCodes.UnknownCapability,
                    FormattableString.Invariant(
                        $"ModId: '{modId}'; CapabilityId: '{capabilityId}'."));
            }

            if (hasUntrusted)
            {
                return Failure(
                    ErrorCode.PermissionDenied,
                    "Capability policy contains an untrusted grant authority.",
                    ModDiagnosticCodes.UntrustedGrantAuthority,
                    FormattableString.Invariant(
                        $"ModId: '{modId}'; CapabilityId: '{capabilityId}'."));
            }

            if (hasGrantedTrue && hasGrantedFalse)
            {
                return Failure(
                    ErrorCode.PermissionDenied,
                    "Host capability policy contains conflicting decisions.",
                    ModDiagnosticCodes.ConflictingCapabilityGrant,
                    FormattableString.Invariant(
                        $"ModId: '{modId}'; CapabilityId: '{capabilityId}'."));
            }

            if (!hasGrantedTrue)
            {
                return Failure(
                    ErrorCode.PermissionDenied,
                    "Capability is not granted by host policy.",
                    ModDiagnosticCodes.CapabilityDenied,
                    FormattableString.Invariant(
                        $"ModId: '{modId}'; CapabilityId: '{capabilityId}'."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private void ValidateDependenciesAndOrder(
            ModManifest manifest,
            ModRegistryState registryState,
            IReadOnlyDictionary<string, ModSemanticVersion> knownVersions,
            List<ModValidationDiagnostic> diagnostics,
            List<string> dependencyOrder)
        {
            List<ModDependency> dependencies = new(manifest.Dependencies);
            dependencies.Sort(static (left, right) =>
            {
                if (ReferenceEquals(left, right))
                {
                    return 0;
                }

                if (left is null)
                {
                    return -1;
                }

                if (right is null)
                {
                    return 1;
                }

                return string.CompareOrdinal(left.ModId, right.ModId);
            });
            List<ModRegistryEntry> directDependencies = new();
            for (int index = 0; index < dependencies.Count; index++)
            {
                ModDependency? dependency = dependencies[index];
                if (dependency is null || !ModLifecycleIdentifiers.IsCanonicalModId(dependency.ModId))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidDependency,
                        FormattableString.Invariant(
                            $"Mod '{manifest.ModId}' has an invalid dependency at index {index}."),
                        manifest.ModId));
                    continue;
                }

                Result<ModVersionRange> rangeResult = ModVersionRange.Parse(dependency.VersionRange);
                if (!rangeResult.IsSuccess)
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidVersionRange,
                        FormattableString.Invariant(
                            $"Mod '{manifest.ModId}' dependency '{dependency.ModId}' has invalid version range '{dependency.VersionRange ?? "<null>"}'."),
                        manifest.ModId));
                    continue;
                }

                if (!registryState.TryFindEntry(dependency.ModId, out ModRegistryEntry? dependencyEntry))
                {
                    if (!dependency.Optional)
                    {
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModDiagnosticCodes.MissingDependency,
                            FormattableString.Invariant(
                                $"Mod '{manifest.ModId}' requires missing dependency '{dependency.ModId}'  in range '{dependency.VersionRange}'."),
                            manifest.ModId));
                    }

                    continue;
                }

                bool live = dependencyEntry!.State is ModRuntimeState.Active or ModRuntimeState.Registered;
                if (!live)
                {
                    if (!dependency.Optional)
                    {
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModLifecycleDiagnosticCodes.DependencyNotActive,
                            FormattableString.Invariant(
                                $"Mod '{manifest.ModId}' dependency '{dependency.ModId}' is in state  {dependencyEntry.State}; dependencies must be Active or Registered."),
                            manifest.ModId));
                    }

                    continue;
                }

                if (knownVersions.TryGetValue(dependency.ModId, out ModSemanticVersion dependencyVersion) &&
                    !rangeResult.Value.IsSatisfiedBy(dependencyVersion))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.VersionConflict,
                        FormattableString.Invariant(
                            $"Mod '{manifest.ModId}' requires dependency '{dependency.ModId}' in range '{rangeResult.Value.CanonicalText}' but available version is '{dependencyVersion}'."),
                        manifest.ModId));
                    continue;
                }

                directDependencies.Add(dependencyEntry);
            }

            if (diagnostics.Count > 0)
            {
                return;
            }

            HashSet<string> visiting = new(StringComparer.Ordinal);
            HashSet<string> visited = new(StringComparer.Ordinal);
            for (int index = 0; index < directDependencies.Count; index++)
            {
                VisitDependency(directDependencies[index], registryState, manifest, diagnostics, dependencyOrder, visiting, visited);
            }
        }

        private static void VisitDependency(
            ModRegistryEntry dependency,
            ModRegistryState registryState,
            ModManifest manifest,
            List<ModValidationDiagnostic> diagnostics,
            List<string> order,
            HashSet<string> visiting,
            HashSet<string> visited)
        {
            if (visited.Contains(dependency.ModId))
            {
                return;
            }

            if (!visiting.Add(dependency.ModId))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.DependencyCycle,
                    FormattableString.Invariant(
                        $"Mod dependency cycle detected while ordering dependencies of '{manifest.ModId}' at '{dependency.ModId}'."),
                    manifest.ModId));
                return;
            }

            for (int index = 0; index < dependency.DependencyOrder.Count; index++)
            {
                string transitiveId = dependency.DependencyOrder[index];
                if (string.Equals(transitiveId, manifest.ModId, StringComparison.Ordinal))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.DependencyCycle,
                        FormattableString.Invariant(
                            $"Mod '{dependency.ModId}' depends on '{manifest.ModId}', creating a dependency cycle."),
                        manifest.ModId));
                    continue;
                }

                if (!registryState.TryFindEntry(transitiveId, out ModRegistryEntry? transitive))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.MissingDependency,
                        FormattableString.Invariant(
                            $"Mod '{dependency.ModId}' references missing transitive dependency '{transitiveId}'."),
                        manifest.ModId));
                    continue;
                }

                if (transitive!.State is not (ModRuntimeState.Active or ModRuntimeState.Registered))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModLifecycleDiagnosticCodes.DependencyNotActive,
                        FormattableString.Invariant(
                            $"Transitive dependency '{transitiveId}' of '{manifest.ModId}' is in state {transitive.State}."),
                        manifest.ModId));
                    continue;
                }

                VisitDependency(transitive, registryState, manifest, diagnostics, order, visiting, visited);
            }

            visiting.Remove(dependency.ModId);
            if (visited.Add(dependency.ModId))
            {
                order.Add(dependency.ModId);
            }
        }

        private static Result<IReadOnlyList<DefinitionRecord>> CreateDefinitionRecords(ModPackage package)
        {
            ModManifest manifest = package.Manifest!;
            Result<ModSemanticVersion> versionResult = ModSemanticVersion.Parse(manifest.Version);
            if (!versionResult.IsSuccess)
            {
                return Result<IReadOnlyList<DefinitionRecord>>.Failure(versionResult.Error);
            }

            List<DefinitionRecord> records = new();
            string prefix = manifest.ModId + ".";
            for (int index = 0; index < package.Contents.Count; index++)
            {
                ModContentRecord? content = package.Contents[index];
                if (content is null)
                {
                    return Result<IReadOnlyList<DefinitionRecord>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        FormattableString.Invariant(
                            $"Mod '{manifest.ModId}' content at index {index} is null.")));
                }

                if (content.Kind != ModContentKind.Definition)
                {
                    continue;
                }

                if (!content.NamespacedContentId.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return Result<IReadOnlyList<DefinitionRecord>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        FormattableString.Invariant(
                            $"Mod content '{content.NamespacedContentId}' is outside mod namespace '{manifest.ModId}'.")));
                }

                string name = content.NamespacedContentId[prefix.Length..];
                Result<DefinitionId> idResult = DefinitionId.Create(manifest.ModId, name);
                if (!idResult.IsSuccess)
                {
                    return Result<IReadOnlyList<DefinitionRecord>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        FormattableString.Invariant(
                            $"Mod content '{content.NamespacedContentId}' cannot be mapped to a definition id:  {idResult.Error.Message}")));
                }

                string contentHash = ComputeDefinitionContentHash(manifest, content);
                DefinitionRef reference = new(
                    idResult.Value,
                    new DefinitionVersion(versionResult.Value.Major, versionResult.Value.Minor, versionResult.Value.Patch),
                    contentHash);
                byte[] payload = content.Payload.Span.ToArray();
                records.Add(new DefinitionRecord(
                    reference,
                    content.Schema,
                    content.SchemaVersion,
                    manifest.ModId,
                    content.RequiredForActivation,
                    new ReadOnlyMemory<byte>(payload)));
            }

            records.Sort(static (left, right) => CompareDefinitionRecords(left, right));
            return Result<IReadOnlyList<DefinitionRecord>>.Success(
                Array.AsReadOnly(records.ToArray()));
        }

        private static string ComputeDefinitionContentHash(ModManifest manifest, ModContentRecord content)
        {
            ModLifecycleCanonicalWriter writer = new();
            writer.WriteString("GSR-MOD-DEFINITION");
            writer.WriteInt32(1);
            writer.WriteString(manifest.ModId);
            writer.WriteString(manifest.Version);
            writer.WriteString(content.NamespacedContentId);
            writer.WriteByte((byte)content.Kind);
            writer.WriteString(content.Schema.Value);
            writer.WriteInt32(content.SchemaVersion);
            writer.WriteBoolean(content.RequiredForActivation);
            writer.WriteBytes(content.Payload.Span);
            byte[] digest = SHA256.HashData(writer.ToArray());
            return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
        }

        private static int CompareDefinitionRecords(DefinitionRecord left, DefinitionRecord right)
        {
            int comparison = string.CompareOrdinal(left.Reference.Id.Namespace, right.Reference.Id.Namespace);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Reference.Id.Name, right.Reference.Id.Name);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Reference.Version.CompareTo(right.Reference.Version);
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.Reference.ContentHash, right.Reference.ContentHash);
        }

        private static bool RecordsEqual(DefinitionRecord left, DefinitionRecord right)
        {
            return left.Reference.Equals(right.Reference) &&
                left.PayloadSchema == right.PayloadSchema &&
                left.PayloadSchemaVersion == right.PayloadSchemaVersion &&
                string.Equals(left.OwnerModuleId, right.OwnerModuleId, StringComparison.Ordinal) &&
                left.RequiredForActivation == right.RequiredForActivation &&
                left.Payload.Span.SequenceEqual(right.Payload.Span);
        }

        private Result<Unit> PreflightDefinitions(
            IReadOnlyList<DefinitionRecord> definitions,
            List<DefinitionRecord> toRegister)
        {
            for (int index = 0; index < definitions.Count; index++)
            {
                DefinitionRecord definition = definitions[index];
                Result<DefinitionRecord> existing = InvokeDefinitionGet(definition.Reference);
                if (existing.IsSuccess)
                {
                    if (!RecordsEqual(existing.Value, definition))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            "Definition is already registered with different content.",
                            ModLifecycleDiagnosticCodes.DefinitionConflict,
                            FormattableString.Invariant(
                                $"Definition: '{definition.Reference.Id.Namespace}.{definition.Reference.Id.Name}'."));
                    }

                    continue;
                }

                if (existing.Error.Code == ErrorCode.NotFound)
                {
                    toRegister.Add(definition);
                    continue;
                }

                return CombineFailure(
                    existing.Error,
                    "Definition registry lookup failed.",
                    ModLifecycleDiagnosticCodes.DefinitionRegistrationFailed,
                    Result<Unit>.Success(Unit.Value));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> RetireOwnedDefinitions(
            IReadOnlyList<ModDefinitionEntry> ownedDefinitions,
            List<DefinitionRecord> retiredDefinitions)
        {
            if (ownedDefinitions.Count == 0)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (_definitionRegistry is null)
            {
                return Failure(
                    ErrorCode.DomainRejected,
                    "Definition registry port is required to retire mod definitions.",
                    ModLifecycleDiagnosticCodes.DefinitionRegistryMissing,
                    $"DefinitionCount: {ownedDefinitions.Count}.");
            }

            List<DefinitionRecord> previouslyRetired = new();
            for (int index = 0; index < ownedDefinitions.Count; index++)
            {
                DefinitionRef reference = ownedDefinitions[index].Reference;
                Result<DefinitionRecord> existing = InvokeDefinitionGet(reference);
                if (!existing.IsSuccess)
                {
                    if (existing.Error.Code == ErrorCode.NotFound)
                    {
                        continue;
                    }

                    Result<Unit> rollback = ReRegisterDefinitions(previouslyRetired);
                    return CombineFailure(
                        existing.Error,
                        "Definition registry lookup failed during retirement.",
                        ModLifecycleDiagnosticCodes.DefinitionRetirementFailed,
                        rollback);
                }

                Result<Unit> retire = InvokeDefinitionRetire(reference);
                if (!retire.IsSuccess)
                {
                    Result<Unit> rollback = ReRegisterDefinitions(previouslyRetired);
                    return CombineFailure(
                        retire.Error,
                        "Mod definition retirement failed.",
                        ModLifecycleDiagnosticCodes.DefinitionRetirementFailed,
                        rollback);
                }

                previouslyRetired.Add(existing.Value);
            }

            retiredDefinitions.AddRange(previouslyRetired);
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> RetireRegisteredDefinitions(IReadOnlyList<DefinitionRecord> registered)
        {
            List<GsrError> errors = new();
            for (int index = registered.Count - 1; index >= 0; index--)
            {
                Result<Unit> retire = InvokeDefinitionRetire(registered[index].Reference);
                if (!retire.IsSuccess && retire.Error.Code != ErrorCode.NotFound)
                {
                    errors.Add(retire.Error);
                }
            }

            if (errors.Count == 0)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Failed to roll back registered definitions.",
                FormatErrors(errors)));
        }

        private Result<Unit> ReRegisterDefinitions(IReadOnlyList<DefinitionRecord> records)
        {
            List<GsrError> errors = new();
            for (int index = records.Count - 1; index >= 0; index--)
            {
                Result<Unit> register = InvokeDefinitionRegister(records[index]);
                if (!register.IsSuccess)
                {
                    errors.Add(register.Error);
                }
            }

            if (errors.Count == 0)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Failed to restore retired definitions.",
                FormatErrors(errors)));
        }

        private Result<Unit> RollbackTransferIfNeeded(TransferPlan? plan, bool transferCompleted)
        {
            if (!transferCompleted || plan is null)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (_transferMigrator is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Transfer migrator is unavailable for rollback."));
            }

            try
            {
                Result<Unit> rollback = _transferMigrator.Rollback(plan);
                if (rollback.IsSuccess)
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    rollback.Error.Code == ErrorCode.None ? ErrorCode.CoreInvariantViolation : rollback.Error.Code,
                    "Transfer rollback failed.",
                    FormattableString.Invariant(
                        $"Code: {ModLifecycleDiagnosticCodes.TransferRollbackFailed}; {rollback.Error.Message}")));
            }
            catch (Exception exception)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Transfer rollback threw an exception.",
                    FormattableString.Invariant(
                        $"Code: {ModLifecycleDiagnosticCodes.TransferRollbackFailed}; {exception.GetType().Name}: {exception.Message}")));
            }
        }

        private static Result<Unit> CombineRollback(Result<Unit> first, Result<Unit> second)
        {
            if (!first.IsSuccess)
            {
                return first;
            }

            return second;
        }

        private Result<Unit> ValidateReferenceReport(
            ModRegistryState state,
            string modId,
            ModReferenceReport report)
        {
            if (report.References is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Mod reference report references are null.",
                    ModLifecycleDiagnosticCodes.InvalidPlan,
                    FormattableString.Invariant($"ModId: '{modId}'."));
            }

            Result<Unit> policyValidation = ValidatePolicy(modId, report);
            if (!policyValidation.IsSuccess)
            {
                return policyValidation;
            }

            ModReferenceSummary summary = report.References;
            for (int index = 0; index < summary.RuleInstances.Count; index++)
            {
                if (summary.RuleInstances[index].IsEmpty)
                {
                    return InvalidReference(modId, "Rule instance identifier is empty.");
                }
            }

            for (int index = 0; index < summary.Effects.Count; index++)
            {
                if (summary.Effects[index].IsEmpty)
                {
                    return InvalidReference(modId, "Effect identifier is empty.");
                }
            }

            for (int index = 0; index < summary.Timers.Count; index++)
            {
                if (summary.Timers[index].IsEmpty)
                {
                    return InvalidReference(modId, "Timer identifier is empty.");
                }
            }

            for (int index = 0; index < summary.Workflows.Count; index++)
            {
                if (summary.Workflows[index].IsEmpty)
                {
                    return InvalidReference(modId, "Workflow identifier is empty.");
                }
            }

            for (int index = 0; index < summary.OwnedResources.Count; index++)
            {
                OwnedResourceKey key = summary.OwnedResources[index];
                if (key.OwnerInstanceId.IsEmpty || string.IsNullOrWhiteSpace(key.ResourceKindId) || key.ResourceId.IsEmpty)
                {
                    return InvalidReference(modId, "Owned resource key is incomplete.");
                }
            }

            for (int index = 0; index < report.PreservedOptionalDataKeys.Count; index++)
            {
                if (string.IsNullOrWhiteSpace(report.PreservedOptionalDataKeys[index]))
                {
                    return InvalidReference(modId, "Preserved optional data key is empty.");
                }
            }

            if (report.RemovalPolicy == OwnedStateRemovalPolicy.TransferToReplacement)
            {
                string? replacement = report.ReplacementModId;
                if (!ModLifecycleIdentifiers.IsCanonicalModId(replacement) ||
                    string.Equals(replacement, modId, StringComparison.Ordinal) ||
                    !state.TryFindEntry(replacement!, out ModRegistryEntry? replacementEntry) ||
                    replacementEntry!.State != ModRuntimeState.Active)
                {
                    return Failure(
                        ErrorCode.DomainRejected,
                        "Transfer replacement mod is invalid or not active.",
                        ModLifecycleDiagnosticCodes.TransferTargetInvalid,
                        FormattableString.Invariant(
                            $"ModId: '{modId}'; ReplacementModId: '{replacement ?? "<null>"}'."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> ValidatePolicy(string modId, ModReferenceReport report)
        {
            OwnedStateRemovalPolicy policy = report.RemovalPolicy;
            if (!IsDefinedRemovalPolicy(policy))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Mod removal policy is not defined.",
                    ModLifecycleDiagnosticCodes.InvalidPlan,
                    FormattableString.Invariant(
                        $"ModId: '{modId}'; Policy: {(byte)policy}."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> InvalidReference(string modId, string message)
            => Failure(
                ErrorCode.ValidationFailed,
                message,
                ModLifecycleDiagnosticCodes.InvalidPlan,
                FormattableString.Invariant($"ModId: '{modId}'."));

        private static bool IsDefinedRemovalPolicy(OwnedStateRemovalPolicy policy)
        {
            return policy is OwnedStateRemovalPolicy.RemoveOwnedState
                or OwnedStateRemovalPolicy.LetExistingEffectsExpire
                or OwnedStateRemovalPolicy.TransferToReplacement
                or OwnedStateRemovalPolicy.BlockRemoval;
        }

        private void RecordRecoveryFailure(
            string modId,
            OwnedStateRemovalPolicy policy,
            int attempt,
            IReadOnlyList<ModActiveReference> remainingReferences,
            IReadOnlyList<OwnedResourceKey> remainingResources,
            IReadOnlyList<string> preservedOptionalData,
            string diagnosticCode,
            string message,
            string detail)
        {
            ModValidationDiagnostic diagnostic = new(
                diagnosticCode,
                FormattableString.Invariant($"{message} {detail}"),
                modId);
            ModRecoveryRecord record = new(
                modId,
                ModRecoveryState.RecoveryRequired,
                policy,
                attempt,
                Array.AsReadOnly(remainingReferences.ToArray()),
                Array.AsReadOnly(remainingResources.ToArray()),
                preservedOptionalData,
                Array.AsReadOnly(new[] { diagnostic }));
            lock (_sync)
            {
                _recoveryRecords[modId] = record;
            }
        }

        private Result<ModReferenceReport> InvokeProbe(string modId)
        {
            try
            {
                return _referenceProbe!.Inspect(modId);
            }
            catch (Exception exception)
            {
                return Result<ModReferenceReport>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Mod reference probe threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private Result<Unit> InvokeActiveReferenceRemove(ModActiveReference reference)
        {
            try
            {
                return _activeReferenceCleaner!.Remove(reference);
            }
            catch (Exception exception)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Active reference cleaner threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private Result<Unit> InvokeOwnedResourceCleanup(OwnedResourceKey key)
        {
            try
            {
                return _ownedResourceCleaner!.Cleanup(key);
            }
            catch (Exception exception)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Owned resource cleaner threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private Result<DefinitionRecord> InvokeDefinitionGet(DefinitionRef reference)
        {
            try
            {
                return _definitionRegistry!.Get(reference);
            }
            catch (Exception exception)
            {
                return Result<DefinitionRecord>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Definition registry lookup threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private Result<Unit> InvokeDefinitionRegister(DefinitionRecord definition)
        {
            try
            {
                return _definitionRegistry!.Register(definition);
            }
            catch (Exception exception)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Definition registry registration threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private Result<Unit> InvokeDefinitionRetire(DefinitionRef reference)
        {
            try
            {
                return _definitionRegistry!.Retire(reference);
            }
            catch (Exception exception)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Definition registry retirement threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private Result<Unit> InvokeTransfer(TransferPlan plan)
        {
            try
            {
                return _transferMigrator!.Transfer(plan);
            }
            catch (Exception exception)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Transfer migrator threw an exception.",
                    FormattableString.Invariant($"{exception.GetType().Name}: {exception.Message}")));
            }
        }

        private static Result<Unit> ValidationFailure(
            List<ModValidationDiagnostic> found,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics)
        {
            plan = null;
            if (found.Count == 0)
            {
                found.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.ResolutionFailed,
                    "Mod validation failed without a diagnostic.",
                    null));
            }

            IReadOnlyList<ModValidationDiagnostic> normalized = ModRuntimeDiagnosticOrder.Normalize(found);
            if (normalized.Count == 0)
            {
                normalized = Array.AsReadOnly(new[]
                {
                    new ModValidationDiagnostic(
                        ModDiagnosticCodes.ResolutionFailed,
                        "Mod validation failed without a diagnostic.",
                        null),
                });
            }

            diagnostics = normalized;
            List<string> codes = new();
            for (int index = 0; index < normalized.Count; index++)
            {
                if (!codes.Contains(normalized[index].Code, StringComparer.Ordinal))
                {
                    codes.Add(normalized[index].Code);
                }
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Mod package validation failed.",
                FormattableString.Invariant($"Codes: {string.Join(",", codes)}.")));
        }

        private Result<Unit> ReentryFailure()
            => Failure(
                ErrorCode.InvalidState,
                "Mod lifecycle mutation reentry is not allowed.",
                ModLifecycleDiagnosticCodes.CallbackReentry,
                "A lifecycle callback attempted to mutate the mod lifecycle coordinator.");

        private static Result<Unit> Failure(
            ErrorCode code,
            string message,
            string diagnosticCode,
            string? detail)
        {
            string combined = detail is null
                ? FormattableString.Invariant($"Code: {diagnosticCode}.")
                : FormattableString.Invariant($"Code: {diagnosticCode}; {detail}");
            return Result<Unit>.Failure(new GsrError(code, message, combined));
        }

        private static Result<Unit> CombineFailure(
            GsrError error,
            string message,
            string diagnosticCode,
            Result<Unit> rollback,
            string? detail = null)
        {
            ErrorCode code = error.Code == ErrorCode.None ? ErrorCode.DomainRejected : error.Code;
            string errorDetail = AppendDetail(error.Detail, error.Message);
            if (detail is not null)
            {
                errorDetail = AppendDetail(errorDetail, detail);
            }

            if (!rollback.IsSuccess)
            {
                errorDetail = AppendDetail(
                    errorDetail,
                    $"RollbackFailure={rollback.Error.Code}:{rollback.Error.Message}");
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    FormattableString.Invariant($"{message} Rollback also failed."),
                    FormattableString.Invariant(
                        $"Code: {ModLifecycleDiagnosticCodes.DefinitionRollbackFailed}; PrimaryCode: {diagnosticCode}; {errorDetail}")));
            }

            return Result<Unit>.Failure(new GsrError(
                code,
                FormattableString.Invariant($"{message} {detail ?? string.Empty}").Trim(),
                FormattableString.Invariant($"Code: {diagnosticCode}; {errorDetail}")));
        }

        private static string AppendDetail(string? first, string? second)
        {
            if (string.IsNullOrWhiteSpace(first))
            {
                return second ?? string.Empty;
            }

            if (string.IsNullOrWhiteSpace(second))
            {
                return first;
            }

            return first + " " + second;
        }

        private static string FormatErrors(List<GsrError> errors)
        {
            List<string> parts = new(errors.Count);
            for (int index = 0; index < errors.Count; index++)
            {
                parts.Add(FormattableString.Invariant(
                    $"[{errors[index].Code}] {errors[index].Message} {errors[index].Detail}").Trim());
            }

            return string.Join(" | ", parts);
        }

        private static string SummarizeReferences(ModReferenceSummary summary)
        {
            string firstRule = summary.RuleInstances.Count > 0
                ? FormatStableId(summary.RuleInstances[0])
                : "none";
            string firstOwned = summary.OwnedResources.Count > 0
                ? FormatOwnedResource(summary.OwnedResources[0])
                : "none";
            return FormattableString.Invariant(
                $"Rules={summary.RuleInstances.Count}; Effects={summary.Effects.Count}; Timers={summary.Timers.Count}; Workflows={summary.Workflows.Count}; OwnedResources={summary.OwnedResources.Count}; FirstRule={firstRule}; FirstOwnedResource={firstOwned}.");
        }

        private static string FormatStableId(StableId id)
            => FormattableString.Invariant($"{id.High}:{id.Low}");

        private static string FormatOwnedResource(OwnedResourceKey key)
        {
            return FormattableString.Invariant(
                $"{key.ResourceKindId}/{key.OwnerInstanceId.High}:{key.OwnerInstanceId.Low}/{key.ResourceId.High}:{key.ResourceId.Low}");
        }

        private sealed record PlanKey(string ModId, string ContentHash);

        private sealed record ValidatedPackageMetadata(
            string ModId,
            string VersionText,
            ModSemanticVersion Version,
            string ContentHash,
            IReadOnlyList<CapabilityGrant> Grants,
            IReadOnlyList<DefinitionRecord> Definitions,
            IReadOnlyList<ModDefinitionEntry> DefinitionEntries);
    }
}
