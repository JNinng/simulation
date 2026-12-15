using System.Buffers.Binary;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

public sealed class ProjectileContractAndDefinitionTests
{
    [Fact]
    public void ProjectileSpawnCommand_ApiDomain003Fields_AreAssignedExactly()
    {
        CommandId id = new(ProjectileTestData.Stable(1));
        SchemaId schema = ProjectileSchemas.SpawnCommandSchema;
        DefinitionRef definition = ProjectileTestData.DefRef();
        ObjectRef owner = ProjectileTestData.Owner(2);
        ObjectRef target = ProjectileTestData.Target(3);
        SpatialAnchor position = ProjectileTestData.Anchor(4, 5, 6);
        SpatialCoordinate velocity = new(7, 8, 9);
        CausalityId causality = new(ProjectileTestData.Stable(10));

        ProjectileSpawnCommand command = new(
            id,
            schema,
            1,
            definition,
            owner,
            target,
            position,
            velocity,
            causality);

        Assert.Equal(id, command.Id);
        Assert.Equal(schema, command.Schema);
        Assert.Equal(1, command.SchemaVersion);
        Assert.Equal(definition, command.Definition);
        Assert.Equal(owner, command.Owner);
        Assert.Equal(target, command.Target);
        Assert.Equal(position, command.Position);
        Assert.Equal(velocity, command.Velocity);
        Assert.Equal(causality, command.Causality);
        Assert.IsAssignableFrom<ICommand>(command);
    }

    [Fact]
    public void ProjectileState_ApiDomain003Fields_AreAssignedExactly()
    {
        StableId projectileId = ProjectileTestData.Stable(11);
        DefinitionRef definition = ProjectileTestData.DefRef();
        ObjectRef owner = ProjectileTestData.Owner(12);
        ObjectRef target = ProjectileTestData.Target(13);
        SpatialAnchor position = ProjectileTestData.Anchor(14, 15, 16);
        SpatialCoordinate velocity = new(17, 18, 19);
        TimeDomainId domain = new("test.domain");
        RngStateDto rng = new("xoshiro256**", 1, "sha256-splitmix64", 1, 1, 2, 3, 4, 5);
        byte[] payload = { 1, 2, 3 };

        ProjectileState state = new(
            projectileId,
            definition,
            owner,
            target,
            position,
            velocity,
            domain,
            20,
            21,
            22,
            rng,
            1,
            payload);

        Assert.Equal(projectileId, state.ProjectileId);
        Assert.Equal(definition, state.Definition);
        Assert.Equal(owner, state.Owner);
        Assert.Equal(target, state.Target);
        Assert.Equal(position, state.Position);
        Assert.Equal(velocity, state.Velocity);
        Assert.Equal(domain, state.TimeDomain);
        Assert.Equal(20, state.LaunchTick);
        Assert.Equal(21, state.AgeUnits);
        Assert.Equal(22, state.RemainingLifetimeUnits);
        Assert.Equal(rng, state.RngState);
        Assert.Equal(1, state.StateSchemaVersion);
        Assert.Equal(payload, state.StatePayload.ToArray());
    }

    [Fact]
    public void ProjectileState_NullRngState_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new ProjectileState(
            ProjectileTestData.Stable(1),
            ProjectileTestData.DefRef(),
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            new TimeDomainId("test.domain"),
            0,
            0,
            10,
            null!,
            1,
            ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void ProjectileState_StatePayloadMutatedAfterConstruction_RemainsDefensivelyCopied()
    {
        byte[] bytes = { 1, 2, 3 };
        ProjectileState state = CreateState(bytes);
        bytes[0] = 99;
        ProjectileState replaced = state with { StatePayload = new byte[] { 7, 8 } };

        Assert.Equal(new byte[] { 1, 2, 3 }, state.StatePayload.ToArray());
        Assert.Equal(new byte[] { 7, 8 }, replaced.StatePayload.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3 }, state.StatePayload.ToArray());
    }

    [Fact]
    public void ProjectileState_EqualPayloadContents_AreEqualAndShareHashCode()
    {
        ProjectileState left = CreateState(new byte[] { 1, 2, 3 });
        ProjectileState right = CreateState(new byte[] { 1, 2, 3 });
        ProjectileState different = CreateState(new byte[] { 1, 2, 4 });

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.NotEqual(left, different);
    }

    [Fact]
    public void IProjectileService_ApiDomain003Methods_HaveExactSignatures()
    {
        IProjectileService service = new ProjectileTestHarness().Registry;
        Func<ProjectileSpawnCommand, Result<StableId>> spawn = service.Spawn;
        Func<StableId, string, Result<Unit>> retire = service.Retire;
        Func<StableId, Result<ProjectileState>> get = service.Get;

        Assert.NotNull(spawn);
        Assert.NotNull(retire);
        Assert.NotNull(get);
    }

    [Fact]
    public void ProjectileHitIntent_DamagePayload_IsDefensivelyCopiedAndContentEqual()
    {
        byte[] payload = { 4, 5, 6 };
        ProjectileHitIntent left = CreateIntent(payload);
        ProjectileHitIntent right = CreateIntent(new byte[] { 4, 5, 6 });
        payload[0] = 0;

        Assert.Equal(new byte[] { 4, 5, 6 }, left.DamagePayload.ToArray());
        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.NotEqual(left, left with { DamagePayload = new byte[] { 9 } });
    }

    [Fact]
    public void ProjectileStatePayloadCodec_RoundTrip_ReturnsExactFields()
    {
        ProjectileStatePayload payload = new(
            ProjectileTestData.Stable(0x1234),
            ProjectileLifecycleState.Retired,
            Version: 3,
            HitCount: 2,
            LaunchTick: 4,
            AgeUnits: 5,
            RemainingLifetimeUnits: 6);

        ReadOnlyMemory<byte> encoded = ProjectileStatePayloadCodec.Encode(payload);
        Result<ProjectileStatePayload> decoded = ProjectileStatePayloadCodec.Decode(
            encoded,
            ProjectileSchemas.StateSchemaVersion);

        Assert.Equal(ProjectileStatePayloadCodec.EncodedLength, encoded.Length);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void ProjectileStatePayloadCodec_SimplePayload_ProducesGoldenLittleEndianLayout()
    {
        ProjectileStatePayload payload = new(
            new StableId(1, 2),
            ProjectileLifecycleState.Active,
            Version: 4,
            HitCount: 3,
            LaunchTick: 5,
            AgeUnits: 6,
            RemainingLifetimeUnits: 7);

        byte[] bytes = ProjectileStatePayloadCodec.Encode(payload).ToArray();

        Assert.Equal(56, bytes.Length);
        Assert.Equal(1UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(0, 8)));
        Assert.Equal(2UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8, 8)));
        Assert.Equal((byte)ProjectileLifecycleState.Active, bytes[16]);
        Assert.Equal(0, bytes[17]);
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(20, 4)));
        Assert.Equal(4L, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(24, 8)));
        Assert.Equal(5L, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(32, 8)));
        Assert.Equal(6L, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(40, 8)));
        Assert.Equal(7L, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(48, 8)));
    }

    [Fact]
    public void ProjectileStatePayloadCodec_UnsupportedSchemaVersion_ReturnsSchemaMismatch()
    {
        ReadOnlyMemory<byte> encoded = ProjectileStatePayloadCodec.Encode(new ProjectileStatePayload(
            ProjectileTestData.Stable(1),
            ProjectileLifecycleState.Active,
            1,
            0,
            0,
            0,
            10));
        Result<ProjectileStatePayload> decoded = ProjectileStatePayloadCodec.Decode(encoded, 2);
        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, decoded.Error.Code);
    }

    [Fact]
    public void ProjectileStatePayloadCodec_TruncatedPayload_ReturnsCorruptData()
    {
        Result<ProjectileStatePayload> decoded = ProjectileStatePayloadCodec.Decode(new byte[55], 1);
        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, decoded.Error.Code);
    }

    [Fact]
    public void ProjectileStatePayloadCodec_NonZeroReservedBytes_ReturnsCorruptData()
    {
        byte[] encoded = ProjectileStatePayloadCodec.Encode(new ProjectileStatePayload(
            ProjectileTestData.Stable(1),
            ProjectileLifecycleState.Active,
            1,
            0,
            0,
            0,
            10)).ToArray();
        encoded[17] = 1;
        Result<ProjectileStatePayload> decoded = ProjectileStatePayloadCodec.Decode(encoded, 1);
        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, decoded.Error.Code);
    }

    [Fact]
    public void ProjectileStatePayloadCodec_UndefinedLifecycle_ReturnsCorruptData()
    {
        byte[] encoded = ProjectileStatePayloadCodec.Encode(new ProjectileStatePayload(
            ProjectileTestData.Stable(1),
            ProjectileLifecycleState.Active,
            1,
            0,
            0,
            0,
            10)).ToArray();
        encoded[16] = 99;
        Result<ProjectileStatePayload> decoded = ProjectileStatePayloadCodec.Decode(encoded, 1);
        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, decoded.Error.Code);
    }

    [Fact]
    public void MotionModelRegistry_DefaultConstruction_RegistersBuiltInModelsSortedByKind()
    {
        MotionModelRegistry registry = new();
        IReadOnlyList<IMotionModel> models = registry.Enumerate();

        Assert.Equal(3, models.Count);
        Assert.True(registry.Get(ProjectileMotionModelKinds.Linear).IsSuccess);
        Assert.True(registry.Get(ProjectileMotionModelKinds.Parabolic).IsSuccess);
        Assert.True(registry.Get(ProjectileMotionModelKinds.Homing).IsSuccess);
        for (int index = 1; index < models.Count; index++)
        {
            Assert.True(models[index - 1].Kind.CompareTo(models[index].Kind) < 0);
        }
    }

    [Fact]
    public void MotionModelRegistry_RegisterCustom_GetAndEnumerateContainsIt()
    {
        MotionModelRegistry registry = new(registerBuiltIns: false);
        CustomMotionModel model = new();
        Assert.True(registry.Register(model).IsSuccess);

        Result<IMotionModel> fetched = registry.Get(model.Kind);

        Assert.True(fetched.IsSuccess);
        Assert.Same(model, fetched.Value);
        Assert.Single(registry.Enumerate());
    }

    [Fact]
    public void MotionModelRegistry_RegisterDuplicateKind_ReturnsDuplicateIdentity()
    {
        MotionModelRegistry registry = new(registerBuiltIns: false);
        Assert.True(registry.Register(new CustomMotionModel()).IsSuccess);
        Result<Unit> duplicate = registry.Register(new CustomMotionModel());
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void MotionModelRegistry_RegisterNull_ReturnsInvalidArgument()
    {
        MotionModelRegistry registry = new(registerBuiltIns: false);
        Result<Unit> result = registry.Register(null);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void MotionModelRegistry_GetMissingKind_ReturnsNotFound()
    {
        MotionModelRegistry registry = new(registerBuiltIns: false);
        Result<IMotionModel> result = registry.Get(new MotionModelKindId("test.motion.missing"));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void MotionModelRegistry_GetInvalidKind_ReturnsInvalidArgument()
    {
        MotionModelRegistry registry = new(registerBuiltIns: false);
        Result<IMotionModel> result = registry.Get(new MotionModelKindId("bad kind"));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterAndGet_ReturnsDefensivelyCopiedDefinition()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition definition = ProjectileTestData.Definition();
        Assert.True(registry.Register(definition).IsSuccess);

        Result<ProjectileDefinition> get = registry.Get(definition.Definition);

        Assert.True(get.IsSuccess);
        Assert.Equal(definition, get.Value);
        Assert.NotSame(definition, get.Value);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterIdenticalTwice_IsIdempotent()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition definition = ProjectileTestData.Definition();
        Assert.True(registry.Register(definition).IsSuccess);
        Assert.True(registry.Register(definition).IsSuccess);
        Assert.Single(registry.Enumerate());
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterSameRefDifferentContent_ReturnsDuplicateIdentity()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition definition = ProjectileTestData.Definition();
        Assert.True(registry.Register(definition).IsSuccess);
        Result<Unit> duplicate = registry.Register(definition with { LifetimeUnits = 200 });
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterSameIdVersionDifferentHash_ReturnsDuplicateIdentity()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition first = ProjectileTestData.Definition(ProjectileTestData.DefRef(hash: "hash-a"));
        ProjectileDefinition second = ProjectileTestData.Definition(ProjectileTestData.DefRef(hash: "hash-b"));
        Assert.True(registry.Register(first).IsSuccess);
        Result<Unit> duplicate = registry.Register(second);
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterNewVersion_AllowsBothVersions()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition version1 = ProjectileTestData.Definition(ProjectileTestData.DefRef(minor: 0));
        ProjectileDefinition version2 = ProjectileTestData.Definition(ProjectileTestData.DefRef(minor: 1, hash: "hash-2"));
        Assert.True(registry.Register(version2).IsSuccess);
        Assert.True(registry.Register(version1).IsSuccess);

        IReadOnlyList<ProjectileDefinition> definitions = registry.Enumerate();

        Assert.Equal(2, definitions.Count);
        Assert.Equal(version1.Definition, definitions[0].Definition);
        Assert.Equal(version2.Definition, definitions[1].Definition);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_GetMissing_ReturnsNotFound()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        Result<ProjectileDefinition> result = registry.Get(ProjectileTestData.DefRef("missing"));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_GetMismatchedVersionOrHash_ReturnsValidationFailed()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition definition = ProjectileTestData.Definition();
        Assert.True(registry.Register(definition).IsSuccess);

        Result<ProjectileDefinition> wrongVersion = registry.Get(definition.Definition with
        {
            Version = new DefinitionVersion(2, 0, 0),
        });
        Result<ProjectileDefinition> wrongHash = registry.Get(definition.Definition with
        {
            ContentHash = "other-hash",
        });

        Assert.False(wrongVersion.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, wrongVersion.Error.Code);
        Assert.False(wrongHash.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, wrongHash.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_GetInvalidReference_ReturnsValidationFailed()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        Result<ProjectileDefinition> result = registry.Get(new DefinitionRef(
            default,
            new DefinitionVersion(1, 0, 0),
            "hash"));
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterNull_ReturnsInvalidArgument()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        Result<Unit> result = registry.Register(null);
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterZeroLifetime_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(ProjectileTestData.Definition(lifetimeUnits: 0), ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterNegativeHitRadius_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(hitRadiusQuantized: -1, lethalRadiusQuantized: 0),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterLethalRadiusAboveHitRadius_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(hitRadiusQuantized: 5, lethalRadiusQuantized: 6),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterZeroMaxHits_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(maxHits: 0, maxHitSetSize: 1),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterZeroHitSetSize_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(maxHits: 1, maxHitSetSize: 0),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterNegativeDamage_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(baseDamage: Fixed64.FromRaw(-1)),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterNegativePenetration_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(penetration: Fixed64.FromRaw(-1)),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterInvalidDamageSchema_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition() with
        {
            DamagePayloadSchema = default,
        };
        AssertDefinitionRejected(definition, ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterInvalidDamageSchemaVersion_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition() with
        {
            DamagePayloadSchemaVersion = 0,
        };
        AssertDefinitionRejected(definition, ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterUndefinedTargetLostPolicy_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition() with
        {
            TargetLostPolicy = (ProjectileTargetLostPolicy)99,
        };
        AssertDefinitionRejected(definition, ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterRetargetWithoutSearchRadius_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(
                targetLostPolicy: ProjectileTargetLostPolicy.Retarget,
                retargetSearchRadiusQuantized: 0),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterWrongStateSchema_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition() with
        {
            StateSchema = new SchemaId("wrong.state"),
        };
        AssertDefinitionRejected(definition, ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterWrongStateSchemaVersion_ReturnsValidationFailed()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition() with
        {
            StateSchemaVersion = 2,
        };
        AssertDefinitionRejected(definition, ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterUnsupportedRngAlgorithm_ReturnsValidationFailed()
    {
        ProjectileRngPolicy rng = ProjectileRngPolicy.Default with { AlgorithmId = "other-rng" };
        AssertDefinitionRejected(ProjectileTestData.Definition(rng: rng), ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterInvalidRngStream_ReturnsValidationFailed()
    {
        ProjectileRngPolicy rng = ProjectileRngPolicy.Default with { StreamName = "bad stream" };
        AssertDefinitionRejected(ProjectileTestData.Definition(rng: rng), ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterInvalidRngVersion_ReturnsValidationFailed()
    {
        ProjectileRngPolicy rng = ProjectileRngPolicy.Default with { StreamVersion = 0 };
        AssertDefinitionRejected(ProjectileTestData.Definition(rng: rng), ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterInvalidFrame_ReturnsInvalidArgument()
    {
        SpatialFrame invalid = new(
            new SpatialFrameId("test.invalid-frame"),
            SpatialDimension.Three,
            "unit",
            "xyz",
            QuantizationScale: 0);
        AssertDefinitionRejected(
            ProjectileTestData.Definition(frame: invalid),
            ErrorCode.InvalidArgument);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterParabolicWithoutParameters_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(motionModel: ProjectileMotionModelKinds.Parabolic),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterParabolic2DWithZAcceleration_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(
                motionModel: ProjectileMotionModelKinds.Parabolic,
                frame: ProjectileTestData.Frame2D,
                parabolic: new ParabolicMotionParameters(new SpatialCoordinate(0, 0, -1))),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterHomingWithoutParameters_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(motionModel: ProjectileMotionModelKinds.Homing),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterHomingNegativeTurn_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(
                motionModel: ProjectileMotionModelKinds.Homing,
                homing: new HomingMotionParameters(MaxTurnPerUnitQuantized: -1)),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterHomingOversizedScatter_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(
                motionModel: ProjectileMotionModelKinds.Homing,
                homing: new HomingMotionParameters(
                    MaxTurnPerUnitQuantized: 1,
                    ScatterAmplitudeQuantized: HomingMotionModel.MaximumScatterAmplitude + 1)),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterLinearWithParabolicParameters_ReturnsValidationFailed()
    {
        AssertDefinitionRejected(
            ProjectileTestData.Definition(
                parabolic: new ParabolicMotionParameters(new SpatialCoordinate(0, 0, -1))),
            ErrorCode.ValidationFailed);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterMissingMotionModel_ReturnsNotFound()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry(registerBuiltIns: false));
        Result<Unit> result = registry.Register(ProjectileTestData.Definition());
        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterCustomWithoutSchema_ReturnsValidationFailed()
    {
        MotionModelRegistry models = new(registerBuiltIns: false);
        CustomMotionModel model = new();
        Assert.True(models.Register(model).IsSuccess);
        ProjectileDefinitionRegistry registry = new(models);
        ProjectileDefinition valid = ProjectileTestData.Definition(
            motionModel: model.Kind,
            definition: ProjectileTestData.DefRef("custom-valid"),
            customMotionParameterSchema: new SchemaId("test.motion.params"),
            customMotionParameterSchemaVersion: 1);
        Assert.True(registry.Register(valid).IsSuccess);

        Result<Unit> result = registry.Register(ProjectileTestData.Definition(
            motionModel: model.Kind,
            definition: ProjectileTestData.DefRef("custom-missing-schema")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_RegisterCustomWithSchema_StoresDefinition()
    {
        MotionModelRegistry models = new(registerBuiltIns: false);
        CustomMotionModel model = new();
        Assert.True(models.Register(model).IsSuccess);
        ProjectileDefinitionRegistry registry = new(models);
        ProjectileDefinition definition = ProjectileTestData.Definition(
            motionModel: model.Kind,
            customMotionParameterSchema: new SchemaId("test.motion.params"),
            customMotionParameterSchemaVersion: 1,
            customMotionParameters: new byte[] { 9, 8, 7 });

        Result<Unit> result = registry.Register(definition);

        Assert.True(result.IsSuccess);
        Assert.True(registry.Get(definition.Definition).IsSuccess);
    }

    [Fact]
    public void ProjectileDefinitionRegistry_FrameMetadataConflict_ReturnsValidationFailed()
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        ProjectileDefinition first = ProjectileTestData.Definition(ProjectileTestData.DefRef("first"));
        SpatialFrame changedFrame = ProjectileTestData.Frame3D with { UnitId = "other-unit" };
        ProjectileDefinition second = ProjectileTestData.Definition(
            ProjectileTestData.DefRef("second", hash: "hash-2"),
            frame: changedFrame);
        Assert.True(registry.Register(first).IsSuccess);

        Result<Unit> result = registry.Register(second);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Single(registry.Enumerate());
    }

    [Fact]
    public void ProjectileDefinition_PayloadMutatedAfterConstruction_RemainsDefensivelyCopied()
    {
        byte[] damage = { 1, 2, 3 };
        byte[] custom = { 4, 5 };
        ProjectileDefinition definition = ProjectileTestData.Definition(
            damagePayload: damage,
            customMotionParameters: custom);
        damage[0] = 99;
        custom[0] = 99;

        Assert.Equal(new byte[] { 1, 2, 3 }, definition.DamagePayload.ToArray());
        Assert.Equal(new byte[] { 4, 5 }, definition.CustomMotionParameters.ToArray());
    }

    [Fact]
    public void ProjectileDefinition_RngOmitted_UsesFixedDefaultPolicy()
    {
        ProjectileDefinition definition = ProjectileTestData.Definition();

        Assert.Equal(ProjectileRngPolicy.Default, definition.Rng);
        Assert.Equal("gsr.projectiles.motion", definition.Rng.StreamName);
        Assert.Equal(1, definition.Rng.StreamVersion);
        Assert.Equal("xoshiro256**", definition.Rng.AlgorithmId);
        Assert.Equal(1, definition.Rng.AlgorithmVersion);
        Assert.Equal("sha256-splitmix64", definition.Rng.SeedDerivationId);
        Assert.Equal(1, definition.Rng.SeedDerivationVersion);
    }

    private static void AssertDefinitionRejected(ProjectileDefinition definition, ErrorCode expectedCode)
    {
        ProjectileDefinitionRegistry registry = new(new MotionModelRegistry());
        Result<Unit> result = registry.Register(definition);
        Assert.False(result.IsSuccess);
        Assert.Equal(expectedCode, result.Error.Code);
    }

    private static ProjectileState CreateState(byte[] payload)
    {
        return new ProjectileState(
            ProjectileTestData.Stable(1),
            ProjectileTestData.DefRef(),
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0),
            new TimeDomainId("test.domain"),
            0,
            0,
            10,
            new RngStateDto("xoshiro256**", 1, "sha256-splitmix64", 1, 1, 2, 3, 4, 5),
            1,
            payload);
    }

    private static ProjectileHitIntent CreateIntent(byte[] payload)
    {
        return new ProjectileHitIntent(
            ProjectileTestData.Stable(1),
            ProjectileTestData.Owner(),
            ProjectileTestData.DefRef(),
            ProjectileTestData.Target(2),
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0),
            Fixed64.FromInt64(1),
            Fixed64.FromInt64(0),
            new SchemaId("test.damage"),
            1,
            payload,
            false,
            new CausalityId(ProjectileTestData.Stable(3)),
            Tick: 1,
            HitOrdinal: 1);
    }

    private sealed class CustomMotionModel : IMotionModel
    {
        public MotionModelKindId Kind { get; } = new("test.projectiles.motion.custom");

        public bool RequiresRandomStream => false;

        public bool RequiresTargetAnchor => false;

        public Result<Unit> Validate(ProjectileDefinition definition)
        {
            return definition.MotionModel == Kind
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, "Wrong model kind."));
        }

        public Result<ProjectileMotionStep> Step(in ProjectileMotionStepContext context)
        {
            return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                new SpatialAnchor(
                    context.Position.Frame,
                    new SpatialCoordinate(
                        context.Position.Coordinate.X + context.DeltaUnits,
                        context.Position.Coordinate.Y,
                        context.Position.Coordinate.Z)),
                context.Velocity));
        }
    }
}
