namespace Gsr.Benchmarks.Harness;

/// <summary>
/// Deterministic SplitMix64 generator used solely for fixed-seed dataset generation. No wall clock or system
/// random source participates in dataset construction.
/// </summary>
public struct DeterministicRandom
{
    private ulong _state;

    public DeterministicRandom(ulong seed)
    {
        _state = seed;
    }

    public ulong NextUInt64()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int NextInt32(int exclusiveUpperBound)
    {
        if (exclusiveUpperBound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound), "Bound must be positive.");
        }

        return (int)(NextUInt64() % (ulong)exclusiveUpperBound);
    }

    public int NextInt32(int inclusiveMinimum, int exclusiveMaximum)
    {
        if (exclusiveMaximum <= inclusiveMinimum)
        {
            throw new ArgumentOutOfRangeException(nameof(exclusiveMaximum), "Range must be positive.");
        }

        ulong range = (ulong)((long)exclusiveMaximum - inclusiveMinimum);
        return (int)(inclusiveMinimum + (long)(NextUInt64() % range));
    }

    public long NextInt64(long inclusiveMinimum, long exclusiveMaximum)
    {
        if (exclusiveMaximum <= inclusiveMinimum)
        {
            throw new ArgumentOutOfRangeException(nameof(exclusiveMaximum), "Range must be positive.");
        }

        ulong range = (ulong)(exclusiveMaximum - inclusiveMinimum);
        return inclusiveMinimum + (long)(NextUInt64() % range);
    }

    public bool NextBool()
    {
        return (NextUInt64() & 1UL) == 0UL;
    }
}
