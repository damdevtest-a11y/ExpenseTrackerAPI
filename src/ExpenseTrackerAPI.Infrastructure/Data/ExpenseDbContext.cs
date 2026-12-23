using System.Reflection;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ExpenseTrackerAPI.Infrastructure.Data;

public class ExpenseDbContext : DbContext
{
    private readonly ICurrentTenantService _tenant;

    public ExpenseDbContext(DbContextOptions<ExpenseDbContext> options, ICurrentTenantService tenant)
        : base(options)
    {
        _tenant = tenant;
    }

    // Read by every query filter. Null (no signed-in workspace) matches no rows: fails closed.
    public Guid? CurrentWorkspaceId => _tenant.WorkspaceId;

    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<Income> Income => Set<Income>();
    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<EmailCode> EmailCodes => Set<EmailCode>();

    // Users of the current workspace only; empty when no workspace is set. There is no public
    // Users set, so a query can't forget the workspace.
    public IQueryable<User> WorkspaceUsers => Set<User>().Where(u => u.WorkspaceId == CurrentWorkspaceId);

    // All users, except those who deleted their account. Only for finding an account by email or session before a workspace is known:
    // register (is the email free?), login, refresh and password reset. Also for the evening
    // reminder, to find whose workspaces to act for.
    public IQueryable<User> UsersForSignIn => Set<User>().Where(u => u.DeletedAt == null);

    // Only for erasing them for good, once they have been kept long enough.
    public IQueryable<User> DeletedUsers => Set<User>().Where(u => u.DeletedAt != null);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Workspace>(entity =>
        {
            entity.Property(w => w.Name).HasMaxLength(100).IsRequired();
            entity.Property(w => w.Currency).HasMaxLength(3).IsRequired();
            entity.Property(w => w.TimeZone).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.Property(u => u.Email).HasMaxLength(254).IsRequired();
            entity.Property(u => u.FullName).HasMaxLength(100).IsRequired();
            entity.Property(u => u.PasswordHash).HasMaxLength(500).IsRequired();
            entity.Property(u => u.Role).HasMaxLength(20).IsRequired();
            entity.Property(u => u.SecurityStamp).HasMaxLength(36).IsRequired();
            entity.HasIndex(u => u.Email).IsUnique().HasFilter("[DeletedAt] IS NULL");
            entity.HasOne<Workspace>().WithMany().HasForeignKey(u => u.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.Property(s => s.RefreshTokenHash).HasMaxLength(64).IsRequired().IsConcurrencyToken();
            entity.Property(s => s.PreviousRefreshTokenHash).HasMaxLength(64);
            entity.Property(s => s.SecurityStamp).HasMaxLength(36).IsRequired();
            entity.HasIndex(s => s.RefreshTokenHash);
            entity.HasIndex(s => s.PreviousRefreshTokenHash);
            entity.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Category>(entity =>
        {
            entity.Property(c => c.Name).HasMaxLength(50).IsRequired();
            entity.Property(c => c.NormalizedName).HasMaxLength(50).IsRequired();
            entity.Property(c => c.Color).HasMaxLength(7).IsRequired();
            entity.Property(c => c.Icon).HasMaxLength(30);
            entity.HasIndex(c => new { c.WorkspaceId, c.NormalizedName }).IsUnique();
            // Target of the composite foreign keys from expenses and budgets: the database
            // itself refuses a category from another workspace.
            entity.HasAlternateKey(c => new { c.WorkspaceId, c.Id });
        });

        // Expenses and budgets point at (WorkspaceId, Id) of their category, never at Id alone.
        modelBuilder.Entity<Expense>(entity =>
        {
            entity.Property(e => e.Amount).HasPrecision(18, 2);
            entity.Property(e => e.Description).HasMaxLength(200);
            entity.Property(e => e.Notes).HasMaxLength(1000);
            entity.Property(e => e.PaymentMethod).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(e => new { e.WorkspaceId, e.Date });
            // Any number of expenses may have no ID.
            entity.HasIndex(e => new { e.WorkspaceId, e.ClientRequestId }).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
            // Target of the receipts' foreign key.
            entity.HasAlternateKey(e => new { e.WorkspaceId, e.Id });
            entity.HasOne(e => e.Category).WithMany()
                .HasForeignKey(e => new { e.WorkspaceId, e.CategoryId })
                .HasPrincipalKey(c => new { c.WorkspaceId, c.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Budget>(entity =>
        {
            entity.Property(b => b.Amount).HasPrecision(18, 2);
            entity.Property(b => b.Month).HasMaxLength(7).IsRequired();
            entity.Property(b => b.Period).HasConversion<string>().HasMaxLength(10);
            // No filter, so SQL Server also allows only one overall (null category) budget.
            entity.HasIndex(b => new { b.WorkspaceId, b.Month, b.Period, b.CategoryId }).IsUnique().HasFilter(null);
            entity.HasOne(b => b.Category).WithMany()
                .HasForeignKey(b => new { b.WorkspaceId, b.CategoryId })
                .HasPrincipalKey(c => new { c.WorkspaceId, c.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Income>(entity =>
        {
            entity.Property(i => i.Amount).HasPrecision(18, 2);
            entity.Property(i => i.Source).HasMaxLength(100).IsRequired();
            entity.Property(i => i.Notes).HasMaxLength(1000);
            entity.HasIndex(i => new { i.WorkspaceId, i.Date });
        });

        modelBuilder.Entity<Receipt>(entity =>
        {
            entity.Property(r => r.ContentType).HasMaxLength(50).IsRequired();
            entity.HasIndex(r => new { r.WorkspaceId, r.ExpenseId }).IsUnique();
            // The one cascade: deleting an expense always takes its receipt along.
            entity.HasOne<Expense>().WithMany()
                .HasForeignKey(r => new { r.WorkspaceId, r.ExpenseId })
                .HasPrincipalKey(e => new { e.WorkspaceId, e.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailCode>(entity =>
        {
            entity.Property(c => c.Purpose).HasConversion<string>().HasMaxLength(20);
            entity.Property(c => c.CodeHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(c => new { c.UserId, c.Purpose, c.CreatedAt });
            entity.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        // Every TenantEntity: filtered to the current workspace, and owned by a workspace row.
        var applyTenantRules = typeof(ExpenseDbContext)
            .GetMethod(nameof(ApplyTenantRules), BindingFlags.NonPublic | BindingFlags.Instance)!;

        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(t => typeof(TenantEntity).IsAssignableFrom(t.ClrType) && !t.ClrType.IsAbstract)
                     .ToList())
        {
            applyTenantRules.MakeGenericMethod(entityType.ClrType).Invoke(this, new object[] { modelBuilder });
        }
    }

    private void ApplyTenantRules<TEntity>(ModelBuilder modelBuilder) where TEntity : TenantEntity
    {
        modelBuilder.Entity<TEntity>().HasQueryFilter(e => e.WorkspaceId == CurrentWorkspaceId);
        modelBuilder.Entity<TEntity>()
            .HasOne<Workspace>().WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyTenantAndAuditRules();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyTenantAndAuditRules();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // Runs on every save, so no service can forget the workspace or write into another one.
    private void ApplyTenantAndAuditRules()
    {
        var now = DateTime.UtcNow;
        var current = CurrentWorkspaceId;
        var added = 0;

        foreach (var entry in ChangeTracker.Entries<IWorkspaceOwned>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached)
                continue;

            if (current == null)
                throw new InvalidOperationException("Cannot save workspace data without a workspace.");

            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.WorkspaceId == Guid.Empty)
                    entry.Entity.WorkspaceId = current.Value;
                else if (entry.Entity.WorkspaceId != current.Value)
                    throw new InvalidOperationException("Cannot save data belonging to a different workspace.");

                switch (entry.Entity)
                {
                    case TenantEntity tenantEntity:
                        tenantEntity.CreatedBy ??= _tenant.UserId;
                        // A tick apart, so rows saved together keep their order in lists.
                        tenantEntity.CreatedAt = now.AddTicks(added++);
                        break;
                    case User user:
                        user.CreatedAt = now;
                        break;
                }

                continue;
            }

            // Modified or Deleted: both the loaded and the current workspace must be this one,
            // which also refuses any change of WorkspaceId.
            var originalWorkspace = (Guid)entry.Property(nameof(IWorkspaceOwned.WorkspaceId)).OriginalValue!;
            if (originalWorkspace != current.Value || entry.Entity.WorkspaceId != current.Value)
                throw new InvalidOperationException("Cannot change data belonging to a different workspace.");

            if (entry.State != EntityState.Modified)
                continue;

            switch (entry.Entity)
            {
                case TenantEntity tenantEntity:
                    RefuseChange(entry, nameof(TenantEntity.CreatedBy));
                    RefuseChange(entry, nameof(TenantEntity.CreatedAt));
                    tenantEntity.UpdatedAt = now;
                    break;
                case User user:
                    RefuseChange(entry, nameof(User.CreatedAt));
                    user.UpdatedAt = now;
                    break;
            }
        }

        // The workspace row itself: only the current one may be created, changed or deleted.
        foreach (var entry in ChangeTracker.Entries<Workspace>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached)
                continue;

            var id = entry.State == EntityState.Added ? entry.Entity.Id : (Guid)entry.Property(nameof(Workspace.Id)).OriginalValue!;
            if (current == null || id != current.Value)
                throw new InvalidOperationException("Cannot change a workspace other than the current one.");

            if (entry.State == EntityState.Added)
                entry.Entity.CreatedAt = now;
            else if (entry.State == EntityState.Modified)
            {
                RefuseChange(entry, nameof(Workspace.CreatedAt));
                entry.Entity.UpdatedAt = now;
            }
        }
    }

    private static void RefuseChange(EntityEntry entry, string propertyName)
    {
        var property = entry.Property(propertyName);
        if (!Equals(property.OriginalValue, property.CurrentValue))
            throw new InvalidOperationException($"{propertyName} can't be changed.");
    }
}
