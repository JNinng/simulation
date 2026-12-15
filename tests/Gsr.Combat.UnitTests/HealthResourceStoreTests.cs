using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class HealthResourceStoreTests
{
    private static readonly ObjectRef TargetA = CombatTestSupport.Unit(1);
    private static readonly ObjectRef TargetB = CombatTestSupport.Unit(2);
    private static readonly ObjectRef Source = CombatTestSupport.Unit(90);

    [Fact]
    public void Create_MaxHealthOnly_InitializesFullHealthAtVersionOne()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<Unit> created = store.Create(TargetA, CombatTestSupport.Fixed(100));

        Assert.True(created.IsSuccess, created.Error.Message);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Create_ExplicitValues_PreservesCurrentMaxAndShield()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<Unit> created = store.Create(
            TargetA,
            CombatTestSupport.Fixed(40),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(25));

        Assert.True(created.IsSuccess, created.Error.Message);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 40,
            max: 100,
            shield: 25,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Create_DuplicateTarget_ReturnsDuplicateIdentityAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 80, max: 100);

        Result<Unit> duplicate = store.Create(TargetA, CombatTestSupport.Fixed(200));

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 80,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Create_NonPositiveMaxHealth_ReturnsValidationFailedWithoutCreatingState()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<Unit> created = store.Create(TargetA, CombatTestSupport.Fixed(0));

        Assert.False(created.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, created.Error.Code);
        Assert.Equal(ErrorCode.NotFound, store.Get(TargetA).Error.Code);
    }

    [Fact]
    public void Create_CurrentAboveMax_ReturnsValidationFailedWithoutClamping()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<Unit> created = store.Create(
            TargetA,
            CombatTestSupport.Fixed(101),
            CombatTestSupport.Fixed(100));

        Assert.False(created.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, created.Error.Code);
        Assert.Equal(ErrorCode.NotFound, store.Get(TargetA).Error.Code);
    }

    [Fact]
    public void Create_NegativeValues_ReturnsValidationFailedWithoutCreatingState()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<Unit> result = store.Create(
            TargetA,
            CombatTestSupport.Fixed(-1),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(-2));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(ErrorCode.NotFound, store.Get(TargetA).Error.Code);
    }

    [Fact]
    public void Set_ValidValues_UpdatesStateAndIncrementsVersion()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 100, max: 100);

        Result<Unit> updated = store.Set(
            TargetA,
            CombatTestSupport.Fixed(70),
            CombatTestSupport.Fixed(120),
            CombatTestSupport.Fixed(10));

        Assert.True(updated.IsSuccess, updated.Error.Message);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 70,
            max: 120,
            shield: 10,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Set_HealingAboveMax_ReturnsValidationFailedAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);

        Result<Unit> updated = store.Set(
            TargetA,
            CombatTestSupport.Fixed(101),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(0));

        Assert.False(updated.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, updated.Error.Code);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 40,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Set_NegativeShield_ReturnsValidationFailedAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);

        Result<Unit> updated = store.Set(
            TargetA,
            CombatTestSupport.Fixed(40),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(-1));

        Assert.False(updated.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, updated.Error.Code);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 40,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Set_DestroyedTarget_ReturnsDomainRejectedAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        Assert.True(store.Destroy(TargetA).IsSuccess);

        Result<Unit> updated = store.Set(
            TargetA,
            CombatTestSupport.Fixed(50),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(0));

        Assert.False(updated.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, updated.Error.Code);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 40,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: true,
            version: 2);
    }

    [Fact]
    public void Set_DeadTarget_ReturnsDomainRejectedAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 50, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket lethal = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(100))],
            CombatTestSupport.CausalityFor(50));
        DamageResult resolved = pipeline.Resolve(
            lethal,
            CombatTestSupport.Read(1, CombatTestSupport.CausalityFor(50)));
        Assert.True(resolved.Succeeded, resolved.Reason);
        Assert.True(CombatTestSupport.StateOf(store, TargetA).IsDead);

        Result<Unit> updated = store.Set(
            TargetA,
            CombatTestSupport.Fixed(10),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(0));

        Assert.False(updated.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, updated.Error.Code);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 0,
            max: 100,
            shield: 0,
            isDead: true,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Destroy_Target_SetsFlagIncrementsVersionAndIsIdempotent()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);

        Result<Unit> first = store.Destroy(TargetA);
        Result<Unit> second = store.Destroy(TargetA);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 40,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: true,
            version: 2);
    }

    [Fact]
    public void Destroy_MissingTarget_ReturnsNotFound()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<Unit> destroyed = store.Destroy(TargetA);

        Assert.False(destroyed.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, destroyed.Error.Code);
    }

    [Fact]
    public void Get_MissingTarget_ReturnsNotFound()
    {
        HealthResourceStore store = CombatTestSupport.Store();

        Result<HealthResourceState> result = store.Get(TargetA);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ExportSnapshot_Restore_RoundTripsDeadShieldDestroyedAndVersionState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 25),
            (TargetB, 40, 100, 5));
        Assert.True(store.Destroy(TargetB).IsSuccess);
        DamagePipeline pipeline = new(store);
        DamagePacket lethal = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(200))],
            CombatTestSupport.CausalityFor(1));
        DamageResult resolved = pipeline.Resolve(lethal, CombatTestSupport.Read(1, CombatTestSupport.CausalityFor(1)));
        Assert.True(resolved.Succeeded, resolved.Reason);
        Assert.True(CombatTestSupport.StateOf(store, TargetA).IsDead);

        HealthResourceStoreSnapshot snapshot = store.ExportSnapshot();
        HealthResourceStore restoredStore = new();
        Result<Unit> restored = restoredStore.Restore(snapshot);

        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.Equal(CombatSnapshotSchemas.HealthStore, snapshot.Schema);
        Assert.Equal(CombatSnapshotSchemas.HealthStoreVersion, snapshot.SchemaVersion);
        CombatTestSupport.AssertSnapshotsEqual(snapshot, restoredStore.ExportSnapshot());
        CombatTestSupport.AssertState(
            restoredStore,
            TargetA,
            current: 0,
            max: 100,
            shield: 0,
            isDead: true,
            isDestroyed: false,
            version: 2);
        CombatTestSupport.AssertState(
            restoredStore,
            TargetB,
            current: 40,
            max: 100,
            shield: 5,
            isDead: false,
            isDestroyed: true,
            version: 2);
    }

    [Fact]
    public void Restore_ValidSnapshot_ReplacesExistingStateAtomically()
    {
        HealthResourceStore targetStore = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot snapshot = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion,
            [
                new HealthResourceState(
                    TargetB,
                    CombatTestSupport.Fixed(70),
                    CombatTestSupport.Fixed(100),
                    CombatTestSupport.Fixed(0),
                    IsDead: false,
                    IsDestroyed: false,
                    Version: 5),
            ]);

        Result<Unit> result = targetStore.Restore(snapshot);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(ErrorCode.NotFound, targetStore.Get(TargetA).Error.Code);
        CombatTestSupport.AssertState(
            targetStore,
            TargetB,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 5);
    }

    [Fact]
    public void RestoreSnapshot_ValidSnapshot_ReturnsIndependentStoreWithState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100, shield: 7);
        HealthResourceStoreSnapshot snapshot = store.ExportSnapshot();

        Result<HealthResourceStore> restored = HealthResourceStore.RestoreSnapshot(snapshot);

        Assert.True(restored.IsSuccess, restored.Error.Message);
        CombatTestSupport.AssertState(
            restored.Value,
            TargetA,
            current: 40,
            max: 100,
            shield: 7,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertSnapshotsEqual(snapshot, restored.Value.ExportSnapshot());
    }

    [Fact]
    public void RestoreSnapshot_CorruptSnapshot_ReturnsCorruptData()
    {
        HealthResourceStoreSnapshot corrupt = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion,
            [
                new HealthResourceState(
                    TargetA,
                    CombatTestSupport.Fixed(-1),
                    CombatTestSupport.Fixed(100),
                    CombatTestSupport.Fixed(0),
                    IsDead: false,
                    IsDestroyed: false,
                    Version: 1),
            ]);

        Result<HealthResourceStore> restored = HealthResourceStore.RestoreSnapshot(corrupt);

        Assert.False(restored.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, restored.Error.Code);
    }

    [Fact]
    public void Restore_NullSnapshot_ReturnsInvalidArgumentAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();

        Result<Unit> result = store.Restore(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }

    [Fact]
    public void Restore_UnknownSchema_ReturnsSchemaMismatchAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();
        HealthResourceStoreSnapshot corrupt = new(
            new SchemaId("gsr.combat.unknown"),
            CombatSnapshotSchemas.HealthStoreVersion,
            []);

        Result<Unit> result = store.Restore(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }

    [Fact]
    public void Restore_UnknownVersion_ReturnsSchemaMismatchAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();
        HealthResourceStoreSnapshot corrupt = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion + 1,
            []);

        Result<Unit> result = store.Restore(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }

    [Fact]
    public void Restore_NullEntries_ReturnsCorruptDataAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();
        HealthResourceStoreSnapshot corrupt = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion,
            null!);

        Result<Unit> result = store.Restore(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }

    [Fact]
    public void Restore_InvalidHealthEntry_ReturnsCorruptDataAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();
        HealthResourceStoreSnapshot corrupt = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion,
            [
                new HealthResourceState(
                    TargetB,
                    CombatTestSupport.Fixed(101),
                    CombatTestSupport.Fixed(100),
                    CombatTestSupport.Fixed(0),
                    IsDead: false,
                    IsDestroyed: false,
                    Version: 1),
            ]);

        Result<Unit> result = store.Restore(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }

    [Fact]
    public void Restore_DeadEntryWithNonZeroHealth_ReturnsCorruptDataAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();
        HealthResourceStoreSnapshot corrupt = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion,
            [
                new HealthResourceState(
                    TargetB,
                    CombatTestSupport.Fixed(10),
                    CombatTestSupport.Fixed(100),
                    CombatTestSupport.Fixed(0),
                    IsDead: true,
                    IsDestroyed: false,
                    Version: 2),
            ]);

        Result<Unit> result = store.Restore(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }

    [Fact]
    public void Restore_DuplicateTargetEntries_ReturnsDuplicateIdentityAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 40, max: 100);
        HealthResourceStoreSnapshot before = store.ExportSnapshot();
        HealthResourceState entry = new(
            TargetB,
            CombatTestSupport.Fixed(70),
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fixed(0),
            IsDead: false,
            IsDestroyed: false,
            Version: 1);
        HealthResourceStoreSnapshot corrupt = new(
            CombatSnapshotSchemas.HealthStore,
            CombatSnapshotSchemas.HealthStoreVersion,
            [entry, entry]);

        Result<Unit> result = store.Restore(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        CombatTestSupport.AssertSnapshotsEqual(before, store.ExportSnapshot());
    }
}
