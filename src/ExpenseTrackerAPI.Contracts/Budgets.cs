namespace ExpenseTrackerAPI.Contracts;

public sealed class BudgetResponse
{
    public Guid Id { get; set; }
    // "yyyy-MM".
    public string Month { get; set; } = string.Empty;
    // A Daily budget is the limit for each day of the month.
    public BudgetPeriod Period { get; set; }
    // Null for the overall budget.
    public CategorySummary? Category { get; set; }
    public decimal Amount { get; set; }
}

// Creates the budget for this month, period and category, or changes its amount.
public sealed class SetBudgetRequest
{
    // "yyyy-MM".
    public string? Month { get; set; }
    public BudgetPeriod? Period { get; set; }
    // Omitted for the overall budget.
    public Guid? CategoryId { get; set; }
    public decimal? Amount { get; set; }
}

public sealed class CopyBudgetsRequest
{
    // Both "yyyy-MM".
    public string? FromMonth { get; set; }
    public string? ToMonth { get; set; }
}

public sealed class CopyBudgetsResponse
{
    public int Copied { get; set; }
    // Already set in the new month, or for an archived category.
    public int Skipped { get; set; }
}
