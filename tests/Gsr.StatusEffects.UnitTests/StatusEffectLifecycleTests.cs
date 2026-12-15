using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.StatusEffects.Contracts;
using Xunit;

namespace Gsr.StatusEffects.UnitTests;

public sealed class StatusEffectLifecycleTests
{
    [Fact]
    public void Apply_ExistingImmunityTagsMatchDispelTags_RejectsDomainRejectedWithoutSideEffects()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef wardRef = StatusEffectTestIds.DefinitionRef("ward");
        DefinitionRef burnRef = StatusEffectTestIds.DefinitionRef("burn");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            wardRef,
            effectKindId: "ward",
            dispelTags: new[] { "buff" },
            immunityTags: new[] { "fire" }));
        harness.AddHandler("ward");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            burnRef,
            effectKindId: "burn",
            dispelTags: new[] { "fire" }));
        FakeStatusEffectHandler burnHandler = harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        Assert.True(harness.Service.Apply(
            StatusEffectTestIds.Request(wardRef, StatusEffectTestIds.Unit(20), target, "ward-1")).IsSuccess);
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(burnRef, StatusEffectTestIds.Unit(20), target, "burn-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(0, burnHandler.ApplyCallCount);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);
    }

    [Fact]
    public void Apply_DefinitionImmunityTagsMatchTargetTags_RejectsDomainRejectedWithoutSideEffects()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef auraRef = StatusEffectTestIds.DefinitionRef("aura");
        DefinitionRef burnRef = StatusEffectTestIds.DefinitionRef("burn");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            auraRef,
            effectKindId: "aura",
            dispelTags: new[] { "holy" }));
        harness.AddHandler("aura");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            burnRef,
            effectKindId: "burn",
            immunityTags: new[] { "holy" }));
        FakeStatusEffectHandler burnHandler = harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        Assert.True(harness.Service.Apply(
            StatusEffectTestIds.Request(auraRef, StatusEffectTestIds.Unit(20), target, "aura-1")).IsSuccess);
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(burnRef, StatusEffectTestIds.Unit(20), target, "burn-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(0, burnHandler.ApplyCallCount);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void Apply_ImmunityPolicyRejects_PreservesStateAndResources()
    {
        FakeImmunityPolicy policy = new() { Immune = true };
        StatusEffectTestHarness harness = new(policy);
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        FakeStatusEffectHandler handler = harness.AddHandler("burn");
        harness.Clock.Set(10);
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(0, handler.ApplyCallCount);
        Assert.NotNull(policy.LastContext);
        Assert.Equal(StatusEffectTestIds.Unit(21), policy.LastContext!.Target);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    [Fact]
    public void Apply_ImmunityPolicyFailure_PropagatesWithoutSideEffects()
    {
        FakeImmunityPolicy policy = new()
        {
            OverrideResult = Result<bool>.Failure(new GsrError(ErrorCode.ValidationFailed, "Policy rejected.")),
        };
        StatusEffectTestHarness harness = new(policy);
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler("burn");
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.ModifierPort.State.Committed);
    }

    [Fact]
    public void Apply_UnknownDefinition_ReturnsNotFound()
    {
        StatusEffectTestHarness harness = new();
        harness.AddHandler("burn");
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(
                StatusEffectTestIds.DefinitionRef("missing"),
                StatusEffectTestIds.Unit(20),
                StatusEffectTestIds.Unit(21),
                "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Apply_DefinitionVersionOrHashMismatch_ReturnsValidationFailed()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler("burn");
        harness.Clock.Set(10);

        Result<StatusEffectInstance> wrongVersion = harness.Service.Apply(
            StatusEffectTestIds.Request(
                StatusEffectTestIds.DefinitionRef(major: 2),
                StatusEffectTestIds.Unit(20),
                StatusEffectTestIds.Unit(21),
                "apply-1"));
        Result<StatusEffectInstance> wrongHash = harness.Service.Apply(
            StatusEffectTestIds.Request(
                StatusEffectTestIds.DefinitionRef(hash: "hash-2"),
                StatusEffectTestIds.Unit(20),
                StatusEffectTestIds.Unit(21),
                "apply-2"));

        Assert.Equal(ErrorCode.ValidationFailed, wrongVersion.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, wrongHash.Error.Code);
    }

    [Fact]
    public void Apply_MissingHandler_ReturnsNotFoundWithoutState()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
    }

    [Fact]
    public void Apply_InvalidRequestArguments_ReturnExplicitFailures()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler("burn");
        harness.Clock.Set(10);
        ObjectRef source = StatusEffectTestIds.Unit(20);
        ObjectRef target = StatusEffectTestIds.Unit(21);

        Result<StatusEffectInstance> nullRequest = harness.Service.Apply(null!);
        Result<StatusEffectInstance> emptySource = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, default, target, "k1"));
        Result<StatusEffectInstance> emptyTarget = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, source, default, "k2"));
        Result<StatusEffectInstance> crossWorld = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, source, StatusEffectTestIds.Unit(22, StatusEffectTestIds.WorldB), "k3"));
        Result<StatusEffectInstance> emptyKey = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, source, target, " "));
        Result<StatusEffectInstance> invalidDefinition = harness.Service.Apply(
            new ApplyStatusEffectRequest(
                default,
                source,
                target,
                ReadOnlyMemory<byte>.Empty,
                new CausalityId(StatusEffectTestIds.Id(30)),
                new IdempotencyKey("k4")));

        Assert.Equal(ErrorCode.InvalidArgument, nullRequest.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, emptySource.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, emptyTarget.Error.Code);
        Assert.Equal(ErrorCode.DomainRejected, crossWorld.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, emptyKey.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, invalidDefinition.Error.Code);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
    }

    [Fact]
    public void Apply_DurationDomainMismatchWithCurrentTime_ReturnsValidationFailed()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100, StatusEffectTestIds.OtherDomain)));
        harness.AddHandler("burn");
        harness.Clock.Set(10, StatusEffectTestIds.GameDomain);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
    }

    [Fact]
    public void Apply_TimeMovedBackwards_ReturnsDomainRejectedWithoutStateChange()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler("burn");
        harness.Clock.Set(10);
        Assert.True(harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1")).IsSuccess);
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();
        harness.Clock.Set(5);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(22), "apply-2"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    [Fact]
    public void Apply_ExpiryOverflow_ReturnsValidationFailedWithoutSideEffects()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100)));
        harness.AddHandler("burn");
        harness.Clock.Set(long.MaxValue - 10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.ModifierPort.State.Committed);
    }

    [Fact]
    public void Apply_HandlerStateSchemaVersionMismatch_ReturnsSchemaMismatchAndRollsBack()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler(
            "burn",
            context =>
            {
                Result<OwnedResourceKey> staged = context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now));
                Assert.True(staged.IsSuccess, staged.Error.Message);
                return Result<EffectInstallResult>.Success(new EffectInstallResult(
                    context.Instance.StatePayload,
                    2));
            });
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.ModifierPort.State.Prepared);
    }

    [Fact]
    public void Remove_ActiveEffect_CleansResourcesInCanonicalKindOrderAndMarksRemoved()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100)));
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(102, context.Instance.Target, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageSubscription(
                    StatusEffectTestIds.Subscription(103)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        harness.Service.DrainCommittedEvents();
        harness.Clock.Set(20);

        Result<Unit> removed = harness.Service.Remove(applied.Id, "manual");

        Assert.True(removed.IsSuccess, removed.Error.Message);
        Assert.Equal(
            new[]
            {
                StatusEffectResourceKinds.Modifier,
                StatusEffectResourceKinds.Subscription,
                StatusEffectResourceKinds.Timer,
            },
            harness.Cleanup.Calls.Select(key => key.ResourceKindId).ToArray());
        StatusEffectInstance stored = harness.Service.Get(applied.Id).Value;
        Assert.Equal(EffectInstanceState.Removed, stored.State);
        Assert.Empty(stored.OwnedResources);
        Assert.Equal(3, stored.Version);
        Assert.NotNull(handler.LastRemoveContext);
        Assert.Equal(EffectInstanceState.Retiring, handler.LastRemoveContext!.Instance.State);
        Assert.Equal(2, handler.LastRemoveContext.Instance.Version);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 20), handler.LastRemoveContext.Now);
        Assert.Equal("manual", handler.LastRemoveContext.Reason);
        StatusEffectCommittedEvents events = harness.Service.DrainCommittedEvents();
        Assert.Empty(events.Applied);
        EffectRemoved removedEvent = Assert.Single(events.Removed);
        Assert.Equal(applied.Id, removedEvent.EffectId);
        Assert.Equal("manual", removedEvent.Reason);
        Assert.Equal(3, removedEvent.Version);
        StatusEffectSnapshot snapshot = harness.Service.ExportSnapshot();
        Assert.Contains(applied.Id, snapshot.RemovedTombstones);
    }

    [Fact]
    public void Remove_PartialCleanupFailure_RetainsRepairRequiredRemainingAndRetryCleansRest()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageSubscription(
                    StatusEffectTestIds.Subscription(102)).IsSuccess);
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(103, context.Instance.Target, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1")).Value;
        harness.Service.DrainCommittedEvents();
        OwnedResourceKey subscriptionKey = applied.OwnedResources[1];
        OwnedResourceKey timerKey = applied.OwnedResources[2];
        Assert.Equal(StatusEffectResourceKinds.Subscription, subscriptionKey.ResourceKindId);
        harness.Cleanup.FailKeys.Add(subscriptionKey);
        harness.Clock.Set(20);

        Result<Unit> firstAttempt = harness.Service.Remove(applied.Id, "manual");

        Assert.False(firstAttempt.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, firstAttempt.Error.Code);
        StatusEffectInstance repairing = harness.Service.Get(applied.Id).Value;
        Assert.Equal(EffectInstanceState.RepairRequired, repairing.State);
        Assert.Equal(new[] { subscriptionKey, timerKey }, repairing.OwnedResources.ToArray());
        Assert.Equal(3, repairing.Version);
        Assert.Equal(
            new[]
            {
                StatusEffectResourceKinds.Modifier,
                StatusEffectResourceKinds.Subscription,
            },
            harness.Cleanup.Calls.Select(key => key.ResourceKindId).ToArray());
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);

        harness.Cleanup.FailKeys.Clear();
        harness.Clock.Set(30);
        Result<Unit> retry = harness.Service.Remove(applied.Id, "manual");

        Assert.True(retry.IsSuccess, retry.Error.Message);
        Assert.Equal(
            new[]
            {
                StatusEffectResourceKinds.Modifier,
                StatusEffectResourceKinds.Subscription,
                StatusEffectResourceKinds.Subscription,
                StatusEffectResourceKinds.Timer,
            },
            harness.Cleanup.Calls.Select(key => key.ResourceKindId).ToArray());
        StatusEffectInstance removed = harness.Service.Get(applied.Id).Value;
        Assert.Equal(EffectInstanceState.Removed, removed.State);
        Assert.Empty(removed.OwnedResources);
        Assert.Equal(5, removed.Version);
        Assert.Single(harness.Service.DrainCommittedEvents().Removed);
    }

    [Fact]
    public void Remove_HandlerThrows_MarksRepairRequiredAndRetrySucceeds()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        StatusEffectInstance applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1")).Value;
        harness.Service.DrainCommittedEvents();
        handler.ThrowOnRemove = true;
        harness.Clock.Set(20);

        Result<Unit> failed = harness.Service.Remove(applied.Id, "manual");

        Assert.False(failed.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, failed.Error.Code);
        StatusEffectInstance repairing = harness.Service.Get(applied.Id).Value;
        Assert.Equal(EffectInstanceState.RepairRequired, repairing.State);
        Assert.Equal(applied.OwnedResources.ToArray(), repairing.OwnedResources.ToArray());
        Assert.Empty(harness.Cleanup.Calls);
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);

        handler.ThrowOnRemove = false;
        harness.Clock.Set(30);
        Result<Unit> retry = harness.Service.Remove(applied.Id, "manual");

        Assert.True(retry.IsSuccess, retry.Error.Message);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(applied.Id).Value.State);
        Assert.Single(harness.Cleanup.Calls);
    }

    [Fact]
    public void Remove_RepeatedAndUnknown_AreIdempotentNoOps()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        StatusEffectInstance applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1")).Value;
        Assert.True(harness.Service.Remove(applied.Id, "first").IsSuccess);
        harness.Service.DrainCommittedEvents();

        Result<Unit> second = harness.Service.Remove(applied.Id, "first");
        Result<Unit> unknown = harness.Service.Remove(new EffectInstanceId(StatusEffectTestIds.Id(777)), "unknown");
        Result<Unit> emptyId = harness.Service.Remove(default, "bad");
        Result<Unit> emptyReason = harness.Service.Remove(applied.Id, " ");
        Result<Unit> nullReason = harness.Service.Remove(applied.Id, null!);

        Assert.True(second.IsSuccess);
        Assert.True(unknown.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, emptyId.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, emptyReason.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nullReason.Error.Code);
        Assert.Equal(3, harness.Service.Get(applied.Id).Value.Version);
        Assert.Single(harness.Cleanup.Calls);
        Assert.Equal(1, handler.RemoveCallCount);
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);
        Assert.Equal(ErrorCode.NotFound, harness.Service.Get(new EffectInstanceId(StatusEffectTestIds.Id(777))).Error.Code);
    }

    [Fact]
    public void Remove_CrossDomainOrBackwardsTime_ReturnsDomainRejectedWithoutStateChange()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler("burn");
        harness.Clock.Set(10);
        StatusEffectInstance applied = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1")).Value;
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();
        harness.Clock.Set(20, StatusEffectTestIds.OtherDomain);

        Result<Unit> crossDomain = harness.Service.Remove(applied.Id, "manual");
        harness.Clock.Set(5, StatusEffectTestIds.GameDomain);
        Result<Unit> backwards = harness.Service.Remove(applied.Id, "manual");

        Assert.False(crossDomain.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, crossDomain.Error.Code);
        Assert.False(backwards.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, backwards.Error.Code);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(applied.Id).Value.State);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Cleanup.Calls);
    }

    [Fact]
    public void Dispel_MatchingTags_RemovesDeterministicOrderUpToMaximum()
    {
        StatusEffectTestHarness harness = new();
        ObjectRef target = StatusEffectTestIds.Unit(21);
        List<DefinitionRef> references = new();
        for (int index = 0; index < 3; index++)
        {
            DefinitionRef reference = StatusEffectTestIds.DefinitionRef("fire-" + index);
            harness.AddDefinition(StatusEffectTestIds.Definition(
                reference,
                effectKindId: "fire-" + index,
                dispelTags: new[] { "fire" }));
            ulong seed = (ulong)(101 + index);
            harness.AddHandler(
                "fire-" + index,
                context =>
                {
                    Assert.True(context.Resources.StageModifier(
                        StatusEffectTestIds.Modifier(seed, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                    return StatusEffectTestIds.EchoInstall(in context);
                });
            references.Add(reference);
        }

        harness.Clock.Set(10);
        StatusEffectInstance earliest = ApplyOne(harness, references[1], target, "k-fire-1");
        harness.Clock.Set(20);
        StatusEffectInstance middle = ApplyOne(harness, references[2], target, "k-fire-2");
        harness.Clock.Set(30);
        StatusEffectInstance firstApplied = ApplyOne(harness, references[0], target, "k-fire-0");
        harness.Service.DrainCommittedEvents();

        Result<int> dispelled = harness.Service.Dispel(target, new[] { " FIRE " }, 2);

        Assert.True(dispelled.IsSuccess, dispelled.Error.Message);
        Assert.Equal(2, dispelled.Value);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(earliest.Id).Value.State);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(middle.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(firstApplied.Id).Value.State);
        Assert.Equal(
            new[]
            {
                earliest.OwnedResources[0],
                middle.OwnedResources[0],
            },
            harness.Cleanup.Calls.ToArray());
        StatusEffectCommittedEvents events = harness.Service.DrainCommittedEvents();
        Assert.Equal(2, events.Removed.Count);
        Assert.Equal(earliest.Id, events.Removed[0].EffectId);
        Assert.Equal(middle.Id, events.Removed[1].EffectId);
        Assert.Equal("dispel", events.Removed[0].Reason);
    }

    [Fact]
    public void Dispel_RepeatedAfterAllRemoved_ReturnsZeroWithoutSideEffects()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            dispelTags: new[] { "fire" }));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        ApplyOne(harness, reference, target, "apply-1");
        Assert.Equal(1, harness.Service.Dispel(target, new[] { "fire" }, 10).Value);
        harness.Service.DrainCommittedEvents();
        int cleanupCalls = harness.Cleanup.Calls.Count;

        Result<int> second = harness.Service.Dispel(target, new[] { "fire" }, 10);

        Assert.True(second.IsSuccess);
        Assert.Equal(0, second.Value);
        Assert.Equal(cleanupCalls, harness.Cleanup.Calls.Count);
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);
    }

    [Fact]
    public void Dispel_NonMatchingOrEmptyTags_RemovesNothing()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            dispelTags: new[] { "fire" }));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(harness, reference, target, "apply-1");
        harness.Service.DrainCommittedEvents();

        Result<int> nonMatching = harness.Service.Dispel(target, new[] { "ice" }, 10);
        Result<int> emptyTags = harness.Service.Dispel(target, Array.Empty<string>(), 10);

        Assert.Equal(0, nonMatching.Value);
        Assert.Equal(0, emptyTags.Value);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(applied.Id).Value.State);
        Assert.Empty(harness.Cleanup.Calls);
    }

    [Fact]
    public void Dispel_InvalidArguments_ReturnExplicitFailures()
    {
        StatusEffectTestHarness harness = new();
        ObjectRef target = StatusEffectTestIds.Unit(21);

        Result<int> nullTags = harness.Service.Dispel(target, null!, 1);
        Result<int> nonPositiveCount = harness.Service.Dispel(target, new[] { "fire" }, 0);
        Result<int> emptyTarget = harness.Service.Dispel(default, new[] { "fire" }, 1);
        Result<int> invalidTag = harness.Service.Dispel(target, new[] { "bad tag" }, 1);

        Assert.Equal(ErrorCode.InvalidArgument, nullTags.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nonPositiveCount.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, emptyTarget.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, invalidTag.Error.Code);
    }

    [Fact]
    public void Dispel_CleanupFailure_ReturnsDiagnosticAndLeavesRepairRequired()
    {
        StatusEffectTestHarness harness = new();
        ObjectRef target = StatusEffectTestIds.Unit(21);
        List<DefinitionRef> references = new();
        for (int index = 0; index < 2; index++)
        {
            DefinitionRef reference = StatusEffectTestIds.DefinitionRef("fire-" + index);
            harness.AddDefinition(StatusEffectTestIds.Definition(
                reference,
                effectKindId: "fire-" + index,
                dispelTags: new[] { "fire" }));
            ulong seed = (ulong)(101 + index);
            harness.AddHandler(
                "fire-" + index,
                context =>
                {
                    Assert.True(context.Resources.StageModifier(
                        StatusEffectTestIds.Modifier(seed, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                    return StatusEffectTestIds.EchoInstall(in context);
                });
            references.Add(reference);
        }

        harness.Clock.Set(10);
        StatusEffectInstance first = ApplyOne(harness, references[0], target, "k1");
        harness.Clock.Set(20);
        StatusEffectInstance second = ApplyOne(harness, references[1], target, "k2");
        harness.Service.DrainCommittedEvents();
        harness.Cleanup.FailKeys.Add(first.OwnedResources[0]);

        Result<int> result = harness.Service.Dispel(target, new[] { "fire" }, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Contains("Operation=dispel", result.Error.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("RemovedCount=0", result.Error.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(EffectInstanceState.RepairRequired, harness.Service.Get(first.Id).Value.State);
        Assert.Equal(first.OwnedResources.ToArray(), harness.Service.Get(first.Id).Value.OwnedResources.ToArray());
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(second.Id).Value.State);
        Assert.Empty(harness.Service.DrainCommittedEvents().Removed);
    }

    [Fact]
    public void Dispel_TimeDomainMismatch_ReturnsDomainRejectedWithoutRemoval()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            dispelTags: new[] { "fire" }));
        harness.AddHandler("burn");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        harness.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(harness, reference, target, "apply-1");
        harness.Service.DrainCommittedEvents();
        harness.Clock.Set(20, StatusEffectTestIds.OtherDomain);

        Result<int> result = harness.Service.Dispel(target, new[] { "fire" }, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(applied.Id).Value.State);
        Assert.Empty(harness.Cleanup.Calls);
    }

    [Fact]
    public void ExpireDue_SameDomainDueOnly_ExpiresDueAndLeavesOtherDomainAndFuture()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef gameRef = StatusEffectTestIds.DefinitionRef("game-effect");
        DefinitionRef otherRef = StatusEffectTestIds.DefinitionRef("other-effect");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            gameRef,
            effectKindId: "game-effect",
            duration: StatusEffectTestIds.Duration(100, StatusEffectTestIds.GameDomain)));
        harness.AddDefinition(StatusEffectTestIds.Definition(
            otherRef,
            effectKindId: "other-effect",
            duration: StatusEffectTestIds.Duration(100, StatusEffectTestIds.OtherDomain)));
        harness.AddHandler("game-effect");
        harness.AddHandler("other-effect");
        ObjectRef target = StatusEffectTestIds.Unit(21);
        DefinitionRef futureRef = StatusEffectTestIds.DefinitionRef("game-future");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            futureRef,
            effectKindId: "game-future",
            duration: StatusEffectTestIds.Duration(200, StatusEffectTestIds.GameDomain)));
        harness.AddHandler("game-future");
        harness.Clock.Set(10, StatusEffectTestIds.GameDomain);
        StatusEffectInstance due = ApplyOne(harness, gameRef, target, "due");
        StatusEffectInstance future = ApplyOne(harness, futureRef, target, "future");
        harness.Clock.Set(10, StatusEffectTestIds.OtherDomain);
        StatusEffectInstance otherDomain = ApplyOne(harness, otherRef, target, "other");
        harness.Service.DrainCommittedEvents();

        Result<int> expired = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 110, 10);

        Assert.True(expired.IsSuccess, expired.Error.Message);
        Assert.Equal(1, expired.Value);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(due.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(future.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(otherDomain.Id).Value.State);
    }

    [Fact]
    public void ExpireDue_OrdersByExpiryAndRespectsMaximumAndIsIdempotent()
    {
        StatusEffectTestHarness harness = new();
        ObjectRef target = StatusEffectTestIds.Unit(21);
        List<DefinitionRef> references = new();
        for (int index = 0; index < 3; index++)
        {
            DefinitionRef reference = StatusEffectTestIds.DefinitionRef("exp-" + index);
            harness.AddDefinition(StatusEffectTestIds.Definition(
                reference,
                effectKindId: "exp-" + index,
                duration: StatusEffectTestIds.Duration(50)));
            harness.AddHandler("exp-" + index);
            references.Add(reference);
        }

        harness.Clock.Set(10);
        StatusEffectInstance first = ApplyOne(harness, references[0], target, "k1");
        harness.Clock.Set(20);
        StatusEffectInstance second = ApplyOne(harness, references[1], target, "k2");
        harness.Clock.Set(30);
        StatusEffectInstance third = ApplyOne(harness, references[2], target, "k3");
        harness.Service.DrainCommittedEvents();

        Result<int> firstBatch = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 70, 2);

        Assert.True(firstBatch.IsSuccess, firstBatch.Error.Message);
        Assert.Equal(2, firstBatch.Value);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(first.Id).Value.State);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(second.Id).Value.State);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(third.Id).Value.State);
        StatusEffectCommittedEvents events = harness.Service.DrainCommittedEvents();
        Assert.Equal(new[] { first.Id, second.Id }, events.Removed.Select(item => item.EffectId).ToArray());
        Assert.Equal("expired", events.Removed[0].Reason);

        Result<int> repeated = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 70, 2);
        Result<int> next = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 80, 2);

        Assert.Equal(0, repeated.Value);
        Assert.Equal(1, next.Value);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(third.Id).Value.State);
    }

    [Fact]
    public void ExpireDue_TiedExpiry_OrdersByEffectInstanceId()
    {
        StatusEffectTestHarness harness = new();
        ObjectRef target = StatusEffectTestIds.Unit(21);
        DefinitionRef firstRef = StatusEffectTestIds.DefinitionRef("tie-a");
        DefinitionRef secondRef = StatusEffectTestIds.DefinitionRef("tie-b");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            firstRef,
            effectKindId: "tie-a",
            duration: StatusEffectTestIds.Duration(50)));
        harness.AddDefinition(StatusEffectTestIds.Definition(
            secondRef,
            effectKindId: "tie-b",
            duration: StatusEffectTestIds.Duration(50)));
        harness.AddHandler("tie-a");
        harness.AddHandler("tie-b");
        harness.Clock.Set(10);
        StatusEffectInstance first = ApplyOne(harness, firstRef, target, "k1");
        StatusEffectInstance second = ApplyOne(harness, secondRef, target, "k2");
        StatusEffectInstance expectedFirst = first.Id.Value.CompareTo(second.Id.Value) < 0 ? first : second;
        harness.Service.DrainCommittedEvents();

        Result<int> result = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 60, 1);

        Assert.Equal(1, result.Value);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(expectedFirst.Id).Value.State);
    }

    [Fact]
    public void ExpireDue_TimeBackwards_ReturnsDomainRejectedWithoutStateChange()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(50)));
        harness.AddHandler("burn");
        harness.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(harness, reference, StatusEffectTestIds.Unit(21), "apply-1");
        harness.Service.DrainCommittedEvents();
        StatusEffectSnapshot before = harness.Service.ExportSnapshot();

        Result<int> result = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 5, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(EffectInstanceState.Active, harness.Service.Get(applied.Id).Value.State);
        StatusEffectAssert.SnapshotEqual(before, harness.Service.ExportSnapshot());
        Assert.Empty(harness.Cleanup.Calls);
    }

    [Fact]
    public void ExpireDue_InvalidArguments_ReturnExplicitFailures()
    {
        StatusEffectTestHarness harness = new();

        Result<int> emptyDomain = harness.Service.ExpireDue(default, 10, 1);
        Result<int> negativeUnits = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, -1, 1);
        Result<int> nonPositiveCount = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 10, 0);

        Assert.Equal(ErrorCode.ValidationFailed, emptyDomain.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, negativeUnits.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nonPositiveCount.Error.Code);
    }

    [Fact]
    public void ExpireDue_CleanupFailure_LeavesRepairRequiredAndRetryViaRemoveSucceeds()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(50)));
        harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(harness, reference, StatusEffectTestIds.Unit(21), "apply-1");
        harness.Service.DrainCommittedEvents();
        harness.Cleanup.FailAll = true;

        Result<int> expired = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 100, 10);

        Assert.False(expired.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, expired.Error.Code);
        Assert.Contains("Operation=expired", expired.Error.Detail ?? string.Empty, StringComparison.Ordinal);
        StatusEffectInstance repairing = harness.Service.Get(applied.Id).Value;
        Assert.Equal(EffectInstanceState.RepairRequired, repairing.State);
        Assert.Equal(applied.OwnedResources.ToArray(), repairing.OwnedResources.ToArray());
        Result<int> repeated = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 100, 10);
        Assert.Equal(0, repeated.Value);

        harness.Cleanup.FailAll = false;
        harness.Clock.Set(110);
        Result<Unit> retry = harness.Service.Remove(applied.Id, "retry");

        Assert.True(retry.IsSuccess, retry.Error.Message);
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(applied.Id).Value.State);
    }

    private static StatusEffectInstance ApplyOne(
        StatusEffectTestHarness harness,
        DefinitionRef reference,
        ObjectRef target,
        string idempotencyKey)
    {
        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, idempotencyKey));
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    [Fact]
    public void Remove_HandlerCleansOwnedResource_ServiceSkipsDuplicateCleanup()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        FakeStatusEffectHandler handler = harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(102, context.Instance.Target, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(harness, reference, StatusEffectTestIds.Unit(21), "apply-1");
        OwnedResourceKey modifierKey = applied.OwnedResources[0];
        OwnedResourceKey timerKey = applied.OwnedResources[1];
        handler.RemoveBehavior = context =>
        {
            Result<Unit> first = context.Resources.Remove(modifierKey);
            Result<Unit> repeated = context.Resources.Remove(modifierKey);
            Assert.True(first.IsSuccess, first.Error.Message);
            Assert.True(repeated.IsSuccess, repeated.Error.Message);
            return Result<Unit>.Success(Unit.Value);
        };
        harness.Service.DrainCommittedEvents();

        Result<Unit> removed = harness.Service.Remove(applied.Id, "manual");

        Assert.True(removed.IsSuccess, removed.Error.Message);
        Assert.Equal(new[] { modifierKey, timerKey }, harness.Cleanup.Calls.ToArray());
        Assert.Equal(EffectInstanceState.Removed, harness.Service.Get(applied.Id).Value.State);
    }

    [Fact]
    public void Remove_RestoredInstanceWithMissingHandler_ReturnsNotFoundWithoutStateChange()
    {
        StatusEffectTestHarness original = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        original.AddDefinition(StatusEffectTestIds.Definition(reference));
        original.AddHandler("burn");
        original.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(original, reference, StatusEffectTestIds.Unit(21), "apply-1");
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        StatusEffectTestHarness restored = new();
        restored.AddDefinition(StatusEffectTestIds.Definition(reference));
        Assert.True(restored.Service.RestoreSnapshot(snapshot).IsSuccess);
        restored.Clock.Set(20);

        Result<Unit> result = restored.Service.Remove(applied.Id, "manual");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(EffectInstanceState.Active, restored.Service.Get(applied.Id).Value.State);
        Assert.Empty(restored.Cleanup.Calls);
    }

    [Fact]
    public void ExpireDue_EmptySuccessfulCall_AdvancesWatermarkAndRejectsEarlierTime()
    {
        StatusEffectTestHarness harness = new();

        Result<int> empty = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 100, 10);
        Result<int> backwards = harness.Service.ExpireDue(StatusEffectTestIds.GameDomain, 50, 10);

        Assert.True(empty.IsSuccess, empty.Error.Message);
        Assert.Equal(0, empty.Value);
        Assert.False(backwards.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, backwards.Error.Code);
    }
}
