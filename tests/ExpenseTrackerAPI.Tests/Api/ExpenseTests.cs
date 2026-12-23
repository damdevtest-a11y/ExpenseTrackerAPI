using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class ExpenseTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task An_expense_can_be_added_read_replaced_and_deleted()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var yesterday = Samples.Today.AddDays(-1);
        var added = await user.SpendAsync(1050.50m, "Transport", yesterday, "  Bus to Yaba ", PaymentMethod.Card, "  ");
        Assert.Equal("Bus to Yaba", added.Description);
        Assert.Null(added.Notes);

        var read = (await user.GetAsync<ExpenseResponse>($"expenses/{added.Id}")).Data;
        Assert.Equal((1050.50m, yesterday, "Transport", PaymentMethod.Card), (read.Amount, read.Date, read.Category.Name, read.PaymentMethod));

        // Date and payment method are kept when omitted; the description is cleared.
        var food = await user.CategoryAsync("Food");
        var changed = (await user.PutAsync<ExpenseResponse>($"expenses/{added.Id}", new ExpenseRequest { Amount = 900, CategoryId = food.Id })).Data;
        Assert.Equal((900m, yesterday, "Food", PaymentMethod.Card), (changed.Amount, changed.Date, changed.Category.Name, changed.PaymentMethod));
        Assert.Null(changed.Description);

        (await user.DeleteAsync<bool>($"expenses/{added.Id}")).Expect(HttpStatusCode.OK);
        (await user.GetAsync<ExpenseResponse>($"expenses/{added.Id}")).Expect(HttpStatusCode.NotFound);
        (await user.DeleteAsync<bool>($"expenses/{added.Id}")).Expect(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Date_and_payment_method_default_to_today_and_cash()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var before = Samples.Today;
        var added = await user.SpendAsync(100);
        Assert.InRange(added.Date, before, Samples.Today);
        Assert.Equal(PaymentMethod.Cash, added.PaymentMethod);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("10.005")]
    [InlineData("1000000000.01")]
    [InlineData("\"abc\"")]
    public async Task Bad_amounts_are_refused(string amount)
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var body = new StringContent($$"""{"amount": {{amount}}, "categoryId": "{{food.Id}}"}""", System.Text.Encoding.UTF8, "application/json");
        (await user.SendContentAsync<ExpenseResponse>(HttpMethod.Post, "expenses", body)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Future_and_ancient_dates_are_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        foreach (var date in new[] { Samples.Today.AddDays(2), new DateOnly(1999, 12, 31) })
            (await user.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 1, CategoryId = food.Id, Date = date })).Expect(HttpStatusCode.BadRequest);
        await user.SpendAsync(1, date: new DateOnly(2000, 1, 1));
    }

    [Fact]
    public async Task Text_limits_and_unknown_enum_values_are_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        Task<Reply<ExpenseResponse>> Send(object body) => user.PostAsync<ExpenseResponse>("expenses", body);

        (await Send(new { amount = 1, categoryId = food.Id, description = new string('x', 201) })).Expect(HttpStatusCode.BadRequest);
        (await Send(new { amount = 1, categoryId = food.Id, notes = new string('x', 1001) })).Expect(HttpStatusCode.BadRequest);
        (await Send(new { amount = 1, categoryId = food.Id, paymentMethod = "Cowries" })).Expect(HttpStatusCode.BadRequest);
        (await Send(new { amount = 1, categoryId = food.Id, paymentMethod = 1 })).Expect(HttpStatusCode.BadRequest);
        (await Send(new { amount = 1, categoryId = food.Id, date = "21/12/2026" })).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_archived_category_can_be_kept_but_not_chosen()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var onFood = await user.SpendAsync(100);
        var onRent = await user.SpendAsync(200, "Rent");
        var food = await user.CategoryAsync("Food");
        await user.PutAsync<CategoryResponse>($"categories/{food.Id}", new UpdateCategoryRequest { IsArchived = true });

        var edit = new ExpenseRequest { Amount = 150, CategoryId = food.Id };
        Assert.True((await user.PutAsync<ExpenseResponse>($"expenses/{onFood.Id}", edit)).Data.Category.IsArchived);
        Assert.Equal(ExpenseService.ArchivedCategory, (await user.PutAsync<ExpenseResponse>($"expenses/{onRent.Id}", edit)).Expect(HttpStatusCode.BadRequest).Body.Message);
        (await user.PostAsync<ExpenseResponse>("expenses", edit)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task With_every_category_archived_the_message_says_what_to_do()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        await factory.SqlAsync($"UPDATE Categories SET IsArchived = 1 WHERE WorkspaceId = {user.WorkspaceId}");
        var reply = await user.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 1, CategoryId = food.Id });
        Assert.Equal(ExpenseService.NoActiveCategories, reply.Expect(HttpStatusCode.BadRequest).Body.Message);
    }

    [Fact]
    public async Task A_batch_saves_every_item_for_one_day()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var bus = await user.CategoryAsync("Transport");
        var yesterday = Samples.Today.AddDays(-1);

        // Two equal bus fares are normal.
        var saved = (await user.PostAsync<BatchExpensesResponse>("expenses/batch", new BatchExpensesRequest
        {
            Date = yesterday,
            Items =
            [
                new() { Amount = 800, CategoryId = bus.Id, Description = "Bus" },
                new() { Amount = 800, CategoryId = bus.Id, Description = "Bus" },
                new() { Amount = 1500, CategoryId = food.Id, Description = "Suya", PaymentMethod = PaymentMethod.BankTransfer }
            ]
        })).Expect(HttpStatusCode.Created).Data;

        Assert.Equal((3, 3100m, yesterday), (saved.Count, saved.Total, saved.Date));
        Assert.Equal(new[] { "Bus", "Bus", "Suya" }, saved.Items.Select(i => i.Description));

        var day = (await user.GetAsync<DailyExpensesResponse>($"expenses/daily?date={yesterday:yyyy-MM-dd}")).Data;
        Assert.Equal((3, 3100m), (day.Count, day.Total));
        // Newest first: the reverse of the order they were sent in.
        Assert.Equal(saved.Items.Select(i => i.Id).Reverse(), day.Items.Select(i => i.Id));
        Assert.Equal(new[] { ("Transport", 1600m, 2), ("Food", 1500m, 1) }, day.ByCategory.Select(c => (c.Category.Name, c.Total, c.Count)));
    }

    [Fact]
    public async Task One_bad_batch_item_is_named_and_nothing_is_saved()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var reply = await user.PostAsync<BatchExpensesResponse>("expenses/batch", new BatchExpensesRequest
        {
            Items = [new() { Amount = 1, CategoryId = food.Id }, new() { Amount = 2, CategoryId = food.Id }, new() { Amount = 3 }]
        });

        Assert.StartsWith("Item 3:", reply.Expect(HttpStatusCode.BadRequest).Body.Message);
        Assert.Equal(0, (await user.GetAsync<PagedResult<ExpenseResponse>>("expenses")).Data.TotalCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task A_batch_has_1_to_50_items(int count)
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        var items = Enumerable.Range(0, count).Select(_ => new BatchExpenseItem { Amount = 1, CategoryId = food.Id }).ToList();
        (await user.PostAsync<BatchExpensesResponse>("expenses/batch", new BatchExpensesRequest { Items = items })).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Today_is_the_workspaces_day_not_the_servers()
    {
        // 25 hours apart, so their dates always differ.
        var ahead = await ApiClient.RegisterAsync(factory, timeZone: "Pacific/Kiritimati");
        var behind = await ApiClient.RegisterAsync(factory, timeZone: "Pacific/Pago_Pago");

        var dayAhead = (await ahead.GetAsync<DailyExpensesResponse>("expenses/daily")).Data;
        var dayBehind = (await behind.GetAsync<DailyExpensesResponse>("expenses/daily")).Data;

        Assert.True(dayAhead.Date > dayBehind.Date);
        Assert.Equal(0m, dayAhead.Total);
        Assert.Empty(dayAhead.ByCategory);
        await ahead.SpendAsync(5, date: dayAhead.Date);
        var food = await behind.CategoryAsync("Food");
        (await behind.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 5, CategoryId = food.Id, Date = dayAhead.Date })).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Another_workspace_cannot_see_or_touch_an_expense()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var hers = await alice.SpendAsync(777, description: "Alice only");
        var herFood = hers.Category.Id;
        var bobFood = await bob.CategoryAsync("Food");

        (await bob.GetAsync<ExpenseResponse>($"expenses/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        (await bob.PutAsync<ExpenseResponse>($"expenses/{hers.Id}", new ExpenseRequest { Amount = 1, CategoryId = bobFood.Id })).Expect(HttpStatusCode.NotFound);
        (await bob.DeleteAsync<bool>($"expenses/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        Assert.Empty((await bob.GetAsync<PagedResult<ExpenseResponse>>("expenses?search=Alice")).Data.Items);
        Assert.Empty((await bob.GetAsync<PagedResult<ExpenseResponse>>($"expenses?categoryId={herFood}")).Data.Items);
        Assert.Equal(0, (await bob.GetAsync<DailyExpensesResponse>("expenses/daily")).Data.Count);

        // Her category gets the same answer as one that doesn't exist, alone or in a batch.
        foreach (var categoryId in new[] { herFood, Guid.NewGuid() })
        {
            var single = await bob.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest { Amount = 1, CategoryId = categoryId });
            Assert.Equal(ExpenseService.UnknownCategory, single.Expect(HttpStatusCode.BadRequest).Body.Message);
            var batch = await bob.PostAsync<BatchExpensesResponse>("expenses/batch", new BatchExpensesRequest
            {
                Items = [new() { Amount = 1, CategoryId = bobFood.Id }, new() { Amount = 1, CategoryId = categoryId }]
            });
            Assert.Equal("Item 2: " + ExpenseService.UnknownCategory, batch.Expect(HttpStatusCode.BadRequest).Body.Message);
        }

        Assert.Equal(777m, (await alice.GetAsync<ExpenseResponse>($"expenses/{hers.Id}")).Data.Amount);
    }

    [Fact]
    public async Task The_database_itself_refuses_another_workspaces_category()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        await using var db = factory.NewDb(bob.WorkspaceId, bob.UserId);
        db.Expenses.Add(new Domain.Models.Expense { Amount = 1, Date = Samples.Today, CategoryId = (await alice.CategoryAsync("Food")).Id });
        var error = await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => db.SaveChangesAsync());
        Assert.True(Infrastructure.Data.DbErrors.IsForeignKeyViolation(error));
    }
}
