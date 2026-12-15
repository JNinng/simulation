using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Spatial.Contracts;

namespace Gsr.Domains.Agriculture.Contracts
{
    /// <summary>Stable schema, participant and chunk identities for the Agriculture snapshot chunk.</summary>
    public static class AgricultureSnapshotSchema
    {
        public const string ParticipantIdValue = "gsr.agriculture";
        public const int CaptureOrderValue = 300;
        public const string ChunkIdValue = "gsr.agriculture.soil";
        public const string OwnerModuleIdValue = "gsr.agriculture";
        public const string SchemaIdValue = "gsr.agriculture.snapshot";
        public const int SchemaVersion = 1;
        public const string PlotStoreIdValue = "gsr.agriculture.plots";

        public static SchemaId Schema { get; } = new(SchemaIdValue);

        public static SnapshotChunkId ChunkId { get; } = new(ChunkIdValue);

        /// <summary>Computes the canonical <c>sha256:&lt;lowercase hex&gt;</c> chunk checksum.</summary>
        public static string ComputeChecksum(ReadOnlySpan<byte> payload)
            => "sha256:" + Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        /// <summary>Verifies a canonical prefixed checksum or bare lowercase hex checksum.</summary>
        public static bool MatchesChecksum(ReadOnlySpan<byte> payload, string? checksum)
        {
            if (string.IsNullOrWhiteSpace(checksum))
            {
                return false;
            }

            string hex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            return string.Equals(checksum, "sha256:" + hex, StringComparison.Ordinal) ||
                string.Equals(checksum, hex, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Persisted idempotency record for one committed soil amendment command (single or atomic batch). The request
    /// fingerprint and complete original result event intents are explicit data; no runtime handles or delegates
    /// are stored.
    /// </summary>
    public sealed record SoilAmendmentIdempotencySnapshot(
        CommandId CommandId,
        SchemaId Schema,
        int SchemaVersion,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality,
        IReadOnlyList<SoilAmendmentBatchItem> Amendments,
        long? NewVersion,
        IReadOnlyList<EventEnvelope> Events);

    /// <summary>
    /// Strongly typed persisted snapshot of Agriculture soil state: world identity, soil field definition and
    /// thresholds, field-store definitions/chunks/cell values/versions/dirty tracking, plot states, idempotency
    /// records and the next deterministic event sequence.
    /// </summary>
    public sealed record AgricultureSnapshot(
        WorldId World,
        SchemaId Schema,
        int SchemaVersion,
        SoilFertilityFieldDefinition SoilDefinition,
        FieldStoreSnapshot FieldStore,
        IReadOnlyList<PlotSnapshot> Plots,
        IReadOnlyList<SoilAmendmentIdempotencySnapshot> IdempotencyRecords,
        uint NextEventSequence);

    /// <summary>
    /// Deterministic hand-written little-endian binary codec for <see cref="AgricultureSnapshot"/> schema v1.
    /// All collections are written in canonical order; decoding rejects truncation, trailing bytes, oversized
    /// strings, malformed UTF-8, invalid identities and invalid snapshot invariants with explicit Results.
    /// </summary>
    public static class AgricultureSnapshotCodec
    {
        private const uint Magic = 0x47534131U;

        /// <summary>Encodes and validates an Agriculture snapshot into deterministic payload bytes.</summary>
        public static Result<byte[]> Encode(AgricultureSnapshot? snapshot)
        {
            Result<Unit> validation = AgricultureSnapshotValidator.Validate(snapshot, null);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            try
            {
                AgricultureSnapshot valid = snapshot!;
                AgricultureBinaryWriter writer = new();
                writer.WriteUInt32(Magic);
                writer.WriteString(valid.Schema.Value);
                writer.WriteInt32(valid.SchemaVersion);
                writer.WriteUInt64(valid.World.High);
                writer.WriteUInt64(valid.World.Low);
                WriteSoilDefinition(writer, valid.SoilDefinition);
                WriteFieldStoreSnapshot(writer, valid.FieldStore);
                writer.WriteInt32(valid.Plots.Count);
                foreach (PlotSnapshot plot in valid.Plots)
                {
                    WritePlotSnapshot(writer, plot);
                }

                writer.WriteInt32(valid.IdempotencyRecords.Count);
                foreach (SoilAmendmentIdempotencySnapshot record in valid.IdempotencyRecords)
                {
                    WriteIdempotencySnapshot(writer, record);
                }

                writer.WriteUInt32(valid.NextEventSequence);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    exception.Message));
            }
        }

        /// <summary>Decodes and validates Agriculture snapshot payload bytes.</summary>
        public static Result<AgricultureSnapshot> Decode(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                uint magic = reader.ReadUInt32();
                if (magic != Magic)
                {
                    throw new AgricultureBinaryFormatException("Snapshot payload magic does not match.");
                }

                string schemaValue = reader.ReadString();
                int schemaVersion = reader.ReadInt32();
                WorldId world = new(reader.ReadUInt64(), reader.ReadUInt64());
                SoilFertilityFieldDefinition soilDefinition = ReadSoilDefinition(reader);
                FieldStoreSnapshot fieldStore = ReadFieldStoreSnapshot(reader);

                int plotCount = ReadCount(reader, "plots");
                PlotSnapshot[] plots = new PlotSnapshot[plotCount];
                for (int index = 0; index < plotCount; index++)
                {
                    plots[index] = ReadPlotSnapshot(reader);
                }

                int recordCount = ReadCount(reader, "idempotency records");
                SoilAmendmentIdempotencySnapshot[] records = new SoilAmendmentIdempotencySnapshot[recordCount];
                for (int index = 0; index < recordCount; index++)
                {
                    records[index] = ReadIdempotencySnapshot(reader);
                }

                uint nextEventSequence = reader.ReadUInt32();
                reader.EnsureEnd();
                AgricultureSnapshot snapshot = new(
                    world,
                    new SchemaId(schemaValue),
                    schemaVersion,
                    soilDefinition,
                    fieldStore,
                    Array.AsReadOnly(plots),
                    Array.AsReadOnly(records),
                    nextEventSequence);
                Result<Unit> validation = AgricultureSnapshotValidator.Validate(snapshot, null);
                if (!validation.IsSuccess)
                {
                    return Result<AgricultureSnapshot>.Failure(validation.Error);
                }

                return Result<AgricultureSnapshot>.Success(snapshot);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<AgricultureSnapshot>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    AgricultureErrorReasons.InvalidSnapshot,
                    exception.Message));
            }
            catch (SnapshotDecodeException exception)
            {
                return Result<AgricultureSnapshot>.Failure(exception.Error);
            }
        }

        private static void WriteSoilDefinition(
            AgricultureBinaryWriter writer,
            SoilFertilityFieldDefinition definition)
        {
            WriteFieldDefinition(writer, definition.Field);
            writer.WriteInt32(definition.Thresholds.Count);
            foreach (SoilFertilityThreshold threshold in definition.Thresholds)
            {
                writer.WriteString(threshold.ThresholdId);
                writer.WriteInt64(threshold.Value.Raw);
            }
        }

        private static SoilFertilityFieldDefinition ReadSoilDefinition(AgricultureBinaryReader reader)
        {
            FieldDefinition field = ReadFieldDefinition(reader);
            int count = ReadCount(reader, "thresholds");
            SoilFertilityThreshold[] thresholds = new SoilFertilityThreshold[count];
            for (int index = 0; index < count; index++)
            {
                string thresholdId = reader.ReadString();
                long raw = reader.ReadInt64();
                thresholds[index] = new SoilFertilityThreshold(thresholdId, new Fixed64(raw));
            }

            Result<SoilFertilityFieldDefinition> created = SoilFertilityFieldDefinition.Create(
                field,
                Array.AsReadOnly(thresholds));
            if (!created.IsSuccess)
            {
                throw new SnapshotDecodeException(created.Error);
            }

            return created.Value;
        }

        private static void WriteFieldDefinition(AgricultureBinaryWriter writer, FieldDefinition definition)
        {
            writer.WriteString(definition.Id.Value);
            writer.WriteString(definition.UnitId);
            writer.WriteByte((byte)definition.NumericKind);
            writer.WriteInt32(definition.CellSizeQuantized);
            writer.WriteInt32(definition.ChunkEdgeLength);
            writer.WriteBool(definition.IsSparse);
            writer.WriteInt64(definition.Minimum.Raw);
            writer.WriteInt64(definition.Maximum.Raw);
        }

        private static FieldDefinition ReadFieldDefinition(AgricultureBinaryReader reader)
        {
            string id = reader.ReadString();
            string unitId = reader.ReadString();
            byte numericKind = reader.ReadByte();
            int cellSize = reader.ReadInt32();
            int edgeLength = reader.ReadInt32();
            bool sparse = reader.ReadBool();
            long minimumRaw = reader.ReadInt64();
            long maximumRaw = reader.ReadInt64();
            return new FieldDefinition(
                new FieldId(id),
                unitId,
                (FieldNumericKind)numericKind,
                cellSize,
                edgeLength,
                sparse,
                new Fixed64(minimumRaw),
                new Fixed64(maximumRaw));
        }

        private static void WriteFieldStoreSnapshot(
            AgricultureBinaryWriter writer,
            FieldStoreSnapshot snapshot)
        {
            writer.WriteString(snapshot.Schema.Value);
            writer.WriteInt32(snapshot.SchemaVersion);
            writer.WriteInt32(snapshot.Fields.Count);
            foreach (FieldDefinition field in snapshot.Fields)
            {
                WriteFieldDefinition(writer, field);
            }

            writer.WriteInt32(snapshot.Chunks.Count);
            foreach (FieldChunkSnapshot chunk in snapshot.Chunks)
            {
                writer.WriteString(chunk.Chunk.Field.Value);
                writer.WriteInt32(chunk.Chunk.ChunkX);
                writer.WriteInt32(chunk.Chunk.ChunkY);
                writer.WriteInt32(chunk.Chunk.ChunkZ);
                writer.WriteInt64(chunk.Version);
                writer.WriteBool(chunk.IsSparse);
                writer.WriteInt32(chunk.Cells.Count);
                foreach (FieldCellSnapshot cell in chunk.Cells)
                {
                    writer.WriteInt32(cell.LocalX);
                    writer.WriteInt32(cell.LocalY);
                    writer.WriteInt32(cell.LocalZ);
                    writer.WriteInt64(cell.Value.Raw);
                }
            }

            writer.WriteInt32(snapshot.DirtyChunks.Count);
            foreach (FieldChunkKey dirty in snapshot.DirtyChunks)
            {
                writer.WriteString(dirty.Field.Value);
                writer.WriteInt32(dirty.ChunkX);
                writer.WriteInt32(dirty.ChunkY);
                writer.WriteInt32(dirty.ChunkZ);
            }
        }

        private static FieldStoreSnapshot ReadFieldStoreSnapshot(AgricultureBinaryReader reader)
        {
            string schema = reader.ReadString();
            int schemaVersion = reader.ReadInt32();
            int fieldCount = ReadCount(reader, "field definitions");
            FieldDefinition[] fields = new FieldDefinition[fieldCount];
            for (int index = 0; index < fieldCount; index++)
            {
                fields[index] = ReadFieldDefinition(reader);
            }

            int chunkCount = ReadCount(reader, "field chunks");
            FieldChunkSnapshot[] chunks = new FieldChunkSnapshot[chunkCount];
            for (int index = 0; index < chunkCount; index++)
            {
                FieldChunkKey key = new(
                    new FieldId(reader.ReadString()),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32());
                long version = reader.ReadInt64();
                bool sparse = reader.ReadBool();
                int cellCount = ReadCount(reader, "field cells");
                FieldCellSnapshot[] cells = new FieldCellSnapshot[cellCount];
                for (int cellIndex = 0; cellIndex < cellCount; cellIndex++)
                {
                    int x = reader.ReadInt32();
                    int y = reader.ReadInt32();
                    int z = reader.ReadInt32();
                    long raw = reader.ReadInt64();
                    cells[cellIndex] = new FieldCellSnapshot(x, y, z, new Fixed64(raw));
                }

                chunks[index] = new FieldChunkSnapshot(key, version, sparse, Array.AsReadOnly(cells));
            }

            int dirtyCount = ReadCount(reader, "dirty chunks");
            FieldChunkKey[] dirty = new FieldChunkKey[dirtyCount];
            for (int index = 0; index < dirtyCount; index++)
            {
                dirty[index] = new FieldChunkKey(
                    new FieldId(reader.ReadString()),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    reader.ReadInt32());
            }

            return new FieldStoreSnapshot(
                new SchemaId(schema),
                schemaVersion,
                Array.AsReadOnly(fields),
                Array.AsReadOnly(chunks),
                Array.AsReadOnly(dirty));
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
                new FieldId(reader.ReadString()),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32());
            string soilUnitId = reader.ReadString();
            SpatialAnchor? anchor = null;
            if (reader.ReadBool())
            {
                SpatialFrameId frame = new(reader.ReadString());
                SpatialCoordinate coordinate = new(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
                anchor = new SpatialAnchor(frame, coordinate);
            }

            long version = reader.ReadInt64();
            return new PlotSnapshot(plot, owner, landState, soilCell, soilUnitId, anchor, version);
        }

        private static void WriteIdempotencySnapshot(
            AgricultureBinaryWriter writer,
            SoilAmendmentIdempotencySnapshot record)
        {
            AgricultureBinaryFields.WriteStableId(writer, record.CommandId.Value);
            writer.WriteString(record.Schema.Value);
            writer.WriteInt32(record.SchemaVersion);
            writer.WriteString(record.IdempotencyKey.Value);
            AgricultureBinaryFields.WriteStableId(writer, record.Causality.Value);
            writer.WriteInt32(record.Amendments.Count);
            foreach (SoilAmendmentBatchItem item in record.Amendments)
            {
                AgricultureBinaryFields.WriteObjectRef(writer, item.Plot);
                writer.WriteInt64(item.Amount.Raw);
                AgricultureBinaryFields.WriteNullableObjectRef(writer, item.Source);
                writer.WriteInt64(item.ExpectedVersion);
            }

            writer.WriteBool(record.NewVersion.HasValue);
            if (record.NewVersion.HasValue)
            {
                writer.WriteInt64(record.NewVersion.Value);
            }

            writer.WriteInt32(record.Events.Count);
            foreach (EventEnvelope envelope in record.Events)
            {
                AgricultureBinaryFields.WriteEventEnvelope(writer, envelope);
            }
        }

        private static SoilAmendmentIdempotencySnapshot ReadIdempotencySnapshot(AgricultureBinaryReader reader)
        {
            CommandId commandId = new(AgricultureBinaryFields.ReadStableId(reader));
            SchemaId schema = new(reader.ReadString());
            int schemaVersion = reader.ReadInt32();
            IdempotencyKey key = new(reader.ReadString());
            CausalityId causality = new(AgricultureBinaryFields.ReadStableId(reader));
            int amendmentCount = ReadCount(reader, "amendment items");
            SoilAmendmentBatchItem[] amendments = new SoilAmendmentBatchItem[amendmentCount];
            for (int index = 0; index < amendmentCount; index++)
            {
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                Fixed64 amount = new(reader.ReadInt64());
                ObjectRef? source = AgricultureBinaryFields.ReadNullableObjectRef(reader);
                long expectedVersion = reader.ReadInt64();
                amendments[index] = new SoilAmendmentBatchItem(plot, amount, source, expectedVersion);
            }

            long? newVersion = null;
            if (reader.ReadBool())
            {
                newVersion = reader.ReadInt64();
            }

            int eventCount = ReadCount(reader, "events");
            EventEnvelope[] events = new EventEnvelope[eventCount];
            for (int index = 0; index < eventCount; index++)
            {
                events[index] = AgricultureBinaryFields.ReadEventEnvelope(reader);
            }

            return new SoilAmendmentIdempotencySnapshot(
                commandId,
                schema,
                schemaVersion,
                key,
                causality,
                Array.AsReadOnly(amendments),
                newVersion,
                Array.AsReadOnly(events));
        }

        private static int ReadCount(AgricultureBinaryReader reader, string description)
        {
            int count = reader.ReadInt32();
            if (count < 0)
            {
                throw new AgricultureBinaryFormatException($"Negative {description} count {count}.");
            }

            if (count > reader.Remaining)
            {
                throw new AgricultureBinaryFormatException(
                    $"{description} count {count} exceeds remaining payload bytes {reader.Remaining}.");
            }

            return count;
        }
    }

    internal static class AgricultureSnapshotValidator
    {
        internal static Result<Unit> Validate(AgricultureSnapshot? snapshot, WorldId? expectedWorldId)
        {
            if (snapshot is null)
            {
                return Failure(ErrorCode.InvalidArgument, AgricultureErrorReasons.InvalidSnapshot, "Snapshot is null.");
            }

            if (snapshot.Schema != AgricultureSnapshotSchema.Schema ||
                snapshot.SchemaVersion != AgricultureSnapshotSchema.SchemaVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    AgricultureErrorReasons.SnapshotSchemaMismatch,
                    $"Snapshot schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is not supported.");
            }

            if (snapshot.World.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Snapshot world identifier is empty.");
            }

            if (expectedWorldId.HasValue && snapshot.World != expectedWorldId.Value)
            {
                return Failure(
                    ErrorCode.WrongWorld,
                    AgricultureErrorReasons.SnapshotWorldMismatch,
                    "Snapshot world does not match the restore context world.");
            }

            if (snapshot.SoilDefinition is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Snapshot soil definition is null.");
            }

            Result<Unit> definitionValidation = snapshot.SoilDefinition.Validate();
            if (!definitionValidation.IsSuccess)
            {
                return definitionValidation;
            }

            if (snapshot.FieldStore is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Snapshot field store is null.");
            }

            if (snapshot.FieldStore.Schema != FieldStoreSnapshotContract.Schema ||
                snapshot.FieldStore.SchemaVersion != FieldStoreSnapshotContract.SchemaVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    AgricultureErrorReasons.SnapshotSchemaMismatch,
                    "Snapshot field store schema/version is not supported.");
            }

            Result<FieldStore> stagedFieldStore = FieldStore.Restore(snapshot.FieldStore);
            if (!stagedFieldStore.IsSuccess)
            {
                return Failure(
                    stagedFieldStore.Error.Code == ErrorCode.None
                        ? ErrorCode.CorruptData
                        : stagedFieldStore.Error.Code,
                    AgricultureErrorReasons.InvalidSnapshot,
                    stagedFieldStore.Error.Message);
            }

            bool fieldFound = false;
            foreach (FieldDefinition field in snapshot.FieldStore.Fields)
            {
                if (field.Id == snapshot.SoilDefinition.Field.Id)
                {
                    fieldFound = true;
                    if (field != snapshot.SoilDefinition.Field)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.FieldDefinitionMismatch,
                            "Snapshot field store definition does not match the soil fertility definition.");
                    }

                    break;
                }
            }

            if (!fieldFound)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.FieldDefinitionMismatch,
                    "Snapshot field store does not contain the configured soil fertility field.");
            }

            Result<Unit> fieldOrderValidation = ValidateFieldStoreOrder(snapshot.FieldStore);
            if (!fieldOrderValidation.IsSuccess)
            {
                return fieldOrderValidation;
            }

            Result<List<PlotSnapshot>> plotValidation = PlotRegistry.ValidateSnapshotList(snapshot.Plots);
            if (!plotValidation.IsSuccess)
            {
                return Result<Unit>.Failure(plotValidation.Error);
            }

            Dictionary<ObjectRef, PlotSnapshot> plotsByRef = new();
            PlotSnapshot? previousPlot = null;
            foreach (PlotSnapshot plot in plotValidation.Value)
            {
                if (plot.Plot.World != snapshot.World)
                {
                    return Failure(
                        ErrorCode.WrongWorld,
                        AgricultureErrorReasons.SnapshotWorldMismatch,
                        "Snapshot plot belongs to a different world.");
                }

                if (plot.SoilCell.Field != snapshot.SoilDefinition.Field.Id)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.FieldMismatch,
                        $"Plot '{plot.Plot.Id.High:x16}:{plot.Plot.Id.Low:x16}' references a different soil field.");
                }

                if (!string.Equals(plot.SoilUnitId, snapshot.SoilDefinition.Field.UnitId, StringComparison.Ordinal))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.UnitMismatch,
                        $"Plot '{plot.Plot.Id.High:x16}:{plot.Plot.Id.Low:x16}' soil unit does not match the field unit.");
                }

                Result<PlotCellAddress> resolved = plot.SoilCell.Resolve(snapshot.SoilDefinition.Field);
                if (!resolved.IsSuccess)
                {
                    return Result<Unit>.Failure(resolved.Error);
                }

                if (previousPlot is not null &&
                    AgricultureContractValidation.ComparePlotSnapshots(previousPlot, plot) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotPlotOrderInvalid,
                        "Snapshot plots are not in canonical StableId order.");
                }

                previousPlot = plot;
                plotsByRef.Add(plot.Plot, plot);
            }

            if (snapshot.IdempotencyRecords is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Snapshot idempotency record list is null.");
            }

            SoilAmendmentIdempotencySnapshot? previousRecord = null;
            foreach (SoilAmendmentIdempotencySnapshot? record in snapshot.IdempotencyRecords)
            {
                if (record is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Snapshot idempotency record is null.");
                }

                if (previousRecord is not null && CompareIdempotency(previousRecord, record) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotIdempotencyOrderInvalid,
                        "Snapshot idempotency records are not in canonical order.");
                }

                previousRecord = record;
            }

            return ValidateLedgerRecords(
                snapshot.IdempotencyRecords,
                plotsByRef,
                snapshot.SoilDefinition,
                snapshot.NextEventSequence);
        }

        internal static Result<Unit> ValidateLedgerRecords(
            IReadOnlyList<SoilAmendmentIdempotencySnapshot>? records,
            IReadOnlyDictionary<ObjectRef, PlotSnapshot>? plotsByRef,
            SoilFertilityFieldDefinition? soilDefinition,
            uint nextEventSequence)
        {
            if (records is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Idempotency records are null.");
            }

            if (plotsByRef is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Plot lookup is null.");
            }

            if (soilDefinition is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Soil definition is null.");
            }

            HashSet<CommandId> commandIds = new();
            HashSet<IdempotencyKey> idempotencyKeys = new();
            HashSet<EventId> eventIds = new();
            HashSet<uint> sequences = new();
            ulong totalEvents = 0;

            foreach (SoilAmendmentIdempotencySnapshot? record in records)
            {
                if (record is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Idempotency record is null.");
                }

                Result<Unit> recordValidation = ValidateIdempotencyRecord(
                    record,
                    plotsByRef,
                    soilDefinition,
                    nextEventSequence,
                    commandIds,
                    idempotencyKeys,
                    eventIds,
                    sequences,
                    ref totalEvents);
                if (!recordValidation.IsSuccess)
                {
                    return recordValidation;
                }
            }

            if (totalEvents != nextEventSequence)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.SnapshotEventSequenceInvalid,
                    $"Snapshot event count {totalEvents} does not match next event sequence {nextEventSequence}.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateIdempotencyRecord(
            SoilAmendmentIdempotencySnapshot record,
            IReadOnlyDictionary<ObjectRef, PlotSnapshot> plotsByRef,
            SoilFertilityFieldDefinition soilDefinition,
            uint nextEventSequence,
            HashSet<CommandId> seenCommandIds,
            HashSet<IdempotencyKey> seenIdempotencyKeys,
            HashSet<EventId> seenEventIds,
            HashSet<uint> seenSequences,
            ref ulong totalEvents)
        {
            if (record.CommandId.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Idempotency record command identifier is empty.");
            }

            if (!seenCommandIds.Add(record.CommandId))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    AgricultureErrorReasons.SnapshotDuplicateIdentity,
                    "Snapshot contains duplicate idempotency command identifiers.");
            }

            if (!AgricultureContractValidation.IsValidKeyText(record.IdempotencyKey.Value))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyIdempotencyKey,
                    "Idempotency record key is empty or invalid.");
            }

            if (!seenIdempotencyKeys.Add(record.IdempotencyKey))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    AgricultureErrorReasons.SnapshotDuplicateIdentity,
                    "Snapshot contains duplicate idempotency keys.");
            }

            if (record.Causality.Value.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyCausality,
                    "Idempotency record causality is empty.");
            }

            bool isSingle = record.Schema == AgricultureCommandSchemas.AddSoilAmendment &&
                record.SchemaVersion == AgricultureCommandSchemas.AddSoilAmendmentVersion;
            bool isBatch = record.Schema == AgricultureCommandSchemas.AddSoilAmendments &&
                record.SchemaVersion == AgricultureCommandSchemas.AddSoilAmendmentsVersion;
            if (!isSingle && !isBatch)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    AgricultureErrorReasons.CommandSchemaMismatch,
                    $"Idempotency record schema '{record.Schema.Value}' version {record.SchemaVersion} is not supported.");
            }

            if (record.Amendments is null || record.Events is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Idempotency record contains a null list.");
            }

            if (isSingle && record.Amendments.Count != 1)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Single-command idempotency record must contain exactly one amendment item.");
            }

            if (isBatch && record.Amendments.Count == 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Batch idempotency record must contain at least one amendment item.");
            }

            if (isSingle && !record.NewVersion.HasValue)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Single-command idempotency record must have a NewVersion.");
            }

            if (isBatch && record.NewVersion.HasValue)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Batch idempotency record must not have a single NewVersion.");
            }

            Dictionary<ObjectRef, long> expectedNewVersions = new();
            ObjectRef? previousPlot = null;
            foreach (SoilAmendmentBatchItem? item in record.Amendments)
            {
                if (item is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidAmendmentItem,
                        "Idempotency record contains a null amendment item.");
                }

                Result<Unit> plotRef = AgricultureContractValidation.ValidatePlotReference(
                    item.Plot,
                    "Idempotency amendment plot reference");
                if (!plotRef.IsSuccess)
                {
                    return Result<Unit>.Failure(plotRef.Error);
                }

                if (item.Source is { } source)
                {
                    Result<Unit> sourceRef = AgricultureContractValidation.ValidateObjectReference(
                        source,
                        "Idempotency amendment source reference");
                    if (!sourceRef.IsSuccess)
                    {
                        return Result<Unit>.Failure(sourceRef.Error);
                    }

                    if (source.World != item.Plot.World)
                    {
                        return Failure(
                            ErrorCode.WrongWorld,
                            AgricultureErrorReasons.SourceWorldMismatch,
                            "Idempotency amendment source belongs to a different world.");
                    }
                }

                if (item.Amount.Raw == 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.ZeroAmendmentAmount,
                        "Idempotency amendment amount must be non-zero.");
                }

                if (item.ExpectedVersion < 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidExpectedVersion,
                        "Idempotency amendment expected version is negative.");
                }

                if (!plotsByRef.TryGetValue(item.Plot, out PlotSnapshot? plot))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Idempotency amendment references a plot missing from the snapshot.");
                }

                if (previousPlot.HasValue &&
                    AgricultureContractValidation.CompareObjectRefs(previousPlot.Value, item.Plot) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.DuplicatePlot,
                        "Idempotency amendment items are not strictly ordered by plot identity.");
                }

                previousPlot = item.Plot;
                if (item.ExpectedVersion >= plot.Version)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Idempotency amendment expected version is not older than the plot version.");
                }

                expectedNewVersions.Add(item.Plot, item.ExpectedVersion + 1);
            }

            if (isSingle && record.Amendments.Count == 1)
            {
                long expectedNewVersion = expectedNewVersions[record.Amendments[0].Plot];
                if (record.NewVersion != expectedNewVersion)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Single-command idempotency NewVersion does not equal ExpectedVersion + 1.");
                }
            }

            if (record.Events.Count == 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.SnapshotEventInvalid,
                    "Idempotency record has no events.");
            }

            uint? firstSequence = null;
            HashSet<string> configuredThresholds = new(StringComparer.Ordinal);
            foreach (SoilFertilityThreshold threshold in soilDefinition.Thresholds)
            {
                configuredThresholds.Add(threshold.ThresholdId);
            }

            Dictionary<ObjectRef, ChangedEventState> changedByPlot = new();
            Dictionary<ObjectRef, HashSet<string>> crossedThresholdsByPlot = new();
            for (int index = 0; index < record.Events.Count; index++)
            {
                EventEnvelope? envelope = record.Events[index];
                if (envelope is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventInvalid,
                        "Idempotency record contains a null event envelope.");
                }

                if (envelope.Id.Value.IsEmpty)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventInvalid,
                        "Stored event identifier is empty.");
                }

                if (!seenEventIds.Add(envelope.Id))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        AgricultureErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate event identifiers.");
                }

                if (!seenSequences.Add(envelope.Sequence))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        AgricultureErrorReasons.SnapshotEventSequenceInvalid,
                        "Snapshot contains duplicate event sequence values.");
                }

                if (envelope.Sequence >= nextEventSequence)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventSequenceInvalid,
                        "Stored event sequence is not below the next event sequence.");
                }

                if (firstSequence is null)
                {
                    firstSequence = envelope.Sequence;
                }
                else if (envelope.Sequence != firstSequence.Value + (uint)index)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventSequenceInvalid,
                        "Stored events of one command do not have contiguous sequences.");
                }

                totalEvents++;
                if (envelope.World != record.Amendments[0].Plot.World)
                {
                    return Failure(
                        ErrorCode.WrongWorld,
                        AgricultureErrorReasons.SnapshotWorldMismatch,
                        "Stored event world does not match its plot world.");
                }

                if (envelope.SimulationTick < 0 ||
                    envelope.TimeDomain != AgricultureEventSchemas.SimulationTickTimeDomain ||
                    envelope.DomainTimestamp != envelope.SimulationTick ||
                    envelope.CausalDepth != 0 ||
                    envelope.ParentEvent.HasValue ||
                    envelope.Causality != record.Causality ||
                    envelope.Source is not { } source)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventInvalid,
                        "Stored event envelope metadata is invalid.");
                }

                if (!expectedNewVersions.TryGetValue(source, out long expectedNewVersion))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventInvalid,
                        "Stored event source is not an amendment target.");
                }

                if (envelope.Type == new EventTypeId(AgricultureEventSchemas.SoilFertilityChangedEventTypeIdValue))
                {
                    if (envelope.Schema != AgricultureEventSchemas.SoilFertilityChanged ||
                        envelope.SchemaVersion != AgricultureEventSchemas.SoilFertilityChangedSchemaVersion)
                    {
                        return Failure(
                            ErrorCode.SchemaMismatch,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            "Stored SoilFertilityChanged schema/version is invalid.");
                    }

                    Result<SoilFertilityChanged> decoded = SoilFertilityEventPayloadCodec.DecodeChanged(envelope.Payload);
                    if (!decoded.IsSuccess)
                    {
                        return Failure(
                            ErrorCode.CorruptData,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            decoded.Error.Message);
                    }

                    if (decoded.Value.Plot != source ||
                        decoded.Value.NewVersion != expectedNewVersion ||
                        changedByPlot.ContainsKey(source))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            "Stored SoilFertilityChanged payload or ordering is invalid.");
                    }

                    changedByPlot.Add(source, new ChangedEventState(
                        decoded.Value.Previous,
                        decoded.Value.Current));
                }
                else if (envelope.Type ==
                    new EventTypeId(AgricultureEventSchemas.SoilFertilityThresholdCrossedEventTypeIdValue))
                {
                    if (envelope.Schema != AgricultureEventSchemas.SoilFertilityThresholdCrossed ||
                        envelope.SchemaVersion != AgricultureEventSchemas.SoilFertilityThresholdCrossedSchemaVersion)
                    {
                        return Failure(
                            ErrorCode.SchemaMismatch,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            "Stored SoilFertilityThresholdCrossed schema/version is invalid.");
                    }

                    Result<SoilFertilityThresholdCrossed> decoded =
                        SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(envelope.Payload);
                    if (!decoded.IsSuccess)
                    {
                        return Failure(
                            ErrorCode.CorruptData,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            decoded.Error.Message);
                    }

                    if (decoded.Value.Plot != source ||
                        decoded.Value.NewVersion != expectedNewVersion ||
                        !configuredThresholds.Contains(decoded.Value.ThresholdId))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            "Stored threshold-crossed payload is invalid.");
                    }

                    if (!changedByPlot.TryGetValue(source, out ChangedEventState changedState) ||
                        changedState.Previous != decoded.Value.Previous ||
                        changedState.Current != decoded.Value.Current)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            "Stored threshold event does not match its preceding changed event.");
                    }

                    if (!crossedThresholdsByPlot.TryGetValue(source, out HashSet<string>? seenThresholds))
                    {
                        seenThresholds = new HashSet<string>(StringComparer.Ordinal);
                        crossedThresholdsByPlot.Add(source, seenThresholds);
                    }

                    if (!seenThresholds.Add(decoded.Value.ThresholdId))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.SnapshotEventInvalid,
                            "Stored threshold event duplicates a threshold identifier.");
                    }
                }
                else
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventInvalid,
                        $"Stored event type '{envelope.Type.Value}' is not an agriculture soil event.");
                }
            }

            foreach (ObjectRef plot in expectedNewVersions.Keys)
            {
                if (!changedByPlot.ContainsKey(plot))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotEventInvalid,
                        "Stored command events do not contain a SoilFertilityChanged fact for every target plot.");
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateFieldStoreOrder(FieldStoreSnapshot fieldStore)
        {
            Dictionary<FieldId, FieldDefinition> definitions = new();
            FieldId? previousField = null;
            foreach (FieldDefinition field in fieldStore.Fields)
            {
                if (previousField.HasValue && previousField.Value.CompareTo(field.Id) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Snapshot field definitions are not in canonical id order.");
                }

                definitions.Add(field.Id, field);
                previousField = field.Id;
            }

            FieldChunkKey? previousChunk = null;
            foreach (FieldChunkSnapshot chunk in fieldStore.Chunks)
            {
                if (previousChunk.HasValue && previousChunk.Value.CompareTo(chunk.Chunk) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Snapshot field chunks are not in canonical chunk-key order.");
                }

                previousChunk = chunk.Chunk;
                if (!definitions.TryGetValue(chunk.Chunk.Field, out FieldDefinition? definition))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Snapshot field chunk references an unknown field definition.");
                }

                int previousCellIndex = -1;
                foreach (FieldCellSnapshot cell in chunk.Cells)
                {
                    int cellIndex = ((cell.LocalX * definition.ChunkEdgeLength) + cell.LocalY) *
                        definition.ChunkEdgeLength + cell.LocalZ;
                    if (cellIndex <= previousCellIndex)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.InvalidSnapshot,
                            "Snapshot field chunk cells are not in canonical local index order.");
                    }

                    previousCellIndex = cellIndex;
                }
            }

            FieldChunkKey? previousDirty = null;
            foreach (FieldChunkKey dirty in fieldStore.DirtyChunks)
            {
                if (previousDirty.HasValue && previousDirty.Value.CompareTo(dirty) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidSnapshot,
                        "Snapshot dirty chunks are not in canonical chunk-key order.");
                }

                previousDirty = dirty;
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static int CompareIdempotency(
            SoilAmendmentIdempotencySnapshot left,
            SoilAmendmentIdempotencySnapshot right)
        {
            int comparison = string.CompareOrdinal(left.IdempotencyKey.Value, right.IdempotencyKey.Value);
            return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
        }

        private static Result<Unit> Failure(ErrorCode code, string message, string detail)
            => Result<Unit>.Failure(new GsrError(code, message, detail));

        private readonly record struct ChangedEventState(Fixed64 Previous, Fixed64 Current);
    }

    internal sealed class AgricultureBinaryFormatException : Exception
    {
        internal AgricultureBinaryFormatException(string message)
            : base(message)
        {
        }
    }

    internal sealed class SnapshotDecodeException : Exception
    {
        internal SnapshotDecodeException(GsrError error)
            : base(error.Message)
        {
            Error = error;
        }

        internal GsrError Error { get; }
    }

    internal sealed class AgricultureBinaryWriter
    {
        private readonly List<byte> _buffer = new();

        internal void WriteByte(byte value) => _buffer.Add(value);

        internal void WriteBool(bool value) => _buffer.Add(value ? (byte)1 : (byte)0);

        internal void WriteInt32(int value)
        {
            byte[] bytes = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            _buffer.AddRange(bytes);
        }

        internal void WriteUInt32(uint value)
        {
            byte[] bytes = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            _buffer.AddRange(bytes);
        }

        internal void WriteUInt16(ushort value)
        {
            byte[] bytes = new byte[sizeof(ushort)];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
            _buffer.AddRange(bytes);
        }

        internal void WriteInt64(long value)
        {
            byte[] bytes = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            _buffer.AddRange(bytes);
        }

        internal void WriteUInt64(ulong value)
        {
            byte[] bytes = new byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            _buffer.AddRange(bytes);
        }

        internal void WriteString(string value)
        {
            if (value is null)
            {
                throw new AgricultureBinaryFormatException("String value is null.");
            }

            byte[] bytes;
            try
            {
                bytes = AgricultureBinaryEncoding.StrictUtf8.GetBytes(value);
            }
            catch (EncoderFallbackException exception)
            {
                throw new AgricultureBinaryFormatException(
                    $"String is not valid UTF-8: {exception.Message}");
            }

            if (bytes.Length > AgricultureBinaryEncoding.MaxStringBytes)
            {
                throw new AgricultureBinaryFormatException(
                    $"String byte length {bytes.Length} exceeds maximum {AgricultureBinaryEncoding.MaxStringBytes}.");
            }

            WriteInt32(bytes.Length);
            _buffer.AddRange(bytes);
        }

        internal void WriteBytes(ReadOnlySpan<byte> value)
        {
            WriteInt32(value.Length);
            _buffer.AddRange(value.ToArray());
        }

        internal byte[] ToArray() => _buffer.ToArray();
    }

    internal sealed class AgricultureBinaryReader
    {
        private readonly byte[] _data;
        private int _offset;

        internal AgricultureBinaryReader(ReadOnlyMemory<byte> payload)
        {
            _data = payload.ToArray();
        }

        internal int Remaining => _data.Length - _offset;

        internal void EnsureEnd()
        {
            if (Remaining != 0)
            {
                throw new AgricultureBinaryFormatException(
                    $"Payload has {Remaining} unexpected trailing bytes.");
            }
        }

        internal byte ReadByte()
        {
            ReadOnlySpan<byte> span = Take(sizeof(byte));
            return span[0];
        }

        internal bool ReadBool()
        {
            byte value = ReadByte();
            return value switch
            {
                0 => false,
                1 => true,
                _ => throw new AgricultureBinaryFormatException($"Boolean byte value {value} is invalid."),
            };
        }

        internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(sizeof(uint)));

        internal ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));

        internal long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));

        internal ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

        internal string ReadString()
        {
            int length = ReadInt32();
            if (length < 0 || length > AgricultureBinaryEncoding.MaxStringBytes)
            {
                throw new AgricultureBinaryFormatException(
                    $"String byte length {length} is outside [0, {AgricultureBinaryEncoding.MaxStringBytes}].");
            }

            ReadOnlySpan<byte> bytes = Take(length);
            try
            {
                return AgricultureBinaryEncoding.StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException exception)
            {
                throw new AgricultureBinaryFormatException(
                    $"String bytes are not valid UTF-8: {exception.Message}");
            }
        }

        internal byte[] ReadBytes()
        {
            int length = ReadInt32();
            if (length < 0)
            {
                throw new AgricultureBinaryFormatException($"Negative byte array length {length}.");
            }

            if (length > Remaining)
            {
                throw new AgricultureBinaryFormatException(
                    $"Byte array length {length} exceeds remaining payload bytes {Remaining}.");
            }

            return Take(length).ToArray();
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Remaining)
            {
                throw new AgricultureBinaryFormatException(
                    $"Payload is truncated: requested {count} bytes with {Remaining} remaining.");
            }

            ReadOnlySpan<byte> span = new(_data, _offset, count);
            _offset += count;
            return span;
        }
    }

    internal static class AgricultureBinaryEncoding
    {
        internal const int MaxStringBytes = 1024;

        internal static readonly UTF8Encoding StrictUtf8 = new(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true);
    }

    internal static class AgricultureBinaryFields
    {
        internal static void WriteStableId(AgricultureBinaryWriter writer, StableId id)
        {
            writer.WriteUInt64(id.High);
            writer.WriteUInt64(id.Low);
        }

        internal static StableId ReadStableId(AgricultureBinaryReader reader)
            => new(reader.ReadUInt64(), reader.ReadUInt64());

        internal static void WriteWorldId(AgricultureBinaryWriter writer, WorldId world)
        {
            writer.WriteUInt64(world.High);
            writer.WriteUInt64(world.Low);
        }

        internal static WorldId ReadWorldId(AgricultureBinaryReader reader)
            => new(reader.ReadUInt64(), reader.ReadUInt64());

        internal static void WriteObjectRef(AgricultureBinaryWriter writer, ObjectRef value)
        {
            WriteWorldId(writer, value.World);
            writer.WriteString(value.Kind.Value);
            WriteStableId(writer, value.Id);
        }

        internal static ObjectRef ReadObjectRef(AgricultureBinaryReader reader)
        {
            WorldId world = ReadWorldId(reader);
            string kindValue = reader.ReadString();
            StableId id = ReadStableId(reader);
            Result<ObjectKindId> kind = ObjectKindId.Create(kindValue);
            if (!kind.IsSuccess)
            {
                throw new AgricultureBinaryFormatException(
                    $"ObjectKindId '{kindValue}' is invalid: {kind.Error.Message}");
            }

            Result<ObjectRef> reference = ObjectRef.Create(world, kind.Value, id);
            if (!reference.IsSuccess)
            {
                throw new AgricultureBinaryFormatException(
                    $"ObjectRef is invalid: {reference.Error.Message}");
            }

            return reference.Value;
        }

        internal static void WriteNullableObjectRef(AgricultureBinaryWriter writer, ObjectRef? value)
        {
            writer.WriteBool(value.HasValue);
            if (value.HasValue)
            {
                WriteObjectRef(writer, value.Value);
            }
        }

        internal static ObjectRef? ReadNullableObjectRef(AgricultureBinaryReader reader)
            => reader.ReadBool() ? ReadObjectRef(reader) : null;

        internal static void WriteEventEnvelope(AgricultureBinaryWriter writer, EventEnvelope envelope)
        {
            WriteStableId(writer, envelope.Id.Value);
            writer.WriteString(envelope.Type.Value);
            WriteWorldId(writer, envelope.World);
            writer.WriteInt64(envelope.SimulationTick);
            writer.WriteString(envelope.TimeDomain.Value);
            writer.WriteInt64(envelope.DomainTimestamp);
            WriteNullableObjectRef(writer, envelope.Source);
            WriteStableId(writer, envelope.Causality.Value);
            writer.WriteBool(envelope.ParentEvent.HasValue);
            if (envelope.ParentEvent.HasValue)
            {
                WriteStableId(writer, envelope.ParentEvent.Value.Value);
            }

            writer.WriteUInt16(envelope.CausalDepth);
            writer.WriteUInt32(envelope.Sequence);
            writer.WriteString(envelope.Schema.Value);
            writer.WriteInt32(envelope.SchemaVersion);
            writer.WriteBytes(envelope.Payload.Span);
        }

        internal static EventEnvelope ReadEventEnvelope(AgricultureBinaryReader reader)
        {
            EventId id = new(ReadStableId(reader));
            EventTypeId type = new(reader.ReadString());
            WorldId world = ReadWorldId(reader);
            long simulationTick = reader.ReadInt64();
            TimeDomainId timeDomain = new(reader.ReadString());
            long domainTimestamp = reader.ReadInt64();
            ObjectRef? source = ReadNullableObjectRef(reader);
            CausalityId causality = new(ReadStableId(reader));
            EventId? parentEvent = reader.ReadBool() ? new EventId(ReadStableId(reader)) : null;
            ushort causalDepth = reader.ReadUInt16();
            uint sequence = reader.ReadUInt32();
            SchemaId schema = new(reader.ReadString());
            int schemaVersion = reader.ReadInt32();
            byte[] payload = reader.ReadBytes();
            return new EventEnvelope(
                id,
                type,
                world,
                simulationTick,
                timeDomain,
                domainTimestamp,
                source,
                causality,
                parentEvent,
                causalDepth,
                sequence,
                schema,
                schemaVersion,
                new ReadOnlyMemory<byte>(payload));
        }
    }
}

namespace Gsr.Domains.Agriculture.Runtime
{
    using Gsr.Domains.Agriculture.Contracts;

    /// <summary>
    /// Snapshot participant for Agriculture soil state and plots. Captures one required schema-versioned chunk
    /// containing deterministic binary payload bytes and SHA-256 checksum. Restore phases validate schema, checksum,
    /// payload invariants and identity directory bindings in staging; any failure leaves the currently active
    /// handler state unchanged. No runtime handles, delegates, tasks, locks or threads are persisted.
    /// </summary>
    public sealed class AgricultureSnapshotParticipant : ISnapshotParticipant
    {
        private readonly SoilFertilityCommandHandler _handler;

        public AgricultureSnapshotParticipant(SoilFertilityCommandHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            _handler = handler;
        }

        /// <inheritdoc />
        public string ParticipantId => AgricultureSnapshotSchema.ParticipantIdValue;

        /// <inheritdoc />
        public int CaptureOrder => AgricultureSnapshotSchema.CaptureOrderValue;

        /// <inheritdoc />
        public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot capture agriculture snapshot: {contextValidation.Error.Message} " +
                    $"{contextValidation.Error.Detail}".Trim());
            }

            AgricultureSnapshot snapshot = _handler.ExportSnapshot(context.WorldId);
            Result<byte[]> encoded = AgricultureSnapshotCodec.Encode(snapshot);
            if (!encoded.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot encode agriculture snapshot: {encoded.Error.Message} {encoded.Error.Detail}".Trim());
            }

            byte[] payload = encoded.Value;
            SnapshotChunk chunk = new(
                AgricultureSnapshotSchema.ChunkId,
                AgricultureSnapshotSchema.Schema,
                AgricultureSnapshotSchema.SchemaVersion,
                AgricultureSnapshotSchema.OwnerModuleIdValue,
                true,
                payload,
                AgricultureSnapshotSchema.ComputeChecksum(payload));
            Result<Unit> chunkValidation = SnapshotContractValidator.ValidateChunk(chunk);
            if (!chunkValidation.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot capture agriculture snapshot: {chunkValidation.Error.Message}");
            }

            return Array.AsReadOnly(new[] { chunk });
        }

        /// <inheritdoc />
        public Result<Unit> RestorePrimary(
            in SnapshotContext context,
            IReadOnlyList<SnapshotChunk> chunks,
            IRestoreIdentityDirectory identities)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                return contextValidation;
            }

            if (identities is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.MissingRestoreIdentity,
                    "Restore identity directory is null."));
            }

            Result<Unit> chunksValidation = SnapshotContractValidator.ValidateChunks(chunks);
            if (!chunksValidation.IsSuccess)
            {
                return chunksValidation;
            }

            if (chunks.Count == 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.SnapshotChunkMissing,
                    "Required agriculture snapshot chunk is missing."));
            }

            SnapshotChunk? selected = null;
            for (int index = 0; index < chunks.Count; index++)
            {
                SnapshotChunk? chunk = chunks[index];
                if (chunk is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        AgricultureErrorReasons.SnapshotChunkInvalid,
                        "Snapshot chunk list contains a null chunk."));
                }

                if (chunk.Schema != AgricultureSnapshotSchema.Schema)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        AgricultureErrorReasons.SnapshotSchemaMismatch,
                        $"Unknown agriculture snapshot schema '{chunk.Schema.Value}'."));
                }

                if (chunk.SchemaVersion != AgricultureSnapshotSchema.SchemaVersion)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        AgricultureErrorReasons.SnapshotSchemaMismatch,
                        $"Unsupported agriculture snapshot schema version {chunk.SchemaVersion}."));
                }

                if (!string.Equals(
                        chunk.OwnerModuleId,
                        AgricultureSnapshotSchema.OwnerModuleIdValue,
                        StringComparison.Ordinal) ||
                    !chunk.Required ||
                    chunk.ChunkId != AgricultureSnapshotSchema.ChunkId)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.SnapshotChunkInvalid,
                        "Agriculture snapshot chunk metadata is invalid."));
                }

                if (!AgricultureSnapshotSchema.MatchesChecksum(chunk.Payload.Span, chunk.Checksum))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        AgricultureErrorReasons.SnapshotChecksumMismatch,
                        "Agriculture snapshot chunk checksum does not match its payload."));
                }

                selected = chunk;
            }

            if (selected is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.SnapshotChunkMissing,
                    "Required agriculture snapshot chunk is missing."));
            }

            Result<AgricultureSnapshot> decoded = AgricultureSnapshotCodec.Decode(selected.Payload);
            if (!decoded.IsSuccess)
            {
                return Result<Unit>.Failure(decoded.Error);
            }

            Result<Unit> snapshotValidation = AgricultureSnapshotValidator.Validate(
                decoded.Value,
                context.WorldId);
            if (!snapshotValidation.IsSuccess)
            {
                return snapshotValidation;
            }

            foreach (PlotSnapshot plot in decoded.Value.Plots)
            {
                RestoreLocator locator = new(
                    plot.Plot.Kind,
                    new RestoreStoreId(AgricultureSnapshotSchema.PlotStoreIdValue),
                    plot.Plot.Id);
                Result<Unit> added = identities.Add(plot.Plot, locator);
                if (!added.IsSuccess)
                {
                    return added;
                }
            }

            return _handler.RestoreSnapshot(decoded.Value, context.WorldId);
        }

        /// <inheritdoc />
        public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                return contextValidation;
            }

            return _handler.ValidateRestoredReferences(identities);
        }

        /// <inheritdoc />
        public Result<Unit> ValidateRestored(in SnapshotContext context)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                return contextValidation;
            }

            return _handler.ValidateRestoredState();
        }
    }
}
