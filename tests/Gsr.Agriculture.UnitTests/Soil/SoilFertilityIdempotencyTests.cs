using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class SoilFertilityIdempotencyTests
{
    [Fact]
    public void AddSoilAmendment_ReplaySameCommand_ReturnsOriginalResultWithoutRepeatedWrite()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1);

        CommandResult first = SoilTestSupport.Execute(handler, command, SoilTestSupport.Context(tick: 3));
        CommandResult replay = SoilTestSupport.Execute(handler, command, SoilTestSupport.Context(tick: 99));

        SoilTestSupport.AssertAccepted(first);
        SoilTestSupport.AssertAccepted(replay);
        Assert.Equal(first.NewVersion, replay.NewVersion);
        Assert.Equal(first.Events.Count, replay.Events.Count);
        for (int index = 0; index < first.Events.Count; index++)
        {
            EventEnvelope original = first.Events[index];
            EventEnvelope repeated = replay.Events[index];
            Assert.Equal(original.Id, repeated.Id);
            Assert.Equal(original.Type, repeated.Type);
            Assert.Equal(original.SimulationTick, repeated.SimulationTick);
            Assert.Equal(original.Sequence, repeated.Sequence);
            Assert.Equal(original.Payload.ToArray(), repeated.Payload.ToArray());
        }

        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(1, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));

        CommandResult next = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 1, expectedVersion: 2, ordinal: 2));
        Assert.True(next.Accepted, next.Reason);
        Assert.Equal(2U, next.Events[0].Sequence);
    }

    [Fact]
    public void AddSoilAmendment_SameIdempotencyKeyDifferentAmount_ReturnsIdempotencyConflict()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand first = SoilTestSupport.Amendment(
            plot,
            5,
            expectedVersion: 1,
            ordinal: 1,
            idempotencyKey: "shared.key");
        CommandResult accepted = SoilTestSupport.Execute(handler, first);
        Assert.True(accepted.Accepted, accepted.Reason);

        AddSoilAmendmentCommand conflicting = SoilTestSupport.Amendment(
            plot,
            6,
            expectedVersion: 2,
            ordinal: 2,
            idempotencyKey: "shared.key");
        CommandResult result = SoilTestSupport.Execute(handler, conflicting);

        SoilTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, AgricultureErrorReasons.IdempotencyConflict);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_SameCommandIdDifferentRequest_ReturnsIdempotencyConflict()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plotOne = SoilTestSupport.PlotRef(1);
        ObjectRef plotTwo = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plotOne, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plotTwo, x: 1, y: 0, z: 0);
        CommandId commandId = SoilTestSupport.CommandId(1);
        AddSoilAmendmentCommand first = SoilTestSupport.Amendment(
            plotOne,
            5,
            expectedVersion: 1,
            ordinal: 1,
            idempotencyKey: "key.one",
            commandId: commandId);
        CommandResult accepted = SoilTestSupport.Execute(handler, first);
        Assert.True(accepted.Accepted, accepted.Reason);

        AddSoilAmendmentCommand conflicting = SoilTestSupport.Amendment(
            plotTwo,
            5,
            expectedVersion: 1,
            ordinal: 2,
            idempotencyKey: "key.two",
            commandId: commandId);
        CommandResult result = SoilTestSupport.Execute(handler, conflicting);

        SoilTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, AgricultureErrorReasons.IdempotencyConflict);
        Assert.Equal(Fixed64.Zero, handler.ReadSoilFertility(plotTwo).Value);
        Assert.Equal(1, handler.ReadPlotVersion(plotTwo).Value);
    }

    [Fact]
    public void AddSoilAmendment_SameIdempotencyKeyDifferentCommandId_ReturnsIdempotencyConflict()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand first = SoilTestSupport.Amendment(
            plot,
            5,
            expectedVersion: 1,
            ordinal: 1,
            idempotencyKey: "same.key");
        CommandResult accepted = SoilTestSupport.Execute(handler, first);
        Assert.True(accepted.Accepted, accepted.Reason);

        AddSoilAmendmentCommand conflicting = SoilTestSupport.Amendment(
            plot,
            5,
            expectedVersion: 2,
            ordinal: 2,
            idempotencyKey: "same.key");
        CommandResult result = SoilTestSupport.Execute(handler, conflicting);

        SoilTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, AgricultureErrorReasons.IdempotencyConflict);
    }

    [Fact]
    public void AddSoilAmendment_ReplayAfterPlotRetired_StillReturnsOriginalAcceptedResult()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1);
        CommandResult accepted = SoilTestSupport.Execute(handler, command);
        Assert.True(accepted.Accepted, accepted.Reason);
        Result<PlotSnapshot> retired = plots.Retire(plot, expectedVersion: 2);
        Assert.True(retired.IsSuccess, retired.Error.Message);

        CommandResult replay = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertAccepted(replay);
        Assert.Equal(accepted.NewVersion, replay.NewVersion);
        Assert.Equal(accepted.Events[0].Id, replay.Events[0].Id);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(3, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_RejectedExpectedVersion_IsNotRecordedSoCorrectedRetrySucceeds()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandId commandId = SoilTestSupport.CommandId(1);
        AddSoilAmendmentCommand rejectedAttempt = SoilTestSupport.Amendment(
            plot,
            5,
            expectedVersion: 9,
            ordinal: 1,
            idempotencyKey: "retry.key",
            commandId: commandId);
        CommandResult rejected = SoilTestSupport.Execute(handler, rejectedAttempt);
        SoilTestSupport.AssertRejected(
            rejected,
            ErrorCode.ConcurrencyConflict,
            AgricultureErrorReasons.ExpectedVersionMismatch);

        AddSoilAmendmentCommand corrected = rejectedAttempt with { ExpectedVersion = 1 };
        CommandResult accepted = SoilTestSupport.Execute(handler, corrected);

        SoilTestSupport.AssertAccepted(accepted);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
        CommandResult replay = SoilTestSupport.Execute(handler, corrected);
        Assert.Equal(accepted.Events[0].Id, replay.Events[0].Id);
    }

    [Fact]
    public void AddSoilAmendment_RejectedZeroAmount_IsNotRecordedSoCorrectedRetrySucceeds()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand rejectedAttempt = SoilTestSupport.Amendment(
            plot,
            Fixed64.Zero,
            expectedVersion: 1,
            ordinal: 1,
            idempotencyKey: "zero.key");
        CommandResult rejected = SoilTestSupport.Execute(handler, rejectedAttempt);
        SoilTestSupport.AssertRejected(rejected, ErrorCode.DomainRejected, AgricultureErrorReasons.ZeroAmendmentAmount);

        AddSoilAmendmentCommand corrected = rejectedAttempt with { Amount = SoilTestSupport.Fixed(1) };
        CommandResult accepted = SoilTestSupport.Execute(handler, corrected);

        SoilTestSupport.AssertAccepted(accepted);
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public async Task AddSoilAmendment_ConcurrentReplay_ExecutesOnceAndAllCallersSeeSameResult()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1);
        CommandResult[] results = new CommandResult[8];
        using ManualResetEventSlim start = new(false);
        Task[] tasks = new Task[results.Length];
        for (int index = 0; index < tasks.Length; index++)
        {
            int captured = index;
            tasks[index] = Task.Run(() =>
            {
                start.Wait();
                results[captured] = SoilTestSupport.Execute(handler, command);
            });
        }

        start.Set();
        await Task.WhenAll(tasks);

        Assert.All(results, result =>
        {
            Assert.True(result.Accepted, result.Reason);
            Assert.Equal(2, result.NewVersion);
            Assert.Single(result.Events);
        });
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        Assert.Single(results.Select(result => result.Events[0].Id).Distinct());
    }
}
