using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationIdempotencyAndCommandTests
{
    [Fact]
    public void Create_SameCommandReplay_ReturnsOriginalResultWithoutDuplicateStateOrEvents()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder);
        CommandResult first = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(first);
        _ = fixture.Handler.DrainCommittedEvents();
        int modifierCalls = fixture.ModifierStore.Calls.Count;

        CommandResult replay = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(replay);
        Assert.Equal(first.NewVersion, replay.NewVersion);
        Assert.Equal(first.Events[0].Id, replay.Events[0].Id);
        Assert.Equal(first.Events[0].Sequence, replay.Events[0].Sequence);
        Assert.Equal(first.Events[0].Payload.ToArray(), replay.Events[0].Payload.ToArray());
        Assert.Equal(modifierCalls, fixture.ModifierStore.Calls.Count);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void Create_SameIdempotencyKeyDifferentOrganization_ReturnsConflict()
    {
        OrganizationFixture fixture = new();
        ObjectRef firstOrganization = OrganizationTestSupport.Organization(1);
        ObjectRef secondOrganization = OrganizationTestSupport.Organization(10);
        ObjectRef founder = OrganizationTestSupport.Member(2);
        CreateOrganizationCommand first = OrganizationTestSupport.CreateCommand(
            firstOrganization,
            fixture.Definition,
            founder,
            1,
            "shared-create-key");
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(in first, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        CreateOrganizationCommand second = OrganizationTestSupport.CreateCommand(
            secondOrganization,
            fixture.Definition,
            founder,
            2,
            "shared-create-key");

        CommandResult result = fixture.Handler.Handle(in second, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DuplicateIdentity,
            OrganizationErrorReasons.IdempotencyConflict);
        OrganizationTestSupport.AssertFailure(
            fixture.Handler.Get(secondOrganization),
            ErrorCode.NotFound,
            OrganizationErrorReasons.OrganizationNotFound);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(secondOrganization, OrganizationTestSupport.MembershipRelation));
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void Create_SameCommandIdDifferentKey_ReturnsConflict()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        CreateOrganizationCommand first = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder,
            1,
            "key-one");
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(in first, OrganizationTestSupport.Context()));
        CreateOrganizationCommand second = first with { IdempotencyKey = new IdempotencyKey("key-two") };

        CommandResult result = fixture.Handler.Handle(in second, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DuplicateIdentity,
            OrganizationErrorReasons.IdempotencyConflict);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void Create_SameCommandAndKeyDifferentFounder_ReturnsConflict()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        CreateOrganizationCommand first = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            OrganizationTestSupport.Member(2),
            1,
            "key-one");
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(in first, OrganizationTestSupport.Context()));
        CreateOrganizationCommand second = first with { Founder = OrganizationTestSupport.Member(9) };

        CommandResult result = fixture.Handler.Handle(in second, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DuplicateIdentity,
            OrganizationErrorReasons.IdempotencyConflict);
        IReadOnlyList<RelationEdge> edges =
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation);
        Assert.Single(edges);
        Assert.Equal(OrganizationTestSupport.Member(2), edges[0].Target);
    }

    [Fact]
    public void JoinMember_SameCommandReplay_ReturnsOriginalEventWithoutAddingEdgeAgain()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        CommandResult first = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(first);
        _ = fixture.Handler.DrainCommittedEvents();

        CommandResult replay = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(replay);
        Assert.Equal(2, replay.NewVersion);
        Assert.Equal(first.Events[0].Id, replay.Events[0].Id);
        Assert.Equal(first.Events[0].Payload.ToArray(), replay.Events[0].Payload.ToArray());
        Assert.Equal(
            2,
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
        Assert.Equal(2, fixture.Handler.Get(organization).Value.Version);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void JoinMember_SameKeyDifferentMember_ReturnsConflictWithoutAddingEdge()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand first = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            10,
            "shared-join-key");
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(in first, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand second = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(4),
            2,
            11,
            "shared-join-key");

        CommandResult result = fixture.Handler.Handle(in second, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DuplicateIdentity,
            OrganizationErrorReasons.IdempotencyConflict);
        Assert.Equal(2, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(
            2,
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void JoinMember_DuplicateJoinNoOpReplay_RemainsNoOp()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        OrganizationTestSupport.AssertAccepted(fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand duplicate = OrganizationTestSupport.JoinCommand(organization, member, 2, 11);
        CommandResult firstDuplicate = fixture.Handler.Handle(in duplicate, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(firstDuplicate);
        Assert.Empty(firstDuplicate.Events);

        CommandResult replay = fixture.Handler.Handle(in duplicate, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(replay);
        Assert.Equal(2, replay.NewVersion);
        Assert.Empty(replay.Events);
        Assert.Equal(
            2,
            fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void SetPolicy_SameCommandReplay_ReturnsOriginalVersionWithoutReapplyingSideEffects()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        DefinitionRef newDefinition = OrganizationTestSupport.Definition("policy-replay", "hash-replay");
        OrganizationPolicy newPolicy = OrganizationTestSupport.Policy(newDefinition);
        Assert.True(fixture.Handler.RegisterPolicy(newPolicy).IsSuccess);
        Assert.True(fixture.DefinitionProvider.Add(newDefinition).IsSuccess);
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            newDefinition,
            1,
            30);
        CommandResult first = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(first);
        int modifierCalls = fixture.ModifierStore.Calls.Count;
        int scopeCalls = fixture.ScopePort.Calls.Count;

        CommandResult replay = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(replay);
        Assert.Equal(2, replay.NewVersion);
        Assert.Empty(replay.Events);
        Assert.Equal(modifierCalls, fixture.ModifierStore.Calls.Count);
        Assert.Equal(scopeCalls, fixture.ScopePort.Calls.Count);
        Assert.Equal(newPolicy, fixture.Handler.GetPolicy(organization).Value);
    }

    [Fact]
    public void Command_UnauthorizedContext_ReturnsPermissionDeniedWithoutMutation()
    {
        OrganizationFixture fixture = new();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            OrganizationTestSupport.Organization(),
            fixture.Definition,
            OrganizationTestSupport.Member(2));

        CommandResult result = fixture.Handler.Handle(
            in command,
            OrganizationTestSupport.Context(authorized: false));

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.PermissionDenied,
            OrganizationErrorReasons.PermissionDenied);
        OrganizationTestSupport.AssertFailure(
            fixture.Handler.Get(command.Organization),
            ErrorCode.NotFound,
            OrganizationErrorReasons.OrganizationNotFound);
        Assert.Empty(fixture.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void JoinMember_UnauthorizedContext_ReturnsPermissionDeniedWithoutMutation()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            10);

        CommandResult result = fixture.Handler.Handle(
            in command,
            OrganizationTestSupport.Context(authorized: false));

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.PermissionDenied,
            OrganizationErrorReasons.PermissionDenied);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Single(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
    }

    [Fact]
    public void JoinMember_ContextWorldMismatch_ReturnsWrongWorld()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        _ = fixture.Handler.DrainCommittedEvents();
        JoinOrganizationMemberCommand command = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            10);

        CommandResult result = fixture.Handler.Handle(
            in command,
            OrganizationTestSupport.Context(world: OrganizationTestSupport.OtherWorld));

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.WrongWorld,
            OrganizationErrorReasons.OrganizationWorldMismatch);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
    }

    [Fact]
    public void Command_NullContext_ReturnsInvalidArgument()
    {
        OrganizationFixture fixture = new();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            OrganizationTestSupport.Organization(),
            fixture.Definition,
            OrganizationTestSupport.Member(2));
        CommandContext context = null!;

        CommandResult result = fixture.Handler.Handle(in command, in context);

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.InvalidArgument,
            OrganizationErrorReasons.InvalidCommand);
        OrganizationTestSupport.AssertFailure(
            fixture.Handler.Get(command.Organization),
            ErrorCode.NotFound);
    }

    [Fact]
    public void Command_NegativeContextTick_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            OrganizationTestSupport.Organization(),
            fixture.Definition,
            OrganizationTestSupport.Member(2));

        CommandResult result = fixture.Handler.Handle(
            in command,
            OrganizationTestSupport.Context(tick: -1));

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidTick);
    }

    [Fact]
    public void Command_EmptyCausality_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            OrganizationTestSupport.Organization(),
            fixture.Definition,
            OrganizationTestSupport.Member(2)) with
        {
            Causality = default,
        };

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.EmptyCausality);
    }

    [Fact]
    public void Command_EmptyIssuer_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            OrganizationTestSupport.Organization(),
            fixture.Definition,
            OrganizationTestSupport.Member(2));

        CommandResult result = fixture.Handler.Handle(
            in command,
            OrganizationTestSupport.Context(issuer: " "));

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.EmptyIssuer);
    }

    [Fact]
    public void Command_WrongSchemaVersion_ReturnsSchemaMismatch()
    {
        OrganizationFixture fixture = new();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            OrganizationTestSupport.Organization(),
            fixture.Definition,
            OrganizationTestSupport.Member(2)) with
        {
            SchemaVersion = 2,
        };

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.SchemaMismatch,
            OrganizationErrorReasons.CommandSchemaMismatch);
        OrganizationTestSupport.AssertFailure(fixture.Handler.Get(command.Organization), ErrorCode.NotFound);
    }

    [Fact]
    public void Events_AcrossCommands_UseIncreasingSequencesAndExactMetadata()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        CreateOrganizationCommand create = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder,
            1);
        CommandContext createContext = OrganizationTestSupport.Context(tick: 1, causalitySeed: 901);
        CommandResult createResult = fixture.Handler.Handle(in create, in createContext);
        OrganizationTestSupport.AssertAccepted(createResult);

        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, member, 1, 10);
        CommandContext joinContext = OrganizationTestSupport.Context(tick: 2, causalitySeed: 902);
        CommandResult joinResult = fixture.Handler.Handle(in join, in joinContext);
        OrganizationTestSupport.AssertAccepted(joinResult);

        RemoveOrganizationMemberCommand remove = OrganizationTestSupport.RemoveCommand(organization, member, 2, 20);
        CommandContext removeContext = OrganizationTestSupport.Context(tick: 3, causalitySeed: 903);
        CommandResult removeResult = fixture.Handler.Handle(in remove, in removeContext);
        OrganizationTestSupport.AssertAccepted(removeResult);

        Assert.Equal(0U, createResult.Events[0].Sequence);
        Assert.Equal(1U, joinResult.Events[0].Sequence);
        Assert.Equal(2U, removeResult.Events[0].Sequence);
        Assert.Equal(1, createResult.Events[0].SimulationTick);
        Assert.Equal(2, joinResult.Events[0].SimulationTick);
        Assert.Equal(3, removeResult.Events[0].SimulationTick);
        Assert.Equal(create.Causality, createResult.Events[0].Causality);
        Assert.Equal(join.Causality, joinResult.Events[0].Causality);
        Assert.Equal(remove.Causality, removeResult.Events[0].Causality);
        Assert.NotEqual(createResult.Events[0].Id, joinResult.Events[0].Id);
        Assert.NotEqual(joinResult.Events[0].Id, removeResult.Events[0].Id);

        OrganizationCommittedEvents drained = fixture.Handler.DrainCommittedEvents();
        Assert.Equal(
            new[] { 0U, 1U, 2U },
            drained.Envelopes.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(
            new[] { OrganizationEventSchemas.MemberAddedTypeIdValue, OrganizationEventSchemas.MemberAddedTypeIdValue, OrganizationEventSchemas.MemberRemovedTypeIdValue },
            drained.Envelopes.Select(envelope => envelope.Type.Value).ToArray());
    }

    [Fact]
    public void DrainCommittedEvents_AfterSuccessfulCommands_ReturnsEventsOnce()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(
            organization,
            OrganizationTestSupport.Member(3),
            1,
            10);
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(in join, OrganizationTestSupport.Context()));

        OrganizationCommittedEvents first = fixture.Handler.DrainCommittedEvents();
        OrganizationCommittedEvents second = fixture.Handler.DrainCommittedEvents();

        Assert.Equal(2, first.MemberAdded.Count);
        Assert.Empty(first.MemberRemoved);
        Assert.Equal(2, first.Envelopes.Count);
        Assert.Empty(second.MemberAdded);
        Assert.Empty(second.MemberRemoved);
        Assert.Empty(second.Envelopes);
    }

    [Fact]
    public void IOrganizationService_CreateAndReplay_ReturnsResultsAndBuffersEventOnce()
    {
        OrganizationFixture fixture = new();
        IOrganizationService service = fixture.Handler;
        ObjectRef organization = OrganizationTestSupport.Organization();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            OrganizationTestSupport.Member(2));

        Result<Unit> created = service.Create(in command);
        Result<Unit> replayed = service.Create(in command);
        Result<OrganizationSnapshot> snapshot = service.Get(organization);

        Assert.True(created.IsSuccess, created.Error.Message);
        Assert.True(replayed.IsSuccess, replayed.Error.Message);
        Assert.True(snapshot.IsSuccess, snapshot.Error.Message);
        Assert.Equal(1, snapshot.Value.Version);
        OrganizationCommittedEvents drained = fixture.Handler.DrainCommittedEvents();
        Assert.Single(drained.MemberAdded);
        Assert.Single(drained.Envelopes);
    }

    private static void AssertAcceptedCreate(OrganizationFixture fixture, ObjectRef organization, ObjectRef founder)
    {
        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(result);
    }
}
