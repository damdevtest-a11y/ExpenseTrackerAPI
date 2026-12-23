using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ExpenseTrackerAPI.Service.Account;

// Erases deleted accounts for good, with everything in them, once they have been kept for a while.
public sealed class AccountEraser(IServiceScopeFactory scopes, ILogger<AccountEraser> logger)
{
    // The app and the "account deleted" email promise this number.
    public const int KeptDays = 30;

    // Safe to call as often as wanted, and from more than one server. Returns how many accounts went.
    public async Task<int> EraseDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var deletedBy = now.UtcDateTime.AddDays(-KeptDays);
        var erased = 0;
        foreach (var (userId, workspaceId) in await DueAsync(deletedBy, cancellationToken))
        {
            try
            {
                if (await EraseAsync(userId, workspaceId, deletedBy, cancellationToken))
                    erased++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Nothing of it is gone, and the next check tries again.
                logger.LogError(ex, "The deleted account of user {UserId} could not be erased.", userId);
            }
        }

        return erased;
    }

    private async Task<List<(Guid UserId, Guid WorkspaceId)>> DueAsync(DateTime deletedBy, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();
        var users = await db.DeletedUsers.Where(u => u.DeletedAt <= deletedBy)
            .Select(u => new { u.Id, u.WorkspaceId }).ToListAsync(cancellationToken);
        return users.Select(u => (u.Id, u.WorkspaceId)).ToList();
    }

    // All or nothing, in a scope of its own that sees this account's workspace only.
    private async Task<bool> EraseAsync(Guid userId, Guid workspaceId, DateTime deletedBy, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<ICurrentTenantService>().BeginWorkspace(workspaceId, userId);
        var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();

        // Never while anyone in it still has, or only just deleted, their account.
        if (await db.WorkspaceUsers.AnyAsync(u => u.DeletedAt == null || u.DeletedAt > deletedBy, cancellationToken))
            return false;

        // What points at something goes before it. A table forgotten here makes the last steps fail
        // on its foreign key, so nothing is ever left behind unnoticed.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Receipts.ExecuteDeleteAsync(cancellationToken);
        await db.Expenses.ExecuteDeleteAsync(cancellationToken);
        await db.Budgets.ExecuteDeleteAsync(cancellationToken);
        await db.Income.ExecuteDeleteAsync(cancellationToken);
        await db.Categories.ExecuteDeleteAsync(cancellationToken);
        await db.EmailCodes.Where(c => db.WorkspaceUsers.Any(u => u.Id == c.UserId)).ExecuteDeleteAsync(cancellationToken);
        await db.UserSessions.Where(s => db.WorkspaceUsers.Any(u => u.Id == s.UserId)).ExecuteDeleteAsync(cancellationToken);
        await db.WorkspaceUsers.ExecuteDeleteAsync(cancellationToken);
        var gone = await db.Workspaces.Where(w => w.Id == db.CurrentWorkspaceId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return gone > 0;
    }
}
