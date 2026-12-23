namespace ExpenseTrackerAPI.Contracts;

public sealed class RegisterRequest
{
    public string? Email { get; set; }
    public string? Password { get; set; }
    public string? FullName { get; set; }
    // Optional; defaults to "My Expenses".
    public string? WorkspaceName { get; set; }
    // Optional IANA time zone ID such as "Africa/Lagos" or "Europe/London"; defaults to Africa/Lagos.
    public string? TimeZone { get; set; }
}

public sealed class VerifyEmailRequest
{
    public string? Email { get; set; }
    // The 6 digits from the email.
    public string? Code { get; set; }
}

public sealed class ResendVerificationRequest
{
    public string? Email { get; set; }
}

public sealed class LoginRequest
{
    public string? Email { get; set; }
    public string? Password { get; set; }
}

public sealed class RefreshRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class LogoutRequest
{
    // Optional when a valid access token is sent.
    public string? RefreshToken { get; set; }
}

public sealed class ChangePasswordRequest
{
    public string? CurrentPassword { get; set; }
    public string? NewPassword { get; set; }
}

public sealed class AuthResponse
{
    public string AccessToken { get; set; } = string.Empty;
    public DateTime AccessTokenExpiresAt { get; set; }
    public string RefreshToken { get; set; } = string.Empty;
    public DateTime RefreshTokenExpiresAt { get; set; }
    public MeResponse User { get; set; } = new();
}

public sealed class ForgotPasswordRequest
{
    public string? Email { get; set; }
}

public sealed class ResetPasswordRequest
{
    public string? Email { get; set; }
    // The 6 digits from the email.
    public string? Code { get; set; }
    public string? NewPassword { get; set; }
}
