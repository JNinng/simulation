using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.DeterminismTests.Rng;

public sealed class RngServiceValidationTests
{
    private static readonly WorldId World = new(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);
    private static readonly StableId Owner = new(0x1111222233334444UL, 0x5555666677778888UL);
    private const ulong WorldSeed = 0x0123456789ABCDEFUL;

    [Fact]
    public void Construct_EmptyWorldId_ThrowsArgumentException()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => new RngService(default, WorldSeed));

        Assert.Equal("worldId", exception.ParamName);
    }

    [Fact]
    public void Open_ZeroWorldSeed_DerivesNonZeroInitialState()
    {
        RngService service = new(World, 0);
        RngStreamKey key = new(World, Owner, "zero.seed", 1);

        RngStateDto state = service.Open(key).Value.Capture();

        Assert.NotEqual(0UL, state.S0 | state.S1 | state.S2 | state.S3);
    }

    [Theory]
    [InlineData("empty-world", "RNG stream key world identifier is empty.")]
    [InlineData("empty-owner", "RNG stream key owner identifier is empty.")]
    [InlineData("null-name", "RNG stream name is empty.")]
    [InlineData("empty-name", "RNG stream name is empty.")]
    [InlineData("whitespace-name", "RNG stream name is empty.")]
    [InlineData("invalid-surrogate-name", "RNG stream name cannot be encoded as UTF-8.")]
    [InlineData("zero-version", "RNG stream version must be positive.")]
    [InlineData("negative-version", "RNG stream version must be positive.")]
    public void Open_InvalidKeyField_ReturnsInvalidArgumentFailure(string scenario, string expectedMessage)
    {
        RngService service = new(World, WorldSeed);
        RngStreamKey key = CreateInvalidKey(scenario);

        Result<IRandomStream> result = service.Open(key);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(expectedMessage, result.Error.Message);
    }

    [Theory]
    [InlineData("empty-world", "RNG stream key world identifier is empty.")]
    [InlineData("empty-owner", "RNG stream key owner identifier is empty.")]
    [InlineData("null-name", "RNG stream name is empty.")]
    [InlineData("empty-name", "RNG stream name is empty.")]
    [InlineData("whitespace-name", "RNG stream name is empty.")]
    [InlineData("invalid-surrogate-name", "RNG stream name cannot be encoded as UTF-8.")]
    [InlineData("zero-version", "RNG stream version must be positive.")]
    [InlineData("negative-version", "RNG stream version must be positive.")]
    public void Restore_InvalidKeyField_ReturnsInvalidArgumentFailure(string scenario, string expectedMessage)
    {
        RngService service = new(World, WorldSeed);
        RngStreamKey key = CreateInvalidKey(scenario);
        RngStateDto state = new(
            RngService.AlgorithmId,
            RngService.AlgorithmVersion,
            RngService.SeedDerivationId,
            RngService.SeedDerivationVersion,
            1,
            2,
            3,
            4,
            0);

        Result<IRandomStream> result = service.Restore(key, state);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(expectedMessage, result.Error.Message);
    }

    [Fact]
    public void Open_KeyForDifferentWorld_ReturnsWrongWorldFailure()
    {
        WorldId otherWorld = new(World.High + 1, World.Low);
        RngStreamKey key = new(otherWorld, Owner, "combat.hit-roll", 1);
        RngService service = new(World, WorldSeed);

        Result<IRandomStream> result = service.Open(key);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
        Assert.Equal("RNG stream key belongs to a different world.", result.Error.Message);
    }

    [Fact]
    public void Restore_KeyForDifferentWorld_ReturnsWrongWorldFailure()
    {
        WorldId otherWorld = new(World.High + 1, World.Low);
        RngStreamKey key = new(otherWorld, Owner, "combat.hit-roll", 1);
        RngService service = new(World, WorldSeed);
        RngStateDto state = new(
            RngService.AlgorithmId,
            RngService.AlgorithmVersion,
            RngService.SeedDerivationId,
            RngService.SeedDerivationVersion,
            1,
            2,
            3,
            4,
            0);

        Result<IRandomStream> result = service.Restore(key, state);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
        Assert.Equal("RNG stream key belongs to a different world.", result.Error.Message);
    }

    [Fact]
    public void Open_MaximumStreamVersion_ReturnsSuccess()
    {
        RngStreamKey key = new(World, Owner, "max.version", int.MaxValue);
        RngService service = new(World, WorldSeed);

        Result<IRandomStream> result = service.Open(key);

        Assert.True(result.IsSuccess);
        Assert.Equal(key, result.Value.Key);
    }

    private static RngStreamKey CreateInvalidKey(string scenario)
    {
        const string StreamName = "combat.hit-roll";
        return scenario switch
        {
            "empty-world" => new RngStreamKey(default, Owner, StreamName, 1),
            "empty-owner" => new RngStreamKey(World, default, StreamName, 1),
            "null-name" => new RngStreamKey(World, Owner, null!, 1),
            "empty-name" => new RngStreamKey(World, Owner, string.Empty, 1),
            "whitespace-name" => new RngStreamKey(World, Owner, " \t\r\n ", 1),
            "invalid-surrogate-name" => new RngStreamKey(World, Owner, "\uD800", 1),
            "zero-version" => new RngStreamKey(World, Owner, StreamName, 0),
            "negative-version" => new RngStreamKey(World, Owner, StreamName, -1),
            _ => throw new InvalidOperationException("Unknown scenario '" + scenario + "'."),
        };
    }
}
