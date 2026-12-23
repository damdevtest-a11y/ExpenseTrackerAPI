using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

// Sending an expense again after a lost reply never saves it twice.
public sealed class ClientRequestIdTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static async Task<int> CountAsync(ApiClient user) =>
        (await user.GetAsync<PagedResult<ExpenseResponse>>("expenses")).Data.TotalCount;

    [Fact]
    public async Task A_repeat_returns_the_expense_already_saved()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var request = new ExpenseRequest { Amount = 500, CategoryId = food.Id, ClientRequestId = Guid.NewGuid() };

        var first = (await user.PostAsync<ExpenseResponse>("expenses", request)).Expect(HttpStatusCode.Created).Data;
        // Archived before the repeat arrives: a new expense would now be refused.
        await user.PutAsync<CategoryResponse>($"categories/{food.Id}", new UpdateCategoryRequest { IsArchived = true });
        var repeat = (await user.PostAsync<ExpenseResponse>("expenses", request)).Expect(HttpStatusCode.Created).Data;

        Assert.Equal((first.Id, 500m, "Food", first.CreatedAt), (repeat.Id, repeat.Amount, repeat.Category.Name, repeat.CreatedAt));
        Assert.Equal(1, await CountAsync(user));
    }

    [Fact]
    public async Task Without_an_id_equal_expenses_are_all_saved()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await user.SpendAsync(800, "Transport");
        await user.SpendAsync(800, "Transport");
        Assert.Equal(2, await CountAsync(user));
    }

    [Fact]
    public async Task The_same_request_sent_many_times_at_once_is_saved_once()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        for (var round = 1; round <= 5; round++)
        {
            var request = new ExpenseRequest { Amount = 500, CategoryId = food.Id, ClientRequestId = Guid.NewGuid() };
            var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => user.PostAsync<ExpenseResponse>("expenses", request)));

            Assert.Single(replies.Select(r => r.Data.Id).Distinct());
            Assert.Equal(round, await CountAsync(user));
        }
    }

    [Fact]
    public async Task The_same_batch_sent_many_times_at_once_is_saved_once()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        for (var round = 1; round <= 5; round++)
        {
            var request = new BatchExpensesRequest
            {
                Items = Enumerable.Range(1, 5).Select(i => new BatchExpenseItem { Amount = i, CategoryId = food.Id, ClientRequestId = Guid.NewGuid() }).ToList()
            };
            var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => user.PostAsync<BatchExpensesResponse>("expenses/batch", request)));

            Assert.All(replies, r => Assert.Equal(replies[0].Data.Items.Select(i => i.Id), r.Data.Items.Select(i => i.Id)));
            Assert.Equal(round * 5, await CountAsync(user));
        }
    }

    [Fact]
    public async Task A_partly_saved_batch_adds_only_what_is_missing()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var savedId = Guid.NewGuid();
        var saved = (await user.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 200, CategoryId = food.Id, ClientRequestId = savedId })).Data;

        var request = new BatchExpensesRequest
        {
            Items =
            [
                new() { Amount = 100, CategoryId = food.Id, ClientRequestId = Guid.NewGuid() },
                new() { Amount = 200, CategoryId = food.Id, ClientRequestId = savedId },
                new() { Amount = 300, CategoryId = food.Id }
            ]
        };
        var batch = (await user.PostAsync<BatchExpensesResponse>("expenses/batch", request)).Expect(HttpStatusCode.Created).Data;

        Assert.Equal((3, 600m), (batch.Count, batch.Total));
        Assert.Equal(new[] { 100m, 200m, 300m }, batch.Items.Select(i => i.Amount));
        Assert.Equal(saved.Id, batch.Items[1].Id);
        Assert.Equal(3, await CountAsync(user));
    }

    [Fact]
    public async Task Two_workspaces_can_use_the_same_id()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var id = Guid.NewGuid();

        var hers = (await alice.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 1, CategoryId = (await alice.CategoryAsync("Food")).Id, ClientRequestId = id })).Data;
        var his = (await bob.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 2, CategoryId = (await bob.CategoryAsync("Food")).Id, ClientRequestId = id })).Data;

        Assert.NotEqual(hers.Id, his.Id);
        Assert.Equal((1m, 2m), (hers.Amount, his.Amount));
    }

    [Fact]
    public async Task An_update_ignores_the_id()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var id = Guid.NewGuid();
        var first = (await user.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 1, CategoryId = food.Id, ClientRequestId = id })).Data;
        var second = await user.SpendAsync(2);

        var changed = await user.PutAsync<ExpenseResponse>($"expenses/{second.Id}", new ExpenseRequest { Amount = 3, CategoryId = food.Id, ClientRequestId = id });

        Assert.Equal((second.Id, 3m), (changed.Data.Id, changed.Data.Amount));
        Assert.Equal(1m, (await user.GetAsync<ExpenseResponse>($"expenses/{first.Id}")).Data.Amount);
    }

    [Fact]
    public async Task Ids_that_would_hide_an_expense_are_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var id = Guid.NewGuid();

        var zeros = await user.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 1, CategoryId = food.Id, ClientRequestId = Guid.Empty });
        Assert.Equal(ExpenseService.EmptyRequestId, zeros.Expect(HttpStatusCode.BadRequest).Body.Message);

        var twice = await user.PostAsync<BatchExpensesResponse>("expenses/batch", new BatchExpensesRequest
        {
            Items = [new() { Amount = 1, CategoryId = food.Id, ClientRequestId = id }, new() { Amount = 2, CategoryId = food.Id, ClientRequestId = id }]
        });
        Assert.StartsWith("Item 2:", twice.Expect(HttpStatusCode.BadRequest).Body.Message);
        Assert.Equal(0, await CountAsync(user));
    }
}
