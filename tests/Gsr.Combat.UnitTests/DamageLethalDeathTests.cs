using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class DamageLethalDeathTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(40);
    private static readonly ObjectRef Target = CombatTestSupport.Unit(41);

    [Fact]
    public void Resolve_NonLethalDamage_DoesNotCommitDeath()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Empty(result.DeathEvents);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Fixed(30), damageEvent.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-30), damageEvent.HealthDelta);
        Assert.Equal(
            "Alive",
            result.Breakdown!.Stages.Single(stage => stage.Stage == DamageStage.LethalIntercept).Decision);
        Assert.Equal(
            "Alive",
            result.Breakdown!.Stages.Single(stage => stage.Stage == DamageStage.DeathCommit).Decision);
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
    public void Resolve_LethalDamage_CommitsDeathOnceAndEmitsSingleDeathEvent()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 20, max: 100);
        DamagePipeline pipeline = new(store);
        CausalityId causality = CombatTestSupport.CausalityFor(1);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))],
            causality);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read(1, causality));

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(CombatTestSupport.Fixed(-20), result.Breakdown!.HealthDelta);
        Assert.Equal(2, result.Breakdown!.TargetVersion);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Fixed(20), damageEvent.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-20), damageEvent.HealthDelta);
        Assert.Equal(0, damageEvent.ComponentOrdinal);
        Assert.Equal(2, damageEvent.TargetVersion);
        Assert.Equal(causality, damageEvent.Causality);
        DeathCommitted deathEvent = Assert.Single(result.DeathEvents);
        Assert.Equal(Source, deathEvent.Source);
        Assert.Equal(Target, deathEvent.Target);
        Assert.Equal(causality, deathEvent.Causality);
        Assert.Equal(2, deathEvent.TargetVersion);
        Assert.Equal(2, result.Events.Count);
        Assert.IsType<DamageResolved>(result.Events[0]);
        Assert.Equal(deathEvent, result.Events[1]);
        Assert.Equal(
            "Lethal",
            result.Breakdown!.Stages.Single(stage => stage.Stage == DamageStage.LethalIntercept).Decision);
        Assert.Equal(
            "DeathCommitted",
            result.Breakdown!.Stages.Single(stage => stage.Stage == DamageStage.DeathCommit).Decision);
        Assert.Equal(
            "DamageEvents:1;DeathEvents:1",
            result.Breakdown!.Stages.Single(stage => stage.Stage == DamageStage.PublishEvents).Decision);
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
    public void Resolve_DamageToDeadTarget_ReturnsDomainRejectedAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 20, max: 100);
        DamagePipeline pipeline = new(store);
        CausalityId firstCausality = CombatTestSupport.CausalityFor(1);
        DamagePacket firstPacket = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))],
            firstCausality);
        Assert.True(
            pipeline.Resolve(firstPacket, CombatTestSupport.Read(1, firstCausality)).Succeeded);
        CausalityId secondCausality = CombatTestSupport.CausalityFor(2);
        DamagePacket secondPacket = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(5))],
            secondCausality);

        DamageResult result = pipeline.Resolve(
            secondPacket,
            CombatTestSupport.Read(2, secondCausality));

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "already dead");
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
    public void Resolve_LethalInterceptPreventsDeathOnceThenSecondLethalKills()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 20, max: 100);
        CheatDeathHook cheatDeath = new(CombatTestSupport.Fixed(5));
        DamagePipeline pipeline = new(store, [cheatDeath]);
        CausalityId firstCausality = CombatTestSupport.CausalityFor(1);
        DamagePacket firstPacket = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))],
            firstCausality);

        DamageResult firstResult = pipeline.Resolve(
            firstPacket,
            CombatTestSupport.Read(1, firstCausality));

        CombatTestSupport.AssertSuccess(firstResult);
        Assert.Empty(firstResult.DeathEvents);
        DamageResolved firstDamage = Assert.Single(firstResult.DamageEvents);
        Assert.Equal(CombatTestSupport.Fixed(15), firstDamage.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-15), firstDamage.HealthDelta);
        Assert.Equal(2, firstDamage.TargetVersion);
        Assert.Equal(CombatTestSupport.Fixed(-15), firstResult.Breakdown!.HealthDelta);
        DamageStageResult healthStage = firstResult.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.HealthResourceCommit);
        Assert.Equal(CombatTestSupport.Fixed(20), healthStage.Before);
        Assert.Equal(CombatTestSupport.Fixed(0), healthStage.After);
        DamageStageResult lethalStage = firstResult.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.LethalIntercept);
        Assert.Equal(CombatTestSupport.Fixed(0), lethalStage.Before);
        Assert.Equal(CombatTestSupport.Fixed(5), lethalStage.After);
        Assert.Equal($"DeathPrevented:{CombatTestSupport.Fixed(5).Raw}", lethalStage.Decision);
        DamageStageResult deathStage = firstResult.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.DeathCommit);
        Assert.Equal(CombatTestSupport.Fixed(5), deathStage.Before);
        Assert.Equal(CombatTestSupport.Fixed(5), deathStage.After);
        Assert.Equal("Alive", deathStage.Decision);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 5,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);

        CausalityId secondCausality = CombatTestSupport.CausalityFor(2);
        DamagePacket secondPacket = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))],
            secondCausality);

        DamageResult secondResult = pipeline.Resolve(
            secondPacket,
            CombatTestSupport.Read(2, secondCausality));

        CombatTestSupport.AssertSuccess(secondResult);
        DeathCommitted deathEvent = Assert.Single(secondResult.DeathEvents);
        Assert.Equal(3, deathEvent.TargetVersion);
        Assert.Equal(
            CombatTestSupport.Fixed(5),
            Assert.Single(secondResult.DamageEvents).AmountApplied);
        Assert.Equal(2, cheatDeath.Calls);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 0,
            max: 100,
            shield: 0,
            isDead: true,
            isDestroyed: false,
            version: 3);
    }

    [Fact]
    public void Resolve_PreventDeathWhenNotLethal_ReturnsInvalidStateAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook hook = CombatTestSupport.Hook(
            "hook.bad-prevent",
            DamageStage.LethalIntercept,
            priority: 0,
            context => context.PreventDeath(CombatTestSupport.Fixed(1)));
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.InvalidState, "PreventDeath");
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
    public void Resolve_PreventDeathAboveHealthBeforeDamage_ReturnsValidationFailedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 20, max: 100);
        IDamageStageHook hook = CombatTestSupport.Hook(
            "hook.over-prevent",
            DamageStage.LethalIntercept,
            priority: 0,
            context => context.PreventDeath(CombatTestSupport.Fixed(21)));
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "Remaining health");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 20,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_LethalInterceptHookFailure_RollsBackDeathAndHealth()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 20, max: 100);
        IDamageStageHook hook = CombatTestSupport.Hook(
            "hook.lethal-failure",
            DamageStage.LethalIntercept,
            priority: 0,
            _ => Result<Unit>.Failure(new GsrError(ErrorCode.DomainRejected, "death blocked")));
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "death blocked");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 20,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_DestroyedTarget_ReturnsDomainRejectedAndPreservesState()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        Assert.True(store.Destroy(Target).IsSuccess);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "destroyed");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: true,
            version: 2);
    }

    [Fact]
    public void Resolve_CrossWorldSourceAndTarget_ReturnsWrongWorldWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        ObjectRef foreignSource = CombatTestSupport.Unit(CombatTestSupport.OtherWorld, 1);
        DamagePacket packet = CombatTestSupport.Packet(
            foreignSource,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.WrongWorld, "different worlds");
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
    public void Resolve_CrossWorldAttackSource_ReturnsWrongWorldWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        ObjectRef foreignAttackSource = CombatTestSupport.Unit(CombatTestSupport.OtherWorld, 2);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))],
            attackSource: foreignAttackSource);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.WrongWorld, "AttackSource");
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
    public void Resolve_EmptySourceReference_ReturnsValidationFailedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            default,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "Source ObjectRef");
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
    public void Resolve_EmptyTargetReference_ReturnsValidationFailedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            default,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "Target ObjectRef");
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
    public void Resolve_MissingTargetHealth_ReturnsNotFoundWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.Store();
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.NotFound, "health resource");
        Assert.Equal(ErrorCode.NotFound, store.Get(Target).Error.Code);
    }

    [Fact]
    public void Resolve_ImmunityQueryReturnsTrue_ReturnsDomainRejectedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store, immunityQuery: new DelegateImmunityQuery(immune: true));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("fire", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "immune");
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
    public void Resolve_TargetQueryReportsMissing_ReturnsNotFoundWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store, targetQuery: new DelegateTargetQuery(exists: false, destroyed: false));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.NotFound, "does not exist");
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
    public void Resolve_TargetQueryReportsDestroyed_ReturnsDomainRejectedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store, targetQuery: new DelegateTargetQuery(exists: true, destroyed: true));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "destroyed");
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
    public void Resolve_ExpectedTargetVersionMismatch_ReturnsConcurrencyConflictAndNoChanges()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);
        CombatReadContext context = CombatTestSupport.Read() with { ExpectedTargetVersion = 2 };

        DamageResult result = pipeline.Resolve(packet, context);

        CombatTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, "ExpectedTargetVersion");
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
    public void Resolve_ExpectedTargetVersionMatch_AppliesDamageAndIncrementsVersion()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);
        CombatReadContext context = CombatTestSupport.Read() with { ExpectedTargetVersion = 1 };

        DamageResult result = pipeline.Resolve(packet, context);

        CombatTestSupport.AssertSuccess(result);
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
    public void Resolve_VersionSourceDisagrees_ReturnsConcurrencyConflictWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store, versionSource: new DelegateVersionSource(5));
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, "version source");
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
