using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class DamageStageTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(10);
    private static readonly ObjectRef Target = CombatTestSupport.Unit(11);
    private static readonly ObjectRef OtherTarget = CombatTestSupport.Unit(12);

    [Fact]
    public void Resolve_SingleComponent_RecordsTenFixedStagesInOrdinalOrderOnce()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        long raw30 = CombatTestSupport.Fixed(30).Raw;
        long raw70 = CombatTestSupport.Fixed(70).Raw;
        long raw100 = CombatTestSupport.Fixed(100).Raw;
        DamageStageResult[] expectedStages =
        [
            new(DamageStage.TargetValidation, CombatTestSupport.Fixed(30), CombatTestSupport.Fixed(30), "Validated"),
            new(DamageStage.HitResolution, CombatTestSupport.Fixed(30), CombatTestSupport.Fixed(30), "Hit"),
            new(DamageStage.PreDamage, CombatTestSupport.Fixed(30), CombatTestSupport.Fixed(30), "Components:1"),
            new(DamageStage.RedirectAndShare, CombatTestSupport.Fixed(30), CombatTestSupport.Fixed(30), "Shares:0"),
            new(
                DamageStage.Mitigation,
                CombatTestSupport.Fixed(30),
                CombatTestSupport.Fixed(30),
                $"AfterMitigation:{raw30}"),
            new(
                DamageStage.ShieldAbsorbReflect,
                CombatTestSupport.Fixed(30),
                CombatTestSupport.Fixed(30),
                $"Absorbed:0;Reflected:0;Remaining:{raw30}"),
            new(
                DamageStage.HealthResourceCommit,
                CombatTestSupport.Fixed(100),
                CombatTestSupport.Fixed(70),
                $"Health:{raw100}->{raw70}"),
            new(DamageStage.LethalIntercept, CombatTestSupport.Fixed(70), CombatTestSupport.Fixed(70), "Alive"),
            new(DamageStage.DeathCommit, CombatTestSupport.Fixed(70), CombatTestSupport.Fixed(70), "Alive"),
            new(
                DamageStage.PublishEvents,
                CombatTestSupport.Fixed(30),
                CombatTestSupport.Fixed(30),
                "DamageEvents:1;DeathEvents:0"),
        ];

        Assert.Equal(10, result.Breakdown!.Stages.Count);
        Assert.Equal(expectedStages, result.Breakdown!.Stages.ToArray());
        Assert.Equal(10, result.Breakdown!.Stages.Select(stage => stage.Stage).Distinct().Count());
    }

    [Fact]
    public void Resolve_HooksInSameStage_RunByPriorityDescendingThenHookIdOrdinal()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        List<string> order = new();
        IDamageStageHook[] hooks =
        [
            CombatTestSupport.SuccessHook("b", DamageStage.PreDamage, 10, _ => order.Add("b")),
            CombatTestSupport.SuccessHook("a", DamageStage.PreDamage, 10, _ => order.Add("a")),
            CombatTestSupport.SuccessHook("c", DamageStage.PreDamage, 20, _ => order.Add("c")),
            CombatTestSupport.SuccessHook("z", DamageStage.PreDamage, -5, _ => order.Add("z")),
        ];
        DamagePipeline pipeline = new(store, hooks);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(["c", "a", "b", "z"], order.ToArray());
    }

    [Fact]
    public void DamagePipeline_DuplicateHookId_ThrowsArgumentException()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook[] hooks =
        [
            CombatTestSupport.SuccessHook("dup", DamageStage.PreDamage, 0),
            CombatTestSupport.SuccessHook("dup", DamageStage.Mitigation, 0),
        ];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => new DamagePipeline(store, hooks));

        Assert.Contains("Duplicate", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DamagePipeline_HooksExceedStageBudget_ThrowsArgumentException()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook[] hooks =
        [
            CombatTestSupport.SuccessHook("a", DamageStage.PreDamage, 0),
            CombatTestSupport.SuccessHook("b", DamageStage.PreDamage, 0),
        ];
        DamagePipelineOptions options = new(MaxHooksPerStage: 1);

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new DamagePipeline(store, hooks, options: options));

        Assert.Contains("MaxHooksPerStage", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_PreDamageHookReplacesComponent_AppliesModifiedAmount()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook hook = CombatTestSupport.SuccessHook(
            "hook.replace",
            DamageStage.PreDamage,
            priority: 0,
            context =>
            {
                Result<Unit> replaced = context.Components.Replace(
                    CombatTestSupport.Type("physical"),
                    CombatTestSupport.Fixed(15));
                Assert.True(replaced.IsSuccess, replaced.Error.Message);
            });
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 85,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
        Assert.Equal(CombatTestSupport.Fixed(15), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(15), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(-15), result.Breakdown!.HealthDelta);
        DamageResolved damageEvent = Assert.Single(result.DamageEvents);
        Assert.Equal(CombatTestSupport.Fixed(15), damageEvent.AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-15), damageEvent.HealthDelta);
        DamageStageResult preDamage = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.PreDamage);
        Assert.Equal(CombatTestSupport.Fixed(30), preDamage.Before);
        Assert.Equal(CombatTestSupport.Fixed(15), preDamage.After);
        Assert.Equal("Components:1", preDamage.Decision);
    }

    [Fact]
    public void Resolve_HitResolutionHookCancels_ZeroesDamageAndKeepsStateUnchanged()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook hook = CombatTestSupport.Hook(
            "hook.miss",
            DamageStage.HitResolution,
            priority: 0,
            context => context.Cancel("miss"));
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(10, result.Breakdown!.Stages.Count);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdown!.HealthDelta);
        Assert.Empty(result.DamageEvents);
        Assert.Empty(result.DeathEvents);
        Assert.Empty(result.Events);
        DamageStageResult hit = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.HitResolution);
        Assert.Equal(CombatTestSupport.Fixed(30), hit.Before);
        Assert.Equal(CombatTestSupport.Fixed(0), hit.After);
        Assert.Equal("Cancelled:miss", hit.Decision);
        DamageStageResult preDamage = result.Breakdown!.Stages.Single(
            stage => stage.Stage == DamageStage.PreDamage);
        Assert.Equal("Cancelled:miss", preDamage.Decision);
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
    public void Resolve_HookReturnsFailure_RollsBackHealthAndEvents()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook[] hooks =
        [
            CombatTestSupport.SuccessHook(
                "hook.predamage",
                DamageStage.PreDamage,
                priority: 10,
                context =>
                {
                    Result<Unit> replaced = context.Components.Replace(
                        CombatTestSupport.Type("physical"),
                        CombatTestSupport.Fixed(5));
                    Assert.True(replaced.IsSuccess, replaced.Error.Message);
                }),
            CombatTestSupport.Hook(
                "hook.block",
                DamageStage.Mitigation,
                priority: 0,
                _ => Result<Unit>.Failure(new GsrError(ErrorCode.DomainRejected, "blocked by hook"))),
        ];
        DamagePipeline pipeline = new(store, hooks);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "hook.block");
        Assert.Contains("Mitigation", result.Reason!, StringComparison.Ordinal);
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
    public void Resolve_HookThrowsException_RollsBackAndReturnsInternalError()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook[] hooks =
        [
            CombatTestSupport.SuccessHook(
                "hook.predamage",
                DamageStage.PreDamage,
                priority: 10,
                context => Assert.True(
                    context.Components.Replace(
                        CombatTestSupport.Type("physical"),
                        CombatTestSupport.Fixed(10)).IsSuccess)),
            CombatTestSupport.Hook(
                "hook.throw",
                DamageStage.DeathCommit,
                priority: 0,
                _ => throw new InvalidOperationException("boom")),
        ];
        DamagePipeline pipeline = new(store, hooks);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.InternalError, "hook.throw");
        Assert.Contains("boom", result.Reason!, StringComparison.Ordinal);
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
    public void Resolve_HookMutatesComponentsOutsidePreDamage_ReturnsPermissionDeniedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook hook = CombatTestSupport.SuccessHook(
            "hook.illegal-components",
            DamageStage.HitResolution,
            priority: 0,
            context =>
            {
                Result<Unit> replaced = context.Components.Replace(
                    CombatTestSupport.Type("physical"),
                    CombatTestSupport.Fixed(1));
                Assert.True(replaced.IsSuccess, replaced.Error.Message);
            });
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.PermissionDenied, "PreDamage");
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
    public void Resolve_HookCallsUnauthorizedStageMethodAndIgnoresResult_ReturnsPermissionDenied()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (Target, 100, 100, 0),
            (OtherTarget, 100, 100, 0));
        IDamageStageHook hook = CombatTestSupport.SuccessHook(
            "hook.illegal-share",
            DamageStage.Mitigation,
            priority: 0,
            context => _ = context.AddRedirectShare(
                OtherTarget,
                CombatTestSupport.Fraction(1, 2)));
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.PermissionDenied, "RedirectAndShare");
        CombatTestSupport.AssertState(
            store,
            Target,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            OtherTarget,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_HookReturnsCoreInvariantViolation_PropagatesCodeAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        IDamageStageHook hook = CombatTestSupport.Hook(
            "hook.invariant",
            DamageStage.PublishEvents,
            priority: 0,
            _ => Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "invariant broken")));
        DamagePipeline pipeline = new(store, [hook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(30))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.CoreInvariantViolation, "invariant broken");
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
    public void Resolve_ComponentCountExceedsBudget_ReturnsBudgetExceededAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipelineOptions options = new(MaxComponentsPerPacket: 1);
        DamagePipeline pipeline = new(store, options: options);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10)),
                CombatTestSupport.Component("fire", CombatTestSupport.Fixed(10)),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.BudgetExceeded, "MaxComponentsPerPacket");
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
    public void Resolve_PreDamageHookAddsComponentBeyondBudget_ReturnsBudgetExceededAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipelineOptions options = new(MaxComponentsPerPacket: 1);
        IDamageStageHook hook = CombatTestSupport.SuccessHook(
            "hook.add",
            DamageStage.PreDamage,
            priority: 0,
            context =>
            {
                Result<Unit> added = context.Components.Add(
                    CombatTestSupport.Component("fire", CombatTestSupport.Fixed(5)));
                Assert.True(added.IsSuccess, added.Error.Message);
            });
        DamagePipeline pipeline = new(store, [hook], options: options);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.BudgetExceeded, "MaxComponentsPerPacket");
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
    public void Resolve_NegativeRawAmount_ReturnsValidationFailedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(-1))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "non-negative");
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
    public void Resolve_NegativePenetration_ReturnsValidationFailedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [
                CombatTestSupport.Component(
                    "physical",
                    CombatTestSupport.Fixed(10),
                    CombatTestSupport.Fixed(-1)),
            ]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "penetration");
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
    public void Resolve_EmptyComponents_ReturnsValidationFailedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(Source, Target, []);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "at least one component");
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
    public void Resolve_NullPacket_ReturnsInvalidArgument()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);

        DamageResult result = pipeline.Resolve(null!, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, "null");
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
    public void Resolve_ContextCausalityMismatch_ReturnsValidationFailedWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipeline pipeline = new(store);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))],
            CombatTestSupport.CausalityFor(1));

        DamageResult result = pipeline.Resolve(
            packet,
            CombatTestSupport.Read(1, CombatTestSupport.CausalityFor(2)));

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "CausalityId");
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
