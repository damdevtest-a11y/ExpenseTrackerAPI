using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExpenseTrackerAPI.Api.Controllers;

[Route("api/v1/auth")]
public sealed class AuthController : ApiControllerBase
{
    private readonly IAuthService _auth;

    public AuthController(IAuthService auth)
    {
        _auth = auth;
    }

    /// <summary>Create an account: a new workspace, its owner and the 8 default categories. Emails a 6-digit code: verify-email then signs in.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<bool>>> Register(RegisterRequest request) =>
        Reply(await _auth.RegisterAsync(request), StatusCodes.Status201Created);

    /// <summary>Finish signing up with the emailed code: valid for 15 minutes and 5 tries. Returns tokens.</summary>
    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.EmailCodes)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> VerifyEmail(VerifyEmailRequest request) =>
        Reply(await _auth.VerifyEmailAsync(request));

    /// <summary>Email a new sign-up code, if the email is waiting for one. The reply is the same either way. At most 3 codes an hour.</summary>
    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.EmailCodes)]
    public async Task<ActionResult<ApiResponse<bool>>> ResendVerification(ResendVerificationRequest request) =>
        Reply(await _auth.ResendVerificationAsync(request));

    /// <summary>Log in with email and password. Five wrong passwords lock the account for 15 minutes. A 403 means the email isn't verified yet.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> Login(LoginRequest request) =>
        Reply(await _auth.LoginAsync(request));

    /// <summary>Swap a refresh token for new tokens. The old refresh token stops working.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<AuthResponse>>> Refresh(RefreshRequest request) =>
        Reply(await _auth.RefreshAsync(request.RefreshToken));

    /// <summary>End this session: send the access token, the refresh token, or both.</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<ApiResponse<bool>>> Logout(LogoutRequest? request) =>
        Reply(await _auth.LogoutAsync(SessionId, request?.RefreshToken));

    /// <summary>Change the password. Every session ends, this one included: log in again.</summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<ActionResult<ApiResponse<bool>>> ChangePassword(ChangePasswordRequest request) =>
        Reply(await _auth.ChangePasswordAsync(request));

    /// <summary>Email a 6-digit reset code, if the email is registered. The reply is the same either way. At most 3 codes an hour.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.EmailCodes)]
    public async Task<ActionResult<ApiResponse<bool>>> ForgotPassword(ForgotPasswordRequest request) =>
        Reply(await _auth.ForgotPasswordAsync(request));

    /// <summary>Set a new password with the emailed code: valid for 15 minutes and 5 tries. Every session ends.</summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.EmailCodes)]
    public async Task<ActionResult<ApiResponse<bool>>> ResetPassword(ResetPasswordRequest request) =>
        Reply(await _auth.ResetPasswordAsync(request));
}
