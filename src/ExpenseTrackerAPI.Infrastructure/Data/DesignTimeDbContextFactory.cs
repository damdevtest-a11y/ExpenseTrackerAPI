using ExpenseTrackerAPI.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ExpenseTrackerAPI.Infrastructure.Data;

// Used only by `dotnet ef` to build migrations; the running API configures the context in Program.cs.
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ExpenseDbContext>
{
    public ExpenseDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ExpenseDbContext>()
            .UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database=ExpenseTracker;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;

        return new ExpenseDbContext(options, new NoTenant());
    }

    private sealed class NoTenant : ICurrentTenantService
    {
        public Guid? WorkspaceId => null;
        public Guid? UserId => null;
        public void BeginWorkspace(Guid workspaceId, Guid userId) => throw new NotSupportedException();
    }
}
