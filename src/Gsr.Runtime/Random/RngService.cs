using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;

namespace Gsr.Runtime.Random;

/// <summary>
/// Per-world deterministic random stream service. Initial states are derived from the world seed and the complete
/// stream key using the versioned <c>sha256-splitmix64</c> derivation and expanded into an
/// <c>xoshiro256**</c> v1 stream. The service registry is protected for concurrent opens; individual streams are
/// mutable, single-lane objects and are not thread-safe.
/// </summary>
public sealed class RngService : IRandomService
{
    /// <summary>Algorithm identifier stored in every captured stream state.</summary>
    public const string AlgorithmId = "xoshiro256**";

    /// <summary>Version of <see cref="AlgorithmId"/>.</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>Seed derivation identifier stored in every captured stream state.</summary>
    public const string SeedDerivationId = "sha256-splitmix64";

    /// <summary>Version of <see cref="SeedDerivationId"/>.</summary>
    public const int SeedDerivationVersion = 1;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _sync = new();
    private readonly WorldId _worldId;
    private readonly ulong _worldSeed;
    private readonly Dictionary<RngStreamKey, Xoshiro256StarStarStream> _streams = new();

    /// <summary>Creates a stream service bound to one world and its persistent world seed.</summary>
    public RngService(WorldId worldId, ulong worldSeed)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
        }

        _worldId = worldId;
        _worldSeed = worldSeed;
    }

    public Result<IRandomStream> Open(RngStreamKey key)
    {
        if (!TryValidateKey(key, out byte[] streamNameBytes, out GsrError keyError))
        {
            return Result<IRandomStream>.Failure(keyError);
        }

        lock (_sync)
        {
            if (_streams.TryGetValue(key, out Xoshiro256StarStarStream? existing))
            {
                return Result<IRandomStream>.Success(existing);
            }

            (ulong s0, ulong s1, ulong s2, ulong s3) = RngSeedDeriver.Derive(
                _worldSeed,
                key,
                streamNameBytes);
            Xoshiro256StarStarStream stream = new(key, s0, s1, s2, s3, drawCount: 0);
            _streams.Add(key, stream);
            return Result<IRandomStream>.Success(stream);
        }
    }

    public Result<IRandomStream> Restore(RngStreamKey key, RngStateDto state)
    {
        if (!TryValidateKey(key, out _, out GsrError keyError))
        {
            return Result<IRandomStream>.Failure(keyError);
        }

        if (state is null)
        {
            return Result<IRandomStream>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "RNG state is null."));
        }

        if (!TryValidateState(state, out GsrError stateError))
        {
            return Result<IRandomStream>.Failure(stateError);
        }

        lock (_sync)
        {
            if (_streams.TryGetValue(key, out Xoshiro256StarStarStream? existing))
            {
                existing.RestoreState(state);
                return Result<IRandomStream>.Success(existing);
            }

            Xoshiro256StarStarStream stream = new(key, state.S0, state.S1, state.S2, state.S3, state.DrawCount);
            _streams.Add(key, stream);
            return Result<IRandomStream>.Success(stream);
        }
    }

    private bool TryValidateKey(RngStreamKey key, out byte[] streamNameBytes, out GsrError error)
    {
        streamNameBytes = [];

        if (key.WorldId.IsEmpty)
        {
            error = new GsrError(ErrorCode.InvalidArgument, "RNG stream key world identifier is empty.");
            return false;
        }

        if (key.WorldId != _worldId)
        {
            error = new GsrError(
                ErrorCode.WrongWorld,
                "RNG stream key belongs to a different world.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ServiceWorld=({_worldId.High},{_worldId.Low}); KeyWorld=({key.WorldId.High},{key.WorldId.Low})."));
            return false;
        }

        if (key.OwnerId.IsEmpty)
        {
            error = new GsrError(ErrorCode.InvalidArgument, "RNG stream key owner identifier is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(key.StreamName))
        {
            error = new GsrError(ErrorCode.InvalidArgument, "RNG stream name is empty.");
            return false;
        }

        if (key.StreamVersion <= 0)
        {
            error = new GsrError(
                ErrorCode.InvalidArgument,
                "RNG stream version must be positive.",
                string.Create(CultureInfo.InvariantCulture, $"StreamVersion={key.StreamVersion}."));
            return false;
        }

        if (!TryEncodeStreamName(key.StreamName, out streamNameBytes))
        {
            error = new GsrError(
                ErrorCode.InvalidArgument,
                "RNG stream name cannot be encoded as UTF-8.",
                "The stream name contains invalid UTF-16 surrogate data.");
            return false;
        }

        error = default;
        return true;
    }

    private static bool TryValidateState(RngStateDto state, out GsrError error)
    {
        if (string.IsNullOrWhiteSpace(state.AlgorithmId))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "RNG state algorithm identifier is missing.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(state.SeedDerivationId))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "RNG state seed derivation identifier is missing.");
            return false;
        }

        if (!string.Equals(state.AlgorithmId, AlgorithmId, StringComparison.Ordinal) ||
            state.AlgorithmVersion != AlgorithmVersion)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Unsupported RNG algorithm or version.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"AlgorithmId='{state.AlgorithmId}'; AlgorithmVersion={state.AlgorithmVersion}."));
            return false;
        }

        if (!string.Equals(state.SeedDerivationId, SeedDerivationId, StringComparison.Ordinal) ||
            state.SeedDerivationVersion != SeedDerivationVersion)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Unsupported RNG seed derivation or version.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SeedDerivationId='{state.SeedDerivationId}'; SeedDerivationVersion={state.SeedDerivationVersion}."));
            return false;
        }

        if ((state.S0 | state.S1 | state.S2 | state.S3) == 0)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "xoshiro256** state cannot be all zero.");
            return false;
        }

        error = default;
        return true;
    }

    private static bool TryEncodeStreamName(string streamName, out byte[] bytes)
    {
        try
        {
            bytes = StrictUtf8.GetBytes(streamName);
            return true;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }

    private static class RngSeedDeriver
    {
        private const int UInt64Size = sizeof(ulong);
        private const int Int32Size = sizeof(int);

        public static (ulong S0, ulong S1, ulong S2, ulong S3) Derive(
            ulong worldSeed,
            RngStreamKey key,
            byte[] streamNameBytes)
        {
            // Normative version 1 layout: world seed, WorldId, OwnerId, StreamVersion, then a length-prefixed
            // UTF-8 stream name. All multi-byte integers are little-endian.
            int totalLength = UInt64Size + (UInt64Size * 4) + (Int32Size * 2) + streamNameBytes.Length;
            byte[] input = new byte[totalLength];
            int offset = 0;

            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, UInt64Size), worldSeed);
            offset += UInt64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, UInt64Size), key.WorldId.High);
            offset += UInt64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, UInt64Size), key.WorldId.Low);
            offset += UInt64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, UInt64Size), key.OwnerId.High);
            offset += UInt64Size;
            BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, UInt64Size), key.OwnerId.Low);
            offset += UInt64Size;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, Int32Size), key.StreamVersion);
            offset += Int32Size;
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, Int32Size), streamNameBytes.Length);
            offset += Int32Size;
            streamNameBytes.CopyTo(input.AsSpan(offset));

            byte[] digest = SHA256.HashData(input);
            ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, UInt64Size));
            SplitMix64 splitMix = new(seed);
            ulong s0 = splitMix.Next();
            ulong s1 = splitMix.Next();
            ulong s2 = splitMix.Next();
            ulong s3 = splitMix.Next();
            if ((s0 | s1 | s2 | s3) == 0)
            {
                s0 = 1;
            }

            return (s0, s1, s2, s3);
        }
    }

    private sealed class SplitMix64
    {
        private ulong _state;

        public SplitMix64(ulong seed)
        {
            _state = seed;
        }

        public ulong Next()
        {
            _state = unchecked(_state + 0x9E3779B97F4A7C15UL);
            ulong z = _state;
            z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
            z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
            return z ^ (z >> 31);
        }
    }

    private sealed class Xoshiro256StarStarStream : IRandomStream
    {
        private ulong _s0;
        private ulong _s1;
        private ulong _s2;
        private ulong _s3;

        public Xoshiro256StarStarStream(
            RngStreamKey key,
            ulong s0,
            ulong s1,
            ulong s2,
            ulong s3,
            ulong drawCount)
        {
            if ((s0 | s1 | s2 | s3) == 0)
            {
                throw new ArgumentException("xoshiro256** state cannot be all zero.", nameof(s0));
            }

            Key = key;
            _s0 = s0;
            _s1 = s1;
            _s2 = s2;
            _s3 = s3;
            DrawCount = drawCount;
        }

        public RngStreamKey Key { get; }

        public ulong DrawCount { get; private set; }

        public ulong NextUInt64()
        {
            if (DrawCount == ulong.MaxValue)
            {
                throw new OverflowException("RNG draw count overflowed UInt64.");
            }

            ulong result = unchecked(RotateLeft(unchecked(_s1 * 5), 7) * 9);
            ulong t = _s1 << 17;
            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;
            _s2 ^= t;
            _s3 = RotateLeft(_s3, 45);
            DrawCount++;
            return result;
        }

        public int NextInt32(int exclusiveUpperBound)
        {
            if (exclusiveUpperBound <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound));
            }

            // Rejection sampling removes modulo bias; rejected draws are part of DrawCount.
            uint bound = (uint)exclusiveUpperBound;
            uint threshold = unchecked((uint)(0u - bound)) % bound;
            while (true)
            {
                uint value = NextUInt32();
                if (value >= threshold)
                {
                    return (int)(value % bound);
                }
            }
        }

        public Fixed64 NextUnitFixed64() => Fixed64.FromRaw((long)(NextUInt64() >> 32));

        public RngStateDto Capture() => new(
            RngService.AlgorithmId,
            RngService.AlgorithmVersion,
            RngService.SeedDerivationId,
            RngService.SeedDerivationVersion,
            _s0,
            _s1,
            _s2,
            _s3,
            DrawCount);

        public void RestoreState(RngStateDto state)
        {
            _s0 = state.S0;
            _s1 = state.S1;
            _s2 = state.S2;
            _s3 = state.S3;
            DrawCount = state.DrawCount;
        }

        private uint NextUInt32() => (uint)(NextUInt64() >> 32);

        private static ulong RotateLeft(ulong value, int shift)
            => (value << shift) | (value >> (64 - shift));
    }
}
