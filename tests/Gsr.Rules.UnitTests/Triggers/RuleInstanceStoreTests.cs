using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Xunit;

namespace Gsr.Rules.UnitTests.Triggers;

public sealed class RuleInstanceStoreTests
{
    private static RuleInstanceRecord CreateActive(ulong seed = 10)
    {
        return TriggerTestData.CreateInstance(TriggerTestData.Stable(seed));
    }

    [Fact]
    public void Add_ValidInstance_StoresAndReturnsEqualRecord()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord instance = CreateActive();

        Result<Unit> result = store.Add(instance);
        Result<RuleInstanceRecord> get = store.Get(instance.InstanceId);

        Assert.True(result.IsSuccess);
        Assert.True(get.IsSuccess);
        Assert.Equal(instance, get.Value);
    }

    [Fact]
    public void Add_NullInstance_ReturnsInvalidArgument()
    {
        RuleInstanceStore store = new();

        Result<Unit> result = store.Add(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_EmptyInstanceId_ReturnsValidationFailed()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord invalid = CreateActive() with { InstanceId = default };

        Result<Unit> result = store.Add(invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_UndefinedState_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord invalid = CreateActive() with
        {
            State = (RuleInstanceState)99,
        };

        Result<Unit> result = store.Add(invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void Add_OwnedResourceDifferentOwner_ReturnsValidationFailed()
    {
        RuleInstanceStore store = new();
        OwnedResourceKey resource = new(
            TriggerTestData.Stable(99),
            "gsr.time.timer",
            TriggerTestData.Stable(20));
        RuleInstanceRecord invalid = CreateActive() with
        {
            OwnedResources = new[] { resource },
        };

        Result<Unit> result = store.Add(invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Add_DuplicateInstanceId_ReturnsDuplicateIdentity()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord instance = CreateActive();
        Assert.True(store.Add(instance).IsSuccess);

        Result<Unit> result = store.Add(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Get_EmptyInstanceId_ReturnsInvalidArgument()
    {
        RuleInstanceStore store = new();

        Result<RuleInstanceRecord> result = store.Get(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Get_MissingInstance_ReturnsNotFound()
    {
        RuleInstanceStore store = new();

        Result<RuleInstanceRecord> result = store.Get(TriggerTestData.Stable(42));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Update_SameStateMutableFields_ReplacesRecord()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        RuleInstanceRecord updated = original with
        {
            LastEvaluatedTick = 99,
            ActivationCount = 3,
            StatePayload = new byte[] { 9, 8 },
        };

        Result<Unit> result = store.Update(original, updated);
        RuleInstanceRecord stored = store.Get(original.InstanceId).Value;

        Assert.True(result.IsSuccess);
        Assert.Equal(updated, stored);
        Assert.Equal(6, original.LastEvaluatedTick);
    }

    [Fact]
    public void Update_ActiveToSuspendedAllowedTransition_ReplacesState()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        RuleInstanceRecord suspended = original with { State = RuleInstanceState.Suspended };

        Result<Unit> result = store.Update(original, suspended);

        Assert.True(result.IsSuccess);
        Assert.Equal(RuleInstanceState.Suspended, store.Get(original.InstanceId).Value.State);
    }

    [Fact]
    public void Update_IllegalTransition_ReturnsInvalidStateAndKeepsRecord()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        RuleInstanceRecord illegal = original with { State = RuleInstanceState.Removed };

        Result<Unit> result = store.Update(original, illegal);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(original, store.Get(original.InstanceId).Value);
    }

    [Fact]
    public void Update_RemovedSameState_ReturnsInvalidState()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord removed = TriggerTestData.CreateInstance(
            TriggerTestData.Stable(10),
            RuleInstanceState.Removed);
        Assert.True(store.Add(removed).IsSuccess);

        Result<Unit> result = store.Update(removed, removed with { LastEvaluatedTick = 77 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(removed, store.Get(removed.InstanceId).Value);
    }

    [Fact]
    public void Update_InstanceIdChanged_ReturnsValidationFailed()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        RuleInstanceRecord changed = original with { InstanceId = TriggerTestData.Stable(11) };

        Result<Unit> result = store.Update(original, changed);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(original, store.Get(original.InstanceId).Value);
    }

    [Fact]
    public void Update_StaleExpectedToken_ReturnsConcurrencyConflict()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        RuleInstanceRecord firstUpdate = original with { LastEvaluatedTick = 10 };
        Assert.True(store.Update(original, firstUpdate).IsSuccess);

        Result<Unit> result = store.Update(original, original with { LastEvaluatedTick = 11 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(firstUpdate, store.Get(original.InstanceId).Value);
    }

    [Fact]
    public void Update_MissingInstance_ReturnsNotFound()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord missing = CreateActive();

        Result<Unit> result = store.Update(missing, missing with { LastEvaluatedTick = 1 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Update_InvalidUpdatedRecord_ReturnsValidationFailedAndKeepsRecord()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        RuleInstanceRecord invalid = original with
        {
            StateSchema = new SchemaId(" "),
        };

        Result<Unit> result = store.Update(original, invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(original, store.Get(original.InstanceId).Value);
    }

    [Fact]
    public void Update_OwnedResourceDifferentOwner_ReturnsValidationFailedAndKeepsRecord()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        OwnedResourceKey resource = new(
            TriggerTestData.Stable(77),
            "gsr.time.timer",
            TriggerTestData.Stable(20));
        RuleInstanceRecord invalid = original with
        {
            OwnedResources = new[] { resource },
        };

        Result<Unit> result = store.Update(original, invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(original, store.Get(original.InstanceId).Value);
    }

    [Fact]
    public void Remove_ExistingInstance_RemovesAndAllowsIdempotentRepeat()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord instance = CreateActive();
        Assert.True(store.Add(instance).IsSuccess);

        Result<Unit> first = store.Remove(instance.InstanceId);
        Result<Unit> second = store.Remove(instance.InstanceId);
        Result<RuleInstanceRecord> get = store.Get(instance.InstanceId);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.False(get.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, get.Error.Code);
    }

    [Fact]
    public void Remove_MissingInstance_IsIdempotent()
    {
        RuleInstanceStore store = new();

        Result<Unit> result = store.Remove(TriggerTestData.Stable(88));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Remove_EmptyInstanceId_ReturnsInvalidArgument()
    {
        RuleInstanceStore store = new();

        Result<Unit> result = store.Remove(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Add_AfterRemove_ReturnsDuplicateIdentity()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord instance = CreateActive();
        Assert.True(store.Add(instance).IsSuccess);
        Assert.True(store.Remove(instance.InstanceId).IsSuccess);

        Result<Unit> result = store.Add(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void GetAll_RecordsAddedOutOfOrder_ReturnsAscendingStableIdOrder()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord first = CreateActive(10);
        RuleInstanceRecord second = CreateActive(2);
        RuleInstanceRecord third = CreateActive(7);
        Assert.True(store.Add(first).IsSuccess);
        Assert.True(store.Add(second).IsSuccess);
        Assert.True(store.Add(third).IsSuccess);

        IReadOnlyList<RuleInstanceRecord> records = store.GetAll();

        Assert.Equal(
            new[] { second.InstanceId, third.InstanceId, first.InstanceId },
            records.Select(static record => record.InstanceId).ToArray());
    }

    [Fact]
    public void Get_ReturnedListAndRecord_AreIsolatedFromCallerMutation()
    {
        RuleInstanceStore store = new();
        byte[] payload = new byte[] { 1, 2, 3 };
        RuleInstanceRecord original = CreateActive() with { StatePayload = payload };
        Assert.True(store.Add(original).IsSuccess);

        payload[0] = 99;
        RuleInstanceRecord stored = store.Get(original.InstanceId).Value;
        RuleInstanceRecord modified = stored with { LastEvaluatedTick = 123 };

        Assert.Equal(new byte[] { 1, 2, 3 }, stored.StatePayload.ToArray());
        Assert.Equal(6, stored.LastEvaluatedTick);
        Assert.Equal(123, modified.LastEvaluatedTick);
        Assert.Equal(stored, store.Get(original.InstanceId).Value);
    }

    [Fact]
    public void Update_PayloadSourceMutatedAfterUpdate_StoredPayloadRemainsOriginal()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        byte[] payload = new byte[] { 5, 6, 7 };
        RuleInstanceRecord updated = original with { StatePayload = payload };
        Assert.True(store.Update(original, updated).IsSuccess);

        payload[0] = 42;

        Assert.Equal(new byte[] { 5, 6, 7 }, store.Get(original.InstanceId).Value.StatePayload.ToArray());
    }

    [Fact]
    public async Task Update_ConcurrentUpdatesWithSameExpectedToken_OnlyOneSucceeds()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord original = CreateActive();
        Assert.True(store.Add(original).IsSuccess);
        int successCount = 0;
        int conflictCount = 0;
        using Barrier barrier = new(3);
        Task[] tasks = new Task[2];
        for (int worker = 0; worker < tasks.Length; worker++)
        {
            int workerIndex = worker;
            tasks[worker] = Task.Run(() =>
            {
                RuleInstanceRecord updated = original with { LastEvaluatedTick = 100 + workerIndex };
                barrier.SignalAndWait();
                Result<Unit> result = store.Update(original, updated);
                if (result.IsSuccess)
                {
                    Interlocked.Increment(ref successCount);
                }
                else if (result.Error.Code == ErrorCode.ConcurrencyConflict)
                {
                    Interlocked.Increment(ref conflictCount);
                }
            });
        }

        barrier.SignalAndWait();
        await Task.WhenAll(tasks);

        Assert.Equal(1, successCount);
        Assert.Equal(1, conflictCount);
        Assert.True(
            store.Get(original.InstanceId).Value.LastEvaluatedTick is 100 or 101);
    }

    [Fact]
    public async Task Add_ConcurrentSameInstanceId_OnlyOneSucceeds()
    {
        RuleInstanceStore store = new();
        RuleInstanceRecord instance = CreateActive();
        int successCount = 0;
        int duplicateCount = 0;
        using Barrier barrier = new(5);
        Task[] tasks = new Task[4];
        for (int worker = 0; worker < tasks.Length; worker++)
        {
            tasks[worker] = Task.Run(() =>
            {
                barrier.SignalAndWait();
                Result<Unit> result = store.Add(instance);
                if (result.IsSuccess)
                {
                    Interlocked.Increment(ref successCount);
                }
                else if (result.Error.Code == ErrorCode.DuplicateIdentity)
                {
                    Interlocked.Increment(ref duplicateCount);
                }
            });
        }

        barrier.SignalAndWait();
        await Task.WhenAll(tasks);

        Assert.Equal(1, successCount);
        Assert.Equal(3, duplicateCount);
    }
}
