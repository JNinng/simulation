using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.StatusEffects.Contracts;
using Gsr.Domains.StatusEffects.Runtime;
using Xunit;

namespace Gsr.StatusEffects.UnitTests;

public sealed class StatusEffectSnapshotTests
{
    [Fact]
    public void ExportSnapshot_RoundTrip_PreservesAllPersistentFieldsAndStates()
    {
        StatusEffectTestHarness original = new();
        DefinitionRef roundRef = StatusEffectTestIds.DefinitionRef("round");
        DefinitionRef repairRef = StatusEffectTestIds.DefinitionRef("repair");
        DefinitionRef goneRef = StatusEffectTestIds.DefinitionRef("gone");
        original.AddDefinition(StatusEffectTestIds.Definition(
            roundRef,
            effectKindId: "round",
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 3));
        original.AddDefinition(StatusEffectTestIds.Definition(repairRef, effectKindId: "repair"));
        original.AddDefinition(StatusEffectTestIds.Definition(goneRef, effectKindId: "gone"));
        original.AddHandler(
            "round",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(
                        (ulong)(700 + context.Instance.Version),
                        context.Instance.Target,
                        context.Instance.Source,
                        context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        original.AddHandler(
            "repair",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(801, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(802, context.Instance.Target, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        original.AddHandler(
            "gone",
            context =>
            {
                Assert.True(context.Resources.StageSubscription(StatusEffectTestIds.Subscription(803)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        ObjectRef target = StatusEffectTestIds.Unit(21);
        original.Clock.Set(10);
        StatusEffectInstance round = ApplyOne(original, roundRef, target, "round-1", new byte[] { 7 });
        original.Clock.Set(20);
        ApplyOne(original, roundRef, target, "round-2", new byte[] { 8 });
        original.Clock.Set(30);
        StatusEffectInstance repair = ApplyOne(original, repairRef, target, "repair-1");
        OwnedResourceKey timerKey = repair.OwnedResources.Single(key => key.ResourceKindId == StatusEffectResourceKinds.Timer);
        original.Cleanup.FailKeys.Add(timerKey);
        Assert.False(original.Service.Remove(repair.Id, "repair").IsSuccess);
        StatusEffectInstance gone = ApplyOne(original, goneRef, target, "gone-1");
        Assert.True(original.Service.Remove(gone.Id, "gone-remove").IsSuccess);
        original.Service.DrainCommittedEvents();

        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();

        Assert.Equal(StatusEffectSnapshotSchema.ServiceSchema, snapshot.Schema);
        Assert.Equal(StatusEffectSnapshotSchema.ServiceSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(3, snapshot.Definitions.Count);
        Assert.Equal(3, snapshot.Instances.Count);
        Assert.Equal(1, snapshot.IdempotencyRecords.Count(record => record.IdempotencyKey == "round-1"));
        Assert.Contains(gone.Id, snapshot.RemovedTombstones);
        Assert.Equal(1, snapshot.TimeWatermarks.Count(watermark => watermark.Domain == StatusEffectTestIds.GameDomain));
        Assert.Equal(2, snapshot.Instances.Single(instance => instance.Id == round.Id).StackCount);
        Assert.Equal(EffectInstanceState.RepairRequired, snapshot.Instances.Single(instance => instance.Id == repair.Id).State);
        Assert.Equal(
            new[] { timerKey },
            snapshot.Instances.Single(instance => instance.Id == repair.Id).OwnedResources.ToArray());
        Assert.Equal(EffectInstanceState.Removed, snapshot.Instances.Single(instance => instance.Id == gone.Id).State);

        StatusEffectTestHarness restoredHarness = CreateHarnessWithSameDefinitionsAndHandlers();
        Result<Unit> restoredResult = restoredHarness.Service.RestoreSnapshot(snapshot);

        Assert.True(restoredResult.IsSuccess, restoredResult.Error.Message);
        StatusEffectAssert.SnapshotEqual(snapshot, restoredHarness.Service.ExportSnapshot());
        StatusEffectAssert.InstanceEqual(
            original.Service.Get(round.Id).Value,
            restoredHarness.Service.Get(round.Id).Value);
        StatusEffectAssert.InstanceEqual(
            original.Service.Get(repair.Id).Value,
            restoredHarness.Service.Get(repair.Id).Value);
        StatusEffectAssert.InstanceEqual(
            original.Service.Get(gone.Id).Value,
            restoredHarness.Service.Get(gone.Id).Value);
    }

    [Fact]
    public void RestoreSnapshot_ActiveEffectContinuation_MatchesUninterruptedForRefreshExpireAndRemove()
    {
        StatusEffectTestHarness original = CreateContinuationHarness();
        StatusEffectTestHarness restored = CreateContinuationHarness();
        ObjectRef targetA = StatusEffectTestIds.Unit(21);
        ObjectRef targetB = StatusEffectTestIds.Unit(22);
        original.Clock.Set(10);
        StatusEffectInstance originalFirst = ApplyOne(original, ContinuationReference(), targetA, "apply-1", new byte[] { 1 });
        original.Clock.Set(20);
        StatusEffectInstance originalSecond = ApplyOne(original, ContinuationReference(), targetA, "apply-2", new byte[] { 2 });
        Assert.Equal(2, originalSecond.StackCount);
        original.Clock.Set(30);
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        Assert.True(restored.Service.RestoreSnapshot(snapshot).IsSuccess, "Restore should succeed.");
        restored.Clock.Set(30);

        Result<StatusEffectInstance> originalThird = original.Service.Apply(
            StatusEffectTestIds.Request(ContinuationReference(), StatusEffectTestIds.Unit(20), targetA, "apply-3"));
        Result<StatusEffectInstance> restoredThird = restored.Service.Apply(
            StatusEffectTestIds.Request(ContinuationReference(), StatusEffectTestIds.Unit(20), targetA, "apply-3"));

        Assert.True(originalThird.IsSuccess, originalThird.Error.Message);
        Assert.True(restoredThird.IsSuccess, restoredThird.Error.Message);
        StatusEffectAssert.InstanceEqual(originalThird.Value, restoredThird.Value);
        Assert.Equal(originalFirst.Id, originalThird.Value.Id);
        Assert.Equal(3, restoredThird.Value.StackCount);
        Assert.Equal(3, restoredThird.Value.OwnedResources.Count);
        Assert.Equal(new TimePoint(StatusEffectTestIds.GameDomain, 130), restoredThird.Value.ExpiresAt);

        Result<StatusEffectInstance> originalNew = original.Service.Apply(
            StatusEffectTestIds.Request(ContinuationReference(), StatusEffectTestIds.Unit(20), targetB, "apply-b"));
        Result<StatusEffectInstance> restoredNew = restored.Service.Apply(
            StatusEffectTestIds.Request(ContinuationReference(), StatusEffectTestIds.Unit(20), targetB, "apply-b"));
        Assert.True(originalNew.IsSuccess, originalNew.Error.Message);
        Assert.True(restoredNew.IsSuccess, restoredNew.Error.Message);
        StatusEffectAssert.InstanceEqual(originalNew.Value, restoredNew.Value);

        Result<int> originalExpired = original.Service.ExpireDue(StatusEffectTestIds.GameDomain, 130, 10);
        Result<int> restoredExpired = restored.Service.ExpireDue(StatusEffectTestIds.GameDomain, 130, 10);
        Assert.Equal(originalExpired.Value, restoredExpired.Value);
        Assert.Equal(2, restoredExpired.Value);
        StatusEffectAssert.SnapshotEqual(original.Service.ExportSnapshot(), restored.Service.ExportSnapshot());
        StatusEffectAssert.InstanceEqual(
            original.Service.Get(originalFirst.Id).Value,
            restored.Service.Get(originalFirst.Id).Value);
        Assert.Equal(EffectInstanceState.Removed, restored.Service.Get(originalFirst.Id).Value.State);
    }

    [Fact]
    public void RestoreSnapshot_RemoveAfterRestore_MatchesUninterrupted()
    {
        StatusEffectTestHarness original = CreateContinuationHarness();
        StatusEffectTestHarness restored = CreateContinuationHarness();
        original.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(original, ContinuationReference(), StatusEffectTestIds.Unit(21), "apply-1");
        original.Clock.Set(20);
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        Assert.True(restored.Service.RestoreSnapshot(snapshot).IsSuccess);
        restored.Clock.Set(20);
        original.Service.DrainCommittedEvents();
        restored.Service.DrainCommittedEvents();

        Result<Unit> originalRemove = original.Service.Remove(applied.Id, "manual");
        Result<Unit> restoredRemove = restored.Service.Remove(applied.Id, "manual");

        Assert.True(originalRemove.IsSuccess, originalRemove.Error.Message);
        Assert.True(restoredRemove.IsSuccess, restoredRemove.Error.Message);
        StatusEffectAssert.InstanceEqual(
            original.Service.Get(applied.Id).Value,
            restored.Service.Get(applied.Id).Value);
        StatusEffectAssert.SnapshotEqual(original.Service.ExportSnapshot(), restored.Service.ExportSnapshot());
        StatusEffectCommittedEvents originalEvents = original.Service.DrainCommittedEvents();
        StatusEffectCommittedEvents restoredEvents = restored.Service.DrainCommittedEvents();
        Assert.Equal(originalEvents.Removed.ToArray(), restoredEvents.Removed.ToArray());
    }

    [Fact]
    public void RestoreSnapshot_IdempotencyReplay_ReturnsStoredResultWithoutReapplying()
    {
        StatusEffectTestHarness original = CreateContinuationHarness();
        original.Clock.Set(10);
        ApplyStatusEffectRequest request = StatusEffectTestIds.Request(
            ContinuationReference(),
            StatusEffectTestIds.Unit(20),
            StatusEffectTestIds.Unit(21),
            "apply-1",
            new byte[] { 1 });
        StatusEffectInstance applied = original.Service.Apply(in request).Value;
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        StatusEffectTestHarness restored = CreateContinuationHarness();
        Assert.True(restored.Service.RestoreSnapshot(snapshot).IsSuccess);
        FakeStatusEffectHandler restoredHandler = (FakeStatusEffectHandler)restored.Handlers.Get("continuation").Value;
        restored.Clock.Set(20);

        Result<StatusEffectInstance> replay = restored.Service.Apply(in request);

        Assert.True(replay.IsSuccess, replay.Error.Message);
        StatusEffectAssert.InstanceEqual(applied, replay.Value);
        Assert.Equal(0, restoredHandler.ApplyCallCount);
        Assert.Empty(restored.ModifierPort.State.Committed);
        StatusEffectAssert.SnapshotEqual(snapshot, restored.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_RepairRequiredRemainingResources_PreservedAndRetryCleansAfterRestore()
    {
        StatusEffectTestHarness original = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef("repair");
        original.AddDefinition(StatusEffectTestIds.Definition(reference, effectKindId: "repair"));
        original.AddHandler(
            "repair",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(801, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                Assert.True(context.Resources.StageTimer(
                    StatusEffectTestIds.Timer(802, context.Instance.Target, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        original.Clock.Set(10);
        StatusEffectInstance applied = ApplyOne(original, reference, StatusEffectTestIds.Unit(21), "apply-1");
        OwnedResourceKey modifierKey = applied.OwnedResources[0];
        OwnedResourceKey timerKey = applied.OwnedResources[1];
        original.Cleanup.FailKeys.Add(timerKey);
        Assert.False(original.Service.Remove(applied.Id, "manual").IsSuccess);
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        StatusEffectTestHarness restored = new();
        restored.AddDefinition(StatusEffectTestIds.Definition(reference, effectKindId: "repair"));
        restored.AddHandler("repair");
        Assert.True(restored.Service.RestoreSnapshot(snapshot).IsSuccess);
        restored.Clock.Set(20);

        StatusEffectInstance repairing = restored.Service.Get(applied.Id).Value;
        Assert.Equal(EffectInstanceState.RepairRequired, repairing.State);
        Assert.Equal(new[] { timerKey }, repairing.OwnedResources.ToArray());
        Assert.Equal(StatusEffectResourceKinds.Modifier, modifierKey.ResourceKindId);
        Assert.Equal(new[] { timerKey }, snapshot.Instances[0].OwnedResources.ToArray());

        Result<Unit> retry = restored.Service.Remove(applied.Id, "retry");

        Assert.True(retry.IsSuccess, retry.Error.Message);
        Assert.Equal(EffectInstanceState.Removed, restored.Service.Get(applied.Id).Value.State);
        Assert.Equal(new[] { timerKey }, restored.Cleanup.Calls.ToArray());
    }

    [Fact]
    public void RestoreSnapshot_UnknownSchemaOrVersion_ReturnsSchemaMismatchAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshot unknownSchema = snapshot with { Schema = new SchemaId("gsr.unknown") };
        StatusEffectSnapshot unknownVersion = snapshot with { SchemaVersion = 2 };

        Result<Unit> schemaResult = harness.Service.RestoreSnapshot(unknownSchema);
        Result<Unit> versionResult = harness.Service.RestoreSnapshot(unknownVersion);

        Assert.False(schemaResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, schemaResult.Error.Code);
        Assert.False(versionResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, versionResult.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_NullSnapshot_ReturnsInvalidArgument()
    {
        StatusEffectTestHarness harness = new();

        Result<Unit> result = harness.Service.RestoreSnapshot(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_NullCollection_ReturnsCorruptDataAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();

        Result<Unit> result = harness.Service.RestoreSnapshot(snapshot with { Instances = null! });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DuplicateInstanceId_ReturnsDuplicateIdentityAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshot duplicate = snapshot with
        {
            Instances = new[] { snapshot.Instances[0], snapshot.Instances[0] },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(duplicate);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DuplicateDefinition_ReturnsDuplicateIdentityAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshot duplicate = snapshot with
        {
            Definitions = new[] { snapshot.Definitions[0], snapshot.Definitions[0] },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(duplicate);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DuplicateTombstone_ReturnsDuplicateIdentityAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectInstance removed = snapshot.Instances[0] with
        {
            State = EffectInstanceState.Removed,
            OwnedResources = Array.Empty<OwnedResourceKey>(),
            Version = 2,
        };
        EffectInstanceId removedId = removed.Id;
        StatusEffectSnapshot duplicate = snapshot with
        {
            Instances = new[] { snapshot.Instances[0], removed },
            RemovedTombstones = new[] { removedId, removedId },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(duplicate);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DuplicateIdempotencyKey_ReturnsDuplicateIdentityAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshot duplicate = snapshot with
        {
            IdempotencyRecords = new[]
            {
                snapshot.IdempotencyRecords[0],
                snapshot.IdempotencyRecords[0],
            },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(duplicate);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DuplicateWatermark_ReturnsDuplicateIdentityAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectTimeWatermark watermark = snapshot.TimeWatermarks[0];
        StatusEffectSnapshot duplicate = snapshot with
        {
            TimeWatermarks = new[] { watermark, watermark },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(duplicate);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_TombstoneWithoutRemovedInstance_ReturnsCorruptDataAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshot corrupt = snapshot with
        {
            RemovedTombstones = new[] { snapshot.Instances[0].Id },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_RemovedInstanceMissingTombstone_ReturnsCorruptDataAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectInstance removed = snapshot.Instances[0] with
        {
            State = EffectInstanceState.Removed,
            OwnedResources = Array.Empty<OwnedResourceKey>(),
            Version = 2,
        };
        StatusEffectSnapshot corrupt = snapshot with
        {
            Instances = new[] { removed },
            RemovedTombstones = Array.Empty<EffectInstanceId>(),
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_InstanceReferencesUnknownDefinition_ReturnsCorruptDataAndPreservesState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshot corrupt = snapshot with
        {
            Instances = new[]
            {
                snapshot.Instances[0] with { Definition = StatusEffectTestIds.DefinitionRef("unknown") },
            },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_CorruptInstanceFields_ReturnCorruptDataAndPreserveState()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectInstance original = snapshot.Instances[0];
        StatusEffectInstance noOwnedResources = original with
        {
            State = EffectInstanceState.Removed,
            OwnedResources = original.OwnedResources,
        };
        StatusEffectInstance escapedExpiry = original with
        {
            ExpiresAt = new TimePoint(StatusEffectTestIds.OtherDomain, original.ExpiresAt!.Value.Units),
        };
        StatusEffectInstance invalidStack = original with { StackCount = 0 };
        StatusEffectInstance wrongSchema = original with { StateSchemaVersion = 2 };

        Result<Unit> removedOwned = harness.Service.RestoreSnapshot(snapshot with { Instances = new[] { noOwnedResources } });
        Result<Unit> expiry = harness.Service.RestoreSnapshot(snapshot with { Instances = new[] { escapedExpiry } });
        Result<Unit> stack = harness.Service.RestoreSnapshot(snapshot with { Instances = new[] { invalidStack } });
        Result<Unit> schema = harness.Service.RestoreSnapshot(snapshot with { Instances = new[] { wrongSchema } });

        Assert.Equal(ErrorCode.CorruptData, removedOwned.Error.Code);
        Assert.Equal(ErrorCode.CorruptData, expiry.Error.Code);
        Assert.Equal(ErrorCode.CorruptData, stack.Error.Code);
        Assert.Equal(ErrorCode.CorruptData, schema.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DefinitionMissingFromProvider_ReturnsNotFoundAndPreservesState()
    {
        StatusEffectTestHarness original = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef("missing-provider");
        original.AddDefinition(StatusEffectTestIds.Definition(reference));
        original.AddHandler("burn");
        original.Clock.Set(10);
        ApplyOne(original, reference, StatusEffectTestIds.Unit(21), "apply-1");
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        StatusEffectTestHarness target = new();
        target.AddHandler("burn");
        StatusEffectSnapshot targetBefore = target.Service.ExportSnapshot();

        Result<Unit> result = target.Service.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(targetBefore, target.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_DefinitionMismatchWithProvider_ReturnsValidationFailedAndPreservesState()
    {
        StatusEffectTestHarness original = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef("mismatch");
        original.AddDefinition(StatusEffectTestIds.Definition(reference, maximumStacks: 1));
        original.AddHandler("burn");
        original.Clock.Set(10);
        ApplyOne(original, reference, StatusEffectTestIds.Unit(21), "apply-1");
        StatusEffectSnapshot snapshot = original.Service.ExportSnapshot();
        StatusEffectTestHarness target = new();
        target.AddDefinition(StatusEffectTestIds.Definition(reference, maximumStacks: 2));
        StatusEffectSnapshot targetBefore = target.Service.ExportSnapshot();

        Result<Unit> result = target.Service.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(targetBefore, target.Service.ExportSnapshot());
    }

    [Fact]
    public void SnapshotParticipant_CaptureAndRestore_DelegatesToServiceSnapshot()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectSnapshotParticipant participant = new(harness.Service);

        StatusEffectSnapshot captured = participant.Capture();
        StatusEffectSnapshot targetBefore = harness.Service.ExportSnapshot();
        StatusEffectSnapshot corrupted = captured with { SchemaVersion = 99 };
        Result<Unit> failed = participant.Restore(corrupted);
        Result<Unit> restored = participant.Restore(captured);

        Assert.Equal(StatusEffectSnapshotParticipant.ParticipantIdValue, participant.ParticipantId);
        StatusEffectAssert.SnapshotEqual(snapshot, captured);
        Assert.False(failed.IsSuccess);
        Assert.True(restored.IsSuccess, restored.Error.Message);
        StatusEffectAssert.SnapshotEqual(targetBefore, harness.Service.ExportSnapshot());
    }

    private static StatusEffectInstance ApplyOne(
        StatusEffectTestHarness harness,
        DefinitionRef reference,
        ObjectRef target,
        string idempotencyKey,
        byte[]? payload = null)
    {
        Result<StatusEffectInstance> result = harness.Service.Apply(
            StatusEffectTestIds.Request(
                reference,
                StatusEffectTestIds.Unit(20),
                target,
                idempotencyKey,
                payload));
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    private static (StatusEffectTestHarness Harness, StatusEffectSnapshot Snapshot, StatusEffectInstance Instance)
        CreateActiveSnapshotContext()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef("snap");
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            duration: StatusEffectTestIds.Duration(100)));
        harness.AddHandler(
            "burn",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(901, context.Instance.Target, context.Instance.Source, context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        harness.Clock.Set(10);
        StatusEffectInstance instance = ApplyOne(harness, reference, StatusEffectTestIds.Unit(21), "apply-1", new byte[] { 1 });
        harness.Service.DrainCommittedEvents();
        return (harness, harness.Service.ExportSnapshot(), instance);
    }

    private static DefinitionRef ContinuationReference() => StatusEffectTestIds.DefinitionRef("continuation");

    private static StatusEffectTestHarness CreateContinuationHarness()
    {
        StatusEffectTestHarness harness = new();
        DefinitionRef reference = ContinuationReference();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            reference,
            effectKindId: "continuation",
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 3));
        harness.AddHandler(
            "continuation",
            context =>
            {
                Assert.True(context.Resources.StageModifier(
                    StatusEffectTestIds.Modifier(
                        (ulong)(700 + context.Instance.Version),
                        context.Instance.Target,
                        context.Instance.Source,
                        context.Now)).IsSuccess);
                return StatusEffectTestIds.EchoInstall(in context);
            });
        return harness;
    }

    private static StatusEffectTestHarness CreateHarnessWithSameDefinitionsAndHandlers()
    {
        StatusEffectTestHarness harness = new();
        harness.AddDefinition(StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("round"),
            effectKindId: "round",
            duration: StatusEffectTestIds.Duration(100),
            policy: EffectStackPolicy.Stack,
            maximumStacks: 3));
        harness.AddDefinition(StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("repair"),
            effectKindId: "repair"));
        harness.AddDefinition(StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("gone"),
            effectKindId: "gone"));
        harness.AddHandler("round");
        harness.AddHandler("repair");
        harness.AddHandler("gone");
        return harness;
    }

    [Fact]
    public void RestoreSnapshot_DuplicateOwnedResourceOrWrongStateSchema_ReturnsCorruptData()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectInstance original = snapshot.Instances[0];
        OwnedResourceKey owned = Assert.Single(original.OwnedResources);
        StatusEffectInstance duplicateOwned = original with
        {
            OwnedResources = new[] { owned, owned },
        };
        StatusEffectInstance wrongStateSchema = original with
        {
            StateSchema = new SchemaId("gsr.other.schema"),
        };

        Result<Unit> duplicateResult = harness.Service.RestoreSnapshot(snapshot with { Instances = new[] { duplicateOwned } });
        Result<Unit> schemaResult = harness.Service.RestoreSnapshot(snapshot with { Instances = new[] { wrongStateSchema } });

        Assert.Equal(ErrorCode.CorruptData, duplicateResult.Error.Code);
        Assert.Equal(ErrorCode.CorruptData, schemaResult.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_IdempotencyResultMismatch_ReturnsCorruptData()
    {
        (StatusEffectTestHarness harness, StatusEffectSnapshot snapshot, _) = CreateActiveSnapshotContext();
        StatusEffectIdempotencySnapshot entry = snapshot.IdempotencyRecords[0];
        StatusEffectIdempotencySnapshot corruptEntry = entry with
        {
            Result = entry.Result with { Target = StatusEffectTestIds.Unit(99) },
        };
        StatusEffectSnapshot corrupt = snapshot with
        {
            IdempotencyRecords = new[] { corruptEntry },
        };

        Result<Unit> result = harness.Service.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        StatusEffectAssert.SnapshotEqual(snapshot, harness.Service.ExportSnapshot());
    }
}
