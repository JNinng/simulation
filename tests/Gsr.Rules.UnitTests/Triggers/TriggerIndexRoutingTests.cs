using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Triggers;

public sealed class TriggerIndexRoutingTests
{
    [Fact]
    public void Subscribe_EventPlanAndSignalExactSchemaAndVersion_ReturnsCandidate()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates =
            index.FindCandidates(TriggerTestData.EventSignal());

        Assert.Equal(new[] { instanceId }, candidates);
    }

    [Fact]
    public void Subscribe_EventSignalDifferentKind_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(kindValue: "gsr.events.other-kind"));

        Assert.Empty(candidates);
    }

    [Fact]
    public void Subscribe_EventSignalDifferentSchema_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(schemaId: "gsr.combat.other-event"));

        Assert.Empty(candidates);
    }

    [Fact]
    public void Subscribe_EventSignalDifferentSchemaVersion_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(schemaVersion: 2));

        Assert.Empty(candidates);
    }

    [Fact]
    public void Subscribe_CustomEventTypeKind_MatchesOnlySameKindAndSchema()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerPlan plan = TriggerTestData.EventPlan(kindValue: "gsr.combat.damage-resolved.trigger");
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, "event")).IsSuccess);

        IReadOnlyList<StableId> matching = index.FindCandidates(
            TriggerTestData.EventSignal(kindValue: "gsr.combat.damage-resolved.trigger"));
        IReadOnlyList<StableId> mismatching = index.FindCandidates(
            TriggerTestData.EventSignal(kindValue: "gsr.combat.other"));

        Assert.Equal(new[] { instanceId }, matching);
        Assert.Empty(mismatching);
    }

    [Fact]
    public void Subscribe_DependencyKey_MatchesExactKindAndNamespacedKey()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleDependencyKey dependency = new(RuleDependencyKind.Attribute, "gsr.attributes.health");
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(RuleTriggerPlans.Dependency(dependency), "dirty")).IsSuccess);

        IReadOnlyList<StableId> matching = index.FindCandidates(
            RuleTriggerSignals.Dependency(dependency, 7));
        IReadOnlyList<StableId> differentKey = index.FindCandidates(
            RuleTriggerSignals.Dependency(
                new RuleDependencyKey(RuleDependencyKind.Attribute, "gsr.attributes.mana"),
                7));
        IReadOnlyList<StableId> differentKind = index.FindCandidates(
            RuleTriggerSignals.Dependency(
                new RuleDependencyKey(RuleDependencyKind.Tag, "gsr.attributes.health"),
                7));

        Assert.Equal(new[] { instanceId }, matching);
        Assert.Empty(differentKey);
        Assert.Empty(differentKind);
    }

    [Fact]
    public void Subscribe_MultipleDependencyKeysForOneInstance_MergesWithoutDuplicates()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleDependencyKey health = new(RuleDependencyKind.Attribute, "gsr.attributes.health");
        RuleDependencyKey tag = new(RuleDependencyKind.Tag, "gsr.tags.burning");
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(RuleTriggerPlans.Dependency(health), "health")).IsSuccess);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(RuleTriggerPlans.Dependency(tag), "tag")).IsSuccess);

        Assert.Equal(
            new[] { instanceId },
            index.FindCandidates(RuleTriggerSignals.Dependency(health, 7)));
        Assert.Equal(
            new[] { instanceId },
            index.FindCandidates(RuleTriggerSignals.Dependency(tag, 7)));
    }

    [Fact]
    public void Subscribe_TwoSubscriptionsSameDependencyKey_DeduplicatesCandidate()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleDependencyKey dependency = new(RuleDependencyKind.Field, "gsr.fields.fertility");
        TriggerPlan plan = RuleTriggerPlans.Dependency(dependency);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, "first")).IsSuccess);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, "second")).IsSuccess);

        IReadOnlyList<StableId> candidates =
            index.FindCandidates(RuleTriggerSignals.Dependency(dependency, 7));

        Assert.Equal(new[] { instanceId }, candidates);
    }

    [Fact]
    public void Subscribe_RelationType_MatchesExactIdOnly()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(
                RuleTriggerPlans.RelationType("gsr.relations.alliance"),
                "relation")).IsSuccess);

        IReadOnlyList<StableId> matching =
            index.FindCandidates(RuleTriggerSignals.RelationType("gsr.relations.alliance", 7));
        IReadOnlyList<StableId> different =
            index.FindCandidates(RuleTriggerSignals.RelationType("gsr.relations.enemy", 7));

        Assert.Equal(new[] { instanceId }, matching);
        Assert.Empty(different);
    }

    [Fact]
    public void Subscribe_SpatialPlan_MatchesExactPlanIdOnly()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(
                RuleTriggerPlans.SpatialPlan("gsr.spatial.plots-within-radius"),
                "spatial")).IsSuccess);

        IReadOnlyList<StableId> matching =
            index.FindCandidates(RuleTriggerSignals.SpatialPlan("gsr.spatial.plots-within-radius", 7));
        IReadOnlyList<StableId> different =
            index.FindCandidates(RuleTriggerSignals.SpatialPlan("gsr.spatial.other", 7));

        Assert.Equal(new[] { instanceId }, matching);
        Assert.Empty(different);
    }

    [Fact]
    public void Subscribe_Timer_MatchesDomainAndDueUnitsOnly()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TimeDomainId gameDomain = TriggerTestData.GameDomain;
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(
                RuleTriggerPlans.Timer(gameDomain, 120),
                "timer")).IsSuccess);

        IReadOnlyList<StableId> matching =
            index.FindCandidates(RuleTriggerSignals.Timer(gameDomain, 120, 7));
        IReadOnlyList<StableId> differentDue =
            index.FindCandidates(RuleTriggerSignals.Timer(gameDomain, 121, 7));
        IReadOnlyList<StableId> differentDomain = index.FindCandidates(
            RuleTriggerSignals.Timer(new TimeDomainId("gsr.time.calendar"), 120, 7));

        Assert.Equal(new[] { instanceId }, matching);
        Assert.Empty(differentDue);
        Assert.Empty(differentDomain);
    }

    [Fact]
    public void Subscribe_ExplicitTrigger_MatchesExactKeyOnly()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(
                RuleTriggerPlans.Explicit("gsr.test.explicit.season-start"),
                "explicit")).IsSuccess);

        IReadOnlyList<StableId> matching =
            index.FindCandidates(RuleTriggerSignals.Explicit("gsr.test.explicit.season-start", 7));
        IReadOnlyList<StableId> different =
            index.FindCandidates(RuleTriggerSignals.Explicit("gsr.test.explicit.other", 7));

        Assert.Equal(new[] { instanceId }, matching);
        Assert.Empty(different);
    }

    [Fact]
    public void FindCandidates_UnknownTriggerKind_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(kindValue: "gsr.unknown.trigger"));

        Assert.Empty(candidates);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void FindCandidates_EmptyKind_ReturnsEmpty(string kindValue)
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(kindValue: kindValue));

        Assert.Empty(candidates);
    }

    [Fact]
    public void FindCandidates_EventSignalEmptyPayloadSchema_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(schemaId: " "));

        Assert.Empty(candidates);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void FindCandidates_EventSignalNonPositiveSchemaVersion_ReturnsEmpty(int version)
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(
            TriggerTestData.EventSignal(schemaVersion: version));

        Assert.Empty(candidates);
    }

    [Fact]
    public void FindCandidates_TimerSignalWithoutTimeOrNegativeUnits_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(
                RuleTriggerPlans.Timer(TriggerTestData.GameDomain, 10),
                "timer")).IsSuccess);
        TriggerSignal noTime = new(
            new TriggerKindId(RuleTriggerKinds.Timer),
            7,
            null,
            null,
            new SchemaId(""),
            0,
            ReadOnlyMemory<byte>.Empty,
            null,
            default);
        TriggerSignal negativeTime = RuleTriggerSignals.Timer(
            TriggerTestData.GameDomain,
            -1,
            7);

        Assert.Empty(index.FindCandidates(noTime));
        Assert.Empty(index.FindCandidates(negativeTime));
    }

    [Fact]
    public void FindCandidates_NullSignal_ReturnsEmpty()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        IReadOnlyList<StableId> candidates = index.FindCandidates(null!);

        Assert.Empty(candidates);
    }

    [Fact]
    public void FindCandidates_MultipleInstancesSubscribedOutOfOrder_ReturnsAscendingStableIdOrder()
    {
        TriggerIndex index = new();
        StableId high = TriggerTestData.Stable(30);
        StableId low = TriggerTestData.Stable(2);
        StableId middle = TriggerTestData.Stable(11);
        TriggerSubscription subscription =
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event");
        Assert.True(index.Subscribe(high, subscription).IsSuccess);
        Assert.True(index.Subscribe(low, subscription).IsSuccess);
        Assert.True(index.Subscribe(middle, subscription).IsSuccess);

        IReadOnlyList<StableId> candidates =
            index.FindCandidates(TriggerTestData.EventSignal());

        Assert.Equal(new[] { low, middle, high }, candidates);
    }

    [Fact]
    public void Subscribe_SameStableKeySamePlan_IsIdempotent()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerSubscription subscription =
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event");
        Assert.True(index.Subscribe(instanceId, subscription).IsSuccess);

        Result<Unit> second = index.Subscribe(instanceId, subscription);

        Assert.True(second.IsSuccess);
        Assert.Equal(new[] { instanceId }, index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Subscribe_SameStableKeyDifferentPlan_ReturnsDuplicateIdentity()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        Result<Unit> result = index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(
                TriggerTestData.EventPlan(schemaId: "gsr.combat.other"),
                "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(new[] { instanceId }, index.FindCandidates(TriggerTestData.EventSignal()));
        Assert.Empty(index.FindCandidates(
            TriggerTestData.EventSignal(schemaId: "gsr.combat.other")));
    }

    [Fact]
    public void Subscribe_SameStableKeyDifferentInstance_IsAllowed()
    {
        TriggerIndex index = new();
        StableId first = TriggerTestData.Stable(10);
        StableId second = TriggerTestData.Stable(11);
        TriggerSubscription subscription =
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event");

        Assert.True(index.Subscribe(first, subscription).IsSuccess);
        Assert.True(index.Subscribe(second, subscription).IsSuccess);

        Assert.Equal(
            new[] { first, second },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Subscribe_EmptyStableSubscriptionKey_ReturnsValidationFailed(string key)
    {
        TriggerIndex index = new();

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), key));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Subscribe_EmptyInstanceId_ReturnsInvalidArgument()
    {
        TriggerIndex index = new();

        Result<Unit> result = index.Subscribe(
            default,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Subscribe_NullSubscriptionOrPlan_ReturnsInvalidArgument()
    {
        TriggerIndex index = new();

        Result<Unit> nullSubscription = index.Subscribe(TriggerTestData.Stable(10), null!);
        Result<Unit> nullPlan = index.Subscribe(
            TriggerTestData.Stable(10),
            new TriggerSubscription(null!, "event"));

        Assert.False(nullSubscription.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullSubscription.Error.Code);
        Assert.False(nullPlan.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullPlan.Error.Code);
    }

    [Fact]
    public void Subscribe_EmptyPlanKind_ReturnsValidationFailed()
    {
        TriggerIndex index = new();
        TriggerPlan plan = TriggerTestData.EventPlan(kindValue: " ");

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(plan, "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Subscribe_EmptyPlanSchemaOrKey_ReturnsValidationFailed(string schemaId)
    {
        TriggerIndex index = new();
        TriggerPlan plan = TriggerTestData.EventPlan(schemaId: schemaId);

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(plan, "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    public void Subscribe_NonPositivePlanSchemaVersion_ReturnsValidationFailed(int version)
    {
        TriggerIndex index = new();
        TriggerPlan plan = TriggerTestData.EventPlan(schemaVersion: version);

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(plan, "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Subscribe_TimerPlanMalformedParameters_ReturnsValidationFailed()
    {
        TriggerIndex index = new();
        TriggerPlan plan = new(
            new TriggerKindId(RuleTriggerKinds.Timer),
            new SchemaId(TriggerTestData.GameDomain.Value),
            1,
            new byte[] { 1, 2 });

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(plan, "timer"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Subscribe_TimerPlanNegativeDueUnits_ReturnsValidationFailed()
    {
        TriggerIndex index = new();
        TriggerPlan plan = RuleTriggerPlans.Timer(TriggerTestData.GameDomain, -5);

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(plan, "timer"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Subscribe_UnknownDependencyKindPrefix_ReturnsValidationFailed()
    {
        TriggerIndex index = new();
        TriggerPlan plan = new(
            new TriggerKindId(RuleTriggerKinds.DependencyPrefix + "unknown"),
            new SchemaId("gsr.test.key"),
            1,
            ReadOnlyMemory<byte>.Empty);

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(plan, "dependency"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Unsubscribe_ExistingKey_RemovesCandidate()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        Result<Unit> result = index.Unsubscribe(instanceId, "event");

        Assert.True(result.IsSuccess);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Unsubscribe_OneOfDuplicateRouteSubscriptions_KeepsCandidateUntilLastRemoved()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerPlan plan = TriggerTestData.EventPlan();
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, "first")).IsSuccess);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, "second")).IsSuccess);

        Assert.True(index.Unsubscribe(instanceId, "first").IsSuccess);
        IReadOnlyList<StableId> afterFirst =
            index.FindCandidates(TriggerTestData.EventSignal());
        Assert.True(index.Unsubscribe(instanceId, "second").IsSuccess);
        IReadOnlyList<StableId> afterSecond =
            index.FindCandidates(TriggerTestData.EventSignal());

        Assert.Equal(new[] { instanceId }, afterFirst);
        Assert.Empty(afterSecond);
    }

    [Fact]
    public void Unsubscribe_MissingKeyOrInstance_IsIdempotent()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        Result<Unit> missingKey = index.Unsubscribe(instanceId, "missing");
        Result<Unit> missingInstance =
            index.Unsubscribe(TriggerTestData.Stable(11), "event");

        Assert.True(missingKey.IsSuccess);
        Assert.True(missingInstance.IsSuccess);
        Assert.Equal(new[] { instanceId }, index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Unsubscribe_RepeatedKey_IsIdempotent()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        Result<Unit> first = index.Unsubscribe(instanceId, "event");
        Result<Unit> second = index.Unsubscribe(instanceId, "event");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Unsubscribe_EmptyIdentifierOrKey_ReturnsInvalidArgument()
    {
        TriggerIndex index = new();

        Result<Unit> emptyId = index.Unsubscribe(default, "event");
        Result<Unit> emptyKey = index.Unsubscribe(TriggerTestData.Stable(10), " ");

        Assert.False(emptyId.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, emptyId.Error.Code);
        Assert.False(emptyKey.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, emptyKey.Error.Code);
    }

    [Fact]
    public void Subscribe_WhenStoreWiredAndInstanceMissing_ReturnsNotFound()
    {
        RuleInstanceStore store = new();
        TriggerIndex index = new(store);

        Result<Unit> result = index.Subscribe(
            TriggerTestData.Stable(10),
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Subscribe_WhenStoreWiredAndInstanceSuspended_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            TriggerTestData.Stable(10),
            RuleInstanceState.Suspended);
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new(store);

        Result<Unit> result = index.Subscribe(
            instance.InstanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void Subscribe_WhenDefinitionProviderReportsStaleDefinition_ReturnsValidationFailed()
    {
        RuleInstanceStore store = new();
        DefinitionRef stale = TriggerTestData.DefinitionRef(hash: "sha256:old");
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            TriggerTestData.Stable(10),
            RuleInstanceState.Active,
            stale);
        Assert.True(store.Add(instance).IsSuccess);
        FakeDefinitionProvider provider = new();
        provider.SetActive(TriggerTestData.DefinitionRef(hash: "sha256:new"));
        TriggerIndex index = new(store, provider);

        Result<Unit> result = index.Subscribe(
            instance.InstanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Subscribe_WhenDefinitionProviderMatchesDefinition_Succeeds()
    {
        RuleInstanceStore store = new();
        DefinitionRef definition = TriggerTestData.DefinitionRef();
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            TriggerTestData.Stable(10),
            RuleInstanceState.Active,
            definition);
        Assert.True(store.Add(instance).IsSuccess);
        FakeDefinitionProvider provider = new();
        provider.SetActive(definition);
        TriggerIndex index = new(store, provider);

        Result<Unit> result = index.Subscribe(
            instance.InstanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event"));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void FindCandidates_RepeatedSignal_ReturnsSameDeterministicList()
    {
        TriggerIndex index = new();
        StableId first = TriggerTestData.Stable(10);
        StableId second = TriggerTestData.Stable(2);
        TriggerSubscription subscription =
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event");
        Assert.True(index.Subscribe(first, subscription).IsSuccess);
        Assert.True(index.Subscribe(second, subscription).IsSuccess);
        TriggerSignal signal = TriggerTestData.EventSignal();

        IReadOnlyList<StableId> firstResult = index.FindCandidates(signal);
        IReadOnlyList<StableId> secondResult = index.FindCandidates(signal);

        Assert.Equal(new[] { second, first }, firstResult);
        Assert.Equal(firstResult.ToArray(), secondResult.ToArray());
    }

    [Fact]
    public void FindCandidates_DoesNotMutateSignalPayload()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);
        byte[] payload = new byte[] { 1, 2, 3 };
        TriggerSignal signal = TriggerTestData.EventSignal(payload: payload);

        _ = index.FindCandidates(signal);

        Assert.Equal(new byte[] { 1, 2, 3 }, payload);
        Assert.Equal(new byte[] { 1, 2, 3 }, signal.Payload.ToArray());
    }
}
