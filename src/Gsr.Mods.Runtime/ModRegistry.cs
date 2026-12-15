using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;

namespace Gsr.Mods.Contracts
{
    /// <summary>Persisted mod runtime lifecycle state. Numeric values are stable and must not be renumbered.</summary>
    public enum ModRuntimeState : byte
    {
        Discovered = 0,
        Validated = 1,
        Registered = 2,
        Active = 3,
        Disabled = 4,
        Retiring = 5,
        Unloaded = 6,
        Faulted = 7,
    }

    /// <summary>
    /// Immutable activation plan for one mod. Collections are defensively copied and equality is content based.
    /// <see cref="ExpectedDefinitionEpoch"/> must match the active registry epoch when the plan is registered and
    /// applied; a stale epoch is rejected with <see cref="ErrorCode.ConcurrencyConflict"/>.
    /// </summary>
    public sealed record ModActivationPlan(
        string ModId,
        string ContentHash,
        long ExpectedDefinitionEpoch,
        IReadOnlyList<string> DependencyOrder,
        IReadOnlyList<CapabilityGrant> Grants)
    {
        private readonly IReadOnlyList<string>? _dependencyOrder = ModLifecycleCopy.ReadOnlyList(DependencyOrder);

        private readonly IReadOnlyList<CapabilityGrant>? _grants = ModLifecycleCopy.ReadOnlyList(Grants);

        public IReadOnlyList<string> DependencyOrder
        {
            get => _dependencyOrder!;
            init => _dependencyOrder = ModLifecycleCopy.ReadOnlyList(value);
        }

        public IReadOnlyList<CapabilityGrant> Grants
        {
            get => _grants!;
            init => _grants = ModLifecycleCopy.ReadOnlyList(value);
        }

        public bool Equals(ModActivationPlan? other)
        {
            return other is not null &&
                string.Equals(ModId, other.ModId, StringComparison.Ordinal) &&
                string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal) &&
                ExpectedDefinitionEpoch == other.ExpectedDefinitionEpoch &&
                ModLifecycleCopy.ListEquals(_dependencyOrder, other._dependencyOrder) &&
                ModLifecycleCopy.ListEquals(_grants, other._grants);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(ModId, StringComparer.Ordinal);
            hash.Add(ContentHash, StringComparer.Ordinal);
            hash.Add(ExpectedDefinitionEpoch);
            hash.Add(ModLifecycleCopy.ListHashCode(_dependencyOrder));
            hash.Add(ModLifecycleCopy.ListHashCode(_grants));
            return hash.ToHashCode();
        }
    }

    /// <summary>Registry contract for registering and toggling mod activation state at safe points.</summary>
    public interface IModRegistry
    {
        long DefinitionEpoch { get; }

        Result<Unit> Register(ModActivationPlan plan);

        Result<Unit> Disable(string modId);

        Result<Unit> Enable(string modId);

        Result<Unit> Retire(string modId);
    }

    /// <summary>
    /// Safe-point lifecycle coordinator contract. Validation and planning never execute mod content; activation and
    /// unload verify the safe point, active references, removal policy, immutable delta, and definition epoch before
    /// performing an atomic registry swap.
    /// </summary>
    public interface IModLifecycleCoordinator
    {
        Result<Unit> ValidateAndPlan(
            ModPackage package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Result<Unit> ApplyAtSafePoint(ModActivationPlan plan);

        Result<Unit> UnloadAtSafePoint(string modId);
    }

    /// <summary>Stable diagnostic codes emitted by mod lifecycle validation and safe-point operations.</summary>
    public static class ModLifecycleDiagnosticCodes
    {
        public const string SafePointBusy = "SafePointBusy";
        public const string CallbackReentry = "CallbackReentry";
        public const string InvalidSafePointContext = "InvalidSafePointContext";
        public const string DefinitionEpochMismatch = "DefinitionEpochMismatch";
        public const string ModNotFound = "ModNotFound";
        public const string ModAlreadyRegistered = "ModAlreadyRegistered";
        public const string InvalidModState = "InvalidModState";
        public const string InvalidPlan = "InvalidPlan";
        public const string InvalidGrant = "InvalidCapabilityGrant";
        public const string UnauthorizedGrant = "UnauthorizedCapabilityGrant";
        public const string DependencyNotActive = "DependencyNotActive";
        public const string DependentModsRemain = "DependentModsRemain";
        public const string DefinitionConflict = "DefinitionConflict";
        public const string DefinitionRegistryMissing = "DefinitionRegistryMissing";
        public const string DefinitionRegistrationFailed = "DefinitionRegistrationFailed";
        public const string DefinitionRetirementFailed = "DefinitionRetirementFailed";
        public const string DefinitionRollbackFailed = "DefinitionRollbackFailed";
        public const string ReferenceProbeNotConfigured = "ReferenceProbeNotConfigured";
        public const string ReferenceProbeFailed = "ReferenceProbeFailed";
        public const string ActiveReferencesBlockRemoval = "ActiveReferencesBlockRemoval";
        public const string OwnedResourceCleanerMissing = "OwnedResourceCleanerMissing";
        public const string ActiveReferenceCleanerMissing = "ActiveReferenceCleanerMissing";
        public const string OwnedResourceCleanupFailed = "OwnedResourceCleanupFailed";
        public const string ActiveReferenceCleanupFailed = "ActiveReferenceCleanupFailed";
        public const string TransferMigratorMissing = "TransferMigratorMissing";
        public const string TransferTargetInvalid = "TransferTargetInvalid";
        public const string TransferFailed = "TransferFailed";
        public const string TransferRollbackFailed = "TransferRollbackFailed";
        public const string DeltaApplyFailed = "DeltaApplyFailed";
        public const string OptionalDataPreserved = "OptionalDataPreserved";
    }

    /// <summary>
    /// Explicit mod runtime state machine. Transitions model both individual steps and atomic multi-step operations
    /// (for example Active to Unloaded, or Discovered to Registered during registration from a discovered plan).
    /// </summary>
    public static class ModRuntimeStateMachine
    {
        private static readonly IReadOnlyList<ModRuntimeState> NoTransitions =
            Array.AsReadOnly(Array.Empty<ModRuntimeState>());

        private static readonly IReadOnlyList<ModRuntimeState> DiscoveredTransitions =
            Array.AsReadOnly(new[] { ModRuntimeState.Validated, ModRuntimeState.Registered });

        private static readonly IReadOnlyList<ModRuntimeState> ValidatedTransitions =
            Array.AsReadOnly(new[] { ModRuntimeState.Registered });

        private static readonly IReadOnlyList<ModRuntimeState> RegisteredTransitions =
            Array.AsReadOnly(new[]
            {
            ModRuntimeState.Active,
            ModRuntimeState.Retiring,
            ModRuntimeState.Unloaded,
            });

        private static readonly IReadOnlyList<ModRuntimeState> ActiveTransitions =
            Array.AsReadOnly(new[]
            {
            ModRuntimeState.Disabled,
            ModRuntimeState.Retiring,
            ModRuntimeState.Unloaded,
            ModRuntimeState.Faulted,
            });

        private static readonly IReadOnlyList<ModRuntimeState> DisabledTransitions =
            Array.AsReadOnly(new[]
            {
            ModRuntimeState.Active,
            ModRuntimeState.Retiring,
            ModRuntimeState.Unloaded,
            ModRuntimeState.Faulted,
            });

        private static readonly IReadOnlyList<ModRuntimeState> RetiringTransitions =
            Array.AsReadOnly(new[] { ModRuntimeState.Unloaded, ModRuntimeState.Faulted });

        private static readonly IReadOnlyList<ModRuntimeState> FaultedTransitions =
            Array.AsReadOnly(new[] { ModRuntimeState.Retiring, ModRuntimeState.Unloaded });

        public static bool IsDefined(ModRuntimeState state)
        {
            return state is ModRuntimeState.Discovered
                or ModRuntimeState.Validated
                or ModRuntimeState.Registered
                or ModRuntimeState.Active
                or ModRuntimeState.Disabled
                or ModRuntimeState.Retiring
                or ModRuntimeState.Unloaded
                or ModRuntimeState.Faulted;
        }

        public static IReadOnlyList<ModRuntimeState> GetAllowedTransitions(ModRuntimeState state)
        {
            return state switch
            {
                ModRuntimeState.Discovered => DiscoveredTransitions,
                ModRuntimeState.Validated => ValidatedTransitions,
                ModRuntimeState.Registered => RegisteredTransitions,
                ModRuntimeState.Active => ActiveTransitions,
                ModRuntimeState.Disabled => DisabledTransitions,
                ModRuntimeState.Retiring => RetiringTransitions,
                ModRuntimeState.Unloaded => NoTransitions,
                ModRuntimeState.Faulted => FaultedTransitions,
                _ => NoTransitions,
            };
        }

        public static bool IsTransitionAllowed(ModRuntimeState current, ModRuntimeState next)
        {
            if (!IsDefined(current) || !IsDefined(next))
            {
                return false;
            }

            IReadOnlyList<ModRuntimeState> allowed = GetAllowedTransitions(current);
            for (int index = 0; index < allowed.Count; index++)
            {
                if (allowed[index] == next)
                {
                    return true;
                }
            }

            return false;
        }

        public static Result<ModRuntimeState> Transition(ModRuntimeState current, ModRuntimeState next)
        {
            if (!IsDefined(current))
            {
                return Result<ModRuntimeState>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Current mod runtime state is not defined.",
                    FormattableString.Invariant($"Current: {(byte)current}.")));
            }

            if (!IsDefined(next))
            {
                return Result<ModRuntimeState>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Next mod runtime state is not defined.",
                    FormattableString.Invariant($"Current: {current}; Next: {(byte)next}.")));
            }

            if (!IsTransitionAllowed(current, next))
            {
                return Result<ModRuntimeState>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Mod runtime state transition is not allowed.",
                    FormattableString.Invariant($"From: {current}; To: {next}.")));
            }

            return Result<ModRuntimeState>.Success(next);
        }
    }

    /// <summary>
    /// Structural validation for activation plans: canonical mod id, normalized sha256 content hash, non-negative
    /// definition epoch, unique non-self canonical dependency order, and unique host-issued capability grants.
    /// </summary>
    public static class ModActivationPlanValidator
    {
        public static Result<Unit> Validate(ModActivationPlan? plan)
        {
            Result<string> result = ValidateAndNormalize(plan);
            return result.IsSuccess
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(result.Error);
        }

        internal static Result<string> ValidateAndNormalize(ModActivationPlan? plan)
        {
            if (plan is null)
            {
                return Result<string>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod activation plan is null."));
            }

            if (!ModLifecycleIdentifiers.IsCanonicalModId(plan.ModId))
            {
                return Failure($"Mod activation plan identifier '{plan.ModId ?? "<null>"}' is not canonical.");
            }

            if (!ModContentHash.TryNormalize(plan.ContentHash, out string normalizedHash))
            {
                return Failure(
                    $"Mod activation plan content hash '{plan.ContentHash ?? "<null>"}' is not a canonical sha256 hash.");
            }

            if (plan.ExpectedDefinitionEpoch < 0)
            {
                return Failure(
                    FormattableString.Invariant(
                        $"Mod activation plan expected definition epoch {plan.ExpectedDefinitionEpoch} is negative."));
            }

            if (plan.DependencyOrder is null)
            {
                return Failure("Mod activation plan dependency order is null.");
            }

            HashSet<string> dependencies = new(StringComparer.Ordinal);
            for (int index = 0; index < plan.DependencyOrder.Count; index++)
            {
                string? dependencyId = plan.DependencyOrder[index];
                if (!ModLifecycleIdentifiers.IsCanonicalModId(dependencyId))
                {
                    return Failure(
                        FormattableString.Invariant(
                            $"Mod activation plan dependency at index {index} '{dependencyId ?? "<null>"}' is not canonical."));
                }

                if (string.Equals(dependencyId, plan.ModId, StringComparison.Ordinal))
                {
                    return Failure("Mod activation plan dependency order contains the mod itself.");
                }

                if (!dependencies.Add(dependencyId!))
                {
                    return Failure(
                        FormattableString.Invariant(
                            $"Mod activation plan dependency '{dependencyId}' is duplicated."));
                }
            }

            if (plan.Grants is null)
            {
                return Failure("Mod activation plan capability grants are null.");
            }

            HashSet<string> capabilities = new(StringComparer.Ordinal);
            for (int index = 0; index < plan.Grants.Count; index++)
            {
                CapabilityGrant? grant = plan.Grants[index];
                if (grant is null)
                {
                    return Failure(
                        FormattableString.Invariant(
                            $"Mod activation plan capability grant at index {index} is null."));
                }

                if (!ModLifecycleIdentifiers.IsCanonicalCapability(grant.CapabilityId))
                {
                    return Failure(
                        FormattableString.Invariant(
                            $"Mod activation plan capability grant '{grant.CapabilityId ?? "<null>"}' is not canonical."));
                }

                if (string.IsNullOrWhiteSpace(grant.GrantedBy))
                {
                    return Failure(
                        FormattableString.Invariant(
                            $"Mod activation plan capability grant '{grant.CapabilityId}' has an empty authority."));
                }

                if (!capabilities.Add(grant.CapabilityId))
                {
                    return Failure(
                        FormattableString.Invariant(
                            $"Mod activation plan capability grant '{grant.CapabilityId}' is duplicated."));
                }
            }

            return Result<string>.Success(normalizedHash);
        }

        private static Result<string> Failure(string message)
            => Result<string>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
    }

}

namespace Gsr.Mods.Runtime
{
    using Gsr.Mods.Contracts;

    /// <summary>
    /// Thread-safe mod registry storing immutable registry states keyed by definition epoch. All public mutations
    /// require safe-point entry through the injected gate, validate expected definition epochs and state
    /// transitions, and swap the immutable state atomically; failures leave the current state and epoch untouched.
    /// Old epoch snapshots are retained for in-flight batches.
    /// </summary>
    public sealed class ModRegistry : IModRegistry
    {
        private readonly object _sync = new();
        private readonly ISafePointGate _safePointGate;
        private readonly SortedDictionary<long, ModRegistryState> _epochStates = new();
        private ModRegistryState _state;
        private bool _mutationActive;

        public ModRegistry()
            : this(null)
        {
        }

        public ModRegistry(ISafePointGate? safePointGate)
        {
            _safePointGate = safePointGate ?? new ExecutionSafePointGate(IdleExecutionActivityProbe.Instance);
            _state = ModRegistryState.Empty;
            _epochStates.Add(_state.DefinitionEpoch, _state);
        }

        public long DefinitionEpoch
        {
            get
            {
                lock (_sync)
                {
                    return _state.DefinitionEpoch;
                }
            }
        }

        public ISafePointGate SafePointGate => _safePointGate;

        public Result<Unit> Register(ModActivationPlan plan)
        {
            return ExecuteMutation("ModRegistry.Register", () => RegisterCore(plan));
        }

        public Result<Unit> Disable(string modId)
        {
            return ExecuteMutation("ModRegistry.Disable", () => DisableCore(modId));
        }

        public Result<Unit> Enable(string modId)
        {
            return ExecuteMutation("ModRegistry.Enable", () => EnableCore(modId));
        }

        public Result<Unit> Retire(string modId)
        {
            return ExecuteMutation("ModRegistry.Retire", () => RetireCore(modId));
        }

        /// <summary>Applies a pre-validated immutable delta atomically at a safe point.</summary>
        public Result<Unit> ApplyDelta(RegistryDelta delta)
        {
            return ExecuteMutation("ModRegistry.ApplyDelta", () => ApplyDeltaCore(delta));
        }

        public ModRegistryState GetState()
        {
            lock (_sync)
            {
                return _state;
            }
        }

        public Result<ModRegistryState> GetState(long definitionEpoch)
        {
            if (definitionEpoch < 0)
            {
                return Result<ModRegistryState>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Definition epoch cannot be negative."));
            }

            lock (_sync)
            {
                if (_epochStates.TryGetValue(definitionEpoch, out ModRegistryState? snapshot))
                {
                    return Result<ModRegistryState>.Success(snapshot);
                }
            }

            return Result<ModRegistryState>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Registry state for the requested definition epoch is not retained.",
                FormattableString.Invariant($"DefinitionEpoch: {definitionEpoch}.")));
        }

        public Result<ModRegistryEntry> Get(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<ModRegistryEntry>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            lock (_sync)
            {
                return _state.FindEntry(modId);
            }
        }

        public IReadOnlyList<ModRegistryEntry> Enumerate()
        {
            lock (_sync)
            {
                return _state.Entries;
            }
        }

        public IReadOnlyList<ModRegistryEntry> EnumerateActive()
        {
            lock (_sync)
            {
                List<ModRegistryEntry> active = new();
                IReadOnlyList<ModRegistryEntry> entries = _state.Entries;
                for (int index = 0; index < entries.Count; index++)
                {
                    if (entries[index].State == ModRuntimeState.Active)
                    {
                        active.Add(entries[index]);
                    }
                }

                return Array.AsReadOnly(active.ToArray());
            }
        }

        internal Result<Unit> ApplyDeltaFromCoordinator(RegistryDelta delta)
        {
            if (delta is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Registry delta is null."));
            }

            lock (_sync)
            {
                Result<ModRegistryState> applied = delta.ApplyTo(_state);
                if (!applied.IsSuccess)
                {
                    return Result<Unit>.Failure(applied.Error);
                }

                CommitState(applied.Value);
                return Result<Unit>.Success(Unit.Value);
            }
        }

        private Result<Unit> ExecuteMutation(string operation, Func<Result<Unit>> mutation)
        {
            Result<SafePointLease> lease = _safePointGate.TryEnterSafePoint(operation);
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
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.InvalidState,
                            "Mod registry mutation reentry is not allowed.",
                            FormattableString.Invariant(
                                $"Operation: '{operation}'; Code: {ModLifecycleDiagnosticCodes.CallbackReentry}.")));
                    }

                    _mutationActive = true;
                    try
                    {
                        return mutation();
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

        private Result<Unit> RegisterCore(ModActivationPlan plan)
        {
            Result<string> validation = ModActivationPlanValidator.ValidateAndNormalize(plan);
            if (!validation.IsSuccess)
            {
                return Result<Unit>.Failure(validation.Error);
            }

            string normalizedHash = validation.Value;
            ModRegistryState state = _state;
            if (plan.ExpectedDefinitionEpoch != state.DefinitionEpoch)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    "Mod activation plan expected definition epoch does not match the current registry epoch.",
                    FormattableString.Invariant(
                        $"Expected: {plan.ExpectedDefinitionEpoch}; Current: {state.DefinitionEpoch}; Code: {ModLifecycleDiagnosticCodes.DefinitionEpochMismatch}.")));
            }

            bool entryExists = state.TryFindEntry(plan.ModId, out ModRegistryEntry? existing);
            if (entryExists)
            {
                if (existing!.State == ModRuntimeState.Unloaded)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Unloaded mod entries are terminal and cannot be re-registered.",
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; State: {existing.State}; Code: {ModLifecycleDiagnosticCodes.InvalidModState}.")));
                }

                if (existing.State is not (ModRuntimeState.Discovered or ModRuntimeState.Validated))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Mod identifier is already registered.",
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; State: {existing.State}; Code: {ModLifecycleDiagnosticCodes.ModAlreadyRegistered}.")));
                }

                if (!string.Equals(existing.ContentHash, normalizedHash, StringComparison.Ordinal))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Mod activation plan content hash does not match the validated registry entry.",
                        FormattableString.Invariant(
                            $"ModId: '{plan.ModId}'; ExistingHash: '{existing.ContentHash}'; RequestedHash: '{normalizedHash}'.")));
                }
            }

            Result<Unit> dependencyValidation = ValidateDependencyEntries(state, plan.DependencyOrder, isEnable: false);
            if (!dependencyValidation.IsSuccess)
            {
                return dependencyValidation;
            }

            ModRegistryEntry registered = new(
                plan.ModId,
                normalizedHash,
                ModRuntimeState.Registered,
                plan.DependencyOrder,
                plan.Grants);
            RegistryDeltaBuilder builder = new();
            builder.UpsertMod(registered);
            Result<RegistryDelta> deltaResult = builder.Build(state);
            if (!deltaResult.IsSuccess)
            {
                return Result<Unit>.Failure(deltaResult.Error);
            }

            Result<ModRegistryState> applied = deltaResult.Value.ApplyTo(state);
            if (!applied.IsSuccess)
            {
                return Result<Unit>.Failure(applied.Error);
            }

            CommitState(applied.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> DisableCore(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            ModRegistryState state = _state;
            if (!state.TryFindEntry(modId, out ModRegistryEntry? existing))
            {
                return NotFound(modId);
            }

            if (existing!.State == ModRuntimeState.Disabled)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (existing.State != ModRuntimeState.Active)
            {
                return InvalidState(modId, existing.State, "disable");
            }

            ModRegistryEntry disabled = existing with { State = ModRuntimeState.Disabled };
            RegistryDeltaBuilder builder = new();
            builder.UpsertMod(disabled);
            Result<RegistryDelta> deltaResult = builder.Build(state);
            if (!deltaResult.IsSuccess)
            {
                return Result<Unit>.Failure(deltaResult.Error);
            }

            Result<ModRegistryState> applied = deltaResult.Value.ApplyTo(state);
            if (!applied.IsSuccess)
            {
                return Result<Unit>.Failure(applied.Error);
            }

            CommitState(applied.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> EnableCore(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            ModRegistryState state = _state;
            if (!state.TryFindEntry(modId, out ModRegistryEntry? existing))
            {
                return NotFound(modId);
            }

            if (existing!.State == ModRuntimeState.Active)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (existing.State != ModRuntimeState.Disabled)
            {
                return InvalidState(modId, existing.State, "enable");
            }

            Result<Unit> dependencyValidation = ValidateDependencyEntries(state, existing.DependencyOrder, isEnable: true);
            if (!dependencyValidation.IsSuccess)
            {
                return dependencyValidation;
            }

            ModRegistryEntry enabled = existing with { State = ModRuntimeState.Active };
            RegistryDeltaBuilder builder = new();
            builder.UpsertMod(enabled);
            Result<RegistryDelta> deltaResult = builder.Build(state);
            if (!deltaResult.IsSuccess)
            {
                return Result<Unit>.Failure(deltaResult.Error);
            }

            Result<ModRegistryState> applied = deltaResult.Value.ApplyTo(state);
            if (!applied.IsSuccess)
            {
                return Result<Unit>.Failure(applied.Error);
            }

            CommitState(applied.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> RetireCore(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Mod identifier is empty."));
            }

            ModRegistryState state = _state;
            if (!state.TryFindEntry(modId, out ModRegistryEntry? existing))
            {
                return NotFound(modId);
            }

            if (existing!.State is ModRuntimeState.Retiring or ModRuntimeState.Unloaded)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (existing.State is not (ModRuntimeState.Registered
                or ModRuntimeState.Active
                or ModRuntimeState.Disabled
                or ModRuntimeState.Faulted))
            {
                return InvalidState(modId, existing.State, "retire");
            }

            ModRegistryEntry retiring = existing with { State = ModRuntimeState.Retiring };
            RegistryDeltaBuilder builder = new();
            builder.UpsertMod(retiring);
            Result<RegistryDelta> deltaResult = builder.Build(state);
            if (!deltaResult.IsSuccess)
            {
                return Result<Unit>.Failure(deltaResult.Error);
            }

            Result<ModRegistryState> applied = deltaResult.Value.ApplyTo(state);
            if (!applied.IsSuccess)
            {
                return Result<Unit>.Failure(applied.Error);
            }

            CommitState(applied.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> ApplyDeltaCore(RegistryDelta delta)
        {
            if (delta is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Registry delta is null."));
            }

            Result<ModRegistryState> applied = delta.ApplyTo(_state);
            if (!applied.IsSuccess)
            {
                return Result<Unit>.Failure(applied.Error);
            }

            CommitState(applied.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> ValidateDependencyEntries(
            ModRegistryState state,
            IReadOnlyList<string> dependencyOrder,
            bool isEnable)
        {
            for (int index = 0; index < dependencyOrder.Count; index++)
            {
                string dependencyId = dependencyOrder[index];
                if (!state.TryFindEntry(dependencyId, out ModRegistryEntry? dependency))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Mod dependency is not registered.",
                        FormattableString.Invariant(
                            $"Dependency: '{dependencyId}'; Code: {ModLifecycleDiagnosticCodes.DependencyNotActive}.")));
                }

                bool allowed = isEnable
                    ? dependency!.State == ModRuntimeState.Active
                    : dependency!.State is ModRuntimeState.Active or ModRuntimeState.Registered;
                if (!allowed)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        isEnable
                            ? "Mod dependency must be active to enable the mod."
                            : "Mod dependency must be active or registered to register the mod.",
                        FormattableString.Invariant(
                            $"Dependency: '{dependencyId}'; State: {dependency.State}; Code: {ModLifecycleDiagnosticCodes.DependencyNotActive}.")));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private void CommitState(ModRegistryState newState)
        {
            _state = newState;
            _epochStates[newState.DefinitionEpoch] = newState;
        }

        private static Result<Unit> NotFound(string modId)
            => Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Mod is not registered.",
                FormattableString.Invariant(
                    $"ModId: '{modId}'; Code: {ModLifecycleDiagnosticCodes.ModNotFound}.")));

        private static Result<Unit> InvalidState(string modId, ModRuntimeState state, string operation)
            => Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Mod runtime state transition is not allowed.",
                FormattableString.Invariant(
                    $"ModId: '{modId}'; Operation: '{operation}'; State: {state}; Code: {ModLifecycleDiagnosticCodes.InvalidModState}.")));
    }
}
