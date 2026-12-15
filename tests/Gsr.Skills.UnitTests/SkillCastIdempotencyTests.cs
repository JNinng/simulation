using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.Skills.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastIdempotencyTests
{
    [Fact]
    public void RequestCast_SameRequestTwice_ReturnsSameCastIdWithoutExtraSideEffects()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));
        Result<StableId> first = harness.Machine.RequestCast(request);
        Assert.True(first.IsSuccess, first.Error.Message);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(first.Value).Value;
        int reserveCalls = harness.Reservations.ReserveCalls.Count;

        Result<StableId> second = harness.Machine.RequestCast(request);

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(first.Value, second.Value);
        Assert.Equal(reserveCalls, harness.Reservations.ReserveCalls.Count);
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Empty(harness.DrainEvents());
        Assert.Single(harness.Machine.ExportSnapshot().Casts);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(first.Value).Value);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(3), harness.Reservations.Available("mana"));
    }

    [Fact]
    public void RequestCast_SameRequestAfterCompletion_ReturnsSameCastIdWithoutNewReservationOrEvents()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 0,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));
        Result<StableId> first = harness.Machine.RequestCast(request);
        Assert.True(first.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance completed = harness.Machine.GetCast(first.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);

        Result<StableId> replay = harness.Machine.RequestCast(request);

        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.Equal(first.Value, replay.Value);
        Assert.Single(harness.Reservations.ReserveCalls);
        Assert.Single(harness.Reservations.CommitCalls);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Empty(harness.DrainEvents());
        SkillCastAssert.InstancesEqual(completed, harness.Machine.GetCast(first.Value).Value);
    }

    [Fact]
    public void RequestCast_SameCausalityDifferentTargets_ReturnsDuplicateIdentityWithoutStateChange()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> first = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(first.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(first.Value).Value;

        Result<StableId> conflict = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(4)));

        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, conflict.Error.Code);
        Assert.Single(harness.Reservations.ReserveCalls);
        Assert.Empty(harness.DrainEvents());
        Assert.Single(harness.Machine.ExportSnapshot().Casts);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(first.Value).Value);
    }

    [Fact]
    public void RequestCast_SameCausalityDifferentCaster_ReturnsDuplicateIdentity()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10));
        Result<StableId> first = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(first.IsSuccess);
        _ = harness.DrainEvents();

        Result<StableId> conflict = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(10),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, conflict.Error.Code);
        Assert.Single(harness.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RequestCast_SameRequestDifferentCausality_CreatesDistinctCastAndReservation()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);

        Result<StableId> first = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Result<StableId> second = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(4),
            SkillCastTestIds.Object(3)));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Value, second.Value);
        Assert.Equal(2, harness.Reservations.ReserveCalls.Count);
        Assert.Equal(2, harness.Machine.ExportSnapshot().Casts.Count);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(2, events.Count(item => item is CastRequested));
    }

    [Fact]
    public void RequestCast_DeterministicId_DependsOnCasterSkillTargetsAndCausality()
    {
        SkillCastTestHarness definitionsHarness = new();
        SkillDefinition definition = definitionsHarness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("fireball")));
        SkillDefinition otherDefinition = definitionsHarness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef("frostbolt")));
        IReadOnlyList<SkillDefinition> definitions = definitionsHarness.Definitions.Enumerate();
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(3);
        CausalityId causality = SkillCastTestIds.Causality(2);

        StableId baseId = RequestIdFresh(definitions, definition.Definition, caster, target, causality);
        StableId otherCasterId = RequestIdFresh(definitions, definition.Definition, SkillCastTestIds.Object(10), target, causality);
        StableId otherTargetId = RequestIdFresh(definitions, definition.Definition, caster, SkillCastTestIds.Object(11), causality);
        StableId otherSkillId = RequestIdFresh(definitions, otherDefinition.Definition, caster, target, causality);
        StableId otherCausalityId = RequestIdFresh(definitions, definition.Definition, caster, target, SkillCastTestIds.Causality(12));

        Assert.NotEqual(baseId, otherCasterId);
        Assert.NotEqual(baseId, otherTargetId);
        Assert.NotEqual(baseId, otherSkillId);
        Assert.NotEqual(baseId, otherCausalityId);
        Assert.Equal(baseId, RequestIdFresh(definitions, definition.Definition, caster, target, causality));
    }

    [Fact]
    public void RequestCast_SameRequestAcrossHarnesses_ProducesIdenticalReservationAndTimerKeys()
    {
        SkillCastTestHarness first = new();
        SkillDefinition firstDefinition = first.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        first.Reservations.SetAvailable("mana", 5);
        first.FakeClock.SetTime(1, 0);
        SkillCastTestHarness second = new();
        SkillDefinition secondDefinition = second.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        second.Reservations.SetAvailable("mana", 5);
        second.FakeClock.SetTime(1, 0);

        Result<StableId> firstRequest = first.Machine.RequestCast(SkillCastTestIds.Request(
            firstDefinition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Result<StableId> secondRequest = second.Machine.RequestCast(SkillCastTestIds.Request(
            secondDefinition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.True(firstRequest.IsSuccess);
        Assert.True(secondRequest.IsSuccess);
        Assert.Equal(firstRequest.Value, secondRequest.Value);
        Assert.Equal(first.Reservations.ReserveCalls[0].Key, second.Reservations.ReserveCalls[0].Key);
        Assert.Equal(
            first.Machine.ExportSnapshot().Timers[0].TimerId,
            second.Machine.ExportSnapshot().Timers[0].TimerId);
        Assert.Equal(
            first.Machine.ExportSnapshot().Casts[0].Reservations[0].CommitKey,
            second.Machine.ExportSnapshot().Casts[0].Reservations[0].CommitKey);
    }

    [Fact]
    public void ReservationIdempotencyKeys_MatchDeterministicOperationAndResourceOrder()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("zeta", 1L), ("alpha", 2L) }));
        harness.Reservations.SetAvailable("zeta", 5);
        harness.Reservations.SetAvailable("alpha", 5);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        SkillCastSnapshot snapshot = harness.Machine.ExportSnapshot();
        IReadOnlyList<SkillCastReservationSnapshot> reservations = snapshot.Casts.Single().Reservations;

        Assert.Equal(new[] { "alpha", "zeta" }, harness.Reservations.ReserveCalls.Select(call => call.ResourceKind).ToArray());
        Assert.Equal(
            reservations.Select(item => item.ReserveKey).ToArray(),
            harness.Reservations.ReserveCalls.Select(call => call.Key).ToArray());
        Assert.NotEqual(reservations[0].ReserveKey, reservations[1].ReserveKey);
        Assert.NotEqual(reservations[0].ReserveKey, reservations[0].CommitKey);
        Assert.NotEqual(reservations[0].CommitKey, reservations[0].ReleaseKey);
        Assert.StartsWith("gsr.skills.cast.reserve:", reservations[0].ReserveKey.Value, StringComparison.Ordinal);
        Assert.StartsWith("gsr.skills.cast.commit:", reservations[0].CommitKey.Value, StringComparison.Ordinal);
        Assert.StartsWith("gsr.skills.cast.release:", reservations[0].ReleaseKey.Value, StringComparison.Ordinal);
        Assert.Equal(1, harness.Reservations.ReserveCalls[0].ExpectedVersion);
        Assert.Equal(1_001, harness.Reservations.ReserveCalls[0].ExpiryTick);

        Assert.True(harness.FireDue(nowUnits: 10, tick: 2).IsSuccess);
        Assert.Equal(
            reservations.Select(item => item.CommitKey).ToArray(),
            harness.Reservations.CommitCalls.Select(call => call.Key).ToArray());
    }

    [Fact]
    public void RequestCast_ConcurrentSameRequest_IsSerializedAndIdempotent()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));
        StableId[] results = new StableId[8];
        bool[] successes = new bool[8];

        Parallel.For(0, results.Length, index =>
        {
            Result<StableId> result = harness.Machine.RequestCast(request);
            successes[index] = result.IsSuccess;
            results[index] = result.IsSuccess ? result.Value : default;
        });

        Assert.All(successes, Assert.True);
        Assert.Single(results.Distinct());
        Assert.Single(harness.Reservations.ReserveCalls);
        Assert.Single(harness.Machine.ExportSnapshot().Casts);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(3, events.Count);
        Assert.Equal(1, events.Count(item => item is CastRequested));
        Assert.Equal(0, events.Count(item => item is CastReleased));
    }

    private static StableId RequestIdFresh(
        IReadOnlyList<SkillDefinition> definitions,
        DefinitionRef skill,
        ObjectRef caster,
        ObjectRef target,
        CausalityId causality)
    {
        SkillCastTestHarness harness = new();
        for (int index = 0; index < definitions.Count; index++)
        {
            harness.AddDefinition(definitions[index]);
        }

        harness.Reservations.SetAvailable("mana", 100);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> result = harness.Machine.RequestCast(
            new CastRequest(caster, skill, new[] { target }, causality));
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }
}
