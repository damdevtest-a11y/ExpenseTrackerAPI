using ExpenseTrackerAPI.Contracts;

namespace ExpenseTrackerAPI.Domain.Models;

public class Expense : TenantEntity
{
    public decimal Amount { get; set; }
    // The user's own calendar day, so a later time zone change never moves it.
    public DateOnly Date { get; set; }
    public Guid CategoryId { get; set; }
    public Category? Category { get; set; }
    public string? Description { get; set; }
    public PaymentMethod PaymentMethod { get; set; }
    public string? Notes { get; set; }
    // Chosen by the app that added it, so the same request sent twice is saved once.
    public Guid? ClientRequestId { get; set; }
}
