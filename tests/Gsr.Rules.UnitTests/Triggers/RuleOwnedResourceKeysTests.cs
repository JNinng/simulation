using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Triggers;

public sealed class RuleOwnedResourceKeysTests
{
    [Fact]
    public void CreateSubscriptionKey_SameOwnerAndKey_IsDeterministic()
    {
        StableId owner = TriggerTestData.Stable(10);

        OwnedResourceKey first =
            RuleOwnedResourceKeys.CreateSubscriptionKey(owner, "trigger/0000/event").Value;
        OwnedResourceKey second =
            RuleOwnedResourceKeys.CreateSubscriptionKey(owner, "trigger/0000/event").Value;

        Assert.Equal(first, second);
        Assert.Equal(RuleOwnedResourceKeys.SubscriptionResourceKindId, first.ResourceKindId);
        Assert.Equal(owner, first.OwnerInstanceId);
        Assert.False(first.ResourceId.IsEmpty);
    }

    [Fact]
    public void CreateSubscriptionKey_DifferentStableKey_ProducesDifferentResourceId()
    {
        StableId owner = TriggerTestData.Stable(10);

        OwnedResourceKey first =
            RuleOwnedResourceKeys.CreateSubscriptionKey(owner, "first").Value;
        OwnedResourceKey second =
            RuleOwnedResourceKeys.CreateSubscriptionKey(owner, "second").Value;

        Assert.NotEqual(first.ResourceId, second.ResourceId);
    }

    [Fact]
    public void CreateSubscriptionKey_DifferentOwner_ProducesDifferentResourceId()
    {
        OwnedResourceKey first = RuleOwnedResourceKeys
            .CreateSubscriptionKey(TriggerTestData.Stable(10), "first")
            .Value;
        OwnedResourceKey second = RuleOwnedResourceKeys
            .CreateSubscriptionKey(TriggerTestData.Stable(11), "first")
            .Value;

        Assert.NotEqual(first.ResourceId, second.ResourceId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void CreateSubscriptionKey_EmptyStableKey_ReturnsInvalidArgument(string? key)
    {
        Result<OwnedResourceKey> result =
            RuleOwnedResourceKeys.CreateSubscriptionKey(TriggerTestData.Stable(10), key!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void CreateSubscriptionKey_EmptyOwner_ReturnsInvalidArgument()
    {
        Result<OwnedResourceKey> result =
            RuleOwnedResourceKeys.CreateSubscriptionKey(default, "first");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void CreateTimerKey_ValidIds_UsesTimerResourceKindAndTimerId()
    {
        StableId owner = TriggerTestData.Stable(10);
        StableId timerId = TriggerTestData.Stable(50);

        Result<OwnedResourceKey> result = RuleOwnedResourceKeys.CreateTimerKey(owner, timerId);

        Assert.True(result.IsSuccess);
        Assert.Equal(RuleOwnedResourceKeys.TimerResourceKindId, result.Value.ResourceKindId);
        Assert.Equal(owner, result.Value.OwnerInstanceId);
        Assert.Equal(timerId, result.Value.ResourceId);
    }

    [Fact]
    public void CreateTimerKey_EmptyOwnerOrTimer_ReturnsInvalidArgument()
    {
        Result<OwnedResourceKey> emptyOwner =
            RuleOwnedResourceKeys.CreateTimerKey(default, TriggerTestData.Stable(50));
        Result<OwnedResourceKey> emptyTimer =
            RuleOwnedResourceKeys.CreateTimerKey(TriggerTestData.Stable(10), default);

        Assert.False(emptyOwner.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, emptyOwner.Error.Code);
        Assert.False(emptyTimer.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, emptyTimer.Error.Code);
    }

    [Fact]
    public void CreateStableTriggerSubscriptionKey_SameOrdinalAndPlan_IsDeterministic()
    {
        TriggerPlan plan = TriggerTestData.EventPlan();

        Result<string> first =
            RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(0, plan);
        Result<string> second =
            RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(0, plan);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value, second.Value);
        Assert.False(string.IsNullOrWhiteSpace(first.Value));
    }

    [Fact]
    public void CreateStableTriggerSubscriptionKey_DifferentOrdinalOrPlan_ProducesDifferentKey()
    {
        TriggerPlan plan = TriggerTestData.EventPlan();
        TriggerPlan other = TriggerTestData.EventPlan(schemaId: "gsr.combat.other");

        string baseline = RuleOwnedResourceKeys
            .CreateStableTriggerSubscriptionKey(0, plan)
            .Value;
        string otherOrdinal = RuleOwnedResourceKeys
            .CreateStableTriggerSubscriptionKey(1, plan)
            .Value;
        string otherPlan = RuleOwnedResourceKeys
            .CreateStableTriggerSubscriptionKey(0, other)
            .Value;

        Assert.NotEqual(baseline, otherOrdinal);
        Assert.NotEqual(baseline, otherPlan);
    }

    [Fact]
    public void CreateStableTriggerSubscriptionKey_NegativeOrdinal_ReturnsInvalidArgument()
    {
        Result<string> result = RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(
            -1,
            TriggerTestData.EventPlan());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void CreateStableTriggerSubscriptionKey_InvalidPlan_ReturnsFailure()
    {
        TriggerPlan invalid = TriggerTestData.EventPlan(schemaId: " ");
        TriggerPlan emptyKind = TriggerTestData.EventPlan(kindValue: " ");
        TriggerPlan zeroVersion = TriggerTestData.EventPlan(schemaVersion: 0);

        Assert.Equal(
            ErrorCode.ValidationFailed,
            RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(0, invalid).Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(0, emptyKind).Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(0, zeroVersion).Error.Code);
        Assert.Equal(
            ErrorCode.InvalidArgument,
            RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(0, null!).Error.Code);
    }

    [Fact]
    public void Add_Resources_ReturnsCanonicallySortedUniqueListAndIsIdempotent()
    {
        StableId owner = TriggerTestData.Stable(10);
        OwnedResourceKey timerKey = RuleOwnedResourceKeys
            .CreateTimerKey(owner, TriggerTestData.Stable(5))
            .Value;
        OwnedResourceKey subscriptionKey = RuleOwnedResourceKeys
            .CreateSubscriptionKey(owner, "first")
            .Value;
        IReadOnlyList<OwnedResourceKey> empty = Array.Empty<OwnedResourceKey>();

        Result<IReadOnlyList<OwnedResourceKey>> first =
            RuleOwnedResourceKeys.Add(empty, timerKey);
        Assert.True(first.IsSuccess);
        Result<IReadOnlyList<OwnedResourceKey>> second =
            RuleOwnedResourceKeys.Add(first.Value, subscriptionKey);
        Assert.True(second.IsSuccess);
        Result<IReadOnlyList<OwnedResourceKey>> duplicate =
            RuleOwnedResourceKeys.Add(second.Value, timerKey);

        Assert.True(duplicate.IsSuccess);
        Assert.Equal(
            new[] { subscriptionKey, timerKey },
            second.Value.ToArray());
        Assert.Equal(second.Value.ToArray(), duplicate.Value.ToArray());
    }

    [Fact]
    public void Remove_Resources_IsIdempotentAndPreservesCanonicalOrder()
    {
        StableId owner = TriggerTestData.Stable(10);
        OwnedResourceKey first = RuleOwnedResourceKeys
            .CreateSubscriptionKey(owner, "first")
            .Value;
        OwnedResourceKey second = RuleOwnedResourceKeys
            .CreateTimerKey(owner, TriggerTestData.Stable(5))
            .Value;
        IReadOnlyList<OwnedResourceKey> all = new[] { second, first };

        Result<IReadOnlyList<OwnedResourceKey>> removedFirst =
            RuleOwnedResourceKeys.Remove(all, first);
        Result<IReadOnlyList<OwnedResourceKey>> removedAgain =
            RuleOwnedResourceKeys.Remove(removedFirst.Value, first);

        Assert.True(removedFirst.IsSuccess);
        Assert.Equal(new[] { second }, removedFirst.Value.ToArray());
        Assert.True(removedAgain.IsSuccess);
        Assert.Equal(new[] { second }, removedAgain.Value.ToArray());
    }

    [Fact]
    public void Add_DifferentOwnerResource_ReturnsValidationFailed()
    {
        OwnedResourceKey existing = RuleOwnedResourceKeys
            .CreateTimerKey(TriggerTestData.Stable(10), TriggerTestData.Stable(5))
            .Value;
        OwnedResourceKey otherOwner = RuleOwnedResourceKeys
            .CreateTimerKey(TriggerTestData.Stable(11), TriggerTestData.Stable(6))
            .Value;

        Result<IReadOnlyList<OwnedResourceKey>> result =
            RuleOwnedResourceKeys.Add(new[] { existing }, otherOwner);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_InvalidOrDuplicateInputList_ReturnsValidationFailed()
    {
        OwnedResourceKey resource = RuleOwnedResourceKeys
            .CreateTimerKey(TriggerTestData.Stable(10), TriggerTestData.Stable(5))
            .Value;

        Result<IReadOnlyList<OwnedResourceKey>> duplicate =
            RuleOwnedResourceKeys.Add(new[] { resource, resource }, resource);
        Result<IReadOnlyList<OwnedResourceKey>> invalidResource =
            RuleOwnedResourceKeys.Add(Array.Empty<OwnedResourceKey>(), default);
        Result<IReadOnlyList<OwnedResourceKey>> nullList =
            RuleOwnedResourceKeys.Add(null, resource);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, duplicate.Error.Code);
        Assert.False(invalidResource.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, invalidResource.Error.Code);
        Assert.False(nullList.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, nullList.Error.Code);
    }

    [Fact]
    public void AddResource_ValidOwnedKey_ReturnsNewSortedRecordWithoutMutatingInput()
    {
        StableId owner = TriggerTestData.Stable(10);
        RuleInstanceRecord original = TriggerTestData.CreateInstance(owner);
        OwnedResourceKey timerKey = RuleOwnedResourceKeys
            .CreateTimerKey(owner, TriggerTestData.Stable(5))
            .Value;
        OwnedResourceKey subscriptionKey = RuleOwnedResourceKeys
            .CreateSubscriptionKey(owner, "first")
            .Value;
        RuleInstanceRecord withTimer = RuleOwnedResourceKeys
            .AddResource(original, timerKey)
            .Value;

        Result<RuleInstanceRecord> result =
            RuleOwnedResourceKeys.AddResource(withTimer, subscriptionKey);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { subscriptionKey, timerKey }, result.Value.OwnedResources.ToArray());
        Assert.Empty(original.OwnedResources);
        Assert.Single(withTimer.OwnedResources);
        Assert.Equal(withTimer, withTimer with { });
    }

    [Fact]
    public void RemoveResource_ValidOwnedKey_IsIdempotentAndKeepsInputUnchanged()
    {
        StableId owner = TriggerTestData.Stable(10);
        OwnedResourceKey resource = RuleOwnedResourceKeys
            .CreateTimerKey(owner, TriggerTestData.Stable(5))
            .Value;
        RuleInstanceRecord original = RuleOwnedResourceKeys
            .AddResource(TriggerTestData.CreateInstance(owner), resource)
            .Value;

        Result<RuleInstanceRecord> first =
            RuleOwnedResourceKeys.RemoveResource(original, resource);
        Result<RuleInstanceRecord> second =
            RuleOwnedResourceKeys.RemoveResource(first.Value, resource);

        Assert.True(first.IsSuccess);
        Assert.Empty(first.Value.OwnedResources);
        Assert.True(second.IsSuccess);
        Assert.Empty(second.Value.OwnedResources);
        Assert.Single(original.OwnedResources);
    }

    [Fact]
    public void AddResource_OwnerMismatch_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(TriggerTestData.Stable(10));
        OwnedResourceKey resource = RuleOwnedResourceKeys
            .CreateTimerKey(TriggerTestData.Stable(11), TriggerTestData.Stable(5))
            .Value;

        Result<RuleInstanceRecord> result =
            RuleOwnedResourceKeys.AddResource(instance, resource);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RemoveResource_OwnerMismatch_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(TriggerTestData.Stable(10));
        OwnedResourceKey resource = RuleOwnedResourceKeys
            .CreateTimerKey(TriggerTestData.Stable(11), TriggerTestData.Stable(5))
            .Value;

        Result<RuleInstanceRecord> result =
            RuleOwnedResourceKeys.RemoveResource(instance, resource);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RuleWakeupFactory_CandidatesUnorderedWithDuplicates_ReturnsSortedUniqueWakeups()
    {
        StableId first = TriggerTestData.Stable(10);
        StableId second = TriggerTestData.Stable(2);
        TriggerSignal signal = TriggerTestData.EventSignal();

        Result<IReadOnlyList<RuleWakeup>> result = RuleWakeupFactory.Create(
            new[] { first, second, first },
            signal);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[]
            {
                new RuleWakeup(second, signal),
                new RuleWakeup(first, signal),
            },
            result.Value.ToArray());
    }

    [Fact]
    public void RuleWakeupFactory_InvalidArguments_ReturnFailure()
    {
        TriggerSignal signal = TriggerTestData.EventSignal();

        Result<IReadOnlyList<RuleWakeup>> nullCandidates =
            RuleWakeupFactory.Create(null, signal);
        Result<IReadOnlyList<RuleWakeup>> nullSignal =
            RuleWakeupFactory.Create(Array.Empty<StableId>(), null);
        Result<IReadOnlyList<RuleWakeup>> emptyCandidate =
            RuleWakeupFactory.Create(new[] { default(StableId) }, signal);

        Assert.False(nullCandidates.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullCandidates.Error.Code);
        Assert.False(nullSignal.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, nullSignal.Error.Code);
        Assert.False(emptyCandidate.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, emptyCandidate.Error.Code);
    }
}
