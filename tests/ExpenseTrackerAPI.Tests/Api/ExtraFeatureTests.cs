using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Tests.Api;

// Quick-add, copying budgets and deleting the account.
public sealed class ExtraFeatureTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Frequent_ranks_by_count_then_most_recent()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var today = Samples.Today;
        Assert.Empty((await user.GetAsync<List<FrequentExpenseResponse>>("expenses/frequent")).Data);
        await user.SpendAsync(1050, "Transport", today.AddDays(-3), "Bus to Yaba");
        await user.SpendAsync(1050, "Transport", today.AddDays(-2), "Bus to Yaba");
        await user.SpendAsync(3900, "Food", today.AddDays(-5), "Lunch");
        await user.SpendAsync(2500, "Airtime/Data", today.AddDays(-1), "MTN");
        await user.SpendAsync(80_000, "Rent", today, "Rent");
        await user.SpendAsync(1, "Food", today.AddDays(-91), "Too old");
        var rent = await user.CategoryAsync("Rent");
        await user.PutAsync<CategoryResponse>($"categories/{rent.Id}", new UpdateCategoryRequest { IsArchived = true });

        var frequent = (await user.GetAsync<List<FrequentExpenseResponse>>("expenses/frequent")).Data;

        Assert.Equal(new[] { ("Bus to Yaba", 2), ("MTN", 1), ("Lunch", 1) }, frequent.Select(f => (f.Description!, f.Count)));
        Assert.Equal((1050m, "Transport", today.AddDays(-2)), (frequent[0].Amount, frequent[0].Category.Name, frequent[0].LastDate));
        Assert.Single((await user.GetAsync<List<FrequentExpenseResponse>>("expenses/frequent?take=0")).Data);

        var other = await ApiClient.RegisterAsync(factory);
        Assert.Empty((await other.GetAsync<List<FrequentExpenseResponse>>("expenses/frequent")).Data);
    }

    private static Task<Reply<CopyBudgetsResponse>> Copy(ApiClient user, string? from, string? to) =>
        user.PostAsync<CopyBudgetsResponse>("budgets/copy", new CopyBudgetsRequest { FromMonth = from, ToMonth = to });

    [Fact]
    public async Task Copying_budgets_skips_ones_already_set_or_archived()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var (food, rent) = (await user.CategoryAsync("Food"), await user.CategoryAsync("Rent"));
        await user.SetBudgetAsync(300_000, "2026-11");
        await user.SetBudgetAsync(10_000, "2026-11", BudgetPeriod.Daily);
        await user.SetBudgetAsync(80_000, "2026-11", categoryId: food.Id);
        await user.SetBudgetAsync(90_000, "2026-11", categoryId: rent.Id);
        await user.SetBudgetAsync(70_000, "2026-12", categoryId: food.Id);
        await user.PutAsync<CategoryResponse>($"categories/{rent.Id}", new UpdateCategoryRequest { IsArchived = true });

        var first = (await Copy(user, "2026-11", "2026-12")).Data;
        var again = (await Copy(user, "2026-11", "2026-12")).Data;

        Assert.Equal((2, 2), (first.Copied, first.Skipped));
        Assert.Equal((0, 4), (again.Copied, again.Skipped));
        Assert.Equal(new[] { 300_000m, 70_000m, 10_000m }, (await user.GetAsync<List<BudgetResponse>>("budgets?month=2026-12")).Data.Select(b => b.Amount));
        Assert.Equal(0, (await Copy(user, "2020-01", "2026-12")).Data.Copied);
        (await Copy(user, "2026-11", "2026-11")).Expect(HttpStatusCode.BadRequest);
        (await Copy(user, "2026-11", "2026-13")).Expect(HttpStatusCode.BadRequest);
        (await Copy(user, null, "2026-12")).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Deleting_the_account_closes_it_but_keeps_its_rows()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        foreach (var user in new[] { alice, bob })
        {
            var expense = await user.SpendAsync(100);
            (await ReceiptTests.UploadAsync(user, expense.Id, ReceiptTests.Png(40, 30))).Expect(HttpStatusCode.OK);
            await user.SetBudgetAsync(100, categoryId: expense.Category.Id);
            await user.PostAsync<IncomeResponse>("income", new IncomeRequest { Amount = 5, Source = "Gift" });
            await user.PostAsync<bool>("auth/forgot-password", new ForgotPasswordRequest { Email = user.Email });
        }

        Task<Reply<bool>> Delete(string? password) => alice.SendAsync<bool>(HttpMethod.Delete, "me", new DeleteAccountRequest { Password = password });
        (await Delete("Wrong-pass-1")).Expect(HttpStatusCode.BadRequest);
        (await Delete(null)).Expect(HttpStatusCode.BadRequest);
        (await alice.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        (await Delete(ApiClient.Password)).Expect(HttpStatusCode.OK);

        (await alice.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
        (await alice.With(null).PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = alice.Email, Password = ApiClient.Password })).Expect(HttpStatusCode.Unauthorized);
        // Only the codes and sessions are gone.
        Assert.Equal(new[] { 1, 1, 1, 1, 8, 0, 0, 1, 1 }, await RowsAsync(alice));
        await using (var db = factory.NewDb(alice.WorkspaceId, alice.UserId))
        {
            Assert.NotNull((await db.WorkspaceUsers.SingleAsync()).DeletedAt);
            Assert.False((await db.Workspaces.SingleAsync(w => w.Id == alice.WorkspaceId)).IsActive);
        }
        Assert.Equal(new[] { 1, 1, 1, 1, 8, 2, 1, 1, 1 }, await RowsAsync(bob));

        // The email is free again, for an account that starts empty. Then that one can be deleted too.
        for (var i = 0; i < 2; i++)
        {
            var again = await ApiClient.RegisterAsync(factory, alice.Email);
            Assert.NotEqual(alice.WorkspaceId, again.WorkspaceId);
            Assert.Equal(new[] { 0, 0, 0, 0, 8, 1, 1, 1, 1 }, await RowsAsync(again));
            Assert.Equal(again.UserId, (await again.With(null).PostAsync<AuthResponse>("auth/login",
                new LoginRequest { Email = alice.Email, Password = ApiClient.Password })).Data.User.UserId);
            (await again.SendAsync<bool>(HttpMethod.Delete, "me", new DeleteAccountRequest { Password = ApiClient.Password })).Expect(HttpStatusCode.OK);
        }

        // Nor can a deleted account be brought back with a reset code.
        var codes = factory.Emails.CodesTo(alice.Email);
        await bob.PostAsync<bool>("auth/forgot-password", new ForgotPasswordRequest { Email = alice.Email });
        await ApiClient.RegisterAsync(factory);
        Assert.Equal(codes, factory.Emails.CodesTo(alice.Email));
    }

    private async Task<int[]> RowsAsync(ApiClient user)
    {
        await using var db = factory.NewDb(user.WorkspaceId, user.UserId);
        return
        [
            await db.Receipts.CountAsync(), await db.Expenses.CountAsync(), await db.Budgets.CountAsync(), await db.Income.CountAsync(),
            await db.Categories.CountAsync(), await db.EmailCodes.CountAsync(c => c.UserId == user.UserId),
            await db.UserSessions.CountAsync(s => s.UserId == user.UserId), await db.WorkspaceUsers.CountAsync(),
            await db.Workspaces.CountAsync(w => w.Id == user.WorkspaceId)
        ];
    }
}
