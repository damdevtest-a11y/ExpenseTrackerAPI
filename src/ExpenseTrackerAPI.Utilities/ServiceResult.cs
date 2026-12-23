namespace ExpenseTrackerAPI.Utilities;

public enum ServiceErrorType
{
    None,
    NotFound,
    Validation,
    Unauthorized,
    Conflict,
    Forbidden,
    PayloadTooLarge,
    UnsupportedMediaType,
    Failure
}

// What a service returns: data on success, or an error type plus a plain message the API can
// show as-is. Never carries exception text.
public sealed class ServiceResult<T>
{
    public bool Success { get; private init; }
    public T? Data { get; private init; }
    public string Message { get; private init; } = string.Empty;
    public ServiceErrorType ErrorType { get; private init; }

    public static ServiceResult<T> Ok(T data, string message = "") =>
        new() { Success = true, Data = data, Message = message };

    public static ServiceResult<T> NotFound(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.NotFound };

    public static ServiceResult<T> Invalid(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.Validation };

    // Wrong or expired credentials (password, refresh token).
    public static ServiceResult<T> Unauthorized(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.Unauthorized };

    public static ServiceResult<T> Conflict(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.Conflict };

    public static ServiceResult<T> Forbidden(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.Forbidden };

    public static ServiceResult<T> TooLarge(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.PayloadTooLarge };

    public static ServiceResult<T> Unsupported(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.UnsupportedMediaType };

    public static ServiceResult<T> Fail(string message) =>
        new() { Message = message, ErrorType = ServiceErrorType.Failure };

    // Carries another result's error over to this result type.
    public static ServiceResult<T> From<TOther>(ServiceResult<TOther> other) =>
        new() { Message = other.Message, ErrorType = other.ErrorType };
}
