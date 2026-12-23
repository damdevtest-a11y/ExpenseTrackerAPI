namespace ExpenseTrackerAPI.Domain.Models;

// The tenant: one person's (or household's) books. Created at register.
public class Workspace
{
    public const string DefaultName = "My Expenses";
    public const string DefaultCurrency = "NGN";
    public const string DefaultTimeZone = "Africa/Lagos";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = DefaultName;
    // A display label only; amounts are never converted.
    public string Currency { get; set; } = DefaultCurrency;
    // IANA ID. "Today" is worked out in this zone, not in the server's UTC.
    public string TimeZone { get; set; } = DefaultTimeZone;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
