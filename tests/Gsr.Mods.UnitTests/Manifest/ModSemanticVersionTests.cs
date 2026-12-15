using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Xunit;

namespace Gsr.Mods.UnitTests.Manifest;

public sealed class ModSemanticVersionTests
{
    [Fact]
    public void Parse_FullVersionWithPrereleaseAndBuild_PreservesComponents()
    {
        Result<ModSemanticVersion> result = ModSemanticVersion.Parse("1.2.3-alpha.1+build.5");

        Assert.True(result.IsSuccess);
        ModSemanticVersion version = result.Value;
        Assert.Equal(1, version.Major);
        Assert.Equal(2, version.Minor);
        Assert.Equal(3, version.Patch);
        Assert.Equal("alpha.1", version.Prerelease);
        Assert.Equal("build.5", version.BuildMetadata);
    }

    [Fact]
    public void Parse_ThreePartVersion_ReturnsNullPrereleaseAndBuild()
    {
        Result<ModSemanticVersion> result = ModSemanticVersion.Parse("1.2.3");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Prerelease);
        Assert.Null(result.Value.BuildMetadata);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("1.02.3")]
    [InlineData("1.2.03")]
    [InlineData("-1.2.3")]
    [InlineData("1.-2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-alpha..1")]
    [InlineData("1.2.3-alpha.01")]
    [InlineData("1.2.3+build..1")]
    [InlineData("v1.2.3")]
    [InlineData("1.2.3 ")]
    [InlineData(" 1.2.3")]
    [InlineData("2147483648.0.0")]
    [InlineData("1.2.x")]
    public void TryParse_InvalidVersion_ReturnsFalse(string? text)
    {
        bool parsed = ModSemanticVersion.TryParse(text, out ModSemanticVersion version);

        Assert.False(parsed);
        Assert.Equal(default(ModSemanticVersion), version);
    }

    [Fact]
    public void Parse_InvalidVersion_ReturnsValidationFailed()
    {
        Result<ModSemanticVersion> result = ModSemanticVersion.Parse("1.2");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void CompareTo_HigherPatch_ReturnsPositive()
    {
        ModSemanticVersion older = ModSemanticVersion.Parse("1.2.3").Value;
        ModSemanticVersion newer = ModSemanticVersion.Parse("1.2.4").Value;

        Assert.True(newer.CompareTo(older) > 0);
    }

    [Fact]
    public void CompareTo_PrereleaseAndRelease_PrereleaseIsLower()
    {
        ModSemanticVersion release = ModSemanticVersion.Parse("1.2.3").Value;
        ModSemanticVersion prerelease = ModSemanticVersion.Parse("1.2.3-rc.1").Value;

        Assert.True(prerelease.CompareTo(release) < 0);
        Assert.True(release.CompareTo(prerelease) > 0);
    }

    [Fact]
    public void CompareTo_PrereleaseNumericIdentifiers_ComparesNumerically()
    {
        ModSemanticVersion lower = ModSemanticVersion.Parse("1.0.0-alpha.2").Value;
        ModSemanticVersion higher = ModSemanticVersion.Parse("1.0.0-alpha.10").Value;

        Assert.True(lower.CompareTo(higher) < 0);
    }

    [Fact]
    public void CompareTo_PrereleaseNumericAndAlphanumeric_NumericIsLower()
    {
        ModSemanticVersion numeric = ModSemanticVersion.Parse("1.0.0-1").Value;
        ModSemanticVersion alphanumeric = ModSemanticVersion.Parse("1.0.0-alpha").Value;

        Assert.True(numeric.CompareTo(alphanumeric) < 0);
    }

    [Fact]
    public void CompareTo_BuildMetadataOnlyDifference_ReturnsZero()
    {
        ModSemanticVersion left = ModSemanticVersion.Parse("1.0.0+build.1").Value;
        ModSemanticVersion right = ModSemanticVersion.Parse("1.0.0+build.2").Value;

        Assert.Equal(0, left.CompareTo(right));
    }

    [Fact]
    public void ToString_FullVersion_ReturnsCanonicalText()
    {
        ModSemanticVersion version = ModSemanticVersion.Parse("1.2.3-rc.1+build.7").Value;

        Assert.Equal("1.2.3-rc.1+build.7", version.ToString());
    }
}
