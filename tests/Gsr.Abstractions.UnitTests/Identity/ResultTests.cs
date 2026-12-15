using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class ResultTests
{
    [Fact]
    public void Success_WithValue_ReturnsSuccessAndValue()
    {
        Result<int> result = Result<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void Success_ErrorCode_IsNone()
    {
        Result<int> result = Result<int>.Success(42);

        Assert.Equal(ErrorCode.None, result.Error.Code);
    }

    [Fact]
    public void Failure_WithError_ReturnsFailureAndError()
    {
        GsrError error = new(ErrorCode.ValidationFailed, "Invalid payload.", "field=amount");

        Result<int> result = Result<int>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.Equal(error, result.Error);
    }

    [Fact]
    public void Value_OnFailure_ThrowsInvalidOperationException()
    {
        Result<int> result = Result<int>.Failure(new GsrError(ErrorCode.DomainRejected, "Rejected."));

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => _ = result.Value);

        Assert.Equal("Result has no value.", exception.Message);
    }

    [Fact]
    public void Value_OnDefaultResult_ThrowsInvalidOperationException()
    {
        Result<int> result = default;

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => _ = result.Value);

        Assert.Equal("Result has no value.", exception.Message);
    }

    [Fact]
    public void GsrError_Equality_SameValues_AreEqual()
    {
        GsrError first = new(ErrorCode.InvalidArgument, "Message", "Detail");
        GsrError second = new(ErrorCode.InvalidArgument, "Message", "Detail");

        Assert.Equal(first, second);
    }

    [Fact]
    public void GsrError_Equality_DifferentDetail_IsNotEqual()
    {
        GsrError first = new(ErrorCode.InvalidArgument, "Message", "Detail A");
        GsrError second = new(ErrorCode.InvalidArgument, "Message", "Detail B");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Unit_Value_ReturnsDefault()
    {
        Assert.Equal(default, Unit.Value);
    }

    [Fact]
    public void Failure_WithWrongWorldError_RetainsCodeAndDiagnostics()
    {
        GsrError error = new(ErrorCode.WrongWorld, "Reference belongs to another world.", "world=2");

        Result<ObjectRef> result = Result<ObjectRef>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
        Assert.Equal("world=2", result.Error.Detail);
    }

    [Fact]
    public void Failure_WithStaleHandleError_RetainsCodeAndDiagnostics()
    {
        GsrError error = new(ErrorCode.StaleHandle, "Handle generation expired.", "generation=2");

        Result<RuntimeHandle> result = Result<RuntimeHandle>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.StaleHandle, result.Error.Code);
        Assert.Equal("generation=2", result.Error.Detail);
    }

    [Theory]
    [InlineData(ErrorCode.None, 0)]
    [InlineData(ErrorCode.InvalidArgument, 1)]
    [InlineData(ErrorCode.NotFound, 2)]
    [InlineData(ErrorCode.DuplicateIdentity, 3)]
    [InlineData(ErrorCode.OwnershipConflict, 4)]
    [InlineData(ErrorCode.StaleHandle, 5)]
    [InlineData(ErrorCode.WrongWorld, 6)]
    [InlineData(ErrorCode.ObjectRetiring, 7)]
    [InlineData(ErrorCode.InvalidState, 8)]
    [InlineData(ErrorCode.ValidationFailed, 9)]
    [InlineData(ErrorCode.ConcurrencyConflict, 10)]
    [InlineData(ErrorCode.DomainRejected, 11)]
    [InlineData(ErrorCode.BudgetExceeded, 12)]
    [InlineData(ErrorCode.QueueCapacityExceeded, 13)]
    [InlineData(ErrorCode.PermissionDenied, 14)]
    [InlineData(ErrorCode.SchemaMismatch, 15)]
    [InlineData(ErrorCode.MigrationMissing, 16)]
    [InlineData(ErrorCode.CorruptData, 17)]
    [InlineData(ErrorCode.IoFailure, 18)]
    [InlineData(ErrorCode.CoreInvariantViolation, 19)]
    [InlineData(ErrorCode.InternalError, 20)]
    public void ErrorCode_DefinedValue_MatchesContract(ErrorCode code, int expectedValue)
    {
        Assert.Equal((ushort)expectedValue, (ushort)code);
    }
}
