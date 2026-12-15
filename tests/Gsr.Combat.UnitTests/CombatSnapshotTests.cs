using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class CombatSnapshotTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(60);
    private static readonly ObjectRef TargetA = CombatTestSupport.Unit(61);
    private static readonly ObjectRef TargetB = CombatTestSupport.Unit(62);
    private static readonly ObjectRef TargetC = CombatTestSupport.Unit(63);

    [Fact]
    public void ExportSnapshot_MultipleTargets_OrdersByCanonicalObjectRef()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetC, 30, 100, 0),
            (TargetA, 10, 100, 0),
            (TargetB, 20, 100, 0));

        HealthResourceStoreSnapshot snapshot = store.ExportSnapshot();

        Assert.Equal(
            new[] { TargetA, TargetB, TargetC },
            snapshot.Entries.Select(entry => entry.Target).ToArray());
    }

    [Fact]
    public void Resolve_AfterHealthSnapshotRestore_MatchesContinuousContinuation()
    {
        HealthResourceStore originalStore = CombatTestSupport.StoreWith(
            TargetA,
            current: 100,
            max: 100,
            shield: 30);
        DelegateResistanceQuery resistance = new(CombatTestSupport.Fraction(1, 4));
        DelegateReflectionQuery reflection = new(CombatTestSupport.Fraction(1, 2));
        DamagePipeline originalPipeline = new(
            originalStore,
            resistanceQuery: resistance,
            reflectionQuery: reflection);
        CausalityId firstCausality = CombatTestSupport.CausalityFor(1);
        DamagePacket firstPacket = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(80))],
            firstCausality);
        DamageResult firstResult = originalPipeline.Resolve(
            firstPacket,
            CombatTestSupport.Read(1, firstCausality));
        Assert.True(firstResult.Succeeded, firstResult.Reason);
        CombatTestSupport.AssertState(
            originalStore,
            TargetA,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);

        HealthResourceStoreSnapshot snapshot = originalStore.ExportSnapshot();
        HealthResourceStore restoredStore = new();
        Result<Unit> restored = restoredStore.Restore(snapshot);
        Assert.True(restored.IsSuccess, restored.Error.Message);
        CombatTestSupport.AssertSnapshotsEqual(snapshot, restoredStore.ExportSnapshot());
        DamagePipeline restoredPipeline = new(
            restoredStore,
            resistanceQuery: resistance,
            reflectionQuery: reflection);
        CausalityId secondCausality = CombatTestSupport.CausalityFor(2);
        DamagePacket secondPacket = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(60))],
            secondCausality);

        DamageResult originalNext = originalPipeline.Resolve(
            secondPacket,
            CombatTestSupport.Read(2, secondCausality));
        DamageResult restoredNext = restoredPipeline.Resolve(
            secondPacket,
            CombatTestSupport.Read(2, secondCausality));

        CombatTestSupport.AssertSuccess(originalNext);
        CombatTestSupport.AssertSuccess(restoredNext);
        CombatTestSupport.AssertResultsEqual(originalNext, restoredNext);
        Assert.Equal(CombatTestSupport.Fixed(-45), originalNext.Breakdown!.HealthDelta);
        Assert.Equal(3, Assert.Single(originalNext.DamageEvents).TargetVersion);
        CombatTestSupport.AssertState(
            originalStore,
            TargetA,
            current: 25,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 3);
        CombatTestSupport.AssertState(
            restoredStore,
            TargetA,
            current: 25,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 3);
        CombatTestSupport.AssertSnapshotsEqual(
            originalStore.ExportSnapshot(),
            restoredStore.ExportSnapshot());
    }

    [Fact]
    public void Resolve_AfterDeadSnapshotRestore_RejectsNewDamageEquivalently()
    {
        HealthResourceStore originalStore = CombatTestSupport.StoreWith(TargetA, current: 20, max: 100);
        DamagePipeline originalPipeline = new(originalStore);
        CausalityId killCausality = CombatTestSupport.CausalityFor(10);
        DamagePacket killPacket = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))],
            killCausality);
        Assert.True(
            originalPipeline.Resolve(killPacket, CombatTestSupport.Read(1, killCausality)).Succeeded);
        HealthResourceStoreSnapshot snapshot = originalStore.ExportSnapshot();
        HealthResourceStore restoredStore = new();
        Assert.True(restoredStore.Restore(snapshot).IsSuccess);
        DamagePipeline restoredPipeline = new(restoredStore);
        CausalityId nextCausality = CombatTestSupport.CausalityFor(11);
        DamagePacket nextPacket = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))],
            nextCausality);

        DamageResult originalNext = originalPipeline.Resolve(
            nextPacket,
            CombatTestSupport.Read(2, nextCausality));
        DamageResult restoredNext = restoredPipeline.Resolve(
            nextPacket,
            CombatTestSupport.Read(2, nextCausality));

        CombatTestSupport.AssertFailure(originalNext, ErrorCode.DomainRejected, "already dead");
        CombatTestSupport.AssertFailure(restoredNext, ErrorCode.DomainRejected, "already dead");
        Assert.Equal(originalNext.ErrorCode, restoredNext.ErrorCode);
        Assert.Equal(originalNext.Reason, restoredNext.Reason);
        CombatTestSupport.AssertSnapshotsEqual(
            originalStore.ExportSnapshot(),
            restoredStore.ExportSnapshot());
        CombatTestSupport.AssertState(
            restoredStore,
            TargetA,
            current: 0,
            max: 100,
            shield: 0,
            isDead: true,
            isDestroyed: false,
            version: 2);
    }
}
