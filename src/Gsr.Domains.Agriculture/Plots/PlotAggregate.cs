using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Gsr.Spatial.Contracts;

namespace Gsr.Domains.Agriculture.Contracts
{
    /// <summary>Stable object-kind identifiers owned by the Agriculture domain.</summary>
    public static class AgricultureObjectKinds
    {
        /// <summary>Object kind of an agricultural plot; plot primary state is owned by the plot registry.</summary>
        public const string Plot = "gsr.agriculture.plot";
    }

    /// <summary>Lifecycle/ownership state of a plot. Values are persisted and must not be renumbered.</summary>
    public enum PlotLandState : byte
    {
        /// <summary>Plot is actively used as owned land and accepts amendments.</summary>
        Owned = 1,

        /// <summary>Plot is actively used as leased land and accepts amendments.</summary>
        Leased = 2,

        /// <summary>Plot is permanently retired; amendments are rejected with DomainRejected.</summary>
        Retired = 3,
    }

    /// <summary>
    /// Authoritative reference from a plot to its fertility cell. Coordinates are global int32 cell coordinates in
    /// the named field; chunk/local coordinates are derived with the field definition's floor-division rules.
    /// </summary>
    public readonly record struct PlotSoilCell(FieldId Field, int X, int Y, int Z)
    {
        /// <summary>
        /// Resolves this global cell coordinate into the exact chunk key and local cell coordinates used by the
        /// field store. The field definition must describe the same field identifier and a positive chunk edge.
        /// </summary>
        public Result<PlotCellAddress> Resolve(FieldDefinition? definition)
        {
            if (definition is null)
            {
                return Result<PlotCellAddress>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.NullFieldDefinition,
                    "Field definition is null."));
            }

            if (!Field.IsValid)
            {
                return Result<PlotCellAddress>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldId,
                    $"FieldId: '{Field.Value}'."));
            }

            if (!string.Equals(Field.Value, definition.Id.Value, StringComparison.Ordinal))
            {
                return Result<PlotCellAddress>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.FieldMismatch,
                    $"Plot soil cell field '{Field.Value}' does not match definition '{definition.Id.Value}'."));
            }

            int edgeLength = definition.ChunkEdgeLength;
            if (edgeLength <= 0)
            {
                return Result<PlotCellAddress>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldDefinition,
                    $"Field '{definition.Id.Value}' has invalid ChunkEdgeLength {edgeLength}."));
            }

            ComputeChunkAndLocal(X, edgeLength, out int chunkX, out int localX);
            ComputeChunkAndLocal(Y, edgeLength, out int chunkY, out int localY);
            ComputeChunkAndLocal(Z, edgeLength, out int chunkZ, out int localZ);
            FieldChunkKey chunk = new(definition.Id, chunkX, chunkY, chunkZ);
            return Result<PlotCellAddress>.Success(new PlotCellAddress(chunk, localX, localY, localZ));
        }

        private static void ComputeChunkAndLocal(int coordinate, int edgeLength, out int chunk, out int local)
        {
            int quotient = coordinate / edgeLength;
            int remainder = coordinate % edgeLength;
            if (remainder < 0)
            {
                quotient--;
                remainder += edgeLength;
            }

            chunk = quotient;
            local = remainder;
        }
    }

    /// <summary>Resolved field chunk and local cell coordinates of a plot soil cell.</summary>
    public readonly record struct PlotCellAddress(FieldChunkKey Chunk, int LocalX, int LocalY, int LocalZ);

    /// <summary>
    /// Immutable creation definition of one plot aggregate. <see cref="SoilCell"/> identifies the authoritative soil
    /// fertility cell in the field store; <see cref="SoilUnitId"/> declares the fertility unit of soil amendments
    /// and must match the registered fertility field's UnitId (no implicit conversion is ever performed).
    /// <see cref="Anchor"/> is optional spatial index metadata and never authoritative state.
    /// </summary>
    public sealed record PlotDefinition(
        ObjectRef Plot,
        ObjectRef? Owner,
        PlotLandState LandState,
        PlotSoilCell SoilCell,
        string SoilUnitId,
        SpatialAnchor? Anchor);

    /// <summary>Immutable persisted snapshot of one plot aggregate including its monotonic Version.</summary>
    public sealed record PlotSnapshot(
        ObjectRef Plot,
        ObjectRef? Owner,
        PlotLandState LandState,
        PlotSoilCell SoilCell,
        string SoilUnitId,
        SpatialAnchor? Anchor,
        long Version)
    {
        /// <summary>Stable persistent plot identifier (the StableId component of <see cref="Plot"/>).</summary>
        public StableId PlotId => Plot.Id;
    }

    /// <summary>Stable diagnostic reason identifiers used in <see cref="GsrError.Message"/>.</summary>
    public static class AgricultureErrorReasons
    {
        public const string InvalidCommand = "InvalidCommand";
        public const string EmptyCommandId = "EmptyCommandId";
        public const string EmptyIdempotencyKey = "EmptyIdempotencyKey";
        public const string EmptyCausality = "EmptyCausality";
        public const string EmptyWorld = "EmptyWorld";
        public const string InvalidTick = "InvalidTick";
        public const string EmptyIssuer = "EmptyIssuer";
        public const string PermissionDenied = "AgricultureCommitNotAuthorized";
        public const string CommandSchemaMismatch = "CommandSchemaMismatch";
        public const string InvalidPlotReference = "InvalidPlotReference";
        public const string InvalidPlotKind = "InvalidPlotKind";
        public const string PlotWorldMismatch = "PlotWorldMismatch";
        public const string InvalidSourceReference = "InvalidSourceReference";
        public const string SourceWorldMismatch = "SourceWorldMismatch";
        public const string PlotNotFound = "PlotNotFound";
        public const string PlotAlreadyRegistered = "PlotAlreadyRegistered";
        public const string PlotRetired = "PlotRetired";
        public const string PlotAlreadyRetired = "PlotAlreadyRetired";
        public const string PlotCannotStartRetired = "PlotCannotStartRetired";
        public const string PlotOwnerWorldMismatch = "PlotOwnerWorldMismatch";
        public const string PlotOwnerCannotBePlot = "PlotOwnerCannotBePlot";
        public const string InvalidLandState = "InvalidLandState";
        public const string InvalidSoilUnitId = "InvalidSoilUnitId";
        public const string InvalidSpatialAnchor = "InvalidSpatialAnchor";
        public const string InvalidExpectedVersion = "InvalidExpectedVersion";
        public const string InvalidVersion = "InvalidVersion";
        public const string ExpectedVersionMismatch = "ExpectedVersionMismatch";
        public const string VersionOverflow = "VersionOverflow";
        public const string IdempotencyConflict = "IdempotencyConflict";
        public const string ZeroAmendmentAmount = "ZeroAmendmentAmount";
        public const string InvalidFieldId = "InvalidFieldId";
        public const string InvalidFieldDefinition = "InvalidFieldDefinition";
        public const string FieldDefinitionMismatch = "FieldDefinitionMismatch";
        public const string FieldMismatch = "FieldMismatch";
        public const string UnitMismatch = "SoilUnitMismatch";
        public const string NullFieldDefinition = "NullFieldDefinition";
        public const string DuplicatePlot = "DuplicatePlot";
        public const string DuplicateSoilCell = "DuplicateSoilCell";
        public const string DuplicateThresholdId = "DuplicateThresholdId";
        public const string InvalidThresholdId = "InvalidThresholdId";
        public const string InvalidThresholdList = "InvalidThresholdList";
        public const string EmptyAmendments = "EmptyAmendments";
        public const string InvalidAmendmentItem = "InvalidAmendmentItem";
        public const string ValueOverflow = "FertilityValueOverflow";
        public const string ValueOutOfRange = "FertilityValueOutOfRange";
        public const string SequenceOverflow = "EventSequenceOverflow";
        public const string InvalidEventPayload = "InvalidEventPayload";
        public const string InvalidSnapshot = "InvalidAgricultureSnapshot";
        public const string SnapshotSchemaMismatch = "SnapshotSchemaMismatch";
        public const string SnapshotChecksumMismatch = "SnapshotChecksumMismatch";
        public const string SnapshotChunkMissing = "SnapshotChunkMissing";
        public const string SnapshotChunkInvalid = "SnapshotChunkInvalid";
        public const string SnapshotWorldMismatch = "SnapshotWorldMismatch";
        public const string SnapshotDuplicateIdentity = "SnapshotDuplicateIdentity";
        public const string SnapshotPlotOrderInvalid = "SnapshotPlotOrderInvalid";
        public const string SnapshotIdempotencyOrderInvalid = "SnapshotIdempotencyOrderInvalid";
        public const string SnapshotEventSequenceInvalid = "SnapshotEventSequenceInvalid";
        public const string SnapshotEventInvalid = "SnapshotEventInvalid";
        public const string SnapshotFieldStoreUnavailable = "SnapshotFieldStoreUnavailable";
        public const string MissingRestoreIdentity = "MissingRestoreIdentity";
        public const string RestoreStateInconsistent = "RestoreStateInconsistent";
    }

    internal static class AgricultureContractValidation
    {
        internal const int MaxMetadataLength = 128;
        internal const int MaxKeyLength = 256;
        internal const int MaxChunkEdgeLength = 128;

        internal static bool IsValidMetadataText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxMetadataLength)
            {
                return false;
            }

            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            foreach (char character in value)
            {
                if (char.IsControl(character) || char.IsSurrogate(character))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool IsValidKeyText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxKeyLength)
            {
                return false;
            }

            foreach (char character in value)
            {
                if (char.IsControl(character) || char.IsSurrogate(character))
                {
                    return false;
                }
            }

            return true;
        }

        internal static bool IsWellFormedReference(ObjectRef reference)
        {
            return !reference.World.IsEmpty &&
                !reference.Id.IsEmpty &&
                !string.IsNullOrWhiteSpace(reference.Kind.Value);
        }

        internal static Result<Unit> ValidatePlotReference(ObjectRef plot, string description)
        {
            if (!IsWellFormedReference(plot))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidPlotReference,
                    $"{description} has an empty identity part."));
            }

            if (!string.Equals(plot.Kind.Value, AgricultureObjectKinds.Plot, StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    AgricultureErrorReasons.InvalidPlotKind,
                    $"{description} kind '{plot.Kind.Value}' is not '{AgricultureObjectKinds.Plot}'."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidateObjectReference(ObjectRef reference, string description)
        {
            if (!IsWellFormedReference(reference))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSourceReference,
                    $"{description} has an empty identity part."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidatePlotDefinition(PlotDefinition? definition)
        {
            if (definition is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidCommand,
                    "Plot definition is null."));
            }

            Result<Unit> plotResult = ValidatePlotReference(definition.Plot, "Plot reference");
            if (!plotResult.IsSuccess)
            {
                return plotResult;
            }

            Result<Unit> common = ValidatePlotCommonFields(
                definition.Owner,
                definition.Plot,
                definition.SoilCell,
                definition.SoilUnitId,
                definition.Anchor);
            if (!common.IsSuccess)
            {
                return common;
            }

            if (definition.LandState == PlotLandState.Retired)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    AgricultureErrorReasons.PlotCannotStartRetired,
                    "A new plot cannot be registered in the Retired state."));
            }

            if (definition.LandState is not (PlotLandState.Owned or PlotLandState.Leased))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidLandState,
                    $"Plot land state value {(byte)definition.LandState} is not defined."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<Unit> ValidatePlotSnapshot(PlotSnapshot? snapshot)
        {
            if (snapshot is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Plot snapshot is null."));
            }

            Result<Unit> plotResult = ValidatePlotReference(snapshot.Plot, "Plot snapshot reference");
            if (!plotResult.IsSuccess)
            {
                return plotResult;
            }

            Result<Unit> common = ValidatePlotCommonFields(
                snapshot.Owner,
                snapshot.Plot,
                snapshot.SoilCell,
                snapshot.SoilUnitId,
                snapshot.Anchor);
            if (!common.IsSuccess)
            {
                return common;
            }

            if (snapshot.LandState is not (PlotLandState.Owned or PlotLandState.Leased or PlotLandState.Retired))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidLandState,
                    $"Plot land state value {(byte)snapshot.LandState} is not defined."));
            }

            if (snapshot.Version < 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidVersion,
                    $"Plot version {snapshot.Version} must be positive."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static int CompareObjectRefs(ObjectRef left, ObjectRef right)
        {
            int comparison = left.Id.CompareTo(right.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.World.CompareTo(right.World);
            if (comparison != 0)
            {
                return comparison;
            }

            return string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
        }

        internal static int ComparePlotSnapshots(PlotSnapshot left, PlotSnapshot right)
            => CompareObjectRefs(left.Plot, right.Plot);

        private static Result<Unit> ValidatePlotCommonFields(
            ObjectRef? owner,
            ObjectRef plot,
            PlotSoilCell soilCell,
            string soilUnitId,
            SpatialAnchor? anchor)
        {
            if (owner is { } ownerReference)
            {
                Result<Unit> ownerResult = ValidateObjectReference(ownerReference, "Plot owner reference");
                if (!ownerResult.IsSuccess)
                {
                    return ownerResult;
                }

                if (ownerReference.World != plot.World)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.WrongWorld,
                        AgricultureErrorReasons.PlotOwnerWorldMismatch,
                        "Plot owner belongs to a different world."));
                }

                if (ownerReference == plot)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DomainRejected,
                        AgricultureErrorReasons.PlotOwnerCannotBePlot,
                        "Plot owner cannot be the plot itself."));
                }
            }

            if (!soilCell.Field.IsValid)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidFieldId,
                    $"Plot soil cell FieldId '{soilCell.Field.Value}' is invalid."));
            }

            if (!IsValidMetadataText(soilUnitId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSoilUnitId,
                    "Plot soil unit identifier is empty or invalid."));
            }

            if (anchor is not null && !anchor.Frame.IsValid)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidSpatialAnchor,
                    $"Plot spatial anchor frame '{anchor.Frame.Value}' is invalid."));
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }
}

namespace Gsr.Domains.Agriculture.Runtime
{
    using Gsr.Domains.Agriculture.Contracts;

    /// <summary>
    /// Thread-safe strongly typed plot aggregate with private state. The aggregate owns identity, ownership, land
    /// lifecycle state, soil cell reference and the monotonic plot Version used for strict ExpectedVersion CAS.
    /// A newly created plot starts at version 1; every successful amendment or retirement increments it by one.
    /// Plot cells are never ECS entities and the aggregate never touches raw field storage.
    /// </summary>
    public sealed class PlotAggregate
    {
        private readonly object _sync = new();
        private PlotSnapshot _snapshot;

        private PlotAggregate(PlotSnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        /// <summary>Validates a plot definition and creates an aggregate at Version 1.</summary>
        public static Result<PlotAggregate> Create(PlotDefinition? definition)
        {
            Result<Unit> validation = AgricultureContractValidation.ValidatePlotDefinition(definition);
            if (!validation.IsSuccess)
            {
                return Result<PlotAggregate>.Failure(validation.Error);
            }

            PlotDefinition valid = definition!;
            PlotSnapshot snapshot = new(
                valid.Plot,
                valid.Owner,
                valid.LandState,
                valid.SoilCell,
                valid.SoilUnitId,
                valid.Anchor,
                1);
            return Result<PlotAggregate>.Success(new PlotAggregate(snapshot));
        }

        /// <summary>Plot identity reference.</summary>
        public ObjectRef Plot
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.Plot;
                }
            }
        }

        /// <summary>Stable persistent plot identifier (the StableId component of <see cref="Plot"/>).</summary>
        public StableId PlotId
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.Plot.Id;
                }
            }
        }

        /// <summary>Optional owning object reference.</summary>
        public ObjectRef? Owner
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.Owner;
                }
            }
        }

        /// <summary>Current plot land state.</summary>
        public PlotLandState LandState
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.LandState;
                }
            }
        }

        /// <summary>Authoritative soil fertility cell reference of this plot.</summary>
        public PlotSoilCell SoilCell
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.SoilCell;
                }
            }
        }

        /// <summary>Fertility unit declared by the plot.</summary>
        public string SoilUnitId
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.SoilUnitId;
                }
            }
        }

        /// <summary>Optional spatial index metadata.</summary>
        public SpatialAnchor? Anchor
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.Anchor;
                }
            }
        }

        /// <summary>Monotonic plot version starting at 1.</summary>
        public long Version
        {
            get
            {
                lock (_sync)
                {
                    return _snapshot.Version;
                }
            }
        }

        /// <summary>Returns an immutable copy of the current aggregate state.</summary>
        public PlotSnapshot Snapshot()
        {
            lock (_sync)
            {
                return _snapshot;
            }
        }

        internal Result<PlotSnapshot> TryAdvanceVersion(long expectedVersion)
        {
            lock (_sync)
            {
                if (_snapshot.LandState == PlotLandState.Retired)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.DomainRejected,
                        AgricultureErrorReasons.PlotRetired,
                        "Retired plot cannot be amended."));
                }

                if (_snapshot.Version != expectedVersion)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        AgricultureErrorReasons.ExpectedVersionMismatch,
                        $"Plot expected version {expectedVersion} does not match current version {_snapshot.Version}."));
                }

                if (_snapshot.Version == long.MaxValue)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.VersionOverflow,
                        "Plot version cannot be incremented beyond Int64 maximum."));
                }

                _snapshot = _snapshot with { Version = _snapshot.Version + 1 };
                return Result<PlotSnapshot>.Success(_snapshot);
            }
        }

        internal void ApplyCommittedVersion(long expectedVersion)
        {
            lock (_sync)
            {
                if (_snapshot.LandState == PlotLandState.Retired ||
                    _snapshot.Version != expectedVersion ||
                    expectedVersion == long.MaxValue)
                {
                    throw new InvalidOperationException(
                        "CoreInvariantViolation: plot version changed after prechecked field commit.");
                }

                _snapshot = _snapshot with { Version = expectedVersion + 1 };
            }
        }

        internal Result<PlotSnapshot> TryRetire(long expectedVersion)
        {
            lock (_sync)
            {
                if (expectedVersion < 0)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.InvalidExpectedVersion,
                        $"ExpectedVersion must be non-negative, got {expectedVersion}."));
                }

                if (_snapshot.LandState == PlotLandState.Retired)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.DomainRejected,
                        AgricultureErrorReasons.PlotAlreadyRetired,
                        "Plot is already retired."));
                }

                if (_snapshot.Version != expectedVersion)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        AgricultureErrorReasons.ExpectedVersionMismatch,
                        $"Plot expected version {expectedVersion} does not match current version {_snapshot.Version}."));
                }

                if (_snapshot.Version == long.MaxValue)
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        AgricultureErrorReasons.VersionOverflow,
                        "Plot version cannot be incremented beyond Int64 maximum."));
                }

                _snapshot = _snapshot with
                {
                    LandState = PlotLandState.Retired,
                    Version = _snapshot.Version + 1,
                };
                return Result<PlotSnapshot>.Success(_snapshot);
            }
        }

        internal void Replace(PlotSnapshot snapshot)
        {
            lock (_sync)
            {
                _snapshot = snapshot;
            }
        }
    }

    /// <summary>
    /// Thread-safe registry of plot aggregates. Plot primary state is owned here (not in ECS entities); enumeration
    /// is deterministically ordered by plot StableId (then World and Kind ordinal). Registration rejects duplicate
    /// identities; retirement is a version-checked lifecycle transition that permanently rejects amendments.
    /// </summary>
    public sealed class PlotRegistry
    {
        private readonly object _sync = new();
        private Dictionary<ObjectRef, PlotAggregate> _plots = new();

        internal object SyncRoot => _sync;

        /// <summary>Registers one new plot at Version 1. Duplicate plot identities are rejected.</summary>
        public Result<PlotSnapshot> Register(PlotDefinition? definition)
        {
            Result<PlotAggregate> created = PlotAggregate.Create(definition);
            if (!created.IsSuccess)
            {
                return Result<PlotSnapshot>.Failure(created.Error);
            }

            PlotAggregate aggregate = created.Value;
            ObjectRef plot = aggregate.Plot;
            lock (_sync)
            {
                if (_plots.ContainsKey(plot))
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        AgricultureErrorReasons.PlotAlreadyRegistered,
                        $"Plot '{plot.Id.High:x16}:{plot.Id.Low:x16}' is already registered."));
                }

                _plots.Add(plot, aggregate);
            }

            return Result<PlotSnapshot>.Success(aggregate.Snapshot());
        }

        /// <summary>Returns an immutable snapshot of one registered plot or NotFound.</summary>
        public Result<PlotSnapshot> Get(ObjectRef plot)
        {
            Result<Unit> referenceResult = AgricultureContractValidation.ValidatePlotReference(plot, "Plot reference");
            if (!referenceResult.IsSuccess)
            {
                return Result<PlotSnapshot>.Failure(referenceResult.Error);
            }

            lock (_sync)
            {
                if (_plots.TryGetValue(plot, out PlotAggregate? aggregate))
                {
                    return Result<PlotSnapshot>.Success(aggregate.Snapshot());
                }
            }

            return Result<PlotSnapshot>.Failure(new GsrError(
                ErrorCode.NotFound,
                AgricultureErrorReasons.PlotNotFound,
                $"Plot '{plot.Id.High:x16}:{plot.Id.Low:x16}' is not registered."));
        }

        /// <summary>Returns all registered plot snapshots sorted by StableId, World, then Kind ordinal.</summary>
        public IReadOnlyList<PlotSnapshot> Enumerate()
        {
            lock (_sync)
            {
                PlotSnapshot[] snapshots = new PlotSnapshot[_plots.Count];
                int index = 0;
                foreach (PlotAggregate aggregate in _plots.Values)
                {
                    snapshots[index++] = aggregate.Snapshot();
                }

                Array.Sort(snapshots, AgricultureContractValidation.ComparePlotSnapshots);
                return Array.AsReadOnly(snapshots);
            }
        }

        /// <summary>
        /// Transitions a plot to Retired with strict ExpectedVersion match, incrementing its version by one.
        /// </summary>
        public Result<PlotSnapshot> Retire(ObjectRef plot, long expectedVersion)
        {
            Result<Unit> referenceResult = AgricultureContractValidation.ValidatePlotReference(plot, "Plot reference");
            if (!referenceResult.IsSuccess)
            {
                return Result<PlotSnapshot>.Failure(referenceResult.Error);
            }

            if (expectedVersion < 0)
            {
                return Result<PlotSnapshot>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    AgricultureErrorReasons.InvalidExpectedVersion,
                    $"ExpectedVersion must be non-negative, got {expectedVersion}."));
            }

            lock (_sync)
            {
                if (!_plots.TryGetValue(plot, out PlotAggregate? aggregate))
                {
                    return Result<PlotSnapshot>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        AgricultureErrorReasons.PlotNotFound,
                        $"Plot '{plot.Id.High:x16}:{plot.Id.Low:x16}' is not registered."));
                }

                return aggregate.TryRetire(expectedVersion);
            }
        }

        /// <summary>Exports all plot snapshots in canonical StableId order.</summary>
        public IReadOnlyList<PlotSnapshot> ExportSnapshot() => Enumerate();

        /// <summary>
        /// Validates a plot snapshot collection in staging and atomically replaces the registry contents. Invalid,
        /// duplicate, or null entries fail without changing existing state.
        /// </summary>
        public Result<Unit> RestoreSnapshot(IReadOnlyList<PlotSnapshot>? plots)
        {
            Result<List<PlotSnapshot>> validated = ValidateSnapshotList(plots);
            if (!validated.IsSuccess)
            {
                return Result<Unit>.Failure(validated.Error);
            }

            ReplaceValidatedSnapshot(validated.Value);
            return Result<Unit>.Success(Unit.Value);
        }

        /// <summary>Verifies that stored dictionary keys match aggregate identities and every state is valid.</summary>
        public Result<Unit> ValidateConsistency()
        {
            lock (_sync)
            {
                foreach (KeyValuePair<ObjectRef, PlotAggregate> entry in _plots)
                {
                    PlotSnapshot snapshot = entry.Value.Snapshot();
                    if (snapshot.Plot != entry.Key)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            AgricultureErrorReasons.RestoreStateInconsistent,
                            "Plot registry key does not match aggregate identity."));
                    }

                    Result<Unit> validation = AgricultureContractValidation.ValidatePlotSnapshot(snapshot);
                    if (!validation.IsSuccess)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            AgricultureErrorReasons.RestoreStateInconsistent,
                            validation.Error.Message));
                    }
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        internal static Result<List<PlotSnapshot>> ValidateSnapshotList(IReadOnlyList<PlotSnapshot>? plots)
        {
            if (plots is null)
            {
                return Result<List<PlotSnapshot>>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    AgricultureErrorReasons.InvalidSnapshot,
                    "Plot snapshot list is null."));
            }

            List<PlotSnapshot> copies = new(plots.Count);
            HashSet<ObjectRef> seen = new();
            for (int index = 0; index < plots.Count; index++)
            {
                PlotSnapshot? plot = plots[index];
                Result<Unit> validation = AgricultureContractValidation.ValidatePlotSnapshot(plot);
                if (!validation.IsSuccess)
                {
                    return Result<List<PlotSnapshot>>.Failure(validation.Error);
                }

                if (!seen.Add(plot!.Plot))
                {
                    return Result<List<PlotSnapshot>>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        AgricultureErrorReasons.SnapshotDuplicateIdentity,
                        $"Plot snapshot contains duplicate plot '{plot.Plot.Id.High:x16}:{plot.Plot.Id.Low:x16}'."));
                }

                copies.Add(plot);
            }

            return Result<List<PlotSnapshot>>.Success(copies);
        }

        internal void ReplaceValidatedSnapshot(IReadOnlyList<PlotSnapshot> plots)
        {
            lock (_sync)
            {
                Dictionary<ObjectRef, PlotAggregate> replacement = new(plots.Count);
                foreach (PlotSnapshot plot in plots)
                {
                    replacement.Add(plot.Plot, CreateSnapshotAggregate(plot));
                }

                _plots = replacement;
            }
        }

        internal void ApplyCommittedVersion(ObjectRef plot, long expectedVersion)
        {
            lock (_sync)
            {
                if (!_plots.TryGetValue(plot, out PlotAggregate? aggregate))
                {
                    throw new InvalidOperationException(
                        "CoreInvariantViolation: prechecked plot disappeared before version commit.");
                }

                aggregate.ApplyCommittedVersion(expectedVersion);
            }
        }

        private static PlotAggregate CreateSnapshotAggregate(PlotSnapshot snapshot)
        {
            PlotAggregate aggregate = PlotAggregate.Create(new PlotDefinition(
                snapshot.Plot,
                snapshot.Owner,
                snapshot.LandState == PlotLandState.Retired ? PlotLandState.Owned : snapshot.LandState,
                snapshot.SoilCell,
                snapshot.SoilUnitId,
                snapshot.Anchor)).Value;
            aggregate.Replace(snapshot);
            return aggregate;
        }
    }
}
