using ExpenseTrackerAPI.Contracts;

namespace ExpenseTrackerAPI.Domain.Models;

// A spending limit for a month, or (Daily) for each day of that month.
public class Budget : TenantEntity
{
    // "yyyy-MM".
    public string Month { get; set; } = string.Empty;
    public BudgetPeriod Period { get; set; }
    // Null: the overall limit.
    public Guid? CategoryId { get; set; }
    public Category? Category { get; set; }
    public decimal Amount { get; set; }
}
