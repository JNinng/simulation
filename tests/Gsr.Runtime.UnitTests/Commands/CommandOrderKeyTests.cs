using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Xunit;

namespace Gsr.Runtime.UnitTests.Commands;

public sealed class CommandOrderKeyTests
{
    [Fact]
    public void CommandOrderKey_Construction_PreservesAllFields()
    {
        CommandId commandId = Id(7, 8);

        CommandOrderKey key = new(10, 50, "proc.alpha", 3, 4, commandId);

        Assert.Equal(10, key.TargetTick);
        Assert.Equal(50, key.CommitPhaseOrdinal);
        Assert.Equal("proc.alpha", key.ProcessorId);
        Assert.Equal(3, key.PartitionId);
        Assert.Equal(4, key.LocalSequence);
        Assert.Equal(commandId, key.CommandId);
    }

    [Fact]
    public void CommandOrderKey_CompareTo_AllFieldsEqual_ReturnsZero()
    {
        CommandOrderKey first = new(10, 50, "proc.alpha", 3, 4, Id(7, 8));
        CommandOrderKey second = new(10, 50, "proc.alpha", 3, 4, Id(7, 8));

        Assert.Equal(0, first.CompareTo(second));
    }

    [Fact]
    public void CommandOrderKey_CompareTo_TargetTickDiffers_OrdersByTargetTick()
    {
        CommandOrderKey lower = new(9, 99, "proc.z", 9, 99, Id(9, 9));
        CommandOrderKey higher = new(10, 0, "proc.a", 0, 0, Id(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void CommandOrderKey_CompareTo_CommitPhaseDiffers_OrdersByCommitPhase()
    {
        CommandOrderKey lower = new(10, 49, "proc.z", 9, 99, Id(9, 9));
        CommandOrderKey higher = new(10, 50, "proc.a", 0, 0, Id(0, 0));

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Theory]
    [InlineData("I", "i")]
    [InlineData("a-b", "ab")]
    [InlineData("A", "a")]
    public void CommandOrderKey_CompareTo_ProcessorIdDiffers_UsesOrdinalComparison(
        string lowerProcessorId,
        string higherProcessorId)
    {
        CommandOrderKey lower = new(10, 50, lowerProcessorId, 9, 99, Id(9, 9));
        CommandOrderKey higher = new(10, 50, higherProcessorId, 0, 0, Id(0, 0));

        Assert.Equal(
            Math.Sign(string.CompareOrdinal(lowerProcessorId, higherProcessorId)),
            Math.Sign(lower.CompareTo(higher)));
    }

    [Fact]
    public void CommandOrderKey_CompareTo_NullProcessorId_OrdersBeforeNonNullProcessorId()
    {
        CommandOrderKey nullProcessor = new(10, 50, null!, 0, 0, Id(0, 0));
        CommandOrderKey namedProcessor = new(10, 50, "proc.a", 0, 0, Id(0, 0));

        Assert.True(nullProcessor.CompareTo(namedProcessor) < 0);
        Assert.True(namedProcessor.CompareTo(nullProcessor) > 0);
    }

    [Fact]
    public void CommandOrderKey_CompareTo_BothProcessorIdsNull_ReturnsZero()
    {
        CommandOrderKey first = new(10, 50, null!, 0, 0, Id(1, 1));
        CommandOrderKey second = new(10, 50, null!, 0, 0, Id(1, 1));

        Assert.Equal(0, first.CompareTo(second));
    }

    [Fact]
    public void CommandOrderKey_CompareTo_PartitionIdDiffers_OrdersNumerically()
    {
        CommandOrderKey lowerNumber = new(10, 50, "proc.a", 2, 99, Id(9, 9));
        CommandOrderKey higherNumber = new(10, 50, "proc.a", 10, 0, Id(0, 0));

        Assert.True(lowerNumber.CompareTo(higherNumber) < 0);
    }

    [Fact]
    public void CommandOrderKey_CompareTo_LocalSequenceDiffers_OrdersNumerically()
    {
        CommandOrderKey lowerNumber = new(10, 50, "proc.a", 0, 2, Id(9, 9));
        CommandOrderKey higherNumber = new(10, 50, "proc.a", 0, 10, Id(0, 0));

        Assert.True(lowerNumber.CompareTo(higherNumber) < 0);
    }

    [Fact]
    public void CommandOrderKey_CompareTo_CommandIdHighDiffers_OrdersByHigh()
    {
        CommandOrderKey lower = new(10, 50, "proc.a", 0, 0, Id(1, ulong.MaxValue));
        CommandOrderKey higher = new(10, 50, "proc.a", 0, 0, Id(2, 0));

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CommandOrderKey_CompareTo_CommandIdLowDiffers_OrdersByLow()
    {
        CommandOrderKey lower = new(10, 50, "proc.a", 0, 0, Id(1, 1));
        CommandOrderKey higher = new(10, 50, "proc.a", 0, 0, Id(1, 2));

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CommandOrderKey_Sort_MixedKeys_UsesGoldenContractOrder()
    {
        CommandOrderKey earlierTick = new(9, 50, "proc.zzz", 9, 99, Id(9, 9));
        CommandOrderKey earlierPhase = new(10, 40, "proc.zzz", 9, 99, Id(9, 9));
        CommandOrderKey upperProcessor = new(10, 50, "A", 9, 99, Id(9, 9));
        CommandOrderKey lowerProcessorPartitionZero = new(10, 50, "a", 0, 0, Id(0, 0));
        CommandOrderKey lowerProcessorPartitionOne = new(10, 50, "a", 1, 0, Id(0, 0));
        CommandOrderKey laterSequence = new(10, 50, "a", 1, 1, Id(0, 0));
        CommandOrderKey higherCommandHigh = new(10, 50, "a", 1, 1, Id(1, 0));
        CommandOrderKey higherCommandLow = new(10, 50, "a", 1, 1, Id(1, 1));
        List<CommandOrderKey> actual = new()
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

        actual.Sort(CommandOrderKeyComparer.Instance);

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
            actual.ToArray());
    }

    [Fact]
    public void CommandOrderKeyComparer_Compare_SameKey_ReturnsZero()
    {
        CommandOrderKey key = new(10, 50, "proc.a", 0, 0, Id(1, 1));

        Assert.Equal(0, CommandOrderKeyComparer.Instance.Compare(key, key));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void CommandOrderKeyComparer_Compare_AcrossCultures_UsesOrdinalProcessorOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            CommandOrderKey upperI = new(10, 50, "I", 0, 0, Id(1, 1));
            CommandOrderKey lowerI = new(10, 50, "i", 0, 0, Id(1, 1));
            CommandOrderKey hyphenated = new(10, 50, "a-b", 0, 0, Id(1, 1));
            CommandOrderKey plain = new(10, 50, "ab", 0, 0, Id(1, 1));

            Assert.True(CommandOrderKeyComparer.Instance.Compare(upperI, lowerI) < 0);
            Assert.True(CommandOrderKeyComparer.Instance.Compare(hyphenated, plain) < 0);
        });
    }

    [Fact]
    public void CommandId_IsEmpty_DefaultValue_ReturnsTrue()
    {
        CommandId id = default;

        Assert.True(id.IsEmpty);
    }

    [Fact]
    public void CommandId_CompareTo_HighThenLow_OrdersNumerically()
    {
        CommandId lower = Id(1, ulong.MaxValue);
        CommandId higherHigh = Id(2, 0);
        CommandId higherLow = Id(1, 0);

        Assert.True(lower.CompareTo(higherHigh) < 0);
        Assert.True(higherLow.CompareTo(lower) < 0);
        Assert.Equal(0, lower.CompareTo(Id(1, ulong.MaxValue)));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    public void IdempotencyKey_CompareTo_AcrossCultures_UsesOrdinalOrder(string cultureName)
    {
        RunWithCulture(cultureName, () =>
        {
            IdempotencyKey upperI = new("I");
            IdempotencyKey lowerI = new("i");

            Assert.True(upperI.CompareTo(lowerI) < 0);
        });
    }

    private static CommandId Id(ulong high, ulong low) => new(new StableId(high, low));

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
