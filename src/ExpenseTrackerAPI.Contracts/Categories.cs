namespace ExpenseTrackerAPI.Contracts;

public sealed class CategoryResponse
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    // "#RRGGBB".
    public string Color { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public bool IsArchived { get; set; }
    // One of the 8 every workspace starts with; otherwise added by the user.
    public bool IsDefault { get; set; }
}

// The category as shown on an expense, a budget or a report row.
public sealed class CategorySummary
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Color { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public bool IsArchived { get; set; }
}

public sealed class CreateCategoryRequest
{
    public string? Name { get; set; }
    // Optional "#RRGGBB"; defaults to grey.
    public string? Color { get; set; }
    public string? Icon { get; set; }
}

// Every field is optional: null keeps the current value. An empty icon removes it.
public sealed class UpdateCategoryRequest
{
    public string? Name { get; set; }
    public string? Color { get; set; }
    public string? Icon { get; set; }
    public bool? IsArchived { get; set; }
}

public sealed class DeleteCategoryResponse
{
    public CategoryDeleteOutcome Outcome { get; set; }
}
