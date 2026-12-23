using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class IncomeAndBalanceTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static Task<Reply<IncomeResponse>> Earn(ApiClient user, decimal? amount, DateOnly? date = null, string? source = "Salary", string? notes = null) =>
        user.PostAsync<IncomeResponse>("income", new IncomeRequest { Amount = amount, Date = date, Source = source, Notes = notes });

    [Fact]
    public async Task Income_can_be_added_listed_replaced_and_deleted()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var march = new DateOnly(2026, 3, 25);
        var added = (await Earn(user, 450_000, march, " Salary ", "March")).Expect(HttpStatusCode.Created).Data;
        Assert.Equal(("Salary", march, "March"), (added.Source, added.Date, added.Notes));

        var changed = (await user.PutAsync<IncomeResponse>($"income/{added.Id}", new IncomeRequest { Amount = 460_000, Source = "Salary" })).Data;
        Assert.Equal((460_000m, march, null), (changed.Amount, changed.Date, changed.Notes));

        Assert.Equal(1, (await user.GetAsync<PagedResult<IncomeResponse>>("income?from=2026-03-01&to=2026-03-31")).Data.TotalCount);
        Assert.Equal(0, (await user.GetAsync<PagedResult<IncomeResponse>>("income?from=2026-04-01&to=2026-04-30")).Data.TotalCount);

        (await user.DeleteAsync<bool>($"income/{added.Id}")).Expect(HttpStatusCode.OK);
        (await user.GetAsync<IncomeResponse>($"income/{added.Id}")).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Bad_income_is_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await Earn(user, 0)).Expect(HttpStatusCode.BadRequest);
        (await Earn(user, 1.005m)).Expect(HttpStatusCode.BadRequest);
        (await Earn(user, 1, Samples.Today.AddDays(2))).Expect(HttpStatusCode.BadRequest);
        (await Earn(user, 1, source: " ")).Expect(HttpStatusCode.BadRequest);
        (await Earn(user, 1, source: new string('x', 101))).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Without_income_reports_still_work_and_say_so()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SpendAsync(300);
        var summary = (await user.GetAsync<SummaryResponse>("reports/summary")).Data;
        Assert.Equal((0m, -300m, false), (summary.IncomeTotal, summary.Net, summary.HasIncome));
        Assert.False((await user.GetAsync<YearBalanceResponse>("reports/balance")).Data.HasIncome);
    }

    [Fact]
    public async Task Balance_gives_every_month_of_the_year()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await Earn(user, 1000, new DateOnly(2025, 1, 31));
        await Earn(user, 500, new DateOnly(2025, 12, 31));
        await Earn(user, 9999, new DateOnly(2024, 12, 31));
        await user.SpendAsync(400, date: new DateOnly(2025, 1, 1));
        await user.SpendAsync(50, date: new DateOnly(2025, 6, 15));

        var year = (await user.GetAsync<YearBalanceResponse>("reports/balance?year=2025")).Data;

        Assert.Equal((1500m, 450m, 1050m, true), (year.Income, year.Spent, year.Net, year.HasIncome));
        Assert.Equal(12, year.Months.Count);
        Assert.Equal(("2025-01", 1000m, 400m, 600m), (year.Months[0].Month, year.Months[0].Income, year.Months[0].Spent, year.Months[0].Net));
        Assert.Equal((0m, 50m, -50m), (year.Months[5].Income, year.Months[5].Spent, year.Months[5].Net));
        Assert.Equal(500m, year.Months[11].Net);
        (await user.GetAsync<YearBalanceResponse>("reports/balance?year=1800")).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Summary_compares_with_the_same_number_of_days_before()
    {
        var user = await ApiClient.RegisterAsync(factory);
        // 1-21 December compares with 10-30 November.
        await user.SpendAsync(9999, "Food", new DateOnly(2025, 11, 9));
        await user.SpendAsync(100, "Food", new DateOnly(2025, 11, 10));
        await user.SpendAsync(100, "Transport", new DateOnly(2025, 11, 30));
        await user.SpendAsync(118, "Food", new DateOnly(2025, 12, 1));
        await user.SpendAsync(95, "Transport", new DateOnly(2025, 12, 21));
        await user.SpendAsync(20, "Health", new DateOnly(2025, 12, 5));

        var summary = (await user.GetAsync<SummaryResponse>("reports/summary?from=2025-12-01&to=2025-12-21")).Data;

        Assert.Equal((new DateOnly(2025, 11, 10), new DateOnly(2025, 11, 30)), (summary.PreviousFrom, summary.PreviousTo));
        Assert.Equal((233m, 200m, 16.5m), (summary.Total, summary.PreviousTotal, summary.ChangePercent));
        Assert.Equal(new (string, decimal, decimal?, bool)[] { ("Food", 100, 18, false), ("Transport", 100, -5, false), ("Health", 0, null, true) },
            summary.ByCategory.Select(c => (c.Category.Name, c.Previous, c.ChangePercent, c.IsNew)));

        var earlier = (await user.GetAsync<SummaryResponse>("reports/summary?from=2025-01-01&to=2025-01-31")).Data;
        Assert.Null(earlier.ChangePercent);
    }

    [Fact]
    public async Task Income_is_separate_per_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var hers = (await Earn(alice, 777)).Data;

        (await bob.GetAsync<IncomeResponse>($"income/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        (await bob.PutAsync<IncomeResponse>($"income/{hers.Id}", new IncomeRequest { Amount = 1, Source = "x" })).Expect(HttpStatusCode.NotFound);
        (await bob.DeleteAsync<bool>($"income/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        Assert.Equal(0, (await bob.GetAsync<PagedResult<IncomeResponse>>("income")).Data.TotalCount);
        Assert.Equal((0m, false), ((await bob.GetAsync<SummaryResponse>("reports/summary")).Data.IncomeTotal, (await bob.GetAsync<YearBalanceResponse>("reports/balance")).Data.HasIncome));
    }
}
