using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Spatial.Contracts;

namespace Gsr.Domains.Projectiles.Contracts
{
    /// <summary>
    /// Explicit logical time input for one projectile batch update. <see cref="NowUnits"/> is the current elapsed
    /// units of <see cref="TimeDomain"/>; <see cref="SpeedMultiplier"/> scales the elapsed delta for this update
    /// and must be positive. No wall-clock time participates.
    /// </summary>
    public readonly record struct ProjectileTickInput(
        long Tick,
        TimeDomainId TimeDomain,
        long NowUnits,
        bool IsPaused = false,
        int SpeedMultiplier = 1);

    /// <summary>Typed per-projectile batch error; the projectile state is unchanged when this error is fatal.</summary>
    public sealed record ProjectileBatchError(StableId ProjectileId, GsrError Error);

    /// <summary>
    /// Strongly typed result of one projectile batch update. Intents, events, retired identifiers, and errors are
    /// deterministically ordered by projectile identifier and then by hit distance/target identifier.
    /// </summary>
    public sealed record BatchUpdateResult(
        IReadOnlyList<ProjectileHitIntent> Intents,
        IReadOnlyList<IProjectileEvent> Events,
        IReadOnlyList<StableId> RetiredProjectileIds,
        IReadOnlyList<ProjectileBatchError> Errors,
        int ProcessedCount)
    {
        private readonly IReadOnlyList<ProjectileHitIntent> _intents =
            Intents is null
                ? null!
                : Array.AsReadOnly(Intents.ToArray());
        private readonly IReadOnlyList<IProjectileEvent> _events =
            Events is null
                ? null!
                : Array.AsReadOnly(Events.ToArray());
        private readonly IReadOnlyList<StableId> _retiredProjectileIds =
            RetiredProjectileIds is null
                ? null!
                : Array.AsReadOnly(RetiredProjectileIds.ToArray());
        private readonly IReadOnlyList<ProjectileBatchError> _errors =
            Errors is null
                ? null!
                : Array.AsReadOnly(Errors.ToArray());

        public IReadOnlyList<ProjectileHitIntent> Intents
        {
            get => _intents;
            init => _intents = value is null ? null! : Array.AsReadOnly(value.ToArray());
        }

        public IReadOnlyList<IProjectileEvent> Events
        {
            get => _events;
            init => _events = value is null ? null! : Array.AsReadOnly(value.ToArray());
        }

        public IReadOnlyList<StableId> RetiredProjectileIds
        {
            get => _retiredProjectileIds;
            init => _retiredProjectileIds = value is null ? null! : Array.AsReadOnly(value.ToArray());
        }

        public IReadOnlyList<ProjectileBatchError> Errors
        {
            get => _errors;
            init => _errors = value is null ? null! : Array.AsReadOnly(value.ToArray());
        }

        public static BatchUpdateResult Empty { get; } = new(
            Array.Empty<ProjectileHitIntent>(),
            Array.Empty<IProjectileEvent>(),
            Array.Empty<StableId>(),
            Array.Empty<ProjectileBatchError>(),
            0);
    }
}

namespace Gsr.Domains.Projectiles.Runtime
{
    using Gsr.Domains.Projectiles.Contracts;

    /// <summary>
    /// Deterministic, thread-safe projectile batch processor. All updates are serialized on the owning registry's
    /// single logical committer lock; active projectiles are processed in stable <see cref="StableId"/> order.
    /// <para>
    /// Each projectile integrates its definition motion model with checked integer arithmetic, advances age and
    /// drains remaining lifetime, validates target liveness through the injected resolver, queries only candidate
    /// targets through the injected <see cref="ISpatialQueryService"/> (never implementing collision/LOS/navigation
    /// itself), applies deterministic distance/radius hit checks in <c>(DistanceSquaredQuantized, StableId)</c>
    /// order, enforces the penetration hit-set cap without duplicate hits, emits strongly typed combat intents and
    /// committed events, expires projectiles idempotently, and applies target-lost policies
    /// Continue/Destroy/Retarget with explicit errors rather than silent failures.
    /// </para>
    /// <para>
    /// Random models receive per-projectile deterministic <see cref="IRandomStream"/> lanes restored from the
    /// projectile's persisted <see cref="RngStateDto"/>; the stream is captured back after each step so trajectory
    /// continuation after snapshot restore is identical to uninterrupted execution. A repeated update for the exact
    /// same logical tick and units is an idempotent empty success; backward logical time is rejected without state
    /// change.
    /// </para>
    /// </summary>
    public sealed class ProjectileProcessor
    {
        private readonly ProjectileRegistry _registry;
        private readonly ISpatialQueryService _spatialQueries;
        private readonly IProjectileTargetResolver _targetResolver;
        private readonly IProjectileClock _clock;
        private readonly IRandomService _randomService;

        public ProjectileProcessor(
            ProjectileRegistry registry,
            ISpatialQueryService spatialQueries,
            IProjectileTargetResolver targetResolver,
            IProjectileClock clock,
            IRandomService randomService)
        {
            ArgumentNullException.ThrowIfNull(registry);
            ArgumentNullException.ThrowIfNull(spatialQueries);
            ArgumentNullException.ThrowIfNull(targetResolver);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(randomService);
            _registry = registry;
            _spatialQueries = spatialQueries;
            _targetResolver = targetResolver;
            _clock = clock;
            _randomService = randomService;
        }

        /// <summary>Processes one explicit logical tick/time sample.</summary>
        public Result<BatchUpdateResult> ProcessTick(ProjectileTickInput input)
        {
            if (!ProjectileValidation.IsValidDomainId(input.TimeDomain))
            {
                return Result<BatchUpdateResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile tick time domain is invalid.",
                    $"Domain='{input.TimeDomain.Value}'."));
            }

            if (input.Tick < 0 || input.NowUnits < 0)
            {
                return Result<BatchUpdateResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile tick and units must be non-negative.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Tick={input.Tick}; NowUnits={input.NowUnits}.")));
            }

            if (input.SpeedMultiplier <= 0)
            {
                return Result<BatchUpdateResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile tick speed multiplier must be positive.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"SpeedMultiplier={input.SpeedMultiplier}.")));
            }

            lock (_registry.SyncRoot)
            {
                bool hasWatermark = _registry.TryGetWatermark(input.TimeDomain, out ProjectileDomainWatermark? watermark);
                if (hasWatermark)
                {
                    if (watermark.LastTick > input.Tick || watermark.LastUnits > input.NowUnits)
                    {
                        return Result<BatchUpdateResult>.Failure(new GsrError(
                            ErrorCode.DomainRejected,
                            "Logical time moved backwards for the projectile time domain.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"Domain='{input.TimeDomain.Value}'; " +
                                $"LastTick={watermark.LastTick}; RequestedTick={input.Tick}; " +
                                $"LastUnits={watermark.LastUnits}; RequestedUnits={input.NowUnits}.")));
                    }

                    if (watermark.LastTick == input.Tick && watermark.LastUnits == input.NowUnits)
                    {
                        return Result<BatchUpdateResult>.Success(BatchUpdateResult.Empty);
                    }
                }

                if (input.IsPaused)
                {
                    _registry.SetWatermark(input.TimeDomain, input.Tick, input.NowUnits);
                    return Result<BatchUpdateResult>.Success(BatchUpdateResult.Empty);
                }

                List<ProjectileRecord> activeRecords = _registry.CloneActiveRecordsSorted();
                List<ProjectileRecord> domainRecords = new();
                List<long> deltas = new();
                long baselineUnits = hasWatermark ? watermark!.LastUnits : 0;
                for (int index = 0; index < activeRecords.Count; index++)
                {
                    ProjectileRecord record = activeRecords[index];
                    if (record.TimeDomain != input.TimeDomain)
                    {
                        continue;
                    }

                    long launchBaseline = hasWatermark
                        ? Math.Max(record.LaunchUnits, baselineUnits)
                        : record.LaunchUnits;
                    Int128 rawDelta = (Int128)input.NowUnits - launchBaseline;
                    if (rawDelta < 0)
                    {
                        rawDelta = 0;
                    }

                    Int128 scaledDelta = rawDelta * input.SpeedMultiplier;
                    if (scaledDelta > long.MaxValue)
                    {
                        return Result<BatchUpdateResult>.Failure(new GsrError(
                            ErrorCode.BudgetExceeded,
                            "Projectile time delta overflowed Int64.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"ProjectileId={ProjectileInstanceValidation.FormatStableId(record.ProjectileId)}; " +
                                $"RawDelta={rawDelta}; SpeedMultiplier={input.SpeedMultiplier}.")));
                    }

                    domainRecords.Add(record);
                    deltas.Add((long)scaledDelta);
                }

                List<ProjectileHitIntent> intents = new();
                List<IProjectileEvent> events = new();
                List<StableId> retiredIds = new();
                List<ProjectileBatchError> errors = new();
                long nextSequence = _registry.NextEventSequence;
                int processedCount = 0;
                for (int index = 0; index < domainRecords.Count; index++)
                {
                    ProjectileRecord original = domainRecords[index];
                    processedCount++;
                    RecordOutcome outcome = ProcessOne(original, deltas[index], input, nextSequence);
                    if (outcome.Fatal)
                    {
                        errors.Add(new ProjectileBatchError(original.ProjectileId, outcome.Error));
                        continue;
                    }

                    if (outcome.Changed || outcome.Intents.Count > 0 || outcome.Events.Count > 0)
                    {
                        Result<Unit> commitResult = _registry.CommitProcessedRecord(
                            original,
                            outcome.Draft!,
                            outcome.Events,
                            outcome.NextSequence);
                        if (!commitResult.IsSuccess)
                        {
                            errors.Add(new ProjectileBatchError(original.ProjectileId, commitResult.Error));
                            continue;
                        }

                        nextSequence = outcome.NextSequence;
                        for (int errorIndex = 0; errorIndex < outcome.Errors.Count; errorIndex++)
                        {
                            errors.Add(outcome.Errors[errorIndex]);
                        }

                        for (int intentIndex = 0; intentIndex < outcome.Intents.Count; intentIndex++)
                        {
                            intents.Add(outcome.Intents[intentIndex]);
                        }

                        for (int eventIndex = 0; eventIndex < outcome.Events.Count; eventIndex++)
                        {
                            events.Add(outcome.Events[eventIndex]);
                        }

                        if (outcome.Retired)
                        {
                            retiredIds.Add(original.ProjectileId);
                        }
                    }
                }

                _registry.SetWatermark(input.TimeDomain, input.Tick, input.NowUnits);
                return Result<BatchUpdateResult>.Success(new BatchUpdateResult(
                    Array.AsReadOnly(intents.ToArray()),
                    Array.AsReadOnly(events.ToArray()),
                    Array.AsReadOnly(retiredIds.ToArray()),
                    Array.AsReadOnly(errors.ToArray()),
                    processedCount));
            }
        }

        /// <summary>Convenience overload accepting explicit logical time-domain tick and units.</summary>
        public Result<BatchUpdateResult> ProcessTick(
            TimeDomainId timeDomain,
            long tick,
            long nowUnits,
            bool isPaused = false,
            int speedMultiplier = 1)
        {
            return ProcessTick(new ProjectileTickInput(
                tick,
                timeDomain,
                nowUnits,
                isPaused,
                speedMultiplier));
        }

        /// <summary>
        /// Reads the injected logical clock for <paramref name="timeDomain"/> and processes that sample. Never reads
        /// wall-clock time.
        /// </summary>
        public Result<BatchUpdateResult> Advance(TimeDomainId timeDomain)
        {
            if (!ProjectileValidation.IsValidDomainId(timeDomain))
            {
                return Result<BatchUpdateResult>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Projectile advance time domain is invalid.",
                    $"Domain='{timeDomain.Value}'."));
            }

            Result<ProjectileTimeReading> clockResult = _clock.GetNow(timeDomain);
            if (!clockResult.IsSuccess)
            {
                return Result<BatchUpdateResult>.Failure(clockResult.Error);
            }

            ProjectileTimeReading reading = clockResult.Value;
            return ProcessTick(new ProjectileTickInput(
                reading.Tick,
                timeDomain,
                reading.Units,
                reading.IsPaused,
                reading.SpeedMultiplier));
        }

        /// <summary>Captures the registry snapshot through the processor boundary.</summary>
        public ProjectileSnapshot CaptureSnapshot() => _registry.ExportSnapshot();

        /// <summary>
        /// Restores logical registry state from a snapshot. Spatial/collision indexes and projections are rebuilt
        /// by the caller after restore; in-flight trajectories, RNG lanes, hit sets, and lifetimes continue
        /// identically.
        /// </summary>
        public Result<Unit> RestoreSnapshot(ProjectileSnapshot? snapshot) => _registry.RestoreSnapshot(snapshot);

        private RecordOutcome ProcessOne(
            ProjectileRecord original,
            long deltaUnits,
            ProjectileTickInput input,
            long nextSequence)
        {
            ProjectileRecord draft = original.Clone();
            List<ProjectileHitIntent> intents = new();
            List<IProjectileEvent> events = new();
            List<ProjectileBatchError> errors = new();
            long sequence = nextSequence;
            bool changed = false;
            bool retired = false;

            Result<ProjectileDefinition> definitionResult = _registry.Definitions.Get(draft.Definition);
            if (!definitionResult.IsSuccess)
            {
                return RecordOutcome.Failure(definitionResult.Error);
            }

            ProjectileDefinition definition = definitionResult.Value;
            if (draft.Version > long.MaxValue - 8)
            {
                return RecordOutcome.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Projectile version overflowed Int64.",
                    ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
            }

            Result<IMotionModel> modelResult = _registry.ResolveMotionModel(definition.MotionModel);
            if (!modelResult.IsSuccess)
            {
                return RecordOutcome.Failure(modelResult.Error);
            }

            IMotionModel model = modelResult.Value;
            if (draft.Position.Frame != definition.Frame.Id)
            {
                return RecordOutcome.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Projectile position frame does not match its definition frame.",
                    ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
            }

            bool targetAlive = false;
            if (draft.Target is { } trackedTarget)
            {
                Result<ProjectileTargetStatus> statusResult = _targetResolver.ValidateTarget(trackedTarget);
                if (!statusResult.IsSuccess)
                {
                    return RecordOutcome.Failure(statusResult.Error);
                }

                ProjectileTargetStatus status = statusResult.Value;
                if (status.Target != trackedTarget)
                {
                    return RecordOutcome.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Projectile target resolver returned a different target identity.",
                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                }

                if (status.State == ProjectileTargetState.Alive)
                {
                    targetAlive = true;
                }
                else if (status.State == ProjectileTargetState.Missing)
                {
                    switch (definition.TargetLostPolicy)
                    {
                        case ProjectileTargetLostPolicy.Continue:
                            bool holdReference = definition.MotionModel == ProjectileMotionModelKinds.Homing &&
                                definition.Homing is { HoldTargetReferenceOnLoss: true };
                            if (!holdReference)
                            {
                                draft.Target = null;
                                draft.Version = checked(draft.Version + 1);
                                changed = true;
                            }

                            break;
                        case ProjectileTargetLostPolicy.Destroy:
                            RetireDraft(draft, "TargetLost", input.Tick, ref sequence, events);
                            retired = true;
                            changed = true;
                            break;
                        case ProjectileTargetLostPolicy.Retarget:
                            Result<ObjectRef> selectResult = _targetResolver.SelectRetargetTarget(
                                new ProjectileRetargetQuery(
                                    draft.ProjectileId,
                                    draft.Owner,
                                    draft.Definition,
                                    draft.Position,
                                    definition.TargetKind,
                                    definition.RetargetSearchRadiusQuantized,
                                    trackedTarget,
                                    input.Tick));
                            if (!selectResult.IsSuccess)
                            {
                                errors.Add(new ProjectileBatchError(draft.ProjectileId, selectResult.Error));
                                RetireDraft(draft, "RetargetFailed", input.Tick, ref sequence, events);
                                retired = true;
                                changed = true;
                                break;
                            }

                            Result<ProjectileTargetStatus> replacementStatus =
                                _targetResolver.ValidateTarget(selectResult.Value);
                            if (!replacementStatus.IsSuccess ||
                                replacementStatus.Value.State != ProjectileTargetState.Alive ||
                                replacementStatus.Value.Target != selectResult.Value)
                            {
                                GsrError replacementError = replacementStatus.IsSuccess
                                    ? new GsrError(
                                        ErrorCode.DomainRejected,
                                        "Retarget resolver selected an unavailable target.",
                                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId))
                                    : replacementStatus.Error;
                                errors.Add(new ProjectileBatchError(draft.ProjectileId, replacementError));
                                RetireDraft(draft, "RetargetFailed", input.Tick, ref sequence, events);
                                retired = true;
                                changed = true;
                                break;
                            }

                            draft.Target = selectResult.Value;
                            draft.Version = checked(draft.Version + 1);
                            changed = true;
                            targetAlive = true;
                            break;
                        default:
                            return RecordOutcome.Failure(new GsrError(
                                ErrorCode.CoreInvariantViolation,
                                "Projectile target lost policy is not defined.",
                                ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                    }
                }
                else
                {
                    return RecordOutcome.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Projectile target resolver returned an undefined target state.",
                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                }
            }

            if (!retired && deltaUnits > 0)
            {
                SpatialAnchor? targetAnchor = null;
                if (model.RequiresTargetAnchor && draft.Target is { } anchorTarget && targetAlive)
                {
                    Result<SpatialAnchor> anchorResult = _spatialQueries.GetAnchor(anchorTarget);
                    if (!anchorResult.IsSuccess)
                    {
                        return RecordOutcome.Failure(anchorResult.Error);
                    }

                    if (anchorResult.Value is null)
                    {
                        return RecordOutcome.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Spatial query service returned a null target anchor.",
                            ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                    }

                    if (anchorResult.Value.Frame != draft.Position.Frame)
                    {
                        return RecordOutcome.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Spatial target anchor frame does not match the projectile frame.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"{ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)}; " +
                                $"ProjectileFrame='{draft.Position.Frame.Value}'; " +
                                $"TargetFrame='{anchorResult.Value.Frame.Value}'.")));
                    }

                    targetAnchor = anchorResult.Value;
                }

                IRandomStream? randomStream = null;
                if (model.RequiresRandomStream)
                {
                    RngStreamKey streamKey = ProjectileInstanceValidation.CreateRngStreamKey(
                        _registry.World,
                        draft.ProjectileId,
                        definition.Rng);
                    Result<IRandomStream> streamResult = _randomService.Restore(streamKey, draft.RngState);
                    if (!streamResult.IsSuccess)
                    {
                        return RecordOutcome.Failure(streamResult.Error);
                    }

                    randomStream = streamResult.Value;
                }

                Result<ProjectileMotionStep> stepResult = model.Step(new ProjectileMotionStepContext(
                    definition,
                    draft.ProjectileId,
                    draft.Owner,
                    draft.Target,
                    draft.Position,
                    draft.Velocity,
                    draft.AgeUnits,
                    deltaUnits,
                    targetAnchor,
                    randomStream));
                if (!stepResult.IsSuccess)
                {
                    return RecordOutcome.Failure(stepResult.Error);
                }

                ProjectileMotionStep step = stepResult.Value;
                if (step is null || step.Position is null || step.Position.Frame != draft.Position.Frame)
                {
                    return RecordOutcome.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Motion model returned an invalid anchor or frame.",
                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                }

                if (definition.Frame.Dimension == SpatialDimension.Two &&
                    (step.Position.Coordinate.Z != 0 || step.Velocity.Z != 0))
                {
                    return RecordOutcome.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Motion model returned a non-zero Z value in a 2D frame.",
                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                }

                if (randomStream is not null)
                {
                    draft.RngState = randomStream.Capture();
                }

                Int128 nextAge = (Int128)draft.AgeUnits + deltaUnits;
                if (nextAge > long.MaxValue)
                {
                    return RecordOutcome.Failure(new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Projectile age overflowed Int64.",
                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId)));
                }

                Int128 nextRemaining = (Int128)draft.RemainingLifetimeUnits - deltaUnits;
                draft.Position = step.Position;
                draft.Velocity = step.Velocity;
                draft.AgeUnits = (long)nextAge;
                draft.RemainingLifetimeUnits = nextRemaining <= 0 ? 0 : (long)nextRemaining;
                draft.Version = checked(draft.Version + 1);
                changed = true;
            }

            if (!retired)
            {
                GsrError? hitError = ApplyHits(
                    draft,
                    definition,
                    input,
                    ref sequence,
                    intents,
                    events,
                    errors,
                    out bool hitRetired);
                if (hitError.HasValue)
                {
                    return RecordOutcome.Failure(hitError.Value);
                }

                retired = hitRetired;
                if (retired || draft.HitTargets.Count != original.HitTargets.Count)
                {
                    changed = true;
                }
            }

            if (!retired && draft.RemainingLifetimeUnits <= 0)
            {
                draft.Lifecycle = ProjectileLifecycleState.Expired;
                draft.RetirementReason = "LifetimeExpired";
                draft.RetiredTick = input.Tick;
                draft.Version = checked(draft.Version + 1);
                events.Add(new ProjectileExpired(
                    draft.ProjectileId,
                    draft.Owner,
                    draft.Definition,
                    draft.Position,
                    input.Tick,
                    sequence++,
                    draft.Causality));
                retired = true;
                changed = true;
            }

            return new RecordOutcome(
                fatal: false,
                error: default,
                draft: draft,
                intents: intents,
                events: events,
                errors: errors,
                retired: retired,
                changed: changed,
                nextSequence: sequence);
        }

        private GsrError? ApplyHits(
            ProjectileRecord draft,
            ProjectileDefinition definition,
            ProjectileTickInput input,
            ref long sequence,
            List<ProjectileHitIntent> intents,
            List<IProjectileEvent> events,
            List<ProjectileBatchError> errors,
            out bool hitRetired)
        {
            hitRetired = false;
            int hitLimit = Math.Min(definition.MaxHits, definition.MaxHitSetSize);
            if (draft.HitTargets.Count >= hitLimit)
            {
                return null;
            }

            int maxResults = Math.Min(10_000, Math.Max(1, definition.MaxHitSetSize + draft.HitTargets.Count));
            SpatialQuery query = new(
                draft.Position.Frame,
                draft.Position.Coordinate,
                definition.HitRadiusQuantized,
                definition.TargetKind,
                maxResults);
            Result<IReadOnlyList<SpatialCandidate>> queryResult = _spatialQueries.QueryRadius(query);
            if (!queryResult.IsSuccess)
            {
                return queryResult.Error;
            }

            IReadOnlyList<SpatialCandidate> rawCandidates = queryResult.Value;
            if (rawCandidates is null)
            {
                return new GsrError(
                    ErrorCode.CorruptData,
                    "Spatial query returned a null candidate list.",
                    ProjectileInstanceValidation.FormatStableId(draft.ProjectileId));
            }

            List<SpatialCandidate> candidates = new(rawCandidates.Count);
            for (int index = 0; index < rawCandidates.Count; index++)
            {
                SpatialCandidate? candidate = rawCandidates[index];
                if (candidate is null)
                {
                    return new GsrError(
                        ErrorCode.CorruptData,
                        "Spatial query returned a null candidate entry.",
                        ProjectileInstanceValidation.FormatStableId(draft.ProjectileId));
                }

                candidates.Add(candidate);
            }

            candidates.Sort(CompareCandidates);
            UInt128 radiusSquared = Square(definition.HitRadiusQuantized);
            UInt128 lethalSquared = Square(definition.LethalRadiusQuantized);
            for (int index = 0; index < candidates.Count; index++)
            {
                if (draft.HitTargets.Count >= hitLimit)
                {
                    break;
                }

                SpatialCandidate candidate = candidates[index];
                ObjectRef target = candidate.Target;
                if (target == draft.Owner ||
                    target.World != _registry.World ||
                    target.Kind != definition.TargetKind ||
                    draft.ContainsHit(target) ||
                    candidate.DistanceSquaredQuantized > radiusSquared)
                {
                    continue;
                }

                Result<ProjectileTargetStatus> statusResult = _targetResolver.ValidateTarget(target);
                if (!statusResult.IsSuccess)
                {
                    errors.Add(new ProjectileBatchError(draft.ProjectileId, statusResult.Error));
                    continue;
                }

                ProjectileTargetStatus status = statusResult.Value;
                if (status.Target != target || status.State != ProjectileTargetState.Alive)
                {
                    continue;
                }

                bool withinLethalRadius = candidate.DistanceSquaredQuantized <= lethalSquared;
                draft.AddHit(target);
                draft.Version = checked(draft.Version + 1);
                long hitOrdinal = draft.HitTargets.Count;
                intents.Add(new ProjectileHitIntent(
                    draft.ProjectileId,
                    draft.Owner,
                    draft.Definition,
                    target,
                    draft.Position,
                    draft.Velocity,
                    definition.BaseDamage,
                    definition.Penetration,
                    definition.DamagePayloadSchema,
                    definition.DamagePayloadSchemaVersion,
                    definition.DamagePayload,
                    withinLethalRadius,
                    draft.Causality,
                    input.Tick,
                    hitOrdinal));
                events.Add(new ProjectileHit(
                    draft.ProjectileId,
                    draft.Owner,
                    draft.Definition,
                    target,
                    draft.Position,
                    draft.Velocity,
                    hitOrdinal,
                    withinLethalRadius,
                    input.Tick,
                    sequence++,
                    draft.Causality));
                if (draft.HitTargets.Count >= hitLimit)
                {
                    RetireDraft(draft, "HitLimit", input.Tick, ref sequence, events);
                    hitRetired = true;
                    break;
                }
            }

            return null;
        }

        private static void RetireDraft(
            ProjectileRecord draft,
            string reason,
            long tick,
            ref long sequence,
            List<IProjectileEvent> events)
        {
            draft.Lifecycle = ProjectileLifecycleState.Retired;
            draft.RetirementReason = reason;
            draft.RetiredTick = tick;
            draft.Version = checked(draft.Version + 1);
            events.Add(new ProjectileRetired(
                draft.ProjectileId,
                draft.Owner,
                draft.Definition,
                reason,
                draft.Position,
                tick,
                sequence++,
                draft.Causality));
        }

        private static UInt128 Square(long radius)
        {
            if (radius <= 0)
            {
                return 0;
            }

            return checked((UInt128)(ulong)radius * (ulong)radius);
        }

        private static int CompareCandidates(SpatialCandidate left, SpatialCandidate right)
        {
            int comparison = left.DistanceSquaredQuantized.CompareTo(right.DistanceSquaredQuantized);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Target.Id.CompareTo(right.Target.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Target.Kind.Value, right.Target.Kind.Value);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Target.World.High.CompareTo(right.Target.World.High);
            return comparison != 0
                ? comparison
                : left.Target.World.Low.CompareTo(right.Target.World.Low);
        }

        private sealed class RecordOutcome
        {
            public RecordOutcome(
                bool fatal,
                GsrError error,
                ProjectileRecord? draft,
                IReadOnlyList<ProjectileHitIntent> intents,
                IReadOnlyList<IProjectileEvent> events,
                IReadOnlyList<ProjectileBatchError> errors,
                bool retired,
                bool changed,
                long nextSequence)
            {
                Fatal = fatal;
                Error = error;
                Draft = draft;
                Intents = intents;
                Events = events;
                Errors = errors;
                Retired = retired;
                Changed = changed;
                NextSequence = nextSequence;
            }

            public bool Fatal { get; }

            public GsrError Error { get; }

            public ProjectileRecord? Draft { get; }

            public IReadOnlyList<ProjectileHitIntent> Intents { get; }

            public IReadOnlyList<IProjectileEvent> Events { get; }

            public IReadOnlyList<ProjectileBatchError> Errors { get; }

            public bool Retired { get; }

            public bool Changed { get; }

            public long NextSequence { get; }

            public static RecordOutcome Failure(GsrError error)
            {
                return new RecordOutcome(
                    fatal: true,
                    error,
                    draft: null,
                    Array.Empty<ProjectileHitIntent>(),
                    Array.Empty<IProjectileEvent>(),
                    Array.Empty<ProjectileBatchError>(),
                    retired: false,
                    changed: false,
                    nextSequence: 0);
            }
        }
    }

    /// <summary>
    /// Typed capture/restore bridge for a Persistence composition adapter. This assembly intentionally does not
    /// reference Persistence.Abstractions, so no ISnapshotParticipant is implemented; capture returns the explicit
    /// <see cref="ProjectileSnapshot"/> DTO and restore validates and atomically replaces logical state while leaving
    /// spatial/collision/projection rebuilds to the caller.
    /// </summary>
    public sealed class ProjectileSnapshotParticipant
    {
        public const string ParticipantIdValue = "gsr.projectiles";
        public const int CaptureOrderValue = 600;

        private readonly ProjectileRegistry _registry;

        public ProjectileSnapshotParticipant(ProjectileRegistry registry)
        {
            ArgumentNullException.ThrowIfNull(registry);
            _registry = registry;
        }

        public string ParticipantId => ParticipantIdValue;

        public int CaptureOrder => CaptureOrderValue;

        public ProjectileSnapshot Capture() => _registry.ExportSnapshot();

        public Result<Unit> Restore(ProjectileSnapshot? snapshot) => _registry.RestoreSnapshot(snapshot);
    }
}
