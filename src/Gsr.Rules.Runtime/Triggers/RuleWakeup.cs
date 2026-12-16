using System.Runtime.CompilerServices;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;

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
        private static ReadOnlySpan<byte> StableIdDomainLabel => "GSR-STABLE-ID"u8;
        private static ReadOnlySpan<byte> SubscriptionNamespaceBytes => "gsr.rule.trigger-subscription"u8;
        private static ReadOnlySpan<byte> SubscriptionDerivationDomainBytes => "GSR-RULE-TRIGGER-SUBSCRIPTION\n"u8;

        /// <summary>
        /// Creates the stable owned-resource key for one rule subscription. The resource identifier is derived
        /// deterministically from the owning instance and the stable subscription key.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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
            return CreateSubscriptionKeyFromOrdinal(ownerInstanceId, ordinal);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal static Result<OwnedResourceKey> CreateSubscriptionKeyFromOrdinal(
            StableId ownerInstanceId,
            ulong ordinal)
        {
            Span<byte> buffer = stackalloc byte[13 + sizeof(int) + 16 + sizeof(int) + 32 + sizeof(ulong)];
            int offset = 0;
            StableIdDomainLabel.CopyTo(buffer.Slice(offset, 13));
            offset += 13;
            BinaryPrimitives.WriteInt32LittleEndian(buffer.Slice(offset, sizeof(int)), StableIdDerivation.AlgorithmVersion);
            offset += sizeof(int);
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(offset, sizeof(ulong)), ownerInstanceId.High);
            offset += sizeof(ulong);
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(offset, sizeof(ulong)), ownerInstanceId.Low);
            offset += sizeof(ulong);
            int namespaceLength = SubscriptionNamespaceBytes.Length;
            BinaryPrimitives.WriteInt32LittleEndian(buffer.Slice(offset, sizeof(int)), namespaceLength);
            offset += sizeof(int);
            SubscriptionNamespaceBytes.CopyTo(buffer.Slice(offset, namespaceLength));
            offset += namespaceLength;
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(offset, sizeof(ulong)), ordinal);
            offset += sizeof(ulong);
            Span<byte> input = buffer.Slice(0, offset);

            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(input, digest);
            ulong high = BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(0, sizeof(ulong)));
            ulong low = BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(sizeof(ulong), sizeof(ulong)));
            StableId derived = new(high, low);
            if (derived.IsEmpty)
            {
                return Result<OwnedResourceKey>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "StableId derivation produced an empty identifier."));
            }

            return Result<OwnedResourceKey>.Success(new OwnedResourceKey(
                ownerInstanceId,
                SubscriptionResourceKindId,
                derived));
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal static Result<IReadOnlyList<OwnedResourceKey>> SortForEvaluation(
            IReadOnlyList<OwnedResourceKey>? resources)
        {
            if (resources is null)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource list is null."));
            }

            int count = resources.Count;
            if (count == 0)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Success(resources);
            }

            bool alreadySorted = true;
            for (int index = 0; index < count; index++)
            {
                OwnedResourceKey resource = resources[index];
                Result<Unit> validation = ValidateResource(resource);
                if (!validation.IsSuccess)
                {
                    return Result<IReadOnlyList<OwnedResourceKey>>.Failure(validation.Error);
                }

                for (int previousIndex = 0; previousIndex < index; previousIndex++)
                {
                    if (resources[previousIndex] == resource)
                    {
                        return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Owned resource list contains a duplicate key.",
                            $"Index={index}; ResourceKind={resource.ResourceKindId}."));
                    }
                }

                if (index > 0)
                {
                    if (resource.OwnerInstanceId != resources[0].OwnerInstanceId)
                    {
                        return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Owned resource list contains keys with different owners.",
                            $"Index={index}; ResourceKind={resource.ResourceKindId}."));
                    }

                    if (CompareOwnedResources(resources[index - 1], resource) >= 0)
                    {
                        alreadySorted = false;
                    }
                }
            }

            if (alreadySorted)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Success(resources);
            }

            OwnedResourceKey[] copy = new OwnedResourceKey[count];
            for (int index = 0; index < count; index++)
            {
                copy[index] = resources[index];
            }

            Array.Sort(copy, CompareOwnedResources);
            return Result<IReadOnlyList<OwnedResourceKey>>.Success(Array.AsReadOnly(copy));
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private static OwnedResourceKey[] SortCopy(OwnedResourceKey[] resources)
        {
            OwnedResourceKey[] copy = new OwnedResourceKey[resources.Length];
            Array.Copy(resources, copy, resources.Length);
            Array.Sort(copy, CompareOwnedResources);
            return copy;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal static ulong ComputeSubscriptionOrdinal(string stableSubscriptionKey)
        {
            int keyByteCount = Encoding.UTF8.GetByteCount(stableSubscriptionKey);
            int totalLength = SubscriptionDerivationDomainBytes.Length + keyByteCount;
            byte[]? rented = null;
            Span<byte> buffer = totalLength <= 512
                ? stackalloc byte[512]
                : (rented = ArrayPool<byte>.Shared.Rent(totalLength));
            try
            {
                Span<byte> input = buffer.Slice(0, totalLength);
                SubscriptionDerivationDomainBytes.CopyTo(input);
                if (keyByteCount > 0)
                {
                    Encoding.UTF8.GetBytes(stableSubscriptionKey, input.Slice(SubscriptionDerivationDomainBytes.Length, keyByteCount));
                }

                Span<byte> digest = stackalloc byte[32];
                SHA256.HashData(input, digest);
                return BinaryPrimitives.ReadUInt64LittleEndian(digest.Slice(0, sizeof(ulong)));
            }
            finally
            {
                if (rented is not null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }
    }

    /// <summary>
    /// Builds immutable, deterministically ordered wakeup batches from candidate identifiers and one trigger signal.
    /// Candidate identifiers are validated, deduplicated, and sorted ascending by <see cref="StableId"/>.
    /// </summary>
    public static class RuleWakeupFactory
    {
        private static readonly IReadOnlyList<RuleWakeup> EmptyWakeups =
            Array.AsReadOnly(Array.Empty<RuleWakeup>());

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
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

            int count = candidateIds.Count;
            if (count == 0)
            {
                return Result<IReadOnlyList<RuleWakeup>>.Success(EmptyWakeups);
            }

            bool strictlyAscending = true;
            StableId previous = candidateIds[0];
            for (int index = 0; index < count; index++)
            {
                StableId candidate = candidateIds[index];
                if (candidate.IsEmpty)
                {
                    return Result<IReadOnlyList<RuleWakeup>>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Candidate rule instance identifier is empty.",
                        string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
                }

                if (index > 0 && previous.CompareTo(candidate) >= 0)
                {
                    strictlyAscending = false;
                }

                previous = candidate;
            }

            if (strictlyAscending)
            {
                RuleWakeup[] fastWakeups = new RuleWakeup[count];
                for (int index = 0; index < count; index++)
                {
                    fastWakeups[index] = new RuleWakeup(candidateIds[index], signal);
                }

                return Result<IReadOnlyList<RuleWakeup>>.Success(Array.AsReadOnly(fastWakeups));
            }

            SortedSet<StableId> ordered = new();
            for (int index = 0; index < count; index++)
            {
                ordered.Add(candidateIds[index]);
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
