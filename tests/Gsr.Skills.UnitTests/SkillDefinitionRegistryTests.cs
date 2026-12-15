using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Skills.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillDefinitionRegistryTests
{
    [Fact]
    public void DefinitionRegistry_Register_CanonicalizesCostsInOrdinalOrder()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition definition = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            costs: new[] { ("zeta", 3L), ("alpha", 1L), ("mana", 2L) });

        Result<Unit> registered = registry.Register(definition);

        Assert.True(registered.IsSuccess, registered.Error.Message);
        SkillDefinition stored = registry.Get(definition.Definition).Value;
        Assert.Equal(new[] { "alpha", "mana", "zeta" }, stored.ResourceCosts.Select(cost => cost.ResourceKind.Value).ToArray());
        Assert.Equal(Fixed64.FromInt64(1), stored.ResourceCosts[0].Amount);
        Assert.Equal(Fixed64.FromInt64(3), stored.ResourceCosts[2].Amount);
    }

    [Fact]
    public void DefinitionRegistry_Register_DefensivelyCopiesCostListAndConsequencePayload()
    {
        SkillDefinitionRegistry registry = new();
        List<SkillResourceCost> mutableCosts = new()
        {
            SkillCastTestIds.Cost("alpha", 1),
            SkillCastTestIds.Cost("mana", 2),
        };
        byte[] payload = { 5, 6, 7 };
        SkillDefinition definition = new(
            SkillCastTestIds.DefinitionRef(),
            new SkillCastTiming(
                new TimeDuration(SkillCastTestIds.GameDomain, 10),
                new TimeDuration(SkillCastTestIds.GameDomain, 0),
                new TimeDuration(SkillCastTestIds.GameDomain, 0)),
            SkillTargetSnapshotPolicy.RequestOrder,
            false,
            SkillOwnerLostPolicy.Interrupt,
            mutableCosts,
            new SkillReleaseConsequence("test.release", new SchemaId("gsr.test.release"), 1, payload),
            SkillCastSchemas.StateSchema,
            SkillCastSchemas.StateSchemaVersion);

        Assert.True(registry.Register(definition).IsSuccess);
        mutableCosts[0] = SkillCastTestIds.Cost("changed", 99);
        payload[0] = 99;

        SkillDefinition stored = registry.Get(definition.Definition).Value;
        Assert.Equal(new[] { "alpha", "mana" }, stored.ResourceCosts.Select(cost => cost.ResourceKind.Value).ToArray());
        Assert.Equal(new byte[] { 5, 6, 7 }, stored.ReleaseConsequence.Payload.ToArray());
    }

    [Fact]
    public void DefinitionRegistry_Register_IdenticalContentIsIdempotent()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition definition = SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef());

        Result<Unit> first = registry.Register(definition);
        Result<Unit> second = registry.Register(definition);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Single(registry.Enumerate());
    }

    [Fact]
    public void DefinitionRegistry_Register_SameReferenceDifferentContent_ReturnsDuplicateIdentity()
    {
        SkillDefinitionRegistry registry = new();
        DefinitionRef reference = SkillCastTestIds.DefinitionRef();
        Assert.True(registry.Register(SkillCastTestIds.Definition(reference, windup: 10)).IsSuccess);

        Result<Unit> result = registry.Register(SkillCastTestIds.Definition(reference, windup: 20));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_SameIdAndVersionDifferentHash_ReturnsDuplicateIdentity()
    {
        SkillDefinitionRegistry registry = new();
        DefinitionRef first = SkillCastTestIds.DefinitionRef(hash: "hash-a");
        DefinitionRef second = SkillCastTestIds.DefinitionRef(hash: "hash-b");
        Assert.True(registry.Register(SkillCastTestIds.Definition(first)).IsSuccess);

        Result<Unit> result = registry.Register(SkillCastTestIds.Definition(second));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_SameIdDifferentVersion_IsAllowed()
    {
        SkillDefinitionRegistry registry = new();
        DefinitionRef first = SkillCastTestIds.DefinitionRef(major: 1);
        DefinitionRef second = SkillCastTestIds.DefinitionRef(major: 2);

        Assert.True(registry.Register(SkillCastTestIds.Definition(first)).IsSuccess);
        Result<Unit> result = registry.Register(SkillCastTestIds.Definition(second));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, registry.Enumerate().Count);
    }

    [Fact]
    public void DefinitionRegistry_Enumerate_ReturnsDeterministicReferenceOrder()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition[] definitions =
        {
            SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("zeta")),
            SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("alpha", major: 2)),
            SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("alpha", major: 1, minor: 1)),
            SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("alpha", major: 1, minor: 0)),
        };
        for (int index = 0; index < definitions.Length; index++)
        {
            Assert.True(registry.Register(definitions[index]).IsSuccess);
        }

        IReadOnlyList<SkillDefinition> ordered = registry.Enumerate();

        Assert.Equal(
            new[]
            {
                SkillCastTestIds.DefinitionRef("alpha", major: 1, minor: 0),
                SkillCastTestIds.DefinitionRef("alpha", major: 1, minor: 1),
                SkillCastTestIds.DefinitionRef("alpha", major: 2),
                SkillCastTestIds.DefinitionRef("zeta"),
            },
            ordered.Select(definition => definition.Definition).ToArray());
    }

    [Fact]
    public void DefinitionRegistry_Get_MissingReference_ReturnsNotFound()
    {
        SkillDefinitionRegistry registry = new();

        Result<SkillDefinition> result = registry.Get(SkillCastTestIds.DefinitionRef());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Get_MismatchedVersionOrHash_ReturnsValidationFailed()
    {
        SkillDefinitionRegistry registry = new();
        DefinitionRef registered = SkillCastTestIds.DefinitionRef();
        Assert.True(registry.Register(SkillCastTestIds.Definition(registered)).IsSuccess);

        Result<SkillDefinition> wrongVersion = registry.Get(SkillCastTestIds.DefinitionRef(major: 2));
        Result<SkillDefinition> wrongHash = registry.Get(SkillCastTestIds.DefinitionRef(hash: "other"));

        Assert.Equal(ErrorCode.ValidationFailed, wrongVersion.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, wrongHash.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_NullDefinition_ReturnsInvalidArgument()
    {
        SkillDefinitionRegistry registry = new();

        Result<Unit> result = registry.Register(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidDefinitionRef_ReturnsValidationFailed()
    {
        SkillDefinitionRegistry registry = new();
        DefinitionRef emptyHash = SkillCastTestIds.DefinitionRef(hash: string.Empty);
        DefinitionRef negativeVersion = SkillCastTestIds.DefinitionRef(major: -1);
        DefinitionRef invalidId = new(
            new DefinitionId(),
            new DefinitionVersion(1, 0, 0),
            "hash-1");

        Assert.Equal(
            ErrorCode.ValidationFailed,
            registry.Register(SkillCastTestIds.Definition(emptyHash)).Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            registry.Register(SkillCastTestIds.Definition(negativeVersion)).Error.Code);
        Assert.Equal(
            ErrorCode.ValidationFailed,
            registry.Register(SkillCastTestIds.Definition(invalidId)).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidTiming_ReturnsValidationFailed()
    {
        SkillDefinitionRegistry registry = new();
        DefinitionRef reference = SkillCastTestIds.DefinitionRef();
        DefinitionRef mismatch = SkillCastTestIds.DefinitionRef("mismatch");
        SkillDefinition negativeWindup = SkillCastTestIds.Definition(reference, windup: -1);
        SkillDefinition zeroDomain = new(
            reference,
            new SkillCastTiming(
                new TimeDuration(default, 10),
                new TimeDuration(SkillCastTestIds.GameDomain, 0),
                new TimeDuration(SkillCastTestIds.GameDomain, 0)),
            SkillTargetSnapshotPolicy.RequestOrder,
            false,
            SkillOwnerLostPolicy.Interrupt,
            Array.Empty<SkillResourceCost>(),
            SkillCastTestIds.Consequence(),
            SkillCastSchemas.StateSchema,
            SkillCastSchemas.StateSchemaVersion);
        SkillDefinition crossDomain = new(
            mismatch,
            new SkillCastTiming(
                new TimeDuration(SkillCastTestIds.GameDomain, 10),
                new TimeDuration(SkillCastTestIds.OtherDomain, 0),
                new TimeDuration(SkillCastTestIds.GameDomain, 0)),
            SkillTargetSnapshotPolicy.RequestOrder,
            false,
            SkillOwnerLostPolicy.Interrupt,
            Array.Empty<SkillResourceCost>(),
            SkillCastTestIds.Consequence(),
            SkillCastSchemas.StateSchema,
            SkillCastSchemas.StateSchemaVersion);

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(negativeWindup).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(zeroDomain).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(crossDomain).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_UndefinedPolicies_ReturnsValidationFailed()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition badSnapshotPolicy = SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("snapshot"), targetPolicy: (SkillTargetSnapshotPolicy)0);
        SkillDefinition badOwnerPolicy = SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("owner"), ownerLostPolicy: (SkillOwnerLostPolicy)0);

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(badSnapshotPolicy).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(badOwnerPolicy).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidResourceCosts_ReturnsDiagnostic()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition zeroAmount = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("zero"),
            costs: new[] { ("mana", 0L) });
        SkillDefinition negativeAmount = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("negative"),
            costs: new[] { ("mana", -1L) });
        SkillDefinition badKind = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("badkind"),
            costs: new[] { ("Bad Kind", 1L) });
        SkillDefinition duplicateKind = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("duplicate"),
            costs: new[] { ("mana", 1L), ("mana", 2L) });
        SkillDefinition nullCost = SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("nullcost"));
        nullCost = nullCost with { ResourceCosts = new SkillResourceCost[] { null! } };

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(zeroAmount).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(negativeAmount).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(badKind).Error.Code);
        Assert.Equal(ErrorCode.DuplicateIdentity, registry.Register(duplicateKind).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(nullCost).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidReleaseConsequence_ReturnsValidationFailed()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition nullConsequence = SkillCastTestIds.Definition(SkillCastTestIds.DefinitionRef("null")) with
        {
            ReleaseConsequence = null!,
        };
        SkillDefinition badKind = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("kind"),
            consequenceKind: "Bad Kind");
        SkillDefinition emptySchema = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("schema"),
            releaseSchema: string.Empty);
        SkillDefinition zeroVersion = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("version"),
            releaseSchemaVersion: 0);

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(nullConsequence).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(badKind).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(emptySchema).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(zeroVersion).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_UnsupportedStateSchemaOrVersion_ReturnsValidationFailed()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition wrongSchema = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("schema"),
            stateSchema: new SchemaId("gsr.other.state"));
        SkillDefinition wrongVersion = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("version"),
            stateSchemaVersion: 2);

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(wrongSchema).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(wrongVersion).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_ZeroDurationsEmptyCostsAndEmptyTargets_IsValid()
    {
        SkillDefinitionRegistry registry = new();
        SkillDefinition definition = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 0,
            allowEmptyTargets: true,
            costs: Array.Empty<(string, long)>());

        Result<Unit> result = registry.Register(definition);

        Assert.True(result.IsSuccess, result.Error.Message);
        SkillDefinition stored = registry.Get(definition.Definition).Value;
        Assert.Empty(stored.ResourceCosts);
        Assert.True(stored.AllowEmptyTargets);
    }
}
