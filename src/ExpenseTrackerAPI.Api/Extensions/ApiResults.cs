using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ExpenseTrackerAPI.Api.Extensions;

public static class ApiResults
{
    public static ActionResult ToErrorResponse<T>(this ServiceResult<T> result)
    {
        var body = new ApiResponse<T> { Success = false, Message = result.Message };

        var status = result.ErrorType switch
        {
            ServiceErrorType.NotFound => StatusCodes.Status404NotFound,
            ServiceErrorType.Validation => StatusCodes.Status400BadRequest,
            ServiceErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
            ServiceErrorType.Conflict => StatusCodes.Status409Conflict,
            ServiceErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ServiceErrorType.PayloadTooLarge => StatusCodes.Status413PayloadTooLarge,
            ServiceErrorType.UnsupportedMediaType => StatusCodes.Status415UnsupportedMediaType,
            _ => StatusCodes.Status500InternalServerError
        };

        return new ObjectResult(body) { StatusCode = status };
    }

    // Malformed JSON, a wrong type ("abc" for an amount), an unknown enum value or a bad query
    // value: one plain message naming the field, never the parser's exception text.
    public static ApiResponse<object> DescribeInvalidRequest(ModelStateDictionary modelState)
    {
        var key = modelState.FirstOrDefault(e => e.Value?.Errors.Count > 0).Key ?? string.Empty;
        var field = key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key;

        var message = field.Length == 0 || field is "$" or "request"
            ? "The request body is missing or isn't valid JSON."
            : $"'{field}' has a value of the wrong type or format.";

        return new ApiResponse<object> { Success = false, Message = message };
    }

    // Error statuses the framework sets with no body: an unknown route, a wrong method or a
    // body that isn't JSON.
    public static Task WriteStatusAsync(HttpContext context)
    {
        var message = context.Response.StatusCode switch
        {
            StatusCodes.Status404NotFound => "There is nothing at this address.",
            StatusCodes.Status405MethodNotAllowed => "This address doesn't support that HTTP method.",
            StatusCodes.Status415UnsupportedMediaType => "This content type isn't supported. Send JSON, or multipart/form-data for a receipt photo.",
            _ => "The request couldn't be completed."
        };

        return context.Response.WriteAsJsonAsync(new ApiResponse<object> { Success = false, Message = message });
    }
}
