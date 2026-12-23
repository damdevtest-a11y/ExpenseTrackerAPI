using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class CategoryTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static Task<Reply<CategoryResponse>> Add(ApiClient user, string? name, string? color = null, string? icon = null) =>
        user.PostAsync<CategoryResponse>("categories", new CreateCategoryRequest { Name = name, Color = color, Icon = icon });

    private static Task<Reply<CategoryResponse>> Change(ApiClient user, Guid id, UpdateCategoryRequest request) =>
        user.PutAsync<CategoryResponse>($"categories/{id}", request);

    [Fact]
    public async Task A_custom_category_sits_next_to_the_defaults()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var added = (await Add(user, "  Generator fuel ", "#aabbcc", "fuel")).Expect(HttpStatusCode.Created).Data;

        Assert.Equal("Generator fuel", added.Name);
        Assert.Equal("#AABBCC", added.Color);
        Assert.False(added.IsDefault);
        var all = (await user.GetAsync<List<CategoryResponse>>("categories")).Data;
        Assert.Equal(9, all.Count);
        Assert.Equal(8, all.Count(c => c.IsDefault));
        Assert.Equal(added.Id, (await user.GetAsync<CategoryResponse>($"categories/{added.Id}")).Data.Id);
    }

    [Theory]
    [InlineData("Food")]
    [InlineData(" food ")]
    [InlineData("FOOD")]
    public async Task A_name_already_used_is_a_409_in_any_letter_case(string name)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await Add(user, name)).Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_clash_with_an_archived_category_says_to_unarchive_it()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var food = await user.CategoryAsync("Food");
        (await Change(user, food.Id, new UpdateCategoryRequest { IsArchived = true })).Expect(HttpStatusCode.OK);

        Assert.Contains("Unarchive it instead", (await Add(user, "food")).Expect(HttpStatusCode.Conflict).Body.Message);

        (await Change(user, food.Id, new UpdateCategoryRequest { IsArchived = false })).Expect(HttpStatusCode.OK);
        Assert.Contains((await user.GetAsync<List<CategoryResponse>>("categories")).Data, c => c.Id == food.Id);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("123456789012345678901234567890123456789012345678901", null)]
    [InlineData("Fuel", "red")]
    [InlineData("Fuel", "#12345")]
    [InlineData("Fuel", "#12345G")]
    public async Task Bad_values_are_refused(string? name, string? color)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await Add(user, name, color)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_default_can_be_renamed_and_its_expenses_follow()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expense = await user.SpendAsync(500);
        var food = await user.CategoryAsync("Food");

        var renamed = (await Change(user, food.Id, new UpdateCategoryRequest { Name = "Groceries" })).Data;

        Assert.True(renamed.IsDefault);
        Assert.Equal(food.Color, renamed.Color);
        Assert.Equal("Groceries", (await user.GetAsync<ExpenseResponse>($"expenses/{expense.Id}")).Data.Category.Name);
        // Only the letter case changes: no clash with itself.
        (await Change(user, food.Id, new UpdateCategoryRequest { Name = "GROCERIES" })).Expect(HttpStatusCode.OK);
        (await Change(user, food.Id, new UpdateCategoryRequest { Name = "rent" })).Expect(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Deleting_removes_an_unused_category_and_archives_a_used_one()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var rent = await user.CategoryAsync("Rent");
        var gone = (await user.DeleteAsync<DeleteCategoryResponse>($"categories/{rent.Id}")).Data;
        Assert.Equal(CategoryDeleteOutcome.Deleted, gone.Outcome);
        (await user.GetAsync<CategoryResponse>($"categories/{rent.Id}")).Expect(HttpStatusCode.NotFound);

        await user.SpendAsync(100);
        await user.SpendAsync(200);
        var food = await user.CategoryAsync("Food");
        await user.SetBudgetAsync(5000, categoryId: food.Id);
        var kept = await user.DeleteAsync<DeleteCategoryResponse>($"categories/{food.Id}");
        Assert.Equal(CategoryDeleteOutcome.Archived, kept.Data.Outcome);
        Assert.Contains("2 expenses and 1 budget", kept.Body.Message);

        Assert.DoesNotContain((await user.GetAsync<List<CategoryResponse>>("categories")).Data, c => c.Id == food.Id);
        Assert.Contains((await user.GetAsync<List<CategoryResponse>>("categories?includeArchived=true")).Data, c => c.Id == food.Id && c.IsArchived);
    }

    [Fact]
    public async Task A_workspace_has_at_most_100_categories()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await using (var db = factory.NewDb(user.WorkspaceId, user.UserId))
        {
            db.Categories.AddRange(Enumerable.Range(1, 92).Select(i => new Domain.Models.Category { Name = $"C{i}", NormalizedName = $"C{i}" }));
            await db.SaveChangesAsync();
        }

        Assert.Contains("up to 100", (await Add(user, "One more")).Expect(HttpStatusCode.BadRequest).Body.Message);
    }

    [Fact]
    public async Task Another_workspaces_category_is_not_found()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var hers = await alice.AddCategoryAsync("Secret");

        (await bob.GetAsync<CategoryResponse>($"categories/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        (await Change(bob, hers.Id, new UpdateCategoryRequest { Name = "Mine" })).Expect(HttpStatusCode.NotFound);
        (await bob.DeleteAsync<DeleteCategoryResponse>($"categories/{hers.Id}")).Expect(HttpStatusCode.NotFound);
        Assert.DoesNotContain((await bob.GetAsync<List<CategoryResponse>>("categories?includeArchived=true")).Data, c => c.Name == "Secret");
        // The same name is free in another workspace.
        (await Add(bob, "Secret")).Expect(HttpStatusCode.Created);
        Assert.Equal("Secret", (await alice.CategoryAsync("Secret")).Name);
    }
}
