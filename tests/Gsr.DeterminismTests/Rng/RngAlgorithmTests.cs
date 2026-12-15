using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.DeterminismTests.Rng;

public sealed class RngAlgorithmTests
{
    private const ulong FixedS0 = 0x0123456789ABCDEFUL;
    private const ulong FixedS1 = 0xFEDCBA9876543210UL;
    private const ulong FixedS2 = 0x1111222233334444UL;
    private const ulong FixedS3 = 0x5555666677778888UL;

    private static readonly WorldId World = new(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);
    private static readonly StableId Owner = new(0x1111222233334444UL, 0x5555666677778888UL);
    private static readonly RngStreamKey Key = new(World, Owner, "combat.hit-roll", 1);
    private const ulong WorldSeed = 0x0123456789ABCDEFUL;

    [Fact]
    public void Open_GoldenKey_ProducesGoldenFirstEightDraws()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream stream = service.Open(Key).Value;
        ulong[] expected =
        [
            0x64A3D1F331096699UL,
            0x926A3079FDDE8800UL,
            0xE59796EBB0C94704UL,
            0x33B514569BD0DA35UL,
            0x2BE8888D2132FA95UL,
            0x7FEA17DD23E877D9UL,
            0x50558D8593C4C34CUL,
            0xAE935806F81F4591UL,
        ];

        ulong[] actual = new ulong[expected.Length];
        for (int index = 0; index < actual.Length; index++)
        {
            actual[index] = stream.NextUInt64();
        }

        Assert.Equal(expected, actual);
        Assert.Equal((ulong)expected.Length, stream.DrawCount);
    }

    [Fact]
    public void NextUInt64_FixedNonZeroState_ProducesGoldenOutputs()
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3);
        ulong[] expected =
        [
            0x6666666666666C65UL,
            0xFE7FFE7FFE7FF27DUL,
            0xB940681F2C19906BUL,
            0xCEE27FC2969CCFF7UL,
            0x62DB7FAE0CD530A8UL,
            0x7EBD58191F2D9C87UL,
            0xCB7D79053B58A9BBUL,
            0xE353134F5CB2949DUL,
        ];

        ulong[] actual = new ulong[expected.Length];
        for (int index = 0; index < actual.Length; index++)
        {
            actual[index] = stream.NextUInt64();
        }

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NextUInt64_SingleDraw_IncrementsDrawCountByOne()
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3, drawCount: 41);

        stream.NextUInt64();

        Assert.Equal(42UL, stream.DrawCount);
    }

    [Fact]
    public void NextUInt64_DrawCountAtMaximumMinusOne_IncrementsToMaximumThenThrowsOnNextDraw()
    {
        IRandomStream stream = Restore(
            FixedS0,
            FixedS1,
            FixedS2,
            FixedS3,
            drawCount: ulong.MaxValue - 1);

        ulong first = stream.NextUInt64();
        RngStateDto atMaximum = stream.Capture();

        Assert.Equal(0x6666666666666C65UL, first);
        Assert.Equal(ulong.MaxValue, stream.DrawCount);

        Assert.Throws<OverflowException>(() => stream.NextUInt64());
        Assert.Equal(atMaximum, stream.Capture());
    }

    [Fact]
    public void NextUInt64_DrawCountAtMaximum_ThrowsOverflowExceptionWithoutAdvancingState()
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3, drawCount: ulong.MaxValue);
        RngStateDto before = stream.Capture();

        Assert.Throws<OverflowException>(() => stream.NextUInt64());

        Assert.Equal(before, stream.Capture());
    }

    [Fact]
    public void NextInt32_DrawCountAtMaximum_ThrowsOverflowExceptionWithoutAdvancingState()
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3, drawCount: ulong.MaxValue);
        RngStateDto before = stream.Capture();

        Assert.Throws<OverflowException>(() => stream.NextInt32(6));

        Assert.Equal(before, stream.Capture());
    }

    [Fact]
    public void NextUnitFixed64_DrawCountAtMaximum_ThrowsOverflowExceptionWithoutAdvancingState()
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3, drawCount: ulong.MaxValue);
        RngStateDto before = stream.Capture();

        Assert.Throws<OverflowException>(() => stream.NextUnitFixed64());

        Assert.Equal(before, stream.Capture());
    }

    [Theory]
    [InlineData(1, 0, 1UL)]
    [InlineData(2, 0, 1UL)]
    [InlineData(3, 0, 1UL)]
    [InlineData(1000000007, 717986911, 1UL)]
    [InlineData(int.MaxValue, 1717986918, 1UL)]
    public void NextInt32_KnownStateBound_ReturnsGoldenResultAndDrawCount(
        int exclusiveUpperBound,
        int expectedResult,
        ulong expectedDrawCount)
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3);

        int result = stream.NextInt32(exclusiveUpperBound);

        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedDrawCount, stream.DrawCount);
    }

    [Fact]
    public void NextInt32_RejectionSamplingBoundThree_RejectsFirstDrawAndCountsRejectedDraw()
    {
        IRandomStream stream = Restore(
            0x1UL,
            0x7D6C16C16C16C16CUL,
            0x1111222233334444UL,
            0x3UL,
            drawCount: 5);

        int result = stream.NextInt32(3);

        Assert.Equal(2, result);
        Assert.Equal(7UL, stream.DrawCount);
    }

    [Fact]
    public void NextInt32_RejectionSamplingIntMaxValue_RejectsFirstDrawAndReturnsSecondRemainder()
    {
        IRandomStream stream = Restore(
            0x1UL,
            0x7D6C16C16C16C16CUL,
            0x1111222233334444UL,
            0x3UL);

        int result = stream.NextInt32(int.MaxValue);

        Assert.Equal(19266524, result);
        Assert.Equal(2UL, stream.DrawCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void NextInt32_NonPositiveBound_ThrowsArgumentOutOfRangeException(int exclusiveUpperBound)
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3);

        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => stream.NextInt32(exclusiveUpperBound));

        Assert.Equal("exclusiveUpperBound", exception.ParamName);
    }

    [Fact]
    public void NextInt32_DeterministicSample_ProducesGoldenUniformBucketCounts()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream stream = service.Open(Key).Value;
        const int SampleCount = 100_000;
        const int Bound = 6;
        int[] counts = new int[Bound];

        for (int draw = 0; draw < SampleCount; draw++)
        {
            counts[stream.NextInt32(Bound)]++;
        }

        int[] expected = [16698, 16795, 16606, 16654, 16505, 16742];
        Assert.Equal(expected, counts);
        Assert.Equal((ulong)SampleCount, stream.DrawCount);
    }

    [Fact]
    public void NextUnitFixed64_HighBitsZero_ReturnsZeroRaw()
    {
        IRandomStream stream = Restore(
            0x1UL,
            0x7D6C16C16C16C16CUL,
            0x1111222233334444UL,
            0x3UL);

        Fixed64 result = stream.NextUnitFixed64();

        Assert.Equal(0L, result.Raw);
        Assert.Equal(1UL, stream.DrawCount);
    }

    [Fact]
    public void NextUnitFixed64_HighBitsHalf_ReturnsHalfRaw()
    {
        IRandomStream stream = Restore(0x1UL, 0xCD00000000000000UL, 0x2UL, 0x3UL);

        Fixed64 result = stream.NextUnitFixed64();

        Assert.Equal(Fixed64.FromRaw(0x80000000L), result);
    }

    [Fact]
    public void NextUnitFixed64_HighBitsMaximum_ReturnsLargestRawBelowOne()
    {
        IRandomStream stream = Restore(0x1UL, 0x66B60B60B6000000UL, 0x2UL, 0x3UL);

        Fixed64 result = stream.NextUnitFixed64();

        Assert.Equal(0xFFFFFFFFL, result.Raw);
        Assert.True(result.Raw < Fixed64.One.Raw);
    }

    [Fact]
    public void NextUnitFixed64_FixedStateSequence_ReturnsGoldenHighWords()
    {
        IRandomStream stream = Restore(FixedS0, FixedS1, FixedS2, FixedS3);
        long[] expected =
        [
            0x66666666L,
            0xFE7FFE7FL,
            0xB940681FL,
            0xCEE27FC2L,
            0x62DB7FAEL,
            0x7EBD5819L,
            0xCB7D7905L,
            0xE353134FL,
        ];

        long[] actual = new long[expected.Length];
        for (int index = 0; index < actual.Length; index++)
        {
            actual[index] = stream.NextUnitFixed64().Raw;
        }

        Assert.Equal(expected, actual);
        Assert.Equal((ulong)expected.Length, stream.DrawCount);
    }

    [Fact]
    public void NextUnitFixed64_ManyDraws_StaysWithinUnitInterval()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream stream = service.Open(Key).Value;
        const int SampleCount = 10_000;
        long[] values = new long[SampleCount];
        for (int draw = 0; draw < SampleCount; draw++)
        {
            values[draw] = stream.NextUnitFixed64().Raw;
        }

        Assert.All(values, static value => Assert.InRange(value, 0L, (1L << 32) - 1));
        Assert.Equal((ulong)SampleCount, stream.DrawCount);
    }

    [Fact]
    public void NextUnitFixed64_DeterministicSample_ProducesGoldenDecileCounts()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream stream = service.Open(Key).Value;
        const int SampleCount = 100_000;
        const int DecileCount = 10;
        int[] counts = new int[DecileCount];
        for (int draw = 0; draw < SampleCount; draw++)
        {
            long raw = stream.NextUnitFixed64().Raw;
            for (int bucket = 0; bucket < DecileCount; bucket++)
            {
                long upperThreshold = ((bucket + 1) * (1L << 32)) / DecileCount;
                if (raw < upperThreshold)
                {
                    counts[bucket]++;
                    break;
                }
            }
        }

        int[] expected = [10172, 9851, 9901, 10116, 10038, 10028, 9962, 9992, 9996, 9944];
        Assert.Equal(expected, counts);
    }

    [Fact]
    public void NextUnitFixed64_DeterministicSample_MeanIsCloseToHalf()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream stream = service.Open(Key).Value;
        const int SampleCount = 100_000;
        long rawSum = 0;
        for (int draw = 0; draw < SampleCount; draw++)
        {
            rawSum += stream.NextUnitFixed64().Raw;
        }

        double mean = rawSum / (SampleCount * (double)(1L << 32));

        Assert.InRange(mean, 0.495, 0.505);
    }

    private static IRandomStream Restore(
        ulong s0,
        ulong s1,
        ulong s2,
        ulong s3,
        ulong drawCount = 0)
    {
        RngStateDto state = new(
            RngService.AlgorithmId,
            RngService.AlgorithmVersion,
            RngService.SeedDerivationId,
            RngService.SeedDerivationVersion,
            s0,
            s1,
            s2,
            s3,
            drawCount);
        RngService service = new(World, WorldSeed);
        Result<IRandomStream> result = service.Restore(Key, state);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"Test setup restore failed: {result.Error.Code}."));
        }

        return result.Value;
    }
}
