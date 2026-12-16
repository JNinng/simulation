using System.Runtime.CompilerServices;
using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;

namespace Gsr.Rules.Runtime.Lifecycle;

/// <summary>Lifecycle state of one owner's entry in the owned resource ledger.</summary>
public enum OwnedResourceLedgerState : byte
{
    Active = 1,
    RepairRequired = 2,
    Retired = 3,
    Transferred = 4,
    Deferred = 5,
}

/// <summary>Outcome classification of one deterministic owned-resource retirement attempt.</summary>
public enum OwnedResourceRetirementStatus : byte
{
    Completed = 1,
    Deferred = 2,
    Transferred = 3,
}

/// <summary>Successful retirement outcome with remaining, cleaned, and transferred keys in canonical order.</summary>
public sealed record OwnedResourceRetirement(
    StableId OwnerInstanceId,
    OwnedStateRemovalPolicy Policy,
    OwnedResourceRetirementStatus Status,
    IReadOnlyList<OwnedResourceKey> RemainingResources,
    IReadOnlyList<OwnedResourceKey> CleanedResources,
    IReadOnlyList<OwnedResourceKey> TransferredResources,
    IReadOnlyList<RuleDiagnostic> Diagnostics)
{
    private readonly IReadOnlyList<OwnedResourceKey>? _remaining = CopyResources(RemainingResources);
    private readonly IReadOnlyList<OwnedResourceKey>? _cleaned = CopyResources(CleanedResources);
    private readonly IReadOnlyList<OwnedResourceKey>? _transferred = CopyResources(TransferredResources);
    private readonly IReadOnlyList<RuleDiagnostic>? _diagnostics = CopyDiagnostics(Diagnostics);

    public IReadOnlyList<OwnedResourceKey> RemainingResources
    {
        get => _remaining!;
        init => _remaining = CopyResources(value);
    }

    public IReadOnlyList<OwnedResourceKey> CleanedResources
    {
        get => _cleaned!;
        init => _cleaned = CopyResources(value);
    }

    public IReadOnlyList<OwnedResourceKey> TransferredResources
    {
        get => _transferred!;
        init => _transferred = CopyResources(value);
    }

    public IReadOnlyList<RuleDiagnostic> Diagnostics
    {
        get => _diagnostics!;
        init => _diagnostics = CopyDiagnostics(value);
    }

    private static IReadOnlyList<OwnedResourceKey> CopyResources(IReadOnlyList<OwnedResourceKey>? resources)
        => resources is null
            ? Array.AsReadOnly(Array.Empty<OwnedResourceKey>())
            : Array.AsReadOnly(resources.ToArray());

    private static IReadOnlyList<RuleDiagnostic> CopyDiagnostics(IReadOnlyList<RuleDiagnostic>? diagnostics)
        => diagnostics is null
            ? Array.AsReadOnly(Array.Empty<RuleDiagnostic>())
            : Array.AsReadOnly(diagnostics.ToArray());
}

/// <summary>
/// Strongly typed idempotent cleanup port for owned resources. Implementations dispatch by
/// <see cref="OwnedResourceKey.ResourceKindId"/> and must return explicit failures instead of throwing.
/// </summary>
public interface IOwnedResourceCleaner
{
    Result<Unit> Cleanup(OwnedResourceKey key);
}

/// <summary>
/// Thread-safe owned-resource ledger keyed by <see cref="StableId"/> owners. Registers and removes logical
/// <see cref="OwnedResourceKey"/> values idempotently, enforces one owner per
/// <c>(ResourceKindId, ResourceId)</c> identity, and returns canonically sorted immutable snapshots ordered by
/// ordinal <c>ResourceKindId</c>, <c>OwnerInstanceId</c>, and <c>ResourceId</c>. Retirement applies
/// <see cref="OwnedStateRemovalPolicy"/> deterministically, cleans resources through an injected
/// <see cref="IOwnedResourceCleaner"/> in canonical order, and retains uncleaned references in
/// <see cref="OwnedResourceLedgerState.RepairRequired"/> when a cleanup step fails.
/// </summary>
public sealed class OwnedResourceLedger
{
    public const string DeferredDiagnosticCode = "OWNED_RESOURCES_DEFERRED";
    public const string CleanerMissingMessage = "No owned resource cleaner is registered for the resource kind.";

    private readonly object _sync = new();
    private readonly IOwnedResourceCleaner? _cleaner;
    private readonly Dictionary<StableId, OwnerEntry> _owners = new();
    private readonly Dictionary<ResourceIdentity, StableId> _ownersByIdentity = new();

    public OwnedResourceLedger(IOwnedResourceCleaner? cleaner = null)
    {
        _cleaner = cleaner;
    }

    /// <summary>Validates and idempotently registers one owned resource key.</summary>
    public Result<Unit> Add(OwnedResourceKey key)
    {
        lock (_sync)
        {
            Result<Unit> validation = ValidateAddLocked(key);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            AddLocked(key);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Validates the owner binding and idempotently registers one owned resource key.</summary>
    public Result<Unit> Add(StableId expectedOwnerInstanceId, OwnedResourceKey key)
    {
        if (expectedOwnerInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owned resource expected owner is empty."));
        }

        if (key.OwnerInstanceId != expectedOwnerInstanceId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.OwnershipConflict,
                "Owned resource key owner does not match the expected owner.",
                FormatOwnerMismatch(expectedOwnerInstanceId, key.OwnerInstanceId)));
        }

        return Add(key);
    }

    /// <summary>Validates whether one key can be added without mutating the ledger.</summary>
    public Result<Unit> ValidateAdd(OwnedResourceKey key)
    {
        lock (_sync)
        {
            return ValidateAddLocked(key);
        }
    }

    /// <summary>Validates each key of an owned-resource list with one lock acquisition.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal Result<Unit> ValidateAdds(
        StableId ownerInstanceId,
        IReadOnlyList<OwnedResourceKey> resources)
    {
        lock (_sync)
        {
            if (resources.Count == 0)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (_owners.TryGetValue(ownerInstanceId, out OwnerEntry? entry) &&
                entry.Cleaned.Count == 0)
            {
                bool allPresent = true;
                for (int index = 0; index < resources.Count; index++)
                {
                    if (!entry.Owned.Contains(resources[index]))
                    {
                        allPresent = false;
                        break;
                    }
                }

                if (allPresent)
                {
                    return Result<Unit>.Success(Unit.Value);
                }
            }

            for (int index = 0; index < resources.Count; index++)
            {
                Result<Unit> validation = ValidateAddLocked(resources[index]);
                if (!validation.IsSuccess)
                {
                    return validation;
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Removes one owned resource key idempotently. Unknown keys succeed without side effects.</summary>
    public Result<Unit> Remove(OwnedResourceKey key)
    {
        lock (_sync)
        {
            Result<Unit> validation = ValidateKey(key);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            RemoveLocked(key);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Validates the owner binding and removes one owned resource key idempotently.</summary>
    public Result<Unit> Remove(StableId expectedOwnerInstanceId, OwnedResourceKey key)
    {
        if (expectedOwnerInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owned resource expected owner is empty."));
        }

        if (key.OwnerInstanceId != expectedOwnerInstanceId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.OwnershipConflict,
                "Owned resource key owner does not match the expected owner.",
                FormatOwnerMismatch(expectedOwnerInstanceId, key.OwnerInstanceId)));
        }

        return Remove(key);
    }

    /// <summary>Returns the owner's current owned resources in canonical order.</summary>
    public Result<IReadOnlyList<OwnedResourceKey>> GetOwned(StableId ownerInstanceId)
    {
        if (ownerInstanceId.IsEmpty)
        {
            return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owned resource owner identifier is empty."));
        }

        lock (_sync)
        {
            if (!_owners.TryGetValue(ownerInstanceId, out OwnerEntry? entry))
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Success(
                    Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
            }

            return Result<IReadOnlyList<OwnedResourceKey>>.Success(CopyOwned(entry));
        }
    }

    /// <summary>
    /// Returns every currently registered owned resource in canonical order by ordinal resource kind,
    /// owner instance identifier, and resource identifier.
    /// </summary>
    public IReadOnlyList<OwnedResourceKey> GetAllOwned()
    {
        lock (_sync)
        {
            List<OwnedResourceKey> all = new();
            foreach (OwnerEntry entry in _owners.Values)
            {
                foreach (OwnedResourceKey key in entry.Owned)
                {
                    all.Add(key);
                }
            }

            all.Sort(OwnedResourceComparer.Instance);
            return Array.AsReadOnly(all.ToArray());
        }
    }

    /// <summary>Returns the ledger lifecycle state for an owner. Unknown owners are active with no resources.</summary>
    public Result<OwnedResourceLedgerState> GetState(StableId ownerInstanceId)
    {
        if (ownerInstanceId.IsEmpty)
        {
            return Result<OwnedResourceLedgerState>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owned resource owner identifier is empty."));
        }

        lock (_sync)
        {
            return Result<OwnedResourceLedgerState>.Success(
                _owners.TryGetValue(ownerInstanceId, out OwnerEntry? entry)
                    ? entry.State
                    : OwnedResourceLedgerState.Active);
        }
    }

    /// <summary>
    /// Idempotently registers every owned resource declared by a rule instance record after verifying owner
    /// binding and global identity conflicts. Existing ledger state is preserved unless it was terminal.
    /// </summary>
    public Result<Unit> RegisterOwnedResources(RuleInstanceRecord instance)
    {
        Result<Unit> instanceValidation = RuleInstanceContractValidator.Validate(instance);
        if (!instanceValidation.IsSuccess)
        {
            return instanceValidation;
        }

        return RegisterOwnedResourcesCore(instance);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal Result<Unit> RegisterOwnedResourcesValidated(RuleInstanceRecord instance)
    {
        if (instance is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance record is null."));
        }

        return RegisterOwnedResourcesCore(instance);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<Unit> RegisterOwnedResourcesCore(RuleInstanceRecord instance)
    {
        lock (_sync)
        {
            IReadOnlyList<OwnedResourceKey> resources = instance.OwnedResources;
            if (_owners.TryGetValue(instance.InstanceId, out OwnerEntry? existingEntry) &&
                existingEntry.State == OwnedResourceLedgerState.Active &&
                existingEntry.Cleaned.Count == 0)
            {
                bool allPresent = true;
                for (int index = 0; index < resources.Count; index++)
                {
                    if (!existingEntry.Owned.Contains(resources[index]))
                    {
                        allPresent = false;
                        break;
                    }
                }

                if (allPresent)
                {
                    return Result<Unit>.Success(Unit.Value);
                }
            }

            for (int index = 0; index < resources.Count; index++)
            {
                OwnedResourceKey key = resources[index];
                if (key.OwnerInstanceId != instance.InstanceId)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.OwnershipConflict,
                        "Rule instance owned resource key belongs to a different owner.",
                        FormatOwnerMismatch(instance.InstanceId, key.OwnerInstanceId)));
                }

                Result<Unit> validation = ValidateAddLocked(key);
                if (!validation.IsSuccess)
                {
                    return validation;
                }
            }

            for (int index = 0; index < resources.Count; index++)
            {
                AddLocked(resources[index]);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Applies one <see cref="OwnedStateRemovalPolicy"/> to the owner's resources. All validation completes before
    /// mutation. Cleaned keys are recorded as tombstones so repeated retirement never re-executes cleanup; a
    /// failed cleanup stops at the first failing key, transitions the owner to
    /// <see cref="OwnedResourceLedgerState.RepairRequired"/>, and leaves the failing and later keys registered.
    /// </summary>
    public Result<OwnedResourceRetirement> Retire(
        StableId ownerInstanceId,
        OwnedStateRemovalPolicy policy,
        StableId? replacementOwnerInstanceId = null)
    {
        if (ownerInstanceId.IsEmpty)
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Owned resource owner identifier is empty."));
        }

        if (!IsDefinedRemovalPolicy(policy))
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned state removal policy is not defined.",
                string.Create(CultureInfo.InvariantCulture, $"Policy: {(byte)policy}.")));
        }

        lock (_sync)
        {
            _owners.TryGetValue(ownerInstanceId, out OwnerEntry? entry);
            return policy switch
            {
                OwnedStateRemovalPolicy.RemoveOwnedState => RetireRemovingOwnedState(ownerInstanceId, entry),
                OwnedStateRemovalPolicy.LetExistingEffectsExpire => RetireLettingEffectsExpire(
                    ownerInstanceId,
                    entry),
                OwnedStateRemovalPolicy.TransferToReplacement => RetireTransferring(
                    ownerInstanceId,
                    entry,
                    replacementOwnerInstanceId),
                OwnedStateRemovalPolicy.BlockRemoval => RetireBlockingRemoval(ownerInstanceId, entry),
                _ => Result<OwnedResourceRetirement>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned state removal policy is not defined.")),
            };
        }
    }

    /// <summary>
    /// Retires an instance's owned resources and persists the resulting owned-resource list through the supplied
    /// instance store's compare-and-update contract. TransferToReplacement additionally verifies that the
    /// replacement rule instance exists in the store before any ledger mutation.
    /// </summary>
    public Result<OwnedResourceRetirement> RetireInstance(
        IRuleInstanceStore store,
        StableId instanceId,
        OwnedStateRemovalPolicy policy,
        StableId? replacementOwnerInstanceId = null)
    {
        if (store is null)
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance store is null."));
        }

        if (instanceId.IsEmpty)
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        if (!IsDefinedRemovalPolicy(policy))
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned state removal policy is not defined.",
                string.Create(CultureInfo.InvariantCulture, $"Policy: {(byte)policy}.")));
        }

        Result<RuleInstanceRecord> get = store.Get(instanceId);
        if (!get.IsSuccess)
        {
            return Result<OwnedResourceRetirement>.Failure(get.Error);
        }

        RuleInstanceRecord record = get.Value;
        bool ownerKnown;
        lock (_sync)
        {
            ownerKnown = _owners.ContainsKey(instanceId);
        }

        if (!ownerKnown)
        {
            Result<Unit> registration = RegisterOwnedResources(record);
            if (!registration.IsSuccess)
            {
                return Result<OwnedResourceRetirement>.Failure(registration.Error);
            }
        }

        if (policy == OwnedStateRemovalPolicy.TransferToReplacement &&
            replacementOwnerInstanceId is { } replacement &&
            !replacement.IsEmpty)
        {
            Result<RuleInstanceRecord> replacementGet = store.Get(replacement);
            if (!replacementGet.IsSuccess)
            {
                return Result<OwnedResourceRetirement>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource transfer target instance is missing.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"ReplacementInstanceId={replacement.High}:{replacement.Low}; " +
                        $"StoreError={replacementGet.Error.Code}.")));
            }
        }

        Result<OwnedResourceRetirement> retire = Retire(instanceId, policy, replacementOwnerInstanceId);
        if (!retire.IsSuccess)
        {
            Result<OwnedResourceLedgerState> stateResult = GetState(instanceId);
            if (stateResult.IsSuccess &&
                stateResult.Value == OwnedResourceLedgerState.RepairRequired)
            {
                Result<IReadOnlyList<OwnedResourceKey>> remainingResult = GetOwned(instanceId);
                if (remainingResult.IsSuccess &&
                    !ResourcesEqual(record.OwnedResources, remainingResult.Value))
                {
                    RuleInstanceRecord updated = record with
                    {
                        OwnedResources = remainingResult.Value,
                    };
                    Result<Unit> update = store.Update(record, updated);
                    if (!update.IsSuccess)
                    {
                        return Result<OwnedResourceRetirement>.Failure(update.Error);
                    }
                }
            }

            return retire;
        }

        OwnedResourceRetirement outcome = retire.Value;
        if (policy != OwnedStateRemovalPolicy.LetExistingEffectsExpire &&
            !ResourcesEqual(record.OwnedResources, outcome.RemainingResources))
        {
            RuleInstanceRecord updated = record with
            {
                OwnedResources = outcome.RemainingResources,
            };
            Result<Unit> update = store.Update(record, updated);
            if (!update.IsSuccess)
            {
                return Result<OwnedResourceRetirement>.Failure(update.Error);
            }
        }

        return retire;
    }

    private Result<OwnedResourceRetirement> RetireRemovingOwnedState(
        StableId ownerInstanceId,
        OwnerEntry? entry)
    {
        if (entry is null || entry.Owned.Count == 0)
        {
            if (entry is null)
            {
                entry = new OwnerEntry { State = OwnedResourceLedgerState.Retired };
                _owners.Add(ownerInstanceId, entry);
            }
            else
            {
                entry.State = OwnedResourceLedgerState.Retired;
            }

            return SuccessOutcome(
                ownerInstanceId,
                OwnedStateRemovalPolicy.RemoveOwnedState,
                OwnedResourceRetirementStatus.Completed,
                Array.Empty<OwnedResourceKey>(),
                Array.Empty<OwnedResourceKey>(),
                Array.Empty<OwnedResourceKey>(),
                Array.Empty<RuleDiagnostic>());
        }

        OwnedResourceKey[] ordered = entry.Owned.ToArray();
        List<OwnedResourceKey> cleaned = new(ordered.Length);
        for (int index = 0; index < ordered.Length; index++)
        {
            OwnedResourceKey key = ordered[index];
            if (_cleaner is null)
            {
                entry.State = OwnedResourceLedgerState.RepairRequired;
                return Result<OwnedResourceRetirement>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    CleanerMissingMessage,
                    FormatRemaining(ownerInstanceId, key, ordered.Length - index, "MissingCleaner")));
            }

            Result<Unit> cleanup = InvokeCleaner(key);
            if (!cleanup.IsSuccess)
            {
                entry.State = OwnedResourceLedgerState.RepairRequired;
                ErrorCode code = cleanup.Error.Code == ErrorCode.None
                    ? ErrorCode.InternalError
                    : cleanup.Error.Code;
                string message = string.IsNullOrWhiteSpace(cleanup.Error.Message)
                    ? "Owned resource cleanup failed."
                    : cleanup.Error.Message;
                string detail = AppendDetail(
                    cleanup.Error.Detail,
                    FormatRemaining(ownerInstanceId, key, ordered.Length - index, "CleanupFailed"));
                return Result<OwnedResourceRetirement>.Failure(new GsrError(code, message, detail));
            }

            entry.Owned.Remove(key);
            _ownersByIdentity.Remove(ToIdentity(key));
            entry.Cleaned.Add(key);
            cleaned.Add(key);
        }

        entry.State = OwnedResourceLedgerState.Retired;
        return SuccessOutcome(
            ownerInstanceId,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            OwnedResourceRetirementStatus.Completed,
            Array.Empty<OwnedResourceKey>(),
            cleaned.ToArray(),
            Array.Empty<OwnedResourceKey>(),
            Array.Empty<RuleDiagnostic>());
    }

    private Result<OwnedResourceRetirement> RetireLettingEffectsExpire(
        StableId ownerInstanceId,
        OwnerEntry? entry)
    {
        if (entry is null)
        {
            entry = new OwnerEntry { State = OwnedResourceLedgerState.Deferred };
            _owners.Add(ownerInstanceId, entry);
        }
        else
        {
            entry.State = OwnedResourceLedgerState.Deferred;
        }

        OwnedResourceKey[] remaining = entry.Owned.ToArray();
        RuleDiagnostic diagnostic = new(
            DeferredDiagnosticCode,
            "Owned resources are left to expire naturally and remain registered for later cleanup.",
            "/ownedResources",
            false);
        return SuccessOutcome(
            ownerInstanceId,
            OwnedStateRemovalPolicy.LetExistingEffectsExpire,
            OwnedResourceRetirementStatus.Deferred,
            remaining,
            Array.Empty<OwnedResourceKey>(),
            Array.Empty<OwnedResourceKey>(),
            new[] { diagnostic });
    }

    private Result<OwnedResourceRetirement> RetireTransferring(
        StableId ownerInstanceId,
        OwnerEntry? entry,
        StableId? replacementOwnerInstanceId)
    {
        if (replacementOwnerInstanceId is null || replacementOwnerInstanceId.Value.IsEmpty)
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned resource transfer target is missing.",
                FormatOwner(ownerInstanceId)));
        }

        StableId replacementOwner = replacementOwnerInstanceId.Value;
        if (replacementOwner == ownerInstanceId)
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned resource transfer target must differ from the owning instance.",
                FormatOwner(ownerInstanceId)));
        }

        OwnedResourceKey[] ordered = entry is null
            ? Array.Empty<OwnedResourceKey>()
            : entry.Owned.ToArray();
        OwnedResourceKey[] transformed = new OwnedResourceKey[ordered.Length];
        for (int index = 0; index < ordered.Length; index++)
        {
            OwnedResourceKey current = ordered[index];
            OwnedResourceKey target = new(replacementOwner, current.ResourceKindId, current.ResourceId);
            ResourceIdentity identity = ToIdentity(current);
            if (_ownersByIdentity.TryGetValue(identity, out StableId existingOwner) &&
                existingOwner != ownerInstanceId &&
                existingOwner != replacementOwner)
            {
                return Result<OwnedResourceRetirement>.Failure(new GsrError(
                    ErrorCode.OwnershipConflict,
                    "Owned resource identity is already owned by another instance.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatOwner(ownerInstanceId)} ResourceKind={current.ResourceKindId}; " +
                        $"ExistingOwner={existingOwner.High}:{existingOwner.Low}; " +
                        $"ReplacementOwner={replacementOwner.High}:{replacementOwner.Low}.")));
            }

            transformed[index] = target;
        }

        if (ordered.Length == 0)
        {
            if (entry is not null)
            {
                entry.State = OwnedResourceLedgerState.Transferred;
            }

            return SuccessOutcome(
                ownerInstanceId,
                OwnedStateRemovalPolicy.TransferToReplacement,
                OwnedResourceRetirementStatus.Transferred,
                Array.Empty<OwnedResourceKey>(),
                Array.Empty<OwnedResourceKey>(),
                Array.Empty<OwnedResourceKey>(),
                Array.Empty<RuleDiagnostic>());
        }

        if (!_owners.TryGetValue(replacementOwner, out OwnerEntry? replacementEntry))
        {
            replacementEntry = new OwnerEntry { State = OwnedResourceLedgerState.Active };
            _owners.Add(replacementOwner, replacementEntry);
        }
        else if (replacementEntry.State != OwnedResourceLedgerState.RepairRequired)
        {
            replacementEntry.State = OwnedResourceLedgerState.Active;
        }

        for (int index = 0; index < ordered.Length; index++)
        {
            OwnedResourceKey current = ordered[index];
            OwnedResourceKey target = transformed[index];
            entry!.Owned.Remove(current);
            _ownersByIdentity[ToIdentity(current)] = replacementOwner;
            replacementEntry.Owned.Add(target);
        }

        entry!.State = OwnedResourceLedgerState.Transferred;
        Array.Sort(transformed, OwnedResourceComparer.Instance);
        return SuccessOutcome(
            ownerInstanceId,
            OwnedStateRemovalPolicy.TransferToReplacement,
            OwnedResourceRetirementStatus.Transferred,
            Array.Empty<OwnedResourceKey>(),
            Array.Empty<OwnedResourceKey>(),
            transformed,
            Array.Empty<RuleDiagnostic>());
    }

    private Result<OwnedResourceRetirement> RetireBlockingRemoval(
        StableId ownerInstanceId,
        OwnerEntry? entry)
    {
        OwnedResourceKey[] remaining = entry is null
            ? Array.Empty<OwnedResourceKey>()
            : entry.Owned.ToArray();
        if (remaining.Length > 0)
        {
            return Result<OwnedResourceRetirement>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Owned resources block rule removal.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{FormatOwner(ownerInstanceId)} Remaining={remaining.Length}; " +
                    $"FirstKind={remaining[0].ResourceKindId}.")));
        }

        if (entry is null)
        {
            entry = new OwnerEntry { State = OwnedResourceLedgerState.Retired };
            _owners.Add(ownerInstanceId, entry);
        }
        else
        {
            entry.State = OwnedResourceLedgerState.Retired;
        }

        return SuccessOutcome(
            ownerInstanceId,
            OwnedStateRemovalPolicy.BlockRemoval,
            OwnedResourceRetirementStatus.Completed,
            Array.Empty<OwnedResourceKey>(),
            Array.Empty<OwnedResourceKey>(),
            Array.Empty<OwnedResourceKey>(),
            Array.Empty<RuleDiagnostic>());
    }

    private Result<Unit> ValidateAddLocked(OwnedResourceKey key)
    {
        Result<Unit> validation = ValidateKey(key);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        ResourceIdentity identity = ToIdentity(key);
        if (_ownersByIdentity.TryGetValue(identity, out StableId existingOwner) &&
            existingOwner != key.OwnerInstanceId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.OwnershipConflict,
                "Owned resource identity is already owned by a different instance.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ResourceKind={key.ResourceKindId}; ExistingOwner={existingOwner.High}:{existingOwner.Low}; " +
                    $"RequestedOwner={key.OwnerInstanceId.High}:{key.OwnerInstanceId.Low}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private void AddLocked(OwnedResourceKey key)
    {
        if (!_owners.TryGetValue(key.OwnerInstanceId, out OwnerEntry? entry))
        {
            entry = new OwnerEntry { State = OwnedResourceLedgerState.Active };
            _owners.Add(key.OwnerInstanceId, entry);
        }
        else if (entry.State is OwnedResourceLedgerState.Retired
            or OwnedResourceLedgerState.Transferred
            or OwnedResourceLedgerState.Deferred)
        {
            entry.State = OwnedResourceLedgerState.Active;
        }

        if (entry.Owned.Add(key))
        {
            _ownersByIdentity[ToIdentity(key)] = key.OwnerInstanceId;
        }

        entry.Cleaned.Remove(key);
    }

    private void RemoveLocked(OwnedResourceKey key)
    {
        if (!_owners.TryGetValue(key.OwnerInstanceId, out OwnerEntry? entry))
        {
            return;
        }

        if (!entry.Owned.Remove(key))
        {
            entry.Cleaned.Remove(key);
            return;
        }

        ResourceIdentity identity = ToIdentity(key);
        if (_ownersByIdentity.TryGetValue(identity, out StableId owner) && owner == key.OwnerInstanceId)
        {
            _ownersByIdentity.Remove(identity);
        }

        entry.Cleaned.Remove(key);
    }

    private Result<Unit> InvokeCleaner(OwnedResourceKey key)
    {
        try
        {
            return _cleaner!.Cleanup(key);
        }
        catch (Exception exception)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Owned resource cleaner threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private static Result<OwnedResourceRetirement> SuccessOutcome(
        StableId ownerInstanceId,
        OwnedStateRemovalPolicy policy,
        OwnedResourceRetirementStatus status,
        IReadOnlyList<OwnedResourceKey> remaining,
        IReadOnlyList<OwnedResourceKey> cleaned,
        IReadOnlyList<OwnedResourceKey> transferred,
        IReadOnlyList<RuleDiagnostic> diagnostics)
    {
        return Result<OwnedResourceRetirement>.Success(new OwnedResourceRetirement(
            ownerInstanceId,
            policy,
            status,
            remaining,
            cleaned,
            transferred,
            diagnostics));
    }

    private static Result<Unit> ValidateKey(OwnedResourceKey key)
    {
        if (key.OwnerInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned resource owner is empty."));
        }

        if (string.IsNullOrWhiteSpace(key.ResourceKindId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned resource kind is empty."));
        }

        if (key.ResourceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Owned resource identifier is empty."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static IReadOnlyList<OwnedResourceKey> CopyOwned(OwnerEntry entry)
    {
        OwnedResourceKey[] copy = entry.Owned.ToArray();
        return Array.AsReadOnly(copy);
    }

    private static ResourceIdentity ToIdentity(OwnedResourceKey key)
        => new(key.ResourceKindId, key.ResourceId);

    private static bool ResourcesEqual(
        IReadOnlyList<OwnedResourceKey> left,
        IReadOnlyList<OwnedResourceKey> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDefinedRemovalPolicy(OwnedStateRemovalPolicy policy)
    {
        return policy is OwnedStateRemovalPolicy.RemoveOwnedState
            or OwnedStateRemovalPolicy.LetExistingEffectsExpire
            or OwnedStateRemovalPolicy.TransferToReplacement
            or OwnedStateRemovalPolicy.BlockRemoval;
    }

    private static string FormatOwner(StableId owner)
        => string.Create(CultureInfo.InvariantCulture, $"OwnerInstanceId={owner.High}:{owner.Low}.");

    private static string FormatOwnerMismatch(StableId expected, StableId actual)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ExpectedOwner={expected.High}:{expected.Low}; ActualOwner={actual.High}:{actual.Low}.");
    }

    private static string FormatRemaining(
        StableId ownerInstanceId,
        OwnedResourceKey firstRemaining,
        int remainingCount,
        string reason)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{FormatOwner(ownerInstanceId)} Reason={reason}; Remaining={remainingCount}; " +
            $"FirstKind={firstRemaining.ResourceKindId}; " +
            $"FirstResource={firstRemaining.ResourceId.High}:{firstRemaining.ResourceId.Low}.");
    }

    private static string AppendDetail(string? existing, string appended)
        => string.IsNullOrWhiteSpace(existing) ? appended : existing + " " + appended;

    private readonly record struct ResourceIdentity(string ResourceKindId, StableId ResourceId);

    private sealed class OwnerEntry
    {
        public SortedSet<OwnedResourceKey> Owned { get; } = new(OwnedResourceComparer.Instance);

        public SortedSet<OwnedResourceKey> Cleaned { get; } = new(OwnedResourceComparer.Instance);

        public OwnedResourceLedgerState State { get; set; } = OwnedResourceLedgerState.Active;
    }

    private sealed class OwnedResourceComparer : IComparer<OwnedResourceKey>
    {
        public static OwnedResourceComparer Instance { get; } = new();

        private OwnedResourceComparer()
        {
        }

        public int Compare(OwnedResourceKey left, OwnedResourceKey right)
        {
            int kindComparison = string.CompareOrdinal(left.ResourceKindId, right.ResourceKindId);
            if (kindComparison != 0)
            {
                return kindComparison;
            }

            int ownerComparison = left.OwnerInstanceId.CompareTo(right.OwnerInstanceId);
            return ownerComparison != 0
                ? ownerComparison
                : left.ResourceId.CompareTo(right.ResourceId);
        }
    }
}
