using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropRngTests
{
    [Fact]
    public void ProcessCropSeason_EachCrop_DrawsFromItsOwnDeterministicStream()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 0);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 1);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop1, plot, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(environment, crop2, plot, definition.Definition, ordinal: 2));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);

        CommandResult result = CropTestSupport.Season(environment);

        CropTestSupport.AssertAccepted(result);
        CropState state1 = environment.Processor.GetCropState(crop1).Value;
        CropState state2 = environment.Processor.GetCropState(crop2).Value;
        RngStateDto expected1 = ExpectedStateAfterOneDraw(crop1);
        RngStateDto expected2 = ExpectedStateAfterOneDraw(crop2);
        Assert.Equal(expected1, state1.RngState);
        Assert.Equal(expected2, state2.RngState);
        Assert.Equal(1UL, state1.RngState.DrawCount);
        Assert.Equal(1UL, state2.RngState.DrawCount);
        Assert.NotEqual(state1.RngState, state2.RngState);
        Assert.Equal(1, CropTestSupport.DecodeQualityCommitted(result.Events[0]).SeasonOrdinal);
    }

    [Fact]
    public void ProcessCropSeason_QualityJitter_MatchesGoldenRngDerivedQualityAndIsRepeatable()
    {
        CropDefinition definition = CropTestSupport.Definition(
            stagesPerSeason: 0,
            jitter: CropTestSupport.Quarter);
        CropTestSupport.CropEnvironment first = CropTestSupport.CreateEnvironment([definition]);
        CropTestSupport.CropEnvironment second = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef firstPlot = CropTestSupport.RegisterPlot(first, 1);
        ObjectRef secondPlot = CropTestSupport.RegisterPlot(second, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(first, cropId, firstPlot, definition.Definition));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(second, cropId, secondPlot, definition.Definition));
        CropTestSupport.SetSoil(first, firstPlot, Fixed64.One);
        CropTestSupport.SetSoil(second, secondPlot, Fixed64.One);

        CommandResult firstResult = CropTestSupport.Season(first);
        CommandResult secondResult = CropTestSupport.Season(second);

        CropTestSupport.AssertAccepted(firstResult);
        CropTestSupport.AssertAccepted(secondResult);
        CropState firstState = first.Processor.GetCropState(cropId).Value;
        CropState secondState = second.Processor.GetCropState(cropId).Value;
        Fixed64 expectedQuality = ExpectedJitteredQuality(cropId, definition);
        Assert.Equal(expectedQuality, firstState.Quality);
        Assert.Equal(expectedQuality, secondState.Quality);
        Assert.Equal(firstState, secondState);
        Assert.Equal(firstResult.Events.Count, secondResult.Events.Count);
        for (int index = 0; index < firstResult.Events.Count; index++)
        {
            Assert.Equal(firstResult.Events[index].Id, secondResult.Events[index].Id);
            Assert.Equal(firstResult.Events[index].Payload.ToArray(), secondResult.Events[index].Payload.ToArray());
        }
    }

    [Fact]
    public void RestoreSnapshot_WithDifferentServiceSeed_ContinuesRngAndQualityIdentically()
    {
        CropDefinition definition = CropTestSupport.Definition(
            stagesPerSeason: 0,
            jitter: CropTestSupport.Quarter);
        StubSoilFertilityReader reader = new() { DefaultValue = Fixed64.One };
        CropTestSupport.CropEnvironment source = CropTestSupport.CreateEnvironment(
            [definition],
            reader: reader);
        ObjectRef sourcePlot = CropTestSupport.RegisterPlot(source, 1);
        StableId cropId = CropTestSupport.CropId(1);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(source, cropId, sourcePlot, definition.Definition));
        CropTestSupport.AssertAccepted(CropTestSupport.Season(
            source,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 100));
        Result<byte[]> encoded = source.Processor.ExportSnapshotBytes();
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        CropState sourceAfterFirst = source.Processor.GetCropState(cropId).Value;

        CropTestSupport.CropEnvironment target = CropTestSupport.CreateEnvironment(
            reader: reader,
            random: new RngService(CropTestSupport.World, 0x0123456789ABCDEFUL),
            soilDefinition: source.SoilDefinition);
        Result<Unit> restored = target.Processor.RestoreSnapshot(new ReadOnlyMemory<byte>(encoded.Value));
        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.Equal(sourceAfterFirst, target.Processor.GetCropState(cropId).Value);

        CommandResult sourceSecond = CropTestSupport.Season(
            source,
            seasonKey: "summer",
            seasonOrdinal: 2,
            ordinal: 101,
            key: "season.key.101");
        CommandResult targetSecond = CropTestSupport.Season(
            target,
            seasonKey: "summer",
            seasonOrdinal: 2,
            ordinal: 101,
            key: "season.key.101");

        CropTestSupport.AssertAccepted(sourceSecond);
        CropTestSupport.AssertAccepted(targetSecond);
        CropState sourceFinal = source.Processor.GetCropState(cropId).Value;
        CropState targetFinal = target.Processor.GetCropState(cropId).Value;
        Assert.Equal(sourceFinal, targetFinal);
        Assert.Equal(2UL, sourceFinal.RngState.DrawCount);
        Assert.Equal(sourceSecond.Events.Count, targetSecond.Events.Count);
        for (int index = 0; index < sourceSecond.Events.Count; index++)
        {
            Assert.Equal(sourceSecond.Events[index].Id, targetSecond.Events[index].Id);
            Assert.Equal(sourceSecond.Events[index].Sequence, targetSecond.Events[index].Sequence);
            Assert.Equal(sourceSecond.Events[index].Payload.ToArray(), targetSecond.Events[index].Payload.ToArray());
        }
    }

    [Fact]
    public void SowCrop_SameWorldSeed_CreatesDeterministicDistinctInitialRngStates()
    {
        CropDefinition definition = CropTestSupport.Definition();
        CropTestSupport.CropEnvironment first = CropTestSupport.CreateEnvironment([definition]);
        CropTestSupport.CropEnvironment second = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(first, 1);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(second, 1);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(first, crop1, plot1, definition.Definition));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(first, crop2, plot1, definition.Definition, ordinal: 2));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(second, crop1, plot2, definition.Definition));

        RngStateDto firstCrop = first.Processor.GetCropState(crop1).Value.RngState;
        RngStateDto secondCrop = first.Processor.GetCropState(crop2).Value.RngState;
        RngStateDto repeated = second.Processor.GetCropState(crop1).Value.RngState;

        Assert.Equal(firstCrop, repeated);
        Assert.NotEqual(firstCrop, secondCrop);
        Assert.All(new[] { firstCrop, secondCrop }, state =>
        {
            Assert.Equal(0UL, state.DrawCount);
            Assert.Equal(CropRngContract.AlgorithmId, state.AlgorithmId);
            Assert.Equal(CropRngContract.AlgorithmVersion, state.AlgorithmVersion);
            Assert.Equal(CropRngContract.SeedDerivationId, state.SeedDerivationId);
            Assert.Equal(CropRngContract.SeedDerivationVersion, state.SeedDerivationVersion);
        });
    }

    private static RngStateDto ExpectedStateAfterOneDraw(StableId cropId)
    {
        RngService service = new(CropTestSupport.World, CropTestSupport.WorldSeed);
        IRandomStream stream = service.Open(new RngStreamKey(
            CropTestSupport.World,
            cropId,
            CropRngContract.DefaultStreamName,
            CropRngContract.DefaultStreamVersion)).Value;
        _ = stream.NextUnitFixed64();
        return stream.Capture();
    }

    private static Fixed64 ExpectedJitteredQuality(StableId cropId, CropDefinition definition)
    {
        RngService service = new(CropTestSupport.World, CropTestSupport.WorldSeed);
        IRandomStream stream = service.Open(new RngStreamKey(
            CropTestSupport.World,
            cropId,
            definition.Rng.StreamName,
            definition.Rng.StreamVersion)).Value;
        Fixed64 unit = stream.NextUnitFixed64();
        Fixed64 two = new(2L << Fixed64.FractionalBits);
        Fixed64 signedUnit = FixedMath.Subtract(
            FixedMath.Multiply(unit, two, FixedRoundingMode.ToEven),
            Fixed64.One);
        Fixed64 jitter = FixedMath.Multiply(
            signedUnit,
            definition.SeasonalQualityJitter,
            FixedRoundingMode.ToEven);
        return FixedMath.Clamp(
            FixedMath.Add(definition.BaseQuality, jitter),
            Fixed64.Zero,
            Fixed64.One);
    }
}
