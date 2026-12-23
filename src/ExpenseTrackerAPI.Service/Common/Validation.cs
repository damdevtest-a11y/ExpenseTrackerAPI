using System.Net.Mail;

namespace ExpenseTrackerAPI.Service.Common;

public static class Validation
{
    public const int MaxEmailLength = 254;

    // Trimmed text, or null when empty or whitespace only.
    public static string? Clean(string? value)
    {
        if (value == null)
            return null;

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    // Trimmed and lowercased, or null when it isn't a plausible email address.
    public static string? NormalizeEmail(string? value)
    {
        var email = Clean(value)?.ToLowerInvariant();
        if (email == null || email.Length > MaxEmailLength)
            return null;

        if (!MailAddress.TryCreate(email, out var address) || address.Address != email)
            return null;

        var at = email.LastIndexOf('@');
        return at > 0 && email[(at + 1)..].Contains('.') ? email : null;
    }
}

public static class TimeZones
{
    public const string InvalidMessage = "Time zone must be an IANA time zone ID such as Africa/Lagos or Europe/London.";

    // IANA IDs only ("Africa/Lagos"), so a stored value means the same thing on any server;
    // Windows-style IDs ("W. Central Africa Standard Time") are refused.
    public static bool IsValid(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out _)
        && (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out _) || id is "UTC" or "Etc/UTC");

    public static TimeZoneInfo Find(string id) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;

    // The date it is now in that time zone.
    public static DateOnly Today(string id, DateTimeOffset utcNow) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, Find(id)).DateTime);
}
