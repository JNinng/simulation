using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Domains.Combat.Contracts;

namespace Gsr.Domains.Combat.Runtime;

/// <summary>
/// Deterministic, thread-safe Combat damage pipeline implementing API-DOMAIN-001 and optional explicit idempotency.
/// A single logical committer lock serializes resolutions and the idempotency ledger.
/// <para>
/// Fixed stages always execute once each in ordinal order: TargetValidation(0), HitResolution(10), PreDamage(20),
/// RedirectAndShare(30), Mitigation(40), ShieldAbsorbReflect(50), HealthResourceCommit(60), LethalIntercept(70),
/// DeathCommit(80), PublishEvents(90). Hooks registered for a stage run in deterministic order: higher
/// <see cref="IDamageStageHook.Priority"/> first, then <see cref="IDamageStageHook.HookId"/> ordinal ascending.
/// Duplicate hook identifiers are rejected at construction. Hook failure, thrown exception, unauthorized/illegal
/// mutation, budget exhaustion, redirect cycle or depth violation rolls back the entire damage transaction: health
/// store, death flags and event lists are all unchanged.
/// </para>
/// <para>
/// Stage semantics and <see cref="DamageStageResult"/> quantities:
/// TargetValidation checks refs/world/causality/components/immunity/target query/health existence/liveness/version and
/// records raw total; HitResolution records raw total before → after (Cancel zeroes components); PreDamage records
/// raw total before → after hook component edits/cancel; RedirectAndShare records raw total before → retained parent
/// total after and creates child packets for shares; Mitigation records total before → after resistance/penetration;
/// ShieldAbsorbReflect records total before → remaining after shield absorption/reflection; HealthResourceCommit
/// records health before → after; LethalIntercept records health before → after pending lethal prevention;
/// DeathCommit records health before → after and commits death at most once; PublishEvents records total positive
/// applied health damage and event counts.
/// </para>
/// <para>
/// Mitigation formula (checked Fixed64): effectiveResistance = max(0, resistance - penetration),
/// afterMitigation = RawAmount * (1 - effectiveResistance) with ToEven rounding. Health commit applies damage in
/// component ordinal order and caps actual health loss at remaining health; AmountApplied is the positive committed
/// health damage attributed to the component, HealthDelta = -AmountApplied. Death is committed only when positive
/// damage reduced health to zero and LethalIntercept did not prevent it. TargetVersion increments once per target
/// when health, shield or death state changes. Events are returned in the result only after atomic store commit.
/// </para>
/// </summary>
public sealed class DamagePipeline : ICombatService, IIdempotentCombatService
{
    private static readonly DamageStage[] StageOrder =
    [
        DamageStage.TargetValidation,
        DamageStage.HitResolution,
        DamageStage.PreDamage,
        DamageStage.RedirectAndShare,
        DamageStage.Mitigation,
        DamageStage.ShieldAbsorbReflect,
        DamageStage.HealthResourceCommit,
        DamageStage.LethalIntercept,
        DamageStage.DeathCommit,
        DamageStage.PublishEvents,
    ];

    private readonly object _sync = new();
    private readonly HealthResourceStore _healthStore;
    private readonly ICombatTargetQuery? _targetQuery;
    private readonly ICombatTargetVersionSource? _versionSource;
    private readonly IDamageResistanceQuery? _resistanceQuery;
    private readonly IDamageImmunityQuery? _immunityQuery;
    private readonly IShieldReflectionQuery? _reflectionQuery;
    private readonly DamagePipelineOptions _options;
    private readonly Dictionary<DamageStage, IReadOnlyList<IDamageStageHook>> _hooksByStage = new();
    private readonly Dictionary<string, IdempotencyEntry> _idempotency = new(StringComparer.Ordinal);

    public DamagePipeline(
        HealthResourceStore healthStore,
        IReadOnlyList<IDamageStageHook>? hooks = null,
        ICombatTargetQuery? targetQuery = null,
        ICombatTargetVersionSource? versionSource = null,
        IDamageResistanceQuery? resistanceQuery = null,
        IDamageImmunityQuery? immunityQuery = null,
        IShieldReflectionQuery? reflectionQuery = null,
        DamagePipelineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(healthStore);
        _healthStore = healthStore;
        _targetQuery = targetQuery;
        _versionSource = versionSource;
        _resistanceQuery = resistanceQuery;
        _immunityQuery = immunityQuery;
        _reflectionQuery = reflectionQuery;

        DamagePipelineOptions effectiveOptions = options ?? DamagePipelineOptions.Default;
        Result<Unit> optionValidation = effectiveOptions.Validate();
        if (!optionValidation.IsSuccess)
        {
            throw new ArgumentException(optionValidation.Error.Message, nameof(options));
        }

        _options = effectiveOptions;

        Dictionary<DamageStage, List<IDamageStageHook>> byStage = new();
        foreach (DamageStage stage in StageOrder)
        {
            byStage.Add(stage, new List<IDamageStageHook>());
        }

        HashSet<string> hookIds = new(StringComparer.Ordinal);
        if (hooks is not null)
        {
            foreach (IDamageStageHook? hook in hooks)
            {
                if (hook is null)
                {
                    throw new ArgumentException("Hook list contains a null entry.", nameof(hooks));
                }

                if (string.IsNullOrWhiteSpace(hook.HookId))
                {
                    throw new ArgumentException("HookId must be non-empty.", nameof(hooks));
                }

                if (!hookIds.Add(hook.HookId))
                {
                    throw new ArgumentException(
                        $"Duplicate damage hook identifier '{hook.HookId}'.",
                        nameof(hooks));
                }

                if (!IsDefinedStage(hook.Stage))
                {
                    throw new ArgumentException(
                        $"Hook '{hook.HookId}' declares undefined damage stage {(byte)hook.Stage}.",
                        nameof(hooks));
                }

                byStage[hook.Stage].Add(hook);
            }
        }

        foreach (DamageStage stage in StageOrder)
        {
            List<IDamageStageHook> stageHooks = byStage[stage];
            if (stageHooks.Count > effectiveOptions.MaxHooksPerStage)
            {
                throw new ArgumentException(
                    $"Stage {stage} declares {stageHooks.Count} hooks, exceeding MaxHooksPerStage " +
                    $"{effectiveOptions.MaxHooksPerStage}.",
                    nameof(hooks));
            }

            stageHooks.Sort(CompareHooks);
            _hooksByStage.Add(stage, Array.AsReadOnly(stageHooks.ToArray()));
        }
    }

    public DamageResult Resolve(DamagePacket packet, in CombatReadContext context)
    {
        if (packet is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Damage packet is null.");
        }

        string fingerprint = ComputeFingerprint(packet, context);
        string derivedKey = "gsr.combat.derived:" + fingerprint;
        lock (_sync)
        {
            if (_idempotency.TryGetValue(derivedKey, out IdempotencyEntry? existing))
            {
                if (string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return existing.Result;
                }

                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "Derived idempotency key collided with different damage content.");
            }

            DamageResult result = ExecuteLocked(packet, context);
            if (result.Succeeded)
            {
                _idempotency.Add(derivedKey, new IdempotencyEntry(fingerprint, result));
            }

            return result;
        }
    }

    public DamageResult Resolve(
        DamagePacket packet,
        in CombatReadContext context,
        IdempotencyKey idempotencyKey)
    {
        if (packet is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Damage packet is null.");
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey.Value))
        {
            return Failure(ErrorCode.InvalidArgument, "Idempotency key must be non-empty.");
        }

        string fingerprint = ComputeFingerprint(packet, context);
        lock (_sync)
        {
            if (_idempotency.TryGetValue(idempotencyKey.Value, out IdempotencyEntry? existing))
            {
                if (string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return existing.Result;
                }

                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "Idempotency key was already used for different damage content.",
                    $"IdempotencyKey: '{idempotencyKey.Value}'.");
            }

            DamageResult result = ExecuteLocked(packet, context);
            if (result.Succeeded)
            {
                _idempotency.Add(
                    idempotencyKey.Value,
                    new IdempotencyEntry(fingerprint, result));
            }

            return result;
        }
    }

    private DamageResult ExecuteLocked(DamagePacket packet, CombatReadContext context)
    {
        try
        {
            return ExecuteTransactionCore(packet, context);
        }
        catch (OverflowException exception)
        {
            return Failure(
                ErrorCode.DomainRejected,
                "Damage resolution overflowed Fixed64.",
                exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Failure(
                ErrorCode.InternalError,
                "Damage resolution failed unexpectedly.",
                $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private DamageResult ExecuteTransactionCore(DamagePacket packet, CombatReadContext readContext)
    {
        ResolutionTransaction tx = new(readContext, _options.MaxTransferDepth);
        DamageResult? failure = ProcessTargetPacket(tx, packet, targetAlreadyReserved: false);
        if (failure is not null)
        {
            return failure;
        }

        List<HealthStateUpdate> updates = new();
        foreach (KeyValuePair<ObjectRef, HealthResourceState> pair in tx.Working)
        {
            HealthResourceState original = tx.Originals[pair.Key];
            if (!pair.Value.Equals(original))
            {
                updates.Add(new HealthStateUpdate(original, pair.Value));
            }
        }

        updates.Sort((left, right) =>
            CombatContractValidation.CompareObjectRef(left.Updated.Target, right.Updated.Target));
        if (updates.Count > 0)
        {
            Result<Unit> commit = _healthStore.CommitBatch(updates);
            if (!commit.IsSuccess)
            {
                return Failure(commit.Error);
            }
        }

        if (tx.Breakdowns.Count == 0)
        {
            return Failure(
                ErrorCode.CoreInvariantViolation,
                "Successful damage resolution produced no breakdown.");
        }

        IReadOnlyList<DamageBreakdown> breakdowns = Array.AsReadOnly(tx.Breakdowns.ToArray());
        IReadOnlyList<DamageResolved> damageEvents = Array.AsReadOnly(tx.DamageEvents.ToArray());
        IReadOnlyList<DeathCommitted> deathEvents = Array.AsReadOnly(tx.DeathEvents.ToArray());
        IReadOnlyList<IGameEvent> events = Array.AsReadOnly(tx.Events.ToArray());
        return new DamageResult(true, tx.Breakdowns[0], ErrorCode.None, null)
        {
            Breakdowns = breakdowns,
            DamageEvents = damageEvents,
            DeathEvents = deathEvents,
            Events = events,
        };
    }

    private DamageResult? ProcessTargetPacket(
        ResolutionTransaction tx,
        DamagePacket packet,
        bool targetAlreadyReserved)
    {
        const DamageStage validationStage = DamageStage.TargetValidation;
        if (!CombatContractValidation.IsValidObjectRef(packet.Source))
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Source ObjectRef is empty or invalid.");
        }

        if (!CombatContractValidation.IsValidObjectRef(packet.Target))
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Target ObjectRef is empty or invalid.");
        }

        if (packet.Source.World != packet.Target.World)
        {
            return StageFailure(
                validationStage,
                ErrorCode.WrongWorld,
                "Source and target belong to different worlds.",
                $"SourceWorld: '{FormatWorld(packet.Source.World)}'; " +
                $"TargetWorld: '{FormatWorld(packet.Target.World)}'.");
        }

        if (packet.AttackSource is { } attackSource)
        {
            if (!CombatContractValidation.IsValidObjectRef(attackSource))
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.ValidationFailed,
                    "AttackSource ObjectRef is empty or invalid.");
            }

            if (attackSource.World != packet.Target.World)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.WrongWorld,
                    "AttackSource belongs to a different world.",
                    $"AttackSourceWorld: '{FormatWorld(attackSource.World)}'.");
            }
        }

        if (packet.Causality.Value.IsEmpty)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Damage packet CausalityId is empty.");
        }

        if (tx.Context.Causality.Value.IsEmpty)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Combat read context CausalityId is empty.");
        }

        if (tx.Context.Causality != packet.Causality)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Combat read context CausalityId does not match the damage packet.");
        }

        if (tx.Context.Tick < 0)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Combat read context tick must be non-negative.",
                $"Tick: {tx.Context.Tick}.");
        }

        if (packet.TransferDepth < 0)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Damage packet transfer depth must be non-negative.",
                $"TransferDepth: {packet.TransferDepth}.");
        }

        if (packet.TransferDepth > tx.MaxTransferDepth)
        {
            return StageFailure(
                validationStage,
                ErrorCode.BudgetExceeded,
                "Damage packet transfer depth exceeds MaxTransferDepth.",
                $"TransferDepth: {packet.TransferDepth}; MaxTransferDepth: {tx.MaxTransferDepth}.");
        }

        if (packet.Components is null)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Damage packet components list is null.");
        }

        if (packet.Components.Count == 0)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ValidationFailed,
                "Damage packet must contain at least one component.");
        }

        if (packet.Components.Count > _options.MaxComponentsPerPacket)
        {
            return StageFailure(
                validationStage,
                ErrorCode.BudgetExceeded,
                "Damage packet component count exceeds MaxComponentsPerPacket.",
                $"Components: {packet.Components.Count}; " +
                $"MaxComponentsPerPacket: {_options.MaxComponentsPerPacket}.");
        }

        Fixed64 rawTotal = Fixed64.Zero;
        try
        {
            foreach (DamageComponent? component in packet.Components)
            {
                if (component is null)
                {
                    return StageFailure(
                        validationStage,
                        ErrorCode.ValidationFailed,
                        "Damage packet contains a null component.");
                }

                if (!component.Type.IsValid)
                {
                    return StageFailure(
                        validationStage,
                        ErrorCode.ValidationFailed,
                        "Damage component type is invalid.",
                        $"Type: '{component.Type.Value}'.");
                }

                if (component.RawAmount.Raw < 0)
                {
                    return StageFailure(
                        validationStage,
                        ErrorCode.ValidationFailed,
                        "Damage component raw amount must be non-negative.",
                        $"RawAmount: {component.RawAmount.Raw}.");
                }

                if (component.Penetration.Raw < 0)
                {
                    return StageFailure(
                        validationStage,
                        ErrorCode.ValidationFailed,
                        "Damage component penetration must be non-negative.",
                        $"Penetration: {component.Penetration.Raw}.");
                }

                rawTotal = FixedMath.Add(rawTotal, component.RawAmount);
            }
        }
        catch (OverflowException exception)
        {
            return StageFailure(
                validationStage,
                ErrorCode.DomainRejected,
                "Damage component raw total overflowed Fixed64.",
                exception.Message);
        }

        if (!targetAlreadyReserved)
        {
            if (tx.Visited.Contains(packet.Target))
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.DomainRejected,
                    "Target is already involved in this damage transaction (redirect cycle).");
            }

            tx.Visited.Add(packet.Target);
        }

        if (_targetQuery is not null)
        {
            Result<CombatTargetQueryResult> queryResult;
            try
            {
                queryResult = _targetQuery.Query(packet.Target);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.InternalError,
                    "Target query threw an exception.",
                    $"{exception.GetType().Name}: {exception.Message}");
            }

            if (!queryResult.IsSuccess)
            {
                return StageFailure(validationStage, queryResult.Error);
            }

            CombatTargetQueryResult? targetInfo = queryResult.Value;
            if (targetInfo is null)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.InternalError,
                    "Target query returned a null result.");
            }

            if (!targetInfo.Exists)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.NotFound,
                    "Target does not exist in the external target query.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'.");
            }

            if (targetInfo.Destroyed)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.DomainRejected,
                    "Target is destroyed in the external target query.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'.");
            }
        }

        if (!_healthStore.TryGetStateCopy(packet.Target, out HealthResourceState original))
        {
            return StageFailure(
                validationStage,
                ErrorCode.NotFound,
                "Target health resource does not exist.",
                $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'.");
        }

        if (original.IsDestroyed)
        {
            return StageFailure(
                validationStage,
                ErrorCode.DomainRejected,
                "Target is destroyed.",
                $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'.");
        }

        if (original.IsDead)
        {
            return StageFailure(
                validationStage,
                ErrorCode.DomainRejected,
                "Target is already dead.",
                $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'.");
        }

        if (tx.Context.ExpectedTargetVersion is { } expectedVersion &&
            expectedVersion != original.Version)
        {
            return StageFailure(
                validationStage,
                ErrorCode.ConcurrencyConflict,
                "Target health version does not match ExpectedTargetVersion.",
                $"Expected: {expectedVersion}; Actual: {original.Version}.");
        }

        if (_versionSource is not null)
        {
            Result<long> versionResult;
            try
            {
                versionResult = _versionSource.GetVersion(packet.Target);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.InternalError,
                    "Target version source threw an exception.",
                    $"{exception.GetType().Name}: {exception.Message}");
            }

            if (!versionResult.IsSuccess)
            {
                return StageFailure(validationStage, versionResult.Error);
            }

            if (versionResult.Value != original.Version)
            {
                return StageFailure(
                    validationStage,
                    ErrorCode.ConcurrencyConflict,
                    "Target version source disagrees with health resource version.",
                    $"VersionSource: {versionResult.Value}; HealthStore: {original.Version}.");
            }
        }

        if (_immunityQuery is not null)
        {
            foreach (DamageComponent component in packet.Components)
            {
                Result<bool> immuneResult;
                try
                {
                    immuneResult = _immunityQuery.IsImmune(packet.Target, component.Type);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return StageFailure(
                        validationStage,
                        ErrorCode.InternalError,
                        "Immunity query threw an exception.",
                        $"{exception.GetType().Name}: {exception.Message}");
                }

                if (!immuneResult.IsSuccess)
                {
                    return StageFailure(validationStage, immuneResult.Error);
                }

                if (immuneResult.Value)
                {
                    return StageFailure(
                        validationStage,
                        ErrorCode.DomainRejected,
                        "Target is immune to a damage component type.",
                        $"DamageType: '{component.Type.Value}'.");
                }
            }
        }

        tx.Originals.Add(packet.Target, original);
        DamageResolutionState state = new()
        {
            TargetHealthBefore = original.Current,
            TargetHealthAfterDamage = original.Current,
            TargetMaxHealth = original.Max,
            TargetShieldBefore = original.Shield,
        };
        DamageComponentsBuffer buffer = new(packet.Components);
        int maxTransferDepth = tx.MaxTransferDepth;
        List<DamageStageResult> stages = new(10);
        List<DamagePacket> childPackets = new();

        DamageResolutionContext CreateContext(DamageStage stage)
            => new(packet, buffer, (int)stage, maxTransferDepth)
            {
                State = state,
            };

        DamageComponent[] componentsBefore = buffer.Items.ToArray();
        DamageResolutionContext context = CreateContext(validationStage);
        DamageResult? hookFailure = RunHooksForStage(
            context,
            validationStage,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        stages.Add(new DamageStageResult(validationStage, rawTotal, rawTotal, "Validated"));
        Fixed64 currentTotal = rawTotal;
        HealthResourceState working = original;

        // HitResolution
        componentsBefore = buffer.Items.ToArray();
        Fixed64 hitBefore = currentTotal;
        context = CreateContext(DamageStage.HitResolution);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.HitResolution,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        if (state.IsCancelled)
        {
            buffer.ZeroAll();
            currentTotal = Fixed64.Zero;
        }
        else
        {
            Result<Fixed64> hitTotal = buffer.ComputeTotal();
            if (!hitTotal.IsSuccess)
            {
                return StageFailure(DamageStage.HitResolution, hitTotal.Error);
            }

            currentTotal = hitTotal.Value;
        }

        stages.Add(new DamageStageResult(
            DamageStage.HitResolution,
            hitBefore,
            currentTotal,
            state.IsCancelled ? $"Cancelled:{state.CancelReason}" : "Hit"));

        // PreDamage
        componentsBefore = buffer.Items.ToArray();
        Fixed64 preDamageBefore = currentTotal;
        context = CreateContext(DamageStage.PreDamage);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.PreDamage,
            buffer,
            componentsBefore,
            allowComponentMutation: true);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        if (buffer.Items.Count > _options.MaxComponentsPerPacket)
        {
            return StageFailure(
                DamageStage.PreDamage,
                ErrorCode.BudgetExceeded,
                "PreDamage hooks expanded component count beyond MaxComponentsPerPacket.",
                $"Components: {buffer.Items.Count}; MaxComponentsPerPacket: {_options.MaxComponentsPerPacket}.");
        }

        if (state.IsCancelled)
        {
            buffer.ZeroAll();
        }

        Result<Fixed64> preDamageTotal = buffer.ComputeTotal();
        if (!preDamageTotal.IsSuccess)
        {
            return StageFailure(DamageStage.PreDamage, preDamageTotal.Error);
        }

        currentTotal = preDamageTotal.Value;
        stages.Add(new DamageStageResult(
            DamageStage.PreDamage,
            preDamageBefore,
            currentTotal,
            state.IsCancelled ? $"Cancelled:{state.CancelReason}" : $"Components:{buffer.Items.Count}"));

        // RedirectAndShare
        componentsBefore = buffer.Items.ToArray();
        Fixed64 redirectBefore = currentTotal;
        context = CreateContext(DamageStage.RedirectAndShare);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.RedirectAndShare,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        List<DamageRedirectShare> shares = new(state.Shares);
        shares.Sort((left, right) =>
            CombatContractValidation.CompareObjectRef(left.Target, right.Target));
        Fixed64 redirectAfter = redirectBefore;
        if (shares.Count > 0)
        {
            Fixed64 shareSum = Fixed64.Zero;
            HashSet<ObjectRef> shareTargets = new();
            foreach (DamageRedirectShare share in shares)
            {
                if (share.Fraction.Raw <= 0 || share.Fraction.Raw > Fixed64.One.Raw)
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.ValidationFailed,
                        "Redirect share fraction must be in (0, 1].",
                        $"FractionRaw: {share.Fraction.Raw}.");
                }

                try
                {
                    shareSum = FixedMath.Add(shareSum, share.Fraction);
                }
                catch (OverflowException exception)
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.ValidationFailed,
                        "Redirect share fraction sum overflowed.",
                        exception.Message);
                }

                if (!CombatContractValidation.IsValidObjectRef(share.Target))
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.ValidationFailed,
                        "Redirect target reference is invalid.");
                }

                if (share.Target.World != packet.Target.World)
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.WrongWorld,
                        "Redirect target belongs to a different world.");
                }

                if (share.Target == packet.Target)
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.DomainRejected,
                        "Redirect target must differ from the current target.");
                }

                if (!shareTargets.Add(share.Target))
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.ValidationFailed,
                        "Duplicate redirect target in one damage packet.");
                }

                if (tx.Visited.Contains(share.Target))
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.DomainRejected,
                        "Redirect target repeats a target already involved in this transaction (cycle).",
                        $"Target: '{CombatContractValidation.FormatObjectRef(share.Target)}'.");
                }
            }

            if (shareSum.Raw > Fixed64.One.Raw)
            {
                return StageFailure(
                    DamageStage.RedirectAndShare,
                    ErrorCode.ValidationFailed,
                    "Total redirect share fraction must not exceed one.",
                    $"TotalFractionRaw: {shareSum.Raw}.");
            }

            if (packet.TransferDepth >= maxTransferDepth)
            {
                return StageFailure(
                    DamageStage.RedirectAndShare,
                    ErrorCode.BudgetExceeded,
                    "Maximum transfer depth exceeded.",
                    $"TransferDepth: {packet.TransferDepth}; MaxTransferDepth: {maxTransferDepth}.");
            }

            if (shares.Count > _options.MaxTransfersPerResolution - tx.TransferCount)
            {
                return StageFailure(
                    DamageStage.RedirectAndShare,
                    ErrorCode.BudgetExceeded,
                    "Maximum transfers per resolution exceeded.",
                    $"Requested: {shares.Count}; RemainingBudget: " +
                    $"{_options.MaxTransfersPerResolution - tx.TransferCount}.");
            }

            IReadOnlyList<DamageComponent> currentComponents = buffer.Items;
            int componentCount = currentComponents.Count;
            Fixed64[][] childAmounts = new Fixed64[shares.Count][];
            for (int shareIndex = 0; shareIndex < shares.Count; shareIndex++)
            {
                childAmounts[shareIndex] = new Fixed64[componentCount];
            }

            Fixed64[] parentAmounts = new Fixed64[componentCount];
            for (int componentIndex = 0; componentIndex < componentCount; componentIndex++)
            {
                Fixed64 rawAmount = currentComponents[componentIndex].RawAmount;
                Fixed64 allocatedTotal = Fixed64.Zero;
                for (int shareIndex = 0; shareIndex < shares.Count; shareIndex++)
                {
                    Fixed64 childAmount;
                    try
                    {
                        childAmount = FixedMath.Multiply(
                            rawAmount,
                            shares[shareIndex].Fraction,
                            FixedRoundingMode.Floor);
                    }
                    catch (OverflowException exception)
                    {
                        return StageFailure(
                            DamageStage.RedirectAndShare,
                            ErrorCode.DomainRejected,
                            "Share allocation arithmetic overflowed.",
                            exception.Message);
                    }

                    if (childAmount.Raw < 0 || childAmount.Raw > rawAmount.Raw)
                    {
                        return StageFailure(
                            DamageStage.RedirectAndShare,
                            ErrorCode.CoreInvariantViolation,
                            "Share allocation exceeded the component amount.");
                    }

                    childAmounts[shareIndex][componentIndex] = childAmount;
                    try
                    {
                        allocatedTotal = FixedMath.Add(allocatedTotal, childAmount);
                    }
                    catch (OverflowException exception)
                    {
                        return StageFailure(
                            DamageStage.RedirectAndShare,
                            ErrorCode.DomainRejected,
                            "Share allocation total overflowed.",
                            exception.Message);
                    }
                }

                if (allocatedTotal.Raw > rawAmount.Raw)
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.CoreInvariantViolation,
                        "Allocated share total exceeds component amount.");
                }

                try
                {
                    parentAmounts[componentIndex] = FixedMath.Subtract(rawAmount, allocatedTotal);
                }
                catch (OverflowException exception)
                {
                    return StageFailure(
                        DamageStage.RedirectAndShare,
                        ErrorCode.DomainRejected,
                        "Share remainder arithmetic overflowed.",
                        exception.Message);
                }
            }

            buffer.SetAmounts(parentAmounts);
            Result<Fixed64> redirectTotal = buffer.ComputeTotal();
            if (!redirectTotal.IsSuccess)
            {
                return StageFailure(DamageStage.RedirectAndShare, redirectTotal.Error);
            }

            redirectAfter = redirectTotal.Value;

            for (int shareIndex = 0; shareIndex < shares.Count; shareIndex++)
            {
                DamageComponent[] childComponents = new DamageComponent[componentCount];
                for (int componentIndex = 0; componentIndex < componentCount; componentIndex++)
                {
                    DamageComponent sourceComponent = currentComponents[componentIndex];
                    childComponents[componentIndex] = sourceComponent with
                    {
                        RawAmount = childAmounts[shareIndex][componentIndex],
                    };
                }

                childPackets.Add(new DamagePacket(
                    packet.Source,
                    shares[shareIndex].Target,
                    Array.AsReadOnly(childComponents),
                    packet.Causality,
                    packet.AttackSource,
                    packet.TransferDepth + 1));
                tx.Visited.Add(shares[shareIndex].Target);
            }

            tx.TransferCount += shares.Count;
        }

        currentTotal = redirectAfter;
        stages.Add(new DamageStageResult(
            DamageStage.RedirectAndShare,
            redirectBefore,
            redirectAfter,
            string.Create(CultureInfo.InvariantCulture, $"Shares:{shares.Count}")));

        // Mitigation
        componentsBefore = buffer.Items.ToArray();
        Fixed64 mitigationBefore = currentTotal;
        context = CreateContext(DamageStage.Mitigation);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.Mitigation,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        IReadOnlyList<DamageComponent> components = buffer.Items;
        List<Fixed64> postMitigation = new(components.Count);
        Fixed64 mitigationAfter = Fixed64.Zero;
        foreach (DamageComponent component in components)
        {
            if (component.RawAmount.Raw == 0)
            {
                postMitigation.Add(Fixed64.Zero);
                continue;
            }

            Fixed64 resistance = Fixed64.Zero;
            if (state.ResistanceOverride is { } overrideResistance)
            {
                resistance = overrideResistance;
            }
            else if (_resistanceQuery is not null)
            {
                Result<Fixed64> resistanceResult;
                try
                {
                    resistanceResult = _resistanceQuery.GetResistance(packet.Target, component.Type);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return StageFailure(
                        DamageStage.Mitigation,
                        ErrorCode.InternalError,
                        "Resistance query threw an exception.",
                        $"{exception.GetType().Name}: {exception.Message}");
                }

                if (!resistanceResult.IsSuccess)
                {
                    return StageFailure(DamageStage.Mitigation, resistanceResult.Error);
                }

                resistance = resistanceResult.Value;
                if (resistance.Raw < 0 || resistance.Raw > Fixed64.One.Raw)
                {
                    return StageFailure(
                        DamageStage.Mitigation,
                        ErrorCode.DomainRejected,
                        "Resistance fraction must be in [0, 1].",
                        $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'; " +
                        $"DamageType: '{component.Type.Value}'; ResistanceRaw: {resistance.Raw}.");
                }
            }

            try
            {
                Fixed64 difference = FixedMath.Subtract(resistance, component.Penetration);
                Fixed64 effectiveResistance = difference.Raw > 0 ? difference : Fixed64.Zero;
                if (effectiveResistance.Raw > Fixed64.One.Raw)
                {
                    effectiveResistance = Fixed64.One;
                }

                Fixed64 multiplier = FixedMath.Subtract(Fixed64.One, effectiveResistance);
                Fixed64 mitigated = FixedMath.Multiply(
                    component.RawAmount,
                    multiplier,
                    FixedRoundingMode.ToEven);
                if (mitigated.Raw < 0)
                {
                    return StageFailure(
                        DamageStage.Mitigation,
                        ErrorCode.CoreInvariantViolation,
                        "Mitigated damage became negative.");
                }

                postMitigation.Add(mitigated);
                mitigationAfter = FixedMath.Add(mitigationAfter, mitigated);
            }
            catch (OverflowException exception)
            {
                return StageFailure(
                    DamageStage.Mitigation,
                    ErrorCode.DomainRejected,
                    "Mitigation arithmetic overflowed.",
                    exception.Message);
            }
        }

        Fixed64 totalBeforeMitigation = mitigationBefore;
        Fixed64 totalAfterMitigation = mitigationAfter;
        currentTotal = mitigationAfter;
        stages.Add(new DamageStageResult(
            DamageStage.Mitigation,
            mitigationBefore,
            mitigationAfter,
            string.Create(CultureInfo.InvariantCulture, $"AfterMitigation:{mitigationAfter.Raw}")));

        // ShieldAbsorbReflect
        componentsBefore = buffer.Items.ToArray();
        Fixed64 shieldBefore = currentTotal;
        context = CreateContext(DamageStage.ShieldAbsorbReflect);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.ShieldAbsorbReflect,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        List<Fixed64> postShield = new(components.Count);
        Fixed64 workingShield = working.Shield;
        Fixed64 shieldAbsorbedTotal = Fixed64.Zero;
        Fixed64 reflectedTotal = Fixed64.Zero;
        Fixed64 remainingTotal = Fixed64.Zero;
        for (int componentIndex = 0; componentIndex < components.Count; componentIndex++)
        {
            Fixed64 postMitigationAmount = postMitigation[componentIndex];
            Fixed64 absorbed = Fixed64.Zero;
            Fixed64 remaining = Fixed64.Zero;
            if (postMitigationAmount.Raw > 0)
            {
                absorbed = postMitigationAmount.Raw <= workingShield.Raw
                    ? postMitigationAmount
                    : workingShield;
                try
                {
                    workingShield = FixedMath.Subtract(workingShield, absorbed);
                    remaining = FixedMath.Subtract(postMitigationAmount, absorbed);
                    shieldAbsorbedTotal = FixedMath.Add(shieldAbsorbedTotal, absorbed);
                    remainingTotal = FixedMath.Add(remainingTotal, remaining);
                }
                catch (OverflowException exception)
                {
                    return StageFailure(
                        DamageStage.ShieldAbsorbReflect,
                        ErrorCode.DomainRejected,
                        "Shield arithmetic overflowed.",
                        exception.Message);
                }

                if (absorbed.Raw > 0)
                {
                    Fixed64 reflectionFraction = Fixed64.Zero;
                    if (state.ReflectionFractionOverride is { } overrideFraction)
                    {
                        reflectionFraction = overrideFraction;
                    }
                    else if (_reflectionQuery is not null)
                    {
                        Result<Fixed64> fractionResult;
                        try
                        {
                            fractionResult = _reflectionQuery.GetReflectionFraction(
                                packet.Target,
                                components[componentIndex].Type);
                        }
                        catch (Exception exception) when (exception is not OutOfMemoryException)
                        {
                            return StageFailure(
                                DamageStage.ShieldAbsorbReflect,
                                ErrorCode.InternalError,
                                "Reflection query threw an exception.",
                                $"{exception.GetType().Name}: {exception.Message}");
                        }

                        if (!fractionResult.IsSuccess)
                        {
                            return StageFailure(DamageStage.ShieldAbsorbReflect, fractionResult.Error);
                        }

                        reflectionFraction = fractionResult.Value;
                        if (reflectionFraction.Raw < 0 || reflectionFraction.Raw > Fixed64.One.Raw)
                        {
                            return StageFailure(
                                DamageStage.ShieldAbsorbReflect,
                                ErrorCode.DomainRejected,
                                "Reflection fraction must be in [0, 1].",
                                $"Target: '{CombatContractValidation.FormatObjectRef(packet.Target)}'; " +
                                $"DamageType: '{components[componentIndex].Type.Value}'; " +
                                $"FractionRaw: {reflectionFraction.Raw}.");
                        }
                    }

                    try
                    {
                        Fixed64 reflected = FixedMath.Multiply(
                            absorbed,
                            reflectionFraction,
                            FixedRoundingMode.ToEven);
                        if (reflected.Raw > absorbed.Raw)
                        {
                            return StageFailure(
                                DamageStage.ShieldAbsorbReflect,
                                ErrorCode.CoreInvariantViolation,
                                "Reflected damage exceeded absorbed damage.");
                        }

                        reflectedTotal = FixedMath.Add(reflectedTotal, reflected);
                    }
                    catch (OverflowException exception)
                    {
                        return StageFailure(
                            DamageStage.ShieldAbsorbReflect,
                            ErrorCode.DomainRejected,
                            "Reflection arithmetic overflowed.",
                            exception.Message);
                    }
                }
            }

            postShield.Add(remaining);
        }

        working = working with { Shield = workingShield };
        Fixed64 totalAfterShield = remainingTotal;
        currentTotal = totalAfterShield;
        stages.Add(new DamageStageResult(
            DamageStage.ShieldAbsorbReflect,
            shieldBefore,
            totalAfterShield,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Absorbed:{shieldAbsorbedTotal.Raw};Reflected:{reflectedTotal.Raw};" +
                $"Remaining:{totalAfterShield.Raw}")));

        // HealthResourceCommit
        componentsBefore = buffer.Items.ToArray();
        Fixed64 healthBefore = working.Current;
        context = CreateContext(DamageStage.HealthResourceCommit);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.HealthResourceCommit,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        Fixed64 healthAfter;
        try
        {
            healthAfter = totalAfterShield.Raw >= healthBefore.Raw
                ? Fixed64.Zero
                : FixedMath.Subtract(healthBefore, totalAfterShield);
        }
        catch (OverflowException exception)
        {
            return StageFailure(
                DamageStage.HealthResourceCommit,
                ErrorCode.DomainRejected,
                "Health commit arithmetic overflowed.",
                exception.Message);
        }

        working = working with { Current = healthAfter };
        stages.Add(new DamageStageResult(
            DamageStage.HealthResourceCommit,
            healthBefore,
            healthAfter,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Health:{healthBefore.Raw}->{healthAfter.Raw}")));

        // LethalIntercept
        componentsBefore = buffer.Items.ToArray();
        bool lethalPending = working.Current.Raw == 0 && totalAfterShield.Raw > 0;
        state.IsLethalPending = lethalPending;
        state.TargetHealthBefore = original.Current;
        state.TargetHealthAfterDamage = working.Current;
        state.TargetMaxHealth = original.Max;
        state.TargetShieldBefore = original.Shield;
        Fixed64 lethalBefore = working.Current;
        context = CreateContext(DamageStage.LethalIntercept);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.LethalIntercept,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        bool deathPrevented = false;
        string lethalDecision;
        if (lethalPending && state.DeathPrevented)
        {
            deathPrevented = true;
            working = working with { Current = state.PreventedHealth };
            lethalDecision = string.Create(
                CultureInfo.InvariantCulture,
                $"DeathPrevented:{state.PreventedHealth.Raw}");
        }
        else if (lethalPending)
        {
            lethalDecision = "Lethal";
        }
        else
        {
            lethalDecision = "Alive";
        }

        stages.Add(new DamageStageResult(
            DamageStage.LethalIntercept,
            lethalBefore,
            working.Current,
            lethalDecision));

        // DeathCommit
        componentsBefore = buffer.Items.ToArray();
        Fixed64 deathBefore = working.Current;
        context = CreateContext(DamageStage.DeathCommit);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.DeathCommit,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        bool deathCommitted = lethalPending && !deathPrevented;
        if (deathCommitted)
        {
            working = working with { IsDead = true };
        }

        stages.Add(new DamageStageResult(
            DamageStage.DeathCommit,
            deathBefore,
            working.Current,
            deathCommitted ? "DeathCommitted" : "Alive"));

        bool stateChanged = working.Current != original.Current ||
            working.Shield != original.Shield ||
            working.IsDead != original.IsDead ||
            working.Max != original.Max ||
            working.IsDestroyed != original.IsDestroyed;
        if (stateChanged)
        {
            if (original.Version == long.MaxValue)
            {
                return StageFailure(
                    DamageStage.DeathCommit,
                    ErrorCode.CoreInvariantViolation,
                    "Target health version overflowed.");
            }

            working = working with { Version = original.Version + 1 };
        }

        // PublishEvents
        componentsBefore = buffer.Items.ToArray();
        context = CreateContext(DamageStage.PublishEvents);
        hookFailure = RunHooksForStage(
            context,
            DamageStage.PublishEvents,
            buffer,
            componentsBefore,
            allowComponentMutation: false);
        if (hookFailure is not null)
        {
            return hookFailure;
        }

        if (components.Count != buffer.Items.Count || postShield.Count != components.Count)
        {
            return StageFailure(
                DamageStage.PublishEvents,
                ErrorCode.CoreInvariantViolation,
                "Per-target component tracking invariant is inconsistent.");
        }

        Fixed64 healthDelta;
        Fixed64 actualLoss;
        try
        {
            healthDelta = FixedMath.Subtract(working.Current, original.Current);
            if (healthDelta.Raw > 0)
            {
                return StageFailure(
                    DamageStage.PublishEvents,
                    ErrorCode.CoreInvariantViolation,
                    "Damage resolution produced a positive health delta.");
            }

            actualLoss = FixedMath.Subtract(Fixed64.Zero, healthDelta);
        }
        catch (OverflowException exception)
        {
            return StageFailure(
                DamageStage.PublishEvents,
                ErrorCode.DomainRejected,
                "Health delta arithmetic overflowed.",
                exception.Message);
        }

        Fixed64 remainingLoss = actualLoss;
        Fixed64 totalApplied = Fixed64.Zero;
        int damageEventCount = 0;
        for (int componentIndex = 0; componentIndex < components.Count; componentIndex++)
        {
            Fixed64 postShieldAmount = postShield[componentIndex];
            Fixed64 applied = Fixed64.Zero;
            if (postShieldAmount.Raw > 0 && remainingLoss.Raw > 0)
            {
                applied = postShieldAmount.Raw <= remainingLoss.Raw
                    ? postShieldAmount
                    : remainingLoss;
                remainingLoss = FixedMath.Subtract(remainingLoss, applied);
            }

            if (applied.Raw > 0)
            {
                Fixed64 componentHealthDelta = FixedMath.Subtract(Fixed64.Zero, applied);
                DamageResolved damageEvent = new(
                    packet.Source,
                    packet.Target,
                    components[componentIndex].Type,
                    applied,
                    componentHealthDelta,
                    (ushort)componentIndex,
                    working.Version,
                    packet.Causality);
                tx.DamageEvents.Add(damageEvent);
                tx.Events.Add(damageEvent);
                totalApplied = FixedMath.Add(totalApplied, applied);
                damageEventCount++;
            }
        }

        if (remainingLoss.Raw != 0)
        {
            return StageFailure(
                DamageStage.PublishEvents,
                ErrorCode.CoreInvariantViolation,
                "Committed health loss could not be attributed to damage components.",
                $"RemainingLossRaw: {remainingLoss.Raw}.");
        }

        int deathEventCount = 0;
        if (deathCommitted)
        {
            DeathCommitted deathEvent = new(
                packet.Source,
                packet.Target,
                packet.Causality,
                working.Version);
            tx.DeathEvents.Add(deathEvent);
            tx.Events.Add(deathEvent);
            deathEventCount = 1;
        }

        stages.Add(new DamageStageResult(
            DamageStage.PublishEvents,
            totalApplied,
            totalApplied,
            string.Create(
                CultureInfo.InvariantCulture,
                $"DamageEvents:{damageEventCount};DeathEvents:{deathEventCount}")));

        if (stages.Count != StageOrder.Length)
        {
            return StageFailure(
                DamageStage.PublishEvents,
                ErrorCode.CoreInvariantViolation,
                "Damage stage count invariant violated.",
                $"StageCount: {stages.Count}.");
        }

        DamageBreakdown breakdown = new(
            packet.Target,
            totalBeforeMitigation,
            totalAfterMitigation,
            healthDelta,
            Array.AsReadOnly(stages.ToArray()))
        {
            ShieldAbsorbed = shieldAbsorbedTotal,
            ReflectedAmount = reflectedTotal,
            TargetVersion = working.Version,
        };
        tx.Breakdowns.Add(breakdown);
        tx.Working[packet.Target] = working;

        foreach (DamagePacket childPacket in childPackets)
        {
            DamageResult? childFailure = ProcessTargetPacket(tx, childPacket, targetAlreadyReserved: true);
            if (childFailure is not null)
            {
                return childFailure;
            }
        }

        return null;
    }

    private DamageResult? RunHooksForStage(
        DamageResolutionContext context,
        DamageStage stage,
        DamageComponentsBuffer buffer,
        DamageComponent[] componentsBefore,
        bool allowComponentMutation)
    {
        if (_hooksByStage.TryGetValue(stage, out IReadOnlyList<IDamageStageHook>? hooks))
        {
            foreach (IDamageStageHook hook in hooks)
            {
                Result<Unit> outcome;
                try
                {
                    outcome = hook.Apply(context);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return StageFailure(
                        stage,
                        ErrorCode.InternalError,
                        $"Hook '{hook.HookId}' threw an exception.",
                        $"{exception.GetType().Name}: {exception.Message}");
                }

                if (!outcome.IsSuccess)
                {
                    GsrError error = outcome.Error;
                    return StageFailure(
                        stage,
                        new GsrError(
                            error.Code,
                            $"Hook '{hook.HookId}' returned failure: {error.Message}",
                            error.Detail));
                }
            }
        }

        if (context.State.IllegalError is { } illegalError)
        {
            return StageFailure(stage, illegalError);
        }

        if (buffer.HadInvalidMutation)
        {
            return StageFailure(
                stage,
                ErrorCode.ValidationFailed,
                "Component buffer rejected an invalid mutation during stage hooks.");
        }

        if (!allowComponentMutation && !ComponentsEqual(componentsBefore, buffer.Items))
        {
            return StageFailure(
                stage,
                ErrorCode.PermissionDenied,
                "Damage components may only be modified in the PreDamage stage.");
        }

        return null;
    }

    private static bool ComponentsEqual(
        DamageComponent[] left,
        IReadOnlyList<DamageComponent> right)
    {
        if (left.Length != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Length; index++)
        {
            if (!left[index].Equals(right[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareHooks(IDamageStageHook left, IDamageStageHook right)
    {
        int priorityComparison = right.Priority.CompareTo(left.Priority);
        return priorityComparison != 0
            ? priorityComparison
            : string.CompareOrdinal(left.HookId, right.HookId);
    }

    private static bool IsDefinedStage(DamageStage stage) => Array.IndexOf(StageOrder, stage) >= 0;

    private static string FormatWorld(WorldId world)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{world.High}:{world.Low}");

    private static string ComputeFingerprint(DamagePacket packet, in CombatReadContext context)
    {
        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true))
        {
            WriteObjectRef(writer, packet.Source);
            WriteObjectRef(writer, packet.Target);
            writer.Write(packet.AttackSource.HasValue);
            if (packet.AttackSource is { } attackSource)
            {
                WriteObjectRef(writer, attackSource);
            }

            WriteStableId(writer, packet.Causality.Value);
            writer.Write(packet.TransferDepth);
            if (packet.Components is null)
            {
                writer.Write(false);
            }
            else
            {
                writer.Write(true);
                writer.Write(packet.Components.Count);
                foreach (DamageComponent? component in packet.Components)
                {
                    if (component is null)
                    {
                        writer.Write(false);
                    }
                    else
                    {
                        writer.Write(true);
                        writer.Write(component.Type.Value ?? string.Empty);
                        writer.Write(component.RawAmount.Raw);
                        writer.Write(component.Penetration.Raw);
                    }
                }
            }

            WriteStableId(writer, context.Causality.Value);
            writer.Write(context.ExpectedTargetVersion.HasValue);
            if (context.ExpectedTargetVersion is { } expectedVersion)
            {
                writer.Write(expectedVersion);
            }
        }

        byte[] hash = SHA256.HashData(stream.ToArray());
        return Convert.ToHexString(hash);
    }

    private static void WriteObjectRef(BinaryWriter writer, ObjectRef value)
    {
        writer.Write(value.World.High);
        writer.Write(value.World.Low);
        writer.Write(value.Kind.Value ?? string.Empty);
        WriteStableId(writer, value.Id);
    }

    private static void WriteStableId(BinaryWriter writer, StableId value)
    {
        writer.Write(value.High);
        writer.Write(value.Low);
    }

    private static DamageResult StageFailure(DamageStage stage, ErrorCode code, string message, string? detail = null)
        => StageFailure(stage, new GsrError(code, message, detail));

    private static DamageResult StageFailure(DamageStage stage, GsrError error)
    {
        string detail = string.IsNullOrEmpty(error.Detail)
            ? string.Empty
            : $" {error.Detail}";
        return new DamageResult(
            false,
            null,
            error.Code,
            $"Stage {stage}: {error.Message}{detail}");
    }

    private static DamageResult Failure(ErrorCode code, string message, string? detail = null)
    {
        string reason = string.IsNullOrEmpty(detail) ? message : $"{message} {detail}";
        return new DamageResult(false, null, code, reason);
    }

    private static DamageResult Failure(GsrError error)
    {
        string reason = string.IsNullOrEmpty(error.Detail)
            ? error.Message
            : $"{error.Message} {error.Detail}";
        return new DamageResult(false, null, error.Code, reason);
    }

    private sealed record IdempotencyEntry(string Fingerprint, DamageResult Result);

    private sealed class ResolutionTransaction
    {
        public ResolutionTransaction(CombatReadContext context, int maxTransferDepth)
        {
            Context = context;
            MaxTransferDepth = maxTransferDepth;
        }

        public CombatReadContext Context { get; }

        public int MaxTransferDepth { get; }

        public Dictionary<ObjectRef, HealthResourceState> Originals { get; } = new();

        public Dictionary<ObjectRef, HealthResourceState> Working { get; } = new();

        public HashSet<ObjectRef> Visited { get; } = new();

        public List<DamageBreakdown> Breakdowns { get; } = new();

        public List<DamageResolved> DamageEvents { get; } = new();

        public List<DeathCommitted> DeathEvents { get; } = new();

        public List<IGameEvent> Events { get; } = new();

        public int TransferCount { get; set; }
    }
}
