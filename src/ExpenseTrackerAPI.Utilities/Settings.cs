namespace ExpenseTrackerAPI.Utilities;

public sealed class JwtSettings
{
    public const string SectionName = "Jwt";
    public const int MinimumSecretLength = 32;

    public string Issuer { get; set; } = "ExpenseTrackerAPI";
    public string Audience { get; set; } = "ExpenseTrackerClients";
    // Set in user-secrets or the environment (Jwt__SecretKey); startup refuses a missing or short one outside Development.
    public string SecretKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 60;
}

public sealed class AccountSettings
{
    public const string SectionName = "Account";

    public int RefreshTokenDays { get; set; } = 14;
}

// Names of the custom claims in access tokens.
public static class TokenClaims
{
    public const string Subject = "sub";
    public const string WorkspaceId = "workspace_id";
    public const string SessionId = "sid";
    public const string SecurityStamp = "stamp";
    public const string Email = "email";
    public const string Name = "name";
}

public sealed class EmailSettings
{
    public const string SectionName = "Email";
    public const string NotificationHub = "NotificationHub";
    public const string Smtp = "Smtp";

    // NotificationHub (the HTTP relay SchoolManagementAPI also uses) or Smtp.
    public string Provider { get; set; } = NotificationHub;
    public string FromEmail { get; set; } = string.Empty;
    public string FromName { get; set; } = "Expense Tracker";

    // NotificationHub only: the relay's send-multiple address, and the provider it sends through.
    public string HubUrl { get; set; } = string.Empty;
    public string HubProvider { get; set; } = "SendGrid";

    // Smtp only.
    public string Host { get; set; } = string.Empty;
    // 587 (STARTTLS) or 465 (TLS from the start).
    public int Port { get; set; } = 587;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}
