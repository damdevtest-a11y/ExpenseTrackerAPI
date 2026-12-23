namespace ExpenseTrackerAPI.Contracts;

public sealed class IncomeResponse
{
    public Guid Id { get; set; }
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    // Where it came from, e.g. "Salary".
    public string Source { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

// Adds income, or replaces an entry: on an update, omitted notes are cleared.
public sealed class IncomeRequest
{
    public decimal? Amount { get; set; }
    // Omitted: today in the workspace's time zone when adding, unchanged when updating.
    public DateOnly? Date { get; set; }
    public string? Source { get; set; }
    public string? Notes { get; set; }
}

public sealed class YearBalanceResponse
{
    public int Year { get; set; }
    public decimal Income { get; set; }
    public decimal Spent { get; set; }
    public decimal Net { get; set; }
    // Whether any income was ever recorded; clients hide income when it's false.
    public bool HasIncome { get; set; }
    // January to December.
    public List<MonthBalance> Months { get; set; } = new();
}

public sealed class MonthBalance
{
    // "yyyy-MM".
    public string Month { get; set; } = string.Empty;
    public decimal Income { get; set; }
    public decimal Spent { get; set; }
    public decimal Net { get; set; }
}
