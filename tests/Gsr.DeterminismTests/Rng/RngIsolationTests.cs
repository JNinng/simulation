using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.DeterminismTests.Rng;

public sealed class RngIsolationTests
{
    private static readonly WorldId World = new(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);
    private static readonly StableId Owner = new(0x1111222233334444UL, 0x5555666677778888UL);
    private static readonly RngStreamKey Key = new(World, Owner, "combat.hit-roll", 1);
    private const ulong WorldSeed = 0x0123456789ABCDEFUL;

    [Fact]
    public void Open_DifferentWorldsWithSameSeed_KeepsStreamsIsolated()
    {
        WorldId otherWorld = new(World.High + 1, World.Low);
        RngStreamKey otherKey = Key with { WorldId = otherWorld };
        RngService firstService = new(World, WorldSeed);
        RngService secondService = new(otherWorld, WorldSeed);
        IRandomStream first = firstService.Open(Key).Value;
        IRandomStream second = secondService.Open(otherKey).Value;

        RngStateDto firstBefore = first.Capture();
        RngStateDto secondBefore = second.Capture();
        second.NextUInt64();
        second.NextInt32(10);
        second.NextUnitFixed64();

        Assert.NotEqual(firstBefore, secondBefore);
        Assert.Equal(firstBefore, first.Capture());
        Assert.Equal(0x64A3D1F331096699UL, first.NextUInt64());
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("stream-name")]
    [InlineData("stream-version")]
    public void Open_DifferentKeyComponent_ProducesDistinctStreamState(string changedComponent)
    {
        RngStreamKey otherKey = changedComponent switch
        {
            "owner" => Key with { OwnerId = new StableId(Owner.High + 1, Owner.Low) },
            "stream-name" => Key with { StreamName = "combat.hit-roll.alt" },
            "stream-version" => Key with { StreamVersion = Key.StreamVersion + 1 },
            _ => throw new InvalidOperationException("Unknown component '" + changedComponent + "'."),
        };
        RngService service = new(World, WorldSeed);

        IRandomStream first = service.Open(Key).Value;
        IRandomStream second = service.Open(otherKey).Value;

        Assert.NotSame(first, second);
        Assert.NotEqual(first.Capture(), second.Capture());
    }

    [Fact]
    public void Open_DifferentWorldSeed_ProducesDistinctStreamState()
    {
        RngService firstService = new(World, WorldSeed);
        RngService secondService = new(World, WorldSeed + 1);

        IRandomStream first = firstService.Open(Key).Value;
        IRandomStream second = secondService.Open(Key).Value;

        Assert.NotEqual(first.Capture(), second.Capture());
    }

    [Fact]
    public void Open_SameKeyTwice_ReturnsSameLaneAndContinuesState()
    {
        RngService service = new(World, WorldSeed);
        IRandomStream first = service.Open(Key).Value;
        Assert.Equal(0x64A3D1F331096699UL, first.NextUInt64());

        Result<IRandomStream> secondResult = service.Open(Key);

        Assert.True(secondResult.IsSuccess);
        IRandomStream second = secondResult.Value;
        Assert.Same(first, second);
        Assert.Equal(1UL, second.DrawCount);
        Assert.Equal(first.Capture(), second.Capture());
        Assert.Equal(0x926A3079FDDE8800UL, second.NextUInt64());
        Assert.Equal(2UL, first.DrawCount);
    }

    [Fact]
    public void Open_ConcurrentSameKey_ReturnsSingleLaneInstance()
    {
        const int OpenCount = 64;
        RngService service = new(World, WorldSeed);
        Result<IRandomStream>[] results = new Result<IRandomStream>[OpenCount];

        Parallel.For(0, OpenCount, index => results[index] = service.Open(Key));

        Assert.All(results, static result => Assert.True(result.IsSuccess));
        IRandomStream expected = results[0].Value;
        Assert.All(results, result => Assert.Same(expected, result.Value));
    }

    [Fact]
    public void Open_ConcurrentDistinctKeys_ReturnsDistinctInstancesAndStates()
    {
        const int KeyCount = 32;
        RngService service = new(World, WorldSeed);
        Result<IRandomStream>[] results = new Result<IRandomStream>[KeyCount];

        Parallel.For(0, KeyCount, index =>
        {
            StableId owner = new(Owner.High, Owner.Low + (ulong)index);
            RngStreamKey key = new(World, owner, "stream.concurrent", 1);
            results[index] = service.Open(key);
        });

        Assert.All(results, static result => Assert.True(result.IsSuccess));
        int distinctInstances = results.Select(static result => result.Value).Distinct().Count();
        int distinctStates = results
            .Select(static result => result.Value.Capture())
            .Distinct()
            .Count();
        Assert.Equal(KeyCount, distinctInstances);
        Assert.Equal(KeyCount, distinctStates);
    }

    [Fact]
    public void Draw_InterleavedAcrossStreams_EachSequenceMatchesIsolatedBaseline()
    {
        RngStreamKey[] keys =
        [
            new(World, Owner, "stream.a", 1),
            new(World, Owner, "stream.b", 1),
            new(World, Owner, "stream.c", 1),
        ];
        const int DrawsPerStream = 24;
        int[][] orders =
        [
            [1, 0, 2],
            [2, 1, 0],
            [0, 2, 1],
        ];

        ulong[][] baseline = new ulong[keys.Length][];
        ulong[] baselineDrawCounts = new ulong[keys.Length];
        RngService baselineService = new(World, WorldSeed);
        for (int streamIndex = 0; streamIndex < keys.Length; streamIndex++)
        {
            IRandomStream stream = baselineService.Open(keys[streamIndex]).Value;
            ulong[] values = new ulong[DrawsPerStream];
            for (int draw = 0; draw < DrawsPerStream; draw++)
            {
                values[draw] = DrawValue(stream, draw);
            }

            baseline[streamIndex] = values;
            baselineDrawCounts[streamIndex] = stream.DrawCount;
        }

        RngService interleavedService = new(World, WorldSeed);
        IRandomStream[] interleavedStreams = new IRandomStream[keys.Length];
        for (int streamIndex = 0; streamIndex < keys.Length; streamIndex++)
        {
            interleavedStreams[streamIndex] = interleavedService.Open(keys[streamIndex]).Value;
        }

        ulong[][] actual = new ulong[keys.Length][];
        for (int streamIndex = 0; streamIndex < keys.Length; streamIndex++)
        {
            actual[streamIndex] = new ulong[DrawsPerStream];
        }

        for (int draw = 0; draw < DrawsPerStream; draw++)
        {
            int[] order = orders[draw % orders.Length];
            for (int position = 0; position < order.Length; position++)
            {
                int streamIndex = order[position];
                actual[streamIndex][draw] = DrawValue(interleavedStreams[streamIndex], draw);
            }
        }

        for (int streamIndex = 0; streamIndex < keys.Length; streamIndex++)
        {
            Assert.Equal(baseline[streamIndex], actual[streamIndex]);
            Assert.Equal(baselineDrawCounts[streamIndex], interleavedStreams[streamIndex].DrawCount);
        }
    }

    [Fact]
    public void Draw_ParallelOwnedStreams_MatchesSequentialResults()
    {
        const int StreamCount = 4;
        const int DrawsPerStream = 128;
        RngStreamKey[] keys = new RngStreamKey[StreamCount];
        for (int index = 0; index < StreamCount; index++)
        {
            keys[index] = new RngStreamKey(World, Owner, "parallel." + index, 1);
        }

        ulong[][] sequential = DrawOwnedStreams(keys, DrawsPerStream);

        RngService sharedService = new(World, WorldSeed);
        ulong[][] parallel = new ulong[StreamCount][];
        Parallel.For(0, StreamCount, workerIndex =>
        {
            Result<IRandomStream> openResult = sharedService.Open(keys[workerIndex]);
            Assert.True(openResult.IsSuccess);
            ulong[] values = new ulong[DrawsPerStream];
            for (int draw = 0; draw < DrawsPerStream; draw++)
            {
                values[draw] = openResult.Value.NextUInt64();
            }

            parallel[workerIndex] = values;
        });

        for (int index = 0; index < StreamCount; index++)
        {
            Assert.Equal(sequential[index], parallel[index]);
        }
    }

    private static ulong[][] DrawOwnedStreams(RngStreamKey[] keys, int drawsPerStream)
    {
        RngService service = new(World, WorldSeed);
        ulong[][] results = new ulong[keys.Length][];
        for (int index = 0; index < keys.Length; index++)
        {
            IRandomStream stream = service.Open(keys[index]).Value;
            ulong[] values = new ulong[drawsPerStream];
            for (int draw = 0; draw < drawsPerStream; draw++)
            {
                values[draw] = stream.NextUInt64();
            }

            results[index] = values;
        }

        return results;
    }

    private static ulong DrawValue(IRandomStream stream, int drawIndex)
        => (drawIndex % 3) switch
        {
            0 => stream.NextUInt64(),
            1 => (ulong)stream.NextInt32(17),
            _ => (ulong)stream.NextUnitFixed64().Raw,
        };
}
