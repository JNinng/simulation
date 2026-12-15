using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.DeterminismTests.Rng;

public sealed class RngRestoreTests
{
    private static readonly WorldId World = new(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);
    private static readonly StableId Owner = new(0x1111222233334444UL, 0x5555666677778888UL);
    private static readonly RngStreamKey Key = new(World, Owner, "combat.hit-roll", 1);
    private const ulong WorldSeed = 0x0123456789ABCDEFUL;

    [Fact]
    public void Restore_CapturedState_ContinuesIdenticalSequenceForMillionDraws()
    {
        RngService sourceService = new(World, WorldSeed);
        IRandomStream source = sourceService.Open(Key).Value;
        source.NextUInt64();
        source.NextInt32(10);
        source.NextUnitFixed64();
        RngStateDto captured = source.Capture();

        RngService restoredService = new(World, WorldSeed);
        Result<IRandomStream> restoreResult = restoredService.Restore(Key, captured);
        Assert.True(restoreResult.IsSuccess);
        IRandomStream restored = restoreResult.Value;

        Assert.Equal(captured, restored.Capture());
        const int ContinuationDraws = 1_000_000;
        bool mismatch = false;
        int mismatchIndex = 0;
        ulong expectedValue = 0;
        ulong actualValue = 0;
        for (int draw = 0; draw < ContinuationDraws; draw++)
        {
            ulong expected = source.NextUInt64();
            ulong actual = restored.NextUInt64();
            if (expected != actual)
            {
                mismatch = true;
                mismatchIndex = draw;
                expectedValue = expected;
                actualValue = actual;
                break;
            }
        }

        Assert.False(
            mismatch,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Sequences diverged at continuation draw {mismatchIndex}: expected=0x{expectedValue:X16}, actual=0x{actualValue:X16}."));
        Assert.Equal(captured.DrawCount + ContinuationDraws, restored.DrawCount);
        Assert.Equal(source.Capture(), restored.Capture());
    }

    [Fact]
    public void Restore_ExistingKey_ReusesLaneAndReplacesStateInPlace()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream lane = service.Open(Key).Value;
        lane.NextUInt64();
        lane.NextInt32(7);
        RngStateDto checkpoint = lane.Capture();
        ulong[] continuation = new ulong[5];
        for (int index = 0; index < continuation.Length; index++)
        {
            continuation[index] = lane.NextUInt64();
        }

        RngStateDto afterUninterruptedDraws = lane.Capture();

        Result<IRandomStream> restoreResult = service.Restore(Key, checkpoint);

        Assert.True(restoreResult.IsSuccess);
        Assert.Same(lane, restoreResult.Value);
        Assert.Equal(checkpoint, restoreResult.Value.Capture());
        for (int index = 0; index < continuation.Length; index++)
        {
            Assert.Equal(continuation[index], restoreResult.Value.NextUInt64());
        }

        Assert.Equal(afterUninterruptedDraws, restoreResult.Value.Capture());
        Assert.Same(lane, service.Open(Key).Value);
    }

    [Fact]
    public void Restore_NullState_ReturnsInvalidArgumentFailure()
    {
        RngService service = new(World, WorldSeed);

        Result<IRandomStream> result = service.Restore(Key, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("RNG state is null.", result.Error.Message);
    }

    [Theory]
    [InlineData("null-algorithm-id", "RNG state algorithm identifier is missing.")]
    [InlineData("whitespace-algorithm-id", "RNG state algorithm identifier is missing.")]
    [InlineData("null-seed-derivation-id", "RNG state seed derivation identifier is missing.")]
    [InlineData("whitespace-seed-derivation-id", "RNG state seed derivation identifier is missing.")]
    [InlineData("unsupported-algorithm-id", "Unsupported RNG algorithm or version.")]
    [InlineData("algorithm-version-zero", "Unsupported RNG algorithm or version.")]
    [InlineData("algorithm-version-two", "Unsupported RNG algorithm or version.")]
    [InlineData("algorithm-version-negative", "Unsupported RNG algorithm or version.")]
    [InlineData("unsupported-seed-derivation-id", "Unsupported RNG seed derivation or version.")]
    [InlineData("seed-derivation-version-zero", "Unsupported RNG seed derivation or version.")]
    [InlineData("seed-derivation-version-two", "Unsupported RNG seed derivation or version.")]
    [InlineData("all-zero-state", "xoshiro256** state cannot be all zero.")]
    public void Restore_InvalidStateMetadataOrZeroState_ReturnsValidationFailedFailure(
        string scenario,
        string expectedMessage)
    {
        RngStateDto state = scenario switch
        {
            "null-algorithm-id" => CreateState(algorithmId: null!),
            "whitespace-algorithm-id" => CreateState(algorithmId: "   "),
            "null-seed-derivation-id" => CreateState(seedDerivationId: null!),
            "whitespace-seed-derivation-id" => CreateState(seedDerivationId: "   "),
            "unsupported-algorithm-id" => CreateState(algorithmId: "xoroshiro128**"),
            "algorithm-version-zero" => CreateState(algorithmVersion: 0),
            "algorithm-version-two" => CreateState(algorithmVersion: 2),
            "algorithm-version-negative" => CreateState(algorithmVersion: -1),
            "unsupported-seed-derivation-id" => CreateState(seedDerivationId: "splitmix64"),
            "seed-derivation-version-zero" => CreateState(seedDerivationVersion: 0),
            "seed-derivation-version-two" => CreateState(seedDerivationVersion: 2),
            "all-zero-state" => CreateState(s0: 0, s1: 0, s2: 0, s3: 0),
            _ => throw new InvalidOperationException("Unknown scenario '" + scenario + "'."),
        };
        RngService service = new(World, WorldSeed);

        Result<IRandomStream> result = service.Restore(Key, state);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(expectedMessage, result.Error.Message);
    }

    [Theory]
    [InlineData(1UL, 0UL, 0UL, 0UL)]
    [InlineData(0UL, 1UL, 0UL, 0UL)]
    [InlineData(0UL, 0UL, 1UL, 0UL)]
    [InlineData(0UL, 0UL, 0UL, 1UL)]
    public void Restore_SingleNonZeroStateWord_ReturnsSuccessAndCapturesState(
        ulong s0,
        ulong s1,
        ulong s2,
        ulong s3)
    {
        RngStateDto state = CreateState(s0: s0, s1: s1, s2: s2, s3: s3, drawCount: 123);
        RngService service = new(World, WorldSeed);

        Result<IRandomStream> result = service.Restore(Key, state);

        Assert.True(result.IsSuccess);
        Assert.Equal(state, result.Value.Capture());
    }

    [Fact]
    public void Restore_MaximumDrawCount_IsAcceptedAndPreserved()
    {
        RngStateDto state = CreateState(drawCount: ulong.MaxValue);
        RngService service = new(World, WorldSeed);

        Result<IRandomStream> result = service.Restore(Key, state);

        Assert.True(result.IsSuccess);
        Assert.Equal(state, result.Value.Capture());
    }

    [Fact]
    public void Restore_InvalidStateOnExistingKey_LeavesLaneUnchanged()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream lane = service.Open(Key).Value;
        lane.NextUInt64();
        lane.NextUInt64();
        RngStateDto before = lane.Capture();
        RngStateDto invalidState = CreateState(s0: 0, s1: 0, s2: 0, s3: 0);

        Result<IRandomStream> result = service.Restore(Key, invalidState);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(before, lane.Capture());
        Assert.Same(lane, service.Open(Key).Value);
    }

    private static RngStateDto CreateState(
        ulong s0 = 1,
        ulong s1 = 2,
        ulong s2 = 3,
        ulong s3 = 4,
        ulong drawCount = 0,
        string algorithmId = RngService.AlgorithmId,
        int algorithmVersion = RngService.AlgorithmVersion,
        string seedDerivationId = RngService.SeedDerivationId,
        int seedDerivationVersion = RngService.SeedDerivationVersion)
        => new(
            algorithmId,
            algorithmVersion,
            seedDerivationId,
            seedDerivationVersion,
            s0,
            s1,
            s2,
            s3,
            drawCount);
}
