using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Infrastructure.Tenancy;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Email;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ExpenseTrackerAPI.Service.Reminders;

// The evening reminder: an email around 8 pm, in the workspace's own time zone, whether or not
// anything is logged yet: it says how much is. Not sent through EmailQueue, so a code someone is waiting for never queues
// behind everyone's reminders.
public sealed class ReminderService(IServiceScopeFactory scopes, IEmailSender sender, ILogger<ReminderService> logger)
{
    public static readonly TimeOnly Start = new(20, 0);
    // An API that was down at 8 still sends until now. Later than this it would be a nuisance.
    public static readonly TimeOnly End = new(22, 0);
    // Someone who has logged nothing for this long has stopped using the app.
    public const int GivenUpAfterDays = 14;

    // Safe to call as often as wanted, and from more than one server: each user is looked at once
    // an evening. Returns how many emails went out.
    public async Task<int> SendDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var sent = 0;
        foreach (var (userId, workspaceId, today) in await DueAsync(now, cancellationToken))
        {
            try
            {
                if (await RemindAsync(userId, workspaceId, today, cancellationToken))
                    sent++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Not tried again tonight: the mail server may have sent it before it failed.
                logger.LogError(ex, "The evening reminder for user {UserId} could not be sent.", userId);
            }
        }

        return sent;
    }

    private async Task<List<(Guid UserId, Guid WorkspaceId, DateOnly Today)>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();
        var due = new List<(Guid, Guid, DateOnly)>();
        foreach (var timeZone in await db.Workspaces.Select(w => w.TimeZone).Distinct().ToListAsync(cancellationToken))
        {
            var local = TimeZoneInfo.ConvertTime(now, TimeZones.Find(timeZone)).DateTime;
            if (TimeOnly.FromDateTime(local) is var time && (time < Start || time >= End))
                continue;

            var today = DateOnly.FromDateTime(local);
            var users = await db.UsersForSignIn
                .Where(u => u.IsActive && u.EveningReminder && u.EmailVerifiedAt != null && (u.LastReminderOn == null || u.LastReminderOn < today))
                .Where(u => db.Workspaces.Any(w => w.Id == u.WorkspaceId && w.IsActive && w.TimeZone == timeZone))
                .Select(u => new { u.Id, u.WorkspaceId })
                .ToListAsync(cancellationToken);
            due.AddRange(users.Select(u => (u.Id, u.WorkspaceId, today)));
        }

        return due;
    }

    // In a scope of its own, acting for this user's workspace only.
    private async Task<bool> RemindAsync(Guid userId, Guid workspaceId, DateOnly today, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenantService>().BeginWorkspace(workspaceId, userId);
        var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();

        // Marked before sending, so nobody gets two.
        var marked = await db.WorkspaceUsers
            .Where(u => u.Id == userId && u.EveningReminder && (u.LastReminderOn == null || u.LastReminderOn < today))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastReminderOn, today), cancellationToken);
        if (marked == 0)
            return false;

        var user = await db.WorkspaceUsers.AsNoTracking().FirstAsync(u => u.Id == userId, cancellationToken);
        var activeSince = today.AddDays(-GivenUpAfterDays);
        if (DateOnly.FromDateTime(user.CreatedAt) < activeSince && !await db.Expenses.AnyAsync(e => e.Date >= activeSince, cancellationToken))
            return false;

        var logged = await db.Expenses.CountAsync(e => e.Date == today, cancellationToken);
        await sender.SendAsync(EmailTemplates.EveningReminder(user.Email, user.FullName, logged), cancellationToken);
        return true;
    }
}
