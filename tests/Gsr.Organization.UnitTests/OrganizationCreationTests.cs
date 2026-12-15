using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationCreationTests
{
    [Fact]
    public void Create_ValidCommand_CommitsActiveOrganizationAndFounderMembership()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization(1);
        ObjectRef founder = OrganizationTestSupport.Member(2);
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder,
            10);
        CommandContext context = OrganizationTestSupport.Context(tick: 5);

        CommandResult result = fixture.Handler.Handle(in command, in context);

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(1, result.NewVersion);
        EventEnvelope envelope = Assert.Single(result.Events);
        Assert.Equal(new EventTypeId(OrganizationEventSchemas.MemberAddedTypeIdValue), envelope.Type);
        Assert.Equal(OrganizationEventSchemas.MemberAdded, envelope.Schema);
        Assert.Equal(OrganizationEventSchemas.MemberEventSchemaVersion, envelope.SchemaVersion);
        Assert.Equal(OrganizationTestSupport.World, envelope.World);
        Assert.Equal(5, envelope.SimulationTick);
        Assert.Equal(OrganizationEventSchemas.SimulationTickTimeDomain, envelope.TimeDomain);
        Assert.Equal(5, envelope.DomainTimestamp);
        Assert.Equal(organization, envelope.Source);
        Assert.Equal(command.Causality, envelope.Causality);
        Assert.Null(envelope.ParentEvent);
        Assert.Equal((ushort)0, envelope.CausalDepth);
        Assert.Equal(0U, envelope.Sequence);
        Assert.False(envelope.Id.Value.IsEmpty);
        Result<OrganizationMemberAdded> decoded =
            OrganizationEventPayloadCodec.DecodeMemberAdded(envelope.Payload);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(new OrganizationMemberAdded(organization, founder, 1), decoded.Value);

        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.True(snapshot.IsSuccess, snapshot.Error.Message);
        Assert.Equal(organization, snapshot.Value.Organization);
        Assert.Equal(fixture.Definition, snapshot.Value.Policy);
        Assert.Equal(OrganizationState.Active, snapshot.Value.State);
        Assert.Equal(1, snapshot.Value.Version);
        Assert.Equal(1, snapshot.Value.StateSchemaVersion);
        Assert.True(snapshot.Value.StatePayload.IsEmpty);

        IReadOnlyList<RelationEdge> outgoing =
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation);
        RelationEdge edge = Assert.Single(outgoing);
        Assert.Equal(organization, edge.Source);
        Assert.Equal(founder, edge.Target);
        Assert.Equal(OrganizationTestSupport.MembershipRelation, edge.Type);
        Assert.Equal(1, edge.Version);
        Assert.Single(fixture.InnerRelations.QueryIncoming(founder, OrganizationTestSupport.MembershipRelation));
        Assert.True(fixture.InnerRelations.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Create_WithModifierContribution_AddsDeterministicOwnedModifierAtInjectedTime()
    {
        OrganizationFixture first = new(withModifiers: true);
        first.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 42);
        OrganizationFixture second = new(withModifiers: true);
        second.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 42);
        ObjectRef organization = OrganizationTestSupport.Organization(1);
        ObjectRef founder = OrganizationTestSupport.Member(2);
        CreateOrganizationCommand firstCommand = OrganizationTestSupport.CreateCommand(
            organization,
            first.Definition,
            founder,
            1);
        CreateOrganizationCommand secondCommand = OrganizationTestSupport.CreateCommand(
            organization,
            second.Definition,
            founder,
            1);
        CommandContext context = OrganizationTestSupport.Context();

        CommandResult firstResult = first.Handler.Handle(in firstCommand, in context);
        CommandResult secondResult = second.Handler.Handle(in secondCommand, in context);

        OrganizationTestSupport.AssertAccepted(firstResult);
        OrganizationTestSupport.AssertAccepted(secondResult);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord firstModifier = Assert.Single(first.ModifierStore.GetFor(key));
        ModifierRecord secondModifier = Assert.Single(second.ModifierStore.GetFor(key));
        Assert.Equal(firstModifier.Id, secondModifier.Id);
        Assert.Equal(firstModifier.Id, firstModifier.Id);
        Assert.Equal(organization, firstModifier.Source);
        Assert.Equal(first.Definition, firstModifier.SourceDefinition);
        Assert.Equal(organization, firstModifier.Target.Target);
        Assert.Equal(new AttributeId(OrganizationTestSupport.AttributeValue), firstModifier.Target.Attribute);
        Assert.Equal(ModifierOperation.FlatAdd, firstModifier.Operation);
        Assert.Equal(Fixed64.FromInt64(5), firstModifier.Amount);
        Assert.Equal(new TimePoint(OrganizationTestSupport.ClockDomain, 42), firstModifier.CreatedAt);
        Assert.Null(firstModifier.ExpiresAt);
        Assert.True(firstModifier.IsActive);
        Assert.Equal(1, firstModifier.Version);
    }

    [Fact]
    public void Create_EmptyDefinitionReference_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            default,
            founder);
        CommandContext context = OrganizationTestSupport.Context();

        CommandResult result = fixture.Handler.Handle(in command, in context);

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidPolicyDefinition);
        AssertFailureState(fixture, organization);
    }

    [Fact]
    public void Create_UnknownPolicyDefinition_ReturnsNotFound()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            OrganizationTestSupport.Definition("missing", "hash-missing"),
            founder);
        CommandContext context = OrganizationTestSupport.Context();

        CommandResult result = fixture.Handler.Handle(in command, in context);

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.NotFound,
            OrganizationErrorReasons.PolicyDefinitionNotFound);
        AssertFailureState(fixture, organization);
    }

    [Fact]
    public void Create_DefinitionProviderMissingDefinition_ReturnsFailureWithoutMutation()
    {
        OrganizationFixture fixture = new();
        Assert.True(fixture.DefinitionProvider.Remove(fixture.Definition).IsSuccess);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder);
        CommandContext context = OrganizationTestSupport.Context();

        CommandResult result = fixture.Handler.Handle(in command, in context);

        OrganizationTestSupport.AssertRejected(result, ErrorCode.NotFound, "DefinitionNotFound");
        AssertFailureState(fixture, organization);
        Assert.Empty(fixture.ScopePort.Calls);
    }

    [Fact]
    public void Create_UnregisteredMembershipRelation_ReturnsValidationFailed()
    {
        DefinitionRef definition = OrganizationTestSupport.Definition("missing-relation");
        OrganizationPolicy policy = OrganizationTestSupport.Policy(
            definition,
            membershipRelation: new RelationTypeId("gsr.organization.missing-relation"));
        OrganizationFixture fixture = new(policyOverride: policy);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                OrganizationTestSupport.Organization(),
                fixture.Definition,
                OrganizationTestSupport.Member()),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.MembershipRelationNotRegistered);
    }

    [Fact]
    public void Create_OneToOneMembershipRelation_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new(multiplicity: RelationMultiplicity.OneToOne);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                OrganizationTestSupport.Organization(),
                fixture.Definition,
                OrganizationTestSupport.Member()),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.MembershipRelationMultiplicityUnsupported);
    }

    [Fact]
    public void Create_SourceKindDisallowsOrganization_ReturnsValidationFailed()
    {
        RelationTypeRegistry registry = OrganizationTestSupport.Registry(
            sourceKinds: ObjectKindId.Create(OrganizationTestSupport.MemberKind).Value);
        RelationService relations = new(registry);
        OrganizationFixture fixture = new(
            registryOverride: registry,
            relationServiceOverride: relations);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                OrganizationTestSupport.Organization(),
                fixture.Definition,
                OrganizationTestSupport.Member()),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.MembershipRelationSourceKindNotAllowed);
    }

    [Fact]
    public void Create_TargetKindDisallowsFounder_ReturnsDomainRejected()
    {
        ObjectKindId organizationKind = ObjectKindId.Create(OrganizationTestSupport.OrganizationKind).Value;
        ObjectKindId memberKind = ObjectKindId.Create(OrganizationTestSupport.MemberKind).Value;
        RelationTypeRegistry registry = new();
        Result<RelationEndpointKindRule> sourceRule = RelationEndpointKindRule.Create(false, [organizationKind]);
        Result<RelationEndpointKindRule> targetRule = RelationEndpointKindRule.Create(false, [memberKind]);
        Assert.True(sourceRule.IsSuccess);
        Assert.True(targetRule.IsSuccess);
        RelationTypeDescriptor descriptor = new(
            OrganizationTestSupport.MembershipRelation,
            RelationMultiplicity.ManyToMany,
            RelationUniqueKeyKind.None,
            sourceRule.Value,
            targetRule.Value,
            new SchemaId("gsr.organization.membership.attributes"),
            1,
            RelationEndpointDeletePolicy.Cascade,
            false);
        Assert.True(registry.Register(descriptor).IsSuccess);
        RelationService relations = new(registry);
        OrganizationFixture fixture = new(
            registryOverride: registry,
            relationServiceOverride: relations);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Ref("gsr.other", 7);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.EndpointKindNotAllowed);
        AssertFailureState(fixture, organization);
    }

    [Fact]
    public void Create_AllowSelfJoinWithoutRelationSelfEdge_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new(allowSelfEdge: false, allowSelfJoin: true);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                OrganizationTestSupport.Organization(),
                fixture.Definition,
                OrganizationTestSupport.Member()),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.SelfJoinPolicyInconsistent);
    }

    [Fact]
    public void Create_FounderSelfJoinWhenPolicyDisallows_ReturnsDomainRejected()
    {
        OrganizationFixture fixture = new(allowSelfEdge: true, allowSelfJoin: false);
        ObjectRef organization = OrganizationTestSupport.Organization();

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, organization),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.SelfJoinNotAllowed);
        AssertFailureState(fixture, organization);
    }

    [Fact]
    public void Create_FounderSelfJoinWhenPolicyAllows_CommitsSelfMembershipEdge()
    {
        OrganizationFixture fixture = new(allowSelfEdge: true, allowSelfJoin: true);
        ObjectRef organization = OrganizationTestSupport.Organization();

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, organization),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        IReadOnlyList<RelationEdge> outgoing =
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation);
        RelationEdge edge = Assert.Single(outgoing);
        Assert.Equal(organization, edge.Target);
        Assert.Equal(organization, edge.Source);
    }

    [Fact]
    public void Create_InvalidFounderReference_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                OrganizationTestSupport.Organization(),
                fixture.Definition,
                default),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidFounderReference);
    }

    [Fact]
    public void Create_FounderInDifferentWorld_ReturnsWrongWorld()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(world: OrganizationTestSupport.OtherWorld);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.WrongWorld,
            OrganizationErrorReasons.FounderWorldMismatch);
        AssertFailureState(fixture, organization);
    }

    [Fact]
    public void Create_OrganizationInDifferentWorldFromContext_ReturnsWrongWorld()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                organization,
                fixture.Definition,
                OrganizationTestSupport.Member()),
            OrganizationTestSupport.Context(world: OrganizationTestSupport.OtherWorld));

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.WrongWorld,
            OrganizationErrorReasons.OrganizationWorldMismatch);
        AssertFailureState(fixture, organization);
    }

    [Fact]
    public void Create_DuplicateOrganization_ReturnsDuplicateIdentityWithoutExtraEdgeOrEvent()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CommandResult first = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder, 1),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(first);
        _ = fixture.Handler.DrainCommittedEvents();
        CommandResult second = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder, 2),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            second,
            ErrorCode.DuplicateIdentity,
            OrganizationErrorReasons.OrganizationAlreadyExists);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void Create_MaximumMembersOne_AllowsFounderAsInitialMember()
    {
        OrganizationFixture fixture = new(maximumMembers: 1);

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                OrganizationTestSupport.Organization(),
                fixture.Definition,
                OrganizationTestSupport.Member()),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(1, result.NewVersion);
    }

    [Fact]
    public void Create_WithScopePort_NotifiesCreatedChangeAndIndexesOrganization()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
        OrganizationScopeChange change = Assert.Single(fixture.ScopePort.ScopeChanges);
        Assert.Equal(OrganizationScopeChangeKind.Created, change.Kind);
        Assert.Equal(organization, change.Organization);
        Assert.Equal(fixture.Policy, change.Policy);
        Assert.Equal(OrganizationState.Active, change.State);
        Assert.Equal(1, change.Version);
        Assert.Equal(command.Causality, change.Causality);
        Assert.True(fixture.ScopePort.IndexedScopes.ContainsKey(organization));
    }

    [Fact]
    public void Create_WithFailedScopeApply_RollsBackModifiersAndAllowsRetry()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        fixture.ScopePort.ApplyFailuresRemaining = 1;
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "ScopeApplyFailed");
        AssertFailureState(fixture, organization);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Empty(fixture.ModifierStore.GetFor(key));
        Assert.Contains("Remove", fixture.ModifierStore.Calls);
        CommandResult retried = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.True(fixture.Handler.Get(organization).IsSuccess);
    }

    [Fact]
    public void Create_WithFailedRelationAdd_RollsBackScopeAndModifiersAndAllowsRetry()
    {
        OrganizationFixture fixture = new(withModifiers: true, wrapRelations: true);
        fixture.RelationWrapper!.AddFailure = new GsrError(ErrorCode.DomainRejected, "RelationAddFailed");
        fixture.RelationWrapper.AddFailuresRemaining = 1;
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "RelationAddFailed");
        AssertFailureState(fixture, organization);
        Assert.Equal(["Apply:Created", "Cleanup"], fixture.ScopePort.Calls);
        Assert.Empty(fixture.ScopePort.IndexedScopes);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Empty(fixture.ModifierStore.GetFor(key));
        CommandResult retried = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
    }

    private static void AssertFailureState(OrganizationFixture fixture, ObjectRef organization)
    {
        OrganizationTestSupport.AssertFailure(
            fixture.Handler.Get(organization),
            ErrorCode.NotFound,
            OrganizationErrorReasons.OrganizationNotFound);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }
}
