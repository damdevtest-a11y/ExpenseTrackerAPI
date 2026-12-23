using ExpenseTrackerAPI.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Api.Middleware;

// Any exception becomes a plain response in the usual shape. The exception is logged, and its
// text is never sent to the client.
public sealed class ErrorHandlingMiddleware
{
    public const string UnexpectedError = "An unexpected error occurred.";

    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _logger;

    public ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away; there is no one to answer.
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            int status;
            string message;

            if (ex is BadHttpRequestException badRequest)
            {
                status = badRequest.StatusCode;
                message = status == StatusCodes.Status413PayloadTooLarge
                    ? "The request is too large."
                    : "The request couldn't be read.";
                _logger.LogInformation("Bad request: {Status}", status);
            }
            else if (ex is DbUpdateConcurrencyException)
            {
                // Another request deleted or changed the same row between our read and our save.
                status = StatusCodes.Status409Conflict;
                message = "This was changed or deleted by another request. Reload and try again.";
                _logger.LogInformation("Conflicting change for {Method} {Path}", context.Request.Method, context.Request.Path);
            }
            else
            {
                status = StatusCodes.Status500InternalServerError;
                message = UnexpectedError;
                _logger.LogError(ex, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
            }

            context.Response.Clear();
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new ApiResponse<object> { Success = false, Message = message });
        }
    }
}
