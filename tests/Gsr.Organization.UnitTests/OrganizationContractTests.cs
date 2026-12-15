using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationContractTests
{
    [Fact]
    public void OrganizationState_EnumValues_MatchApiDomain007()
    {
        Assert.Equal(1, (int)OrganizationState.Active);
        Assert.Equal(2, (int)OrganizationState.Closing);
        Assert.Equal(3, (int)OrganizationState.Dissolved);
        Assert.Equal(4, (int)OrganizationState.Archived);
    }

    [Fact]
    public void OrganizationMemberAdded_TypeId_ReturnsStableEventTypeId()
    {
        OrganizationMemberAdded gameEvent = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            1);

        Assert.Equal(new EventTypeId("gsr.organization.member-added"), gameEvent.TypeId);
    }

    [Fact]
    public void OrganizationMemberRemoved_TypeId_ReturnsStableEventTypeId()
    {
        OrganizationMemberRemoved gameEvent = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            2);

        Assert.Equal(new EventTypeId("gsr.organization.member-removed"), gameEvent.TypeId);
    }

    [Fact]
    public void OrganizationCommandSchemas_Values_AreDistinctAndVersioned()
    {
        SchemaId[] schemas =
        [
            OrganizationCommandSchemas.CreateOrganization,
            OrganizationCommandSchemas.SetOrganizationPolicy,
            OrganizationCommandSchemas.DissolveOrganization,
            OrganizationCommandSchemas.JoinOrganizationMember,
            OrganizationCommandSchemas.RemoveOrganizationMember,
        ];

        Assert.Equal(schemas.Length, schemas.Select(schema => schema.Value).Distinct(StringComparer.Ordinal).Count());
        Assert.All(schemas, schema => Assert.StartsWith("gsr.organization.", schema.Value, StringComparison.Ordinal));
        Assert.Equal(1, OrganizationCommandSchemas.SchemaVersion);
    }

    [Fact]
    public void Commands_AsICommand_ExposeCommandIdentitySchemaAndVersion()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member();
        CreateOrganizationCommand create = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            founder);
        SetOrganizationPolicyCommand setPolicy = OrganizationTestSupport.SetPolicyCommand(
            organization,
            fixture.Definition,
            1,
            2);
        DissolveOrganizationCommand dissolve = OrganizationTestSupport.DissolveCommand(organization, 1, 3);
        JoinOrganizationMemberCommand join = OrganizationTestSupport.JoinCommand(organization, founder, 1, 4);
        RemoveOrganizationMemberCommand remove = OrganizationTestSupport.RemoveCommand(organization, founder, 1, 5);
        ICommand[] commands = [create, setPolicy, dissolve, join, remove];

        foreach (ICommand command in commands)
        {
            Assert.False(command.Id.IsEmpty);
            Assert.StartsWith("gsr.organization.", command.Schema.Value, StringComparison.Ordinal);
            Assert.Equal(1, command.SchemaVersion);
        }

        Assert.Same(create, commands[0]);
    }

    [Fact]
    public void EventPayloadCodec_EncodeDecodeMemberAdded_PreservesFields()
    {
        OrganizationMemberAdded original = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            7);

        Result<byte[]> encoded = OrganizationEventPayloadCodec.EncodeMemberAdded(original);
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        Result<OrganizationMemberAdded> decoded = OrganizationEventPayloadCodec.DecodeMemberAdded(encoded.Value);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(original, decoded.Value);
    }

    [Fact]
    public void EventPayloadCodec_EncodeDecodeMemberRemoved_PreservesFields()
    {
        OrganizationMemberRemoved original = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            9);

        Result<byte[]> encoded = OrganizationEventPayloadCodec.EncodeMemberRemoved(original);
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        Result<OrganizationMemberRemoved> decoded = OrganizationEventPayloadCodec.DecodeMemberRemoved(encoded.Value);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(original, decoded.Value);
    }

    [Fact]
    public void EventPayloadCodec_DecodeWithTrailingBytes_ReturnsCorruptData()
    {
        OrganizationMemberAdded original = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            1);
        Result<byte[]> encoded = OrganizationEventPayloadCodec.EncodeMemberAdded(original);
        Assert.True(encoded.IsSuccess);
        byte[] tampered = encoded.Value.Concat(new byte[] { 0 }).ToArray();

        Result<OrganizationMemberAdded> decoded = OrganizationEventPayloadCodec.DecodeMemberAdded(tampered);

        OrganizationTestSupport.AssertFailure(
            decoded,
            ErrorCode.CorruptData,
            OrganizationErrorReasons.InvalidEventPayload);
    }

    [Fact]
    public void EventPayloadReaders_ReadTypedPayload_ReturnsEvent()
    {
        OrganizationMemberAdded added = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            1);
        OrganizationMemberRemoved removed = new(
            OrganizationTestSupport.Organization(),
            OrganizationTestSupport.Member(),
            2);
        byte[] addedBytes = OrganizationEventPayloadCodec.EncodeMemberAdded(added).Value;
        byte[] removedBytes = OrganizationEventPayloadCodec.EncodeMemberRemoved(removed).Value;

        OrganizationMemberAddedPayloadReader addedReader = new();
        OrganizationMemberRemovedPayloadReader removedReader = new();

        Assert.Equal(added, addedReader.Read(addedBytes).Value);
        Assert.Equal(removed, removedReader.Read(removedBytes).Value);
    }

    [Fact]
    public void RuleScopes_CreateScope_ReturnsOrganizationAnchorAndCanonicalKey()
    {
        ObjectRef organization = OrganizationTestSupport.Organization(3);

        Result<RuleScope> created = OrganizationRuleScopes.CreateScope(organization);

        Assert.True(created.IsSuccess, created.Error.Message);
        Assert.Equal(RuleScopeKind.Organization, created.Value.Kind);
        Assert.Equal(organization, created.Value.Anchor);
        Assert.Equal(OrganizationRuleScopes.CreateScopeKey(organization), created.Value.ScopeKey);
        Assert.True(OrganizationRuleScopes.ValidateScope(created.Value).IsSuccess);
    }

    [Fact]
    public void RuleScopes_ValidateScopeWithWrongKey_ReturnsValidationFailed()
    {
        ObjectRef organization = OrganizationTestSupport.Organization();
        RuleScope scope = new(RuleScopeKind.Organization, organization, "wrong-key");

        Result<Unit> validation = OrganizationRuleScopes.ValidateScope(scope);

        OrganizationTestSupport.AssertFailure(
            validation,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidRuleScope);
    }

    [Fact]
    public void RuleScopes_ValidateScopeWithWrongKind_ReturnsValidationFailed()
    {
        ObjectRef organization = OrganizationTestSupport.Organization();
        RuleScope scope = new(
            RuleScopeKind.Team,
            organization,
            OrganizationRuleScopes.CreateScopeKey(organization));

        Result<Unit> validation = OrganizationRuleScopes.ValidateScope(scope);

        OrganizationTestSupport.AssertFailure(
            validation,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidRuleScope);
    }

    [Fact]
    public void RuleInstanceContractValidator_ValidateWithOrganizationScope_Succeeds()
    {
        ObjectRef organization = OrganizationTestSupport.Organization();
        RuleScope scope = OrganizationRuleScopes.CreateScope(organization).Value;
        RuleInstanceRecord instance = new(
            OrganizationTestSupport.Id(80),
            OrganizationTestSupport.Definition(),
            scope,
            RuleInstanceState.Created,
            0,
            null,
            0,
            null,
            0,
            0,
            null,
            new SchemaId("gsr.test.rule-state"),
            1,
            ReadOnlyMemory<byte>.Empty,
            Array.Empty<OwnedResourceKey>());

        Result<Unit> validation = RuleInstanceContractValidator.Validate(instance);

        Assert.True(validation.IsSuccess, validation.Error.Message);
    }

    [Fact]
    public void PolicyRegistry_RegisterAndGetExactReference_ReturnsPolicy()
    {
        OrganizationPolicy policy = OrganizationTestSupport.Policy(OrganizationTestSupport.Definition("registry-a"));
        OrganizationPolicyRegistry registry = new();

        Result<Unit> registered = registry.Register(policy);
        Result<OrganizationPolicy> retrieved = registry.Get(policy.Definition);

        Assert.True(registered.IsSuccess, registered.Error.Message);
        Assert.True(retrieved.IsSuccess, retrieved.Error.Message);
        Assert.Equal(policy, retrieved.Value);
        Assert.Equal([policy], registry.Enumerate().ToArray());
    }

    [Fact]
    public void PolicyRegistry_RegisterSameReferenceDifferentContent_ReturnsDuplicateIdentity()
    {
        DefinitionRef definition = OrganizationTestSupport.Definition("registry-b");
        OrganizationPolicy first = OrganizationTestSupport.Policy(definition, maximumMembers: 1);
        OrganizationPolicy second = OrganizationTestSupport.Policy(definition, maximumMembers: 2);
        OrganizationPolicyRegistry registry = new();
        Assert.True(registry.Register(first).IsSuccess);

        Result<Unit> duplicate = registry.Register(second);

        OrganizationTestSupport.AssertFailure(
            duplicate,
            ErrorCode.DuplicateIdentity,
            OrganizationErrorReasons.InvalidPolicy);
    }

    [Fact]
    public void PolicyRegistry_RegisterNegativeMaximumMembers_ReturnsValidationFailed()
    {
        OrganizationPolicy policy = OrganizationTestSupport.Policy(
            OrganizationTestSupport.Definition("registry-c"),
            maximumMembers: -1);
        OrganizationPolicyRegistry registry = new();

        Result<Unit> registered = registry.Register(policy);

        OrganizationTestSupport.AssertFailure(
            registered,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidMaximumMembers);
    }

    [Fact]
    public void PolicyRegistry_RegisterInvalidStateSchemaVersion_ReturnsValidationFailed()
    {
        OrganizationPolicy policy = OrganizationTestSupport.Policy(
            OrganizationTestSupport.Definition("registry-d"),
            stateSchemaVersion: 0);
        OrganizationPolicyRegistry registry = new();

        Result<Unit> registered = registry.Register(policy);

        OrganizationTestSupport.AssertFailure(
            registered,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.InvalidStateSchemaVersion);
    }

    [Fact]
    public void PolicyRegistry_GetUnknownReference_ReturnsNotFound()
    {
        OrganizationPolicyRegistry registry = new();

        Result<OrganizationPolicy> retrieved = registry.Get(
            OrganizationTestSupport.Definition("missing-policy"));

        OrganizationTestSupport.AssertFailure(
            retrieved,
            ErrorCode.NotFound,
            OrganizationErrorReasons.PolicyDefinitionNotFound);
    }

    [Fact]
    public void OrganizationSnapshot_PolicyRecord_EqualityIncludesAllFields()
    {
        DefinitionRef definition = OrganizationTestSupport.Definition("record-equality");
        OrganizationPolicy left = OrganizationTestSupport.Policy(definition, maximumMembers: 3);
        OrganizationPolicy right = OrganizationTestSupport.Policy(
            definition,
            membershipRelation: new RelationTypeId("gsr.organization.membership"),
            allowSelfJoin: false,
            maximumMembers: 4,
            stateSchema: "gsr.organization.state",
            stateSchemaVersion: 1);

        Assert.NotEqual(left, right);
    }

    [Fact]
    public void OrganizationSnapshot_Fields_PreserveProvidedValues()
    {
        ObjectRef organization = OrganizationTestSupport.Organization();
        DefinitionRef definition = OrganizationTestSupport.Definition("snapshot-record");
        byte[] payload = [1, 2, 3];

        OrganizationSnapshot snapshot = new(
            organization,
            definition,
            OrganizationState.Closing,
            7,
            2,
            new ReadOnlyMemory<byte>(payload));

        Assert.Equal(organization, snapshot.Organization);
        Assert.Equal(definition, snapshot.Policy);
        Assert.Equal(OrganizationState.Closing, snapshot.State);
        Assert.Equal(7, snapshot.Version);
        Assert.Equal(2, snapshot.StateSchemaVersion);
        Assert.Equal(payload, snapshot.StatePayload.ToArray());
    }
}
