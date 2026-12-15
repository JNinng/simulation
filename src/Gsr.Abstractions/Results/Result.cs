namespace Gsr.Abstractions.Results;

/// <summary>
/// Error classification contract. Values are persisted in diagnostics and must not be renumbered.
/// </summary>
public enum ErrorCode : ushort
{
    None = 0,
    InvalidArgument = 1,
    NotFound = 2,
    DuplicateIdentity = 3,
    OwnershipConflict = 4,
    StaleHandle = 5,
    WrongWorld = 6,
    ObjectRetiring = 7,
    InvalidState = 8,
    ValidationFailed = 9,
    ConcurrencyConflict = 10,
    DomainRejected = 11,
    BudgetExceeded = 12,
    QueueCapacityExceeded = 13,
    PermissionDenied = 14,
    SchemaMismatch = 15,
    MigrationMissing = 16,
    CorruptData = 17,
    IoFailure = 18,
    CoreInvariantViolation = 19,
    InternalError = 20,
}

/// <summary>Diagnostic error value carried by failed results.</summary>
public readonly record struct GsrError(ErrorCode Code, string Message, string? Detail = null);

/// <summary>Unit value used by results without a payload.</summary>
public readonly record struct Unit
{
    public static Unit Value => default;
}

/// <summary>
/// Explicit outcome value. Expected business rejections use <see cref="Failure"/> rather than exceptions.
/// </summary>
public readonly struct Result<T>
{
    private readonly T? _value;

    public bool IsSuccess { get; }
    public GsrError Error { get; }

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("Result has no value.");

    private Result(bool success, T? value, GsrError error)
    {
        IsSuccess = success;
        _value = value;
        Error = error;
    }

    public static Result<T> Success(T value) => new(true, value, default);

    public static Result<T> Failure(GsrError error) => new(false, default, error);
}
