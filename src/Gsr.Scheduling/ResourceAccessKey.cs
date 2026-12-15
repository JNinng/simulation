namespace Gsr.Scheduling.Contracts;

/// <summary>
/// Stable key identifying a schedulable resource as <c>(ResourceKindId, ScopeKey, ResourceKey)</c>.
/// Each component is trimmed and must be non-empty after trimming; comparison and equality are ordinal and
/// culture-independent so that graph construction never depends on culture or process-specific hash order.
/// </summary>
public readonly record struct ResourceAccessKey : IComparable<ResourceAccessKey>
{
    private readonly string? _resourceKindId;
    private readonly string? _scopeKey;
    private readonly string? _resourceKey;

    public ResourceAccessKey(string ResourceKindId, string ScopeKey, string ResourceKey)
    {
        _resourceKindId = Normalize(ResourceKindId, nameof(ResourceKindId));
        _scopeKey = Normalize(ScopeKey, nameof(ScopeKey));
        _resourceKey = Normalize(ResourceKey, nameof(ResourceKey));
    }

    public string ResourceKindId
    {
        get => _resourceKindId ?? string.Empty;
        init => _resourceKindId = Normalize(value, nameof(ResourceKindId));
    }

    public string ScopeKey
    {
        get => _scopeKey ?? string.Empty;
        init => _scopeKey = Normalize(value, nameof(ScopeKey));
    }

    public string ResourceKey
    {
        get => _resourceKey ?? string.Empty;
        init => _resourceKey = Normalize(value, nameof(ResourceKey));
    }

    public void Deconstruct(out string resourceKindId, out string scopeKey, out string resourceKey)
    {
        resourceKindId = ResourceKindId;
        scopeKey = ScopeKey;
        resourceKey = ResourceKey;
    }

    public int CompareTo(ResourceAccessKey other)
    {
        int comparison = string.CompareOrdinal(ResourceKindId, other.ResourceKindId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(ScopeKey, other.ScopeKey);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(ResourceKey, other.ResourceKey);
    }

    public bool Equals(ResourceAccessKey other)
    {
        return string.Equals(ResourceKindId, other.ResourceKindId, StringComparison.Ordinal)
            && string.Equals(ScopeKey, other.ScopeKey, StringComparison.Ordinal)
            && string.Equals(ResourceKey, other.ResourceKey, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            const int offsetBasis = (int)2166136261;
            const int prime = 16777619;
            int hash = offsetBasis;
            hash = AppendOrdinalHash(hash, ResourceKindId, prime);
            hash = AppendOrdinalHash(hash, ScopeKey, prime);
            hash = AppendOrdinalHash(hash, ResourceKey, prime);
            return hash;
        }
    }

    public override string ToString()
    {
        return string.Concat(ResourceKindId, "/", ScopeKey, "/", ResourceKey);
    }

    private static string Normalize(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Resource access key component must not be empty.", parameterName);
        }

        return value.Trim();
    }

    private static int AppendOrdinalHash(int hash, string value, int prime)
    {
        unchecked
        {
            foreach (char character in value)
            {
                hash = (hash ^ character) * prime;
            }

            return hash;
        }
    }
}

/// <summary>
/// A processor's declared access mode on a single <see cref="ResourceAccessKey"/>.
/// </summary>
public readonly record struct ResourceAccess(ResourceAccessKey Key, AccessMode Mode);
