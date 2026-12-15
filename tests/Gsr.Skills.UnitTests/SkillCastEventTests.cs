using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastEventTests
{
    [Fact]
    public void Events_FullLifecycle_AreOrderedWithExactFieldsAndSequences()
    {
        SkillCastTestHarness harness = new();
        byte[] releasePayload = { 9, 8, 7 };
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            channeling: 20,
            recovery: 5,
            costs: new[] { ("alpha", 2L), ("mana", 3L) },
            releasePayload: releasePayload,
            consequenceKind: "test.release",
            releaseSchema: "gsr.test.release",
            releaseSchemaVersion: 1));
        harness.Reservations.SetAvailable("alpha", 5);
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(2, 1);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        CausalityId causality = SkillCastTestIds.Causality(3);
        Result<StableId> requested = harness.Machine.RequestCast(
            new CastRequest(caster, definition.Definition, new[] { target }, causality));
        Assert.True(requested.IsSuccess, requested.Error.Message);

        IReadOnlyList<ISkillCastEvent> initial = harness.DrainEvents();
        Assert.Equal(3, initial.Count);
        CastRequested requestedEvent = Assert.IsType<CastRequested>(initial[0]);
        Assert.Equal(new EventTypeId("gsr.skills.cast-requested"), requestedEvent.TypeId);
        Assert.Equal(CastState.Requested, requestedEvent.State);
        Assert.Equal(2, requestedEvent.Tick);
        Assert.Null(requestedEvent.CompletionDue);
        Assert.Equal(1, requestedEvent.EventSequence);
        Assert.Equal(1, requestedEvent.PhaseOrdinal);
        Assert.Equal(new[] { target }, requestedEvent.TargetSnapshot.ToArray());
        CastValidating validatingEvent = Assert.IsType<CastValidating>(initial[1]);
        Assert.Equal(CastState.Validating, validatingEvent.State);
        Assert.Equal(2, validatingEvent.EventSequence);
        Assert.Equal(2, validatingEvent.PhaseOrdinal);
        Assert.Null(validatingEvent.CompletionDue);
        CastWindupStarted windupEvent = Assert.IsType<CastWindupStarted>(initial[2]);
        Assert.Equal(CastState.Windup, windupEvent.State);
        Assert.Equal(3, windupEvent.EventSequence);
        Assert.Equal(3, windupEvent.PhaseOrdinal);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 11), windupEvent.CompletionDue);
        Assert.All(initial, item =>
        {
            Assert.Equal(requested.Value, item.CastId);
            Assert.Equal(caster, item.Caster);
            Assert.Equal(definition.Definition, item.Skill);
            Assert.Equal(causality, item.Causality);
        });

        Assert.True(harness.FireDue(nowUnits: 11, tick: 4).IsSuccess);
        CastChannelingStarted channelingEvent = Assert.IsType<CastChannelingStarted>(harness.DrainEvents().Single());
        Assert.Equal(CastState.Channeling, channelingEvent.State);
        Assert.Equal(4, channelingEvent.EventSequence);
        Assert.Equal(4, channelingEvent.PhaseOrdinal);
        Assert.Equal(4, channelingEvent.Tick);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 31), channelingEvent.CompletionDue);

        Assert.True(harness.FireDue(nowUnits: 31, tick: 7).IsSuccess);
        IReadOnlyList<ISkillCastEvent> releaseEvents = harness.DrainEvents();
        Assert.Equal(4, releaseEvents.Count);
        CastResourceCommitted committedAlpha = Assert.IsType<CastResourceCommitted>(releaseEvents[0]);
        CastResourceCommitted committedMana = Assert.IsType<CastResourceCommitted>(releaseEvents[1]);
        CastReleased released = Assert.IsType<CastReleased>(releaseEvents[2]);
        CastRecoveryStarted recovery = Assert.IsType<CastRecoveryStarted>(releaseEvents[3]);
        Assert.Equal(5, committedAlpha.EventSequence);
        Assert.Equal(6, committedMana.EventSequence);
        Assert.Equal(7, released.EventSequence);
        Assert.Equal(8, recovery.EventSequence);
        Assert.Equal(new long[] { 5, 5, 5, 6 }, releaseEvents.Select(item => item.PhaseOrdinal).ToArray());
        Assert.Equal(new long[] { 7, 7, 7, 7 }, releaseEvents.Select(item => item.Tick).ToArray());
        Assert.Equal("alpha", committedAlpha.ResourceKind.Value);
        Assert.Equal(Fixed64.FromInt64(2), committedAlpha.Amount);
        Assert.Equal("mana", committedMana.ResourceKind.Value);
        Assert.Equal(Fixed64.FromInt64(3), committedMana.Amount);
        CastInstance castAtRecovery = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(castAtRecovery.ResourceReservations.ToArray(), released.CommittedReservations.ToArray());
        Assert.Equal(new[] { target }, released.TargetSnapshot.ToArray());
        Assert.Equal("test.release", released.ReleaseConsequence.ConsequenceKindId);
        Assert.Equal(new SchemaId("gsr.test.release"), released.ReleaseConsequence.PayloadSchema);
        Assert.Equal(1, released.ReleaseConsequence.PayloadSchemaVersion);
        Assert.Equal(new byte[] { 9, 8, 7 }, released.ReleaseConsequence.Payload.ToArray());
        Assert.Equal(CastState.Released, released.State);
        Assert.Null(released.CompletionDue);
        Assert.Equal(CastState.Recovery, recovery.State);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 36), recovery.CompletionDue);
        Assert.Equal(2, harness.Reservations.CommitCalls.Count);

        Assert.True(harness.FireDue(nowUnits: 36, tick: 9).IsSuccess);
        CastCompleted completed = Assert.IsType<CastCompleted>(harness.DrainEvents().Single());
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Equal(9, completed.EventSequence);
        Assert.Equal(7, completed.PhaseOrdinal);
        Assert.Equal(9, completed.Tick);
        Assert.Null(completed.CompletionDue);
    }

    [Fact]
    public void DrainCommittedEvents_ClearsBufferAndDoesNotRepeatEvents()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);

        IReadOnlyList<ISkillCastEvent> firstDrain = harness.DrainEvents();
        IReadOnlyList<ISkillCastEvent> secondDrain = harness.DrainEvents();
        Assert.True(harness.Machine.Cancel(requested.Value, "stop").IsSuccess);
        IReadOnlyList<ISkillCastEvent> cancelledEvents = harness.DrainEvents();
        IReadOnlyList<ISkillCastEvent> afterRepeat = harness.DrainEvents();

        Assert.Equal(3, firstDrain.Count);
        Assert.Empty(secondDrain);
        Assert.Equal(2, cancelledEvents.Count);
        Assert.Empty(afterRepeat);
    }

    [Fact]
    public void CastRequestedAndReleased_DefensivelyCopyCollectionFields()
    {
        ObjectRef target = SkillCastTestIds.Object(2);
        ReservationToken token = new(SkillCastTestIds.Id(4));
        ObjectRef[] targets = { target };
        ReservationToken[] tokens = { token };
        byte[] payload = { 1, 1, 1 };
        CastRequested requested = new(
            SkillCastTestIds.Id(1),
            SkillCastTestIds.Object(3),
            SkillCastTestIds.DefinitionRef(),
            CastState.Requested,
            1,
            null,
            1,
            1,
            SkillCastTestIds.Causality(5),
            targets);
        CastReleased released = new(
            SkillCastTestIds.Id(1),
            SkillCastTestIds.Object(3),
            SkillCastTestIds.DefinitionRef(),
            CastState.Released,
            2,
            null,
            2,
            2,
            SkillCastTestIds.Causality(5),
            targets,
            new SkillReleaseConsequence("test.release", new SchemaId("gsr.test.release"), 1, payload),
            tokens);

        targets[0] = SkillCastTestIds.Object(99);
        tokens[0] = new ReservationToken(SkillCastTestIds.Id(99));
        payload[0] = 9;

        Assert.Equal(new[] { target }, requested.TargetSnapshot.ToArray());
        Assert.Equal(new[] { target }, released.TargetSnapshot.ToArray());
        Assert.Equal(new[] { token }, released.CommittedReservations.ToArray());
        Assert.Equal(new byte[] { 1, 1, 1 }, released.ReleaseConsequence.Payload.ToArray());
    }

    [Fact]
    public void FailedRequest_EmitsNoEvents()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 1);
        harness.FakeClock.SetTime(1, 0);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Empty(harness.DrainEvents());
    }
}
