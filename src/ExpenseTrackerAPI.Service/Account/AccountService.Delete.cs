using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Account;

public partial class AccountService
{
    // A soft delete: the account closes for good as far as its user can tell, and every token stops
    // at once. AccountEraser removes the rows 30 days later. The email address is free for a new account,
    // which starts empty.
    public async Task<ServiceResult<bool>> DeleteMeAsync(DeleteAccountRequest request)
    {
        var user = await _db.WorkspaceUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == _tenant.UserId);
        if (user == null)
            return ServiceResult<bool>.Unauthorized(AuthService.SessionEnded);

        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password ?? string.Empty) == PasswordVerificationResult.Failed)
            return ServiceResult<bool>.Invalid("Password is incorrect. Nothing was deleted.");

        var now = DateTime.UtcNow;
        await using var transaction = await _db.Database.BeginTransactionAsync();
        var deleted = await _db.WorkspaceUsers.Where(u => u.Id == user.Id && u.DeletedAt == null).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.DeletedAt, now)
            .SetProperty(u => u.IsActive, false)
            .SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString())
            .SetProperty(u => u.UpdatedAt, now));
        // Another request got there first.
        if (deleted == 0)
            return ServiceResult<bool>.Unauthorized(AuthService.SessionEnded);

        await _db.Workspaces.Where(w => w.Id == _db.CurrentWorkspaceId).ExecuteUpdateAsync(s => s
            .SetProperty(w => w.IsActive, false)
            .SetProperty(w => w.UpdatedAt, now));
        // Of no use to a closed account.
        await _db.EmailCodes.Where(c => c.UserId == user.Id).ExecuteDeleteAsync();
        await _db.UserSessions.Where(s => s.UserId == user.Id).ExecuteDeleteAsync();
        await transaction.CommitAsync();

        _emails.Add(EmailTemplates.AccountDeleted(user.Email, user.FullName), user.Id);
        return ServiceResult<bool>.Ok(true, "Your account has been deleted.");
    }
}
