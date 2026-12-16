namespace Gsr.Benchmarks.Harness;

/// <summary>Deterministic 64-bit content fold used to incorporate complete generated datasets into the dataset hash.</summary>
public struct DeterministicFold
{
    private ulong _state;

    public DeterministicFold(ulong seed)
    {
        _state = 14695981039346656037UL ^ seed;
    }

    public void Add(ulong value)
    {
        _state ^= value;
        _state *= 1099511628211UL;
        _state ^= _state >> 29;
    }

    public void Add(long value)
    {
        Add(unchecked((ulong)value));
    }

    public void Add(int value)
    {
        Add(unchecked((ulong)(long)value));
    }

    public ulong Value => _state;

    public void AppendTo(DatasetHashBuilder builder)
    {
        builder.AddUInt64(_state);
    }
}
