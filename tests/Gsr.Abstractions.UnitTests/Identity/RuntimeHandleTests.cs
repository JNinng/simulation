using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class RuntimeHandleTests
{
    [Fact]
    public void Create_ValidValues_ReturnsHandleWithParts()
    {
        Result<RuntimeHandle> result = RuntimeHandle.Create(3, 4, 5);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value.Index);
        Assert.Equal(4u, result.Value.Generation);
        Assert.Equal(5ul, result.Value.WorldEpoch);
    }

    [Fact]
    public void Create_MaxValues_ReturnsSuccess()
    {
        Result<RuntimeHandle> result = RuntimeHandle.Create(int.MaxValue, uint.MaxValue, ulong.MaxValue);

        Assert.True(result.IsSuccess);
        Assert.Equal(int.MaxValue, result.Value.Index);
        Assert.Equal(uint.MaxValue, result.Value.Generation);
        Assert.Equal(ulong.MaxValue, result.Value.WorldEpoch);
    }

    [Fact]
    public void Create_NegativeIndex_ReturnsInvalidArgumentFailure()
    {
        Result<RuntimeHandle> result = RuntimeHandle.Create(-1, 1, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("RuntimeHandle is invalid.", result.Error.Message);
    }

    [Fact]
    public void Create_ZeroGeneration_ReturnsInvalidArgumentFailure()
    {
        Result<RuntimeHandle> result = RuntimeHandle.Create(0, 0, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("RuntimeHandle is invalid.", result.Error.Message);
    }

    [Fact]
    public void Create_ZeroWorldEpoch_ReturnsInvalidArgumentFailure()
    {
        Result<RuntimeHandle> result = RuntimeHandle.Create(0, 1, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("RuntimeHandle is invalid.", result.Error.Message);
    }

    [Fact]
    public void Equality_SameValues_AreEqual()
    {
        RuntimeHandle first = RuntimeHandle.Create(1, 2, 3).Value;
        RuntimeHandle second = RuntimeHandle.Create(1, 2, 3).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void Equality_DifferentGeneration_IsNotEqual()
    {
        RuntimeHandle oldGeneration = RuntimeHandle.Create(1, 2, 3).Value;
        RuntimeHandle newGeneration = RuntimeHandle.Create(1, 3, 3).Value;

        Assert.NotEqual(oldGeneration, newGeneration);
    }

    [Fact]
    public void Equality_DifferentWorldEpoch_IsNotEqual()
    {
        RuntimeHandle oldEpoch = RuntimeHandle.Create(1, 2, 3).Value;
        RuntimeHandle newEpoch = RuntimeHandle.Create(1, 2, 4).Value;

        Assert.NotEqual(oldEpoch, newEpoch);
    }

    [Fact]
    public void PublicProperties_ContainOnlyIndexGenerationAndWorldEpoch()
    {
        string[] names = typeof(RuntimeHandle)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["Generation", "Index", "WorldEpoch"], names);
    }

    [Fact]
    public void PublicSurface_HasNoConversionOperators()
    {
        MethodInfo[] conversions = typeof(RuntimeHandle)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name is "op_Implicit" or "op_Explicit")
            .ToArray();

        Assert.Empty(conversions);
    }
}
