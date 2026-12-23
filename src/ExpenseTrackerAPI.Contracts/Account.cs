namespace ExpenseTrackerAPI.Contracts;

public sealed class MeResponse
{
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    // An email around 8 pm every evening.
    public bool EveningReminder { get; set; } = true;
    public WorkspaceResponse Workspace { get; set; } = new();
}

public sealed class WorkspaceResponse
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    // A display label only: changing it does not convert existing amounts.
    public string Currency { get; set; } = string.Empty;
    public string TimeZone { get; set; } = string.Empty;
}

// Every field is optional: null keeps the current value.
public sealed class UpdateMeRequest
{
    public string? FullName { get; set; }
    public string? WorkspaceName { get; set; }
    public string? Currency { get; set; }
    public string? TimeZone { get; set; }
    public bool? EveningReminder { get; set; }
}

// Closes the account and its workspace. The data is kept, but can no longer be reached.
public sealed class DeleteAccountRequest
{
    public string? Password { get; set; }
}
