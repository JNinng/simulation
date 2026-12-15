using System.Globalization;
using System.Runtime.InteropServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Time.UnitTests.Timers;

public sealed class TimerSnapshotAndScaleTests
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId WeatherDomain = new("gsr.time.weather");
    private static readonly TimerKindId KindId = new("gsr.test.timer");
    private static readonly SchemaId PayloadSchema = new("gsr.test.timer.payload");
    private static readonly WorldId World = new(7, 8);
    private static readonly ObjectKindId OwnerKind = ObjectKindId.Create("gsr.test.owner").Value;

    [Fact]
    public void PopDue_ReturnedPayloadMutation_DoesNotAffectNextOccurrence()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp,
            payload: [1, 2, 3])).IsSuccess);
        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, 0, 1);
        Assert.Single(first);
        Assert.True(MemoryMarshal.TryGetArray(first[0].Payload, out ArraySegment<byte> segment));
        Assert.NotNull(segment.Array);
        segment.Array![0] = 99;

        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, 5, 1);

        Assert.Single(second);
        Assert.Equal(new byte[] { 1, 2, 3 }, second[0].Payload.ToArray());
    }

    [Fact]
    public void ExportSnapshot_MutatingReturnedPayload_DoesNotAffectService()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            payload: [7, 8])).IsSuccess);

        Result<TimerSnapshot> exported = service.ExportSnapshot();
        Assert.True(exported.IsSuccess);
        Assert.Single(exported.Value.Timers);
        Assert.True(MemoryMarshal.TryGetArray(exported.Value.Timers[0].Payload, out ArraySegment<byte> segment));
        Assert.NotNull(segment.Array);
        segment.Array![0] = 42;

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 5, 1);
        Assert.Single(due);
        Assert.Equal(new byte[] { 7, 8 }, due[0].Payload.ToArray());
    }

    [Fact]
    public void RestoreSnapshot_MutatingSourcePayload_DoesNotAffectRestoredService()
    {
        TimerService source = CreateService();
        Assert.True(source.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            payload: [7, 8])).IsSuccess);
        TimerSnapshot snapshot = source.ExportSnapshot().Value;
        TimerService restored = TimerService.RestoreSnapshot(snapshot).Value;

        Assert.True(MemoryMarshal.TryGetArray(snapshot.Timers[0].Payload, out ArraySegment<byte> segment));
        Assert.NotNull(segment.Array);
        segment.Array![1] = 99;

        IReadOnlyList<TimerRecord> due = restored.PopDue(GameDomain, 5, 1);
        Assert.Single(due);
        Assert.Equal(new byte[] { 7, 8 }, due[0].Payload.ToArray());
    }

    [Fact]
    public void ExportSnapshot_RestoreSnapshot_ContinuesSamePopDueBehavior()
    {
        TimerService original = new();
        Assert.True(original.RegisterTimerKind(
            new TimerKindDescriptor(KindId, OwnerMissingPolicy.Keep)).IsSuccess);
        ObjectRef owner = Owner();
        Assert.True(original.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp,
            sequence: 0,
            payload: [1])).IsSuccess);
        Assert.True(original.Schedule(CreateRecord(
            TimerId(2),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Coalesce,
            sequence: 1,
            payload: [2])).IsSuccess);
        Assert.True(original.Schedule(CreateRecord(
            TimerId(3),
            dueUnits: 10,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Skip,
            sequence: 2,
            payload: [3])).IsSuccess);
        Assert.True(original.Schedule(CreateRecord(
            TimerId(4),
            dueUnits: 5,
            repeat: TimerRepeatPolicy.FixedDelay,
            periodUnits: 7,
            sequence: 3,
            payload: [4])).IsSuccess);
        Assert.True(original.Schedule(CreateRecord(
            TimerId(6),
            dueUnits: 100,
            sequence: 9)).IsSuccess);
        Assert.True(original.Schedule(CreateRecord(
            TimerId(7),
            dueUnits: 3,
            owner: owner,
            pauseWithOwner: true,
            sequence: 0,
            payload: [7])).IsSuccess);
        Assert.True(original.Schedule(CreateRecord(
            TimerId(8),
            dueUnits: 1,
            domain: WeatherDomain,
            sequence: 0,
            payload: [8])).IsSuccess);
        Assert.True(original.Cancel(TimerId(6)).IsSuccess);
        Assert.True(original.SetOwnerPaused(owner, true).IsSuccess);
        Assert.True(original.SetDomainPaused(WeatherDomain, true).IsSuccess);
        IReadOnlyList<TimerRecord> beforeSnapshot = original.PopDue(GameDomain, 12, 2);
        Assert.Equal(new[] { 0L, 0L }, beforeSnapshot.Select(record => record.DueUnits).ToArray());

        Result<TimerSnapshot> exported = original.ExportSnapshot();
        Assert.True(exported.IsSuccess);
        TimerSnapshot snapshot = exported.Value;
        Assert.Equal(6, snapshot.Timers.Count);
        Assert.Equal(7, snapshot.SeenTimerIds.Count);
        Assert.Single(snapshot.PausedOwners);
        Assert.Equal(owner, snapshot.PausedOwners[0]);
        Assert.Single(snapshot.PausedDomains);
        Assert.Equal(WeatherDomain, snapshot.PausedDomains[0]);
        Assert.Contains(snapshot.SeenTimerIds, id => id == TimerId(6));

        Result<TimerService> restoredResult = TimerService.RestoreSnapshot(snapshot);
        Assert.True(restoredResult.IsSuccess);
        TimerService restored = restoredResult.Value;

        List<IReadOnlyList<TimerRecord>> originalSteps = RunContinuationScript(original, owner);
        List<IReadOnlyList<TimerRecord>> restoredSteps = RunContinuationScript(restored, owner);

        Assert.Equal(new[] { 3, 0, 1, 5, 3 }, originalSteps.Select(step => step.Count).ToArray());
        Assert.Equal(new[] { 5L, 5L, 10L }, originalSteps[0].Select(record => record.DueUnits).ToArray());
        Assert.Equal(new[] { 3L, 15L, 15L, 19L, 20L }, originalSteps[3].Select(record => record.DueUnits).ToArray());
        Assert.Equal(new[] { 25L, 25L, 30L }, originalSteps[4].Select(record => record.DueUnits).ToArray());
        for (int index = 0; index < originalSteps.Count; index++)
        {
            Assert.Equal(Describe(originalSteps[index]), Describe(restoredSteps[index]));
        }

        Assert.Equal(
            DescribeSnapshot(original.ExportSnapshot().Value),
            DescribeSnapshot(restored.ExportSnapshot().Value));
    }

    [Fact]
    public void ExportSnapshot_ListsAreSortedDeterministically()
    {
        TimerService service = new();
        Assert.True(service.RegisterTimerKind(
            new TimerKindDescriptor(new TimerKindId("gsr.test.z"), OwnerMissingPolicy.Keep)).IsSuccess);
        Assert.True(service.RegisterTimerKind(
            new TimerKindDescriptor(new TimerKindId("gsr.test.a"), OwnerMissingPolicy.Remove)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(2),
            dueUnits: 10,
            domain: WeatherDomain,
            sequence: 1,
            kind: new TimerKindId("gsr.test.a"))).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 10,
            domain: GameDomain,
            sequence: 2,
            kind: new TimerKindId("gsr.test.z"))).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(3),
            dueUnits: 5,
            domain: GameDomain,
            sequence: 9,
            kind: new TimerKindId("gsr.test.z"))).IsSuccess);
        Assert.True(service.Cancel(TimerId(2)).IsSuccess);

        TimerSnapshot snapshot = service.ExportSnapshot().Value;

        Assert.Equal(new[] { "gsr.test.a", "gsr.test.z" }, snapshot.TimerKinds.Select(kind => kind.Kind.Value).ToArray());
        Assert.Equal(new[] { TimerId(1), TimerId(2), TimerId(3) }, snapshot.SeenTimerIds.ToArray());
        Assert.Equal(new[] { TimerId(3), TimerId(1) }, snapshot.Timers.Select(timer => timer.Id).ToArray());
    }

    [Fact]
    public void RestoreSnapshot_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<TimerService> result = TimerService.RestoreSnapshot(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RestoreSnapshot_NullCollection_ReturnsCorruptData(int scenario)
    {
        TimerSnapshot snapshot = scenario switch
        {
            0 => EmptySnapshot() with { Timers = null! },
            1 => EmptySnapshot() with { SeenTimerIds = null! },
            2 => EmptySnapshot() with { TimerKinds = null! },
            3 => EmptySnapshot() with { PausedOwners = null! },
            4 => EmptySnapshot() with { PausedDomains = null! },
            _ => throw new InvalidOperationException("Unknown null collection scenario."),
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_NullTimerKindDescriptor_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            TimerKinds = new TimerKindDescriptor[] { null! },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_EmptyTimerKindIdentifier_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            TimerKinds = new[] { new TimerKindDescriptor(new TimerKindId(" "), OwnerMissingPolicy.Remove) },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_UndefinedOwnerMissingPolicy_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            TimerKinds = new[] { new TimerKindDescriptor(KindId, (OwnerMissingPolicy)0) },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_DuplicateTimerKindDescriptor_ReturnsCorruptData()
    {
        TimerKindDescriptor descriptor = new(KindId, OwnerMissingPolicy.Remove);
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            TimerKinds = new[] { descriptor, descriptor },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_EmptySeenTimerId_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            SeenTimerIds = new[] { default(TimerId) },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_DuplicateSeenTimerId_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            SeenTimerIds = new[] { TimerId(1), TimerId(1) },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_ActiveTimerMissingFromSeenIds_ReturnsCorruptData()
    {
        TimerRecord timer = CreateRecord(TimerId(1));
        TimerSnapshot snapshot = SnapshotWithTimer(timer) with
        {
            SeenTimerIds = Array.Empty<TimerId>(),
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_DuplicateActiveTimer_ReturnsCorruptData()
    {
        TimerRecord timer = CreateRecord(TimerId(1));
        TimerSnapshot snapshot = SnapshotWithTimer(timer) with
        {
            Timers = new[] { timer, timer },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_InvalidTimerRecord_ReturnsCorruptData()
    {
        TimerRecord timer = CreateRecord(TimerId(1), dueUnits: -1);
        TimerSnapshot snapshot = SnapshotWithTimer(timer);

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_UnregisteredTimerKind_ReturnsNotFound()
    {
        TimerRecord timer = CreateRecord(TimerId(1), kind: new TimerKindId("gsr.test.unknown"));
        TimerSnapshot snapshot = SnapshotWithTimer(timer);

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_EmptyPausedOwner_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            PausedOwners = new[] { default(ObjectRef) },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_DuplicatePausedOwner_ReturnsCorruptData()
    {
        ObjectRef owner = Owner();
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            PausedOwners = new[] { owner, owner },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_EmptyPausedDomain_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            PausedDomains = new[] { new TimeDomainId(" ") },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_DuplicatePausedDomain_ReturnsCorruptData()
    {
        TimerSnapshot snapshot = EmptySnapshot() with
        {
            PausedDomains = new[] { GameDomain, GameDomain },
        };

        Result<TimerService> result = TimerService.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void PopDue_TenThousandTimers_ReturnsDeterministicOrderedBatches()
    {
        const int timerCount = 10_000;
        const int batchSize = 333;
        List<(TimerId Id, long Due, int Sequence)> expected = new(timerCount);
        for (int index = 0; index < timerCount; index++)
        {
            expected.Add((
                TimerId((ulong)index + 1),
                (index * 7L) % 1000,
                (index * 13) % 17));
        }

        expected.Sort(static (left, right) =>
        {
            int comparison = left.Due.CompareTo(right.Due);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Sequence.CompareTo(right.Sequence);
            return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
        });

        TimerService forward = CreateService();
        foreach ((TimerId id, long due, int sequence) in expected)
        {
            Assert.True(forward.Schedule(CreateRecord(id, dueUnits: due, sequence: sequence)).IsSuccess);
        }

        TimerService reverse = CreateService();
        for (int index = expected.Count - 1; index >= 0; index--)
        {
            (TimerId id, long due, int sequence) = expected[index];
            Assert.True(reverse.Schedule(CreateRecord(id, dueUnits: due, sequence: sequence)).IsSuccess);
        }

        List<TimerId> forwardPopped = PopAllInBatches(forward, batchSize);
        List<TimerId> reversePopped = PopAllInBatches(reverse, batchSize);
        TimerId[] expectedIds = expected.Select(item => item.Id).ToArray();

        Assert.Equal(timerCount, forwardPopped.Count);
        Assert.Equal(expectedIds, forwardPopped.ToArray());
        Assert.Equal(expectedIds, reversePopped.ToArray());
    }

    private static List<IReadOnlyList<TimerRecord>> RunContinuationScript(TimerService service, ObjectRef owner)
    {
        List<IReadOnlyList<TimerRecord>> steps = new();
        steps.Add(service.PopDue(GameDomain, 12, 10));
        steps.Add(service.PopDue(WeatherDomain, 10, 10));
        Assert.True(service.SetDomainPaused(WeatherDomain, false).IsSuccess);
        steps.Add(service.PopDue(WeatherDomain, 10, 10));
        Result<OwnerMissingReport> missing = service.HandleOwnerMissing(owner);
        Assert.True(missing.IsSuccess);
        Assert.Equal(1, missing.Value.KeptCount);
        steps.Add(service.PopDue(GameDomain, 20, 10));
        Assert.True(service.Cancel(TimerId(4)).IsSuccess);
        steps.Add(service.PopDue(GameDomain, 30, 10));
        return steps;
    }

    private static List<TimerId> PopAllInBatches(TimerService service, int batchSize)
    {
        List<TimerId> popped = new();
        while (true)
        {
            IReadOnlyList<TimerRecord> batch = service.PopDue(GameDomain, 1000, batchSize);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (TimerRecord timer in batch)
            {
                popped.Add(timer.Id);
            }
        }

        return popped;
    }

    private static string[] Describe(IReadOnlyList<TimerRecord> timers) =>
        timers.Select(Describe).ToArray();

    private static string Describe(TimerRecord timer) => string.Create(
        CultureInfo.InvariantCulture,
        $"{timer.Id.Value.High}:{timer.Id.Value.Low}|{timer.DueUnits}|{timer.Sequence}|" +
        $"{timer.TimerKind.Value}|{timer.Owner}|{timer.PauseWithOwner}|" +
        $"{Convert.ToHexString(timer.Payload.Span)}");

    private static string DescribeSnapshot(TimerSnapshot snapshot)
    {
        string timers = string.Join(';', snapshot.Timers.Select(Describe));
        string seen = string.Join(';', snapshot.SeenTimerIds.Select(id => $"{id.Value.High}:{id.Value.Low}"));
        string kinds = string.Join(';', snapshot.TimerKinds.Select(kind => $"{kind.Kind.Value}:{kind.OwnerMissingPolicy}"));
        string owners = string.Join(';', snapshot.PausedOwners.Select(owner => owner.ToString()));
        string domains = string.Join(';', snapshot.PausedDomains.Select(domain => domain.Value));
        return $"{timers}#{seen}#{kinds}#{owners}#{domains}";
    }

    private static TimerService CreateService()
    {
        TimerService service = new();
        Assert.True(service.RegisterTimerKind(
            new TimerKindDescriptor(KindId, OwnerMissingPolicy.Remove)).IsSuccess);
        return service;
    }

    private static TimerSnapshot EmptySnapshot() => new(
        Array.Empty<TimerRecord>(),
        Array.Empty<TimerId>(),
        new[] { new TimerKindDescriptor(KindId, OwnerMissingPolicy.Remove) },
        Array.Empty<ObjectRef>(),
        Array.Empty<TimeDomainId>());

    private static TimerSnapshot SnapshotWithTimer(TimerRecord timer) => new(
        new[] { timer },
        new[] { timer.Id },
        new[] { new TimerKindDescriptor(KindId, OwnerMissingPolicy.Remove) },
        Array.Empty<ObjectRef>(),
        Array.Empty<TimeDomainId>());

    private static TimerId TimerId(ulong low) => new(new StableId(1, low));

    private static ObjectRef Owner(ulong low = 1) =>
        ObjectRef.Create(World, OwnerKind, new StableId(2, low)).Value;

    private static TimerRecord CreateRecord(
        TimerId id,
        long dueUnits = 10,
        TimerRepeatPolicy repeat = TimerRepeatPolicy.OneShot,
        long? periodUnits = null,
        TimeDomainId? domain = null,
        ObjectRef? owner = null,
        bool pauseWithOwner = false,
        TimerCatchUpPolicy catchUp = TimerCatchUpPolicy.CatchUp,
        TimerKindId? kind = null,
        SchemaId? schema = null,
        int schemaVersion = 1,
        int sequence = 0,
        byte[]? payload = null)
    {
        return new TimerRecord(
            id,
            owner,
            kind ?? KindId,
            domain ?? GameDomain,
            dueUnits,
            periodUnits,
            repeat,
            catchUp,
            schema ?? PayloadSchema,
            schemaVersion,
            payload is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(payload),
            pauseWithOwner,
            sequence);
    }
}
