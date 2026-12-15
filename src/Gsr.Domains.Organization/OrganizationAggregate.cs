using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;

namespace Gsr.Domains.Organization.Contracts;

/// <summary>
/// Thread-safe authoritative aggregate for one organization (API-DOMAIN-007). It owns identity, governance
/// policy, lifecycle state, version, schema-versioned private state payload and bookkeeping for owned modifiers and
/// dissolve progress. Membership edges are deliberately not stored here: the injected <see cref="IRelationService"/>
/// is the single authority for membership relationships and both adjacency directions.
/// </summary>
public sealed class OrganizationAggregate
{
    private readonly object _sync = new();
    private readonly ObjectRef _organization;
    private OrganizationPolicy _policy;
    private OrganizationState _state;
    private long _version;
    private ReadOnlyMemory<byte> _statePayload;
    private OrganizationState? _plannedTerminalState;
    private bool _scopeCleaned;
    private IReadOnlyList<ModifierRecord> _ownedModifiers;
    private OrganizationDiagnostic? _diagnostic;

    private OrganizationAggregate(
        ObjectRef organization,
        OrganizationPolicy policy,
        OrganizationState state,
        long version,
        ReadOnlyMemory<byte> statePayload,
        OrganizationState? plannedTerminalState,
        bool scopeCleaned,
        IReadOnlyList<ModifierRecord> ownedModifiers,
        OrganizationDiagnostic? diagnostic)
    {
        _organization = organization;
        _policy = policy;
        _state = state;
        _version = version;
        _statePayload = CopyPayload(statePayload);
        _plannedTerminalState = plannedTerminalState;
        _scopeCleaned = scopeCleaned;
        _ownedModifiers = CopyModifiers(ownedModifiers, organization);
        _diagnostic = diagnostic;
    }

    /// <summary>Stable organization identity.</summary>
    public ObjectRef Organization => _organization;

    /// <summary>Current immutable governance policy.</summary>
    public OrganizationPolicy Policy
    {
        get
        {
            lock (_sync)
            {
                return _policy;
            }
        }
    }

    /// <summary>Current lifecycle state.</summary>
    public OrganizationState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    /// <summary>Current optimistic-concurrency version, starting at one on creation.</summary>
    public long Version
    {
        get
        {
            lock (_sync)
            {
                return _version;
            }
        }
    }

    /// <summary>State schema identifier from the current policy.</summary>
    public SchemaId StateSchema
    {
        get
        {
            lock (_sync)
            {
                return _policy.StateSchema;
            }
        }
    }

    /// <summary>State schema version from the current policy.</summary>
    public int StateSchemaVersion
    {
        get
        {
            lock (_sync)
            {
                return _policy.StateSchemaVersion;
            }
        }
    }

    /// <summary>Defensive copy of the schema-versioned opaque organization state payload.</summary>
    public ReadOnlyMemory<byte> StatePayload
    {
        get
        {
            lock (_sync)
            {
                return CopyPayload(_statePayload);
            }
        }
    }

    /// <summary>Planned terminal state once dissolution begins; null while active or terminal.</summary>
    public OrganizationState? PlannedTerminalState
    {
        get
        {
            lock (_sync)
            {
                return _plannedTerminalState;
            }
        }
    }

    /// <summary>True once rule scope cleanup completed during dissolution.</summary>
    public bool ScopeCleaned
    {
        get
        {
            lock (_sync)
            {
                return _scopeCleaned;
            }
        }
    }

    /// <summary>Diagnostic from the most recent failed cleanup/compensation, if any.</summary>
    public OrganizationDiagnostic? Diagnostic
    {
        get
        {
            lock (_sync)
            {
                return _diagnostic;
            }
        }
    }

    /// <summary>Returns a defensive snapshot view matching API-DOMAIN-007.</summary>
    public OrganizationSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return new OrganizationSnapshot(
                _organization,
                _policy.Definition,
                _state,
                _version,
                _policy.StateSchemaVersion,
                CopyPayload(_statePayload));
        }
    }

    /// <summary>Returns defensive copies of all modifiers owned by this organization in canonical ModifierId order.</summary>
    public IReadOnlyList<ModifierRecord> GetOwnedModifiers()
    {
        lock (_sync)
        {
            return CopyModifiers(_ownedModifiers, _organization);
        }
    }

    internal OrganizationAggregateState CaptureState()
    {
        lock (_sync)
        {
            return new OrganizationAggregateState(
                _organization,
                _policy,
                _state,
                _version,
                _statePayload,
                _plannedTerminalState,
                _scopeCleaned,
                CopyModifiers(_ownedModifiers, _organization),
                _diagnostic);
        }
    }

    internal static Result<OrganizationAggregate> CreateNew(
        ObjectRef organization,
        OrganizationPolicy policy,
        IReadOnlyList<ModifierRecord> ownedModifiers)
    {
        if (!OrganizationContractValidation.IsValidObjectRef(organization))
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidOrganizationReference,
                "Organization reference is incomplete or invalid."));
        }

        Result<Unit> policyValidation = OrganizationContractValidation.ValidatePolicySyntax(policy);
        if (!policyValidation.IsSuccess)
        {
            return Result<OrganizationAggregate>.Failure(policyValidation.Error);
        }

        Result<IReadOnlyList<ModifierRecord>> modifierValidation =
            ValidateOwnedModifierList(ownedModifiers, organization);
        if (!modifierValidation.IsSuccess)
        {
            return Result<OrganizationAggregate>.Failure(modifierValidation.Error);
        }

        return Result<OrganizationAggregate>.Success(new OrganizationAggregate(
            organization,
            policy,
            OrganizationState.Active,
            1,
            ReadOnlyMemory<byte>.Empty,
            null,
            false,
            modifierValidation.Value,
            null));
    }

    internal void ApplyPolicy(
        OrganizationPolicy newPolicy,
        long newVersion,
        IReadOnlyList<ModifierRecord> newOwnedModifiers)
    {
        Result<Unit> policyValidation = OrganizationContractValidation.ValidatePolicySyntax(newPolicy);
        if (!policyValidation.IsSuccess)
        {
            throw new InvalidOperationException(
                $"CoreInvariantViolation: invalid policy applied to aggregate: {policyValidation.Error.Message}");
        }

        Result<IReadOnlyList<ModifierRecord>> modifierValidation =
            ValidateOwnedModifierList(newOwnedModifiers, _organization);
        if (!modifierValidation.IsSuccess)
        {
            throw new InvalidOperationException(
                "CoreInvariantViolation: invalid owned modifier list applied to aggregate.");
        }

        lock (_sync)
        {
            if (_state != OrganizationState.Active)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: policy can only be changed while organization is Active.");
            }

            if (newVersion != _version + 1)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: policy change must advance organization version by one.");
            }

            _policy = newPolicy;
            _version = newVersion;
            _ownedModifiers = modifierValidation.Value;
            _diagnostic = null;
        }
    }

    internal void ApplyMembershipVersion(long newVersion)
    {
        lock (_sync)
        {
            if (_state != OrganizationState.Active)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: membership change requires Active organization state.");
            }

            if (newVersion != _version + 1)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: membership change must advance organization version by one.");
            }

            _version = newVersion;
        }
    }

    internal void BeginClosing(OrganizationState plannedTerminalState, long newVersion)
    {
        if (plannedTerminalState is not (OrganizationState.Dissolved or OrganizationState.Archived))
        {
            throw new InvalidOperationException(
                "CoreInvariantViolation: planned terminal state must be Dissolved or Archived.");
        }

        lock (_sync)
        {
            if (_state != OrganizationState.Active)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: begin closing requires Active organization state.");
            }

            if (newVersion != _version + 1)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: entering Closing must advance organization version by one.");
            }

            _state = OrganizationState.Closing;
            _version = newVersion;
            _plannedTerminalState = plannedTerminalState;
            _scopeCleaned = false;
            _diagnostic = null;
        }
    }

    internal void CompleteDissolve(OrganizationState terminalState, long newVersion)
    {
        if (terminalState is not (OrganizationState.Dissolved or OrganizationState.Archived))
        {
            throw new InvalidOperationException(
                "CoreInvariantViolation: terminal state must be Dissolved or Archived.");
        }

        lock (_sync)
        {
            if (_state != OrganizationState.Closing)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: complete dissolve requires Closing organization state.");
            }

            if (_plannedTerminalState != terminalState)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: terminal state does not match planned terminal state.");
            }

            if (newVersion != _version + 1)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: completing dissolve must advance organization version by one.");
            }

            if (!_scopeCleaned || _ownedModifiers.Count != 0)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: dissolve cleanup must complete before terminal transition.");
            }

            _state = terminalState;
            _version = newVersion;
            _diagnostic = null;
        }
    }

    internal void SetOwnedModifiers(IReadOnlyList<ModifierRecord> ownedModifiers)
    {
        Result<IReadOnlyList<ModifierRecord>> validation =
            ValidateOwnedModifierList(ownedModifiers, _organization);
        if (!validation.IsSuccess)
        {
            throw new InvalidOperationException(
                "CoreInvariantViolation: invalid owned modifier list applied to aggregate.");
        }

        lock (_sync)
        {
            _ownedModifiers = validation.Value;
        }
    }

    internal void MarkScopeCleaned(bool scopeCleaned)
    {
        lock (_sync)
        {
            _scopeCleaned = scopeCleaned;
        }
    }

    internal void SetDiagnostic(OrganizationDiagnostic? diagnostic)
    {
        lock (_sync)
        {
            _diagnostic = diagnostic;
        }
    }

    internal static Result<OrganizationAggregate> Restore(
        OrganizationAggregateState state,
        WorldId expectedWorld)
    {
        if (state is null)
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidSnapshot,
                "Organization aggregate state is null."));
        }

        if (!OrganizationContractValidation.IsValidObjectRef(state.Organization))
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Restored organization reference is incomplete or invalid."));
        }

        if (state.Organization.World != expectedWorld)
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.SnapshotWorldMismatch,
                "Restored organization belongs to a different world."));
        }

        Result<Unit> policyValidation = OrganizationContractValidation.ValidatePolicySyntax(state.Policy);
        if (!policyValidation.IsSuccess)
        {
            return Result<OrganizationAggregate>.Failure(policyValidation.Error);
        }

        if (state.StateSchema != state.Policy.StateSchema ||
            state.StateSchemaVersion != state.Policy.StateSchemaVersion)
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Restored state schema/version does not match the organization policy."));
        }

        if (!OrganizationContractValidation.IsDefinedState(state.State))
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidState,
                $"Restored organization state {(byte)state.State} is not defined."));
        }

        if (state.Version < 1)
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                $"Restored organization version {state.Version} must be positive."));
        }

        Result<Unit> stateProgressValidation = ValidateStateProgress(state);
        if (!stateProgressValidation.IsSuccess)
        {
            return Result<OrganizationAggregate>.Failure(stateProgressValidation.Error);
        }

        Result<IReadOnlyList<ModifierRecord>> modifierValidation =
            ValidateOwnedModifierList(state.OwnedModifiers, state.Organization);
        if (!modifierValidation.IsSuccess)
        {
            return Result<OrganizationAggregate>.Failure(modifierValidation.Error);
        }

        if (state.State is OrganizationState.Dissolved or OrganizationState.Archived &&
            modifierValidation.Value.Count != 0)
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Terminal organization cannot own modifiers."));
        }

        if (state.State == OrganizationState.Active && state.ScopeCleaned)
        {
            return Result<OrganizationAggregate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Active organization cannot be marked scope-cleaned."));
        }

        if (state.Diagnostic is { } diagnostic)
        {
            Result<Unit> diagnosticValidation = ValidateDiagnostic(diagnostic, state.Organization);
            if (!diagnosticValidation.IsSuccess)
            {
                return Result<OrganizationAggregate>.Failure(diagnosticValidation.Error);
            }
        }

        return Result<OrganizationAggregate>.Success(new OrganizationAggregate(
            state.Organization,
            state.Policy,
            state.State,
            state.Version,
            state.StatePayload,
            state.PlannedTerminalState,
            state.ScopeCleaned,
            modifierValidation.Value,
            state.Diagnostic));
    }

    internal static Result<Unit> ValidateDiagnostic(OrganizationDiagnostic? diagnostic, ObjectRef organization)
    {
        if (diagnostic is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Diagnostic is null."));
        }

        if (!OrganizationContractValidation.IsSameRef(diagnostic.Organization, organization))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Diagnostic organization reference does not match its organization."));
        }

        if (!OrganizationContractValidation.IsValidMetadataText(diagnostic.Operation))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Diagnostic operation is empty or invalid."));
        }

        if (string.IsNullOrWhiteSpace(diagnostic.Reason))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Diagnostic reason is empty."));
        }

        if (!OrganizationContractValidation.IsDefinedState(diagnostic.State))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Diagnostic state is not defined."));
        }

        if (diagnostic.Version < 1)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                "Diagnostic version must be positive."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateStateProgress(OrganizationAggregateState state)
    {
        switch (state.State)
        {
            case OrganizationState.Active:
                if (state.PlannedTerminalState.HasValue)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Active organization must not have a planned terminal state."));
                }

                return Result<Unit>.Success(Unit.Value);
            case OrganizationState.Closing:
                if (state.PlannedTerminalState is not (OrganizationState.Dissolved or OrganizationState.Archived))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Closing organization must have a Dissolved or Archived planned terminal state."));
                }

                return Result<Unit>.Success(Unit.Value);
            case OrganizationState.Dissolved:
            case OrganizationState.Archived:
                if (state.PlannedTerminalState != state.State)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Terminal organization planned terminal state must match its state."));
                }

                if (!state.ScopeCleaned)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Terminal organization must have completed rule scope cleanup."));
                }

                return Result<Unit>.Success(Unit.Value);
            default:
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidState,
                    "Organization state is not defined."));
        }
    }

    internal static Result<IReadOnlyList<ModifierRecord>> ValidateOwnedModifierList(
        IReadOnlyList<ModifierRecord>? modifiers,
        ObjectRef organization)
    {
        if (modifiers is null)
        {
            return Result<IReadOnlyList<ModifierRecord>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier list is null."));
        }

        ModifierRecord[] copy = new ModifierRecord[modifiers.Count];
        for (int index = 0; index < modifiers.Count; index++)
        {
            ModifierRecord? modifier = modifiers[index];
            Result<Unit> validation = OrganizationContractValidation.ValidateMemberModifier(modifier, organization);
            if (!validation.IsSuccess)
            {
                return Result<IReadOnlyList<ModifierRecord>>.Failure(validation.Error);
            }

            copy[index] = modifier!;
        }

        Array.Sort(copy, static (left, right) => left.Id.Value.CompareTo(right.Id.Value));
        for (int index = 1; index < copy.Length; index++)
        {
            if (copy[index - 1].Id.Value.CompareTo(copy[index].Id.Value) == 0)
            {
                return Result<IReadOnlyList<ModifierRecord>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidModifierContribution,
                    "Owned modifier identifier is duplicated."));
            }
        }

        return Result<IReadOnlyList<ModifierRecord>>.Success(Array.AsReadOnly(copy));
    }

    internal static IReadOnlyList<ModifierRecord> CopyModifiers(
        IReadOnlyList<ModifierRecord> modifiers,
        ObjectRef organization)
    {
        if (modifiers.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<ModifierRecord>());
        }

        ModifierRecord[] copy = new ModifierRecord[modifiers.Count];
        for (int index = 0; index < modifiers.Count; index++)
        {
            ModifierRecord modifier = modifiers[index];
            copy[index] = new ModifierRecord(
                modifier.Id,
                modifier.Target,
                modifier.Operation,
                modifier.Amount,
                modifier.StackingGroupId,
                modifier.Priority,
                modifier.Source,
                modifier.SourceDefinition,
                modifier.CreatedAt,
                modifier.ExpiresAt,
                modifier.IsActive,
                modifier.Version);
        }

        Array.Sort(copy, static (left, right) => left.Id.Value.CompareTo(right.Id.Value));
        _ = organization;
        return Array.AsReadOnly(copy);
    }

    private static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
    {
        return payload.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(payload.ToArray());
    }
}

/// <summary>Internal atomic snapshot of all aggregate fields used by restore and export.</summary>
internal sealed record OrganizationAggregateState(
    ObjectRef Organization,
    OrganizationPolicy Policy,
    OrganizationState State,
    long Version,
    SchemaId StateSchema,
    int StateSchemaVersion,
    ReadOnlyMemory<byte> StatePayload,
    OrganizationState? PlannedTerminalState,
    bool ScopeCleaned,
    IReadOnlyList<ModifierRecord> OwnedModifiers,
    OrganizationDiagnostic? Diagnostic)
{
    public OrganizationAggregateState(
        ObjectRef organization,
        OrganizationPolicy policy,
        OrganizationState state,
        long version,
        ReadOnlyMemory<byte> statePayload,
        OrganizationState? plannedTerminalState,
        bool scopeCleaned,
        IReadOnlyList<ModifierRecord> ownedModifiers,
        OrganizationDiagnostic? diagnostic)
        : this(
            organization,
            policy,
            state,
            version,
            policy.StateSchema,
            policy.StateSchemaVersion,
            statePayload,
            plannedTerminalState,
            scopeCleaned,
            ownedModifiers,
            diagnostic)
    {
    }
}
