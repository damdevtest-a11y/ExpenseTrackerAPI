namespace ExpenseTrackerAPI.Domain.Models;

// Anything that belongs to one workspace. ExpenseDbContext enforces the workspace rules for
// every implementation on save.
public interface IWorkspaceOwned
{
    Guid WorkspaceId { get; set; }
}

// Base for workspace data. Reads are filtered to the current workspace; on save the
// workspace, creator and creation time are filled in and can never be changed.
public abstract class TenantEntity : IWorkspaceOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
