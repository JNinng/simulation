using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationMembershipTests
{
    [Fact]
    public void JoinMember_ValidOrganization_AddsRelationEdgeIncrementsVersionAndEmitsEvent()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            member,
            1,
            10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context(tick: 7));

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.NewVersion);
        EventEnvelope envelope = Assert.Single(result.Events);
        Assert.Equal(new Gsr.Abstractions.Messages.EventTypeId(OrganizationEventSchemas.MemberAddedTypeIdValue), envelope.Type);
        Assert.Equal(organization, envelope.Source);
        Assert.Equal(7, envelope.SimulationTick);
        Result<OrganizationMemberAdded> decoded =
            OrganizationEventPayloadCodec.DecodeMemberAdded(envelope.Payload);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(new OrganizationMemberAdded(organization, member, 1), decoded.Value);

        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.True(snapshot.IsSuccess);
        Assert.Equal(2, snapshot.Value.Version);
        Assert.Equal(OrganizationState.Active, snapshot.Value.State);

        IReadOnlyList<RelationEdge> outgoing =
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation);
        Assert.Contains(outgoing, edge => edge.Target == member && edge.Version == 1);
        Assert.Single(
            fixture.InnerRelations.QueryIncoming(member, OrganizationTestSupport.MembershipRelation),
            edge => edge.Source == organization);
        Assert.True(fixture.InnerRelations.ValidateIndexConsistency().IsSuccess);

        OrganizationCommittedEvents drained = fixture.Handler.DrainCommittedEvents();
        Assert.Equal(new[] { member }, drained.MemberAdded.Select(gameEvent => gameEvent.Member).ToArray());
        Assert.Equal(new long[] { 1 }, drained.MemberAdded.Select(gameEvent => gameEvent.RelationVersion).ToArray());
        Assert.Single(drained.Envelopes);
    }

    [Fact]
    public void JoinMember_DuplicateMember_IsNoOpWithoutEdgeOrEventOrVersionChange()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        JoinOrganizationMemberCommand first = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        AssertAccepted(fixture.Handler.Handle(in first, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand duplicate = OrganizationTestSupport.JoinCommand(organization, member, 2, 11);

        CommandResult result = fixture.Handler.Handle(in duplicate, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.NewVersion);
        Assert.Empty(result.Events);
        Assert.Equal(
            2,
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
        Assert.Equal(2, fixture.Handler.Get(organization).Value.Version);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void JoinMember_MaximumMembersReached_ReturnsDomainRejectedWithoutMutation()
    {
        OrganizationFixture fixture = new(maximumMembers: 1);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        AssertAcceptedCreate(fixture, organization, founder);
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.MemberLimitReached);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void JoinMember_SelfJoinWhenPolicyDisallows_ReturnsDomainRejected()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(organization, organization, 1, 10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.SelfJoinNotAllowed);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.DoesNotContain(
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation),
            edge => edge.Target == organization);
    }

    [Fact]
    public void JoinMember_MemberInDifferentWorld_ReturnsWrongWorld()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3, OrganizationTestSupport.OtherWorld),
            1,
            10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.WrongWorld,
            OrganizationErrorReasons.MemberWorldMismatch);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void JoinMember_ExpectedVersionMismatch_ReturnsConcurrencyConflict()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            2,
            10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            OrganizationErrorReasons.ExpectedVersionMismatch);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void RemoveMember_ExpectedVersionMismatch_ReturnsConcurrencyConflict()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        AssertAccepted(fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        RemoveOrganizationMemberCommand command = OrganizationTestSupport.RemoveCommand(organization, member, 1, 20);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            OrganizationErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(2, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(
            2,
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
    }

    [Fact]
    public void JoinMember_ClosingOrganization_ReturnsInvalidState()
    {
        OrganizationFixture fixture = CreateClosingFixture(out ObjectRef organization);
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            2,
            10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.InvalidState,
            OrganizationErrorReasons.InvalidState);
        Assert.Equal(OrganizationState.Closing, fixture.Handler.Get(organization).Value.State);
    }

    [Fact]
    public void JoinMember_RelationAddFailure_LeavesOrganizationAndEventsUnchanged()
    {
        OrganizationFixture fixture = new(wrapRelations: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        fixture.RelationWrapper!.AddFailure = new GsrError(ErrorCode.DomainRejected, "RelationAddFailed");
        fixture.RelationWrapper.AddFailuresRemaining = 1;
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            10);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "RelationAddFailed");
        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.True(snapshot.IsSuccess);
        Assert.Equal(1, snapshot.Value.Version);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void RemoveMember_ValidMember_RemovesRelationAndEmitsEventWithRelationVersion()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        AssertAccepted(fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        RemoveOrganizationMemberCommand command = OrganizationTestSupport.RemoveCommand(
            organization,
            member,
            2,
            20);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context(tick: 8));

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.NewVersion);
        EventEnvelope envelope = Assert.Single(result.Events);
        Result<OrganizationMemberRemoved> decoded =
            OrganizationEventPayloadCodec.DecodeMemberRemoved(envelope.Payload);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(new OrganizationMemberRemoved(organization, member, 1), decoded.Value);
        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.Equal(3, snapshot.Value.Version);
        Assert.DoesNotContain(
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation),
            edge => edge.Target == member);
        Assert.Empty(fixture.InnerRelations.QueryIncoming(member, OrganizationTestSupport.MembershipRelation));
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.True(fixture.InnerRelations.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void RemoveMember_RelationEdgeVersionAdvanced_EventCarriesEdgeVersion()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        AssertAccepted(fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));
        RelationEdge edge = Assert.Single(
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation),
            candidate => candidate.Target == member);
        RelationEdge updated = edge with { Attributes = new ReadOnlyMemory<byte>(new byte[] { 9 }) };
        Assert.True(fixture.InnerRelations.Update(updated, expectedVersion: 1).IsSuccess);
        _ = fixture.Handler.DrainCommittedEvents();
        RemoveOrganizationMemberCommand command = OrganizationTestSupport.RemoveCommand(
            organization,
            member,
            2,
            20);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Result<OrganizationMemberRemoved> decoded =
            OrganizationEventPayloadCodec.DecodeMemberRemoved(Assert.Single(result.Events).Payload);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(2, decoded.Value.RelationVersion);
    }

    [Fact]
    public void RemoveMember_NotAMember_ReturnsNotFoundWithoutMutation()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        RemoveOrganizationMemberCommand command = OrganizationTestSupport.RemoveCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            20);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.NotFound,
            OrganizationErrorReasons.MemberNotFound);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void RemoveMember_SameCommandReplay_ReturnsOriginalEventWithoutSecondRemoval()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        AssertAccepted(fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));
        RemoveOrganizationMemberCommand command = OrganizationTestSupport.RemoveCommand(organization, member, 2, 20);
        CommandResult first = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(first);
        _ = fixture.Handler.DrainCommittedEvents();

        CommandResult replay = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(replay);
        Assert.Equal(first.NewVersion, replay.NewVersion);
        Assert.Equal(first.Events[0].Id, replay.Events[0].Id);
        Assert.Equal(first.Events[0].Payload.ToArray(), replay.Events[0].Payload.ToArray());
        Assert.Equal(3, fixture.Handler.Get(organization).Value.Version);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void RemoveMember_NewCommandForAlreadyRemovedMember_ReturnsNotFound()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        AssertAccepted(fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));
        RemoveOrganizationMemberCommand remove = OrganizationTestSupport.RemoveCommand(organization, member, 2, 20);
        AssertAccepted(fixture.Handler.Handle(in remove, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        RemoveOrganizationMemberCommand duplicate = OrganizationTestSupport.RemoveCommand(organization, member, 3, 21);

        CommandResult result = fixture.Handler.Handle(in duplicate, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.NotFound,
            OrganizationErrorReasons.MemberNotFound);
        Assert.Equal(3, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void RemoveMember_ClosingOrganization_ReturnsInvalidState()
    {
        OrganizationFixture fixture = CreateClosingFixture(out ObjectRef organization);
        RemoveOrganizationMemberCommand command = OrganizationTestSupport.RemoveCommand(
            organization,
            OrganizationTestSupport.Member(2),
            2,
            20);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.InvalidState,
            OrganizationErrorReasons.InvalidState);
    }

    [Fact]
    public void SetPolicy_ClosingOrganization_ReturnsInvalidState()
    {
        OrganizationFixture fixture = CreateClosingFixture(out ObjectRef organization);
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            fixture.Definition,
            2,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.InvalidState,
            OrganizationErrorReasons.InvalidState);
        Assert.Equal(OrganizationState.Closing, fixture.Handler.Get(organization).Value.State);
    }

    [Fact]
    public void Membership_MultipleJoinsAndRemoves_KeepBidirectionalQueriesConsistent()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef memberA = OrganizationTestSupport.Member(3);
        ObjectRef memberB = OrganizationTestSupport.Member(4);
        AssertAcceptedCreate(fixture, organization, founder);
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, memberA, 1, 10),
            OrganizationTestSupport.Context()));
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, memberB, 2, 11),
            OrganizationTestSupport.Context()));
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.RemoveCommand(organization, memberA, 3, 12),
            OrganizationTestSupport.Context()));

        IReadOnlyList<RelationEdge> outgoing =
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation);
        Assert.Equal(2, outgoing.Count);
        Assert.Equal(new[] { founder, memberB }, outgoing.Select(edge => edge.Target).OrderBy(reference => reference.Id).ToArray());
        Assert.Empty(fixture.InnerRelations.QueryIncoming(memberA, OrganizationTestSupport.MembershipRelation));
        Assert.Single(fixture.InnerRelations.QueryIncoming(memberB, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(4, fixture.Handler.Get(organization).Value.Version);
        Assert.True(fixture.InnerRelations.ValidateIndexConsistency().IsSuccess);
    }

    private static void AssertAcceptedCreate(OrganizationFixture fixture, ObjectRef organization, ObjectRef founder)
    {
        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(result);
    }

    private static void AssertAccepted(CommandResult result) => OrganizationTestSupport.AssertAccepted(result);

    private static OrganizationFixture CreateClosingFixture(out ObjectRef organization)
    {
        OrganizationFixture fixture = new(wrapRelations: true);
        organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        fixture.RelationWrapper!.RemoveFailure = new GsrError(ErrorCode.DomainRejected, "RelationRemoveFailed");
        fixture.RelationWrapper.RemoveFailuresRemaining = 1;
        CommandResult dissolve = fixture.Handler.Handle(
            OrganizationTestSupport.DissolveCommand(organization, 1, 99),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertRejected(dissolve, ErrorCode.DomainRejected, "RelationRemoveFailed");
        Assert.Equal(OrganizationState.Closing, fixture.Handler.Get(organization).Value.State);
        Assert.Equal(2, fixture.Handler.Get(organization).Value.Version);
        return fixture;
    }
}
