using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class StableIdTests
{
    private static readonly StableId GoldenParent = new(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);

    [Fact]
    public void IsEmpty_ZeroHighAndLow_ReturnsTrue()
    {
        StableId id = new(0, 0);

        Assert.True(id.IsEmpty);
    }

    [Theory]
    [InlineData(1UL, 0UL)]
    [InlineData(0UL, 1UL)]
    [InlineData(ulong.MaxValue, 0UL)]
    [InlineData(0UL, ulong.MaxValue)]
    public void IsEmpty_AnyComponentSet_ReturnsFalse(ulong high, ulong low)
    {
        StableId id = new(high, low);

        Assert.False(id.IsEmpty);
    }

    [Fact]
    public void CompareTo_HigherHigh_OrdersAfterLowerHigh()
    {
        StableId lower = new(1, ulong.MaxValue);
        StableId higher = new(2, 0);

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CompareTo_SameHighLowerLow_OrdersBeforeHigherLow()
    {
        StableId lower = new(7, 1);
        StableId higher = new(7, 2);

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CompareTo_SameValues_ReturnsZero()
    {
        StableId first = new(7, 9);
        StableId second = new(7, 9);

        Assert.Equal(0, first.CompareTo(second));
    }

    [Fact]
    public void Derive_GoldenVectorWithOrdinal42_ReturnsExpectedStableId()
    {
        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 42);

        Assert.True(result.IsSuccess);
        Assert.Equal(new StableId(0x7EE0EDBBA45BF697UL, 0x5255F05D0A252EA2UL), result.Value);
    }

    [Fact]
    public void Derive_GoldenVectorWithOrdinalZero_ReturnsExpectedStableId()
    {
        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, "combat.projectile", 0);

        Assert.True(result.IsSuccess);
        Assert.Equal(new StableId(0xBF19F55FB8A96804UL, 0x4A45E7A1C7AB8F01UL), result.Value);
    }

    [Fact]
    public void EncodeDerivationInput_GoldenVector_ReturnsExpectedCanonicalBytes()
    {
        byte[] expected = Convert.FromHexString(
            "4753522d535441424c452d494401000000efcdab89674523011032547698badcfe0a0000006773722e656e746974792a00000000000000");

        Result<byte[]> result = StableIdDerivation.EncodeDerivationInput(GoldenParent, "gsr.entity", 42);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value);
    }

    [Fact]
    public void Encode_GoldenStableId_ReturnsLittleEndianHighThenLowBytes()
    {
        byte[] expected =
        [
            0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01,
            0x18, 0x17, 0x16, 0x15, 0x14, 0x13, 0x12, 0x11,
        ];
        StableId id = new(0x0102030405060708UL, 0x1112131415161718UL);

        byte[] actual = StableIdDerivation.Encode(id);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Derive_SameInputTwice_ReturnsEqualIds()
    {
        StableId first = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 42).Value;
        StableId second = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 42).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void Derive_NamespaceWithCaseAndWhitespace_MatchesCanonicalDerivation()
    {
        StableId canonical = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 42).Value;
        StableId padded = StableIdDerivation.Derive(GoldenParent, "  GSR.Entity  ", 42).Value;

        Assert.Equal(canonical, padded);
    }

    [Fact]
    public void Derive_DifferentOrdinal_ReturnsDifferentId()
    {
        StableId first = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 1).Value;
        StableId second = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 2).Value;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Derive_DifferentNamespace_ReturnsDifferentId()
    {
        StableId first = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 42).Value;
        StableId second = StableIdDerivation.Derive(GoldenParent, "gsr.item", 42).Value;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Derive_DifferentParent_ReturnsDifferentId()
    {
        StableId first = StableIdDerivation.Derive(GoldenParent, "gsr.entity", 42).Value;
        StableId second = StableIdDerivation.Derive(new StableId(1, 2), "gsr.entity", 42).Value;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Derive_EmptyParent_ReturnsInvalidArgumentFailure()
    {
        Result<StableId> result = StableIdDerivation.Derive(new StableId(0, 0), "gsr.entity", 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("StableId derivation parent is empty.", result.Error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public void Derive_EmptyNamespace_ReturnsInvalidArgumentFailure(string? creationNamespace)
    {
        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, creationNamespace, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("StableId derivation namespace is empty.", result.Error.Message);
    }

    [Theory]
    [InlineData("bad/ns")]
    [InlineData("bad ns")]
    [InlineData("bad$ns")]
    [InlineData("gsr.entity!")]
    [InlineData("é")]
    public void Derive_InvalidNamespaceCharacters_ReturnsInvalidArgumentFailure(string creationNamespace)
    {
        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, creationNamespace, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("StableId derivation namespace has invalid characters.", result.Error.Message);
    }

    [Fact]
    public void Derive_OverMaxLengthNamespace_ReturnsInvalidArgumentFailure()
    {
        string creationNamespace = new('a', 129);

        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, creationNamespace, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Derive_MaxLengthNamespace_ReturnsSuccess()
    {
        string creationNamespace = new('a', 128);

        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, creationNamespace, 0);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Derive_UnpairedSurrogateNamespace_ReturnsInvalidArgumentEncodingFailure()
    {
        Result<StableId> result = StableIdDerivation.Derive(GoldenParent, "\uD800", 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("StableId derivation namespace cannot be encoded as UTF-8.", result.Error.Message);
    }

    [Fact]
    public void DerivationMetadata_Constants_MatchVersionOneContract()
    {
        Assert.Equal("gsr.stable-id.sha256", StableIdDerivation.AlgorithmId);
        Assert.Equal(1, StableIdDerivation.AlgorithmVersion);
        Assert.Equal(16, StableIdDerivation.EncodedByteLength);
    }
}
