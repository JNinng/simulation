using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Agriculture.UnitTests.Soil;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

public sealed class CropSnapshotTests
{
    private sealed record SnapshotSource(
        CropTestSupport.CropEnvironment Environment,
        CropDefinition Definition,
        CropDefinition ExtraDefinition,
        ObjectRef Plot1,
        ObjectRef Plot2,
        StableId Crop1,
        StableId Crop2,
        CropSnapshot Snapshot,
        byte[] Bytes,
        CommandResult SeasonResult);

    [Fact]
    public void ExportSnapshot_ValidState_ContainsCanonicalStateAndEncodesDeterministically()
    {
        SnapshotSource source = CreateSnapshotSource();
        CropSnapshot snapshot = source.Snapshot;

        Assert.Equal(CropSnapshotSchema.Schema, snapshot.Schema);
        Assert.Equal(CropSnapshotSchema.SchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(CropTestSupport.World, snapshot.World);
        Assert.Equal(2, snapshot.Definitions.Count);
        Assert.Equal(source.ExtraDefinition, snapshot.Definitions[0]);
        Assert.Equal(source.Definition, snapshot.Definitions[1]);
        Assert.Equal([source.Plot1, source.Plot2], snapshot.Plots.Select(plot => plot.Plot).ToArray());
        Assert.Equal([source.Crop1, source.Crop2], snapshot.Crops.Select(crop => crop.CropId).ToArray());
        Assert.Equal(3, snapshot.CommandIdempotencyRecords.Count);
        CropQualityIdempotencyRecord qualityRecord = Assert.Single(snapshot.QualityIdempotencyRecords);
        Assert.Equal(CropTestSupport.Key("quality.key.1"), qualityRecord.IdempotencyKey);
        Assert.Equal(source.Crop1, qualityRecord.CropId);
        Assert.Equal(3, qualityRecord.ExpectedVersion);
        CropTimeDomainWatermark watermark = Assert.Single(snapshot.TimeWatermarks);
        Assert.Equal(CropTestSupport.TickDomain, watermark.TimeDomain);
        Assert.Equal(5, watermark.LastTick);
        Assert.Equal(5, watermark.LastUnits);
        Assert.Equal(6U, snapshot.NextEventSequence);

        byte[] secondEncoding = CropSnapshotCodec.Encode(source.Environment.Processor.ExportSnapshot()).Value;
        Assert.Equal(source.Bytes, secondEncoding);
        Result<CropSnapshot> decoded = CropSnapshotCodec.Decode(new ReadOnlyMemory<byte>(source.Bytes));
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(source.Bytes, CropSnapshotCodec.Encode(decoded.Value).Value);
        Assert.Equal(
            snapshot.Crops.ToArray(),
            decoded.Value.Crops.ToArray());
        Assert.Equal(snapshot.Definitions.ToArray(), decoded.Value.Definitions.ToArray());
        Assert.Equal(snapshot.Plots.ToArray(), decoded.Value.Plots.ToArray());
        Assert.Equal(snapshot.TimeWatermarks.ToArray(), decoded.Value.TimeWatermarks.ToArray());
        Assert.Equal(snapshot.NextEventSequence, decoded.Value.NextEventSequence);
        Assert.Equal(snapshot.CommandIdempotencyRecords.Count, decoded.Value.CommandIdempotencyRecords.Count);
        for (int index = 0; index < snapshot.CommandIdempotencyRecords.Count; index++)
        {
            CropCommandIdempotencyRecord left = snapshot.CommandIdempotencyRecords[index];
            CropCommandIdempotencyRecord right = decoded.Value.CommandIdempotencyRecords[index];
            Assert.Equal(left.CommandId, right.CommandId);
            Assert.Equal(left.IdempotencyKey, right.IdempotencyKey);
            Assert.Equal(left.SeasonOrdinal, right.SeasonOrdinal);
            Assert.Equal(left.Result.Events.Count, right.Result.Events.Count);
            for (int eventIndex = 0; eventIndex < left.Result.Events.Count; eventIndex++)
            {
                Assert.Equal(left.Result.Events[eventIndex].Id, right.Result.Events[eventIndex].Id);
                Assert.Equal(
                    left.Result.Events[eventIndex].Payload.ToArray(),
                    right.Result.Events[eventIndex].Payload.ToArray());
            }
        }

        CropTestSupport.CropEnvironment target = CropTestSupport.CreateEnvironment(
            soilDefinition: source.Environment.SoilDefinition);
        Result<Unit> restored = target.Processor.RestoreSnapshot(decoded.Value);

        Assert.True(restored.IsSuccess, restored.Error.Message);
        Assert.Equal(
            [source.Crop1, source.Crop2],
            target.Processor.EnumerateCrops().Select(crop => crop.CropId).ToArray());
        Assert.Equal(
            source.Environment.Processor.GetCropState(source.Crop1).Value,
            target.Processor.GetCropState(source.Crop1).Value);
        Assert.Equal(
            source.Environment.Processor.GetCropState(source.Crop2).Value,
            target.Processor.GetCropState(source.Crop2).Value);
        Assert.Equal(source.Environment.Plots.Enumerate().ToArray(), target.Plots.Enumerate().ToArray());
        Assert.Equal(source.Environment.Definitions.Enumerate().ToArray(), target.Definitions.Enumerate().ToArray());
        Assert.Equal(source.Bytes, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_ContinueGrowthAndNextSeason_MatchesUninterruptedRun()
    {
        CropDefinition definition = CropTestSupport.Definition(
            stagesPerSeason: 1,
            jitter: CropTestSupport.Quarter);
        CropTestSupport.CropEnvironment source = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(source, 1, x: 0, y: 0, z: 0);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(source, 2, x: 4, y: 0, z: 0);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(source, crop1, plot1, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(source, crop2, plot2, definition.Definition, ordinal: 2));
        CropTestSupport.SetSoil(source, plot1, Fixed64.One);
        CropTestSupport.SetSoil(source, plot2, CropTestSupport.Fixed(2));
        Result<CropGrowthTickResult> sourceTick = source.Processor.ProcessTick(CropTestSupport.Tick(5, 5));
        Assert.True(sourceTick.IsSuccess, sourceTick.Error.Message);
        ProcessCropSeasonCommand seasonOneCommand = CropTestSupport.SeasonCommand(
            "calendar.main",
            "spring",
            1,
            ordinal: 100,
            key: "season.key.100",
            causality: CropTestSupport.Causality(100));
        CommandContext seasonOneContext = CropTestSupport.Context(
            tick: 5,
            causality: CropTestSupport.Causality(100));
        CommandResult seasonOneResult = source.Processor.ProcessCropSeason(
            in seasonOneCommand,
            in seasonOneContext);
        CropTestSupport.AssertAccepted(seasonOneResult);
        Assert.Equal(6, seasonOneResult.Events.Count);
        CropState sourceCrop1Before = source.Processor.GetCropState(crop1).Value;
        CropState sourceCrop2Before = source.Processor.GetCropState(crop2).Value;
        SnapshotContext snapshotContext = new(CropTestSupport.World, 5, 1, "test-1.0", "content-hash-1");
        SnapshotChunk soilChunk = Assert.Single(
            new AgricultureSnapshotParticipant(source.SoilHandler).Capture(in snapshotContext));
        byte[] cropBytes = source.Processor.ExportSnapshotBytes().Value;

        CropTestSupport.CropEnvironment target = CropTestSupport.CreateEnvironment(
            world: CropTestSupport.World,
            random: new RngService(CropTestSupport.World, 0x0FEDCBA987654321UL),
            soilDefinition: source.SoilDefinition);
        Result<Unit> soilRestore = SoilTestSupport.RestoreChunks(
            target.SoilHandler,
            [soilChunk],
            snapshotContext);
        Assert.True(soilRestore.IsSuccess, soilRestore.Error.Message);
        Result<Unit> cropRestore = target.Processor.RestoreSnapshot(new ReadOnlyMemory<byte>(cropBytes));
        Assert.True(cropRestore.IsSuccess, cropRestore.Error.Message);
        Assert.Equal(sourceCrop1Before, target.Processor.GetCropState(crop1).Value);
        Assert.Equal(sourceCrop2Before, target.Processor.GetCropState(crop2).Value);
        Assert.Equal(cropBytes, target.Processor.ExportSnapshotBytes().Value);

        CommandResult sourceReplay = source.Processor.ProcessCropSeason(in seasonOneCommand, in seasonOneContext);
        CommandResult replay = target.Processor.ProcessCropSeason(in seasonOneCommand, in seasonOneContext);
        CropTestSupport.AssertAccepted(sourceReplay);
        CropTestSupport.AssertAccepted(replay);
        Assert.Equal(seasonOneResult.Events.Count, replay.Events.Count);
        AssertEventsEqual(sourceReplay.Events, replay.Events);
        Assert.Equal(seasonOneResult.Events.Count, sourceReplay.Events.Count);
        for (int index = 0; index < seasonOneResult.Events.Count; index++)
        {
            Assert.Equal(seasonOneResult.Events[index].Id, replay.Events[index].Id);
            Assert.Equal(seasonOneResult.Events[index].Sequence, replay.Events[index].Sequence);
            Assert.Equal(
                seasonOneResult.Events[index].Payload.ToArray(),
                replay.Events[index].Payload.ToArray());
        }

        Assert.Equal(sourceCrop1Before, target.Processor.GetCropState(crop1).Value);
        Assert.Equal(sourceCrop2Before, target.Processor.GetCropState(crop2).Value);
        ProcessCropSeasonCommand duplicateSeasonCommand = CropTestSupport.SeasonCommand(
            "calendar.main",
            "spring",
            1,
            ordinal: 101,
            key: "season.key.101",
            causality: CropTestSupport.Causality(101));
        CommandContext duplicateContext = CropTestSupport.Context(
            tick: 5,
            causality: CropTestSupport.Causality(101));
        CommandResult sourceDuplicate = source.Processor.ProcessCropSeason(
            in duplicateSeasonCommand,
            in duplicateContext);
        CommandResult duplicate = target.Processor.ProcessCropSeason(
            in duplicateSeasonCommand,
            in duplicateContext);
        CropTestSupport.AssertAccepted(sourceDuplicate);
        CropTestSupport.AssertAccepted(duplicate);
        Assert.Empty(sourceDuplicate.Events);
        Assert.Empty(duplicate.Events);
        Assert.Equal(sourceCrop1Before, target.Processor.GetCropState(crop1).Value);
        Assert.Equal(sourceCrop2Before, target.Processor.GetCropState(crop2).Value);

        Result<CropGrowthTickResult> sourceNextTick = source.Processor.ProcessTick(CropTestSupport.Tick(15, 15));
        Result<CropGrowthTickResult> targetNextTick = target.Processor.ProcessTick(CropTestSupport.Tick(15, 15));
        Assert.True(sourceNextTick.IsSuccess, sourceNextTick.Error.Message);
        Assert.True(targetNextTick.IsSuccess, targetNextTick.Error.Message);
        AssertEventsEqual(sourceNextTick.Value.Events, targetNextTick.Value.Events);
        Assert.Equal(source.Processor.GetCropState(crop1).Value, target.Processor.GetCropState(crop1).Value);
        Assert.Equal(source.Processor.GetCropState(crop2).Value, target.Processor.GetCropState(crop2).Value);
        Assert.Equal(4, source.Processor.GetCropState(crop1).Value.Version);
        Assert.Equal(4, source.Processor.GetCropState(crop2).Value.Version);

        AddSoilAmendmentCommand amendmentCommand = new(
            CropTestSupport.CommandId(0x5001),
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            plot1,
            Fixed64.FromInt64(2),
            null,
            1,
            CropTestSupport.Key("amend.key.1"),
            CropTestSupport.Causality(1));
        CommandContext amendmentContext = CropTestSupport.Context(tick: 15, causality: CropTestSupport.Causality(1));
        CommandResult sourceAmend = source.SoilHandler.AddSoilAmendment(in amendmentCommand, in amendmentContext);
        CommandResult targetAmend = target.SoilHandler.AddSoilAmendment(in amendmentCommand, in amendmentContext);
        Assert.True(sourceAmend.Accepted, sourceAmend.Reason);
        Assert.True(targetAmend.Accepted, targetAmend.Reason);
        Assert.Equal(2, sourceAmend.Events.Count);
        Assert.Equal(sourceAmend.Events.Count, targetAmend.Events.Count);
        for (int index = 0; index < sourceAmend.Events.Count; index++)
        {
            Assert.Equal(sourceAmend.Events[index].Id, targetAmend.Events[index].Id);
            Assert.Equal(
                sourceAmend.Events[index].Payload.ToArray(),
                targetAmend.Events[index].Payload.ToArray());
        }

        ProcessCropSeasonCommand seasonTwoCommand = CropTestSupport.SeasonCommand(
            "calendar.main",
            "summer",
            2,
            ordinal: 102,
            key: "season.key.102",
            causality: CropTestSupport.Causality(102));
        CommandContext seasonTwoContext = CropTestSupport.Context(
            tick: 15,
            causality: CropTestSupport.Causality(102));
        CommandResult sourceSeasonTwo = source.Processor.ProcessCropSeason(
            in seasonTwoCommand,
            in seasonTwoContext);
        CommandResult targetSeasonTwo = target.Processor.ProcessCropSeason(
            in seasonTwoCommand,
            in seasonTwoContext);
        CropTestSupport.AssertAccepted(sourceSeasonTwo);
        CropTestSupport.AssertAccepted(targetSeasonTwo);
        Assert.Equal(4, sourceSeasonTwo.Events.Count);
        AssertEventsEqual(sourceSeasonTwo.Events, targetSeasonTwo.Events);
        CropState sourceCrop1Final = source.Processor.GetCropState(crop1).Value;
        CropState targetCrop1Final = target.Processor.GetCropState(crop1).Value;
        Assert.Equal(sourceCrop1Final, targetCrop1Final);
        Assert.Equal(source.Processor.GetCropState(crop2).Value, target.Processor.GetCropState(crop2).Value);
        Assert.Equal(2UL, targetCrop1Final.RngState.DrawCount);
        Assert.Equal(5, targetCrop1Final.Version);
        Assert.Equal(2, targetCrop1Final.LastProcessedSeasonOrdinal);
        Assert.Equal(source.Processor.NextEventSequence, target.Processor.NextEventSequence);
        Assert.Equal(source.Processor.ExportSnapshotBytes().Value, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_CorruptBytes_RejectedAndTargetStateUnchanged()
    {
        SnapshotSource source = CreateSnapshotSource();
        (CropTestSupport.CropEnvironment target, CropState before, byte[] beforeBytes) = CreateTargetWithState();
        byte[] corrupted = source.Bytes.ToArray();
        corrupted[^1] ^= 0xFF;
        byte[] truncated = source.Bytes[..^3];

        Result<Unit> corruptResult = target.Processor.RestoreSnapshot(new ReadOnlyMemory<byte>(corrupted));
        Result<Unit> truncatedResult = target.Processor.RestoreSnapshot(new ReadOnlyMemory<byte>(truncated));
        byte[] magicCorrupted = source.Bytes.ToArray();
        magicCorrupted[0] ^= 0xFF;
        Result<Unit> magicResult = target.Processor.RestoreSnapshot(new ReadOnlyMemory<byte>(magicCorrupted));

        Assert.False(corruptResult.IsSuccess);
        Assert.False(truncatedResult.IsSuccess);
        Assert.False(magicResult.IsSuccess);
        Assert.Equal(before, target.Processor.GetCropState(CropTestSupport.CropId(99)).Value);
        Assert.Equal(beforeBytes, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_UnknownSchemaVersionOrWorld_RejectedAndTargetUnchanged()
    {
        SnapshotSource source = CreateSnapshotSource();
        (CropTestSupport.CropEnvironment target, CropState before, byte[] beforeBytes) = CreateTargetWithState();

        Result<Unit> version = target.Processor.RestoreSnapshot(source.Snapshot with { SchemaVersion = 2 });
        Result<Unit> schema = target.Processor.RestoreSnapshot(source.Snapshot with { Schema = new SchemaId("other.schema") });
        Result<Unit> world = target.Processor.RestoreSnapshot(source.Snapshot with { World = CropTestSupport.OtherWorld });

        CropTestSupport.AssertFailure(version, ErrorCode.SchemaMismatch, "CropSnapshotSchemaMismatch");
        CropTestSupport.AssertFailure(schema, ErrorCode.SchemaMismatch, "CropSnapshotSchemaMismatch");
        CropTestSupport.AssertFailure(world, ErrorCode.WrongWorld, "CropSnapshotWorldMismatch");
        Assert.Equal(before, target.Processor.GetCropState(CropTestSupport.CropId(99)).Value);
        Assert.Equal(beforeBytes, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_DuplicateCollections_RejectedAndTargetUnchanged()
    {
        SnapshotSource source = CreateSnapshotSource();
        (CropTestSupport.CropEnvironment target, CropState before, byte[] beforeBytes) = CreateTargetWithState();

        Result<Unit> duplicateCrops = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Crops = source.Snapshot.Crops.Concat(source.Snapshot.Crops).ToArray(),
        });
        Result<Unit> duplicatePlots = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Plots = source.Snapshot.Plots.Concat(source.Snapshot.Plots).ToArray(),
        });
        Result<Unit> duplicateDefinitions = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Definitions = source.Snapshot.Definitions.Concat(source.Snapshot.Definitions).ToArray(),
        });

        CropTestSupport.AssertFailure(duplicateCrops, ErrorCode.DuplicateIdentity, "CropSnapshotDuplicateIdentity");
        CropTestSupport.AssertFailure(duplicatePlots, ErrorCode.DuplicateIdentity, "CropSnapshotDuplicateIdentity");
        CropTestSupport.AssertFailure(duplicateDefinitions, ErrorCode.DuplicateIdentity, "CropSnapshotDuplicateIdentity");
        Assert.Equal(before, target.Processor.GetCropState(CropTestSupport.CropId(99)).Value);
        Assert.Equal(beforeBytes, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_OutOfOrderCollections_RejectedAndTargetUnchanged()
    {
        SnapshotSource source = CreateSnapshotSource();
        (CropTestSupport.CropEnvironment target, CropState before, byte[] beforeBytes) = CreateTargetWithState();

        Result<Unit> reversedCrops = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Crops = source.Snapshot.Crops.Reverse().ToArray(),
        });
        Result<Unit> reversedPlots = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Plots = source.Snapshot.Plots.Reverse().ToArray(),
        });
        Result<Unit> reversedDefinitions = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Definitions = source.Snapshot.Definitions.Reverse().ToArray(),
        });

        CropTestSupport.AssertFailure(reversedCrops, ErrorCode.ValidationFailed, "CropSnapshotOrderInvalid");
        CropTestSupport.AssertFailure(reversedPlots, ErrorCode.ValidationFailed, "CropSnapshotOrderInvalid");
        CropTestSupport.AssertFailure(reversedDefinitions, ErrorCode.ValidationFailed, "CropSnapshotOrderInvalid");
        Assert.Equal(before, target.Processor.GetCropState(CropTestSupport.CropId(99)).Value);
        Assert.Equal(beforeBytes, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_MissingDefinitionsOrPlots_RejectedAndTargetUnchanged()
    {
        SnapshotSource source = CreateSnapshotSource();
        (CropTestSupport.CropEnvironment target, CropState before, byte[] beforeBytes) = CreateTargetWithState();

        Result<Unit> missingDefinition = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Definitions = Array.Empty<CropDefinition>(),
        });
        Result<Unit> missingPlot = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Plots = Array.Empty<PlotSnapshot>(),
        });

        CropTestSupport.AssertFailure(missingDefinition, ErrorCode.NotFound, "CropSnapshotMissingDefinition");
        CropTestSupport.AssertFailure(missingPlot, ErrorCode.NotFound, "CropSnapshotMissingPlot");
        Assert.Equal(before, target.Processor.GetCropState(CropTestSupport.CropId(99)).Value);
        Assert.Equal(beforeBytes, target.Processor.ExportSnapshotBytes().Value);
    }

    [Fact]
    public void RestoreSnapshot_InvalidEventSequenceOrStatePayloadOrDefinition_RejectedAndTargetUnchanged()
    {
        SnapshotSource source = CreateSnapshotSource();
        (CropTestSupport.CropEnvironment target, CropState before, byte[] beforeBytes) = CreateTargetWithState();

        Result<Unit> badSequence = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            NextEventSequence = 0,
        });
        byte[] tamperedPayload = source.Snapshot.Crops[0].StatePayload.ToArray();
        tamperedPayload[^1] ^= 0x01;
        CropState[] tamperedCrops = source.Snapshot.Crops.ToArray();
        tamperedCrops[0] = tamperedCrops[0] with { StatePayload = new ReadOnlyMemory<byte>(tamperedPayload) };
        Result<Unit> badPayload = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Crops = tamperedCrops,
        });
        CropDefinition[] badDefinitions = source.Snapshot.Definitions.ToArray();
        badDefinitions[0] = badDefinitions[0] with { StateSchemaVersion = 2 };
        Result<Unit> badDefinition = target.Processor.RestoreSnapshot(source.Snapshot with
        {
            Definitions = badDefinitions,
        });

        CropTestSupport.AssertFailure(badSequence, ErrorCode.ValidationFailed, "CropSnapshotEventInvalid");
        CropTestSupport.AssertFailure(badPayload, ErrorCode.ValidationFailed, "CropSnapshotStateInvalid");
        CropTestSupport.AssertFailure(badDefinition, ErrorCode.ValidationFailed, "CropSnapshotDefinitionInvalid");
        Assert.Equal(before, target.Processor.GetCropState(CropTestSupport.CropId(99)).Value);
        Assert.Equal(beforeBytes, target.Processor.ExportSnapshotBytes().Value);
    }

    private static (CropTestSupport.CropEnvironment Environment, CropState Before, byte[] BeforeBytes) CreateTargetWithState()
    {
        CropDefinition definition = CropTestSupport.Definition(stagesPerSeason: 0);
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment([definition]);
        ObjectRef plot = CropTestSupport.RegisterPlot(environment, 99);
        StableId cropId = CropTestSupport.CropId(99);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment,
            cropId,
            plot,
            definition.Definition,
            ordinal: 99));
        CropTestSupport.SetSoil(environment, plot, Fixed64.One);
        CommandResult season = CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 199,
            key: "target.season.199");
        CropTestSupport.AssertAccepted(season);
        return (
            environment,
            environment.Processor.GetCropState(cropId).Value,
            environment.Processor.ExportSnapshotBytes().Value);
    }

    private static SnapshotSource CreateSnapshotSource()
    {
        CropDefinition definition = CropTestSupport.Definition(
            stagesPerSeason: 1,
            jitter: CropTestSupport.Quarter);
        CropDefinition extraDefinition = CropTestSupport.Definition(
            definition: CropTestSupport.DefRef("barley", "hash-1"));
        CropTestSupport.CropEnvironment environment = CropTestSupport.CreateEnvironment(
            [definition, extraDefinition]);
        ObjectRef plot1 = CropTestSupport.RegisterPlot(environment, 1, x: 0, y: 0, z: 0);
        ObjectRef plot2 = CropTestSupport.RegisterPlot(environment, 2, x: 4, y: 0, z: 0);
        StableId crop1 = CropTestSupport.CropId(1);
        StableId crop2 = CropTestSupport.CropId(2);
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment, crop1, plot1, definition.Definition, ordinal: 1));
        CropTestSupport.AssertAccepted(CropTestSupport.Sow(
            environment, crop2, plot2, definition.Definition, ordinal: 2));
        CropTestSupport.SetSoil(environment, plot1, Fixed64.One);
        CropTestSupport.SetSoil(environment, plot2, CropTestSupport.Fixed(2));
        Result<CropGrowthTickResult> tick = environment.Processor.ProcessTick(CropTestSupport.Tick(5, 5));
        Assert.True(tick.IsSuccess, tick.Error.Message);
        CommandResult season = CropTestSupport.Season(
            environment,
            seasonKey: "spring",
            seasonOrdinal: 1,
            ordinal: 100,
            tick: 5);
        CropTestSupport.AssertAccepted(season);
        CropQualityResult directQuality = new(
            CropTestSupport.Half,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropQualityCalculator.ExplanationCodeValue);
        Result<Unit> directCommit = environment.Processor.CommitCropQuality(
            crop1,
            3,
            directQuality,
            "calendar.main",
            "summer",
            2,
            CropTestSupport.Key("quality.key.1"));
        Assert.True(directCommit.IsSuccess, directCommit.Error.Message);
        CropSnapshot snapshot = environment.Processor.ExportSnapshot();
        Result<byte[]> encoded = CropSnapshotCodec.Encode(snapshot);
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        return new SnapshotSource(
            environment,
            definition,
            extraDefinition,
            plot1,
            plot2,
            crop1,
            crop2,
            snapshot,
            encoded.Value,
            season);
    }

    private static void AssertEventsEqual(
        IReadOnlyList<EventEnvelope> expected,
        IReadOnlyList<EventEnvelope> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].Id, actual[index].Id);
            Assert.Equal(expected[index].Type, actual[index].Type);
            Assert.Equal(expected[index].Sequence, actual[index].Sequence);
            Assert.Equal(expected[index].Schema, actual[index].Schema);
            Assert.Equal(expected[index].SchemaVersion, actual[index].SchemaVersion);
            Assert.Equal(expected[index].World, actual[index].World);
            Assert.Equal(expected[index].SimulationTick, actual[index].SimulationTick);
            Assert.Equal(expected[index].Source, actual[index].Source);
            Assert.Equal(expected[index].Causality, actual[index].Causality);
            Assert.Equal(expected[index].Payload.ToArray(), actual[index].Payload.ToArray());
        }
    }
}
