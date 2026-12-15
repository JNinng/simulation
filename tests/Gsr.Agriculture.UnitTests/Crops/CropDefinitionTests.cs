using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropDefinitionTests
{
    [Fact]
    public void Validate_ValidDefinition_SucceedsAndExposesInitialStage()
    {
        CropDefinition definition = CropTestSupport.Definition();

        Result<Unit> result = definition.Validate();

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal("seedling", definition.InitialStageId);
        Assert.Equal(3, definition.Stages.Count);
        Assert.Equal(CropRngPolicy.Default, definition.Rng);
    }

    [Fact]
    public void Validate_NullOrEmptyStages_Fails()
    {
        CropDefinition nullStages = CropTestSupport.Definition() with { Stages = null! };
        CropDefinition emptyStages = CropTestSupport.Definition() with
        {
            Stages = Array.Empty<CropStageDefinition>(),
        };
        CropDefinition nullStage = CropTestSupport.Definition() with
        {
            Stages = [new CropStageDefinition("seedling", 10), null!, new CropStageDefinition("mature", 0)],
        };

        AssertFailure(nullStages.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageList");
        AssertFailure(emptyStages.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageList");
        AssertFailure(nullStage.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageList");
    }

    [Fact]
    public void Validate_DuplicateStageId_Fails()
    {
        CropDefinition definition = CropTestSupport.Definition(stages:
        [
            new CropStageDefinition("same", 10),
            new CropStageDefinition("same", 0),
        ]);

        AssertFailure(definition.Validate(), ErrorCode.ValidationFailed, "DuplicateCropStageId");
    }

    [Fact]
    public void Validate_InvalidStageDurations_Fails()
    {
        CropDefinition zeroNonFinal = CropTestSupport.Definition(stages:
        [
            new CropStageDefinition("seedling", 0),
            new CropStageDefinition("mature", 0),
        ]);
        CropDefinition negativeNonFinal = CropTestSupport.Definition(stages:
        [
            new CropStageDefinition("seedling", -1),
            new CropStageDefinition("mature", 0),
        ]);
        CropDefinition nonzeroFinal = CropTestSupport.Definition(stages:
        [
            new CropStageDefinition("seedling", 10),
            new CropStageDefinition("mature", 1),
        ]);

        AssertFailure(zeroNonFinal.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageDuration");
        AssertFailure(negativeNonFinal.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageDuration");
        AssertFailure(nonzeroFinal.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageDuration");
    }

    [Fact]
    public void Validate_InvalidStageId_Fails()
    {
        CropDefinition definition = CropTestSupport.Definition(stages:
        [
            new CropStageDefinition(" ", 10),
            new CropStageDefinition("mature", 0),
        ]);

        AssertFailure(definition.Validate(), ErrorCode.ValidationFailed, "InvalidCropStageId");
    }

    [Fact]
    public void Validate_InvalidQualityBoundsAndBaseQuality_Fails()
    {
        CropDefinition inverted = CropTestSupport.Definition(minimumQuality: CropTestSupport.Half, maximumQuality: CropTestSupport.Quarter);
        CropDefinition negativeMin = CropTestSupport.Definition(minimumQuality: CropTestSupport.Raw(-1));
        CropDefinition aboveOneMax = CropTestSupport.Definition(maximumQuality: CropTestSupport.Raw(Fixed64.One.Raw + 1));
        CropDefinition baseOutside = CropTestSupport.Definition(
            baseQuality: CropTestSupport.Raw(100),
            minimumQuality: CropTestSupport.Half,
            maximumQuality: Fixed64.One);

        AssertFailure(inverted.Validate(), ErrorCode.ValidationFailed, "InvalidCropQualityBounds");
        AssertFailure(negativeMin.Validate(), ErrorCode.ValidationFailed, "InvalidCropQualityBounds");
        AssertFailure(aboveOneMax.Validate(), ErrorCode.ValidationFailed, "InvalidCropQualityBounds");
        AssertFailure(baseOutside.Validate(), ErrorCode.ValidationFailed, "InvalidCropBaseQuality");
    }

    [Fact]
    public void Validate_InvalidSeasonAdvanceAndJitter_Fails()
    {
        CropDefinition negativeAdvance = CropTestSupport.Definition(stagesPerSeason: -1);
        CropDefinition negativeJitter = CropTestSupport.Definition(jitter: CropTestSupport.Raw(-1));
        CropDefinition jitterAboveOne = CropTestSupport.Definition(jitter: CropTestSupport.Raw(Fixed64.One.Raw + 1));

        AssertFailure(negativeAdvance.Validate(), ErrorCode.ValidationFailed, "InvalidCropSeasonAdvance");
        AssertFailure(negativeJitter.Validate(), ErrorCode.ValidationFailed, "InvalidCropSeasonalJitter");
        AssertFailure(jitterAboveOne.Validate(), ErrorCode.ValidationFailed, "InvalidCropSeasonalJitter");
    }

    [Fact]
    public void Validate_InvalidCalculatorMetadata_Fails()
    {
        CropDefinition blankId = CropTestSupport.Definition(calculatorId: " ");
        CropDefinition zeroVersion = CropTestSupport.Definition(calculatorVersion: 0);
        CropDefinition negativeVersion = CropTestSupport.Definition(calculatorVersion: -1);

        AssertFailure(blankId.Validate(), ErrorCode.ValidationFailed, "InvalidCropCalculatorId");
        AssertFailure(zeroVersion.Validate(), ErrorCode.ValidationFailed, "InvalidCropCalculatorVersion");
        AssertFailure(negativeVersion.Validate(), ErrorCode.ValidationFailed, "InvalidCropCalculatorVersion");
    }

    [Fact]
    public void Validate_UnsupportedStateSchema_Fails()
    {
        CropDefinition wrongSchema = CropTestSupport.Definition(stateSchema: new SchemaId("other.schema"));
        CropDefinition wrongVersion = CropTestSupport.Definition(stateSchemaVersion: 2);
        CropDefinition emptySchema = CropTestSupport.Definition(stateSchema: new SchemaId(string.Empty));

        AssertFailure(wrongSchema.Validate(), ErrorCode.ValidationFailed, "InvalidCropStateSchema");
        AssertFailure(wrongVersion.Validate(), ErrorCode.ValidationFailed, "InvalidCropStateSchema");
        AssertFailure(emptySchema.Validate(), ErrorCode.ValidationFailed, "InvalidCropStateSchema");
    }

    [Fact]
    public void Validate_UnsupportedRngPolicy_Fails()
    {
        CropDefinition badAlgorithm = CropTestSupport.Definition(rng: new CropRngPolicy(
            CropRngContract.DefaultStreamName,
            1,
            "other",
            1,
            CropRngContract.SeedDerivationId,
            1));
        CropDefinition badAlgorithmVersion = CropTestSupport.Definition(rng: new CropRngPolicy(
            CropRngContract.DefaultStreamName,
            1,
            CropRngContract.AlgorithmId,
            2,
            CropRngContract.SeedDerivationId,
            1));
        CropDefinition badSeed = CropTestSupport.Definition(rng: new CropRngPolicy(
            CropRngContract.DefaultStreamName,
            1,
            CropRngContract.AlgorithmId,
            1,
            "other",
            1));
        CropDefinition badStreamVersion = CropTestSupport.Definition(rng: new CropRngPolicy(
            CropRngContract.DefaultStreamName,
            0,
            CropRngContract.AlgorithmId,
            1,
            CropRngContract.SeedDerivationId,
            1));
        CropDefinition blankStreamName = CropTestSupport.Definition(rng: new CropRngPolicy(
            " ",
            1,
            CropRngContract.AlgorithmId,
            1,
            CropRngContract.SeedDerivationId,
            1));

        AssertFailure(badAlgorithm.Validate(), ErrorCode.ValidationFailed, "InvalidCropRngPolicy");
        AssertFailure(badAlgorithmVersion.Validate(), ErrorCode.ValidationFailed, "InvalidCropRngPolicy");
        AssertFailure(badSeed.Validate(), ErrorCode.ValidationFailed, "InvalidCropRngPolicy");
        AssertFailure(badStreamVersion.Validate(), ErrorCode.ValidationFailed, "InvalidCropRngPolicy");
        AssertFailure(blankStreamName.Validate(), ErrorCode.ValidationFailed, "InvalidCropRngPolicy");
    }

    [Fact]
    public void Validate_InvalidDefinitionReference_Fails()
    {
        CropDefinition badId = CropTestSupport.Definition(
            definition: new DefinitionRef(default, new DefinitionVersion(1, 0, 0), "hash-1"));
        CropDefinition badVersion = CropTestSupport.Definition(
            definition: new DefinitionRef(
                DefinitionId.Create("gsr.test.crops", "wheat").Value,
                new DefinitionVersion(-1, 0, 0),
                "hash-1"));
        CropDefinition blankHash = CropTestSupport.Definition(
            definition: new DefinitionRef(
                DefinitionId.Create("gsr.test.crops", "wheat").Value,
                new DefinitionVersion(1, 0, 0),
                " "));

        AssertFailure(badId.Validate(), ErrorCode.ValidationFailed, "InvalidCropDefinitionReference");
        AssertFailure(badVersion.Validate(), ErrorCode.ValidationFailed, "InvalidCropDefinitionReference");
        AssertFailure(blankHash.Validate(), ErrorCode.ValidationFailed, "InvalidCropDefinitionReference");
    }

    [Fact]
    public void CropDefinition_Stages_AreDefensivelyCopiedAndComparedByContent()
    {
        List<CropStageDefinition> mutable =
        [
            new CropStageDefinition("seedling", 10),
            new CropStageDefinition("mature", 0),
        ];
        CropDefinition first = CropTestSupport.Definition(stages: mutable);
        CropDefinition second = CropTestSupport.Definition(stages:
        [
            new CropStageDefinition("seedling", 10),
            new CropStageDefinition("mature", 0),
        ]);

        mutable.Clear();

        Assert.Equal(2, first.Stages.Count);
        Assert.Equal(second, first);
        Assert.Equal(second.GetHashCode(), first.GetHashCode());
    }

    [Fact]
    public void Registry_RegisterSameDefinitionTwice_IsIdempotent()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropDefinitionRegistry registry = new();

        Result<Unit> first = registry.Register(definition);
        Result<Unit> second = registry.Register(definition);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(1, registry.Count);
        Assert.Equal(definition, Assert.Single(registry.Enumerate()));
    }

    [Fact]
    public void Registry_RegisterSameIdVersionDifferentContent_RejectsConflict()
    {
        CropDefinition original = CropTestSupport.Definition();
        CropDefinition conflicting = CropTestSupport.Definition(baseQuality: CropTestSupport.Quarter);
        CropDefinition conflictingHash = CropTestSupport.Definition(
            definition: CropTestSupport.DefRef(hash: "hash-2"));
        CropDefinitionRegistry registry = new();
        Assert.True(registry.Register(original).IsSuccess);

        Result<Unit> contentConflict = registry.Register(conflicting);
        Result<Unit> hashConflict = registry.Register(conflictingHash);

        AssertFailure(contentConflict, ErrorCode.DuplicateIdentity, "CropDefinitionConflict");
        AssertFailure(hashConflict, ErrorCode.DuplicateIdentity, "CropDefinitionConflict");
        Assert.Equal(1, registry.Count);
    }

    [Fact]
    public void Registry_RegisterInvalidDefinition_RejectsWithoutStoring()
    {
        CropDefinitionRegistry registry = new();
        CropDefinition invalid = CropTestSupport.Definition(stagesPerSeason: -1);

        Result<Unit> result = registry.Register(invalid);

        AssertFailure(result, ErrorCode.ValidationFailed, "InvalidCropSeasonAdvance");
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void Registry_SameIdDifferentVersions_AllowedAndResolveReturnsLatest()
    {
        CropDefinition version1 = CropTestSupport.Definition(definition: CropTestSupport.DefRef(major: 1, hash: "h1"));
        CropDefinition version2 = CropTestSupport.Definition(definition: CropTestSupport.DefRef(major: 2, hash: "h2"));
        CropDefinitionRegistry registry = new();
        Assert.True(registry.Register(version2).IsSuccess);
        Assert.True(registry.Register(version1).IsSuccess);

        Result<CropDefinition> resolved = registry.Resolve(version1.Definition.Id);

        Assert.True(resolved.IsSuccess, resolved.Error.Message);
        Assert.Equal(version2.Definition, resolved.Value.Definition);
        Assert.Equal(2, registry.Count);
    }

    [Fact]
    public void Registry_GetMissing_ReturnsNotFound()
    {
        CropDefinitionRegistry registry = new();

        Result<CropDefinition> result = registry.Get(CropTestSupport.DefRef());

        AssertFailure(result, ErrorCode.NotFound, "CropDefinitionNotFound");
    }

    [Fact]
    public void Registry_GetContentHashMismatch_ReturnsConcurrencyConflict()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropDefinitionRegistry registry = new();
        Assert.True(registry.Register(definition).IsSuccess);

        Result<CropDefinition> result = registry.Get(
            definition.Definition with { ContentHash = "hash-other" });

        AssertFailure(result, ErrorCode.ConcurrencyConflict, "CropDefinitionContentMismatch");
    }

    [Fact]
    public void Registry_Enumerate_ReturnsCanonicalSortedOrder()
    {
        CropDefinition b2 = CropTestSupport.Definition(definition: CropTestSupport.DefRef("barley", "h1", minor: 1));
        CropDefinition a1 = CropTestSupport.Definition(definition: CropTestSupport.DefRef("apple", "h1", minor: 1));
        CropDefinition b1 = CropTestSupport.Definition(definition: CropTestSupport.DefRef("barley", "h1", minor: 0));
        CropDefinitionRegistry registry = new();
        Assert.True(registry.Register(b2).IsSuccess);
        Assert.True(registry.Register(a1).IsSuccess);
        Assert.True(registry.Register(b1).IsSuccess);

        IReadOnlyList<CropDefinition> ordered = registry.Enumerate();

        Assert.Equal(["apple", "barley", "barley"], ordered.Select(item => item.Definition.Id.Name).ToArray());
        Assert.Equal([1, 0, 1], ordered.Select(item => item.Definition.Version.Minor).ToArray());
    }

    private static void AssertFailure<T>(Result<T> result, ErrorCode code, string reasonPrefix)
    {
        Assert.False(result.IsSuccess, "Result unexpectedly succeeded.");
        Assert.Equal(code, result.Error.Code);
        Assert.StartsWith(reasonPrefix, result.Error.Message, StringComparison.Ordinal);
    }
}
