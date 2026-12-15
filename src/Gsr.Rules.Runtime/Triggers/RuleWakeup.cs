using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Abstractions
{
    /// <summary>
    /// API-RULE-003 trigger index contract. Subscriptions are keyed per rule instance by a stable subscription
    /// key and expose deterministic candidate lookup for one immutable trigger signal.
    /// </summary>
    public interface ITriggerIndex
    {
        Result<Unit> Subscribe(StableId ruleInstanceId, TriggerSubscription subscription);

        Result<Unit> Unsubscribe(StableId ruleInstanceId, string stableSubscriptionKey);

        IReadOnlyList<StableId> FindCandidates(in TriggerSignal signal);
    }

    /// <summary>
    /// API-RULE-003 rule instance store contract. Mutations are explicit Result outcomes; compare-and-update
    /// prevents stale state from overwriting newer instance records.
    /// </summary>
    public interface IRuleInstanceStore
    {
        Result<RuleInstanceRecord> Get(StableId instanceId);

        Result<Unit> Add(RuleInstanceRecord instance);

        Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated);

        Result<Unit> Remove(StableId instanceId);
    }
}

namespace Gsr.Rules.Runtime.Triggers
{
    /// <summary>
    /// Deterministic helpers for rule-owned resource keys. Subscription keys derive a stable resource identifier from
    /// the owning rule instance and stable subscription key using the versioned <see cref="StableIdDerivation"/>
    /// algorithm; timer keys carry the timer's own stable identifier. Ledger add/remove operations validate ownership,
    /// are idempotent, reject duplicates, and always return canonically sorted immutable lists.
    /// </summary>
    public static class RuleOwnedResourceKeys
    {
        /// <summary>Namespace-qualified resource kind for rule trigger subscriptions.</summary>
        public const string SubscriptionResourceKindId = "gsr.rule.trigger-subscription";

        /// <summary>Namespace-qualified resource kind for rule-owned timers.</summary>
        public const string TimerResourceKindId = "gsr.time.timer";

        private const string SubscriptionDerivationDomain = "GSR-RULE-TRIGGER-SUBSCRIPTION\n";

        /// <summary>
        /// Creates the stable owned-resource key for one rule subscription. The resource identifier is derived
        /// deterministically from the owning instance and the stable subscription key.
        /// </summary>
        public static Result<OwnedResourceKey> CreateSubscriptionKey(
            StableId ownerInstanceId,
            string stableSubscriptionKey)
        {
            if (ownerInstanceId.IsEmpty)
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Rule instance identifier is empty."));
            }

            if (string.IsNullOrWhiteSpace(stableSubscriptionKey))
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Stable subscription key is empty."));
            }

            ulong ordinal = ComputeSubscriptionOrdinal(stableSubscriptionKey);
            Result<StableId> derived = StableIdDerivation.Derive(
                ownerInstanceId,
                SubscriptionResourceKindId,
                ordinal);
            if (!derived.IsSuccess)
            {
                return Result<OwnedResourceKey>.Failure(derived.Error);
            }

            return Result<OwnedResourceKey>.Success(new OwnedResourceKey(
                ownerInstanceId,
                SubscriptionResourceKindId,
                derived.Value));
        }

        /// <summary>Creates the owned-resource key for a timer owned by a rule instance.</summary>
        public static Result<OwnedResourceKey> CreateTimerKey(StableId ownerInstanceId, StableId timerId)
        {
            if (ownerInstanceId.IsEmpty)
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Rule instance identifier is empty."));
            }

            if (timerId.IsEmpty)
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Timer identifier is empty."));
            }

            return Result<OwnedResourceKey>.Success(
                new OwnedResourceKey(ownerInstanceId, TimerResourceKindId, timerId));
        }

        /// <summary>Creates a namespace-qualified owned-resource key after validating all parts.</summary>
        public static Result<OwnedResourceKey> Create(
            StableId ownerInstanceId,
            string resourceKindId,
            StableId resourceId)
        {
            if (ownerInstanceId.IsEmpty)
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Rule instance identifier is empty."));
            }

            if (string.IsNullOrWhiteSpace(resourceKindId))
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Owned resource kind identifier is empty."));
            }

            if (resourceId.IsEmpty)
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Owned resource identifier is empty."));
            }

            return Result<OwnedResourceKey>.Success(
                new OwnedResourceKey(ownerInstanceId, resourceKindId, resourceId));
        }

        /// <summary>
        /// Derives the deterministic stable subscription key for one trigger entry of a rule definition. The key is
        /// independent of process state, culture, and dictionary order.
        /// </summary>
        public static Result<string> CreateStableTriggerSubscriptionKey(int triggerOrdinal, TriggerPlan plan)
        {
            if (triggerOrdinal < 0)
            {
                return Result<string>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trigger ordinal must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"Ordinal={triggerOrdinal}.")));
            }

            if (plan is null)
            {
                return Result<string>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trigger plan is null."));
            }

            if (string.IsNullOrWhiteSpace(plan.Kind.Value))
            {
                return Result<string>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger plan kind is empty."));
            }

            if (string.IsNullOrWhiteSpace(plan.Schema.Value))
            {
                return Result<string>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger plan schema is empty."));
            }

            if (plan.SchemaVersion <= 0)
            {
                return Result<string>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Trigger plan schema version must be positive.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Kind={plan.Kind.Value}; SchemaVersion={plan.SchemaVersion}.")));
            }

            string key = string.Create(
                CultureInfo.InvariantCulture,
                $"trigger/{triggerOrdinal:D4}/{plan.Kind.Value.Length}:{plan.Kind.Value}/" +
                $"{plan.Schema.Value.Length}:{plan.Schema.Value}@{plan.SchemaVersion}");
            return Result<string>.Success(key);
        }

        /// <summary>
        /// Adds a resource key to an owned-resource list. Duplicate keys are idempotent; resources with a different
        /// owner are rejected; the returned list is canonically sorted and immutable.
        /// </summary>
        public static Result<IReadOnlyList<OwnedResourceKey>> Add(
            IReadOnlyList<OwnedResourceKey>? resources,
            OwnedResourceKey resource)
        {
            Result<OwnedResourceKey[]> validated = ValidateResources(resources);
            if (!validated.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(validated.Error);
            }

            Result<Unit> resourceResult = ValidateResource(resource);
            if (!resourceResult.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(resourceResult.Error);
            }

            OwnedResourceKey[] current = validated.Value;
            for (int index = 0; index < current.Length; index++)
            {
                if (current[index].OwnerInstanceId != resource.OwnerInstanceId)
                {
                    return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Owned resource list cannot contain keys with different owners.",
                        $"ExpectedOwner={resource.OwnerInstanceId.High}:{resource.OwnerInstanceId.Low}."));
                }

                if (current[index] == resource)
                {
                    return Result<IReadOnlyList<OwnedResourceKey>>.Success(
                        Array.AsReadOnly(SortCopy(current)));
                }
            }

            OwnedResourceKey[] updated = new OwnedResourceKey[current.Length + 1];
            Array.Copy(current, updated, current.Length);
            updated[current.Length] = resource;
            Array.Sort(updated, CompareOwnedResources);
            return Result<IReadOnlyList<OwnedResourceKey>>.Success(Array.AsReadOnly(updated));
        }

        /// <summary>Removes a resource key idempotently and returns a canonically sorted immutable list.</summary>
        public static Result<IReadOnlyList<OwnedResourceKey>> Remove(
            IReadOnlyList<OwnedResourceKey>? resources,
            OwnedResourceKey resource)
        {
            Result<OwnedResourceKey[]> validated = ValidateResources(resources);
            if (!validated.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(validated.Error);
            }

            Result<Unit> resourceResult = ValidateResource(resource);
            if (!resourceResult.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(resourceResult.Error);
            }

            OwnedResourceKey[] current = validated.Value;
            List<OwnedResourceKey> remaining = new(current.Length);
            for (int index = 0; index < current.Length; index++)
            {
                if (current[index] != resource)
                {
                    remaining.Add(current[index]);
                }
            }

            OwnedResourceKey[] result = remaining.ToArray();
            Array.Sort(result, CompareOwnedResources);
            return Result<IReadOnlyList<OwnedResourceKey>>.Success(Array.AsReadOnly(result));
        }

        /// <summary>Returns a canonically sorted immutable copy of the supplied resource list.</summary>
        public static Result<IReadOnlyList<OwnedResourceKey>> Sort(IReadOnlyList<OwnedResourceKey>? resources)
        {
            Result<OwnedResourceKey[]> validated = ValidateResources(resources);
            if (!validated.IsSuccess)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(validated.Error);
            }

            return Result<IReadOnlyList<OwnedResourceKey>>.Success(
                Array.AsReadOnly(SortCopy(validated.Value)));
        }

        /// <summary>
        /// Adds a resource key to a rule instance record after verifying the owner identity matches the instance.
        /// Returns a new immutable record; the input record is unchanged.
        /// </summary>
        public static Result<RuleInstanceRecord> AddResource(
            RuleInstanceRecord? instance,
            OwnedResourceKey resource)
        {
            if (instance is null)
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Rule instance record is null."));
            }

            if (resource.OwnerInstanceId != instance.InstanceId)
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource owner must match the rule instance identifier.",
                    $"InstanceId={instance.InstanceId.High}:{instance.InstanceId.Low}."));
            }

            Result<Unit> validation = RuleInstanceContractValidator.Validate(instance);
            if (!validation.IsSuccess)
            {
                return Result<RuleInstanceRecord>.Failure(validation.Error);
            }

            Result<IReadOnlyList<OwnedResourceKey>> added = Add(instance.OwnedResources, resource);
            if (!added.IsSuccess)
            {
                return Result<RuleInstanceRecord>.Failure(added.Error);
            }

            return Result<RuleInstanceRecord>.Success(instance with { OwnedResources = added.Value });
        }

        /// <summary>
        /// Removes a resource key from a rule instance record idempotently after verifying owner identity.
        /// Returns a new immutable record; the input record is unchanged.
        /// </summary>
        public static Result<RuleInstanceRecord> RemoveResource(
            RuleInstanceRecord? instance,
            OwnedResourceKey resource)
        {
            if (instance is null)
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Rule instance record is null."));
            }

            if (resource.OwnerInstanceId != instance.InstanceId)
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource owner must match the rule instance identifier.",
                    $"InstanceId={instance.InstanceId.High}:{instance.InstanceId.Low}."));
            }

            Result<Unit> validation = RuleInstanceContractValidator.Validate(instance);
            if (!validation.IsSuccess)
            {
                return Result<RuleInstanceRecord>.Failure(validation.Error);
            }

            Result<IReadOnlyList<OwnedResourceKey>> removed = Remove(instance.OwnedResources, resource);
            if (!removed.IsSuccess)
            {
                return Result<RuleInstanceRecord>.Failure(removed.Error);
            }

            return Result<RuleInstanceRecord>.Success(instance with { OwnedResources = removed.Value });
        }

        private static Result<OwnedResourceKey[]> ValidateResources(IReadOnlyList<OwnedResourceKey>? resources)
        {
            if (resources is null)
            {
                return Result<OwnedResourceKey[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource list is null."));
            }

            OwnedResourceKey[] copy = new OwnedResourceKey[resources.Count];
            HashSet<OwnedResourceKey> seen = new();
            for (int index = 0; index < resources.Count; index++)
            {
                OwnedResourceKey resource = resources[index];
                Result<Unit> validation = ValidateResource(resource);
                if (!validation.IsSuccess)
                {
                    return Result<OwnedResourceKey[]>.Failure(validation.Error);
                }

                if (!seen.Add(resource))
                {
                    return Result<OwnedResourceKey[]>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Owned resource list contains a duplicate key.",
                        $"Index={index}; ResourceKind={resource.ResourceKindId}."));
                }

                if (index > 0 && resource.OwnerInstanceId != copy[0].OwnerInstanceId)
                {
                    return Result<OwnedResourceKey[]>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Owned resource list contains keys with different owners.",
                        $"Index={index}; ResourceKind={resource.ResourceKindId}."));
                }

                copy[index] = resource;
            }

            return Result<OwnedResourceKey[]>.Success(copy);
        }

        private static Result<Unit> ValidateResource(OwnedResourceKey resource)
        {
            if (resource.OwnerInstanceId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource owner is empty."));
            }

            if (string.IsNullOrWhiteSpace(resource.ResourceKindId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource kind is empty."));
            }

            if (resource.ResourceId.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource identifier is empty."));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static OwnedResourceKey[] SortCopy(OwnedResourceKey[] resources)
        {
            OwnedResourceKey[] copy = new OwnedResourceKey[resources.Length];
            Array.Copy(resources, copy, resources.Length);
            Array.Sort(copy, CompareOwnedResources);
            return copy;
        }

        private static int CompareOwnedResources(OwnedResourceKey left, OwnedResourceKey right)
        {
            int kindComparison = string.CompareOrdinal(left.ResourceKindId, right.ResourceKindId);
            if (kindComparison != 0)
            {
                return kindComparison;
            }

            int resourceComparison = left.ResourceId.CompareTo(right.ResourceId);
            return resourceComparison != 0
                ? resourceComparison
                : left.OwnerInstanceId.CompareTo(right.OwnerInstanceId);
        }

        private static ulong ComputeSubscriptionOrdinal(string stableSubscriptionKey)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(SubscriptionDerivationDomain + stableSubscriptionKey);
            byte[] digest = SHA256.HashData(bytes);
            return BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        }
    }

    /// <summary>
    /// Builds immutable, deterministically ordered wakeup batches from candidate identifiers and one trigger signal.
    /// Candidate identifiers are validated, deduplicated, and sorted ascending by <see cref="StableId"/>.
    /// </summary>
    public static class RuleWakeupFactory
    {
        public static Result<IReadOnlyList<RuleWakeup>> Create(
            IReadOnlyList<StableId>? candidateIds,
            TriggerSignal? signal)
        {
            if (candidateIds is null)
            {
                return Result<IReadOnlyList<RuleWakeup>>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Candidate identifier list is null."));
            }

            if (signal is null)
            {
                return Result<IReadOnlyList<RuleWakeup>>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Trigger signal is null."));
            }

            SortedSet<StableId> ordered = new();
            for (int index = 0; index < candidateIds.Count; index++)
            {
                StableId candidate = candidateIds[index];
                if (candidate.IsEmpty)
                {
                    return Result<IReadOnlyList<RuleWakeup>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Candidate rule instance identifier is empty.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                ordered.Add(candidate);
            }

            RuleWakeup[] wakeups = new RuleWakeup[ordered.Count];
            int targetIndex = 0;
            foreach (StableId candidate in ordered)
            {
                wakeups[targetIndex] = new RuleWakeup(candidate, signal);
                targetIndex++;
            }

            return Result<IReadOnlyList<RuleWakeup>>.Success(Array.AsReadOnly(wakeups));
        }
    }
}
