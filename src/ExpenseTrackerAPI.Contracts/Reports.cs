namespace ExpenseTrackerAPI.Contracts;

public sealed class SummaryResponse
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public decimal Total { get; set; }
    public int Count { get; set; }
    // Per day of the range, not counting days still to come or days before the first expense ever.
    public decimal DailyAverage { get; set; }
    // The same number of days just before From.
    public DateOnly PreviousFrom { get; set; }
    public DateOnly PreviousTo { get; set; }
    public decimal PreviousTotal { get; set; }
    // Against the previous period, to 1 decimal place. Null when nothing was spent then.
    public decimal? ChangePercent { get; set; }
    public decimal IncomeTotal { get; set; }
    // Income minus spending.
    public decimal Net { get; set; }
    // Whether any income was ever recorded; clients hide income when it's false.
    public bool HasIncome { get; set; }
    // Largest first.
    public List<CategoryShare> ByCategory { get; set; } = new();
    public List<PaymentMethodShare> ByPaymentMethod { get; set; } = new();
}

public sealed class CategoryShare
{
    public CategorySummary Category { get; set; } = new();
    public decimal Total { get; set; }
    public int Count { get; set; }
    // Of the total, to 1 decimal place; the shares may not add up to exactly 100.
    public decimal Percent { get; set; }
    // Spent in the previous period, and the change since. Null, with IsNew set, when that was nothing.
    public decimal Previous { get; set; }
    public decimal? ChangePercent { get; set; }
    public bool IsNew { get; set; }
}

public sealed class PaymentMethodShare
{
    public PaymentMethod PaymentMethod { get; set; }
    public decimal Total { get; set; }
    public int Count { get; set; }
    public decimal Percent { get; set; }
}

public sealed class DailyTotalsResponse
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public decimal Total { get; set; }
    // One row for every day of the range, days with no spending included.
    public List<DayTotal> Days { get; set; } = new();
}

public sealed class DayTotal
{
    public DateOnly Date { get; set; }
    public decimal Total { get; set; }
    public int Count { get; set; }
}

// Spending against one limit. With no budget set, only Spent has a value.
public sealed class BudgetProgress
{
    public Guid? BudgetId { get; set; }
    // Null for the overall limit.
    public CategorySummary? Category { get; set; }
    public decimal? Budget { get; set; }
    public decimal Spent { get; set; }
    // Negative when over.
    public decimal? Remaining { get; set; }
    // Above 100 when over.
    public decimal? PercentUsed { get; set; }
    public BudgetStatus? Status { get; set; }
}

public sealed class MonthBudgetStatusResponse
{
    // "yyyy-MM".
    public string Month { get; set; } = string.Empty;
    public BudgetProgress Overall { get; set; } = new();
    // Categories with a monthly budget.
    public List<BudgetProgress> Categories { get; set; } = new();
    public List<DailyLimitSummary> DailyLimits { get; set; } = new();
}

// A Daily budget over its whole month.
public sealed class DailyLimitSummary
{
    public Guid BudgetId { get; set; }
    // Null for the overall limit.
    public CategorySummary? Category { get; set; }
    public decimal Limit { get; set; }
    // How many days of the month went over it.
    public int DaysOver { get; set; }
}

// One day against the Daily budgets of its month.
public sealed class DayBudgetStatusResponse
{
    public DateOnly Date { get; set; }
    public BudgetProgress Overall { get; set; } = new();
    // Categories with a daily budget.
    public List<BudgetProgress> Categories { get; set; } = new();
}
