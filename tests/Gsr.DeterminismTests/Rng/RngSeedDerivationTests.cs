using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Random;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.DeterminismTests.Rng;

public sealed class RngSeedDerivationTests
{
    private const ulong GoldenWorldSeed = 0x0123456789ABCDEFUL;
    private static readonly WorldId GoldenWorld = new(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);
    private static readonly StableId GoldenOwner = new(0x1111222233334444UL, 0x5555666677778888UL);
    private static readonly RngStreamKey GoldenKey = new(GoldenWorld, GoldenOwner, "combat.hit-roll", 1);
    private static readonly RngStateDto GoldenState = new(
        "xoshiro256**",
        1,
        "sha256-splitmix64",
        1,
        0x673836848295BA4DUL,
        0xD3CB9580CC3B117CUL,
        0x7820EDA89C966061UL,
        0x8DCADC21219CA04EUL,
        0);

    [Fact]
    public void Constants_AlgorithmAndDerivationMetadata_MatchVersionOneContract()
    {
        Assert.Equal("xoshiro256**", RngService.AlgorithmId);
        Assert.Equal(1, RngService.AlgorithmVersion);
        Assert.Equal("sha256-splitmix64", RngService.SeedDerivationId);
        Assert.Equal(1, RngService.SeedDerivationVersion);
    }

    [Fact]
    public void Open_GoldenKey_CapturesExpectedInitialState()
    {
        RngService service = new(GoldenWorld, GoldenWorldSeed);

        IRandomStream stream = service.Open(GoldenKey).Value;

        Assert.Equal(GoldenState, stream.Capture());
    }

    [Fact]
    public void Open_SecondGoldenKey_CapturesExpectedInitialState()
    {
        WorldId world = new(1, 2);
        StableId owner = new(3, 4);
        RngStreamKey key = new(world, owner, "loot.drop", 2);
        RngService service = new(world, 42UL);

        IRandomStream stream = service.Open(key).Value;

        RngStateDto expected = new(
            "xoshiro256**",
            1,
            "sha256-splitmix64",
            1,
            0x9B65F502ED10BFD9UL,
            0x35CA6EFEA8B240E6UL,
            0xEC97EE3437CBA9E1UL,
            0x6F07C0103FC87E55UL,
            0);
        Assert.Equal(expected, stream.Capture());
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("stream-name")]
    [InlineData("stream-version")]
    [InlineData("world")]
    [InlineData("world-seed")]
    public void Open_ChangedDerivationInput_ProducesDifferentInitialState(string changedField)
    {
        RngService goldenService = new(GoldenWorld, GoldenWorldSeed);
        RngStateDto golden = goldenService.Open(GoldenKey).Value.Capture();

        RngStreamKey key = GoldenKey;
        WorldId world = GoldenWorld;
        ulong worldSeed = GoldenWorldSeed;
        switch (changedField)
        {
            case "owner":
                key = key with { OwnerId = new StableId(GoldenOwner.High + 1, GoldenOwner.Low) };
                break;
            case "stream-name":
                key = key with { StreamName = "combat.hit-roll.alt" };
                break;
            case "stream-version":
                key = key with { StreamVersion = GoldenKey.StreamVersion + 1 };
                break;
            case "world":
                world = new WorldId(GoldenWorld.High + 1, GoldenWorld.Low);
                key = key with { WorldId = world };
                break;
            case "world-seed":
                worldSeed = GoldenWorldSeed + 1;
                break;
            default:
                throw new InvalidOperationException("Unknown changed field '" + changedField + "'.");
        }

        RngService service = new(world, worldSeed);

        RngStateDto actual = service.Open(key).Value.Capture();

        Assert.NotEqual(golden, actual);
    }
}
