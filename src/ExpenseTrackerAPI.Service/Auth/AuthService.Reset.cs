using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Auth;

// Forgotten passwords: a code by email, typed into the app with a new password.
public partial class AuthService
{
    // The same whether or not the email has an account.
    public const string ResetCodeSent = "If that email is registered, we've sent a 6-digit code.";

    public async Task<ServiceResult<bool>> ForgotPasswordAsync(ForgotPasswordRequest request)
    {
        var email = Validation.NormalizeEmail(request.Email);
        if (email == null)
            return ServiceResult<bool>.Invalid(InvalidEmail);

        var user = await ActiveUserAsync(email);
        if (user != null && await CreateCodeAsync(user, EmailCodePurpose.ResetPassword) is { } code)
            _emails.Add(EmailTemplates.ResetCode(user.Email, user.FullName, code, CodeLifetime), user.Id);

        return ServiceResult<bool>.Ok(true, ResetCodeSent);
    }

    public async Task<ServiceResult<bool>> ResetPasswordAsync(ResetPasswordRequest request)
    {
        // Checked first, so a password that breaks the rules doesn't use up a try.
        var passwordError = PasswordPolicy.Validate(request.NewPassword);
        if (passwordError != null)
            return ServiceResult<bool>.Invalid(passwordError);

        var code = request.Code?.Trim() ?? string.Empty;
        var email = Validation.NormalizeEmail(request.Email);
        if (email == null || !LooksLikeCode(code))
            return ServiceResult<bool>.Invalid(CodeRefused);

        var user = await ActiveUserAsync(email);
        if (user == null || await CheckCodeAsync(user, EmailCodePurpose.ResetPassword, code) is not { } codeId)
            return ServiceResult<bool>.Invalid(CodeRefused);

        await using var transaction = await _db.Database.BeginTransactionAsync();
        if (!await UseCodeAsync(codeId))
            return ServiceResult<bool>.Invalid(CodeRefused);

        user.PasswordHash = _hasher.HashPassword(user, request.NewPassword!);
        user.SecurityStamp = Guid.NewGuid().ToString();
        // The code came by email, so the address is theirs.
        user.EmailVerifiedAt ??= UtcNow;
        await _db.SaveChangesAsync();
        // Directly, because failed logins also change these without loading the user.
        await _db.WorkspaceUsers.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.FailedLoginCount, 0)
            .SetProperty(u => u.LockoutEnd, (DateTime?)null));
        await EndAllSessionsAsync(user.Id);

        await transaction.CommitAsync();
        _emails.Add(EmailTemplates.PasswordChanged(user.Email, user.FullName), user.Id);
        return ServiceResult<bool>.Ok(true, "Password reset. Log in with the new one.");
    }
}
