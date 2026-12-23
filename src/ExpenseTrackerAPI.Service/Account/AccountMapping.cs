using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;

namespace ExpenseTrackerAPI.Service.Account;

public static class AccountMapping
{
    public static MeResponse ToMe(User user, Workspace workspace) => new()
    {
        UserId = user.Id,
        Email = user.Email,
        FullName = user.FullName,
        Role = user.Role,
        EveningReminder = user.EveningReminder,
        Workspace = new WorkspaceResponse
        {
            Id = workspace.Id,
            Name = workspace.Name,
            Currency = workspace.Currency,
            TimeZone = workspace.TimeZone
        }
    };
}
