namespace ExpenseTrackerAPI.Api;

public static class RateLimitPolicies
{
    // Login, register, refresh, logout: per IP, loose, because many phones share one carrier IP.
    public const string Auth = "auth";
    // Verifying an email and resetting a password: per IP. The real limits are per account (3 codes an hour, 5 tries a code).
    public const string EmailCodes = "email-codes";
}

public sealed class RateLimitSettings
{
    public const string SectionName = "RateLimits";

    public int AuthPerMinute { get; set; } = 60;
    public int EmailCodesPer15Minutes { get; set; } = 20;
}
