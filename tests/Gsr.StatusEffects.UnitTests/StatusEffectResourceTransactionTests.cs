using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Attributes.Contracts;
using Gsr.Domains.StatusEffects.Contracts;
using Gsr.Time.Contracts;
using Gsr.Domains.StatusEffects.Runtime;
using Xunit;

namespace Gsr.StatusEffects.UnitTests;

public sealed class StatusEffectResourceTransactionTests
{
    private static StatusEffectInstallTransaction CreateTransaction(
        out FakeModifierPort modifiers,
        out FakeTimerPort timers,
        out FakeSubscriptionPort subscriptions,
        IEffectTransactionCommitPort? commitPort = null,
        StableId? owner = null)
    {
        modifiers = new FakeModifierPort();
        timers = new FakeTimerPort();
        subscriptions = new FakeSubscriptionPort();
        return new StatusEffectInstallTransaction(
            owner ?? StatusEffectTestIds.Id(1),
            new IdempotencyKey("idem-1"),
            new EffectResourcePorts(modifiers, timers, subscriptions),
            commitPort);
    }

    [Fact]
    public void Transaction_StageResources_DoesNotInvokePortsAndReturnsDeterministicKeys()
    {
        StableId owner = StatusEffectTestIds.Id(1);
        StatusEffectInstallTransaction tx = CreateTransaction(
            out FakeModifierPort modifiers,
            out FakeTimerPort timers,
            out FakeSubscriptionPort subscriptions,
            owner: owner);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        ModifierRecord modifier = StatusEffectTestIds.Modifier(
            2,
            target,
            target,
            new TimePoint(StatusEffectTestIds.GameDomain, 5));
        TimerRecord timer = StatusEffectTestIds.Timer(3, target, new TimePoint(StatusEffectTestIds.GameDomain, 5));
        EffectTriggerSubscription subscription = StatusEffectTestIds.Subscription(4, new byte[] { 1, 2 });

        Result<OwnedResourceKey> modifierKey = tx.StageModifier(modifier);
        Result<OwnedResourceKey> timerKey = tx.StageTimer(timer);
        Result<OwnedResourceKey> subscriptionKey = tx.StageSubscription(subscription);

        Assert.True(modifierKey.IsSuccess, modifierKey.Error.Message);
        Assert.True(timerKey.IsSuccess, timerKey.Error.Message);
        Assert.True(subscriptionKey.IsSuccess, subscriptionKey.Error.Message);
        Assert.Equal(new OwnedResourceKey(owner, StatusEffectResourceKinds.Modifier, modifier.Id.Value), modifierKey.Value);
        Assert.Equal(new OwnedResourceKey(owner, StatusEffectResourceKinds.Timer, timer.Id.Value), timerKey.Value);
        Assert.Equal(owner, subscriptionKey.Value.OwnerInstanceId);
        Assert.Equal(StatusEffectResourceKinds.Subscription, subscriptionKey.Value.ResourceKindId);
        Assert.Equal(EffectInstallTransactionState.Collecting, tx.State);
        Assert.Empty(modifiers.State.PrepareCalls);
        Assert.Empty(modifiers.State.CommitCalls);
        Assert.Empty(modifiers.State.RollbackCalls);
        Assert.Empty(timers.State.CommitCalls);
        Assert.Empty(subscriptions.State.CommitCalls);
        Assert.Empty(modifiers.State.Committed);
        Assert.Empty(timers.State.Committed);
        Assert.Empty(subscriptions.State.Committed);

        StatusEffectInstallTransaction second = CreateTransaction(
            out _,
            out _,
            out _,
            owner: owner);
        Result<OwnedResourceKey> secondSubscriptionKey = second.StageSubscription(subscription);

        Assert.True(secondSubscriptionKey.IsSuccess, secondSubscriptionKey.Error.Message);
        Assert.Equal(subscriptionKey.Value, secondSubscriptionKey.Value);
    }

    [Fact]
    public void Transaction_StageTimerAndSubscription_DeepCopiesPayloadBytes()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out _, out FakeTimerPort timers, out FakeSubscriptionPort subscriptions);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        byte[] timerPayload = new byte[] { 1, 2, 3 };
        byte[] subscriptionPayload = new byte[] { 4, 5, 6 };
        TimerRecord timer = StatusEffectTestIds.Timer(3, target, now, payload: timerPayload);
        EffectTriggerSubscription subscription = StatusEffectTestIds.Subscription(4, subscriptionPayload);
        Assert.True(tx.StageTimer(timer).IsSuccess);
        Assert.True(tx.StageSubscription(subscription).IsSuccess);

        timerPayload[0] = 99;
        subscriptionPayload[0] = 88;
        Assert.True(tx.Prepare().IsSuccess);
        Assert.True(tx.Commit().IsSuccess);

        TimerRecord storedTimer = Assert.Single(timers.State.Committed.Values);
        EffectTriggerSubscription storedSubscription = Assert.Single(subscriptions.State.Committed.Values);
        Assert.Equal(new byte[] { 1, 2, 3 }, storedTimer.Payload.ToArray());
        Assert.Equal(new byte[] { 4, 5, 6 }, storedSubscription.Payload.ToArray());
    }

    [Fact]
    public void Transaction_Prepare_ReturnsCanonicalSortedKeysAndPreValidatesWithoutCommitting()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(
            out FakeModifierPort modifiers,
            out FakeTimerPort timers,
            out FakeSubscriptionPort subscriptions);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        Result<OwnedResourceKey> timerKey = tx.StageTimer(StatusEffectTestIds.Timer(3, target, now));
        Result<OwnedResourceKey> subscriptionKey = tx.StageSubscription(StatusEffectTestIds.Subscription(4));
        Result<OwnedResourceKey> modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now));

        Result<IReadOnlyList<OwnedResourceKey>> prepared = tx.Prepare();

        Assert.True(prepared.IsSuccess, prepared.Error.Message);
        Assert.Equal(
            new[] { modifierKey.Value, subscriptionKey.Value, timerKey.Value },
            prepared.Value.ToArray());
        Assert.Single(modifiers.State.PrepareCalls);
        Assert.Single(timers.State.PrepareCalls);
        Assert.Single(subscriptions.State.PrepareCalls);
        Assert.Empty(modifiers.State.CommitCalls);
        Assert.Empty(timers.State.CommitCalls);
        Assert.Empty(subscriptions.State.CommitCalls);
        Assert.Empty(modifiers.State.Committed);
        Assert.Empty(timers.State.Committed);
        Assert.Empty(subscriptions.State.Committed);
        Assert.Equal(EffectInstallTransactionState.Prepared, tx.State);
    }

    [Fact]
    public void Transaction_Prepare_Repeated_IsIdempotent()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out _, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now));

        Result<IReadOnlyList<OwnedResourceKey>> first = tx.Prepare();
        Result<IReadOnlyList<OwnedResourceKey>> second = tx.Prepare();

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.ToArray(), second.Value.ToArray());
        Assert.Single(modifiers.State.PrepareCalls);
    }

    [Fact]
    public void Transaction_Prepare_SecondParticipantFailure_RollsBackAllStagedIntents()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(
            out FakeModifierPort modifiers,
            out FakeTimerPort timers,
            out FakeSubscriptionPort subscriptions);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey timerKey = tx.StageTimer(StatusEffectTestIds.Timer(3, target, now)).Value;
        OwnedResourceKey subscriptionKey = tx.StageSubscription(StatusEffectTestIds.Subscription(4)).Value;
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        subscriptions.State.FailAllPrepare = true;

        Result<IReadOnlyList<OwnedResourceKey>> result = tx.Prepare();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Equal(EffectInstallTransactionState.Aborted, tx.State);
        Assert.Null(tx.Fault);
        Assert.Equal(new[] { modifierKey }, modifiers.State.PrepareCalls.ToArray());
        Assert.Equal(new[] { subscriptionKey }, subscriptions.State.PrepareCalls.ToArray());
        Assert.Empty(timers.State.PrepareCalls);
        Assert.Equal(new[] { subscriptionKey }, subscriptions.State.RollbackCalls.ToArray());
        Assert.Equal(new[] { modifierKey }, modifiers.State.RollbackCalls.ToArray());
        Assert.Empty(timers.State.RollbackCalls);
        Assert.Empty(modifiers.State.Prepared);
        Assert.Empty(modifiers.State.Committed);
        Assert.Empty(timers.State.Prepared);
        Assert.Empty(timers.State.Committed);
        Assert.Empty(subscriptions.State.Prepared);
        Assert.Empty(subscriptions.State.Committed);
    }

    [Fact]
    public void Transaction_PrepareFailureRollbackFailure_RecordsWorldFaultedDiagnostic()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(
            out FakeModifierPort modifiers,
            out _,
            out FakeSubscriptionPort subscriptions);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        tx.StageSubscription(StatusEffectTestIds.Subscription(4));
        subscriptions.State.FailAllPrepare = true;
        modifiers.State.FailAllRollback = true;

        Result<IReadOnlyList<OwnedResourceKey>> result = tx.Prepare();

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.Equal(EffectInstallTransactionState.Faulted, tx.State);
        Assert.NotNull(tx.Fault);
        Assert.True(tx.Fault!.WorldFaulted);
        Assert.Equal(new[] { modifierKey }, tx.Fault.UnresolvedResources.ToArray());
    }

    [Fact]
    public void Transaction_Commit_SuccessCommitsAllAndRejectsStageCommitAndRollback()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(
            out FakeModifierPort modifiers,
            out FakeTimerPort timers,
            out FakeSubscriptionPort subscriptions);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        OwnedResourceKey timerKey = tx.StageTimer(StatusEffectTestIds.Timer(3, target, now)).Value;
        OwnedResourceKey subscriptionKey = tx.StageSubscription(StatusEffectTestIds.Subscription(4)).Value;
        Assert.True(tx.Prepare().IsSuccess);

        Result<Unit> commit = tx.Commit();

        Assert.True(commit.IsSuccess, commit.Error.Message);
        Assert.Equal(EffectInstallTransactionState.Committed, tx.State);
        Assert.Equal(new[] { modifierKey }, modifiers.State.Committed.Keys.ToArray());
        Assert.Equal(new[] { timerKey }, timers.State.Committed.Keys.ToArray());
        Assert.Equal(new[] { subscriptionKey }, subscriptions.State.Committed.Keys.ToArray());
        Assert.Empty(modifiers.State.Prepared);
        Assert.Empty(timers.State.Prepared);
        Assert.Empty(subscriptions.State.Prepared);
        Result<OwnedResourceKey> lateStage = tx.StageModifier(
            StatusEffectTestIds.Modifier(5, target, target, now));
        Result<Unit> rollback = tx.Rollback();
        Result<Unit> secondCommit = tx.Commit();
        Assert.Equal(ErrorCode.InvalidState, lateStage.Error.Code);
        Assert.Equal(ErrorCode.InvalidState, rollback.Error.Code);
        Assert.Equal(ErrorCode.InvalidState, secondCommit.Error.Code);
        tx.Dispose();
        Assert.Equal(EffectInstallTransactionState.Committed, tx.State);
        Assert.Empty(modifiers.State.RollbackCalls);
        Assert.Empty(timers.State.RollbackCalls);
        Assert.Empty(subscriptions.State.RollbackCalls);
    }

    [Fact]
    public void Transaction_Commit_ParticipantFailureCompensatesAndReturnsFailureDiagnostic()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out FakeTimerPort timers, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        OwnedResourceKey timerKey = tx.StageTimer(StatusEffectTestIds.Timer(3, target, now)).Value;
        Assert.True(tx.Prepare().IsSuccess);
        timers.State.FailAllCommit = true;
        timers.State.FailureCode = ErrorCode.DomainRejected;

        Result<Unit> commit = tx.Commit();

        Assert.False(commit.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, commit.Error.Code);
        Assert.Equal(EffectInstallTransactionState.Aborted, tx.State);
        Assert.NotNull(tx.Fault);
        Assert.False(tx.Fault!.WorldFaulted);
        Assert.Equal(ErrorCode.DomainRejected, tx.Fault.Code);
        Assert.Empty(tx.Fault.UnresolvedResources);
        Assert.Equal(new[] { modifierKey }, modifiers.State.CommitCalls.ToArray());
        Assert.Equal(new[] { timerKey }, timers.State.CommitCalls.ToArray());
        Assert.Equal(new[] { modifierKey }, modifiers.State.RollbackCalls.ToArray());
        Assert.Equal(new[] { timerKey }, timers.State.RollbackCalls.ToArray());
        Assert.Empty(modifiers.State.Committed);
        Assert.Empty(timers.State.Committed);
        Assert.Empty(modifiers.State.Prepared);
        Assert.Empty(timers.State.Prepared);
    }

    [Fact]
    public void Transaction_Commit_CompensationFailureRecordsWorldFaultAndUnresolvedResources()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out FakeTimerPort timers, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        tx.StageTimer(StatusEffectTestIds.Timer(3, target, now));
        Assert.True(tx.Prepare().IsSuccess);
        timers.State.FailAllCommit = true;
        timers.State.FailureCode = ErrorCode.DomainRejected;
        modifiers.State.FailAllRollback = true;

        Result<Unit> commit = tx.Commit();

        Assert.False(commit.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, commit.Error.Code);
        Assert.Equal(EffectInstallTransactionState.Faulted, tx.State);
        Assert.NotNull(tx.Fault);
        Assert.True(tx.Fault!.WorldFaulted);
        Assert.Equal(new[] { modifierKey }, tx.Fault.UnresolvedResources.ToArray());
        Assert.Equal(new[] { modifierKey }, modifiers.State.Committed.Keys.ToArray());

        modifiers.State.FailAllRollback = false;
        Result<Unit> rollback = tx.Rollback();

        Assert.True(rollback.IsSuccess, rollback.Error.Message);
        Assert.Equal(EffectInstallTransactionState.Aborted, tx.State);
        Assert.Null(tx.Fault);
        Assert.Empty(modifiers.State.Committed);
    }

    [Fact]
    public void Transaction_Commit_UnrecoverableParticipantFailure_ReturnsFaultedDiagnostic()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out FakeTimerPort timers, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now));
        tx.StageTimer(StatusEffectTestIds.Timer(3, target, now));
        Assert.True(tx.Prepare().IsSuccess);
        timers.State.FailAllCommit = true;
        timers.State.FailureCode = ErrorCode.CoreInvariantViolation;

        Result<Unit> commit = tx.Commit();

        Assert.False(commit.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, commit.Error.Code);
        Assert.Equal(EffectInstallTransactionState.Faulted, tx.State);
        Assert.NotNull(tx.Fault);
        Assert.True(tx.Fault!.WorldFaulted);
        Assert.Empty(timers.State.Committed);
        Assert.Empty(modifiers.State.Committed);
        Assert.Single(modifiers.State.RollbackCalls);
    }

    [Fact]
    public void Transaction_Rollback_PreparedReleasesAllAndIsIdempotent()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out FakeTimerPort timers, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        OwnedResourceKey timerKey = tx.StageTimer(StatusEffectTestIds.Timer(3, target, now)).Value;
        Assert.True(tx.Prepare().IsSuccess);

        Result<Unit> first = tx.Rollback();
        Result<Unit> second = tx.Rollback();

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(EffectInstallTransactionState.Aborted, tx.State);
        Assert.Equal(new[] { timerKey }, timers.State.RollbackCalls.ToArray());
        Assert.Equal(new[] { modifierKey }, modifiers.State.RollbackCalls.ToArray());
        Assert.Empty(modifiers.State.Prepared);
        Assert.Empty(timers.State.Prepared);
        Result<OwnedResourceKey> stageAfter = tx.StageTimer(
            StatusEffectTestIds.Timer(4, target, now));
        Result<Unit> commitAfter = tx.Commit();
        Assert.Equal(ErrorCode.InvalidState, stageAfter.Error.Code);
        Assert.Equal(ErrorCode.InvalidState, commitAfter.Error.Code);
    }

    [Fact]
    public void Transaction_Dispose_UncommittedRollsBackOnceAndIsIdempotent()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out _, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        OwnedResourceKey modifierKey = tx.StageModifier(StatusEffectTestIds.Modifier(2, target, target, now)).Value;
        Assert.True(tx.Prepare().IsSuccess);

        tx.Dispose();
        tx.Dispose();

        Assert.Equal(EffectInstallTransactionState.Aborted, tx.State);
        Assert.Equal(new[] { modifierKey }, modifiers.State.RollbackCalls.ToArray());
        Assert.Empty(modifiers.State.Prepared);
        Result<Unit> commitAfter = tx.Commit();
        Assert.Equal(ErrorCode.InvalidState, commitAfter.Error.Code);
    }

    [Fact]
    public void Transaction_Stage_ValidatesArgumentsAndRejectsDuplicateKeys()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out _, out _, out _);
        ObjectRef target = StatusEffectTestIds.Unit(10);
        TimePoint now = new(StatusEffectTestIds.GameDomain, 5);
        ModifierRecord modifier = StatusEffectTestIds.Modifier(2, target, target, now);

        Result<OwnedResourceKey> nullModifier = tx.StageModifier(null!);
        Result<OwnedResourceKey> invalidModifier = tx.StageModifier(modifier with
        {
            Target = new Gsr.Attributes.Contracts.AttributeKey(default, new Gsr.Attributes.Contracts.AttributeId("health")),
        });
        Result<OwnedResourceKey> nullTimer = tx.StageTimer(null!);
        Result<OwnedResourceKey> invalidTimer = tx.StageTimer(
            StatusEffectTestIds.Timer(3, target, now) with { DueUnits = -1 });
        Result<OwnedResourceKey> nullSubscription = tx.StageSubscription(null!);
        Result<OwnedResourceKey> invalidSubscription = tx.StageSubscription(
            StatusEffectTestIds.Subscription(4) with { SchemaVersion = 0 });
        Result<OwnedResourceKey> first = tx.StageTimer(StatusEffectTestIds.Timer(5, target, now));
        Result<OwnedResourceKey> duplicate = tx.StageTimer(StatusEffectTestIds.Timer(5, target, now));

        Assert.Equal(ErrorCode.InvalidArgument, nullModifier.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, invalidModifier.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nullTimer.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, invalidTimer.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nullSubscription.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, invalidSubscription.Error.Code);
        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void Transaction_EmptyStaged_PrepareAndCommitSucceed()
    {
        StatusEffectInstallTransaction tx = CreateTransaction(out FakeModifierPort modifiers, out _, out _);

        Result<IReadOnlyList<OwnedResourceKey>> prepare = tx.Prepare();
        Result<Unit> commit = tx.Commit();

        Assert.True(prepare.IsSuccess, prepare.Error.Message);
        Assert.Empty(prepare.Value);
        Assert.True(commit.IsSuccess, commit.Error.Message);
        Assert.Equal(EffectInstallTransactionState.Committed, tx.State);
        Assert.Empty(modifiers.State.PrepareCalls);
        Assert.Empty(modifiers.State.CommitCalls);
    }

    [Fact]
    public void Apply_StagedResources_InstallsResourcesAndRecordsSortedOwnedKeys()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference, duration: StatusEffectTestIds.Duration(100)));
        harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)
                    .Id.Value.IsEmpty == false);
                Result<OwnedResourceKey> modifier = context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now));
                Result<OwnedResourceKey> timer = context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(102, context.Instance.Target, context.Now));
                Result<OwnedResourceKey> subscription = context.Resources.StageSubscription(
                    StatusEffectTestIds.Subscription(103));
                Assert.True(modifier.IsSuccess, modifier.Error.Message);
                Assert.True(timer.IsSuccess, timer.Error.Message);
                Assert.True(subscription.IsSuccess, subscription.Error.Message);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        ObjectRef source = StatusEffectTestIds.Unit(20);
        ObjectRef target = StatusEffectTestIds.Unit(21);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, source, target, "apply-1"));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(3, result.Value.OwnedResources.Count);
        Assert.Equal(
            new[]
            {
                StatusEffectResourceKinds.Modifier,
                StatusEffectResourceKinds.Subscription,
                StatusEffectResourceKinds.Timer,
            },
            result.Value.OwnedResources.Select(key => key.ResourceKindId).ToArray());
        Assert.Single(harness.ModifierPort.State.Committed);
        Assert.Single(harness.TimerPort.State.Committed);
        Assert.Single(harness.SubscriptionPort.State.Committed);
        Assert.Equal(StatusEffectResourceKinds.Modifier, result.Value.OwnedResources[0].ResourceKindId);
        Assert.Equal(StatusEffectTestIds.Id(101), result.Value.OwnedResources[0].ResourceId);
    }

    [Fact]
    public void Apply_SecondParticipantPrepareFailure_RollsBackAndLeavesNoStateOrResources()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference, duration: StatusEffectTestIds.Duration(100)));
        harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageSubscription(
                    StatusEffectTestIds.Subscription(102)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.SubscriptionPort.State.FailAllPrepare = true;
        harness.Clock.Set(10);
        ObjectRef target = StatusEffectTestIds.Unit(21);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), target, "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Empty(harness.ModifierPort.State.Prepared);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.SubscriptionPort.State.Prepared);
        Assert.Empty(harness.SubscriptionPort.State.Committed);
        Assert.Equal(
            new[] { StatusEffectResourceKinds.Modifier },
            harness.ModifierPort.State.RollbackCalls.Select(key => key.ResourceKindId).ToArray());
        Assert.Equal(
            new[] { StatusEffectResourceKinds.Subscription },
            harness.SubscriptionPort.State.RollbackCalls.Select(key => key.ResourceKindId).ToArray());
        StatusEffectSnapshot snapshot = harness.Service.ExportSnapshot();
        Assert.Empty(snapshot.Instances);
        Assert.Empty(snapshot.IdempotencyRecords);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    [Fact]
    public void Apply_HandlerFailure_RollsBackAndLeavesNoStateOrResources()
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
                return Result<EffectInstallResult>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Handler rejected application."));
            });
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Empty(harness.ModifierPort.State.PrepareCalls);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.Service.ExportSnapshot().IdempotencyRecords);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    [Fact]
    public void Apply_HandlerThrows_IsolatesFailureAndLeavesNoStateOrResources()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        FakeStatusEffectHandler handler = harness.AddHandler("burn");
        handler.ThrowOnApply = true;
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }

    [Fact]
    public void Apply_ResourceCommitFailure_RestoresStateAndReturnsDiagnostic()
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
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(102, context.Instance.Target, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        harness.TimerPort.State.FailAllCommit = true;
        harness.TimerPort.State.FailureCode = ErrorCode.DomainRejected;

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.TimerPort.State.Committed);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.Service.ExportSnapshot().IdempotencyRecords);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
        Assert.False(harness.Service.IsWorldFaulted);
        Assert.NotNull(harness.Service.FaultDiagnostic);
        Assert.False(harness.Service.FaultDiagnostic!.WorldFaulted);
        Assert.Equal(ErrorCode.DomainRejected, harness.Service.FaultDiagnostic.Code);
    }

    [Fact]
    public void Apply_ResourceCommitCompensationFailure_RecordsWorldFaultDiagnostic()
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
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(102, context.Instance.Target, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        harness.TimerPort.State.FailAllCommit = true;
        harness.TimerPort.State.FailureCode = ErrorCode.DomainRejected;
        harness.ModifierPort.State.FailAllRollback = true;

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.True(harness.Service.IsWorldFaulted);
        Assert.NotNull(harness.Service.FaultDiagnostic);
        Assert.True(harness.Service.FaultDiagnostic!.WorldFaulted);
        Assert.Contains(
            harness.Service.FaultDiagnostic.UnresolvedResources,
            key => key.ResourceKindId == StatusEffectResourceKinds.Modifier &&
                key.ResourceId == StatusEffectTestIds.Id(101));
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Result<StatusEffectInstance> afterFault = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-2"));
        Assert.False(afterFault.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, afterFault.Error.Code);
    }

    [Fact]
    public void Apply_CommitPortFailure_RollsBackPreparedResourcesAndLeavesNoState()
    {
        ScriptedCommitPort commitPort = new()
        {
            Handler = _ => Result<EffectCommitOutcome>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Commit port unavailable.")),
        };
        StatusEffectTestHarness harness = new(commitPort: commitPort);
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler(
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

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.NotNull(commitPort.LastParticipants);
        Assert.Equal(2, commitPort.LastParticipants!.Count);
        Assert.Equal(
            new[] { "gsr.status-effect.effect-state", "gsr.status-effect.resources" },
            commitPort.LastParticipants.Select(participant => participant.ParticipantId).ToArray());
        Assert.Empty(harness.ModifierPort.State.Prepared);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.TimerPort.State.Prepared);
        Assert.Empty(harness.TimerPort.State.Committed);
        Assert.Single(harness.ModifierPort.State.RollbackCalls);
        Assert.Single(harness.TimerPort.State.RollbackCalls);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.Service.ExportSnapshot().IdempotencyRecords);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
        Assert.False(harness.Service.IsWorldFaulted);
        Assert.NotNull(harness.Service.FaultDiagnostic);
        Assert.False(harness.Service.FaultDiagnostic!.WorldFaulted);
    }

    [Fact]
    public void Apply_CommitPortWorldFaultOutcome_RestoresStateAndRecordsWorldFault()
    {
        ScriptedCommitPort commitPort = new()
        {
            Handler = _ => Result<EffectCommitOutcome>.Success(new EffectCommitOutcome(
                false,
                true,
                new GsrError(ErrorCode.CoreInvariantViolation, "Participant reported unrecoverable fault."),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "gsr.status-effect.resources" })),
        };
        StatusEffectTestHarness harness = new(commitPort: commitPort);
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        harness.AddDefinition(StatusEffectTestIds.Definition(reference));
        harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(101, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);

        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(reference, StatusEffectTestIds.Unit(20), StatusEffectTestIds.Unit(21), "apply-1"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.True(harness.Service.IsWorldFaulted);
        Assert.NotNull(harness.Service.FaultDiagnostic);
        Assert.True(harness.Service.FaultDiagnostic!.WorldFaulted);
        Assert.Single(harness.ModifierPort.State.RollbackCalls);
        Assert.Empty(harness.ModifierPort.State.Prepared);
        Assert.Empty(harness.ModifierPort.State.Committed);
        Assert.Empty(harness.Service.ExportSnapshot().Instances);
        Assert.Empty(harness.Service.ExportSnapshot().IdempotencyRecords);
        Assert.Empty(harness.Service.DrainCommittedEvents().Applied);
    }
}
