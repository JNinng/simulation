using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Identity;

/// <summary>
/// Persistent 128-bit identity of a logical object. A <see cref="StableId"/> is never reused after object removal.
/// External identifiers (for example imported UUIDv7 values) are assigned directly; identifiers created inside the
/// simulation must come from <see cref="StableIdDerivation"/> with its algorithm version recorded alongside saved state.
/// </summary>
public readonly record struct StableId(ulong High, ulong Low) : IComparable<StableId>
{
    public bool IsEmpty => High == 0 && Low == 0;

    public int CompareTo(StableId other)
    {
        int highComparison = High.CompareTo(other.High);
        return highComparison != 0 ? highComparison : Low.CompareTo(other.Low);
    }
}

/// <summary>
/// Versioned deterministic derivation of in-simulation <see cref="StableId"/> values and stable byte encodings.
/// The byte layout is fixed little-endian and independent of culture, process, and platform.
/// </summary>
public static class StableIdDerivation
{
    /// <summary>Identifier of the derivation algorithm stored alongside deterministic identifiers.</summary>
    public const string AlgorithmId = "gsr.stable-id.sha256";

    /// <summary>Version of <see cref="AlgorithmId"/>. Changing the byte layout requires a new version.</summary>
    public const int AlgorithmVersion = 1;

    /// <summary>Canonical encoded size of a <see cref="StableId"/> in bytes (High then Low, little-endian).</summary>
    public const int EncodedByteLength = 16;

    private const int DomainLabelLength = 13;
    private const int VersionLength = sizeof(int);
    private const int ParentLength = 16;
    private const int LengthPrefixLength = sizeof(int);
    private const int OrdinalLength = sizeof(ulong);

    private static readonly byte[] DomainLabel = Encoding.ASCII.GetBytes("GSR-STABLE-ID");
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Encodes a <see cref="StableId"/> as 16 canonical bytes: High then Low, each little-endian.</summary>
    public static byte[] Encode(StableId id)
    {
        byte[] bytes = new byte[EncodedByteLength];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0, sizeof(ulong)), id.High);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(sizeof(ulong), sizeof(ulong)), id.Low);
        return bytes;
    }

    /// <summary>
    /// Encodes the canonical derivation input: domain label, algorithm version, parent identifier, length-prefixed
    /// UTF-8 namespace, and ordinal. All multi-byte integers are little-endian.
    /// </summary>
    public static Result<byte[]> EncodeDerivationInput(StableId parentId, string? creationNamespace, ulong ordinal)
    {
        if (parentId.IsEmpty)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "StableId derivation parent is empty."));
        }

        if (string.IsNullOrWhiteSpace(creationNamespace))
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "StableId derivation namespace is empty."));
        }

        string canonicalNamespace = creationNamespace.Trim().ToLowerInvariant();
        if (!TryEncodeUtf8(canonicalNamespace, out byte[] namespaceBytes))
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "StableId derivation namespace cannot be encoded as UTF-8.",
                "The namespace contains invalid UTF-16 surrogate data."));
        }

        if (canonicalNamespace.Length > 128 || !IsCanonicalNamespace(canonicalNamespace))
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "StableId derivation namespace has invalid characters."));
        }

        int totalLength = DomainLabelLength + VersionLength + ParentLength + LengthPrefixLength +
            namespaceBytes.Length + OrdinalLength;
        byte[] input = new byte[totalLength];
        int offset = 0;

        DomainLabel.CopyTo(input.AsSpan(offset, DomainLabelLength));
        offset += DomainLabelLength;

        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, VersionLength), AlgorithmVersion);
        offset += VersionLength;

        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, sizeof(ulong)), parentId.High);
        offset += sizeof(ulong);

        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, sizeof(ulong)), parentId.Low);
        offset += sizeof(ulong);

        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(offset, LengthPrefixLength), namespaceBytes.Length);
        offset += LengthPrefixLength;

        namespaceBytes.CopyTo(input.AsSpan(offset, namespaceBytes.Length));
        offset += namespaceBytes.Length;

        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(offset, OrdinalLength), ordinal);
        return Result<byte[]>.Success(input);
    }

    /// <summary>
    /// Derives a deterministic <see cref="StableId"/> from a non-empty parent identifier, a validated creation
    /// namespace, and a deterministic ordinal using <see cref="AlgorithmId"/> version <see cref="AlgorithmVersion"/>.
    /// </summary>
    public static Result<StableId> Derive(StableId parentId, string? creationNamespace, ulong ordinal)
    {
        Result<byte[]> input = EncodeDerivationInput(parentId, creationNamespace, ordinal);
        if (!input.IsSuccess)
        {
            return Result<StableId>.Failure(input.Error);
        }

        byte[] digest = SHA256.HashData(input.Value);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong)));
        StableId derived = new(high, low);
        if (derived.IsEmpty)
        {
            return Result<StableId>.Failure(new GsrError(
                ErrorCode.InternalError,
                "StableId derivation produced an empty identifier."));
        }

        return Result<StableId>.Success(derived);
    }

    private static bool TryEncodeUtf8(string value, out byte[] bytes)
    {
        try
        {
            bytes = StrictUtf8.GetBytes(value);
            return true;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }

    private static bool IsCanonicalNamespace(string value)
    {
        foreach (char c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
