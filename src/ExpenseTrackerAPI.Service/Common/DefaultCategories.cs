using ExpenseTrackerAPI.Domain.Models;

namespace ExpenseTrackerAPI.Service.Common;

// The 8 categories every new workspace starts with. They are ordinary rows afterwards:
// fully editable, archivable and deletable.
public static class DefaultCategories
{
    private static readonly (string Name, string Color, string Icon)[] Seeds =
    {
        ("Food", "#E07A3F", "food"),
        ("Transport", "#2F6FB3", "bus"),
        ("Rent", "#6B4FA0", "home"),
        ("Utilities", "#0F8A8A", "bolt"),
        ("Airtime/Data", "#C2417A", "phone"),
        ("Health", "#3E8E41", "heart"),
        ("Entertainment", "#B8860B", "film"),
        ("Other", "#7A7A7A", "dots")
    };

    public static int Count => Seeds.Length;

    public static IEnumerable<Category> Create() =>
        Seeds.Select(s => new Category
        {
            Name = s.Name,
            NormalizedName = Category.Normalize(s.Name),
            Color = s.Color,
            Icon = s.Icon,
            IsDefault = true
        });
}
