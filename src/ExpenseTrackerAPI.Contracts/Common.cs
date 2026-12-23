namespace ExpenseTrackerAPI.Contracts;

// Every response body has this shape: success flag, a plain message, and the data (null on errors).
public sealed class ApiResponse<T>
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public T? Data { get; set; }
}

public sealed class PagedResult<T>
{
    public List<T> Items { get; set; } = new();
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalCount { get; set; }
    public int TotalPages { get; set; }
}

// Sent as strings in JSON ("Cash", not 0), so adding a value later never shifts the others.
public enum PaymentMethod
{
    Cash,
    Card,
    BankTransfer,
    MobileMoney,
    Other
}

public enum BudgetPeriod
{
    Monthly,
    // The limit for each day of the budget's month.
    Daily
}

public enum BudgetStatus
{
    Ok,
    // 80% or more of the budget used.
    Warning,
    Over
}

public enum CategoryDeleteOutcome
{
    Deleted,
    // In use by expenses or budgets, so it was archived instead.
    Archived
}
