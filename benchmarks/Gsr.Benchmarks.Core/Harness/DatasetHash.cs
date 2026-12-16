using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Gsr.Benchmarks.Harness;

/// <summary>
/// Canonical little-endian SHA-256 dataset hash builder. Hash input includes configuration, seed, data distribution
/// version, and generated dataset fields using only typed writes.
/// </summary>
public sealed class DatasetHashBuilder : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public void AddBool(bool value)
    {
        Span<byte> buffer = stackalloc byte[1];
        buffer[0] = value ? (byte)1 : (byte)0;
        _hash.AppendData(buffer);
    }

    public void AddInt32(int value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        _hash.AppendData(buffer);
    }

    public void AddInt64(long value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        _hash.AppendData(buffer);
    }

    public void AddUInt64(ulong value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        _hash.AppendData(buffer);
    }

    public void AddString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        AddInt32(bytes.Length);
        _hash.AppendData(bytes);
    }

    public void AddBytes(ReadOnlySpan<byte> value)
    {
        AddInt32(value.Length);
        _hash.AppendData(value);
    }

    public string Finish()
    {
        byte[] digest = _hash.GetHashAndReset();
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    public void Dispose()
    {
        _hash.Dispose();
    }

    public static string ComputeContentSetHash(string descriptor)
    {
        using DatasetHashBuilder builder = new();
        builder.AddString("GSR-BENCH-CONTENT-SET-V1");
        builder.AddString(descriptor);
        return builder.Finish();
    }

    public static string FormatSeed(ulong seed)
    {
        return "0x" + seed.ToString("x16", CultureInfo.InvariantCulture);
    }
}
