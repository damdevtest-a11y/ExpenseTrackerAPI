using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;

namespace ExpenseTrackerAPI.Service.Categories;

public static class CategoryMapping
{
    public static CategoryResponse ToResponse(Category category) => new()
    {
        Id = category.Id,
        Name = category.Name,
        Color = category.Color,
        Icon = category.Icon,
        IsArchived = category.IsArchived,
        IsDefault = category.IsDefault
    };

    public static CategorySummary ToSummary(Category category) => new()
    {
        Id = category.Id,
        Name = category.Name,
        Color = category.Color,
        Icon = category.Icon,
        IsArchived = category.IsArchived
    };
}
