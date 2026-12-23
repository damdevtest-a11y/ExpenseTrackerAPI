using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Service.Categories;
using ExpenseTrackerAPI.Service.Common;

namespace ExpenseTrackerAPI.Service.Expenses;

// What the list can be narrowed by. Omitted fields don't filter; omitted dates mean this month.
public sealed class ExpenseFilter
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public Guid? CategoryId { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public decimal? MinAmount { get; set; }
    public decimal? MaxAmount { get; set; }
    // Looked for in the description and notes.
    public string? Search { get; set; }

    internal bool NarrowsBeyondDates =>
        CategoryId != null || PaymentMethod != null || MinAmount != null || MaxAmount != null || Validation.Clean(Search) != null;
}

public static class ExpenseQueries
{
    public const string InvalidSort = "Sort must be date, -date, amount, -amount, createdAt or -createdAt.";

    public static IQueryable<Expense> Matching(this IQueryable<Expense> expenses, ExpenseFilter filter, DateRange range)
    {
        expenses = expenses.Where(e => e.Date >= range.From && e.Date <= range.To);

        if (filter.CategoryId is { } categoryId)
            expenses = expenses.Where(e => e.CategoryId == categoryId);
        if (filter.PaymentMethod is { } paymentMethod)
            expenses = expenses.Where(e => e.PaymentMethod == paymentMethod);
        if (filter.MinAmount is { } min)
            expenses = expenses.Where(e => e.Amount >= min);
        if (filter.MaxAmount is { } max)
            expenses = expenses.Where(e => e.Amount <= max);
        // Contains escapes %, _ and [, so they match literally.
        if (Validation.Clean(filter.Search) is { } search)
            expenses = expenses.Where(e => e.Description!.Contains(search) || e.Notes!.Contains(search));

        return expenses;
    }

    // Null for an unknown sort. Ties are always broken the same way, so pages never overlap.
    public static IQueryable<Expense>? Sort(IQueryable<Expense> expenses, string? sort)
    {
        var sorted = (Validation.Clean(sort) ?? "-date") switch
        {
            "date" => expenses.OrderBy(e => e.Date),
            "-date" => expenses.OrderByDescending(e => e.Date),
            "amount" => expenses.OrderBy(e => e.Amount),
            "-amount" => expenses.OrderByDescending(e => e.Amount),
            "createdAt" => expenses.OrderBy(e => e.CreatedAt),
            "-createdAt" => expenses.OrderByDescending(e => e.CreatedAt),
            _ => null
        };

        return sorted?.ThenByDescending(e => e.CreatedAt).ThenBy(e => e.Id);
    }
}

public static class ExpenseMapping
{
    // Needs the category loaded.
    public static ExpenseResponse ToResponse(Expense expense, bool hasReceipt) => new()
    {
        Id = expense.Id,
        Amount = expense.Amount,
        Date = expense.Date,
        Category = CategoryMapping.ToSummary(expense.Category!),
        Description = expense.Description,
        PaymentMethod = expense.PaymentMethod,
        Notes = expense.Notes,
        HasReceipt = hasReceipt,
        CreatedAt = expense.CreatedAt,
        UpdatedAt = expense.UpdatedAt
    };
}
