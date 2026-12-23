namespace ExpenseTrackerAPI.Domain.Models;

// The 8 defaults (copied into each workspace at register) and the user's own categories live
// in this one table and behave the same everywhere. IsDefault only records the origin.
public class Category : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    // Trimmed and upper-cased Name; unique per workspace, so "food" can't sit next to "Food".
    public string NormalizedName { get; set; } = string.Empty;
    public string Color { get; set; } = "#7A7A7A";
    public string? Icon { get; set; }
    public bool IsArchived { get; set; }
    public bool IsDefault { get; set; }

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();
}
