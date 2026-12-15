using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Domains.Organization.Runtime;
using Gsr.Events.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

internal static class OrganizationTestSupport
{
    public static readonly WorldId World = new(11UL, 12UL);
    public static readonly WorldId OtherWorld = new(21UL, 22UL);
    public static readonly TimeDomainId ClockDomain = new("gsr.time.game");

    public const string OrganizationKind = "gsr.organization";
    public const string MemberKind = "gsr.member";
    public const string MembershipRelationValue = "gsr.organization.membership";
    public const string AttributeValue = "standing";
    public const string StackingGroupValue = "organization-policy";

    public static StableId Id(ulong seed) => new(seed + 1_000UL, seed + 2_000UL);

    public static ObjectRef Ref(string kind, ulong seed, WorldId? world = null)
    {
        Result<ObjectKindId> kindResult = ObjectKindId.Create(kind);
        Assert.True(kindResult.IsSuccess, kindResult.Error.Message);
        Result<ObjectRef> reference = ObjectRef.Create(world ?? World, kindResult.Value, Id(seed));
        Assert.True(reference.IsSuccess, reference.Error.Message);
        return reference.Value;
    }

    public static ObjectRef Organization(ulong seed = 1, WorldId? world = null)
        => Ref(OrganizationKind, seed, world);

    public static ObjectRef Member(ulong seed = 2, WorldId? world = null)
        => Ref(MemberKind, seed, world);

    public static DefinitionRef Definition(
        string name = "policy-a",
        string hash = "hash-a",
        int major = 1,
        int minor = 0,
        int patch = 0)
    {
        Result<DefinitionId> id = DefinitionId.Create("test.organization", name);
        Assert.True(id.IsSuccess, id.Error.Message);
        return new DefinitionRef(id.Value, new DefinitionVersion(major, minor, patch), hash);
    }

    public static RelationTypeId MembershipRelation => new(MembershipRelationValue);

    public static RelationTypeRegistry Registry(
        bool allowSelfEdge = false,
        RelationMultiplicity multiplicity = RelationMultiplicity.ManyToMany,
        RelationUniqueKeyKind uniqueKey = RelationUniqueKeyKind.None,
        params ObjectKindId[] sourceKinds)
    {
        RelationTypeRegistry registry = new();
        Result<RelationEndpointKindRule> sourceRule = sourceKinds.Length == 0
            ? RelationEndpointKindRule.Create(true, null)
            : RelationEndpointKindRule.Create(false, sourceKinds);
        Assert.True(sourceRule.IsSuccess, sourceRule.Error.Message);
        RelationTypeDescriptor descriptor = new(
            MembershipRelation,
            multiplicity,
            uniqueKey,
            sourceRule.Value,
            RelationEndpointKindRule.Any,
            new SchemaId("gsr.organization.membership.attributes"),
            1,
            RelationEndpointDeletePolicy.Cascade,
            allowSelfEdge);
        Result<Unit> registered = registry.Register(descriptor);
        Assert.True(registered.IsSuccess, registered.Error.Message);
        return registry;
    }

    public static OrganizationPolicy Policy(
        DefinitionRef? definition = null,
        RelationTypeId? membershipRelation = null,
        bool allowSelfJoin = false,
        int maximumMembers = 0,
        string stateSchema = "gsr.organization.state",
        int stateSchemaVersion = 1)
    {
        return new OrganizationPolicy(
            definition ?? Definition(),
            membershipRelation ?? MembershipRelation,
            allowSelfJoin,
            maximumMembers,
            new SchemaId(stateSchema),
            stateSchemaVersion);
    }

    public static AttributeDefinition AttributeDefinition(string attributeId = AttributeValue)
    {
        return new AttributeDefinition(
            new AttributeId(attributeId),
            new SchemaId("gsr.test.organization.attributes"),
            1,
            "gsr.unit.standing",
            Fixed64.FromInt64(0),
            Fixed64.FromInt64(100),
            new AttributeValue(Fixed64.FromInt64(10), "gsr.unit.standing"),
            Array.Empty<AttributeId>(),
            new[]
            {
                new StackingGroupDefinition(StackingGroupValue, StackingPolicy.Sum, 0, 10),
            },
            false);
    }

    public static OrganizationModifierContribution Contribution(
        string attributeId = AttributeValue,
        ModifierOperation operation = ModifierOperation.FlatAdd,
        long amount = 5,
        string stackingGroup = StackingGroupValue,
        int priority = 1)
    {
        return new OrganizationModifierContribution(
            new AttributeId(attributeId),
            operation,
            Fixed64.FromInt64(amount),
            stackingGroup,
            priority);
    }

    public static CommandContext Context(
        long tick = 5,
        WorldId? world = null,
        bool authorized = true,
        string issuer = "test.issuer",
        ulong causalitySeed = 900)
    {
        return new CommandContext(
            world ?? World,
            tick,
            issuer,
            new CausalityId(Id(causalitySeed)),
            authorized);
    }

    public static CreateOrganizationCommand CreateCommand(
        ObjectRef organization,
        DefinitionRef policyDefinition,
        ObjectRef founder,
        ulong seed = 1,
        string? key = null,
        CausalityId? causality = null)
    {
        return new CreateOrganizationCommand(
            new CommandId(Id(seed)),
            OrganizationCommandSchemas.CreateOrganization,
            OrganizationCommandSchemas.SchemaVersion,
            organization,
            policyDefinition,
            founder,
            new IdempotencyKey(key ?? "key-create-" + seed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            causality ?? new CausalityId(Id(900 + seed)));
    }

    public static SetOrganizationPolicyCommand SetPolicyCommand(
        ObjectRef organization,
        DefinitionRef policyDefinition,
        long expectedVersion,
        ulong seed,
        string? key = null,
        CausalityId? causality = null)
    {
        return new SetOrganizationPolicyCommand(
            new CommandId(Id(seed)),
            OrganizationCommandSchemas.SetOrganizationPolicy,
            OrganizationCommandSchemas.SchemaVersion,
            organization,
            policyDefinition,
            expectedVersion,
            new IdempotencyKey(key ?? "key-set-policy-" + seed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            causality ?? new CausalityId(Id(900 + seed)));
    }

    public static DissolveOrganizationCommand DissolveCommand(
        ObjectRef organization,
        long expectedVersion,
        ulong seed,
        string? key = null,
        CausalityId? causality = null)
    {
        return new DissolveOrganizationCommand(
            new CommandId(Id(seed)),
            OrganizationCommandSchemas.DissolveOrganization,
            OrganizationCommandSchemas.SchemaVersion,
            organization,
            expectedVersion,
            new IdempotencyKey(key ?? "key-dissolve-" + seed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            causality ?? new CausalityId(Id(900 + seed)));
    }

    public static JoinOrganizationMemberCommand JoinCommand(
        ObjectRef organization,
        ObjectRef member,
        long expectedVersion,
        ulong seed,
        string? key = null,
        CausalityId? causality = null)
    {
        return new JoinOrganizationMemberCommand(
            new CommandId(Id(seed)),
            OrganizationCommandSchemas.JoinOrganizationMember,
            OrganizationCommandSchemas.SchemaVersion,
            organization,
            member,
            expectedVersion,
            new IdempotencyKey(key ?? "key-join-" + seed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            causality ?? new CausalityId(Id(900 + seed)));
    }

    public static RemoveOrganizationMemberCommand RemoveCommand(
        ObjectRef organization,
        ObjectRef member,
        long expectedVersion,
        ulong seed,
        string? key = null,
        CausalityId? causality = null)
    {
        return new RemoveOrganizationMemberCommand(
            new CommandId(Id(seed)),
            OrganizationCommandSchemas.RemoveOrganizationMember,
            OrganizationCommandSchemas.SchemaVersion,
            organization,
            member,
            expectedVersion,
            new IdempotencyKey(key ?? "key-remove-" + seed.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            causality ?? new CausalityId(Id(900 + seed)));
    }

    public static SnapshotContext SnapshotContext(
        long tick = 10,
        long generation = 1,
        WorldId? world = null)
    {
        return new SnapshotContext(
            world ?? World,
            tick,
            generation,
            "10.0.0",
            "content-hash-test");
    }

    public static void AssertAccepted(CommandResult result)
    {
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
    }

    public static void AssertRejected(CommandResult result, ErrorCode code, string? reasonContains = null)
    {
        Assert.False(result.Accepted);
        Assert.Equal(code, result.ErrorCode);
        Assert.Empty(result.Events);
        if (reasonContains is not null)
        {
            Assert.Contains(reasonContains, result.Reason, StringComparison.Ordinal);
        }
    }

    public static void AssertFailure<T>(Result<T> result, ErrorCode code, string? reason = null)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(code, result.Error.Code);
        if (reason is not null)
        {
            Assert.Equal(reason, result.Error.Message);
        }
    }

    public static void AssertFailure(Result<Unit> result, ErrorCode code, string? reason = null)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(code, result.Error.Code);
        if (reason is not null)
        {
            Assert.Equal(reason, result.Error.Message);
        }
    }
}

internal sealed class TestRelationService : IRelationService
{
    public TestRelationService(RelationService inner)
    {
        Inner = inner;
    }

    public RelationService Inner { get; }

    public List<string> Calls { get; } = new();

    public GsrError? AddFailure { get; set; }

    public int AddFailuresRemaining { get; set; }

    public GsrError? RemoveFailure { get; set; }

    public int RemoveFailuresRemaining { get; set; }

    public Result<RelationEdgeId> Add(RelationEdge edge, IdempotencyKey key)
    {
        Calls.Add("Add");
        if (AddFailure is { } error && AddFailuresRemaining > 0)
        {
            AddFailuresRemaining--;
            return Result<RelationEdgeId>.Failure(error);
        }

        return Inner.Add(edge, key);
    }

    public Result<Unit> Remove(RelationEdgeId edgeId, long expectedVersion)
    {
        Calls.Add("Remove");
        if (RemoveFailure is { } error && RemoveFailuresRemaining > 0)
        {
            RemoveFailuresRemaining--;
            return Result<Unit>.Failure(error);
        }

        return Inner.Remove(edgeId, expectedVersion);
    }

    public Result<Unit> Update(RelationEdge edge, long expectedVersion) => Inner.Update(edge, expectedVersion);

    public IReadOnlyList<RelationEdge> QueryOutgoing(ObjectRef source, RelationTypeId type)
        => Inner.QueryOutgoing(source, type);

    public IReadOnlyList<RelationEdge> QueryIncoming(ObjectRef target, RelationTypeId type)
        => Inner.QueryIncoming(target, type);
}

internal sealed class TestModifierStore : IModifierStore
{
    public TestModifierStore(ModifierStore inner)
    {
        Inner = inner;
    }

    public ModifierStore Inner { get; }

    public List<string> Calls { get; } = new();

    public GsrError? AddFailure { get; set; }

    public int AddFailuresRemaining { get; set; }

    public int? FailAddAtCall { get; set; }

    public int AddCallCount { get; private set; }

    public GsrError? RemoveFailure { get; set; }

    public int RemoveFailuresRemaining { get; set; }

    public int? FailRemoveAtCall { get; set; }

    public int RemoveCallCount { get; private set; }

    public Result<Unit> Add(ModifierRecord modifier)
    {
        Calls.Add("Add");
        AddCallCount++;
        if (AddFailure is { } error &&
            (FailAddAtCall == AddCallCount ||
             (FailAddAtCall is null && AddFailuresRemaining > 0)))
        {
            if (FailAddAtCall is null)
            {
                AddFailuresRemaining--;
            }

            return Result<Unit>.Failure(error);
        }

        return Inner.Add(modifier);
    }

    public Result<Unit> Remove(ModifierId modifierId)
    {
        Calls.Add("Remove");
        RemoveCallCount++;
        if (RemoveFailure is { } error &&
            (FailRemoveAtCall == RemoveCallCount ||
             (FailRemoveAtCall is null && RemoveFailuresRemaining > 0)))
        {
            if (FailRemoveAtCall is null)
            {
                RemoveFailuresRemaining--;
            }

            return Result<Unit>.Failure(error);
        }

        return Inner.Remove(modifierId);
    }

    public IReadOnlyList<ModifierRecord> GetFor(AttributeKey key) => Inner.GetFor(key);
}

internal sealed class RecordingRuleScopePort : IOrganizationRuleScopePort
{
    public List<string> Calls { get; } = new();

    public List<OrganizationScopeChange> ScopeChanges { get; } = new();

    public List<OrganizationScopeCleanupRequest> Cleanups { get; } = new();

    public Dictionary<ObjectRef, OrganizationScopeChange> IndexedScopes { get; } = new();

    public int ApplyFailuresRemaining { get; set; }

    public int CleanupFailuresRemaining { get; set; }

    public GsrError ApplyFailure { get; set; } = new(ErrorCode.DomainRejected, "ScopeApplyFailed", "test");

    public GsrError CleanupFailure { get; set; } = new(ErrorCode.DomainRejected, "ScopeCleanupFailed", "test");

    public Result<Unit> ApplyScopeChange(in OrganizationScopeChange change)
    {
        Calls.Add("Apply:" + change.Kind);
        ScopeChanges.Add(change);
        if (ApplyFailuresRemaining > 0)
        {
            ApplyFailuresRemaining--;
            return Result<Unit>.Failure(ApplyFailure);
        }

        if (change.Kind is OrganizationScopeChangeKind.Created or OrganizationScopeChangeKind.PolicyChanged)
        {
            Result<RuleScope> scope = OrganizationRuleScopes.CreateScope(change.Organization);
            if (!scope.IsSuccess)
            {
                return Result<Unit>.Failure(scope.Error);
            }

            IndexedScopes[change.Organization] = change;
        }
        else
        {
            IndexedScopes.Remove(change.Organization);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> CleanupScope(in OrganizationScopeCleanupRequest request)
    {
        Calls.Add("Cleanup");
        Cleanups.Add(request);
        if (CleanupFailuresRemaining > 0)
        {
            CleanupFailuresRemaining--;
            return Result<Unit>.Failure(CleanupFailure);
        }

        IndexedScopes.Remove(request.Organization);
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class FakeReferenceChecker : IOrganizationReferenceChecker
{
    public List<OrganizationReference> References { get; } = new();

    public GsrError? Failure { get; set; }

    public int Calls { get; private set; }

    public Result<IReadOnlyList<OrganizationReference>> FindExternalReferences(ObjectRef organization)
    {
        Calls++;
        if (Failure is { } failure)
        {
            return Result<IReadOnlyList<OrganizationReference>>.Failure(failure);
        }

        return Result<IReadOnlyList<OrganizationReference>>.Success(
            Array.AsReadOnly(References.ToArray()));
    }
}

internal sealed class FakeTimeProvider : IOrganizationTimeProvider
{
    public TimePoint Now { get; set; } = new(OrganizationTestSupport.ClockDomain, 100);

    public GsrError? Failure { get; set; }

    public Result<TimePoint> GetNow()
    {
        return Failure is { } failure
            ? Result<TimePoint>.Failure(failure)
            : Result<TimePoint>.Success(Now);
    }
}

internal sealed class TestDefinitionProvider : IDefinitionProvider
{
    private readonly Dictionary<DefinitionRef, DefinitionRecord> _records = new();

    public Result<Unit> Add(DefinitionRef reference)
    {
        DefinitionRecord record = new(
            reference,
            new SchemaId("gsr.organization.policy"),
            1,
            "gsr.organization",
            true,
            ReadOnlyMemory<byte>.Empty);
        _records[reference] = record;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Remove(DefinitionRef reference)
    {
        return _records.Remove(reference)
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "DefinitionNotFound"));
    }

    public Result<DefinitionRecord> Get(DefinitionRef reference)
    {
        return _records.TryGetValue(reference, out DefinitionRecord? record)
            ? Result<DefinitionRecord>.Success(record)
            : Result<DefinitionRecord>.Failure(new GsrError(
                ErrorCode.NotFound,
                "DefinitionNotFound",
                $"Definition '{reference.Id.Namespace}.{reference.Id.Name}' was not found."));
    }

    public Result<DefinitionRef> Resolve(DefinitionId id)
    {
        List<DefinitionRef> matches = new();
        foreach (DefinitionRef reference in _records.Keys)
        {
            if (reference.Id == id)
            {
                matches.Add(reference);
            }
        }

        if (matches.Count == 0)
        {
            return Result<DefinitionRef>.Failure(new GsrError(ErrorCode.NotFound, "DefinitionNotFound"));
        }

        matches.Sort(static (left, right) => left.Version.CompareTo(right.Version));
        return Result<DefinitionRef>.Success(matches[^1]);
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

    public IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix)
    {
        List<DefinitionRef> matches = new();
        foreach (DefinitionRef reference in _records.Keys)
        {
            string fullName = reference.Id.Namespace + "." + reference.Id.Name;
            if (fullName.StartsWith(namespacedPrefix ?? string.Empty, StringComparison.Ordinal))
            {
                matches.Add(reference);
            }
        }

        matches.Sort(CompareDefinitions);
        return Array.AsReadOnly(matches.ToArray());
    }
}

internal sealed class OrganizationFixture
{
    public OrganizationFixture(
        WorldId? world = null,
        bool allowSelfEdge = false,
        RelationMultiplicity multiplicity = RelationMultiplicity.ManyToMany,
        RelationUniqueKeyKind uniqueKey = RelationUniqueKeyKind.None,
        bool allowSelfJoin = false,
        int maximumMembers = 0,
        bool withModifiers = false,
        bool withScopePort = true,
        bool withReferenceChecker = false,
        OrganizationReferenceRemovalPolicy referencePolicy = OrganizationReferenceRemovalPolicy.Allow,
        OrganizationState terminalState = OrganizationState.Dissolved,
        bool wrapRelations = false,
        bool registerPolicy = true,
        DefinitionRef? policyDefinition = null,
        OrganizationPolicy? policyOverride = null,
        RelationTypeRegistry? registryOverride = null,
        IRelationService? relationServiceOverride = null,
        bool withDefinitionProvider = true,
        IReadOnlyList<OrganizationModifierContribution>? contributionsOverride = null,
        string stateSchema = "gsr.organization.state",
        int stateSchemaVersion = 1)
    {
        World = world ?? OrganizationTestSupport.World;
        DefinitionRef definition = policyDefinition ?? OrganizationTestSupport.Definition();
        Policy = policyOverride ?? OrganizationTestSupport.Policy(
            definition,
            allowSelfJoin: allowSelfJoin,
            maximumMembers: maximumMembers,
            stateSchema: stateSchema,
            stateSchemaVersion: stateSchemaVersion);
        Definition = Policy.Definition;
        definition = Definition;

        if (registryOverride is not null && relationServiceOverride is not null)
        {
            Registry = registryOverride;
            RelationsService = relationServiceOverride;
            InnerRelations = relationServiceOverride as RelationService
                ?? throw new ArgumentException("relationServiceOverride must be a concrete RelationService.");
            RelationWrapper = null;
        }
        else
        {
            ObjectKindId organizationKind = ObjectKindId.Create(OrganizationTestSupport.OrganizationKind).Value;
            Registry = OrganizationTestSupport.Registry(
                allowSelfEdge,
                multiplicity,
                uniqueKey,
                organizationKind);
            InnerRelations = new RelationService(Registry);
            if (wrapRelations)
            {
                RelationWrapper = new TestRelationService(InnerRelations);
                RelationsService = RelationWrapper;
            }
            else
            {
                RelationWrapper = null;
                RelationsService = InnerRelations;
            }
        }

        AttributeDefinitions = new AttributeRegistry();
        Result<Unit> attributeRegistration =
            AttributeDefinitions.Register(OrganizationTestSupport.AttributeDefinition());
        Assert.True(attributeRegistration.IsSuccess, attributeRegistration.Error.Message);
        InnerModifierStore = new ModifierStore(AttributeDefinitions);
        ModifierStore = new TestModifierStore(InnerModifierStore);

        Contributions = contributionsOverride is not null
            ? new List<OrganizationModifierContribution>(contributionsOverride)
            : withModifiers
                ? new List<OrganizationModifierContribution> { OrganizationTestSupport.Contribution() }
                : new List<OrganizationModifierContribution>();

        ScopePort = new RecordingRuleScopePort();
        ReferenceChecker = new FakeReferenceChecker();
        TimeProvider = new FakeTimeProvider();
        DefinitionProvider = new TestDefinitionProvider();
        Result<Unit> definitionRegistration = DefinitionProvider.Add(definition);
        Assert.True(definitionRegistration.IsSuccess, definitionRegistration.Error.Message);

        List<OrganizationPolicy> policies = new();
        if (registerPolicy)
        {
            policies.Add(Policy);
        }

        OrganizationHandlerOptions options = new()
        {
            RelationTypes = Registry,
            ModifierStore = this.ModifierStore,
            ModifierContributions = Contributions.ToArray(),
            RuleScopePort = withScopePort ? ScopePort : null,
            ReferenceChecker = withReferenceChecker || referencePolicy != OrganizationReferenceRemovalPolicy.Allow
                ? ReferenceChecker
                : null,
            DefinitionProvider = withDefinitionProvider ? DefinitionProvider : null,
            TimeProvider = TimeProvider,
            ReferencePolicy = referencePolicy,
            TerminalState = terminalState,
            Policies = policies.ToArray(),
        };

        Handler = new OrganizationCommandHandler(RelationsService, options);
        Participant = new OrganizationSnapshotParticipant(Handler);
    }

    public WorldId World { get; }

    public DefinitionRef Definition { get; }

    public OrganizationPolicy Policy { get; }

    public RelationTypeRegistry Registry { get; }

    public RelationService InnerRelations { get; }

    public IRelationService RelationsService { get; }

    public TestRelationService? RelationWrapper { get; }

    public AttributeRegistry AttributeDefinitions { get; }

    public ModifierStore InnerModifierStore { get; }

    public TestModifierStore ModifierStore { get; }

    public List<OrganizationModifierContribution> Contributions { get; }

    public RecordingRuleScopePort ScopePort { get; }

    public FakeReferenceChecker ReferenceChecker { get; }

    public FakeTimeProvider TimeProvider { get; }

    public TestDefinitionProvider DefinitionProvider { get; }

    public OrganizationCommandHandler Handler { get; }

    public OrganizationSnapshotParticipant Participant { get; }
}

public sealed class OrganizationTestSupportTests
{
    [Fact]
    public void Fixture_DefaultConfiguration_ExposesExpectedParticipantIdentity()
    {
        OrganizationFixture fixture = new();

        Assert.Equal("gsr.organization", fixture.Participant.ParticipantId);
        Assert.Equal(500, fixture.Participant.CaptureOrder);
        Assert.Equal(OrganizationSnapshotSchema.Schema, OrganizationSnapshotSchema.Schema);
    }
}
