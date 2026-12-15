using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class DamageMitigationShieldTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(20);
    private static readonly ObjectRef Target = CombatTestSupport.Unit(21);

    [Fact]
    public void Resolve_ResistanceAndPenetration_AppliesGoldenFormula()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DelegateResistanceQuery resistance = new(CombatTestSupport.Fraction(1, 4));
        DamagePipeline pipeline = new(store, resistanceQuery: resistance);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component(
                    "physical",
                    CombatTestSupport.Fixed(100),
                    CombatTestSupport.Fraction(1, 8)),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Fixed64 expectedAfterMitigation = FixedMath.Multiply(
            CombatTestSupport.Fixed(100),
            CombatTestSupport.Fraction(7, 8),
            FixedRoundingMode.ToEven);
        Fixed64 expectedHealth = FixedMath.Subtract(CombatTestSupport.Fixed(100), expectedAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(100), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(expectedAfterMitigation, result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(FixedMath.Subtract(Fixed64.Zero, expectedAfterMitigation), result.Breakdown!.HealthDelta);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(expectedAfterMitigation, damageEvent.AmountApplied);
        Assert.Equal(FixedMath.Subtract(Fixed64.Zero, expectedAfterMitigation), damageEvent.HealthDelta);
        HealthResourceState state = CombatTestSupport.StateOf(store, Target);
        Assert.Equal(expectedHealth, state.Current);
        Assert.Equal(CombatTestSupport.Fixed(100), state.Max);
        Assert.Equal(Fixed64.Zero, state.Shield);
        Assert.False(state.IsDead);
        Assert.False(state.IsDestroyed);
        Assert.Equal(2, state.Version);
    }

    [Fact]
    public void Resolve_PenetrationExceedsResistance_ClampsEffectiveResistanceToZero()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(
            store,
            resistanceQuery: new DelegateResistanceQuery(CombatTestSupport.Fraction(1, 8)));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component(
                    "physical",
                    CombatTestSupport.Fixed(80),
                    CombatTestSupport.Fraction(1, 2)),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(80), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(-80), result.Breakdown!.HealthDelta);
        Assert.Equal(
            CombatTestSupport.Fixed(80),
            Assert.Single(result.DamageEvents).AmountApplied);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 20,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ResistanceOneWithZeroPenetration_ReducesDamageToZeroAndEmitsNoEvents()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store, resistanceQuery: new DelegateResistanceQuery(Fixed64.One));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.HealthDelta);
        Assert.Empty(result.DamageEvents);
        Assert.Empty(result.Events);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_NegativeResistance_ReturnsDomainRejectedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(
            store,
            resistanceQuery: new DelegateResistanceQuery(CombatTestSupport.Fixed(-1)));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "Resistance");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_ResistanceAboveOne_ReturnsDomainRejectedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(
            store,
            resistanceQuery: new DelegateResistanceQuery(CombatTestSupport.Fraction(3, 2)));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "Resistance");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_RawTotalOverflow_ReturnsDomainRejectedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        Fixed64 huge = Fixed64.FromRaw(long.MaxValue);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component("physical", huge),
                CombatTestSupport.Component("fire", huge),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "overflowed");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_FullShieldAbsorption_EmitsNoEventsAndChangesOnlyShield()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100, shield: 50);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.HealthDelta);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.ShieldAbsorbed);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.ReflectedAmount);
        Assert.Equal(2, result.Breakdown!.TargetVersion);
        Assert.Empty(result.DamageEvents);
        Assert.Empty(result.DeathEvents);
        Assert.Empty(result.Events);
        DamageStageResult shieldStage = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.ShieldAbsorbReflect);
        Assert.Equal(CombatTestSupport.Fixed(50), shieldStage.Before);
        Assert.Equal(CombatTestSupport.Fixed(0), shieldStage.After);
        Assert.Equal(
            $"Absorbed:{CombatTestSupport.Fixed(50).Raw};Reflected:0;Remaining:0",
            shieldStage.Decision);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_PartialShieldAbsorption_AppliesRemainderToHealthAndEmitsEvent()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100, shield: 40);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(100))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(100), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(100), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdown!.ShieldAbsorbed);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.ReflectedAmount);
        Assert.Equal(CombatTestSupport.Fixed(-60), result.Breakdown!.HealthDelta);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Fixed(60), damageEvent.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-60), damageEvent.HealthDelta);
        Assert.Equal(2, damageEvent.TargetVersion);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 40,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ShieldReflection_ComputesFractionOfAbsorbedDamage()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100, shield: 50);
        DelegateReflectionQuery reflection = new(CombatTestSupport.Fraction(1, 2));
        DamagePipeline pipeline = new(store, reflectionQuery: reflection);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(100))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.ShieldAbsorbed);
        Assert.Equal(CombatTestSupport.Fixed(25), result.Breakdown!.ReflectedAmount);
        Assert.Equal(CombatTestSupport.Fixed(-50), result.Breakdown!.HealthDelta);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Fixed(50), damageEvent.AmountApplied);
        DamageStageResult shieldStage = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.ShieldAbsorbReflect);
        Assert.Equal(
            $"Absorbed:{CombatTestSupport.Fixed(50).Raw};" +
            $"Reflected:{CombatTestSupport.Fixed(25).Raw};" +
            $"Remaining:{CombatTestSupport.Fixed(50).Raw}",
            shieldStage.Decision);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 50,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ReflectionFractionOutOfRange_ReturnsDomainRejectedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100, shield: 50);
        DamagePipeline pipeline = new(
            store,
            reflectionQuery: new DelegateReflectionQuery(CombatTestSupport.Fraction(3, 2)));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(100))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "Reflection");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 50,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_ShieldHookOverridesReflectionFraction_UsesOverride()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100, shield: 40);
        IDamageStageHook hook = CombatTestSupport.SuccessHook(
            "hook.reflect",
            DamageStage.ShieldAbsorbReflect,
            priority: 0,
            context =>
            {
                Result<Unit> overridden = context.OverrideReflectionFraction(
                    CombatTestSupport.Fraction(1, 4));
                Assert.True(overridden.IsSuccess, overridden.Error.Message);
            });
        DamagePipeline pipeline = new(
            store,
            [hook],
            reflectionQuery: new DelegateReflectionQuery(Fixed64.Zero));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(40))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdown!.ShieldAbsorbed);
        Assert.Equal(CombatTestSupport.Fixed(10), result.Breakdown!.ReflectedAmount);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.HealthDelta);
        Assert.Empty(result.DamageEvents);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_MitigationHookOverridesResistance_UsesOverrideInsteadOfQuery()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook hook = CombatTestSupport.SuccessHook(
            "hook.resistance",
            DamageStage.Mitigation,
            priority: 0,
            context =>
            {
                Result<Unit> overridden = context.OverrideResistance(
                    CombatTestSupport.Fraction(1, 2));
                Assert.True(overridden.IsSuccess, overridden.Error.Message);
            });
        DamagePipeline pipeline = new(
            store,
            [hook],
            resistanceQuery: new DelegateResistanceQuery(Fixed64.Zero));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(100))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(-50), result.Breakdown!.HealthDelta);
        Assert.Equal(
            CombatTestSupport.Fixed(50),
            Assert.Single(result.DamageEvents).AmountApplied);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 50,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }
}
