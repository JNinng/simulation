using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class DamageRedirectTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(30);
    private static readonly ObjectRef TargetA = CombatTestSupport.Unit(31);
    private static readonly ObjectRef TargetB = CombatTestSupport.Unit(32);
    private static readonly ObjectRef TargetC = CombatTestSupport.Unit(33);

    [Fact]
    public void Resolve_ShareHalfToSecondTarget_ConservesTotalAndEmitsPerTargetEvents()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.share",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Result<Unit> added = context.AddRedirectShare(
                        TargetB,
                        CombatTestSupport.Fraction(1, 2));
                    Assert.True(added.IsSuccess, added.Error.Message);
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        CausalityId causality = CombatTestSupport.CausalityFor(1);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(80))],
            causality);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read(1, causality));

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(2, result.Breakdowns.Count);
        Assert.All(result.Breakdowns, breakdown => Assert.Equal(10, breakdown.Stages.Count));
        Assert.Equal(TargetA, result.Breakdowns[0].Target);
        Assert.Equal(TargetB, result.Breakdowns[1].Target);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdowns[0].TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdowns[0].TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(-40), result.Breakdowns[0].HealthDelta);
        Assert.Equal(2, result.Breakdowns[0].TargetVersion);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdowns[1].TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(40), result.Breakdowns[1].TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(-40), result.Breakdowns[1].HealthDelta);
        Assert.Equal(2, result.Breakdowns[1].TargetVersion);
        Assert.Equal(2, result.DamageEvents.Count);
        Assert.Equal(TargetA, result.DamageEvents[0].Target);
        Assert.Equal(CombatTestSupport.Fixed(40), result.DamageEvents[0].AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-40), result.DamageEvents[0].HealthDelta);
        Assert.Equal(0, result.DamageEvents[0].ComponentOrdinal);
        Assert.Equal(causality, result.DamageEvents[0].Causality);
        Assert.Equal(TargetB, result.DamageEvents[1].Target);
        Assert.Equal(CombatTestSupport.Fixed(40), result.DamageEvents[1].AmountApplied);
        Assert.Equal(CombatTestSupport.Fixed(-40), result.DamageEvents[1].HealthDelta);
        Assert.Equal(0, result.DamageEvents[1].ComponentOrdinal);
        Assert.Equal(causality, result.DamageEvents[1].Causality);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 60,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 60,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_FullRedirectAcrossShares_LeavesParentUnchangedAndConservesTotal()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0),
            (TargetC, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.split",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                    Assert.True(
                        context.AddRedirectShare(TargetC, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Assert.Equal(3, result.Breakdowns.Count);
        Assert.Equal(
            new[] { TargetA, TargetB, TargetC },
            result.Breakdowns.Select(item => item.Target).ToArray());
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdowns[0].TotalBeforeMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdowns[0].TotalAfterMitigation);
        Assert.Equal(CombatTestSupport.Fixed(0), result.Breakdowns[0].HealthDelta);
        Assert.Equal(1, result.Breakdowns[0].TargetVersion);
        Assert.Equal(CombatTestSupport.Fixed(-5), result.Breakdowns[1].HealthDelta);
        Assert.Equal(CombatTestSupport.Fixed(-5), result.Breakdowns[2].HealthDelta);
        Assert.Equal(2, result.DamageEvents.Count);
        Assert.Equal(TargetB, result.DamageEvents[0].Target);
        Assert.Equal(CombatTestSupport.Fixed(5), result.DamageEvents[0].AmountApplied);
        Assert.Equal(TargetC, result.DamageEvents[1].Target);
        Assert.Equal(CombatTestSupport.Fixed(5), result.DamageEvents[1].AmountApplied);
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 95,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
        CombatTestSupport.AssertState(
            store,
            TargetC,
            current: 95,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 2);
    }

    [Fact]
    public void Resolve_NonBinaryShareFraction_AllocatesDeterministicallyWithoutAmplification()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.share-one-third",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Result<Unit> added = context.AddRedirectShare(
                        TargetB,
                        CombatTestSupport.Fraction(1, 3));
                    Assert.True(added.IsSuccess, added.Error.Message);
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertSuccess(result);
        Fixed64 expectedChild = FixedMath.Multiply(
            CombatTestSupport.Fixed(10),
            CombatTestSupport.Fraction(1, 3),
            FixedRoundingMode.Floor);
        Fixed64 expectedParent = FixedMath.Subtract(CombatTestSupport.Fixed(10), expectedChild);
        Assert.Equal(expectedChild, result.Breakdowns[1].TotalBeforeMitigation);
        Assert.Equal(expectedParent, result.Breakdowns[0].TotalBeforeMitigation);
        Assert.Equal(
            CombatTestSupport.Fixed(10),
            FixedMath.Add(result.Breakdowns[0].TotalBeforeMitigation, result.Breakdowns[1].TotalBeforeMitigation));
        HealthResourceState first = CombatTestSupport.StateOf(store, TargetA);
        HealthResourceState second = CombatTestSupport.StateOf(store, TargetB);
        Assert.Equal(expectedParent, FixedMath.Subtract(CombatTestSupport.Fixed(100), first.Current));
        Assert.Equal(expectedChild, FixedMath.Subtract(CombatTestSupport.Fixed(100), second.Current));
        Assert.Equal(
            CombatTestSupport.Fixed(10),
            FixedMath.Add(
                FixedMath.Subtract(CombatTestSupport.Fixed(100), first.Current),
                FixedMath.Subtract(CombatTestSupport.Fixed(100), second.Current)));
    }

    [Fact]
    public void Resolve_RedirectAtMaxDepth_ReturnsBudgetExceededAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0),
            (TargetC, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.depth",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
                else if (context.Packet.Target == TargetB)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetC, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
            });
        DamagePipelineOptions options = new(MaxTransferDepth: 1);
        DamagePipeline pipeline = new(store, [shareHook], options: options);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.BudgetExceeded, "transfer depth");
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetC,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_PacketTransferDepthAboveMax_ReturnsBudgetExceededWithoutSideEffects()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 100, max: 100);
        DamagePipelineOptions options = new(MaxTransferDepth: 2);
        DamagePipeline pipeline = new(store, options: options);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))],
            transferDepth: 3);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.BudgetExceeded, "TransferDepth");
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
    public void Resolve_RedirectCycleBackToRoot_ReturnsDomainRejectedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.cycle",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
                else if (context.Packet.Target == TargetB)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetA, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "cycle");
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_ShareFractionsSumAboveOne_ReturnsValidationFailedAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0),
            (TargetC, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.overflow-share",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    _ = context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(3, 4));
                    _ = context.AddRedirectShare(TargetC, CombatTestSupport.Fraction(1, 2));
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, "must not exceed one");
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetC,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_TransfersExceedResolutionBudget_ReturnsBudgetExceededAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0),
            (TargetC, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.many-shares",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                    Assert.True(
                        context.AddRedirectShare(TargetC, CombatTestSupport.Fraction(1, 4)).IsSuccess);
                }
            });
        DamagePipelineOptions options = new(MaxTransfersPerResolution: 1);
        DamagePipeline pipeline = new(store, [shareHook], options: options);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.BudgetExceeded, "transfers");
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetC,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_RedirectTargetMissingHealth_ReturnsNotFoundAndRollsBackParent()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 100, max: 100);
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.missing",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.NotFound, "health resource");
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        Assert.Equal(ErrorCode.NotFound, store.Get(TargetB).Error.Code);
    }

    [Fact]
    public void Resolve_ChildTargetFailure_RollsBackParentAndPreviouslyResolvedSibling()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(
            (TargetA, 100, 100, 0),
            (TargetB, 100, 100, 0),
            (TargetC, 100, 100, 0));
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.atomic",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    Assert.True(
                        context.AddRedirectShare(TargetB, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                    Assert.True(
                        context.AddRedirectShare(TargetC, CombatTestSupport.Fraction(1, 2)).IsSuccess);
                }
            });
        IDamageStageHook rejectHook = CombatTestSupport.Hook(
            "hook.reject-c",
            DamageStage.PreDamage,
            priority: 0,
            context => context.Packet.Target == TargetC
                ? Result<Unit>.Failure(new GsrError(ErrorCode.DomainRejected, "child c rejected"))
                : Result<Unit>.Success(Unit.Value));
        DamagePipeline pipeline = new(store, [shareHook, rejectHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.DomainRejected, "child c rejected");
        CombatTestSupport.AssertState(
            store,
            TargetA,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetB,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
        CombatTestSupport.AssertState(
            store,
            TargetC,
            current: 100,
            max: 100,
            shield: 0,
            isDead: false,
            isDestroyed: false,
            version: 1);
    }

    [Fact]
    public void Resolve_RedirectToCrossWorldTarget_ReturnsWrongWorldAndRollsBack()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(TargetA, current: 100, max: 100);
        ObjectRef otherWorldTarget = CombatTestSupport.Unit(CombatTestSupport.OtherWorld, 50);
        IDamageStageHook shareHook = CombatTestSupport.SuccessHook(
            "hook.wrong-world",
            DamageStage.RedirectAndShare,
            priority: 0,
            context =>
            {
                if (context.Packet.Target == TargetA)
                {
                    _ = context.AddRedirectShare(
                        otherWorldTarget,
                        CombatTestSupport.Fraction(1, 2));
                }
            });
        DamagePipeline pipeline = new(store, [shareHook]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            TargetA,
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(50))]);

        DamageResult result = pipeline.Resolve(packet, CombatTestSupport.Read());

        CombatTestSupport.AssertFailure(result, ErrorCode.WrongWorld, "different world");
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
}
