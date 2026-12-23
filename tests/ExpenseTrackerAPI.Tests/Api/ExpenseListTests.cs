using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

// One user with a fixed set of expenses in March 2026, only ever read.
public sealed class MarchFixture : ApiFactory, IAsyncLifetime
{
    public ApiClient User { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        User = await ApiClient.RegisterAsync(this);
        await User.SpendAsync(300, "Food", new DateOnly(2026, 3, 1), "Lunch", PaymentMethod.Cash);
        await User.SpendAsync(100, "Transport", new DateOnly(2026, 3, 5), "Bus", PaymentMethod.Cash, "to the market");
        await User.SpendAsync(500, "Food", new DateOnly(2026, 3, 5), "50% off_sale [x]", PaymentMethod.Card);
        await User.SpendAsync(200, "Rent", new DateOnly(2026, 3, 31), null, PaymentMethod.BankTransfer);
        await User.SpendAsync(900, "Food", new DateOnly(2026, 4, 1), "April lunch");
    }

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}

public sealed class ExpenseListTests(MarchFixture fixture) : IClassFixture<MarchFixture>
{
    private const string March = "from=2026-03-01&to=2026-03-31";

    private async Task<PagedResult<ExpenseResponse>> ListAsync(string query) =>
        (await fixture.User.GetAsync<PagedResult<ExpenseResponse>>("expenses?" + query)).Data;

    [Theory]
    [InlineData("", "200,100,500,300")]
    [InlineData("&paymentMethod=Cash", "100,300")]
    [InlineData("&minAmount=200&maxAmount=300", "200,300")]
    [InlineData("&search=LUNCH", "300")]
    [InlineData("&search=market", "100")]
    [InlineData("&search=%25", "500")]
    [InlineData("&search=_", "500")]
    [InlineData("&search=[", "500")]
    [InlineData("&search=nothing", "")]
    [InlineData("&sort=date", "300,100,500,200")]
    [InlineData("&sort=amount", "100,200,300,500")]
    [InlineData("&sort=-amount", "500,300,200,100")]
    [InlineData("&sort=createdAt", "300,100,500,200")]
    [InlineData("&sort=-createdAt", "200,500,100,300")]
    public async Task Filters_and_sorts(string query, string amounts)
    {
        var result = await ListAsync(March + query);
        var actual = result.Items.Select(i => (int)i.Amount).ToList();
        var expected = amounts.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();

        // On the same date, the latest entry comes first.
        if (query is "" or "&sort=date")
            (expected[1], expected[2]) = (500, 100);
        Assert.Equal(expected, actual);
        Assert.Equal(expected.Count, result.TotalCount);
    }

    [Fact]
    public async Task Filters_by_category()
    {
        var food = await fixture.User.CategoryAsync("Food");
        Assert.Equal(2, (await ListAsync($"{March}&categoryId={food.Id}")).TotalCount);
    }

    [Fact]
    public async Task Pages_cover_everything_once_and_out_of_range_values_are_clamped()
    {
        var first = await ListAsync(March + "&pageSize=3&page=1");
        var second = await ListAsync(March + "&pageSize=3&page=2");
        Assert.Equal((4, 2), (first.TotalCount, first.TotalPages));
        Assert.Equal(4, first.Items.Concat(second.Items).Select(i => i.Id).Distinct().Count());

        var past = await ListAsync(March + "&page=99");
        Assert.Empty(past.Items);
        Assert.Equal(4, past.TotalCount);

        Assert.Equal(1, (await ListAsync(March + "&page=-3")).Page);
        Assert.Equal(1, (await ListAsync(March + "&pageSize=0")).PageSize);
        Assert.Equal(100, (await ListAsync(March + "&pageSize=5000")).PageSize);
        Assert.Empty((await ListAsync(March + "&page=2147483647")).Items);
    }

    [Theory]
    [InlineData("sort=colour")]
    [InlineData("from=2026-03-31&to=2026-03-01")]
    [InlineData("from=2025-01-01&to=2026-03-01")]
    [InlineData("from=2026-02-30")]
    [InlineData("from=01/03/2026")]
    [InlineData("from=2026-3-1")]
    [InlineData("paymentMethod=Cowries")]
    [InlineData("categoryId=abc")]
    public async Task Bad_queries_are_refused(string query) =>
        (await fixture.User.GetAsync<PagedResult<ExpenseResponse>>("expenses?" + query)).Expect(HttpStatusCode.BadRequest);

    [Fact]
    public async Task With_no_dates_the_list_is_this_month() =>
        Assert.Equal(0, (await ListAsync("")).TotalCount);
}
