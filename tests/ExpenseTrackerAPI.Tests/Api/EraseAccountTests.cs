using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Account;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class EraseAccountTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private Task<int> RunAsync(double daysLater) => factory.Services.GetRequiredService<AccountEraser>()
        .EraseDueAsync(DateTimeOffset.UtcNow.AddDays(daysLater), CancellationToken.None);

    // An account with a row in every table.
    private async Task<ApiClient> FullAccountAsync()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(100);
        (await ReceiptTests.UploadAsync(user, expense.Id, ReceiptTests.Png(40, 30))).Expect(HttpStatusCode.OK);
        await user.SetBudgetAsync(100, categoryId: expense.Category.Id);
        await user.PostAsync<IncomeResponse>("income", new IncomeRequest { Amount = 5, Source = "Gift" });
        return user;
    }

    private static async Task DeleteAsync(ApiClient user) =>
        (await user.SendAsync<bool>(HttpMethod.Delete, "me", new DeleteAccountRequest { Password = ApiClient.Password })).Expect(HttpStatusCode.OK);

    // Rows of every table that belong to this account, found from the database itself, so a new table is included.
    private async Task<int> RowsAsync(ApiClient user)
    {
        await using var db = factory.NewDb();
        var tables = await db.Database.SqlQuery<string>($"SELECT TABLE_NAME + '.' + COLUMN_NAME AS Value FROM INFORMATION_SCHEMA.COLUMNS WHERE COLUMN_NAME IN ('WorkspaceId', 'UserId')").ToListAsync();
        Assert.True(tables.Count >= 8);
        var rows = await db.Workspaces.CountAsync(w => w.Id == user.WorkspaceId);
        foreach (var table in tables.Select(t => t.Split('.')))
        {
            var id = table[1] == "UserId" ? user.UserId : user.WorkspaceId;
            // Table names can't be parameters; these come from the database itself.
            var sql = "SELECT COUNT(*) AS Value FROM [" + table[0] + "] WHERE [" + table[1] + "] = {0}";
            rows += (await db.Database.SqlQueryRaw<int>(sql, id).ToListAsync())[0];
        }
        return rows;
    }

    [Fact]
    public async Task A_deleted_account_is_erased_after_30_days_and_nobody_elses()
    {
        var alice = await FullAccountAsync();
        var bob = await FullAccountAsync();
        await DeleteAsync(alice);
        // The same address again: a new account, which must stay.
        var again = await ApiClient.RegisterAsync(factory, alice.Email);
        var (kept, bobs, agains) = (await RowsAsync(alice), await RowsAsync(bob), await RowsAsync(again));
        Assert.Contains("30 days", (await factory.Emails.GetAsync(alice.Email, EmailTemplates.AccountDeletedSubject)).Text);

        await RunAsync(29.9);
        Assert.Equal(kept, await RowsAsync(alice));

        Assert.Equal(1, await RunAsync(30.1));
        Assert.Equal(0, await RowsAsync(alice));
        Assert.Equal(bobs, await RowsAsync(bob));
        Assert.Equal(agains, await RowsAsync(again));
        (await bob.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        (await again.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        Assert.Equal(0, await RunAsync(30.1));
    }

    [Fact]
    public async Task Accounts_that_were_not_deleted_are_never_erased()
    {
        var active = await FullAccountAsync();
        var closedByAdmin = await FullAccountAsync();
        await factory.SqlAsync($"UPDATE Users SET IsActive = 0 WHERE Id = {closedByAdmin.UserId}");
        var rows = (await RowsAsync(active), await RowsAsync(closedByAdmin));

        await RunAsync(4000);

        Assert.Equal(rows, (await RowsAsync(active), await RowsAsync(closedByAdmin)));
    }

    [Fact]
    public async Task One_that_fails_keeps_all_its_rows_and_does_not_stop_the_others()
    {
        var stuck = await FullAccountAsync();
        var other = await FullAccountAsync();
        await DeleteAsync(stuck);
        await DeleteAsync(other);
        var rows = await RowsAsync(stuck);
        // Something new that points at the workspace, which the eraser doesn't know about.
        await using (var db = factory.NewDb())
        {
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE Forgotten (Owner uniqueidentifier NOT NULL REFERENCES Workspaces(Id))");
            await db.Database.ExecuteSqlAsync($"INSERT INTO Forgotten VALUES ({stuck.WorkspaceId})");
        }

        try
        {
            await RunAsync(31);
            Assert.Equal(rows, await RowsAsync(stuck));
            Assert.Equal(0, await RowsAsync(other));
        }
        finally
        {
            await using var db = factory.NewDb();
            await db.Database.ExecuteSqlRawAsync("DROP TABLE Forgotten");
        }

        await RunAsync(31);
        Assert.Equal(0, await RowsAsync(stuck));
    }
}
