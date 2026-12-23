using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class ReportTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static async Task<T> GetAsync<T>(ApiClient user, string path) => (await user.GetAsync<T>("reports/" + path)).Data;

    [Fact]
    public async Task Summary_adds_up_by_category_and_payment_method()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SpendAsync(100, "Food", new DateOnly(2026, 3, 1));
        await user.SpendAsync(100.50m, "Food", new DateOnly(2026, 3, 10), method: PaymentMethod.Card);
        await user.SpendAsync(99.50m, "Transport", new DateOnly(2026, 3, 10));
        await user.SpendAsync(5000, "Rent", new DateOnly(2026, 4, 1));

        var summary = await GetAsync<SummaryResponse>(user, "summary?from=2026-03-01&to=2026-03-10");

        Assert.Equal((300m, 3, 30m), (summary.Total, summary.Count, summary.DailyAverage));
        Assert.Equal(new[] { ("Food", 200.50m, 2, 66.8m), ("Transport", 99.50m, 1, 33.2m) },
            summary.ByCategory.Select(c => (c.Category.Name, c.Total, c.Count, c.Percent)));
        Assert.Equal(new[] { (PaymentMethod.Cash, 199.50m, 2), (PaymentMethod.Card, 100.50m, 1) },
            summary.ByPaymentMethod.Select(m => (m.PaymentMethod, m.Total, m.Count)));
    }

    [Fact]
    public async Task The_daily_average_leaves_out_days_still_to_come()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var today = Samples.Today;
        await user.SpendAsync(100, date: today.AddDays(-1));
        var summary = await GetAsync<SummaryResponse>(user, $"summary?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(20):yyyy-MM-dd}");
        Assert.Equal(50m, summary.DailyAverage);
    }

    [Fact]
    public async Task The_daily_average_starts_at_the_first_day_ever_logged()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SpendAsync(300, date: new DateOnly(2026, 3, 22));
        async Task<decimal> Average(string from, string to) => (await GetAsync<SummaryResponse>(user, $"summary?from={from}&to={to}")).DailyAverage;

        // 22 to 31 March. The no-spend days after the first one count.
        Assert.Equal(30m, await Average("2026-03-01", "2026-03-31"));
        Assert.Equal(300m, await Average("2026-03-01", "2026-03-22"));

        // Later months count from their first day, whenever something was bought.
        await user.SpendAsync(300, date: new DateOnly(2026, 4, 20));
        Assert.Equal(10m, await Average("2026-04-01", "2026-04-30"));

        // An earlier expense, added afterwards, moves the start.
        await user.SpendAsync(10, date: new DateOnly(2026, 2, 28));
        Assert.Equal(9.68m, await Average("2026-03-01", "2026-03-31"));
        Assert.Equal(0m, await Average("2026-01-01", "2026-01-31"));
    }

    [Fact]
    public async Task An_archived_category_still_shows_in_reports()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SpendAsync(100);
        await user.DeleteAsync<DeleteCategoryResponse>($"categories/{(await user.CategoryAsync("Food")).Id}");
        Assert.True(Assert.Single((await GetAsync<SummaryResponse>(user, "summary")).ByCategory).Category.IsArchived);
    }

    [Fact]
    public async Task Empty_reports_are_zeros()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var summary = await GetAsync<SummaryResponse>(user, "summary");
        Assert.Equal((0m, 0, 0m), (summary.Total, summary.Count, summary.DailyAverage));
        Assert.Empty(summary.ByCategory);
        Assert.Empty(summary.ByPaymentMethod);
        Assert.Equal(1, summary.From.Day);

        var month = await GetAsync<MonthBudgetStatusResponse>(user, "budget-status");
        Assert.Equal((0m, null, null), (month.Overall.Spent, month.Overall.Budget, month.Overall.Status));
        Assert.Empty(month.Categories);
    }

    [Theory]
    [InlineData("2024-02-01", "2024-02-29", 29)]
    [InlineData("2026-02-01", "2026-02-28", 28)]
    [InlineData("2024-01-01", "2024-12-31", 366)]
    [InlineData("2026-03-05", "2026-03-05", 1)]
    public async Task Daily_totals_have_a_row_for_every_day(string from, string to, int days)
    {
        var user = await ApiClient.RegisterAsync(factory);
        var last = DateOnly.Parse(to);
        await user.SpendAsync(100, date: last);
        await user.SpendAsync(50, "Rent", last);

        var totals = await GetAsync<DailyTotalsResponse>(user, $"daily-totals?from={from}&to={to}");

        Assert.Equal(days, totals.Days.Count);
        Assert.Equal(days, totals.Days.Select(d => d.Date).Distinct().Count());
        Assert.Equal((last, 150m, 2), (totals.Days[^1].Date, totals.Days[^1].Total, totals.Days[^1].Count));
        Assert.Equal(150m, totals.Total);
        Assert.All(totals.Days.SkipLast(1), d => Assert.Equal((0m, 0), (d.Total, d.Count)));
    }

    [Theory]
    [InlineData(79.99, 80.0, BudgetStatus.Ok)]
    [InlineData(80, 80.0, BudgetStatus.Warning)]
    [InlineData(100, 100.0, BudgetStatus.Warning)]
    [InlineData(100.01, 100.0, BudgetStatus.Over)]
    [InlineData(150, 150.0, BudgetStatus.Over)]
    public async Task Budget_status_turns_at_80_and_past_100_percent(double spent, double percent, BudgetStatus status)
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SetBudgetAsync(100, "2026-03");
        await user.SpendAsync((decimal)spent, date: new DateOnly(2026, 3, 31));

        var overall = (await GetAsync<MonthBudgetStatusResponse>(user, "budget-status?month=2026-03")).Overall;

        Assert.Equal((100 - (decimal)spent, (decimal)percent, status), (overall.Remaining, overall.PercentUsed, overall.Status));
    }

    [Fact]
    public async Task Budget_status_covers_monthly_and_daily_limits_per_category()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        await user.SetBudgetAsync(10_000, "2026-03", BudgetPeriod.Monthly, food.Id);
        await user.SetBudgetAsync(1000, "2026-03", BudgetPeriod.Daily);
        await user.SetBudgetAsync(500, "2026-03", BudgetPeriod.Daily, food.Id);
        var (first, second, third) = (new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 3));
        // Day 1: over both, by two expenses together. Day 2: at the limit, so not over. Day 3: over overall only.
        await user.SpendAsync(400, "Food", first);
        await user.SpendAsync(700, "Food", first);
        await user.SpendAsync(500, "Food", second);
        await user.SpendAsync(500, "Rent", second);
        await user.SpendAsync(1500, "Rent", third);

        var month = await GetAsync<MonthBudgetStatusResponse>(user, "budget-status?month=2026-03");
        Assert.Equal((null, 3600m), (month.Overall.Budget, month.Overall.Spent));
        var monthlyFood = Assert.Single(month.Categories);
        Assert.Equal(("Food", 1600m, 16m, BudgetStatus.Ok), (monthlyFood.Category!.Name, monthlyFood.Spent, monthlyFood.PercentUsed, monthlyFood.Status));
        Assert.Equal(new[] { ((string?)null, 1000m, 2), ("Food", 500m, 1) }, month.DailyLimits.Select(d => (d.Category?.Name, d.Limit, d.DaysOver)));

        var day = await GetAsync<DayBudgetStatusResponse>(user, "budget-status/daily?date=2026-03-01");
        Assert.Equal((1100m, -100m, BudgetStatus.Over), (day.Overall.Spent, day.Overall.Remaining, day.Overall.Status));
        Assert.Equal((1100m, 220m), (day.Categories.Single().Spent, day.Categories.Single().PercentUsed));

        // Another month has its own limits: none here.
        Assert.Null((await GetAsync<DayBudgetStatusResponse>(user, "budget-status/daily?date=2026-04-01")).Overall.Budget);
        Assert.InRange((await GetAsync<DayBudgetStatusResponse>(user, "budget-status/daily")).Date, Samples.Today.AddDays(-1), Samples.Today);
    }

    [Theory]
    [InlineData("summary?from=2026-03-02&to=2026-03-01")]
    [InlineData("summary?from=2024-01-01&to=2025-01-01")]
    [InlineData("daily-totals?from=2024-01-01&to=2025-01-01")]
    [InlineData("daily-totals?from=yesterday")]
    [InlineData("budget-status?month=2026-13")]
    [InlineData("budget-status/daily?date=2026-02-29")]
    public async Task Bad_ranges_and_months_are_refused(string path)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.GetAsync<object>("reports/" + path)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reports_never_include_another_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        await alice.SpendAsync(999);
        await alice.SetBudgetAsync(1000);
        await alice.SetBudgetAsync(10, period: BudgetPeriod.Daily);
        await bob.SpendAsync(5);

        Assert.Equal(5m, (await GetAsync<SummaryResponse>(bob, "summary")).Total);
        Assert.Equal(5m, (await GetAsync<DailyTotalsResponse>(bob, "daily-totals")).Total);
        var month = await GetAsync<MonthBudgetStatusResponse>(bob, "budget-status");
        Assert.Equal((5m, null), (month.Overall.Spent, month.Overall.Budget));
        Assert.Empty(month.DailyLimits);
        var day = await GetAsync<DayBudgetStatusResponse>(bob, "budget-status/daily");
        Assert.Equal((5m, null), (day.Overall.Spent, day.Overall.Budget));
    }
}
