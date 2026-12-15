using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;

namespace Gsr.Domains.Organization.Runtime;

/// <summary>
/// Thread-safe single-logical-committer organization handler implementing API-DOMAIN-007 and the additional typed
/// membership commands. It validates command metadata, context authorization, world consistency, policy
/// definitions, membership relation descriptors, optimistic versions and idempotency before touching relations,
/// modifiers, rule scope indexes or aggregate state. Membership edges are added/removed exclusively through the
/// injected <see cref="IRelationService"/>; no membership adjacency table is kept in this domain. Committed events
/// are buffered only after the corresponding relation transaction and aggregate version commit succeed.
/// <para>
/// Policy resolution: API-DOMAIN-007 commands carry only a pinned <see cref="DefinitionRef"/>. The handler
/// resolves the complete <see cref="OrganizationPolicy"/> through its internal <see cref="OrganizationPolicyRegistry"/>
/// (seeded from <see cref="OrganizationHandlerOptions.Policies"/> or <see cref="RegisterPolicy"/>) and/or an optional
/// external <see cref="IOrganizationPolicyProvider"/>.
/// </para>
/// <para>
/// Dissolve semantics: Active enters Closing with one version increment, rejects new membership/policy commands,
/// then cleans membership edges (EdgeId ordinal), owned modifiers (ModifierId ordinal) and rule scope through the
/// typed port, finally advancing to Dissolved (or Archived according to reference/lifecycle policy). Failures after
/// Closing retain Closing state, cleanup progress and a typed diagnostic, and are retryable; failures before
/// Closing leave state unchanged. Relation-backed removals commit individually and emit their committed events.
/// </para>
/// </summary>
public sealed class OrganizationCommandHandler :
    IOrganizationService,
    IOrganizationMembershipService,
    IOrganizationEventSource,
    ICommandHandler<CreateOrganizationCommand>,
    ICommandHandler<SetOrganizationPolicyCommand>,
    ICommandHandler<DissolveOrganizationCommand>,
    ICommandHandler<JoinOrganizationMemberCommand>,
    ICommandHandler<RemoveOrganizationMemberCommand>
{
    private const string EventIdDerivationNamespace = "gsr.organization.event";
    private const string ModifierIdDerivationNamespace = "gsr.organization.modifier";
    private const string EdgeIdDerivationNamespace = "gsr.organization.membership-edge";
    private const string ModifierIdDomainLabel = "GSR-ORG-MODIFIER-ID";
    private const string EdgeIdDomainLabel = "GSR-ORG-MEMBERSHIP-EDGE";
    private const string RelationKeyDomainLabel = "GSR-ORG-MEMBERSHIP-KEY";
    private const string RelationKeyPrefix = "gsr.organization.rel.";
    private const int CanonicalEncodingVersion = 1;

    private readonly object _sync = new();
    private readonly IRelationService _relations;
    private readonly RelationTypeRegistry _relationTypes;
    private readonly IModifierStore? _modifierStore;
    private readonly IReadOnlyList<OrganizationModifierContribution> _contributions;
    private readonly IOrganizationRuleScopePort? _ruleScopePort;
    private readonly IOrganizationReferenceChecker? _referenceChecker;
    private readonly IDefinitionProvider? _definitionProvider;
    private readonly IOrganizationTimeProvider? _timeProvider;
    private readonly OrganizationReferenceRemovalPolicy _referencePolicy;
    private readonly OrganizationState _terminalState;
    private readonly OrganizationPolicyRegistry _internalPolicies = new();
    private readonly IOrganizationPolicyProvider? _externalPolicyProvider;
    private readonly Dictionary<ObjectRef, OrganizationAggregate> _organizations = new();
    private readonly Dictionary<CommandId, OrganizationIdempotencyRecord> _byCommandId = new();
    private readonly Dictionary<IdempotencyKey, OrganizationIdempotencyRecord> _byKey = new();
    private readonly List<EventEnvelope> _pendingEvents = new();
    private uint _nextEventSequence;
    private OrganizationDiagnostic? _lastDiagnostic;

    /// <summary>Creates an organization handler with explicit dependencies and options.</summary>
    public OrganizationCommandHandler(IRelationService relations, OrganizationHandlerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(relations);
        OrganizationHandlerOptions resolved = options ?? new OrganizationHandlerOptions();
        RelationTypeRegistry? relationTypes = resolved.RelationTypes ?? (relations as RelationService)?.Registry;
        if (relationTypes is null)
        {
            throw new ArgumentException(
                "A RelationTypeRegistry must be provided via OrganizationHandlerOptions.RelationTypes or a concrete RelationService.",
                nameof(options));
        }

        if (!OrganizationContractValidation.IsDefinedReferencePolicy(resolved.ReferencePolicy))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Organization reference removal policy is not defined.");
        }

        if (resolved.TerminalState is not (OrganizationState.Dissolved or OrganizationState.Archived))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Organization terminal state must be Dissolved or Archived.");
        }

        if (resolved.ReferencePolicy != OrganizationReferenceRemovalPolicy.Allow &&
            resolved.ReferenceChecker is null)
        {
            throw new ArgumentException(
                "OrganizationReferenceChecker is required when ReferencePolicy is not Allow.",
                nameof(options));
        }

        IReadOnlyList<OrganizationModifierContribution> contributions = CopyContributions(resolved.ModifierContributions);
        if (contributions.Count > 0 && resolved.ModifierStore is null)
        {
            throw new ArgumentException(
                "ModifierStore is required when modifier contributions are configured.",
                nameof(options));
        }

        if (resolved.Policies is null)
        {
            throw new ArgumentException("Organization policy list is null.", nameof(options));
        }

        foreach (OrganizationPolicy? policy in resolved.Policies)
        {
            Result<Unit> policyResult = _internalPolicies.Register(policy);
            if (!policyResult.IsSuccess)
            {
                throw new ArgumentException(
                    $"Organization policy configuration is invalid: {policyResult.Error.Message}",
                    nameof(options));
            }
        }

        _relations = relations;
        _relationTypes = relationTypes;
        _modifierStore = resolved.ModifierStore;
        _contributions = contributions;
        _ruleScopePort = resolved.RuleScopePort;
        _referenceChecker = resolved.ReferenceChecker;
        _definitionProvider = resolved.DefinitionProvider;
        _timeProvider = resolved.TimeProvider;
        _referencePolicy = resolved.ReferencePolicy;
        _terminalState = resolved.TerminalState;
        _externalPolicyProvider = resolved.PolicyProvider;
    }

    /// <summary>Last diagnostic recorded by this handler (most recent cleanup/compensation failure).</summary>
    public OrganizationDiagnostic? LastDiagnostic
    {
        get
        {
            lock (_sync)
            {
                return _lastDiagnostic;
            }
        }
    }

    internal IRelationService Relations => _relations;

    internal RelationTypeRegistry RelationTypes => _relationTypes;

    internal IModifierStore? ModifierStore => _modifierStore;

    internal IOrganizationRuleScopePort? RuleScopePort => _ruleScopePort;

    /// <summary>Registers an organization policy definition at a safe point; identical re-registration is idempotent.</summary>
    public Result<Unit> RegisterPolicy(OrganizationPolicy? policy)
    {
        lock (_sync)
        {
            return _internalPolicies.Register(policy);
        }
    }

    /// <inheritdoc />
    public Result<OrganizationSnapshot> Get(ObjectRef organization)
    {
        Result<Unit> referenceValidation = OrganizationContractValidation.ValidateObjectRefArgument(
            organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!referenceValidation.IsSuccess)
        {
            return Result<OrganizationSnapshot>.Failure(referenceValidation.Error);
        }

        lock (_sync)
        {
            if (!_organizations.TryGetValue(organization, out OrganizationAggregate? aggregate))
            {
                return Result<OrganizationSnapshot>.Failure(NotFound(organization));
            }

            return Result<OrganizationSnapshot>.Success(aggregate.GetSnapshot());
        }
    }

    /// <summary>Returns the complete current policy of an existing organization.</summary>
    public Result<OrganizationPolicy> GetPolicy(ObjectRef organization)
    {
        Result<Unit> referenceValidation = OrganizationContractValidation.ValidateObjectRefArgument(
            organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!referenceValidation.IsSuccess)
        {
            return Result<OrganizationPolicy>.Failure(referenceValidation.Error);
        }

        lock (_sync)
        {
            if (!_organizations.TryGetValue(organization, out OrganizationAggregate? aggregate))
            {
                return Result<OrganizationPolicy>.Failure(NotFound(organization));
            }

            return Result<OrganizationPolicy>.Success(aggregate.Policy);
        }
    }

    /// <summary>Returns the diagnostic recorded for one organization, or a successful null result when none exists.</summary>
    public Result<OrganizationDiagnostic?> GetDiagnostic(ObjectRef organization)
    {
        Result<Unit> referenceValidation = OrganizationContractValidation.ValidateObjectRefArgument(
            organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!referenceValidation.IsSuccess)
        {
            return Result<OrganizationDiagnostic?>.Failure(referenceValidation.Error);
        }

        lock (_sync)
        {
            if (!_organizations.TryGetValue(organization, out OrganizationAggregate? aggregate))
            {
                return Result<OrganizationDiagnostic?>.Failure(NotFound(organization));
            }

            return Result<OrganizationDiagnostic?>.Success(aggregate.Diagnostic);
        }
    }

    /// <inheritdoc />
    public Result<Unit> Create(in CreateOrganizationCommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(InvalidCommandError("CreateOrganizationCommand is null."));
        }

        return ToResult(ExecuteCreate(in command, null));
    }

    /// <inheritdoc />
    public Result<Unit> SetPolicy(in SetOrganizationPolicyCommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(InvalidCommandError("SetOrganizationPolicyCommand is null."));
        }

        return ToResult(ExecuteSetPolicy(in command, null));
    }

    /// <inheritdoc />
    public Result<Unit> Dissolve(in DissolveOrganizationCommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(InvalidCommandError("DissolveOrganizationCommand is null."));
        }

        return ToResult(ExecuteDissolve(in command, null));
    }

    /// <inheritdoc />
    public Result<Unit> JoinMember(in JoinOrganizationMemberCommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(InvalidCommandError("JoinOrganizationMemberCommand is null."));
        }

        return ToResult(ExecuteJoinMember(in command, null));
    }

    /// <inheritdoc />
    public Result<Unit> RemoveMember(in RemoveOrganizationMemberCommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(InvalidCommandError("RemoveOrganizationMemberCommand is null."));
        }

        return ToResult(ExecuteRemoveMember(in command, null));
    }

    /// <inheritdoc />
    public CommandResult Handle(in CreateOrganizationCommand command, in CommandContext context)
    {
        if (command is null)
        {
            return RejectedResult(default, InvalidCommandError("CreateOrganizationCommand is null."));
        }

        if (context is null)
        {
            return RejectedResult(command.Id, InvalidCommandError("CommandContext is null."));
        }

        return ToCommandResult(command.Id, ExecuteCreate(in command, context));
    }

    /// <inheritdoc />
    public CommandResult Handle(in SetOrganizationPolicyCommand command, in CommandContext context)
    {
        if (command is null)
        {
            return RejectedResult(default, InvalidCommandError("SetOrganizationPolicyCommand is null."));
        }

        if (context is null)
        {
            return RejectedResult(command.Id, InvalidCommandError("CommandContext is null."));
        }

        return ToCommandResult(command.Id, ExecuteSetPolicy(in command, context));
    }

    /// <inheritdoc />
    public CommandResult Handle(in DissolveOrganizationCommand command, in CommandContext context)
    {
        if (command is null)
        {
            return RejectedResult(default, InvalidCommandError("DissolveOrganizationCommand is null."));
        }

        if (context is null)
        {
            return RejectedResult(command.Id, InvalidCommandError("CommandContext is null."));
        }

        return ToCommandResult(command.Id, ExecuteDissolve(in command, context));
    }

    /// <inheritdoc />
    public CommandResult Handle(in JoinOrganizationMemberCommand command, in CommandContext context)
    {
        if (command is null)
        {
            return RejectedResult(default, InvalidCommandError("JoinOrganizationMemberCommand is null."));
        }

        if (context is null)
        {
            return RejectedResult(command.Id, InvalidCommandError("CommandContext is null."));
        }

        return ToCommandResult(command.Id, ExecuteJoinMember(in command, context));
    }

    /// <inheritdoc />
    public CommandResult Handle(in RemoveOrganizationMemberCommand command, in CommandContext context)
    {
        if (command is null)
        {
            return RejectedResult(default, InvalidCommandError("RemoveOrganizationMemberCommand is null."));
        }

        if (context is null)
        {
            return RejectedResult(command.Id, InvalidCommandError("CommandContext is null."));
        }

        return ToCommandResult(command.Id, ExecuteRemoveMember(in command, context));
    }

    /// <inheritdoc />
    public OrganizationCommittedEvents DrainCommittedEvents()
    {
        lock (_sync)
        {
            List<OrganizationMemberAdded> added = new();
            List<OrganizationMemberRemoved> removed = new();
            foreach (EventEnvelope envelope in _pendingEvents)
            {
                if (envelope.Type == new EventTypeId(OrganizationEventSchemas.MemberAddedTypeIdValue))
                {
                    Result<OrganizationMemberAdded> decoded =
                        OrganizationEventPayloadCodec.DecodeMemberAdded(envelope.Payload);
                    if (!decoded.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"CoreInvariantViolation: pending member-added event payload is invalid: {decoded.Error.Message}");
                    }

                    added.Add(decoded.Value);
                }
                else if (envelope.Type == new EventTypeId(OrganizationEventSchemas.MemberRemovedTypeIdValue))
                {
                    Result<OrganizationMemberRemoved> decoded =
                        OrganizationEventPayloadCodec.DecodeMemberRemoved(envelope.Payload);
                    if (!decoded.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"CoreInvariantViolation: pending member-removed event payload is invalid: {decoded.Error.Message}");
                    }

                    removed.Add(decoded.Value);
                }
            }

            IReadOnlyList<EventEnvelope> envelopes = CopyEvents(_pendingEvents);
            _pendingEvents.Clear();
            return new OrganizationCommittedEvents(
                Array.AsReadOnly(added.ToArray()),
                Array.AsReadOnly(removed.ToArray()),
                envelopes);
        }
    }

    internal Result<OrganizationStoreSnapshot> ExportSnapshot(WorldId expectedWorld)
    {
        if (expectedWorld.IsEmpty)
        {
            return Result<OrganizationStoreSnapshot>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.EmptyWorld,
                "Snapshot world identifier is empty."));
        }

        lock (_sync)
        {
            foreach (ObjectRef organization in _organizations.Keys)
            {
                if (organization.World != expectedWorld)
                {
                    return Result<OrganizationStoreSnapshot>.Failure(new GsrError(
                        ErrorCode.WrongWorld,
                        OrganizationErrorReasons.SnapshotWorldMismatch,
                        "Organization handler contains state from a different world."));
                }
            }

            return Result<OrganizationStoreSnapshot>.Success(BuildStoreSnapshotLocked(expectedWorld));
        }
    }

    internal Result<Unit> RestoreSnapshot(OrganizationStoreSnapshot? snapshot, WorldId expectedWorld)
    {
        Result<Unit> snapshotValidation = OrganizationStoreSnapshotValidator.Validate(snapshot, expectedWorld);
        if (!snapshotValidation.IsSuccess)
        {
            return snapshotValidation;
        }

        OrganizationStoreSnapshot valid = snapshot!;
        lock (_sync)
        {
            Dictionary<ObjectRef, OrganizationAggregate> organizations = new();
            List<OrganizationAggregateState> states = new();
            foreach (OrganizationRecordSnapshot record in valid.Organizations)
            {
                OrganizationAggregateState state = new(
                    record.Organization,
                    record.Policy,
                    record.State,
                    record.Version,
                    record.StateSchema,
                    record.StateSchemaVersion,
                    record.StatePayload,
                    record.PlannedTerminalState,
                    record.ScopeCleaned,
                    record.OwnedModifiers,
                    record.Diagnostic);
                Result<Unit> policyValidation = ValidatePolicyForOperation(
                    state.Organization,
                    state.Policy,
                    validateDefinitionProvider: _definitionProvider is not null);
                if (!policyValidation.IsSuccess)
                {
                    return policyValidation;
                }

                Result<OrganizationAggregate> aggregateResult = OrganizationAggregate.Restore(state, expectedWorld);
                if (!aggregateResult.IsSuccess)
                {
                    return Result<Unit>.Failure(aggregateResult.Error);
                }

                if (!organizations.TryAdd(record.Organization, aggregateResult.Value))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        OrganizationErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate organization identities."));
                }

                states.Add(state);
            }

            Result<Unit> modifierRestore = RestoreOwnedModifiersLocked(states);
            if (!modifierRestore.IsSuccess)
            {
                return modifierRestore;
            }

            Dictionary<CommandId, OrganizationIdempotencyRecord> byCommandId = new();
            Dictionary<IdempotencyKey, OrganizationIdempotencyRecord> byKey = new();
            foreach (OrganizationIdempotencyRecord record in valid.IdempotencyRecords)
            {
                if (!byCommandId.TryAdd(record.CommandId, record) || !byKey.TryAdd(record.IdempotencyKey, record))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        OrganizationErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate idempotency identities."));
                }
            }

            List<EventEnvelope> pendingEvents = new();
            foreach (EventEnvelope envelope in valid.PendingEvents)
            {
                pendingEvents.Add(CopyEnvelope(envelope));
            }

            _organizations.Clear();
            foreach (KeyValuePair<ObjectRef, OrganizationAggregate> entry in organizations)
            {
                _organizations.Add(entry.Key, entry.Value);
            }

            _byCommandId.Clear();
            foreach (KeyValuePair<CommandId, OrganizationIdempotencyRecord> entry in byCommandId)
            {
                _byCommandId.Add(entry.Key, entry.Value);
            }

            _byKey.Clear();
            foreach (KeyValuePair<IdempotencyKey, OrganizationIdempotencyRecord> entry in byKey)
            {
                _byKey.Add(entry.Key, entry.Value);
            }

            _pendingEvents.Clear();
            _pendingEvents.AddRange(pendingEvents);
            _nextEventSequence = valid.NextEventSequence;
            _lastDiagnostic = null;
            foreach (OrganizationAggregateState state in states)
            {
                if (state.Diagnostic is { } diagnostic)
                {
                    _lastDiagnostic = diagnostic;
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal Result<Unit> ValidateRestoredReferences(IRestoreIdentityDirectory identities)
    {
        if (identities is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.MissingRestoreIdentity,
                "Restore identity directory is null."));
        }

        lock (_sync)
        {
            foreach (OrganizationAggregate aggregate in OrderedAggregatesLocked())
            {
                OrganizationAggregateState state = aggregate.CaptureState();
                if (!identities.Contains(state.Organization))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        OrganizationErrorReasons.MissingRestoreIdentity,
                        $"Organization '{FormatRef(state.Organization)}' is missing from the restore identity directory."));
                }

                Result<Unit> relationValidation = ValidateRelationConsistencyLocked(state);
                if (!relationValidation.IsSuccess)
                {
                    return relationValidation;
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal Result<Unit> ValidateRestoredState(WorldId expectedWorld)
    {
        if (expectedWorld.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.EmptyWorld,
                "Restore validation world identifier is empty."));
        }

        lock (_sync)
        {
            OrganizationStoreSnapshot snapshot = BuildStoreSnapshotLocked(expectedWorld);
            Result<Unit> snapshotValidation = OrganizationStoreSnapshotValidator.Validate(snapshot, expectedWorld);
            if (!snapshotValidation.IsSuccess)
            {
                return snapshotValidation;
            }

            foreach (OrganizationAggregate aggregate in OrderedAggregatesLocked())
            {
                OrganizationAggregateState state = aggregate.CaptureState();
                Result<Unit> relationValidation = ValidateRelationConsistencyLocked(state);
                if (!relationValidation.IsSuccess)
                {
                    return relationValidation;
                }

                Result<Unit> modifierValidation = ValidateModifierConsistencyLocked(state);
                if (!modifierValidation.IsSuccess)
                {
                    return modifierValidation;
                }
            }

            if (_relations is RelationService relationService)
            {
                Result<Unit> indexConsistency = relationService.ValidateIndexConsistency();
                if (!indexConsistency.IsSuccess)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreRelationInconsistent,
                        indexConsistency.Error.Detail ?? indexConsistency.Error.Message));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    private OperationOutcome ExecuteCreate(in CreateOrganizationCommand command, CommandContext? context)
    {
        if (command is null)
        {
            return FailureOutcome(InvalidCommandError("CreateOrganizationCommand is null."));
        }

        Result<Unit> metadata = OrganizationContractValidation.ValidateCommandMetadata(
            command.Id,
            command.Schema,
            command.SchemaVersion,
            OrganizationCommandSchemas.CreateOrganization,
            command.IdempotencyKey,
            command.Causality);
        if (!metadata.IsSuccess)
        {
            return FailureOutcome(metadata.Error);
        }

        Result<Unit> contextValidation = ValidateOptionalContext(context);
        if (!contextValidation.IsSuccess)
        {
            return FailureOutcome(contextValidation.Error);
        }

        Result<Unit> organizationRef = OrganizationContractValidation.ValidateObjectRefArgument(
            command.Organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!organizationRef.IsSuccess)
        {
            return FailureOutcome(organizationRef.Error);
        }

        Result<Unit> founderRef = OrganizationContractValidation.ValidateObjectRefArgument(
            command.Founder,
            "Founder reference",
            OrganizationErrorReasons.InvalidFounderReference);
        if (!founderRef.IsSuccess)
        {
            return FailureOutcome(founderRef.Error);
        }

        if (command.Organization.World != command.Founder.World)
        {
            return FailureOutcome(FailureError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.FounderWorldMismatch,
                "Founder and organization belong to different worlds."));
        }

        if (context is not null && command.Organization.World != context.WorldId)
        {
            return FailureOutcome(FailureError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.OrganizationWorldMismatch,
                "Organization does not belong to the command context world."));
        }

        lock (_sync)
        {
            Result<OperationOutcome?> replay = ResolveReplayLocked(
                OrganizationCommandKind.Create,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                command.Policy,
                command.Founder,
                0,
                command.Causality);
            if (!replay.IsSuccess)
            {
                return FailureOutcome(replay.Error);
            }

            if (replay.Value.HasValue)
            {
                return replay.Value.Value;
            }

            if (_organizations.ContainsKey(command.Organization))
            {
                return FailureOutcome(FailureError(
                    ErrorCode.DuplicateIdentity,
                    OrganizationErrorReasons.OrganizationAlreadyExists,
                    $"Organization '{FormatRef(command.Organization)}' already exists."));
            }

            Result<OrganizationPolicy> resolvedPolicy = ResolvePolicyLocked(command.Policy);
            if (!resolvedPolicy.IsSuccess)
            {
                return FailureOutcome(resolvedPolicy.Error);
            }

            OrganizationPolicy policy = resolvedPolicy.Value;
            Result<Unit> policyValidation = ValidatePolicyForOperation(
                command.Organization,
                policy,
                validateDefinitionProvider: true);
            if (!policyValidation.IsSuccess)
            {
                return FailureOutcome(policyValidation.Error);
            }

            Result<RelationTypeDescriptor> descriptorResult = GetMembershipDescriptor(
                command.Organization,
                policy);
            if (!descriptorResult.IsSuccess)
            {
                return FailureOutcome(descriptorResult.Error);
            }

            RelationTypeDescriptor descriptor = descriptorResult.Value;
            Result<Unit> founderTarget = ValidateMembershipTarget(
                command.Organization,
                command.Founder,
                policy,
                descriptor,
                invalidReason: OrganizationErrorReasons.InvalidFounderReference,
                worldReason: OrganizationErrorReasons.FounderWorldMismatch);
            if (!founderTarget.IsSuccess)
            {
                return FailureOutcome(founderTarget.Error);
            }

            if (_nextEventSequence == uint.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.BudgetExceeded,
                    OrganizationErrorReasons.SequenceOverflow,
                    "Organization event sequence is exhausted."));
            }

            long newVersion = 1;
            Result<IReadOnlyList<ModifierRecord>> desiredModifiers = BuildModifierRecordsLocked(
                command.Organization,
                policy,
                Array.AsReadOnly(Array.Empty<ModifierRecord>()),
                context);
            if (!desiredModifiers.IsSuccess)
            {
                return FailureOutcome(desiredModifiers.Error);
            }

            Result<RelationEdgeId> edgeIdResult = DeriveMembershipEdgeId(
                command.Organization,
                command.Founder,
                policy.MembershipRelation,
                newVersion);
            if (!edgeIdResult.IsSuccess)
            {
                return FailureOutcome(edgeIdResult.Error);
            }

            Result<IdempotencyKey> relationKey = DeriveRelationIdempotencyKey(
                command.Organization,
                command.Founder,
                policy.MembershipRelation,
                newVersion);
            if (!relationKey.IsSuccess)
            {
                return FailureOutcome(relationKey.Error);
            }

            Result<OrganizationAggregate> aggregateResult = OrganizationAggregate.CreateNew(
                command.Organization,
                policy,
                desiredModifiers.Value);
            if (!aggregateResult.IsSuccess)
            {
                return FailureOutcome(aggregateResult.Error);
            }

            long eventTick = ResolveEventTick(context);
            Result<EventEnvelope> eventResult = BuildMemberEventEnvelope(
                command.Id,
                0,
                added: true,
                command.Organization,
                command.Founder,
                1,
                eventTick,
                command.Causality,
                _nextEventSequence);
            if (!eventResult.IsSuccess)
            {
                return FailureOutcome(eventResult.Error);
            }

            IReadOnlyList<EventEnvelope> events = Array.AsReadOnly(new[] { eventResult.Value });
            Result<ModifierChange> modifierChange = ApplyModifierChangesLocked(
                command.Organization,
                Array.AsReadOnly(Array.Empty<ModifierRecord>()),
                desiredModifiers.Value);
            if (!modifierChange.IsSuccess)
            {
                return FailureOutcome(modifierChange.Error);
            }

            if (_ruleScopePort is not null)
            {
                OrganizationScopeChange scopeChange = new(
                    OrganizationScopeChangeKind.Created,
                    command.Organization,
                    policy,
                    OrganizationState.Active,
                    newVersion,
                    command.Causality);
                Result<Unit> scopeResult = _ruleScopePort.ApplyScopeChange(in scopeChange);
                if (!scopeResult.IsSuccess)
                {
                    Result<Unit> rollback = RollbackModifierChangesLocked(command.Organization, modifierChange.Value);
                    return rollback.IsSuccess
                        ? FailureOutcome(scopeResult.Error)
                        : FailureOutcome(rollback.Error);
                }
            }

            RelationEdge edge = new(
                edgeIdResult.Value,
                policy.MembershipRelation,
                command.Organization,
                command.Founder,
                1,
                descriptor.AttributesSchema,
                descriptor.AttributesSchemaVersion,
                ReadOnlyMemory<byte>.Empty);
            Result<RelationEdgeId> addedEdge = _relations.Add(edge, relationKey.Value);
            if (!addedEdge.IsSuccess)
            {
                GsrError? rollbackFailure = null;
                if (_ruleScopePort is not null)
                {
                    OrganizationScopeCleanupRequest cleanupRequest = new(
                        command.Organization,
                        policy,
                        newVersion,
                        command.Causality);
                    Result<Unit> scopeCleanup = _ruleScopePort.CleanupScope(in cleanupRequest);
                    if (!scopeCleanup.IsSuccess)
                    {
                        rollbackFailure = FailureError(
                            ErrorCode.CoreInvariantViolation,
                            OrganizationErrorReasons.RuleScopeCleanupFailed,
                            $"Rule scope rollback failed after relation add failure: {scopeCleanup.Error.Message}");
                    }
                }

                Result<Unit> rollback = RollbackModifierChangesLocked(command.Organization, modifierChange.Value);
                if (rollbackFailure is not null)
                {
                    _lastDiagnostic = new OrganizationDiagnostic(
                        command.Organization,
                        "Create.RollbackScope",
                        rollbackFailure.Value.Code,
                        rollbackFailure.Value.Message,
                        rollbackFailure.Value.Detail,
                        OrganizationState.Active,
                        1);
                    return FailureOutcome(rollbackFailure.Value);
                }

                return rollback.IsSuccess
                    ? FailureOutcome(addedEdge.Error)
                    : FailureOutcome(rollback.Error);
            }

            EventEnvelope[] storedEvents = CopyEvents(events).ToArray();
            _organizations.Add(command.Organization, aggregateResult.Value);
            OrganizationIdempotencyRecord record = new(
                OrganizationCommandKind.Create,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                command.Policy,
                command.Founder,
                0,
                command.Causality,
                newVersion,
                Array.AsReadOnly(storedEvents));
            StoreLedgerLocked(record);
            _nextEventSequence++;
            foreach (EventEnvelope envelope in storedEvents)
            {
                _pendingEvents.Add(CopyEnvelope(envelope));
            }

            return new OperationOutcome(true, default, newVersion, Array.AsReadOnly(CopyEvents(storedEvents).ToArray()));
        }
    }

    private OperationOutcome ExecuteSetPolicy(in SetOrganizationPolicyCommand command, CommandContext? context)
    {
        if (command is null)
        {
            return FailureOutcome(InvalidCommandError("SetOrganizationPolicyCommand is null."));
        }

        Result<Unit> metadata = OrganizationContractValidation.ValidateCommandMetadata(
            command.Id,
            command.Schema,
            command.SchemaVersion,
            OrganizationCommandSchemas.SetOrganizationPolicy,
            command.IdempotencyKey,
            command.Causality);
        if (!metadata.IsSuccess)
        {
            return FailureOutcome(metadata.Error);
        }

        Result<Unit> contextValidation = ValidateOptionalContext(context);
        if (!contextValidation.IsSuccess)
        {
            return FailureOutcome(contextValidation.Error);
        }

        Result<Unit> organizationRef = OrganizationContractValidation.ValidateObjectRefArgument(
            command.Organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!organizationRef.IsSuccess)
        {
            return FailureOutcome(organizationRef.Error);
        }

        if (command.ExpectedVersion < 0)
        {
            return FailureOutcome(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidExpectedVersion,
                "ExpectedVersion must be non-negative."));
        }

        if (context is not null && command.Organization.World != context.WorldId)
        {
            return FailureOutcome(FailureError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.OrganizationWorldMismatch,
                "Organization does not belong to the command context world."));
        }

        lock (_sync)
        {
            Result<OperationOutcome?> replay = ResolveReplayLocked(
                OrganizationCommandKind.SetPolicy,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                command.Policy,
                null,
                command.ExpectedVersion,
                command.Causality);
            if (!replay.IsSuccess)
            {
                return FailureOutcome(replay.Error);
            }

            if (replay.Value.HasValue)
            {
                return replay.Value.Value;
            }

            if (!_organizations.TryGetValue(command.Organization, out OrganizationAggregate? aggregate))
            {
                return FailureOutcome(NotFoundError(command.Organization));
            }

            OrganizationAggregateState current = aggregate.CaptureState();
            if (current.State != OrganizationState.Active)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.InvalidState,
                    OrganizationErrorReasons.InvalidState,
                    $"Organization state {current.State} does not allow policy changes."));
            }

            if (command.ExpectedVersion != current.Version)
            {
                return FailureOutcome(ExpectedVersionMismatch(command.ExpectedVersion, current.Version));
            }

            Result<OrganizationPolicy> resolvedPolicy = ResolvePolicyLocked(command.Policy);
            if (!resolvedPolicy.IsSuccess)
            {
                return FailureOutcome(resolvedPolicy.Error);
            }

            OrganizationPolicy newPolicy = resolvedPolicy.Value;
            Result<Unit> policyValidation = ValidatePolicyForOperation(
                command.Organization,
                newPolicy,
                validateDefinitionProvider: true);
            if (!policyValidation.IsSuccess)
            {
                return FailureOutcome(policyValidation.Error);
            }

            Result<RelationTypeDescriptor> descriptorResult = GetMembershipDescriptor(
                command.Organization,
                newPolicy);
            if (!descriptorResult.IsSuccess)
            {
                return FailureOutcome(descriptorResult.Error);
            }

            if (!string.Equals(
                    newPolicy.MembershipRelation.Value,
                    current.Policy.MembershipRelation.Value,
                    StringComparison.Ordinal))
            {
                IReadOnlyList<RelationEdge> oldEdges = _relations.QueryOutgoing(
                    command.Organization,
                    current.Policy.MembershipRelation);
                if (oldEdges is null)
                {
                    return FailureOutcome(FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreRelationInconsistent,
                        "Relation service returned a null outgoing query result."));
                }

                if (oldEdges.Count > 0)
                {
                    return FailureOutcome(FailureError(
                        ErrorCode.DomainRejected,
                        OrganizationErrorReasons.MembershipRelationChangeBlocked,
                        "Membership relation type cannot change while member edges exist."));
                }
            }

            int currentMemberCount = CountDistinctMembers(
                _relations.QueryOutgoing(command.Organization, current.Policy.MembershipRelation));
            if (newPolicy.MaximumMembers > 0 && currentMemberCount > newPolicy.MaximumMembers)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.DomainRejected,
                    OrganizationErrorReasons.MemberLimitReducedBelowCurrent,
                    $"New maximum members {newPolicy.MaximumMembers} is below current member count {currentMemberCount}."));
            }

            bool stateSchemaChanged =
                newPolicy.StateSchema != current.Policy.StateSchema ||
                newPolicy.StateSchemaVersion != current.Policy.StateSchemaVersion;
            if (stateSchemaChanged && !current.StatePayload.IsEmpty)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.DomainRejected,
                    OrganizationErrorReasons.StateSchemaChangeWithPayloadNotAllowed,
                    "Organization state schema cannot change while a non-empty state payload exists."));
            }

            if (current.Version == long.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.VersionOverflow,
                    "Organization version overflow."));
            }

            long newVersion = current.Version + 1;
            Result<IReadOnlyList<ModifierRecord>> desiredModifiers = BuildModifierRecordsLocked(
                command.Organization,
                newPolicy,
                current.OwnedModifiers,
                context);
            if (!desiredModifiers.IsSuccess)
            {
                return FailureOutcome(desiredModifiers.Error);
            }

            Result<ModifierChange> modifierChange = ApplyModifierChangesLocked(
                command.Organization,
                current.OwnedModifiers,
                desiredModifiers.Value);
            if (!modifierChange.IsSuccess)
            {
                return FailureOutcome(modifierChange.Error);
            }

            if (_ruleScopePort is not null)
            {
                OrganizationScopeChange scopeChange = new(
                    OrganizationScopeChangeKind.PolicyChanged,
                    command.Organization,
                    newPolicy,
                    OrganizationState.Active,
                    newVersion,
                    command.Causality);
                Result<Unit> scopeResult = _ruleScopePort.ApplyScopeChange(in scopeChange);
                if (!scopeResult.IsSuccess)
                {
                    Result<Unit> rollback = RollbackModifierChangesLocked(command.Organization, modifierChange.Value);
                    return rollback.IsSuccess
                        ? FailureOutcome(scopeResult.Error)
                        : FailureOutcome(rollback.Error);
                }
            }

            aggregate.ApplyPolicy(newPolicy, newVersion, desiredModifiers.Value);
            OrganizationIdempotencyRecord record = new(
                OrganizationCommandKind.SetPolicy,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                command.Policy,
                null,
                command.ExpectedVersion,
                command.Causality,
                newVersion,
                Array.AsReadOnly(Array.Empty<EventEnvelope>()));
            StoreLedgerLocked(record);
            return new OperationOutcome(
                true,
                default,
                newVersion,
                Array.AsReadOnly(Array.Empty<EventEnvelope>()));
        }
    }

    private OperationOutcome ExecuteJoinMember(in JoinOrganizationMemberCommand command, CommandContext? context)
    {
        if (command is null)
        {
            return FailureOutcome(InvalidCommandError("JoinOrganizationMemberCommand is null."));
        }

        Result<Unit> metadata = OrganizationContractValidation.ValidateCommandMetadata(
            command.Id,
            command.Schema,
            command.SchemaVersion,
            OrganizationCommandSchemas.JoinOrganizationMember,
            command.IdempotencyKey,
            command.Causality);
        if (!metadata.IsSuccess)
        {
            return FailureOutcome(metadata.Error);
        }

        Result<Unit> contextValidation = ValidateOptionalContext(context);
        if (!contextValidation.IsSuccess)
        {
            return FailureOutcome(contextValidation.Error);
        }

        Result<Unit> refsValidation = ValidateOrganizationAndMemberRefs(command.Organization, command.Member);
        if (!refsValidation.IsSuccess)
        {
            return FailureOutcome(refsValidation.Error);
        }

        if (command.ExpectedVersion < 0)
        {
            return FailureOutcome(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidExpectedVersion,
                "ExpectedVersion must be non-negative."));
        }

        if (context is not null && command.Organization.World != context.WorldId)
        {
            return FailureOutcome(FailureError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.OrganizationWorldMismatch,
                "Organization does not belong to the command context world."));
        }

        lock (_sync)
        {
            Result<OperationOutcome?> replay = ResolveReplayLocked(
                OrganizationCommandKind.JoinMember,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                null,
                command.Member,
                command.ExpectedVersion,
                command.Causality);
            if (!replay.IsSuccess)
            {
                return FailureOutcome(replay.Error);
            }

            if (replay.Value.HasValue)
            {
                return replay.Value.Value;
            }

            if (!_organizations.TryGetValue(command.Organization, out OrganizationAggregate? aggregate))
            {
                return FailureOutcome(NotFoundError(command.Organization));
            }

            OrganizationAggregateState current = aggregate.CaptureState();
            if (current.State != OrganizationState.Active)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.InvalidState,
                    OrganizationErrorReasons.InvalidState,
                    $"Organization state {current.State} does not allow member joins."));
            }

            if (command.ExpectedVersion != current.Version)
            {
                return FailureOutcome(ExpectedVersionMismatch(command.ExpectedVersion, current.Version));
            }

            Result<RelationTypeDescriptor> descriptorResult = GetMembershipDescriptor(
                command.Organization,
                current.Policy);
            if (!descriptorResult.IsSuccess)
            {
                return FailureOutcome(descriptorResult.Error);
            }

            RelationTypeDescriptor descriptor = descriptorResult.Value;
            Result<Unit> targetValidation = ValidateMembershipTarget(
                command.Organization,
                command.Member,
                current.Policy,
                descriptor,
                invalidReason: OrganizationErrorReasons.InvalidMemberReference,
                worldReason: OrganizationErrorReasons.MemberWorldMismatch);
            if (!targetValidation.IsSuccess)
            {
                return FailureOutcome(targetValidation.Error);
            }

            IReadOnlyList<RelationEdge> outgoing = _relations.QueryOutgoing(
                command.Organization,
                current.Policy.MembershipRelation);
            if (outgoing is null)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Relation service returned a null outgoing query result."));
            }

            foreach (RelationEdge existingEdge in outgoing)
            {
                if (existingEdge is null)
                {
                    return FailureOutcome(FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreRelationInconsistent,
                        "Relation service returned a null relation edge."));
                }

                if (OrganizationContractValidation.IsSameRef(existingEdge.Target, command.Member))
                {
                    OrganizationIdempotencyRecord noOpRecord = new(
                        OrganizationCommandKind.JoinMember,
                        command.Id,
                        command.Schema,
                        command.SchemaVersion,
                        command.IdempotencyKey,
                        command.Organization,
                        null,
                        command.Member,
                        command.ExpectedVersion,
                        command.Causality,
                        current.Version,
                        Array.AsReadOnly(Array.Empty<EventEnvelope>()));
                    StoreLedgerLocked(noOpRecord);
                    return new OperationOutcome(
                        true,
                        default,
                        current.Version,
                        Array.AsReadOnly(Array.Empty<EventEnvelope>()));
                }
            }

            int memberCount = CountDistinctMembers(outgoing);
            if (current.Policy.MaximumMembers > 0 && memberCount >= current.Policy.MaximumMembers)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.DomainRejected,
                    OrganizationErrorReasons.MemberLimitReached,
                    $"Organization member limit {current.Policy.MaximumMembers} is reached."));
            }

            if (current.Version == long.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.VersionOverflow,
                    "Organization version overflow."));
            }

            if (_nextEventSequence == uint.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.BudgetExceeded,
                    OrganizationErrorReasons.SequenceOverflow,
                    "Organization event sequence is exhausted."));
            }

            long newVersion = current.Version + 1;
            Result<RelationEdgeId> edgeIdResult = DeriveMembershipEdgeId(
                command.Organization,
                command.Member,
                current.Policy.MembershipRelation,
                current.Version);
            if (!edgeIdResult.IsSuccess)
            {
                return FailureOutcome(edgeIdResult.Error);
            }

            Result<IdempotencyKey> relationKey = DeriveRelationIdempotencyKey(
                command.Organization,
                command.Member,
                current.Policy.MembershipRelation,
                current.Version);
            if (!relationKey.IsSuccess)
            {
                return FailureOutcome(relationKey.Error);
            }

            long eventTick = ResolveEventTick(context);
            Result<EventEnvelope> eventResult = BuildMemberEventEnvelope(
                command.Id,
                0,
                added: true,
                command.Organization,
                command.Member,
                1,
                eventTick,
                command.Causality,
                _nextEventSequence);
            if (!eventResult.IsSuccess)
            {
                return FailureOutcome(eventResult.Error);
            }

            RelationEdge edge = new(
                edgeIdResult.Value,
                current.Policy.MembershipRelation,
                command.Organization,
                command.Member,
                1,
                descriptor.AttributesSchema,
                descriptor.AttributesSchemaVersion,
                ReadOnlyMemory<byte>.Empty);
            Result<RelationEdgeId> addedEdge = _relations.Add(edge, relationKey.Value);
            if (!addedEdge.IsSuccess)
            {
                return FailureOutcome(addedEdge.Error);
            }

            IReadOnlyList<EventEnvelope> events = Array.AsReadOnly(new[] { eventResult.Value });
            EventEnvelope[] storedEvents = CopyEvents(events).ToArray();
            aggregate.ApplyMembershipVersion(newVersion);
            OrganizationIdempotencyRecord record = new(
                OrganizationCommandKind.JoinMember,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                null,
                command.Member,
                command.ExpectedVersion,
                command.Causality,
                newVersion,
                Array.AsReadOnly(storedEvents));
            StoreLedgerLocked(record);
            _nextEventSequence++;
            foreach (EventEnvelope envelope in storedEvents)
            {
                _pendingEvents.Add(CopyEnvelope(envelope));
            }

            return new OperationOutcome(true, default, newVersion, Array.AsReadOnly(CopyEvents(storedEvents).ToArray()));
        }
    }

    private OperationOutcome ExecuteRemoveMember(in RemoveOrganizationMemberCommand command, CommandContext? context)
    {
        if (command is null)
        {
            return FailureOutcome(InvalidCommandError("RemoveOrganizationMemberCommand is null."));
        }

        Result<Unit> metadata = OrganizationContractValidation.ValidateCommandMetadata(
            command.Id,
            command.Schema,
            command.SchemaVersion,
            OrganizationCommandSchemas.RemoveOrganizationMember,
            command.IdempotencyKey,
            command.Causality);
        if (!metadata.IsSuccess)
        {
            return FailureOutcome(metadata.Error);
        }

        Result<Unit> contextValidation = ValidateOptionalContext(context);
        if (!contextValidation.IsSuccess)
        {
            return FailureOutcome(contextValidation.Error);
        }

        Result<Unit> refsValidation = ValidateOrganizationAndMemberRefs(command.Organization, command.Member);
        if (!refsValidation.IsSuccess)
        {
            return FailureOutcome(refsValidation.Error);
        }

        if (command.ExpectedVersion < 0)
        {
            return FailureOutcome(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidExpectedVersion,
                "ExpectedVersion must be non-negative."));
        }

        if (context is not null && command.Organization.World != context.WorldId)
        {
            return FailureOutcome(FailureError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.OrganizationWorldMismatch,
                "Organization does not belong to the command context world."));
        }

        lock (_sync)
        {
            Result<OperationOutcome?> replay = ResolveReplayLocked(
                OrganizationCommandKind.RemoveMember,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                null,
                command.Member,
                command.ExpectedVersion,
                command.Causality);
            if (!replay.IsSuccess)
            {
                return FailureOutcome(replay.Error);
            }

            if (replay.Value.HasValue)
            {
                return replay.Value.Value;
            }

            if (!_organizations.TryGetValue(command.Organization, out OrganizationAggregate? aggregate))
            {
                return FailureOutcome(NotFoundError(command.Organization));
            }

            OrganizationAggregateState current = aggregate.CaptureState();
            if (current.State != OrganizationState.Active)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.InvalidState,
                    OrganizationErrorReasons.InvalidState,
                    $"Organization state {current.State} does not allow member removals."));
            }

            if (command.ExpectedVersion != current.Version)
            {
                return FailureOutcome(ExpectedVersionMismatch(command.ExpectedVersion, current.Version));
            }

            IReadOnlyList<RelationEdge> outgoing = _relations.QueryOutgoing(
                command.Organization,
                current.Policy.MembershipRelation);
            if (outgoing is null)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Relation service returned a null outgoing query result."));
            }

            List<RelationEdge> matches = new();
            foreach (RelationEdge edge in outgoing)
            {
                if (edge is null)
                {
                    return FailureOutcome(FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreRelationInconsistent,
                        "Relation service returned a null relation edge."));
                }

                if (OrganizationContractValidation.IsSameRef(edge.Target, command.Member))
                {
                    matches.Add(edge);
                }
            }

            if (matches.Count == 0)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.NotFound,
                    OrganizationErrorReasons.MemberNotFound,
                    $"Organization '{FormatRef(command.Organization)}' has no member '{FormatRef(command.Member)}'."));
            }

            if (matches.Count > 1)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.DuplicateMembershipEdge,
                    "Organization has multiple membership edges for the same member."));
            }

            RelationEdge membershipEdge = matches[0];
            if (current.Version == long.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.VersionOverflow,
                    "Organization version overflow."));
            }

            if (_nextEventSequence == uint.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.BudgetExceeded,
                    OrganizationErrorReasons.SequenceOverflow,
                    "Organization event sequence is exhausted."));
            }

            long newVersion = current.Version + 1;
            long eventTick = ResolveEventTick(context);
            Result<EventEnvelope> eventResult = BuildMemberEventEnvelope(
                command.Id,
                0,
                added: false,
                command.Organization,
                command.Member,
                membershipEdge.Version,
                eventTick,
                command.Causality,
                _nextEventSequence);
            if (!eventResult.IsSuccess)
            {
                return FailureOutcome(eventResult.Error);
            }

            Result<Unit> removeResult = _relations.Remove(membershipEdge.Id, membershipEdge.Version);
            if (!removeResult.IsSuccess)
            {
                return FailureOutcome(removeResult.Error);
            }

            IReadOnlyList<EventEnvelope> events = Array.AsReadOnly(new[] { eventResult.Value });
            EventEnvelope[] storedEvents = CopyEvents(events).ToArray();
            aggregate.ApplyMembershipVersion(newVersion);
            OrganizationIdempotencyRecord record = new(
                OrganizationCommandKind.RemoveMember,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                null,
                command.Member,
                command.ExpectedVersion,
                command.Causality,
                newVersion,
                Array.AsReadOnly(storedEvents));
            StoreLedgerLocked(record);
            _nextEventSequence++;
            foreach (EventEnvelope envelope in storedEvents)
            {
                _pendingEvents.Add(CopyEnvelope(envelope));
            }

            return new OperationOutcome(true, default, newVersion, Array.AsReadOnly(CopyEvents(storedEvents).ToArray()));
        }
    }

    private OperationOutcome ExecuteDissolve(in DissolveOrganizationCommand command, CommandContext? context)
    {
        if (command is null)
        {
            return FailureOutcome(InvalidCommandError("DissolveOrganizationCommand is null."));
        }

        Result<Unit> metadata = OrganizationContractValidation.ValidateCommandMetadata(
            command.Id,
            command.Schema,
            command.SchemaVersion,
            OrganizationCommandSchemas.DissolveOrganization,
            command.IdempotencyKey,
            command.Causality);
        if (!metadata.IsSuccess)
        {
            return FailureOutcome(metadata.Error);
        }

        Result<Unit> contextValidation = ValidateOptionalContext(context);
        if (!contextValidation.IsSuccess)
        {
            return FailureOutcome(contextValidation.Error);
        }

        Result<Unit> organizationRef = OrganizationContractValidation.ValidateObjectRefArgument(
            command.Organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!organizationRef.IsSuccess)
        {
            return FailureOutcome(organizationRef.Error);
        }

        if (command.ExpectedVersion < 0)
        {
            return FailureOutcome(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidExpectedVersion,
                "ExpectedVersion must be non-negative."));
        }

        if (context is not null && command.Organization.World != context.WorldId)
        {
            return FailureOutcome(FailureError(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.OrganizationWorldMismatch,
                "Organization does not belong to the command context world."));
        }

        lock (_sync)
        {
            Result<OperationOutcome?> replay = ResolveReplayLocked(
                OrganizationCommandKind.Dissolve,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                null,
                null,
                command.ExpectedVersion,
                command.Causality);
            if (!replay.IsSuccess)
            {
                return FailureOutcome(replay.Error);
            }

            if (replay.Value.HasValue)
            {
                return replay.Value.Value;
            }

            if (!_organizations.TryGetValue(command.Organization, out OrganizationAggregate? aggregate))
            {
                return FailureOutcome(NotFoundError(command.Organization));
            }

            OrganizationAggregateState current = aggregate.CaptureState();
            if (OrganizationContractValidation.IsTerminalState(current.State))
            {
                if (command.ExpectedVersion != current.Version)
                {
                    return FailureOutcome(ExpectedVersionMismatch(command.ExpectedVersion, current.Version));
                }

                OrganizationIdempotencyRecord terminalRecord = new(
                    OrganizationCommandKind.Dissolve,
                    command.Id,
                    command.Schema,
                    command.SchemaVersion,
                    command.IdempotencyKey,
                    command.Organization,
                    null,
                    null,
                    command.ExpectedVersion,
                    command.Causality,
                    current.Version,
                    Array.AsReadOnly(Array.Empty<EventEnvelope>()));
                StoreLedgerLocked(terminalRecord);
                return new OperationOutcome(
                    true,
                    default,
                    current.Version,
                    Array.AsReadOnly(Array.Empty<EventEnvelope>()));
            }

            if (command.ExpectedVersion != current.Version)
            {
                return FailureOutcome(ExpectedVersionMismatch(command.ExpectedVersion, current.Version));
            }

            if (current.Version == long.MaxValue)
            {
                return FailureOutcome(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.VersionOverflow,
                    "Organization version overflow."));
            }

            OrganizationState plannedTerminal;
            if (current.State == OrganizationState.Active)
            {
                Result<OrganizationState> terminalResult = DetermineDissolveTerminalStateLocked(
                    command.Organization,
                    current.Version);
                if (!terminalResult.IsSuccess)
                {
                    return FailureOutcome(terminalResult.Error);
                }

                plannedTerminal = terminalResult.Value;
                aggregate.BeginClosing(plannedTerminal, current.Version + 1);
            }
            else if (current.State == OrganizationState.Closing)
            {
                if (current.PlannedTerminalState is not { } planned)
                {
                    GsrError error = FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreStateInconsistent,
                        "Closing organization has no planned terminal state.");
                    _lastDiagnostic = new OrganizationDiagnostic(
                        command.Organization,
                        "Dissolve.ValidateState",
                        error.Code,
                        error.Message,
                        error.Detail,
                        current.State,
                        current.Version);
                    return FailureOutcome(error);
                }

                plannedTerminal = planned;
            }
            else
            {
                return FailureOutcome(FailureError(
                    ErrorCode.InvalidState,
                    OrganizationErrorReasons.InvalidState,
                    $"Organization state '{current.State}' cannot dissolve."));
            }

            List<EventEnvelope> emittedEvents = new();
            OrganizationAggregateState closingState = aggregate.CaptureState();
            long closingVersion = closingState.Version;

            Result<Unit> edgeCleanup = CleanupMembershipEdgesLocked(
                command,
                context,
                aggregate,
                closingState,
                emittedEvents);
            if (!edgeCleanup.IsSuccess)
            {
                return FailureOutcome(edgeCleanup.Error);
            }

            Result<Unit> modifierCleanup = CleanupOwnedModifiersLocked(
                command,
                aggregate,
                closingState,
                emittedEvents);
            if (!modifierCleanup.IsSuccess)
            {
                return FailureOutcome(modifierCleanup.Error);
            }

            if (!closingState.ScopeCleaned)
            {
                if (_ruleScopePort is not null)
                {
                    OrganizationScopeCleanupRequest cleanupRequest = new(
                        command.Organization,
                        closingState.Policy,
                        closingVersion,
                        command.Causality);
                    Result<Unit> scopeCleanup = _ruleScopePort.CleanupScope(in cleanupRequest);
                    if (!scopeCleanup.IsSuccess)
                    {
                        Result<Unit> cleanupFailure = RecordCleanupFailure(
                            aggregate,
                            command.Organization,
                            "Dissolve.CleanupRuleScope",
                            scopeCleanup.Error,
                            closingState.Version);
                        return FailureOutcome(cleanupFailure.Error);
                    }
                }

                aggregate.MarkScopeCleaned(true);
                closingState = aggregate.CaptureState();
            }

            long finalVersion = closingState.Version + 1;
            if (_ruleScopePort is not null)
            {
                OrganizationState finalForNotification = plannedTerminal;
                OrganizationScopeChange scopeChange = new(
                    plannedTerminal == OrganizationState.Archived
                        ? OrganizationScopeChangeKind.Archived
                        : OrganizationScopeChangeKind.Dissolved,
                    command.Organization,
                    closingState.Policy,
                    finalForNotification,
                    finalVersion,
                    command.Causality);
                Result<Unit> scopeResult = _ruleScopePort.ApplyScopeChange(in scopeChange);
                if (!scopeResult.IsSuccess)
                {
                    Result<Unit> cleanupFailure = RecordCleanupFailure(
                        aggregate,
                        command.Organization,
                        "Dissolve.ApplyScopeChange",
                        scopeResult.Error,
                        closingState.Version);
                    return FailureOutcome(cleanupFailure.Error);
                }
            }

            aggregate.CompleteDissolve(plannedTerminal, finalVersion);
            EventEnvelope[] storedEvents = CopyEvents(emittedEvents).ToArray();
            OrganizationIdempotencyRecord record = new(
                OrganizationCommandKind.Dissolve,
                command.Id,
                command.Schema,
                command.SchemaVersion,
                command.IdempotencyKey,
                command.Organization,
                null,
                null,
                command.ExpectedVersion,
                command.Causality,
                finalVersion,
                Array.AsReadOnly(storedEvents));
            StoreLedgerLocked(record);
            return new OperationOutcome(
                true,
                default,
                finalVersion,
                Array.AsReadOnly(CopyEvents(storedEvents).ToArray()));
        }
    }

    private Result<OrganizationState> DetermineDissolveTerminalStateLocked(
        ObjectRef organization,
        long version)
    {
        OrganizationState terminalState = _terminalState;
        if (_referencePolicy == OrganizationReferenceRemovalPolicy.Allow)
        {
            return Result<OrganizationState>.Success(terminalState);
        }

        if (_referenceChecker is null)
        {
            return Result<OrganizationState>.Failure(FailureError(
                ErrorCode.InvalidState,
                OrganizationErrorReasons.InvalidReferenceResult,
                "Reference checker is not configured for the selected reference policy."));
        }

        Result<IReadOnlyList<OrganizationReference>> references =
            _referenceChecker.FindExternalReferences(organization);
        if (!references.IsSuccess)
        {
            return Result<OrganizationState>.Failure(references.Error);
        }

        if (references.Value is null)
        {
            return Result<OrganizationState>.Failure(FailureError(
                ErrorCode.CoreInvariantViolation,
                OrganizationErrorReasons.InvalidReferenceResult,
                "Reference checker returned a null reference list."));
        }

        int referenceCount = 0;
        foreach (OrganizationReference? reference in references.Value)
        {
            if (reference is null ||
                !OrganizationContractValidation.IsValidObjectRef(reference.Referrer) ||
                !OrganizationContractValidation.IsValidMetadataText(reference.ReferenceKindId))
            {
                return Result<OrganizationState>.Failure(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidReferenceResult,
                    "Reference checker returned an invalid reference entry."));
            }

            referenceCount++;
        }

        if (referenceCount == 0)
        {
            return Result<OrganizationState>.Success(terminalState);
        }

        return _referencePolicy switch
        {
            OrganizationReferenceRemovalPolicy.Reject => Result<OrganizationState>.Failure(FailureError(
                ErrorCode.DomainRejected,
                OrganizationErrorReasons.ExternalReferencesBlockDissolution,
                $"Organization '{FormatRef(organization)}' has {referenceCount} external reference(s).")),
            OrganizationReferenceRemovalPolicy.Archive => Result<OrganizationState>.Success(OrganizationState.Archived),
            _ => Result<OrganizationState>.Failure(FailureError(
                ErrorCode.InternalError,
                OrganizationErrorReasons.InvalidReferenceResult,
                $"Reference policy {(byte)_referencePolicy} is not supported.")),
        };
    }

    private Result<Unit> CleanupMembershipEdgesLocked(
        in DissolveOrganizationCommand command,
        CommandContext? context,
        OrganizationAggregate aggregate,
        OrganizationAggregateState state,
        List<EventEnvelope> emittedEvents)
    {
        IReadOnlyList<RelationEdge> outgoing = _relations.QueryOutgoing(
            state.Organization,
            state.Policy.MembershipRelation);
        if (outgoing is null)
        {
            return RecordCleanupFailure(
                aggregate,
                state.Organization,
                "Dissolve.CleanupMembership",
                FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Relation service returned a null outgoing query result."),
                state.Version);
        }

        List<RelationEdge> edges = new(outgoing.Count);
        foreach (RelationEdge edge in outgoing)
        {
            if (edge is null)
            {
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupMembership",
                    FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreRelationInconsistent,
                        "Relation service returned a null relation edge."),
                    state.Version);
            }

            edges.Add(edge);
        }

        edges.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        long eventTick = ResolveEventTick(context);
        foreach (RelationEdge edge in edges)
        {
            if (!OrganizationContractValidation.IsSameRef(edge.Source, state.Organization) ||
                !string.Equals(edge.Type.Value, state.Policy.MembershipRelation.Value, StringComparison.Ordinal))
            {
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupMembership",
                    FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreRelationInconsistent,
                        "Membership query returned an edge with mismatched source or relation type."),
                    state.Version);
            }

            if (_nextEventSequence == uint.MaxValue)
            {
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupMembership",
                    FailureError(
                        ErrorCode.BudgetExceeded,
                        OrganizationErrorReasons.SequenceOverflow,
                        "Organization event sequence is exhausted."),
                    state.Version);
            }

            Result<EventEnvelope> eventResult = BuildMemberEventEnvelope(
                command.Id,
                (ulong)emittedEvents.Count,
                added: false,
                state.Organization,
                edge.Target,
                edge.Version,
                eventTick,
                command.Causality,
                _nextEventSequence);
            if (!eventResult.IsSuccess)
            {
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupMembership",
                    eventResult.Error,
                    state.Version);
            }

            Result<Unit> removeResult = _relations.Remove(edge.Id, edge.Version);
            if (!removeResult.IsSuccess)
            {
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupMembership",
                    removeResult.Error,
                    state.Version);
            }

            _nextEventSequence++;
            _pendingEvents.Add(CopyEnvelope(eventResult.Value));
            emittedEvents.Add(eventResult.Value);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> CleanupOwnedModifiersLocked(
        in DissolveOrganizationCommand command,
        OrganizationAggregate aggregate,
        OrganizationAggregateState state,
        List<EventEnvelope> emittedEvents)
    {
        _ = command;
        _ = emittedEvents;
        List<ModifierRecord> remaining = new(state.OwnedModifiers);
        while (remaining.Count > 0)
        {
            if (_modifierStore is null)
            {
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupModifiers",
                    FailureError(
                        ErrorCode.InvalidState,
                        OrganizationErrorReasons.ModifierStoreUnavailable,
                        "Modifier store is unavailable for organization modifier cleanup."),
                    state.Version);
            }

            ModifierRecord modifier = remaining[0];
            Result<Unit> removeResult = _modifierStore.Remove(modifier.Id);
            if (!removeResult.IsSuccess)
            {
                aggregate.SetOwnedModifiers(remaining);
                return RecordCleanupFailure(
                    aggregate,
                    state.Organization,
                    "Dissolve.CleanupModifiers",
                    removeResult.Error,
                    state.Version);
            }

            remaining.RemoveAt(0);
            aggregate.SetOwnedModifiers(remaining);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> RecordCleanupFailure(
        OrganizationAggregate aggregate,
        ObjectRef organization,
        string operation,
        GsrError error,
        long version)
    {
        GsrError formatted = OrganizationContractValidation.FormatError(error);
        OrganizationDiagnostic diagnostic = new(
            organization,
            operation,
            formatted.Code,
            formatted.Message,
            formatted.Detail,
            OrganizationState.Closing,
            version);
        aggregate.SetDiagnostic(diagnostic);
        _lastDiagnostic = diagnostic;
        return Result<Unit>.Failure(formatted);
    }

    private Result<Unit> ValidateOptionalContext(CommandContext? context)
    {
        if (context is null)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        CommandContext value = context;
        return OrganizationContractValidation.ValidateContext(in value);
    }

    private Result<OrganizationPolicy> ResolvePolicyLocked(DefinitionRef definition)
    {
        Result<OrganizationPolicy> internalResult = _internalPolicies.Get(definition);
        if (internalResult.IsSuccess)
        {
            Result<Unit> match = ValidateResolvedPolicy(definition, internalResult.Value);
            return match.IsSuccess
                ? internalResult
                : Result<OrganizationPolicy>.Failure(match.Error);
        }

        if (_externalPolicyProvider is not null)
        {
            Result<OrganizationPolicy> externalResult = _externalPolicyProvider.Get(definition);
            if (!externalResult.IsSuccess)
            {
                return externalResult;
            }

            Result<Unit> match = ValidateResolvedPolicy(definition, externalResult.Value);
            return match.IsSuccess
                ? externalResult
                : Result<OrganizationPolicy>.Failure(match.Error);
        }

        return internalResult;
    }

    private static Result<Unit> ValidateResolvedPolicy(DefinitionRef requested, OrganizationPolicy? policy)
    {
        Result<Unit> syntax = OrganizationContractValidation.ValidatePolicySyntax(policy);
        if (!syntax.IsSuccess)
        {
            return syntax;
        }

        if (policy!.Definition != requested)
        {
            return OrganizationContractValidation.Failure(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.PolicyDefinitionMismatch,
                "Resolved organization policy definition reference does not match the requested definition.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ValidatePolicyForOperation(
        ObjectRef organization,
        OrganizationPolicy policy,
        bool validateDefinitionProvider)
    {
        Result<Unit> syntax = OrganizationContractValidation.ValidatePolicySyntax(policy);
        if (!syntax.IsSuccess)
        {
            return syntax;
        }

        if (validateDefinitionProvider && _definitionProvider is not null)
        {
            Result<DefinitionRecord> record = _definitionProvider.Get(policy.Definition);
            if (!record.IsSuccess)
            {
                return Result<Unit>.Failure(record.Error);
            }

            if (record.Value.Reference != policy.Definition)
            {
                return OrganizationContractValidation.Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.DefinitionReferenceMismatch,
                    "Definition provider returned a different definition reference than requested.");
            }
        }

        Result<RelationTypeDescriptor> descriptorResult = GetMembershipDescriptor(organization, policy);
        if (!descriptorResult.IsSuccess)
        {
            return Result<Unit>.Failure(descriptorResult.Error);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<RelationTypeDescriptor> GetMembershipDescriptor(ObjectRef organization, OrganizationPolicy policy)
    {
        Result<RelationTypeDescriptor> descriptorResult = _relationTypes.Get(policy.MembershipRelation);
        if (!descriptorResult.IsSuccess)
        {
            return Result<RelationTypeDescriptor>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.MembershipRelationNotRegistered,
                $"Membership relation type '{policy.MembershipRelation.Value}' is not registered."));
        }

        RelationTypeDescriptor descriptor = descriptorResult.Value;
        if (descriptor.Multiplicity == RelationMultiplicity.OneToOne ||
            descriptor.UniqueKey == RelationUniqueKeyKind.Source)
        {
            return Result<RelationTypeDescriptor>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.MembershipRelationMultiplicityUnsupported,
                $"Membership relation type '{descriptor.Type.Value}' cannot represent multiple members per organization."));
        }

        if (!descriptor.SourceKinds.Allows(organization.Kind))
        {
            return Result<RelationTypeDescriptor>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.MembershipRelationSourceKindNotAllowed,
                $"Membership relation source kinds do not allow organization kind '{organization.Kind.Value}'."));
        }

        if (policy.AllowSelfJoin && !descriptor.AllowSelfEdge)
        {
            return Result<RelationTypeDescriptor>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.SelfJoinPolicyInconsistent,
                "Policy allows self-join but membership relation type disallows self edges."));
        }

        return Result<RelationTypeDescriptor>.Success(descriptor);
    }

    private static Result<Unit> ValidateMembershipTarget(
        ObjectRef organization,
        ObjectRef member,
        OrganizationPolicy policy,
        RelationTypeDescriptor descriptor,
        string invalidReason,
        string worldReason)
    {
        Result<Unit> referenceValidation = OrganizationContractValidation.ValidateObjectRefArgument(
            member,
            "Member reference",
            invalidReason);
        if (!referenceValidation.IsSuccess)
        {
            return referenceValidation;
        }

        if (member.World != organization.World)
        {
            return OrganizationContractValidation.Failure(
                ErrorCode.WrongWorld,
                worldReason,
                "Member and organization belong to different worlds.");
        }

        if (!descriptor.SourceKinds.Allows(organization.Kind))
        {
            return OrganizationContractValidation.Failure(
                ErrorCode.DomainRejected,
                OrganizationErrorReasons.EndpointKindNotAllowed,
                $"Membership relation source kinds do not allow organization kind '{organization.Kind.Value}'.");
        }

        if (!descriptor.TargetKinds.Allows(member.Kind))
        {
            return OrganizationContractValidation.Failure(
                ErrorCode.DomainRejected,
                OrganizationErrorReasons.EndpointKindNotAllowed,
                $"Membership relation target kinds do not allow member kind '{member.Kind.Value}'.");
        }

        if (OrganizationContractValidation.IsSameRef(organization, member) &&
            (!policy.AllowSelfJoin || !descriptor.AllowSelfEdge))
        {
            return OrganizationContractValidation.Failure(
                ErrorCode.DomainRejected,
                OrganizationErrorReasons.SelfJoinNotAllowed,
                "Self join is not allowed by the organization policy or membership relation type.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateOrganizationAndMemberRefs(ObjectRef organization, ObjectRef member)
    {
        Result<Unit> organizationRef = OrganizationContractValidation.ValidateObjectRefArgument(
            organization,
            "Organization reference",
            OrganizationErrorReasons.InvalidOrganizationReference);
        if (!organizationRef.IsSuccess)
        {
            return organizationRef;
        }

        Result<Unit> memberRef = OrganizationContractValidation.ValidateObjectRefArgument(
            member,
            "Member reference",
            OrganizationErrorReasons.InvalidMemberReference);
        if (!memberRef.IsSuccess)
        {
            return memberRef;
        }

        if (organization.World != member.World)
        {
            return OrganizationContractValidation.Failure(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.MemberWorldMismatch,
                "Member and organization belong to different worlds.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<IReadOnlyList<ModifierRecord>> BuildModifierRecordsLocked(
        ObjectRef organization,
        OrganizationPolicy policy,
        IReadOnlyList<ModifierRecord> oldOwned,
        CommandContext? context)
    {
        if (_modifierStore is null || _contributions.Count == 0)
        {
            return Result<IReadOnlyList<ModifierRecord>>.Success(
                Array.AsReadOnly(Array.Empty<ModifierRecord>()));
        }

        Result<TimePoint> nowResult = ResolveNow(context);
        if (!nowResult.IsSuccess)
        {
            return Result<IReadOnlyList<ModifierRecord>>.Failure(nowResult.Error);
        }

        TimePoint now = nowResult.Value;
        Dictionary<ModifierId, ModifierRecord> oldById = new();
        foreach (ModifierRecord old in oldOwned)
        {
            oldById[old.Id] = old;
        }

        List<ModifierRecord> records = new(_contributions.Count);
        foreach (OrganizationModifierContribution contribution in _contributions)
        {
            Result<StableId> idResult = DeriveModifierId(organization, policy, contribution);
            if (!idResult.IsSuccess)
            {
                return Result<IReadOnlyList<ModifierRecord>>.Failure(idResult.Error);
            }

            ModifierId modifierId = new(idResult.Value);
            ModifierRecord record;
            if (oldById.TryGetValue(modifierId, out ModifierRecord? existing))
            {
                record = existing;
            }
            else
            {
                record = new ModifierRecord(
                    modifierId,
                    new AttributeKey(organization, contribution.Attribute),
                    contribution.Operation,
                    contribution.Amount,
                    contribution.StackingGroupId,
                    contribution.Priority,
                    organization,
                    policy.Definition,
                    now,
                    null,
                    true,
                    1);
            }

            Result<Unit> validation = OrganizationContractValidation.ValidateMemberModifier(record, organization);
            if (!validation.IsSuccess)
            {
                return Result<IReadOnlyList<ModifierRecord>>.Failure(validation.Error);
            }

            records.Add(record);
        }

        records.Sort(static (left, right) => left.Id.Value.CompareTo(right.Id.Value));
        for (int index = 1; index < records.Count; index++)
        {
            if (records[index - 1].Id.Value.CompareTo(records[index].Id.Value) == 0)
            {
                return Result<IReadOnlyList<ModifierRecord>>.Failure(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidModifierContribution,
                    "Configured modifier contributions derive duplicate modifier identifiers."));
            }
        }

        return Result<IReadOnlyList<ModifierRecord>>.Success(Array.AsReadOnly(records.ToArray()));
    }

    private Result<ModifierChange> ApplyModifierChangesLocked(
        ObjectRef organization,
        IReadOnlyList<ModifierRecord> oldOwned,
        IReadOnlyList<ModifierRecord> desired)
    {
        Dictionary<ModifierId, ModifierRecord> oldById = new();
        foreach (ModifierRecord record in oldOwned)
        {
            oldById[record.Id] = record;
        }

        Dictionary<ModifierId, ModifierRecord> desiredById = new();
        foreach (ModifierRecord record in desired)
        {
            desiredById[record.Id] = record;
        }

        List<ModifierRecord> toAdd = new();
        foreach (ModifierRecord record in desired)
        {
            if (!oldById.TryGetValue(record.Id, out ModifierRecord? existing))
            {
                toAdd.Add(record);
                continue;
            }

            if (!existing.Equals(record))
            {
                return Result<ModifierChange>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.InvalidModifierContribution,
                    "Deterministic modifier identifier resolved to different modifier content."));
            }
        }

        List<ModifierRecord> toRemove = new();
        foreach (ModifierRecord record in oldOwned)
        {
            if (!desiredById.ContainsKey(record.Id))
            {
                toRemove.Add(record);
            }
        }

        List<ModifierRecord> added = new();
        List<ModifierRecord> removed = new();
        foreach (ModifierRecord record in toAdd)
        {
            if (_modifierStore is null)
            {
                return Result<ModifierChange>.Failure(FailureError(
                    ErrorCode.InvalidState,
                    OrganizationErrorReasons.ModifierStoreUnavailable,
                    "Modifier store is unavailable."));
            }

            Result<Unit> addResult = _modifierStore.Add(record);
            if (!addResult.IsSuccess)
            {
                Result<Unit> rollback = RemoveModifierRecordsLocked(added, organization, "Modifier.Add");
                return rollback.IsSuccess
                    ? Result<ModifierChange>.Failure(addResult.Error)
                    : Result<ModifierChange>.Failure(rollback.Error);
            }

            added.Add(record);
        }

        foreach (ModifierRecord record in toRemove)
        {
            if (_modifierStore is null)
            {
                Result<Unit> rollback = UndoModifiersLocked(added, removed, organization);
                return rollback.IsSuccess
                    ? Result<ModifierChange>.Failure(FailureError(
                        ErrorCode.InvalidState,
                        OrganizationErrorReasons.ModifierStoreUnavailable,
                        "Modifier store is unavailable."))
                    : Result<ModifierChange>.Failure(rollback.Error);
            }

            Result<Unit> removeResult = _modifierStore.Remove(record.Id);
            if (!removeResult.IsSuccess)
            {
                Result<Unit> rollback = UndoModifiersLocked(added, removed, organization);
                return rollback.IsSuccess
                    ? Result<ModifierChange>.Failure(removeResult.Error)
                    : Result<ModifierChange>.Failure(rollback.Error);
            }

            removed.Add(record);
        }

        ModifierChange change = new(
            Array.AsReadOnly(added.ToArray()),
            Array.AsReadOnly(removed.ToArray()),
            desired);
        return Result<ModifierChange>.Success(change);
    }

    private Result<Unit> RollbackModifierChangesLocked(ObjectRef organization, ModifierChange change)
    {
        return UndoModifiersLocked(change.Added, change.Removed, organization);
    }

    private Result<Unit> UndoModifiersLocked(
        IReadOnlyList<ModifierRecord> added,
        IReadOnlyList<ModifierRecord> removed,
        ObjectRef organization)
    {
        Result<Unit> removeAdded = RemoveModifierRecordsLocked(added, organization, "Modifier.RollbackRemove");
        if (!removeAdded.IsSuccess)
        {
            return removeAdded;
        }

        if (_modifierStore is null)
        {
            return removed.Count == 0
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.ModifierRollbackFailed,
                    "Modifier store is unavailable during rollback."));
        }

        foreach (ModifierRecord record in removed)
        {
            Result<Unit> addResult = _modifierStore.Add(record);
            if (!addResult.IsSuccess)
            {
                GsrError error = FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.ModifierRollbackFailed,
                    $"Failed to restore removed modifier during rollback: {addResult.Error.Message}");
                _lastDiagnostic = new OrganizationDiagnostic(
                    organization,
                    "Modifier.RollbackRestore",
                    error.Code,
                    error.Message,
                    error.Detail,
                    OrganizationState.Active,
                    0);
                return Result<Unit>.Failure(error);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> RemoveModifierRecordsLocked(
        IReadOnlyList<ModifierRecord> records,
        ObjectRef organization,
        string operation)
    {
        if (records.Count == 0)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (_modifierStore is null)
        {
            GsrError error = FailureError(
                ErrorCode.CoreInvariantViolation,
                OrganizationErrorReasons.ModifierRollbackFailed,
                "Modifier store is unavailable during modifier rollback.");
            _lastDiagnostic = new OrganizationDiagnostic(
                organization,
                operation,
                error.Code,
                error.Message,
                error.Detail,
                OrganizationState.Active,
                0);
            return Result<Unit>.Failure(error);
        }

        for (int index = records.Count - 1; index >= 0; index--)
        {
            Result<Unit> removeResult = _modifierStore.Remove(records[index].Id);
            if (!removeResult.IsSuccess)
            {
                GsrError error = FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.ModifierRollbackFailed,
                    $"Failed to remove added modifier during rollback: {removeResult.Error.Message}");
                _lastDiagnostic = new OrganizationDiagnostic(
                    organization,
                    operation,
                    error.Code,
                    error.Message,
                    error.Detail,
                    OrganizationState.Active,
                    0);
                return Result<Unit>.Failure(error);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<TimePoint> ResolveNow(CommandContext? context)
    {
        if (_timeProvider is not null)
        {
            Result<TimePoint> nowResult = _timeProvider.GetNow();
            if (!nowResult.IsSuccess)
            {
                return nowResult;
            }

            if (string.IsNullOrWhiteSpace(nowResult.Value.Domain.Value))
            {
                return Result<TimePoint>.Failure(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidModifierContribution,
                    "Time provider returned a time point with an empty domain."));
            }

            return nowResult;
        }

        long tick = context is null ? 0 : context.Tick;
        return Result<TimePoint>.Success(
            new TimePoint(OrganizationEventSchemas.SimulationTickTimeDomain, tick));
    }

    private static long ResolveEventTick(CommandContext? context)
        => context is null ? 0 : context.Tick;

    private static int CountDistinctMembers(IReadOnlyList<RelationEdge>? edges)
    {
        if (edges is null || edges.Count == 0)
        {
            return 0;
        }

        List<ObjectRef> members = new();
        foreach (RelationEdge edge in edges)
        {
            if (edge is null)
            {
                continue;
            }

            bool seen = false;
            foreach (ObjectRef existing in members)
            {
                if (OrganizationContractValidation.IsSameRef(existing, edge.Target))
                {
                    seen = true;
                    break;
                }
            }

            if (!seen)
            {
                members.Add(edge.Target);
            }
        }

        return members.Count;
    }

    private Result<EventEnvelope> BuildMemberEventEnvelope(
        CommandId commandId,
        ulong eventOrdinal,
        bool added,
        ObjectRef organization,
        ObjectRef member,
        long relationVersion,
        long tick,
        CausalityId causality,
        uint sequence)
    {
        byte[]? payload;
        if (added)
        {
            Result<byte[]> encoded = OrganizationEventPayloadCodec.EncodeMemberAdded(
                new OrganizationMemberAdded(organization, member, relationVersion));
            if (!encoded.IsSuccess)
            {
                return Result<EventEnvelope>.Failure(encoded.Error);
            }

            payload = encoded.Value;
        }
        else
        {
            Result<byte[]> encoded = OrganizationEventPayloadCodec.EncodeMemberRemoved(
                new OrganizationMemberRemoved(organization, member, relationVersion));
            if (!encoded.IsSuccess)
            {
                return Result<EventEnvelope>.Failure(encoded.Error);
            }

            payload = encoded.Value;
        }

        Result<StableId> eventIdResult = StableIdDerivation.Derive(
            commandId.Value,
            EventIdDerivationNamespace,
            eventOrdinal);
        if (!eventIdResult.IsSuccess)
        {
            return Result<EventEnvelope>.Failure(eventIdResult.Error);
        }

        EventTypeId typeId = new(added
            ? OrganizationEventSchemas.MemberAddedTypeIdValue
            : OrganizationEventSchemas.MemberRemovedTypeIdValue);
        SchemaId schema = added ? OrganizationEventSchemas.MemberAdded : OrganizationEventSchemas.MemberRemoved;
        EventEnvelope envelope = new(
            new EventId(eventIdResult.Value),
            typeId,
            organization.World,
            tick,
            OrganizationEventSchemas.SimulationTickTimeDomain,
            tick,
            organization,
            causality,
            null,
            0,
            sequence,
            schema,
            OrganizationEventSchemas.MemberEventSchemaVersion,
            new ReadOnlyMemory<byte>(payload));
        return Result<EventEnvelope>.Success(envelope);
    }

    private Result<OperationOutcome?> ResolveReplayLocked(
        OrganizationCommandKind kind,
        CommandId commandId,
        SchemaId schema,
        int schemaVersion,
        IdempotencyKey idempotencyKey,
        ObjectRef organization,
        DefinitionRef? policy,
        ObjectRef? member,
        long expectedVersion,
        CausalityId causality)
    {
        _byKey.TryGetValue(idempotencyKey, out OrganizationIdempotencyRecord? keyEntry);
        _byCommandId.TryGetValue(commandId, out OrganizationIdempotencyRecord? idEntry);
        if (keyEntry is null && idEntry is null)
        {
            return Result<OperationOutcome?>.Success(null);
        }

        if (keyEntry is not null && idEntry is not null && !ReferenceEquals(keyEntry, idEntry))
        {
            return Result<OperationOutcome?>.Failure(FailureError(
                ErrorCode.DuplicateIdentity,
                OrganizationErrorReasons.IdempotencyConflict,
                "Command id and idempotency key refer to different committed commands."));
        }

        OrganizationIdempotencyRecord existing = keyEntry ?? idEntry!;
        if (!MatchesRequest(
                existing,
                kind,
                commandId,
                schema,
                schemaVersion,
                idempotencyKey,
                organization,
                policy,
                member,
                expectedVersion,
                causality))
        {
            return Result<OperationOutcome?>.Failure(FailureError(
                ErrorCode.DuplicateIdentity,
                OrganizationErrorReasons.IdempotencyConflict,
                "Idempotency key or command id was already used for a different request."));
        }

        return Result<OperationOutcome?>.Success(new OperationOutcome(
            true,
            default,
            existing.ResultVersion,
            Array.AsReadOnly(CopyEvents(existing.Events).ToArray())));
    }

    private static bool MatchesRequest(
        OrganizationIdempotencyRecord existing,
        OrganizationCommandKind kind,
        CommandId commandId,
        SchemaId schema,
        int schemaVersion,
        IdempotencyKey idempotencyKey,
        ObjectRef organization,
        DefinitionRef? policy,
        ObjectRef? member,
        long expectedVersion,
        CausalityId causality)
    {
        return existing.Kind == kind &&
            existing.CommandId == commandId &&
            existing.Schema == schema &&
            existing.SchemaVersion == schemaVersion &&
            existing.IdempotencyKey == idempotencyKey &&
            OrganizationContractValidation.IsSameRef(existing.Organization, organization) &&
            NullableDefinitionRefEquals(existing.Policy, policy) &&
            NullableObjectRefEquals(existing.Member, member) &&
            existing.ExpectedVersion == expectedVersion &&
            existing.Causality == causality;
    }

    private static bool NullableDefinitionRefEquals(DefinitionRef? left, DefinitionRef? right)
    {
        if (!left.HasValue || !right.HasValue)
        {
            return left.HasValue == right.HasValue;
        }

        return left.Value.Equals(right.Value);
    }

    private static bool NullableObjectRefEquals(ObjectRef? left, ObjectRef? right)
    {
        if (!left.HasValue || !right.HasValue)
        {
            return left.HasValue == right.HasValue;
        }

        return OrganizationContractValidation.IsSameRef(left.Value, right.Value);
    }

    private void StoreLedgerLocked(OrganizationIdempotencyRecord record)
    {
        _byCommandId[record.CommandId] = record;
        _byKey[record.IdempotencyKey] = record;
    }

    private List<OrganizationAggregate> OrderedAggregatesLocked()
    {
        List<OrganizationAggregate> aggregates = new(_organizations.Values);
        aggregates.Sort(static (left, right) =>
            OrganizationContractValidation.CompareRefs(left.Organization, right.Organization));
        return aggregates;
    }

    private OrganizationStoreSnapshot BuildStoreSnapshotLocked(WorldId worldId)
    {
        List<OrganizationRecordSnapshot> organizations = new();
        foreach (OrganizationAggregate aggregate in OrderedAggregatesLocked())
        {
            OrganizationAggregateState state = aggregate.CaptureState();
            organizations.Add(new OrganizationRecordSnapshot(
                state.Organization,
                state.Policy,
                state.State,
                state.Version,
                state.StateSchema,
                state.StateSchemaVersion,
                CopyPayload(state.StatePayload),
                state.PlannedTerminalState,
                state.ScopeCleaned,
                CopyModifiers(state.OwnedModifiers),
                state.Diagnostic));
        }

        List<OrganizationIdempotencyRecord> records = new(_byCommandId.Values);
        records.Sort(static (left, right) =>
        {
            int comparison = left.IdempotencyKey.CompareTo(right.IdempotencyKey);
            return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
        });
        List<OrganizationIdempotencyRecord> copiedRecords = new(records.Count);
        foreach (OrganizationIdempotencyRecord record in records)
        {
            copiedRecords.Add(CopyIdempotencyRecord(record));
        }

        return new OrganizationStoreSnapshot(
            worldId,
            OrganizationSnapshotSchema.Schema,
            OrganizationSnapshotSchema.SchemaVersion,
            Array.AsReadOnly(organizations.ToArray()),
            Array.AsReadOnly(copiedRecords.ToArray()),
            CopyEvents(_pendingEvents),
            _nextEventSequence);
    }

    private Result<Unit> ValidateRelationConsistencyLocked(OrganizationAggregateState state)
    {
        Result<RelationTypeDescriptor> descriptorResult = GetMembershipDescriptor(state.Organization, state.Policy);
        if (!descriptorResult.IsSuccess)
        {
            return Result<Unit>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.RestoreRelationInconsistent,
                descriptorResult.Error.Message));
        }

        IReadOnlyList<RelationEdge> outgoing = _relations.QueryOutgoing(
            state.Organization,
            state.Policy.MembershipRelation);
        if (outgoing is null)
        {
            return Result<Unit>.Failure(FailureError(
                ErrorCode.CoreInvariantViolation,
                OrganizationErrorReasons.RestoreRelationInconsistent,
                "Relation service returned a null outgoing query result."));
        }

        List<ObjectRef> targets = new();
        HashSet<RelationEdgeId> seenEdgeIds = new();
        foreach (RelationEdge edge in outgoing)
        {
            if (edge is null ||
                !string.Equals(edge.Type.Value, state.Policy.MembershipRelation.Value, StringComparison.Ordinal) ||
                !OrganizationContractValidation.IsSameRef(edge.Source, state.Organization) ||
                edge.Version < 1 ||
                !OrganizationContractValidation.IsValidObjectRef(edge.Target))
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Organization membership edge is malformed."));
            }

            if (!seenEdgeIds.Add(edge.Id))
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Organization membership query returned duplicate edge identities."));
            }

            Result<Unit> targetValidation = ValidateMembershipTarget(
                state.Organization,
                edge.Target,
                state.Policy,
                descriptorResult.Value,
                OrganizationErrorReasons.RestoreRelationInconsistent,
                OrganizationErrorReasons.RestoreRelationInconsistent);
            if (!targetValidation.IsSuccess)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    targetValidation.Error.Message));
            }

            bool duplicateTarget = false;
            foreach (ObjectRef target in targets)
            {
                if (OrganizationContractValidation.IsSameRef(target, edge.Target))
                {
                    duplicateTarget = true;
                    break;
                }
            }

            if (duplicateTarget)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.DuplicateMembershipEdge,
                    "Organization has multiple membership edges for one member."));
            }

            targets.Add(edge.Target);

            IReadOnlyList<RelationEdge> incoming = _relations.QueryIncoming(
                edge.Target,
                state.Policy.MembershipRelation);
            if (incoming is null)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Relation service returned a null incoming query result."));
            }

            bool foundIncoming = false;
            foreach (RelationEdge incomingEdge in incoming)
            {
                if (incomingEdge is not null && incomingEdge.Id.CompareTo(edge.Id) == 0)
                {
                    foundIncoming = true;
                    break;
                }
            }

            if (!foundIncoming)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreRelationInconsistent,
                    "Membership edge is missing from the reverse relation index."));
            }
        }

        if (state.Policy.MaximumMembers > 0 && targets.Count > state.Policy.MaximumMembers)
        {
            return Result<Unit>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.RestoreRelationInconsistent,
                "Organization member count exceeds its maximum member policy."));
        }

        if (OrganizationContractValidation.IsTerminalState(state.State) && targets.Count != 0)
        {
            return Result<Unit>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.RestoreRelationInconsistent,
                "Terminal organization still has membership edges."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ValidateModifierConsistencyLocked(OrganizationAggregateState state)
    {
        if (_modifierStore is null)
        {
            return state.OwnedModifiers.Count == 0
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(FailureError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.ModifierStoreUnavailable,
                    "Organization owns modifiers but no modifier store is configured."));
        }

        HashSet<ModifierId> ownedIds = new();
        HashSet<AttributeKey> keys = new();
        foreach (ModifierRecord modifier in state.OwnedModifiers)
        {
            ownedIds.Add(modifier.Id);
            keys.Add(modifier.Target);
            IReadOnlyList<ModifierRecord> stored = _modifierStore.GetFor(modifier.Target);
            if (stored is null)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreModifierInconsistent,
                    "Modifier store returned a null modifier list."));
            }

            bool found = false;
            foreach (ModifierRecord storedModifier in stored)
            {
                if (storedModifier is not null && storedModifier.Id == modifier.Id)
                {
                    found = true;
                    if (!storedModifier.Equals(modifier))
                    {
                        return Result<Unit>.Failure(FailureError(
                            ErrorCode.CoreInvariantViolation,
                            OrganizationErrorReasons.RestoreModifierInconsistent,
                            "Stored modifier content does not match the organization owned modifier record."));
                    }

                    break;
                }
            }

            if (!found)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreModifierInconsistent,
                    "Organization owned modifier is missing from the modifier store."));
            }
        }

        foreach (OrganizationModifierContribution contribution in _contributions)
        {
            keys.Add(new AttributeKey(state.Organization, contribution.Attribute));
        }

        foreach (AttributeKey key in keys)
        {
            IReadOnlyList<ModifierRecord> stored = _modifierStore.GetFor(key);
            if (stored is null)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.RestoreModifierInconsistent,
                    "Modifier store returned a null modifier list."));
            }

            foreach (ModifierRecord storedModifier in stored)
            {
                if (storedModifier is not null &&
                    storedModifier.Source is { } source &&
                    OrganizationContractValidation.IsSameRef(source, state.Organization) &&
                    !ownedIds.Contains(storedModifier.Id))
                {
                    return Result<Unit>.Failure(FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.ModifierOrphanDetected,
                        "Modifier store contains an organization-sourced modifier missing from owned state."));
                }
            }
        }

        if (state.State == OrganizationState.Active && _contributions.Count > 0)
        {
            foreach (OrganizationModifierContribution contribution in _contributions)
            {
                Result<StableId> expectedId = DeriveModifierId(state.Organization, state.Policy, contribution);
                if (!expectedId.IsSuccess)
                {
                    return Result<Unit>.Failure(expectedId.Error);
                }

                if (!ownedIds.Contains(new ModifierId(expectedId.Value)))
                {
                    return Result<Unit>.Failure(FailureError(
                        ErrorCode.CoreInvariantViolation,
                        OrganizationErrorReasons.RestoreModifierInconsistent,
                        "Active organization is missing a configured policy modifier."));
                }
            }
        }

        if (OrganizationContractValidation.IsTerminalState(state.State) && state.OwnedModifiers.Count != 0)
        {
            return Result<Unit>.Failure(FailureError(
                ErrorCode.CoreInvariantViolation,
                OrganizationErrorReasons.ModifierOrphanDetected,
                "Terminal organization still owns modifiers."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> RestoreOwnedModifiersLocked(IReadOnlyList<OrganizationAggregateState> states)
    {
        List<ModifierRecord> added = new();
        foreach (OrganizationAggregateState state in states)
        {
            if (state.OwnedModifiers.Count == 0)
            {
                continue;
            }

            if (_modifierStore is null)
            {
                return Result<Unit>.Failure(FailureError(
                    ErrorCode.InvalidState,
                    OrganizationErrorReasons.ModifierStoreUnavailable,
                    "Snapshot contains owned modifiers but no modifier store is configured."));
            }

            foreach (ModifierRecord modifier in state.OwnedModifiers)
            {
                IReadOnlyList<ModifierRecord> existing = _modifierStore.GetFor(modifier.Target);
                if (existing is null)
                {
                    Result<Unit> rollback = RollbackAddedModifiersLocked(added, state.Organization);
                    return rollback.IsSuccess
                        ? Result<Unit>.Failure(FailureError(
                            ErrorCode.CoreInvariantViolation,
                            OrganizationErrorReasons.RestoreModifierInconsistent,
                            "Modifier store returned a null modifier list."))
                        : rollback;
                }

                bool found = false;
                foreach (ModifierRecord stored in existing)
                {
                    if (stored is not null && stored.Id == modifier.Id)
                    {
                        found = true;
                        if (!stored.Equals(modifier))
                        {
                            Result<Unit> rollback = RollbackAddedModifiersLocked(added, state.Organization);
                            return rollback.IsSuccess
                                ? Result<Unit>.Failure(FailureError(
                                    ErrorCode.DuplicateIdentity,
                                    OrganizationErrorReasons.RestoreModifierInconsistent,
                                    "Modifier store contains a conflicting modifier identity."))
                                : rollback;
                        }

                        break;
                    }
                }

                if (found)
                {
                    continue;
                }

                Result<Unit> addResult = _modifierStore.Add(modifier);
                if (!addResult.IsSuccess)
                {
                    Result<Unit> rollback = RollbackAddedModifiersLocked(added, state.Organization);
                    return rollback.IsSuccess
                        ? Result<Unit>.Failure(addResult.Error)
                        : rollback;
                }

                added.Add(modifier);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> RollbackAddedModifiersLocked(
        List<ModifierRecord> added,
        ObjectRef organization)
    {
        if (_modifierStore is null)
        {
            return added.Count == 0
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.ModifierRollbackFailed,
                    "Modifier store is unavailable during restore rollback."));
        }

        for (int index = added.Count - 1; index >= 0; index--)
        {
            Result<Unit> remove = _modifierStore.Remove(added[index].Id);
            if (!remove.IsSuccess)
            {
                GsrError error = FailureError(
                    ErrorCode.CoreInvariantViolation,
                    OrganizationErrorReasons.ModifierRollbackFailed,
                    $"Failed to roll back restored modifier: {remove.Error.Message}");
                _lastDiagnostic = new OrganizationDiagnostic(
                    organization,
                    "Restore.ModifierRollback",
                    error.Code,
                    error.Message,
                    error.Detail,
                    OrganizationState.Active,
                    1);
                return Result<Unit>.Failure(error);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<StableId> DeriveModifierId(
        ObjectRef organization,
        OrganizationPolicy policy,
        OrganizationModifierContribution contribution)
    {
        try
        {
            OrganizationBinaryWriter writer = new();
            writer.WriteString(ModifierIdDomainLabel);
            writer.WriteInt32(CanonicalEncodingVersion);
            writer.WriteObjectRef(organization);
            writer.WriteDefinitionRef(policy.Definition);
            writer.WriteString(policy.MembershipRelation.Value);
            writer.WriteBool(policy.AllowSelfJoin);
            writer.WriteInt32(policy.MaximumMembers);
            writer.WriteString(policy.StateSchema.Value);
            writer.WriteInt32(policy.StateSchemaVersion);
            writer.WriteString(contribution.Attribute.Value);
            writer.WriteByte((byte)contribution.Operation);
            writer.WriteInt64(contribution.Amount.Raw);
            writer.WriteString(contribution.StackingGroupId);
            writer.WriteInt32(contribution.Priority);
            return DeriveHashedStableId(writer.ToArray(), ModifierIdDerivationNamespace);
        }
        catch (OrganizationBinaryFormatException exception)
        {
            return Result<StableId>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                exception.Message));
        }
    }

    private static Result<RelationEdgeId> DeriveMembershipEdgeId(
        ObjectRef organization,
        ObjectRef member,
        RelationTypeId relationType,
        long organizationVersion)
    {
        try
        {
            OrganizationBinaryWriter writer = new();
            writer.WriteString(EdgeIdDomainLabel);
            writer.WriteInt32(CanonicalEncodingVersion);
            writer.WriteObjectRef(organization);
            writer.WriteObjectRef(member);
            writer.WriteString(relationType.Value);
            writer.WriteInt64(organizationVersion);
            Result<StableId> stable = DeriveHashedStableId(writer.ToArray(), EdgeIdDerivationNamespace);
            if (!stable.IsSuccess)
            {
                return Result<RelationEdgeId>.Failure(stable.Error);
            }

            return Result<RelationEdgeId>.Success(new RelationEdgeId(stable.Value));
        }
        catch (OrganizationBinaryFormatException exception)
        {
            return Result<RelationEdgeId>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidCommand,
                exception.Message));
        }
    }

    private static Result<IdempotencyKey> DeriveRelationIdempotencyKey(
        ObjectRef organization,
        ObjectRef member,
        RelationTypeId relationType,
        long organizationVersion)
    {
        try
        {
            OrganizationBinaryWriter writer = new();
            writer.WriteString(RelationKeyDomainLabel);
            writer.WriteInt32(CanonicalEncodingVersion);
            writer.WriteObjectRef(organization);
            writer.WriteObjectRef(member);
            writer.WriteString(relationType.Value);
            writer.WriteInt64(organizationVersion);
            byte[] hash = SHA256.HashData(writer.ToArray());
            string hex = Convert.ToHexString(hash).ToLowerInvariant();
            return Result<IdempotencyKey>.Success(new IdempotencyKey(RelationKeyPrefix + hex));
        }
        catch (OrganizationBinaryFormatException exception)
        {
            return Result<IdempotencyKey>.Failure(FailureError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidCommand,
                exception.Message));
        }
    }

    private static Result<StableId> DeriveHashedStableId(byte[] canonicalBytes, string creationNamespace)
    {
        byte[] hash = SHA256.HashData(canonicalBytes);
        StableId parent = new(
            BinaryPrimitives.ReadUInt64LittleEndian(hash.AsSpan(0, sizeof(ulong))),
            BinaryPrimitives.ReadUInt64LittleEndian(hash.AsSpan(sizeof(ulong), sizeof(ulong))));
        if (parent.IsEmpty)
        {
            return Result<StableId>.Failure(FailureError(
                ErrorCode.InternalError,
                OrganizationErrorReasons.InternalErrorReason,
                "Deterministic identifier derivation produced an empty parent identity."));
        }

        return StableIdDerivation.Derive(parent, creationNamespace, 1);
    }

    private static IReadOnlyList<OrganizationModifierContribution> CopyContributions(
        IReadOnlyList<OrganizationModifierContribution>? contributions)
    {
        if (contributions is null)
        {
            throw new ArgumentException("Modifier contribution list is null.", nameof(contributions));
        }

        OrganizationModifierContribution[] copy = new OrganizationModifierContribution[contributions.Count];
        for (int index = 0; index < contributions.Count; index++)
        {
            OrganizationModifierContribution? contribution = contributions[index];
            if (contribution is null)
            {
                throw new ArgumentException(
                    $"Modifier contribution at index {index} is null.",
                    nameof(contributions));
            }

            if (!contribution.Attribute.IsValid)
            {
                throw new ArgumentException(
                    $"Modifier contribution attribute at index {index} is invalid.",
                    nameof(contributions));
            }

            if (!OrganizationContractValidation.IsDefinedModifierOperation(contribution.Operation))
            {
                throw new ArgumentException(
                    $"Modifier contribution operation at index {index} is not defined.",
                    nameof(contributions));
            }

            if (!OrganizationContractValidation.IsValidIdentifier(contribution.StackingGroupId))
            {
                throw new ArgumentException(
                    $"Modifier contribution stacking group at index {index} is invalid.",
                    nameof(contributions));
            }

            if (contribution.Priority < 0)
            {
                throw new ArgumentException(
                    $"Modifier contribution priority at index {index} is negative.",
                    nameof(contributions));
            }

            if (contribution.Operation == ModifierOperation.Multiplicative && contribution.Amount.Raw < 0)
            {
                throw new ArgumentException(
                    $"Multiplicative modifier contribution at index {index} is negative.",
                    nameof(contributions));
            }

            copy[index] = new OrganizationModifierContribution(
                contribution.Attribute,
                contribution.Operation,
                contribution.Amount,
                contribution.StackingGroupId,
                contribution.Priority);
        }

        Array.Sort(copy, static (left, right) =>
        {
            int comparison = left.Attribute.CompareTo(right.Attribute);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = ((byte)left.Operation).CompareTo((byte)right.Operation);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.StackingGroupId, right.StackingGroupId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Priority.CompareTo(right.Priority);
            return comparison != 0 ? comparison : left.Amount.Raw.CompareTo(right.Amount.Raw);
        });
        return Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<EventEnvelope> CopyEvents(IReadOnlyList<EventEnvelope>? events)
    {
        if (events is null || events.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<EventEnvelope>());
        }

        EventEnvelope[] copy = new EventEnvelope[events.Count];
        for (int index = 0; index < events.Count; index++)
        {
            copy[index] = CopyEnvelope(events[index]);
        }

        return Array.AsReadOnly(copy);
    }

    private static EventEnvelope CopyEnvelope(EventEnvelope envelope)
    {
        if (envelope is null)
        {
            throw new InvalidOperationException("CoreInvariantViolation: event envelope is null.");
        }

        return new EventEnvelope(
            envelope.Id,
            envelope.Type,
            envelope.World,
            envelope.SimulationTick,
            envelope.TimeDomain,
            envelope.DomainTimestamp,
            envelope.Source,
            envelope.Causality,
            envelope.ParentEvent,
            envelope.CausalDepth,
            envelope.Sequence,
            envelope.Schema,
            envelope.SchemaVersion,
            envelope.Payload.IsEmpty
                ? ReadOnlyMemory<byte>.Empty
                : new ReadOnlyMemory<byte>(envelope.Payload.ToArray()));
    }

    private static OrganizationIdempotencyRecord CopyIdempotencyRecord(OrganizationIdempotencyRecord record)
    {
        return new OrganizationIdempotencyRecord(
            record.Kind,
            record.CommandId,
            record.Schema,
            record.SchemaVersion,
            record.IdempotencyKey,
            record.Organization,
            record.Policy,
            record.Member,
            record.ExpectedVersion,
            record.Causality,
            record.ResultVersion,
            CopyEvents(record.Events));
    }

    private static IReadOnlyList<ModifierRecord> CopyModifiers(IReadOnlyList<ModifierRecord> modifiers)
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

        return Array.AsReadOnly(copy);
    }

    private static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
    {
        return payload.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(payload.ToArray());
    }

    private static GsrError InvalidCommandError(string message)
        => new(ErrorCode.InvalidArgument, OrganizationErrorReasons.InvalidCommand, message);

    private static GsrError NotFound(ObjectRef organization)
        => new(
            ErrorCode.NotFound,
            OrganizationErrorReasons.OrganizationNotFound,
            $"Organization '{FormatRef(organization)}' was not found.");

    private GsrError NotFoundError(ObjectRef organization) => NotFound(organization);

    private static GsrError ExpectedVersionMismatch(long expectedVersion, long currentVersion)
        => new(
            ErrorCode.ConcurrencyConflict,
            OrganizationErrorReasons.ExpectedVersionMismatch,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Expected version {expectedVersion} does not match current version {currentVersion}."));

    private static GsrError FailureError(ErrorCode code, string message, string? detail = null)
        => new(code, message, detail);

    private static string FormatRef(ObjectRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.Kind.Value}:{reference.Id.High:x16}:{reference.Id.Low:x16}");
    }

    private static OperationOutcome FailureOutcome(GsrError error)
        => new(false, OrganizationContractValidation.FormatError(error), null, Array.AsReadOnly(Array.Empty<EventEnvelope>()));

    private static Result<Unit> ToResult(OperationOutcome outcome)
    {
        if (outcome.Accepted)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        return Result<Unit>.Failure(OrganizationContractValidation.FormatError(outcome.Error));
    }

    private static CommandResult ToCommandResult(CommandId commandId, OperationOutcome outcome)
    {
        if (outcome.Accepted)
        {
            return new CommandResult(
                commandId,
                true,
                ErrorCode.None,
                null,
                outcome.NewVersion,
                outcome.Events);
        }

        return RejectedResult(commandId, outcome.Error);
    }

    private static CommandResult RejectedResult(CommandId commandId, GsrError error)
    {
        GsrError formatted = OrganizationContractValidation.FormatError(error);
        string reason = string.IsNullOrWhiteSpace(formatted.Message)
            ? "Organization command was rejected."
            : formatted.Message;
        if (!string.IsNullOrWhiteSpace(formatted.Detail))
        {
            reason = reason + " " + formatted.Detail;
        }

        return new CommandResult(
            commandId,
            false,
            formatted.Code,
            reason,
            null,
            Array.AsReadOnly(Array.Empty<EventEnvelope>()));
    }

    private readonly record struct OperationOutcome(
        bool Accepted,
        GsrError Error,
        long? NewVersion,
        IReadOnlyList<EventEnvelope> Events);

    private sealed record ModifierChange(
        IReadOnlyList<ModifierRecord> Added,
        IReadOnlyList<ModifierRecord> Removed,
        IReadOnlyList<ModifierRecord> Desired);
}
