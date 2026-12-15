# 参考实现 06 · 独立、可存档的 RNG Stream

算法推荐见 ADR-009：xoshiro256** version 1；初始状态用 SplitMix64 派生。该算法在 ADR 未 Accepted 前是推荐参考，不得悄悄更换。

## 1. 状态 DTO

```csharp
// RngStateDto and RngStreamKey are defined in Gsr.Abstractions.Random.
```

每个 stream 的唯一键：`(WorldId, OwnerStableId, StreamName, StreamVersion)`。`StreamName` 是稳定业务用途 ID（例如 `combat.hit-roll`），不要依赖调用方法名或代码行号。

## 2. SplitMix64 seed expansion 与 xoshiro256**

```csharp
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Numerics;

namespace Gsr.Runtime.Random;

public sealed class Xoshiro256StarStar : IRandomStream
{
    private ulong _s0, _s1, _s2, _s3;
    private readonly string _seedDerivationId;
    private readonly int _seedDerivationVersion;
    public RngStreamKey Key { get; }
    public ulong DrawCount { get; private set; }

    public Xoshiro256StarStar(RngStreamKey key, ulong seed0, ulong seed1, ulong seed2, ulong seed3,
        string seedDerivationId = "sha256-splitmix64", int seedDerivationVersion = 1)
    {
        if ((seed0 | seed1 | seed2 | seed3) == 0)
            throw new ArgumentException("xoshiro state cannot be all zero.");
        if (string.IsNullOrWhiteSpace(seedDerivationId) || seedDerivationVersion <= 0)
            throw new ArgumentException("Invalid seed derivation version.");
        Key = key;
        _seedDerivationId = seedDerivationId;
        _seedDerivationVersion = seedDerivationVersion;
        _s0 = seed0; _s1 = seed1; _s2 = seed2; _s3 = seed3;
    }

    public ulong NextUInt64()
    {
        ulong result = RotateLeft(_s1 * 5, 7) * 9;
        ulong t = _s1 << 17;
        _s2 ^= _s0; _s3 ^= _s1; _s1 ^= _s2; _s0 ^= _s3;
        _s2 ^= t; _s3 = RotateLeft(_s3, 45);
        DrawCount = checked(DrawCount + 1);
        return result;
    }

    public Fixed64 NextUnitFixed64() => Fixed64.FromRaw((long)(NextUInt64() >> 32));
    private uint NextUInt32() => (uint)(NextUInt64() >> 32);

    public int NextInt32(int exclusiveUpperBound)
    {
        if (exclusiveUpperBound <= 0) throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound));
        // Rejection sampling removes modulo bias; rejected draws are part of DrawCount.
        uint bound = (uint)exclusiveUpperBound;
        uint threshold = unchecked((uint)(0u - bound)) % bound;
        while (true)
        {
            uint value = NextUInt32();
            if (value >= threshold) return (int)(value % bound);
        }
    }

    public RngStateDto Capture() => new("xoshiro256**", 1, _seedDerivationId, _seedDerivationVersion, _s0, _s1, _s2, _s3, DrawCount);

    public static Xoshiro256StarStar Restore(RngStreamKey key, RngStateDto state)
    {
        if (state.AlgorithmId != "xoshiro256**" || state.AlgorithmVersion != 1 ||
            state.SeedDerivationId != "sha256-splitmix64" || state.SeedDerivationVersion != 1)
            throw new NotSupportedException("Unsupported RNG or seed derivation algorithm/version.");
        var rng = new Xoshiro256StarStar(key, state.S0, state.S1, state.S2, state.S3,
            state.SeedDerivationId, state.SeedDerivationVersion);
        rng.DrawCount = state.DrawCount;
        return rng;
    }

    private static ulong RotateLeft(ulong value, int shift)
        => (value << shift) | (value >> (64 - shift));
}

public sealed class SplitMix64
{
    private ulong _state;
    public SplitMix64(ulong seed) => _state = seed;
    public ulong Next()
    {
        ulong z = (_state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
```

上面构造函数输入四个种子词；正式工厂必须用带长度前缀的稳定编码对 WorldSeed/OwnerStableId/StreamName/StreamVersion 做 hash，再用 SplitMix64 展开四词。不得使用 `string.GetHashCode()`、默认文化字符串编码或 `Random.Shared`。


## 2.1 Stable seed derivation (reference implementation)

```csharp
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Random;

namespace Gsr.Runtime.Random;

public static class RngSeedDeriver
{
    public static (ulong S0, ulong S1, ulong S2, ulong S3) Derive(
        ulong worldSeed, RngStreamKey key)
    {
        if (key.WorldId.IsEmpty || key.OwnerId.IsEmpty ||
            string.IsNullOrWhiteSpace(key.StreamName) || key.StreamVersion <= 0)
            throw new ArgumentException("Invalid RNG stream key.", nameof(key));

        byte[] name = Encoding.UTF8.GetBytes(key.StreamName);
        // Stable fixed-width fields + length-prefixed UTF-8; never use string.GetHashCode().
        byte[] input = new byte[8 + 16 + 16 + 4 + 4 + name.Length];
        int offset = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, 8), worldSeed); offset += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, 8), key.WorldId.High); offset += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, 8), key.WorldId.Low); offset += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, 8), key.OwnerId.High); offset += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, 8), key.OwnerId.Low); offset += 8;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, 4), key.StreamVersion); offset += 4;
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, 4), name.Length); offset += 4;
        name.CopyTo(input.AsSpan(offset));

        byte[] digest = SHA256.HashData(input);
        ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, 8));
        var splitMix = new SplitMix64(seed);
        ulong s0 = splitMix.Next(), s1 = splitMix.Next(), s2 = splitMix.Next(), s3 = splitMix.Next();
        if ((s0 | s1 | s2 | s3) == 0) s0 = 1;
        return (s0, s1, s2, s3);
    }
}
```

The encoding above is normative for this proposed seed derivation version. A production implementation must include a derivation algorithm ID/version alongside the stream's PRNG AlgorithmId/version; changing the hash/encoding must not silently alter existing stream seeds.

## 3. 并行访问

一个 mutable stream 在任何时刻只有一个逻辑 owner。若同一对象流被多个独立 Worker 使用，不能加锁共享调用（锁竞争顺序不稳定）；应在确定性屏障预分配子流，或将 Draw Request 以 `(ProcessorId, PartitionId, LocalSequence)` 排序交给 owner lane。

## 4. Golden tests

测试算法已知向量、种子派生向量、非零状态、NextInt32 边界/拒绝采样、捕获→恢复后 1M 抽样一致、Owner/StreamName 互相隔离、不同 worker completion 顺序对结果无影响。存档需保存每条 active stream 的 AlgorithmId/Version/state/draw count。
