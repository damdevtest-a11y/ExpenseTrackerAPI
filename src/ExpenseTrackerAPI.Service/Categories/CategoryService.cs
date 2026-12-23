using System.Text.RegularExpressions;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Categories;

public interface ICategoryService
{
    Task<ServiceResult<List<CategoryResponse>>> ListAsync(bool includeArchived);
    Task<ServiceResult<CategoryResponse>> GetAsync(Guid id);
    Task<ServiceResult<CategoryResponse>> CreateAsync(CreateCategoryRequest request);
    Task<ServiceResult<CategoryResponse>> UpdateAsync(Guid id, UpdateCategoryRequest request);
    Task<ServiceResult<DeleteCategoryResponse>> DeleteAsync(Guid id);
}

public sealed class CategoryService : ICategoryService
{
    public const int MaxPerWorkspace = 100;
    public const string NotFoundMessage = "Category not found.";

    private const string DefaultColor = "#7A7A7A";
    private static readonly Regex HexColor = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private readonly ExpenseDbContext _db;

    public CategoryService(ExpenseDbContext db)
    {
        _db = db;
    }

    public async Task<ServiceResult<List<CategoryResponse>>> ListAsync(bool includeArchived)
    {
        var categories = await _db.Categories.AsNoTracking()
            .Where(c => includeArchived || !c.IsArchived)
            .OrderBy(c => c.IsArchived).ThenByDescending(c => c.IsDefault).ThenBy(c => c.Name)
            .ToListAsync();

        return ServiceResult<List<CategoryResponse>>.Ok(categories.Select(CategoryMapping.ToResponse).ToList());
    }

    public async Task<ServiceResult<CategoryResponse>> GetAsync(Guid id)
    {
        var category = await _db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        return category == null
            ? ServiceResult<CategoryResponse>.NotFound(NotFoundMessage)
            : ServiceResult<CategoryResponse>.Ok(CategoryMapping.ToResponse(category));
    }

    public async Task<ServiceResult<CategoryResponse>> CreateAsync(CreateCategoryRequest request)
    {
        var category = new Category { Color = DefaultColor };
        var error = Apply(category, request.Name ?? string.Empty, request.Color, request.Icon);
        if (error != null)
            return ServiceResult<CategoryResponse>.Invalid(error);

        if (await NameClashAsync(category) is { } clash)
            return ServiceResult<CategoryResponse>.Conflict(clash);

        if (await _db.Categories.CountAsync() >= MaxPerWorkspace)
            return ServiceResult<CategoryResponse>.Invalid($"You can have up to {MaxPerWorkspace} categories.");

        _db.Categories.Add(category);
        return await SaveAsync(category, "Category added.");
    }

    public async Task<ServiceResult<CategoryResponse>> UpdateAsync(Guid id, UpdateCategoryRequest request)
    {
        var category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == id);
        if (category == null)
            return ServiceResult<CategoryResponse>.NotFound(NotFoundMessage);

        var error = Apply(category, request.Name, request.Color, request.Icon);
        if (error != null)
            return ServiceResult<CategoryResponse>.Invalid(error);

        if (await NameClashAsync(category) is { } clash)
            return ServiceResult<CategoryResponse>.Conflict(clash);

        category.IsArchived = request.IsArchived ?? category.IsArchived;
        return await SaveAsync(category, "Category saved.");
    }

    // Removes an unused category; one that expenses or budgets use is archived, so they keep it.
    public async Task<ServiceResult<DeleteCategoryResponse>> DeleteAsync(Guid id)
    {
        var category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == id);
        if (category == null)
            return ServiceResult<DeleteCategoryResponse>.NotFound(NotFoundMessage);

        var usage = await UsageAsync(id);
        if (usage == null)
        {
            _db.Categories.Remove(category);
            try
            {
                await _db.SaveChangesAsync();
                return Outcome(CategoryDeleteOutcome.Deleted, "Category deleted.");
            }
            catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                // Used by something saved since the check: archive it after all.
                _db.Entry(category).State = EntityState.Unchanged;
                usage = await UsageAsync(id) ?? "other records";
            }
        }

        category.IsArchived = true;
        await _db.SaveChangesAsync();
        return Outcome(CategoryDeleteOutcome.Archived, $"Category archived, because it's used by {usage}.");
    }

    private static ServiceResult<DeleteCategoryResponse> Outcome(CategoryDeleteOutcome outcome, string message) =>
        ServiceResult<DeleteCategoryResponse>.Ok(new DeleteCategoryResponse { Outcome = outcome }, message);

    // "12 expenses and 1 budget", or null when nothing uses the category.
    private async Task<string?> UsageAsync(Guid id)
    {
        var expenses = await _db.Expenses.CountAsync(e => e.CategoryId == id);
        var budgets = await _db.Budgets.CountAsync(b => b.CategoryId == id);

        var parts = new List<string>();
        if (expenses > 0)
            parts.Add(expenses == 1 ? "1 expense" : $"{expenses} expenses");
        if (budgets > 0)
            parts.Add(budgets == 1 ? "1 budget" : $"{budgets} budgets");

        return parts.Count == 0 ? null : string.Join(" and ", parts);
    }

    // Null fields are left as they are. Returns an error message, or null.
    private static string? Apply(Category category, string? name, string? color, string? icon)
    {
        if (name != null)
        {
            var cleaned = Validation.Clean(name);
            if (cleaned == null || cleaned.Length > 50)
                return "Name can't be empty and can be up to 50 characters.";
            category.Name = cleaned;
            category.NormalizedName = Category.Normalize(cleaned);
        }

        if (color != null)
        {
            var cleaned = color.Trim();
            if (!HexColor.IsMatch(cleaned))
                return "Color must look like #1A2B3C.";
            category.Color = cleaned.ToUpperInvariant();
        }

        if (icon != null)
        {
            var cleaned = Validation.Clean(icon);
            if (cleaned?.Length > 30)
                return "Icon can be up to 30 characters.";
            category.Icon = cleaned;
        }

        return null;
    }

    private async Task<string?> NameClashAsync(Category category)
    {
        var other = await _db.Categories.AsNoTracking()
            .FirstOrDefaultAsync(c => c.NormalizedName == category.NormalizedName && c.Id != category.Id);

        return other switch
        {
            null => null,
            { IsArchived: true } => $"You have an archived category called {other.Name}. Unarchive it instead.",
            _ => $"You already have a category called {other.Name}."
        };
    }

    private async Task<ServiceResult<CategoryResponse>> SaveAsync(Category category, string message)
    {
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return ServiceResult<CategoryResponse>.Conflict($"You already have a category called {category.Name}.");
        }

        return ServiceResult<CategoryResponse>.Ok(CategoryMapping.ToResponse(category), message);
    }
}
