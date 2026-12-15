using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Fields.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class SoilFertilityBatchTests
{
    [Fact]
    public void AddSoilAmendments_MultiplePlotsAcrossChunks_CommitsAtomicallyWithSortedChunksAndEvents()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(edgeLength: 4);
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        ObjectRef plot3 = SoilTestSupport.PlotRef(3);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 4, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: -1, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot3, x: 0, y: 4, z: 0);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot3, SoilTestSupport.Fixed(7), null, 1),
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(5), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(6), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertAccepted(result);
        Assert.Null(result.NewVersion);
        Assert.Equal(3, result.Events.Count);
        Assert.Equal(plot1, SoilTestSupport.DecodeChanged(result.Events[0]).Plot);
        Assert.Equal(plot2, SoilTestSupport.DecodeChanged(result.Events[1]).Plot);
        Assert.Equal(plot3, SoilTestSupport.DecodeChanged(result.Events[2]).Plot);
        Assert.Equal([0U, 1U, 2U], result.Events.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 4, 0, 0));
        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(store, definition.Field, -1, 0, 0));
        Assert.Equal(SoilTestSupport.Fixed(7), SoilTestSupport.ReadValue(store, definition.Field, 0, 4, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(2, handler.ReadPlotVersion(plot2).Value);
        Assert.Equal(2, handler.ReadPlotVersion(plot3).Value);
        IReadOnlyList<FieldChunkKey> orderedChunks = Assert.Single(recording.AtomicCommitChunkOrders);
        FieldChunkKey expectedChunk1 = new(SoilTestSupport.FieldId, -1, 0, 0);
        FieldChunkKey expectedChunk2 = new(SoilTestSupport.FieldId, 0, 1, 0);
        FieldChunkKey expectedChunk3 = new(SoilTestSupport.FieldId, 1, 0, 0);
        Assert.Equal([expectedChunk1, expectedChunk2, expectedChunk3], orderedChunks);
        Assert.Equal(1, store.GetChunkVersion(expectedChunk1));
        Assert.Equal(1, store.GetChunkVersion(expectedChunk2));
        Assert.Equal(1, store.GetChunkVersion(expectedChunk3));
    }

    [Fact]
    public void AddSoilAmendments_TwoPlotsInSameChunk_GroupsIntoOneAtomicBatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(edgeLength: 4);
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 3, y: 3, z: 3);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(4), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(8), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertAccepted(result);
        IReadOnlyList<FieldChunkKey> chunks = Assert.Single(recording.AtomicCommitChunkOrders);
        FieldChunkKey chunk = Assert.Single(chunks);
        Assert.Equal(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0), chunk);
        Assert.Equal(1, store.GetChunkVersion(chunk));
        Assert.Equal(SoilTestSupport.Fixed(4), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(SoilTestSupport.Fixed(8), SoilTestSupport.ReadValue(store, definition.Field, 3, 3, 3));
        Assert.Equal(2, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(2, handler.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void AddSoilAmendments_DuplicatePlot_RejectsWholeBatchWithoutWrites()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot, SoilTestSupport.Fixed(4), null, 1),
                new SoilAmendmentBatchItem(plot, SoilTestSupport.Fixed(5), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.DuplicatePlot);
        Assert.Empty(recording.AtomicCommitChunkOrders);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendments_DuplicateSoilCell_RejectsWholeBatchWithoutWrites()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 1, y: 1, z: 1);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 1, z: 1);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(4), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(5), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.DuplicateSoilCell);
        Assert.Empty(recording.AtomicCommitChunkOrders);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 1, 1, 1));
        Assert.Equal(1, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(1, handler.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void AddSoilAmendments_LaterPlotStaleExpectedVersion_RejectsWholeBatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 0, z: 0);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(4), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(5), null, 9),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            AgricultureErrorReasons.ExpectedVersionMismatch);
        Assert.Empty(recording.AtomicCommitChunkOrders);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 1, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(1, handler.ReadPlotVersion(plot2).Value);
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendments_LaterPlotOutOfRange_RejectsWholeBatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: 0, maximum: 10);
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 0, z: 0);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(5), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(11), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOutOfRange);
        Assert.Empty(recording.AtomicCommitChunkOrders);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 1, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(1, handler.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void AddSoilAmendments_LaterPlotOverflow_RejectsWholeBatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.RawDefinition(long.MinValue, long.MaxValue);
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 0, z: 0);
        SoilTestSupport.WriteValue(store, definition.Field, 1, 0, 0, SoilTestSupport.Raw(long.MaxValue));
        long chunkVersionBefore = store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0));
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(5), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Raw(1), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOverflow);
        Assert.Empty(recording.AtomicCommitChunkOrders);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(SoilTestSupport.Raw(long.MaxValue), SoilTestSupport.ReadValue(store, definition.Field, 1, 0, 0));
        Assert.Equal(chunkVersionBefore, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        Assert.Equal(1, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(1, handler.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void AddSoilAmendments_ChunkVersionConflictAtCommit_RejectsWholeBatchWithoutHandlerWrites()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(edgeLength: 4);
        FieldStore store = SoilTestSupport.Store(definition);
        PlotRegistry plots = new();
        SoilTestSupport.RegisterPlot(plots, SoilTestSupport.PlotRef(1), x: 4, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, SoilTestSupport.PlotRef(2), x: -1, y: 0, z: 0);
        bool competingWriteDone = false;
        RecordingFieldStore recording = new(store, self =>
        {
            if (competingWriteDone)
            {
                return;
            }

            competingWriteDone = true;
            SoilTestSupport.WriteValue(self.Inner, definition.Field, -1, 0, 0, SoilTestSupport.Fixed(42));
        });
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(5), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(6), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            FieldErrorReasons.ExpectedVersionMismatch);
        Assert.Single(recording.AtomicCommitChunkOrders);
        Assert.True(competingWriteDone);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 4, 0, 0));
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 1, 0, 0)));
        Assert.Equal(SoilTestSupport.Fixed(42), SoilTestSupport.ReadValue(store, definition.Field, -1, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, -1, 0, 0)));
        Assert.Equal(1, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(1, handler.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void AddSoilAmendments_CrossesThresholdsForMultiplePlots_EmitsDeterministicEventOrder()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 0, z: 0);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(6), null, 1),
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(6), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(4, result.Events.Count);
        Assert.Equal([0U, 1U, 2U, 3U], result.Events.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(plot1, SoilTestSupport.DecodeChanged(result.Events[0]).Plot);
        Assert.Equal(plot1, SoilTestSupport.DecodeThreshold(result.Events[1]).Plot);
        Assert.Equal("mid", SoilTestSupport.DecodeThreshold(result.Events[1]).ThresholdId);
        Assert.Equal(plot2, SoilTestSupport.DecodeChanged(result.Events[2]).Plot);
        Assert.Equal("mid", SoilTestSupport.DecodeThreshold(result.Events[3]).ThresholdId);
    }

    [Fact]
    public void AddSoilAmendments_ReplaySameBatch_ReturnsOriginalResultWithoutRepeat()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 0, z: 0);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(4), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(5), null, 1),
            ]);

        CommandResult first = SoilTestSupport.Execute(handler, command);
        CommandResult replay = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertAccepted(first);
        SoilTestSupport.AssertAccepted(replay);
        Assert.Equal(first.Events.Count, replay.Events.Count);
        for (int index = 0; index < first.Events.Count; index++)
        {
            Assert.Equal(first.Events[index].Id, replay.Events[index].Id);
            Assert.Equal(first.Events[index].Payload.ToArray(), replay.Events[index].Payload.ToArray());
        }

        Assert.Equal(SoilTestSupport.Fixed(4), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 1, 0, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot1).Value);
        Assert.Equal(2, handler.ReadPlotVersion(plot2).Value);
        Assert.Equal(1, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendments_SameKeyDifferentBatch_ReturnsIdempotencyConflict()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 1, y: 0, z: 0);
        AddSoilAmendmentsCommand first = SoilTestSupport.BatchCommand(
            [new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(4), null, 1)],
            ordinal: 10,
            idempotencyKey: "batch.shared");
        CommandResult accepted = SoilTestSupport.Execute(handler, first);
        Assert.True(accepted.Accepted, accepted.Reason);

        AddSoilAmendmentsCommand conflicting = SoilTestSupport.BatchCommand(
            [new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(5), null, 1)],
            ordinal: 11,
            idempotencyKey: "batch.shared");
        CommandResult result = SoilTestSupport.Execute(handler, conflicting);

        SoilTestSupport.AssertRejected(result, ErrorCode.DuplicateIdentity, AgricultureErrorReasons.IdempotencyConflict);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 1, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void AddSoilAmendments_EmptyOrNullItems_ReturnsValidationFailure()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out _);
        AddSoilAmendmentsCommand empty = SoilTestSupport.BatchCommand([]);
        AddSoilAmendmentsCommand nullItems = SoilTestSupport.BatchCommand([]) with { Amendments = null! };

        CommandResult emptyResult = SoilTestSupport.Execute(handler, empty);
        CommandResult nullResult = SoilTestSupport.Execute(handler, nullItems);

        SoilTestSupport.AssertRejected(emptyResult, ErrorCode.ValidationFailed, AgricultureErrorReasons.EmptyAmendments);
        SoilTestSupport.AssertRejected(nullResult, ErrorCode.InvalidArgument, AgricultureErrorReasons.InvalidAmendmentItem);
    }

    [Fact]
    public void AddSoilAmendments_ExtremeCoordinates_CommitsBothBoundaryChunks()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(edgeLength: 4);
        FieldStore store = SoilTestSupport.Store(definition);
        RecordingFieldStore recording = new(store);
        PlotRegistry plots = new();
        SoilFertilityCommandHandler handler = new(recording, plots, definition);
        ObjectRef plotMin = SoilTestSupport.PlotRef(1);
        ObjectRef plotMax = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plotMin, x: int.MinValue, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plotMax, x: int.MaxValue, y: 0, z: 0);
        AddSoilAmendmentsCommand command = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plotMin, SoilTestSupport.Fixed(3), null, 1),
                new SoilAmendmentBatchItem(plotMax, SoilTestSupport.Fixed(4), null, 1),
            ]);

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(
            SoilTestSupport.Fixed(3),
            SoilTestSupport.ReadValue(store, definition.Field, int.MinValue, 0, 0));
        Assert.Equal(
            SoilTestSupport.Fixed(4),
            SoilTestSupport.ReadValue(store, definition.Field, int.MaxValue, 0, 0));
        FieldChunkKey minChunk = new(SoilTestSupport.FieldId, -536870912, 0, 0);
        FieldChunkKey maxChunk = new(SoilTestSupport.FieldId, 536870911, 0, 0);
        Assert.Equal(1, store.GetChunkVersion(minChunk));
        Assert.Equal(1, store.GetChunkVersion(maxChunk));
        IReadOnlyList<FieldChunkKey> committed = Assert.Single(recording.AtomicCommitChunkOrders);
        Assert.Equal([minChunk, maxChunk], committed);
    }
}
