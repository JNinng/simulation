using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Runtime.Commands;

namespace Gsr.Domains.Agriculture.Contracts
{
    /// <summary>One fertility threshold crossing boundary. Threshold identifiers are canonical metadata text.</summary>
    public sealed record SoilFertilityThreshold(string ThresholdId, Fixed64 Value);

    /// <summary>
    /// Validated declaration of the soil fertility field and its ordered threshold configuration. Created only through
    /// <see cref="Create"/>. Thresholds are defensively copied and canonically sorted by (Value ascending, ThresholdId
    /// ordinal); duplicate threshold identifiers are rejected. The field must be an exact Fixed64 field; units are
    /// compared by exact ordinal equality and are never converted.
    /// </summary>
    public sealed record SoilFertilityFieldDefinition
    {
        private SoilFertilityFieldDefinition(FieldDefinition field, IReadOnlyList<SoilFertilityThreshold> thresholds)
        {
            Field = field;
            Thresholds = thresholds;
        }

        /// <summary>Field definition describing the authoritative fertility storage.</summary>
        public FieldDefinition Field { get; }

        /// <summary>Canonical threshold list ordered by (Value ascending, ThresholdId ordinal).</summary>
        public IReadOnlyList<SoilFertilityThreshold> Thresholds { get; }

        /// <summary>Validates and creates a soil fertility field definition.</summary>
        public static Result<SoilFertilityFieldDefinition> Create(
            FieldDefinition? field,
            IReadOnlyList<SoilFertilityThreshold>? thresholds)
        {
            if (field is null)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.NullFieldDefinition,
                    "Soil fertility field definition is null."));
            }

            if (!field.Id.IsValid)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldId,
                    $"FieldId: '{field.Id.Value}'."));
            }

            if (!AgricultureContractValidation.IsValidMetadataText(field.UnitId))
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSoilUnitId,
                    "Soil fertility field UnitId is empty or invalid."));
            }

            if (field.NumericKind != FieldNumericKind.Fixed64)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    $"Soil fertility field '{field.Id.Value}' must use Fixed64 numeric kind, " +
                    $"got {(byte)field.NumericKind}."));
            }

            if (field.CellSizeQuantized <= 0)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    $"Soil fertility field '{field.Id.Value}' CellSizeQuantized must be positive."));
            }

            if (field.ChunkEdgeLength <= 0 ||
                field.ChunkEdgeLength > AgricultureContractValidation.MaxChunkEdgeLength)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    $"Soil fertility field '{field.Id.Value}' ChunkEdgeLength must be between 1 and " +
                    $"{AgricultureContractValidation.MaxChunkEdgeLength}."));
            }

            if (field.Minimum.Raw > field.Maximum.Raw)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    $"Soil fertility field '{field.Id.Value}' Minimum exceeds Maximum."));
            }

            if (thresholds is null)
            {
                return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidThresholdList,
                    "Soil fertility threshold list is null."));
            }

            HashSet<string> seenIds = new(StringComparer.Ordinal);
            List<SoilFertilityThreshold> copied = new(thresholds.Count);
            for (int index = 0; index < thresholds.Count; index++)
            {
                SoilFertilityThreshold? threshold = thresholds[index];
                if (threshold is null)
                {
                    return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidThresholdList,
                        $"Threshold at index {index} is null."));
                }

                if (!AgricultureContractValidation.IsValidMetadataText(threshold.ThresholdId))
                {
                    return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidThresholdId,
                        $"ThresholdId at index {index} is empty or invalid."));
                }

                if (!seenIds.Add(threshold.ThresholdId))
                {
                    return Result<SoilFertilityFieldDefinition>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        AgricultureErrorReasons.DuplicateThresholdId,
                        $"ThresholdId '{threshold.ThresholdId}' is duplicated."));
                }

                copied.Add(new SoilFertilityThreshold(threshold.ThresholdId, threshold.Value));
            }

            copied.Sort(static (left, right) => CompareThresholds(left, right));
            return Result<SoilFertilityFieldDefinition>.Success(
                new SoilFertilityFieldDefinition(field, Array.AsReadOnly(copied.ToArray())));
        }

        /// <summary>Verifies that this definition still satisfies all construction invariants.</summary>
        public Result<Unit> Validate()
        {
            Result<SoilFertilityFieldDefinition> recreated = Create(Field, Thresholds);
            if (!recreated.IsSuccess)
            {
                return Result<Unit>.Failure(recreated.Error);
            }

            if (!ReferenceEquals(recreated.Value.Field, Field) ||
                recreated.Value.Thresholds.Count != Thresholds.Count)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    "Soil fertility definition no longer matches its canonical form."));
            }

            for (int index = 0; index < Thresholds.Count; index++)
            {
                if (recreated.Value.Thresholds[index] != Thresholds[index])
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        AgricultureErrorReasons.InvalidThresholdList,
                        "Soil fertility thresholds are not in canonical order."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static int CompareThresholds(SoilFertilityThreshold left, SoilFertilityThreshold right)
        {
            int comparison = left.Value.Raw.CompareTo(right.Value.Raw);
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.ThresholdId, right.ThresholdId);
        }
    }

    /// <summary>Helpers for creating and registering the authoritative soil fertility field definition.</summary>
    public static class SoilFertilityFields
    {
        /// <summary>Default canonical fertility unit identifier used by the built-in helper.</summary>
        public const string DefaultUnitId = "gsr.unit.soil-fertility";

        /// <summary>Default canonical fertility field identifier used by the built-in helper.</summary>
        public const string DefaultFieldIdValue = "gsr.agriculture.soil-fertility";

        /// <summary>Field-store writer identity used by the agriculture domain.</summary>
        public const string WriterId = "gsr.agriculture";

        /// <summary>Creates a validated Fixed64 soil fertility field definition with thresholds.</summary>
        public static Result<SoilFertilityFieldDefinition> CreateDefinition(
            FieldId id,
            string unitId,
            int cellSizeQuantized,
            int chunkEdgeLength,
            bool isSparse,
            Fixed64 minimum,
            Fixed64 maximum,
            IReadOnlyList<SoilFertilityThreshold>? thresholds = null)
        {
            FieldDefinition field = new(
                id,
                unitId,
                FieldNumericKind.Fixed64,
                cellSizeQuantized,
                chunkEdgeLength,
                isSparse,
                minimum,
                maximum);
            return SoilFertilityFieldDefinition.Create(
                field,
                thresholds ?? Array.Empty<SoilFertilityThreshold>());
        }

        /// <summary>Registers the soil fertility field definition into a concrete field store.</summary>
        public static Result<Unit> Register(FieldStore? store, SoilFertilityFieldDefinition? definition)
        {
            if (store is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    "Field store is null."));
            }

            if (definition is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.NullFieldDefinition,
                    "Soil fertility field definition is null."));
            }

            Result<Unit> validation = definition.Validate();
            if (!validation.IsSuccess)
            {
                return validation;
            }

            return store.RegisterField(definition.Field);
        }
    }

    /// <summary>
    /// Domain command that requests a signed additive soil fertility delta on one plot (API-DOMAIN-005). The
    /// <see cref="Amount"/> is in the plot's declared fertility unit and is never converted. Zero is rejected;
    /// positive amounts fertilize and negative amounts represent authorized removal/erosion.
    /// </summary>
    public sealed record AddSoilAmendmentCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        ObjectRef Plot,
        Fixed64 Amount,
        ObjectRef? Source,
        long ExpectedVersion,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>One target of an atomic multi-plot soil amendment batch.</summary>
    public sealed record SoilAmendmentBatchItem(
        ObjectRef Plot,
        Fixed64 Amount,
        ObjectRef? Source,
        long ExpectedVersion);

    /// <summary>
    /// Extension command for atomic multi-plot/multi-chunk amendments. All items commit through a single
    /// <see cref="IFieldStore.CommitAtomically"/> call or none of them change plot state, field cells, events or
    /// idempotency records.
    /// </summary>
    public sealed record AddSoilAmendmentsCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        IReadOnlyList<SoilAmendmentBatchItem> Amendments,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>Committed fact describing one successful soil fertility change.</summary>
    public sealed record SoilFertilityChanged(
        ObjectRef Plot,
        Fixed64 Previous,
        Fixed64 Current,
        long NewVersion) : IGameEvent
    {
        public EventTypeId TypeId => new("gsr.agriculture.soil-fertility-changed");
    }

    /// <summary>
    /// Committed fact emitted once for every configured threshold crossed upward by a single successful amendment
    /// (<c>Previous &lt; Threshold &lt;= Current</c>).
    /// </summary>
    public sealed record SoilFertilityThresholdCrossed(
        ObjectRef Plot,
        string ThresholdId,
        Fixed64 Previous,
        Fixed64 Current,
        long NewVersion) : IGameEvent
    {
        public EventTypeId TypeId => new("gsr.agriculture.soil-fertility-threshold-crossed");
    }

    /// <summary>Stable command schema identities for Agriculture commands.</summary>
    public static class AgricultureCommandSchemas
    {
        /// <summary>Schema identity of <see cref="AddSoilAmendmentCommand"/>.</summary>
        public static SchemaId AddSoilAmendment { get; } = new("gsr.agriculture.add-soil-amendment");

        /// <summary>Schema version of <see cref="AddSoilAmendmentCommand"/>.</summary>
        public const int AddSoilAmendmentVersion = 1;

        /// <summary>Schema identity of the atomic multi-plot amendment batch extension command.</summary>
        public static SchemaId AddSoilAmendments { get; } = new("gsr.agriculture.add-soil-amendments");

        /// <summary>Schema version of the atomic multi-plot amendment batch extension command.</summary>
        public const int AddSoilAmendmentsVersion = 1;

        /// <summary>Schema identity of <see cref="ProcessCropSeasonCommand"/> (API-DOMAIN-005).</summary>
        public static SchemaId ProcessCropSeason { get; } = new("gsr.agriculture.process-crop-season");

        /// <summary>Schema version of <see cref="ProcessCropSeasonCommand"/>.</summary>
        public const int ProcessCropSeasonVersion = 1;
    }

    /// <summary>Stable event type, payload schema and time-domain constants used by Agriculture events.</summary>
    public static class AgricultureEventSchemas
    {
        public const string SoilFertilityChangedEventTypeIdValue = "gsr.agriculture.soil-fertility-changed";
        public const string SoilFertilityThresholdCrossedEventTypeIdValue =
            "gsr.agriculture.soil-fertility-threshold-crossed";
        public const int SoilFertilityChangedSchemaVersion = 1;
        public const int SoilFertilityThresholdCrossedSchemaVersion = 1;
        public const string SimulationTickTimeDomainIdValue = "gsr.tick";

        public static SchemaId SoilFertilityChanged { get; } = new(SoilFertilityChangedEventTypeIdValue);

        public static SchemaId SoilFertilityThresholdCrossed
        {
            get;
        } = new(SoilFertilityThresholdCrossedEventTypeIdValue);

        public static TimeDomainId SimulationTickTimeDomain { get; } = new(SimulationTickTimeDomainIdValue);
    }

    /// <summary>
    /// Deterministic little-endian v1 payload codec for soil fertility events. Layout for
    /// <see cref="SoilFertilityChanged"/>: ObjectRef Plot, Int64 Previous.Raw, Int64 Current.Raw, Int64 NewVersion.
    /// Layout for <see cref="SoilFertilityThresholdCrossed"/>: ObjectRef Plot, length-prefixed UTF-8 ThresholdId,
    /// Int64 Previous.Raw, Int64 Current.Raw, Int64 NewVersion.
    /// </summary>
    public static class SoilFertilityEventPayloadCodec
    {
        /// <summary>Encodes a <see cref="SoilFertilityChanged"/> payload deterministically.</summary>
        public static Result<byte[]> Encode(SoilFertilityChanged? gameEvent)
        {
            if (gameEvent is null)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidEventPayload,
                    "SoilFertilityChanged event is null."));
            }

            Result<Unit> validation = ValidateDecodedFields(gameEvent.Plot, gameEvent.NewVersion);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            try
            {
                AgricultureBinaryWriter writer = new();
                AgricultureBinaryFields.WriteObjectRef(writer, gameEvent.Plot);
                writer.WriteInt64(gameEvent.Previous.Raw);
                writer.WriteInt64(gameEvent.Current.Raw);
                writer.WriteInt64(gameEvent.NewVersion);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidEventPayload,
                    exception.Message));
            }
        }

        /// <summary>Encodes a <see cref="SoilFertilityThresholdCrossed"/> payload deterministically.</summary>
        public static Result<byte[]> Encode(SoilFertilityThresholdCrossed? gameEvent)
        {
            if (gameEvent is null)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidEventPayload,
                    "SoilFertilityThresholdCrossed event is null."));
            }

            Result<Unit> validation = ValidateDecodedFields(gameEvent.Plot, gameEvent.NewVersion);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            if (!AgricultureContractValidation.IsValidMetadataText(gameEvent.ThresholdId))
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidThresholdId,
                    $"ThresholdId '{gameEvent.ThresholdId}' is empty or invalid."));
            }

            try
            {
                AgricultureBinaryWriter writer = new();
                AgricultureBinaryFields.WriteObjectRef(writer, gameEvent.Plot);
                writer.WriteString(gameEvent.ThresholdId);
                writer.WriteInt64(gameEvent.Previous.Raw);
                writer.WriteInt64(gameEvent.Current.Raw);
                writer.WriteInt64(gameEvent.NewVersion);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidEventPayload,
                    exception.Message));
            }
        }

        /// <summary>Decodes and strictly validates a <see cref="SoilFertilityChanged"/> payload.</summary>
        public static Result<SoilFertilityChanged> DecodeChanged(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                long previousRaw = reader.ReadInt64();
                long currentRaw = reader.ReadInt64();
                long newVersion = reader.ReadInt64();
                reader.EnsureEnd();
                Result<Unit> validation = ValidateDecodedFields(plot, newVersion);
                if (!validation.IsSuccess)
                {
                    return Result<SoilFertilityChanged>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        AgricultureErrorReasons.InvalidEventPayload,
                        validation.Error.Message));
                }

                return Result<SoilFertilityChanged>.Success(new SoilFertilityChanged(
                    plot,
                    new Fixed64(previousRaw),
                    new Fixed64(currentRaw),
                    newVersion));
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<SoilFertilityChanged>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    AgricultureErrorReasons.InvalidEventPayload,
                    exception.Message));
            }
        }

        /// <summary>Decodes and strictly validates a <see cref="SoilFertilityThresholdCrossed"/> payload.</summary>
        public static Result<SoilFertilityThresholdCrossed> DecodeThresholdCrossed(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                string thresholdId = reader.ReadString();
                long previousRaw = reader.ReadInt64();
                long currentRaw = reader.ReadInt64();
                long newVersion = reader.ReadInt64();
                reader.EnsureEnd();
                Result<Unit> validation = ValidateDecodedFields(plot, newVersion);
                if (!validation.IsSuccess)
                {
                    return Result<SoilFertilityThresholdCrossed>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        AgricultureErrorReasons.InvalidEventPayload,
                        validation.Error.Message));
                }

                if (!AgricultureContractValidation.IsValidMetadataText(thresholdId))
                {
                    return Result<SoilFertilityThresholdCrossed>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        AgricultureErrorReasons.InvalidThresholdId,
                        "ThresholdId is empty or invalid."));
                }

                return Result<SoilFertilityThresholdCrossed>.Success(new SoilFertilityThresholdCrossed(
                    plot,
                    thresholdId,
                    new Fixed64(previousRaw),
                    new Fixed64(currentRaw),
                    newVersion));
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<SoilFertilityThresholdCrossed>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    AgricultureErrorReasons.InvalidEventPayload,
                    exception.Message));
            }
        }

        private static Result<Unit> ValidateDecodedFields(ObjectRef plot, long newVersion)
        {
            Result<Unit> plotResult = AgricultureContractValidation.ValidatePlotReference(plot, "Event plot");
            if (!plotResult.IsSuccess)
            {
                return Result<Unit>.Failure(plotResult.Error);
            }

            if (newVersion < 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidVersion,
                    $"Event plot version {newVersion} must be positive."));
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Typed payload reader for <see cref="SoilFertilityChanged"/>.</summary>
    public sealed class SoilFertilityChangedPayloadReader : IEventPayloadReader<SoilFertilityChanged>
    {
        public Result<SoilFertilityChanged> Read(ReadOnlyMemory<byte> payload)
            => SoilFertilityEventPayloadCodec.DecodeChanged(payload);
    }

    /// <summary>Typed payload reader for <see cref="SoilFertilityThresholdCrossed"/>.</summary>
    public sealed class SoilFertilityThresholdCrossedPayloadReader : IEventPayloadReader<SoilFertilityThresholdCrossed>
    {
        public Result<SoilFertilityThresholdCrossed> Read(ReadOnlyMemory<byte> payload)
            => SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(payload);
    }

    /// <summary>Command contract for season processing owned by AGRI-002 (API-DOMAIN-005).</summary>
    public sealed record ProcessCropSeasonCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        string CalendarKey,
        string SeasonKey,
        long SeasonOrdinal,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>Pure deterministic input contract for crop quality evaluation (API-DOMAIN-005).</summary>
    public sealed record CropQualityInput(
        ObjectRef Plot,
        StableId CropId,
        DefinitionRef CropDefinition,
        string CalendarKey,
        string SeasonKey,
        long SeasonOrdinal,
        Fixed64 BaseQuality,
        Fixed64 SoilFertility,
        Fixed64 FertilitySensitivity,
        long PlotVersion,
        long CropVersion);

    /// <summary>Result contract of a deterministic crop quality calculator (API-DOMAIN-005).</summary>
    public sealed record CropQualityResult(
        Fixed64 Quality,
        string CalculatorId,
        int CalculatorVersion,
        string ExplanationCode);

    /// <summary>Deterministic pure crop quality calculator contract (API-DOMAIN-005).</summary>
    public interface ICropQualityCalculator
    {
        string CalculatorId { get; }

        int CalculatorVersion { get; }

        Result<CropQualityResult> Calculate(in CropQualityInput input);
    }

    /// <summary>Persisted crop instance contract owned by AGRI-002 (API-DOMAIN-005).</summary>
    public sealed record CropInstance(
        StableId CropId,
        ObjectRef Plot,
        DefinitionRef CropDefinition,
        string GrowthStageId,
        string CalendarKey,
        string LastProcessedSeasonKey,
        long LastProcessedSeasonOrdinal,
        Fixed64 Quality,
        long Version);

    /// <summary>
    /// Agriculture domain service contract (API-DOMAIN-005). AGRI-001 defines this contract and provides the
    /// soil-path implementation through <see cref="Runtime.SoilFertilityCommandHandler"/>; crop operations are
    /// implemented by AGRI-002 and are intentionally not supplied here.
    /// </summary>
    public interface IAgricultureCommandService
    {
        CommandResult AddSoilAmendment(in AddSoilAmendmentCommand command, in CommandContext context);

        Result<CropInstance> GetCrop(StableId cropId);

        Result<Fixed64> ReadSoilFertility(ObjectRef plot);

        Result<long> ReadPlotVersion(ObjectRef plot);

        CommandResult ProcessCropSeason(in ProcessCropSeasonCommand command, in CommandContext context);

        Result<Unit> CommitCropQuality(
            StableId cropId,
            long expectedCropVersion,
            CropQualityResult result,
            string calendarKey,
            string processedSeasonKey,
            long seasonOrdinal,
            IdempotencyKey key);
    }
}

namespace Gsr.Domains.Agriculture.Runtime
{
    using Gsr.Domains.Agriculture.Contracts;

    /// <summary>
    /// Thread-safe authoritative soil fertility command handler. It validates command metadata, world/unit/version
    /// constraints, permission, idempotency, range and overflow before touching the field store; commits one or
    /// many field chunks atomically through <see cref="IFieldStore.CommitAtomically"/>; advances plot versions and
    /// records idempotency only after field commit succeeds; and returns immutable event intents in
    /// <see cref="CommandResult.Events"/> without publishing them directly.
    /// <para>
    /// Amendment semantics: Amount is a signed additive Fixed64 delta in the plot's soil unit. Zero amounts are
    /// rejected with DomainRejected; positive amounts raise fertility and negative amounts lower it. Final values
    /// must stay within the field definition's inclusive [Minimum, Maximum] range and arithmetic is checked with no
    /// clamping and no unit conversion. Threshold events are emitted exactly once per configured threshold for an
    /// upward crossing <c>Previous &lt; Threshold &lt;= Current</c>, in canonical threshold order; downward
    /// crossings emit only <see cref="SoilFertilityChanged"/>.
    /// </para>
    /// <para>
    /// Idempotency: only accepted commands are recorded. Replaying the same idempotency key or command identity
    /// with the exact same request returns the original result (including original event ids/payloads) without
    /// writing fields, incrementing plot versions or consuming event sequence numbers. Reusing either identity for a
    /// different request fails with DuplicateIdentity/IdempotencyConflict.
    /// </para>
    /// </summary>
    public sealed class SoilFertilityCommandHandler :
        ICommandHandler<AddSoilAmendmentCommand>,
        ICommandHandler<AddSoilAmendmentsCommand>
    {
        private const string EventIdDerivationNamespace = "gsr.agriculture.soil-event";

        private readonly object _sync = new();
        private readonly IFieldStore _fieldStore;
        private readonly PlotRegistry _plots;
        private SoilFertilityFieldDefinition _soilDefinition;
        private Dictionary<CommandId, SoilAmendmentIdempotencySnapshot> _byCommandId = new();
        private Dictionary<IdempotencyKey, SoilAmendmentIdempotencySnapshot> _byKey = new();
        private uint _nextEventSequence;

        /// <summary>Creates a handler bound to an injected field store, plot registry and soil definition.</summary>
        public SoilFertilityCommandHandler(
            IFieldStore fieldStore,
            PlotRegistry plots,
            SoilFertilityFieldDefinition soilDefinition)
        {
            ArgumentNullException.ThrowIfNull(fieldStore);
            ArgumentNullException.ThrowIfNull(plots);
            ArgumentNullException.ThrowIfNull(soilDefinition);
            Result<Unit> validation = soilDefinition.Validate();
            if (!validation.IsSuccess)
            {
                throw new ArgumentException(validation.Error.Message, nameof(soilDefinition));
            }

            _fieldStore = fieldStore;
            _plots = plots;
            _soilDefinition = soilDefinition;
        }

        /// <summary>Injected field store used for authoritative fertility reads and writes.</summary>
        public IFieldStore FieldStore => _fieldStore;

        /// <summary>Plot registry owning plot identities, lifecycle and versions.</summary>
        public PlotRegistry Plots => _plots;

        /// <summary>Active soil fertility field definition and threshold configuration.</summary>
        public SoilFertilityFieldDefinition SoilDefinition
        {
            get
            {
                lock (_sync)
                {
                    return _soilDefinition;
                }
            }
        }

        /// <inheritdoc />
        public CommandResult Handle(in AddSoilAmendmentCommand command, in CommandContext context)
            => AddSoilAmendment(in command, in context);

        /// <inheritdoc />
        public CommandResult Handle(in AddSoilAmendmentsCommand command, in CommandContext context)
            => AddSoilAmendments(in command, in context);

        /// <summary>
        /// Validates and atomically applies one soil amendment command, returning committed event intents on
        /// success or a typed rejection with no state changes on failure.
        /// </summary>
        public CommandResult AddSoilAmendment(in AddSoilAmendmentCommand command, in CommandContext context)
        {
            if (command is null)
            {
                return Rejected(default, new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidCommand,
                    "AddSoilAmendmentCommand is null."));
            }

            CommandId commandId = command.Id;
            Result<Unit> contextValidation = ValidateContext(in context);
            if (!contextValidation.IsSuccess)
            {
                return Rejected(commandId, contextValidation.Error);
            }

            Result<Unit> metadataValidation = ValidateSingleMetadata(in command, in context);
            if (!metadataValidation.IsSuccess)
            {
                return Rejected(commandId, metadataValidation.Error);
            }

            SoilAmendmentBatchItem[] items =
            [
                new SoilAmendmentBatchItem(
                    command.Plot,
                    command.Amount,
                    command.Source,
                    command.ExpectedVersion),
            ];

            lock (_sync)
            {
                lock (_plots.SyncRoot)
                {
                    Result<CommandResult?> replay = ResolveReplayLocked(
                        command.Id,
                        command.Schema,
                        command.SchemaVersion,
                        command.IdempotencyKey,
                        command.Causality,
                        items);
                    if (!replay.IsSuccess)
                    {
                        return Rejected(commandId, replay.Error);
                    }

                    if (replay.Value is not null)
                    {
                        return replay.Value;
                    }

                    Result<PreparedAmendment> prepareResult = PrepareAmendmentLocked(items[0]);
                    if (!prepareResult.IsSuccess)
                    {
                        return Rejected(commandId, prepareResult.Error);
                    }

                    PreparedAmendment[] prepared = [prepareResult.Value];
                    Result<IReadOnlyList<EventEnvelope>> eventsResult = BuildEventsLocked(
                        command.Id,
                        command.Causality,
                        in context,
                        prepared);
                    if (!eventsResult.IsSuccess)
                    {
                        return Rejected(commandId, eventsResult.Error);
                    }

                    IReadOnlyList<EventEnvelope> events = eventsResult.Value;
                    Result<Unit> commitResult = CommitPreparedLocked(prepared);
                    if (!commitResult.IsSuccess)
                    {
                        return Rejected(commandId, commitResult.Error);
                    }

                    long newVersion = prepared[0].NewVersion;
                    _plots.ApplyCommittedVersion(prepared[0].Item.Plot, prepared[0].Item.ExpectedVersion);
                    SoilAmendmentIdempotencySnapshot record = new(
                        command.Id,
                        command.Schema,
                        command.SchemaVersion,
                        command.IdempotencyKey,
                        command.Causality,
                        Array.AsReadOnly(new[] { prepared[0].Item }),
                        newVersion,
                        events);
                    StoreLedgerLocked(record);
                    _nextEventSequence = checked((uint)((ulong)_nextEventSequence + (ulong)events.Count));
                    return new CommandResult(
                        command.Id,
                        true,
                        ErrorCode.None,
                        null,
                        newVersion,
                        events);
                }
            }
        }

        /// <summary>
        /// Validates and atomically applies a multi-plot amendment batch through a single
        /// <see cref="IFieldStore.CommitAtomically"/> call. All plots and chunks commit together or nothing changes.
        /// </summary>
        public CommandResult AddSoilAmendments(in AddSoilAmendmentsCommand command, in CommandContext context)
        {
            if (command is null)
            {
                return Rejected(default, new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidCommand,
                    "AddSoilAmendmentsCommand is null."));
            }

            CommandId commandId = command.Id;
            Result<Unit> contextValidation = ValidateContext(in context);
            if (!contextValidation.IsSuccess)
            {
                return Rejected(commandId, contextValidation.Error);
            }

            Result<List<SoilAmendmentBatchItem>> itemsResult = ValidateBatchMetadata(in command, in context);
            if (!itemsResult.IsSuccess)
            {
                return Rejected(commandId, itemsResult.Error);
            }

            IReadOnlyList<SoilAmendmentBatchItem> items = itemsResult.Value;
            lock (_sync)
            {
                lock (_plots.SyncRoot)
                {
                    Result<CommandResult?> replay = ResolveReplayLocked(
                        command.Id,
                        command.Schema,
                        command.SchemaVersion,
                        command.IdempotencyKey,
                        command.Causality,
                        items);
                    if (!replay.IsSuccess)
                    {
                        return Rejected(commandId, replay.Error);
                    }

                    if (replay.Value is not null)
                    {
                        return replay.Value;
                    }

                    List<PreparedAmendment> prepared = new(items.Count);
                    HashSet<(FieldId Field, int X, int Y, int Z)> cells = new();
                    foreach (SoilAmendmentBatchItem item in items)
                    {
                        Result<PreparedAmendment> prepareResult = PrepareAmendmentLocked(item);
                        if (!prepareResult.IsSuccess)
                        {
                            return Rejected(commandId, prepareResult.Error);
                        }

                        PreparedAmendment amendment = prepareResult.Value;
                        (FieldId, int, int, int) cellKey = (
                            amendment.Plot.SoilCell.Field,
                            amendment.Plot.SoilCell.X,
                            amendment.Plot.SoilCell.Y,
                            amendment.Plot.SoilCell.Z);
                        if (!cells.Add(cellKey))
                        {
                            return Rejected(commandId, new GsrError(
                                ErrorCode.ValidationFailed,
                                AgricultureErrorReasons.DuplicateSoilCell,
                                "Batch contains multiple amendments targeting the same soil cell/chunk target."));
                        }

                        prepared.Add(amendment);
                    }

                    PreparedAmendment[] preparedArray = prepared.ToArray();
                    Result<IReadOnlyList<EventEnvelope>> eventsResult = BuildEventsLocked(
                        command.Id,
                        command.Causality,
                        in context,
                        preparedArray);
                    if (!eventsResult.IsSuccess)
                    {
                        return Rejected(commandId, eventsResult.Error);
                    }

                    IReadOnlyList<EventEnvelope> events = eventsResult.Value;
                    Result<Unit> commitResult = CommitPreparedLocked(preparedArray);
                    if (!commitResult.IsSuccess)
                    {
                        return Rejected(commandId, commitResult.Error);
                    }

                    foreach (PreparedAmendment amendment in preparedArray)
                    {
                        _plots.ApplyCommittedVersion(amendment.Item.Plot, amendment.Item.ExpectedVersion);
                    }

                    SoilAmendmentBatchItem[] storedItems = new SoilAmendmentBatchItem[items.Count];
                    for (int index = 0; index < items.Count; index++)
                    {
                        storedItems[index] = items[index];
                    }

                    SoilAmendmentIdempotencySnapshot record = new(
                        command.Id,
                        command.Schema,
                        command.SchemaVersion,
                        command.IdempotencyKey,
                        command.Causality,
                        Array.AsReadOnly(storedItems),
                        null,
                        events);
                    StoreLedgerLocked(record);
                    _nextEventSequence = checked((uint)((ulong)_nextEventSequence + (ulong)events.Count));
                    return new CommandResult(
                        command.Id,
                        true,
                        ErrorCode.None,
                        null,
                        null,
                        events);
                }
            }
        }

        /// <summary>Reads the authoritative soil fertility value of one plot.</summary>
        public Result<Fixed64> ReadSoilFertility(ObjectRef plot)
        {
            lock (_sync)
            {
                Result<PlotSnapshot> plotResult = _plots.Get(plot);
                if (!plotResult.IsSuccess)
                {
                    return Result<Fixed64>.Failure(plotResult.Error);
                }

                Result<Unit> bindingResult = ValidatePlotSoilBinding(plotResult.Value, _soilDefinition);
                if (!bindingResult.IsSuccess)
                {
                    return Result<Fixed64>.Failure(bindingResult.Error);
                }

                PlotSoilCell cell = plotResult.Value.SoilCell;
                return _fieldStore.Read(_soilDefinition.Field.Id, cell.X, cell.Y, cell.Z);
            }
        }

        /// <summary>Reads the current monotonic plot version.</summary>
        public Result<long> ReadPlotVersion(ObjectRef plot)
        {
            lock (_sync)
            {
                Result<PlotSnapshot> plotResult = _plots.Get(plot);
                if (!plotResult.IsSuccess)
                {
                    return Result<long>.Failure(plotResult.Error);
                }

                return Result<long>.Success(plotResult.Value.Version);
            }
        }

        internal AgricultureSnapshot ExportSnapshot(WorldId worldId)
        {
            if (worldId.IsEmpty)
            {
                throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
            }

            lock (_sync)
            {
                lock (_plots.SyncRoot)
                {
                    Result<Unit> definitionValidation = _soilDefinition.Validate();
                    if (!definitionValidation.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            "CoreInvariantViolation: soil definition is invalid during snapshot capture.");
                    }

                    if (_fieldStore is not FieldStore concreteStore)
                    {
                        throw new InvalidOperationException(
                            "Snapshot capture requires a concrete FieldStore instance.");
                    }

                    FieldStoreSnapshot fieldSnapshot = concreteStore.ExportSnapshot();
                    IReadOnlyList<PlotSnapshot> plots = _plots.Enumerate();

                    List<SoilAmendmentIdempotencySnapshot> records = new(_byKey.Values);
                    records.Sort(static (left, right) => CompareIdempotencySnapshots(left, right));
                    return new AgricultureSnapshot(
                        worldId,
                        AgricultureSnapshotSchema.Schema,
                        AgricultureSnapshotSchema.SchemaVersion,
                        _soilDefinition,
                        fieldSnapshot,
                        plots,
                        CopyIdempotencyArray(records),
                        _nextEventSequence);
                }
            }
        }

        internal Result<Unit> RestoreSnapshot(AgricultureSnapshot? snapshot, WorldId expectedWorldId)
        {
            if (snapshot is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Agriculture snapshot is null."));
            }

            lock (_sync)
            {
                lock (_plots.SyncRoot)
                {
                    Result<Unit> validation = AgricultureSnapshotValidator.Validate(snapshot, expectedWorldId);
                    if (!validation.IsSuccess)
                    {
                        return validation;
                    }

                    if (_fieldStore is not FieldStore concreteStore)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.InvalidState,
                            AgricultureErrorReasons.SnapshotFieldStoreUnavailable,
                            "Snapshot restore requires a concrete FieldStore instance."));
                    }

                    Result<List<PlotSnapshot>> plotList = PlotRegistry.ValidateSnapshotList(snapshot.Plots);
                    if (!plotList.IsSuccess)
                    {
                        return Result<Unit>.Failure(plotList.Error);
                    }

                    Dictionary<CommandId, SoilAmendmentIdempotencySnapshot> byCommandId = new();
                    Dictionary<IdempotencyKey, SoilAmendmentIdempotencySnapshot> byKey = new();
                    foreach (SoilAmendmentIdempotencySnapshot record in snapshot.IdempotencyRecords)
                    {
                        SoilAmendmentIdempotencySnapshot copy = CopyIdempotencySnapshot(record);
                        byCommandId.Add(copy.CommandId, copy);
                        byKey.Add(copy.IdempotencyKey, copy);
                    }

                    Result<Unit> rebuild = concreteStore.Rebuild(snapshot.FieldStore);
                    if (!rebuild.IsSuccess)
                    {
                        return rebuild;
                    }

                    _plots.ReplaceValidatedSnapshot(plotList.Value);
                    _soilDefinition = snapshot.SoilDefinition;
                    _byCommandId = byCommandId;
                    _byKey = byKey;
                    _nextEventSequence = snapshot.NextEventSequence;
                    return Result<Unit>.Success(Unit.Value);
                }
            }
        }

        internal Result<Unit> ValidateRestoredState()
        {
            lock (_sync)
            {
                lock (_plots.SyncRoot)
                {
                    Result<Unit> definitionResult = _soilDefinition.Validate();
                    if (!definitionResult.IsSuccess)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            AgricultureErrorReasons.RestoreStateInconsistent,
                            definitionResult.Error.Message));
                    }

                    if (_fieldStore is not FieldStore concreteStore)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.InvalidState,
                            AgricultureErrorReasons.SnapshotFieldStoreUnavailable,
                            "Restore validation requires a concrete FieldStore instance."));
                    }

                    Result<Unit> fieldConsistency = concreteStore.ValidateConsistency();
                    if (!fieldConsistency.IsSuccess)
                    {
                        return fieldConsistency;
                    }

                    Result<FieldDefinition> registeredField = concreteStore.GetField(_soilDefinition.Field.Id);
                    if (!registeredField.IsSuccess)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.FieldDefinitionMismatch,
                            $"Restored field store does not contain soil field '{_soilDefinition.Field.Id.Value}'."));
                    }

                    if (registeredField.Value != _soilDefinition.Field)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            AgricultureErrorReasons.FieldDefinitionMismatch,
                            "Restored field store definition does not match the agriculture soil definition."));
                    }

                    Result<Unit> plotConsistency = _plots.ValidateConsistency();
                    if (!plotConsistency.IsSuccess)
                    {
                        return plotConsistency;
                    }

                    IReadOnlyList<PlotSnapshot> plots = _plots.Enumerate();
                    foreach (PlotSnapshot plot in plots)
                    {
                        Result<Unit> binding = ValidatePlotSoilBinding(plot, _soilDefinition);
                        if (!binding.IsSuccess)
                        {
                            return Result<Unit>.Failure(new GsrError(
                                ErrorCode.CoreInvariantViolation,
                                AgricultureErrorReasons.RestoreStateInconsistent,
                                binding.Error.Message));
                        }
                    }

                    Dictionary<ObjectRef, PlotSnapshot> plotsByRef = new();
                    foreach (PlotSnapshot plot in plots)
                    {
                        plotsByRef.Add(plot.Plot, plot);
                    }

                    List<SoilAmendmentIdempotencySnapshot> records = new(_byKey.Values);
                    records.Sort(static (left, right) => CompareIdempotencySnapshots(left, right));
                    return AgricultureSnapshotValidator.ValidateLedgerRecords(
                        records,
                        plotsByRef,
                        _soilDefinition,
                        _nextEventSequence);
                }
            }
        }

        internal Result<Unit> ValidateRestoredReferences(IRestoreIdentityDirectory identities)
        {
            if (identities is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.MissingRestoreIdentity,
                    "Restore identity directory is null."));
            }

            lock (_sync)
            {
                IReadOnlyList<PlotSnapshot> plots = _plots.Enumerate();
                foreach (PlotSnapshot plot in plots)
                {
                    if (!identities.Contains(plot.Plot))
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.NotFound,
                            AgricultureErrorReasons.MissingRestoreIdentity,
                            $"Plot '{plot.Plot.Id.High:x16}:{plot.Plot.Id.Low:x16}' is missing from the restore identity directory."));
                    }
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateContext(in CommandContext context)
        {
            if (context is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidCommand,
                    "CommandContext is null."));
            }

            if (context.WorldId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyWorld,
                    "Command context world identifier is empty."));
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

        private static Result<Unit> ValidateSingleMetadata(
            in AddSoilAmendmentCommand command,
            in CommandContext context)
        {
            Result<Unit> common = ValidateCommandIdentity(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                AgricultureCommandSchemas.AddSoilAmendment,
                AgricultureCommandSchemas.AddSoilAmendmentVersion,
                command.IdempotencyKey,
                command.Causality);
            if (!common.IsSuccess)
            {
                return common;
            }

            Result<Unit> plotResult = ValidatePlotAndSource(command.Plot, command.Source, context.WorldId);
            if (!plotResult.IsSuccess)
            {
                return plotResult;
            }

            if (command.ExpectedVersion < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidExpectedVersion,
                    $"ExpectedVersion must be non-negative, got {command.ExpectedVersion}."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<List<SoilAmendmentBatchItem>> ValidateBatchMetadata(
            in AddSoilAmendmentsCommand command,
            in CommandContext context)
        {
            Result<Unit> common = ValidateCommandIdentity(
                command.Id,
                command.Schema,
                command.SchemaVersion,
                AgricultureCommandSchemas.AddSoilAmendments,
                AgricultureCommandSchemas.AddSoilAmendmentsVersion,
                command.IdempotencyKey,
                command.Causality);
            if (!common.IsSuccess)
            {
                return Result<List<SoilAmendmentBatchItem>>.Failure(common.Error);
            }

            if (command.Amendments is null)
            {
                return Result<List<SoilAmendmentBatchItem>>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidAmendmentItem,
                    "Amendment list is null."));
            }

            if (command.Amendments.Count == 0)
            {
                return Result<List<SoilAmendmentBatchItem>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.EmptyAmendments,
                    "Amendment list is empty."));
            }

            List<SoilAmendmentBatchItem> items = new(command.Amendments.Count);
            HashSet<ObjectRef> seenPlots = new();
            for (int index = 0; index < command.Amendments.Count; index++)
            {
                SoilAmendmentBatchItem? item = command.Amendments[index];
                if (item is null)
                {
                    return Result<List<SoilAmendmentBatchItem>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidAmendmentItem,
                        $"Amendment at index {index} is null."));
                }

                Result<Unit> refs = ValidatePlotAndSource(item.Plot, item.Source, context.WorldId);
                if (!refs.IsSuccess)
                {
                    return Result<List<SoilAmendmentBatchItem>>.Failure(refs.Error);
                }

                if (item.ExpectedVersion < 0)
                {
                    return Result<List<SoilAmendmentBatchItem>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidExpectedVersion,
                        $"Amendment at index {index} has negative ExpectedVersion {item.ExpectedVersion}."));
                }

                if (!seenPlots.Add(item.Plot))
                {
                    return Result<List<SoilAmendmentBatchItem>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.DuplicatePlot,
                        $"Batch contains duplicate plot '{item.Plot.Id.High:x16}:{item.Plot.Id.Low:x16}'."));
                }

                items.Add(new SoilAmendmentBatchItem(item.Plot, item.Amount, item.Source, item.ExpectedVersion));
            }

            items.Sort(static (left, right) =>
                AgricultureContractValidation.CompareObjectRefs(left.Plot, right.Plot));
            return Result<List<SoilAmendmentBatchItem>>.Success(items);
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

            if (!AgricultureContractValidation.IsValidKeyText(idempotencyKey.Value))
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

        private static Result<Unit> ValidatePlotAndSource(
            ObjectRef plot,
            ObjectRef? source,
            WorldId contextWorld)
        {
            Result<Unit> plotReference = AgricultureContractValidation.ValidatePlotReference(
                plot,
                "Command plot reference");
            if (!plotReference.IsSuccess)
            {
                return plotReference;
            }

            if (plot.World != contextWorld)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.WrongWorld,
                    AgricultureErrorReasons.PlotWorldMismatch,
                    "Command plot belongs to a different world than the command context."));
            }

            if (source is { } sourceReference)
            {
                Result<Unit> sourceResult = AgricultureContractValidation.ValidateObjectReference(
                    sourceReference,
                    "Command source reference");
                if (!sourceResult.IsSuccess)
                {
                    return sourceResult;
                }

                if (sourceReference.World != contextWorld)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.WrongWorld,
                        AgricultureErrorReasons.SourceWorldMismatch,
                        "Command source belongs to a different world than the command context."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidatePlotSoilBinding(
            PlotSnapshot plot,
            SoilFertilityFieldDefinition soilDefinition)
        {
            if (plot.SoilCell.Field != soilDefinition.Field.Id)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.FieldMismatch,
                    $"Plot soil field '{plot.SoilCell.Field.Value}' does not match configured field " +
                    $"'{soilDefinition.Field.Id.Value}'."));
            }

            if (!string.Equals(plot.SoilUnitId, soilDefinition.Field.UnitId, StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.UnitMismatch,
                    $"Plot soil unit '{plot.SoilUnitId}' does not match field unit " +
                    $"'{soilDefinition.Field.UnitId}'."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private Result<CommandResult?> ResolveReplayLocked(
            CommandId commandId,
            SchemaId schema,
            int schemaVersion,
            IdempotencyKey idempotencyKey,
            CausalityId causality,
            IReadOnlyList<SoilAmendmentBatchItem> items)
        {
            _byKey.TryGetValue(idempotencyKey, out SoilAmendmentIdempotencySnapshot? keyEntry);
            _byCommandId.TryGetValue(commandId, out SoilAmendmentIdempotencySnapshot? idEntry);
            if (keyEntry is null && idEntry is null)
            {
                return Result<CommandResult?>.Success(null);
            }

            if (keyEntry is not null && idEntry is not null && !ReferenceEquals(keyEntry, idEntry))
            {
                return Result<CommandResult?>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    AgricultureErrorReasons.IdempotencyConflict,
                    $"CommandId '{commandId.Value.High:x16}:{commandId.Value.Low:x16}' and idempotency key " +
                    $"'{idempotencyKey.Value}' refer to different committed commands."));
            }

            SoilAmendmentIdempotencySnapshot existing = keyEntry ?? idEntry!;
            if (!MatchesRequest(existing, commandId, schema, schemaVersion, idempotencyKey, causality, items))
            {
                return Result<CommandResult?>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    AgricultureErrorReasons.IdempotencyConflict,
                    "Idempotency key or command identity was already used for a different request."));
            }

            CommandResult replay = new(
                existing.CommandId,
                true,
                ErrorCode.None,
                null,
                existing.NewVersion,
                existing.Events);
            return Result<CommandResult?>.Success(replay);
        }

        private static bool MatchesRequest(
            SoilAmendmentIdempotencySnapshot existing,
            CommandId commandId,
            SchemaId schema,
            int schemaVersion,
            IdempotencyKey idempotencyKey,
            CausalityId causality,
            IReadOnlyList<SoilAmendmentBatchItem> items)
        {
            if (existing.CommandId != commandId ||
                existing.Schema != schema ||
                existing.SchemaVersion != schemaVersion ||
                existing.IdempotencyKey != idempotencyKey ||
                existing.Causality != causality ||
                existing.Amendments.Count != items.Count)
            {
                return false;
            }

            for (int index = 0; index < items.Count; index++)
            {
                SoilAmendmentBatchItem left = existing.Amendments[index];
                SoilAmendmentBatchItem right = items[index];
                if (left.Plot != right.Plot ||
                    left.Amount != right.Amount ||
                    left.Source != right.Source ||
                    left.ExpectedVersion != right.ExpectedVersion)
                {
                    return false;
                }
            }

            return true;
        }

        private Result<PreparedAmendment> PrepareAmendmentLocked(SoilAmendmentBatchItem item)
        {
            if (item.Amount.Raw == 0)
            {
                return Result<PreparedAmendment>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    AgricultureErrorReasons.ZeroAmendmentAmount,
                    "Soil amendment amount must be non-zero."));
            }

            Result<PlotSnapshot> plotResult = _plots.Get(item.Plot);
            if (!plotResult.IsSuccess)
            {
                return Result<PreparedAmendment>.Failure(plotResult.Error);
            }

            PlotSnapshot plot = plotResult.Value;
            if (plot.LandState == PlotLandState.Retired)
            {
                return Result<PreparedAmendment>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    AgricultureErrorReasons.PlotRetired,
                    "Retired plot cannot receive soil amendments."));
            }

            Result<Unit> binding = ValidatePlotSoilBinding(plot, _soilDefinition);
            if (!binding.IsSuccess)
            {
                return Result<PreparedAmendment>.Failure(binding.Error);
            }

            if (plot.Version != item.ExpectedVersion)
            {
                return Result<PreparedAmendment>.Failure(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    AgricultureErrorReasons.ExpectedVersionMismatch,
                    $"Plot expected version {item.ExpectedVersion} does not match current version {plot.Version}."));
            }

            if (plot.Version == long.MaxValue)
            {
                return Result<PreparedAmendment>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.VersionOverflow,
                    "Plot version cannot be incremented beyond Int64 maximum."));
            }

            Result<PlotCellAddress> addressResult = plot.SoilCell.Resolve(_soilDefinition.Field);
            if (!addressResult.IsSuccess)
            {
                return Result<PreparedAmendment>.Failure(addressResult.Error);
            }

            Result<Fixed64> readResult = _fieldStore.Read(
                _soilDefinition.Field.Id,
                plot.SoilCell.X,
                plot.SoilCell.Y,
                plot.SoilCell.Z);
            if (!readResult.IsSuccess)
            {
                return Result<PreparedAmendment>.Failure(readResult.Error);
            }

            Fixed64 previous = readResult.Value;
            Int128 sum = (Int128)previous.Raw + item.Amount.Raw;
            if (sum < long.MinValue || sum > long.MaxValue)
            {
                return Result<PreparedAmendment>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    AgricultureErrorReasons.ValueOverflow,
                    "Soil fertility addition overflowed Fixed64."));
            }

            Fixed64 current = new((long)sum);
            if (current.Raw < _soilDefinition.Field.Minimum.Raw ||
                current.Raw > _soilDefinition.Field.Maximum.Raw)
            {
                return Result<PreparedAmendment>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    AgricultureErrorReasons.ValueOutOfRange,
                    $"Resulting soil fertility raw {current.Raw} is outside " +
                    $"[{_soilDefinition.Field.Minimum.Raw}, {_soilDefinition.Field.Maximum.Raw}]."));
            }

            List<SoilFertilityThreshold> crossed = new();
            foreach (SoilFertilityThreshold threshold in _soilDefinition.Thresholds)
            {
                if (previous.Raw < threshold.Value.Raw && current.Raw >= threshold.Value.Raw)
                {
                    crossed.Add(threshold);
                }
            }

            return Result<PreparedAmendment>.Success(new PreparedAmendment(
                item,
                plot,
                addressResult.Value,
                previous,
                current,
                plot.Version + 1,
                crossed.ToArray()));
        }

        private Result<IReadOnlyList<EventEnvelope>> BuildEventsLocked(
            CommandId commandId,
            CausalityId causality,
            in CommandContext context,
            IReadOnlyList<PreparedAmendment> prepared)
        {
            int totalEvents = 0;
            foreach (PreparedAmendment amendment in prepared)
            {
                totalEvents += 1 + amendment.CrossedThresholds.Count;
            }

            if (totalEvents == 0)
            {
                return Result<IReadOnlyList<EventEnvelope>>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    AgricultureErrorReasons.InvalidEventPayload,
                    "Prepared amendment produced no events."));
            }

            ulong endSequence = (ulong)_nextEventSequence + (ulong)totalEvents;
            if (endSequence > uint.MaxValue)
            {
                return Result<IReadOnlyList<EventEnvelope>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.SequenceOverflow,
                    "Event sequence space is exhausted."));
            }

            List<EventEnvelope> envelopes = new(totalEvents);
            uint sequence = _nextEventSequence;
            ulong eventOrdinal = 0;
            foreach (PreparedAmendment amendment in prepared)
            {
                ObjectRef plot = amendment.Plot.Plot;
                SoilFertilityChanged changed = new(
                    plot,
                    amendment.Previous,
                    amendment.Current,
                    amendment.NewVersion);
                Result<byte[]> changedPayload = SoilFertilityEventPayloadCodec.Encode(changed);
                if (!changedPayload.IsSuccess)
                {
                    return Result<IReadOnlyList<EventEnvelope>>.Failure(changedPayload.Error);
                }

                Result<EventId> changedId = DeriveEventId(commandId, eventOrdinal);
                if (!changedId.IsSuccess)
                {
                    return Result<IReadOnlyList<EventEnvelope>>.Failure(changedId.Error);
                }

                envelopes.Add(new EventEnvelope(
                    changedId.Value,
                    changed.TypeId,
                    context.WorldId,
                    context.Tick,
                    AgricultureEventSchemas.SimulationTickTimeDomain,
                    context.Tick,
                    plot,
                    causality,
                    null,
                    0,
                    sequence,
                    AgricultureEventSchemas.SoilFertilityChanged,
                    AgricultureEventSchemas.SoilFertilityChangedSchemaVersion,
                    changedPayload.Value));
                sequence++;
                eventOrdinal++;

                foreach (SoilFertilityThreshold threshold in amendment.CrossedThresholds)
                {
                    SoilFertilityThresholdCrossed crossed = new(
                        plot,
                        threshold.ThresholdId,
                        amendment.Previous,
                        amendment.Current,
                        amendment.NewVersion);
                    Result<byte[]> crossedPayload = SoilFertilityEventPayloadCodec.Encode(crossed);
                    if (!crossedPayload.IsSuccess)
                    {
                        return Result<IReadOnlyList<EventEnvelope>>.Failure(crossedPayload.Error);
                    }

                    Result<EventId> crossedId = DeriveEventId(commandId, eventOrdinal);
                    if (!crossedId.IsSuccess)
                    {
                        return Result<IReadOnlyList<EventEnvelope>>.Failure(crossedId.Error);
                    }

                    envelopes.Add(new EventEnvelope(
                        crossedId.Value,
                        crossed.TypeId,
                        context.WorldId,
                        context.Tick,
                        AgricultureEventSchemas.SimulationTickTimeDomain,
                        context.Tick,
                        plot,
                        causality,
                        null,
                        0,
                        sequence,
                        AgricultureEventSchemas.SoilFertilityThresholdCrossed,
                        AgricultureEventSchemas.SoilFertilityThresholdCrossedSchemaVersion,
                        crossedPayload.Value));
                    sequence++;
                    eventOrdinal++;
                }
            }

            return Result<IReadOnlyList<EventEnvelope>>.Success(Array.AsReadOnly(envelopes.ToArray()));
        }

        private Result<Unit> CommitPreparedLocked(IReadOnlyList<PreparedAmendment> prepared)
        {
            Dictionary<FieldChunkKey, List<PreparedAmendment>> byChunk = new();
            foreach (PreparedAmendment amendment in prepared)
            {
                FieldChunkKey chunk = amendment.Address.Chunk;
                if (!byChunk.TryGetValue(chunk, out List<PreparedAmendment>? group))
                {
                    group = new List<PreparedAmendment>();
                    byChunk.Add(chunk, group);
                }

                group.Add(amendment);
            }

            List<FieldChunkKey> chunkKeys = new(byChunk.Keys);
            chunkKeys.Sort(static (left, right) => left.CompareTo(right));
            List<FieldWriteBatch> batches = new(chunkKeys.Count);
            try
            {
                foreach (FieldChunkKey chunk in chunkKeys)
                {
                    long expectedChunkVersion = _fieldStore.GetChunkVersion(chunk);
                    Result<FieldWriteBatch> beginResult = _fieldStore.BeginWrite(
                        chunk,
                        expectedChunkVersion,
                        SoilFertilityFields.WriterId);
                    if (!beginResult.IsSuccess)
                    {
                        return Result<Unit>.Failure(beginResult.Error);
                    }

                    FieldWriteBatch batch = beginResult.Value;
                    batches.Add(batch);
                    List<PreparedAmendment> group = byChunk[chunk];
                    group.Sort(static (left, right) =>
                    {
                        int comparison = left.Address.LocalX.CompareTo(right.Address.LocalX);
                        if (comparison != 0)
                        {
                            return comparison;
                        }

                        comparison = left.Address.LocalY.CompareTo(right.Address.LocalY);
                        return comparison != 0
                            ? comparison
                            : left.Address.LocalZ.CompareTo(right.Address.LocalZ);
                    });
                    foreach (PreparedAmendment amendment in group)
                    {
                        Result<Unit> setResult = batch.SetValue(
                            amendment.Address.LocalX,
                            amendment.Address.LocalY,
                            amendment.Address.LocalZ,
                            amendment.Current);
                        if (!setResult.IsSuccess)
                        {
                            return Result<Unit>.Failure(setResult.Error);
                        }
                    }
                }

                return _fieldStore.CommitAtomically(batches);
            }
            finally
            {
                foreach (FieldWriteBatch batch in batches)
                {
                    batch.Dispose();
                }
            }
        }

        private void StoreLedgerLocked(SoilAmendmentIdempotencySnapshot record)
        {
            _byCommandId[record.CommandId] = record;
            _byKey[record.IdempotencyKey] = record;
        }

        private static Result<EventId> DeriveEventId(CommandId commandId, ulong ordinal)
        {
            Result<StableId> derived = StableIdDerivation.Derive(
                commandId.Value,
                EventIdDerivationNamespace,
                ordinal);
            if (!derived.IsSuccess)
            {
                return Result<EventId>.Failure(derived.Error);
            }

            return Result<EventId>.Success(new EventId(derived.Value));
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

        private static int CompareIdempotencySnapshots(
            SoilAmendmentIdempotencySnapshot left,
            SoilAmendmentIdempotencySnapshot right)
        {
            int comparison = string.CompareOrdinal(left.IdempotencyKey.Value, right.IdempotencyKey.Value);
            return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
        }

        private static SoilAmendmentIdempotencySnapshot CopyIdempotencySnapshot(
            SoilAmendmentIdempotencySnapshot record)
        {
            SoilAmendmentBatchItem[] items = new SoilAmendmentBatchItem[record.Amendments.Count];
            for (int index = 0; index < items.Length; index++)
            {
                SoilAmendmentBatchItem item = record.Amendments[index];
                items[index] = new SoilAmendmentBatchItem(item.Plot, item.Amount, item.Source, item.ExpectedVersion);
            }

            EventEnvelope[] events = new EventEnvelope[record.Events.Count];
            for (int index = 0; index < events.Length; index++)
            {
                EventEnvelope envelope = record.Events[index];
                events[index] = envelope with
                {
                    Payload = new ReadOnlyMemory<byte>(envelope.Payload.ToArray()),
                };
            }

            return record with
            {
                Amendments = Array.AsReadOnly(items),
                Events = Array.AsReadOnly(events),
            };
        }

        private static IReadOnlyList<SoilAmendmentIdempotencySnapshot> CopyIdempotencyArray(
            List<SoilAmendmentIdempotencySnapshot> records)
        {
            SoilAmendmentIdempotencySnapshot[] copies = new SoilAmendmentIdempotencySnapshot[records.Count];
            for (int index = 0; index < copies.Length; index++)
            {
                copies[index] = CopyIdempotencySnapshot(records[index]);
            }

            return Array.AsReadOnly(copies);
        }

        private sealed record PreparedAmendment(
            SoilAmendmentBatchItem Item,
            PlotSnapshot Plot,
            PlotCellAddress Address,
            Fixed64 Previous,
            Fixed64 Current,
            long NewVersion,
            IReadOnlyList<SoilFertilityThreshold> CrossedThresholds);
    }
}
