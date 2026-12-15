using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.StatusEffects.Contracts;
using Xunit;

namespace Gsr.StatusEffects.UnitTests;

public sealed class StatusEffectStackingTests
{
    [Fact]
    public void Apply_NoExisting_CreatesActiveInstanceVersionOne()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 3));
        harness.AddHandler("burn");
        harness.Clock.Set(10);
        ObjectRef source = StatusEffectTestIds.Unit(20);
        ObjectRef target = StatusEffectTestIds.Unit(21);
        CausalityId causality = new(StatusEffectTestIds.Id(30));

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, source, target, "apply-1", new byte[] { 1, 2 }, causality));

        Assert.True(result.IsSuccess, result.Error.Message);
        StatusEffectInstance instance = result.Value;
        Assert.False(instance.Id.Value.IsEmpty);
        Assert.Equal(reference, instance.Definition);
        Assert.Equal(source, instance.Source);
        Assert.Equal(target, instance.Target);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 10), instance.AppliedAt);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 110), instance.ExpiresAt);
        Assert.Equal(EffectInstanceState.Active, instance.State);
        Assert.Equal(1, instance.StackCount);
        Assert.Equal(new SchemaId("gsr.test.effect-state"), instance.StateSchema);
        Assert.Equal(1, instance.StateSchemaVersion);
        Assert.Equal(new byte[] { 1, 2 }, instance.StatePayload.ToArray());
        Assert.Empty(instance.OwnedResources);
        Assert.Equal(1, instance.Version);
        StatusEffectCommittedEvents events = harness.Service.DrainCommittedEvents();
        EffectApplied applied = Assert.Single(events.Applied);
        Assert.Equal(instance.Id, applied.EffectId);
        Assert.Equal(target, applied.Target);
        Assert.Equal(1, applied.Version);
        Assert.Equal(causality, applied.Causality);
    }

    [Fact]
    public void Apply_NoDuration_CreatesIndefiniteInstance()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler("burn");
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Null(result.Value.ExpiresAt);
        Result<int> expired = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, long.MaxValue, 10);
        Assert.True(expired.IsSuccess);
        Assert.Equal(0, expired.Value);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(result.Value.Id).Value.State);
    }

    [Fact]
    public void Apply_StackBelowCap_IncrementsStackAndRefreshesExpiry()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 3));
        FakeStatusEffectHandler handler = harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1", new byte[] { 1 })).Value;
        harness.Clock.Set(15);
        StatusEffectInstance second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2")).Value;
        harness.Clock.Set(20);
        StatusEffectInstance third = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-3")).Value;

        Assert.Equal(first.Id, third.Id);
        Assert.Equal(2, second.StackCount);
        Assert.Equal(3, third.StackCount);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 110), first.ExpiresAt);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 115), second.ExpiresAt);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 120), third.ExpiresAt);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 10), third.AppliedAt);
        Assert.Equal(3, third.Version);
        Assert.Equal(3, handler.ApplyCallCount);
        Assert.Equal(3, harness.Service.DrainCommittedEvents().Applied.Count);
    }

    [Fact]
    public void Apply_StackAtMaximumStacks_RefreshesWithoutIncrementing()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 2));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        harness.Clock.Set(15);
        StatusEffectInstance second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2")).Value;
        Assert.Equal(2, second.StackCount);
        harness.Clock.Set(25);

        Result<StatusEffectInstance> capped = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-3"));

        Assert.True(capped.IsSuccess, capped.Error.Message);
        Assert.Equal(first.Id, capped.Value.Id);
        Assert.Equal(2, capped.Value.StackCount);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 125), capped.Value.ExpiresAt);
        Assert.Equal(3, capped.Value.Version);
    }

    [Fact]
    public void Apply_MaximumStacksOne_StackPolicyStaysOneAndRefreshes()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(50),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 1));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        harness.Service.Apply(StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1"));
        harness.Clock.Set(30);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2"));

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(1, second.Value.StackCount);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 80), second.Value.ExpiresAt);
        Assert.Equal(2, second.Value.Version);
    }

    [Fact]
    public void Apply_RefreshDuration_RefreshesExpiryWithoutIncrementingStackOrPayload()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.RefreshDuration,
            maximumStacks: 3));
        FakeStatusEffectHandler handler = harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1", new byte[] { 1 })).Value;
        harness.Clock.Set(20);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2", new byte[] { 2 }));

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(first.Id, second.Value.Id);
        Assert.Equal(1, second.Value.StackCount);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 120), second.Value.ExpiresAt);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 10), second.Value.AppliedAt);
        Assert.Equal(new byte[] { 1 }, second.Value.StatePayload.ToArray());
        Assert.Equal(2, second.Value.Version);
        Assert.Equal(2, handler.ApplyCallCount);
    }

    [Fact]
    public void Apply_IgnoreExisting_ReturnsExistingWithoutSideEffects()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Ignore,
            maximumStacks: 2));
        int seed = 100;
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                seed++;
                Result<OwnedResourceKey> staged = context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier((ulong)seed, context.Instance.Target, context.Instance.Source, context.Now));
                Assert.True(staged.IsSuccess, staged.Error.Message);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1", new byte[] { 1 })).Value;
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();
        harness.Clock.Set(20);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(22), target, "apply-2", new byte[] { 2 }));

        Assert.True(second.IsSuccess, second.Error.Message);
        StatusEffectAssert.InstanceEqual(first, second.Value);
        Assert.Equal(1, handler.ApplyCallCount);
        Assert.Single(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.Cleanup.Calls);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);
        StatusEffectSnapshot after = harness.Service.ExportSnapshot();
        StatusEffectAssert.SnapshotEqual(before, after);
    }

    [Fact]
    public void Apply_IgnoreWithoutExisting_CreatesNewInstance()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.Ignore,
            maximumStacks: 1));
        harness.AddHandler("burn");
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(EffectInstanceState.Active, result.Value.State);
        Assert.Equal(1, result.Value.StackCount);
    }

    [Fact]
    public void Apply_MergePayload_IncrementsStackUpToCapAndConcatenatesPayload()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.MergePayload,
            maximumStacks: 2));
        FakeStatusEffectHandler handler = harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1", new byte[] { 1, 2 })).Value;
        harness.Clock.Set(20);
        StatusEffectInstance second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2", new byte[] { 3 })).Value;
        harness.Clock.Set(30);
        StatusEffectInstance third = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-3", new byte[] { 4 })).Value;

        Assert.Equal(first.Id, third.Id);
        Assert.Equal(1, first.StackCount);
        Assert.Equal(new byte[] { 1, 2 }, first.StatePayload.ToArray());
        Assert.Equal(2, second.StackCount);
        Assert.Equal(new byte[] { 1, 2, 3 }, second.StatePayload.ToArray());
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 120), second.ExpiresAt);
        Assert.Equal(2, third.StackCount);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, third.StatePayload.ToArray());
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 130), third.ExpiresAt);
        Assert.Equal(3, third.Version);
        Assert.Equal(3, handler.ApplyCallCount);
    }

    [Fact]
    public void Apply_MergePayloadCustomHandler_UsesHandlerMergeResult()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.MergePayload,
            maximumStacks: 3));
        MergeHandler handler = new("burn");
        harness.AddHandler(handler);
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1", new byte[] { 1 }));
        harness.Clock.Set(20);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2", new byte[] { 2 }));

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(new byte[] { 1, 2, 9 }, second.Value.StatePayload.ToArray());
        Assert.Equal(1, handler.MergeCallCount);
        Assert.Equal(1, handler.LastExistingStackCount);
        Assert.Equal(2, handler.LastNewStackCount);
        Assert.Equal(new byte[] { 1 }, handler.LastExistingPayload);
        Assert.Equal(new byte[] { 2 }, handler.LastIncomingPayload);
    }

    [Fact]
    public void Apply_MergePayloadMergeFailure_LeavesStateAndResourcesUnchanged()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.MergePayload,
            maximumStacks: 3));
        MergeHandler handler = new("burn");
        harness.AddHandler(handler);
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1", new byte[] { 1 })).Value;
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();
        handler.FailNextMerge = true;
        harness.Clock.Set(20);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2", new byte[] { 2 }));

        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, second.Error.Code);
        StatusEffectAssert.InstanceEqual(first, harness.Service.Get(first.Id).Value);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    [Fact]
    public void Apply_ReplaceOldestWithMaximumOne_ReplacesExistingAndCleansOldResources()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.ReplaceOldest,
            maximumStacks: 1));
        int seed = 100;
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                seed++;
                Result<OwnedResourceKey> staged = context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier((ulong)seed, context.Instance.Target, context.Instance.Source, context.Now));
                Assert.True(staged.IsSuccess, staged.Error.Message);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        harness.Service.DrainCommittedEvents();
        OwnedResourceKey oldKey = Assert.Single(first.OwnedResources);
        harness.Clock.Set(20);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(22), target, "apply-2"));

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.NotEqual(first.Id, second.Value.Id);
        Assert.Equal(EffectInstanceState.Active, second.Value.State);
        StatusEffectInstance removed = harness.Service.Get(first.Id).Value;
        Assert.Equal(EffectInstanceState.Removed, removed.State);
        Assert.Empty(removed.OwnedResources);
        Assert.Equal(3, removed.Version);
        Assert.Equal(new[] { oldKey }, harness.Cleanup.Calls.ToArray());
        Assert.NotNull(handler.LastRemoveContext);
        Assert.Equal(first.Id, handler.LastRemoveContext!.Instance.Id);
        Assert.Equal(EffectInstanceState.Retiring, handler.LastRemoveContext.Instance.State);
        Assert.Equal("replaced", handler.LastRemoveContext.Reason);
        StatusEffectCommittedEvents events = harness.Service.DrainCommittedEvents();
        Assert.Single(events.Applied);
        EffectRemoved removedEvent = Assert.Single(events.Removed);
        Assert.Equal(first.Id, removedEvent.EffectId);
        Assert.Equal("replaced", removedEvent.Reason);
        StatusEffectSnapshot snapshot = harness.Service.ExportSnapshot();
        Assert.Contains(first.Id, snapshot.RemovedTombstones);
    }

    [Fact]
    public void Apply_ReplaceOldestAtCapacity_MaximumTwoReplacesEarliestApplied()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.ReplaceOldest,
            maximumStacks: 2));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        harness.Clock.Set(20);
        StatusEffectInstance second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2")).Value;
        harness.Clock.Set(30);

        Result<StatusEffectInstance> third = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-3"));

        Assert.True(third.IsSuccess, third.Error.Message);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(first.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(second.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(third.Value.Id).Value.State);
        StatusEffectSnapshot snapshot = harness.Service.ExportSnapshot();
        Assert.Equal(2, snapshot.Instances.Count(instance => instance.State == EffectInstanceState.Active));
    }

    [Fact]
    public void Apply_ReplaceOldestSameAppliedAt_TieBreaksById()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.ReplaceOldest,
            maximumStacks: 2));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        StatusEffectInstance second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-2")).Value;
        StatusEffectInstance expectedRemoved = first.Id.Value.CompareTo(second.Id.Value) < 0 ? first : second;
        StatusEffectInstance expectedKept = expectedRemoved.Id == first.Id ? second : first;

        Result<StatusEffectInstance> third = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-3"));

        Assert.True(third.IsSuccess, third.Error.Message);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(expectedRemoved.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(expectedKept.Id).Value.State);
    }

    [Fact]
    public void Apply_ReplaceWeakestWithMaximumOne_ReplacesExistingAndCleansOldResources()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.ReplaceWeakest,
            maximumStacks: 1));
        int seed = 100;
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                seed++;
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier((ulong)seed, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance first = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        harness.Service.DrainCommittedEvents();
        OwnedResourceKey oldKey = Assert.Single(first.OwnedResources);
        harness.Clock.Set(20);

        Result<StatusEffectInstance> second = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(22), target, "apply-2"));

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.NotEqual(first.Id, second.Value.Id);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(first.Id).Value.State);
        Assert.Equal(new[] { oldKey }, harness.Cleanup.Calls.ToArray());
        Assert.Equal(1, handler.RemoveCallCount);
    }

    [Fact]
    public void Apply_ReplaceWeakestAtCapacity_ReplacesLowestStackInstance()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        StatusEffectDefinition definition = harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.ReplaceWeakest,
            maximumStacks: 2));
        harness.AddHandler("burn");
        StatusEffectInstance olderStrong = CraftedInstance(500, definition, 10, stackCount: 2, version: 2);
        StatusEffectInstance newerWeak = CraftedInstance(501, definition, 20, stackCount: 1, version: 1);
        StatusEffectSnapshot snapshot = CraftedSnapshot(
            definition,
            new[] { olderStrong, newerWeak },
            9,
            watermarkUnits: 20);
        Assert.True(harness.Service.RestoreSnapshot(snapshot).IsSuccess);
        harness.Clock.Set(30);

        Result<StatusEffectInstance> applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(22), olderStrong.Target, "apply-1"));

        Assert.True(applied.IsSuccess, applied.Error.Message);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(olderStrong.Id).Value.State);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(newerWeak.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, applied.Value.State);
    }

    [Fact]
    public void Apply_ReplaceOldestAtCapacity_ReplacesEarliestInstanceRegardlessOfStackCount()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        StatusEffectDefinition definition = harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.ReplaceOldest,
            maximumStacks: 2));
        harness.AddHandler("burn");
        StatusEffectInstance olderStrong = CraftedInstance(500, definition, 10, stackCount: 2, version: 2);
        StatusEffectInstance newerWeak = CraftedInstance(501, definition, 20, stackCount: 1, version: 1);
        StatusEffectSnapshot snapshot = CraftedSnapshot(
            definition,
            new[] { olderStrong, newerWeak },
            9,
            watermarkUnits: 20);
        Assert.True(harness.Service.RestoreSnapshot(snapshot).IsSuccess);
        harness.Clock.Set(30);

        Result<StatusEffectInstance> applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(22), olderStrong.Target, "apply-1"));

        Assert.True(applied.IsSuccess, applied.Error.Message);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(olderStrong.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(newerWeak.Id).Value.State);
    }

    [Fact]
    public void Apply_SameIdempotencyKeyAndRequest_ReturnsSameInstanceWithoutReapplying()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            policy: EffectStackPolicy.Stack,
            maximumStacks: 2));
        int seed = 100;
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                seed++;
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier((ulong)seed, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        ApplyStatusEffectRequest request = StatusEffectTestIds.Request(
            reference,
            StatusEffectTestIds.Unit(20),
            StatusEffectTestIds.Unit(21),
            "apply-1",
            new byte[] { 1, 2 });

        Result<StatusEffectInstance> first = harness.Service.Apply(in request);
        Result<StatusEffectInstance> second = harness.Service.Apply(in request);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        StatusEffectAssert.InstanceEqual(first.Value, second.Value);
        Assert.Equal(1, handler.ApplyCallCount);
        Assert.Single(harness.ModifierPort.State.Committed);
        Assert.Equal(1, harness.Service.Get(first.Value.Id).Value.Version);
        Assert.Single(harness.Service.DrainCommittedEvents().Applied);
        Assert.Single(harness.Service.ExportSnapshot().IdempotencyRecords);
    }

    [Fact]
    public void Apply_SameIdempotencyKeyDifferentRequest_ReturnsDuplicateIdentityWithoutSideEffects()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        FakeStatusEffectHandler handler = harness.AddHandler("burn");
        harness.Clock.Set(10);
        harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1", new byte[] { 1 }));
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();

        Result<StatusEffectInstance> conflict = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1", new byte[] { 2 }));

        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, conflict.Error.Code);
        Assert.Equal(1, handler.ApplyCallCount);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    private static StatusEffectInstance CraftedInstance(
        ulong idSeed,
        StatusEffectDefinition definition,
        long appliedAt,
        int stackCount,
        long version)
    {
        return new StatusEffectInstance(
            new EffectInstanceId(StatusEffectTestIds.Id(idSeed)),
            definition.Definition,
            StatusEffectTestIds.Unit(20),
            StatusEffectTestIds.Unit(21),
            new TimePoint(StatusEffectTestIds.GameDomain, appliedAt),
            null,
            EffectInstanceState.Active,
            stackCount,
            definition.PayloadSchema,
            definition.PayloadSchemaVersion,
            ReadOnlyMemory<byte>.Empty,
            Array.AsReadOnly(Array.Empty<OwnedResourceKey>()),
            version);
    }

    private static StatusEffectSnapshot CraftedSnapshot(
        StatusEffectDefinition definition,
        StatusEffectInstance[] instances,
        ulong nextOrdinal,
        long watermarkUnits)
    {
        return new StatusEffectSnapshot(
            StatusEffectSnapshotSchema.ServiceSchema,
            StatusEffectSnapshotSchema.ServiceSchemaVersion,
            nextOrdinal,
            new[] { definition },
            instances,
            Array.Empty<EffectInstanceId>(),
            Array.Empty<StatusEffectIdempotencySnapshot>(),
            new[] { new StatusEffectTimeWatermark(StatusEffectTestIds.GameDomain, watermarkUnits) });
    }

    private sealed class MergeHandler : IStatusEffectHandler, IEffectPayloadMergeHandler
    {
        public MergeHandler(string effectKindId)
        {
            EffectKindId = effectKindId;
        }

        public string EffectKindId { get; }

        public bool FailNextMerge { get; set; }

        public int MergeCallCount { get; private set; }

        public int LastExistingStackCount { get; private set; }

        public int LastNewStackCount { get; private set; }

        public byte[] LastExistingPayload { get; private set; } = Array.Empty<byte>();

        public byte[] LastIncomingPayload { get; private set; } = Array.Empty<byte>();

        public Result<EffectInstallResult> Apply(in EffectApplyContext context)
            => StatusEffectTestIds.EchoInstall(in context);

        public Result<Unit> Remove(in EffectRemoveContext context)
            => Result<Unit>.Success(Unit.Value);

        public Result<ReadOnlyMemory<byte>> Merge(in EffectPayloadMergeContext context)
        {
            MergeCallCount++;
            LastExistingStackCount = context.ExistingStackCount;
            LastNewStackCount = context.NewStackCount;
            LastExistingPayload = context.ExistingPayload.ToArray();
            LastIncomingPayload = context.IncomingPayload.ToArray();
            if (FailNextMerge)
            {
                FailNextMerge = false;
                return Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Merge handler rejected merge."));
            }

            byte[] merged = context.ExistingPayload.ToArray()
                .Concat(context.IncomingPayload.ToArray())
                .Concat(new byte[] { 9 })
                .ToArray();
            return Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(merged));
        }
    }
}
