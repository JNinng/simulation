using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Runtime.UnitTests.Commands;

public sealed class TickWindowCommandIdempotencyCacheTests
{
    private const long Tick = 5;

    private static readonly CausalityId Causality = new(new StableId(90, 1));

    [Fact]
    public void TryGet_AfterStoreInSameTick_ReturnsStoredResultByCommandId()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(1), Key("unrelated"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(stored, result);
    }

    [Fact]
    public void TryGet_AfterStoreInSameTick_ReturnsStoredResultByIdempotencyKey()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(99), Key("key-1"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(stored, result);
    }

    [Fact]
    public void TryGet_StoredResultWithEvents_ReturnsOriginalInstance()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7, new[] { Event(20) });
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(1), Key("unrelated"), out CommandResult? result);

        Assert.True(found);
        Assert.Same(stored, result);
    }

    [Fact]
    public void TryGet_StoredResultWithReason_ReturnsOriginalInstance()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7, reason: "accepted with a note");
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(1), Key("unrelated"), out CommandResult? result);

        Assert.True(found);
        Assert.Same(stored, result);
    }

    [Fact]
    public void TryGet_StoredResultWithOwnEmptyEventList_ReturnsOriginalInstance()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7, new EventEnvelope[0]);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(1), Key("unrelated"), out CommandResult? result);

        Assert.True(found);
        Assert.Same(stored, result);
    }

    [Fact]
    public void TryGet_StoredResultWithNullEvents_ReturnsOriginalInstance()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = new(Id(1), true, ErrorCode.None, null, 7, null!);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(1), Key("unrelated"), out CommandResult? result);

        Assert.True(found);
        Assert.Same(stored, result);
    }

    [Fact]
    public void TryGet_UnknownCommandIdAndKey_ReturnsFalse()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));

        bool found = cache.TryGet(Id(2), Key("key-2"), out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void EvictExpired_NextTickWithDefaultWindow_ReleasesResultForCommandId()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));

        cache.EvictExpired(Tick + 1);
        bool found = cache.TryGet(Id(1), Key("other"), out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void EvictExpired_NextTickWithDefaultWindow_ReleasesResultForIdempotencyKey()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));

        cache.EvictExpired(Tick + 1);
        bool found = cache.TryGet(Id(99), Key("key-1"), out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void EvictExpired_SameTickReportedAgain_KeepsResult()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        cache.EvictExpired(Tick);
        bool found = cache.TryGet(Id(1), Key("key-1"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(stored, result);
    }

    [Fact]
    public void EvictExpired_LastTickInsideThreeTickWindow_KeepsResult()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 3);
        CommandResult stored = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), stored);

        cache.EvictExpired(Tick + 2);
        bool found = cache.TryGet(Id(1), Key("key-1"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(stored, result);
    }

    [Fact]
    public void EvictExpired_FirstTickOutsideThreeTickWindow_ReleasesResult()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 3);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));

        cache.EvictExpired(Tick + 3);
        bool found = cache.TryGet(Id(1), Key("key-1"), out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void EvictExpired_WindowMovesPastOldestTick_ReleasesOnlyResultsOutsideWindow()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 3);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));
        cache.EvictExpired(Tick + 1);
        cache.Store(Id(2), Key("key-2"), Accepted(Id(2), 8));

        cache.EvictExpired(Tick + 3);
        bool firstFound = cache.TryGet(Id(1), Key("key-1"), out CommandResult? firstResult);
        bool secondFound = cache.TryGet(Id(2), Key("key-2"), out CommandResult? secondResult);

        Assert.False(firstFound);
        Assert.Null(firstResult);
        Assert.True(secondFound);
    }

    [Fact]
    public void EvictExpired_EarlierTickThanReported_StartsWindowOverEmpty()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 3);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));

        cache.EvictExpired(Tick - 1);
        bool found = cache.TryGet(Id(1), Key("key-1"), out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void TryGet_CommandIdAndKeyOfDifferentStoredCommands_ReturnsCommandIdMatch()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult first = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), first);
        cache.Store(Id(2), Key("key-2"), Accepted(Id(2), 8));

        bool found = cache.TryGet(Id(1), Key("key-2"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(first, result);
    }

    [Fact]
    public void TryGet_CommandIdAndKeyStoredInDifferentTicks_ReturnsCommandIdMatch()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 2);
        CommandResult first = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), first);
        cache.EvictExpired(Tick + 1);
        cache.Store(Id(2), Key("key-2"), Accepted(Id(2), 8));

        bool found = cache.TryGet(Id(1), Key("key-2"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(first, result);
    }

    [Fact]
    public void TryGet_KeyStoredInPreviousTickInsideWindow_ReturnsStoredResult()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 2);
        CommandResult first = Accepted(Id(1), 7);
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("key-1"), first);
        cache.EvictExpired(Tick + 1);
        cache.Store(Id(2), Key("key-2"), Accepted(Id(2), 8));

        bool found = cache.TryGet(Id(99), Key("key-1"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(first, result);
    }

    [Fact]
    public void TryGet_KeyStoredAgainAfterWindowPassed_ReturnsLatestResult()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("shared"), Accepted(Id(1), 7));
        cache.EvictExpired(Tick + 1);
        cache.Store(Id(2), Key("shared"), Accepted(Id(2), 8));

        bool found = cache.TryGet(Id(99), Key("shared"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(Id(2), result!.CommandId);
    }

    [Fact]
    public void TryGet_StoredEmptyKey_ReturnsStoredResult()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key(string.Empty), Accepted(Id(1), 7));

        bool found = cache.TryGet(Id(99), Key(string.Empty), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(Id(1), result!.CommandId);
    }

    [Fact]
    public void TryGet_AmongTwoThousandStoredKeys_FindsEveryStoredKey()
    {
        TickWindowCommandIdempotencyCache cache = StoreTwoThousandKeys();

        Assert.All(
            Enumerable.Range(0, TwoThousand),
            index => Assert.True(cache.TryGet(Id(999_999), Key(BuildKey(index)), out CommandResult? _)));
    }

    [Fact]
    public void TryGet_AmongTwoThousandStoredKeys_ReturnsEachKeysOwnResult()
    {
        TickWindowCommandIdempotencyCache cache = StoreTwoThousandKeys();
        CommandId[] found = new CommandId[TwoThousand];
        for (int index = 0; index < TwoThousand; index++)
        {
            cache.TryGet(Id(999_999), Key(BuildKey(index)), out CommandResult? result);
            found[index] = result!.CommandId;
        }

        Assert.Equal(Enumerable.Range(0, TwoThousand).Select(index => Id((ulong)index)), found);
    }

    [Fact]
    public void TryGet_KeyDifferingFromStoredKeyOnlyInLastCharacter_ReturnsFalse()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        cache.Store(Id(1), Key("rule-batch:0000000000001000:0000000000002711:1"), Accepted(Id(1), 7));

        bool found = cache.TryGet(
            Id(999_999),
            Key("rule-batch:0000000000001000:0000000000002711:2"),
            out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void Store_BeforeAnyTickReported_KeepsResultMatchable()
    {
        TickWindowCommandIdempotencyCache cache = new();
        CommandResult stored = Accepted(Id(1), 7);
        cache.Store(Id(1), Key("key-1"), stored);

        bool found = cache.TryGet(Id(1), Key("key-1"), out CommandResult? result);

        Assert.True(found);
        Assert.Equal(stored, result);
    }

    [Fact]
    public void EvictExpired_FirstTickReportedAfterUnreportedStore_ReleasesResult()
    {
        TickWindowCommandIdempotencyCache cache = new(retentionTicks: 3);
        cache.Store(Id(1), Key("key-1"), Accepted(Id(1), 7));

        cache.EvictExpired(Tick);
        bool found = cache.TryGet(Id(1), Key("key-1"), out CommandResult? result);

        Assert.False(found);
        Assert.Null(result);
    }

    [Fact]
    public void Store_NullResult_ThrowsArgumentNullException()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);

        Assert.Throws<ArgumentNullException>(() => cache.Store(Id(1), Key("key-1"), null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TickWindowCommandIdempotencyCache_NonPositiveRetentionTicks_ThrowsArgumentOutOfRangeException(
        int retentionTicks)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TickWindowCommandIdempotencyCache(retentionTicks));
    }

    private const int TwoThousand = 2_000;

    private static TickWindowCommandIdempotencyCache StoreTwoThousandKeys()
    {
        TickWindowCommandIdempotencyCache cache = new();
        cache.EvictExpired(Tick);
        for (int index = 0; index < TwoThousand; index++)
        {
            cache.Store(Id((ulong)index), Key(BuildKey(index)), Accepted(Id((ulong)index), index));
        }

        return cache;
    }

    // Keys share a prefix and cover every length class with a long one every hundredth, so the key index and arena
    // grow several times.
    private static string BuildKey(int index)
    {
        return "rule-batch:0000000000001000:" + index.ToString("D8", CultureInfo.InvariantCulture) +
            new string('x', index % 5) +
            (index % 100 == 0 ? new string('y', 200) : string.Empty);
    }

    private static CommandId Id(ulong low) => new(new StableId(1, low));

    private static IdempotencyKey Key(string value) => new(value);

    private static EventEnvelope Event(ulong low)
    {
        return new EventEnvelope(
            new EventId(new StableId(2, low)),
            new EventTypeId("gsr.test.event"),
            new WorldId(10, 20),
            Tick,
            new TimeDomainId("gsr.time.game"),
            0,
            null,
            Causality,
            null,
            0,
            (uint)low,
            new SchemaId("gsr.test.event"),
            1,
            Array.Empty<byte>());
    }

    private static CommandResult Accepted(
        CommandId commandId,
        long newVersion,
        IReadOnlyList<EventEnvelope>? events = null,
        string? reason = null)
    {
        return new CommandResult(
            commandId,
            true,
            ErrorCode.None,
            reason,
            newVersion,
            events ?? Array.Empty<EventEnvelope>());
    }
}
