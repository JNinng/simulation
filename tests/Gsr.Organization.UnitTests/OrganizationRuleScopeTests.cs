using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Organization.Contracts;
using Gsr.Domains.Organization.Runtime;
using Gsr.Relations.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationRuleScopeTests
{
    [Fact]
    public void ScopeChanges_CreateAndSetPolicy_UpdateRuleIndexWithOrganizationAnchor()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        CommandResult created = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(
                organization,
                fixture.Definition,
                OrganizationTestSupport.Member(2)),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(created);
        Assert.Equal(OrganizationScopeChangeKind.Created, fixture.ScopePort.IndexedScopes[organization].Kind);
        Assert.Equal(organization, fixture.ScopePort.IndexedScopes[organization].Organization);
        Assert.Equal(fixture.Policy, fixture.ScopePort.IndexedScopes[organization].Policy);
        Result<RuleScope> scope = OrganizationRuleScopes.CreateScope(organization);
        Assert.True(scope.IsSuccess);
        Assert.Equal(organization, scope.Value.Anchor);
        Assert.Equal(RuleScopeKind.Organization, scope.Value.Kind);

        DefinitionRef newDefinition = OrganizationTestSupport.Definition("scope-policy-b", "hash-scope-b");
        OrganizationPolicy newPolicy = OrganizationTestSupport.Policy(newDefinition, maximumMembers: 5);
        Assert.True(fixture.Handler.RegisterPolicy(newPolicy).IsSuccess);
        Assert.True(fixture.DefinitionProvider.Add(newDefinition).IsSuccess);
        CommandResult changed = fixture.Handler.Handle(
            OrganizationTestSupport.SetPolicyCommand(organization, newDefinition, 1, 30),
            OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(changed);
        OrganizationScopeChange indexed = fixture.ScopePort.IndexedScopes[organization];
        Assert.Equal(OrganizationScopeChangeKind.PolicyChanged, indexed.Kind);
        Assert.Equal(newPolicy, indexed.Policy);
        Assert.Equal(2, indexed.Version);
        Assert.Equal(
            ["Apply:Created", "Apply:PolicyChanged"],
            fixture.ScopePort.Calls);
    }

    [Fact]
    public void ScopeChange_ScopePortFailure_KeepsOldPolicyAndOldIndexedScope()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(
                OrganizationTestSupport.CreateCommand(
                    organization,
                    fixture.Definition,
                    OrganizationTestSupport.Member(2)),
                OrganizationTestSupport.Context()));
        DefinitionRef newDefinition = OrganizationTestSupport.Definition("scope-policy-fail", "hash-scope-fail");
        OrganizationPolicy newPolicy = OrganizationTestSupport.Policy(newDefinition, maximumMembers: 5);
        Assert.True(fixture.Handler.RegisterPolicy(newPolicy).IsSuccess);
        Assert.True(fixture.DefinitionProvider.Add(newDefinition).IsSuccess);
        fixture.ScopePort.ApplyFailuresRemaining = 1;
        SetOrganizationPolicyCommand command = OrganizationTestSupport.SetPolicyCommand(
            organization,
            newDefinition,
            1,
            30);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(result, ErrorCode.DomainRejected, "ScopeApplyFailed");
        Assert.Equal(fixture.Policy, fixture.Handler.GetPolicy(organization).Value);
        Assert.Equal(1, fixture.Handler.Get(organization).Value.Version);
        Assert.Equal(fixture.Policy, fixture.ScopePort.IndexedScopes[organization].Policy);
        Assert.Equal(OrganizationScopeChangeKind.Created, fixture.ScopePort.IndexedScopes[organization].Kind);
    }

    [Fact]
    public void Dissolve_RemovesIndexedScopeThroughCleanupThenNotifiesTerminalState()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        OrganizationTestSupport.AssertAccepted(
            fixture.Handler.Handle(
                OrganizationTestSupport.CreateCommand(
                    organization,
                    fixture.Definition,
                    OrganizationTestSupport.Member(2)),
                OrganizationTestSupport.Context()));
        Assert.True(fixture.ScopePort.IndexedScopes.ContainsKey(organization));
        DissolveOrganizationCommand command = OrganizationTestSupport.DissolveCommand(organization, 1, 99);

        CommandResult result = fixture.Handler.Handle(in command, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(result);
        Assert.Equal(["Apply:Created", "Cleanup", "Apply:Dissolved"], fixture.ScopePort.Calls);
        OrganizationScopeCleanupRequest cleanup = Assert.Single(fixture.ScopePort.Cleanups);
        Assert.Equal(organization, cleanup.Organization);
        Assert.Equal(fixture.Policy, cleanup.Policy);
        Assert.Equal(2, cleanup.OrganizationVersion);
        Assert.Equal(command.Causality, cleanup.Causality);
        OrganizationScopeChange terminal = fixture.ScopePort.ScopeChanges[^1];
        Assert.Equal(OrganizationScopeChangeKind.Dissolved, terminal.Kind);
        Assert.Equal(OrganizationState.Dissolved, terminal.State);
        Assert.Equal(3, terminal.Version);
        Assert.Empty(fixture.ScopePort.IndexedScopes);
    }

    [Fact]
    public void RuleScopeWithOrganizationAnchor_CanBeStoredInRuleInstanceStoreContract()
    {
        ObjectRef organization = OrganizationTestSupport.Organization();
        RuleScope scope = OrganizationRuleScopes.CreateScope(organization).Value;
        RuleInstanceRecord instance = new(
            OrganizationTestSupport.Id(700),
            OrganizationTestSupport.Definition(),
            scope,
            RuleInstanceState.Active,
            1,
            null,
            1,
            null,
            0,
            0,
            null,
            new Gsr.Abstractions.Serialization.SchemaId("gsr.test.rule-state"),
            1,
            ReadOnlyMemory<byte>.Empty,
            Array.Empty<Gsr.Abstractions.Lifecycle.OwnedResourceKey>());
        RecordingRuleInstanceStore store = new();

        Result<Unit> added = store.Add(instance);

        Assert.True(added.IsSuccess, added.Error.Message);
        Result<RuleInstanceRecord> stored = store.Get(instance.InstanceId);
        Assert.True(stored.IsSuccess);
        Assert.Equal(RuleScopeKind.Organization, stored.Value.Scope.Kind);
        Assert.Equal(organization, stored.Value.Scope.Anchor);
        Assert.Equal(OrganizationRuleScopes.CreateScopeKey(organization), stored.Value.Scope.ScopeKey);
    }

    private sealed class RecordingRuleInstanceStore : IRuleInstanceStore
    {
        private readonly Dictionary<StableId, RuleInstanceRecord> _records = new();

        public Result<RuleInstanceRecord> Get(StableId instanceId)
        {
            return _records.TryGetValue(instanceId, out RuleInstanceRecord? record)
                ? Result<RuleInstanceRecord>.Success(record)
                : Result<RuleInstanceRecord>.Failure(new GsrError(ErrorCode.NotFound, "RuleInstanceNotFound"));
        }

        public Result<Unit> Add(RuleInstanceRecord instance)
        {
            Result<Unit> validation = RuleInstanceContractValidator.Validate(instance);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (!_records.TryAdd(instance.InstanceId, instance))
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.DuplicateIdentity, "RuleInstanceAlreadyExists"));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated)
        {
            if (!_records.TryGetValue(expected.InstanceId, out RuleInstanceRecord? current) || !current.Equals(expected))
            {
                return Result<Unit>.Failure(new GsrError(ErrorCode.ConcurrencyConflict, "RuleInstanceConflict"));
            }

            _records[updated.InstanceId] = updated;
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> Remove(StableId instanceId)
        {
            return _records.Remove(instanceId)
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "RuleInstanceNotFound"));
        }
    }
}
