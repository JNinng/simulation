using System.Security.Cryptography;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;

namespace Gsr.Domains.Agriculture.Contracts
{
    /// <summary>
    /// Explicit logical time input for one crop growth update. <see cref="NowUnits"/> is the elapsed time units of
    /// <see cref="TimeDomain"/>; <see cref="SpeedMultiplier"/> scales the elapsed delta and must be positive. When
    /// <see cref="IsPaused"/> is true the sample advances the domain watermark without growing crops. No wall-clock
    /// time participates.
    /// </summary>
    public readonly record struct CropGrowthTickInput(
        long Tick,
        TimeDomainId TimeDomain,
        long NowUnits,
        CausalityId Causality,
        bool IsPaused = false,
        int SpeedMultiplier = 1);

    /// <summary>Strongly typed result of one crop growth tick update.</summary>
    public sealed record CropGrowthTickResult(
        IReadOnlyList<EventEnvelope> Events,
        int ProcessedCropCount,
        int UpdatedCropCount,
        long DeltaGrowthTicks);

    /// <summary>
    /// Strongly typed soil fertility read port used by crop season processing. The implementation may delegate to
    /// AGRI-001's soil handler/field store or provide deterministic test/gameplay data; it must never reference
    /// CalendarWeather types.
    /// </summary>
    public interface ISoilFertilityReader
    {
        Result<Fixed64> ReadSoilFertility(ObjectRef plot);
    }

    /// <summary>Persisted logical time watermark of one time domain processed by crop growth.</summary>
    public readonly record struct CropTimeDomainWatermark(
        TimeDomainId TimeDomain,
        long LastTick,
        long LastUnits);

    /// <summary>Stable schema, chunk and participant identities for crop snapshots.</summary>
    public static class CropSnapshotSchema
    {
        public const string SchemaIdValue = "gsr.agriculture.crop.snapshot";
        public const int SchemaVersion = 1;
        public const string ChunkIdValue = "gsr.agriculture.crops";
        public const string OwnerModuleIdValue = "gsr.agriculture";
        public const int CaptureOrderValue = 310;

        public static SchemaId Schema { get; } = new(SchemaIdValue);
    }

    /// <summary>
    /// Strongly typed persisted snapshot of crop state: world identity, registered crop definitions, associated
    /// plot snapshots, all crop authoritative states (stage, progress, season keys/history, quality provenance, RNG
    /// state, canonical state payload, version), command/quality idempotency ledgers, event sequence high-water and
    /// per-time-domain growth watermarks. No runtime handles, delegates, tasks, locks, threads or wall-clock values
    /// are persisted.
    /// </summary>
    public sealed record CropSnapshot(
        WorldId World,
        SchemaId Schema,
        int SchemaVersion,
        IReadOnlyList<CropDefinition> Definitions,
        IReadOnlyList<PlotSnapshot> Plots,
        IReadOnlyList<CropState> Crops,
        IReadOnlyList<CropCommandIdempotencyRecord> CommandIdempotencyRecords,
        IReadOnlyList<CropQualityIdempotencyRecord> QualityIdempotencyRecords,
        IReadOnlyList<CropTimeDomainWatermark> TimeWatermarks,
        uint NextEventSequence);

    internal static class CropSnapshotValidator
    {
        internal static Result<CropSnapshot> Validate(CropSnapshot? snapshot, WorldId? expectedWorldId)
        {
            if (snapshot is null)
            {
                return SnapshotFailure(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.CropInvalidSnapshot,
                    "Crop snapshot is null.");
            }

            if (snapshot.Schema != CropSnapshotSchema.Schema ||
                snapshot.SchemaVersion != CropSnapshotSchema.SchemaVersion)
            {
                return SnapshotFailure(
                    ErrorCode.SchemaMismatch,
                    CropErrorReasons.CropSnapshotSchemaMismatch,
                    $"Crop snapshot schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is not supported.");
            }

            if (snapshot.World.IsEmpty)
            {
                return SnapshotFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSnapshot,
                    "Crop snapshot world identifier is empty.");
            }

            if (expectedWorldId.HasValue && snapshot.World != expectedWorldId.Value)
            {
                return SnapshotFailure(
                    ErrorCode.WrongWorld,
                    CropErrorReasons.CropSnapshotWorldMismatch,
                    "Crop snapshot world does not match the restore context world.");
            }

            Result<List<CropDefinition>> definitionsResult = ValidateDefinitions(snapshot.Definitions);
            if (!definitionsResult.IsSuccess)
            {
                return Result<CropSnapshot>.Failure(definitionsResult.Error);
            }

            List<CropDefinition> definitions = definitionsResult.Value;
            Dictionary<(DefinitionId Id, DefinitionVersion Version), CropDefinition> definitionsByKey = new();
            foreach (CropDefinition definition in definitions)
            {
                definitionsByKey.Add((definition.Definition.Id, definition.Definition.Version), definition);
            }

            Result<List<PlotSnapshot>> plotsResult = ValidatePlots(snapshot.Plots, snapshot.World);
            if (!plotsResult.IsSuccess)
            {
                return Result<CropSnapshot>.Failure(plotsResult.Error);
            }

            List<PlotSnapshot> plots = plotsResult.Value;
            Dictionary<ObjectRef, PlotSnapshot> plotsByRef = new();
            foreach (PlotSnapshot plot in plots)
            {
                plotsByRef.Add(plot.Plot, plot);
            }

            Result<List<CropState>> cropsResult = ValidateCrops(
                snapshot.Crops,
                snapshot.World,
                definitionsByKey,
                plotsByRef,
                out Dictionary<StableId, CropState> cropsById);
            if (!cropsResult.IsSuccess)
            {
                return Result<CropSnapshot>.Failure(cropsResult.Error);
            }

            List<CropState> crops = cropsResult.Value;

            HashSet<EventId> eventIds = new();
            HashSet<uint> sequences = new();
            Result<List<CropCommandIdempotencyRecord>> commandRecordsResult = ValidateCommandRecords(
                snapshot.CommandIdempotencyRecords,
                snapshot,
                definitionsByKey,
                plotsByRef,
                cropsById,
                snapshot.NextEventSequence,
                eventIds,
                sequences);
            if (!commandRecordsResult.IsSuccess)
            {
                return Result<CropSnapshot>.Failure(commandRecordsResult.Error);
            }

            Result<List<CropQualityIdempotencyRecord>> qualityRecordsResult = ValidateQualityRecords(
                snapshot.QualityIdempotencyRecords,
                cropsById);
            if (!qualityRecordsResult.IsSuccess)
            {
                return Result<CropSnapshot>.Failure(qualityRecordsResult.Error);
            }

            Result<List<CropTimeDomainWatermark>> watermarksResult = ValidateWatermarks(snapshot.TimeWatermarks);
            if (!watermarksResult.IsSuccess)
            {
                return Result<CropSnapshot>.Failure(watermarksResult.Error);
            }

            return Result<CropSnapshot>.Success(new CropSnapshot(
                snapshot.World,
                CropSnapshotSchema.Schema,
                CropSnapshotSchema.SchemaVersion,
                Array.AsReadOnly(definitions.ToArray()),
                Array.AsReadOnly(plots.ToArray()),
                Array.AsReadOnly(crops.ToArray()),
                Array.AsReadOnly(commandRecordsResult.Value.ToArray()),
                Array.AsReadOnly(qualityRecordsResult.Value.ToArray()),
                Array.AsReadOnly(watermarksResult.Value.ToArray()),
                snapshot.NextEventSequence));
        }

        private static Result<List<CropDefinition>> ValidateDefinitions(
            IReadOnlyList<CropDefinition>? definitions)
        {
            if (definitions is null)
            {
                return DefinitionListFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropInvalidSnapshot, "Definitions list is null.");
            }

            List<CropDefinition> copies = new(definitions.Count);
            HashSet<(DefinitionId, DefinitionVersion)> seen = new();
            CropDefinition? previous = null;
            for (int index = 0; index < definitions.Count; index++)
            {
                CropDefinition? definition = definitions[index];
                Result<Unit> validation = CropDefinitionValidator.Validate(definition);
                if (!validation.IsSuccess)
                {
                    return DefinitionListFailure(
                        validation.Error.Code == ErrorCode.None ? ErrorCode.ValidationFailed : validation.Error.Code,
                        CropErrorReasons.CropSnapshotDefinitionInvalid,
                        validation.Error.Message);
                }

                (DefinitionId, DefinitionVersion) key =
                    (definition!.Definition.Id, definition.Definition.Version);
                if (!seen.Add(key))
                {
                    return DefinitionListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate definition id/version.");
                }

                if (previous is not null && CropDefinitionRegistry.CompareDefinitions(previous, definition) >= 0)
                {
                    return DefinitionListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotOrderInvalid,
                        "Crop snapshot definitions are not in canonical order.");
                }

                previous = definition;
                copies.Add(definition);
            }

            return Result<List<CropDefinition>>.Success(copies);
        }

        private static Result<List<PlotSnapshot>> ValidatePlots(
            IReadOnlyList<PlotSnapshot>? plots,
            WorldId world)
        {
            if (plots is null)
            {
                return PlotListFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropInvalidSnapshot, "Plots list is null.");
            }

            List<PlotSnapshot> copies = new(plots.Count);
            HashSet<ObjectRef> seen = new();
            PlotSnapshot? previous = null;
            for (int index = 0; index < plots.Count; index++)
            {
                PlotSnapshot? plot = plots[index];
                Result<Unit> validation = AgricultureContractValidation.ValidatePlotSnapshot(plot);
                if (!validation.IsSuccess)
                {
                    return PlotListFailure(
                        validation.Error.Code == ErrorCode.None ? ErrorCode.ValidationFailed : validation.Error.Code,
                        CropErrorReasons.CropSnapshotStateInvalid,
                        validation.Error.Message);
                }

                if (plot!.Plot.World != world)
                {
                    return PlotListFailure(
                        ErrorCode.WrongWorld,
                        CropErrorReasons.CropSnapshotWorldMismatch,
                        "Crop snapshot plot belongs to a different world.");
                }

                if (!seen.Add(plot.Plot))
                {
                    return PlotListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate plot identities.");
                }

                if (previous is not null &&
                    AgricultureContractValidation.CompareObjectRefs(previous.Plot, plot.Plot) >= 0)
                {
                    return PlotListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotOrderInvalid,
                        "Crop snapshot plots are not in canonical StableId order.");
                }

                previous = plot;
                copies.Add(plot);
            }

            return Result<List<PlotSnapshot>>.Success(copies);
        }

        private static Result<List<CropState>> ValidateCrops(
            IReadOnlyList<CropState>? crops,
            WorldId world,
            Dictionary<(DefinitionId, DefinitionVersion), CropDefinition> definitionsByKey,
            Dictionary<ObjectRef, PlotSnapshot> plotsByRef,
            out Dictionary<StableId, CropState> cropsById)
        {
            cropsById = new Dictionary<StableId, CropState>();
            if (crops is null)
            {
                return CropListFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropInvalidSnapshot, "Crops list is null.");
            }

            List<CropState> copies = new(crops.Count);
            HashSet<StableId> seenCropIds = new();
            StableId? previousId = null;
            for (int index = 0; index < crops.Count; index++)
            {
                CropState? state = crops[index];
                if (state is null)
                {
                    return CropListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotStateInvalid,
                        "Crop snapshot contains a null crop state.");
                }

                (DefinitionId, DefinitionVersion) key =
                    (state.CropDefinition.Id, state.CropDefinition.Version);
                if (!definitionsByKey.TryGetValue(key, out CropDefinition? definition))
                {
                    return CropListFailure(
                        ErrorCode.NotFound,
                        CropErrorReasons.CropSnapshotMissingDefinition,
                        $"Crop '{state.CropId.High:x16}:{state.CropId.Low:x16}' references a missing definition.");
                }

                if (definition.Definition != state.CropDefinition)
                {
                    return CropListFailure(
                        ErrorCode.ConcurrencyConflict,
                        CropErrorReasons.CropDefinitionContentMismatch,
                        "Crop snapshot definition reference content hash does not match its definition.");
                }

                Result<Unit> validation = CropStateValidator.Validate(state, definition);
                if (!validation.IsSuccess)
                {
                    return CropListFailure(
                        validation.Error.Code == ErrorCode.None ? ErrorCode.ValidationFailed : validation.Error.Code,
                        CropErrorReasons.CropSnapshotStateInvalid,
                        validation.Error.Message);
                }

                if (state.Plot.World != world)
                {
                    return CropListFailure(
                        ErrorCode.WrongWorld,
                        CropErrorReasons.CropSnapshotWorldMismatch,
                        "Crop snapshot crop plot belongs to a different world.");
                }

                if (!plotsByRef.ContainsKey(state.Plot))
                {
                    return CropListFailure(
                        ErrorCode.NotFound,
                        CropErrorReasons.CropSnapshotMissingPlot,
                        $"Crop '{state.CropId.High:x16}:{state.CropId.Low:x16}' references a missing plot.");
                }

                if (!seenCropIds.Add(state.CropId))
                {
                    return CropListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate crop identities.");
                }

                if (previousId.HasValue && previousId.Value.CompareTo(state.CropId) > 0)
                {
                    return CropListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotOrderInvalid,
                        "Crop snapshot crops are not in canonical CropId order.");
                }

                previousId = state.CropId;
                CropState copy = state with
                {
                    StatePayload = state.StatePayload,
                    SeasonRecords = state.SeasonRecords,
                };
                cropsById.Add(copy.CropId, copy);
                copies.Add(copy);
            }

            return Result<List<CropState>>.Success(copies);
        }

        private static Result<List<CropCommandIdempotencyRecord>> ValidateCommandRecords(
            IReadOnlyList<CropCommandIdempotencyRecord>? records,
            CropSnapshot snapshot,
            Dictionary<(DefinitionId, DefinitionVersion), CropDefinition> definitionsByKey,
            Dictionary<ObjectRef, PlotSnapshot> plotsByRef,
            Dictionary<StableId, CropState> cropsById,
            uint nextEventSequence,
            HashSet<EventId> eventIds,
            HashSet<uint> sequences)
        {
            if (records is null)
            {
                return CommandListFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSnapshot,
                    "Command idempotency records list is null.");
            }

            List<CropCommandIdempotencyRecord> copies = new(records.Count);
            HashSet<CommandId> commandIds = new();
            HashSet<IdempotencyKey> keys = new();
            CropCommandIdempotencyRecord? previous = null;
            for (int index = 0; index < records.Count; index++)
            {
                CropCommandIdempotencyRecord? record = records[index];
                if (record is null)
                {
                    return CommandListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop snapshot contains a null command idempotency record.");
                }

                if (record.CommandId.IsEmpty)
                {
                    return CommandListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop command idempotency record command identifier is empty.");
                }

                if (!CropContractValidation.IsValidStableKey(record.IdempotencyKey.Value))
                {
                    return CommandListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop command idempotency record key is empty or invalid.");
                }

                if (record.Causality.Value.IsEmpty)
                {
                    return CommandListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop command idempotency record causality is empty.");
                }

                bool isSow = record.Schema == CropCommandSchemas.SowCrop &&
                    record.SchemaVersion == CropCommandSchemas.SowCropVersion;
                bool isSeason =
                    record.Schema == AgricultureCommandSchemas.ProcessCropSeason &&
                    record.SchemaVersion == AgricultureCommandSchemas.ProcessCropSeasonVersion;
                if (!isSow && !isSeason)
                {
                    return CommandListFailure(
                        ErrorCode.SchemaMismatch,
                        AgricultureErrorReasons.CommandSchemaMismatch,
                        $"Crop command idempotency record schema '{record.Schema.Value}' version " +
                        $"{record.SchemaVersion} is not supported.");
                }

                if (isSow)
                {
                    if (record.CropId.IsEmpty ||
                        record.Plot == default ||
                        record.CropDefinition == default ||
                        !CropContractValidation.IsValidStableKey(record.CalendarKey) ||
                        !string.IsNullOrEmpty(record.SeasonKey) ||
                        record.SeasonOrdinal != 0)
                    {
                        return CommandListFailure(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropSnapshotIdempotencyInvalid,
                            "Crop sow idempotency record request fields are invalid.");
                    }

                    Result<Unit> plotResult = AgricultureContractValidation.ValidatePlotReference(
                        record.Plot,
                        "Crop sow idempotency record plot");
                    if (!plotResult.IsSuccess || record.Plot.World != snapshot.World || !plotsByRef.ContainsKey(record.Plot))
                    {
                        return CommandListFailure(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropSnapshotIdempotencyInvalid,
                            "Crop sow idempotency record references an unknown plot.");
                    }

                    Result<Unit> definitionResult = CropDefinitionValidator.ValidateDefinitionReference(
                        record.CropDefinition,
                        "Crop sow idempotency record definition");
                    if (!definitionResult.IsSuccess ||
                        !definitionsByKey.ContainsKey((record.CropDefinition.Id, record.CropDefinition.Version)) ||
                        !cropsById.ContainsKey(record.CropId))
                    {
                        return CommandListFailure(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropSnapshotIdempotencyInvalid,
                            "Crop sow idempotency record references an unknown definition or crop.");
                    }
                }
                else
                {
                    if (!record.CropId.IsEmpty ||
                        record.Plot != default ||
                        record.CropDefinition != default ||
                        !CropContractValidation.IsValidStableKey(record.CalendarKey) ||
                        !CropContractValidation.IsValidStableKey(record.SeasonKey) ||
                        record.SeasonOrdinal <= 0)
                    {
                        return CommandListFailure(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropSnapshotIdempotencyInvalid,
                            "Crop season idempotency record request fields are invalid.");
                    }
                }

                if (!commandIds.Add(record.CommandId))
                {
                    return CommandListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate command identifiers.");
                }

                if (!keys.Add(record.IdempotencyKey))
                {
                    return CommandListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate idempotency keys.");
                }

                if (previous is not null && CompareCommandRecords(previous, record) >= 0)
                {
                    return CommandListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotOrderInvalid,
                        "Crop snapshot command idempotency records are not in canonical order.");
                }

                previous = record;
                CommandResult? result = record.Result;
                if (result is null ||
                    result.CommandId != record.CommandId ||
                    !result.Accepted ||
                    result.ErrorCode != ErrorCode.None ||
                    result.Reason is not null ||
                    (result.NewVersion.HasValue && result.NewVersion.Value < 1) ||
                    result.Events is null)
                {
                    return CommandListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop command idempotency record result is invalid.");
                }

                Result<List<EventEnvelope>> eventResult = ValidateEvents(
                    result.Events,
                    record,
                    snapshot.World,
                    plotsByRef,
                    cropsById,
                    nextEventSequence,
                    eventIds,
                    sequences);
                if (!eventResult.IsSuccess)
                {
                    return CommandListFailure(
                        eventResult.Error.Code == ErrorCode.None
                            ? ErrorCode.ValidationFailed
                            : eventResult.Error.Code,
                        CropErrorReasons.CropSnapshotEventInvalid,
                        eventResult.Error.Message);
                }

                List<EventEnvelope> eventCopies = eventResult.Value;
                CommandResult resultCopy = new(
                    result.CommandId,
                    result.Accepted,
                    result.ErrorCode,
                    result.Reason,
                    result.NewVersion,
                    Array.AsReadOnly(eventCopies.ToArray()));
                CropCommandIdempotencyRecord recordCopy = new(
                    record.CommandId,
                    record.Schema,
                    record.SchemaVersion,
                    record.IdempotencyKey,
                    record.Causality,
                    record.CropId,
                    record.Plot,
                    record.CropDefinition,
                    record.CalendarKey,
                    record.SeasonKey,
                    record.SeasonOrdinal,
                    resultCopy);
                copies.Add(recordCopy);
            }

            return Result<List<CropCommandIdempotencyRecord>>.Success(copies);
        }

        private static Result<List<EventEnvelope>> ValidateEvents(
            IReadOnlyList<EventEnvelope> events,
            CropCommandIdempotencyRecord record,
            WorldId world,
            Dictionary<ObjectRef, PlotSnapshot> plotsByRef,
            Dictionary<StableId, CropState> cropsById,
            uint nextEventSequence,
            HashSet<EventId> eventIds,
            HashSet<uint> sequences)
        {
            List<EventEnvelope> copies = new(events.Count);
            uint? firstSequence = null;
            for (int index = 0; index < events.Count; index++)
            {
                EventEnvelope? envelope = events[index];
                if (envelope is null)
                {
                    return EventListFailure("Crop snapshot event envelope is null.");
                }

                if (envelope.Id.Value.IsEmpty)
                {
                    return EventListFailure("Crop snapshot event identifier is empty.");
                }

                if (!eventIds.Add(envelope.Id))
                {
                    return EventListFailure(ErrorCode.DuplicateIdentity, "Crop snapshot contains duplicate event identifiers.");
                }

                if (!sequences.Add(envelope.Sequence) || envelope.Sequence >= nextEventSequence)
                {
                    return EventListFailure(
                        "Crop snapshot event sequence is duplicated or not below the next sequence.");
                }

                if (firstSequence is null)
                {
                    firstSequence = envelope.Sequence;
                }
                else if (envelope.Sequence != firstSequence.Value + (uint)index)
                {
                    return EventListFailure(
                        "Crop snapshot events of one command do not have contiguous sequences.");
                }

                if (envelope.World != world ||
                    envelope.SimulationTick < 0 ||
                    envelope.TimeDomain != AgricultureEventSchemas.SimulationTickTimeDomain ||
                    envelope.DomainTimestamp != envelope.SimulationTick ||
                    envelope.CausalDepth != 0 ||
                    envelope.ParentEvent.HasValue ||
                    envelope.Causality != record.Causality ||
                    envelope.SchemaVersion != CropEventSchemas.SchemaVersion ||
                    envelope.Source is not { } source ||
                    source.World != world ||
                    !plotsByRef.ContainsKey(source))
                {
                    return EventListFailure("Crop snapshot event metadata is invalid.");
                }

                Result<Unit> payloadValidation = ValidateEventPayload(
                    envelope,
                    source,
                    record,
                    cropsById);
                if (!payloadValidation.IsSuccess)
                {
                    return EventListFailure(
                        payloadValidation.Error.Code == ErrorCode.None
                            ? ErrorCode.ValidationFailed
                            : payloadValidation.Error.Code,
                        payloadValidation.Error.Message);
                }

                copies.Add(envelope with
                {
                    Payload = new ReadOnlyMemory<byte>(envelope.Payload.ToArray()),
                });
            }

            return Result<List<EventEnvelope>>.Success(copies);
        }

        private static Result<Unit> ValidateEventPayload(
            EventEnvelope envelope,
            ObjectRef source,
            CropCommandIdempotencyRecord record,
            Dictionary<StableId, CropState> cropsById)
        {
            if (envelope.Type == new EventTypeId(CropEventSchemas.StageChangedEventTypeIdValue))
            {
                if (envelope.Schema != CropEventSchemas.CropStageChanged)
                {
                    return UnitFailure(ErrorCode.SchemaMismatch, CropErrorReasons.CropSnapshotEventInvalid, "CropStageChanged schema mismatch.");
                }

                Result<CropStageChanged> decoded = CropEventPayloadCodec.DecodeStageChanged(envelope.Payload);
                if (!decoded.IsSuccess)
                {
                    return Result<Unit>.Failure(decoded.Error);
                }

                if (decoded.Value.Plot != source || !cropsById.ContainsKey(decoded.Value.CropId))
                {
                    return UnitFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropSnapshotEventInvalid, "CropStageChanged payload does not match its envelope.");
                }

                return ValidateSeasonEventReference(decoded.Value.CropId, record, cropsById, decoded.Value.NewVersion);
            }

            if (envelope.Type == new EventTypeId(CropEventSchemas.QualityCommittedEventTypeIdValue))
            {
                if (envelope.Schema != CropEventSchemas.CropQualityCommitted)
                {
                    return UnitFailure(ErrorCode.SchemaMismatch, CropErrorReasons.CropSnapshotEventInvalid, "CropQualityCommitted schema mismatch.");
                }

                Result<CropQualityCommitted> decoded = CropEventPayloadCodec.DecodeQualityCommitted(envelope.Payload);
                if (!decoded.IsSuccess)
                {
                    return Result<Unit>.Failure(decoded.Error);
                }

                CropQualityCommitted value = decoded.Value;
                if (value.Plot != source ||
                    !cropsById.ContainsKey(value.CropId) ||
                    !string.Equals(value.CalendarKey, record.CalendarKey, StringComparison.Ordinal) ||
                    !string.Equals(value.SeasonKey, record.SeasonKey, StringComparison.Ordinal) ||
                    value.SeasonOrdinal != record.SeasonOrdinal)
                {
                    return UnitFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropSnapshotEventInvalid, "CropQualityCommitted payload does not match its command record.");
                }

                return ValidateSeasonEventReference(value.CropId, record, cropsById, value.NewVersion);
            }

            if (envelope.Type == new EventTypeId(CropEventSchemas.SeasonProcessedEventTypeIdValue))
            {
                if (envelope.Schema != CropEventSchemas.CropSeasonProcessed)
                {
                    return UnitFailure(ErrorCode.SchemaMismatch, CropErrorReasons.CropSnapshotEventInvalid, "CropSeasonProcessed schema mismatch.");
                }

                Result<CropSeasonProcessed> decoded = CropEventPayloadCodec.DecodeSeasonProcessed(envelope.Payload);
                if (!decoded.IsSuccess)
                {
                    return Result<Unit>.Failure(decoded.Error);
                }

                CropSeasonProcessed value = decoded.Value;
                if (value.Plot != source ||
                    !cropsById.ContainsKey(value.CropId) ||
                    !string.Equals(value.CalendarKey, record.CalendarKey, StringComparison.Ordinal) ||
                    !string.Equals(value.SeasonKey, record.SeasonKey, StringComparison.Ordinal) ||
                    value.SeasonOrdinal != record.SeasonOrdinal)
                {
                    return UnitFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropSnapshotEventInvalid, "CropSeasonProcessed payload does not match its command record.");
                }

                return ValidateSeasonEventReference(value.CropId, record, cropsById, value.NewVersion);
            }

            return UnitFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropSnapshotEventInvalid, "Crop snapshot event type is not a crop event.");
        }

        private static Result<Unit> ValidateSeasonEventReference(
            StableId cropId,
            CropCommandIdempotencyRecord record,
            Dictionary<StableId, CropState> cropsById,
            long newVersion)
        {
            if (record.Schema != AgricultureCommandSchemas.ProcessCropSeason)
            {
                return UnitFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropSnapshotEventInvalid, "Crop event is attached to a non-season command.");
            }

            CropState crop = cropsById[cropId];
            foreach (CropSeasonProcessingRecord season in crop.SeasonRecords)
            {
                if (string.Equals(season.CalendarKey, record.CalendarKey, StringComparison.Ordinal) &&
                    string.Equals(season.SeasonKey, record.SeasonKey, StringComparison.Ordinal) &&
                    season.SeasonOrdinal == record.SeasonOrdinal &&
                    season.ResultingVersion == newVersion)
                {
                    return Result<Unit>.Success(Unit.Value);
                }
            }

            return UnitFailure(ErrorCode.ValidationFailed, CropErrorReasons.CropSnapshotEventInvalid, "Crop event does not reference a committed season record.");
        }

        private static Result<List<CropQualityIdempotencyRecord>> ValidateQualityRecords(
            IReadOnlyList<CropQualityIdempotencyRecord>? records,
            Dictionary<StableId, CropState> cropsById)
        {
            if (records is null)
            {
                return QualityListFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSnapshot,
                    "Quality idempotency records list is null.");
            }

            List<CropQualityIdempotencyRecord> copies = new(records.Count);
            HashSet<IdempotencyKey> keys = new();
            IdempotencyKey? previousKey = null;
            foreach (CropQualityIdempotencyRecord? record in records)
            {
                if (record is null)
                {
                    return QualityListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop snapshot contains a null quality idempotency record.");
                }

                if (!CropContractValidation.IsValidStableKey(record.IdempotencyKey.Value))
                {
                    return QualityListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop quality idempotency record key is empty or invalid.");
                }

                if (!keys.Add(record.IdempotencyKey))
                {
                    return QualityListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate quality idempotency keys.");
                }

                if (previousKey.HasValue && previousKey.Value.CompareTo(record.IdempotencyKey) >= 0)
                {
                    return QualityListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotOrderInvalid,
                        "Crop quality idempotency records are not in canonical key order.");
                }

                previousKey = record.IdempotencyKey;
                if (record.CropId.IsEmpty ||
                    record.ExpectedVersion < 1 ||
                    record.Result is null ||
                    !CropContractValidation.IsValidStableKey(record.CalendarKey) ||
                    !CropContractValidation.IsValidStableKey(record.ProcessedSeasonKey) ||
                    record.SeasonOrdinal <= 0)
                {
                    return QualityListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop quality idempotency record fields are invalid.");
                }

                CropQualityResult result = record.Result;
                if (!AgricultureContractValidation.IsValidMetadataText(result.CalculatorId) ||
                    result.CalculatorVersion <= 0 ||
                    !AgricultureContractValidation.IsValidMetadataText(result.ExplanationCode) ||
                    result.Quality.Raw < 0 ||
                    result.Quality.Raw > Fixed64.One.Raw)
                {
                    return QualityListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop quality idempotency record result provenance is invalid.");
                }

                if (!cropsById.TryGetValue(record.CropId, out CropState? crop))
                {
                    return QualityListFailure(
                        ErrorCode.NotFound,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop quality idempotency record references an unknown crop.");
                }

                bool found = false;
                foreach (CropSeasonProcessingRecord season in crop.SeasonRecords)
                {
                    if (string.Equals(season.CalendarKey, record.CalendarKey, StringComparison.Ordinal) &&
                        string.Equals(season.SeasonKey, record.ProcessedSeasonKey, StringComparison.Ordinal) &&
                        season.SeasonOrdinal == record.SeasonOrdinal &&
                        season.Quality == result.Quality &&
                        string.Equals(season.CalculatorId, result.CalculatorId, StringComparison.Ordinal) &&
                        season.CalculatorVersion == result.CalculatorVersion &&
                        string.Equals(season.ExplanationCode, result.ExplanationCode, StringComparison.Ordinal))
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    return QualityListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotIdempotencyInvalid,
                        "Crop quality idempotency record does not match a crop season record.");
                }

                copies.Add(record);
            }

            return Result<List<CropQualityIdempotencyRecord>>.Success(copies);
        }

        private static Result<List<CropTimeDomainWatermark>> ValidateWatermarks(
            IReadOnlyList<CropTimeDomainWatermark>? watermarks)
        {
            if (watermarks is null)
            {
                return WatermarkListFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSnapshot,
                    "Time watermark list is null.");
            }

            List<CropTimeDomainWatermark> copies = new(watermarks.Count);
            HashSet<TimeDomainId> seen = new();
            TimeDomainId? previous = null;
            foreach (CropTimeDomainWatermark watermark in watermarks)
            {
                if (!CropContractValidation.IsValidTimeDomain(watermark.TimeDomain) ||
                    watermark.LastTick < 0 ||
                    watermark.LastUnits < 0)
                {
                    return WatermarkListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotWatermarkInvalid,
                        "Crop snapshot time watermark is invalid.");
                }

                if (!seen.Add(watermark.TimeDomain))
                {
                    return WatermarkListFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropSnapshotDuplicateIdentity,
                        "Crop snapshot contains duplicate time domain watermarks.");
                }

                if (previous.HasValue && previous.Value.CompareTo(watermark.TimeDomain) >= 0)
                {
                    return WatermarkListFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropSnapshotOrderInvalid,
                        "Crop snapshot time watermarks are not in canonical domain order.");
                }

                previous = watermark.TimeDomain;
                copies.Add(watermark);
            }

            return Result<List<CropTimeDomainWatermark>>.Success(copies);
        }

        internal static int CompareCommandRecords(
            CropCommandIdempotencyRecord left,
            CropCommandIdempotencyRecord right)
        {
            int comparison = left.IdempotencyKey.CompareTo(right.IdempotencyKey);
            return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
        }

        private static Result<List<EventEnvelope>> EventListFailure(string message)
            => Result<List<EventEnvelope>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                CropErrorReasons.CropSnapshotEventInvalid,
                message));

        private static Result<List<EventEnvelope>> EventListFailure(ErrorCode code, string message)
            => Result<List<EventEnvelope>>.Failure(new GsrError(
                code,
                CropErrorReasons.CropSnapshotEventInvalid,
                message));

        private static Result<List<CropDefinition>> DefinitionListFailure(
            ErrorCode code,
            string message,
            string detail)
            => Result<List<CropDefinition>>.Failure(new GsrError(code, message, detail));

        private static Result<List<PlotSnapshot>> PlotListFailure(
            ErrorCode code,
            string message,
            string detail)
            => Result<List<PlotSnapshot>>.Failure(new GsrError(code, message, detail));

        private static Result<List<CropState>> CropListFailure(
            ErrorCode code,
            string message,
            string detail)
            => Result<List<CropState>>.Failure(new GsrError(code, message, detail));

        private static Result<List<CropCommandIdempotencyRecord>> CommandListFailure(
            ErrorCode code,
            string message,
            string detail)
            => Result<List<CropCommandIdempotencyRecord>>.Failure(new GsrError(code, message, detail));

        private static Result<List<CropQualityIdempotencyRecord>> QualityListFailure(
            ErrorCode code,
            string message,
            string detail)
            => Result<List<CropQualityIdempotencyRecord>>.Failure(new GsrError(code, message, detail));

        private static Result<List<CropTimeDomainWatermark>> WatermarkListFailure(
            ErrorCode code,
            string message,
            string detail)
            => Result<List<CropTimeDomainWatermark>>.Failure(new GsrError(code, message, detail));

        private static Result<CropSnapshot> SnapshotFailure(ErrorCode code, string message, string detail)
            => Result<CropSnapshot>.Failure(new GsrError(code, message, detail));

        private static Result<Unit> UnitFailure(ErrorCode code, string message, string detail)
            => Result<Unit>.Failure(new GsrError(code, message, detail));
    }

    /// <summary>
    /// Deterministic hand-written little-endian binary codec for <see cref="CropSnapshot"/> schema v1. Encoding
    /// validates the snapshot first; decoding rejects corrupt magic, unsupported schema/version, truncation,
    /// trailing bytes, malformed strings/identities, invalid crop state payloads and snapshot invariant violations
    /// with explicit Results.
    /// </summary>
    public static class CropSnapshotCodec
    {
        private const uint Magic = 0x47534353U;

        /// <summary>Encodes a validated crop snapshot into deterministic payload bytes.</summary>
        public static Result<byte[]> Encode(CropSnapshot? snapshot)
        {
            Result<CropSnapshot> validation = CropSnapshotValidator.Validate(snapshot, null);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            CropSnapshot valid = validation.Value;
            try
            {
                AgricultureBinaryWriter writer = new();
                writer.WriteUInt32(Magic);
                writer.WriteString(valid.Schema.Value);
                writer.WriteInt32(valid.SchemaVersion);
                AgricultureBinaryFields.WriteWorldId(writer, valid.World);
                writer.WriteInt32(valid.Definitions.Count);
                foreach (CropDefinition definition in valid.Definitions)
                {
                    WriteCropDefinition(writer, definition);
                }

                writer.WriteInt32(valid.Plots.Count);
                foreach (PlotSnapshot plot in valid.Plots)
                {
                    WritePlotSnapshot(writer, plot);
                }

                writer.WriteInt32(valid.Crops.Count);
                foreach (CropState crop in valid.Crops)
                {
                    writer.WriteBytes(crop.StatePayload.Span);
                }

                writer.WriteInt32(valid.CommandIdempotencyRecords.Count);
                foreach (CropCommandIdempotencyRecord record in valid.CommandIdempotencyRecords)
                {
                    WriteCommandRecord(writer, record);
                }

                writer.WriteInt32(valid.QualityIdempotencyRecords.Count);
                foreach (CropQualityIdempotencyRecord record in valid.QualityIdempotencyRecords)
                {
                    WriteQualityRecord(writer, record);
                }

                writer.WriteInt32(valid.TimeWatermarks.Count);
                foreach (CropTimeDomainWatermark watermark in valid.TimeWatermarks)
                {
                    writer.WriteString(watermark.TimeDomain.Value);
                    writer.WriteInt64(watermark.LastTick);
                    writer.WriteInt64(watermark.LastUnits);
                }

                writer.WriteUInt32(valid.NextEventSequence);
                byte[] body = writer.ToArray();
                byte[] checksum = SHA256.HashData(body);
                byte[] result = new byte[body.Length + checksum.Length];
                body.CopyTo(result, 0);
                checksum.CopyTo(result, body.Length);
                return Result<byte[]>.Success(result);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSnapshot,
                    exception.Message));
            }
        }

        /// <summary>Decodes and validates crop snapshot payload bytes.</summary>
        public static Result<CropSnapshot> Decode(ReadOnlyMemory<byte> payload)
        {
            try
            {
                byte[] data = payload.ToArray();
                if (data.Length <= 32)
                {
                    throw new AgricultureBinaryFormatException("Crop snapshot payload is truncated.");
                }

                ReadOnlySpan<byte> body = data.AsSpan(0, data.Length - 32);
                ReadOnlySpan<byte> expectedChecksum = data.AsSpan(data.Length - 32);
                byte[] actualChecksum = SHA256.HashData(body);
                if (!actualChecksum.AsSpan().SequenceEqual(expectedChecksum))
                {
                    throw new AgricultureBinaryFormatException("Crop snapshot payload checksum does not match.");
                }

                AgricultureBinaryReader reader = new(new ReadOnlyMemory<byte>(body.ToArray()));
                uint magic = reader.ReadUInt32();
                if (magic != Magic)
                {
                    throw new AgricultureBinaryFormatException("Crop snapshot payload magic does not match.");
                }

                string schemaValue = reader.ReadString();
                int schemaVersion = reader.ReadInt32();
                WorldId world = AgricultureBinaryFields.ReadWorldId(reader);
                int definitionCount = CropStatePayloadCodec.ReadCount(reader, "crop definitions");
                CropDefinition[] definitions = new CropDefinition[definitionCount];
                for (int index = 0; index < definitionCount; index++)
                {
                    definitions[index] = ReadCropDefinition(reader);
                }

                int plotCount = CropStatePayloadCodec.ReadCount(reader, "plots");
                PlotSnapshot[] plots = new PlotSnapshot[plotCount];
                for (int index = 0; index < plotCount; index++)
                {
                    plots[index] = ReadPlotSnapshot(reader);
                }

                int cropCount = CropStatePayloadCodec.ReadCount(reader, "crops");
                CropState[] crops = new CropState[cropCount];
                for (int index = 0; index < cropCount; index++)
                {
                    byte[] stateBytes = reader.ReadBytes();
                    Result<CropState> state = CropStatePayloadCodec.Decode(new ReadOnlyMemory<byte>(stateBytes));
                    if (!state.IsSuccess)
                    {
                        return Result<CropSnapshot>.Failure(state.Error);
                    }

                    crops[index] = state.Value;
                }

                int commandCount = CropStatePayloadCodec.ReadCount(reader, "crop command idempotency records");
                CropCommandIdempotencyRecord[] commands = new CropCommandIdempotencyRecord[commandCount];
                for (int index = 0; index < commandCount; index++)
                {
                    commands[index] = ReadCommandRecord(reader);
                }

                int qualityCount = CropStatePayloadCodec.ReadCount(reader, "crop quality idempotency records");
                CropQualityIdempotencyRecord[] qualityRecords = new CropQualityIdempotencyRecord[qualityCount];
                for (int index = 0; index < qualityCount; index++)
                {
                    qualityRecords[index] = ReadQualityRecord(reader);
                }

                int watermarkCount = CropStatePayloadCodec.ReadCount(reader, "crop time watermarks");
                CropTimeDomainWatermark[] watermarks = new CropTimeDomainWatermark[watermarkCount];
                for (int index = 0; index < watermarkCount; index++)
                {
                    watermarks[index] = new CropTimeDomainWatermark(
                        new TimeDomainId(reader.ReadString()),
                        reader.ReadInt64(),
                        reader.ReadInt64());
                }

                uint nextEventSequence = reader.ReadUInt32();
                reader.EnsureEnd();
                CropSnapshot snapshot = new(
                    world,
                    new SchemaId(schemaValue),
                    schemaVersion,
                    Array.AsReadOnly(definitions),
                    Array.AsReadOnly(plots),
                    Array.AsReadOnly(crops),
                    Array.AsReadOnly(commands),
                    Array.AsReadOnly(qualityRecords),
                    Array.AsReadOnly(watermarks),
                    nextEventSequence);
                Result<CropSnapshot> validation = CropSnapshotValidator.Validate(snapshot, null);
                if (!validation.IsSuccess)
                {
                    return Result<CropSnapshot>.Failure(validation.Error);
                }

                return Result<CropSnapshot>.Success(validation.Value);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<CropSnapshot>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    CropErrorReasons.CropInvalidSnapshot,
                    exception.Message));
            }
        }

        private static void WriteCropDefinition(AgricultureBinaryWriter writer, CropDefinition definition)
        {
            CropStatePayloadCodec.WriteDefinitionRef(writer, definition.Definition);
            writer.WriteInt32(definition.Stages.Count);
            foreach (CropStageDefinition stage in definition.Stages)
            {
                writer.WriteString(stage.StageId);
                writer.WriteInt64(stage.RequiredTicksToNext);
            }

            writer.WriteInt32(definition.StagesAdvancedPerSeason);
            writer.WriteInt64(definition.BaseQuality.Raw);
            writer.WriteInt64(definition.FertilitySensitivity.Raw);
            writer.WriteInt64(definition.MinimumQuality.Raw);
            writer.WriteInt64(definition.MaximumQuality.Raw);
            writer.WriteInt64(definition.SeasonalQualityJitter.Raw);
            writer.WriteString(definition.QualityCalculatorId);
            writer.WriteInt32(definition.QualityCalculatorVersion);
            writer.WriteString(definition.StateSchema.Value);
            writer.WriteInt32(definition.StateSchemaVersion);
            CropRngPolicy rng = definition.Rng;
            writer.WriteString(rng.StreamName);
            writer.WriteInt32(rng.StreamVersion);
            writer.WriteString(rng.AlgorithmId);
            writer.WriteInt32(rng.AlgorithmVersion);
            writer.WriteString(rng.SeedDerivationId);
            writer.WriteInt32(rng.SeedDerivationVersion);
        }

        private static CropDefinition ReadCropDefinition(AgricultureBinaryReader reader)
        {
            DefinitionRef definition = CropStatePayloadCodec.ReadDefinitionRef(reader);
            int stageCount = CropStatePayloadCodec.ReadCount(reader, "crop stages");
            CropStageDefinition[] stages = new CropStageDefinition[stageCount];
            for (int index = 0; index < stageCount; index++)
            {
                stages[index] = new CropStageDefinition(reader.ReadString(), reader.ReadInt64());
            }

            int stagesPerSeason = reader.ReadInt32();
            Fixed64 baseQuality = new(reader.ReadInt64());
            Fixed64 sensitivity = new(reader.ReadInt64());
            Fixed64 minimumQuality = new(reader.ReadInt64());
            Fixed64 maximumQuality = new(reader.ReadInt64());
            Fixed64 jitter = new(reader.ReadInt64());
            string calculatorId = reader.ReadString();
            int calculatorVersion = reader.ReadInt32();
            SchemaId stateSchema = new(reader.ReadString());
            int stateSchemaVersion = reader.ReadInt32();
            CropRngPolicy rng = new(
                reader.ReadString(),
                reader.ReadInt32(),
                reader.ReadString(),
                reader.ReadInt32(),
                reader.ReadString(),
                reader.ReadInt32());
            return new CropDefinition(
                definition,
                Array.AsReadOnly(stages),
                stagesPerSeason,
                baseQuality,
                sensitivity,
                minimumQuality,
                maximumQuality,
                jitter,
                calculatorId,
                calculatorVersion,
                stateSchema,
                stateSchemaVersion,
                rng);
        }

        private static void WritePlotSnapshot(AgricultureBinaryWriter writer, PlotSnapshot plot)
        {
            AgricultureBinaryFields.WriteObjectRef(writer, plot.Plot);
            AgricultureBinaryFields.WriteNullableObjectRef(writer, plot.Owner);
            writer.WriteByte((byte)plot.LandState);
            writer.WriteString(plot.SoilCell.Field.Value);
            writer.WriteInt32(plot.SoilCell.X);
            writer.WriteInt32(plot.SoilCell.Y);
            writer.WriteInt32(plot.SoilCell.Z);
            writer.WriteString(plot.SoilUnitId);
            writer.WriteBool(plot.Anchor is not null);
            if (plot.Anchor is { } anchor)
            {
                writer.WriteString(anchor.Frame.Value);
                writer.WriteInt64(anchor.Coordinate.X);
                writer.WriteInt64(anchor.Coordinate.Y);
                writer.WriteInt64(anchor.Coordinate.Z);
            }

            writer.WriteInt64(plot.Version);
        }

        private static PlotSnapshot ReadPlotSnapshot(AgricultureBinaryReader reader)
        {
            ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
            ObjectRef? owner = AgricultureBinaryFields.ReadNullableObjectRef(reader);
            PlotLandState landState = (PlotLandState)reader.ReadByte();
            PlotSoilCell soilCell = new(
                new Gsr.Fields.Contracts.FieldId(reader.ReadString()),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32());
            string soilUnitId = reader.ReadString();
            Gsr.Spatial.Contracts.SpatialAnchor? anchor = null;
            if (reader.ReadBool())
            {
                Gsr.Spatial.Contracts.SpatialFrameId frame = new(reader.ReadString());
                Gsr.Spatial.Contracts.SpatialCoordinate coordinate =
                    new(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
                anchor = new Gsr.Spatial.Contracts.SpatialAnchor(frame, coordinate);
            }

            long version = reader.ReadInt64();
            return new PlotSnapshot(plot, owner, landState, soilCell, soilUnitId, anchor, version);
        }

        private static void WriteCommandRecord(
            AgricultureBinaryWriter writer,
            CropCommandIdempotencyRecord record)
        {
            AgricultureBinaryFields.WriteStableId(writer, record.CommandId.Value);
            writer.WriteString(record.Schema.Value);
            writer.WriteInt32(record.SchemaVersion);
            writer.WriteString(record.IdempotencyKey.Value);
            AgricultureBinaryFields.WriteStableId(writer, record.Causality.Value);
            AgricultureBinaryFields.WriteStableId(writer, record.CropId);
            writer.WriteBool(record.Plot != default);
            if (record.Plot != default)
            {
                AgricultureBinaryFields.WriteObjectRef(writer, record.Plot);
            }

            writer.WriteBool(record.CropDefinition != default);
            if (record.CropDefinition != default)
            {
                CropStatePayloadCodec.WriteDefinitionRef(writer, record.CropDefinition);
            }

            writer.WriteString(record.CalendarKey);
            writer.WriteString(record.SeasonKey);
            writer.WriteInt64(record.SeasonOrdinal);
            CommandResult result = record.Result;
            AgricultureBinaryFields.WriteStableId(writer, result.CommandId.Value);
            writer.WriteBool(result.Accepted);
            writer.WriteUInt16((ushort)result.ErrorCode);
            writer.WriteBool(result.Reason is not null);
            if (result.Reason is not null)
            {
                writer.WriteString(result.Reason);
            }

            writer.WriteBool(result.NewVersion.HasValue);
            if (result.NewVersion.HasValue)
            {
                writer.WriteInt64(result.NewVersion.Value);
            }

            writer.WriteInt32(result.Events.Count);
            foreach (EventEnvelope envelope in result.Events)
            {
                AgricultureBinaryFields.WriteEventEnvelope(writer, envelope);
            }
        }

        private static CropCommandIdempotencyRecord ReadCommandRecord(AgricultureBinaryReader reader)
        {
            CommandId commandId = new(AgricultureBinaryFields.ReadStableId(reader));
            SchemaId schema = new(reader.ReadString());
            int schemaVersion = reader.ReadInt32();
            IdempotencyKey key = new(reader.ReadString());
            CausalityId causality = new(AgricultureBinaryFields.ReadStableId(reader));
            StableId cropId = AgricultureBinaryFields.ReadStableId(reader);
            ObjectRef plot = reader.ReadBool() ? AgricultureBinaryFields.ReadObjectRef(reader) : default;
            DefinitionRef definition = reader.ReadBool()
                ? CropStatePayloadCodec.ReadDefinitionRef(reader)
                : default;
            string calendarKey = reader.ReadString();
            string seasonKey = reader.ReadString();
            long seasonOrdinal = reader.ReadInt64();
            CommandId resultCommandId = new(AgricultureBinaryFields.ReadStableId(reader));
            bool accepted = reader.ReadBool();
            ErrorCode errorCode = (ErrorCode)reader.ReadUInt16();
            string? reason = reader.ReadBool() ? reader.ReadString() : null;
            long? newVersion = reader.ReadBool() ? reader.ReadInt64() : null;
            int eventCount = CropStatePayloadCodec.ReadCount(reader, "crop command events");
            EventEnvelope[] events = new EventEnvelope[eventCount];
            for (int index = 0; index < eventCount; index++)
            {
                events[index] = AgricultureBinaryFields.ReadEventEnvelope(reader);
            }

            CommandResult result = new(
                resultCommandId,
                accepted,
                errorCode,
                reason,
                newVersion,
                Array.AsReadOnly(events));
            return new CropCommandIdempotencyRecord(
                commandId,
                schema,
                schemaVersion,
                key,
                causality,
                cropId,
                plot,
                definition,
                calendarKey,
                seasonKey,
                seasonOrdinal,
                result);
        }

        private static void WriteQualityRecord(
            AgricultureBinaryWriter writer,
            CropQualityIdempotencyRecord record)
        {
            writer.WriteString(record.IdempotencyKey.Value);
            AgricultureBinaryFields.WriteStableId(writer, record.CropId);
            writer.WriteInt64(record.ExpectedVersion);
            writer.WriteInt64(record.Result.Quality.Raw);
            writer.WriteString(record.Result.CalculatorId);
            writer.WriteInt32(record.Result.CalculatorVersion);
            writer.WriteString(record.Result.ExplanationCode);
            writer.WriteString(record.CalendarKey);
            writer.WriteString(record.ProcessedSeasonKey);
            writer.WriteInt64(record.SeasonOrdinal);
        }

        private static CropQualityIdempotencyRecord ReadQualityRecord(AgricultureBinaryReader reader)
        {
            IdempotencyKey key = new(reader.ReadString());
            StableId cropId = AgricultureBinaryFields.ReadStableId(reader);
            long expectedVersion = reader.ReadInt64();
            Fixed64 quality = new(reader.ReadInt64());
            string calculatorId = reader.ReadString();
            int calculatorVersion = reader.ReadInt32();
            string explanation = reader.ReadString();
            string calendarKey = reader.ReadString();
            string seasonKey = reader.ReadString();
            long seasonOrdinal = reader.ReadInt64();
            return new CropQualityIdempotencyRecord(
                key,
                cropId,
                expectedVersion,
                new CropQualityResult(quality, calculatorId, calculatorVersion, explanation),
                calendarKey,
                seasonKey,
                seasonOrdinal);
        }
    }
}

namespace Gsr.Domains.Agriculture.Runtime
{
    using Gsr.Domains.Agriculture.Contracts;

    /// <summary>
    /// Adapter exposing AGRI-001's authoritative soil fertility reader through <see cref="ISoilFertilityReader"/>.
    /// </summary>
    public sealed class SoilFertilityReader : ISoilFertilityReader
    {
        private readonly SoilFertilityCommandHandler _handler;

        public SoilFertilityReader(SoilFertilityCommandHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            _handler = handler;
        }

        /// <inheritdoc />
        public Result<Fixed64> ReadSoilFertility(ObjectRef plot) => _handler.ReadSoilFertility(plot);
    }

    /// <summary>
    /// Thread-safe authoritative store of crop states keyed by <see cref="StableId"/>. Queries return immutable
    /// snapshots; enumeration is deterministically ordered by CropId. Mutation uses strict ExpectedVersion compare
    /// and swap: conflicting versions fail with <see cref="ErrorCode.ConcurrencyConflict"/> and never overwrite
    /// newer state.
    /// </summary>
    public sealed class CropRegistry
    {
        private readonly object _sync = new();
        private Dictionary<StableId, CropState> _crops = new();

        internal object SyncRoot => _sync;

        /// <summary>Number of registered crops.</summary>
        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _crops.Count;
                }
            }
        }

        /// <summary>Returns one stored crop state or NotFound/ValidationFailed.</summary>
        public Result<CropState> Get(StableId cropId)
        {
            if (cropId.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop identifier is empty.");
            }

            lock (_sync)
            {
                if (_crops.TryGetValue(cropId, out CropState? state))
                {
                    return Result<CropState>.Success(state);
                }
            }

            return Failure(
                ErrorCode.NotFound,
                CropErrorReasons.CropNotFound,
                $"Crop '{cropId.High:x16}:{cropId.Low:x16}' is not registered.");
        }

        /// <summary>Returns the API-DOMAIN-005 projection of one stored crop.</summary>
        public Result<CropInstance> GetInstance(StableId cropId)
        {
            Result<CropState> state = Get(cropId);
            return state.IsSuccess
                ? Result<CropInstance>.Success(state.Value.ToInstance())
                : Result<CropInstance>.Failure(state.Error);
        }

        /// <summary>Returns all crop states in ascending CropId order.</summary>
        public IReadOnlyList<CropState> Enumerate()
        {
            lock (_sync)
            {
                CropState[] states = new CropState[_crops.Count];
                int index = 0;
                foreach (CropState state in _crops.Values)
                {
                    states[index++] = state;
                }

                Array.Sort(states, static (left, right) => left.CropId.CompareTo(right.CropId));
                return Array.AsReadOnly(states);
            }
        }

        /// <summary>
        /// Replaces one crop state using strict ExpectedVersion compare-and-swap. The updated state must be a
        /// structurally valid state with the exact next version (expectedVersion + 1) and unchanged immutable
        /// identity/plot/definition/calendar/sown tick fields.
        /// </summary>
        public Result<CropState> Commit(CropState? updatedState, long expectedVersion)
        {
            Result<Unit> structure = CropStateValidator.ValidateStructure(updatedState);
            if (!structure.IsSuccess)
            {
                return Result<CropState>.Failure(structure.Error);
            }

            CropState updated = updatedState!;
            if (expectedVersion < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropExpectedVersionMismatch,
                    $"ExpectedVersion must be non-negative, got {expectedVersion}.");
            }

            lock (_sync)
            {
                if (!_crops.TryGetValue(updated.CropId, out CropState? existing))
                {
                    return Failure(
                        ErrorCode.NotFound,
                        CropErrorReasons.CropNotFound,
                        $"Crop '{updated.CropId.High:x16}:{updated.CropId.Low:x16}' is not registered.");
                }

                if (existing.Version != expectedVersion)
                {
                    return Failure(
                        ErrorCode.ConcurrencyConflict,
                        CropErrorReasons.CropExpectedVersionMismatch,
                        $"Crop expected version {expectedVersion} does not match current version {existing.Version}.");
                }

                if (existing.Version == long.MaxValue)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropVersionOverflow,
                        "Crop version cannot be incremented beyond Int64 maximum.");
                }

                if (updated.Version != expectedVersion + 1)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        $"Updated crop version {updated.Version} must equal expected version {expectedVersion} + 1.");
                }

                if (updated.Plot != existing.Plot ||
                    updated.CropDefinition != existing.CropDefinition ||
                    !string.Equals(updated.CalendarKey, existing.CalendarKey, StringComparison.Ordinal) ||
                    updated.SownTick != existing.SownTick)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Updated crop state cannot change immutable plot/definition/calendar/sown fields.");
                }

                _crops[updated.CropId] = updated;
                return Result<CropState>.Success(updated);
            }
        }

        internal Result<CropState> Add(CropState? state)
        {
            Result<Unit> structure = CropStateValidator.ValidateStructure(state);
            if (!structure.IsSuccess)
            {
                return Result<CropState>.Failure(structure.Error);
            }

            CropState valid = state!;
            lock (_sync)
            {
                if (!_crops.TryAdd(valid.CropId, valid))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropAlreadyExists,
                        $"Crop '{valid.CropId.High:x16}:{valid.CropId.Low:x16}' is already registered.");
                }
            }

            return Result<CropState>.Success(valid);
        }

        internal void RestoreForRollback(CropState state)
        {
            lock (_sync)
            {
                _crops[state.CropId] = state;
            }
        }

        internal void ReplaceValidated(IReadOnlyList<CropState> states)
        {
            lock (_sync)
            {
                Dictionary<StableId, CropState> replacement = new(states.Count);
                foreach (CropState state in states)
                {
                    replacement.Add(state.CropId, state);
                }

                _crops = replacement;
            }
        }

        private static Result<CropState> Failure(ErrorCode code, string message, string detail)
            => Result<CropState>.Failure(new GsrError(code, message, detail));
    }

    /// <summary>
    /// Thread-safe single-logical-committer crop growth and season processor for one world. It owns no
    /// CalendarWeather types: season processing is driven by explicit <see cref="ProcessCropSeasonCommand"/>
    /// inputs. Growth advances deterministically from logical tick/time samples; season processing evaluates
    /// quality via a pure injected <see cref="ICropQualityCalculator"/>, reads authoritative fertility through
    /// <see cref="ISoilFertilityReader"/>, draws from per-crop deterministic RNG streams, validates provenance and
    /// bounds, commits with strict ExpectedVersion CAS and returns immutable event intents only after commit.
    /// Duplicate seasons are idempotent per crop <c>(CalendarKey, SeasonOrdinal, SeasonKey)</c>; command replays
    /// return the original result; failures leave crop states, event sequences, watermarks, ledgers and RNG states
    /// unchanged.
    /// </summary>
    public sealed class CropGrowthProcessor
    {
        private const string SeasonEventIdDerivationNamespace = "gsr.agriculture.crop-event";
        private const string GrowthEventIdDerivationNamespace = "gsr.agriculture.crop-growth-event";

        private static readonly CropGrowthTickResult EmptyGrowthResult = new(
            Array.Empty<EventEnvelope>(),
            0,
            0,
            0);

        private readonly object _sync = new();
        private readonly WorldId _worldId;
        private readonly CropDefinitionRegistry _definitions;
        private readonly CropRegistry _crops;
        private readonly PlotRegistry _plots;
        private readonly ICropQualityCalculator _calculator;
        private readonly ISoilFertilityReader _soilReader;
        private readonly IRandomService _random;
        private Dictionary<CommandId, CropCommandIdempotencyRecord> _byCommandId = new();
        private Dictionary<IdempotencyKey, CropCommandIdempotencyRecord> _byKey = new();
        private Dictionary<IdempotencyKey, CropQualityIdempotencyRecord> _qualityKeys = new();
        private Dictionary<TimeDomainId, CropTimeDomainWatermark> _watermarks = new();
        private uint _nextEventSequence;

        public CropGrowthProcessor(
            WorldId worldId,
            CropDefinitionRegistry definitions,
            PlotRegistry plots,
            ICropQualityCalculator calculator,
            ISoilFertilityReader soilFertilityReader,
            IRandomService randomService)
            : this(
                worldId,
                definitions,
                plots,
                calculator,
                soilFertilityReader,
                randomService,
                null)
        {
        }

        /// <summary>
        /// Creates a processor bound to an explicitly supplied crop store; a null store creates a fresh empty
        /// store. This supports composition/restart validation where a processor must operate over persisted crop
        /// states while definitions are reloaded independently.
        /// </summary>
        public CropGrowthProcessor(
            WorldId worldId,
            CropDefinitionRegistry definitions,
            PlotRegistry plots,
            ICropQualityCalculator calculator,
            ISoilFertilityReader soilFertilityReader,
            IRandomService randomService,
            CropRegistry? cropRegistry)
        {
            if (worldId.IsEmpty)
            {
                throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
            }

            ArgumentNullException.ThrowIfNull(definitions);
            ArgumentNullException.ThrowIfNull(plots);
            ArgumentNullException.ThrowIfNull(calculator);
            ArgumentNullException.ThrowIfNull(soilFertilityReader);
            ArgumentNullException.ThrowIfNull(randomService);
            _worldId = worldId;
            _definitions = definitions;
            _plots = plots;
            _calculator = calculator;
            _soilReader = soilFertilityReader;
            _random = randomService;
            _crops = cropRegistry ?? new CropRegistry();
        }

        /// <summary>World bound to this processor.</summary>
        public WorldId WorldId => _worldId;

        /// <summary>Definition registry consulted for crop definitions.</summary>
        public CropDefinitionRegistry Definitions => _definitions;

        /// <summary>Plot registry consulted for plot existence, retirement state and version.</summary>
        public PlotRegistry Plots => _plots;

        /// <summary>Crop store holding authoritative crop states.</summary>
        public CropRegistry Crops => _crops;

        /// <summary>Next deterministic event sequence high-water mark.</summary>
        public uint NextEventSequence
        {
            get
            {
                lock (_sync)
                {
                    return _nextEventSequence;
                }
            }
        }

        /// <summary>Returns the lightweight API projection of one crop.</summary>
        public Result<CropInstance> GetCrop(StableId cropId) => _crops.GetInstance(cropId);

        /// <summary>Returns the complete authoritative state of one crop.</summary>
        public Result<CropState> GetCropState(StableId cropId) => _crops.Get(cropId);

        /// <summary>Returns all crop states sorted by CropId.</summary>
        public IReadOnlyList<CropState> EnumerateCropStates() => _crops.Enumerate();

        /// <summary>Returns all crop API instances sorted by CropId.</summary>
        public IReadOnlyList<CropInstance> EnumerateCrops()
        {
            IReadOnlyList<CropState> states = _crops.Enumerate();
            CropInstance[] instances = new CropInstance[states.Count];
            for (int index = 0; index < states.Count; index++)
            {
                instances[index] = states[index].ToInstance();
            }

            return Array.AsReadOnly(instances);
        }

        /// <summary>
        /// Creates one crop on a registered non-retired plot. An identical command replay returns the original
        /// accepted result without adding another crop; reusing the command id/key or crop id for a different
        /// request is rejected explicitly.
        /// </summary>
        public CommandResult SowCrop(in SowCropCommand command, in CommandContext context)
        {
            if (command is null)
            {
                return Rejected(default, new GsrError(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.InvalidCommand,
                    "SowCropCommand is null."));
            }

            CommandId commandId = command.Id;
            Result<Unit> contextValidation = ValidateContext(in context, _worldId);
            if (!contextValidation.IsSuccess)
            {
                return Rejected(commandId, contextValidation.Error);
            }

            Result<Unit> metadataValidation = ValidateSowMetadata(in command, in context);
            if (!metadataValidation.IsSuccess)
            {
                return Rejected(commandId, metadataValidation.Error);
            }

            lock (_sync)
            {
                Result<CommandResult?> replay = ResolveSowReplayLocked(in command);
                if (!replay.IsSuccess)
                {
                    return Rejected(commandId, replay.Error);
                }

                if (replay.Value is not null)
                {
                    return replay.Value;
                }

                Result<PlotSnapshot> plotResult = ValidatePlotForCrop(command.Plot);
                if (!plotResult.IsSuccess)
                {
                    return Rejected(commandId, plotResult.Error);
                }

                Result<CropDefinition> definitionResult = _definitions.Get(command.CropDefinition);
                if (!definitionResult.IsSuccess)
                {
                    return Rejected(commandId, definitionResult.Error);
                }

                CropDefinition definition = definitionResult.Value;
                Result<Unit> definitionValidation = definition.Validate();
                if (!definitionValidation.IsSuccess)
                {
                    return Rejected(commandId, definitionValidation.Error);
                }

                Result<Unit> calculatorMatch = ValidateCalculatorMatch(definition);
                if (!calculatorMatch.IsSuccess)
                {
                    return Rejected(commandId, calculatorMatch.Error);
                }

                Result<CropState> existing = _crops.Get(command.CropId);
                if (existing.IsSuccess)
                {
                    return Rejected(commandId, new GsrError(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropAlreadyExists,
                        $"Crop '{command.CropId.High:x16}:{command.CropId.Low:x16}' is already registered."));
                }

                if (existing.Error.Code != ErrorCode.NotFound)
                {
                    return Rejected(commandId, existing.Error);
                }

                RngStreamKey rngKey = new(
                    _worldId,
                    command.CropId,
                    definition.Rng.StreamName,
                    definition.Rng.StreamVersion);
                Result<IRandomStream> stream = _random.Open(rngKey);
                if (!stream.IsSuccess)
                {
                    return Rejected(commandId, stream.Error);
                }

                RngStateDto rngState = stream.Value.Capture();
                CropState draft = new(
                    command.CropId,
                    command.Plot,
                    definition.Definition,
                    definition.InitialStageId,
                    0,
                    context.Tick,
                    command.CalendarKey,
                    string.Empty,
                    0,
                    definition.BaseQuality,
                    string.Empty,
                    0,
                    string.Empty,
                    rngState,
                    definition.StateSchema,
                    definition.StateSchemaVersion,
                    ReadOnlyMemory<byte>.Empty,
                    Array.Empty<CropSeasonProcessingRecord>(),
                    1);
                Result<byte[]> encoded = CropStatePayloadCodec.Encode(draft);
                if (!encoded.IsSuccess)
                {
                    return Rejected(commandId, encoded.Error);
                }

                CropState state = draft with { StatePayload = new ReadOnlyMemory<byte>(encoded.Value) };
                Result<Unit> stateValidation = CropStateValidator.Validate(state, definition);
                if (!stateValidation.IsSuccess)
                {
                    return Rejected(commandId, stateValidation.Error);
                }

                Result<CropState> added = _crops.Add(state);
                if (!added.IsSuccess)
                {
                    return Rejected(commandId, added.Error);
                }

                CommandResult result = new(
                    command.Id,
                    true,
                    ErrorCode.None,
                    null,
                    1,
                    Array.Empty<EventEnvelope>());
                CropCommandIdempotencyRecord ledger = new(
                    command.Id,
                    command.Schema,
                    command.SchemaVersion,
                    command.IdempotencyKey,
                    command.Causality,
                    command.CropId,
                    command.Plot,
                    command.CropDefinition,
                    command.CalendarKey,
                    string.Empty,
                    0,
                    result);
                StoreCommandLedgerLocked(ledger);
                return result;
            }
        }

        /// <summary>
        /// Processes one explicit logical-time growth sample for all registered crops. Pauses advance the domain
        /// watermark without growth; backward logical time is rejected; identical samples are idempotent empty
        /// successes. Stage transitions emit <see cref="CropStageChanged"/> intents only after the batch commits;
        /// any failure leaves all crop state, watermarks and event sequences unchanged.
        /// </summary>
        public Result<CropGrowthTickResult> ProcessTick(CropGrowthTickInput input)
        {
            if (!CropContractValidation.IsValidTimeDomain(input.TimeDomain))
            {
                return Result<CropGrowthTickResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidTimeDomain,
                    $"Crop growth time domain '{input.TimeDomain.Value}' is invalid."));
            }

            if (input.Tick < 0 || input.NowUnits < 0)
            {
                return Result<CropGrowthTickResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropGrowthTimeRegressed,
                    "Crop growth tick and time units must be non-negative."));
            }

            if (input.SpeedMultiplier <= 0)
            {
                return Result<CropGrowthTickResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSpeedMultiplier,
                    $"Crop growth speed multiplier must be positive, got {input.SpeedMultiplier}."));
            }

            if (input.Causality.Value.IsEmpty)
            {
                return Result<CropGrowthTickResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyCausality,
                    "Crop growth input causality is empty."));
            }

            lock (_sync)
            {
                bool hasWatermark = _watermarks.TryGetValue(input.TimeDomain, out CropTimeDomainWatermark watermark);
                long lastTick = hasWatermark ? watermark.LastTick : 0;
                long lastUnits = hasWatermark ? watermark.LastUnits : 0;
                if (hasWatermark && (input.Tick < lastTick || input.NowUnits < lastUnits))
                {
                    return Result<CropGrowthTickResult>.Failure(new GsrError(
                        ErrorCode.DomainRejected,
                        CropErrorReasons.CropGrowthTimeRegressed,
                        $"Logical time moved backwards for crop domain '{input.TimeDomain.Value}': " +
                        $"last=({lastTick},{lastUnits}), requested=({input.Tick},{input.NowUnits})."));
                }

                if (hasWatermark && input.Tick == lastTick && input.NowUnits == lastUnits)
                {
                    return Result<CropGrowthTickResult>.Success(EmptyGrowthResult);
                }

                if (input.IsPaused)
                {
                    _watermarks[input.TimeDomain] = new CropTimeDomainWatermark(
                        input.TimeDomain,
                        input.Tick,
                        input.NowUnits);
                    return Result<CropGrowthTickResult>.Success(EmptyGrowthResult);
                }

                long deltaUnits = input.NowUnits - lastUnits;
                Int128 scaled = (Int128)deltaUnits * input.SpeedMultiplier;
                if (scaled > long.MaxValue)
                {
                    return Result<CropGrowthTickResult>.Failure(new GsrError(
                        ErrorCode.DomainRejected,
                        CropErrorReasons.CropGrowthTimeOverflow,
                        "Crop growth elapsed time overflowed Int64."));
                }

                long deltaGrowth = (long)scaled;
                if (deltaGrowth == 0)
                {
                    _watermarks[input.TimeDomain] = new CropTimeDomainWatermark(
                        input.TimeDomain,
                        input.Tick,
                        input.NowUnits);
                    return Result<CropGrowthTickResult>.Success(EmptyGrowthResult);
                }

                List<CropState> crops = new(_crops.Enumerate());
                List<PendingGrowthUpdate> pending = new();
                int processed = 0;
                foreach (CropState crop in crops)
                {
                    Result<CropDefinition> definitionResult = _definitions.Get(crop.CropDefinition);
                    if (!definitionResult.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(definitionResult.Error);
                    }

                    CropDefinition definition = definitionResult.Value;
                    Result<Unit> definitionValidation = definition.Validate();
                    if (!definitionValidation.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(definitionValidation.Error);
                    }

                    Result<PlotSnapshot> plotResult = ValidatePlotForCrop(crop.Plot);
                    if (!plotResult.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(plotResult.Error);
                    }

                    if (!CropStateValidator.TryFindStage(definition, crop.GrowthStageId, out int stageIndex))
                    {
                        return Result<CropGrowthTickResult>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropInvalidGrowthStage,
                            $"Crop '{crop.CropId.High:x16}:{crop.CropId.Low:x16}' has unknown stage '{crop.GrowthStageId}'."));
                    }

                    processed++;
                    if (stageIndex == definition.Stages.Count - 1)
                    {
                        continue;
                    }

                    Int128 progressTotal = (Int128)crop.StageProgressTicks + deltaGrowth;
                    if (progressTotal > long.MaxValue)
                    {
                        return Result<CropGrowthTickResult>.Failure(new GsrError(
                            ErrorCode.DomainRejected,
                            CropErrorReasons.CropGrowthProgressOverflow,
                            "Crop stage growth progress overflowed Int64."));
                    }

                    long progress = (long)progressTotal;
                    int nextStageIndex = stageIndex;
                    bool stageChanged = false;
                    while (nextStageIndex < definition.Stages.Count - 1)
                    {
                        long required = definition.Stages[nextStageIndex].RequiredTicksToNext;
                        if (progress < required)
                        {
                            break;
                        }

                        progress -= required;
                        nextStageIndex++;
                        stageChanged = true;
                        if (nextStageIndex == definition.Stages.Count - 1)
                        {
                            progress = 0;
                            break;
                        }
                    }

                    string nextStageId = definition.Stages[nextStageIndex].StageId;
                    if (!stageChanged && progress == crop.StageProgressTicks)
                    {
                        continue;
                    }

                    if (crop.Version == long.MaxValue)
                    {
                        return Result<CropGrowthTickResult>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropVersionOverflow,
                            "Crop version cannot be incremented beyond Int64 maximum."));
                    }

                    CropState draft = crop with
                    {
                        GrowthStageId = nextStageId,
                        StageProgressTicks = progress,
                        Version = crop.Version + 1,
                        StatePayload = ReadOnlyMemory<byte>.Empty,
                    };
                    Result<byte[]> encoded = CropStatePayloadCodec.Encode(draft);
                    if (!encoded.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(encoded.Error);
                    }

                    CropState next = draft with { StatePayload = new ReadOnlyMemory<byte>(encoded.Value) };
                    Result<Unit> stateValidation = CropStateValidator.Validate(next, definition);
                    if (!stateValidation.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(stateValidation.Error);
                    }

                    pending.Add(new PendingGrowthUpdate(crop, next, stageChanged));
                }

                int eventCount = 0;
                foreach (PendingGrowthUpdate update in pending)
                {
                    if (update.StageChanged)
                    {
                        eventCount++;
                    }
                }

                if (eventCount > 0)
                {
                    ulong endSequence = (ulong)_nextEventSequence + (ulong)eventCount;
                    if (endSequence > uint.MaxValue)
                    {
                        return Result<CropGrowthTickResult>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.CropEventSequenceOverflow,
                            "Crop event sequence space is exhausted."));
                    }
                }

                List<EventEnvelope> events = new(eventCount);
                uint sequence = _nextEventSequence;
                foreach (PendingGrowthUpdate update in pending)
                {
                    if (!update.StageChanged)
                    {
                        continue;
                    }

                    CropStageChanged gameEvent = new(
                        update.Next.CropId,
                        update.Next.Plot,
                        update.Original.GrowthStageId,
                        update.Next.GrowthStageId,
                        update.Next.Version);
                    Result<byte[]> payload = CropEventPayloadCodec.Encode(gameEvent);
                    if (!payload.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(payload.Error);
                    }

                    Result<EventId> eventId = DeriveGrowthEventId(update.Next.CropId, sequence);
                    if (!eventId.IsSuccess)
                    {
                        return Result<CropGrowthTickResult>.Failure(eventId.Error);
                    }

                    events.Add(new EventEnvelope(
                        eventId.Value,
                        gameEvent.TypeId,
                        _worldId,
                        input.Tick,
                        input.TimeDomain,
                        input.NowUnits,
                        update.Next.Plot,
                        input.Causality,
                        null,
                        0,
                        sequence,
                        CropEventSchemas.CropStageChanged,
                        CropEventSchemas.SchemaVersion,
                        payload.Value));
                    sequence++;
                }

                List<CropState> appliedOriginals = new();
                foreach (PendingGrowthUpdate update in pending)
                {
                    Result<CropState> commit = _crops.Commit(update.Next, update.Original.Version);
                    if (!commit.IsSuccess)
                    {
                        for (int index = appliedOriginals.Count - 1; index >= 0; index--)
                        {
                            _crops.RestoreForRollback(appliedOriginals[index]);
                        }

                        return Result<CropGrowthTickResult>.Failure(commit.Error);
                    }

                    appliedOriginals.Add(update.Original);
                }

                _nextEventSequence = checked((uint)((ulong)_nextEventSequence + (ulong)events.Count));
                _watermarks[input.TimeDomain] = new CropTimeDomainWatermark(
                    input.TimeDomain,
                    input.Tick,
                    input.NowUnits);
                return Result<CropGrowthTickResult>.Success(new CropGrowthTickResult(
                    Array.AsReadOnly(events.ToArray()),
                    processed,
                    pending.Count,
                    deltaGrowth));
            }
        }

        /// <summary>
        /// Processes one season command for all crops whose CalendarKey matches the command and whose
        /// <c>(CalendarKey, SeasonOrdinal)</c> has not been processed. Matching already-processed crops are
        /// idempotently skipped; conflicting or regressed season identities, missing definitions/plots, retired
        /// plots, soil read failures, calculator failures, invalid quality results and CAS failures reject the
        /// whole command atomically with no state, RNG, ledger, sequence or event changes.
        /// </summary>
        public CommandResult ProcessCropSeason(
            in ProcessCropSeasonCommand command,
            in CommandContext context)
        {
            if (command is null)
            {
                return Rejected(default, new GsrError(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.InvalidCommand,
                    "ProcessCropSeasonCommand is null."));
            }

            CommandId commandId = command.Id;
            Result<Unit> contextValidation = ValidateContext(in context, _worldId);
            if (!contextValidation.IsSuccess)
            {
                return Rejected(commandId, contextValidation.Error);
            }

            Result<Unit> metadataValidation = ValidateSeasonMetadata(in command, in context);
            if (!metadataValidation.IsSuccess)
            {
                return Rejected(commandId, metadataValidation.Error);
            }

            lock (_sync)
            {
                Result<CommandResult?> replay = ResolveSeasonReplayLocked(in command);
                if (!replay.IsSuccess)
                {
                    return Rejected(commandId, replay.Error);
                }

                if (replay.Value is not null)
                {
                    return replay.Value;
                }

                List<CropState> allCrops = new(_crops.Enumerate());
                List<PendingSeasonUpdate> pending = new();
                List<(RngStreamKey Key, RngStateDto State)> touchedRng = new();
                bool rngCommitted = false;
                try
                {
                    foreach (CropState crop in allCrops)
                    {
                        if (crop.Plot.World != _worldId)
                        {
                            continue;
                        }

                        if (!string.Equals(crop.CalendarKey, command.CalendarKey, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        CropSeasonProcessingRecord? existingRecord = FindSeasonRecord(
                            crop,
                            command.CalendarKey,
                            command.SeasonOrdinal);
                        if (existingRecord is not null)
                        {
                            if (string.Equals(existingRecord.SeasonKey, command.SeasonKey, StringComparison.Ordinal))
                            {
                                continue;
                            }

                            return Rejected(commandId, new GsrError(
                                ErrorCode.DomainRejected,
                                CropErrorReasons.CropSeasonConflict,
                                $"Crop '{crop.CropId.High:x16}:{crop.CropId.Low:x16}' already processed season " +
                                $"{command.CalendarKey}#{command.SeasonOrdinal} with a different season key."));
                        }

                        if (command.SeasonOrdinal <= crop.LastProcessedSeasonOrdinal)
                        {
                            return Rejected(commandId, new GsrError(
                                ErrorCode.DomainRejected,
                                CropErrorReasons.CropSeasonOrdinalRegressed,
                                $"Crop '{crop.CropId.High:x16}:{crop.CropId.Low:x16}' has already processed season " +
                                $"ordinal {crop.LastProcessedSeasonOrdinal}; requested {command.SeasonOrdinal}."));
                        }

                        Result<CropDefinition> definitionResult = _definitions.Get(crop.CropDefinition);
                        if (!definitionResult.IsSuccess)
                        {
                            return Rejected(commandId, definitionResult.Error);
                        }

                        CropDefinition definition = definitionResult.Value;
                        Result<Unit> definitionValidation = definition.Validate();
                        if (!definitionValidation.IsSuccess)
                        {
                            return Rejected(commandId, definitionValidation.Error);
                        }

                        Result<Unit> calculatorMatch = ValidateCalculatorMatch(definition);
                        if (!calculatorMatch.IsSuccess)
                        {
                            return Rejected(commandId, calculatorMatch.Error);
                        }

                        if (!CropStateValidator.TryFindStage(definition, crop.GrowthStageId, out int stageIndex))
                        {
                            return Rejected(commandId, new GsrError(
                                ErrorCode.ValidationFailed,
                                CropErrorReasons.CropInvalidGrowthStage,
                                $"Crop '{crop.CropId.High:x16}:{crop.CropId.Low:x16}' has unknown stage '{crop.GrowthStageId}'."));
                        }

                        Result<PlotSnapshot> plotResult = ValidatePlotForCrop(crop.Plot);
                        if (!plotResult.IsSuccess)
                        {
                            return Rejected(commandId, plotResult.Error);
                        }

                        PlotSnapshot plot = plotResult.Value;
                        Result<Fixed64> soilResult = _soilReader.ReadSoilFertility(crop.Plot);
                        if (!soilResult.IsSuccess)
                        {
                            GsrError soilError = soilResult.Error;
                            if (soilError.Code == ErrorCode.None)
                            {
                                soilError = new GsrError(
                                    ErrorCode.InternalError,
                                    CropErrorReasons.CropInvalidState,
                                    "Soil fertility reader failed without an error code.");
                            }

                            return Rejected(commandId, soilError);
                        }

                        RngStreamKey rngKey = new(
                            _worldId,
                            crop.CropId,
                            definition.Rng.StreamName,
                            definition.Rng.StreamVersion);
                        RngStateDto originalRng = crop.RngState;
                        Result<IRandomStream> restoredRng = _random.Restore(rngKey, originalRng);
                        if (!restoredRng.IsSuccess)
                        {
                            return Rejected(commandId, restoredRng.Error);
                        }

                        touchedRng.Add((rngKey, originalRng));
                        Fixed64 unit = restoredRng.Value.NextUnitFixed64();
                        RngStateDto nextRng = restoredRng.Value.Capture();
                        Fixed64 baseQuality;
                        try
                        {
                            baseQuality = DeriveSeasonBaseQuality(definition, unit);
                        }
                        catch (OverflowException)
                        {
                            return Rejected(commandId, new GsrError(
                                ErrorCode.DomainRejected,
                                CropErrorReasons.CropQualityValueOverflow,
                                "Crop season base quality adjustment overflowed Fixed64."));
                        }

                        CropQualityInput input = new(
                            plot.Plot,
                            crop.CropId,
                            crop.CropDefinition,
                            command.CalendarKey,
                            command.SeasonKey,
                            command.SeasonOrdinal,
                            baseQuality,
                            soilResult.Value,
                            definition.FertilitySensitivity,
                            plot.Version,
                            crop.Version);
                        Result<CropQualityResult> calculation = _calculator.Calculate(in input);
                        if (!calculation.IsSuccess)
                        {
                            GsrError calculationError = calculation.Error;
                            if (calculationError.Code == ErrorCode.None)
                            {
                                calculationError = new GsrError(
                                    ErrorCode.InternalError,
                                    CropErrorReasons.CropInvalidQualityInput,
                                    "Crop quality calculator failed without an error code.");
                            }

                            return Rejected(commandId, calculationError);
                        }

                        CropQualityResult qualityResult = calculation.Value;
                        Result<Unit> qualityValidation = ValidateQualityResult(definition, qualityResult);
                        if (!qualityValidation.IsSuccess)
                        {
                            return Rejected(commandId, qualityValidation.Error);
                        }

                        int nextStageIndex = stageIndex;
                        for (int step = 0;
                            step < definition.StagesAdvancedPerSeason &&
                                nextStageIndex < definition.Stages.Count - 1;
                            step++)
                        {
                            nextStageIndex++;
                        }

                        string nextStageId = definition.Stages[nextStageIndex].StageId;
                        long nextProgress = nextStageIndex == stageIndex ? crop.StageProgressTicks : 0;
                        if (nextStageIndex == definition.Stages.Count - 1)
                        {
                            nextProgress = 0;
                        }

                        bool stageChanged = !string.Equals(
                            nextStageId,
                            crop.GrowthStageId,
                            StringComparison.Ordinal);
                        if (crop.Version == long.MaxValue)
                        {
                            return Rejected(commandId, new GsrError(
                                ErrorCode.ValidationFailed,
                                CropErrorReasons.CropVersionOverflow,
                                "Crop version cannot be incremented beyond Int64 maximum."));
                        }

                        long nextVersion = crop.Version + 1;
                        CropSeasonProcessingRecord seasonRecord = new(
                            command.CalendarKey,
                            command.SeasonKey,
                            command.SeasonOrdinal,
                            context.Tick,
                            qualityResult.Quality,
                            qualityResult.CalculatorId,
                            qualityResult.CalculatorVersion,
                            qualityResult.ExplanationCode,
                            nextVersion,
                            command.Causality);
                        CropSeasonProcessingRecord[] records =
                            new CropSeasonProcessingRecord[crop.SeasonRecords.Count + 1];
                        for (int index = 0; index < crop.SeasonRecords.Count; index++)
                        {
                            records[index] = crop.SeasonRecords[index];
                        }

                        records[records.Length - 1] = seasonRecord;
                        CropState draft = new(
                            crop.CropId,
                            crop.Plot,
                            crop.CropDefinition,
                            nextStageId,
                            nextProgress,
                            crop.SownTick,
                            crop.CalendarKey,
                            command.SeasonKey,
                            command.SeasonOrdinal,
                            qualityResult.Quality,
                            qualityResult.CalculatorId,
                            qualityResult.CalculatorVersion,
                            qualityResult.ExplanationCode,
                            nextRng,
                            crop.StateSchema,
                            crop.StateSchemaVersion,
                            ReadOnlyMemory<byte>.Empty,
                            Array.AsReadOnly(records),
                            nextVersion);
                        Result<byte[]> encoded = CropStatePayloadCodec.Encode(draft);
                        if (!encoded.IsSuccess)
                        {
                            return Rejected(commandId, encoded.Error);
                        }

                        CropState next = draft with { StatePayload = new ReadOnlyMemory<byte>(encoded.Value) };
                        Result<Unit> stateValidation = CropStateValidator.Validate(next, definition);
                        if (!stateValidation.IsSuccess)
                        {
                            return Rejected(commandId, stateValidation.Error);
                        }

                        pending.Add(new PendingSeasonUpdate(
                            crop,
                            next,
                            stageChanged,
                            crop.GrowthStageId));
                    }

                    int eventCount = 0;
                    foreach (PendingSeasonUpdate update in pending)
                    {
                        eventCount += update.StageChanged ? 3 : 2;
                    }

                    if (eventCount > 0)
                    {
                        ulong endSequence = (ulong)_nextEventSequence + (ulong)eventCount;
                        if (endSequence > uint.MaxValue)
                        {
                            return Rejected(commandId, new GsrError(
                                ErrorCode.ValidationFailed,
                                CropErrorReasons.CropEventSequenceOverflow,
                                "Crop event sequence space is exhausted."));
                        }
                    }

                    List<EventEnvelope> events = new(eventCount);
                    uint sequence = _nextEventSequence;
                    ulong ordinal = 0;
                    foreach (PendingSeasonUpdate update in pending)
                    {
                        CropState next = update.Next;
                        if (update.StageChanged)
                        {
                            CropStageChanged stageEvent = new(
                                next.CropId,
                                next.Plot,
                                update.PreviousStageId,
                                next.GrowthStageId,
                                next.Version);
                            Result<byte[]> stagePayload = CropEventPayloadCodec.Encode(stageEvent);
                            if (!stagePayload.IsSuccess)
                            {
                                return Rejected(commandId, stagePayload.Error);
                            }

                            Result<EventId> stageId = DeriveCommandEventId(command.Id, ordinal);
                            if (!stageId.IsSuccess)
                            {
                                return Rejected(commandId, stageId.Error);
                            }

                            events.Add(new EventEnvelope(
                                stageId.Value,
                                stageEvent.TypeId,
                                _worldId,
                                context.Tick,
                                AgricultureEventSchemas.SimulationTickTimeDomain,
                                context.Tick,
                                next.Plot,
                                command.Causality,
                                null,
                                0,
                                sequence,
                                CropEventSchemas.CropStageChanged,
                                CropEventSchemas.SchemaVersion,
                                stagePayload.Value));
                            sequence++;
                            ordinal++;
                        }

                        CropQualityCommitted qualityEvent = new(
                            next.CropId,
                            next.Plot,
                            command.CalendarKey,
                            command.SeasonKey,
                            command.SeasonOrdinal,
                            next.Quality,
                            next.LastQualityCalculatorId,
                            next.LastQualityCalculatorVersion,
                            next.LastQualityExplanationCode,
                            next.Version);
                        Result<byte[]> qualityPayload = CropEventPayloadCodec.Encode(qualityEvent);
                        if (!qualityPayload.IsSuccess)
                        {
                            return Rejected(commandId, qualityPayload.Error);
                        }

                        Result<EventId> qualityId = DeriveCommandEventId(command.Id, ordinal);
                        if (!qualityId.IsSuccess)
                        {
                            return Rejected(commandId, qualityId.Error);
                        }

                        events.Add(new EventEnvelope(
                            qualityId.Value,
                            qualityEvent.TypeId,
                            _worldId,
                            context.Tick,
                            AgricultureEventSchemas.SimulationTickTimeDomain,
                            context.Tick,
                            next.Plot,
                            command.Causality,
                            null,
                            0,
                            sequence,
                            CropEventSchemas.CropQualityCommitted,
                            CropEventSchemas.SchemaVersion,
                            qualityPayload.Value));
                        sequence++;
                        ordinal++;

                        CropSeasonProcessed seasonEvent = new(
                            next.CropId,
                            next.Plot,
                            command.CalendarKey,
                            command.SeasonKey,
                            command.SeasonOrdinal,
                            next.Version);
                        Result<byte[]> seasonPayload = CropEventPayloadCodec.Encode(seasonEvent);
                        if (!seasonPayload.IsSuccess)
                        {
                            return Rejected(commandId, seasonPayload.Error);
                        }

                        Result<EventId> seasonId = DeriveCommandEventId(command.Id, ordinal);
                        if (!seasonId.IsSuccess)
                        {
                            return Rejected(commandId, seasonId.Error);
                        }

                        events.Add(new EventEnvelope(
                            seasonId.Value,
                            seasonEvent.TypeId,
                            _worldId,
                            context.Tick,
                            AgricultureEventSchemas.SimulationTickTimeDomain,
                            context.Tick,
                            next.Plot,
                            command.Causality,
                            null,
                            0,
                            sequence,
                            CropEventSchemas.CropSeasonProcessed,
                            CropEventSchemas.SchemaVersion,
                            seasonPayload.Value));
                        sequence++;
                        ordinal++;
                    }

                    List<CropState> appliedOriginals = new();
                    foreach (PendingSeasonUpdate update in pending)
                    {
                        Result<CropState> commit = _crops.Commit(update.Next, update.Original.Version);
                        if (!commit.IsSuccess)
                        {
                            for (int index = appliedOriginals.Count - 1; index >= 0; index--)
                            {
                                _crops.RestoreForRollback(appliedOriginals[index]);
                            }

                            return Rejected(commandId, commit.Error);
                        }

                        appliedOriginals.Add(update.Original);
                    }

                    _nextEventSequence = checked((uint)((ulong)_nextEventSequence + (ulong)events.Count));
                    CommandResult result = new(
                        command.Id,
                        true,
                        ErrorCode.None,
                        null,
                        null,
                        Array.AsReadOnly(events.ToArray()));
                    CropCommandIdempotencyRecord ledger = new(
                        command.Id,
                        command.Schema,
                        command.SchemaVersion,
                        command.IdempotencyKey,
                        command.Causality,
                        default,
                        default,
                        default,
                        command.CalendarKey,
                        command.SeasonKey,
                        command.SeasonOrdinal,
                        CopyCommandResult(result));
                    StoreCommandLedgerLocked(ledger);
                    rngCommitted = true;
                    return result;
                }
                finally
                {
                    if (!rngCommitted)
                    {
                        RollbackRngLocked(touchedRng);
                    }
                }
            }
        }

        /// <summary>
        /// Direct quality commit entry required by API-DOMAIN-005. Uses strict ExpectedVersion CAS and an
        /// IdempotencyKey ledger; a replay of the same key/request or the same already-processed season with an
        /// identical quality result succeeds without changing version or state, while conflicting duplicates,
        /// regressed ordinals, provenance/range violations and stale versions fail explicitly.
        /// </summary>
        public Result<Unit> CommitCropQuality(
            StableId cropId,
            long expectedCropVersion,
            CropQualityResult result,
            string calendarKey,
            string processedSeasonKey,
            long seasonOrdinal,
            IdempotencyKey key)
        {
            if (cropId.IsEmpty)
            {
                return UnitFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop identifier is empty.");
            }

            if (expectedCropVersion < 0)
            {
                return UnitFailure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidExpectedVersion,
                    $"ExpectedCropVersion must be non-negative, got {expectedCropVersion}.");
            }

            if (result is null)
            {
                return UnitFailure(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.CropInvalidQualityInput,
                    "Crop quality result is null.");
            }

            if (!CropContractValidation.IsValidStableKey(calendarKey) ||
                !CropContractValidation.IsValidStableKey(processedSeasonKey))
            {
                return UnitFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "Crop quality commit calendar or season key is empty or invalid.");
            }

            if (seasonOrdinal <= 0)
            {
                return UnitFailure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonOrdinal,
                    $"SeasonOrdinal must be positive, got {seasonOrdinal}.");
            }

            if (!CropContractValidation.IsValidStableKey(key.Value))
            {
                return UnitFailure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyIdempotencyKey,
                    "Crop quality commit idempotency key is empty or invalid.");
            }

            lock (_sync)
            {
                if (_qualityKeys.TryGetValue(key, out CropQualityIdempotencyRecord? existingKey))
                {
                    if (MatchesQualityKeyRecord(
                        existingKey,
                        cropId,
                        expectedCropVersion,
                        result,
                        calendarKey,
                        processedSeasonKey,
                        seasonOrdinal))
                    {
                        return Result<Unit>.Success(Unit.Value);
                    }

                    return UnitFailure(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropIdempotencyConflict,
                        "Crop quality idempotency key was already used for a different request.");
                }

                Result<CropState> cropResult = _crops.Get(cropId);
                if (!cropResult.IsSuccess)
                {
                    return Result<Unit>.Failure(cropResult.Error);
                }

                CropState crop = cropResult.Value;
                Result<CropDefinition> definitionResult = _definitions.Get(crop.CropDefinition);
                if (!definitionResult.IsSuccess)
                {
                    return Result<Unit>.Failure(definitionResult.Error);
                }

                CropDefinition definition = definitionResult.Value;
                Result<Unit> definitionValidation = definition.Validate();
                if (!definitionValidation.IsSuccess)
                {
                    return Result<Unit>.Failure(definitionValidation.Error);
                }

                Result<Unit> calculatorMatch = ValidateCalculatorMatch(definition);
                if (!calculatorMatch.IsSuccess)
                {
                    return Result<Unit>.Failure(calculatorMatch.Error);
                }

                Result<Unit> qualityValidation = ValidateQualityResult(definition, result);
                if (!qualityValidation.IsSuccess)
                {
                    return Result<Unit>.Failure(qualityValidation.Error);
                }

                Result<PlotSnapshot> plotResult = ValidatePlotForCrop(crop.Plot);
                if (!plotResult.IsSuccess)
                {
                    return Result<Unit>.Failure(plotResult.Error);
                }

                CropSeasonProcessingRecord? existingSeason = FindSeasonRecord(
                    crop,
                    calendarKey,
                    seasonOrdinal);
                if (existingSeason is not null)
                {
                    if (string.Equals(existingSeason.SeasonKey, processedSeasonKey, StringComparison.Ordinal) &&
                        existingSeason.Quality == result.Quality &&
                        string.Equals(existingSeason.CalculatorId, result.CalculatorId, StringComparison.Ordinal) &&
                        existingSeason.CalculatorVersion == result.CalculatorVersion &&
                        string.Equals(existingSeason.ExplanationCode, result.ExplanationCode, StringComparison.Ordinal))
                    {
                        _qualityKeys.Add(
                            key,
                            new CropQualityIdempotencyRecord(
                                key,
                                cropId,
                                expectedCropVersion,
                                result,
                                calendarKey,
                                processedSeasonKey,
                                seasonOrdinal));
                        return Result<Unit>.Success(Unit.Value);
                    }

                    return UnitFailure(
                        ErrorCode.DomainRejected,
                        CropErrorReasons.CropSeasonConflict,
                        $"Crop '{cropId.High:x16}:{cropId.Low:x16}' already processed season " +
                        $"{calendarKey}#{seasonOrdinal} with different data.");
                }

                if (seasonOrdinal <= crop.LastProcessedSeasonOrdinal)
                {
                    return UnitFailure(
                        ErrorCode.DomainRejected,
                        CropErrorReasons.CropSeasonOrdinalRegressed,
                        $"Crop '{cropId.High:x16}:{cropId.Low:x16}' already processed season ordinal " +
                        $"{crop.LastProcessedSeasonOrdinal}; requested {seasonOrdinal}.");
                }

                if (crop.Version != expectedCropVersion)
                {
                    return UnitFailure(
                        ErrorCode.ConcurrencyConflict,
                        CropErrorReasons.CropExpectedVersionMismatch,
                        $"Crop expected version {expectedCropVersion} does not match current version {crop.Version}.");
                }

                if (expectedCropVersion == long.MaxValue)
                {
                    return UnitFailure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropVersionOverflow,
                        "Crop version cannot be incremented beyond Int64 maximum.");
                }

                long nextVersion = crop.Version + 1;
                CropSeasonProcessingRecord seasonRecord = new(
                    calendarKey,
                    processedSeasonKey,
                    seasonOrdinal,
                    0,
                    result.Quality,
                    result.CalculatorId,
                    result.CalculatorVersion,
                    result.ExplanationCode,
                    nextVersion,
                    null);
                CropSeasonProcessingRecord[] records =
                    new CropSeasonProcessingRecord[crop.SeasonRecords.Count + 1];
                for (int index = 0; index < crop.SeasonRecords.Count; index++)
                {
                    records[index] = crop.SeasonRecords[index];
                }

                records[records.Length - 1] = seasonRecord;
                CropState draft = new(
                    crop.CropId,
                    crop.Plot,
                    crop.CropDefinition,
                    crop.GrowthStageId,
                    crop.StageProgressTicks,
                    crop.SownTick,
                    crop.CalendarKey,
                    processedSeasonKey,
                    seasonOrdinal,
                    result.Quality,
                    result.CalculatorId,
                    result.CalculatorVersion,
                    result.ExplanationCode,
                    crop.RngState,
                    crop.StateSchema,
                    crop.StateSchemaVersion,
                    ReadOnlyMemory<byte>.Empty,
                    Array.AsReadOnly(records),
                    nextVersion);
                Result<byte[]> encoded = CropStatePayloadCodec.Encode(draft);
                if (!encoded.IsSuccess)
                {
                    return Result<Unit>.Failure(encoded.Error);
                }

                CropState next = draft with { StatePayload = new ReadOnlyMemory<byte>(encoded.Value) };
                Result<Unit> stateValidation = CropStateValidator.Validate(next, definition);
                if (!stateValidation.IsSuccess)
                {
                    return Result<Unit>.Failure(stateValidation.Error);
                }

                Result<CropState> commit = _crops.Commit(next, expectedCropVersion);
                if (!commit.IsSuccess)
                {
                    return Result<Unit>.Failure(commit.Error);
                }

                _qualityKeys.Add(
                    key,
                    new CropQualityIdempotencyRecord(
                        key,
                        cropId,
                        expectedCropVersion,
                        result,
                        calendarKey,
                        processedSeasonKey,
                        seasonOrdinal));
                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>
        /// Captures an immutable snapshot containing definitions, associated plot snapshots, all crop states,
        /// command/quality idempotency ledgers, time-domain watermarks and event sequence high-water.
        /// </summary>
        public CropSnapshot ExportSnapshot()
        {
            lock (_sync)
            {
                IReadOnlyList<CropDefinition> definitions = _definitions.Enumerate();
                IReadOnlyList<PlotSnapshot> plots = _plots.Enumerate();
                IReadOnlyList<CropState> crops = _crops.Enumerate();
                List<CropCommandIdempotencyRecord> commandRecords = new(_byKey.Count);
                foreach (CropCommandIdempotencyRecord record in _byKey.Values)
                {
                    commandRecords.Add(CopyCommandRecord(record));
                }

                commandRecords.Sort(static (left, right) =>
                    CropSnapshotValidator.CompareCommandRecords(left, right));
                List<CropQualityIdempotencyRecord> qualityRecords = new(_qualityKeys.Values);
                qualityRecords.Sort(static (left, right) => left.IdempotencyKey.CompareTo(right.IdempotencyKey));
                List<CropTimeDomainWatermark> watermarks = new(_watermarks.Values);
                watermarks.Sort(static (left, right) => left.TimeDomain.CompareTo(right.TimeDomain));
                return new CropSnapshot(
                    _worldId,
                    CropSnapshotSchema.Schema,
                    CropSnapshotSchema.SchemaVersion,
                    definitions,
                    plots,
                    crops,
                    Array.AsReadOnly(commandRecords.ToArray()),
                    Array.AsReadOnly(qualityRecords.ToArray()),
                    Array.AsReadOnly(watermarks.ToArray()),
                    _nextEventSequence);
            }
        }

        /// <summary>Encodes the current crop snapshot into deterministic schema-v1 payload bytes.</summary>
        public Result<byte[]> ExportSnapshotBytes() => CropSnapshotCodec.Encode(ExportSnapshot());

        /// <summary>
        /// Validates a snapshot completely in staging and atomically replaces definitions, plots, crops, ledgers,
        /// watermarks and event sequence. Any validation failure leaves the currently active state unchanged.
        /// RNG streams are reconstructed lazily from persisted <see cref="CropState.RngState"/> on next use.
        /// </summary>
        public Result<Unit> RestoreSnapshot(CropSnapshot? snapshot)
        {
            lock (_sync)
            {
                Result<CropSnapshot> validation = CropSnapshotValidator.Validate(snapshot, _worldId);
                if (!validation.IsSuccess)
                {
                    return Result<Unit>.Failure(validation.Error);
                }

                CropSnapshot valid = validation.Value;
                Dictionary<CommandId, CropCommandIdempotencyRecord> byCommandId = new();
                Dictionary<IdempotencyKey, CropCommandIdempotencyRecord> byKey = new();
                foreach (CropCommandIdempotencyRecord record in valid.CommandIdempotencyRecords)
                {
                    byCommandId.Add(record.CommandId, record);
                    byKey.Add(record.IdempotencyKey, record);
                }

                Dictionary<IdempotencyKey, CropQualityIdempotencyRecord> qualityKeys = new();
                foreach (CropQualityIdempotencyRecord record in valid.QualityIdempotencyRecords)
                {
                    qualityKeys.Add(record.IdempotencyKey, record);
                }

                Dictionary<TimeDomainId, CropTimeDomainWatermark> watermarks = new();
                foreach (CropTimeDomainWatermark watermark in valid.TimeWatermarks)
                {
                    watermarks.Add(watermark.TimeDomain, watermark);
                }

                _definitions.ReplaceValidated(valid.Definitions);
                _plots.ReplaceValidatedSnapshot(valid.Plots);
                _crops.ReplaceValidated(valid.Crops);
                _byCommandId = byCommandId;
                _byKey = byKey;
                _qualityKeys = qualityKeys;
                _watermarks = watermarks;
                _nextEventSequence = valid.NextEventSequence;
                return Result<Unit>.Success(Unit.Value);
            }
        }

        /// <summary>Decodes and restores a crop snapshot payload atomically.</summary>
        public Result<Unit> RestoreSnapshot(ReadOnlyMemory<byte> payload)
        {
            Result<CropSnapshot> decoded = CropSnapshotCodec.Decode(payload);
            if (!decoded.IsSuccess)
            {
                return Result<Unit>.Failure(decoded.Error);
            }

            return RestoreSnapshot(decoded.Value);
        }

        private static Result<Unit> ValidateContext(in CommandContext context, WorldId worldId)
        {
            if (context is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.InvalidCommand,
                    "CommandContext is null."));
            }

            if (context.WorldId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyWorld,
                    "Command context world identifier is empty."));
            }

            if (context.WorldId != worldId)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    CropErrorReasons.CropWorldMismatch,
                    "Command context world does not match the crop processor world."));
            }

            if (context.Tick < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidTick,
                    $"Command context tick must be non-negative, got {context.Tick}."));
            }

            if (!AgricultureContractValidation.IsValidKeyText(context.IssuerId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyIssuer,
                    "Command context issuer identifier is empty or invalid."));
            }

            if (context.Causality.Value.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyCausality,
                    "Command context causality identifier is empty."));
            }

            if (!context.IsCommitAuthorized)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.PermissionDenied,
                    AgricultureErrorReasons.PermissionDenied,
                    "Command context is not authorized to commit."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateCommandIdentity(
            CommandId commandId,
            SchemaId schema,
            int schemaVersion,
            SchemaId expectedSchema,
            int expectedSchemaVersion,
            IdempotencyKey idempotencyKey,
            CausalityId causality)
        {
            if (commandId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyCommandId,
                    "Command identifier is empty."));
            }

            if (schema != expectedSchema || schemaVersion != expectedSchemaVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    AgricultureErrorReasons.CommandSchemaMismatch,
                    $"Command schema '{schema.Value}' version {schemaVersion} does not match " +
                    $"'{expectedSchema.Value}' version {expectedSchemaVersion}."));
            }

            if (!CropContractValidation.IsValidStableKey(idempotencyKey.Value))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyIdempotencyKey,
                    "Command idempotency key is empty or invalid."));
            }

            if (causality.Value.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyCausality,
                    "Command causality identifier is empty."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSowMetadata(
            in SowCropCommand command,
            in CommandContext context)
        {
            Result<Unit> identity = ValidateCommandIdentity(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                CropCommandSchemas.SowCrop,
                CropCommandSchemas.SowCropVersion,
                command.IdempotencyKey,
                command.Causality);
            if (!identity.IsSuccess)
            {
                return identity;
            }

            if (command.CropId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "SowCropCommand CropId is empty."));
            }

            Result<Unit> plotReference = AgricultureContractValidation.ValidatePlotReference(
                command.Plot,
                "SowCropCommand plot reference");
            if (!plotReference.IsSuccess)
            {
                return plotReference;
            }

            if (command.Plot.World != context.WorldId)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    CropErrorReasons.CropPlotWorldMismatch,
                    "SowCropCommand plot belongs to a different world than the command context."));
            }

            Result<Unit> definitionReference = CropDefinitionValidator.ValidateDefinitionReference(
                command.CropDefinition,
                "SowCropCommand definition reference");
            if (!definitionReference.IsSuccess)
            {
                return definitionReference;
            }

            if (!CropContractValidation.IsValidStableKey(command.CalendarKey))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "SowCropCommand calendar key is empty or invalid."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSeasonMetadata(
            in ProcessCropSeasonCommand command,
            in CommandContext context)
        {
            _ = context;
            Result<Unit> identity = ValidateCommandIdentity(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                AgricultureCommandSchemas.ProcessCropSeason,
                AgricultureCommandSchemas.ProcessCropSeasonVersion,
                command.IdempotencyKey,
                command.Causality);
            if (!identity.IsSuccess)
            {
                return identity;
            }

            if (!CropContractValidation.IsValidStableKey(command.CalendarKey) ||
                !CropContractValidation.IsValidStableKey(command.SeasonKey))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "ProcessCropSeasonCommand calendar or season key is empty or invalid."));
            }

            if (command.SeasonOrdinal <= 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonOrdinal,
                    $"ProcessCropSeasonCommand SeasonOrdinal must be positive, got {command.SeasonOrdinal}."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<CommandResult?> ResolveSowReplayLocked(in SowCropCommand command)
        {
            _byKey.TryGetValue(command.IdempotencyKey, out CropCommandIdempotencyRecord? keyEntry);
            _byCommandId.TryGetValue(command.Id, out CropCommandIdempotencyRecord? idEntry);
            if (keyEntry is null && idEntry is null)
            {
                return Result<CommandResult?>.Success(null);
            }

            if (keyEntry is not null && idEntry is not null && !ReferenceEquals(keyEntry, idEntry))
            {
                return Result<CommandResult?>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    CropErrorReasons.CropIdempotencyConflict,
                    "CommandId and idempotency key refer to different committed crop commands."));
            }

            CropCommandIdempotencyRecord existing = keyEntry ?? idEntry!;
            bool matches =
                existing.CommandId == command.Id &&
                existing.Schema == command.Schema &&
                existing.SchemaVersion == command.SchemaVersion &&
                existing.IdempotencyKey == command.IdempotencyKey &&
                existing.Causality == command.Causality &&
                existing.CropId == command.CropId &&
                existing.Plot == command.Plot &&
                existing.CropDefinition == command.CropDefinition &&
                string.Equals(existing.CalendarKey, command.CalendarKey, StringComparison.Ordinal) &&
                string.IsNullOrEmpty(existing.SeasonKey) &&
                existing.SeasonOrdinal == 0;
            if (!matches)
            {
                return Result<CommandResult?>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    CropErrorReasons.CropIdempotencyConflict,
                    "Idempotency key or command identity was already used for a different crop sow request."));
            }

            return Result<CommandResult?>.Success(CopyCommandResult(existing.Result));
        }

        private Result<CommandResult?> ResolveSeasonReplayLocked(in ProcessCropSeasonCommand command)
        {
            _byKey.TryGetValue(command.IdempotencyKey, out CropCommandIdempotencyRecord? keyEntry);
            _byCommandId.TryGetValue(command.Id, out CropCommandIdempotencyRecord? idEntry);
            if (keyEntry is null && idEntry is null)
            {
                return Result<CommandResult?>.Success(null);
            }

            if (keyEntry is not null && idEntry is not null && !ReferenceEquals(keyEntry, idEntry))
            {
                return Result<CommandResult?>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    CropErrorReasons.CropIdempotencyConflict,
                    "CommandId and idempotency key refer to different committed crop commands."));
            }

            CropCommandIdempotencyRecord existing = keyEntry ?? idEntry!;
            bool matches =
                existing.CommandId == command.Id &&
                existing.Schema == command.Schema &&
                existing.SchemaVersion == command.SchemaVersion &&
                existing.IdempotencyKey == command.IdempotencyKey &&
                existing.Causality == command.Causality &&
                existing.CropId.IsEmpty &&
                existing.Plot == default &&
                existing.CropDefinition == default &&
                string.Equals(existing.CalendarKey, command.CalendarKey, StringComparison.Ordinal) &&
                string.Equals(existing.SeasonKey, command.SeasonKey, StringComparison.Ordinal) &&
                existing.SeasonOrdinal == command.SeasonOrdinal;
            if (!matches)
            {
                return Result<CommandResult?>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    CropErrorReasons.CropIdempotencyConflict,
                    "Idempotency key or command identity was already used for a different crop season request."));
            }

            return Result<CommandResult?>.Success(CopyCommandResult(existing.Result));
        }

        private Result<PlotSnapshot> ValidatePlotForCrop(ObjectRef plot)
        {
            Result<PlotSnapshot> plotResult = _plots.Get(plot);
            if (!plotResult.IsSuccess)
            {
                if (plotResult.Error.Code == ErrorCode.NotFound)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        CropErrorReasons.CropPlotNotFound,
                        plotResult.Error.Message));
                }

                return plotResult;
            }

            PlotSnapshot snapshot = plotResult.Value;
            if (snapshot.Plot.World != _worldId || plot.World != _worldId)
            {
                return Result<PlotSnapshot>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    CropErrorReasons.CropPlotWorldMismatch,
                    "Crop plot belongs to a different world."));
            }

            if (snapshot.LandState == PlotLandState.Retired)
            {
                return Result<PlotSnapshot>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    CropErrorReasons.CropPlotRetired,
                    "Retired plot cannot host or advance crops."));
            }

            return Result<PlotSnapshot>.Success(snapshot);
        }

        private Result<Unit> ValidateCalculatorMatch(CropDefinition definition)
        {
            if (!string.Equals(_calculator.CalculatorId, definition.QualityCalculatorId, StringComparison.Ordinal) ||
                _calculator.CalculatorVersion != definition.QualityCalculatorVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    CropErrorReasons.CropQualityCalculatorMismatch,
                    $"Definition requires calculator '{definition.QualityCalculatorId}' v" +
                    $"{definition.QualityCalculatorVersion}, but processor has '{_calculator.CalculatorId}' v" +
                    $"{_calculator.CalculatorVersion}."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<Unit> ValidateQualityResult(CropDefinition definition, CropQualityResult? result)
        {
            if (result is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    CropErrorReasons.CropQualityResultContractViolation,
                    "Crop quality calculator returned a null result."));
            }

            if (!string.Equals(result.CalculatorId, definition.QualityCalculatorId, StringComparison.Ordinal) ||
                result.CalculatorVersion != definition.QualityCalculatorVersion ||
                !string.Equals(result.CalculatorId, _calculator.CalculatorId, StringComparison.Ordinal) ||
                result.CalculatorVersion != _calculator.CalculatorVersion)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    CropErrorReasons.CropQualityResultContractViolation,
                    "Crop quality result calculator identifier/version does not match the definition or processor calculator."));
            }

            if (!AgricultureContractValidation.IsValidMetadataText(result.ExplanationCode))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    CropErrorReasons.CropQualityResultContractViolation,
                    "Crop quality result explanation code is empty or invalid."));
            }

            if (result.Quality.Raw < 0 ||
                result.Quality.Raw > Fixed64.One.Raw ||
                result.Quality.Raw < definition.MinimumQuality.Raw ||
                result.Quality.Raw > definition.MaximumQuality.Raw)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    CropErrorReasons.CropQualityOutOfRange,
                    "Crop quality result lies outside [0, 1] or the definition bounds."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Fixed64 DeriveSeasonBaseQuality(CropDefinition definition, Fixed64 unit)
        {
            if (definition.SeasonalQualityJitter.Raw == 0)
            {
                return definition.BaseQuality;
            }

            Fixed64 two = new(2L << Fixed64.FractionalBits);
            Fixed64 scaled = FixedMath.Multiply(unit, two, FixedRoundingMode.ToEven);
            Fixed64 signedUnit = FixedMath.Subtract(scaled, Fixed64.One);
            Fixed64 jitter = FixedMath.Multiply(signedUnit, definition.SeasonalQualityJitter, FixedRoundingMode.ToEven);
            Fixed64 adjusted = FixedMath.Add(definition.BaseQuality, jitter);
            return FixedMath.Clamp(adjusted, Fixed64.Zero, Fixed64.One);
        }

        private static CropSeasonProcessingRecord? FindSeasonRecord(
            CropState crop,
            string calendarKey,
            long seasonOrdinal)
        {
            foreach (CropSeasonProcessingRecord record in crop.SeasonRecords)
            {
                if (string.Equals(record.CalendarKey, calendarKey, StringComparison.Ordinal) &&
                    record.SeasonOrdinal == seasonOrdinal)
                {
                    return record;
                }
            }

            return null;
        }

        private static bool MatchesQualityKeyRecord(
            CropQualityIdempotencyRecord existing,
            StableId cropId,
            long expectedCropVersion,
            CropQualityResult result,
            string calendarKey,
            string processedSeasonKey,
            long seasonOrdinal)
        {
            return existing.CropId == cropId &&
                existing.ExpectedVersion == expectedCropVersion &&
                string.Equals(existing.CalendarKey, calendarKey, StringComparison.Ordinal) &&
                string.Equals(existing.ProcessedSeasonKey, processedSeasonKey, StringComparison.Ordinal) &&
                existing.SeasonOrdinal == seasonOrdinal &&
                existing.Result == result;
        }

        private static Result<EventId> DeriveCommandEventId(CommandId commandId, ulong ordinal)
        {
            Result<StableId> derived = StableIdDerivation.Derive(
                commandId.Value,
                SeasonEventIdDerivationNamespace,
                ordinal);
            if (!derived.IsSuccess)
            {
                return Result<EventId>.Failure(derived.Error);
            }

            return Result<EventId>.Success(new EventId(derived.Value));
        }

        private static Result<EventId> DeriveGrowthEventId(StableId cropId, uint sequence)
        {
            Result<StableId> derived = StableIdDerivation.Derive(
                cropId,
                GrowthEventIdDerivationNamespace,
                sequence);
            if (!derived.IsSuccess)
            {
                return Result<EventId>.Failure(derived.Error);
            }

            return Result<EventId>.Success(new EventId(derived.Value));
        }

        private void StoreCommandLedgerLocked(CropCommandIdempotencyRecord record)
        {
            _byCommandId[record.CommandId] = record;
            _byKey[record.IdempotencyKey] = record;
        }

        private void RollbackRngLocked(List<(RngStreamKey Key, RngStateDto State)> touched)
        {
            for (int index = touched.Count - 1; index >= 0; index--)
            {
                (RngStreamKey key, RngStateDto state) = touched[index];
                Result<IRandomStream> restored = _random.Restore(key, state);
                if (!restored.IsSuccess)
                {
                    throw new InvalidOperationException(
                        "CoreInvariantViolation: failed to roll back crop RNG stream.",
                        null);
                }
            }
        }

        private static CommandResult CopyCommandResult(CommandResult result)
        {
            EventEnvelope[] events = new EventEnvelope[result.Events.Count];
            for (int index = 0; index < events.Length; index++)
            {
                EventEnvelope envelope = result.Events[index];
                events[index] = envelope with
                {
                    Payload = new ReadOnlyMemory<byte>(envelope.Payload.ToArray()),
                };
            }

            return new CommandResult(
                result.CommandId,
                result.Accepted,
                result.ErrorCode,
                result.Reason,
                result.NewVersion,
                events.Length == 0 ? Array.Empty<EventEnvelope>() : Array.AsReadOnly(events));
        }

        private static CropCommandIdempotencyRecord CopyCommandRecord(CropCommandIdempotencyRecord record)
        {
            return record with { Result = CopyCommandResult(record.Result) };
        }

        private static CommandResult Rejected(CommandId commandId, GsrError error)
        {
            ErrorCode code = error.Code == ErrorCode.None ? ErrorCode.InternalError : error.Code;
            string reason = string.IsNullOrWhiteSpace(error.Message) ? "Command was rejected." : error.Message;
            if (!string.IsNullOrWhiteSpace(error.Detail))
            {
                reason = reason + " " + error.Detail;
            }

            return new CommandResult(
                commandId,
                false,
                code,
                reason,
                null,
                Array.Empty<EventEnvelope>());
        }

        private static Result<Unit> UnitFailure(ErrorCode code, string message, string detail)
            => Result<Unit>.Failure(new GsrError(code, message, detail));

        private sealed record PendingGrowthUpdate(
            CropState Original,
            CropState Next,
            bool StageChanged);

        private sealed record PendingSeasonUpdate(
            CropState Original,
            CropState Next,
            bool StageChanged,
            string PreviousStageId);
    }

    /// <summary>
    /// Complete API-DOMAIN-005 Agriculture command service composition. Soil operations delegate to the AGRI-001
    /// <see cref="SoilFertilityCommandHandler"/>; crop query and season/quality operations delegate to
    /// <see cref="CropGrowthProcessor"/>.
    /// </summary>
    public sealed class AgricultureCommandService : IAgricultureCommandService
    {
        private readonly SoilFertilityCommandHandler _soilHandler;
        private readonly CropGrowthProcessor _cropProcessor;

        public AgricultureCommandService(
            SoilFertilityCommandHandler soilHandler,
            CropGrowthProcessor cropProcessor)
        {
            ArgumentNullException.ThrowIfNull(soilHandler);
            ArgumentNullException.ThrowIfNull(cropProcessor);
            _soilHandler = soilHandler;
            _cropProcessor = cropProcessor;
        }

        /// <summary>Underlying crop growth processor.</summary>
        public CropGrowthProcessor CropProcessor => _cropProcessor;

        /// <inheritdoc />
        public CommandResult AddSoilAmendment(
            in AddSoilAmendmentCommand command,
            in CommandContext context)
            => _soilHandler.AddSoilAmendment(in command, in context);

        /// <inheritdoc />
        public Result<CropInstance> GetCrop(StableId cropId) => _cropProcessor.GetCrop(cropId);

        /// <inheritdoc />
        public Result<Fixed64> ReadSoilFertility(ObjectRef plot) => _soilHandler.ReadSoilFertility(plot);

        /// <inheritdoc />
        public Result<long> ReadPlotVersion(ObjectRef plot) => _soilHandler.ReadPlotVersion(plot);

        /// <inheritdoc />
        public CommandResult ProcessCropSeason(
            in ProcessCropSeasonCommand command,
            in CommandContext context)
            => _cropProcessor.ProcessCropSeason(in command, in context);

        /// <inheritdoc />
        public Result<Unit> CommitCropQuality(
            StableId cropId,
            long expectedCropVersion,
            CropQualityResult result,
            string calendarKey,
            string processedSeasonKey,
            long seasonOrdinal,
            IdempotencyKey key)
            => _cropProcessor.CommitCropQuality(
                cropId,
                expectedCropVersion,
                result,
                calendarKey,
                processedSeasonKey,
                seasonOrdinal,
                key);

        /// <summary>Sows one crop through the underlying processor.</summary>
        public CommandResult SowCrop(in SowCropCommand command, in CommandContext context)
            => _cropProcessor.SowCrop(in command, in context);
    }
}
