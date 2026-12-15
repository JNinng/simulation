using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.StatusEffects.Contracts;
using Xunit;

namespace Gsr.StatusEffects.UnitTests;

public sealed class StatusEffectContractTests
{
    [Fact]
    public void EffectStackPolicyAndState_EnumValues_AreFixed()
    {
        Assert.Equal(1, (byte)EffectStackPolicy.Stack);
        Assert.Equal(2, (byte)EffectStackPolicy.RefreshDuration);
        Assert.Equal(3, (byte)EffectStackPolicy.ReplaceWeakest);
        Assert.Equal(4, (byte)EffectStackPolicy.ReplaceOldest);
        Assert.Equal(5, (byte)EffectStackPolicy.Ignore);
        Assert.Equal(6, (byte)EffectStackPolicy.MergePayload);
        Assert.Equal(1, (byte)EffectInstanceState.Active);
        Assert.Equal(2, (byte)EffectInstanceState.Retiring);
        Assert.Equal(3, (byte)EffectInstanceState.RepairRequired);
        Assert.Equal(4, (byte)EffectInstanceState.Removed);
    }

    [Fact]
    public void EffectEvents_TypeIdsAndSchemas_AreStable()
    {
        EffectInstanceId id = new(StatusEffectTestIds.Id(1));
        EffectApplied applied = new(
            id,
            StatusEffectTestIds.DefinitionRef(),
            StatusEffectTestIds.Unit(2),
            StatusEffectTestIds.Unit(3),
            new TimePoint(StatusEffectTestIds.GameDomain, 5),
            new TimePoint(StatusEffectTestIds.GameDomain, 15),
            EffectInstanceState.Active,
            1,
            1,
            new CausalityId(StatusEffectTestIds.Id(4)));
        EffectRemoved removed = new(
            id,
            StatusEffectTestIds.DefinitionRef(),
            StatusEffectTestIds.Unit(3),
            "expired",
            EffectInstanceState.Removed,
            3);

        Assert.Equal(new EventTypeId("gsr.status-effects.applied"), applied.TypeId);
        Assert.Equal(new EventTypeId("gsr.status-effects.removed"), removed.TypeId);
        Assert.Equal(new SchemaId("gsr.status-effects.applied"), StatusEffectEventSchemas.EffectAppliedSchema);
        Assert.Equal(1, StatusEffectEventSchemas.EffectAppliedVersion);
        Assert.Equal(new SchemaId("gsr.status-effects.removed"), StatusEffectEventSchemas.EffectRemovedSchema);
        Assert.Equal(1, StatusEffectEventSchemas.EffectRemovedVersion);
        Assert.Equal(new SchemaId("gsr.status-effects.service.snapshot"), StatusEffectSnapshotSchema.ServiceSchema);
        Assert.Equal(1, StatusEffectSnapshotSchema.ServiceSchemaVersion);
    }

    [Fact]
    public void DefinitionRegistry_Register_CanonicalizesAndDeduplicatesTags()
    {
        StatusEffectDefinitionRegistry registry = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        StatusEffectDefinition definition = StatusEffectTestIds.Definition(
            reference,
            dispelTags: new[] { " Fire ", "burn", "FIRE", "debuff" },
            immunityTags: new[] { " Holy ", "holy" });

        Result<Unit> result = registry.Register(definition);
        Assert.True(result.IsSuccess, result.Error.Message);

        StatusEffectDefinition stored = registry.Get(reference).Value;
        Assert.Equal(new[] { "burn", "debuff", "fire" }, stored.DispelTags.ToArray());
        Assert.Equal(new[] { "holy" }, stored.ImmunityTags.ToArray());
    }

    [Fact]
    public void DefinitionRegistry_Register_SameContentIsIdempotent()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition definition = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef(),
            dispelTags: new[] { "Fire", "fire" });

        Assert.True(registry.Register(definition).IsSuccess);
        Result<Unit> second = registry.Register(definition);

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Single(registry.Enumerate());
    }

    [Fact]
    public void DefinitionRegistry_Register_NullDefinition_ReturnsInvalidArgument()
    {
        StatusEffectDefinitionRegistry registry = new();

        Result<Unit> result = registry.Register(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidEffectKind_ReturnsValidationFailed()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition definition = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef(),
            effectKindId: "invalid kind");

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidDuration_ReturnsValidationFailed()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition zero = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("zero"),
            duration: new TimeDuration(StatusEffectTestIds.GameDomain, 0));
        StatusEffectDefinition negative = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("negative"),
            duration: new TimeDuration(StatusEffectTestIds.GameDomain, -1));
        StatusEffectDefinition emptyDomain = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("emptydomain"),
            duration: new TimeDuration(default, 10));

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(zero).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(negative).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(emptyDomain).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidStackPolicyAndMaximumStacks_ReturnsValidationFailed()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition undefinedPolicy = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("policy"),
            policy: (EffectStackPolicy)0);
        StatusEffectDefinition zeroStacks = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("zerostacks"),
            maximumStacks: 0);
        StatusEffectDefinition tooManyStacks = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("toomanystacks"),
            maximumStacks: 1_000_001);

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(undefinedPolicy).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(zeroStacks).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(tooManyStacks).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidPayloadSchema_ReturnsValidationFailed()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition emptySchema = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("schema"),
            payloadSchema: " ");
        StatusEffectDefinition badVersion = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("version"),
            payloadSchemaVersion: 0);

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(emptySchema).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(badVersion).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_InvalidTags_ReturnsValidationFailed()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition nullTags = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("nulltags")) with
        {
            DispelTags = null!,
        };
        StatusEffectDefinition invalidTag = StatusEffectTestIds.Definition(
            StatusEffectTestIds.DefinitionRef("badtag"),
            dispelTags: new[] { "bad tag" });

        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(nullTags).Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, registry.Register(invalidTag).Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Register_ConflictingDuplicateIdentity_ReturnsDuplicateIdentity()
    {
        StatusEffectDefinitionRegistry registry = new();
        StatusEffectDefinition definition = StatusEffectTestIds.Definition(StatusEffectTestIds.DefinitionRef());
        Assert.True(registry.Register(definition).IsSuccess);
        StatusEffectDefinition conflicting = definition with { MaximumStacks = 2 };

        Result<Unit> sameRef = registry.Register(conflicting);
        Result<Unit> sameIdVersionDifferentHash = registry.Register(
            StatusEffectTestIds.Definition(StatusEffectTestIds.DefinitionRef(hash: "hash-2")));

        Assert.Equal(ErrorCode.DuplicateIdentity, sameRef.Error.Code);
        Assert.Equal(ErrorCode.DuplicateIdentity, sameIdVersionDifferentHash.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Get_MissingId_ReturnsNotFound()
    {
        StatusEffectDefinitionRegistry registry = new();

        Result<StatusEffectDefinition> result = registry.Get(StatusEffectTestIds.DefinitionRef("missing"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Get_KnownIdWrongVersionOrHash_ReturnsValidationFailed()
    {
        StatusEffectDefinitionRegistry registry = new();
        DefinitionRef reference = StatusEffectTestIds.DefinitionRef();
        Assert.True(registry.Register(StatusEffectTestIds.Definition(reference)).IsSuccess);

        Result<StatusEffectDefinition> wrongVersion = registry.Get(
            StatusEffectTestIds.DefinitionRef(major: 2));
        Result<StatusEffectDefinition> wrongHash = registry.Get(
            StatusEffectTestIds.DefinitionRef(hash: "hash-2"));

        Assert.Equal(ErrorCode.ValidationFailed, wrongVersion.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, wrongHash.Error.Code);
    }

    [Fact]
    public void DefinitionRegistry_Enumerate_ReturnsOrdinalSortedDefinitions()
    {
        StatusEffectDefinitionRegistry registry = new();
        DefinitionRef burnV1 = StatusEffectTestIds.DefinitionRef("burn", 1);
        DefinitionRef burnV2 = StatusEffectTestIds.DefinitionRef("burn", 2);
        DefinitionRef acid = StatusEffectTestIds.DefinitionRef("acid", 1);
        Assert.True(registry.Register(StatusEffectTestIds.Definition(burnV2)).IsSuccess);
        Assert.True(registry.Register(StatusEffectTestIds.Definition(acid)).IsSuccess);
        Assert.True(registry.Register(StatusEffectTestIds.Definition(burnV1)).IsSuccess);

        IReadOnlyList<StatusEffectDefinition> definitions = registry.Enumerate();

        Assert.Equal(
            new[] { acid, burnV1, burnV2 },
            definitions.Select(definition => definition.Definition).ToArray());
    }

    [Fact]
    public void HandlerRegistry_RegisterAndGet_RejectsNullEmptyAndDuplicate()
    {
        StatusEffectHandlerRegistry registry = new();
        FakeStatusEffectHandler burn = new("burn");
        FakeStatusEffectHandler invalid = new("bad kind");

        Result<Unit> nullResult = registry.Register(null!);
        Result<Unit> invalidResult = registry.Register(invalid);
        Result<Unit> first = registry.Register(burn);
        Result<Unit> duplicate = registry.Register(new FakeStatusEffectHandler("burn"));

        Assert.Equal(ErrorCode.InvalidArgument, nullResult.Error.Code);
        Assert.Equal(ErrorCode.ValidationFailed, invalidResult.Error.Code);
        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
        Assert.Same(burn, registry.Get("burn").Value);
    }

    [Fact]
    public void HandlerRegistry_GetMissingOrEmpty_ReturnsExplicitFailure()
    {
        StatusEffectHandlerRegistry registry = new();

        Result<IStatusEffectHandler> empty = registry.Get(" ");
        Result<IStatusEffectHandler> missing = registry.Get("burn");

        Assert.Equal(ErrorCode.InvalidArgument, empty.Error.Code);
        Assert.Equal(ErrorCode.NotFound, missing.Error.Code);
    }

    [Fact]
    public void HandlerRegistry_Enumerate_ReturnsEffectKindOrdinalOrder()
    {
        StatusEffectHandlerRegistry registry = new();
        Assert.True(registry.Register(new FakeStatusEffectHandler("zeta")).IsSuccess);
        Assert.True(registry.Register(new FakeStatusEffectHandler("alpha")).IsSuccess);
        Assert.True(registry.Register(new FakeStatusEffectHandler("Mid")).IsSuccess);

        IReadOnlyList<IStatusEffectHandler> handlers = registry.Enumerate();

        Assert.Equal(
            new[] { "Mid", "alpha", "zeta" },
            handlers.Select(handler => handler.EffectKindId).ToArray());
    }
}
