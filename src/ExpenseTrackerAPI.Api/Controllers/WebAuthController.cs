using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;

namespace ExpenseTrackerAPI.Api.Controllers;

// Signing in from a browser. The refresh token travels only in a cookie that page scripts can't
// read, and RefreshToken in the reply is empty. The other auth calls return no tokens, so browsers
// use the ones in AuthController.
[Route(Path)]
[AllowAnonymous]
[RequireWebClientHeader]
public sealed class WebAuthController : ApiControllerBase
{
    public const string Path = "api/v1/auth/web";
    public const string CookieName = "__Secure-ExpenseTracker-Session";

    private readonly IAuthService _auth;

    public WebAuthController(IAuthService auth)
    {
        _auth = auth;
    }

    /// <summary>Log in from a browser: like auth/login, with the refresh token in a cookie. Needs the header X-Web-Client.</summary>
    [HttpPost("login")]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> Login(LoginRequest request) =>
        ReplyWithCookie(await _auth.LoginAsync(request));

    /// <summary>Finish signing up from a browser: like auth/verify-email, with the refresh token in a cookie. Needs the header X-Web-Client.</summary>
    [HttpPost("verify-email")]
    [EnableRateLimiting(RateLimitPolicies.EmailCodes)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> VerifyEmail(VerifyEmailRequest request) =>
        ReplyWithCookie(await _auth.VerifyEmailAsync(request));

    /// <summary>Swap the cookie's refresh token for new tokens. Takes no body. Needs the header X-Web-Client.</summary>
    [HttpPost("refresh")]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> Refresh() =>
        // A refusal leaves the cookie alone: a newer login may have replaced it meanwhile.
        ReplyWithCookie(await _auth.RefreshAsync(Request.Cookies[CookieName]));

    /// <summary>End the cookie's session and remove the cookie. Takes no body. Needs the header X-Web-Client.</summary>
    [HttpPost("logout")]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<bool>>> Logout()
    {
        var refreshToken = Request.Cookies[CookieName];
        // The browser drops an expired cookie by itself, so having none means already logged out.
        var result = SessionId == null && string.IsNullOrWhiteSpace(refreshToken)
            ? ServiceResult<bool>.Ok(true, "Logged out.")
            : await _auth.LogoutAsync(SessionId, refreshToken);

        Response.Cookies.Delete(CookieName, CookieFor(null));
        return Reply(result);
    }

    private ActionResult<ApiResponse<AuthResponse>> ReplyWithCookie(ServiceResult<AuthResponse> result)
    {
        if (result is { Success: true, Data: { } auth })
        {
            Response.Cookies.Append(CookieName, auth.RefreshToken, CookieFor(auth.RefreshTokenExpiresAt));
            auth.RefreshToken = string.Empty;
        }

        return Reply(result);
    }

    private static CookieOptions CookieFor(DateTime? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/" + Path,
        Expires = expires
    };
}

// The browser sends the cookie by itself, so another website could trigger these calls. It can't add
// a header of its own without the API's permission, which the API never gives (it has no CORS).
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequireWebClientHeaderAttribute : Attribute, IResourceFilter
{
    public const string HeaderName = "X-Web-Client";

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (string.IsNullOrWhiteSpace(context.HttpContext.Request.Headers[HeaderName]))
            context.Result = new BadRequestObjectResult(new ApiResponse<object> { Success = false, Message = $"Add the header '{HeaderName}: 1'." });
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
