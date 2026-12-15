using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Random;

/// <summary>
/// Mutable deterministic random stream. Instances are owned by one logical lane, are not thread-safe, and must
/// not be shared across workers. <see cref="DrawCount"/> counts every underlying draw, including draws rejected by
/// <see cref="NextInt32"/> rejection sampling.
/// </summary>
public interface IRandomStream
{
    RngStreamKey Key { get; }

    ulong DrawCount { get; }

    /// <summary>Returns the next raw 64-bit algorithm output and advances the stream state.</summary>
    ulong NextUInt64();

    /// <summary>
    /// Returns a uniform value in <c>[0, exclusiveUpperBound)</c>. Rejection sampling removes modulo bias;
    /// rejected draws still advance <see cref="DrawCount"/>. Requires <paramref name="exclusiveUpperBound"/> to be
    /// positive.
    /// </summary>
    int NextInt32(int exclusiveUpperBound);

    /// <summary>Returns a Q32.32 value in <c>[0, 1)</c> built from the high 32 bits of one draw.</summary>
    Fixed64 NextUnitFixed64();

    /// <summary>Captures the complete stream state, including algorithm identifiers, words, and draw count.</summary>
    RngStateDto Capture();
}

/// <summary>
/// Creates and restores deterministic random streams for one world. Each stream key identifies exactly one owner
/// lane; repeated opens of the same key return the same stream instance, and restoring an existing key replaces
/// that lane's state in place so no second independent stream can share the key.
/// </summary>
public interface IRandomService
{
    /// <summary>Opens the unique stream for <paramref name="key"/>, deriving its initial state if absent.</summary>
    Result<IRandomStream> Open(RngStreamKey key);

    /// <summary>
    /// Restores <paramref name="key"/> from a captured state after validating the key, algorithm identifiers,
    /// versions, and non-zero state. Unsupported metadata and all-zero state are rejected with a failed result.
    /// </summary>
    Result<IRandomStream> Restore(RngStreamKey key, RngStateDto state);
}
