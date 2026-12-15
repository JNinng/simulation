using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class DamageEventHealthTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(50);
    private static readonly ObjectRef Target = CombatTestSupport.Unit(51);

    [Fact]
    public void Resolve_MixedDamageWithResistance_BreakdownAndEventsAreGolden()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DelegateResistanceQuery resistance = new((_, type) =>
            Result<Fixed64>.Success(
                type == CombatTestSupport.Type("fire")
                    ? CombatTestSupport.Fraction(1, 2)
                    : Fixed64.Zero));
        DamagePipeline pipeline = new(store, resistanceQuery: resistance);
        CausalityId causality = CombatTestSupport.CausalityFor(1);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component("fire", CombatTestSupport.Fixed(20)),
                CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30)),
            ],
            causality);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read(1, causality));

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(50), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(-40), result.Breakdown!.HealthDelta);
        Assert.Equal(2, result.Breakdown!.TargetVersion);
        DamageStageResult mitigation = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.Mitigation);
        Assert.Equal(CombatTestSupport.Fixed(50), mitigation.Before);
        Assert.Equal(CombatTestSupport.Fixed(40), mitigation.After);
        Assert.Equal(
            $"AfterMitigation:{CombatTestSupport.Fixed(40).Raw}",
            mitigation.Decision);
        DamageStageResult shield = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.ShieldAbsorbReflect);
        Assert.Equal(
            $"Absorbed:0;Reflected:0;Remaining:{CombatTestSupport.Fixed(40).Raw}",
            shield.Decision);
        DamageStageResult publish = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.PublishEvents);
        Assert.Equal(CombatTestSupport.Fixed(40), publish.Before);
        Assert.Equal(CombatTestSupport.Fixed(40), publish.After);
        Assert.Equal("DamageEvents:2;DeathEvents:0", publish.Decision);
        Assert.Equal(2, result.DamageEvents.Count);
        DamageResolved fire = result.DamageEvents[0];
        Assert.Equal(CombatTestSupport.Type("fire"), fire.DamageType);
        Assert.Equal(CombatTestSupport.Fixed(10), fire.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-10), fire.HealthDelta);
        Assert.Equal(0, fire.ComponentOrdinal);
        Assert.Equal(2, fire.TargetVersion);
        Assert.Equal(causality, fire.Causality);
        Assert.Equal(Source, fire.Source);
        Assert.Equal(Target, fire.Target);
        DamageResolved physical = result.DamageEvents[1];
        Assert.Equal(CombatTestSupport.Type("physical"), physical.DamageType);
        Assert.Equal(CombatTestSupport.Fixed(30), physical.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-30), physical.HealthDelta);
        Assert.Equal(1, physical.ComponentOrdinal);
        Assert.Equal(2, physical.TargetVersion);
        Assert.Equal(causality, physical.Causality);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 60,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ZeroDamageComponent_SkipsItsEventButKeepsLaterOrdinal()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component("fire", Fixed64.Zero),
                CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30)),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Type("physical"), damageEvent.DamageType);
        Assert.Equal(1, damageEvent.ComponentOrdinal);
        Assert.Equal(CombatTestSupport.Fixed(30), damageEvent.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-30), damageEvent.HealthDelta);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_AllZeroComponents_SucceedsWithoutEventsOrStateChange()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component("fire", Fixed64.Zero),
                CombatTestSupport.Component("physical", Fixed64.Zero),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(10, result.Breakdown!.Stages.Count);
        Assert.Equal(Fixed64.Zero, result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(Fixed64.Zero, result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(Fixed64.Zero, result.Breakdown!.HealthDelta);
        Assert.Equal(1, result.Breakdown!.TargetVersion);
        Assert.Empty(result.DamageEvents);
        Assert.Empty(result.DeathEvents);
        Assert.Empty(result.Events);
        Assert.Equal(
            "DamageEvents:0;DeathEvents:0",
            result.Breakdown!.Stages.Single(stage => stage.Stage == DamageStage.PublishEvents).Decision);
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
    public void Resolve_MultipleComponentsOverkill_SkipsUnappliedLaterComponentEvent()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 10, max: 100);
        DamagePipeline pipeline = new(store);
        CausalityId causality = CombatTestSupport.CausalityFor(5);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10)),
                CombatTestSupport.Component("fire", CombatTestSupport.Fixed(20)),
            ],
            causality);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read(1, causality));

        CombatTestSupport.AssertSuccess(result);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Type("physical"), damageEvent.DamageType);
        Assert.Equal(0, damageEvent.ComponentOrdinal);
        Assert.Equal(CombatTestSupport.Fixed(10), damageEvent.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-10), damageEvent.HealthDelta);
        Assert.Equal(2, damageEvent.TargetVersion);
        DeathCommitted deathEvent = Assert.Single(result.DeathEvents);
        Assert.Equal(2, deathEvent.TargetVersion);
        Assert.Equal(CombatTestSupport.Fixed(-10), result.Breakdown!.HealthDelta);
        Assert.Equal(2, result.Events.Count);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 0,
            max: 100,
            shield: 0,
            isDead: true,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_RepeatedPacketThroughICombatService_ReturnsOriginalResultWithoutReapplying()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        ICombatService pipeline = new DamagePipeline(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);
        CombatReadContext context = CombatTestSupport.Read();

        DamageResult first = pipeline.Resolve(packet, context);
        DamageResult second = pipeline.Resolve(packet, context);

        CombatTestSupport.AssertSuccess(first);
        CombatTestSupport.AssertSuccess(second);
        CombatTestSupport.AssertResultsEqual(first, second);
        Assert.Single(second.DamageEvents);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ExplicitIdempotencyKeyReplay_ReturnsOriginalResultWithoutReapplying()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);
        CombatReadContext context = CombatTestSupport.Read();
        IdempotencyKey key = new("cmd-damage-1");

        DamageResult first = pipeline.Resolve(packet, context, key);
        DamageResult second = pipeline.Resolve(packet, context, key);

        CombatTestSupport.AssertSuccess(first);
        CombatTestSupport.AssertSuccess(second);
        CombatTestSupport.AssertResultsEqual(first, second);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ExplicitIdempotencyKeyDifferentContent_ReturnsDuplicateIdentityWithoutChanges()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        CombatReadContext context = CombatTestSupport.Read();
        IdempotencyKey key = new("cmd-damage-1");
        DamagePacket firstPacket = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);
        DamagePacket secondPacket = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(40))]);
        Assert.True(pipeline.Resolve(firstPacket, context, key).Succeeded);

        DamageResult conflict = pipeline.Resolve(secondPacket, context, key);

        CombatTestSupport.AssertFailure(conflict, ErrorCode.DuplicateIdentity, "Idempotency");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
        CombatTestSupport.AssertSuccess(pipeline.Resolve(firstPacket, context, key));
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 70,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_ExplicitIdempotencyKeyEmpty_ReturnsInvalidArgument()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read(), new IdempotencyKey(" "));

        CombatTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, "Idempotency key");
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
}
