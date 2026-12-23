namespace ExpenseTrackerAPI.Domain.Models;

// One signed-in device. Access tokens carry the session ID and stop working as soon as it is
// revoked. The refresh token is replaced on every use; only hashes are stored. Not
// workspace-filtered: refresh happens without a valid access token.
public class UserSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }

    // Hex SHA-256 of the current refresh token. A concurrency check, so two refreshes with
    // the same token can't both succeed.
    public string RefreshTokenHash { get; set; } = string.Empty;

    // The token it replaced. Seen again shortly after the swap, it is a second request racing
    // the first; seen later, the token was copied, and the session is revoked.
    public string? PreviousRefreshTokenHash { get; set; }

    // The user's SecurityStamp at sign-in.
    public string SecurityStamp { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
    // When the refresh token stops working; moved forward on each use.
    public DateTime ExpiresAt { get; set; }
    public DateTime? RotatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
