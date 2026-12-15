using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Xunit;

namespace Gsr.Mods.UnitTests.Manifest;

public sealed class ModVersionRangeTests
{
    [Fact]
    public void Parse_ExactVersion_MatchesOnlyExactVersion()
    {
        ModVersionRange range = ModVersionRange.Parse("1.2.3").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.2.3")));
        Assert.False(range.IsSatisfiedBy(Version("1.2.4")));
        Assert.False(range.IsSatisfiedBy(Version("1.2.3-alpha")));
    }

    [Fact]
    public void Parse_HalfOpenBracketRange_EnforcesInclusiveLowerExclusiveUpper()
    {
        ModVersionRange range = ModVersionRange.Parse("[1.2.0,2.0.0)").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.2.0")));
        Assert.True(range.IsSatisfiedBy(Version("1.9.9")));
        Assert.False(range.IsSatisfiedBy(Version("1.1.9")));
        Assert.False(range.IsSatisfiedBy(Version("2.0.0")));
    }

    [Fact]
    public void Parse_HalfOpenBracketRange_EnforcesExclusiveLowerInclusiveUpper()
    {
        ModVersionRange range = ModVersionRange.Parse("(1.2.0,2.0.0]").Value;

        Assert.False(range.IsSatisfiedBy(Version("1.2.0")));
        Assert.True(range.IsSatisfiedBy(Version("2.0.0")));
    }

    [Fact]
    public void Parse_ClosedBracketRange_IncludesBothBounds()
    {
        ModVersionRange range = ModVersionRange.Parse("[1.0.0,2.0.0]").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.0.0")));
        Assert.True(range.IsSatisfiedBy(Version("2.0.0")));
        Assert.False(range.IsSatisfiedBy(Version("2.0.1")));
    }

    [Fact]
    public void Parse_ComparatorSet_EnforcesLowerAndUpperComparators()
    {
        ModVersionRange range = ModVersionRange.Parse(">1.0.0 <=2.0.0").Value;

        Assert.False(range.IsSatisfiedBy(Version("1.0.0")));
        Assert.True(range.IsSatisfiedBy(Version("1.0.1")));
        Assert.True(range.IsSatisfiedBy(Version("2.0.0")));
        Assert.False(range.IsSatisfiedBy(Version("2.0.1")));
    }

    [Fact]
    public void Parse_ComparatorSetWithSpacedOperators_MatchesRange()
    {
        ModVersionRange range = ModVersionRange.Parse(">= 1.0.0 < 2.0.0").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.5.0")));
    }

    [Fact]
    public void Parse_CaretRange_MatchesCompatibleMajorRange()
    {
        ModVersionRange range = ModVersionRange.Parse("^1.2.3").Value;

        Assert.False(range.IsSatisfiedBy(Version("1.2.2")));
        Assert.True(range.IsSatisfiedBy(Version("1.2.3")));
        Assert.True(range.IsSatisfiedBy(Version("1.9.9")));
        Assert.False(range.IsSatisfiedBy(Version("2.0.0")));
    }

    [Theory]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    [InlineData("^0.0.3", "0.0.3", true)]
    [InlineData("^0.0.3", "0.0.4", false)]
    public void Parse_CaretRangeWithZeroMajor_MatchesCompatibleRange(
        string rangeText,
        string versionText,
        bool expected)
    {
        ModVersionRange range = ModVersionRange.Parse(rangeText).Value;

        Assert.Equal(expected, range.IsSatisfiedBy(Version(versionText)));
    }

    [Fact]
    public void Parse_TildeRange_MatchesCompatibleMinorRange()
    {
        ModVersionRange range = ModVersionRange.Parse("~1.2.3").Value;

        Assert.False(range.IsSatisfiedBy(Version("1.2.2")));
        Assert.True(range.IsSatisfiedBy(Version("1.2.3")));
        Assert.True(range.IsSatisfiedBy(Version("1.2.9")));
        Assert.False(range.IsSatisfiedBy(Version("1.3.0")));
    }

    [Fact]
    public void Parse_MinorWildcardRange_MatchesCompatibleMinorRange()
    {
        ModVersionRange range = ModVersionRange.Parse("1.2.x").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.2.0")));
        Assert.True(range.IsSatisfiedBy(Version("1.2.9")));
        Assert.False(range.IsSatisfiedBy(Version("1.3.0")));
        Assert.False(range.IsSatisfiedBy(Version("1.1.9")));
    }

    [Fact]
    public void Parse_MajorWildcardRange_MatchesCompatibleMajorRange()
    {
        ModVersionRange range = ModVersionRange.Parse("1.x").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.9.0")));
        Assert.False(range.IsSatisfiedBy(Version("2.0.0")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*")]
    [InlineData("x")]
    [InlineData(">=1.0.0")]
    [InlineData("<2.0.0")]
    [InlineData(">1.0.0")]
    [InlineData("[1.0.0,)")]
    [InlineData("(,2.0.0)")]
    [InlineData("[2.0.0,1.0.0)")]
    [InlineData("[1.0.0,1.0.0)")]
    [InlineData("[1.0.0)")]
    [InlineData("[1.0.0,2.0.0,3.0.0)")]
    [InlineData(">=1.0.0 || <2.0.0")]
    [InlineData("^")]
    [InlineData("~")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("1.x.3")]
    [InlineData(">=abc <2.0.0")]
    [InlineData(">=1.0.0 <2.0.0-alpha..1")]
    public void Parse_UnboundedOrMalformedRange_ReturnsFailure(string? text)
    {
        Result<ModVersionRange> result = ModVersionRange.Parse(text);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Parse_SingleVersionClosedRange_MatchesOnlyThatVersion()
    {
        ModVersionRange range = ModVersionRange.Parse("[1.0.0,1.0.0]").Value;

        Assert.True(range.IsSatisfiedBy(Version("1.0.0")));
        Assert.False(range.IsSatisfiedBy(Version("1.0.1")));
    }

    [Fact]
    public void ToString_BoundedRange_ReturnsCanonicalText()
    {
        ModVersionRange range = ModVersionRange.Parse(">=1.0.0 <2.0.0").Value;

        Assert.Equal("[1.0.0,2.0.0)", range.ToString());
    }

    [Fact]
    public void Matches_InvalidVersionText_ReturnsFailure()
    {
        ModVersionRange range = ModVersionRange.Parse("[1.0.0,2.0.0)").Value;

        Result<bool> result = range.Matches("1.2");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateApiCompatibility_HostInsideRange_ReturnsSuccess()
    {
        Result<Unit> result = ModVersionCompatibility.ValidateApiCompatibility(
            ">=1.0.0 <2.0.0",
            Version("1.2.0"));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateApiCompatibility_HostAtExcludedBoundary_ReturnsValidationFailed()
    {
        Result<Unit> result = ModVersionCompatibility.ValidateApiCompatibility(
            ">=1.0.0 <2.0.0",
            Version("2.0.0"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateApiCompatibility_InvalidApiRange_ReturnsValidationFailed()
    {
        Result<Unit> result = ModVersionCompatibility.ValidateApiCompatibility(
            ">=1.0.0",
            Version("1.2.0"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateApiCompatibility_InvalidHostVersion_ReturnsInvalidArgument()
    {
        Result<Unit> result = ModVersionCompatibility.ValidateApiCompatibility(
            ">=1.0.0 <2.0.0",
            new ModSemanticVersion(-1, 0, 0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    private static ModSemanticVersion Version(string text)
    {
        Result<ModSemanticVersion> parsed = ModSemanticVersion.Parse(text);
        Assert.True(parsed.IsSuccess, parsed.Error.Message);
        return parsed.Value;
    }
}
