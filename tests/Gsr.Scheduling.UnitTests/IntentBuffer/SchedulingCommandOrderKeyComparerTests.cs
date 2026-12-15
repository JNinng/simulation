using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Scheduling.UnitTests.IntentBuffers;

public sealed class SchedulingCommandOrderKeyComparerTests
{
    [Fact]
    public void Compare_AllFieldsEqual_ReturnsZero()
    {
        CommandOrderKey first = new(10, 50, "proc.alpha", 3, 4, Id(7, 8));
        CommandOrderKey second = new(10, 50, "proc.alpha", 3, 4, Id(7, 8));

        Assert.Equal(0, SchedulingCommandOrderKeyComparer.Instance.Compare(first, second));
    }

    [Fact]
    public void Compare_TargetTickDiffers_OrdersByTargetTickBeforeLaterFields()
    {
        CommandOrderKey lower = new(9, 99, "proc.z", 9, 99, Id(9, 9));
        CommandOrderKey higher = new(10, 0, "proc.a", 0, 0, Id(0, 0));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(lower, higher) < 0);
        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(higher, lower) > 0);
    }

    [Fact]
    public void Compare_CommitPhaseDiffers_OrdersByCommitPhaseOrdinal()
    {
        CommandOrderKey lower = new(10, 49, "proc.z", 9, 99, Id(9, 9));
        CommandOrderKey higher = new(10, 50, "proc.a", 0, 0, Id(0, 0));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(lower, higher) < 0);
    }

    [Theory]
    [InlineData("I", "i")]
    [InlineData("a-b", "ab")]
    [InlineData("A", "a")]
    public void Compare_ProcessorIdDiffers_UsesOrdinalComparison(
        string lowerProcessorId,
        string higherProcessorId)
    {
        CommandOrderKey lower = new(10, 50, lowerProcessorId, 9, 99, Id(9, 9));
        CommandOrderKey higher = new(10, 50, higherProcessorId, 0, 0, Id(0, 0));

        Assert.Equal(
            Math.Sign(string.CompareOrdinal(lowerProcessorId, higherProcessorId)),
            Math.Sign(SchedulingCommandOrderKeyComparer.Instance.Compare(lower, higher)));
    }

    [Fact]
    public void Compare_NullProcessorId_OrdersBeforeNonNullProcessorId()
    {
        CommandOrderKey nullProcessor = new(10, 50, null!, 0, 0, Id(0, 0));
        CommandOrderKey namedProcessor = new(10, 50, "proc.a", 0, 0, Id(0, 0));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(nullProcessor, namedProcessor) < 0);
        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(namedProcessor, nullProcessor) > 0);
    }

    [Fact]
    public void Compare_PartitionIdDiffers_OrdersNumerically()
    {
        CommandOrderKey lowerNumber = new(10, 50, "proc.a", 2, 99, Id(9, 9));
        CommandOrderKey higherNumber = new(10, 50, "proc.a", 10, 0, Id(0, 0));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(lowerNumber, higherNumber) < 0);
    }

    [Fact]
    public void Compare_LocalSequenceDiffers_OrdersNumerically()
    {
        CommandOrderKey lowerNumber = new(10, 50, "proc.a", 0, 2, Id(9, 9));
        CommandOrderKey higherNumber = new(10, 50, "proc.a", 0, 10, Id(0, 0));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(lowerNumber, higherNumber) < 0);
    }

    [Fact]
    public void Compare_CommandIdHighDiffers_OrdersByHighThenLow()
    {
        CommandOrderKey lower = new(10, 50, "proc.a", 0, 0, Id(1, ulong.MaxValue));
        CommandOrderKey higher = new(10, 50, "proc.a", 0, 0, Id(2, 0));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(lower, higher) < 0);
    }

    [Fact]
    public void Compare_CommandIdLowDiffers_OrdersByLow()
    {
        CommandOrderKey lower = new(10, 50, "proc.a", 0, 0, Id(1, 1));
        CommandOrderKey higher = new(10, 50, "proc.a", 0, 0, Id(1, 2));

        Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(lower, higher) < 0);
    }

    [Fact]
    public void Compare_DiverseKeyPairs_MatchesAbstractionsComparerSign()
    {
        CommandOrderKey[] keys =
        {
            new(9, 50, "proc.a", 0, 0, Id(1, 1)),
            new(10, 40, "proc.a", 0, 0, Id(1, 1)),
            new(10, 50, "A", 0, 0, Id(1, 1)),
            new(10, 50, "a", 0, 0, Id(1, 1)),
            new(10, 50, "a", 1, 0, Id(1, 1)),
            new(10, 50, "a", 1, 1, Id(1, 1)),
            new(10, 50, "a", 1, 1, Id(1, 2)),
            new(10, 50, "a", 1, 1, Id(2, 0)),
            new(10, 50, null!, 0, 0, Id(1, 1)),
        };

        for (int leftIndex = 0; leftIndex < keys.Length; leftIndex++)
        {
            for (int rightIndex = 0; rightIndex < keys.Length; rightIndex++)
            {
                int expected = Gsr.Abstractions.Commands.CommandOrderKeyComparer.Instance.Compare(
                    keys[leftIndex],
                    keys[rightIndex]);
                int actual = SchedulingCommandOrderKeyComparer.Instance.Compare(
                    keys[leftIndex],
                    keys[rightIndex]);

                Assert.Equal(Math.Sign(expected), Math.Sign(actual));
            }
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void Compare_ProcessorIdsAcrossCultures_UsesOrdinalOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            CommandOrderKey upperI = new(10, 50, "I", 0, 0, Id(1, 1));
            CommandOrderKey lowerI = new(10, 50, "i", 0, 0, Id(1, 1));
            CommandOrderKey hyphenated = new(10, 50, "a-b", 0, 0, Id(1, 1));
            CommandOrderKey plain = new(10, 50, "ab", 0, 0, Id(1, 1));

            Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(upperI, lowerI) < 0);
            Assert.True(SchedulingCommandOrderKeyComparer.Instance.Compare(hyphenated, plain) < 0);
        });
    }

    [Fact]
    public void Sort_MixedKeys_ProducesGoldenContractOrder()
    {
        CommandOrderKey earlierTick = new(9, 50, "proc.zzz", 9, 99, Id(9, 9));
        CommandOrderKey earlierPhase = new(10, 40, "proc.zzz", 9, 99, Id(9, 9));
        CommandOrderKey upperProcessor = new(10, 50, "A", 9, 99, Id(9, 9));
        CommandOrderKey lowerProcessorPartitionZero = new(10, 50, "a", 0, 0, Id(0, 0));
        CommandOrderKey lowerProcessorPartitionOne = new(10, 50, "a", 1, 0, Id(0, 0));
        CommandOrderKey laterSequence = new(10, 50, "a", 1, 1, Id(0, 0));
        CommandOrderKey higherCommandHigh = new(10, 50, "a", 1, 1, Id(1, 0));
        CommandOrderKey higherCommandLow = new(10, 50, "a", 1, 1, Id(1, 1));
        CommandOrderKey[] actual =
        {
            higherCommandLow,
            higherCommandHigh,
            laterSequence,
            lowerProcessorPartitionOne,
            lowerProcessorPartitionZero,
            upperProcessor,
            earlierPhase,
            earlierTick,
        };

        Array.Sort(actual, SchedulingCommandOrderKeyComparer.Instance);

        Assert.Equal(
            new[]
            {
                earlierTick,
                earlierPhase,
                upperProcessor,
                lowerProcessorPartitionZero,
                lowerProcessorPartitionOne,
                laterSequence,
                higherCommandHigh,
                higherCommandLow,
            },
            actual);
    }

    [Fact]
    public void Sort_EveryPermutation_ProducesIdenticalGoldenOrder()
    {
        CommandOrderKey[] baseline =
        {
            new(10, 50, "proc.b", 0, 0, Id(1, 4)),
            new(10, 50, "proc.a", 1, 0, Id(1, 3)),
            new(10, 50, "proc.a", 0, 1, Id(1, 2)),
            new(9, 40, "proc.z", 9, 9, Id(1, 1)),
        };
        CommandOrderKey[] expected =
        {
            baseline[3],
            baseline[2],
            baseline[1],
            baseline[0],
        };
        List<CommandOrderKey[]> permutations = new();
        BuildPermutations(baseline, 0, permutations);

        Assert.Equal(24, permutations.Count);
        foreach (CommandOrderKey[] permutation in permutations)
        {
            CommandOrderKey[] candidate = (CommandOrderKey[])permutation.Clone();
            Array.Sort(candidate, SchedulingCommandOrderKeyComparer.Instance);
            Assert.Equal(expected, candidate);
        }
    }

    private static CommandId Id(ulong high, ulong low)
    {
        return new CommandId(new StableId(high, low));
    }

    private static void BuildPermutations(
        CommandOrderKey[] keys,
        int startIndex,
        List<CommandOrderKey[]> destination)
    {
        if (startIndex == keys.Length)
        {
            destination.Add((CommandOrderKey[])keys.Clone());
            return;
        }

        for (int index = startIndex; index < keys.Length; index++)
        {
            (keys[startIndex], keys[index]) = (keys[index], keys[startIndex]);
            BuildPermutations(keys, startIndex + 1, destination);
            (keys[startIndex], keys[index]) = (keys[index], keys[startIndex]);
        }
    }

    private static void RunWithCulture(string cultureName, Action action)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo culture = new(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }
}
