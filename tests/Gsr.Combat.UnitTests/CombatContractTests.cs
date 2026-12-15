using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Xunit;

namespace Gsr.Combat.UnitTests;

public sealed class CombatContractTests
{
    private static readonly ObjectRef Source = CombatTestSupport.Unit(70);
    private static readonly ObjectRef Target = CombatTestSupport.Unit(71);

    [Fact]
    public void DamageTypeId_CompareTo_UsesOrdinalOrder()
    {
        DamageTypeId upper = new("Z");
        DamageTypeId lower = new("a");

        Assert.True(upper.CompareTo(lower) < 0);
        Assert.True(new DamageTypeId("fire").CompareTo(new DamageTypeId("physical")) < 0);
        Assert.Equal(0, new DamageTypeId("fire").CompareTo(new DamageTypeId("fire")));
    }

    [Fact]
    public void DamageTypeId_Validation_AcceptsCanonicalAndRejectsInvalidValues()
    {
        Assert.True(new DamageTypeId("fire").IsValid);
        Assert.True(new DamageTypeId("damage.physical-1_a").IsValid);
        Assert.False(new DamageTypeId("").IsValid);
        Assert.False(new DamageTypeId(" ").IsValid);
        Assert.False(new DamageTypeId("fire damage").IsValid);
        Assert.False(new DamageTypeId(" fire").IsValid);
        Assert.False(new DamageTypeId(new string('a', 129)).IsValid);

        Result<DamageTypeId> created = DamageTypeId.Create("fire");
        Result<DamageTypeId> invalid = DamageTypeId.Create("fire damage");

        Assert.True(created.IsSuccess);
        Assert.Equal(new DamageTypeId("fire"), created.Value);
        Assert.False(invalid.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, invalid.Error.Code);
    }

    [Fact]
    public void CombatEventSchemas_ExposeStableSchemaAndTypeIdentities()
    {
        Assert.Equal(new SchemaId("gsr.combat.damage-resolved"), CombatEventSchemas.DamageResolved);
        Assert.Equal(1, CombatEventSchemas.DamageResolvedVersion);
        Assert.Equal(new SchemaId("gsr.combat.death-committed"), CombatEventSchemas.DeathCommitted);
        Assert.Equal(1, CombatEventSchemas.DeathCommittedVersion);
        DamageResolved damage = new(
            Source,
            Target,
            CombatTestSupport.Type("fire"),
            CombatTestSupport.Fixed(10),
            CombatTestSupport.Fixed(-10),
            0,
            2,
            CombatTestSupport.DefaultCausality);
        DeathCommitted death = new(Source, Target, CombatTestSupport.DefaultCausality, 2);
        Assert.Equal(new EventTypeId("gsr.combat.damage-resolved"), damage.TypeId);
        Assert.Equal(new EventTypeId("gsr.combat.death-committed"), death.TypeId);
    }

    [Fact]
    public void DamageComponentsBuffer_Constructor_DefensivelyCopiesAndPreservesOrder()
    {
        DamageComponent first = CombatTestSupport.Component("fire", CombatTestSupport.Fixed(10));
        DamageComponent second = CombatTestSupport.Component("physical", CombatTestSupport.Fixed(20));
        DamageComponent[] source = [first, second];
        DamageComponentsBuffer buffer = new(source);

        source[0] = CombatTestSupport.Component("ice", CombatTestSupport.Fixed(99));

        Assert.Equal(new[] { first, second }, buffer.Items.ToArray());
        Assert.True(buffer.Items is IList<DamageComponent>);
        IList<DamageComponent> mutableView = (IList<DamageComponent>)buffer.Items;
        Assert.True(mutableView.IsReadOnly);
        Assert.Throws<NotSupportedException>(
            () => mutableView.Add(CombatTestSupport.Component("ice", CombatTestSupport.Fixed(1))));
    }

    [Fact]
    public void DamageComponentsBuffer_Add_ValidatesInputAndAppendsInStableOrder()
    {
        DamageComponentsBuffer buffer = new();
        DamageComponent fire = CombatTestSupport.Component("fire", CombatTestSupport.Fixed(10));
        DamageComponent physical = CombatTestSupport.Component("physical", CombatTestSupport.Fixed(20));

        Assert.True(buffer.Add(fire).IsSuccess);
        Assert.True(buffer.Add(physical).IsSuccess);

        Result<Unit> negativeRaw = buffer.Add(
            CombatTestSupport.Component("ice", CombatTestSupport.Fixed(-1)));
        Result<Unit> negativePenetration = buffer.Add(
            CombatTestSupport.Component("ice", CombatTestSupport.Fixed(1), CombatTestSupport.Fixed(-1)));
        Result<Unit> invalidType = buffer.Add(
            new DamageComponent(new DamageTypeId("bad type"), CombatTestSupport.Fixed(1), Fixed64.Zero));
        Result<Unit> nullComponent = buffer.Add(null!);

        Assert.Equal(new[] { fire, physical }, buffer.Items.ToArray());
        Assert.Equal(ErrorCode.ValidationFailed, negativeRaw.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, negativePenetration.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, invalidType.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nullComponent.Error.Code);
    }

    [Fact]
    public void DamageComponentsBuffer_Replace_UpdatesFirstMatchAndValidatesInput()
    {
        DamageComponent firstPhysical = CombatTestSupport.Component(
            "physical",
            CombatTestSupport.Fixed(10),
            CombatTestSupport.Fixed(1));
        DamageComponent fire = CombatTestSupport.Component("fire", CombatTestSupport.Fixed(5));
        DamageComponent secondPhysical = CombatTestSupport.Component(
            "physical",
            CombatTestSupport.Fixed(20),
            CombatTestSupport.Fixed(2));
        DamageComponentsBuffer buffer = new([firstPhysical, fire, secondPhysical]);

        Result<Unit> replaced = buffer.Replace(
            CombatTestSupport.Type("physical"),
            CombatTestSupport.Fixed(7));
        Result<Unit> missing = buffer.Replace(
            CombatTestSupport.Type("ice"),
            CombatTestSupport.Fixed(1));
        Result<Unit> negative = buffer.Replace(
            CombatTestSupport.Type("fire"),
            CombatTestSupport.Fixed(-1));

        Assert.True(replaced.IsSuccess, replaced.Error.Message);
        Assert.Equal(
            new[]
            {
                firstPhysical with { RawAmount = CombatTestSupport.Fixed(7) },
                fire,
                secondPhysical,
            },
            buffer.Items.ToArray());
        Assert.False(missing.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, missing.Error.Code);
        Assert.False(negative.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, negative.Error.Code);
    }

    [Fact]
    public void DamageStage_EnumValues_AreFixed()
    {
        (DamageStage Stage, byte Value)[] expected =
        [
            (DamageStage.TargetValidation, 0),
            (DamageStage.HitResolution, 10),
            (DamageStage.PreDamage, 20),
            (DamageStage.RedirectAndShare, 30),
            (DamageStage.Mitigation, 40),
            (DamageStage.ShieldAbsorbReflect, 50),
            (DamageStage.HealthResourceCommit, 60),
            (DamageStage.LethalIntercept, 70),
            (DamageStage.DeathCommit, 80),
            (DamageStage.PublishEvents, 90),
        ];

        Assert.Equal(expected.Length, Enum.GetValues<DamageStage>().Length);
        foreach ((DamageStage stage, byte value) in expected)
        {
            Assert.Equal(value, (byte)stage);
        }
    }

    [Fact]
    public void DamagePipelineOptions_Validate_RejectsOutOfRangeBudgets()
    {
        Assert.True(DamagePipelineOptions.Default.Validate().IsSuccess);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            new DamagePipelineOptions(MaxTransferDepth: -1).Validate().Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            new DamagePipelineOptions(MaxComponentsPerPacket: 0).Validate().Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            new DamagePipelineOptions(MaxTransfersPerResolution: -1).Validate().Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            new DamagePipelineOptions(MaxHooksPerStage: 0).Validate().Error.Code);
    }

    [Fact]
    public void DamagePipeline_InvalidOptions_ThrowsArgumentException()
    {
        HealthResourceStore store = CombatTestSupport.StoreWith(Target, current: 100, max: 100);
        DamagePipelineOptions options = new(MaxTransferDepth: -1);

        Assert.Throws<ArgumentException>(() => new DamagePipeline(store, options: options));
    }

    [Fact]
    public void DamageResult_PositionalConstructor_InitializesEmptyExtensions()
    {
        DamageResult result = new(false, null, ErrorCode.DomainRejected, "rejected");

        Assert.False(result.Succeeded);
        Assert.Null(result.Breakdown);
        Assert.Equal(ErrorCode.DomainRejected, result.ErrorCode);
        Assert.Equal("rejected", result.Reason);
        Assert.Empty(result.Breakdowns);
        Assert.Empty(result.DamageEvents);
        Assert.Empty(result.DeathEvents);
        Assert.Empty(result.Events);
    }

    [Fact]
    public void DamageResolutionContext_WrongStageMutation_ReturnsPermissionDeniedAndMarksIllegal()
    {
        DamageComponentsBuffer buffer = new(
            [CombatTestSupport.Component("physical", CombatTestSupport.Fixed(10))]);
        DamagePacket packet = CombatTestSupport.Packet(
            Source,
            Target,
            buffer.Items);
        DamageResolutionContext context = new(
            packet,
            buffer,
            (int)DamageStage.Mitigation,
            MaxTransferDepth: 4);

        Result<Unit> cancelled = context.Cancel("not allowed here");

        Assert.Equal(DamageStage.Mitigation, context.Stage);
        Assert.False(cancelled.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, cancelled.Error.Code);
        Assert.True(context.HasIllegalMutation);
        Assert.Equal(ErrorCode.PermissionDenied, context.IllegalMutationError!.Value.Code);
    }
}
