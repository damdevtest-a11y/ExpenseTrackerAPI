using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Categories;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Utilities;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Budgets;

public interface IBudgetService
{
    Task<ServiceResult<List<BudgetResponse>>> ListAsync(string? month, BudgetPeriod? period);
    Task<ServiceResult<BudgetResponse>> SetAsync(SetBudgetRequest request);
    Task<ServiceResult<CopyBudgetsResponse>> CopyAsync(CopyBudgetsRequest request);
    Task<ServiceResult<bool>> DeleteAsync(Guid id);
}

public sealed class BudgetService : IBudgetService
{
    private readonly ExpenseDbContext _db;
    private readonly IWorkspaceClock _clock;

    public BudgetService(ExpenseDbContext db, IWorkspaceClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<ServiceResult<List<BudgetResponse>>> ListAsync(string? month, BudgetPeriod? period)
    {
        month ??= Months.Of(await _clock.TodayAsync());
        if (!Months.TryParse(month, out _))
            return ServiceResult<List<BudgetResponse>>.Invalid(Months.InvalidMessage);

        var budgets = await _db.Budgets.AsNoTracking()
            .Include(b => b.Category)
            .Where(b => b.Month == month && (period == null || b.Period == period))
            .ToListAsync();

        // Monthly before daily, overall first, then by name.
        return ServiceResult<List<BudgetResponse>>.Ok(budgets
            .OrderBy(b => b.Period).ThenBy(b => b.CategoryId != null).ThenBy(b => b.Category?.Name)
            .Select(ToResponse)
            .ToList());
    }

    public async Task<ServiceResult<BudgetResponse>> SetAsync(SetBudgetRequest request)
    {
        if (!Months.TryParse(request.Month, out _))
            return ServiceResult<BudgetResponse>.Invalid(Months.InvalidMessage);
        if (request.Period is not { } period)
            return ServiceResult<BudgetResponse>.Invalid("Period must be Monthly or Daily.");
        if (Money.Validate(request.Amount) is { } amountError)
            return ServiceResult<BudgetResponse>.Invalid(amountError);

        // Twice at most: if another request creates the same budget first, the second pass updates it.
        for (var attempt = 1; ; attempt++)
        {
            Category? category = null;
            if (request.CategoryId != null)
            {
                category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == request.CategoryId);
                if (category == null)
                    return ServiceResult<BudgetResponse>.Invalid(ExpenseService.UnknownCategory);
            }

            var budget = await _db.Budgets.FirstOrDefaultAsync(b =>
                b.Month == request.Month && b.Period == period && b.CategoryId == request.CategoryId);
            if (budget == null)
            {
                if (category?.IsArchived == true)
                    return ServiceResult<BudgetResponse>.Invalid(ExpenseService.ArchivedCategory);

                budget = new Budget { Month = request.Month!, Period = period, CategoryId = request.CategoryId, Category = category };
                _db.Budgets.Add(budget);
            }

            budget.Amount = request.Amount!.Value;

            try
            {
                await _db.SaveChangesAsync();
                return ServiceResult<BudgetResponse>.Ok(ToResponse(budget), "Budget saved.");
            }
            catch (DbUpdateException ex) when (attempt == 1 && DbErrors.IsUniqueViolation(ex))
            {
                _db.ChangeTracker.Clear();
            }
            catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                return ServiceResult<BudgetResponse>.Invalid(ExpenseService.UnknownCategory);
            }
        }
    }

    public async Task<ServiceResult<CopyBudgetsResponse>> CopyAsync(CopyBudgetsRequest request)
    {
        if (!Months.TryParse(request.FromMonth, out _) || !Months.TryParse(request.ToMonth, out _))
            return ServiceResult<CopyBudgetsResponse>.Invalid(Months.InvalidMessage);
        if (request.FromMonth == request.ToMonth)
            return ServiceResult<CopyBudgetsResponse>.Invalid("Choose two different months.");

        var source = await _db.Budgets.AsNoTracking().Include(b => b.Category).Where(b => b.Month == request.FromMonth).ToListAsync();
        var alreadySet = (await _db.Budgets.Where(b => b.Month == request.ToMonth).Select(b => new { b.Period, b.CategoryId }).ToListAsync())
            .Select(b => (b.Period, b.CategoryId))
            .ToHashSet();

        var copies = source
            .Where(b => b.Category?.IsArchived != true && !alreadySet.Contains((b.Period, b.CategoryId)))
            .Select(b => new Budget { Month = request.ToMonth!, Period = b.Period, CategoryId = b.CategoryId, Amount = b.Amount })
            .ToList();
        _db.Budgets.AddRange(copies);

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex) || DbErrors.IsForeignKeyViolation(ex))
        {
            return ServiceResult<CopyBudgetsResponse>.Conflict("Budgets were changed at the same time. Try again.");
        }

        return ServiceResult<CopyBudgetsResponse>.Ok(
            new CopyBudgetsResponse { Copied = copies.Count, Skipped = source.Count - copies.Count },
            copies.Count == 1 ? "1 budget copied." : $"{copies.Count} budgets copied.");
    }

    public async Task<ServiceResult<bool>> DeleteAsync(Guid id)
    {
        var budget = await _db.Budgets.FirstOrDefaultAsync(b => b.Id == id);
        if (budget == null)
            return ServiceResult<bool>.NotFound("Budget not found.");

        _db.Budgets.Remove(budget);
        await _db.SaveChangesAsync();
        return ServiceResult<bool>.Ok(true, "Budget removed.");
    }

    private static BudgetResponse ToResponse(Budget budget) => new()
    {
        Id = budget.Id,
        Month = budget.Month,
        Period = budget.Period,
        Category = budget.Category == null ? null : CategoryMapping.ToSummary(budget.Category),
        Amount = budget.Amount
    };
}
