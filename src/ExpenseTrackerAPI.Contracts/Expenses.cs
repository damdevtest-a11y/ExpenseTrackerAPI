namespace ExpenseTrackerAPI.Contracts;

public sealed class ExpenseResponse
{
    public Guid Id { get; set; }
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    public CategorySummary Category { get; set; } = new();
    public string? Description { get; set; }
    public PaymentMethod PaymentMethod { get; set; }
    public string? Notes { get; set; }
    // The photo is at expenses/{id}/receipt.
    public bool HasReceipt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

// Adds an expense, or replaces one: on an update, an omitted description or notes is cleared.
public sealed class ExpenseRequest
{
    public decimal? Amount { get; set; }
    public Guid? CategoryId { get; set; }
    // Omitted: today in the workspace's time zone when adding, unchanged when updating.
    public DateOnly? Date { get; set; }
    // Omitted: Cash when adding, unchanged when updating.
    public PaymentMethod? PaymentMethod { get; set; }
    public string? Description { get; set; }
    public string? Notes { get; set; }
    // A new ID the app makes up for each expense it adds, so sending it again after a lost reply
    // returns the expense already saved instead of adding a second one. Ignored when updating.
    public Guid? ClientRequestId { get; set; }
}

// Several expenses for one day, saved together or not at all.
public sealed class BatchExpensesRequest
{
    public const int MaxItems = 50;

    // Omitted: today in the workspace's time zone.
    public DateOnly? Date { get; set; }
    public List<BatchExpenseItem>? Items { get; set; }
}

public sealed class BatchExpenseItem
{
    public decimal? Amount { get; set; }
    public Guid? CategoryId { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public string? Description { get; set; }
    public string? Notes { get; set; }
    // As on ExpenseRequest. When a batch is sent again, only the items not saved yet are added.
    public Guid? ClientRequestId { get; set; }
}

public sealed class BatchExpensesResponse
{
    public DateOnly Date { get; set; }
    public decimal Total { get; set; }
    public int Count { get; set; }
    // In the order they were sent.
    public List<ExpenseResponse> Items { get; set; } = new();
}

public sealed class DailyExpensesResponse
{
    public DateOnly Date { get; set; }
    public decimal Total { get; set; }
    public int Count { get; set; }
    // Newest first.
    public List<ExpenseResponse> Items { get; set; } = new();
    // Largest first.
    public List<CategoryTotal> ByCategory { get; set; } = new();
}

public sealed class CategoryTotal
{
    public CategorySummary Category { get; set; } = new();
    public decimal Total { get; set; }
    public int Count { get; set; }
}

// Something bought often lately, to fill in the add form with one tap.
public sealed class FrequentExpenseResponse
{
    public string? Description { get; set; }
    public CategorySummary Category { get; set; } = new();
    public decimal Amount { get; set; }
    // Times in the last 90 days.
    public int Count { get; set; }
    public DateOnly LastDate { get; set; }
}
