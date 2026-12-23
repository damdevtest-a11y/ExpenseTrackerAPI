using System.Security.Cryptography;
using System.Text;
using ExpenseTrackerAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Auth;

// The 6-digit codes sent by email, to verify an address or reset a password. At most 3 codes an
// hour and 5 tries a code for each purpose, so at most 15 guesses an hour out of a million.
public partial class AuthService
{
    public const int MaxCodesPerHour = 3;
    public const int MaxCodeAttempts = 5;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(15);

    // The same for every reason a code doesn't work.
    public const string CodeRefused = "That code is wrong or has expired. Request a new one.";

    // The account with this email if it can be used, with this request now acting for its workspace.
    private async Task<User?> ActiveUserAsync(string email)
    {
        var user = await _db.UsersForSignIn.FirstOrDefaultAsync(u => u.Email == email && u.IsActive);
        if (user == null || !await _db.Workspaces.AnyAsync(w => w.Id == user.WorkspaceId && w.IsActive))
            return null;

        _tenant.BeginWorkspace(user.WorkspaceId, user.Id);
        return user;
    }

    // A new code, which replaces any earlier one, or null when this hour's codes are used up.
    // With onlyIfNeeded, also null while the newest code still works.
    private async Task<string?> CreateCodeAsync(User user, EmailCodePurpose purpose, bool onlyIfNeeded = false)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync();

        // Locks the user's row until the commit, so requests at the same moment count each other's codes.
        await _db.WorkspaceUsers.Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, u => u.IsActive));

        var now = UtcNow;
        var hourAgo = now.AddHours(-1);
        var codes = _db.EmailCodes.Where(c => c.UserId == user.Id && c.Purpose == purpose);
        if (await codes.CountAsync(c => c.CreatedAt > hourAgo) >= MaxCodesPerHour)
            return null;

        if (onlyIfNeeded && await codes.AsNoTracking().OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync() is { UsedAt: null } newest
            && newest.ExpiresAt > now && newest.FailedAttempts < MaxCodeAttempts)
            return null;

        await codes.Where(c => c.CreatedAt <= hourAgo).ExecuteDeleteAsync();

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var entry = new EmailCode { UserId = user.Id, Purpose = purpose, CreatedAt = now, ExpiresAt = now + CodeLifetime };
        entry.CodeHash = HashCode(entry.Id, code);
        _db.EmailCodes.Add(entry);
        await _db.SaveChangesAsync();

        await transaction.CommitAsync();
        return code;
    }

    private static bool LooksLikeCode(string code) => code.Length == 6 && code.All(char.IsAsciiDigit);

    // The id of the user's newest code when this is it and it still works. Costs one try.
    private async Task<Guid?> CheckCodeAsync(User user, EmailCodePurpose purpose, string code)
    {
        var newest = await _db.EmailCodes.AsNoTracking()
            .Where(c => c.UserId == user.Id && c.Purpose == purpose)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync();
        if (newest == null)
            return null;

        // The try is counted before the code is compared, so guesses sent at the same moment
        // can't get more than 5 between them.
        var now = UtcNow;
        var allowed = await _db.EmailCodes
            .Where(c => c.Id == newest.Id && c.UsedAt == null && c.ExpiresAt > now && c.FailedAttempts < MaxCodeAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.FailedAttempts, c => c.FailedAttempts + 1));
        return allowed > 0 && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(newest.CodeHash), Encoding.ASCII.GetBytes(HashCode(newest.Id, code)))
            ? newest.Id
            : null;
    }

    // False when another request used the code first. Part of the caller's transaction.
    private async Task<bool> UseCodeAsync(Guid codeId)
    {
        var now = UtcNow;
        return await _db.EmailCodes.Where(c => c.Id == codeId && c.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now)) > 0;
    }

    // A plain hash of 6 digits is reversed by trying them all, so this one needs the JWT secret.
    private string HashCode(Guid codeId, string code)
    {
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(_jwt.SecretKey), 32, info: "email-code"u8.ToArray());
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{codeId:N}:{code}")));
    }
}
