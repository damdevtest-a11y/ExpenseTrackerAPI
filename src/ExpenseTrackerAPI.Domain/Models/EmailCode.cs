namespace ExpenseTrackerAPI.Domain.Models;

public enum EmailCodePurpose
{
    ResetPassword,
    VerifyEmail
}

// A 6-digit code sent by email. Only a user's newest code for each purpose can work. Not
// workspace-filtered: it is used while signed out.
public class EmailCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public EmailCodePurpose Purpose { get; set; }
    // Keyed with the JWT secret, so the database alone can't reveal the code.
    public string CodeHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    // Tries so far, counted before each code is checked.
    public int FailedAttempts { get; set; }
}
