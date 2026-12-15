using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Spatial.Contracts;

namespace Gsr.Domains.Projectiles.Contracts
{
    /// <summary>Persistence-stable policy applied when the tracked target of a projectile becomes missing.</summary>
    public enum ProjectileTargetLostPolicy : byte
    {
        /// <summary>Keep flying with the current velocity; the target reference is cleared unless a homing model holds it.</summary>
        Continue = 1,

        /// <summary>Retire the projectile immediately with reason <c>TargetLost</c>.</summary>
        Destroy = 2,

        /// <summary>Ask the injected target resolver for a deterministic replacement target and retire on failure.</summary>
        Retarget = 3,
    }

    /// <summary>
    /// Stable identifier of a projectile motion model implementation. Ordering is culture-independent ordinal.
    /// </summary>
    public readonly record struct MotionModelKindId(string Value) : IComparable<MotionModelKindId>
    {
        public bool IsValid => ProjectileValidation.IsValidIdentifier(Value);

        public int CompareTo(MotionModelKindId other) => string.CompareOrdinal(Value, other.Value);

        public static Result<MotionModelKindId> Create(string? value)
        {
            if (!ProjectileValidation.IsValidIdentifier(value))
            {
                return Result<MotionModelKindId>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "MotionModelKindId is empty or contains invalid characters.",
                    $"Value: '{value}'."));
            }

            return Result<MotionModelKindId>.Success(new MotionModelKindId(value!));
        }
    }

    /// <summary>Stable identifiers of the built-in projectile motion models.</summary>
    public static class ProjectileMotionModelKinds
    {
        public static MotionModelKindId Linear { get; } = new("gsr.projectiles.motion.linear");

        public static MotionModelKindId Parabolic { get; } = new("gsr.projectiles.motion.parabolic");

        public static MotionModelKindId Homing { get; } = new("gsr.projectiles.motion.homing");
    }

    /// <summary>
    /// Parabolic motion parameters. <see cref="Acceleration"/> is a gravity/acceleration vector in fixed-point
    /// quantized coordinates: definition frame coordinate units per time-domain unit squared. In
    /// 2-<see cref="SpatialDimension"/> frames the Z component must be zero. All integration uses checked
    /// fixed-point integer arithmetic; no floating point participates.
    /// </summary>
    public sealed record ParabolicMotionParameters(SpatialCoordinate Acceleration);

    /// <summary>
    /// Homing motion parameters. <see cref="MaxTurnPerUnitQuantized"/> bounds the per-axis velocity change per time
    /// unit (a Chebyshev turn budget in quantized velocity units). <see cref="HoldTargetReferenceOnLoss"/> keeps the
    /// target reference when target loss is handled with <see cref="ProjectileTargetLostPolicy.Continue"/>;
    /// otherwise the reference is cleared. <see cref="ScatterAmplitudeQuantized"/> adds a deterministic random
    /// offset in <c>[-amplitude, amplitude]</c> to each steering axis using the projectile's random stream; draw
    /// order is fixed as X, Y, then Z for 3D frames (X, Y only for 2D frames).
    /// </summary>
    public sealed record HomingMotionParameters(
        long MaxTurnPerUnitQuantized,
        bool HoldTargetReferenceOnLoss = false,
        int ScatterAmplitudeQuantized = 0);

    /// <summary>Stable RNG identifiers used by projectile deterministic streams.</summary>
    public static class ProjectileRngContract
    {
        public const string DefaultStreamName = "gsr.projectiles.motion";
        public const int DefaultStreamVersion = 1;
        public const string AlgorithmId = "xoshiro256**";
        public const int AlgorithmVersion = 1;
        public const string SeedDerivationId = "sha256-splitmix64";
        public const int SeedDerivationVersion = 1;
    }

    /// <summary>
    /// Persisted RNG policy for one projectile definition. The stream key is
    /// <c>(WorldId, ProjectileId, StreamName, StreamVersion)</c>. Unsupported algorithm identifiers are rejected at
    /// definition registration; <see cref="Default"/> selects the fixed versioned projectile stream.
    /// </summary>
    public sealed record ProjectileRngPolicy(
        string StreamName,
        int StreamVersion,
        string AlgorithmId,
        int AlgorithmVersion,
        string SeedDerivationId,
        int SeedDerivationVersion)
    {
        public static ProjectileRngPolicy Default { get; } = new(
            ProjectileRngContract.DefaultStreamName,
            ProjectileRngContract.DefaultStreamVersion,
            ProjectileRngContract.AlgorithmId,
            ProjectileRngContract.AlgorithmVersion,
            ProjectileRngContract.SeedDerivationId,
            ProjectileRngContract.SeedDerivationVersion);
    }

    /// <summary>
    /// Versioned, immutable projectile definition. <see cref="Definition"/> pins identifier, semantic version, and
    /// content hash. <see cref="Frame"/> defines the coordinate system, dimension, unit, and quantization scale used
    /// by spawn anchors and velocities. Payload memories are defensively copied and compare by content.
    /// </summary>
    public sealed record ProjectileDefinition(
        DefinitionRef Definition,
        MotionModelKindId MotionModel,
        SpatialFrame Frame,
        TimeDomainId TimeDomain,
        long LifetimeUnits,
        long HitRadiusQuantized,
        long LethalRadiusQuantized,
        ObjectKindId TargetKind,
        int MaxHits,
        int MaxHitSetSize,
        Fixed64 BaseDamage,
        Fixed64 Penetration,
        SchemaId DamagePayloadSchema,
        int DamagePayloadSchemaVersion,
        ReadOnlyMemory<byte> DamagePayload,
        ProjectileTargetLostPolicy TargetLostPolicy = ProjectileTargetLostPolicy.Destroy,
        long RetargetSearchRadiusQuantized = 0,
        ParabolicMotionParameters? Parabolic = null,
        HomingMotionParameters? Homing = null,
        SchemaId CustomMotionParameterSchema = default,
        int CustomMotionParameterSchemaVersion = 0,
        ReadOnlyMemory<byte> CustomMotionParameters = default,
        ProjectileRngPolicy? Rng = null,
        SchemaId StateSchema = default,
        int StateSchemaVersion = 0)
    {
        private readonly ReadOnlyMemory<byte> _damagePayload = ProjectileValidation.CopyBytes(DamagePayload);
        private readonly ReadOnlyMemory<byte> _customMotionParameters = ProjectileValidation.CopyBytes(CustomMotionParameters);
        private readonly ProjectileRngPolicy _rng = Rng ?? ProjectileRngPolicy.Default;

        /// <summary>Defensive copy of the schema-versioned damage payload attached to hit intents.</summary>
        public ReadOnlyMemory<byte> DamagePayload
        {
            get => _damagePayload;
            init => _damagePayload = ProjectileValidation.CopyBytes(value);
        }

        /// <summary>Defensive copy of schema-versioned opaque parameters for a custom motion model.</summary>
        public ReadOnlyMemory<byte> CustomMotionParameters
        {
            get => _customMotionParameters;
            init => _customMotionParameters = ProjectileValidation.CopyBytes(value);
        }

        /// <summary>RNG policy; a null constructor argument selects <see cref="ProjectileRngPolicy.Default"/>.</summary>
        public ProjectileRngPolicy Rng
        {
            get => _rng;
            init => _rng = value ?? ProjectileRngPolicy.Default;
        }

        public bool Equals(ProjectileDefinition? other)
        {
            return other is not null &&
                Definition == other.Definition &&
                MotionModel == other.MotionModel &&
                Equals(Frame, other.Frame) &&
                TimeDomain == other.TimeDomain &&
                LifetimeUnits == other.LifetimeUnits &&
                HitRadiusQuantized == other.HitRadiusQuantized &&
                LethalRadiusQuantized == other.LethalRadiusQuantized &&
                TargetKind == other.TargetKind &&
                MaxHits == other.MaxHits &&
                MaxHitSetSize == other.MaxHitSetSize &&
                BaseDamage == other.BaseDamage &&
                Penetration == other.Penetration &&
                DamagePayloadSchema == other.DamagePayloadSchema &&
                DamagePayloadSchemaVersion == other.DamagePayloadSchemaVersion &&
                TargetLostPolicy == other.TargetLostPolicy &&
                RetargetSearchRadiusQuantized == other.RetargetSearchRadiusQuantized &&
                Equals(Parabolic, other.Parabolic) &&
                Equals(Homing, other.Homing) &&
                CustomMotionParameterSchema == other.CustomMotionParameterSchema &&
                CustomMotionParameterSchemaVersion == other.CustomMotionParameterSchemaVersion &&
                Equals(Rng, other.Rng) &&
                StateSchema == other.StateSchema &&
                StateSchemaVersion == other.StateSchemaVersion &&
                _damagePayload.Span.SequenceEqual(other._damagePayload.Span) &&
                _customMotionParameters.Span.SequenceEqual(other._customMotionParameters.Span);
        }

        public override int GetHashCode()
        {
            HashCode hash = new();
            hash.Add(Definition);
            hash.Add(MotionModel);
            hash.Add(Frame);
            hash.Add(TimeDomain);
            hash.Add(LifetimeUnits);
            hash.Add(HitRadiusQuantized);
            hash.Add(LethalRadiusQuantized);
            hash.Add(TargetKind);
            hash.Add(MaxHits);
            hash.Add(MaxHitSetSize);
            hash.Add(BaseDamage);
            hash.Add(Penetration);
            hash.Add(DamagePayloadSchema);
            hash.Add(DamagePayloadSchemaVersion);
            hash.Add(TargetLostPolicy);
            hash.Add(RetargetSearchRadiusQuantized);
            hash.Add(Parabolic);
            hash.Add(Homing);
            hash.Add(CustomMotionParameterSchema);
            hash.Add(CustomMotionParameterSchemaVersion);
            hash.Add(Rng);
            hash.Add(StateSchema);
            hash.Add(StateSchemaVersion);
            hash.Add(_damagePayload.Length);
            foreach (byte value in _damagePayload.Span)
            {
                hash.Add(value);
            }

            hash.Add(_customMotionParameters.Length);
            foreach (byte value in _customMotionParameters.Span)
            {
                hash.Add(value);
            }

            return hash.ToHashCode();
        }
    }

    /// <summary>Result of one deterministic motion model step.</summary>
    public sealed record ProjectileMotionStep(SpatialAnchor Position, SpatialCoordinate Velocity);

    /// <summary>
    /// Immutable input supplied to a pure motion model step. <see cref="DeltaUnits"/> is the elapsed logical time
    /// domain units since the previous processed tick for this projectile. <see cref="TargetAnchor"/> is resolved
    /// only for models that declare <see cref="IMotionModel.RequiresTargetAnchor"/>. A model may draw from
    /// <see cref="RandomStream"/> only when it declares <see cref="IMotionModel.RequiresRandomStream"/>; the
    /// processor provides the projectile's independent deterministic lane stream.
    /// </summary>
    public readonly record struct ProjectileMotionStepContext(
        ProjectileDefinition Definition,
        StableId ProjectileId,
        ObjectRef Owner,
        ObjectRef? Target,
        SpatialAnchor Position,
        SpatialCoordinate Velocity,
        long AgeUnits,
        long DeltaUnits,
        SpatialAnchor? TargetAnchor,
        IRandomStream? RandomStream);

    /// <summary>
    /// Strongly typed projectile motion model extension port. Implementations are pure deterministic functions of
    /// the step context: they must not read wall-clock time, use ambient randomness, mutate external state, or use
    /// floating-point authority. Runtime model instances are registered in an <see cref="IMotionModelRegistry"/> and
    /// are never persisted; snapshots store the motion model kind and schema-versioned parameters instead.
    /// </summary>
    public interface IMotionModel
    {
        MotionModelKindId Kind { get; }

        bool RequiresRandomStream { get; }

        bool RequiresTargetAnchor { get; }

        /// <summary>Validates definition parameters for this model; returns a typed failure without mutation.</summary>
        Result<Unit> Validate(ProjectileDefinition definition);

        /// <summary>Computes the deterministic next kinematic state.</summary>
        Result<ProjectileMotionStep> Step(in ProjectileMotionStepContext context);
    }

    /// <summary>Thread-safe registry of projectile motion model implementations keyed by stable kind identity.</summary>
    public interface IMotionModelRegistry
    {
        Result<Unit> Register(IMotionModel? model);

        Result<IMotionModel> Get(MotionModelKindId kind);

        IReadOnlyList<IMotionModel> Enumerate();
    }

    /// <summary>
    /// Thread-safe registry of immutable versioned projectile definitions. Registration validates frame metadata,
    /// motion model availability/parameters, RNG policy, hit policy, damage payload schema, and state schema;
    /// identical re-registration is idempotent and conflicting duplicates fail. Lookups require the exact pinned
    /// <see cref="DefinitionRef"/> (identifier, semantic version, and content hash).
    /// </summary>
    public sealed class ProjectileDefinitionRegistry
    {
        private readonly object _sync = new();
        private readonly IMotionModelRegistry _motionModels;
        private readonly Dictionary<DefinitionRef, ProjectileDefinition> _byReference = new();
        private readonly Dictionary<DefinitionId, List<DefinitionRef>> _referencesById = new();
        private readonly Dictionary<SpatialFrameId, SpatialFrame> _framesById = new();

        public ProjectileDefinitionRegistry(IMotionModelRegistry motionModels)
        {
            ArgumentNullException.ThrowIfNull(motionModels);
            _motionModels = motionModels;
        }

        /// <summary>Registers one definition. Identical content re-registration is idempotent; conflicts fail.</summary>
        public Result<Unit> Register(ProjectileDefinition? definition)
        {
            Result<ProjectileDefinition> validationResult = ProjectileValidation.ValidateDefinition(definition);
            if (!validationResult.IsSuccess)
            {
                return Result<Unit>.Failure(validationResult.Error);
            }

            ProjectileDefinition candidate = validationResult.Value;
            Result<IMotionModel> modelResult = _motionModels.Get(candidate.MotionModel);
            if (!modelResult.IsSuccess)
            {
                return Result<Unit>.Failure(new GsrError(
                    modelResult.Error.Code,
                    "Projectile definition references an unregistered motion model.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{ProjectileValidation.FormatDefinitionRef(candidate.Definition)}; " +
                        $"MotionModel='{candidate.MotionModel.Value}'; {modelResult.Error.Detail}")));
            }

            Result<Unit> modelValidation = modelResult.Value.Validate(candidate);
            if (!modelValidation.IsSuccess)
            {
                return modelValidation;
            }

            if (!ProjectileValidation.IsBuiltInMotionModel(candidate.MotionModel))
            {
                if (!ProjectileValidation.IsValidSchemaId(candidate.CustomMotionParameterSchema) ||
                    candidate.CustomMotionParameterSchemaVersion <= 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Custom projectile motion definition requires a valid parameter schema and positive version.",
                        ProjectileValidation.FormatDefinitionRef(candidate.Definition)));
                }
            }

            lock (_sync)
            {
                if (_byReference.TryGetValue(candidate.Definition, out ProjectileDefinition? existing))
                {
                    if (existing.Equals(candidate))
                    {
                        return Result<Unit>.Success(Unit.Value);
                    }

                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Projectile definition reference is already registered with different content.",
                        ProjectileValidation.FormatDefinitionRef(candidate.Definition)));
                }

                if (_referencesById.TryGetValue(candidate.Definition.Id, out List<DefinitionRef>? references))
                {
                    for (int index = 0; index < references.Count; index++)
                    {
                        DefinitionRef reference = references[index];
                        if (reference.Version == candidate.Definition.Version)
                        {
                            return Result<Unit>.Failure(new GsrError(
                                ErrorCode.DuplicateIdentity,
                                "Projectile definition version is already registered with a different content hash.",
                                string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"{ProjectileValidation.FormatDefinitionRef(candidate.Definition)}; " +
                                    $"RegisteredHash='{reference.ContentHash}'.")));
                        }
                    }

                    references.Add(candidate.Definition);
                }
                else
                {
                    List<DefinitionRef> created = new() { candidate.Definition };
                    _referencesById.Add(candidate.Definition.Id, created);
                }

                if (_framesById.TryGetValue(candidate.Frame.Id, out SpatialFrame? existingFrame))
                {
                    if (!existingFrame.Equals(candidate.Frame))
                    {
                        _referencesById[candidate.Definition.Id].Remove(candidate.Definition);
                        if (_referencesById[candidate.Definition.Id].Count == 0)
                        {
                            _referencesById.Remove(candidate.Definition.Id);
                        }

                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Spatial frame identifier is already declared with different metadata.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"{ProjectileValidation.FormatDefinitionRef(candidate.Definition)}; " +
                                $"Frame='{candidate.Frame.Id.Value}'.")));
                    }
                }
                else
                {
                    _framesById.Add(candidate.Frame.Id, candidate.Frame);
                }

                _byReference.Add(candidate.Definition, candidate);
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<ProjectileDefinition> Get(DefinitionRef reference)
        {
            Result<Unit> referenceResult =
                ProjectileValidation.ValidateDefinitionRef(reference, "projectile definition");
            if (!referenceResult.IsSuccess)
            {
                return Result<ProjectileDefinition>.Failure(referenceResult.Error);
            }

            lock (_sync)
            {
                if (_byReference.TryGetValue(reference, out ProjectileDefinition? definition))
                {
                    return Result<ProjectileDefinition>.Success(ProjectileValidation.CopyDefinition(definition));
                }

                if (_referencesById.ContainsKey(reference.Id))
                {
                    return Result<ProjectileDefinition>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Projectile definition reference version or content hash does not match the registered definition.",
                        ProjectileValidation.FormatDefinitionRef(reference)));
                }
            }

            return Result<ProjectileDefinition>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Projectile definition is not registered.",
                ProjectileValidation.FormatDefinitionRef(reference)));
        }

        public IReadOnlyList<ProjectileDefinition> Enumerate()
        {
            lock (_sync)
            {
                ProjectileDefinition[] definitions = new ProjectileDefinition[_byReference.Count];
                int index = 0;
                foreach (ProjectileDefinition definition in _byReference.Values)
                {
                    definitions[index++] = ProjectileValidation.CopyDefinition(definition);
                }

                Array.Sort(definitions, static (left, right) =>
                    ProjectileValidation.CompareDefinitionRefs(left.Definition, right.Definition));
                return Array.AsReadOnly(definitions);
            }
        }

        internal Result<IMotionModel> ResolveMotionModel(MotionModelKindId kind) => _motionModels.Get(kind);
    }
}

namespace Gsr.Domains.Projectiles.Runtime
{
    using Gsr.Domains.Projectiles.Contracts;

    /// <summary>
    /// Deterministic linear motion model: constant velocity, position advances by velocity times elapsed units.
    /// All arithmetic uses checked <see cref="Int128"/> intermediate values and rejects coordinate overflow.
    /// </summary>
    public sealed class LinearMotionModel : IMotionModel
    {
        public MotionModelKindId Kind => ProjectileMotionModelKinds.Linear;

        public bool RequiresRandomStream => false;

        public bool RequiresTargetAnchor => false;

        public Result<Unit> Validate(ProjectileDefinition definition)
        {
            if (definition is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile definition is null."));
            }

            if (definition.MotionModel != Kind ||
                definition.Parabolic is not null ||
                definition.Homing is not null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Linear motion definition must declare linear motion without parabolic or homing parameters.",
                    ProjectileValidation.FormatDefinitionRef(definition.Definition)));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<ProjectileMotionStep> Step(in ProjectileMotionStepContext context)
        {
            if (context.DeltaUnits < 0)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Linear motion delta units must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"DeltaUnits={context.DeltaUnits}.")));
            }

            try
            {
                SpatialCoordinate position = context.Position.Coordinate;
                SpatialCoordinate velocity = context.Velocity;
                SpatialCoordinate next = new(
                    Integrate(position.X, velocity.X, context.DeltaUnits),
                    Integrate(position.Y, velocity.Y, context.DeltaUnits),
                    Integrate(position.Z, velocity.Z, context.DeltaUnits));
                return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                    new SpatialAnchor(context.Position.Frame, next),
                    velocity));
            }
            catch (OverflowException exception)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Linear motion integration overflowed Int64 coordinates.",
                    exception.Message));
            }
        }

        private static long Integrate(long start, long velocity, long deltaUnits)
        {
            Int128 result = checked((Int128)start + ((Int128)velocity * deltaUnits));
            if (result < long.MinValue || result > long.MaxValue)
            {
                throw new OverflowException("Coordinate exceeds Int64 range.");
            }

            return (long)result;
        }
    }

    /// <summary>
    /// Deterministic parabolic motion model using checked integer integration:
    /// <c>v' = v + a * d</c>, <c>x' = x + v * d + a * d * (d + 1) / 2</c>. Splitting one large step into smaller
    /// steps yields the same state. Coordinate overflow is rejected without mutating state.
    /// </summary>
    public sealed class ParabolicMotionModel : IMotionModel
    {
        public MotionModelKindId Kind => ProjectileMotionModelKinds.Parabolic;

        public bool RequiresRandomStream => false;

        public bool RequiresTargetAnchor => false;

        public Result<Unit> Validate(ProjectileDefinition definition)
        {
            if (definition is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile definition is null."));
            }

            if (definition.MotionModel != Kind ||
                definition.Parabolic is null ||
                definition.Homing is not null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Parabolic motion definition must declare parabolic parameters and no homing parameters.",
                    ProjectileValidation.FormatDefinitionRef(definition.Definition)));
            }

            SpatialCoordinate acceleration = definition.Parabolic.Acceleration;
            if (definition.Frame.Dimension == SpatialDimension.Two && acceleration.Z != 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Parabolic acceleration Z must be zero in a 2D spatial frame.",
                    ProjectileValidation.FormatDefinitionRef(definition.Definition)));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<ProjectileMotionStep> Step(in ProjectileMotionStepContext context)
        {
            if (context.DeltaUnits < 0)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Parabolic motion delta units must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"DeltaUnits={context.DeltaUnits}.")));
            }

            if (context.Definition.Parabolic is not { } parameters)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Parabolic motion model definition is missing parabolic parameters."));
            }

            try
            {
                SpatialCoordinate position = context.Position.Coordinate;
                SpatialCoordinate velocity = context.Velocity;
                SpatialCoordinate acceleration = parameters.Acceleration;
                long deltaUnits = context.DeltaUnits;
                SpatialCoordinate nextVelocity = new(
                    NextVelocity(velocity.X, acceleration.X, deltaUnits),
                    NextVelocity(velocity.Y, acceleration.Y, deltaUnits),
                    NextVelocity(velocity.Z, acceleration.Z, deltaUnits));
                SpatialCoordinate nextPosition = new(
                    Integrate(position.X, velocity.X, acceleration.X, deltaUnits),
                    Integrate(position.Y, velocity.Y, acceleration.Y, deltaUnits),
                    Integrate(position.Z, velocity.Z, acceleration.Z, deltaUnits));
                return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                    new SpatialAnchor(context.Position.Frame, nextPosition),
                    nextVelocity));
            }
            catch (OverflowException exception)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Parabolic motion integration overflowed Int64 coordinates.",
                    exception.Message));
            }
        }

        private static long NextVelocity(long velocity, long acceleration, long deltaUnits)
        {
            Int128 result = checked((Int128)velocity + ((Int128)acceleration * deltaUnits));
            if (result < long.MinValue || result > long.MaxValue)
            {
                throw new OverflowException("Velocity exceeds Int64 range.");
            }

            return (long)result;
        }

        private static long Integrate(long start, long velocity, long acceleration, long deltaUnits)
        {
            Int128 d = deltaUnits;
            Int128 result = checked(
                (Int128)start +
                ((Int128)velocity * d) +
                (((Int128)acceleration * d * (d + 1)) / 2));
            if (result < long.MinValue || result > long.MaxValue)
            {
                throw new OverflowException("Coordinate exceeds Int64 range.");
            }

            return (long)result;
        }
    }

    /// <summary>
    /// Deterministic homing motion model. Velocity components are steered toward the target direction scaled to the
    /// current maximum velocity component with a per-axis turn budget of
    /// <see cref="HomingMotionParameters.MaxTurnPerUnitQuantized"/> per elapsed unit. Optional scatter consumes the
    /// projectile's injected deterministic stream in fixed axis order. When no target anchor is available the model
    /// drifts with its current velocity. Coordinate overflow is rejected without mutating state.
    /// </summary>
    public sealed class HomingMotionModel : IMotionModel
    {
        public const int MaximumScatterAmplitude = 1_000_000;

        public MotionModelKindId Kind => ProjectileMotionModelKinds.Homing;

        public bool RequiresRandomStream => true;

        public bool RequiresTargetAnchor => true;

        public Result<Unit> Validate(ProjectileDefinition definition)
        {
            if (definition is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile definition is null."));
            }

            if (definition.MotionModel != Kind ||
                definition.Homing is null ||
                definition.Parabolic is not null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Homing motion definition must declare homing parameters and no parabolic parameters.",
                    ProjectileValidation.FormatDefinitionRef(definition.Definition)));
            }

            HomingMotionParameters parameters = definition.Homing;
            if (parameters.MaxTurnPerUnitQuantized < 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Homing maximum turn per unit must be non-negative.",
                    ProjectileValidation.FormatDefinitionRef(definition.Definition)));
            }

            if (parameters.ScatterAmplitudeQuantized < 0 ||
                parameters.ScatterAmplitudeQuantized > MaximumScatterAmplitude)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Homing scatter amplitude is outside the supported range.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{ProjectileValidation.FormatDefinitionRef(definition.Definition)}; " +
                        $"ScatterAmplitudeQuantized={parameters.ScatterAmplitudeQuantized}.")));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<ProjectileMotionStep> Step(in ProjectileMotionStepContext context)
        {
            if (context.DeltaUnits < 0)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Homing motion delta units must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"DeltaUnits={context.DeltaUnits}.")));
            }

            if (context.Definition.Homing is not { } parameters)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Homing motion model definition is missing homing parameters."));
            }

            if (context.DeltaUnits == 0)
            {
                return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                    context.Position,
                    context.Velocity));
            }

            try
            {
                SpatialCoordinate position = context.Position.Coordinate;
                SpatialCoordinate velocity = context.Velocity;
                if (context.TargetAnchor is null)
                {
                    return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                        new SpatialAnchor(
                            context.Position.Frame,
                            IntegrateLinear(position, velocity, context.DeltaUnits)),
                        velocity));
                }

                if (context.TargetAnchor.Frame != context.Position.Frame)
                {
                    return Result<ProjectileMotionStep>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Homing target anchor frame does not match the projectile frame.",
                        $"ProjectileFrame='{context.Position.Frame.Value}'; " +
                        $"TargetFrame='{context.TargetAnchor.Frame.Value}'."));
                }

                SpatialCoordinate target = context.TargetAnchor.Coordinate;
                Int128 dx = (Int128)target.X - position.X;
                Int128 dy = (Int128)target.Y - position.Y;
                Int128 dz = (Int128)target.Z - position.Z;
                Int128 speed = MaxAbs(velocity.X, velocity.Y, velocity.Z);
                if (speed == 0)
                {
                    speed = 1;
                }

                Int128 maxDifference = MaxAbs(dx, dy, dz);
                Int128 desiredX;
                Int128 desiredY;
                Int128 desiredZ;
                if (maxDifference == 0)
                {
                    desiredX = velocity.X;
                    desiredY = velocity.Y;
                    desiredZ = velocity.Z;
                }
                else
                {
                    desiredX = (dx * speed) / maxDifference;
                    desiredY = (dy * speed) / maxDifference;
                    desiredZ = context.Definition.Frame.Dimension == SpatialDimension.Two
                        ? 0
                        : (dz * speed) / maxDifference;
                }

                if (parameters.ScatterAmplitudeQuantized > 0)
                {
                    if (context.RandomStream is null)
                    {
                        return Result<ProjectileMotionStep>.Failure(new GsrError(
                            ErrorCode.InvalidState,
                            "Homing scatter requires the projectile deterministic random stream."));
                    }

                    int amplitude = parameters.ScatterAmplitudeQuantized;
                    int bound = checked((amplitude * 2) + 1);
                    desiredX += context.RandomStream.NextInt32(bound) - amplitude;
                    desiredY += context.RandomStream.NextInt32(bound) - amplitude;
                    if (context.Definition.Frame.Dimension == SpatialDimension.Three)
                    {
                        desiredZ += context.RandomStream.NextInt32(bound) - amplitude;
                    }
                    else
                    {
                        desiredZ = 0;
                    }
                }

                Int128 turnBudget = checked((Int128)parameters.MaxTurnPerUnitQuantized * context.DeltaUnits);
                long nextVx = Steer(velocity.X, desiredX, turnBudget);
                long nextVy = Steer(velocity.Y, desiredY, turnBudget);
                long nextVz = context.Definition.Frame.Dimension == SpatialDimension.Two
                    ? 0
                    : Steer(velocity.Z, desiredZ, turnBudget);
                SpatialCoordinate nextVelocity = new(nextVx, nextVy, nextVz);
                SpatialCoordinate nextPosition = IntegrateLinear(position, nextVelocity, context.DeltaUnits);
                if (context.Definition.Frame.Dimension == SpatialDimension.Two && nextPosition.Z != 0)
                {
                    nextPosition = new SpatialCoordinate(nextPosition.X, nextPosition.Y, 0);
                }

                return Result<ProjectileMotionStep>.Success(new ProjectileMotionStep(
                    new SpatialAnchor(context.Position.Frame, nextPosition),
                    nextVelocity));
            }
            catch (OverflowException exception)
            {
                return Result<ProjectileMotionStep>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Homing motion integration overflowed Int64 coordinates.",
                    exception.Message));
            }
        }

        private static SpatialCoordinate IntegrateLinear(
            SpatialCoordinate position,
            SpatialCoordinate velocity,
            long deltaUnits)
        {
            return new SpatialCoordinate(
                CheckedCoordinate((Int128)position.X + ((Int128)velocity.X * deltaUnits)),
                CheckedCoordinate((Int128)position.Y + ((Int128)velocity.Y * deltaUnits)),
                CheckedCoordinate((Int128)position.Z + ((Int128)velocity.Z * deltaUnits)));
        }

        private static long Steer(long current, Int128 desired, Int128 turnBudget)
        {
            Int128 difference = desired - current;
            if (difference > turnBudget)
            {
                difference = turnBudget;
            }
            else if (difference < -turnBudget)
            {
                difference = -turnBudget;
            }

            return CheckedCoordinate((Int128)current + difference);
        }

        private static long CheckedCoordinate(Int128 value)
        {
            if (value < long.MinValue || value > long.MaxValue)
            {
                throw new OverflowException("Coordinate exceeds Int64 range.");
            }

            return (long)value;
        }

        private static Int128 MaxAbs(long x, long y, long z)
        {
            Int128 ax = Int128.Abs((Int128)x);
            Int128 ay = Int128.Abs((Int128)y);
            Int128 az = Int128.Abs((Int128)z);
            Int128 max = ax > ay ? ax : ay;
            return max > az ? max : az;
        }

        private static Int128 MaxAbs(Int128 x, Int128 y, Int128 z)
        {
            Int128 ax = Int128.Abs(x);
            Int128 ay = Int128.Abs(y);
            Int128 az = Int128.Abs(z);
            Int128 max = ax > ay ? ax : ay;
            return max > az ? max : az;
        }
    }

    /// <summary>
    /// Thread-safe motion model registry. Built-in linear, parabolic, and homing models are registered by default;
    /// callers may pass <c>registerBuiltIns: false</c> to compose a custom set. Duplicate model kinds are rejected.
    /// </summary>
    public sealed class MotionModelRegistry : IMotionModelRegistry
    {
        private readonly object _sync = new();
        private readonly Dictionary<MotionModelKindId, IMotionModel> _models = new();

        public MotionModelRegistry(bool registerBuiltIns = true)
        {
            if (registerBuiltIns)
            {
                RegisterBuiltIn(new LinearMotionModel());
                RegisterBuiltIn(new ParabolicMotionModel());
                RegisterBuiltIn(new HomingMotionModel());
            }
        }

        public Result<Unit> Register(IMotionModel? model)
        {
            if (model is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Motion model is null."));
            }

            if (!model.Kind.IsValid)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Motion model kind identifier is invalid.",
                    $"Kind='{model.Kind.Value}'."));
            }

            lock (_sync)
            {
                if (_models.ContainsKey(model.Kind))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Motion model kind is already registered.",
                        $"Kind='{model.Kind.Value}'."));
                }

                _models.Add(model.Kind, model);
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public Result<IMotionModel> Get(MotionModelKindId kind)
        {
            if (!kind.IsValid)
            {
                return Result<IMotionModel>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Motion model kind identifier is invalid.",
                    $"Kind='{kind.Value}'."));
            }

            lock (_sync)
            {
                if (_models.TryGetValue(kind, out IMotionModel? model))
                {
                    return Result<IMotionModel>.Success(model);
                }
            }

            return Result<IMotionModel>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Motion model is not registered.",
                $"Kind='{kind.Value}'."));
        }

        public IReadOnlyList<IMotionModel> Enumerate()
        {
            lock (_sync)
            {
                IMotionModel[] models = new IMotionModel[_models.Count];
                int index = 0;
                foreach (IMotionModel model in _models.Values)
                {
                    models[index++] = model;
                }

                Array.Sort(models, static (left, right) => left.Kind.CompareTo(right.Kind));
                return Array.AsReadOnly(models);
            }
        }

        private void RegisterBuiltIn(IMotionModel model)
        {
            Result<Unit> result = Register(model);
            if (!result.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Built-in projectile motion model registration failed: {result.Error.Message}");
            }
        }
    }
}

namespace Gsr.Domains.Projectiles.Contracts
{
    internal static class ProjectileValidation
    {
        public const int MaxIdentifierLength = 128;
        public const int MaxContentHashLength = 512;
        public const int MaxSchemaIdLength = 256;
        public const int MaxReasonLength = 512;
        public const int MaxHitLimit = 10_000;
        public const int MaxHitSetSizeLimit = 10_000;

        public static ReadOnlyMemory<byte> CopyBytes(ReadOnlyMemory<byte> payload)
        {
            return payload.IsEmpty
                ? ReadOnlyMemory<byte>.Empty
                : new ReadOnlyMemory<byte>(payload.ToArray());
        }

        public static bool IsValidIdentifier(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength)
            {
                return false;
            }

            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsValidDomainId(TimeDomainId domain)
        {
            if (string.IsNullOrWhiteSpace(domain.Value))
            {
                return false;
            }

            if (!string.Equals(domain.Value, domain.Value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            for (int index = 0; index < domain.Value.Length; index++)
            {
                char character = domain.Value[index];
                if (char.IsWhiteSpace(character) || char.IsControl(character))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsValidSchemaId(SchemaId schema)
        {
            if (string.IsNullOrWhiteSpace(schema.Value) || schema.Value.Length > MaxSchemaIdLength)
            {
                return false;
            }

            if (!string.Equals(schema.Value, schema.Value.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            for (int index = 0; index < schema.Value.Length; index++)
            {
                char character = schema.Value[index];
                if (char.IsWhiteSpace(character) || char.IsControl(character))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsValidObjectRef(ObjectRef value)
        {
            return !value.World.IsEmpty &&
                !value.Id.IsEmpty &&
                !string.IsNullOrWhiteSpace(value.Kind.Value) &&
                string.Equals(value.Kind.Value, value.Kind.Value.Trim(), StringComparison.Ordinal);
        }

        public static bool IsBuiltInMotionModel(MotionModelKindId kind)
        {
            return kind == ProjectileMotionModelKinds.Linear ||
                kind == ProjectileMotionModelKinds.Parabolic ||
                kind == ProjectileMotionModelKinds.Homing;
        }

        public static Result<Unit> ValidateDefinitionRef(DefinitionRef reference, string fieldName)
        {
            Result<DefinitionId> idResult = DefinitionId.Create(reference.Id.Namespace, reference.Id.Name);
            if (!idResult.IsSuccess ||
                idResult.Value != reference.Id ||
                !reference.Version.IsValid ||
                string.IsNullOrWhiteSpace(reference.ContentHash) ||
                reference.ContentHash.Length > MaxContentHashLength ||
                !string.Equals(reference.ContentHash, reference.ContentHash.Trim(), StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    $"{fieldName} definition reference is invalid.",
                    FormatDefinitionRef(reference)));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public static Result<Unit> ValidateReason(string? reason)
        {
            if (reason is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Reason is null."));
            }

            if (string.IsNullOrWhiteSpace(reason) || reason.Length > MaxReasonLength)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Reason must be a non-empty string within the supported length."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        public static Result<ProjectileDefinition> ValidateDefinition(ProjectileDefinition? definition)
        {
            if (definition is null)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile definition is null."));
            }

            Result<Unit> referenceResult =
                ValidateDefinitionRef(definition.Definition, "projectile definition");
            if (!referenceResult.IsSuccess)
            {
                return Result<ProjectileDefinition>.Failure(referenceResult.Error);
            }

            if (!definition.MotionModel.IsValid)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile motion model kind is invalid.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.Frame is null)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile spatial frame is null.",
                    FormatDefinitionRef(definition.Definition)));
            }

            Result<Unit> frameResult = definition.Frame.Validate();
            if (!frameResult.IsSuccess)
            {
                return Result<ProjectileDefinition>.Failure(frameResult.Error);
            }

            if (!IsValidDomainId(definition.TimeDomain))
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile time domain is invalid.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.LifetimeUnits <= 0)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile lifetime units must be positive.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.HitRadiusQuantized < 0 ||
                definition.LethalRadiusQuantized < 0 ||
                definition.LethalRadiusQuantized > definition.HitRadiusQuantized)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile hit and lethal radii are invalid.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatDefinitionRef(definition.Definition)}; " +
                        $"HitRadius={definition.HitRadiusQuantized}; LethalRadius={definition.LethalRadiusQuantized}.")));
            }

            Result<ObjectKindId> kindResult = ObjectKindId.Create(definition.TargetKind.Value);
            if (!kindResult.IsSuccess || kindResult.Value != definition.TargetKind)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile target kind is invalid.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.MaxHits <= 0 || definition.MaxHits > MaxHitLimit)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile maximum hit count is outside the supported range.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatDefinitionRef(definition.Definition)}; MaxHits={definition.MaxHits}.")));
            }

            if (definition.MaxHitSetSize <= 0 || definition.MaxHitSetSize > MaxHitSetSizeLimit)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile hit set size is outside the supported range.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatDefinitionRef(definition.Definition)}; MaxHitSetSize={definition.MaxHitSetSize}.")));
            }

            if (definition.BaseDamage.Raw < 0 || definition.Penetration.Raw < 0)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile damage and penetration must be non-negative.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (!IsValidSchemaId(definition.DamagePayloadSchema) ||
                definition.DamagePayloadSchemaVersion <= 0)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile damage payload schema or version is invalid.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.TargetLostPolicy is not (ProjectileTargetLostPolicy.Continue
                or ProjectileTargetLostPolicy.Destroy
                or ProjectileTargetLostPolicy.Retarget))
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile target lost policy is not defined.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.RetargetSearchRadiusQuantized < 0 ||
                (definition.TargetLostPolicy == ProjectileTargetLostPolicy.Retarget &&
                    definition.RetargetSearchRadiusQuantized <= 0))
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile retarget search radius is invalid for the target lost policy.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatDefinitionRef(definition.Definition)}; " +
                        $"RetargetSearchRadius={definition.RetargetSearchRadiusQuantized}.")));
            }

            Result<Unit> motionParameterResult = ValidateMotionParameters(definition);
            if (!motionParameterResult.IsSuccess)
            {
                return Result<ProjectileDefinition>.Failure(motionParameterResult.Error);
            }

            ProjectileRngPolicy rng = definition.Rng;
            if (!IsValidIdentifier(rng.StreamName) ||
                rng.StreamVersion <= 0 ||
                !string.Equals(rng.AlgorithmId, ProjectileRngContract.AlgorithmId, StringComparison.Ordinal) ||
                rng.AlgorithmVersion != ProjectileRngContract.AlgorithmVersion ||
                !string.Equals(
                    rng.SeedDerivationId,
                    ProjectileRngContract.SeedDerivationId,
                    StringComparison.Ordinal) ||
                rng.SeedDerivationVersion != ProjectileRngContract.SeedDerivationVersion)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile RNG policy is invalid or uses an unsupported algorithm.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (definition.StateSchema != ProjectileSchemas.StateSchema ||
                definition.StateSchemaVersion != ProjectileSchemas.StateSchemaVersion)
            {
                return Result<ProjectileDefinition>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Projectile definition declares an unsupported state payload schema or version.",
                    FormatDefinitionRef(definition.Definition)));
            }

            return Result<ProjectileDefinition>.Success(CopyDefinition(definition));
        }

        private static Result<Unit> ValidateMotionParameters(ProjectileDefinition definition)
        {
            bool isLinear = definition.MotionModel == ProjectileMotionModelKinds.Linear;
            bool isParabolic = definition.MotionModel == ProjectileMotionModelKinds.Parabolic;
            bool isHoming = definition.MotionModel == ProjectileMotionModelKinds.Homing;
            if (isLinear)
            {
                if (definition.Parabolic is not null ||
                    definition.Homing is not null ||
                    !IsEmptyCustomParameters(definition))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Linear motion definition must not declare other motion parameters.",
                        FormatDefinitionRef(definition.Definition)));
                }
            }
            else if (isParabolic)
            {
                if (definition.Parabolic is null ||
                    definition.Homing is not null ||
                    !IsEmptyCustomParameters(definition))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Parabolic motion definition must declare only parabolic parameters.",
                        FormatDefinitionRef(definition.Definition)));
                }

                if (definition.Frame.Dimension == SpatialDimension.Two &&
                    definition.Parabolic.Acceleration.Z != 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Parabolic acceleration Z must be zero in a 2D spatial frame.",
                        FormatDefinitionRef(definition.Definition)));
                }
            }
            else if (isHoming)
            {
                if (definition.Homing is null ||
                    definition.Parabolic is not null ||
                    !IsEmptyCustomParameters(definition))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Homing motion definition must declare only homing parameters.",
                        FormatDefinitionRef(definition.Definition)));
                }

                if (definition.Homing.MaxTurnPerUnitQuantized < 0 ||
                    definition.Homing.ScatterAmplitudeQuantized < 0 ||
                    definition.Homing.ScatterAmplitudeQuantized >
                        Runtime.HomingMotionModel.MaximumScatterAmplitude)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Homing motion parameters are outside the supported range.",
                        FormatDefinitionRef(definition.Definition)));
                }
            }
            else
            {
                if (definition.Parabolic is not null || definition.Homing is not null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Custom motion definition must not declare built-in motion parameters.",
                        FormatDefinitionRef(definition.Definition)));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static bool IsEmptyCustomParameters(ProjectileDefinition definition)
        {
            return string.IsNullOrEmpty(definition.CustomMotionParameterSchema.Value) &&
                definition.CustomMotionParameterSchemaVersion == 0 &&
                definition.CustomMotionParameters.IsEmpty;
        }

        public static ProjectileDefinition CopyDefinition(ProjectileDefinition definition)
        {
            return definition with
            {
                DamagePayload = definition.DamagePayload,
                CustomMotionParameters = definition.CustomMotionParameters,
                Rng = definition.Rng,
            };
        }

        public static int CompareDefinitionRefs(DefinitionRef left, DefinitionRef right)
        {
            int comparison = left.Id.CompareTo(right.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Version.CompareTo(right.Version);
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.ContentHash, right.ContentHash);
        }

        public static string FormatDefinitionRef(DefinitionRef reference)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Id='{reference.Id.Namespace}.{reference.Id.Name}@" +
                $"{reference.Version.Major}.{reference.Version.Minor}.{reference.Version.Patch}'; " +
                $"Hash='{reference.ContentHash}'.");
        }
    }
}
