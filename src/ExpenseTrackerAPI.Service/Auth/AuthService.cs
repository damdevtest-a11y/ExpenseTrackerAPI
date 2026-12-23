using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Infrastructure.Tenancy;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExpenseTrackerAPI.Service.Auth;

public interface IAuthService
{
    Task<ServiceResult<bool>> RegisterAsync(RegisterRequest request);
    Task<ServiceResult<AuthResponse>> VerifyEmailAsync(VerifyEmailRequest request);
    Task<ServiceResult<bool>> ResendVerificationAsync(ResendVerificationRequest request);
    Task<ServiceResult<AuthResponse>> LoginAsync(LoginRequest request);
    Task<ServiceResult<AuthResponse>> RefreshAsync(string? refreshToken);
    Task<ServiceResult<bool>> LogoutAsync(Guid? sessionId, string? refreshToken);
    Task<bool> IsForAnotherSessionAsync(Guid sessionId, string refreshToken);
    Task<ServiceResult<bool>> ChangePasswordAsync(ChangePasswordRequest request);
    Task<ServiceResult<bool>> ForgotPasswordAsync(ForgotPasswordRequest request);
    Task<ServiceResult<bool>> ResetPasswordAsync(ResetPasswordRequest request);
}

public partial class AuthService : IAuthService
{
    public const string InvalidEmail = "Enter a valid email address.";
    public const string WrongCredentials = "Email or password is incorrect.";
    public const string EmailTaken = "An account with this email already exists. Log in instead.";
    public const string Deactivated = "This account has been deactivated.";

    private readonly ExpenseDbContext _db;
    private readonly ICurrentTenantService _tenant;
    private readonly IPasswordHasher<User> _hasher;
    private readonly JwtSettings _jwt;
    private readonly AccountSettings _account;
    private readonly EmailQueue _emails;
    private readonly TimeProvider _clock;
    private readonly ILogger<AuthService> _logger;

    // An unknown email still costs one hash check, so response times don't reveal which emails exist.
    private static readonly User DummyUser = new();
    private static readonly Lazy<string> DummyHash = new(() => new PasswordHasher<User>().HashPassword(DummyUser, "not-a-real-password-1"));

    public AuthService(
        ExpenseDbContext db,
        ICurrentTenantService tenant,
        IPasswordHasher<User> hasher,
        IOptions<JwtSettings> jwt,
        IOptions<AccountSettings> account,
        EmailQueue emails,
        TimeProvider clock,
        ILogger<AuthService> logger)
    {
        _db = db;
        _tenant = tenant;
        _hasher = hasher;
        _jwt = jwt.Value;
        _account = account.Value;
        _emails = emails;
        _clock = clock;
        _logger = logger;
    }

    private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

    public async Task<ServiceResult<bool>> RegisterAsync(RegisterRequest request)
    {
        var email = Validation.NormalizeEmail(request.Email);
        if (email == null)
            return ServiceResult<bool>.Invalid(InvalidEmail);

        var passwordError = PasswordPolicy.Validate(request.Password);
        if (passwordError != null)
            return ServiceResult<bool>.Invalid(passwordError);

        var fullName = Validation.Clean(request.FullName);
        if (fullName == null || fullName.Length > 100)
            return ServiceResult<bool>.Invalid("Enter your full name (up to 100 characters).");

        var workspaceName = Validation.Clean(request.WorkspaceName) ?? Workspace.DefaultName;
        if (workspaceName.Length > 100)
            return ServiceResult<bool>.Invalid("Workspace name can be up to 100 characters.");

        var timeZone = Validation.Clean(request.TimeZone) ?? Workspace.DefaultTimeZone;
        if (!TimeZones.IsValid(timeZone))
            return ServiceResult<bool>.Invalid(TimeZones.InvalidMessage);

        if (await _db.UsersForSignIn.AnyAsync(u => u.Email == email))
            return ServiceResult<bool>.Conflict(EmailTaken);

        var workspace = new Workspace { Name = workspaceName, TimeZone = timeZone };
        var user = new User { WorkspaceId = workspace.Id, Email = email, FullName = fullName, Role = User.OwnerRole };
        user.PasswordHash = _hasher.HashPassword(user, request.Password!);

        // The only call that starts with no workspace: it acts for the new one from here on,
        // so the usual save rules apply to everything it writes.
        _tenant.BeginWorkspace(workspace.Id, user.Id);

        _db.Workspaces.Add(workspace);
        _db.Add(user);
        _db.Categories.AddRange(DefaultCategories.Create());

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return ServiceResult<bool>.Conflict(EmailTaken);
        }

        await SendVerificationAsync(user);
        return ServiceResult<bool>.Ok(true, $"Account created. We've sent a 6-digit code to {email}.");
    }

    public async Task<ServiceResult<AuthResponse>> LoginAsync(LoginRequest request)
    {
        var email = Validation.NormalizeEmail(request.Email);
        var password = request.Password ?? string.Empty;

        var user = email == null ? null : await _db.UsersForSignIn.FirstOrDefaultAsync(u => u.Email == email);
        if (user == null)
        {
            _hasher.VerifyHashedPassword(DummyUser, DummyHash.Value, password);
            return ServiceResult<AuthResponse>.Unauthorized(WrongCredentials);
        }

        var now = UtcNow;
        if (user.LockoutEnd > now)
            return ServiceResult<AuthResponse>.Unauthorized(LoginLockout.Message(user.LockoutEnd.Value - now));

        // The account is known: this request now acts for its workspace (for the saves below).
        _tenant.BeginWorkspace(user.WorkspaceId, user.Id);

        var verification = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            // Counted in one statement, so many guesses at the same moment are all counted.
            DateTime? lockedUntil = now + LoginLockout.Duration;
            await NotLockedOut(user.Id, now).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.LockoutEnd, u => u.FailedLoginCount + 1 >= LoginLockout.MaxFailedAttempts ? lockedUntil : u.LockoutEnd)
                .SetProperty(u => u.FailedLoginCount, u => u.FailedLoginCount + 1 >= LoginLockout.MaxFailedAttempts ? 0 : u.FailedLoginCount + 1));

            if (await LockoutEndAsync(user.Id) is not { } lockoutEnd || lockoutEnd <= now)
                return ServiceResult<AuthResponse>.Unauthorized(WrongCredentials);

            _logger.LogWarning("User {UserId} is locked out after {Count} failed logins.", user.Id, LoginLockout.MaxFailedAttempts);
            return ServiceResult<AuthResponse>.Unauthorized(LoginLockout.Message(lockoutEnd - now));
        }

        var workspace = await _db.Workspaces.FirstAsync(w => w.Id == user.WorkspaceId);
        if (!user.IsActive || !workspace.IsActive)
            return ServiceResult<AuthResponse>.Unauthorized(Deactivated);

        // Refused if other guesses locked the account while this password was being checked.
        var reset = await NotLockedOut(user.Id, now).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.FailedLoginCount, 0)
            .SetProperty(u => u.LockoutEnd, (DateTime?)null));
        if (reset == 0)
            return ServiceResult<AuthResponse>.Unauthorized(LoginLockout.Message(LoginLockout.Duration));

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _hasher.HashPassword(user, password);
            await _db.SaveChangesAsync();
        }

        // Said only to someone with the right password.
        if (user.EmailVerifiedAt == null)
        {
            await SendVerificationAsync(user, onlyIfNeeded: true);
            return ServiceResult<AuthResponse>.Forbidden(NotVerified);
        }

        return ServiceResult<AuthResponse>.Ok(await StartSessionAsync(user, workspace), "Logged in.");
    }

    private IQueryable<User> NotLockedOut(Guid userId, DateTime now) =>
        _db.WorkspaceUsers.Where(u => u.Id == userId && (u.LockoutEnd == null || u.LockoutEnd <= now));

    private Task<DateTime?> LockoutEndAsync(Guid userId) =>
        _db.WorkspaceUsers.Where(u => u.Id == userId).Select(u => u.LockoutEnd).FirstOrDefaultAsync();

    public async Task<ServiceResult<bool>> ChangePasswordAsync(ChangePasswordRequest request)
    {
        var user = await _db.WorkspaceUsers.FirstOrDefaultAsync(u => u.Id == _tenant.UserId);
        if (user == null)
            return ServiceResult<bool>.Unauthorized(SessionEnded);

        // Neither a wrong current password nor a rejected new one counts towards the lockout.
        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? string.Empty) == PasswordVerificationResult.Failed)
            return ServiceResult<bool>.Invalid("Current password is incorrect.");

        var passwordError = PasswordPolicy.Validate(request.NewPassword);
        if (passwordError != null)
            return ServiceResult<bool>.Invalid(passwordError);

        if (request.NewPassword == request.CurrentPassword)
            return ServiceResult<bool>.Invalid("The new password must be different from the current one.");

        user.PasswordHash = _hasher.HashPassword(user, request.NewPassword!);
        user.SecurityStamp = Guid.NewGuid().ToString();
        await _db.SaveChangesAsync();

        // The new stamp already stops every token; this tidies the sessions up as well.
        await EndAllSessionsAsync(user.Id);
        _emails.Add(EmailTemplates.PasswordChanged(user.Email, user.FullName), user.Id);

        return ServiceResult<bool>.Ok(true, "Password changed. Log in again on every device.");
    }
}
