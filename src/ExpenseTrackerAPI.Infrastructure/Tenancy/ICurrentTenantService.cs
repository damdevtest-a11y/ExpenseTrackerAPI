namespace ExpenseTrackerAPI.Infrastructure.Tenancy;

// The workspace and user of the current request, read from the access token's claims.
// Both are null for anonymous requests until BeginWorkspace is called.
public interface ICurrentTenantService
{
    Guid? WorkspaceId { get; }
    Guid? UserId { get; }

    // For anonymous calls that act on one account: register (a brand-new workspace), login,
    // refresh and password reset (the workspace of the user found by email), and for the evening
    // reminder and erasing deleted accounts, one scope per user. Allowed only
    // while no workspace is set, so a signed-in request can never switch workspace.
    void BeginWorkspace(Guid workspaceId, Guid userId);
}
