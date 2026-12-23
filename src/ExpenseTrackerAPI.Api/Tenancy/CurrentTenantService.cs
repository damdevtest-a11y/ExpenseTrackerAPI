using ExpenseTrackerAPI.Infrastructure.Tenancy;
using ExpenseTrackerAPI.Utilities;

namespace ExpenseTrackerAPI.Api.Tenancy;

// Scoped: the workspace and user of this request, read from the access token's claims the
// first time they are asked for (after authentication has run). Anonymous requests have
// neither until BeginWorkspace.
public sealed class CurrentTenantService : ICurrentTenantService
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private bool _resolved;
    private Guid? _workspaceId;
    private Guid? _userId;

    public CurrentTenantService(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public Guid? WorkspaceId
    {
        get { Resolve(); return _workspaceId; }
    }

    public Guid? UserId
    {
        get { Resolve(); return _userId; }
    }

    public void BeginWorkspace(Guid workspaceId, Guid userId)
    {
        Resolve();
        if (_workspaceId != null)
        {
            if (_workspaceId == workspaceId && _userId == userId)
                return;

            throw new InvalidOperationException("The workspace for this request is already set.");
        }

        _workspaceId = workspaceId;
        _userId = userId;
    }

    private void Resolve()
    {
        if (_resolved)
            return;

        _resolved = true;
        var user = _httpContextAccessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
            return;

        // Both or neither: a token with only one of them acts for no workspace.
        if (Guid.TryParse(user.FindFirst(TokenClaims.WorkspaceId)?.Value, out var workspaceId)
            && Guid.TryParse(user.FindFirst(TokenClaims.Subject)?.Value, out var userId))
        {
            _workspaceId = workspaceId;
            _userId = userId;
        }
    }
}
