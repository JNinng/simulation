using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Fields.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class SoilFertilitySnapshotTests
{
    [Fact]
    public void Capture_ValidState_ProducesRequiredDeterministicChunk()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(plots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(plots, plot2, x: 4, y: 0, z: 0);
        CommandResult amendment = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot1, 6, expectedVersion: 1, ordinal: 1));
        Assert.True(amendment.Accepted, amendment.Reason);
        AgricultureSnapshotParticipant participant = new(handler);
        SnapshotContext context = SoilTestSupport.SnapshotContext(completedTick: 7, generation: 2);

        IReadOnlyList<SnapshotChunk> chunks = participant.Capture(in context);
        IReadOnlyList<SnapshotChunk> secondChunks = participant.Capture(in context);

        Assert.Equal("gsr.agriculture", participant.ParticipantId);
        Assert.Equal(300, participant.CaptureOrder);
        SnapshotChunk chunk = Assert.Single(chunks);
        Assert.Equal(AgricultureSnapshotSchema.ChunkId, chunk.ChunkId);
        Assert.Equal(AgricultureSnapshotSchema.Schema, chunk.Schema);
        Assert.Equal(AgricultureSnapshotSchema.SchemaVersion, chunk.SchemaVersion);
        Assert.Equal("gsr.agriculture", chunk.OwnerModuleId);
        Assert.True(chunk.Required);
        Assert.NotEmpty(chunk.Payload.ToArray());
        Assert.True(AgricultureSnapshotSchema.MatchesChecksum(chunk.Payload.Span, chunk.Checksum));
        Assert.Equal(chunk.Payload.ToArray(), Assert.Single(secondChunks).Payload.ToArray());
        Result<AgricultureSnapshot> decoded = AgricultureSnapshotCodec.Decode(chunk.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(SoilTestSupport.World, decoded.Value.World);
        Assert.Equal([plot1, plot2], decoded.Value.Plots.Select(plot => plot.Plot).ToArray());
        Assert.Equal(2, decoded.Value.Plots[0].Version);
        Assert.Equal(1, decoded.Value.Plots[1].Version);
        Assert.Equal(2U, decoded.Value.NextEventSequence);
        Assert.Single(decoded.Value.IdempotencyRecords);
        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
    }

    [Fact]
    public void Restore_ValidSnapshot_RestoresStateAndContinuesIdentically()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds:
            [
                SoilTestSupport.Threshold("mid", 5),
                SoilTestSupport.Threshold("high", 8),
            ]);
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out FieldStore sourceStore, out PlotRegistry sourcePlots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(sourcePlots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(sourcePlots, plot2, x: 4, y: 0, z: 0);
        CommandResult sourceFirst = SoilTestSupport.Execute(
            source,
            SoilTestSupport.Amendment(plot1, 6, expectedVersion: 1, ordinal: 1, causality: SoilTestSupport.Causality(1)));
        CommandResult sourceSecond = SoilTestSupport.Execute(
            source,
            SoilTestSupport.Amendment(plot2, 3, expectedVersion: 1, ordinal: 2, causality: SoilTestSupport.Causality(2)));
        Assert.True(sourceFirst.Accepted, sourceFirst.Reason);
        Assert.True(sourceSecond.Accepted, sourceSecond.Reason);
        SnapshotContext context = SoilTestSupport.SnapshotContext(completedTick: 10, generation: 3);
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));

        SoilFertilityFieldDefinition targetDefinition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("other", 1)]);
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(targetDefinition, out FieldStore targetStore, out PlotRegistry targetPlots);
        Result<Unit> restored = SoilTestSupport.RestoreChunks(target, [chunk], context);

        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.Equal([plot1, plot2], targetPlots.Enumerate().Select(plot => plot.Plot).ToArray());
        Assert.Equal(
            [SoilTestSupport.Fixed(5), SoilTestSupport.Fixed(8)],
            target.SoilDefinition.Thresholds.Select(threshold => threshold.Value).ToArray());
        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(SoilTestSupport.Fixed(3), SoilTestSupport.ReadValue(targetStore, definition.Field, 4, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(plot1).Value);
        Assert.Equal(2, target.ReadPlotVersion(plot2).Value);

        AddSoilAmendmentCommand nextCommand = SoilTestSupport.Amendment(
            plot1,
            3,
            expectedVersion: 2,
            ordinal: 3,
            causality: SoilTestSupport.Causality(3));
        CommandResult sourceNext = SoilTestSupport.Execute(source, nextCommand, SoilTestSupport.Context(tick: 20));
        CommandResult restoredNext = SoilTestSupport.Execute(target, nextCommand, SoilTestSupport.Context(tick: 20));

        SoilTestSupport.AssertAccepted(sourceNext);
        SoilTestSupport.AssertAccepted(restoredNext);
        Assert.Equal(sourceNext.NewVersion, restoredNext.NewVersion);
        Assert.Equal(sourceNext.Events.Count, restoredNext.Events.Count);
        Assert.Equal(2, restoredNext.Events.Count);
        for (int index = 0; index < sourceNext.Events.Count; index++)
        {
            Assert.Equal(sourceNext.Events[index].Id, restoredNext.Events[index].Id);
            Assert.Equal(sourceNext.Events[index].Type, restoredNext.Events[index].Type);
            Assert.Equal(sourceNext.Events[index].Sequence, restoredNext.Events[index].Sequence);
            Assert.Equal(sourceNext.Events[index].Payload.ToArray(), restoredNext.Events[index].Payload.ToArray());
        }

        Assert.Equal(
            SoilTestSupport.ReadValue(sourceStore, definition.Field, 0, 0, 0),
            SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(source.ReadPlotVersion(plot1).Value, target.ReadPlotVersion(plot1).Value);
    }

    [Fact]
    public void Capture_AfterRestore_ProducesIdenticalPayloadBytes()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(sourcePlots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(sourcePlots, plot2, x: -1, y: 0, z: 0);
        Assert.True(SoilTestSupport.Execute(source, SoilTestSupport.Amendment(plot1, 6, 1, 1)).Accepted);
        Assert.True(SoilTestSupport.Execute(source, SoilTestSupport.Amendment(plot2, 2, 1, 2)).Accepted);
        SnapshotContext context = SoilTestSupport.SnapshotContext(completedTick: 5, generation: 1);
        SnapshotChunk first = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));

        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);
        Assert.True(SoilTestSupport.RestoreChunks(target, [first], context).IsSuccess);
        SnapshotChunk second = Assert.Single(new AgricultureSnapshotParticipant(target).Capture(in context));

        Assert.Equal(first.Payload.ToArray(), second.Payload.ToArray());
        Assert.Equal(first.Checksum, second.Checksum);
    }

    [Fact]
    public void Restore_RetiredPlot_RemainsRetiredAndRejectsAmendment()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(sourcePlots, plot);
        Assert.True(SoilTestSupport.Execute(source, SoilTestSupport.Amendment(plot, 5, 1, 1)).Accepted);
        Result<PlotSnapshot> retired = sourcePlots.Retire(plot, expectedVersion: 2);
        Assert.True(retired.IsSuccess);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));

        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        Assert.True(SoilTestSupport.RestoreChunks(target, [chunk], context).IsSuccess);

        Result<PlotSnapshot> restoredPlot = targetPlots.Get(plot);
        Assert.True(restoredPlot.IsSuccess);
        Assert.Equal(PlotLandState.Retired, restoredPlot.Value.LandState);
        Assert.Equal(3, restoredPlot.Value.Version);
        CommandResult amendment = SoilTestSupport.Execute(
            target,
            SoilTestSupport.Amendment(plot, 1, expectedVersion: 3, ordinal: 2));
        SoilTestSupport.AssertRejected(amendment, ErrorCode.DomainRejected, AgricultureErrorReasons.PlotRetired);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(3, target.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void Restore_UnknownPlot_ReturnsNotFound()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        SoilTestSupport.RegisterPlot(sourcePlots, SoilTestSupport.PlotRef(1));
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);

        Assert.True(SoilTestSupport.RestoreChunks(target, [chunk], context).IsSuccess);
        Result<Fixed64> read = target.ReadSoilFertility(SoilTestSupport.PlotRef(9));

        SoilTestSupport.AssertFailure(read, ErrorCode.NotFound, AgricultureErrorReasons.PlotNotFound);
    }

    [Fact]
    public void Restore_IdempotencyReplayAfterRestore_ReturnsOriginalEventsWithoutWrite()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(sourcePlots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1);
        CommandResult original = SoilTestSupport.Execute(source, command, SoilTestSupport.Context(tick: 2));
        Assert.True(original.Accepted, original.Reason);
        SnapshotContext context = SoilTestSupport.SnapshotContext(completedTick: 2);
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out _);
        Assert.True(SoilTestSupport.RestoreChunks(target, [chunk], context).IsSuccess);
        long chunkVersionBefore = targetStore.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0));

        CommandResult replay = SoilTestSupport.Execute(target, command, SoilTestSupport.Context(tick: 50));

        SoilTestSupport.AssertAccepted(replay);
        Assert.Equal(2, replay.NewVersion);
        Assert.Equal(original.Events.Count, replay.Events.Count);
        for (int index = 0; index < original.Events.Count; index++)
        {
            Assert.Equal(original.Events[index].Id, replay.Events[index].Id);
            Assert.Equal(original.Events[index].Payload.ToArray(), replay.Events[index].Payload.ToArray());
        }

        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(chunkVersionBefore, targetStore.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        Assert.Equal(2, target.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void Restore_BatchIdempotencyRecord_RoundTripsAndReplays()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(sourcePlots, plot1, x: 0, y: 0, z: 0);
        SoilTestSupport.RegisterPlot(sourcePlots, plot2, x: 4, y: 0, z: 0);
        AddSoilAmendmentsCommand batch = SoilTestSupport.BatchCommand(
            [
                new SoilAmendmentBatchItem(plot1, SoilTestSupport.Fixed(4), null, 1),
                new SoilAmendmentBatchItem(plot2, SoilTestSupport.Fixed(6), null, 1),
            ]);
        CommandResult original = SoilTestSupport.Execute(source, batch);
        Assert.True(original.Accepted, original.Reason);
        SnapshotContext context = SoilTestSupport.SnapshotContext(completedTick: 3);
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out _);

        Assert.True(SoilTestSupport.RestoreChunks(target, [chunk], context).IsSuccess);
        CommandResult replay = SoilTestSupport.Execute(target, batch);

        SoilTestSupport.AssertAccepted(replay);
        Assert.Null(replay.NewVersion);
        Assert.Equal(original.Events.Count, replay.Events.Count);
        for (int index = 0; index < original.Events.Count; index++)
        {
            Assert.Equal(original.Events[index].Id, replay.Events[index].Id);
            Assert.Equal(original.Events[index].Payload.ToArray(), replay.Events[index].Payload.ToArray());
        }

        Assert.Equal(SoilTestSupport.Fixed(4), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(targetStore, definition.Field, 4, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(plot1).Value);
        Assert.Equal(2, target.ReadPlotVersion(plot2).Value);
    }

    [Fact]
    public void Restore_ThresholdConfigurationReplacesTargetDefinitionAndAffectsNextCrossing()
    {
        SoilFertilityFieldDefinition sourceDefinition = SoilTestSupport.Definition(
            minimum: -100,
            maximum: 100,
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(sourceDefinition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(sourcePlots, plot);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityFieldDefinition targetDefinition = SoilTestSupport.Definition(
            minimum: -1,
            maximum: 1,
            thresholds: [SoilTestSupport.Threshold("other", 99)]);
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(targetDefinition, out FieldStore targetStore, out _);

        Result<Unit> restored = SoilTestSupport.RestoreChunks(target, [chunk], context);
        CommandResult amendment = SoilTestSupport.Execute(
            target,
            SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1));

        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.Equal(
            [SoilTestSupport.Fixed(5)],
            target.SoilDefinition.Thresholds.Select(threshold => threshold.Value).ToArray());
        Assert.Equal("mid", target.SoilDefinition.Thresholds[0].ThresholdId);
        SoilTestSupport.AssertAccepted(amendment);
        Assert.Equal(2, amendment.Events.Count);
        Assert.Equal("mid", SoilTestSupport.DecodeThreshold(amendment.Events[1]).ThresholdId);
        Assert.Equal(SoilTestSupport.Fixed(6), SoilTestSupport.ReadValue(targetStore, sourceDefinition.Field, 0, 0, 0));
    }

    [Fact]
    public void Capture_EmptyState_RestoresEmptyState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out _);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out PlotRegistry targetPlots);

        Result<Unit> restored = SoilTestSupport.RestoreChunks(target, [chunk], context);
        SnapshotChunk recaptured = Assert.Single(new AgricultureSnapshotParticipant(target).Capture(in context));

        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.Empty(targetPlots.Enumerate());
        Assert.Equal(chunk.Payload.ToArray(), recaptured.Payload.ToArray());
    }

    [Fact]
    public void Restore_PopulatesIdentityDirectoryAndRestoreReferencesValidatesThem()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(sourcePlots, plot);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);
        AgricultureSnapshotParticipant participant = new(target);
        RestoreIdentityDirectory identities = new(SoilTestSupport.World);

        Result<Unit> primary = participant.RestorePrimary(in context, [chunk], identities);
        Result<RestoreLocator> locator = identities.Find(plot);

        Assert.True(primary.IsSuccess, primary.Error.Message);
        Assert.True(locator.IsSuccess);
        Assert.Equal(plot.Kind, locator.Value.Kind);
        Assert.Equal(new RestoreStoreId(AgricultureSnapshotSchema.PlotStoreIdValue), locator.Value.Store);
        Assert.Equal(plot.Id, locator.Value.OwnerRecordId);
        Result<Unit> references = participant.RestoreReferences(in context, identities);
        Result<Unit> validated = participant.ValidateRestored(in context);
        Assert.True(references.IsSuccess, references.Error.Message);
        Assert.True(validated.IsSuccess, validated.Error.Message);
    }

    [Fact]
    public void RestoreReferences_PlotMissingFromIdentityDirectory_ReturnsNotFound()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out PlotRegistry targetPlots);
        SoilTestSupport.RegisterPlot(targetPlots, SoilTestSupport.PlotRef(1));
        AgricultureSnapshotParticipant participant = new(target);
        SnapshotContext context = SoilTestSupport.SnapshotContext();

        Result<Unit> result = participant.RestoreReferences(in context, new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.NotFound, AgricultureErrorReasons.MissingRestoreIdentity);
    }

    [Fact]
    public void Restore_CorruptChecksum_ReturnsCorruptDataAndKeepsCurrentState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        SoilTestSupport.RegisterPlot(sourcePlots, SoilTestSupport.PlotRef(1));
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk validChunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        byte[] corruptedPayload = validChunk.Payload.ToArray();
        corruptedPayload[^1] ^= 0xFF;
        SnapshotChunk corruptChunk = validChunk with { Payload = corruptedPayload };
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        ObjectRef existingPlot = SoilTestSupport.PlotRef(50);
        SoilTestSupport.RegisterPlot(targetPlots, existingPlot, x: 2, y: 0, z: 0);
        CommandResult prior = SoilTestSupport.Execute(
            target,
            SoilTestSupport.Amendment(existingPlot, 7, expectedVersion: 1, ordinal: 77));
        Assert.True(prior.Accepted, prior.Reason);
        long chunkVersionBefore = targetStore.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0));
        AgricultureSnapshotParticipant participant = new(target);

        Result<Unit> result = participant.RestorePrimary(
            in context,
            [corruptChunk],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.CorruptData, AgricultureErrorReasons.SnapshotChecksumMismatch);
        Assert.Equal(SoilTestSupport.Fixed(7), SoilTestSupport.ReadValue(targetStore, definition.Field, 2, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(existingPlot).Value);
        Assert.Equal(1, targetStore.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        Assert.Equal(chunkVersionBefore, targetStore.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        CommandResult followUp = SoilTestSupport.Execute(
            target,
            SoilTestSupport.Amendment(existingPlot, 1, expectedVersion: 2, ordinal: 78));
        SoilTestSupport.AssertAccepted(followUp);
    }

    [Fact]
    public void Restore_CorruptPayloadWithValidChecksum_ReturnsCorruptDataAndKeepsCurrentState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        SoilTestSupport.RegisterPlot(sourcePlots, SoilTestSupport.PlotRef(1));
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk validChunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        byte[] truncated = validChunk.Payload.ToArray()[..^5];
        SnapshotChunk corruptChunk = validChunk with
        {
            Payload = truncated,
            Checksum = AgricultureSnapshotSchema.ComputeChecksum(truncated),
        };
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        ObjectRef existingPlot = SoilTestSupport.PlotRef(60);
        SoilTestSupport.RegisterPlot(targetPlots, existingPlot);
        CommandResult prior = SoilTestSupport.Execute(
            target,
            SoilTestSupport.Amendment(existingPlot, 3, expectedVersion: 1, ordinal: 80));
        Assert.True(prior.Accepted, prior.Reason);
        AgricultureSnapshotParticipant participant = new(target);

        Result<Unit> result = participant.RestorePrimary(
            in context,
            [corruptChunk],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(SoilTestSupport.Fixed(3), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(existingPlot).Value);
    }

    [Fact]
    public void Restore_UnknownSchema_ReturnsSchemaMismatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out _);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);
        AgricultureSnapshotParticipant participant = new(target);

        Result<Unit> result = participant.RestorePrimary(
            in context,
            [valid with { Schema = new SchemaId("gsr.agriculture.unknown") }],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, AgricultureErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_UnsupportedSchemaVersion_ReturnsSchemaMismatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out _);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);
        AgricultureSnapshotParticipant participant = new(target);

        Result<Unit> result = participant.RestorePrimary(
            in context,
            [valid with { SchemaVersion = 2 }],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.SchemaMismatch, AgricultureErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_WrongOwnerModule_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out _);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);
        AgricultureSnapshotParticipant participant = new(target);

        Result<Unit> result = participant.RestorePrimary(
            in context,
            [valid with { OwnerModuleId = "gsr.other" }],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.SnapshotChunkInvalid);
    }

    [Fact]
    public void Restore_NonRequiredChunk_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out _);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out _);
        AgricultureSnapshotParticipant participant = new(target);

        Result<Unit> result = participant.RestorePrimary(
            in context,
            [valid with { Required = false }],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.SnapshotChunkInvalid);
    }

    [Fact]
    public void Restore_NoChunks_ReturnsValidationFailedWithoutChangingState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        ObjectRef existingPlot = SoilTestSupport.PlotRef(70);
        SoilTestSupport.RegisterPlot(targetPlots, existingPlot);
        Assert.True(SoilTestSupport.Execute(target, SoilTestSupport.Amendment(existingPlot, 4, 1, 71)).Accepted);

        SnapshotContext context = SoilTestSupport.SnapshotContext();
        Result<Unit> result = new AgricultureSnapshotParticipant(target).RestorePrimary(
            in context,
            [],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.SnapshotChunkMissing);
        Assert.Equal(SoilTestSupport.Fixed(4), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(existingPlot).Value);
    }

    [Fact]
    public void Restore_DuplicateChunk_ReturnsDuplicateIdentityWithoutChangingState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        SoilTestSupport.RegisterPlot(sourcePlots, SoilTestSupport.PlotRef(1));
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        ObjectRef existingPlot = SoilTestSupport.PlotRef(70);
        SoilTestSupport.RegisterPlot(targetPlots, existingPlot);
        Assert.True(SoilTestSupport.Execute(target, SoilTestSupport.Amendment(existingPlot, 4, 1, 71)).Accepted);

        Result<Unit> result = new AgricultureSnapshotParticipant(target).RestorePrimary(
            in context,
            [valid, valid],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        SoilTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, "Snapshot chunk identifier is duplicated.");
        Assert.Equal(SoilTestSupport.Fixed(4), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(existingPlot).Value);
    }

    [Fact]
    public void Restore_WrongWorldContext_ReturnsWrongWorldWithoutChangingState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        SoilTestSupport.RegisterPlot(sourcePlots, SoilTestSupport.PlotRef(1));
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        ObjectRef existingPlot = SoilTestSupport.PlotRef(70);
        SoilTestSupport.RegisterPlot(targetPlots, existingPlot);
        Assert.True(SoilTestSupport.Execute(target, SoilTestSupport.Amendment(existingPlot, 4, 1, 71)).Accepted);
        SnapshotContext otherWorldContext = context with { WorldId = SoilTestSupport.OtherWorld };

        Result<Unit> result = new AgricultureSnapshotParticipant(target).RestorePrimary(
            in otherWorldContext,
            [valid],
            new RestoreIdentityDirectory(SoilTestSupport.OtherWorld));

        SoilTestSupport.AssertFailure(result, ErrorCode.WrongWorld, AgricultureErrorReasons.SnapshotWorldMismatch);
        Assert.Equal(SoilTestSupport.Fixed(4), SoilTestSupport.ReadValue(targetStore, definition.Field, 0, 0, 0));
        Assert.Equal(2, target.ReadPlotVersion(existingPlot).Value);
    }

    [Fact]
    public void Restore_FailureDuringFieldRestore_KeepsCurrentHandlerStateIntact()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out _);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk valid = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        byte[] corrupted = valid.Payload.ToArray();
        corrupted[^1] ^= 0x7F;
        SnapshotChunk corrupt = valid with { Payload = corrupted };

        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out PlotRegistry targetPlots);
        ObjectRef existingPlot = SoilTestSupport.PlotRef(90);
        SoilTestSupport.RegisterPlot(targetPlots, existingPlot, x: 1, y: 1, z: 1);
        Assert.True(SoilTestSupport.Execute(target, SoilTestSupport.Amendment(existingPlot, 9, 1, 91)).Accepted);

        Result<Unit> failed = new AgricultureSnapshotParticipant(target).RestorePrimary(
            in context,
            [corrupt],
            new RestoreIdentityDirectory(SoilTestSupport.World));

        Assert.False(failed.IsSuccess);
        Assert.Equal(SoilTestSupport.Fixed(9), SoilTestSupport.ReadValue(targetStore, definition.Field, 1, 1, 1));
        Assert.Equal(2, target.ReadPlotVersion(existingPlot).Value);
        CommandResult continuation = SoilTestSupport.Execute(
            target,
            SoilTestSupport.Amendment(existingPlot, 1, 2, 92));
        SoilTestSupport.AssertAccepted(continuation);
        Assert.Equal(SoilTestSupport.Fixed(10), SoilTestSupport.ReadValue(targetStore, definition.Field, 1, 1, 1));
    }

    [Fact]
    public void Restore_PlotWithOwnerAndAnchor_RestoresOptionalFields()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out _, out PlotRegistry sourcePlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        ObjectRef owner = SoilTestSupport.OtherRef(5, kind: "gsr.test.owner");
        SpatialAnchor anchor = new(new SpatialFrameId("gsr.frame.world"), new SpatialCoordinate(11, 22, 0));
        SoilTestSupport.RegisterPlot(
            sourcePlots,
            plot,
            x: 2,
            y: 3,
            z: 4,
            owner: owner,
            landState: PlotLandState.Leased,
            anchor: anchor);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out _, out PlotRegistry targetPlots);

        Result<Unit> restored = SoilTestSupport.RestoreChunks(target, [chunk], context);
        Result<PlotSnapshot> restoredPlot = targetPlots.Get(plot);

        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.True(restoredPlot.IsSuccess, restoredPlot.Error.Message);
        Assert.Equal(owner, restoredPlot.Value.Owner);
        Assert.Equal(anchor, restoredPlot.Value.Anchor);
        Assert.Equal(PlotLandState.Leased, restoredPlot.Value.LandState);
        Assert.Equal(new PlotSoilCell(SoilTestSupport.FieldId, 2, 3, 4), restoredPlot.Value.SoilCell);
    }

    [Fact]
    public void Restore_SparseField_PreservesSparseDefinitionAndChunkState()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            sparse: true,
            minimum: -10,
            maximum: 10);
        SoilFertilityCommandHandler source = SoilTestSupport.Handler(definition, out FieldStore sourceStore, out PlotRegistry sourcePlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(sourcePlots, plot, x: 0, y: 0, z: 0);
        Assert.True(SoilTestSupport.Execute(source, SoilTestSupport.Amendment(plot, 5, 1, 1)).Accepted);
        SnapshotContext context = SoilTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(new AgricultureSnapshotParticipant(source).Capture(in context));
        SoilFertilityCommandHandler target = SoilTestSupport.Handler(definition, out FieldStore targetStore, out _);

        Result<Unit> restored = SoilTestSupport.RestoreChunks(target, [chunk], context);

        Assert.True(restored.IsSuccess, restored.Error.Message);
        FieldStoreSnapshot snapshot = targetStore.ExportSnapshot();
        FieldDefinition restoredField = Assert.Single(snapshot.Fields);
        Assert.True(restoredField.IsSparse);
        FieldChunkSnapshot restoredChunk = Assert.Single(snapshot.Chunks);
        Assert.True(restoredChunk.IsSparse);
        Assert.Equal(1, restoredChunk.Version);
        Assert.Single(restoredChunk.Cells);
        Assert.Single(sourceStore.ExportSnapshot().Chunks);
    }

    [Fact]
    public void SnapshotDtos_DoNotExposeRuntimeOnlyTypes()
    {
        Type[] dtoTypes =
        [
            typeof(AgricultureSnapshot),
            typeof(PlotSnapshot),
            typeof(SoilAmendmentIdempotencySnapshot),
            typeof(FieldStoreSnapshot),
            typeof(FieldChunkSnapshot),
        ];
        string[] forbiddenFragments = ["RuntimeHandle", "Delegate", "Task", "Thread", "IntPtr"];

        foreach (Type type in dtoTypes)
        {
            foreach (System.Reflection.PropertyInfo property in type.GetProperties())
            {
                string typeName = property.PropertyType.FullName ?? property.PropertyType.Name;
                foreach (string forbidden in forbiddenFragments)
                {
                    Assert.DoesNotContain(forbidden, typeName, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void SnapshotCodec_EmptyPayload_ReturnsCorruptData()
    {
        Result<AgricultureSnapshot> result = AgricultureSnapshotCodec.Decode(ReadOnlyMemory<byte>.Empty);

        SoilTestSupport.AssertFailure(result, ErrorCode.CorruptData, AgricultureErrorReasons.InvalidSnapshot);
    }

    [Fact]
    public void SnapshotSchema_ChecksumValidation_AcceptsCanonicalAndBareHex()
    {
        byte[] payload = [1, 2, 3, 4];
        string checksum = AgricultureSnapshotSchema.ComputeChecksum(payload);
        string bare = checksum["sha256:".Length..];

        Assert.StartsWith("sha256:", checksum, StringComparison.Ordinal);
        Assert.True(AgricultureSnapshotSchema.MatchesChecksum(payload, checksum));
        Assert.True(AgricultureSnapshotSchema.MatchesChecksum(payload, bare));
        Assert.False(AgricultureSnapshotSchema.MatchesChecksum(payload, "sha256:00"));
        Assert.False(AgricultureSnapshotSchema.MatchesChecksum(payload, null));
    }
}
