using Gsr.Abstractions.Identity;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class DefinitionVersionTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 2, 3)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue)]
    public void IsValid_NonNegativeParts_ReturnsTrue(int major, int minor, int patch)
    {
        DefinitionVersion version = new(major, minor, patch);

        Assert.True(version.IsValid);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    public void IsValid_NegativePart_ReturnsFalse(int major, int minor, int patch)
    {
        DefinitionVersion version = new(major, minor, patch);

        Assert.False(version.IsValid);
    }

    [Theory]
    [InlineData(1, 0, 0, 2, 0, 0, -1)]
    [InlineData(1, 2, 0, 1, 10, 0, -1)]
    [InlineData(1, 2, 3, 1, 2, 4, -1)]
    [InlineData(1, 2, 3, 1, 2, 3, 0)]
    [InlineData(2, 0, 0, 1, 9, 9, 1)]
    public void CompareTo_SemanticParts_ReturnsExpectedSign(
        int leftMajor, int leftMinor, int leftPatch,
        int rightMajor, int rightMinor, int rightPatch,
        int expectedSign)
    {
        DefinitionVersion left = new(leftMajor, leftMinor, leftPatch);
        DefinitionVersion right = new(rightMajor, rightMinor, rightPatch);

        Assert.Equal(expectedSign, Math.Sign(left.CompareTo(right)));
    }
}
