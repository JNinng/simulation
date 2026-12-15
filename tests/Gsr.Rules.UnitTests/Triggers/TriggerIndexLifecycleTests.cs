using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Rules.UnitTests.Triggers;

public sealed class TriggerIndexLifecycleTests
{
    [Fact]
    public void Pause_ActiveInstance_SuspendsStateAndStopsWakeups()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(instanceId);
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store, index);

        Result<Unit> result = lifecycle.Pause(instanceId);

        Assert.True(result.IsSuccess);
        Assert.Equal(RuleInstanceState.Suspended, store.Get(instanceId).Value.State);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Resume_SuspendedInstance_RestoresStateAndWakeups()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Suspended);
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);
        Assert.True(index.SuspendInstance(instanceId).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store, index);

        Result<Unit> result = lifecycle.Resume(instanceId);

        Assert.True(result.IsSuccess);
        Assert.Equal(RuleInstanceState.Active, store.Get(instanceId).Value.State);
        Assert.Equal(
            new[] { instanceId },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Pause_NonActiveInstance_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(store.Add(TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Suspended)).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store);

        Result<Unit> result = lifecycle.Pause(instanceId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(RuleInstanceState.Suspended, store.Get(instanceId).Value.State);
    }

    [Fact]
    public void Resume_NonSuspendedInstance_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(store.Add(TriggerTestData.CreateInstance(instanceId)).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store);

        Result<Unit> result = lifecycle.Resume(instanceId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(RuleInstanceState.Active, store.Get(instanceId).Value.State);
    }

    [Fact]
    public void PauseAndResume_EmptyInstanceId_ReturnsInvalidArgument()
    {
        RuleInstanceLifecycleService lifecycle = new(new RuleInstanceStore());

        Result<Unit> pause = lifecycle.Pause(default);
        Result<Unit> resume = lifecycle.Resume(default);
        Result<Unit> revoke = lifecycle.Revoke(default);

        Assert.False(pause.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, pause.Error.Code);
        Assert.False(resume.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, resume.Error.Code);
        Assert.False(revoke.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, revoke.Error.Code);
    }

    [Fact]
    public void Pause_UnknownInstance_ReturnsNotFound()
    {
        RuleInstanceLifecycleService lifecycle = new(new RuleInstanceStore());

        Result<Unit> result = lifecycle.Pause(TriggerTestData.Stable(10));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Revoke_ActiveInstance_CleansTimerSubscriptionAndMovesToRemoved()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerPlan plan = TriggerTestData.EventPlan();
        string stableSubscriptionKey = TriggerTestData.TriggerSubscriptionKey(0, plan);
        OwnedResourceKey subscriptionKey = TriggerTestData.SubscriptionResourceKey(
            instanceId,
            stableSubscriptionKey);
        StableId timerId = TriggerTestData.Stable(50);
        OwnedResourceKey timerKey = RuleOwnedResourceKeys.CreateTimerKey(instanceId, timerId).Value;
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            ownedResources: new[] { timerKey, subscriptionKey });
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, stableSubscriptionKey)).IsSuccess);
        TimerService timerService = CreateTimerServiceWithTimer(timerId);
        RuleInstanceLifecycleService lifecycle = new(
            store,
            index,
            ownedResourceCleaner: null,
            timerService: timerService);

        Result<Unit> result = lifecycle.Revoke(instanceId);

        Assert.True(result.IsSuccess);
        RuleInstanceRecord removed = store.Get(instanceId).Value;
        Assert.Equal(RuleInstanceState.Removed, removed.State);
        Assert.Empty(removed.OwnedResources);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
        Assert.Empty(timerService.ExportSnapshot().Value.Timers);
    }

    [Fact]
    public void Revoke_AlreadyRemovedInstance_IsIdempotent()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerIndex index = new();
        RuleInstanceLifecycleService lifecycle = new(store, index);
        Assert.True(store.Add(TriggerTestData.CreateInstance(instanceId)).IsSuccess);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);
        Assert.True(lifecycle.Revoke(instanceId).IsSuccess);

        Result<Unit> second = lifecycle.Revoke(instanceId);

        Assert.True(second.IsSuccess);
        Assert.Equal(RuleInstanceState.Removed, store.Get(instanceId).Value.State);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void Revoke_AfterRevokeResume_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceLifecycleService lifecycle = new(store);
        Assert.True(store.Add(TriggerTestData.CreateInstance(instanceId)).IsSuccess);
        Assert.True(lifecycle.Revoke(instanceId).IsSuccess);

        Result<Unit> result = lifecycle.Resume(instanceId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(RuleInstanceState.Removed, store.Get(instanceId).Value.State);
    }

    [Fact]
    public void Revoke_UnknownInstance_ReturnsNotFound()
    {
        RuleInstanceLifecycleService lifecycle = new(new RuleInstanceStore());

        Result<Unit> result = lifecycle.Revoke(TriggerTestData.Stable(10));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Revoke_CleanupFailure_LeavesConsistentRetiringWithRemainingResourcesAndRetriesIdempotently()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerPlan plan = TriggerTestData.EventPlan();
        string stableSubscriptionKey = TriggerTestData.TriggerSubscriptionKey(0, plan);
        OwnedResourceKey subscriptionKey = TriggerTestData.SubscriptionResourceKey(
            instanceId,
            stableSubscriptionKey);
        OwnedResourceKey first = new(
            instanceId,
            "gsr.attribute.modifier",
            TriggerTestData.Stable(20));
        OwnedResourceKey second = new(
            instanceId,
            "gsr.attribute.modifier",
            TriggerTestData.Stable(21));
        OwnedResourceKey third = new(
            instanceId,
            "gsr.attribute.modifier",
            TriggerTestData.Stable(22));
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            ownedResources: new[] { third, subscriptionKey, second, first });
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(plan, stableSubscriptionKey)).IsSuccess);
        RecordingOwnedResourceCleaner cleaner = new();
        cleaner.FailOn(second);
        RuleInstanceLifecycleService lifecycle = new(store, index, cleaner);

        Result<Unit> firstAttempt = lifecycle.Revoke(instanceId);

        Assert.False(firstAttempt.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, firstAttempt.Error.Code);
        RuleInstanceRecord retrying = store.Get(instanceId).Value;
        Assert.Equal(RuleInstanceState.Retiring, retrying.State);
        Assert.Equal(new[] { second, third }, retrying.OwnedResources.ToArray());
        Assert.Equal(new[] { first }, cleaner.RemovedKeys.ToArray());
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));

        cleaner.ClearFailures();
        Result<Unit> secondAttempt = lifecycle.Revoke(instanceId);

        Assert.True(secondAttempt.IsSuccess);
        RuleInstanceRecord removed = store.Get(instanceId).Value;
        Assert.Equal(RuleInstanceState.Removed, removed.State);
        Assert.Empty(removed.OwnedResources);
        Assert.Equal(new[] { first, second, third }, cleaner.RemovedKeys.ToArray());
    }

    [Fact]
    public void Revoke_CompletedInstanceWithGenericResource_CleansAndRemoves()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        OwnedResourceKey resource = new(
            instanceId,
            "gsr.attribute.modifier",
            TriggerTestData.Stable(20));
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Completed,
            ownedResources: new[] { resource });
        Assert.True(store.Add(instance).IsSuccess);
        RecordingOwnedResourceCleaner cleaner = new();
        RuleInstanceLifecycleService lifecycle = new(store, ownedResourceCleaner: cleaner);

        Result<Unit> result = lifecycle.Revoke(instanceId);

        Assert.True(result.IsSuccess);
        Assert.Equal(RuleInstanceState.Removed, store.Get(instanceId).Value.State);
        Assert.Equal(new[] { resource }, cleaner.RemovedKeys.ToArray());
    }

    [Fact]
    public void Revoke_MissingCleanerForResourceKind_LeavesRetiringWithResource()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        OwnedResourceKey resource = new(
            instanceId,
            "gsr.attribute.modifier",
            TriggerTestData.Stable(20));
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            ownedResources: new[] { resource });
        Assert.True(store.Add(instance).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store);

        Result<Unit> result = lifecycle.Revoke(instanceId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        RuleInstanceRecord stored = store.Get(instanceId).Value;
        Assert.Equal(RuleInstanceState.Retiring, stored.State);
        Assert.Equal(new[] { resource }, stored.OwnedResources.ToArray());
    }

    [Fact]
    public void Revoke_SubscriptionsWithoutIndexAndWithoutCleaner_LeavesRetiring()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        OwnedResourceKey subscriptionKey = TriggerTestData.SubscriptionResourceKey(
            instanceId,
            "event");
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            ownedResources: new[] { subscriptionKey });
        Assert.True(store.Add(instance).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store);

        Result<Unit> result = lifecycle.Revoke(instanceId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(RuleInstanceState.Retiring, store.Get(instanceId).Value.State);
    }

    [Fact]
    public void Revoke_TimerWithoutTimerServiceOrCleaner_LeavesRetiring()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        OwnedResourceKey timerKey = RuleOwnedResourceKeys
            .CreateTimerKey(instanceId, TriggerTestData.Stable(30))
            .Value;
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            ownedResources: new[] { timerKey });
        Assert.True(store.Add(instance).IsSuccess);
        RuleInstanceLifecycleService lifecycle = new(store);

        Result<Unit> result = lifecycle.Revoke(instanceId);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(RuleInstanceState.Retiring, store.Get(instanceId).Value.State);
    }

    [Fact]
    public void SuspendAndRemoveInstance_UnknownIdentifier_AreIdempotent()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);

        Result<Unit> suspend = index.SuspendInstance(instanceId);
        Result<Unit> resume = index.ResumeInstance(instanceId);
        Result<Unit> remove = index.RemoveInstance(instanceId);

        Assert.True(suspend.IsSuccess);
        Assert.True(resume.IsSuccess);
        Assert.True(remove.IsSuccess);
    }

    [Fact]
    public void SuspendResumeRemoveInstance_EmptyIdentifier_ReturnsInvalidArgument()
    {
        TriggerIndex index = new();

        Result<Unit> suspend = index.SuspendInstance(default);
        Result<Unit> resume = index.ResumeInstance(default);
        Result<Unit> remove = index.RemoveInstance(default);

        Assert.False(suspend.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, suspend.Error.Code);
        Assert.False(resume.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, resume.Error.Code);
        Assert.False(remove.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, remove.Error.Code);
    }

    [Fact]
    public void ValidateConsistency_IndexMatchesStore_ReturnsSuccess()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(store.Add(TriggerTestData.CreateInstance(instanceId)).IsSuccess);
        TriggerIndex index = new(store);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);

        Result<Unit> result = index.ValidateConsistency();

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateConsistency_StoreStateChangedOutsideIndex_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceRecord instance = TriggerTestData.CreateInstance(instanceId);
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new(store);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);
        RuleInstanceRecord suspended = instance with { State = RuleInstanceState.Suspended };
        Assert.True(store.Update(instance, suspended).IsSuccess);

        Result<Unit> result = index.ValidateConsistency();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void ValidateConsistency_StoreInstanceMissing_ReturnsValidationFailed()
    {
        RuleInstanceStore store = new();
        StableId instanceId = TriggerTestData.Stable(10);
        Assert.True(store.Add(TriggerTestData.CreateInstance(instanceId)).IsSuccess);
        TriggerIndex index = new(store);
        Assert.True(index.Subscribe(
            instanceId,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "event")).IsSuccess);
        Assert.True(store.Remove(instanceId).IsSuccess);

        Result<Unit> result = index.ValidateConsistency();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RestoreFromInstances_ActiveInstances_MatchesContinuousIndexCandidates()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan eventPlan = TriggerTestData.EventPlan();
        RuleDependencyKey dependency = new(RuleDependencyKind.Attribute, "gsr.attributes.health");
        TriggerPlan dependencyPlan = RuleTriggerPlans.Dependency(dependency);
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, eventPlan, dependencyPlan));
        RuleInstanceStore store = new();
        StableId first = TriggerTestData.Stable(10);
        StableId second = TriggerTestData.Stable(2);
        RuleInstanceRecord firstInstance = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            first,
            definitionRef,
            RuleInstanceState.Active,
            eventPlan,
            dependencyPlan);
        RuleInstanceRecord secondInstance = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            second,
            definitionRef,
            RuleInstanceState.Active,
            eventPlan,
            dependencyPlan);
        Assert.True(store.Add(firstInstance).IsSuccess);
        Assert.True(store.Add(secondInstance).IsSuccess);
        TriggerIndex continuous = new();
        SubscribeDefinitionTriggers(continuous, firstInstance, eventPlan, dependencyPlan);
        SubscribeDefinitionTriggers(continuous, secondInstance, eventPlan, dependencyPlan);
        TriggerSignal eventSignal = TriggerTestData.EventSignal();
        TriggerSignal dependencySignal = RuleTriggerSignals.Dependency(dependency, 7);
        StableId[] expectedEvent = continuous.FindCandidates(eventSignal).ToArray();
        StableId[] expectedDependency = continuous.FindCandidates(dependencySignal).ToArray();
        TriggerIndex restored = new();

        Result<Unit> result = restored.RestoreFromInstances(store, lookup);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { second, first }, expectedEvent);
        Assert.Equal(expectedEvent, restored.FindCandidates(eventSignal).ToArray());
        Assert.Equal(expectedDependency, restored.FindCandidates(dependencySignal).ToArray());
    }

    [Fact]
    public void RestoreFromInstances_SuspendedInstance_BecomesWakeableAfterResume()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, plan));
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceRecord instance = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            instanceId,
            definitionRef,
            RuleInstanceState.Suspended,
            plan);
        RuleInstanceStore store = new();
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();
        Assert.True(index.RestoreFromInstances(store, lookup).IsSuccess);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
        RuleInstanceLifecycleService lifecycle = new(store, index);

        Result<Unit> resume = lifecycle.Resume(instanceId);

        Assert.True(resume.IsSuccess);
        Assert.Equal(
            new[] { instanceId },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void RestoreFromInstances_TerminalInstances_SkipsIndexingAndDefinitionLookup()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        FakeRuleDefinitionLookup lookup = new();
        RuleInstanceStore store = new();
        Assert.True(store.Add(TriggerTestData.CreateInstance(
            TriggerTestData.Stable(10),
            RuleInstanceState.Removed,
            definitionRef)).IsSuccess);
        Assert.True(store.Add(TriggerTestData.CreateInstance(
            TriggerTestData.Stable(11),
            RuleInstanceState.Completed,
            definitionRef)).IsSuccess);
        TriggerIndex index = new();

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.True(result.IsSuccess);
        Assert.Empty(index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void RestoreFromInstances_ExistingIndex_ReplacesOldEntriesCompletely()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, plan));
        StableId oldInstance = TriggerTestData.Stable(99);
        StableId restoredInstance = TriggerTestData.Stable(10);
        RuleInstanceStore store = new();
        Assert.True(store.Add(TriggerTestData.CreateInstanceWithDefinitionTriggers(
            restoredInstance,
            definitionRef,
            RuleInstanceState.Active,
            plan)).IsSuccess);
        TriggerIndex index = new();
        Assert.True(index.Subscribe(
            oldInstance,
            TriggerTestData.Subscription(plan, "old-subscription")).IsSuccess);
        Assert.Equal(
            new[] { oldInstance },
            index.FindCandidates(TriggerTestData.EventSignal()));

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { restoredInstance },
            index.FindCandidates(TriggerTestData.EventSignal()));
        TriggerSignal removedOldSignal = TriggerTestData.EventSignal(schemaId: "gsr.other.event");
        Assert.Empty(index.FindCandidates(removedOldSignal));
    }

    [Fact]
    public void RestoreFromInstances_StoreInsertionOrderIndependent_ProducesSameCandidates()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, plan));
        StableId first = TriggerTestData.Stable(10);
        StableId second = TriggerTestData.Stable(2);
        RuleInstanceRecord firstRecord = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            first,
            definitionRef,
            RuleInstanceState.Active,
            plan);
        RuleInstanceRecord secondRecord = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            second,
            definitionRef,
            RuleInstanceState.Active,
            plan);
        RuleInstanceStore ascending = new();
        Assert.True(ascending.Add(secondRecord).IsSuccess);
        Assert.True(ascending.Add(firstRecord).IsSuccess);
        RuleInstanceStore descending = new();
        Assert.True(descending.Add(firstRecord).IsSuccess);
        Assert.True(descending.Add(secondRecord).IsSuccess);
        TriggerIndex firstIndex = new();
        TriggerIndex secondIndex = new();

        Assert.True(firstIndex.RestoreFromInstances(ascending, lookup).IsSuccess);
        Assert.True(secondIndex.RestoreFromInstances(descending, lookup).IsSuccess);

        Assert.Equal(
            new[] { second, first },
            firstIndex.FindCandidates(TriggerTestData.EventSignal()).ToArray());
        Assert.Equal(
            firstIndex.FindCandidates(TriggerTestData.EventSignal()).ToArray(),
            secondIndex.FindCandidates(TriggerTestData.EventSignal()).ToArray());
    }

    [Fact]
    public void RestoreFromInstances_DefinitionMissing_ReturnsFailureAndKeepsOldIndex()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceStore store = new();
        Assert.True(store.Add(TriggerTestData.CreateInstanceWithDefinitionTriggers(
            instanceId,
            definitionRef,
            RuleInstanceState.Active,
            plan)).IsSuccess);
        FakeRuleDefinitionLookup lookup = new();
        TriggerIndex index = new();
        StableId oldInstance = TriggerTestData.Stable(99);
        Assert.True(index.Subscribe(
            oldInstance,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "old")).IsSuccess);

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(
            new[] { oldInstance },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void RestoreFromInstances_MissingSubscriptionOwnedResource_ReturnsCorruptDataAndKeepsOldIndex()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, plan));
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceStore store = new();
        Assert.True(store.Add(TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            definitionRef,
            ownedResources: Array.Empty<OwnedResourceKey>())).IsSuccess);
        TriggerIndex index = new();
        StableId oldInstance = TriggerTestData.Stable(99);
        Assert.True(index.Subscribe(
            oldInstance,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "old")).IsSuccess);

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(
            new[] { oldInstance },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void RestoreFromInstances_ExtraSubscriptionOwnedResource_ReturnsCorruptData()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, plan));
        StableId instanceId = TriggerTestData.Stable(10);
        OwnedResourceKey expected = TriggerTestData.SubscriptionResourceKey(
            instanceId,
            TriggerTestData.TriggerSubscriptionKey(0, plan));
        OwnedResourceKey extra = TriggerTestData.SubscriptionResourceKey(instanceId, "extra");
        RuleInstanceStore store = new();
        Assert.True(store.Add(TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            definitionRef,
            ownedResources: new[] { expected, extra })).IsSuccess);
        TriggerIndex index = new();

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreFromInstances_DuplicateDefinitionTriggers_DeduplicatesCandidate()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, plan, plan));
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceRecord instance = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            instanceId,
            definitionRef,
            RuleInstanceState.Active,
            plan,
            plan);
        RuleInstanceStore store = new();
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { instanceId },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void RestoreFromInstances_MalformedDefinitionTrigger_ReturnsCorruptDataAndKeepsOldIndex()
    {
        DefinitionRef definitionRef = TriggerTestData.DefinitionRef();
        TriggerPlan invalidPlan = TriggerTestData.EventPlan(schemaId: " ");
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(definitionRef, invalidPlan));
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceStore store = new();
        Assert.True(store.Add(TriggerTestData.CreateInstance(
            instanceId,
            RuleInstanceState.Active,
            definitionRef)).IsSuccess);
        TriggerIndex index = new();
        StableId oldInstance = TriggerTestData.Stable(99);
        Assert.True(index.Subscribe(
            oldInstance,
            TriggerTestData.Subscription(TriggerTestData.EventPlan(), "old")).IsSuccess);

        Result<Unit> result = index.RestoreFromInstances(store, lookup);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(
            new[] { oldInstance },
            index.FindCandidates(TriggerTestData.EventSignal()));
    }

    [Fact]
    public void RestoreFromInstances_MismatchedLookupDefinitionReference_ReturnsValidationFailed()
    {
        DefinitionRef requested = TriggerTestData.DefinitionRef(hash: "sha256:requested");
        DefinitionRef actual = TriggerTestData.DefinitionRef(hash: "sha256:actual");
        TriggerPlan plan = TriggerTestData.EventPlan();
        FakeRuleDefinitionLookup lookup = new();
        lookup.Add(TriggerTestData.CreateDefinition(actual, plan));
        StableId instanceId = TriggerTestData.Stable(10);
        RuleInstanceRecord instance = TriggerTestData.CreateInstanceWithDefinitionTriggers(
            instanceId,
            requested,
            RuleInstanceState.Active,
            plan);
        RuleInstanceStore store = new();
        Assert.True(store.Add(instance).IsSuccess);
        TriggerIndex index = new();
        // Map requested reference to the definition declaring the actual reference.
        MismatchedDefinitionLookup mismatched = new(actual, lookup);
        Result<Unit> result = index.RestoreFromInstances(store, mismatched);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("store")]
    public void RestoreFromInstances_NullArguments_ReturnInvalidArgument(string? missing)
    {
        RuleInstanceStore store = new();
        FakeRuleDefinitionLookup lookup = new();
        TriggerIndex index = new();

        Result<Unit> result = missing is null
            ? index.RestoreFromInstances(null!, lookup)
            : index.RestoreFromInstances(store, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    private static void SubscribeDefinitionTriggers(
        TriggerIndex index,
        RuleInstanceRecord instance,
        params TriggerPlan[] triggers)
    {
        for (int ordinal = 0; ordinal < triggers.Length; ordinal++)
        {
            string key = TriggerTestData.TriggerSubscriptionKey(ordinal, triggers[ordinal]);
            Assert.True(index.Subscribe(
                instance.InstanceId,
                TriggerTestData.Subscription(triggers[ordinal], key)).IsSuccess);
        }
    }

    private static TimerService CreateTimerServiceWithTimer(StableId timerId)
    {
        TimerService service = new();
        TimerKindId kind = new("gsr.test.timer");
        Assert.True(service.RegisterTimerKind(new TimerKindDescriptor(
            kind,
            OwnerMissingPolicy.Remove)).IsSuccess);
        TimerRecord timer = new(
            new TimerId(timerId),
            null,
            kind,
            TriggerTestData.GameDomain,
            100,
            null,
            TimerRepeatPolicy.OneShot,
            TimerCatchUpPolicy.CatchUp,
            new SchemaId("gsr.test.timer.payload"),
            1,
            ReadOnlyMemory<byte>.Empty,
            false,
            0);
        Assert.True(service.Schedule(timer).IsSuccess);
        return service;
    }

    private sealed class MismatchedDefinitionLookup : IRuleDefinitionLookup
    {
        private readonly DefinitionRef _actual;
        private readonly FakeRuleDefinitionLookup _inner;

        public MismatchedDefinitionLookup(DefinitionRef actual, FakeRuleDefinitionLookup inner)
        {
            _actual = actual;
            _inner = inner;
        }

        public Result<RuleDefinition> Get(DefinitionRef definition)
        {
            return _inner.Get(_actual);
        }
    }
}
