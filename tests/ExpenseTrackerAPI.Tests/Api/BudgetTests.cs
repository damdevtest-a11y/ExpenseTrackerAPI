using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class BudgetTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static async Task<List<BudgetResponse>> ListAsync(ApiClient user, string query = "") =>
        (await user.GetAsync<List<BudgetResponse>>("budgets" + query)).Data;

    [Fact]
    public async Task Setting_a_budget_twice_changes_it()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        foreach (var categoryId in new Guid?[] { null, food.Id })
        {
            var first = (await user.SetBudgetAsync(1000, categoryId: categoryId)).Expect(HttpStatusCode.OK).Data;
            var second = (await user.SetBudgetAsync(2000, categoryId: categoryId)).Data;
            Assert.Equal((first.Id, 2000m), (second.Id, second.Amount));
        }

        Assert.Equal(2, (await ListAsync(user)).Count);
    }

    [Fact]
    public async Task Requests_racing_to_set_one_budget_create_it_once()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var replies = await Task.WhenAll(Enumerable.Range(1, 4).Select(i => user.SetBudgetAsync(i * 100)));
        Assert.All(replies, r => r.Expect(HttpStatusCode.OK));
        Assert.Single(await ListAsync(user));
    }

    [Fact]
    public async Task Monthly_and_daily_and_each_category_are_separate_budgets()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        await user.SetBudgetAsync(4000, "2026-12", BudgetPeriod.Daily, food.Id);
        await user.SetBudgetAsync(10_000, "2026-12", BudgetPeriod.Daily);
        await user.SetBudgetAsync(80_000, "2026-12", BudgetPeriod.Monthly, food.Id);
        await user.SetBudgetAsync(300_000, "2026-12");
        await user.SetBudgetAsync(250_000, "2026-11");

        var december = await ListAsync(user, "?month=2026-12");
        Assert.Equal(new[] { 300_000m, 80_000m, 10_000m, 4000m }, december.Select(b => b.Amount));
        Assert.Equal(new[] { null, "Food", null, "Food" }, december.Select(b => b.Category?.Name));
        Assert.Equal(2, (await ListAsync(user, "?month=2026-12&period=Daily")).Count);

        (await user.DeleteAsync<bool>($"budgets/{december[0].Id}")).Expect(HttpStatusCode.OK);
        (await user.DeleteAsync<bool>($"budgets/{december[0].Id}")).Expect(HttpStatusCode.NotFound);
        Assert.Equal(3, (await ListAsync(user, "?month=2026-12")).Count);
    }

    [Theory]
    [InlineData("2026-13", 100)]
    [InlineData("2026-1", 100)]
    [InlineData("December", 100)]
    [InlineData("2026-12", 0)]
    [InlineData("2026-12", -1)]
    public async Task Bad_months_and_amounts_are_refused(string month, int amount)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.SetBudgetAsync(amount, month)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Other_bad_values_are_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.SetBudgetAsync(null)).Expect(HttpStatusCode.BadRequest);
        (await user.SetBudgetAsync(100, period: null)).Expect(HttpStatusCode.BadRequest);
        (await user.SetBudgetAsync(100, categoryId: Guid.NewGuid())).Expect(HttpStatusCode.BadRequest);
        (await user.GetAsync<List<BudgetResponse>>("budgets?month=2026-13")).Expect(HttpStatusCode.BadRequest);
        (await user.GetAsync<List<BudgetResponse>>("budgets?period=Weekly")).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_archived_category_gets_no_new_budget()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        await user.PutAsync<CategoryResponse>($"categories/{food.Id}", new UpdateCategoryRequest { IsArchived = true });
        (await user.SetBudgetAsync(100, categoryId: food.Id)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Budgets_are_separate_per_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var hers = (await alice.SetBudgetAsync(500)).Data;
        var herFood = await alice.CategoryAsync("Food");

        Assert.Empty(await ListAsync(bob));
        (await bob.DeleteAsync<bool>($"budgets/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        (await bob.SetBudgetAsync(100, categoryId: herFood.Id)).Expect(HttpStatusCode.BadRequest);
        await bob.SetBudgetAsync(900);
        Assert.Equal(500m, Assert.Single(await ListAsync(alice)).Amount);
    }
}
