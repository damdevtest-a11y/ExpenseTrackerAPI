namespace ExpenseTrackerAPI.Domain.Models;

// Not query-filtered (login has no workspace yet), but reached only through
// ExpenseDbContext.WorkspaceUsers (scoped) or UsersForSignIn (login and refresh),
// or DeletedUsers (erasing them).
public class User : IWorkspaceOwned
{
    public const string OwnerRole = "Owner";

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    // Trimmed and lowercased; unique across all workspaces, deleted accounts aside.
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string Role { get; set; } = OwnerRole;
    // Changes on password change or reset, which ends every session and access token.
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString();
    public bool IsActive { get; set; } = true;
    // Null until the code emailed at sign-up has been typed in. No session starts before that.
    public DateTime? EmailVerifiedAt { get; set; }
    // An email around 8 pm every evening.
    public bool EveningReminder { get; set; } = true;
    // The last day, in the workspace's time zone, that the reminder was looked at.
    public DateOnly? LastReminderOn { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    // Set when the user deleted the account. Nobody can sign in to it, and AccountEraser removes its rows 30 days later.
    public DateTime? DeletedAt { get; set; }
}
