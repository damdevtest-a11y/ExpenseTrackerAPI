using ExpenseTrackerAPI.Contracts;
using Microsoft.AspNetCore.Http.Metadata;

namespace ExpenseTrackerAPI.Api.Middleware;

public static class RequestLimits
{
    // JSON bodies. Receipt uploads raise it with [RequestSizeLimit] on their action.
    public const long DefaultBodyBytes = 1 * 1024 * 1024;
}

// Refuses a body whose declared length is over the endpoint's limit with a 413 in the usual
// shape, before anything reads it. Kestrel's own limit still covers bodies with no length.
public sealed class RequestSizeGuard
{
    private readonly RequestDelegate _next;

    public RequestSizeGuard(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var limit = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize
                    ?? RequestLimits.DefaultBodyBytes;

        if (context.Request.ContentLength > limit)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(new ApiResponse<object> { Success = false, Message = "The request is too large." });
            return;
        }

        await _next(context);
    }
}
