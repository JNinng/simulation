using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class ObjectKindIdTests
{
    [Theory]
    [InlineData("Entity", "entity")]
    [InlineData("  gsr.entity  ", "gsr.entity")]
    [InlineData("A_B-C.1", "a_b-c.1")]
    public void Create_NormalizableValue_ReturnsCanonicalLowercase(string input, string expected)
    {
        Result<ObjectKindId> result = ObjectKindId.Create(input);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.Value);
    }

    [Fact]
    public void Create_MaxLengthValue_ReturnsSuccess()
    {
        string value = new('a', 128);

        Result<ObjectKindId> result = ObjectKindId.Create(value);

        Assert.True(result.IsSuccess);
        Assert.Equal(value, result.Value.Value);
    }

    [Fact]
    public void Create_OverMaxLengthValue_ReturnsInvalidArgumentFailure()
    {
        Result<ObjectKindId> result = ObjectKindId.Create(new string('a', 129));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("ObjectKindId has invalid characters.", result.Error.Message);
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("bad/name")]
    [InlineData("bad@name")]
    [InlineData("bad\tname")]
    [InlineData("é")]
    public void Create_InvalidCharacters_ReturnsInvalidArgumentFailure(string value)
    {
        Result<ObjectKindId> result = ObjectKindId.Create(value);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("ObjectKindId has invalid characters.", result.Error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_EmptyOrWhitespace_ReturnsInvalidArgumentFailure(string? value)
    {
        Result<ObjectKindId> result = ObjectKindId.Create(value);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("ObjectKindId is empty.", result.Error.Message);
    }

    [Fact]
    public void Default_Value_ReturnsEmptyString()
    {
        ObjectKindId kind = default;

        Assert.Equal(string.Empty, kind.Value);
    }

    [Fact]
    public void CompareTo_HyphenVsLetter_UsesOrdinalCharacterOrder()
    {
        ObjectKindId left = ObjectKindId.Create("a-b").Value;
        ObjectKindId right = ObjectKindId.Create("ab").Value;

        Assert.Equal(-1, Math.Sign(left.CompareTo(right)));
    }

    [Fact]
    public void CompareTo_EqualValues_ReturnsZero()
    {
        ObjectKindId left = ObjectKindId.Create("Entity").Value;
        ObjectKindId right = ObjectKindId.Create("entity").Value;

        Assert.Equal(0, left.CompareTo(right));
    }
}
