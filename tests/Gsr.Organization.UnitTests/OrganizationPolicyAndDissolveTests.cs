using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationPolicyAndDissolveTests
{
    [Fact]
    public void SetPolicy_ValidNewPolicy_IncrementsVersionUpdatesModifiersAndNotifiesScope()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        fixture.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 100);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord oldModifier = Assert.Single(fixture.ModifierStore.GetFor(key));
        fixture.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 200);
        OrganizationPolicy newPolicy = RegisterPolicy(
            fixture,
            "policy-b",
            "hash-b",
            maximumMembers: 10,
            stateSchema: "gsr.organization.state.v2",
            stateSchemaVersion: 2);
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            newPolicy.Definition,
            1,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context(tick: 6));

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.NewVersion);
        Assert.Empty(result.Events);
        Result<OrganizationPolicy> policy = fixture.Handler.GetPolicy(organization);
        Assert.True(policy.IsSuccess);
        Assert.Equal(newPolicy, policy.Value);
        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.Equal(newPolicy.Definition, snapshot.Value.Policy);
        Assert.Equal(2, snapshot.Value.Version);
        Assert.Equal(2, snapshot.Value.StateSchemaVersion);
        ModifierRecord newModifier = Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.NotEqual(oldModifier.Id, newModifier.Id);
        Assert.Equal(newPolicy.Definition, newModifier.SourceDefinition);
        Assert.Equal(new TimePoint(OrganizationTestSupport.ClockDomain, 200), newModifier.CreatedAt);
        Assert.Equal(["Apply:Created", "Apply:PolicyChanged"], fixture.ScopePort.Calls);
        Assert.Equal(newPolicy, fixture.ScopePort.IndexedScopes[organization].Policy);
        Assert.Equal(2, fixture.ScopePort.IndexedScopes[organization].Version);
    }

    [Fact]
    public void SetPolicy_IdenticalPolicy_KeepsExistingModifierIdentityAndTimestamp()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        fixture.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 100);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord original = Assert.Single(fixture.ModifierStore.GetFor(key));
        fixture.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 200);
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            fixture.Definition,
            1,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.NewVersion);
        ModifierRecord current = Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.Equal(original.Id, current.Id);
        Assert.Equal(original.CreatedAt, current.CreatedAt);
        Assert.Equal(["Apply:Created", "Apply:PolicyChanged"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void SetPolicy_ExpectedVersionMismatch_ReturnsConcurrencyConflictWithoutChange()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            fixture.Definition,
            2,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            OrganizationErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(fixture.Policy, fixture.Handler.GetPolicy(organization).Value);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void SetPolicy_ModifierAddFailure_KeepsOldPolicyAndModifiers()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord original = Assert.Single(fixture.ModifierStore.GetFor(key));
        OrganizationPolicy newPolicy = RegisterPolicy(fixture, "policy-add-fail", "hash-add-fail");
        fixture.ModifierStore.AddFailure = new GsrError(ErrorCode.DomainRejected, "ModifierAddFailed");
        fixture.ModifierStore.AddFailuresRemaining = 1;
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            newPolicy.Definition,
            1,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "ModifierAddFailed");
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(fixture.Policy, fixture.Handler.GetPolicy(organization).Value);
        Assert.Equal(original.Id, Assert.Single(fixture.ModifierStore.GetFor(key)).Id);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void SetPolicy_ModifierRemoveFailure_RollsBackNewModifierAndKeepsOldPolicy()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord original = Assert.Single(fixture.ModifierStore.GetFor(key));
        OrganizationPolicy newPolicy = RegisterPolicy(fixture, "policy-remove-fail", "hash-remove-fail");
        fixture.ModifierStore.RemoveFailure = new GsrError(ErrorCode.DomainRejected, "ModifierRemoveFailed");
        fixture.ModifierStore.RemoveFailuresRemaining = 1;
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            newPolicy.Definition,
            1,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "ModifierRemoveFailed");
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(fixture.Policy, fixture.Handler.GetPolicy(organization).Value);
        ModifierRecord remaining = Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.Equal(original.Id, remaining.Id);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void SetPolicy_MaximumBelowCurrentMemberCount_ReturnsDomainRejected()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, OrganizationTestSupport.Member(3), 1, 10),
            OrganizationTestSupport.Context()));
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, OrganizationTestSupport.Member(4), 2, 11),
            OrganizationTestSupport.Context()));
        OrganizationPolicy limited = RegisterPolicy(fixture, "policy-limited", "hash-limited", maximumMembers: 1);
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            limited.Definition,
            3,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.MemberLimitReducedBelowCurrent);
        Assert.Equal(3, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(fixture.Policy, fixture.Handler.GetPolicy(organization).Value);
    }

    [Fact]
    public void SetPolicy_ChangeMembershipRelationWithExistingMembers_ReturnsDomainRejected()
    {
        OrganizationFixture fixture = new();
        RelationTypeId secondRelation = RegisterSecondRelationType(fixture);
        OrganizationPolicy changed = RegisterPolicy(
            fixture,
            "policy-relation-change",
            "hash-relation-change",
            membershipRelation: secondRelation);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            changed.Definition,
            1,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.MembershipRelationChangeBlocked);
        Assert.Equal(fixture.Policy, fixture.Handler.GetPolicy(organization).Value);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void SetPolicy_ChangeMembershipRelationWithNoMembers_Succeeds()
    {
        OrganizationFixture fixture = new();
        RelationTypeId secondRelation = RegisterSecondRelationType(fixture);
        OrganizationPolicy changed = RegisterPolicy(
            fixture,
            "policy-relation-change-empty",
            "hash-relation-change-empty",
            membershipRelation: secondRelation);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        AssertAcceptedCreate(fixture, organization, founder);
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.RemoveCommand(organization, founder, 1, 20),
            OrganizationTestSupport.Context()));
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            changed.Definition,
            2,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.NewVersion);
        Assert.Equal(secondRelation, fixture.Handler.GetPolicy(organization).Value.MembershipRelation);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, secondRelation));
    }

    [Fact]
    public void SetPolicy_TerminalOrganization_ReturnsInvalidState()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        DissolveOrganizationCommand dissolve = OrganizationTestSupport.DissolveCommand(organization, 1, 40);
        AssertAccepted(fixture.Handler.Handle(in dissolve, OrganizationTestSupport.Context()));
        long terminalVersion = fixture.Handler.Get(organization).Value.Version;
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            fixture.Definition,
            terminalVersion,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.InvalidState,
            OrganizationErrorReasons.InvalidState);
    }

    [Fact]
    public void Dissolve_ActiveOrganization_CleansMembersModifiersScopeAndEmitsRemovedEventsInEdgeOrder()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, member, 1, 10),
            OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        RelationEdge[] expectedEdges =
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation)
                .OrderBy(edge => edge.Id, RelationEdgeIdComparer.Instance)
                .ToArray();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 2, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context(tick: 12));

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(4, result.NewVersion);
        Assert.Equal(2, result.Events.Count);
        for (int index = 0; index < expectedEdges.Length; index++)
        {
            Result<OrganizationMemberRemoved> decoded =
                OrganizationEventPayloadCodec.DecodeMemberRemoved(result.Events[index].Payload);
            Assert.True(decoded.IsSuccess);
            Assert.Equal(expectedEdges[index].Target, decoded.Value.Member);
            Assert.Equal(1, decoded.Value.RelationVersion);
        }

        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.True(snapshot.IsSuccess);
        Assert.Equal(OrganizationState.Dissolved, snapshot.Value.State);
        Assert.Equal(4, snapshot.Value.Version);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.InnerRelations.QueryIncoming(founder, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.InnerRelations.QueryIncoming(member, OrganizationTestSupport.MembershipRelation));
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Empty(fixture.ModifierStore.GetFor(key));
        Assert.Equal(["Apply:Created", "Cleanup", "Apply:Dissolved"], fixture.ScopePort.Calls);
        Assert.Single(fixture.ScopePort.Cleanups);
        Assert.Equal(3, fixture.ScopePort.Cleanups[0].OrganizationVersion);
        Assert.Empty(fixture.ScopePort.IndexedScopes);
        Assert.True(fixture.Handler.GetDiagnostic(organization).IsSuccess);
        Assert.Null(fixture.Handler.GetDiagnostic(organization).Value);
        OrganizationCommittedEvents drained = fixture.Handler.DrainCommittedEvents();
        Assert.Equal(2, drained.MemberRemoved.Count);
        Assert.Equal(2, drained.Envelopes.Count);
    }

    [Fact]
    public void Dissolve_SameCommandReplay_ReturnsOriginalResultWithoutRepeatingCleanup()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);
        CommandResult first = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(first);
        ScopePortCallCounts scopeCounts = CountScopeCalls(fixture);
        int modifierCallCount = fixture.ModifierStore.Calls.Count;

        CommandResult replay = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(replay);
        Assert.Equal(first.NewVersion, replay.NewVersion);
        Assert.Equal(first.Events.Count, replay.Events.Count);
        Assert.Equal(first.Events[0].Id, replay.Events[0].Id);
        Assert.Equal(scopeCounts, CountScopeCalls(fixture));
        Assert.Equal(modifierCallCount, fixture.ModifierStore.Calls.Count);
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
    }

    [Fact]
    public void Dissolve_NewCommandOnTerminalOrganization_ReturnsNoOpSuccess()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        DissolveOrganizationCommand first = OrganizationTestSupport.DissolveCommand(organization, 1, 99);
        AssertAccepted(fixture.Handler.Handle(in first, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        ScopePortCallCounts scopeCounts = CountScopeCalls(fixture);
        DissolveOrganizationCommand repeat = OrganizationTestSupport.DissolveCommand(organization, 3, 100);

        CommandResult result = fixture.Handler.Handle(in repeat, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.NewVersion);
        Assert.Empty(result.Events);
        Assert.Equal(scopeCounts, CountScopeCalls(fixture));
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
    }

    [Fact]
    public void Dissolve_ExpectedVersionMismatch_ReturnsConcurrencyConflictWithoutCleanup()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 2, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            OrganizationErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(OrganizationState.Active, fixture.Handler.Get(organization).Value.State);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void Dissolve_CleanupMembershipFailure_KeepsClosingDiagnosticAndRetryCompletes()
    {
        OrganizationFixture fixture = new(wrapRelations: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, member, 1, 10),
            OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        fixture.RelationWrapper!.RemoveFailure = new GsrError(ErrorCode.DomainRejected, "RelationRemoveFailed");
        fixture.RelationWrapper.RemoveFailuresRemaining = 1;
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 2, 99);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "RelationRemoveFailed");
        Result<OrganizationSnapshot> closing = fixture.Handler.Get(organization);
        Assert.True(closing.IsSuccess);
        Assert.Equal(OrganizationState.Closing, closing.Value.State);
        Assert.Equal(3, closing.Value.Version);
        OrganizationDiagnostic? diagnostic = fixture.Handler.GetDiagnostic(organization).Value;
        Assert.NotNull(diagnostic);
        Assert.Equal("Dissolve.CleanupMembership", diagnostic!.Operation);
        Assert.Equal(ErrorCode.DomainRejected, diagnostic.ErrorCode);
        Assert.Equal(OrganizationState.Closing, diagnostic.State);
        Assert.Equal(3, diagnostic.Version);
        Assert.Equal(2, fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
        DissolveOrganizationCommand retry = OrganizationTestSupport.DissolveCommand(organization, 3, 100);

        CommandResult retried = fixture.Handler.Handle(in retry, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Equal(4, retried.NewVersion);
        Assert.Equal(2, retried.Events.Count);
        Result<OrganizationSnapshot> dissolved = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Dissolved, dissolved.Value.State);
        Assert.Equal(4, dissolved.Value.Version);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Null(fixture.Handler.GetDiagnostic(organization).Value);
    }

    [Fact]
    public void Dissolve_ModifierCleanupFailure_KeepsOwnedModifierAndRetryRemovesIt()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        fixture.ModifierStore.RemoveFailure = new GsrError(ErrorCode.DomainRejected, "ModifierRemoveFailed");
        fixture.ModifierStore.RemoveFailuresRemaining = 1;
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "ModifierRemoveFailed");
        Result<OrganizationSnapshot> closing = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Closing, closing.Value.State);
        Assert.Equal(2, closing.Value.Version);
        OrganizationDiagnostic? diagnostic = fixture.Handler.GetDiagnostic(organization).Value;
        Assert.NotNull(diagnostic);
        Assert.Equal("Dissolve.CleanupModifiers", diagnostic!.Operation);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Single(fixture.ModifierStore.GetFor(key));
        OrganizationCommittedEvents partialEvents = fixture.Handler.DrainCommittedEvents();
        Assert.Single(partialEvents.MemberRemoved);
        DissolveOrganizationCommand retry = OrganizationTestSupport.DissolveCommand(organization, 2, 100);

        CommandResult retried = fixture.Handler.Handle(in retry, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Equal(3, retried.NewVersion);
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
        Assert.Empty(fixture.ModifierStore.GetFor(key));
        Assert.Null(fixture.Handler.GetDiagnostic(organization).Value);
    }

    [Fact]
    public void Dissolve_ModifierCleanupPartialFailure_RetainsRemainingModifierForRetry()
    {
        OrganizationModifierContribution[] contributions =
        [
            OrganizationTestSupport.Contribution(amount: 5),
            OrganizationTestSupport.Contribution(amount: 7),
        ];
        OrganizationFixture fixture = new(contributionsOverride: contributions);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord[] initial = fixture.ModifierStore.GetFor(key).ToArray();
        Assert.Equal(2, initial.Length);
        ModifierRecord expectedRemaining = initial[1];
        fixture.ModifierStore.RemoveFailure = new GsrError(ErrorCode.DomainRejected, "SecondRemoveFailed");
        fixture.ModifierStore.FailRemoveAtCall = 2;
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "SecondRemoveFailed");
        ModifierRecord remaining = Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.Equal(expectedRemaining.Id, remaining.Id);
        Assert.Equal(OrganizationState.Closing, fixture.Handler.Get(organization).Value.State);
        DissolveOrganizationCommand retry = OrganizationTestSupport.DissolveCommand(organization, 2, 100);

        CommandResult retried = fixture.Handler.Handle(in retry, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Empty(fixture.ModifierStore.GetFor(key));
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
    }

    [Fact]
    public void Dissolve_ScopeCleanupFailure_KeepsClosingAndRetryCompletes()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        AssertAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, member, 1, 10),
            OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        fixture.ScopePort.CleanupFailuresRemaining = 1;
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 2, 99);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "ScopeCleanupFailed");
        Result<OrganizationSnapshot> closing = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Closing, closing.Value.State);
        Assert.Equal(3, closing.Value.Version);
        OrganizationDiagnostic? diagnostic = fixture.Handler.GetDiagnostic(organization).Value;
        Assert.NotNull(diagnostic);
        Assert.Equal("Dissolve.CleanupRuleScope", diagnostic!.Operation);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.True(fixture.ScopePort.IndexedScopes.ContainsKey(organization));
        Assert.Single(fixture.ScopePort.Cleanups);
        OrganizationCommittedEvents partialEvents = fixture.Handler.DrainCommittedEvents();
        Assert.Equal(2, partialEvents.MemberRemoved.Count);
        DissolveOrganizationCommand retry = OrganizationTestSupport.DissolveCommand(organization, 3, 100);

        CommandResult retried = fixture.Handler.Handle(in retry, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Equal(4, retried.NewVersion);
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
        Assert.Equal(2, fixture.ScopePort.Cleanups.Count);
        Assert.Equal(3, fixture.ScopePort.Cleanups[1].OrganizationVersion);
        Assert.Empty(fixture.ScopePort.IndexedScopes);
        Assert.Equal(
            ["Apply:Created", "Cleanup", "Cleanup", "Apply:Dissolved"],
            fixture.ScopePort.Calls);
        Assert.Null(fixture.Handler.GetDiagnostic(organization).Value);
    }

    [Fact]
    public void Dissolve_FinalScopeNotificationFailure_RetryDoesNotRepeatCompletedCleanup()
    {
        OrganizationFixture fixture = new(withScopePort: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        fixture.ScopePort.ApplyFailuresRemaining = 1;
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "ScopeApplyFailed");
        Result<OrganizationSnapshot> closing = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Closing, closing.Value.State);
        Assert.Equal(2, closing.Value.Version);
        OrganizationDiagnostic? diagnostic = fixture.Handler.GetDiagnostic(organization).Value;
        Assert.NotNull(diagnostic);
        Assert.Equal("Dissolve.ApplyScopeChange", diagnostic!.Operation);
        Assert.Single(fixture.ScopePort.Cleanups);
        DissolveOrganizationCommand retry = OrganizationTestSupport.DissolveCommand(organization, 2, 100);

        CommandResult retried = fixture.Handler.Handle(in retry, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Equal(3, retried.NewVersion);
        Assert.Single(fixture.ScopePort.Cleanups);
        Assert.Equal(
            ["Apply:Created", "Cleanup", "Apply:Dissolved", "Apply:Dissolved"],
            fixture.ScopePort.Calls);
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
    }

    [Fact]
    public void Dissolve_WithoutScopePort_CompletesAndMarksScopeCleaned()
    {
        OrganizationFixture fixture = new(withScopePort: false);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.NewVersion);
        Assert.Equal(OrganizationState.Dissolved, fixture.Handler.Get(organization).Value.State);
        SnapshotContext snapshotContext = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(fixture.Participant.Capture(in snapshotContext));
        Result<OrganizationStoreSnapshot> decoded = OrganizationStoreSnapshotCodec.Decode(chunk.Payload);
        Assert.True(decoded.IsSuccess);
        Assert.True(Assert.Single(decoded.Value.Organizations).ScopeCleaned);
    }

    [Fact]
    public void Dissolve_ReferencePolicyRejectWithReferences_ReturnsDomainRejectedAndNoStateChange()
    {
        OrganizationFixture fixture = new(
            withReferenceChecker: true,
            referencePolicy: OrganizationReferenceRemovalPolicy.Reject);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        fixture.ReferenceChecker.References.Add(
            new OrganizationReference(OrganizationTestSupport.Member(9), "gsr.test.reference"));
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.ExternalReferencesBlockDissolution);
        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Active, snapshot.Value.State);
        Assert.Equal(1, snapshot.Value.Version);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
        Assert.Equal(1, fixture.ReferenceChecker.Calls);
    }

    [Fact]
    public void Dissolve_ReferencePolicyArchiveWithReferences_CompletesAsArchived()
    {
        OrganizationFixture fixture = new(
            withReferenceChecker: true,
            referencePolicy: OrganizationReferenceRemovalPolicy.Archive);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        fixture.ReferenceChecker.References.Add(
            new OrganizationReference(OrganizationTestSupport.Member(9), "gsr.test.reference"));
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.NewVersion);
        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Archived, snapshot.Value.State);
        Assert.Equal(3, snapshot.Value.Version);
        Assert.Equal(["Apply:Created", "Cleanup", "Apply:Archived"], fixture.ScopePort.Calls);
        Assert.Empty(fixture.ScopePort.IndexedScopes);
    }

    [Fact]
    public void Dissolve_TerminalStateArchive_CompletesAsArchived()
    {
        OrganizationFixture fixture = new(terminalState: OrganizationState.Archived);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.NewVersion);
        Result<OrganizationSnapshot> snapshot = fixture.Handler.Get(organization);
        Assert.Equal(OrganizationState.Archived, snapshot.Value.State);
        Assert.Equal(3, snapshot.Value.Version);
    }

    [Fact]
    public void Dissolve_ReferenceCheckerFailure_ReturnsErrorWithoutStateChange()
    {
        OrganizationFixture fixture = new(
            withReferenceChecker: true,
            referencePolicy: OrganizationReferenceRemovalPolicy.Reject);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        fixture.ReferenceChecker.Failure = new GsrError(ErrorCode.IoFailure, "ReferenceCheckFailed");
        _ = fixture.Handler.DrainCommittedEvents();
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(result, ErrorCode.IoFailure, "ReferenceCheckFailed");
        Assert.Equal(OrganizationState.Active, fixture.Handler.Get(organization).Value.State);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    private static void AssertAcceptedCreate(OrganizationFixture fixture, ObjectRef organization, ObjectRef founder)
    {
        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(result);
    }

    private static void AssertAccepted(CommandResult result) => OrganizationTestSupport.AssertAccepted(result);

    private static OrganizationPolicy RegisterPolicy(
        OrganizationFixture fixture,
        string name,
        string hash,
        bool allowSelfJoin = false,
        int maximumMembers = 0,
        RelationTypeId? membershipRelation = null,
        string stateSchema = "gsr.organization.state",
        int stateSchemaVersion = 1)
    {
        DefinitionRef definition = OrganizationTestSupport.Definition(name, hash);
        OrganizationPolicy policy = OrganizationTestSupport.Policy(
            definition,
            membershipRelation,
            allowSelfJoin,
            maximumMembers,
            stateSchema,
            stateSchemaVersion);
        Result<Unit> registered = fixture.Handler.RegisterPolicy(policy);
        Assert.True(registered.IsSuccess, registered.Error.Message);
        Result<Unit> definitionAdded = fixture.DefinitionProvider.Add(definition);
        Assert.True(definitionAdded.IsSuccess, definitionAdded.Error.Message);
        return policy;
    }

    private static RelationTypeId RegisterSecondRelationType(OrganizationFixture fixture)
    {
        ObjectKindId organizationKind = ObjectKindId.Create(OrganizationTestSupport.OrganizationKind).Value;
        Result<RelationEndpointKindRule> sourceRule = RelationEndpointKindRule.Create(false, [organizationKind]);
        Assert.True(sourceRule.IsSuccess);
        RelationTypeId secondRelation = new("gsr.organization.membership.v2");
        RelationTypeDescriptor descriptor = new(
            secondRelation,
            RelationMultiplicity.ManyToMany,
            RelationUniqueKeyKind.None,
            sourceRule.Value,
            RelationEndpointKindRule.Any,
            new SchemaId("gsr.organization.membership.v2.attributes"),
            1,
            RelationEndpointDeletePolicy.Cascade,
            false);
        Result<Unit> registered = fixture.Registry.Register(descriptor);
        Assert.True(registered.IsSuccess, registered.Error.Message);
        return secondRelation;
    }

    private static ScopePortCallCounts CountScopeCalls(OrganizationFixture fixture)
    {
        return new ScopePortCallCounts(
            fixture.ScopePort.Calls.Count,
            fixture.ScopePort.ScopeChanges.Count,
            fixture.ScopePort.Cleanups.Count);
    }

    private sealed record ScopePortCallCounts(int Calls, int Changes, int Cleanups);

    private sealed class RelationEdgeIdComparer : IComparer<RelationEdgeId>
    {
        public static RelationEdgeIdComparer Instance { get; } = new();

        public int Compare(RelationEdgeId x, RelationEdgeId y) => x.CompareTo(y);
    }
}
