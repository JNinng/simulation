using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Time.UnitTests.Timers;

public sealed class TimerScheduleTests
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId WeatherDomain = new("gsr.time.weather");
    private static readonly TimerKindId KindId = new("gsr.test.timer");
    private static readonly SchemaId PayloadSchema = new("gsr.test.timer.payload");

    [Fact]
    public void Schedule_MinimumBoundaryValues_AcceptedAndDeliveredAtDue()
    {
        TimerService service = CreateService();

        Result<TimerId> scheduled = service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            sequence: 0,
            schemaVersion: 1));

        Assert.True(scheduled.IsSuccess);
        Assert.Equal(TimerId(1), scheduled.Value);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 0, 1);
        Assert.Single(due);
        Assert.Equal(TimerId(1), due[0].Id);
        Assert.Equal(0, due[0].DueUnits);
    }

    [Fact]
    public void Schedule_NullTimer_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Schedule_EmptyTimerId_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(default));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Schedule_EmptyKind_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            kind: new TimerKindId(string.Empty)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Schedule_WhitespaceDomain_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            domain: new TimeDomainId("   ")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Schedule_EmptySchema_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            schema: new SchemaId(string.Empty)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Schedule_EmptyOwnerReference_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            owner: default(ObjectRef)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Schedule_NegativeDueUnits_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(TimerId(1), dueUnits: -1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_NegativeSequence_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(TimerId(1), sequence: -1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Schedule_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(TimerId(1), schemaVersion: schemaVersion));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)4)]
    [InlineData((byte)255)]
    public void Schedule_UndefinedRepeatPolicy_ReturnsValidationFailed(byte policyValue)
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            repeat: (TimerRepeatPolicy)policyValue));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)4)]
    public void Schedule_UndefinedCatchUpPolicy_ReturnsValidationFailed(byte policyValue)
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            catchUp: (TimerCatchUpPolicy)policyValue));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_OneShotWithPeriod_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            repeat: TimerRepeatPolicy.OneShot,
            periodUnits: 5));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_FixedRateWithoutPeriod_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: null));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_FixedDelayWithZeroPeriod_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            repeat: TimerRepeatPolicy.FixedDelay,
            periodUnits: 0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_FixedRateWithNegativePeriod_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: -3));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_PauseWithOwnerWithoutOwner_ReturnsValidationFailed()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            owner: null,
            pauseWithOwner: true));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Schedule_UnregisteredTimerKind_ReturnsNotFound()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            kind: new TimerKindId("gsr.test.unknown")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Schedule_DuplicateTimerId_ReturnsDuplicateIdentityAndPreservesOriginal()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 10,
            payload: [1, 2, 3])).IsSuccess);

        Result<TimerId> duplicate = service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 1,
            payload: [9]));

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);
        Assert.Single(due);
        Assert.Equal(10, due[0].DueUnits);
        Assert.Equal(new byte[] { 1, 2, 3 }, due[0].Payload.ToArray());
    }

    [Fact]
    public void Schedule_AfterCancelSameTimerId_ReturnsDuplicateIdentity()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1))).IsSuccess);
        Assert.True(service.Cancel(TimerId(1)).IsSuccess);

        Result<TimerId> result = service.Schedule(CreateRecord(TimerId(1)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Schedule_MaximumBoundaryValues_AcceptedAndDeliveredAtLongMax()
    {
        TimerService service = CreateService();

        Result<TimerId> result = service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: long.MaxValue,
            sequence: int.MaxValue,
            schemaVersion: int.MaxValue));

        Assert.True(result.IsSuccess);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, long.MaxValue, 1);
        Assert.Single(due);
        Assert.Equal(long.MaxValue, due[0].DueUnits);
    }

    [Fact]
    public void Schedule_CallerMutatesPayloadAfterSchedule_StoredPayloadIsIsolated()
    {
        TimerService service = CreateService();
        byte[] payload = [1, 2, 3];
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1, payload: payload)).IsSuccess);

        payload[0] = 99;

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 1, 1);
        Assert.Single(due);
        Assert.Equal(new byte[] { 1, 2, 3 }, due[0].Payload.ToArray());
    }

    [Fact]
    public void PopDue_SameDueUnits_OrdersBySequenceThenTimerId()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(3), dueUnits: 10, sequence: 2)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 10, sequence: 1)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 10, sequence: 1)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(4), dueUnits: 10, sequence: 0)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(5), dueUnits: 5, sequence: 9)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.Equal(
            new[] { TimerId(5), TimerId(4), TimerId(1), TimerId(2), TimerId(3) },
            due.Select(record => record.Id).ToArray());
        Assert.Equal(new[] { 5L, 10L, 10L, 10L, 10L }, due.Select(record => record.DueUnits).ToArray());
        Assert.Equal(new[] { 9, 0, 1, 1, 2 }, due.Select(record => record.Sequence).ToArray());
    }

    [Fact]
    public void PopDue_InsertionOrderIndependent_ReturnsSameOrder()
    {
        TimerService forward = CreateService();
        TimerService reverse = CreateService();
        TimerRecord[] timers =
        [
            CreateRecord(TimerId(1), dueUnits: 10, sequence: 1),
            CreateRecord(TimerId(2), dueUnits: 10, sequence: 0),
            CreateRecord(TimerId(3), dueUnits: 5, sequence: 7),
            CreateRecord(TimerId(4), dueUnits: 10, sequence: 2),
        ];
        foreach (TimerRecord timer in timers)
        {
            Assert.True(forward.Schedule(timer).IsSuccess);
        }

        for (int index = timers.Length - 1; index >= 0; index--)
        {
            Assert.True(reverse.Schedule(timers[index]).IsSuccess);
        }

        IReadOnlyList<TimerRecord> forwardDue = forward.PopDue(GameDomain, 10, 10);
        IReadOnlyList<TimerRecord> reverseDue = reverse.PopDue(GameDomain, 10, 10);

        Assert.Equal(
            forwardDue.Select(record => record.Id).ToArray(),
            reverseDue.Select(record => record.Id).ToArray());
    }

    [Fact]
    public void PopDue_SameDueAndSequence_UsesTimerIdHighThenLowOrder()
    {
        TimerService service = CreateService();
        TimerId highTwo = new(new StableId(2, 0));
        TimerId lowTen = new(new StableId(1, 10));
        TimerId lowTwo = new(new StableId(1, 2));
        Assert.True(service.Schedule(CreateRecord(highTwo, dueUnits: 4, sequence: 0)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(lowTen, dueUnits: 4, sequence: 0)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(lowTwo, dueUnits: 4, sequence: 0)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 4, 10);

        Assert.Equal(new[] { lowTwo, lowTen, highTwo }, due.Select(record => record.Id).ToArray());
    }

    [Fact]
    public void PopDue_DifferentDomains_ReturnsOnlyRequestedDomain()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 5)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(2),
            dueUnits: 5,
            domain: WeatherDomain)).IsSuccess);

        IReadOnlyList<TimerRecord> weatherDue = service.PopDue(WeatherDomain, 5, 10);
        IReadOnlyList<TimerRecord> gameDue = service.PopDue(GameDomain, 5, 10);

        Assert.Single(weatherDue);
        Assert.Equal(TimerId(2), weatherDue[0].Id);
        Assert.Single(gameDue);
        Assert.Equal(TimerId(1), gameDue[0].Id);
    }

    [Fact]
    public void PopDue_HighNowUnitsForOneDomain_DoesNotPopOtherDomain()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 100)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(2),
            dueUnits: 1,
            domain: WeatherDomain)).IsSuccess);

        IReadOnlyList<TimerRecord> gameDue = service.PopDue(GameDomain, long.MaxValue, 10);
        IReadOnlyList<TimerRecord> weatherDue = service.PopDue(WeatherDomain, 1, 1);

        Assert.Single(gameDue);
        Assert.Equal(TimerId(1), gameDue[0].Id);
        Assert.Single(weatherDue);
        Assert.Equal(TimerId(2), weatherDue[0].Id);
    }

    [Fact]
    public void PopDue_FutureDueUnits_ReturnsEmptyAndRetainsTimer()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 11)).IsSuccess);

        IReadOnlyList<TimerRecord> early = service.PopDue(GameDomain, 10, 10);
        IReadOnlyList<TimerRecord> atDue = service.PopDue(GameDomain, 11, 10);

        Assert.Empty(early);
        Assert.Single(atDue);
        Assert.Equal(11, atDue[0].DueUnits);
    }

    [Fact]
    public void PopDue_MaxCountOne_ReturnsFirstAndRetainsRest()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 2)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(3), dueUnits: 3)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, 3, 1);
        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, 3, 1);
        IReadOnlyList<TimerRecord> remaining = service.PopDue(GameDomain, 3, 5);

        Assert.Single(first);
        Assert.Equal(TimerId(1), first[0].Id);
        Assert.Single(second);
        Assert.Equal(TimerId(2), second[0].Id);
        Assert.Single(remaining);
        Assert.Equal(TimerId(3), remaining[0].Id);
    }

    [Fact]
    public void PopDue_MaxCountZero_ReturnsEmptyAndRetainsTimers()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);

        IReadOnlyList<TimerRecord> none = service.PopDue(GameDomain, 10, 0);
        IReadOnlyList<TimerRecord> later = service.PopDue(GameDomain, 10, 1);

        Assert.Empty(none);
        Assert.Single(later);
        Assert.Equal(TimerId(1), later[0].Id);
    }

    [Fact]
    public void PopDue_NegativeMaxCount_ReturnsEmptyAndRetainsTimers()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);

        IReadOnlyList<TimerRecord> none = service.PopDue(GameDomain, 10, -5);
        IReadOnlyList<TimerRecord> later = service.PopDue(GameDomain, 10, 1);

        Assert.Empty(none);
        Assert.Single(later);
    }

    [Fact]
    public void PopDue_DefaultOrWhitespaceDomain_ReturnsEmptyAndRetainsTimers()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);

        IReadOnlyList<TimerRecord> defaultDomain = service.PopDue(default, 10, 10);
        IReadOnlyList<TimerRecord> whitespaceDomain = service.PopDue(new TimeDomainId("   "), 10, 10);
        IReadOnlyList<TimerRecord> gameDue = service.PopDue(GameDomain, 10, 10);

        Assert.Empty(defaultDomain);
        Assert.Empty(whitespaceDomain);
        Assert.Single(gameDue);
    }

    [Fact]
    public void PopDue_NegativeNowUnits_ReturnsEmptyAndRetainsTimers()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 0)).IsSuccess);

        IReadOnlyList<TimerRecord> none = service.PopDue(GameDomain, -1, 10);
        IReadOnlyList<TimerRecord> later = service.PopDue(GameDomain, 0, 1);

        Assert.Empty(none);
        Assert.Single(later);
    }

    [Fact]
    public void PopDue_EmptyQueue_ReturnsEmpty()
    {
        TimerService service = CreateService();

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.Empty(due);
    }

    [Fact]
    public void PopDue_MaxCountExceedsAvailable_ReturnsAllInReadOnlyList()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 2)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 100);

        Assert.Equal(2, due.Count);
        Assert.False(due is TimerRecord[]);
        Assert.Empty(service.PopDue(GameDomain, 10, 100));
    }

    [Fact]
    public void Cancel_ScheduledTimer_RemovesFromPopDueAndIsIdempotent()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);

        Result<Unit> firstCancel = service.Cancel(TimerId(1));
        Result<Unit> secondCancel = service.Cancel(TimerId(1));

        Assert.True(firstCancel.IsSuccess);
        Assert.True(secondCancel.IsSuccess);
        Assert.Empty(service.PopDue(GameDomain, 10, 10));
    }

    [Fact]
    public void Cancel_UnknownTimerId_ReturnsSuccess()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.Cancel(TimerId(999));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Cancel_DefaultTimerId_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.Cancel(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Cancel_OneOfMultipleTimers_KeepsRemainingTimers()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 2)).IsSuccess);

        Assert.True(service.Cancel(TimerId(1)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);
        Assert.Single(due);
        Assert.Equal(TimerId(2), due[0].Id);
    }

    [Fact]
    public void Cancel_AfterTimerExpired_ReturnsSuccess()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 1)).IsSuccess);
        Assert.Single(service.PopDue(GameDomain, 1, 1));

        Result<Unit> result = service.Cancel(TimerId(1));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Cancel_UnknownId_DoesNotReserveTombstoneForLaterSchedule()
    {
        TimerService service = CreateService();

        Assert.True(service.Cancel(TimerId(1)).IsSuccess);
        Result<TimerId> scheduled = service.Schedule(CreateRecord(TimerId(1), dueUnits: 1));

        Assert.True(scheduled.IsSuccess);
        Assert.Single(service.PopDue(GameDomain, 1, 1));
    }

    [Fact]
    public void Restore_ValidTimers_PreservesDueUnitsAndDeterministicOrder()
    {
        TimerService service = CreateService();
        Assert.True(service.Restore(CreateRecord(TimerId(1), dueUnits: 10, sequence: 2)).IsSuccess);
        Assert.True(service.Restore(CreateRecord(TimerId(2), dueUnits: 10, sequence: 1)).IsSuccess);
        Assert.True(service.Restore(CreateRecord(TimerId(3), dueUnits: 5, sequence: 9)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.Equal(
            new[] { TimerId(3), TimerId(2), TimerId(1) },
            due.Select(record => record.Id).ToArray());
        Assert.Equal(new[] { 5L, 10L, 10L }, due.Select(record => record.DueUnits).ToArray());
    }

    [Fact]
    public void Restore_NullTimer_ReturnsCorruptData()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.Restore(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Theory]
    [InlineData("negative-due")]
    [InlineData("negative-sequence")]
    [InlineData("schema-version-zero")]
    [InlineData("undefined-repeat")]
    [InlineData("undefined-catchup")]
    [InlineData("oneshot-with-period")]
    [InlineData("fixed-rate-without-period")]
    [InlineData("fixed-delay-zero-period")]
    [InlineData("empty-id")]
    [InlineData("empty-kind")]
    [InlineData("empty-domain")]
    [InlineData("empty-schema")]
    [InlineData("empty-owner")]
    [InlineData("pause-without-owner")]
    public void Restore_InvalidTimerRecord_ReturnsCorruptData(string scenario)
    {
        TimerService service = CreateService();
        TimerRecord invalid = scenario switch
        {
            "negative-due" => CreateRecord(TimerId(1), dueUnits: -1),
            "negative-sequence" => CreateRecord(TimerId(1), sequence: -1),
            "schema-version-zero" => CreateRecord(TimerId(1), schemaVersion: 0),
            "undefined-repeat" => CreateRecord(TimerId(1), repeat: (TimerRepeatPolicy)0),
            "undefined-catchup" => CreateRecord(TimerId(1), catchUp: (TimerCatchUpPolicy)0),
            "oneshot-with-period" => CreateRecord(
                TimerId(1),
                repeat: TimerRepeatPolicy.OneShot,
                periodUnits: 5),
            "fixed-rate-without-period" => CreateRecord(
                TimerId(1),
                repeat: TimerRepeatPolicy.FixedRate,
                periodUnits: null),
            "fixed-delay-zero-period" => CreateRecord(
                TimerId(1),
                repeat: TimerRepeatPolicy.FixedDelay,
                periodUnits: 0),
            "empty-id" => CreateRecord(default),
            "empty-kind" => CreateRecord(TimerId(1), kind: new TimerKindId(" ")),
            "empty-domain" => CreateRecord(TimerId(1), domain: new TimeDomainId(string.Empty)),
            "empty-schema" => CreateRecord(TimerId(1), schema: new SchemaId(" ")),
            "empty-owner" => CreateRecord(TimerId(1), owner: default(ObjectRef)),
            "pause-without-owner" => CreateRecord(TimerId(1), owner: null, pauseWithOwner: true),
            _ => throw new InvalidOperationException("Unknown restore validation scenario."),
        };

        Result<Unit> result = service.Restore(invalid);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Restore_UnregisteredTimerKind_ReturnsNotFound()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.Restore(CreateRecord(
            TimerId(1),
            kind: new TimerKindId("gsr.test.unknown")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Restore_DuplicateActiveTimerId_ReturnsDuplicateIdentityAndPreservesOriginal()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 10)).IsSuccess);

        Result<Unit> duplicate = service.Restore(CreateRecord(TimerId(1), dueUnits: 1));

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);
        Assert.Single(due);
        Assert.Equal(10, due[0].DueUnits);
    }

    [Fact]
    public void Restore_CancelledTimerId_ReturnsDuplicateIdentity()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1))).IsSuccess);
        Assert.True(service.Cancel(TimerId(1)).IsSuccess);

        Result<Unit> result = service.Restore(CreateRecord(TimerId(1)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Restore_ExpiredTimerId_ReturnsDuplicateIdentity()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 0)).IsSuccess);
        Assert.Single(service.PopDue(GameDomain, 0, 1));

        Result<Unit> result = service.Restore(CreateRecord(TimerId(1), dueUnits: 5));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Restore_OverdueTimer_PreservesStoredDueUnitsInsteadOfNow()
    {
        TimerService service = CreateService();
        Assert.True(service.Restore(CreateRecord(TimerId(1), dueUnits: 5)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 100, 1);

        Assert.Single(due);
        Assert.Equal(5, due[0].DueUnits);
    }

    [Fact]
    public void RegisterTimerKind_NullDescriptor_ReturnsInvalidArgument()
    {
        TimerService service = new();

        Result<Unit> result = service.RegisterTimerKind(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RegisterTimerKind_EmptyKind_ReturnsInvalidArgument()
    {
        TimerService service = new();

        Result<Unit> result = service.RegisterTimerKind(
            new TimerKindDescriptor(new TimerKindId(" "), OwnerMissingPolicy.Remove));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RegisterTimerKind_UndefinedOwnerMissingPolicy_ReturnsValidationFailed()
    {
        TimerService service = new();

        Result<Unit> result = service.RegisterTimerKind(
            new TimerKindDescriptor(KindId, (OwnerMissingPolicy)0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterTimerKind_DuplicateKind_ReturnsDuplicateIdentity()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.RegisterTimerKind(
            new TimerKindDescriptor(KindId, OwnerMissingPolicy.Keep));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    private static TimerService CreateService()
    {
        TimerService service = new();
        Assert.True(service.RegisterTimerKind(
            new TimerKindDescriptor(KindId, OwnerMissingPolicy.Remove)).IsSuccess);
        return service;
    }

    private static TimerId TimerId(ulong low) => new(new StableId(1, low));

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
