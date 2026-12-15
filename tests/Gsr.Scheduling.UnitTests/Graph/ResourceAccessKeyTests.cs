using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Scheduling.UnitTests.Graph;

public sealed class ResourceAccessKeyTests
{
    [Fact]
    public void ResourceAccessKey_Construction_TrimsAllComponents()
    {
        ResourceAccessKey key = new(" component ", " world ", " position ");

        Assert.Equal("component", key.ResourceKindId);
        Assert.Equal("world", key.ScopeKey);
        Assert.Equal("position", key.ResourceKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResourceAccessKey_Construction_BlankResourceKindId_ThrowsArgumentException(string? value)
    {
        Assert.Throws<ArgumentException>(() => new ResourceAccessKey(value!, "world", "position"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResourceAccessKey_Construction_BlankScopeKey_ThrowsArgumentException(string? value)
    {
        Assert.Throws<ArgumentException>(() => new ResourceAccessKey("component", value!, "position"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResourceAccessKey_Construction_BlankResourceKey_ThrowsArgumentException(string? value)
    {
        Assert.Throws<ArgumentException>(() => new ResourceAccessKey("component", "world", value!));
    }

    [Fact]
    public void ResourceAccessKey_Equality_EqualComponents_AreEqualWithSameHash()
    {
        ResourceAccessKey first = new("component", "world", "position");
        ResourceAccessKey second = new(" component ", "world ", "position");

        Assert.True(first == second);
        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void ResourceAccessKey_Equality_DifferentComponents_AreNotEqual()
    {
        ResourceAccessKey first = new("component", "world", "position");
        ResourceAccessKey second = new("component", "world", "velocity");

        Assert.True(first != second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ResourceAccessKey_CompareTo_DifferentKinds_UsesOrdinalKindOrder()
    {
        ResourceAccessKey field = new("field", "world", "position");
        ResourceAccessKey component = new("component", "world", "position");

        Assert.True(component.CompareTo(field) < 0);
        Assert.True(field.CompareTo(component) > 0);
    }

    [Fact]
    public void ResourceAccessKey_CompareTo_DifferentScopes_UsesOrdinalScopeOrder()
    {
        ResourceAccessKey worldScope = new("component", "world", "position");
        ResourceAccessKey objectScope = new("component", "object:7", "position");

        Assert.True(objectScope.CompareTo(worldScope) < 0);
        Assert.True(worldScope.CompareTo(objectScope) > 0);
    }

    [Fact]
    public void ResourceAccessKey_CompareTo_DifferentKeys_UsesOrdinalKeyOrder()
    {
        ResourceAccessKey position = new("component", "world", "position");
        ResourceAccessKey velocity = new("component", "world", "velocity");

        Assert.True(position.CompareTo(velocity) < 0);
        Assert.True(velocity.CompareTo(position) > 0);
    }

    [Theory]
    [InlineData("I", "i")]
    [InlineData("a-b", "ab")]
    [InlineData("A", "a")]
    public void ResourceAccessKey_CompareTo_CaseDiffers_UsesOrdinalComparison(string lowerKey, string higherKey)
    {
        ResourceAccessKey lower = new("component", "world", lowerKey);
        ResourceAccessKey higher = new("component", "world", higherKey);

        Assert.Equal(
            Math.Sign(string.CompareOrdinal(lowerKey, higherKey)),
            Math.Sign(lower.CompareTo(higher)));
    }

    [Fact]
    public void ResourceAccessKey_CompareTo_EqualComponents_ReturnsZero()
    {
        ResourceAccessKey first = new("component", "world", "position");
        ResourceAccessKey second = new("component", "world", "position");

        Assert.Equal(0, first.CompareTo(second));
    }

    [Fact]
    public void ResourceAccessKey_DefaultStruct_ExposesEmptyComponents()
    {
        ResourceAccessKey key = default;

        Assert.Equal(string.Empty, key.ResourceKindId);
        Assert.Equal(string.Empty, key.ScopeKey);
        Assert.Equal(string.Empty, key.ResourceKey);
    }

    [Fact]
    public void ResourceAccessKey_ToString_FormatsAllComponents()
    {
        ResourceAccessKey key = new("component", "world", "position");

        Assert.Equal("component/world/position", key.ToString());
    }

    [Fact]
    public void ResourceAccessKey_Deconstruct_ProducesCanonicalComponents()
    {
        ResourceAccessKey key = new(" component ", " world ", " position ");

        var (resourceKindId, scopeKey, resourceKey) = key;

        Assert.Equal("component", resourceKindId);
        Assert.Equal("world", scopeKey);
        Assert.Equal("position", resourceKey);
    }

    [Fact]
    public void ResourceAccessKey_WithExpression_NormalizesReplacementComponent()
    {
        ResourceAccessKey key = new("component", "world", "position");

        ResourceAccessKey replaced = key with { ResourceKey = " velocity " };

        Assert.Equal("component", replaced.ResourceKindId);
        Assert.Equal("world", replaced.ScopeKey);
        Assert.Equal("velocity", replaced.ResourceKey);
    }

    [Fact]
    public void ResourceAccess_Construction_PreservesKeyAndMode()
    {
        ResourceAccessKey key = new("component", "world", "position");

        ResourceAccess access = new(key, AccessMode.Write);

        Assert.Equal(key, access.Key);
        Assert.Equal(AccessMode.Write, access.Mode);
    }
}
