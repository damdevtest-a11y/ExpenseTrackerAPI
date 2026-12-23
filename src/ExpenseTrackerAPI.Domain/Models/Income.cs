namespace ExpenseTrackerAPI.Domain.Models;

// Optional: with no income recorded, every report still works.
public class Income : TenantEntity
{
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? Notes { get; set; }
}
