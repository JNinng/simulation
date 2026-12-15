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
    /// <summary>Stable diagnostic reason identifiers used by AGRI-002 crop contracts.</summary>
    public static class CropErrorReasons
    {
        public const string InvalidCommand = "InvalidCropCommand";
        public const string InvalidDefinition = "InvalidCropDefinition";
        public const string NullDefinition = "NullCropDefinition";
        public const string InvalidDefinitionReference = "InvalidCropDefinitionReference";
        public const string DuplicateCropDefinition = "DuplicateCropDefinition";
        public const string CropDefinitionConflict = "CropDefinitionConflict";
        public const string CropDefinitionNotFound = "CropDefinitionNotFound";
        public const string CropDefinitionContentMismatch = "CropDefinitionContentMismatch";
        public const string InvalidStageList = "InvalidCropStageList";
        public const string InvalidStageId = "InvalidCropStageId";
        public const string DuplicateStageId = "DuplicateCropStageId";
        public const string InvalidStageDuration = "InvalidCropStageDuration";
        public const string InvalidSeasonAdvance = "InvalidCropSeasonAdvance";
        public const string InvalidBaseQuality = "InvalidCropBaseQuality";
        public const string InvalidFertilitySensitivity = "InvalidCropFertilitySensitivity";
        public const string InvalidQualityBounds = "InvalidCropQualityBounds";
        public const string InvalidSeasonalJitter = "InvalidCropSeasonalJitter";
        public const string InvalidCalculatorId = "InvalidCropCalculatorId";
        public const string InvalidCalculatorVersion = "InvalidCropCalculatorVersion";
        public const string InvalidStateSchema = "InvalidCropStateSchema";
        public const string InvalidRngPolicy = "InvalidCropRngPolicy";
        public const string CropAlreadyExists = "CropAlreadyExists";
        public const string CropNotFound = "CropNotFound";
        public const string CropWorldMismatch = "CropWorldMismatch";
        public const string CropPlotNotFound = "CropPlotNotFound";
        public const string CropPlotRetired = "CropPlotRetired";
        public const string CropPlotWorldMismatch = "CropPlotWorldMismatch";
        public const string CropInvalidGrowthStage = "CropInvalidGrowthStage";
        public const string CropInvalidState = "CropInvalidState";
        public const string CropInvalidStatePayload = "CropInvalidStatePayload";
        public const string CropExpectedVersionMismatch = "CropExpectedVersionMismatch";
        public const string CropVersionOverflow = "CropVersionOverflow";
        public const string CropInvalidSeasonKey = "CropInvalidSeasonKey";
        public const string CropInvalidSeasonOrdinal = "CropInvalidSeasonOrdinal";
        public const string CropSeasonConflict = "CropSeasonConflict";
        public const string CropSeasonOrdinalRegressed = "CropSeasonOrdinalRegressed";
        public const string CropIdempotencyConflict = "CropIdempotencyConflict";
        public const string CropQualityCalculatorMismatch = "CropQualityCalculatorMismatch";
        public const string CropQualityResultContractViolation = "CropQualityResultContractViolation";
        public const string CropQualityOutOfRange = "CropQualityOutOfRange";
        public const string CropQualityValueOverflow = "CropQualityValueOverflow";
        public const string CropInvalidQualityInput = "CropInvalidQualityInput";
        public const string CropRngStateInvalid = "CropRngStateInvalid";
        public const string CropGrowthTimeRegressed = "CropGrowthTimeRegressed";
        public const string CropGrowthTimeOverflow = "CropGrowthTimeOverflow";
        public const string CropGrowthProgressOverflow = "CropGrowthProgressOverflow";
        public const string CropInvalidTimeDomain = "CropInvalidTimeDomain";
        public const string CropInvalidSpeedMultiplier = "CropInvalidSpeedMultiplier";
        public const string CropEventSequenceOverflow = "CropEventSequenceOverflow";
        public const string CropInvalidEventPayload = "CropInvalidEventPayload";
        public const string CropInvalidSnapshot = "InvalidCropSnapshot";
        public const string CropSnapshotSchemaMismatch = "CropSnapshotSchemaMismatch";
        public const string CropSnapshotWorldMismatch = "CropSnapshotWorldMismatch";
        public const string CropSnapshotDuplicateIdentity = "CropSnapshotDuplicateIdentity";
        public const string CropSnapshotOrderInvalid = "CropSnapshotOrderInvalid";
        public const string CropSnapshotMissingDefinition = "CropSnapshotMissingDefinition";
        public const string CropSnapshotMissingPlot = "CropSnapshotMissingPlot";
        public const string CropSnapshotEventInvalid = "CropSnapshotEventInvalid";
        public const string CropSnapshotEventSequenceInvalid = "CropSnapshotEventSequenceInvalid";
        public const string CropSnapshotStateInvalid = "CropSnapshotStateInvalid";
        public const string CropSnapshotIdempotencyInvalid = "CropSnapshotIdempotencyInvalid";
        public const string CropSnapshotWatermarkInvalid = "CropSnapshotWatermarkInvalid";
        public const string CropSnapshotDefinitionInvalid = "CropSnapshotDefinitionInvalid";
    }

    /// <summary>Stable schema identity and version of the persisted crop state payload.</summary>
    public static class CropStateContract
    {
        public const string SchemaIdValue = "gsr.agriculture.crop.state";
        public const int SchemaVersion = 1;

        public static SchemaId Schema { get; } = new(SchemaIdValue);
    }

    /// <summary>Stable deterministic RNG identifiers used by crop growth/season processing.</summary>
    public static class CropRngContract
    {
        public const string DefaultStreamName = "gsr.agriculture.crop";
        public const int DefaultStreamVersion = 1;
        public const string AlgorithmId = "xoshiro256**";
        public const int AlgorithmVersion = 1;
        public const string SeedDerivationId = "sha256-splitmix64";
        public const int SeedDerivationVersion = 1;
    }

    /// <summary>
    /// Persisted RNG policy of one crop definition. The stream key is
    /// <c>(WorldId, CropId, StreamName, StreamVersion)</c>. Unsupported algorithm or derivation identifiers are
    /// rejected at definition validation so restored streams can always be reconstructed.
    /// </summary>
    public sealed record CropRngPolicy(
        string StreamName,
        int StreamVersion,
        string AlgorithmId,
        int AlgorithmVersion,
        string SeedDerivationId,
        int SeedDerivationVersion)
    {
        public static CropRngPolicy Default { get; } = new(
            CropRngContract.DefaultStreamName,
            CropRngContract.DefaultStreamVersion,
            CropRngContract.AlgorithmId,
            CropRngContract.AlgorithmVersion,
            CropRngContract.SeedDerivationId,
            CropRngContract.SeedDerivationVersion);
    }

    /// <summary>
    /// One growth stage in a crop definition. <see cref="RequiredTicksToNext"/> is the accumulated growth ticks
    /// needed to advance to the next stage; it must be positive for every non-final stage and zero for the final
    /// stage.
    /// </summary>
    public sealed record CropStageDefinition(string StageId, long RequiredTicksToNext);

    /// <summary>
    /// Versioned immutable crop definition. <see cref="Definition"/> pins identifier, semantic version and content
    /// hash. Growth stages are ordered from initial to final; season processing advances
    /// <see cref="StagesAdvancedPerSeason"/> whole stages after committing a season. Quality calculation uses
    /// <see cref="BaseQuality"/>, <see cref="FertilitySensitivity"/>, inclusive quality bounds and optional
    /// deterministic per-season RNG jitter. <see cref="StateSchema"/>/<see cref="StateSchemaVersion"/> version the
    /// persisted state payload. Collections are defensively copied and equality is content based.
    /// </summary>
    public sealed record CropDefinition(
        DefinitionRef Definition,
        IReadOnlyList<CropStageDefinition> Stages,
        int StagesAdvancedPerSeason,
        Fixed64 BaseQuality,
        Fixed64 FertilitySensitivity,
        Fixed64 MinimumQuality,
        Fixed64 MaximumQuality,
        Fixed64 SeasonalQualityJitter,
        string QualityCalculatorId,
        int QualityCalculatorVersion,
        SchemaId StateSchema,
        int StateSchemaVersion,
        CropRngPolicy? Rng = null)
    {
        private readonly IReadOnlyList<CropStageDefinition> _stages = CopyStages(Stages);
        private readonly CropRngPolicy _rng = Rng ?? CropRngPolicy.Default;

        /// <summary>Defensive read-only view of the ordered growth stages.</summary>
        public IReadOnlyList<CropStageDefinition> Stages
        {
            get => _stages;
            init => _stages = CopyStages(value);
        }

        /// <summary>RNG policy; a null argument selects <see cref="CropRngPolicy.Default"/>.</summary>
        public CropRngPolicy Rng
        {
            get => _rng;
            init => _rng = value ?? CropRngPolicy.Default;
        }

        /// <summary>Identifier of the initial stage (first stage), or empty when the definition is invalid.</summary>
        public string InitialStageId => _stages.Count > 0 ? _stages[0].StageId : string.Empty;

        /// <summary>Validates all structural, numeric, provenance and schema invariants of this definition.</summary>
        public Result<Unit> Validate() => CropDefinitionValidator.Validate(this);

        public bool Equals(CropDefinition? other)
        {
            if (other is null)
            {
                return false;
            }

            if (Definition != other.Definition ||
                StagesAdvancedPerSeason != other.StagesAdvancedPerSeason ||
                BaseQuality != other.BaseQuality ||
                FertilitySensitivity != other.FertilitySensitivity ||
                MinimumQuality != other.MinimumQuality ||
                MaximumQuality != other.MaximumQuality ||
                SeasonalQualityJitter != other.SeasonalQualityJitter ||
                !string.Equals(QualityCalculatorId, other.QualityCalculatorId, StringComparison.Ordinal) ||
                QualityCalculatorVersion != other.QualityCalculatorVersion ||
                StateSchema != other.StateSchema ||
                StateSchemaVersion != other.StateSchemaVersion ||
                !Equals(_rng, other._rng) ||
                _stages.Count != other._stages.Count)
            {
                return false;
            }

            for (int index = 0; index < _stages.Count; index++)
            {
                if (!Equals(_stages[index], other._stages[index]))
                {
                    return false;
                }
            }

            return true;
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(Definition);
            hash.Add(StagesAdvancedPerSeason);
            hash.Add(BaseQuality);
            hash.Add(FertilitySensitivity);
            hash.Add(MinimumQuality);
            hash.Add(MaximumQuality);
            hash.Add(SeasonalQualityJitter);
            hash.Add(QualityCalculatorId, StringComparer.Ordinal);
            hash.Add(QualityCalculatorVersion);
            hash.Add(StateSchema);
            hash.Add(StateSchemaVersion);
            hash.Add(_rng);
            hash.Add(_stages.Count);
            foreach (CropStageDefinition stage in _stages)
            {
                hash.Add(stage);
            }

            return hash.ToHashCode();
        }

        private static IReadOnlyList<CropStageDefinition> CopyStages(
            IReadOnlyList<CropStageDefinition>? stages)
        {
            if (stages is null || stages.Count == 0)
            {
                return Array.Empty<CropStageDefinition>();
            }

            CropStageDefinition[] copy = new CropStageDefinition[stages.Count];
            for (int index = 0; index < stages.Count; index++)
            {
                copy[index] = stages[index];
            }

            return Array.AsReadOnly(copy);
        }
    }

    internal static class CropContractValidation
    {
        internal static bool IsValidStableKey(string? value)
        {
            if (!AgricultureContractValidation.IsValidKeyText(value))
            {
                return false;
            }

            return string.Equals(value, value!.Trim(), StringComparison.Ordinal);
        }

        internal static bool IsValidSchemaId(SchemaId schema)
        {
            if (string.IsNullOrWhiteSpace(schema.Value) || schema.Value.Length > 256)
            {
                return false;
            }

            if (!string.Equals(schema.Value, schema.Value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            foreach (char character in schema.Value)
            {
                if (char.IsWhiteSpace(character) || char.IsControl(character) || char.IsSurrogate(character))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool IsValidTimeDomain(TimeDomainId domain)
        {
            if (string.IsNullOrWhiteSpace(domain.Value) || domain.Value.Length > 128)
            {
                return false;
            }

            if (!string.Equals(domain.Value, domain.Value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            foreach (char character in domain.Value)
            {
                if (char.IsWhiteSpace(character) || char.IsControl(character) || char.IsSurrogate(character))
                {
                    return false;
                }
            }

            return true;
        }
    }

    internal static class CropDefinitionValidator
    {
        internal static Result<Unit> Validate(CropDefinition? definition)
        {
            if (definition is null)
            {
                return Failure(ErrorCode.InvalidArgument, CropErrorReasons.NullDefinition, "Crop definition is null.");
            }

            Result<Unit> reference = ValidateDefinitionReference(definition.Definition, "Crop definition reference");
            if (!reference.IsSuccess)
            {
                return reference;
            }

            if (definition.Stages is null || definition.Stages.Count == 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidStageList,
                    "Crop definition must declare at least one growth stage.");
            }

            HashSet<string> seenStages = new(StringComparer.Ordinal);
            for (int index = 0; index < definition.Stages.Count; index++)
            {
                CropStageDefinition? stage = definition.Stages[index];
                if (stage is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.InvalidStageList,
                        $"Crop stage at index {index} is null.");
                }

                if (!AgricultureContractValidation.IsValidMetadataText(stage.StageId))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.InvalidStageId,
                        $"Crop stage identifier at index {index} is empty or invalid.");
                }

                if (!seenStages.Add(stage.StageId))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.DuplicateStageId,
                        $"Crop stage identifier '{stage.StageId}' is duplicated.");
                }

                bool isFinal = index == definition.Stages.Count - 1;
                if (isFinal)
                {
                    if (stage.RequiredTicksToNext != 0)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            CropErrorReasons.InvalidStageDuration,
                            $"Final crop stage '{stage.StageId}' must have RequiredTicksToNext 0.");
                    }
                }
                else if (stage.RequiredTicksToNext <= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.InvalidStageDuration,
                        $"Non-final crop stage '{stage.StageId}' must have positive RequiredTicksToNext.");
                }
            }

            if (definition.StagesAdvancedPerSeason < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidSeasonAdvance,
                    $"StagesAdvancedPerSeason must be non-negative, got {definition.StagesAdvancedPerSeason}.");
            }

            if (definition.MinimumQuality.Raw < 0 ||
                definition.MaximumQuality.Raw > Fixed64.One.Raw ||
                definition.MinimumQuality.Raw > definition.MaximumQuality.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidQualityBounds,
                    "Crop quality bounds must satisfy 0 <= MinimumQuality <= MaximumQuality <= 1.");
            }

            if (definition.BaseQuality.Raw < definition.MinimumQuality.Raw ||
                definition.BaseQuality.Raw > definition.MaximumQuality.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidBaseQuality,
                    "Crop BaseQuality must lie within [MinimumQuality, MaximumQuality].");
            }

            if (definition.SeasonalQualityJitter.Raw < 0 || definition.SeasonalQualityJitter.Raw > Fixed64.One.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidSeasonalJitter,
                    "SeasonalQualityJitter must lie in [0, 1].");
            }

            if (!AgricultureContractValidation.IsValidMetadataText(definition.QualityCalculatorId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidCalculatorId,
                    "Crop definition QualityCalculatorId is empty or invalid.");
            }

            if (definition.QualityCalculatorVersion <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidCalculatorVersion,
                    $"Crop definition QualityCalculatorVersion must be positive, got {definition.QualityCalculatorVersion}.");
            }

            if (!CropContractValidation.IsValidSchemaId(definition.StateSchema) ||
                definition.StateSchema != CropStateContract.Schema ||
                definition.StateSchemaVersion != CropStateContract.SchemaVersion)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidStateSchema,
                    $"Crop definition state schema '{definition.StateSchema.Value}' version " +
                    $"{definition.StateSchemaVersion} is not supported.");
            }

            CropRngPolicy? rng = definition.Rng;
            if (rng is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidRngPolicy,
                    "Crop definition RNG policy is null.");
            }

            if (!AgricultureContractValidation.IsValidKeyText(rng.StreamName) ||
                !string.Equals(rng.StreamName, rng.StreamName.Trim(), StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidRngPolicy,
                    "Crop RNG stream name is empty or invalid.");
            }

            if (rng.StreamVersion <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidRngPolicy,
                    $"Crop RNG stream version must be positive, got {rng.StreamVersion}.");
            }

            if (!string.Equals(rng.AlgorithmId, CropRngContract.AlgorithmId, StringComparison.Ordinal) ||
                rng.AlgorithmVersion != CropRngContract.AlgorithmVersion ||
                !string.Equals(rng.SeedDerivationId, CropRngContract.SeedDerivationId, StringComparison.Ordinal) ||
                rng.SeedDerivationVersion != CropRngContract.SeedDerivationVersion)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidRngPolicy,
                    "Crop RNG policy uses an unsupported algorithm or seed derivation version.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateDefinitionReference(DefinitionRef reference, string description)
        {
            Result<DefinitionId> id = DefinitionId.Create(reference.Id.Namespace, reference.Id.Name);
            if (!id.IsSuccess)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidDefinitionReference,
                    $"{description} identifier is empty or invalid.");
            }

            if (reference.Version.Major < 0 || reference.Version.Minor < 0 || reference.Version.Patch < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidDefinitionReference,
                    $"{description} version is negative.");
            }

            if (!AgricultureContractValidation.IsValidKeyText(reference.ContentHash) ||
                !string.Equals(reference.ContentHash, reference.ContentHash.Trim(), StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidDefinitionReference,
                    $"{description} content hash is empty or invalid.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> Failure(ErrorCode code, string message, string detail)
            => Result<Unit>.Failure(new GsrError(code, message, detail));
    }

    /// <summary>
    /// Thread-safe versioned registry of immutable crop definitions. Definitions are keyed by
    /// <c>(DefinitionId, DefinitionVersion)</c>. Identical re-registration is idempotent; a conflicting definition
    /// with the same id/version or content-hash mismatch is rejected. Enumeration is deterministically ordered by
    /// id, version, then content hash using ordinal comparisons only.
    /// </summary>
    public sealed class CropDefinitionRegistry
    {
        private readonly object _sync = new();
        private Dictionary<(DefinitionId Id, DefinitionVersion Version), CropDefinition> _definitions = new();

        /// <summary>Registers a validated crop definition; identical re-registration is idempotent.</summary>
        public Result<Unit> Register(CropDefinition? definition)
        {
            Result<Unit> validation = CropDefinitionValidator.Validate(definition);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            CropDefinition valid = definition!;
            (DefinitionId, DefinitionVersion) key = (valid.Definition.Id, valid.Definition.Version);
            lock (_sync)
            {
                if (_definitions.TryGetValue(key, out CropDefinition? existing))
                {
                    if (existing.Definition == valid.Definition && existing.Equals(valid))
                    {
                        return Result<Unit>.Success(Unit.Value);
                    }

                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        CropErrorReasons.CropDefinitionConflict,
                        $"Crop definition '{valid.Definition.Id.Namespace}:{valid.Definition.Id.Name}' version " +
                        $"{valid.Definition.Version.Major}.{valid.Definition.Version.Minor}.{valid.Definition.Version.Patch} " +
                        "is already registered with different content."));
                }

                _definitions.Add(key, valid);
            }

            return Result<Unit>.Success(Unit.Value);
        }

        /// <summary>Returns the exact definition matching the pinned reference.</summary>
        public Result<CropDefinition> Get(DefinitionRef reference)
        {
            Result<Unit> validation = CropDefinitionValidator.ValidateDefinitionReference(
                reference,
                "Crop definition reference");
            if (!validation.IsSuccess)
            {
                return Result<CropDefinition>.Failure(validation.Error);
            }

            (DefinitionId, DefinitionVersion) key = (reference.Id, reference.Version);
            lock (_sync)
            {
                if (_definitions.TryGetValue(key, out CropDefinition? existing))
                {
                    if (existing.Definition == reference)
                    {
                        return Result<CropDefinition>.Success(existing);
                    }

                    return Result<CropDefinition>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        CropErrorReasons.CropDefinitionContentMismatch,
                        "Crop definition reference content hash does not match the registered definition."));
                }
            }

            return Result<CropDefinition>.Failure(new GsrError(
                ErrorCode.NotFound,
                CropErrorReasons.CropDefinitionNotFound,
                $"Crop definition '{reference.Id.Namespace}:{reference.Id.Name}' version " +
                $"{reference.Version.Major}.{reference.Version.Minor}.{reference.Version.Patch} is not registered."));
        }

        /// <summary>Resolves the highest registered semantic version of one definition identifier.</summary>
        public Result<CropDefinition> Resolve(DefinitionId id)
        {
            Result<DefinitionId> validId = DefinitionId.Create(id.Namespace, id.Name);
            if (!validId.IsSuccess)
            {
                return Result<CropDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidDefinitionReference,
                    "Crop definition identifier is empty or invalid."));
            }

            CropDefinition? best = null;
            lock (_sync)
            {
                foreach (CropDefinition definition in _definitions.Values)
                {
                    if (definition.Definition.Id != validId.Value)
                    {
                        continue;
                    }

                    if (best is null || definition.Definition.Version.CompareTo(best.Definition.Version) > 0)
                    {
                        best = definition;
                    }
                }
            }

            if (best is null)
            {
                return Result<CropDefinition>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    CropErrorReasons.CropDefinitionNotFound,
                    $"Crop definition '{validId.Value.Namespace}:{validId.Value.Name}' is not registered."));
            }

            return Result<CropDefinition>.Success(best);
        }

        /// <summary>Returns all registered definitions in canonical (id, version, content hash) order.</summary>
        public IReadOnlyList<CropDefinition> Enumerate()
        {
            lock (_sync)
            {
                CropDefinition[] definitions = new CropDefinition[_definitions.Count];
                int index = 0;
                foreach (CropDefinition definition in _definitions.Values)
                {
                    definitions[index++] = definition;
                }

                Array.Sort(definitions, CompareDefinitions);
                return Array.AsReadOnly(definitions);
            }
        }

        /// <summary>Number of registered definitions.</summary>
        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _definitions.Count;
                }
            }
        }

        internal static int CompareDefinitions(CropDefinition left, CropDefinition right)
        {
            int comparison = left.Definition.Id.CompareTo(right.Definition.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Definition.Version.CompareTo(right.Definition.Version);
            if (comparison != 0)
            {
                return comparison;
            }

            return string.CompareOrdinal(
                left.Definition.ContentHash ?? string.Empty,
                right.Definition.ContentHash ?? string.Empty);
        }

        internal IReadOnlyList<CropDefinition> ExportDefinitions() => Enumerate();

        internal void ReplaceValidated(IReadOnlyList<CropDefinition> definitions)
        {
            lock (_sync)
            {
                Dictionary<(DefinitionId, DefinitionVersion), CropDefinition> replacement = new(definitions.Count);
                foreach (CropDefinition definition in definitions)
                {
                    replacement.Add((definition.Definition.Id, definition.Definition.Version), definition);
                }

                _definitions = replacement;
            }
        }
    }

    /// <summary>
    /// Persisted fact of one processed crop season. Records are stored in strictly increasing season ordinal order
    /// for one crop and preserve the calculator provenance of the committed quality.
    /// </summary>
    public sealed record CropSeasonProcessingRecord(
        string CalendarKey,
        string SeasonKey,
        long SeasonOrdinal,
        long ProcessedTick,
        Fixed64 Quality,
        string CalculatorId,
        int CalculatorVersion,
        string ExplanationCode,
        long ResultingVersion,
        CausalityId? Causality);

    /// <summary>
    /// Complete authoritative persisted state of one crop. The API <see cref="CropInstance"/> is the lightweight
    /// projection returned by queries; this record additionally carries sown tick, stage progress, season history,
    /// calculator provenance, per-crop RNG state, versioned state payload and version. <see cref="StatePayload"/>
    /// and <see cref="SeasonRecords"/> are defensive copies and equality is content based.
    /// </summary>
    public sealed record CropState(
        StableId CropId,
        ObjectRef Plot,
        DefinitionRef CropDefinition,
        string GrowthStageId,
        long StageProgressTicks,
        long SownTick,
        string CalendarKey,
        string LastProcessedSeasonKey,
        long LastProcessedSeasonOrdinal,
        Fixed64 Quality,
        string LastQualityCalculatorId,
        int LastQualityCalculatorVersion,
        string LastQualityExplanationCode,
        RngStateDto RngState,
        SchemaId StateSchema,
        int StateSchemaVersion,
        ReadOnlyMemory<byte> StatePayload,
        IReadOnlyList<CropSeasonProcessingRecord> SeasonRecords,
        long Version)
    {
        private readonly ReadOnlyMemory<byte> _statePayload = CopyPayload(StatePayload);
        private readonly IReadOnlyList<CropSeasonProcessingRecord> _seasonRecords = CopyRecords(SeasonRecords);

        /// <summary>Defensive copy of the schema-versioned canonical state payload.</summary>
        public ReadOnlyMemory<byte> StatePayload
        {
            get => CopyPayload(_statePayload);
            init => _statePayload = CopyPayload(value);
        }

        /// <summary>Defensive read-only view of processed season history.</summary>
        public IReadOnlyList<CropSeasonProcessingRecord> SeasonRecords
        {
            get => _seasonRecords;
            init => _seasonRecords = CopyRecords(value);
        }

        /// <summary>Projects this authoritative state to the API-DOMAIN-005 query contract.</summary>
        public CropInstance ToInstance()
            => new(
                CropId,
                Plot,
                CropDefinition,
                GrowthStageId,
                CalendarKey,
                LastProcessedSeasonKey,
                LastProcessedSeasonOrdinal,
                Quality,
                Version);

        public bool Equals(CropState? other)
        {
            if (other is null)
            {
                return false;
            }

            if (CropId != other.CropId ||
                Plot != other.Plot ||
                CropDefinition != other.CropDefinition ||
                !string.Equals(GrowthStageId, other.GrowthStageId, StringComparison.Ordinal) ||
                StageProgressTicks != other.StageProgressTicks ||
                SownTick != other.SownTick ||
                !string.Equals(CalendarKey, other.CalendarKey, StringComparison.Ordinal) ||
                !string.Equals(LastProcessedSeasonKey, other.LastProcessedSeasonKey, StringComparison.Ordinal) ||
                LastProcessedSeasonOrdinal != other.LastProcessedSeasonOrdinal ||
                Quality != other.Quality ||
                !string.Equals(LastQualityCalculatorId, other.LastQualityCalculatorId, StringComparison.Ordinal) ||
                LastQualityCalculatorVersion != other.LastQualityCalculatorVersion ||
                !string.Equals(LastQualityExplanationCode, other.LastQualityExplanationCode, StringComparison.Ordinal) ||
                !Equals(RngState, other.RngState) ||
                StateSchema != other.StateSchema ||
                StateSchemaVersion != other.StateSchemaVersion ||
                Version != other.Version ||
                _seasonRecords.Count != other._seasonRecords.Count ||
                !_statePayload.Span.SequenceEqual(other._statePayload.Span))
            {
                return false;
            }

            for (int index = 0; index < _seasonRecords.Count; index++)
            {
                if (!Equals(_seasonRecords[index], other._seasonRecords[index]))
                {
                    return false;
                }
            }

            return true;
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(CropId);
            hash.Add(Plot);
            hash.Add(CropDefinition);
            hash.Add(GrowthStageId, StringComparer.Ordinal);
            hash.Add(StageProgressTicks);
            hash.Add(SownTick);
            hash.Add(CalendarKey, StringComparer.Ordinal);
            hash.Add(LastProcessedSeasonKey, StringComparer.Ordinal);
            hash.Add(LastProcessedSeasonOrdinal);
            hash.Add(Quality);
            hash.Add(LastQualityCalculatorId, StringComparer.Ordinal);
            hash.Add(LastQualityCalculatorVersion);
            hash.Add(LastQualityExplanationCode, StringComparer.Ordinal);
            hash.Add(RngState);
            hash.Add(StateSchema);
            hash.Add(StateSchemaVersion);
            hash.Add(Version);
            hash.Add(_seasonRecords.Count);
            foreach (CropSeasonProcessingRecord record in _seasonRecords)
            {
                hash.Add(record);
            }

            hash.Add(_statePayload.Length);
            return hash.ToHashCode();
        }

        private static ReadOnlyMemory<byte> CopyPayload(ReadOnlyMemory<byte> payload)
            => payload.IsEmpty
                ? ReadOnlyMemory<byte>.Empty
                : new ReadOnlyMemory<byte>(payload.ToArray());

        private static IReadOnlyList<CropSeasonProcessingRecord> CopyRecords(
            IReadOnlyList<CropSeasonProcessingRecord>? records)
        {
            if (records is null || records.Count == 0)
            {
                return Array.Empty<CropSeasonProcessingRecord>();
            }

            CropSeasonProcessingRecord[] copy = new CropSeasonProcessingRecord[records.Count];
            for (int index = 0; index < records.Count; index++)
            {
                copy[index] = records[index];
            }

            return Array.AsReadOnly(copy);
        }
    }

    internal static class CropStateValidator
    {
        internal static Result<Unit> ValidateStructure(CropState? state)
        {
            if (state is null)
            {
                return Failure(ErrorCode.InvalidArgument, CropErrorReasons.CropInvalidState, "Crop state is null.");
            }

            if (state.CropId.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop state identifier is empty.");
            }

            Result<Unit> plotReference = AgricultureContractValidation.ValidatePlotReference(
                state.Plot,
                "Crop plot reference");
            if (!plotReference.IsSuccess)
            {
                return plotReference;
            }

            Result<Unit> definitionReference = CropDefinitionValidator.ValidateDefinitionReference(
                state.CropDefinition,
                "Crop state definition reference");
            if (!definitionReference.IsSuccess)
            {
                return definitionReference;
            }

            if (!AgricultureContractValidation.IsValidMetadataText(state.GrowthStageId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidGrowthStage,
                    "Crop state growth stage identifier is empty or invalid.");
            }

            if (state.StageProgressTicks < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    $"Crop stage progress ticks must be non-negative, got {state.StageProgressTicks}.");
            }

            if (state.SownTick < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    $"Crop sown tick must be non-negative, got {state.SownTick}.");
            }

            if (!CropContractValidation.IsValidStableKey(state.CalendarKey))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "Crop calendar key is empty or invalid.");
            }

            if (state.StateSchema != CropStateContract.Schema ||
                state.StateSchemaVersion != CropStateContract.SchemaVersion ||
                !CropContractValidation.IsValidSchemaId(state.StateSchema))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidStateSchema,
                    $"Crop state schema '{state.StateSchema.Value}' version {state.StateSchemaVersion} is not supported.");
            }

            if (state.Quality.Raw < 0 || state.Quality.Raw > Fixed64.One.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropQualityOutOfRange,
                    "Crop state quality must lie in [0, 1].");
            }

            if (state.Version < 1)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    $"Crop version must be positive, got {state.Version}.");
            }

            Result<Unit> rngResult = ValidateRngState(state.RngState);
            if (!rngResult.IsSuccess)
            {
                return rngResult;
            }

            if (state.LastProcessedSeasonOrdinal < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonOrdinal,
                    "LastProcessedSeasonOrdinal must be non-negative.");
            }

            if (state.LastProcessedSeasonOrdinal == 0)
            {
                if (!string.IsNullOrEmpty(state.LastProcessedSeasonKey) ||
                    !string.IsNullOrEmpty(state.LastQualityCalculatorId) ||
                    state.LastQualityCalculatorVersion != 0 ||
                    !string.IsNullOrEmpty(state.LastQualityExplanationCode))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Unprocessed crop state must not carry season or quality provenance.");
                }
            }
            else
            {
                if (!CropContractValidation.IsValidStableKey(state.LastProcessedSeasonKey))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidSeasonKey,
                        "LastProcessedSeasonKey is empty or invalid.");
                }

                Result<Unit> provenance = ValidateProvenance(
                    state.LastQualityCalculatorId,
                    state.LastQualityCalculatorVersion,
                    state.LastQualityExplanationCode,
                    "Crop state quality provenance");
                if (!provenance.IsSuccess)
                {
                    return provenance;
                }
            }

            if (state.SeasonRecords is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop season records list is null.");
            }

            string? previousSeasonKey = null;
            long previousOrdinal = 0;
            long previousResultingVersion = 0;
            foreach (CropSeasonProcessingRecord? record in state.SeasonRecords)
            {
                if (record is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Crop season record is null.");
                }

                Result<Unit> recordValidation = ValidateSeasonRecord(record, state.CalendarKey);
                if (!recordValidation.IsSuccess)
                {
                    return recordValidation;
                }

                if (record.SeasonOrdinal <= previousOrdinal)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Crop season records are not in strictly increasing ordinal order.");
                }

                if (record.ResultingVersion <= previousResultingVersion || record.ResultingVersion > state.Version)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Crop season record resulting version is inconsistent with crop version history.");
                }

                previousSeasonKey = record.SeasonKey;
                previousOrdinal = record.SeasonOrdinal;
                previousResultingVersion = record.ResultingVersion;
            }

            if (state.SeasonRecords.Count == 0)
            {
                if (state.LastProcessedSeasonOrdinal != 0 || previousSeasonKey is not null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Crop without season records must have no processed season.");
                }
            }
            else
            {
                CropSeasonProcessingRecord last = state.SeasonRecords[state.SeasonRecords.Count - 1];
                if (state.LastProcessedSeasonOrdinal != last.SeasonOrdinal ||
                    !string.Equals(state.LastProcessedSeasonKey, last.SeasonKey, StringComparison.Ordinal) ||
                    state.Quality != last.Quality ||
                    !string.Equals(state.LastQualityCalculatorId, last.CalculatorId, StringComparison.Ordinal) ||
                    state.LastQualityCalculatorVersion != last.CalculatorVersion ||
                    !string.Equals(state.LastQualityExplanationCode, last.ExplanationCode, StringComparison.Ordinal))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Crop last processed season fields do not match the final season record.");
                }
            }

            Result<byte[]> encoded = CropStatePayloadCodec.Encode(state);
            if (!encoded.IsSuccess)
            {
                return Result<Unit>.Failure(encoded.Error);
            }

            if (!state.StatePayload.Span.SequenceEqual(encoded.Value))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidStatePayload,
                    "Crop state payload does not match its canonical encoding.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> Validate(CropState? state, CropDefinition? definition)
        {
            if (definition is null)
            {
                return Failure(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.NullDefinition,
                    "Crop definition is null.");
            }

            Result<Unit> definitionValidation = definition.Validate();
            if (!definitionValidation.IsSuccess)
            {
                return definitionValidation;
            }

            Result<Unit> structure = ValidateStructure(state);
            if (!structure.IsSuccess)
            {
                return structure;
            }

            CropState valid = state!;
            if (valid.CropDefinition != definition.Definition)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropDefinitionContentMismatch,
                    "Crop state definition reference does not match the supplied definition.");
            }

            if (!TryFindStage(definition, valid.GrowthStageId, out int stageIndex))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidGrowthStage,
                    $"Crop growth stage '{valid.GrowthStageId}' is not declared by the definition.");
            }

            CropStageDefinition stage = definition.Stages[stageIndex];
            if (stageIndex == definition.Stages.Count - 1)
            {
                if (valid.StageProgressTicks != 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropInvalidState,
                        "Final growth stage must have zero stage progress ticks.");
                }
            }
            else if (valid.StageProgressTicks >= stage.RequiredTicksToNext)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Stage progress ticks must be below the stage RequiredTicksToNext.");
            }

            if (valid.Quality.Raw < definition.MinimumQuality.Raw ||
                valid.Quality.Raw > definition.MaximumQuality.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropQualityOutOfRange,
                    "Crop quality lies outside the definition bounds.");
            }

            if (valid.SeasonRecords.Count == 0 && valid.Quality != definition.BaseQuality)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Unprocessed crop quality must equal the definition base quality.");
            }

            if (valid.LastQualityCalculatorId.Length > 0 &&
                (!string.Equals(valid.LastQualityCalculatorId, definition.QualityCalculatorId, StringComparison.Ordinal) ||
                 valid.LastQualityCalculatorVersion != definition.QualityCalculatorVersion))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropQualityCalculatorMismatch,
                    "Crop state quality calculator provenance does not match the definition.");
            }

            foreach (CropSeasonProcessingRecord record in valid.SeasonRecords)
            {
                if (!string.Equals(record.CalculatorId, definition.QualityCalculatorId, StringComparison.Ordinal) ||
                    record.CalculatorVersion != definition.QualityCalculatorVersion)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropQualityCalculatorMismatch,
                        "Crop season record calculator provenance does not match the definition.");
                }

                if (record.Quality.Raw < definition.MinimumQuality.Raw ||
                    record.Quality.Raw > definition.MaximumQuality.Raw)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        CropErrorReasons.CropQualityOutOfRange,
                        "Crop season record quality lies outside the definition bounds.");
                }
            }

            if (!Equals(valid.RngState.AlgorithmId, definition.Rng.AlgorithmId) ||
                valid.RngState.AlgorithmVersion != definition.Rng.AlgorithmVersion ||
                !Equals(valid.RngState.SeedDerivationId, definition.Rng.SeedDerivationId) ||
                valid.RngState.SeedDerivationVersion != definition.Rng.SeedDerivationVersion)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropRngStateInvalid,
                    "Crop RNG state does not match the definition RNG policy.");
            }

            if (valid.StateSchema != definition.StateSchema ||
                valid.StateSchemaVersion != definition.StateSchemaVersion)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidStateSchema,
                    "Crop state schema does not match the definition state schema.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static bool TryFindStage(CropDefinition definition, string stageId, out int index)
        {
            for (int candidate = 0; candidate < definition.Stages.Count; candidate++)
            {
                if (string.Equals(definition.Stages[candidate].StageId, stageId, StringComparison.Ordinal))
                {
                    index = candidate;
                    return true;
                }
            }

            index = -1;
            return false;
        }

        internal static Result<Unit> ValidateRngState(RngStateDto? state)
        {
            if (state is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropRngStateInvalid,
                    "Crop RNG state is null.");
            }

            if (string.IsNullOrWhiteSpace(state.AlgorithmId) ||
                state.AlgorithmVersion <= 0 ||
                string.IsNullOrWhiteSpace(state.SeedDerivationId) ||
                state.SeedDerivationVersion <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropRngStateInvalid,
                    "Crop RNG state algorithm metadata is missing or invalid.");
            }

            if ((state.S0 | state.S1 | state.S2 | state.S3) == 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropRngStateInvalid,
                    "Crop RNG state words cannot all be zero.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateSeasonRecord(CropSeasonProcessingRecord record, string cropCalendarKey)
        {
            if (!CropContractValidation.IsValidStableKey(record.CalendarKey))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "Crop season record calendar key is empty or invalid.");
            }

            if (!string.Equals(record.CalendarKey, cropCalendarKey, StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "Crop season record calendar key does not match the crop calendar key.");
            }

            if (!CropContractValidation.IsValidStableKey(record.SeasonKey))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonKey,
                    "Crop season record season key is empty or invalid.");
            }

            if (record.SeasonOrdinal <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidSeasonOrdinal,
                    "Crop season record ordinal must be positive.");
            }

            if (record.ProcessedTick < 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop season record processed tick must be non-negative.");
            }

            if (record.Quality.Raw < 0 || record.Quality.Raw > Fixed64.One.Raw)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropQualityOutOfRange,
                    "Crop season record quality must lie in [0, 1].");
            }

            Result<Unit> provenance = ValidateProvenance(
                record.CalculatorId,
                record.CalculatorVersion,
                record.ExplanationCode,
                "Crop season record provenance");
            if (!provenance.IsSuccess)
            {
                return provenance;
            }

            if (record.ResultingVersion < 1)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop season record resulting version must be positive.");
            }

            if (record.Causality is { } causality && causality.Value.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    "Crop season record causality is present but empty.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateProvenance(
            string? calculatorId,
            int calculatorVersion,
            string? explanationCode,
            string description)
        {
            if (!AgricultureContractValidation.IsValidMetadataText(calculatorId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidCalculatorId,
                    $"{description} calculator identifier is empty or invalid.");
            }

            if (calculatorVersion <= 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.InvalidCalculatorVersion,
                    $"{description} calculator version must be positive.");
            }

            if (!AgricultureContractValidation.IsValidMetadataText(explanationCode))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    CropErrorReasons.CropInvalidState,
                    $"{description} explanation code is empty or invalid.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> Failure(ErrorCode code, string message, string detail)
            => Result<Unit>.Failure(new GsrError(code, message, detail));
    }

    /// <summary>
    /// Deterministic little-endian v1 codec for the canonical crop state payload. The payload contains every
    /// authoritative field except <see cref="CropState.StatePayload"/> itself; decoding reconstructs a validated
    /// state and rejects truncation, trailing bytes, unknown schema/version, invalid identities and non-canonical
    /// payloads with explicit Results.
    /// </summary>
    public static class CropStatePayloadCodec
    {
        private const uint Magic = 0x47534331U;

        /// <summary>Encodes the authoritative fields of one crop state into canonical payload bytes.</summary>
        public static Result<byte[]> Encode(CropState? state)
        {
            if (state is null)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    CropErrorReasons.CropInvalidState,
                    "Crop state is null."));
            }

            if (state.RngState is null)
            {
                return Failure(CropErrorReasons.CropRngStateInvalid, "Crop RNG state is null.");
            }

            try
            {
                AgricultureBinaryWriter writer = new();
                writer.WriteUInt32(Magic);
                writer.WriteString(state.StateSchema.Value);
                writer.WriteInt32(state.StateSchemaVersion);
                AgricultureBinaryFields.WriteStableId(writer, state.CropId);
                AgricultureBinaryFields.WriteObjectRef(writer, state.Plot);
                WriteDefinitionRef(writer, state.CropDefinition);
                writer.WriteString(state.GrowthStageId);
                writer.WriteInt64(state.StageProgressTicks);
                writer.WriteInt64(state.SownTick);
                writer.WriteString(state.CalendarKey);
                writer.WriteString(state.LastProcessedSeasonKey);
                writer.WriteInt64(state.LastProcessedSeasonOrdinal);
                writer.WriteInt64(state.Quality.Raw);
                writer.WriteString(state.LastQualityCalculatorId);
                writer.WriteInt32(state.LastQualityCalculatorVersion);
                writer.WriteString(state.LastQualityExplanationCode);
                WriteRngState(writer, state.RngState);
                writer.WriteInt32(state.SeasonRecords.Count);
                foreach (CropSeasonProcessingRecord? record in state.SeasonRecords)
                {
                    if (record is null)
                    {
                        throw new AgricultureBinaryFormatException("Crop season record is null.");
                    }

                    WriteSeasonRecord(writer, record);
                }

                writer.WriteInt64(state.Version);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Failure(CropErrorReasons.CropInvalidStatePayload, exception.Message);
            }
        }

        /// <summary>Decodes and validates a canonical crop state payload.</summary>
        public static Result<CropState> Decode(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                uint magic = reader.ReadUInt32();
                if (magic != Magic)
                {
                    throw new AgricultureBinaryFormatException("Crop state payload magic does not match.");
                }

                string schemaValue = reader.ReadString();
                int schemaVersion = reader.ReadInt32();
                if (!string.Equals(schemaValue, CropStateContract.SchemaIdValue, StringComparison.Ordinal) ||
                    schemaVersion != CropStateContract.SchemaVersion)
                {
                    return Result<CropState>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        CropErrorReasons.InvalidStateSchema,
                        $"Crop state schema '{schemaValue}' version {schemaVersion} is not supported."));
                }

                StableId cropId = AgricultureBinaryFields.ReadStableId(reader);
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                DefinitionRef definition = ReadDefinitionRef(reader);
                string growthStageId = reader.ReadString();
                long stageProgress = reader.ReadInt64();
                long sownTick = reader.ReadInt64();
                string calendarKey = reader.ReadString();
                string lastSeasonKey = reader.ReadString();
                long lastSeasonOrdinal = reader.ReadInt64();
                Fixed64 quality = new(reader.ReadInt64());
                string calculatorId = reader.ReadString();
                int calculatorVersion = reader.ReadInt32();
                string explanationCode = reader.ReadString();
                RngStateDto rngState = ReadRngState(reader);
                int recordCount = ReadCount(reader, "crop season records");
                CropSeasonProcessingRecord[] records = new CropSeasonProcessingRecord[recordCount];
                for (int index = 0; index < recordCount; index++)
                {
                    records[index] = ReadSeasonRecord(reader);
                }

                long version = reader.ReadInt64();
                reader.EnsureEnd();
                CropState state = new(
                    cropId,
                    plot,
                    definition,
                    growthStageId,
                    stageProgress,
                    sownTick,
                    calendarKey,
                    lastSeasonKey,
                    lastSeasonOrdinal,
                    quality,
                    calculatorId,
                    calculatorVersion,
                    explanationCode,
                    rngState,
                    new SchemaId(schemaValue),
                    schemaVersion,
                    new ReadOnlyMemory<byte>(payload.ToArray()),
                    Array.AsReadOnly(records),
                    version);
                Result<Unit> validation = CropStateValidator.ValidateStructure(state);
                if (!validation.IsSuccess)
                {
                    return Result<CropState>.Failure(new GsrError(
                        validation.Error.Code == ErrorCode.None ? ErrorCode.ValidationFailed : validation.Error.Code,
                        validation.Error.Message,
                        validation.Error.Detail));
                }

                return Result<CropState>.Success(state);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<CropState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    CropErrorReasons.CropInvalidStatePayload,
                    exception.Message));
            }
        }

        internal static void WriteDefinitionRef(AgricultureBinaryWriter writer, DefinitionRef reference)
        {
            writer.WriteString(reference.Id.Namespace);
            writer.WriteString(reference.Id.Name);
            writer.WriteInt32(reference.Version.Major);
            writer.WriteInt32(reference.Version.Minor);
            writer.WriteInt32(reference.Version.Patch);
            writer.WriteString(reference.ContentHash ?? string.Empty);
        }

        internal static DefinitionRef ReadDefinitionRef(AgricultureBinaryReader reader)
        {
            string ns = reader.ReadString();
            string name = reader.ReadString();
            int major = reader.ReadInt32();
            int minor = reader.ReadInt32();
            int patch = reader.ReadInt32();
            string hash = reader.ReadString();
            Result<DefinitionId> id = DefinitionId.Create(ns, name);
            if (!id.IsSuccess && !(ns.Length == 0 && name.Length == 0))
            {
                throw new AgricultureBinaryFormatException($"DefinitionId '{ns}:{name}' is invalid.");
            }

            return new DefinitionRef(id.IsSuccess ? id.Value : default, new DefinitionVersion(major, minor, patch), hash);
        }

        internal static void WriteRngState(AgricultureBinaryWriter writer, RngStateDto state)
        {
            writer.WriteString(state.AlgorithmId);
            writer.WriteInt32(state.AlgorithmVersion);
            writer.WriteString(state.SeedDerivationId);
            writer.WriteInt32(state.SeedDerivationVersion);
            writer.WriteUInt64(state.S0);
            writer.WriteUInt64(state.S1);
            writer.WriteUInt64(state.S2);
            writer.WriteUInt64(state.S3);
            writer.WriteUInt64(state.DrawCount);
        }

        internal static RngStateDto ReadRngState(AgricultureBinaryReader reader)
        {
            return new RngStateDto(
                reader.ReadString(),
                reader.ReadInt32(),
                reader.ReadString(),
                reader.ReadInt32(),
                reader.ReadUInt64(),
                reader.ReadUInt64(),
                reader.ReadUInt64(),
                reader.ReadUInt64(),
                reader.ReadUInt64());
        }

        internal static void WriteSeasonRecord(AgricultureBinaryWriter writer, CropSeasonProcessingRecord record)
        {
            writer.WriteString(record.CalendarKey);
            writer.WriteString(record.SeasonKey);
            writer.WriteInt64(record.SeasonOrdinal);
            writer.WriteInt64(record.ProcessedTick);
            writer.WriteInt64(record.Quality.Raw);
            writer.WriteString(record.CalculatorId);
            writer.WriteInt32(record.CalculatorVersion);
            writer.WriteString(record.ExplanationCode);
            writer.WriteInt64(record.ResultingVersion);
            writer.WriteBool(record.Causality.HasValue);
            if (record.Causality.HasValue)
            {
                AgricultureBinaryFields.WriteStableId(writer, record.Causality.Value.Value);
            }
        }

        internal static CropSeasonProcessingRecord ReadSeasonRecord(AgricultureBinaryReader reader)
        {
            string calendarKey = reader.ReadString();
            string seasonKey = reader.ReadString();
            long seasonOrdinal = reader.ReadInt64();
            long processedTick = reader.ReadInt64();
            Fixed64 quality = new(reader.ReadInt64());
            string calculatorId = reader.ReadString();
            int calculatorVersion = reader.ReadInt32();
            string explanationCode = reader.ReadString();
            long resultingVersion = reader.ReadInt64();
            CausalityId? causality = null;
            if (reader.ReadBool())
            {
                causality = new CausalityId(AgricultureBinaryFields.ReadStableId(reader));
            }

            return new CropSeasonProcessingRecord(
                calendarKey,
                seasonKey,
                seasonOrdinal,
                processedTick,
                quality,
                calculatorId,
                calculatorVersion,
                explanationCode,
                resultingVersion,
                causality);
        }

        internal static int ReadCount(AgricultureBinaryReader reader, string description)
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

        private static Result<byte[]> Failure(string message, string detail)
            => Result<byte[]>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));
    }

    /// <summary>Sowing command that creates one crop on a registered non-retired plot.</summary>
    public sealed record SowCropCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        StableId CropId,
        ObjectRef Plot,
        DefinitionRef CropDefinition,
        string CalendarKey,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality) : ICommand;

    /// <summary>Stable command schema identities created by AGRI-002 crop contracts.</summary>
    public static class CropCommandSchemas
    {
        public static SchemaId SowCrop { get; } = new("gsr.agriculture.sow-crop");

        public const int SowCropVersion = 1;
    }

    /// <summary>
    /// Persisted idempotency record for one accepted crop command (sow or process season). Unused request fields
    /// carry their default value according to the command schema; the complete original result event intents are
    /// explicit data. No runtime handles, delegates or wall-clock values are stored.
    /// </summary>
    public sealed record CropCommandIdempotencyRecord(
        CommandId CommandId,
        SchemaId Schema,
        int SchemaVersion,
        IdempotencyKey IdempotencyKey,
        CausalityId Causality,
        StableId CropId,
        ObjectRef Plot,
        DefinitionRef CropDefinition,
        string CalendarKey,
        string SeasonKey,
        long SeasonOrdinal,
        CommandResult Result);

    /// <summary>
    /// Persisted idempotency record for one direct <c>CommitCropQuality</c> operation keyed by IdempotencyKey.
    /// </summary>
    public sealed record CropQualityIdempotencyRecord(
        IdempotencyKey IdempotencyKey,
        StableId CropId,
        long ExpectedVersion,
        CropQualityResult Result,
        string CalendarKey,
        string ProcessedSeasonKey,
        long SeasonOrdinal);

    /// <summary>Committed fact: a crop advanced to a new growth stage.</summary>
    public sealed record CropStageChanged(
        StableId CropId,
        ObjectRef Plot,
        string PreviousStageId,
        string GrowthStageId,
        long NewVersion) : IGameEvent
    {
        public EventTypeId TypeId => new(CropEventSchemas.StageChangedEventTypeIdValue);
    }

    /// <summary>Committed fact: a crop season quality was evaluated and committed with provenance.</summary>
    public sealed record CropQualityCommitted(
        StableId CropId,
        ObjectRef Plot,
        string CalendarKey,
        string SeasonKey,
        long SeasonOrdinal,
        Fixed64 Quality,
        string CalculatorId,
        int CalculatorVersion,
        string ExplanationCode,
        long NewVersion) : IGameEvent
    {
        public EventTypeId TypeId => new(CropEventSchemas.QualityCommittedEventTypeIdValue);
    }

    /// <summary>Committed fact: one crop season has been processed at most once.</summary>
    public sealed record CropSeasonProcessed(
        StableId CropId,
        ObjectRef Plot,
        string CalendarKey,
        string SeasonKey,
        long SeasonOrdinal,
        long NewVersion) : IGameEvent
    {
        public EventTypeId TypeId => new(CropEventSchemas.SeasonProcessedEventTypeIdValue);
    }

    /// <summary>Stable event type, payload schema and version identities for crop events.</summary>
    public static class CropEventSchemas
    {
        public const string StageChangedEventTypeIdValue = "gsr.agriculture.crop-stage-changed";
        public const string QualityCommittedEventTypeIdValue = "gsr.agriculture.crop-quality-committed";
        public const string SeasonProcessedEventTypeIdValue = "gsr.agriculture.crop-season-processed";
        public const int SchemaVersion = 1;

        public static SchemaId CropStageChanged { get; } = new(StageChangedEventTypeIdValue);

        public static SchemaId CropQualityCommitted { get; } = new(QualityCommittedEventTypeIdValue);

        public static SchemaId CropSeasonProcessed { get; } = new(SeasonProcessedEventTypeIdValue);
    }

    /// <summary>
    /// Deterministic little-endian v1 payload codec for crop domain events. Every encoder validates typed fields
    /// before writing; every decoder rejects malformed, truncated, trailing or out-of-range payloads with explicit
    /// Results.
    /// </summary>
    public static class CropEventPayloadCodec
    {
        public static Result<byte[]> Encode(CropStageChanged? gameEvent)
        {
            if (gameEvent is null)
            {
                return Failure(CropErrorReasons.CropInvalidEventPayload, "CropStageChanged event is null.");
            }

            if (!ValidateCommon(gameEvent.CropId, gameEvent.Plot, gameEvent.NewVersion, out Result<byte[]> failure))
            {
                return failure;
            }

            if (!AgricultureContractValidation.IsValidMetadataText(gameEvent.PreviousStageId) ||
                !AgricultureContractValidation.IsValidMetadataText(gameEvent.GrowthStageId))
            {
                return Failure(
                    CropErrorReasons.CropInvalidEventPayload,
                    "CropStageChanged stage identifiers are empty or invalid.");
            }

            try
            {
                AgricultureBinaryWriter writer = new();
                AgricultureBinaryFields.WriteStableId(writer, gameEvent.CropId);
                AgricultureBinaryFields.WriteObjectRef(writer, gameEvent.Plot);
                writer.WriteString(gameEvent.PreviousStageId);
                writer.WriteString(gameEvent.GrowthStageId);
                writer.WriteInt64(gameEvent.NewVersion);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Failure(CropErrorReasons.CropInvalidEventPayload, exception.Message);
            }
        }

        public static Result<byte[]> Encode(CropQualityCommitted? gameEvent)
        {
            if (gameEvent is null)
            {
                return Failure(CropErrorReasons.CropInvalidEventPayload, "CropQualityCommitted event is null.");
            }

            if (!ValidateCommon(gameEvent.CropId, gameEvent.Plot, gameEvent.NewVersion, out Result<byte[]> failure))
            {
                return failure;
            }

            if (!CropContractValidation.IsValidStableKey(gameEvent.CalendarKey) ||
                !CropContractValidation.IsValidStableKey(gameEvent.SeasonKey) ||
                gameEvent.SeasonOrdinal <= 0)
            {
                return Failure(
                    CropErrorReasons.CropInvalidEventPayload,
                    "CropQualityCommitted season identity is empty or invalid.");
            }

            if (gameEvent.Quality.Raw < 0 || gameEvent.Quality.Raw > Fixed64.One.Raw)
            {
                return Failure(
                    CropErrorReasons.CropInvalidEventPayload,
                    "CropQualityCommitted quality must lie in [0, 1].");
            }

            if (!AgricultureContractValidation.IsValidMetadataText(gameEvent.CalculatorId) ||
                gameEvent.CalculatorVersion <= 0 ||
                !AgricultureContractValidation.IsValidMetadataText(gameEvent.ExplanationCode))
            {
                return Failure(
                    CropErrorReasons.CropInvalidEventPayload,
                    "CropQualityCommitted calculator provenance is empty or invalid.");
            }

            try
            {
                AgricultureBinaryWriter writer = new();
                AgricultureBinaryFields.WriteStableId(writer, gameEvent.CropId);
                AgricultureBinaryFields.WriteObjectRef(writer, gameEvent.Plot);
                writer.WriteString(gameEvent.CalendarKey);
                writer.WriteString(gameEvent.SeasonKey);
                writer.WriteInt64(gameEvent.SeasonOrdinal);
                writer.WriteInt64(gameEvent.Quality.Raw);
                writer.WriteString(gameEvent.CalculatorId);
                writer.WriteInt32(gameEvent.CalculatorVersion);
                writer.WriteString(gameEvent.ExplanationCode);
                writer.WriteInt64(gameEvent.NewVersion);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Failure(CropErrorReasons.CropInvalidEventPayload, exception.Message);
            }
        }

        public static Result<byte[]> Encode(CropSeasonProcessed? gameEvent)
        {
            if (gameEvent is null)
            {
                return Failure(CropErrorReasons.CropInvalidEventPayload, "CropSeasonProcessed event is null.");
            }

            if (!ValidateCommon(gameEvent.CropId, gameEvent.Plot, gameEvent.NewVersion, out Result<byte[]> failure))
            {
                return failure;
            }

            if (!CropContractValidation.IsValidStableKey(gameEvent.CalendarKey) ||
                !CropContractValidation.IsValidStableKey(gameEvent.SeasonKey) ||
                gameEvent.SeasonOrdinal <= 0)
            {
                return Failure(
                    CropErrorReasons.CropInvalidEventPayload,
                    "CropSeasonProcessed season identity is empty or invalid.");
            }

            try
            {
                AgricultureBinaryWriter writer = new();
                AgricultureBinaryFields.WriteStableId(writer, gameEvent.CropId);
                AgricultureBinaryFields.WriteObjectRef(writer, gameEvent.Plot);
                writer.WriteString(gameEvent.CalendarKey);
                writer.WriteString(gameEvent.SeasonKey);
                writer.WriteInt64(gameEvent.SeasonOrdinal);
                writer.WriteInt64(gameEvent.NewVersion);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Failure(CropErrorReasons.CropInvalidEventPayload, exception.Message);
            }
        }

        public static Result<CropStageChanged> DecodeStageChanged(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                StableId cropId = AgricultureBinaryFields.ReadStableId(reader);
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                string previousStageId = reader.ReadString();
                string growthStageId = reader.ReadString();
                long newVersion = reader.ReadInt64();
                reader.EnsureEnd();
                CropStageChanged decoded = new(cropId, plot, previousStageId, growthStageId, newVersion);
                Result<byte[]> validation = Encode(decoded);
                if (!validation.IsSuccess)
                {
                    return Result<CropStageChanged>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        CropErrorReasons.CropInvalidEventPayload,
                        validation.Error.Detail ?? validation.Error.Message));
                }

                return Result<CropStageChanged>.Success(decoded);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<CropStageChanged>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    CropErrorReasons.CropInvalidEventPayload,
                    exception.Message));
            }
        }

        public static Result<CropQualityCommitted> DecodeQualityCommitted(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                StableId cropId = AgricultureBinaryFields.ReadStableId(reader);
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                string calendarKey = reader.ReadString();
                string seasonKey = reader.ReadString();
                long seasonOrdinal = reader.ReadInt64();
                Fixed64 quality = new(reader.ReadInt64());
                string calculatorId = reader.ReadString();
                int calculatorVersion = reader.ReadInt32();
                string explanationCode = reader.ReadString();
                long newVersion = reader.ReadInt64();
                reader.EnsureEnd();
                CropQualityCommitted decoded = new(
                    cropId,
                    plot,
                    calendarKey,
                    seasonKey,
                    seasonOrdinal,
                    quality,
                    calculatorId,
                    calculatorVersion,
                    explanationCode,
                    newVersion);
                Result<byte[]> validation = Encode(decoded);
                if (!validation.IsSuccess)
                {
                    return Result<CropQualityCommitted>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        CropErrorReasons.CropInvalidEventPayload,
                        validation.Error.Detail ?? validation.Error.Message));
                }

                return Result<CropQualityCommitted>.Success(decoded);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<CropQualityCommitted>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    CropErrorReasons.CropInvalidEventPayload,
                    exception.Message));
            }
        }

        public static Result<CropSeasonProcessed> DecodeSeasonProcessed(ReadOnlyMemory<byte> payload)
        {
            try
            {
                AgricultureBinaryReader reader = new(payload);
                StableId cropId = AgricultureBinaryFields.ReadStableId(reader);
                ObjectRef plot = AgricultureBinaryFields.ReadObjectRef(reader);
                string calendarKey = reader.ReadString();
                string seasonKey = reader.ReadString();
                long seasonOrdinal = reader.ReadInt64();
                long newVersion = reader.ReadInt64();
                reader.EnsureEnd();
                CropSeasonProcessed decoded = new(cropId, plot, calendarKey, seasonKey, seasonOrdinal, newVersion);
                Result<byte[]> validation = Encode(decoded);
                if (!validation.IsSuccess)
                {
                    return Result<CropSeasonProcessed>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        CropErrorReasons.CropInvalidEventPayload,
                        validation.Error.Detail ?? validation.Error.Message));
                }

                return Result<CropSeasonProcessed>.Success(decoded);
            }
            catch (AgricultureBinaryFormatException exception)
            {
                return Result<CropSeasonProcessed>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    CropErrorReasons.CropInvalidEventPayload,
                    exception.Message));
            }
        }

        private static bool ValidateCommon(
            StableId cropId,
            ObjectRef plot,
            long newVersion,
            out Result<byte[]> failure)
        {
            failure = default;
            if (cropId.IsEmpty)
            {
                failure = Failure(CropErrorReasons.CropInvalidEventPayload, "Crop event identifier is empty.");
                return false;
            }

            Result<Unit> plotReference = AgricultureContractValidation.ValidatePlotReference(
                plot,
                "Crop event plot reference");
            if (!plotReference.IsSuccess)
            {
                failure = Result<byte[]>.Failure(plotReference.Error);
                return false;
            }

            if (newVersion < 1)
            {
                failure = Failure(
                    CropErrorReasons.CropInvalidEventPayload,
                    $"Crop event version must be positive, got {newVersion}.");
                return false;
            }

            return true;
        }

        private static Result<byte[]> Failure(string message, string detail)
            => Result<byte[]>.Failure(new GsrError(ErrorCode.ValidationFailed, message, detail));
    }

    /// <summary>Typed payload reader for <see cref="CropStageChanged"/>.</summary>
    public sealed class CropStageChangedPayloadReader : IEventPayloadReader<CropStageChanged>
    {
        public Result<CropStageChanged> Read(ReadOnlyMemory<byte> payload)
            => CropEventPayloadCodec.DecodeStageChanged(payload);
    }

    /// <summary>Typed payload reader for <see cref="CropQualityCommitted"/>.</summary>
    public sealed class CropQualityCommittedPayloadReader : IEventPayloadReader<CropQualityCommitted>
    {
        public Result<CropQualityCommitted> Read(ReadOnlyMemory<byte> payload)
            => CropEventPayloadCodec.DecodeQualityCommitted(payload);
    }

    /// <summary>Typed payload reader for <see cref="CropSeasonProcessed"/>.</summary>
    public sealed class CropSeasonProcessedPayloadReader : IEventPayloadReader<CropSeasonProcessed>
    {
        public Result<CropSeasonProcessed> Read(ReadOnlyMemory<byte> payload)
            => CropEventPayloadCodec.DecodeSeasonProcessed(payload);
    }
}
