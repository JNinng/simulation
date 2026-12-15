using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Triggers;

public sealed class TriggerIndexConcurrencyTests
{
    [Fact]
    public async Task Subscribe_ConcurrentSameStableKeyDifferentPlans_OnlyOneSucceeds()
    {
        TriggerIndex index = new();
        StableId instanceId = TriggerTestData.Stable(10);
        TriggerSubscription first = TriggerTestData.Subscription(
            TriggerTestData.EventPlan(),
            "shared");
        TriggerSubscription second = TriggerTestData.Subscription(
            TriggerTestData.EventPlan(schemaId: "gsr.combat.other"),
            "shared");
        int successCount = 0;
        int duplicateCount = 0;
        using Barrier barrier = new(3);
        Task[] tasks = new Task[2];
        tasks[0] = Task.Run(() =>
        {
            barrier.SignalAndWait();
            Result<Unit> result = index.Subscribe(instanceId, first);
            if (result.IsSuccess)
            {
                Interlocked.Increment(ref successCount);
            }
            else if (result.Error.Code == ErrorCode.DuplicateIdentity)
            {
                Interlocked.Increment(ref duplicateCount);
            }
        });
        tasks[1] = Task.Run(() =>
        {
            barrier.SignalAndWait();
            Result<Unit> result = index.Subscribe(instanceId, second);
            if (result.IsSuccess)
            {
                Interlocked.Increment(ref successCount);
            }
            else if (result.Error.Code == ErrorCode.DuplicateIdentity)
            {
                Interlocked.Increment(ref duplicateCount);
            }
        });

        barrier.SignalAndWait();
        await Task.WhenAll(tasks);

        Assert.Equal(1, successCount);
        Assert.Equal(1, duplicateCount);
        IReadOnlyList<StableId> matchingFirst =
            index.FindCandidates(TriggerTestData.EventSignal());
        IReadOnlyList<StableId> matchingSecond =
            index.FindCandidates(TriggerTestData.EventSignal(schemaId: "gsr.combat.other"));
        Assert.Equal(1, matchingFirst.Count + matchingSecond.Count);
    }

    [Fact]
    public void FindCandidates_ParallelSubscriptionsAndUnsubscriptions_RemainsDeterministicAndSorted()
    {
        TriggerIndex index = new();
        const int InstanceCount = 32;
        TriggerPlan plan = TriggerTestData.EventPlan();
        TriggerSignal signal = TriggerTestData.EventSignal();
        for (int seed = 0; seed < InstanceCount; seed++)
        {
            StableId instanceId = TriggerTestData.Stable((ulong)(seed + 100));
            Assert.True(index.Subscribe(
                instanceId,
                TriggerTestData.Subscription(plan, "initial")).IsSuccess);
        }

        List<StableId> expected = new();
        for (int seed = 0; seed < 8; seed++)
        {
            expected.Add(TriggerTestData.Stable((ulong)(seed + 500)));
        }

        expected.Sort(static (left, right) => left.CompareTo(right));
        Parallel.For(0, 8, seed =>
        {
            StableId added = TriggerTestData.Stable((ulong)(seed + 500));
            Assert.True(index.Subscribe(
                added,
                TriggerTestData.Subscription(plan, "parallel")).IsSuccess);
            IReadOnlyList<StableId> snapshot = index.FindCandidates(signal);
            Assert.Equal(snapshot.OrderBy(static id => id).ToArray(), snapshot.ToArray());
            Assert.Equal(snapshot.Count, snapshot.Distinct().Count());
        });
        Parallel.For(0, 8, seed =>
        {
            StableId removed = TriggerTestData.Stable((ulong)(seed + 100));
            Assert.True(index.Unsubscribe(removed, "initial").IsSuccess);
        });

        IReadOnlyList<StableId> finalCandidates = index.FindCandidates(signal);
        StableId[] keptInitial = Enumerable
            .Range(8, InstanceCount - 8)
            .Select(static seed => TriggerTestData.Stable((ulong)(seed + 100)))
            .ToArray();
        StableId[] expectedFinal = expected.Concat(keptInitial)
            .OrderBy(static id => id)
            .ToArray();

        Assert.Equal(expectedFinal, finalCandidates.ToArray());
        Assert.Equal(finalCandidates.ToArray(), index.FindCandidates(signal).ToArray());
    }

    [Fact]
    public void Subscribe_ConcurrentDifferentKeysAndPlans_AllRecordedAndSorted()
    {
        TriggerIndex index = new();
        const int Count = 64;
        Parallel.For(0, Count, worker =>
        {
            StableId instanceId = TriggerTestData.Stable((ulong)(worker + 1000));
            TriggerPlan plan = TriggerTestData.EventPlan(
                schemaId: "gsr.combat.damage-" + (worker % 2));
            Assert.True(index.Subscribe(
                instanceId,
                TriggerTestData.Subscription(plan, "subscription-" + worker)).IsSuccess);
        });

        IReadOnlyList<StableId> evenCandidates =
            index.FindCandidates(TriggerTestData.EventSignal(schemaId: "gsr.combat.damage-0"));
        IReadOnlyList<StableId> oddCandidates =
            index.FindCandidates(TriggerTestData.EventSignal(schemaId: "gsr.combat.damage-1"));

        Assert.Equal(Count / 2, evenCandidates.Count);
        Assert.Equal(Count / 2, oddCandidates.Count);
        Assert.Equal(
            evenCandidates.OrderBy(static id => id).ToArray(),
            evenCandidates.ToArray());
        Assert.Equal(
            oddCandidates.OrderBy(static id => id).ToArray(),
            oddCandidates.ToArray());
        Assert.Empty(evenCandidates.Intersect(oddCandidates));
    }
}
