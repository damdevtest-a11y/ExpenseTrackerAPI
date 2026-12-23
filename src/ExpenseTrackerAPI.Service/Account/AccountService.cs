using System.Text.RegularExpressions;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Infrastructure.Tenancy;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Account;

public interface IAccountService
{
    Task<ServiceResult<MeResponse>> GetMeAsync();
    Task<ServiceResult<MeResponse>> UpdateMeAsync(UpdateMeRequest request);
    Task<ServiceResult<bool>> DeleteMeAsync(DeleteAccountRequest request);
}

public partial class AccountService : IAccountService
{
    private static readonly Regex CurrencyCode = new("^[A-Z]{3}$", RegexOptions.Compiled);

    private readonly ExpenseDbContext _db;
    private readonly ICurrentTenantService _tenant;
    private readonly IPasswordHasher<User> _hasher;
    private readonly EmailQueue _emails;

    public AccountService(ExpenseDbContext db, ICurrentTenantService tenant, IPasswordHasher<User> hasher, EmailQueue emails)
    {
        _db = db;
        _tenant = tenant;
        _hasher = hasher;
        _emails = emails;
    }

    public async Task<ServiceResult<MeResponse>> GetMeAsync()
    {
        var user = await _db.WorkspaceUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == _tenant.UserId);
        var workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == _db.CurrentWorkspaceId);
        if (user == null || workspace == null)
            return ServiceResult<MeResponse>.Unauthorized(AuthService.SessionEnded);

        return ServiceResult<MeResponse>.Ok(AccountMapping.ToMe(user, workspace));
    }

    public async Task<ServiceResult<MeResponse>> UpdateMeAsync(UpdateMeRequest request)
    {
        var user = await _db.WorkspaceUsers.FirstOrDefaultAsync(u => u.Id == _tenant.UserId);
        var workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == _db.CurrentWorkspaceId);
        if (user == null || workspace == null)
            return ServiceResult<MeResponse>.Unauthorized(AuthService.SessionEnded);

        if (request.FullName != null)
        {
            var fullName = Validation.Clean(request.FullName);
            if (fullName == null || fullName.Length > 100)
                return ServiceResult<MeResponse>.Invalid("Full name can't be empty and can be up to 100 characters.");
            user.FullName = fullName;
        }

        if (request.WorkspaceName != null)
        {
            var name = Validation.Clean(request.WorkspaceName);
            if (name == null || name.Length > 100)
                return ServiceResult<MeResponse>.Invalid("Workspace name can't be empty and can be up to 100 characters.");
            workspace.Name = name;
        }

        var currencyChanged = false;
        if (request.Currency != null)
        {
            var currency = Validation.Clean(request.Currency)?.ToUpperInvariant();
            if (currency == null || !CurrencyCode.IsMatch(currency))
                return ServiceResult<MeResponse>.Invalid("Currency must be a 3-letter code such as NGN, USD or GBP.");
            currencyChanged = currency != workspace.Currency;
            workspace.Currency = currency;
        }

        if (request.TimeZone != null)
        {
            var timeZone = Validation.Clean(request.TimeZone);
            if (timeZone == null || !TimeZones.IsValid(timeZone))
                return ServiceResult<MeResponse>.Invalid(TimeZones.InvalidMessage);
            workspace.TimeZone = timeZone;
        }

        user.EveningReminder = request.EveningReminder ?? user.EveningReminder;

        await _db.SaveChangesAsync();

        var message = currencyChanged
            ? "Saved. Past amounts aren't converted to the new currency."
            : "Saved.";
        return ServiceResult<MeResponse>.Ok(AccountMapping.ToMe(user, workspace), message);
    }
}
