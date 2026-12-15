using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastSnapshotTests
{
    [Fact]
    public void ExportSnapshot_RoundTrip_PreservesAllFieldsAndRestoresOnEmptyService()
    {
        SkillCastTestHarness original = new();
        SkillDefinition definition = original.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            channeling: 5,
            recovery: 7,
            costs: new[] { ("mana", 2L) },
            releasePayload: new byte[] { 4, 5 }));
        original.Reservations.SetAvailable("mana", 10);
        original.FakeClock.SetTime(1, 0);
        Result<StableId> activeCast = original.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(activeCast.IsSuccess);
        Result<StableId> cancelledCast = original.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(4),
            SkillCastTestIds.Causality(5),
            SkillCastTestIds.Object(6)));
        Assert.True(cancelledCast.IsSuccess);
        Assert.True(original.Machine.Cancel(cancelledCast.Value, "stop").IsSuccess);
        original.FakeClock.SetTime(2, 4);

        SkillCastSnapshot snapshot = original.Machine.ExportSnapshot();

        Assert.Equal(SkillCastSnapshotSchema.ServiceSchema, snapshot.Schema);
        Assert.Equal(SkillCastSnapshotSchema.ServiceSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(StableIdDerivation.AlgorithmId, snapshot.StableIdAlgorithmId);
        Assert.Equal(StableIdDerivation.AlgorithmVersion, snapshot.StableIdAlgorithmVersion);
        Assert.Equal(2, snapshot.Casts.Count);
        Assert.Equal(2, snapshot.IdempotencyRecords.Count);
        Assert.Single(snapshot.Timers);
        Assert.Equal(6, snapshot.Timers[0].RemainingUnits);
        Assert.NotEmpty(snapshot.PendingEvents);
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(original, 2, 4);

        Result<Unit> restoreResult = restored.Machine.RestoreSnapshot(snapshot);

        Assert.True(restoreResult.IsSuccess, restoreResult.Error.Message);
        SkillCastAssert.SnapshotsEqual(snapshot, restored.Machine.ExportSnapshot());
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(activeCast.Value).Value,
            restored.Machine.GetCast(activeCast.Value).Value);
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(cancelledCast.Value).Value,
            restored.Machine.GetCast(cancelledCast.Value).Value);
        SkillCastAssert.EventsEqual(snapshot.PendingEvents, restored.DrainEvents());
        SkillCastAssert.EventsEqual(original.DrainEvents(), snapshot.PendingEvents);
    }

    [Fact]
    public void RestoreSnapshot_MidWindupContinuation_MatchesUninterruptedStateEventsAndResources()
    {
        SkillDefinition definition = SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            channeling: 20,
            recovery: 5,
            costs: new[] { ("mana", 2L) });
        SkillCastTestHarness original = new();
        definition = original.AddDefinition(definition);
        original.Reservations.SetAvailable("mana", 5);
        original.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(3),
            target);
        Result<StableId> requested = original.Machine.RequestCast(request);
        Assert.True(requested.IsSuccess);
        _ = original.DrainEvents();
        original.FakeClock.SetTime(2, 4);
        SkillCastSnapshot snapshot = original.Machine.ExportSnapshot();
        SkillCastTimerSnapshot timerSnapshot = snapshot.Timers.Single();
        Assert.Equal(6, timerSnapshot.RemainingUnits);
        Assert.Equal(CastState.Windup, timerSnapshot.ExpectedState);
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(original, 2, 4);
        Assert.True(restored.Machine.RestoreSnapshot(snapshot).IsSuccess);

        original.FakeClock.SetTime(3, 7);
        restored.FakeClock.SetTime(3, 7);
        Assert.Empty(original.PopDue(7));
        Assert.Empty(restored.PopDue(7));
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(requested.Value).Value,
            restored.Machine.GetCast(requested.Value).Value);

        original.FakeClock.SetTime(5, 10);
        restored.FakeClock.SetTime(5, 10);
        Assert.True(original.Machine.OnTimerFired(original.PopDue(10).Single()).IsSuccess);
        Assert.True(restored.Machine.OnTimerFired(restored.PopDue(10).Single()).IsSuccess);
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(requested.Value).Value,
            restored.Machine.GetCast(requested.Value).Value);
        SkillCastAssert.EventsEqual(original.DrainEvents(), restored.DrainEvents());
        Assert.Equal(CastState.Channeling, restored.Machine.GetCast(requested.Value).Value.State);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 30), restored.Machine.GetCast(requested.Value).Value.CompletionDue);
        Assert.Empty(original.Reservations.CommitCalls);
        Assert.Empty(restored.Reservations.CommitCalls);

        original.FakeClock.SetTime(7, 29);
        restored.FakeClock.SetTime(7, 29);
        Assert.Empty(original.PopDue(29));
        Assert.Empty(restored.PopDue(29));

        original.FakeClock.SetTime(8, 30);
        restored.FakeClock.SetTime(8, 30);
        Assert.True(original.Machine.OnTimerFired(original.PopDue(30).Single()).IsSuccess);
        Assert.True(restored.Machine.OnTimerFired(restored.PopDue(30).Single()).IsSuccess);
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(requested.Value).Value,
            restored.Machine.GetCast(requested.Value).Value);
        SkillCastAssert.EventsEqual(original.DrainEvents(), restored.DrainEvents());
        Assert.Equal(CastState.Recovery, restored.Machine.GetCast(requested.Value).Value.State);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 35), restored.Machine.GetCast(requested.Value).Value.CompletionDue);
        Assert.Single(original.Reservations.CommitCalls);
        Assert.Single(restored.Reservations.CommitCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(2), original.Reservations.Committed("mana"));
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(2), restored.Reservations.Committed("mana"));

        original.FakeClock.SetTime(10, 35);
        restored.FakeClock.SetTime(10, 35);
        Assert.True(original.Machine.OnTimerFired(original.PopDue(35).Single()).IsSuccess);
        Assert.True(restored.Machine.OnTimerFired(restored.PopDue(35).Single()).IsSuccess);
        Assert.Equal(CastState.Completed, original.Machine.GetCast(requested.Value).Value.State);
        Assert.Equal(CastState.Completed, restored.Machine.GetCast(requested.Value).Value.State);
        SkillCastAssert.EventsEqual(original.DrainEvents(), restored.DrainEvents());
        Assert.Single(restored.Reservations.CommitCalls);
        Assert.Empty(restored.Reservations.ReleaseCalls);

        Result<StableId> replay = restored.Machine.RequestCast(request);
        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.Equal(requested.Value, replay.Value);
        Assert.Empty(restored.Reservations.ReserveCalls);
        Assert.Empty(restored.DrainEvents());
        Assert.Equal(ErrorCode.InvalidState, restored.Machine.Cancel(requested.Value, "late").Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_MidChannelingContinuation_MatchesUninterruptedCompletion()
    {
        SkillCastTestHarness original = new();
        SkillDefinition definition = original.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 10,
            recovery: 0,
            costs: new[] { ("mana", 1L) }));
        original.Reservations.SetAvailable("mana", 3);
        original.FakeClock.SetTime(1, 0);
        Result<StableId> requested = original.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = original.DrainEvents();
        original.FakeClock.SetTime(2, 3);
        SkillCastSnapshot snapshot = original.Machine.ExportSnapshot();
        Assert.Equal(7, snapshot.Timers.Single().RemainingUnits);
        Assert.Equal(CastState.Channeling, snapshot.Casts.Single().Instance.State);
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(original, 2, 3);
        Assert.True(restored.Machine.RestoreSnapshot(snapshot).IsSuccess);

        original.FakeClock.SetTime(4, 10);
        restored.FakeClock.SetTime(4, 10);
        Assert.True(original.Machine.OnTimerFired(original.PopDue(10).Single()).IsSuccess);
        Assert.True(restored.Machine.OnTimerFired(restored.PopDue(10).Single()).IsSuccess);

        CastInstance restoredCast = restored.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, restoredCast.State);
        Assert.Equal(4, restoredCast.StateSinceTick);
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(requested.Value).Value,
            restoredCast);
        SkillCastAssert.EventsEqual(original.DrainEvents(), restored.DrainEvents());
        Assert.Single(restored.Reservations.CommitCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(1), restored.Reservations.Committed("mana"));
        Assert.Empty(restored.PopDue(100));
    }

    [Fact]
    public void RestoreSnapshot_MidRecoveryContinuation_KeepsCommittedResourcesAndCompletesOnce()
    {
        SkillCastTestHarness original = new();
        SkillDefinition definition = original.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 10,
            costs: new[] { ("mana", 2L) }));
        original.Reservations.SetAvailable("mana", 5);
        original.FakeClock.SetTime(1, 0);
        Result<StableId> requested = original.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = original.DrainEvents();
        original.FakeClock.SetTime(2, 4);
        SkillCastSnapshot snapshot = original.Machine.ExportSnapshot();
        Assert.Equal(6, snapshot.Timers.Single().RemainingUnits);
        Assert.Equal(CastState.Recovery, snapshot.Casts.Single().Instance.State);
        Assert.True(snapshot.Casts.Single().ResourcesCommitted);
        Assert.False(snapshot.Casts.Single().ResourcesReleased);
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(original, 2, 4);
        Assert.True(restored.Machine.RestoreSnapshot(snapshot).IsSuccess);

        original.FakeClock.SetTime(3, 10);
        restored.FakeClock.SetTime(3, 10);
        Assert.True(original.Machine.OnTimerFired(original.PopDue(10).Single()).IsSuccess);
        Result<SkillCastTimerOutcome> restoredOutcome = restored.Machine.OnTimerFired(restored.PopDue(10).Single());

        Assert.True(restoredOutcome.IsSuccess, restoredOutcome.Error.Message);
        Assert.Equal(CastState.Completed, restored.Machine.GetCast(requested.Value).Value.State);
        SkillCastAssert.InstancesEqual(
            original.Machine.GetCast(requested.Value).Value,
            restored.Machine.GetCast(requested.Value).Value);
        SkillCastAssert.EventsEqual(original.DrainEvents(), restored.DrainEvents());
        Assert.Single(original.Reservations.CommitCalls);
        Assert.Empty(restored.Reservations.CommitCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(2), restored.Reservations.Committed("mana"));
        Result<StableId> replay = restored.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.Equal(requested.Value, replay.Value);
        Assert.Empty(restored.Reservations.ReserveCalls);
    }

    [Fact]
    public void RestoreSnapshot_PreservesIdempotencyAndAllowsCancelAfterRestore()
    {
        SkillCastTestHarness original = new();
        SkillDefinition definition = original.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        original.Reservations.SetAvailable("mana", 3);
        original.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(3),
            target);
        Result<StableId> requested = original.Machine.RequestCast(request);
        Assert.True(requested.IsSuccess);
        _ = original.DrainEvents();
        SkillCastSnapshot snapshot = original.Machine.ExportSnapshot();
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(original, 1, 0);
        Assert.True(restored.Machine.RestoreSnapshot(snapshot).IsSuccess);

        Result<StableId> replay = restored.Machine.RequestCast(request);

        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.Equal(requested.Value, replay.Value);
        Assert.Empty(restored.Reservations.ReserveCalls);
        Assert.Empty(restored.DrainEvents());
        Result<Unit> cancelResult = restored.Machine.Cancel(requested.Value, "after-restore");
        Assert.True(cancelResult.IsSuccess, cancelResult.Error.Message);
        Assert.Equal(CastState.Cancelled, restored.Machine.GetCast(requested.Value).Value.State);
        Assert.Single(restored.Reservations.ReleaseCalls);
        Assert.Equal(
            FakeReservationTokenState.Released,
            restored.Reservations.StateOf(restored.Machine.GetCast(requested.Value).Value.ResourceReservations[0]));
    }

    [Fact]
    public void ExportSnapshot_RemainingUnits_TracksCurrentClockUnits()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10));
        harness.FakeClock.SetTime(1, 0);
        Assert.True(harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3))).IsSuccess);

        harness.FakeClock.SetTime(1, 4);
        long? first = harness.Machine.ExportSnapshot().Timers.Single().RemainingUnits;
        harness.FakeClock.SetTime(1, 7);
        long? second = harness.Machine.ExportSnapshot().Timers.Single().RemainingUnits;

        Assert.Equal(6, first);
        Assert.Equal(3, second);
    }

    [Fact]
    public void RestoreSnapshot_NullSnapshot_ReturnsInvalidArgument()
    {
        SkillCastTestHarness harness = new();

        Result<Unit> result = harness.Machine.RestoreSnapshot(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_UnknownSchema_ReturnsSchemaMismatchAndPreservesCurrentState()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = CreateSingleCastHarness(out _, out StableId targetCastId);
        SkillCastSnapshot corrupt = snapshot with { Schema = new SchemaId("gsr.unknown.snapshot") };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        SkillCastAssert.InstancesEqual(
            BeforeCast(target, targetCastId),
            target.Machine.GetCast(targetCastId).Value);
    }

    [Fact]
    public void RestoreSnapshot_UnknownSchemaVersion_ReturnsSchemaMismatchAndPreservesCurrentState()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = CreateSingleCastHarness(out _, out StableId targetCastId);
        CastInstance before = target.Machine.GetCast(targetCastId).Value;
        SkillCastSnapshot corrupt = snapshot with { SchemaVersion = 99 };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        SkillCastAssert.InstancesEqual(before, target.Machine.GetCast(targetCastId).Value);
    }

    [Fact]
    public void RestoreSnapshot_UnknownDerivationAlgorithm_ReturnsSchemaMismatch()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshot corrupt = snapshot with
        {
            CastRequestDerivationId = "gsr.skills.cast-request.v2",
            CastRequestDerivationVersion = 2,
        };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_NullCollection_ReturnsCorruptData()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshot corrupt = snapshot with { Casts = null! };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_DuplicateCastEntry_ReturnsDuplicateIdentity()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshot corrupt = snapshot with
        {
            Casts = new[] { snapshot.Casts[0], snapshot.Casts[0] },
        };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_DuplicateTimerEntry_ReturnsDuplicateIdentity()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshot corrupt = snapshot with
        {
            Timers = new[] { snapshot.Timers[0], snapshot.Timers[0] },
        };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_CorruptStatePayload_ReturnsCorruptDataAndLeavesServiceEmpty()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshotEntry entry = snapshot.Casts[0];
        SkillCastSnapshot corrupt = snapshot with
        {
            Casts = new[]
            {
                entry with
                {
                    Instance = entry.Instance with { StatePayload = new byte[3] },
                },
            },
        };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
        Assert.False(target.Machine.IsWorldFaulted);
    }

    [Fact]
    public void RestoreSnapshot_MissingDefinition_ReturnsCorruptData()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshot corrupt = snapshot with
        {
            Definitions = Array.Empty<SkillDefinition>(),
        };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_DefinitionContentMismatch_ReturnsValidationFailed()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillDefinition originalDefinition = source.Definitions.Enumerate().Single();
        SkillCastTestHarness target = new();
        target.AddDefinition(originalDefinition with
        {
            Timing = new SkillCastTiming(
                new TimeDuration(SkillCastTestIds.GameDomain, 99),
                new TimeDuration(SkillCastTestIds.GameDomain, 0),
                new TimeDuration(SkillCastTestIds.GameDomain, 0)),
        });
        target.Reservations.CopyStateFrom(source.Reservations);
        target.FakeClock.SetTime(1, 0);

        Result<Unit> result = target.Machine.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_CorruptReservationKey_ReturnsCorruptData()
    {
        SkillCastTestHarness source = CreateMultiCostSourceHarness(out SkillCastSnapshot snapshot);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshotEntry entry = snapshot.Casts[0];
        SkillCastReservationSnapshot originalReservation = entry.Reservations[0];
        SkillCastSnapshot corrupt = snapshot with
        {
            Casts = new[]
            {
                entry with
                {
                    Reservations = new[]
                    {
                        originalReservation with { ReserveKey = new Gsr.Abstractions.Commands.IdempotencyKey("tampered") },
                        entry.Reservations[1],
                    },
                },
            },
        };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_CorruptPendingEventSequence_ReturnsCorruptData()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        CastRequested requestedEvent = Assert.IsType<CastRequested>(snapshot.PendingEvents[0]);
        CastRequested corruptEvent = requestedEvent with { EventSequence = 99 };
        List<ISkillCastEvent> events = new(snapshot.PendingEvents);
        events[0] = corruptEvent;
        SkillCastSnapshot corrupt = snapshot with { PendingEvents = events };

        Result<Unit> result = target.Machine.RestoreSnapshot(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_NonEmptyService_ReturnsInvalidStateAndPreservesCurrentState()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out _);
        SkillCastTestHarness target = CreateSingleCastHarness(out _, out StableId targetCastId);
        CastInstance before = target.Machine.GetCast(targetCastId).Value;

        Result<Unit> result = target.Machine.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        SkillCastAssert.InstancesEqual(before, target.Machine.GetCast(targetCastId).Value);
        Assert.Single(target.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RestoreSnapshot_RepeatedRestoreOnRestoredService_RejectedAndStateUnchanged()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out StableId sourceCastId);
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        Assert.True(restored.Machine.RestoreSnapshot(snapshot).IsSuccess);
        _ = restored.DrainEvents();
        CastInstance before = restored.Machine.GetCast(sourceCastId).Value;

        Result<Unit> repeat = restored.Machine.RestoreSnapshot(snapshot);

        Assert.False(repeat.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, repeat.Error.Code);
        SkillCastAssert.InstancesEqual(before, restored.Machine.GetCast(sourceCastId).Value);
        Assert.Empty(restored.DrainEvents());
        Assert.Single(restored.Machine.ExportSnapshot().Timers);
    }

    [Fact]
    public void RestoreSnapshot_TimerKindMissing_ReturnsNotFoundAndLeavesStateEmpty()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out StableId castId);
        SkillDefinition definition = source.Definitions.Enumerate().Single();
        SkillCastTestHarness target = new(registerTimerKind: false);
        target.AddDefinition(definition);
        target.Reservations.CopyStateFrom(source.Reservations);
        target.FakeClock.SetTime(1, 0);

        Result<Unit> result = target.Machine.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(ErrorCode.NotFound, target.Machine.GetCast(castId).Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
        Assert.Empty(target.Machine.ExportSnapshot().Timers);
        Assert.False(target.Machine.IsWorldFaulted);
    }

    [Fact]
    public void RestoreSnapshot_TimerAlreadyPresent_ReturnsDuplicateIdentityAndPreservesEmptyState()
    {
        SkillCastTestHarness source = CreateSingleCastHarness(out SkillCastSnapshot snapshot, out StableId castId);
        SkillCastTestHarness target = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        Assert.True(target.TimersConcrete.Restore(snapshot.Timers[0].Record).IsSuccess);

        Result<Unit> result = target.Machine.RestoreSnapshot(snapshot);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(ErrorCode.NotFound, target.Machine.GetCast(castId).Error.Code);
        Assert.Empty(target.Machine.ExportSnapshot().Casts);
        Assert.Single(target.PopDue(10));
    }

    private static SkillCastTestHarness CreateSingleCastHarness(
        out SkillCastSnapshot snapshot,
        out StableId castId)
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 3);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        castId = requested.Value;
        snapshot = harness.Machine.ExportSnapshot();
        return harness;
    }

    private static SkillCastTestHarness CreateMultiCostSourceHarness(out SkillCastSnapshot snapshot)
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("alpha", 1L), ("mana", 2L) }));
        harness.Reservations.SetAvailable("alpha", 3);
        harness.Reservations.SetAvailable("mana", 3);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        snapshot = harness.Machine.ExportSnapshot();
        return harness;
    }

    private static CastInstance BeforeCast(SkillCastTestHarness harness, StableId castId)
    {
        return harness.Machine.GetCast(castId).Value;
    }
}
