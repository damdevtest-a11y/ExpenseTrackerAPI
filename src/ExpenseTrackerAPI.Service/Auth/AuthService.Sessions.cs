using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Service.Account;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace ExpenseTrackerAPI.Service.Auth;

// Sessions: login or register starts one; the refresh token keeps it going and is replaced on
// every use; logout ends it, which also stops its access tokens at once (the JWT check in
// Program.cs looks the session up on every request).
public partial class AuthService
{
    public const string SessionEnded = "Your session has ended. Log in again.";
    public const string RefreshRaced = "This refresh token was just replaced by another request. Use the newer one.";

    // A refresh token replaced less than this long ago is a second request racing the first
    // (two screens, a retry), not a copied token.
    public static readonly TimeSpan RefreshRaceWindow = TimeSpan.FromSeconds(30);

    public async Task<ServiceResult<AuthResponse>> RefreshAsync(string? refreshToken)
    {
        var token = refreshToken?.Trim() ?? string.Empty;
        if (token.Length == 0)
            return ServiceResult<AuthResponse>.Unauthorized(SessionEnded);

        var hash = SecureTokens.Hash(token);
        var now = UtcNow;

        var session = await _db.UserSessions
            .Include(s => s.User)
            .FirstOrDefaultAsync(s => s.RefreshTokenHash == hash || s.PreviousRefreshTokenHash == hash);

        if (session?.User == null)
            return ServiceResult<AuthResponse>.Unauthorized(SessionEnded);

        if (session.RefreshTokenHash != hash)
        {
            if (session.RevokedAt == null && session.RotatedAt > now - RefreshRaceWindow)
                return ServiceResult<AuthResponse>.Conflict(RefreshRaced);

            // A replaced token used again later means it was copied: end the session, so
            // neither the copy nor the newer token works any more.
            if (session.RevokedAt == null)
            {
                await EndSessionAsync(session.Id, now);
                _logger.LogWarning("Session {SessionId} of user {UserId} revoked: a replaced refresh token was used again.", session.Id, session.UserId);
            }

            return ServiceResult<AuthResponse>.Unauthorized(SessionEnded);
        }

        if (session.RevokedAt != null || session.ExpiresAt <= now)
            return ServiceResult<AuthResponse>.Unauthorized(SessionEnded);

        var user = session.User;
        var workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == user.WorkspaceId);
        if (workspace == null || !workspace.IsActive || !user.IsActive || user.SecurityStamp != session.SecurityStamp)
        {
            await EndSessionAsync(session.Id, now);
            return ServiceResult<AuthResponse>.Unauthorized(SessionEnded);
        }

        var newToken = SecureTokens.Create();
        session.PreviousRefreshTokenHash = hash;
        session.RefreshTokenHash = SecureTokens.Hash(newToken);
        session.RotatedAt = now;
        session.ExpiresAt = now.AddDays(_account.RefreshTokenDays);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request swapped this token between our read and our save.
            return ServiceResult<AuthResponse>.Conflict(RefreshRaced);
        }

        return ServiceResult<AuthResponse>.Ok(SignedIn(user, workspace, session, newToken), "Token refreshed.");
    }

    public async Task<ServiceResult<bool>> LogoutAsync(Guid? sessionId, string? refreshToken)
    {
        var hash = string.IsNullOrWhiteSpace(refreshToken) ? null : SecureTokens.Hash(refreshToken.Trim());
        if (sessionId == null && hash == null)
            return ServiceResult<bool>.Invalid("Send the refresh token, or log out with a valid access token.");

        // Already logged out (or an unknown token) is not an error: the result is the same.
        // Updated in one statement, so a refresh of the same session at the same moment can't make it fail.
        var now = UtcNow;
        await _db.UserSessions
            .Where(s => s.RevokedAt == null
                && (s.Id == sessionId || (hash != null && (s.RefreshTokenHash == hash || s.PreviousRefreshTokenHash == hash))))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now));

        return ServiceResult<bool>.Ok(true, "Logged out.");
    }

    // False for a token that no session knows.
    public Task<bool> IsForAnotherSessionAsync(Guid sessionId, string refreshToken)
    {
        var hash = SecureTokens.Hash(refreshToken.Trim());
        return _db.UserSessions.AnyAsync(s => s.Id != sessionId && (s.RefreshTokenHash == hash || s.PreviousRefreshTokenHash == hash));
    }

    // One statement rather than a tracked save: ending a session must win over a refresh that
    // is swapping its token at the same moment.
    private Task EndSessionAsync(Guid sessionId, DateTime now) =>
        _db.UserSessions
            .Where(s => s.Id == sessionId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now));

    private Task EndAllSessionsAsync(Guid userId)
    {
        var now = UtcNow;
        return _db.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now));
    }

    private async Task<AuthResponse> StartSessionAsync(User user, Workspace workspace)
    {
        var now = UtcNow;

        // Sessions that have ended are no longer needed.
        await _db.UserSessions
            .Where(s => s.UserId == user.Id && (s.RevokedAt != null || s.ExpiresAt <= now))
            .ExecuteDeleteAsync();

        var refreshToken = SecureTokens.Create();
        var session = new UserSession
        {
            UserId = user.Id,
            RefreshTokenHash = SecureTokens.Hash(refreshToken),
            SecurityStamp = user.SecurityStamp,
            CreatedAt = now,
            ExpiresAt = now.AddDays(_account.RefreshTokenDays)
        };
        _db.UserSessions.Add(session);
        await _db.SaveChangesAsync();

        return SignedIn(user, workspace, session, refreshToken);
    }

    private AuthResponse SignedIn(User user, Workspace workspace, UserSession session, string refreshToken)
    {
        var expires = UtcNow.AddMinutes(_jwt.AccessTokenMinutes);

        return new AuthResponse
        {
            AccessToken = CreateAccessToken(user, session.Id, expires),
            AccessTokenExpiresAt = expires,
            RefreshToken = refreshToken,
            RefreshTokenExpiresAt = session.ExpiresAt,
            User = AccountMapping.ToMe(user, workspace)
        };
    }

    private string CreateAccessToken(User user, Guid sessionId, DateTime expires)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.SecretKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(TokenClaims.Subject, user.Id.ToString()),
            new Claim(TokenClaims.WorkspaceId, user.WorkspaceId.ToString()),
            new Claim(TokenClaims.SessionId, sessionId.ToString()),
            new Claim(TokenClaims.SecurityStamp, user.SecurityStamp),
            new Claim(TokenClaims.Email, user.Email),
            new Claim(TokenClaims.Name, user.FullName),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var token = new JwtSecurityToken(
            issuer: _jwt.Issuer,
            audience: _jwt.Audience,
            claims: claims,
            notBefore: UtcNow,
            expires: expires,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
