using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Time.UnitTests.Timers;

public sealed class TimerContractTests
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly SchemaId PayloadSchema = new("gsr.test.timer.payload");

    [Fact]
    public void TimerRepeatPolicy_NumericValues_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)TimerRepeatPolicy.OneShot);
        Assert.Equal((byte)2, (byte)TimerRepeatPolicy.FixedRate);
        Assert.Equal((byte)3, (byte)TimerRepeatPolicy.FixedDelay);
    }

    [Fact]
    public void TimerCatchUpPolicy_NumericValues_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)TimerCatchUpPolicy.CatchUp);
        Assert.Equal((byte)2, (byte)TimerCatchUpPolicy.Skip);
        Assert.Equal((byte)3, (byte)TimerCatchUpPolicy.Coalesce);
    }

    [Fact]
    public void OwnerMissingPolicy_NumericValues_MatchPersistedContract()
    {
        Assert.Equal((byte)1, (byte)OwnerMissingPolicy.Remove);
        Assert.Equal((byte)2, (byte)OwnerMissingPolicy.TransferToWorld);
        Assert.Equal((byte)3, (byte)OwnerMissingPolicy.Keep);
    }

    [Fact]
    public void TimerId_CompareTo_OrdersByHighThenLowWord()
    {
        TimerId lowHigh = new(new StableId(1, 100));
        TimerId highHigh = new(new StableId(2, 0));
        TimerId lowSameHigh = new(new StableId(1, 5));

        Assert.True(lowSameHigh.CompareTo(lowHigh) < 0);
        Assert.True(lowHigh.CompareTo(highHigh) < 0);
        Assert.Equal(0, lowHigh.CompareTo(new TimerId(new StableId(1, 100))));
    }

    [Fact]
    public void TimerKindId_CompareTo_UsesOrdinalOrder()
    {
        TimerKindId upper = new("Gsr.Timer");
        TimerKindId lower = new("gsr.timer");

        Assert.True(upper.CompareTo(lower) < 0);
        Assert.True(lower.CompareTo(upper) > 0);
        Assert.Equal(0, lower.CompareTo(new TimerKindId("gsr.timer")));
    }

    [Fact]
    public void TimerKindId_IsValid_RejectsEmptyAndWhitespaceValues()
    {
        Assert.False(default(TimerKindId).IsValid);
        Assert.False(new TimerKindId(string.Empty).IsValid);
        Assert.False(new TimerKindId("   ").IsValid);
        Assert.True(new TimerKindId("gsr.timer.kind").IsValid);
    }

    [Fact]
    public void TimerRecord_Construct_PreservesAllFieldsInContractOrder()
    {
        WorldId world = new(11, 12);
        ObjectKindId kind = ObjectKindId.Create("gsr.test.owner").Value;
        ObjectRef owner = ObjectRef.Create(world, kind, new StableId(21, 22)).Value;
        byte[] payloadBytes = [1, 2, 3];

        TimerRecord timer = new(
            new TimerId(new StableId(31, 32)),
            owner,
            new TimerKindId("gsr.timer.kind"),
            GameDomain,
            100,
            50,
            TimerRepeatPolicy.FixedRate,
            TimerCatchUpPolicy.Coalesce,
            PayloadSchema,
            7,
            payloadBytes,
            true,
            9);

        Assert.Equal(new TimerId(new StableId(31, 32)), timer.Id);
        Assert.Equal(owner, timer.Owner);
        Assert.Equal(new TimerKindId("gsr.timer.kind"), timer.TimerKind);
        Assert.Equal(GameDomain, timer.Domain);
        Assert.Equal(100, timer.DueUnits);
        Assert.Equal(50, timer.PeriodUnits);
        Assert.Equal(TimerRepeatPolicy.FixedRate, timer.RepeatPolicy);
        Assert.Equal(TimerCatchUpPolicy.Coalesce, timer.CatchUpPolicy);
        Assert.Equal(PayloadSchema, timer.Schema);
        Assert.Equal(7, timer.SchemaVersion);
        Assert.Equal(payloadBytes, timer.Payload.ToArray());
        Assert.True(timer.PauseWithOwner);
        Assert.Equal(9, timer.Sequence);
    }

    [Fact]
    public void TimerRecord_ToExpiry_CopiesAllFields()
    {
        WorldId world = new(11, 12);
        ObjectKindId kind = ObjectKindId.Create("gsr.test.owner").Value;
        ObjectRef owner = ObjectRef.Create(world, kind, new StableId(21, 22)).Value;
        byte[] payloadBytes = [4, 5, 6];
        TimerRecord timer = new(
            new TimerId(new StableId(31, 32)),
            owner,
            new TimerKindId("gsr.timer.kind"),
            GameDomain,
            100,
            50,
            TimerRepeatPolicy.FixedRate,
            TimerCatchUpPolicy.Coalesce,
            PayloadSchema,
            7,
            payloadBytes,
            true,
            9);

        TimerExpiry expiry = timer.ToExpiry();

        Assert.Equal(timer.Id, expiry.TimerId);
        Assert.Equal(timer.Owner, expiry.Owner);
        Assert.Equal(timer.TimerKind, expiry.TimerKind);
        Assert.Equal(timer.Domain, expiry.Domain);
        Assert.Equal(timer.DueUnits, expiry.DueUnits);
        Assert.Equal(timer.PeriodUnits, expiry.PeriodUnits);
        Assert.Equal(timer.RepeatPolicy, expiry.RepeatPolicy);
        Assert.Equal(timer.CatchUpPolicy, expiry.CatchUpPolicy);
        Assert.Equal(timer.Schema, expiry.Schema);
        Assert.Equal(timer.SchemaVersion, expiry.SchemaVersion);
        Assert.Equal(timer.Payload.ToArray(), expiry.Payload.ToArray());
        Assert.Equal(timer.PauseWithOwner, expiry.PauseWithOwner);
        Assert.Equal(timer.Sequence, expiry.Sequence);
    }

    [Fact]
    public void OwnerMissingReport_TotalCount_SumsAllPolicies()
    {
        OwnerMissingReport report = new(RemovedCount: 2, TransferredCount: 3, KeptCount: 4);

        Assert.Equal(9, report.TotalCount);
    }
}
