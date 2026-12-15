using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class DefinitionIdTests
{
    [Theory]
    [InlineData(" GSR ", " Combat.Damage ", "gsr", "combat.damage")]
    [InlineData("mod.ns", "Rule_1-a", "mod.ns", "rule_1-a")]
    public void Create_ValidValues_ReturnsCanonicalDefinitionId(
        string ns, string name, string expectedNamespace, string expectedName)
    {
        Result<DefinitionId> result = DefinitionId.Create(ns, name);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedNamespace, result.Value.Namespace);
        Assert.Equal(expectedName, result.Value.Name);
    }

    [Fact]
    public void Create_MaxLengthSegments_ReturnsSuccess()
    {
        Result<DefinitionId> result = DefinitionId.Create(new string('a', 128), new string('b', 128));

        Assert.True(result.IsSuccess);
        Assert.Equal(128, result.Value.Namespace.Length);
        Assert.Equal(128, result.Value.Name.Length);
    }

    [Theory]
    [InlineData(null, "name")]
    [InlineData("", "name")]
    [InlineData("   ", "name")]
    public void Create_EmptyNamespace_ReturnsInvalidArgumentFailure(string? ns, string name)
    {
        Result<DefinitionId> result = DefinitionId.Create(ns, name);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("Definition namespace/name is empty.", result.Error.Message);
    }

    [Theory]
    [InlineData("ns", null)]
    [InlineData("ns", "")]
    [InlineData("ns", "   ")]
    public void Create_EmptyName_ReturnsInvalidArgumentFailure(string ns, string? name)
    {
        Result<DefinitionId> result = DefinitionId.Create(ns, name);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("Definition namespace/name is empty.", result.Error.Message);
    }

    [Fact]
    public void Create_OverMaxLengthNamespace_ReturnsInvalidArgumentFailure()
    {
        Result<DefinitionId> result = DefinitionId.Create(new string('a', 129), "name");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("DefinitionId has invalid characters.", result.Error.Message);
    }

    [Fact]
    public void Create_OverMaxLengthName_ReturnsInvalidArgumentFailure()
    {
        Result<DefinitionId> result = DefinitionId.Create("ns", new string('a', 129));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("DefinitionId has invalid characters.", result.Error.Message);
    }

    [Theory]
    [InlineData("bad ns", "name")]
    [InlineData("bad/ns", "name")]
    [InlineData("ns", "bad name")]
    [InlineData("ns", "bad@name")]
    public void Create_InvalidCharacters_ReturnsInvalidArgumentFailure(string ns, string name)
    {
        Result<DefinitionId> result = DefinitionId.Create(ns, name);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("DefinitionId has invalid characters.", result.Error.Message);
    }

    [Fact]
    public void CompareTo_DifferentNamespace_OrdersByOrdinalNamespace()
    {
        DefinitionId left = DefinitionId.Create("a", "z").Value;
        DefinitionId right = DefinitionId.Create("b", "a").Value;

        Assert.True(left.CompareTo(right) < 0);
    }

    [Fact]
    public void CompareTo_SameNamespace_OrdersByOrdinalName()
    {
        DefinitionId left = DefinitionId.Create("ns", "a-b").Value;
        DefinitionId right = DefinitionId.Create("ns", "ab").Value;

        Assert.Equal(-1, Math.Sign(left.CompareTo(right)));
    }

    [Fact]
    public void Default_NamespaceAndName_AreEmptyStrings()
    {
        DefinitionId id = default;

        Assert.Equal(string.Empty, id.Namespace);
        Assert.Equal(string.Empty, id.Name);
    }
}
