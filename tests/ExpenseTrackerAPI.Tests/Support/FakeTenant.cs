using ExpenseTrackerAPI.Infrastructure.Tenancy;

namespace ExpenseTrackerAPI.Tests.Support;

public sealed class FakeTenant(Guid? workspaceId, Guid? userId) : ICurrentTenantService
{
    public Guid? WorkspaceId { get; private set; } = workspaceId;
    public Guid? UserId { get; private set; } = userId;

    public void BeginWorkspace(Guid workspaceId, Guid userId)
    {
        WorkspaceId = workspaceId;
        UserId = userId;
    }
}
