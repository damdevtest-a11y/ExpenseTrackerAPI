using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Tests;

// ExpenseDbContext's own rules, below any service: reads see one workspace, saves write to it.
public sealed class TenancyRulesTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static Category NewCategory(string name = "Fuel") =>
        new() { Name = name, NormalizedName = Category.Normalize(name) };

    private ExpenseDbContext Db(ApiClient user) => factory.NewDb(user.WorkspaceId, user.UserId);

    [Fact]
    public async Task Reads_see_only_the_current_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        await using var db = Db(alice);

        Assert.All(await db.Categories.ToListAsync(), c => Assert.Equal(alice.WorkspaceId, c.WorkspaceId));
        Assert.Equal(alice.UserId, (await db.WorkspaceUsers.SingleAsync()).Id);
        Assert.False(await db.WorkspaceUsers.AnyAsync(u => u.Id == bob.UserId));
    }

    [Fact]
    public async Task Without_a_workspace_reads_are_empty_and_saves_throw()
    {
        await ApiClient.RegisterAsync(factory);
        await using var db = factory.NewDb();

        Assert.Empty(await db.Categories.ToListAsync());
        Assert.Empty(await db.WorkspaceUsers.ToListAsync());

        db.Categories.Add(NewCategory());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_new_row_is_stamped_with_workspace_creator_and_time()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        await using var db = Db(alice);
        var category = NewCategory();
        db.Categories.Add(category);
        await db.SaveChangesAsync();

        Assert.Equal(alice.WorkspaceId, category.WorkspaceId);
        Assert.Equal(alice.UserId, category.CreatedBy);
        Assert.InRange(category.CreatedAt, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);
        Assert.Null(category.UpdatedAt);

        category.Color = "#123456";
        await db.SaveChangesAsync();
        Assert.NotNull(category.UpdatedAt);
    }

    [Fact]
    public async Task Adding_changing_or_deleting_in_another_workspace_throws()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);

        await using (var db = Db(bob))
        {
            var planted = NewCategory();
            planted.WorkspaceId = alice.WorkspaceId;
            db.Categories.Add(planted);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = Db(bob))
        {
            var hers = await db.Categories.IgnoreQueryFilters().FirstAsync(c => c.WorkspaceId == alice.WorkspaceId);
            hers.Name = "Mine now";
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        await using (var db = Db(bob))
        {
            db.Remove(await db.Categories.IgnoreQueryFilters().FirstAsync(c => c.WorkspaceId == alice.WorkspaceId));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = Db(bob))
        {
            (await db.Workspaces.FirstAsync(w => w.Id == alice.WorkspaceId)).Name = "Mine now";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        await using (var db = Db(bob))
        {
            (await db.UsersForSignIn.FirstAsync(u => u.Id == alice.UserId)).FullName = "Mine now";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }

    [Theory]
    [InlineData("CreatedBy")]
    [InlineData("CreatedAt")]
    public async Task The_creator_and_creation_time_never_change(string property)
    {
        var alice = await ApiClient.RegisterAsync(factory);
        await using var db = Db(alice);
        var category = await db.Categories.FirstAsync();
        if (property == "CreatedBy")
            category.CreatedBy = Guid.NewGuid();
        else
            category.CreatedAt = DateTime.UtcNow.AddYears(-1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_user_cannot_be_moved_to_another_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        await using var db = Db(alice);
        (await db.WorkspaceUsers.SingleAsync()).WorkspaceId = bob.WorkspaceId;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task The_migrations_match_the_model()
    {
        await using var db = factory.NewDb();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
