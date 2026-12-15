using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Events.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Runtime.Commands;

namespace Gsr.Domains.Organization.Contracts;

/// <summary>Lifecycle state of an organization. Values are stable and persisted by numeric value.</summary>
public enum OrganizationState : byte
{
    Active = 1,
    Closing = 2,
    Dissolved = 3,
    Archived = 4,
}

/// <summary>
/// Immutable governance policy for one organization. <see cref="Definition"/> is the pinned organization
/// definition content; <see cref="MembershipRelation"/> is a registered relation type whose edges are the single
/// authoritative representation of membership; <see cref="MaximumMembers"/> is zero for unlimited or a positive
/// member cap; <see cref="AllowSelfJoin"/> permits the organization to be a member of itself when the registered
/// relation type also allows self edges.
/// </summary>
public sealed record OrganizationPolicy(
    DefinitionRef Definition,
    RelationTypeId MembershipRelation,
    bool AllowSelfJoin,
    int MaximumMembers,
    SchemaId StateSchema,
    int StateSchemaVersion);

/// <summary>Read-only snapshot of one organization aggregate (API-DOMAIN-007).</summary>
public sealed record OrganizationSnapshot(
    ObjectRef Organization,
    DefinitionRef Policy,
    OrganizationState State,
    long Version,
    int StateSchemaVersion,
    ReadOnlyMemory<byte> StatePayload)
{
    private readonly ReadOnlyMemory<byte> _statePayload = StatePayload.ToArray();

    /// <summary>Defensive copy of the schema-versioned opaque organization state payload.</summary>
    public ReadOnlyMemory<byte> StatePayload
    {
        get => _statePayload;
        init => _statePayload = value.ToArray();
    }

    public bool Equals(OrganizationSnapshot? other)
    {
        return other is not null &&
            Organization == other.Organization &&
            Policy == other.Policy &&
            State == other.State &&
            Version == other.Version &&
            StateSchemaVersion == other.StateSchemaVersion &&
            _statePayload.Span.SequenceEqual(other._statePayload.Span);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Organization);
        hash.Add(Policy);
        hash.Add(State);
        hash.Add(Version);
        hash.Add(StateSchemaVersion);
        hash.Add(_statePayload.Length);
        foreach (byte value in _statePayload.Span)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}

/// <summary>Command creating an organization and its founder membership edge.</summary>
public sealed record CreateOrganizationCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    ObjectRef Organization,
    DefinitionRef Policy,
    ObjectRef Founder,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality) : ICommand;

/// <summary>Command replacing the complete policy of an existing active organization.</summary>
public sealed record SetOrganizationPolicyCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    ObjectRef Organization,
    DefinitionRef Policy,
    long ExpectedVersion,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality) : ICommand;

/// <summary>Command starting and completing dissolution of an organization.</summary>
public sealed record DissolveOrganizationCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    ObjectRef Organization,
    long ExpectedVersion,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality) : ICommand;

/// <summary>Committed fact emitted after a member relation edge is added.</summary>
public sealed record OrganizationMemberAdded(
    ObjectRef Organization,
    ObjectRef Member,
    long RelationVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.organization.member-added");
}

/// <summary>Committed fact emitted after a member relation edge is removed.</summary>
public sealed record OrganizationMemberRemoved(
    ObjectRef Organization,
    ObjectRef Member,
    long RelationVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.organization.member-removed");
}

/// <summary>Organization aggregate service contract (API-DOMAIN-007).</summary>
public interface IOrganizationService
{
    Result<OrganizationSnapshot> Get(ObjectRef organization);

    Result<Unit> Create(in CreateOrganizationCommand command);

    Result<Unit> SetPolicy(in SetOrganizationPolicyCommand command);

    Result<Unit> Dissolve(in DissolveOrganizationCommand command);
}

/// <summary>Command adding one member to an active organization.</summary>
public sealed record JoinOrganizationMemberCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    ObjectRef Organization,
    ObjectRef Member,
    long ExpectedVersion,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality) : ICommand;

/// <summary>Command removing one member from an active organization.</summary>
public sealed record RemoveOrganizationMemberCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    ObjectRef Organization,
    ObjectRef Member,
    long ExpectedVersion,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality) : ICommand;

/// <summary>Additional typed membership command surface beyond API-DOMAIN-007 (Join/Remove member).</summary>
public interface IOrganizationMembershipService
{
    Result<Unit> JoinMember(in JoinOrganizationMemberCommand command);

    Result<Unit> RemoveMember(in RemoveOrganizationMemberCommand command);
}

/// <summary>Committed organization events drained after successful commit.</summary>
public sealed record OrganizationCommittedEvents(
    IReadOnlyList<OrganizationMemberAdded> MemberAdded,
    IReadOnlyList<OrganizationMemberRemoved> MemberRemoved,
    IReadOnlyList<EventEnvelope> Envelopes);

/// <summary>Reads and clears committed events buffered by an organization handler without publishing directly.</summary>
public interface IOrganizationEventSource
{
    OrganizationCommittedEvents DrainCommittedEvents();
}

/// <summary>Canonical object-kind convention exposed for composition roots and tests.</summary>
public static class OrganizationObjectKinds
{
    public const string Organization = "gsr.organization";
}

/// <summary>Stable command schema identities and versions.</summary>
public static class OrganizationCommandSchemas
{
    public const int SchemaVersion = 1;

    public static SchemaId CreateOrganization { get; } = new("gsr.organization.create");

    public static SchemaId SetOrganizationPolicy { get; } = new("gsr.organization.set-policy");

    public static SchemaId DissolveOrganization { get; } = new("gsr.organization.dissolve");

    public static SchemaId JoinOrganizationMember { get; } = new("gsr.organization.join-member");

    public static SchemaId RemoveOrganizationMember { get; } = new("gsr.organization.remove-member");
}

/// <summary>Stable event type, schema, and version identities for organization member events.</summary>
public static class OrganizationEventSchemas
{
    public const string MemberAddedTypeIdValue = "gsr.organization.member-added";
    public const string MemberRemovedTypeIdValue = "gsr.organization.member-removed";
    public const int MemberEventSchemaVersion = 1;
    public const string SimulationTickTimeDomainIdValue = "gsr.tick";

    public static SchemaId MemberAdded { get; } = new(MemberAddedTypeIdValue);

    public static SchemaId MemberRemoved { get; } = new(MemberRemovedTypeIdValue);

    public static TimeDomainId SimulationTickTimeDomain { get; } = new(SimulationTickTimeDomainIdValue);
}

/// <summary>Stable error reason identifiers used in <see cref="GsrError.Message"/>.</summary>
public static class OrganizationErrorReasons
{
    public const string InvalidCommand = "InvalidCommand";
    public const string EmptyCommandId = "EmptyCommandId";
    public const string CommandSchemaMismatch = "CommandSchemaMismatch";
    public const string EmptyIdempotencyKey = "EmptyIdempotencyKey";
    public const string EmptyCausality = "EmptyCausality";
    public const string EmptyWorld = "EmptyWorld";
    public const string InvalidTick = "InvalidTick";
    public const string EmptyIssuer = "EmptyIssuer";
    public const string PermissionDenied = "OrganizationCommitNotAuthorized";
    public const string InvalidOrganizationReference = "InvalidOrganizationReference";
    public const string OrganizationWorldMismatch = "OrganizationWorldMismatch";
    public const string OrganizationAlreadyExists = "OrganizationAlreadyExists";
    public const string OrganizationNotFound = "OrganizationNotFound";
    public const string InvalidPolicy = "InvalidOrganizationPolicy";
    public const string InvalidPolicyDefinition = "InvalidPolicyDefinition";
    public const string DefinitionReferenceMismatch = "DefinitionReferenceMismatch";
    public const string PolicyDefinitionNotFound = "PolicyDefinitionNotFound";
    public const string PolicyDefinitionMismatch = "PolicyDefinitionMismatch";
    public const string MembershipRelationNotRegistered = "MembershipRelationNotRegistered";
    public const string MembershipRelationMultiplicityUnsupported = "MembershipRelationMultiplicityUnsupported";
    public const string MembershipRelationSourceKindNotAllowed = "MembershipRelationSourceKindNotAllowed";
    public const string SelfJoinPolicyInconsistent = "SelfJoinPolicyInconsistent";
    public const string InvalidStateSchema = "InvalidStateSchema";
    public const string InvalidStateSchemaVersion = "InvalidStateSchemaVersion";
    public const string InvalidMaximumMembers = "InvalidMaximumMembers";
    public const string InvalidFounderReference = "InvalidFounderReference";
    public const string FounderWorldMismatch = "FounderWorldMismatch";
    public const string InvalidMemberReference = "InvalidMemberReference";
    public const string MemberWorldMismatch = "MemberWorldMismatch";
    public const string EndpointKindNotAllowed = "OrganizationEndpointKindNotAllowed";
    public const string SelfJoinNotAllowed = "SelfJoinNotAllowed";
    public const string MemberLimitReached = "OrganizationMemberLimitReached";
    public const string MemberNotFound = "OrganizationMemberNotFound";
    public const string InvalidExpectedVersion = "InvalidExpectedVersion";
    public const string ExpectedVersionMismatch = "ExpectedVersionMismatch";
    public const string VersionOverflow = "VersionOverflow";
    public const string InvalidState = "InvalidOrganizationState";
    public const string IdempotencyConflict = "IdempotencyConflict";
    public const string MembershipRelationChangeBlocked = "MembershipRelationChangeBlocked";
    public const string MemberLimitReducedBelowCurrent = "MemberLimitReducedBelowCurrent";
    public const string StateSchemaChangeWithPayloadNotAllowed = "StateSchemaChangeWithPayloadNotAllowed";
    public const string InvalidModifierContribution = "InvalidModifierContribution";
    public const string ModifierStoreUnavailable = "ModifierStoreUnavailable";
    public const string ModifierStoreFailure = "ModifierStoreFailure";
    public const string ModifierRollbackFailed = "ModifierRollbackFailed";
    public const string ModifierOrphanDetected = "ModifierOrphanDetected";
    public const string SequenceOverflow = "EventSequenceOverflow";
    public const string ExternalReferencesBlockDissolution = "ExternalReferencesBlockDissolution";
    public const string InvalidReferenceResult = "InvalidReferenceResult";
    public const string RuleScopeCleanupFailed = "RuleScopeCleanupFailed";
    public const string InvalidRuleScope = "InvalidOrganizationRuleScope";
    public const string InvalidEventPayload = "InvalidEventPayload";
    public const string InvalidSnapshot = "InvalidOrganizationSnapshot";
    public const string SnapshotSchemaMismatch = "SnapshotSchemaMismatch";
    public const string SnapshotChecksumMismatch = "SnapshotChecksumMismatch";
    public const string SnapshotChunkMissing = "SnapshotChunkMissing";
    public const string SnapshotChunkInvalid = "SnapshotChunkInvalid";
    public const string SnapshotWorldMismatch = "SnapshotWorldMismatch";
    public const string SnapshotDuplicateIdentity = "SnapshotDuplicateIdentity";
    public const string SnapshotOrderInvalid = "SnapshotOrderInvalid";
    public const string SnapshotEventInvalid = "SnapshotEventInvalid";
    public const string SnapshotEventSequenceInvalid = "SnapshotEventSequenceInvalid";
    public const string MissingRestoreIdentity = "MissingRestoreIdentity";
    public const string RestoreStateInconsistent = "RestoreStateInconsistent";
    public const string RestoreRelationInconsistent = "RestoreRelationInconsistent";
    public const string RestoreModifierInconsistent = "RestoreModifierInconsistent";
    public const string DuplicateMembershipEdge = "DuplicateMembershipEdge";
    public const string CommandExecutionFailed = "OrganizationCommandExecutionFailed";
    public const string InternalErrorReason = "OrganizationInternalError";
}

/// <summary>Typed persisted kind of a committed idempotent organization command.</summary>
public enum OrganizationCommandKind : byte
{
    Create = 1,
    SetPolicy = 2,
    Dissolve = 3,
    JoinMember = 4,
    RemoveMember = 5,
}

/// <summary>
/// Explicit persisted idempotency ledger record. Request fields are stored verbatim so a replay can be matched
/// deterministically without runtime delegates or hashes, while <see cref="Events"/> preserves the original event
/// envelopes returned by the original successful command.
/// </summary>
public sealed record OrganizationIdempotencyRecord(
    OrganizationCommandKind Kind,
    CommandId CommandId,
    SchemaId Schema,
    int SchemaVersion,
    IdempotencyKey IdempotencyKey,
    ObjectRef Organization,
    DefinitionRef? Policy,
    ObjectRef? Member,
    long ExpectedVersion,
    CausalityId Causality,
    long ResultVersion,
    IReadOnlyList<EventEnvelope> Events);

/// <summary>Diagnostic recorded when organization cleanup or compensation encounters an expected failure.</summary>
public sealed record OrganizationDiagnostic(
    ObjectRef Organization,
    string Operation,
    ErrorCode ErrorCode,
    string Reason,
    string? Detail,
    OrganizationState State,
    long Version);

/// <summary>One typed external reference reported by an <see cref="IOrganizationReferenceChecker"/>.</summary>
public sealed record OrganizationReference(ObjectRef Referrer, string ReferenceKindId);

/// <summary>Policy applied when external references exist at dissolution start.</summary>
public enum OrganizationReferenceRemovalPolicy : byte
{
    Allow = 1,
    Reject = 2,
    Archive = 3,
}

/// <summary>Typed external reference check port consulted by dissolution policy.</summary>
public interface IOrganizationReferenceChecker
{
    Result<IReadOnlyList<OrganizationReference>> FindExternalReferences(ObjectRef organization);
}

/// <summary>
/// Resolves a pinned organization policy definition reference to the complete governance policy. Commands carry
/// only <see cref="DefinitionRef"/>; this provider is the typed content lookup that supplies membership relation,
/// self-join, member cap and state schema fields for that exact pinned definition.
/// </summary>
public interface IOrganizationPolicyProvider
{
    Result<OrganizationPolicy> Get(DefinitionRef definition);
}

/// <summary>
/// Thread-safe deterministic registry of organization policy definitions keyed by exact
/// <see cref="DefinitionRef"/> (including version and content hash). Enumeration is ordinal by definition identity,
/// version, and content hash. Identical re-registration is idempotent; conflicting duplicates are rejected.
/// </summary>
public sealed class OrganizationPolicyRegistry : IOrganizationPolicyProvider
{
    private readonly object _sync = new();
    private readonly Dictionary<DefinitionRef, OrganizationPolicy> _policies = new();

    public Result<Unit> Register(OrganizationPolicy? policy)
    {
        Result<Unit> validation = OrganizationContractValidation.ValidatePolicySyntax(policy);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        OrganizationPolicy normalized = policy!;
        lock (_sync)
        {
            if (_policies.TryGetValue(normalized.Definition, out OrganizationPolicy? existing))
            {
                if (existing.Equals(normalized))
                {
                    return Result<Unit>.Success(Unit.Value);
                }

                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    OrganizationErrorReasons.InvalidPolicy,
                    "Organization policy reference is already registered with different content."));
            }

            _policies.Add(normalized.Definition, normalized);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<OrganizationPolicy> Get(DefinitionRef definition)
    {
        if (!OrganizationContractValidation.IsValidDefinitionRef(definition))
        {
            return Result<OrganizationPolicy>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidPolicyDefinition,
                "Organization policy definition reference is incomplete or invalid."));
        }

        lock (_sync)
        {
            if (_policies.TryGetValue(definition, out OrganizationPolicy? policy))
            {
                return Result<OrganizationPolicy>.Success(policy);
            }
        }

        return Result<OrganizationPolicy>.Failure(new GsrError(
            ErrorCode.NotFound,
            OrganizationErrorReasons.PolicyDefinitionNotFound,
            $"Organization policy definition '{definition.Id.Namespace}.{definition.Id.Name}' " +
            $"version {definition.Version.Major}.{definition.Version.Minor}.{definition.Version.Patch} " +
            $"hash '{definition.ContentHash}' is not registered."));
    }

    public IReadOnlyList<OrganizationPolicy> Enumerate()
    {
        lock (_sync)
        {
            OrganizationPolicy[] snapshot = new OrganizationPolicy[_policies.Count];
            _policies.Values.CopyTo(snapshot, 0);
            Array.Sort(snapshot, static (left, right) => CompareDefinitions(left.Definition, right.Definition));
            return Array.AsReadOnly(snapshot);
        }
    }

    private static int CompareDefinitions(DefinitionRef left, DefinitionRef right)
    {
        int comparison = left.Id.CompareTo(right.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Version.CompareTo(right.Version);
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.ContentHash, right.ContentHash);
    }
}

/// <summary>Typed logical time source for deterministic modifier creation timestamps.</summary>
public interface IOrganizationTimeProvider
{
    Result<TimePoint> GetNow();
}

/// <summary>One deterministic attribute modifier contributed by an organization policy.</summary>
public sealed record OrganizationModifierContribution(
    AttributeId Attribute,
    ModifierOperation Operation,
    Fixed64 Amount,
    string StackingGroupId,
    int Priority);

/// <summary>Typed rule scope change kind reported to <see cref="IOrganizationRuleScopePort"/>.</summary>
public enum OrganizationScopeChangeKind : byte
{
    Created = 1,
    PolicyChanged = 2,
    Dissolved = 3,
    Archived = 4,
}

/// <summary>Typed committed scope change notification for rule index maintenance.</summary>
public sealed record OrganizationScopeChange(
    OrganizationScopeChangeKind Kind,
    ObjectRef Organization,
    OrganizationPolicy Policy,
    OrganizationState State,
    long Version,
    CausalityId Causality);

/// <summary>Typed request to remove rule instances/triggers anchored to an organization during dissolution.</summary>
public sealed record OrganizationScopeCleanupRequest(
    ObjectRef Organization,
    OrganizationPolicy Policy,
    long OrganizationVersion,
    CausalityId Causality);

/// <summary>
/// Rule scope update/cleanup port. Implementations update rule indexes and remove organization-scoped rule
/// instances/triggers. All operations must be idempotent and must validate before mutating so failures leave the
/// previous index state intact. <see cref="ApplyScopeChange"/> receives <see cref="OrganizationScopeChangeKind.Created"/>
/// after creation, <see cref="OrganizationScopeChangeKind.PolicyChanged"/> after a policy change and
/// <see cref="OrganizationScopeChangeKind.Dissolved"/> or <see cref="OrganizationScopeChangeKind.Archived"/> after
/// successful dissolution cleanup.
/// </summary>
public interface IOrganizationRuleScopePort
{
    Result<Unit> ApplyScopeChange(in OrganizationScopeChange change);

    Result<Unit> CleanupScope(in OrganizationScopeCleanupRequest request);
}

/// <summary>
/// Optional configuration for <c>OrganizationCommandHandler</c>. Dependencies are injected explicitly; omitted
/// optional ports have the documented no-op behaviour (rule scope index update is skipped when no port is bound).
/// </summary>
public sealed record OrganizationHandlerOptions
{
    /// <summary>
    /// Relation type registry used to validate membership relation descriptors. When omitted and the injected
    /// relation service is a concrete <see cref="RelationService"/>, its registry is used automatically.
    /// </summary>
    public RelationTypeRegistry? RelationTypes { get; init; }

    /// <summary>Optional attribute modifier store. Required when <see cref="ModifierContributions"/> is non-empty.</summary>
    public IModifierStore? ModifierStore { get; init; }

    /// <summary>Deterministic attribute contributions added on create/policy change and removed on dissolution.</summary>
    public IReadOnlyList<OrganizationModifierContribution> ModifierContributions { get; init; } =
        Array.Empty<OrganizationModifierContribution>();

    /// <summary>Optional rule scope index port. When omitted no rule index callbacks are made.</summary>
    public IOrganizationRuleScopePort? RuleScopePort { get; init; }

    /// <summary>Optional external reference checker; required when <see cref="ReferencePolicy"/> is not Allow.</summary>
    public IOrganizationReferenceChecker? ReferenceChecker { get; init; }

    /// <summary>
    /// Organization policy definitions used to resolve command <see cref="DefinitionRef"/> values. When omitted an
    /// empty internal registry is used and policies can be added via <c>OrganizationCommandHandler.RegisterPolicy</c>.
    /// </summary>
    public IReadOnlyList<OrganizationPolicy> Policies { get; init; } =
        Array.Empty<OrganizationPolicy>();

    /// <summary>Optional external organization policy provider consulted after the internal policy registry.</summary>
    public IOrganizationPolicyProvider? PolicyProvider { get; init; }

    /// <summary>Optional definition provider validating that policy definitions exist with a matching reference.</summary>
    public IDefinitionProvider? DefinitionProvider { get; init; }

    /// <summary>Optional logical time provider used when building modifier records; wall clock is never used.</summary>
    public IOrganizationTimeProvider? TimeProvider { get; init; }

    /// <summary>Policy applied when external references exist at dissolution start.</summary>
    public OrganizationReferenceRemovalPolicy ReferencePolicy { get; init; } = OrganizationReferenceRemovalPolicy.Allow;

    /// <summary>Terminal state reached after successful dissolution cleanup (Dissolved or Archived).</summary>
    public OrganizationState TerminalState { get; init; } = OrganizationState.Dissolved;
}

/// <summary>Deterministic helper building canonical <see cref="RuleScope"/> anchors for organizations.</summary>
public static class OrganizationRuleScopes
{
    public const string ScopeKeyPrefix = "gsr.organization:";

    /// <summary>Builds the canonical scope key for an organization anchor.</summary>
    public static string CreateScopeKey(ObjectRef organization)
    {
        string high = organization.Id.High.ToString("x16", CultureInfo.InvariantCulture);
        string low = organization.Id.Low.ToString("x16", CultureInfo.InvariantCulture);
        return string.Concat(ScopeKeyPrefix, organization.Kind.Value, ":", high, ":", low);
    }

    /// <summary>Creates a validated <see cref="RuleScopeKind.Organization"/> scope anchored at the organization.</summary>
    public static Result<RuleScope> CreateScope(ObjectRef organization)
    {
        if (!OrganizationContractValidation.IsValidObjectRef(organization))
        {
            return Result<RuleScope>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidRuleScope,
                "Organization scope anchor reference is incomplete or invalid."));
        }

        string scopeKey = CreateScopeKey(organization);
        RuleScope scope = new(RuleScopeKind.Organization, organization, scopeKey);
        Result<Unit> validation = ValidateScope(scope);
        if (!validation.IsSuccess)
        {
            return Result<RuleScope>.Failure(validation.Error);
        }

        return Result<RuleScope>.Success(scope);
    }

    /// <summary>Validates that a scope is an organization scope with the canonical anchor and scope key.</summary>
    public static Result<Unit> ValidateScope(RuleScope? scope)
    {
        if (scope is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidRuleScope,
                "Rule scope is null."));
        }

        if (scope.Kind != RuleScopeKind.Organization)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidRuleScope,
                $"Rule scope kind {(byte)scope.Kind} is not Organization."));
        }

        if (scope.Anchor is not { } anchor || !OrganizationContractValidation.IsValidObjectRef(anchor))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidRuleScope,
                "Organization rule scope requires a valid object anchor."));
        }

        string expectedKey = CreateScopeKey(anchor);
        if (!string.Equals(scope.ScopeKey, expectedKey, StringComparison.Ordinal))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidRuleScope,
                $"Organization rule scope key '{scope.ScopeKey}' does not match canonical key '{expectedKey}'."));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>Hand-written deterministic payload codec for organization member events.</summary>
public static class OrganizationEventPayloadCodec
{
    /// <summary>Encodes a <see cref="OrganizationMemberAdded"/> payload.</summary>
    public static Result<byte[]> EncodeMemberAdded(OrganizationMemberAdded? gameEvent)
    {
        if (gameEvent is null)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidEventPayload,
                "OrganizationMemberAdded event is null."));
        }

        return EncodeFields(gameEvent.Organization, gameEvent.Member, gameEvent.RelationVersion);
    }

    /// <summary>Encodes a <see cref="OrganizationMemberRemoved"/> payload.</summary>
    public static Result<byte[]> EncodeMemberRemoved(OrganizationMemberRemoved? gameEvent)
    {
        if (gameEvent is null)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidEventPayload,
                "OrganizationMemberRemoved event is null."));
        }

        return EncodeFields(gameEvent.Organization, gameEvent.Member, gameEvent.RelationVersion);
    }

    /// <summary>Decodes and validates a <see cref="OrganizationMemberAdded"/> payload.</summary>
    public static Result<OrganizationMemberAdded> DecodeMemberAdded(ReadOnlyMemory<byte> payload)
    {
        Result<DecodedEventFields> decoded = DecodeFields(payload);
        if (!decoded.IsSuccess)
        {
            return Result<OrganizationMemberAdded>.Failure(decoded.Error);
        }

        DecodedEventFields fields = decoded.Value;
        return Result<OrganizationMemberAdded>.Success(
            new OrganizationMemberAdded(fields.Organization, fields.Member, fields.RelationVersion));
    }

    /// <summary>Decodes and validates a <see cref="OrganizationMemberRemoved"/> payload.</summary>
    public static Result<OrganizationMemberRemoved> DecodeMemberRemoved(ReadOnlyMemory<byte> payload)
    {
        Result<DecodedEventFields> decoded = DecodeFields(payload);
        if (!decoded.IsSuccess)
        {
            return Result<OrganizationMemberRemoved>.Failure(decoded.Error);
        }

        DecodedEventFields fields = decoded.Value;
        return Result<OrganizationMemberRemoved>.Success(
            new OrganizationMemberRemoved(fields.Organization, fields.Member, fields.RelationVersion));
    }

    private static Result<byte[]> EncodeFields(ObjectRef organization, ObjectRef member, long relationVersion)
    {
        Result<Unit> validation = OrganizationContractValidation.ValidateMemberEventFields(
            organization,
            member,
            relationVersion);
        if (!validation.IsSuccess)
        {
            return Result<byte[]>.Failure(validation.Error);
        }

        try
        {
            OrganizationBinaryWriter writer = new();
            writer.WriteObjectRef(organization);
            writer.WriteObjectRef(member);
            writer.WriteInt64(relationVersion);
            return Result<byte[]>.Success(writer.ToArray());
        }
        catch (OrganizationBinaryFormatException exception)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidEventPayload,
                exception.Message));
        }
    }

    private static Result<DecodedEventFields> DecodeFields(ReadOnlyMemory<byte> payload)
    {
        try
        {
            OrganizationBinaryReader reader = new(payload);
            ObjectRef organization = reader.ReadObjectRef();
            ObjectRef member = reader.ReadObjectRef();
            long relationVersion = reader.ReadInt64();
            reader.EnsureEnd();
            Result<Unit> validation = OrganizationContractValidation.ValidateMemberEventFields(
                organization,
                member,
                relationVersion);
            if (!validation.IsSuccess)
            {
                return Result<DecodedEventFields>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    OrganizationErrorReasons.InvalidEventPayload,
                    validation.Error.Detail ?? validation.Error.Message));
            }

            return Result<DecodedEventFields>.Success(
                new DecodedEventFields(organization, member, relationVersion));
        }
        catch (OrganizationBinaryFormatException exception)
        {
            return Result<DecodedEventFields>.Failure(new GsrError(
                ErrorCode.CorruptData,
                OrganizationErrorReasons.InvalidEventPayload,
                exception.Message));
        }
    }

    private readonly record struct DecodedEventFields(
        ObjectRef Organization,
        ObjectRef Member,
        long RelationVersion);
}

/// <summary>Typed payload reader for <see cref="OrganizationMemberAdded"/>.</summary>
public sealed class OrganizationMemberAddedPayloadReader : IEventPayloadReader<OrganizationMemberAdded>
{
    public Result<OrganizationMemberAdded> Read(ReadOnlyMemory<byte> payload)
        => OrganizationEventPayloadCodec.DecodeMemberAdded(payload);
}

/// <summary>Typed payload reader for <see cref="OrganizationMemberRemoved"/>.</summary>
public sealed class OrganizationMemberRemovedPayloadReader : IEventPayloadReader<OrganizationMemberRemoved>
{
    public Result<OrganizationMemberRemoved> Read(ReadOnlyMemory<byte> payload)
        => OrganizationEventPayloadCodec.DecodeMemberRemoved(payload);
}

internal static class OrganizationContractValidation
{
    internal const int MaxIdentifierLength = 128;
    internal const int MaxMetadataLength = 128;
    internal const int MaxKeyLength = 256;

    internal static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidMetadataText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxMetadataLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsSurrogate(character))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidKeyText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxKeyLength)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsSurrogate(character))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidObjectRef(ObjectRef reference)
    {
        if (reference.World.IsEmpty || reference.Id.IsEmpty || string.IsNullOrWhiteSpace(reference.Kind.Value))
        {
            return false;
        }

        Result<ObjectKindId> canonical = ObjectKindId.Create(reference.Kind.Value);
        return canonical.IsSuccess &&
            string.Equals(canonical.Value.Value, reference.Kind.Value, StringComparison.Ordinal);
    }

    internal static bool IsSameRef(ObjectRef left, ObjectRef right)
    {
        return left.World == right.World &&
            left.Id == right.Id &&
            string.Equals(left.Kind.Value, right.Kind.Value, StringComparison.Ordinal);
    }

    internal static int CompareRefs(ObjectRef left, ObjectRef right)
    {
        int comparison = left.World.High.CompareTo(right.World.High);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.World.Low.CompareTo(right.World.Low);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        return left.Id.CompareTo(right.Id);
    }

    internal static bool IsValidDefinitionRef(DefinitionRef reference)
    {
        if (string.IsNullOrWhiteSpace(reference.Id.Namespace) ||
            string.IsNullOrWhiteSpace(reference.Id.Name) ||
            !reference.Version.IsValid ||
            string.IsNullOrWhiteSpace(reference.ContentHash) ||
            !string.Equals(reference.ContentHash, reference.ContentHash.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in reference.ContentHash)
        {
            if (char.IsControl(character))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsDefinedState(OrganizationState state)
        => state is OrganizationState.Active
            or OrganizationState.Closing
            or OrganizationState.Dissolved
            or OrganizationState.Archived;

    internal static bool IsTerminalState(OrganizationState state)
        => state is OrganizationState.Dissolved or OrganizationState.Archived;

    internal static bool IsDefinedCommandKind(OrganizationCommandKind kind)
        => kind is OrganizationCommandKind.Create
            or OrganizationCommandKind.SetPolicy
            or OrganizationCommandKind.Dissolve
            or OrganizationCommandKind.JoinMember
            or OrganizationCommandKind.RemoveMember;

    internal static bool IsDefinedReferencePolicy(OrganizationReferenceRemovalPolicy policy)
        => policy is OrganizationReferenceRemovalPolicy.Allow
            or OrganizationReferenceRemovalPolicy.Reject
            or OrganizationReferenceRemovalPolicy.Archive;

    internal static bool IsDefinedModifierOperation(ModifierOperation operation)
        => operation is ModifierOperation.FlatAdd
            or ModifierOperation.AdditivePercent
            or ModifierOperation.Multiplicative
            or ModifierOperation.Override
            or ModifierOperation.MinClamp
            or ModifierOperation.MaxClamp;

    internal static bool IsValidPolicySyntax(OrganizationPolicy? policy)
        => ValidatePolicySyntax(policy).IsSuccess;

    internal static Result<Unit> ValidatePolicySyntax(OrganizationPolicy? policy)
    {
        if (policy is null)
        {
            return Failure<Unit>(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidPolicy,
                "Organization policy is null.");
        }

        if (!IsValidDefinitionRef(policy.Definition))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidPolicyDefinition,
                "Organization policy definition reference is incomplete or invalid.");
        }

        if (!policy.MembershipRelation.IsValid)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidPolicy,
                $"Membership relation type identifier '{policy.MembershipRelation.Value}' is invalid.");
        }

        if (policy.MaximumMembers < 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidMaximumMembers,
                $"MaximumMembers must be zero (unlimited) or positive, got {policy.MaximumMembers}.");
        }

        if (!IsValidIdentifier(policy.StateSchema.Value))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidStateSchema,
                $"StateSchema identifier '{policy.StateSchema.Value}' is invalid.");
        }

        if (policy.StateSchemaVersion <= 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidStateSchemaVersion,
                $"StateSchemaVersion must be positive, got {policy.StateSchemaVersion}.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    internal static Result<Unit> ValidateCommandMetadata(
        CommandId commandId,
        SchemaId schema,
        int schemaVersion,
        SchemaId expectedSchema,
        IdempotencyKey idempotencyKey,
        CausalityId causality)
    {
        if (commandId.IsEmpty)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.EmptyCommandId,
                "Command identifier is empty.");
        }

        if (schema != expectedSchema || schemaVersion != OrganizationCommandSchemas.SchemaVersion)
        {
            return Failure<Unit>(
                ErrorCode.SchemaMismatch,
                OrganizationErrorReasons.CommandSchemaMismatch,
                $"Command schema '{schema.Value}' version {schemaVersion} does not match " +
                $"'{expectedSchema.Value}' version {OrganizationCommandSchemas.SchemaVersion}.");
        }

        if (!IsValidKeyText(idempotencyKey.Value))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.EmptyIdempotencyKey,
                "Command idempotency key is empty or invalid.");
        }

        if (causality.Value.IsEmpty)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.EmptyCausality,
                "Command causality identifier is empty.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    internal static Result<Unit> ValidateContext(in CommandContext context)
    {
        if (context is null)
        {
            return Failure<Unit>(
                ErrorCode.InvalidArgument,
                OrganizationErrorReasons.InvalidCommand,
                "CommandContext is null.");
        }

        if (context.WorldId.IsEmpty)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.EmptyWorld,
                "Command context world identifier is empty.");
        }

        if (context.Tick < 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidTick,
                string.Create(CultureInfo.InvariantCulture, $"Command context tick must be non-negative, got {context.Tick}."));
        }

        if (!IsValidMetadataText(context.IssuerId))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.EmptyIssuer,
                "Command context issuer identifier is empty or invalid.");
        }

        if (context.Causality.Value.IsEmpty)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.EmptyCausality,
                "Command context causality identifier is empty.");
        }

        if (!context.IsCommitAuthorized)
        {
            return Failure<Unit>(
                ErrorCode.PermissionDenied,
                OrganizationErrorReasons.PermissionDenied,
                "Command context is not authorized to commit.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    internal static Result<Unit> ValidateMemberEventFields(
        ObjectRef organization,
        ObjectRef member,
        long relationVersion)
    {
        if (!IsValidObjectRef(organization))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidEventPayload,
                "Event organization reference is incomplete or invalid.");
        }

        if (!IsValidObjectRef(member))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidEventPayload,
                "Event member reference is incomplete or invalid.");
        }

        if (organization.World != member.World)
        {
            return Failure<Unit>(
                ErrorCode.WrongWorld,
                OrganizationErrorReasons.InvalidEventPayload,
                "Event organization and member belong to different worlds.");
        }

        if (relationVersion < 1)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidEventPayload,
                $"Event relation version {relationVersion} must be positive.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    internal static Result<Unit> ValidateObjectRefArgument(ObjectRef reference, string description, string reason)
    {
        if (!IsValidObjectRef(reference))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                reason,
                $"{description} is incomplete or invalid.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    internal static Result<Unit> ValidateMemberModifier(ModifierRecord? modifier, ObjectRef organization)
    {
        if (modifier is null)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier record is null.");
        }

        if (modifier.Id.Value.IsEmpty)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier identifier is empty.");
        }

        if (!IsValidObjectRef(modifier.Target.Target) || !modifier.Target.Attribute.IsValid)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier target is invalid.");
        }

        if (!IsSameRef(modifier.Target.Target, organization))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier target object must be the organization itself.");
        }

        if (!IsDefinedModifierOperation(modifier.Operation))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                $"Owned modifier operation {(byte)modifier.Operation} is not defined.");
        }

        if (!IsValidIdentifier(modifier.StackingGroupId))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                $"Owned modifier stacking group '{modifier.StackingGroupId}' is invalid.");
        }

        if (modifier.Priority < 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                $"Owned modifier priority must be non-negative, got {modifier.Priority}.");
        }

        if (modifier.Version <= 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                $"Owned modifier version must be positive, got {modifier.Version}.");
        }

        if (modifier.Operation == ModifierOperation.Multiplicative && modifier.Amount.Raw < 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Multiplicative modifier amount must be non-negative.");
        }

        if (modifier.Source is not { } source || !IsSameRef(source, organization))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier source must be the organization.");
        }

        if (modifier.SourceDefinition is not { } sourceDefinition || !IsValidDefinitionRef(sourceDefinition))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier source definition is invalid.");
        }

        if (string.IsNullOrWhiteSpace(modifier.CreatedAt.Domain.Value))
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidModifierContribution,
                "Owned modifier creation time point has an empty time domain.");
        }

        if (modifier.ExpiresAt is { } expiresAt)
        {
            if (string.IsNullOrWhiteSpace(expiresAt.Domain.Value) ||
                !string.Equals(expiresAt.Domain.Value, modifier.CreatedAt.Domain.Value, StringComparison.Ordinal) ||
                expiresAt.Units <= modifier.CreatedAt.Units)
            {
                return Failure<Unit>(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidModifierContribution,
                    "Owned modifier expiration time point is invalid.");
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    internal static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
        => Result<T>.Failure(new GsrError(code, message, detail));

    internal static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(code, message, detail));

    internal static GsrError FormatError(GsrError error)
        => error.Code == ErrorCode.None
            ? new GsrError(ErrorCode.InternalError, OrganizationErrorReasons.CommandExecutionFailed, error.Message)
            : error;
}

internal sealed class OrganizationBinaryFormatException : Exception
{
    internal OrganizationBinaryFormatException(string message)
        : base(message)
    {
    }
}

internal sealed class OrganizationBinaryWriter
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly List<byte> _buffer = new();

    internal void WriteByte(byte value) => _buffer.Add(value);

    internal void WriteBool(bool value) => _buffer.Add(value ? (byte)1 : (byte)0);

    internal void WriteUInt16(ushort value)
    {
        byte[] bytes = new byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        _buffer.AddRange(bytes);
    }

    internal void WriteInt32(int value)
    {
        byte[] bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        _buffer.AddRange(bytes);
    }

    internal void WriteUInt32(uint value)
    {
        byte[] bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        _buffer.AddRange(bytes);
    }

    internal void WriteInt64(long value)
    {
        byte[] bytes = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        _buffer.AddRange(bytes);
    }

    internal void WriteUInt64(ulong value)
    {
        byte[] bytes = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        _buffer.AddRange(bytes);
    }

    internal void WriteString(string value)
    {
        if (value is null)
        {
            throw new OrganizationBinaryFormatException("Binary string value is null.");
        }

        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(value);
        }
        catch (EncoderFallbackException)
        {
            throw new OrganizationBinaryFormatException("Binary string contains invalid UTF-16 data.");
        }

        WriteInt32(bytes.Length);
        _buffer.AddRange(bytes);
    }

    internal void WriteBytes(ReadOnlyMemory<byte> value)
    {
        WriteInt32(value.Length);
        if (!value.IsEmpty)
        {
            _buffer.AddRange(value.ToArray());
        }
    }

    internal void WriteStableId(StableId id)
    {
        WriteUInt64(id.High);
        WriteUInt64(id.Low);
    }

    internal void WriteWorldId(WorldId id)
    {
        WriteUInt64(id.High);
        WriteUInt64(id.Low);
    }

    internal void WriteObjectRef(ObjectRef reference)
    {
        WriteWorldId(reference.World);
        WriteString(reference.Kind.Value);
        WriteStableId(reference.Id);
    }

    internal void WriteNullableObjectRef(ObjectRef? reference)
    {
        WriteBool(reference.HasValue);
        if (reference is { } value)
        {
            WriteObjectRef(value);
        }
    }

    internal void WriteDefinitionRef(DefinitionRef reference)
    {
        WriteString(reference.Id.Namespace);
        WriteString(reference.Id.Name);
        WriteInt32(reference.Version.Major);
        WriteInt32(reference.Version.Minor);
        WriteInt32(reference.Version.Patch);
        WriteString(reference.ContentHash);
    }

    internal void WriteNullableDefinitionRef(DefinitionRef? reference)
    {
        WriteBool(reference.HasValue);
        if (reference is { } value)
        {
            WriteDefinitionRef(value);
        }
    }

    internal void WriteTimePoint(TimePoint timePoint)
    {
        WriteString(timePoint.Domain.Value);
        WriteInt64(timePoint.Units);
    }

    internal byte[] ToArray() => _buffer.ToArray();
}

internal sealed class OrganizationBinaryReader
{
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ReadOnlyMemory<byte> _payload;
    private int _offset;

    internal OrganizationBinaryReader(ReadOnlyMemory<byte> payload)
    {
        _payload = payload;
    }

    internal int Remaining => _payload.Length - _offset;

    internal byte ReadByte()
    {
        Require(sizeof(byte));
        byte value = _payload.Span[_offset];
        _offset++;
        return value;
    }

    internal bool ReadBool()
    {
        byte value = ReadByte();
        return value switch
        {
            0 => false,
            1 => true,
            _ => throw new OrganizationBinaryFormatException($"Binary bool value {value} is invalid."),
        };
    }

    internal ushort ReadUInt16()
    {
        Require(sizeof(ushort));
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(_payload.Span.Slice(_offset, sizeof(ushort)));
        _offset += sizeof(ushort);
        return value;
    }

    internal int ReadInt32()
    {
        Require(sizeof(int));
        int value = BinaryPrimitives.ReadInt32LittleEndian(_payload.Span.Slice(_offset, sizeof(int)));
        _offset += sizeof(int);
        return value;
    }

    internal uint ReadUInt32()
    {
        Require(sizeof(uint));
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(_payload.Span.Slice(_offset, sizeof(uint)));
        _offset += sizeof(uint);
        return value;
    }

    internal long ReadInt64()
    {
        Require(sizeof(long));
        long value = BinaryPrimitives.ReadInt64LittleEndian(_payload.Span.Slice(_offset, sizeof(long)));
        _offset += sizeof(long);
        return value;
    }

    internal ulong ReadUInt64()
    {
        Require(sizeof(ulong));
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(_payload.Span.Slice(_offset, sizeof(ulong)));
        _offset += sizeof(ulong);
        return value;
    }

    internal string ReadString()
    {
        int length = ReadInt32();
        if (length < 0 || length > Remaining)
        {
            throw new OrganizationBinaryFormatException($"Binary string length {length} is invalid.");
        }

        if (length == 0)
        {
            return string.Empty;
        }

        byte[] bytes = _payload.Span.Slice(_offset, length).ToArray();
        _offset += length;
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new OrganizationBinaryFormatException("Binary string contains invalid UTF-8 data.");
        }
    }

    internal byte[] ReadBytes()
    {
        int length = ReadInt32();
        if (length < 0 || length > Remaining)
        {
            throw new OrganizationBinaryFormatException($"Binary byte length {length} is invalid.");
        }

        byte[] bytes = length == 0 ? Array.Empty<byte>() : _payload.Span.Slice(_offset, length).ToArray();
        _offset += length;
        return bytes;
    }

    internal StableId ReadStableId() => new(ReadUInt64(), ReadUInt64());

    internal WorldId ReadWorldId() => new(ReadUInt64(), ReadUInt64());

    internal ObjectRef ReadObjectRef()
    {
        WorldId world = ReadWorldId();
        string kind = ReadString();
        StableId id = ReadStableId();
        Result<ObjectKindId> createdKind = ObjectKindId.Create(kind);
        if (!createdKind.IsSuccess || !string.Equals(createdKind.Value.Value, kind, StringComparison.Ordinal))
        {
            throw new OrganizationBinaryFormatException("Binary object reference kind is invalid.");
        }

        Result<ObjectRef> created = ObjectRef.Create(world, createdKind.Value, id);
        if (!created.IsSuccess)
        {
            throw new OrganizationBinaryFormatException("Binary object reference is incomplete.");
        }

        return created.Value;
    }

    internal ObjectRef? ReadNullableObjectRef()
    {
        return ReadBool() ? ReadObjectRef() : null;
    }

    internal DefinitionRef ReadDefinitionRef()
    {
        string ns = ReadString();
        string name = ReadString();
        int major = ReadInt32();
        int minor = ReadInt32();
        int patch = ReadInt32();
        string hash = ReadString();
        Result<DefinitionId> created = DefinitionId.Create(ns, name);
        if (!created.IsSuccess ||
            !string.Equals(created.Value.Namespace, ns, StringComparison.Ordinal) ||
            !string.Equals(created.Value.Name, name, StringComparison.Ordinal))
        {
            throw new OrganizationBinaryFormatException("Binary definition identifier is invalid.");
        }

        DefinitionRef reference = new(created.Value, new DefinitionVersion(major, minor, patch), hash);
        if (!OrganizationContractValidation.IsValidDefinitionRef(reference))
        {
            throw new OrganizationBinaryFormatException("Binary definition reference is invalid.");
        }

        return reference;
    }

    internal DefinitionRef? ReadNullableDefinitionRef()
    {
        return ReadBool() ? ReadDefinitionRef() : null;
    }

    internal TimePoint ReadTimePoint()
    {
        string domain = ReadString();
        long units = ReadInt64();
        if (string.IsNullOrWhiteSpace(domain))
        {
            throw new OrganizationBinaryFormatException("Binary time point domain is empty.");
        }

        return new TimePoint(new TimeDomainId(domain), units);
    }

    internal void EnsureEnd()
    {
        if (Remaining != 0)
        {
            throw new OrganizationBinaryFormatException(
                string.Create(CultureInfo.InvariantCulture, $"Binary payload has {Remaining} trailing byte(s)."));
        }
    }

    private void Require(int count)
    {
        if (count < 0 || Remaining < count)
        {
            throw new OrganizationBinaryFormatException("Binary payload is truncated.");
        }
    }
}

