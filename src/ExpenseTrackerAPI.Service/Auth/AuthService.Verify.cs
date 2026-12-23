using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Auth;

// A new account has no session until the code emailed at sign-up has been typed in.
public partial class AuthService
{
    public const string NotVerified = "Verify your email first. Type in the 6-digit code we emailed you.";
    // The same whether or not the email has an account waiting.
    public const string VerificationSent = "If that email is waiting to be verified, we've sent a 6-digit code.";

    public async Task<ServiceResult<AuthResponse>> VerifyEmailAsync(VerifyEmailRequest request)
    {
        var code = request.Code?.Trim() ?? string.Empty;
        var email = Validation.NormalizeEmail(request.Email);
        if (email == null || !LooksLikeCode(code))
            return ServiceResult<AuthResponse>.Invalid(CodeRefused);

        var user = await ActiveUserAsync(email);
        if (user == null || user.EmailVerifiedAt != null || await CheckCodeAsync(user, EmailCodePurpose.VerifyEmail, code) is not { } codeId)
            return ServiceResult<AuthResponse>.Invalid(CodeRefused);

        await using (var transaction = await _db.Database.BeginTransactionAsync())
        {
            if (!await UseCodeAsync(codeId))
                return ServiceResult<AuthResponse>.Invalid(CodeRefused);

            user.EmailVerifiedAt = UtcNow;
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        _emails.Add(EmailTemplates.Welcome(user.Email, user.FullName), user.Id);
        var workspace = await _db.Workspaces.FirstAsync(w => w.Id == user.WorkspaceId);
        return ServiceResult<AuthResponse>.Ok(await StartSessionAsync(user, workspace), "Email verified.");
    }

    public async Task<ServiceResult<bool>> ResendVerificationAsync(ResendVerificationRequest request)
    {
        var email = Validation.NormalizeEmail(request.Email);
        if (email == null)
            return ServiceResult<bool>.Invalid(InvalidEmail);

        var user = await ActiveUserAsync(email);
        if (user is { EmailVerifiedAt: null })
            await SendVerificationAsync(user);

        return ServiceResult<bool>.Ok(true, VerificationSent);
    }

    private async Task SendVerificationAsync(User user, bool onlyIfNeeded = false)
    {
        if (await CreateCodeAsync(user, EmailCodePurpose.VerifyEmail, onlyIfNeeded) is { } code)
            _emails.Add(EmailTemplates.VerifyEmail(user.Email, user.FullName, code, CodeLifetime), user.Id);
    }
}
