using ExpenseTrackerAPI.Contracts;

namespace ExpenseTrackerAPI.Tests.Support;

// Shortcuts for the data most tests need.
public static class Samples
{
    // Today for a new workspace (Africa/Lagos, always UTC+1).
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(1));
    public static string ThisMonth => Today.ToString("yyyy-MM");

    public static async Task<CategoryResponse> CategoryAsync(this ApiClient user, string name) =>
        (await user.GetAsync<List<CategoryResponse>>("categories?includeArchived=true")).Data.Single(c => c.Name == name);

    public static async Task<CategoryResponse> AddCategoryAsync(this ApiClient user, string name) =>
        (await user.PostAsync<CategoryResponse>("categories", new CreateCategoryRequest { Name = name })).Data;

    public static async Task<ExpenseResponse> SpendAsync(this ApiClient user, decimal amount, string category = "Food",
        DateOnly? date = null, string? description = null, PaymentMethod? method = null, string? notes = null) =>
        (await user.PostAsync<ExpenseResponse>("expenses", new ExpenseRequest
        {
            Amount = amount,
            CategoryId = (await user.CategoryAsync(category)).Id,
            Date = date,
            Description = description,
            PaymentMethod = method,
            Notes = notes
        })).Data;

    public static Task<Reply<BudgetResponse>> SetBudgetAsync(this ApiClient user, decimal? amount, string? month = null,
        BudgetPeriod? period = BudgetPeriod.Monthly, Guid? categoryId = null) =>
        user.PutAsync<BudgetResponse>("budgets", new SetBudgetRequest
        {
            Month = month ?? ThisMonth, Period = period, CategoryId = categoryId, Amount = amount
        });
}
