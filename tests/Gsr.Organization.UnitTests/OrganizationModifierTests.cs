using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Domains.Organization.Runtime;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationModifierTests
{
    [Fact]
    public void Create_SecondModifierAddFails_RollsBackFirstModifierAndAllowsRetry()
    {
        OrganizationModifierContribution[] contributions =
        [
            OrganizationTestSupport.Contribution(amount: 5),
            OrganizationTestSupport.Contribution(amount: 7),
        ];
        OrganizationFixture fixture = new(contributionsOverride: contributions);
        fixture.ModifierStore.AddFailure = new GsrError(ErrorCode.DomainRejected, "SecondModifierAddFailed");
        fixture.ModifierStore.FailAddAtCall = 2;
        ObjectRef organization = OrganizationTestSupport.Organization();
        CreateOrganizationCommand command = OrganizationTestSupport.CreateCommand(
            organization,
            fixture.Definition,
            OrganizationTestSupport.Member(2));

        CommandResult failed = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(failed, ErrorCode.DomainRejected, "SecondModifierAddFailed");
        OrganizationTestSupport.AssertFailure(fixture.Handler.Get(organization), ErrorCode.NotFound);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Empty(fixture.ModifierStore.GetFor(key));
        Assert.Empty(fixture.ScopePort.Calls);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(["Add", "Add", "Remove"], fixture.ModifierStore.Calls);
        CommandResult retried = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(retried);
        Assert.Equal(2, fixture.ModifierStore.GetFor(key).Count);
        Assert.Equal(["Apply:Created"], fixture.ScopePort.Calls);
    }

    [Fact]
    public void Create_WithDifferentLogicalTimes_DerivesSameModifierId()
    {
        OrganizationFixture first = new(withModifiers: true);
        first.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 100);
        OrganizationFixture second = new(withModifiers: true);
        second.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 900);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        Assert.True(first.Handler.Create(
            OrganizationTestSupport.CreateCommand(organization, first.Definition, founder)).IsSuccess);
        Assert.True(second.Handler.Create(
            OrganizationTestSupport.CreateCommand(organization, second.Definition, founder)).IsSuccess);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord firstModifier = Assert.Single(first.ModifierStore.GetFor(key));
        ModifierRecord secondModifier = Assert.Single(second.ModifierStore.GetFor(key));

        Assert.Equal(firstModifier.Id, secondModifier.Id);
        Assert.NotEqual(firstModifier.CreatedAt, secondModifier.CreatedAt);
    }

    [Fact]
    public void Create_NoContributions_DoesNotTouchModifierStore()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                organization,
                fixture.Definition,
                OrganizationTestSupport.Member(2)),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Empty(fixture.ModifierStore.Calls);
        Assert.Empty(fixture.ModifierStore.GetFor(key));
    }

    [Fact]
    public void Create_TimeProviderFailure_ReturnsErrorBeforeAnyMutation()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        fixture.TimeProvider.Failure = new GsrError(ErrorCode.IoFailure, "ClockUnavailable");
        ObjectRef organization = OrganizationTestSupport.Organization();

        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                organization,
                fixture.Definition,
                OrganizationTestSupport.Member(2)),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(result, ErrorCode.IoFailure, "ClockUnavailable");
        OrganizationTestSupport.AssertFailure(fixture.Handler.Get(organization), ErrorCode.NotFound);
        Assert.Empty(fixture.ScopePort.Calls);
        Assert.Empty(fixture.ModifierStore.Calls);
        Assert.Empty(fixture.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
    }

    [Fact]
    public void Dissolve_WithForeignModifierAtSameKey_RemovesOnlyOwnedModifier()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        fixture.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 300);
        ObjectRef organization = OrganizationTestSupport.Organization();
        CommandResult create = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                organization,
                fixture.Definition,
                OrganizationTestSupport.Member(2)),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(create);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord foreign = new(
            new ModifierId(OrganizationTestSupport.Id(555)),
            key,
            ModifierOperation.FlatAdd,
            Fixed64.FromInt64(9),
            OrganizationTestSupport.StackingGroupValue,
            2,
            OrganizationTestSupport.Member(88),
            fixture.Definition,
            fixture.TimeProvider.Now,
            null,
            true,
            1);
        Assert.True(fixture.ModifierStore.Inner.Add(foreign).IsSuccess);
        DissolveOrganizationCommand dissolve = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in dissolve, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        ModifierRecord remaining = Assert.Single(fixture.ModifierStore.GetFor(key));
        Assert.Equal(foreign.Id, remaining.Id);
        Assert.Equal(foreign, remaining);
    }

    [Fact]
    public void Create_InvalidContributionConfiguration_ThrowsArgumentException()
    {
        OrganizationModifierContribution invalid = new(
            new AttributeId(" "),
            ModifierOperation.FlatAdd,
            Fixed64.FromInt64(1),
            OrganizationTestSupport.StackingGroupValue,
            0);

        Assert.Throws<ArgumentException>(() =>
            _ = new OrganizationCommandHandler(
                new RelationService(OrganizationTestSupport.Registry()),
                new OrganizationHandlerOptions
                {
                    ModifierStore = new ModifierStore(new AttributeRegistry()),
                    ModifierContributions = [invalid],
                }));
    }
}
