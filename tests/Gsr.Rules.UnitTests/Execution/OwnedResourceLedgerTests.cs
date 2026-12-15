using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class OwnedResourceLedgerTests
{
    private const string ModifierKind = "gsr.attribute.modifier";
    private const string EffectKind = "gsr.status.effect";

    private static readonly StableId OwnerA = ExecutionTestData.Stable(10);
    private static readonly StableId OwnerB = ExecutionTestData.Stable(11);
    private static readonly StableId OwnerC = ExecutionTestData.Stable(12);

    private static OwnedResourceKey Key(StableId owner, string kind, ulong resourceSeed)
        => new(owner, kind, ExecutionTestData.Stable(resourceSeed));

    private static OwnedResourceKey Timer(StableId owner, ulong seed)
        => Key(owner, RuleOwnedResourceKeys.TimerResourceKindId, seed);

    private static OwnedResourceKey Modifier(StableId owner, ulong seed)
        => Key(owner, ModifierKind, seed);

    private static RuleInstanceRecord InstanceWith(
        StableId instanceId,
        params OwnedResourceKey[] resources)
    {
        return ExecutionTestData.Instance(
            instanceId: instanceId,
            definition: ExecutionTestData.DefaultDefinitionRef(),
            ownedResources: resources);
    }

    private static void AssertFailure(
        Result<OwnedResourceRetirement> result,
        ErrorCode expectedCode)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedCode, result.Error.Code);
    }

    [Fact]
    public void Add_ValidKeysOutOfOrder_ReturnsCanonicallySortedOwnedList()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey timer = Timer(OwnerA, 2);
        OwnedResourceKey modifier = Modifier(OwnerA, 1);

        Assert.True(ledger.Add(timer).IsSuccess);
        Assert.True(ledger.Add(modifier).IsSuccess);

        Result<IReadOnlyList<OwnedResourceKey>> owned = ledger.GetOwned(OwnerA);
        Assert.True(owned.IsSuccess);
        Assert.Equal(new[] { modifier, timer }, owned.Value.ToArray());
    }

    [Fact]
    public void GetAllOwned_MultipleOwnersAndKinds_OrdersByKindThenOwnerThenResource()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey modifierB = Modifier(OwnerB, 2);
        OwnedResourceKey modifierA = Modifier(OwnerA, 3);
        OwnedResourceKey timerA = Timer(OwnerA, 1);
        Assert.True(ledger.Add(modifierB).IsSuccess);
        Assert.True(ledger.Add(modifierA).IsSuccess);
        Assert.True(ledger.Add(timerA).IsSuccess);

        IReadOnlyList<OwnedResourceKey> all = ledger.GetAllOwned();

        Assert.Equal(new[] { modifierA, modifierB, timerA }, all.ToArray());
    }

    [Fact]
    public void Add_SameKeyTwice_IsIdempotent()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey key = Timer(OwnerA, 1);

        Result<Unit> first = ledger.Add(key);
        Result<Unit> second = ledger.Add(key);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(new[] { key }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void Add_SameIdentityDifferentOwner_ReturnsOwnershipConflict()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey first = Timer(OwnerA, 1);
        OwnedResourceKey conflict = new(OwnerB, first.ResourceKindId, first.ResourceId);
        Assert.True(ledger.Add(first).IsSuccess);

        Result<Unit> result = ledger.Add(conflict);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
        Assert.Empty(ledger.GetOwned(OwnerB).Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Add_InvalidKeyParts_ReturnsValidationFailed(int invalidPart)
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey key = invalidPart switch
        {
            0 => new OwnedResourceKey(default, ModifierKind, ExecutionTestData.Stable(1)),
            1 => new OwnedResourceKey(OwnerA, " ", ExecutionTestData.Stable(1)),
            _ => new OwnedResourceKey(OwnerA, ModifierKind, default),
        };

        Result<Unit> result = ledger.Add(key);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_OwnerOverloadMismatch_ReturnsOwnershipConflict()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey key = Timer(OwnerA, 1);

        Result<Unit> result = ledger.Add(OwnerB, key);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
        Assert.Empty(ledger.GetOwned(OwnerA).Value);
    }

    [Fact]
    public void ValidateAdd_ConflictingIdentity_ReturnsOwnershipConflictWithoutMutation()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey first = Timer(OwnerA, 1);
        OwnedResourceKey conflict = new(OwnerB, first.ResourceKindId, first.ResourceId);
        Assert.True(ledger.Add(first).IsSuccess);

        Result<Unit> result = ledger.ValidateAdd(conflict);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
        Assert.Empty(ledger.GetOwned(OwnerB).Value);
    }

    [Fact]
    public void Remove_ExistingKey_RemovesAndRepeatedRemoveIsIdempotent()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey first = Modifier(OwnerA, 1);
        OwnedResourceKey second = Timer(OwnerA, 2);
        Assert.True(ledger.Add(first).IsSuccess);
        Assert.True(ledger.Add(second).IsSuccess);

        Result<Unit> removed = ledger.Remove(first);
        Result<Unit> repeated = ledger.Remove(first);

        Assert.True(removed.IsSuccess);
        Assert.True(repeated.IsSuccess);
        Assert.Equal(new[] { second }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void Remove_AbsentKey_IsIdempotent()
    {
        OwnedResourceLedger ledger = new();

        Result<Unit> result = ledger.Remove(Timer(OwnerA, 1));

        Assert.True(result.IsSuccess);
        Assert.Empty(ledger.GetOwned(OwnerA).Value);
    }

    [Fact]
    public void Remove_OwnerOverloadMismatch_ReturnsOwnershipConflict()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey key = Timer(OwnerA, 1);
        Assert.True(ledger.Add(key).IsSuccess);

        Result<Unit> result = ledger.Remove(OwnerB, key);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
        Assert.Equal(new[] { key }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void Remove_InvalidKey_ReturnsValidationFailed()
    {
        OwnedResourceLedger ledger = new();

        Result<Unit> result = ledger.Remove(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void GetOwned_UnknownOwner_ReturnsEmptyList()
    {
        OwnedResourceLedger ledger = new();

        Result<IReadOnlyList<OwnedResourceKey>> result = ledger.GetOwned(OwnerA);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public void GetOwned_EmptyOwner_ReturnsInvalidArgument()
    {
        OwnedResourceLedger ledger = new();

        Result<IReadOnlyList<OwnedResourceKey>> result = ledger.GetOwned(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RegisterOwnedResources_RecordResources_MatchesLedgerOwnedList()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey timer = Timer(OwnerA, 2);
        OwnedResourceKey modifier = Modifier(OwnerA, 1);
        RuleInstanceRecord instance = InstanceWith(OwnerA, timer, modifier);

        Result<Unit> result = ledger.RegisterOwnedResources(instance);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { modifier, timer }, ledger.GetOwned(OwnerA).Value.ToArray());
        Assert.Equal(
            ledger.GetOwned(OwnerA).Value.ToArray(),
            RuleOwnedResourceKeys.Sort(instance.OwnedResources).Value.ToArray());
    }

    [Fact]
    public void RegisterOwnedResources_ResourceOwnedByOtherInstance_ReturnsOwnershipConflict()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey key = Timer(OwnerB, 1);
        RuleInstanceRecord instance = InstanceWith(OwnerA, key);

        Result<Unit> result = ledger.RegisterOwnedResources(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.OwnershipConflict, result.Error.Code);
        Assert.Empty(ledger.GetOwned(OwnerA).Value);
    }

    [Fact]
    public void Retire_RemoveOwnedState_CleansInCanonicalOrderAndMarksRetired()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        OwnedResourceKey modifier = Modifier(OwnerA, 3);
        OwnedResourceKey effect = Key(OwnerA, EffectKind, 2);
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);
        Assert.True(ledger.Add(modifier).IsSuccess);
        Assert.True(ledger.Add(effect).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        Assert.True(result.IsSuccess);
        Assert.Equal(OwnedResourceRetirementStatus.Completed, result.Value.Status);
        Assert.Equal(new[] { modifier, effect, timer }, cleaner.Cleaned.ToArray());
        Assert.Equal(new[] { modifier, effect, timer }, result.Value.CleanedResources.ToArray());
        Assert.Empty(result.Value.RemainingResources);
        Assert.Empty(ledger.GetOwned(OwnerA).Value);
        Assert.Equal(OwnedResourceLedgerState.Retired, ledger.GetState(OwnerA).Value);
    }

    [Fact]
    public void Retire_RemoveOwnedStateRepeated_DoesNotCleanAgain()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        Assert.True(ledger.Add(Timer(OwnerA, 1)).IsSuccess);
        Assert.True(ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState).IsSuccess);

        Result<OwnedResourceRetirement> second =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        Assert.True(second.IsSuccess);
        Assert.Single(cleaner.Cleaned);
        Assert.Empty(second.Value.CleanedResources);
        Assert.Equal(OwnedResourceLedgerState.Retired, ledger.GetState(OwnerA).Value);
    }

    [Fact]
    public void Retire_RemoveOwnedStateWithoutCleaner_ReturnsFailureAndRepairRequired()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey key = Timer(OwnerA, 1);
        Assert.True(ledger.Add(key).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        AssertFailure(result, ErrorCode.ValidationFailed);
        Assert.Equal(OwnedResourceLedgerState.RepairRequired, ledger.GetState(OwnerA).Value);
        Assert.Equal(new[] { key }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void Retire_CleanerFailsOnSecondKey_RetainsRemainingAndRetryCleansOnlyRemaining()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        OwnedResourceKey modifier = Modifier(OwnerA, 3);
        OwnedResourceKey effect = Key(OwnerA, EffectKind, 2);
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(modifier).IsSuccess);
        Assert.True(ledger.Add(effect).IsSuccess);
        Assert.True(ledger.Add(timer).IsSuccess);
        cleaner.FailOnce(effect, ErrorCode.DomainRejected);

        Result<OwnedResourceRetirement> failed =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        AssertFailure(failed, ErrorCode.DomainRejected);
        Assert.Equal(OwnedResourceLedgerState.RepairRequired, ledger.GetState(OwnerA).Value);
        Assert.Equal(new[] { effect, timer }, ledger.GetOwned(OwnerA).Value.ToArray());
        Assert.Equal(new[] { modifier }, cleaner.Cleaned.ToArray());

        Result<OwnedResourceRetirement> retried =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        Assert.True(retried.IsSuccess);
        Assert.Equal(new[] { modifier, effect, timer }, cleaner.Cleaned.ToArray());
        Assert.Equal(new[] { effect, timer }, retried.Value.CleanedResources.ToArray());
        Assert.Empty(ledger.GetOwned(OwnerA).Value);
        Assert.Equal(OwnedResourceLedgerState.Retired, ledger.GetState(OwnerA).Value);
    }

    [Fact]
    public void Retire_CleanerThrows_ReturnsInternalErrorAndRepairRequired()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        OwnedResourceKey key = Timer(OwnerA, 1);
        Assert.True(ledger.Add(key).IsSuccess);
        cleaner.ThrowOnce(key);

        Result<OwnedResourceRetirement> failed =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        AssertFailure(failed, ErrorCode.InternalError);
        Assert.Equal(OwnedResourceLedgerState.RepairRequired, ledger.GetState(OwnerA).Value);
        Assert.Equal(new[] { key }, ledger.GetOwned(OwnerA).Value.ToArray());
        Assert.Empty(cleaner.Cleaned);

        Result<OwnedResourceRetirement> retried =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.RemoveOwnedState);

        Assert.True(retried.IsSuccess);
        Assert.Equal(new[] { key }, cleaner.Cleaned.ToArray());
    }

    [Fact]
    public void Retire_LetExistingEffectsExpire_KeepsOwnedAndDefersCleanup()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        OwnedResourceKey modifier = Modifier(OwnerA, 1);
        OwnedResourceKey timer = Timer(OwnerA, 2);
        Assert.True(ledger.Add(timer).IsSuccess);
        Assert.True(ledger.Add(modifier).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.LetExistingEffectsExpire);

        Assert.True(result.IsSuccess);
        Assert.Equal(OwnedResourceRetirementStatus.Deferred, result.Value.Status);
        Assert.Equal(new[] { modifier, timer }, result.Value.RemainingResources.ToArray());
        Assert.Empty(result.Value.CleanedResources);
        Assert.Empty(cleaner.Cleaned);
        Assert.Equal(new[] { modifier, timer }, ledger.GetOwned(OwnerA).Value.ToArray());
        Assert.Equal(OwnedResourceLedgerState.Deferred, ledger.GetState(OwnerA).Value);
        Assert.Contains(
            result.Value.Diagnostics,
            diagnostic => !diagnostic.IsError &&
                diagnostic.Code == OwnedResourceLedger.DeferredDiagnosticCode);
    }

    [Fact]
    public void Retire_LetExistingEffectsExpireRepeated_DoesNotCleanAndKeepsOwned()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);
        Assert.True(ledger
            .Retire(OwnerA, OwnedStateRemovalPolicy.LetExistingEffectsExpire)
            .IsSuccess);

        Result<OwnedResourceRetirement> second =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.LetExistingEffectsExpire);

        Assert.True(second.IsSuccess);
        Assert.Equal(OwnedResourceRetirementStatus.Deferred, second.Value.Status);
        Assert.Empty(cleaner.Cleaned);
        Assert.Equal(new[] { timer }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void Retire_TransferToReplacement_MovesOwnedResourcesAndUpdatesOwner()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        OwnedResourceKey modifier = Modifier(OwnerA, 2);
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);
        Assert.True(ledger.Add(modifier).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.TransferToReplacement, OwnerB);

        OwnedResourceKey movedModifier = new(OwnerB, modifier.ResourceKindId, modifier.ResourceId);
        OwnedResourceKey movedTimer = new(OwnerB, timer.ResourceKindId, timer.ResourceId);
        Assert.True(result.IsSuccess);
        Assert.Equal(OwnedResourceRetirementStatus.Transferred, result.Value.Status);
        Assert.Equal(new[] { movedModifier, movedTimer }, result.Value.TransferredResources.ToArray());
        Assert.Empty(ledger.GetOwned(OwnerA).Value);
        Assert.Equal(OwnedResourceLedgerState.Transferred, ledger.GetState(OwnerA).Value);
        Assert.Equal(new[] { movedModifier, movedTimer }, ledger.GetOwned(OwnerB).Value.ToArray());
        Assert.Equal(OwnedResourceLedgerState.Active, ledger.GetState(OwnerB).Value);
        Assert.Empty(cleaner.Cleaned);
    }

    [Fact]
    public void Retire_TransferToReplacementRepeated_IsIdempotent()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);
        Assert.True(ledger
            .Retire(OwnerA, OwnedStateRemovalPolicy.TransferToReplacement, OwnerB)
            .IsSuccess);

        Result<OwnedResourceRetirement> second =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.TransferToReplacement, OwnerB);

        Assert.True(second.IsSuccess);
        Assert.Empty(second.Value.TransferredResources);
        Assert.Single(ledger.GetOwned(OwnerB).Value);
    }

    [Fact]
    public void Retire_TransferMissingTarget_ReturnsValidationFailedAndKeepsOriginal()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.TransferToReplacement);

        AssertFailure(result, ErrorCode.ValidationFailed);
        Assert.Equal(new[] { timer }, ledger.GetOwned(OwnerA).Value.ToArray());
        Assert.Equal(OwnedResourceLedgerState.Active, ledger.GetState(OwnerA).Value);
        Assert.Empty(ledger.GetOwned(OwnerB).Value);
    }

    [Fact]
    public void Retire_TransferSameOwner_ReturnsValidationFailedAndKeepsOriginal()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.TransferToReplacement, OwnerA);

        AssertFailure(result, ErrorCode.ValidationFailed);
        Assert.Equal(new[] { timer }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void Retire_BlockRemovalWithOwnedResources_ReturnsInvalidStateAndKeepsOwned()
    {
        OwnedResourceLedger ledger = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        Assert.True(ledger.Add(timer).IsSuccess);

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.BlockRemoval);

        AssertFailure(result, ErrorCode.InvalidState);
        Assert.Equal(new[] { timer }, ledger.GetOwned(OwnerA).Value.ToArray());
        Assert.Equal(OwnedResourceLedgerState.Active, ledger.GetState(OwnerA).Value);
    }

    [Fact]
    public void Retire_BlockRemovalWithoutOwnedResources_ReturnsCompleted()
    {
        OwnedResourceLedger ledger = new();

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, OwnedStateRemovalPolicy.BlockRemoval);

        Assert.True(result.IsSuccess);
        Assert.Equal(OwnedResourceRetirementStatus.Completed, result.Value.Status);
        Assert.Empty(result.Value.RemainingResources);
        Assert.Equal(OwnedResourceLedgerState.Retired, ledger.GetState(OwnerA).Value);
    }

    [Fact]
    public void Retire_UndefinedPolicy_ReturnsValidationFailed()
    {
        OwnedResourceLedger ledger = new();

        Result<OwnedResourceRetirement> result =
            ledger.Retire(OwnerA, (OwnedStateRemovalPolicy)99);

        AssertFailure(result, ErrorCode.ValidationFailed);
    }

    [Fact]
    public void Retire_EmptyOwner_ReturnsInvalidArgument()
    {
        OwnedResourceLedger ledger = new();

        Result<OwnedResourceRetirement> result =
            ledger.Retire(default, OwnedStateRemovalPolicy.RemoveOwnedState);

        AssertFailure(result, ErrorCode.InvalidArgument);
    }

    [Fact]
    public void RetireInstance_RemoveOwnedState_UpdatesRecordOwnedResourcesViaCompareAndUpdate()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        RuleInstanceStore store = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        RuleInstanceRecord instance = InstanceWith(OwnerA, timer);
        Assert.True(store.Add(instance).IsSuccess);

        Result<OwnedResourceRetirement> result = ledger.RetireInstance(
            store,
            OwnerA,
            OwnedStateRemovalPolicy.RemoveOwnedState);

        Assert.True(result.IsSuccess);
        RuleInstanceRecord persisted = store.Get(OwnerA).Value;
        Assert.Empty(persisted.OwnedResources);
        Assert.Equal(new[] { timer }, cleaner.Cleaned.ToArray());
    }

    [Fact]
    public void RetireInstance_LetExistingEffectsExpire_LeavesRecordUnchanged()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        RuleInstanceStore store = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        RuleInstanceRecord instance = InstanceWith(OwnerA, timer);
        Assert.True(store.Add(instance).IsSuccess);

        Result<OwnedResourceRetirement> result = ledger.RetireInstance(
            store,
            OwnerA,
            OwnedStateRemovalPolicy.LetExistingEffectsExpire);

        Assert.True(result.IsSuccess);
        Assert.Equal(instance, store.Get(OwnerA).Value);
        Assert.Empty(cleaner.Cleaned);
    }

    [Fact]
    public void RetireInstance_TransferTargetMissingFromStore_ReturnsValidationFailedAndKeepsOriginal()
    {
        OwnedResourceLedger ledger = new();
        RuleInstanceStore store = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        RuleInstanceRecord instance = InstanceWith(OwnerA, timer);
        Assert.True(store.Add(instance).IsSuccess);

        Result<OwnedResourceRetirement> result = ledger.RetireInstance(
            store,
            OwnerA,
            OwnedStateRemovalPolicy.TransferToReplacement,
            OwnerB);

        AssertFailure(result, ErrorCode.ValidationFailed);
        Assert.Equal(instance, store.Get(OwnerA).Value);
        Assert.Equal(new[] { timer }, ledger.GetOwned(OwnerA).Value.ToArray());
    }

    [Fact]
    public void RetireInstance_TransferValidReplacement_RemovesResourcesFromOriginalRecord()
    {
        OwnedResourceLedger ledger = new();
        RuleInstanceStore store = new();
        OwnedResourceKey timer = Timer(OwnerA, 1);
        RuleInstanceRecord original = InstanceWith(OwnerA, timer);
        RuleInstanceRecord replacement = InstanceWith(OwnerB);
        Assert.True(store.Add(original).IsSuccess);
        Assert.True(store.Add(replacement).IsSuccess);

        Result<OwnedResourceRetirement> result = ledger.RetireInstance(
            store,
            OwnerA,
            OwnedStateRemovalPolicy.TransferToReplacement,
            OwnerB);

        OwnedResourceKey moved = new(OwnerB, timer.ResourceKindId, timer.ResourceId);
        Assert.True(result.IsSuccess);
        Assert.Empty(store.Get(OwnerA).Value.OwnedResources);
        Assert.Equal(new[] { moved }, ledger.GetOwned(OwnerB).Value.ToArray());
        Assert.Equal(new[] { moved }, result.Value.TransferredResources.ToArray());
    }

    [Fact]
    public void RetireInstance_CleanupFailure_PersistsRemainingResourcesAndRepairRequired()
    {
        RecordingOwnedResourceCleaner cleaner = new();
        OwnedResourceLedger ledger = new(cleaner);
        RuleInstanceStore store = new();
        OwnedResourceKey modifier = Modifier(OwnerA, 3);
        OwnedResourceKey effect = Key(OwnerA, EffectKind, 2);
        OwnedResourceKey timer = Timer(OwnerA, 1);
        RuleInstanceRecord instance = InstanceWith(OwnerA, modifier, effect, timer);
        Assert.True(store.Add(instance).IsSuccess);
        cleaner.FailOnce(effect, ErrorCode.DomainRejected);

        Result<OwnedResourceRetirement> result = ledger.RetireInstance(
            store,
            OwnerA,
            OwnedStateRemovalPolicy.RemoveOwnedState);

        AssertFailure(result, ErrorCode.DomainRejected);
        Assert.Equal(OwnedResourceLedgerState.RepairRequired, ledger.GetState(OwnerA).Value);
        Assert.Equal(
            new[] { effect, timer },
            store.Get(OwnerA).Value.OwnedResources.ToArray());
        Assert.Equal(new[] { effect, timer }, ledger.GetOwned(OwnerA).Value.ToArray());
    }
}
